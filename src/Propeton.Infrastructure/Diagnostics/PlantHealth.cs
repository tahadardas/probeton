using Propeton.Domain;
using Propeton.Infrastructure.Plc;

namespace Propeton.Infrastructure.Diagnostics;

public enum Health { Unknown, Off, Active, Ok, Warning, Fault }

/// <summary>A flag bit that means "something is wrong" when ON. <see cref="Source"/> tells where the meaning comes from.</summary>
public sealed record FlagDef(string Tag, string Ar, string Source);
/// <summary>Display-only signal (limit switch, level sensor, vibrator...).</summary>
public sealed record InfoDef(string Tag, string Ar);

/// <summary>
/// One physical part of the plant and how to judge it from READ-ONLY PLC data.
/// Run-time rules (all need <see cref="Cmds"/> ON for longer than the delay):
///   FbOn: feedback bit must come ON (motor/contactor/limit confirms).  Progress: the weight word must increase.
///   ClosedFb: when no command is on, this bit (closed limit) must be ON.
/// </summary>
public sealed record ComponentDef(string Id, string NameAr, string Group, string[] Cmds)
{
    public string? FbOn { get; init; }
    public string FbOnAr { get; init; } = "";
    public double FbDelay { get; init; } = 5;
    public string? ClosedFb { get; init; }
    public string ClosedAr { get; init; } = "";
    public string? Progress { get; init; }
    public string ProgressAr { get; init; } = "";
    public double ProgressDelay { get; init; } = 8;
    public FlagDef[] Flags { get; init; } = Array.Empty<FlagDef>();
    public InfoDef[] Info { get; init; } = Array.Empty<InfoDef>();
    public string[] Notes { get; init; } = Array.Empty<string>();
    /// <summary>Layout hint for the schematic (column, row).</summary>
    public int Col { get; init; }
    public int Row { get; init; }
}

public sealed record ComponentStatus(ComponentDef Def, Health State, IReadOnlyList<string> Reasons, IReadOnlyDictionary<string, long> Values, bool CommandOn);

public sealed record AnalogChannel(int Index, short Raw, bool Disconnected);

public sealed record HealthReport(DateTimeOffset At, bool LinkOk, IReadOnlyList<ComponentStatus> Components, IReadOnlyList<AnalogChannel> Analog)
{
    public IEnumerable<ComponentStatus> Problems => Components.Where(c => c.State is Health.Fault or Health.Warning).OrderByDescending(c => c.State);
}

public static class PlantLayout
{
    private const string L = "من السلم", N = "من الاسم";
    private static FlagDef[] F(params (string t, string a, string s)[] x) => x.Select(i => new FlagDef(i.t, i.a, i.s)).ToArray();
    private static InfoDef[] I(params (string t, string a)[] x) => x.Select(i => new InfoDef(i.t, i.a)).ToArray();

    public static readonly IReadOnlyList<ComponentDef> Components = Build();

    /// <summary>Every tag the health check reads (all must exist in the catalog — checked by a test).</summary>
    public static IReadOnlyList<string> Tags => Components.SelectMany(c => c.Cmds.Concat(c.Flags.Select(f => f.Tag)).Concat(c.Info.Select(i => i.Tag))
        .Concat(new[] { c.FbOn, c.ClosedFb, c.Progress }.Where(x => x is not null).Select(x => x!))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static List<ComponentDef> Build()
    {
        var l = new List<ComponentDef>();
        // ---- safety / utilities ----
        l.Add(new("estop", "إيقاف الطوارئ", "الأمان والطاقة", Array.Empty<string>()) { Col = 0, Row = 0, Flags = F(("GACIL", "زر الطوارئ مضغوط (GACIL = IACIL)", L)) });
        l.Add(new("energy", "طاقة التحكم", "الأمان والطاقة", Array.Empty<string>()) { Col = 1, Row = 0, Flags = F(("GENRNOT", "الطاقة غير سليمة (GENRNOT = NOT IENRJOK)", L)), Info = I(("ISYSOK", "النظام سليم")) });
        l.Add(new("comp", "الكمبرسور / الهواء", "الأمان والطاقة", Array.Empty<string>()) { Col = 2, Row = 0, Flags = F(("GKMPFLT", "عطل الكمبرسور (GKMPFLT = IKMPFLT)", N)) });
        l.Add(new("cord", "حبل طوارئ السير", "الأمان والطاقة", Array.Empty<string>()) { Col = 3, Row = 0, Flags = F(("GIPLISL", "حبل الطوارئ مشدود", L)),
            Notes = new[] { "المقطع المنتج لـIIPLI في السلم مرتبط بـP_Off (دائماً OFF): الحماية لا يمكن أن تُرفع من السلم." } });
        // ---- belts ----
        l.Add(new("wb1", "سير الوزن 1", "السيور", new[] { "QWB1ST" }) { Col = 0, Row = 1, FbOn = "IWB1OK", FbOnAr = "لا يؤكد IWB1OK أن السير يعمل (حراري/ملامس/حساس)",
            Info = I(("IWB1ST", "زر تشغيل سير الوزن (لوحة يدوية)"), ("IWB1VST", "زر الهزاز المشترك (لوحة يدوية)")),
            Flags = F(("GWB1KAY", "انزلاق سير الوزن 1", N), ("GWB1HIZ", "سرعة سير الوزن 1", N), ("GWB1KOP", "قطع سير الوزن 1", N)),
            Notes = new[] { "السلم لا يرفع GWB1KAY/GWB1HIZ/GWB1KOP أبداً، ومقطع IWB1KAY معطّل بـP_Off: لا تعتمد على هذه الأعلام." } });
        l.Add(new("wb2", "سير الوزن 2", "السيور", new[] { "QWB2ST" }) { Col = 1, Row = 1,
            Flags = F(("GWB2KAY", "انزلاق سير الوزن 2", N), ("GWB2HIZ", "سرعة سير الوزن 2", N), ("GWB2KOP", "قطع سير الوزن 2", N)),
            Notes = new[] { "لا يوجد في السلم مقطع يُنتج IWB2OK: لا إقرار تشغيل للسير 2 (قد لا يكون مستعملاً)." } });
        l.Add(new("bes", "سير التغذية المائل", "السيور", new[] { "QBESLST" }) { Col = 2, Row = 1, FbOn = "IBESLOK", FbOnAr = "لا يؤكد IBESLOK أن سير التغذية يعمل",
            Flags = F(("GBESKAY", "انزلاق سير التغذية", L), ("GBESHIZ", "سرعة سير التغذية", N), ("GBESARZ", "عطل سير التغذية", N)),
            Info = I(("IBESKOP", "حساس قطع السير"), ("IBESLST", "زر تشغيل سير التغذية (لوحة يدوية)")),
            Notes = new[] { "مقطع «TRANSFER BANTI KAYDI» (انزلاق السير) معطّل بـP_Off: لن يُنبّه السلم عن الانزلاق." } });
        // ---- aggregate bins ----
        for (int i = 1; i <= 4; i++)
            l.Add(new($"agg{i}", AggregateBins.Bin(i - 1), "الركام", new[] { $"QAG{i}1AC", $"QAG{i}2AC" }) { Col = i - 1, Row = 2, Progress = "AGR1LCR", ProgressAr = $"لا يزداد وزن الركام {i} رغم فتح البوابة (البنكر فارغ/معلّق/السير متوقف)",
                Flags = F(($"GAG{i}TOL", "سماح وزن " + AggregateBins.Names[i - 1], N)), Info = I(($"IAG{i}VST", "هزّاز البنكر")),
                Notes = new[] { $"السلم لا يرفع GAG{i}TOL أبداً؛ الكشف هنا يعتمد على عدم تغيّر الوزن." } });
        l.Add(new("bb", "غطاء بنكر التجميع", "الركام", new[] { "QBBAC" }) { Col = 0, Row = 3, FbOn = "IBBON", FbOnAr = "الغطاء لا يصل لحد الفتح (IBBON)", ClosedFb = "IBBOF", ClosedAr = "الغطاء لا يرجع لحد الإغلاق (IBBOF)",
            Flags = F(("GBBOARZ", "عطل فتح الغطاء", N), ("GBBCARZ", "عطل إغلاق الغطاء", N)), Info = I(("IBBVST", "هزّاز مشترك"), ("IBBAC", "زر فتح بوابة التجميع (لوحة يدوية)")) });
        // ---- cement ----
        for (int i = 1; i <= 4; i++)
        {
            var cmds = i == 1 ? new[] { "QCM1ST", "QCM12ST" } : new[] { $"QCM{i}ST", $"QCM{i}2ST" };
            var fl = new List<(string, string, string)> { ($"GCM{i}AZ", $"نقص إسمنت صومعة {i} (السلم)", L), ($"GCM{i}TOL", $"سماح وزن إسمنت {i}", N), ($"GCM{i}HIZ", $"سرعة حلزون {i}", N) };
            l.Add(new($"cem{i}", $"حلزون إسمنت {i}", "الإسمنت", cmds) { Col = i - 1, Row = 4, Progress = "CMLCR", ProgressAr = $"لا يزداد وزن الإسمنت {i} رغم تشغيل الحلزون (الصومعة فارغة/انسداد/الحلزون)",
                ProgressDelay = 10, Flags = F(fl.ToArray()), Info = I(($"ICM{i}OK", "سلامة الحلزون"), ($"ICM{i}MAX", "مستوى أعلى"), ($"ICM{i}MIN", "مستوى أدنى")) });
        }
        l.Add(new("cemk", "تفريغ ميزان الإسمنت", "الإسمنت", new[] { "QCMKLAC" }) { Col = 0, Row = 5, ClosedFb = "ICMKLOF", ClosedAr = "بوابة الإسمنت لا تعود لحد الإغلاق (ICMKLOF)", Info = I(("ICMHELOK", "حساس هيل/مستوى"), ("ICMKLAC", "زر فتح بوابة الإسمنت (لوحة يدوية)"), ("ICMVST", "زر هزاز الإسمنت (لوحة يدوية)")),
            Notes = new[] { "ICMKLAC وICMVST وأمثالهما أزرار لوحة الـPLC اليدوية يعيد السلم نسخها، وليست تغذية راجعة من البوابة أو الهزاز: تظهر ON في الوضع اليدوي فقط." } });
        // ---- water / additive ----
        l.Add(new("wat1", "ضخ الماء 1", "الماء والمضاف", new[] { "QSU11AC", "QSU12AC" }) { Col = 0, Row = 6, Progress = "SU1LCR", ProgressAr = "لا يزداد وزن الماء 1 رغم فتح الصمام/المضخة", Flags = F(("GSU1TOL", "سماح وزن الماء 1", N)) });
        l.Add(new("wat2", "ضخ الماء 2", "الماء والمضاف", new[] { "QSU21AC", "QSU22AC" }) { Col = 1, Row = 6, Progress = "SU1LCR", ProgressAr = "لا يزداد وزن الماء 2 رغم فتح الصمام/المضخة", Flags = F(("GSU2TOL", "سماح وزن الماء 2", N)) });
        l.Add(new("watk", "تفريغ ميزان الماء", "الماء والمضاف", new[] { "QSUKLAC" }) { Col = 2, Row = 6, ClosedFb = "ISUKLOF", ClosedAr = "بوابة الماء لا تعود لحد الإغلاق (ISUKLOF)", Info = I(("ISUKLAC", "زر فتح بوابة الماء (لوحة يدوية)")) });
        l.Add(new("add1", "ضخ المضاف 1", "الماء والمضاف", new[] { "QKT1ST" }) { Col = 3, Row = 6, Progress = "KT1LCR", ProgressAr = "لا يزداد وزن المضاف 1 رغم تشغيل المضخة", Flags = F(("GKT1TOL", "سماح مضاف 1", N)), Info = I(("IKT1ST", "زر تشغيل مضخة المضاف 1 (لوحة يدوية)")) });
        l.Add(new("add2", "ضخ المضاف 2", "الماء والمضاف", new[] { "QKT2ST" }) { Col = 4, Row = 6, Progress = "KT1LCR", ProgressAr = "لا يزداد وزن المضاف 2 رغم تشغيل المضخة", Flags = F(("GKT2TOL", "سماح مضاف 2", N)), Info = I(("IKT2ST", "زر تشغيل مضخة المضاف 2 (لوحة يدوية)")) });
        l.Add(new("addk", "تفريغ ميزان المضاف", "الماء والمضاف", new[] { "QKTKLAC" }) { Col = 5, Row = 6, ClosedFb = "IKTKLOF", ClosedAr = "بوابة المضاف لا تعود لحد الإغلاق (IKTKLOF)", Info = I(("IKTKLAC", "زر فتح بوابة المضاف (لوحة يدوية)")) });
        // ---- scales alarm flags produced by ladder compares ----
        l.Add(new("scales", "حدود الموازين", "الموازين", Array.Empty<string>()) { Col = 0, Row = 7,
            Flags = F(("GAGR1MX", "ميزان الركام بلغ الحد الأقصى (مقارنة وزن ≥ حد)", L), ("GAGR2MX", "ميزان الركام 2 بلغ الحد الأقصى", L), ("GCMMX", "ميزان الإسمنت بلغ الحد الأقصى", L), ("GSUMX", "ميزان الماء بلغ الحد الأقصى", L), ("GKTMX", "ميزان المضاف بلغ الحد الأقصى", L),
                ("GAGR1DH", "تنبيه DH ميزان الركام 1 (مقارنة وزن؛ المعنى الدقيق غير مؤكد)", L), ("GCMDH", "تنبيه DH ميزان الإسمنت", L), ("GSUDH", "تنبيه DH ميزان الماء", L), ("GKTDH", "تنبيه DH ميزان المضاف", L)) });
        // ---- mixer (read only) ----
        l.Add(new("mix1", "باب الخلاط 1", "الخلاط", new[] { "QMX1AC" }) { Col = 0, Row = 8, FbOn = "IMX1ON", FbOnAr = "الباب لا يصل لحد الفتح (IMX1ON)", ClosedFb = "IMX1OF", ClosedAr = "الباب لا يعود لحد الإغلاق (IMX1OF)", Info = I(("IMXDOLU", "الخلاط ممتلئ")) });
        l.Add(new("mix2", "باب الخلاط 2", "الخلاط", new[] { "QMX2AC" }) { Col = 1, Row = 8, FbOn = "IMX2ON", FbOnAr = "الباب 2 لا يصل لحد الفتح (IMX2ON)", ClosedFb = "IMX2OF", ClosedAr = "الباب 2 لا يعود لحد الإغلاق (IMX2OF)",
            Notes = new[] { "البرنامج لا يرسل أي أمر للخلاط (خارج الخدمة): هذه قراءة فقط." } });
        return l;
    }
}

/// <summary>Evaluates <see cref="PlantLayout"/> over successive read-only samples. Holds the timers of the run-time rules.</summary>
public sealed class PlantHealthEvaluator
{
    private readonly Dictionary<string, DateTimeOffset> _cmdSince = new(), _closedBadSince = new(), _progressAt = new();
    private readonly Dictionary<string, int> _lastWeight = new();

    private static bool On(IReadOnlyDictionary<string, TagValue> v, string t) => v.TryGetValue(t, out var x) && x.Quality == SignalQuality.Fresh && x.Value != 0;
    private static bool Fresh(IReadOnlyDictionary<string, TagValue> v, string t) => v.TryGetValue(t, out var x) && x.Quality == SignalQuality.Fresh;

    public HealthReport Evaluate(IReadOnlyDictionary<string, TagValue> v, IReadOnlyList<AnalogChannel>? analog, DateTimeOffset now)
    {
        bool linkOk = v.Count > 0 && v.Values.Any(x => x.Quality == SignalQuality.Fresh);
        var list = new List<ComponentStatus>();
        foreach (var c in PlantLayout.Components)
        {
            var reasons = new List<string>(); var vals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in c.Cmds.Concat(c.Flags.Select(f => f.Tag)).Concat(c.Info.Select(i => i.Tag)).Concat(new[] { c.FbOn, c.ClosedFb, c.Progress }.Where(x => x is not null).Select(x => x!)))
                if (v.TryGetValue(t, out var tv) && tv.Quality == SignalQuality.Fresh) vals[t] = c.Progress == t ? (short)(ushort)tv.Value : tv.Value;
            bool cmd = c.Cmds.Any(t => On(v, t));
            var state = linkOk ? (cmd ? Health.Active : Health.Off) : Health.Unknown;
            if (!linkOk) { list.Add(new(c, state, reasons, vals, false)); continue; }

            // 1) flags the ladder itself raised
            foreach (var f in c.Flags) if (On(v, f.Tag)) { reasons.Add($"{f.Ar} [{f.Tag} — {f.Source}]"); state = Health.Fault; }

            // 2) run-time rules
            if (cmd) { _cmdSince.TryAdd(c.Id, now); } else { _cmdSince.Remove(c.Id); _progressAt.Remove(c.Id); }
            double on = cmd && _cmdSince.TryGetValue(c.Id, out var s0) ? (now - s0).TotalSeconds : 0;
            if (cmd && c.FbOn is not null && Fresh(v, c.FbOn) && !On(v, c.FbOn) && on > c.FbDelay) { reasons.Add($"{c.FbOnAr} — الأمر يعمل منذ {on:0} ث"); if (state < Health.Warning) state = Health.Warning; }
            if (!cmd && c.ClosedFb is not null && Fresh(v, c.ClosedFb) && !On(v, c.ClosedFb))
            {
                _closedBadSince.TryAdd(c.Id, now); double d = (now - _closedBadSince[c.Id]).TotalSeconds;
                if (d > 10) { reasons.Add($"{c.ClosedAr} — منذ {d:0} ث"); if (state < Health.Warning) state = Health.Warning; }
            }
            else _closedBadSince.Remove(c.Id);
            bool moving = false;
            if (cmd && c.Progress is not null && Fresh(v, c.Progress))
            {
                int w = (short)(ushort)v[c.Progress].Value;
                if (!_lastWeight.TryGetValue(c.Id, out var lw) || w > lw + 0 || !_progressAt.ContainsKey(c.Id)) _progressAt[c.Id] = now;
                _lastWeight[c.Id] = w;
                double stall = (now - _progressAt[c.Id]).TotalSeconds; moving = stall < 3 && w > 0;
                if (on > c.ProgressDelay && stall > c.ProgressDelay) { reasons.Add($"{c.ProgressAr} — بلا تغيّر منذ {stall:0} ث"); if (state < Health.Warning) state = Health.Warning; }
            }
            if (state == Health.Active && reasons.Count == 0 && ((c.FbOn is not null && On(v, c.FbOn)) || moving)) state = Health.Ok;
            list.Add(new(c, state, reasons, vals, cmd));
        }
        return new HealthReport(now, linkOk, list, analog ?? Array.Empty<AnalogChannel>());
    }
}
