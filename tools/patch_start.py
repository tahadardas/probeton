import sys
def rw(p, fn):
    t = open(p, encoding='utf-8-sig', newline='').read()
    crlf = '\r\n' in t
    t = fn(t.replace('\r\n', '\n'))
    if crlf: t = t.replace('\n', '\r\n')
    open(p, 'w', encoding='utf-8-sig', newline='').write(t)

def mon(t):
    a = "        _sm.Observe(s, DateTimeOffset.UtcNow);\n        _connected = s.Quality == SignalQuality.Fresh;\n"
    assert a in t
    t = t.replace(a, a + "        // A fresh reading after first connect / link drop must not leave the state stuck in UnknownUntilReconciled (Start would stay grey).\n"
        "        if (_connected && _sm.State == BatchState.UnknownUntilReconciled) _sm.Reconcile(s, DateTimeOffset.UtcNow);\n"
        "        StartBlockReason = BuildStartBlockReason(s);\n", 1)
    c = "    public bool IsHeld => _held;\n"
    assert c in t
    d = c + '''    /// <summary>Why Start is disabled (empty when allowed): shows the exact PLC signals under the buttons.</summary>
    public string StartBlockReason { get; private set; } = "";
    private string BuildStartBlockReason(BatchSignals s)
    {
        if (s.Quality != SignalQuality.Fresh) return "القراءة غير حديثة (" + s.Quality + ")";
        if (_sm.State == BatchState.Idle && !_held) return "";
        var on = new List<string>();
        if (s.StartRequestWord != 0) on.Add("D576=" + s.StartRequestWord);
        if (s.HoldWord != 0) on.Add("D577=" + s.HoldWord);
        if (s.MStart) on.Add("59.01");
        if (s.MPlcBas) on.Add("59.02");
        if (s.MPlcBek) on.Add("59.03");
        if (s.MUrtBit) on.Add("59.04");
        if (s.MUrtSon) on.Add("59.00");
        return "الحالة " + _sm.State + " — إشارات PLC المفعّلة: " + (on.Count > 0 ? string.Join(" ", on) : "لا شيء");
    }
'''
    return t.replace(c, d, 1)

def mw(t):
    k = "_production.SetHeld(_monitor?.IsHeld == true);"
    assert k in t
    return t.replace(k, k + ' _production.SetStartBlock(_monitor?.StartBlockReason ?? "");', 1)

def pv(t):
    y = "    public void SetHeld(bool held)"
    assert y in t
    t = t.replace(y, '    private string _startBlock = "";\n    public void SetStartBlock(string reason) { if (reason == _startBlock) return; _startBlock = reason; ApplyControlState(); }\n' + y, 1)
    z = "        ControlHint.Foreground = Hex("
    assert z in t
    return t.replace(z, '        if (_lastSnapshot.Connected && !state.CanStart && _startBlock.Length > 0) ControlHint.Text += "\\n" + _startBlock;\n' + z, 1)

base = sys.argv[1]
rw(base + '/src/Propeton.Desktop/ViewModels/MonitorViewModel.cs', mon)
rw(base + '/src/Propeton.Desktop/MainWindow.xaml.cs', mw)
rw(base + '/src/Propeton.Desktop/Views/ProductionView.xaml.cs', pv)
print('patched')
