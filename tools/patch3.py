import sys, re
def rw(p, fn):
    t = open(p, encoding='utf-8-sig', newline='').read()
    crlf = '\r\n' in t
    t = fn(t.replace('\r\n', '\n'))
    if crlf: t = t.replace('\n', '\r\n')
    open(p, 'w', encoding='utf-8-sig', newline='').write(t)

def cmds(t):
    a = '            // No proven acknowledgement in the ladder -> AckSignal null'
    assert a in t
    new = '''            // Full PLC reset ("إعادة البدء"): MCMPRES D586 -> MAIN#42/43 (MCMPRESB): MGENRES=1, clears MHAZIR/_504M/SEND_OK/URT*, sets MMIX1RES;
            // MAIN#46/47 (T0046 0.8 s) then zero D576..D588 (incl. D586 itself) and 59.00-59.04. Self-clearing pulse. Ack = MPLCBAS back to 0.
            new("FULL_RESET", "إعادة البدء (تصفير PLC)", "MCMPRES", 1,
                S(BatchState.StartRequested, BatchState.Started, BatchState.Running, BatchState.Waiting, BatchState.Discharged, BatchState.Ended, BatchState.Completed, BatchState.UnknownUntilReconciled),
                "MPLCBAS", 0, 10, CommandStatus.NeedsOnsiteVerification,
                "MAIN#42 MCMPRES==1 -> MCMPRESB; MAIN#43 resets state/flags and sets MGENRES; MAIN#46/47 clear D576..D588 after 0.8 s. Reported working by the operator on the live plant 2026-11-08. " + Ev),
'''
    return t.replace(a, new + a, 1)

def xaml(t):
    m = re.search(r'<UniformGrid Columns="2">(\s*)<Button x:Name="BtnReset"', t)
    assert m
    rep = '<UniformGrid Columns="3">' + m.group(1) + '<Button x:Name="BtnFullReset" Content="إعادة البدء" Click="FullReset_Click" Foreground="White" Background="#6A3FA0" FontWeight="Bold" ToolTip="تصفير الـPLC وإرجاعه إلى وضع الاستقرار (MCMPRES D586)"/>' + m.group(1) + '<Button x:Name="BtnReset"'
    return t[:m.start()] + rep + t[m.end():]

def pv(t):
    a = "public event Action? StartRequested, PauseRequested, ResetRequested, RecoverRequested;"
    assert a in t
    t = t.replace(a, a.replace("RecoverRequested;", "RecoverRequested, FullResetRequested;"), 1)
    b = "    private void Reset_Click(object s, RoutedEventArgs e) => ResetRequested?.Invoke();"
    assert b in t
    t = t.replace(b, b + "\n    private void FullReset_Click(object s, RoutedEventArgs e) => FullResetRequested?.Invoke();", 1)
    c = '        SetControl(BtnReset, state.CanReset, "#B03A3F");'
    assert c in t
    t = t.replace(c, c + '\n        SetControl(BtnFullReset, _lastSnapshot.Connected && _lastSnapshot.Phase != ProductionPhase.Idle, "#6A3FA0");', 1)
    d = 'if (_lastSnapshot.Connected && (!state.CanStart || _hardBlock) && _startBlock.Length > 0) ControlHint.Text += "\\n" + _startBlock;'
    assert d in t
    return t.replace(d, d.replace('_startBlock;', '_startBlock + (_hardBlock ? "" : " — جرّب «إعادة البدء»");'), 1)

def mw(t):
    a = "_production.RecoverRequested += ShowRecovery;"
    assert a in t
    t = t.replace(a, a + " _production.FullResetRequested += () => _ = FullResetAsync();", 1)
    b = "    private async Task StartProductionAsync()\n"
    assert b in t
    add = '''    private async Task FullResetAsync()
    {
        if (_monitor is null || !RequireControl()) return;
        var ans = MessageBox.Show("سيتم تصفير الـPLC (إعادة البدء) وإلغاء الدورة/الطلبية الحالية في البرنامج.\\nتأكد أن الخلاط والسير والأبواب متوقفة وآمنة.\\n\\nمتابعة؟",
            "إعادة البدء", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ans != MessageBoxResult.Yes) return;
        await RunCommandAsync("FULL_RESET");
        _monitor.CancelOrder();
        RefreshGrids();
    }
'''
    return t.replace(b, add + b, 1)

base = sys.argv[1]
rw(base + '/src/Propeton.Infrastructure/Plc/PlcCommands.cs', cmds)
rw(base + '/src/Propeton.Desktop/Views/ProductionView.xaml', xaml)
rw(base + '/src/Propeton.Desktop/Views/ProductionView.xaml.cs', pv)
rw(base + '/src/Propeton.Desktop/MainWindow.xaml.cs', mw)
print('patched3')
