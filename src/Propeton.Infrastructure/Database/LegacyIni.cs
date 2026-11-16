using System.Globalization;
using Propeton.Domain;
namespace Propeton.Infrastructure.Database;

/// <summary>Reads (never writes) the legacy PROBETON.INI and maps the [OMRON]/[TIMER]/[Sirket] sections to setting keys.</summary>
public static class LegacyIni
{
    public sealed record Result(Dictionary<string, string> Values, List<string> Notes);

    public static Result Parse(string text)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase); Dictionary<string, string>? cur = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim('\r', ' ', '\t'); if (line.Length == 0 || line[0] == ';') continue;
            if (line[0] == '[') { var e = line.IndexOf(']'); var name = e > 0 ? line[1..e].Trim() : ""; cur = name == "" ? null : sections.TryGetValue(name, out var ex) ? ex : (sections[name] = new(StringComparer.OrdinalIgnoreCase)); continue; }
            var eq = line.IndexOf('='); if (eq <= 0 || cur == null) continue;
            cur[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        var v = new Dictionary<string, string>(); var notes = new List<string>();
        if (!sections.TryGetValue("OMRON", out var o)) { notes.Add("لا يوجد قسم [OMRON] في الملف"); return new(v, notes); }
        if (o.TryGetValue("Port", out var port) && int.TryParse(port, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pn) && pn > 0) v["plc.com_port"] = "COM" + pn.ToString(CultureInfo.InvariantCulture);
        if (o.TryGetValue("Settings", out var st))
        {
            var p = st.Split(',');
            if (p.Length == 4) { v["plc.baud"] = p[0].Trim(); v["plc.parity"] = p[1].Trim().ToUpperInvariant(); v["plc.data_bits"] = p[2].Trim(); v["plc.stop_bits"] = p[3].Trim(); }
            else notes.Add("صيغة Settings غير متوقعة: " + st);
        }
        void Num(string ini, string key) { if (o.TryGetValue(ini, out var x) && int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) v[key] = n.ToString(CultureInfo.InvariantCulture); }
        Num("Adres", "plc.unit_no"); Num("InBufferSize", "plc.in_buffer"); Num("OutBufferSize", "plc.out_buffer"); Num("CheckFreq", "plc.check_freq_ms");
        Num("DelayBeforeStart", "plc.delay_before_start_ms"); Num("SeqDelay", "plc.seq_delay_ms"); Num("WaitInComingDataDelay", "plc.wait_incoming_delay"); Num("DHigh", "plc.dhigh"); Num("DLow", "plc.dlow");
        if (o.TryGetValue("WaitInComingData Delay", out var alt) && !v.ContainsKey("plc.wait_incoming_delay") && int.TryParse(alt, out var an)) v["plc.wait_incoming_delay"] = an.ToString(CultureInfo.InvariantCulture);
        if (sections.TryGetValue("TIMER", out var t)) { void T(string ini, string key) { if (t.TryGetValue(ini, out var x) && int.TryParse(x, out var n)) v[key] = n.ToString(CultureInfo.InvariantCulture); } T("Animasyon", "ui.animation_ms"); T("Manuret", "timer.manuret_ms"); T("Urtbar", "timer.urtbar_ms"); T("Bardelay", "timer.bardelay_ms"); }
        if (sections.TryGetValue("Sirket", out var s) && s.TryGetValue("Adi", out var adi) && adi != "") v["general.company"] = adi;
        if (sections.TryGetValue("CPU", out var c) && c.TryGetValue("Mark", out var mark) && !mark.Equals("OMRON", StringComparison.OrdinalIgnoreCase)) notes.Add("تنبيه: [CPU] Mark=" + mark + " (غير OMRON)");
        // keep only what passes the catalog validation
        foreach (var k in v.Keys.ToList()) { var d = SettingsCatalog.Find(k); var e = d == null ? "unknown" : SettingsCatalog.Validate(d, v[k]); if (e != null) { notes.Add($"{k}={v[k]} مرفوض: {e}"); v.Remove(k); } }
        return new(v, notes);
    }
}
