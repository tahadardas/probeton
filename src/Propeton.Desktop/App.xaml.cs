using System.Windows;
using System.Windows.Threading;
using Propeton.Infrastructure.Diagnostics;
namespace Propeton.Desktop;
/// <summary>Data-entry behaviour for every TextBox: click/Tab selects the whole value (typing replaces the 0), Esc restores the value it had when the field was entered (second Esc leaves the field's normal meaning, e.g. closes the dialog).</summary>
internal static class InputBehavior
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Windows.Controls.TextBox, string> Original = new();
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.TextBox), UIElement.GotKeyboardFocusEvent, new System.Windows.Input.KeyboardFocusChangedEventHandler((s, _) =>
        {
            if (s is not System.Windows.Controls.TextBox t || t.IsReadOnly || t.AcceptsReturn) return;
            Original.Remove(t); Original.Add(t, t.Text); t.Dispatcher.BeginInvoke(new Action(t.SelectAll), DispatcherPriority.Input);
        }));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.TextBox), UIElement.PreviewMouseLeftButtonDownEvent, new System.Windows.Input.MouseButtonEventHandler((s, e) =>
        {
            if (s is not System.Windows.Controls.TextBox t || t.IsReadOnly || t.AcceptsReturn || t.IsKeyboardFocusWithin) return;
            t.Focus(); e.Handled = true; // focusing selects all; a further click then places the caret normally
        }));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.TextBox), UIElement.PreviewKeyDownEvent, new System.Windows.Input.KeyEventHandler((s, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape || s is not System.Windows.Controls.TextBox t || t.IsReadOnly || t.AcceptsReturn) return;
            if (Original.TryGetValue(t, out var o) && o != t.Text) { t.Text = o; t.SelectAll(); e.Handled = true; }
        }));
    }
}

public partial class App : Application
{
    private bool _handlingUiFailure;
    private System.Threading.Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        // نسخة واحدة فقط: نسختان على نفس منفذ COM / قاعدة البيانات قد تتعارضان أو ترسلان أوامر مزدوجة إلى الـPLC.
        _single = new System.Threading.Mutex(true, @"Local\Propeton.Next.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("Propeton يعمل بالفعل على هذا الجهاز. أغلق النسخة الأخرى أولاً.", "Propeton", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(0);
            return;
        }
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
            ApplicationFailureLog.Write("APPDOMAIN_UNHANDLED", a.ExceptionObject as Exception ?? new Exception(a.ExceptionObject?.ToString() ?? "unknown fatal error"));
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            ApplicationFailureLog.Write("TASK_UNOBSERVED", a.Exception);
            a.SetObserved();
        };
        InputBehavior.Register();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;   // no window exists yet; the licence gate decides whether the main window ever opens
        try { Theming.ThemeManager.Install(this); } catch (Exception ex) { ApplicationFailureLog.Write("THEME_INSTALL", ex); }
        base.OnStartup(e);
        if (!LicenceGate())
        {
            Shutdown(0);
            return;
        }
        var main = new MainWindow();
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnLastWindowClose;   // from here, closing the main window exits the program as before
        main.Show();
    }

    /// <summary>
    /// Returns true when the program is activated for THIS computer. When it is not (first install, moved to another PC, or the activation period ended)
    /// it shows the activation window and returns whether activation succeeded. A failure to even evaluate the licence is treated as "not activated"
    /// (fail closed), so the protection cannot be skipped by making the check throw.
    /// </summary>
    private bool LicenceGate()
    {
        var gate = new Propeton.Infrastructure.Security.LicenseGate();
        Propeton.Infrastructure.Security.LicenseStatus st;
        try { st = gate.Evaluate(DateTimeOffset.UtcNow); }
        catch (Exception ex) { ApplicationFailureLog.Write("LICENSE_EVAL", ex); st = new(Propeton.Infrastructure.Security.LicenseState.NeedsActivation, "", null); }
        if (st.Ok) return true;
        try { return new Views.LicenseWindow(gate, st.State).ShowDialog() == true; }
        catch (Exception ex) { ApplicationFailureLog.Write("LICENSE_WINDOW", ex); return false; }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ApplicationFailureLog.Write("DISPATCHER_UNHANDLED", e.Exception);
        if (_handlingUiFailure) return;
        _handlingUiFailure = true;
        try
        {
            if (MainWindow is MainWindow window) window.EnterSafeFailure(e.Exception);
            MessageBox.Show(
                "حدث خطأ غير متوقع. أوقف البرنامج قناة التحكم والمسح احتياطياً، وبقيت حماية الـPLC الفيزيائية مستقلة.\n\n" +
                "سُجّلت التفاصيل في:\n" + ApplicationFailureLog.DefaultFile,
                "خطأ آمن — Propeton", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
        finally { _handlingUiFailure = false; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _single?.ReleaseMutex(); } catch (ApplicationException) { }
        _single?.Dispose();
        base.OnExit(e);
    }
}
