using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Propeton.Desktop.Api;
using Propeton.Desktop.Audio;
using Propeton.Desktop.Views;
using Propeton.Domain;
using Propeton.Infrastructure.Maintenance;

namespace Propeton.Desktop;

/// <summary>Sound mute button, maintenance page, runtime counting and the stock/maintenance alarms.</summary>
public partial class MainWindow
{
    private MaintenanceView? _maintView; private RuntimeTracker? _runtime;
    private IReadOnlyList<DesiredAlarm> _featureAlarms = Array.Empty<DesiredAlarm>(); private DateTime _featureAt = DateTime.MinValue;
    private DispatcherTimer? _muteClock; private ApiHost? _api; private ApiInfoView? _apiView;

    private void InitFeatures()
    {
        _maintView = new MaintenanceView(_store, _settings, () => _me?.DisplayName ?? Environment.UserName, () => _me?.IsAdmin == true);
        _maintView.Changed += () => { _featureAt = DateTime.MinValue; SyncAlarms(); };
        _runtime = new RuntimeTracker(_store);
        Closed += (_, _) => { try { _runtime?.Flush(); } catch { } };
        AlertSound.Volume = _settings.GetInt("sound.volume") / 100.0;
        MuteBtn.ToolTip = AlertSoundText.MuteTip; MuteBtn.Click += (_, _) => ShowMuteMenu();
        AlertSound.MuteChanged += () => Dispatcher.Invoke(UpdateMuteButton);
        _muteClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) }; _muteClock.Tick += (_, _) => UpdateMuteButton(); _muteClock.Start();
        UpdateMuteButton();
        _api = new ApiHost(_store, _settings, () => _last);
        _apiView = new ApiInfoView(_api, () => _me?.IsAdmin == true, () => Navigate("settings:" + SettingsCatalog.Api));
        Closed += (_, _) => _api.Dispose();
        _api.Apply();
    }

    private void ShowMuteMenu()
    {
        var m = new ContextMenu { PlacementTarget = MuteBtn, FlowDirection = FlowDirection.RightToLeft };
        void Add(string t, Action a) { var i = new MenuItem { Header = t }; i.Click += (_, _) => a(); m.Items.Add(i); }
        Add(AlertSoundText.Mute15, () => AlertSound.Mute(15)); Add(AlertSoundText.Mute30, () => AlertSound.Mute(30)); Add(AlertSoundText.Mute60, () => AlertSound.Mute(60));
        if (AlertSound.IsMuted) Add(AlertSoundText.Unmute, AlertSound.Unmute);
        m.Items.Add(new Separator()); m.Items.Add(new MenuItem { Header = AlertSoundText.Note, IsEnabled = false });
        m.IsOpen = true;
    }

    private void UpdateMuteButton()
    {
        bool muted = AlertSound.IsMuted;
        MuteBtn.Content = muted ? "" : "";
        MuteBtn.ToolTip = muted ? AlertSoundText.MutedUntil + AlertSound.MutedUntil.ToString("HH:mm", CultureInfo.InvariantCulture) : AlertSoundText.MuteTip;
        if (muted) MuteBtn.SetResourceReference(Control.ForegroundProperty, "Warn"); else MuteBtn.ClearValue(Control.ForegroundProperty);
    }

    /// <summary>Stock and maintenance alarms. The queries touch the database, so the result is cached for 30 s (or until something changes).</summary>
    private IReadOnlyList<DesiredAlarm> FeatureAlarms()
    {
        if (_settings is null) return Array.Empty<DesiredAlarm>();
        if ((DateTime.Now - _featureAt).TotalSeconds < 30) return _featureAlarms;
        var list = new List<DesiredAlarm>();
        try
        {
            list.AddRange(MaintenanceRules.Alarms(_store.GetPlanStatuses(DateTime.Today, _settings.GetInt("maint.soon_percent") / 100m)));
            list.AddRange(StockForecast.Alarms(_store.GetCementForecast(), _settings.GetInt("stock.low_batches"), _settings.GetDecimal("stock.low_kg")));
        }
        catch (Exception ex) { Propeton.Infrastructure.Diagnostics.ApplicationFailureLog.Write("FEATURE_ALARMS", ex); }
        _featureAlarms = list; _featureAt = DateTime.Now; return list;
    }
}
