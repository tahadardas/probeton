using System.Windows.Threading;

namespace Propeton.Desktop;

/// <summary>Ticks on the window thread from a thread-pool timer. A DispatcherTimer rides on WM_TIMER, which on the station stopped arriving
/// until the mouse moved (weights froze for minutes); a posted message wakes the window by itself. One tick waits at a time.</summary>
public sealed class PollTicker(Dispatcher dispatcher) : IDisposable
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(750);
    public event EventHandler? Tick;
    private System.Threading.Timer? _timer; private int _pending; private volatile bool _running;

    public void Start()
    {
        _running = true;
        _timer ??= new System.Threading.Timer(_ =>
        {
            if (!_running || System.Threading.Interlocked.Exchange(ref _pending, 1) != 0) return;
            dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                System.Threading.Interlocked.Exchange(ref _pending, 0);
                if (_running) Tick?.Invoke(this, EventArgs.Empty);
            });
        }, null, Interval, Interval);
        _timer.Change(Interval, Interval);
    }
    public void Stop() { _running = false; }
    public void Dispose() { Stop(); _timer?.Dispose(); }
}
