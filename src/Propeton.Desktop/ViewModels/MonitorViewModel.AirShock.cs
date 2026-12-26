using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

public sealed partial class MonitorViewModel
{
    private bool? _airWanted; private DateTime _airChecked; private string _airProblem = "";

    /// <summary>
    /// Brings D264 in line with the two air-shock settings. With the defaults (enabled, not «only when stuck») and nothing kept, the program never reads or
    /// writes it. Re-checked every ten seconds because «send times to the PLC» writes the word again.
    /// </summary>
    private async Task ApplyAirShockAsync()
    {
        if (_link is null || !_connected || !_link.WritesAllowed) return;
        bool enabled = _settings.GetBool("cement.airshock.enabled"), onlyStuck = _settings.GetBool("cement.airshock.only_when_stuck");
        int saved = _settings.GetInt("cement.airshock.saved_word");
        if (enabled && !onlyStuck && saved == 0) { _airWanted = null; return; }
        bool wanted = enabled && (!onlyStuck || _cementFlow.Stalled);
        if (_airWanted == wanted && DateTime.UtcNow - _airChecked < TimeSpan.FromSeconds(10)) return;
        if (!_store.IsControllerAuthorized()) return;
        int fallback = (int)Math.Clamp(_settings.GetDecimal("plc.time.d264") * PlcTimeSync.PerSecond(_settings), 1, PlcTimeSync.MaxWordValue);
        var (ok, changed, detail) = await CementAirShock.ApplyAsync(_link, wanted, saved, fallback, v => _settings.Set("cement.airshock.saved_word", v.ToString(System.Globalization.CultureInfo.InvariantCulture), "program"));
        _airChecked = DateTime.UtcNow; _airWanted = wanted;   // a failure is retried after ten seconds, not on every pass
        if (changed) { try { _store.RecordConnectionEvent(wanted ? "AIRSHOCK_ON" : "AIRSHOCK_OFF", detail); } catch { } }
        if (!ok && detail != _airProblem) { try { _store.RecordConnectionEvent("AIRSHOCK_FAILED", detail); } catch { } }
        _airProblem = ok ? "" : detail;
        // back to plain «on»: the PLC holds its time again, so the program lets go of the word
        if (ok && enabled && !onlyStuck) _settings.Set("cement.airshock.saved_word", "0", "program");
    }
}
