// ProbetonSerialTap - PASSIVE, LISTEN-ONLY serial capture tool for Windows XP SP3 (.NET Framework 4.0) and newer.
//
// SAFETY: no code path in this program transmits on a serial port (the only writes are to the local CSV log file).
// It never drives DTR/RTS and never enables handshaking. Connect it only to the RX pins of a Y-tap / splitter
// (never to the TX pin of the monitor port) and never to the port that the legacy program already has open.
//
// Output: CSV lines  ms,direction,hex   (direction = PC>PLC for --a, PLC>PC for --b), '#' lines are comments.
// Feed the CSV to Propeton Next > Tools > Serial capture analysis (or any parser).
using System;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Diagnostics;

public static class SerialTap
{
    private sealed class Line
    {
        public string Name, Dir; public SerialPort Port; public long Bytes;
    }

    private static readonly object Gate = new object();
    private static StreamWriter _log;
    private static readonly Stopwatch Clock = new Stopwatch();
    private static volatile bool _stop;

    private static readonly int[] Bauds = { 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200 };

    // Reads [OMRON] Settings= and Port= from PROBETON.INI (read-only; the file is never modified).
    private static string ReadIni(string path, ref int baud, ref string parityText, ref int data, ref int stop, ref string prodPort)
    {
        string sec = "";
        foreach (string raw in File.ReadAllLines(path, Encoding.GetEncoding(28591)))
        {
            string t = raw.Trim(); if (t.Length == 0 || t[0] == ';') continue;
            if (t[0] == '[') { sec = t.ToUpperInvariant(); continue; }
            if (sec != "[OMRON]") continue;
            int eq = t.IndexOf('='); if (eq < 0) continue;
            string k = t.Substring(0, eq).Trim().ToUpperInvariant(), v = t.Substring(eq + 1).Trim();
            if (k == "PORT") { int pn; if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out pn) && pn > 0 && pn < 256) prodPort = "COM" + pn.ToString(CultureInfo.InvariantCulture); }
            else if (k == "SETTINGS")
            {
                string[] f = v.Split(',');
                if (f.Length != 4) return "INI [OMRON] Settings has " + f.Length + " fields, expected 4 (baud,parity,data,stop).";
                int b, d, st;
                if (!int.TryParse(f[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out b) || Array.IndexOf(Bauds, b) < 0) return "INI baud '" + f[0] + "' is not a supported rate.";
                string pa = f[1].Trim().ToUpperInvariant(); if (pa != "N" && pa != "E" && pa != "O") return "INI parity '" + f[1] + "' must be N, E or O.";
                if (!int.TryParse(f[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out d) || d < 7 || d > 8) return "INI data bits '" + f[2] + "' must be 7 or 8.";
                if (!int.TryParse(f[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out st) || st < 1 || st > 2) return "INI stop bits '" + f[3] + "' must be 1 or 2.";
                baud = b; parityText = pa; data = d; stop = st;
            }
        }
        return null;
    }

    private static int Fail(int code, string msg) { Console.WriteLine("ERROR: " + msg); return code; }

    public static int Main(string[] args)
    {
        string a = null, b = null, outDir = "captures", ini = null, prodPort = null; int baud = 19200, data = 7, stop = 2; string parityText = "E"; string settingsSource = "built-in defaults (same as PROBETON.INI)";
        // Pass 1: --list and --ini first, so explicit flags can override the INI values.
        for (int i = 0; i < args.Length; i++)
        {
            string k = args[i].ToLowerInvariant();
            if (k == "--list") { Console.WriteLine("Ports on this machine:"); string[] names = SerialPort.GetPortNames(); Array.Sort(names); foreach (string p in names) Console.WriteLine(p); return 0; }
            if (k == "--ini" && i + 1 < args.Length) ini = args[i + 1];
        }
        if (ini != null)
        {
            if (!File.Exists(ini)) return Fail(2, "INI file not found: " + ini);
            string err; try { err = ReadIni(ini, ref baud, ref parityText, ref data, ref stop, ref prodPort); } catch (IOException ex) { return Fail(2, "cannot read INI: " + ex.Message); }
            if (err != null) return Fail(2, err);
            settingsSource = "PROBETON.INI [OMRON]";
        }
        for (int i = 0; i < args.Length; i++)
        {
            string k = args[i].ToLowerInvariant();
            if (k == "--ini") { i++; continue; }
            if (i + 1 >= args.Length) { Usage(); return 2; }
            string v = args[++i]; int n2;
            if (k == "--a") a = v; else if (k == "--b") b = v; else if (k == "--out") outDir = v;
            else if (k == "--baud" || k == "--data" || k == "--stop")
            {
                if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n2)) return Fail(2, k + " needs a number, got '" + v + "'.");
                if (k == "--baud") baud = n2; else if (k == "--data") data = n2; else stop = n2; settingsSource = "command line";
            }
            else if (k == "--parity") { parityText = v.ToUpperInvariant(); settingsSource = "command line"; }
            else { Usage(); return 2; }
        }
        if (a == null && b == null) { Usage(); return 2; }
        if (Array.IndexOf(Bauds, baud) < 0) return Fail(2, "baud " + baud + " is not one of 1200,2400,4800,9600,19200,38400,57600,115200.");
        if (parityText != "N" && parityText != "E" && parityText != "O") return Fail(2, "parity must be N, E or O.");
        if (data < 7 || data > 8) return Fail(2, "data bits must be 7 or 8.");
        if (stop < 1 || stop > 2) return Fail(2, "stop bits must be 1 or 2.");
        Parity parity = parityText == "E" ? Parity.Even : parityText == "O" ? Parity.Odd : Parity.None;
        string[] present = SerialPort.GetPortNames();
        foreach (string pn in new string[] { a, b })
        {
            if (pn == null) continue;
            if (prodPort != null && string.Equals(pn, prodPort, StringComparison.OrdinalIgnoreCase)) return Fail(4, pn + " is the port Probeton uses in production (PROBETON.INI). It is never opened by this tool. Use separate monitor ports.");
            bool found = false; foreach (string x in present) if (string.Equals(x, pn, StringComparison.OrdinalIgnoreCase)) found = true;
            if (!found) return Fail(3, "port " + pn + " does not exist on this PC. Run with --list to see the ports.");
        }
        if (a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return Fail(2, "--a and --b must be different ports.");
        Console.WriteLine("Settings: " + baud + " baud, parity " + parityText + ", " + data + " data bits, " + stop + " stop bits   [source: " + settingsSource + "]");

        Directory.CreateDirectory(outDir);
        string file = Path.Combine(outDir, "tap-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
        _log = new StreamWriter(file, false, Encoding.ASCII); _log.AutoFlush = true;
        _log.WriteLine("# ProbetonSerialTap LISTEN-ONLY capture");
        _log.WriteLine("# started_utc=" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        _log.WriteLine("# settings=" + baud + "," + parityText + "," + data + "," + stop + " a(PC>PLC)=" + (a ?? "-") + " b(PLC>PC)=" + (b ?? "-"));

        Line[] lines = new Line[2]; int n = 0;
        try
        {
            if (a != null) lines[n++] = Open(a, "PC>PLC", baud, parity, data, stop);
            if (b != null) lines[n++] = Open(b, "PLC>PC", baud, parity, data, stop);
        }
        catch (Exception ex)
        {
            Console.WriteLine("ERROR opening port: " + ex.Message);
            Console.WriteLine("If the port is in use by the legacy program, do NOT try to share it - use a separate monitor port wired in parallel (RX only).");
            _log.WriteLine("# error=" + ex.Message); _log.Close(); return 1;
        }

        Console.WriteLine("LISTEN-ONLY capture -> " + file);
        Console.WriteLine("Press Q to stop. Nothing is ever sent to the ports.");
        Clock.Start();
        Thread[] th = new Thread[n];
        for (int i = 0; i < n; i++) { Line l = lines[i]; th[i] = new Thread(delegate() { Pump(l); }); th[i].IsBackground = true; th[i].Start(); }
        while (!_stop)
        {
            if (Console.KeyAvailable) { ConsoleKeyInfo ck = Console.ReadKey(true); if (ck.Key == ConsoleKey.Q) _stop = true; }
            Thread.Sleep(100);
        }
        for (int i = 0; i < n; i++) th[i].Join(1000);
        lock (Gate)
        {
            for (int i = 0; i < n; i++) _log.WriteLine("# total_bytes " + lines[i].Dir + "=" + lines[i].Bytes);
            _log.WriteLine("# stopped_utc=" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)); _log.Close();
        }
        for (int i = 0; i < n; i++) { try { lines[i].Port.Close(); } catch (Exception) { } }
        Console.WriteLine("Stopped. File: " + file);
        return 0;
    }

    private static Line Open(string name, string dir, int baud, Parity parity, int data, int stop)
    {
        SerialPort p = new SerialPort(name, baud, parity, data, stop == 2 ? StopBits.Two : StopBits.One);
        p.Handshake = Handshake.None; p.DtrEnable = false; p.RtsEnable = false; p.ReadTimeout = 50; p.ReadBufferSize = 16384;
        p.Open();
        Line l = new Line(); l.Name = name; l.Dir = dir; l.Port = p; return l;
    }

    private static void Pump(Line l)
    {
        byte[] buf = new byte[4096];
        while (!_stop)
        {
            try
            {
                int avail = l.Port.BytesToRead;
                if (avail <= 0) { Thread.Sleep(3); continue; }
                int got = l.Port.Read(buf, 0, Math.Min(avail, buf.Length));
                if (got <= 0) continue;
                long ms = Clock.ElapsedMilliseconds; l.Bytes += got;
                StringBuilder hex = new StringBuilder(got * 3);
                for (int i = 0; i < got; i++) { if (i > 0) hex.Append(' '); hex.Append(buf[i].ToString("X2", CultureInfo.InvariantCulture)); }
                lock (Gate)
                {
                    _log.WriteLine(ms.ToString(CultureInfo.InvariantCulture) + "," + l.Dir + "," + hex);
                    Console.WriteLine(ms + " " + l.Dir + " " + Printable(buf, got));
                }
            }
            catch (TimeoutException) { }
            catch (Exception ex) { lock (Gate) { _log.WriteLine("# read_error " + l.Dir + ": " + ex.Message); } Thread.Sleep(200); }
        }
    }

    private static string Printable(byte[] b, int n)
    {
        StringBuilder s = new StringBuilder();
        for (int i = 0; i < n; i++) s.Append(b[i] >= 32 && b[i] < 127 ? ((char)b[i]).ToString() : (b[i] == 13 ? "<CR>" : "."));
        return s.ToString();
    }

    private static void Usage()
    {
        Console.WriteLine("ProbetonSerialTap  (LISTEN ONLY - never transmits)");
        Console.WriteLine("  --list                      list COM ports");
        Console.WriteLine("  --a COMx                    port wired to the PC->PLC line (RX pin only)");
        Console.WriteLine("  --b COMy                    port wired to the PLC->PC line (RX pin only)");
        Console.WriteLine("  --ini PROBETON.INI          read [OMRON] Settings/Port (read-only); refuses to open the production port");
        Console.WriteLine("  --baud 19200 --parity E --data 7 --stop 2   (defaults = PROBETON.INI [OMRON])");
        Console.WriteLine("  --out captures              output folder");
    }
}
