// The station froze its weights until the mouse moved: screen timers stopped while posted messages still ran. Polling must not depend on those timers.
using System.Windows.Threading;
using Propeton.Desktop;

static class PollTickerSim
{
    public static void Run(Action<bool, string> check)
    {
        int ticks = 0, wrongThread = 0, afterStop = 0;
        var t = new Thread(() =>
        {
            var d = Dispatcher.CurrentDispatcher;
            using var ticker = new PollTicker(d) { Interval = TimeSpan.FromMilliseconds(50) };
            bool stopped = false;
            ticker.Tick += (_, _) => { ticks++; if (!d.CheckAccess()) wrongThread++; if (stopped) afterStop++; else if (ticks == 10) { ticker.Stop(); stopped = true; _ = Task.Delay(300).ContinueWith(_ => d.BeginInvokeShutdown(DispatcherPriority.Send)); } };
            ticker.Start();
            _ = Task.Delay(5000).ContinueWith(_ => d.BeginInvokeShutdown(DispatcherPriority.Send));
            Dispatcher.Run();
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(10000);
        check(ticks >= 10 && wrongThread == 0 && afterStop == 0, $"Poll ticker: posts its ticks to the window thread without a screen timer and stops when told ({ticks} ticks, {wrongThread} off thread, {afterStop} after stop)");
    }
}
