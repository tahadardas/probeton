import sys
def rw(p, fn):
    t = open(p, encoding='utf-8-sig', newline='').read()
    crlf = '\r\n' in t
    t = fn(t.replace('\r\n', '\n'))
    if crlf: t = t.replace('\n', '\r\n')
    open(p, 'w', encoding='utf-8-sig', newline='').write(t)

def mon(t):
    a = ".Concat(StageMap.AllWeightTags).Concat(WantHealth ? PlantLayout.Tags : Array.Empty<string>())"
    assert a in t
    t = t.replace(a, a + ".Concat(PrereqTags)", 1)
    b = "        var lit = _connected ? UpdateStages(live) : new HashSet<string>();\n"
    assert b in t
    t = t.replace(b, b + "        EvaluatePrereq(live);\n", 1)
    c = "    public string StartBlockReason { get; private set; } = \"\";\n"
    assert c in t
    d = c + '''    // Ladder MAIN#18/19/25/26 (PI150-04T == live PLC, verified 2026-11-07): the PLC accepts a PC start only when
    // ISYSOK 64.00 AND (IOTOMOD 64.01 OR SEMIOTO 97.02) AND NOT panel mode (PANEL_OK = P_On AND MSYS1KV 217.00). In panel mode it zeroes D576.
    private static readonly string[] PrereqTags = { "ISYSOK", "IOTOMOD", "SEMIOTO", "MSYS1KV" };
    /// <summary>Hard PLC-side reason why a PC start would be ignored (empty = prerequisites satisfied or unknown).</summary>
    public string PlcPrereqBlock { get; private set; } = "";
    private void EvaluatePrereq(IReadOnlyDictionary<string, TagValue> live)
    {
        bool Fresh(string n) => live.TryGetValue(n, out var v) && v.Quality == SignalQuality.Fresh;
        bool On(string n) => live[n].Value != 0;
        if (!_connected || !PrereqTags.All(Fresh)) { PlcPrereqBlock = ""; return; }
        if (On("MSYS1KV")) PlcPrereqBlock = "الـPLC في وضع اللوحة (217.00 = ON): أوامر الحاسوب لا تُقبل، أعد وضع التحكم إلى الحاسوب من اللوحة";
        else if (!On("ISYSOK")) PlcPrereqBlock = "النظام غير جاهز (ISYSOK 64.00 = OFF): تحقق من الطوارئ والطاقة";
        else if (!On("IOTOMOD") && !On("SEMIOTO")) PlcPrereqBlock = "المفتاح ليس على الوضع الآلي (64.01 و97.02 = OFF)";
        else PlcPrereqBlock = "";
    }
'''
    t = t.replace(c, d, 1)
    e = "        if (_sm.State == BatchState.Idle && !_held) return \"\";\n"
    assert e in t
    t = t.replace(e, "        if (PlcPrereqBlock.Length > 0) return PlcPrereqBlock;\n" + e, 1)
    f = "        if (_sm.State != BatchState.Idle) { CommandMessage = \"لا يمكن"
    # guard in StartProductionAsync: after the Fresh check line
    g = "        if (_link is null || !_connected) { CommandMessage = \"لا توجد قراءة Fresh من الـPLC؛ لم يُرسل أمر.\"; return null; }\n"
    return t

def mw(t): return t

def pv(t):
    a = '    public void SetStartBlock(string reason) { if (reason == _startBlock) return; _startBlock = reason; ApplyControlState(); }\n'
    assert a in t
    t = t.replace(a, '    private bool _hardBlock;\n    public void SetStartBlock(string reason, bool hard = false) { if (reason == _startBlock && hard == _hardBlock) return; _startBlock = reason; _hardBlock = hard; ApplyControlState(); }\n', 1)
    b = "        SetControl(BtnStart, state.CanStart, \"#1E8F5A\");"
    assert b in t
    t = t.replace(b, "        SetControl(BtnStart, state.CanStart && !_hardBlock, \"#1E8F5A\");", 1)
    c = "if (_lastSnapshot.Connected && !state.CanStart && _startBlock.Length > 0)"
    assert c in t
    return t.replace(c, "if (_lastSnapshot.Connected && (!state.CanStart || _hardBlock) && _startBlock.Length > 0)", 1)

def mw2(t):
    k = '_production.SetStartBlock(_monitor?.StartBlockReason ?? "");'
    assert k in t
    return t.replace(k, '_production.SetStartBlock(_monitor?.StartBlockReason ?? "", _monitor?.PlcPrereqBlock is { Length: > 0 });', 1)

base = sys.argv[1]
rw(base + '/src/Propeton.Desktop/ViewModels/MonitorViewModel.cs', mon)
rw(base + '/src/Propeton.Desktop/Views/ProductionView.xaml.cs', pv)
rw(base + '/src/Propeton.Desktop/MainWindow.xaml.cs', mw2)
print('patched2')
