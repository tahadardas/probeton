using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Propeton.Desktop.Audio;
using Propeton.Domain;

namespace Propeton.Desktop.Views;

public sealed record NotificationPresentation(string Icon, string Accent, string Background, string Caption, bool Persistent);

public static class NotificationPresentationPolicy
{
    public static NotificationPresentation For(Severity severity) => severity switch
    {
        Severity.Critical => new("!", "#C62828", "#FFF1F0", "عطل حرج — يلزم الانتباه", true),
        Severity.Warning => new("⚠", "#D97706", "#FFF8E8", "تحذير تشغيلي", false),
        _ => new("i", "#1F6FB2", "#EEF7FF", "معلومة تشغيل", false)
    };
}

/// <summary>Non-modal operator toast. Critical faults never auto-close and expose explicit mute/acknowledge actions.</summary>
public sealed class NotificationPopupWindow : Window
{
    private readonly DispatcherTimer? _autoClose;
    public DesiredAlarm Notification { get; }
    public bool IsCritical => Notification.Severity == Severity.Critical;

    public NotificationPopupWindow(DesiredAlarm notification, int durationSeconds, bool canAcknowledge, Action acknowledge, Action openCenter, Action mute)
    {
        Notification = notification;
        var visual = NotificationPresentationPolicy.For(notification.Severity);
        Width = 430; SizeToContent = SizeToContent.Height; MaxHeight = 310; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true; FlowDirection = FlowDirection.RightToLeft;

        var accent = Brush(visual.Accent); var card = new Border { Background = Brush(visual.Background), BorderBrush = Ui.Bd(accent), BorderThickness = new Thickness(1, 1, 7, 1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = .3 } };
        var root = new Grid(); root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) }); root.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = Ui.Bg(accent), VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = visual.Icon, FontSize = 25, FontWeight = FontWeights.Bold, Foreground = Ui.F(Brushes.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight } };
        root.Children.Add(icon);
        var content = new StackPanel(); Grid.SetColumn(content, 1); root.Children.Add(content);
        content.Children.Add(new TextBlock { Text = visual.Caption, Foreground = Ui.F(accent), FontSize = 11, FontWeight = FontWeights.Bold });
        content.Children.Add(new TextBlock { Text = notification.Title, Foreground = Ui.F(Brush("#172533")), FontSize = 18, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 3) });
        content.Children.Add(new TextBlock { Text = notification.Message, Foreground = Ui.F(Brush("#33485B")), FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxHeight = 100 });
        content.Children.Add(new TextBlock { Text = DateTime.Now.ToString("HH:mm:ss"), Foreground = Ui.F(Brush("#6B7885")), FontSize = 10, Margin = new Thickness(0, 5, 0, 0) });
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        Button Make(string text, string color)
        {
            return new Button { Content = text, Background = Ui.Bg(Brush(color)), Foreground = Ui.F(Brushes.White), FontSize = 12, FontWeight = FontWeights.SemiBold, MinHeight = 32, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(4, 0, 0, 0) };
        }
        if (canAcknowledge)
        {
            var ack = Make("✓ قرأت وأقرّ", visual.Accent); ack.Click += (_, _) => { acknowledge(); Close(); }; actions.Children.Add(ack);
        }
        if (IsCritical)
        {
            var silence = Make("إسكات الصفارة", "#596A78"); silence.Click += (_, _) => { mute(); silence.IsEnabled = false; silence.Content = "تم إسكات الصفارة"; }; actions.Children.Add(silence);
        }
        var center = Make("فتح مركز الإشعارات", "#385A73"); center.Click += (_, _) => { openCenter(); if (!IsCritical) Close(); }; actions.Children.Add(center);
        if (!IsCritical)
        {
            var close = Make("إغلاق", "#7A8792"); close.Click += (_, _) => Close(); actions.Children.Add(close);
        }
        content.Children.Add(actions); card.Child = root; Content = card;
        if (!visual.Persistent)
        {
            _autoClose = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(3, durationSeconds)) };
            _autoClose.Tick += (_, _) => { _autoClose.Stop(); Close(); }; Loaded += (_, _) => _autoClose.Start(); Closed += (_, _) => _autoClose.Stop();
        }
    }

    private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
}

/// <summary>Queues and positions popup windows and owns the single shared critical-fault siren.</summary>
public sealed class NotificationPopupManager : IDisposable
{
    private readonly Window _owner; private readonly Action _openCenter; private readonly List<NotificationPopupWindow> _open = new(); private readonly Siren _siren = new();
    private bool _criticalMuted;

    public NotificationPopupManager(Window owner, Action openCenter) { _owner = owner; _openCenter = openCenter; AlertSound.MuteChanged += OnTempMuteChanged; }

    /// <summary>Closes the windows of faults that are over, so a restored link is not still shouting «lost».</summary>
    public void CloseResolved(IEnumerable<string> codes) { foreach (var w in _open.Where(w => codes.Contains(w.Notification.Code)).ToList()) w.Close(); }
    public void Show(DesiredAlarm notification, bool canAcknowledge, Action acknowledge, bool sound, bool criticalSiren, int durationSeconds)
    {
        if (_open.Any(w => w.Notification.Code == notification.Code)) return;
        var popup = new NotificationPopupWindow(notification, durationSeconds, canAcknowledge, acknowledge, _openCenter, MuteCritical) { Owner = _owner.IsVisible ? _owner : null };
        popup.Closed += (_, _) => { _open.Remove(popup); if (!_open.Any(w => w.IsCritical)) { _siren.Stop(); _criticalMuted = false; _wantSiren = false; } Reposition(); };
        popup.SizeChanged += (_, _) => Reposition(); _open.Add(popup); popup.Show(); Reposition();
        if (notification.Severity == Severity.Critical && criticalSiren) { _wantSiren = true; _criticalMuted = false; /* muting one alarm never silences the next */ if (!_criticalMuted && !AlertSound.IsMuted) _siren.Start(); }
        else if (sound) AlertSound.Play(notification.Severity);
    }

    private bool _wantSiren;
    private void OnTempMuteChanged()
    {
        _owner.Dispatcher.Invoke(() =>
        {
            if (AlertSound.IsMuted) _siren.Stop();
            else if (_wantSiren && !_criticalMuted && _open.Any(w => w.IsCritical)) _siren.Start();
        });
    }

    private void MuteCritical() { _criticalMuted = true; _siren.Stop(); }
    private void Reposition()
    {
        var area = SystemParameters.WorkArea; double bottom = area.Bottom - 18;
        foreach (var popup in _open.AsEnumerable().Reverse())
        {
            double height = popup.ActualHeight > 0 ? popup.ActualHeight : 180;
            popup.Left = area.Right - popup.Width - 18; popup.Top = Math.Max(area.Top + 18, bottom - height); bottom = popup.Top - 10;
        }
    }

    public void Dispose() { AlertSound.MuteChanged -= OnTempMuteChanged; _siren.Dispose(); foreach (var popup in _open.ToArray()) popup.Close(); _open.Clear(); }
}

/// <summary>The top-bar bell: always a bell, with the number of unread notifications on it.</summary>
public static class BellIcon
{
    public static FrameworkElement Build(int count, int critical)
    {
        var bell = new TextBlock { Text = "\uEA8F", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 22, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var g = new Grid { MinWidth = 46, MinHeight = 34 }; g.Children.Add(bell);
        if (count <= 0) return g;
        var number = new TextBlock { FlowDirection = FlowDirection.LeftToRight, Text = count > 99 ? "99+" : count.ToString(System.Globalization.CultureInfo.InvariantCulture), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var color = new SolidColorBrush(critical > 0 ? Color.FromRgb(0xB0, 0x2A, 0x2A) : Color.FromRgb(0xC2, 0x6A, 0x00)); color.Freeze();
        g.Children.Add(new Border { Child = number, Background = color, CornerRadius = new CornerRadius(8), MinWidth = 17, Height = 16, Padding = new Thickness(3, 0, 3, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top });
        return g;
    }
}

/// <summary>The mute button's speaker glyph.</summary>
public static class MuteIcon
{
    public static FrameworkElement Build(bool muted)
    {
        var glyph = new TextBlock { Text = muted ? "\uE74F" : "\uE767", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        // follow the button's colour (orange while muted), which the app's TextBlock style would otherwise override
        glyph.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        return glyph;
    }
}
