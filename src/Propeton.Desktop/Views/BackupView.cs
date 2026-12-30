using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Views;

/// <summary>Backup centre: take a full backup now, see every backup with its verification data, verify one, restore one (applied at next start), copy one elsewhere.</summary>
public sealed class BackupView : UserControl
{
    private sealed record Row(string Path, string Date, string Reason, string Size, string Schema, string Rows, string Kind, string Name);
    private readonly SqlitePlantStore _store; private readonly string _dbPath; private readonly Func<string, Task<BackupResult?>> _backupNow;
    private readonly Func<string> _extraDir; private readonly Func<string> _busyReason; private readonly Action _requestClose; private readonly Action _openSettings;
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, FontSize = 14, HeadersVisibility = DataGridHeadersVisibility.Column, CanUserAddRows = false, RowHeight = 30 };
    private readonly TextBlock _status = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _msg = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _pending = new() { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Ui.F(new SolidColorBrush(Color.FromRgb(0x9A, 0x5B, 0x00))), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Button _btnCancelRestore = new() { Content = "إلغاء الاستعادة المعلّقة", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _btnRetry = new() { Content = "إعادة المحاولة", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _btnRestore;
    private string BackupDir => BackupService.DefaultDir(_dbPath);
    private static Brush B(string h) => (Brush)new BrushConverter().ConvertFromString(h)!;

    public Func<bool> MayRestore { get; set; } = () => true;
    public BackupView(SqlitePlantStore store, string dbPath, Func<string, Task<BackupResult?>> backupNow, Func<string> extraDir, Func<string> busyReason, Action requestClose, Action openSettings)
    {
        _store = store; _dbPath = dbPath; _backupNow = backupNow; _extraDir = extraDir; _busyReason = busyReason; _requestClose = requestClose; _openSettings = openSettings;
        FlowDirection = FlowDirection.RightToLeft;
        var root = new DockPanel { Margin = new Thickness(0) };
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(new TextBlock { Text = "النسخ الاحتياطي والاستعادة", FontSize = 27, FontWeight = FontWeights.Bold });
        head.Children.Add(new TextBlock { Text = "كل نسخة ملف مضغوط واحد فيه قاعدة البيانات كاملة (الوصفات، الصبّات، التقارير، الإعدادات، الإشعارات...) مع بصمة SHA-256 تُفحص عند الإنشاء وعند الاستعادة. النسخ التلقائية تُضبط من «الإعدادات › النسخ الاحتياطي».", TextWrapping = TextWrapping.Wrap, Foreground = Ui.F(B("#59636E")), Margin = new Thickness(0, 2, 0, 8) });
        head.Children.Add(_status); head.Children.Add(_pending); head.Children.Add(_btnRetry); head.Children.Add(_btnCancelRestore);
        var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        bar.Children.Add(Btn("💾 نسخة احتياطية الآن", async () => await NowAsync(), "#106B64"));
        bar.Children.Add(Btn("✔ فحص النسخة المحددة", Verify, null));
        bar.Children.Add(_btnRestore = Btn("↩ استعادة النسخة المحددة", RestoreSelectedAsync, "#B03A3F"));
        bar.Children.Add(Btn("⭳ نسخ المحددة إلى مجلد...", CopyTo, null));
        bar.Children.Add(Btn("📂 فتح مجلد النسخ", Open, null));
        bar.Children.Add(Btn("⚙ إعدادات النسخ", _openSettings, null));
        head.Children.Add(bar); head.Children.Add(_msg);
        DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);
        void Col(string h, string path, double w) => _grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(path), Width = w <= 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(w) });
        Col("التاريخ", nameof(Row.Date), 170); Col("السبب", nameof(Row.Reason), 120); Col("الحجم", nameof(Row.Size), 90); Col("المخطط", nameof(Row.Schema), 70); Col("محتوى (صفوف)", nameof(Row.Rows), 0); Col("الملف", nameof(Row.Name), 300);
        _grid.MouseDoubleClick += (_, _) => Verify();
        root.Children.Add(_grid);
        Content = root;
        _btnCancelRestore.Click += (_, _) => CancelRestore();
        _btnRetry.Click += async (_, _) => await RetryAsync();   // RetryAsync reports its own failures
    }

    private static Button Btn(string t, Action a, string? bg) { var b = new Button { Content = t, Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(16, 7, 16, 7), FontSize = 14, FontWeight = FontWeights.SemiBold }; if (bg != null) { b.Background = Ui.Bg(B(bg)); b.Foreground = Ui.F(Brushes.White); } b.Click += (_, _) => a(); return b; }
    private Button Btn(string t, Func<Task> a, string? bg) => Btn(t, (Action)(async () =>
    {
        try { await a(); } catch (Exception ex) { Say("فشل: " + ex.Message, "#B03A3F"); }
    }), bg);

    private static string Reason(string r) => r switch
    {
        "auto" or "start" => "عند التشغيل", "exit" => "عند الإغلاق", "scheduled" => "دورية", "manual" => "يدوية", "batch" => "بعد صبّة",
        "before-restore" => "قبل استعادة", "before-restore-replaced" => "القاعدة المستبدلة", _ => r.Length == 0 ? "قديمة" : r,
    };
    private static string Size(long b) => b >= 1 << 20 ? (b / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB" : Math.Max(1, b / 1024).ToString(CultureInfo.InvariantCulture) + " KB";

    public void Reload()
    {
        var list = BackupService.List(BackupDir);
        _grid.ItemsSource = list.Select(e =>
        {
            string reason = e.Manifest?.Reason ?? (e.Kind == "sqlite" ? "" : "?");
            if (e.Manifest is null) { string n = System.IO.Path.GetFileNameWithoutExtension(e.Path); int i = n.IndexOf("-", 18 < n.Length ? 18 : n.Length - 1, StringComparison.Ordinal); if (e.Kind == "zip" && i > 0) reason = n[(i + 1)..]; }
            long recipes = e.Manifest?.Rows.GetValueOrDefault("recipe_forms") ?? 0, batches = e.Manifest?.Rows.GetValueOrDefault("live_batches") ?? 0;
            return new Row(e.Path, e.CreatedLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), Reason(reason), Size(e.Bytes), e.Manifest is null ? "—" : e.Manifest.SchemaVersion.ToString(CultureInfo.InvariantCulture),
                e.Manifest is null ? (e.Kind == "sqlite" ? "نسخة قديمة (.sqlite)" : "غير مقروءة") : $"وصفات {recipes} · طلبيات {batches} · {e.Manifest.Rows.Values.Sum():N0} صف", e.Kind, System.IO.Path.GetFileName(e.Path));
        }).ToList();
        if (list.Count == 0) { _status.Text = "⚠ لا توجد أي نسخة احتياطية بعد — اضغط «نسخة احتياطية الآن»."; _status.Foreground = Ui.F(B("#B03A3F")); }
        else
        {
            var age = DateTime.Now - list[0].CreatedLocal; string txt = age.TotalMinutes < 2 ? "قبل لحظات" : age.TotalHours < 1 ? $"قبل {(int)age.TotalMinutes} دقيقة" : age.TotalDays < 1 ? $"قبل {(int)age.TotalHours} ساعة" : $"قبل {(int)age.TotalDays} يوم";
            _status.Text = $"آخر نسخة: {txt} — العدد {list.Count} — المجلد: {BackupDir}"; _status.Foreground = Ui.F(B(age.TotalDays > 2 ? "#9A5B00" : "#14803C"));
        }
        string extra = _extraDir();
        _status.Text += extra.Length == 0 ? "\nالنسخة الخارجية: غير مفعّلة (يُنصح بضبط «مجلد نسخ إضافي» على قرص خارجي)" : "\nالنسخة الخارجية: " + extra + (Directory.Exists(extra) ? "" : "  ⚠ المجلد غير متاح الآن");
        var staged = BackupService.StagedState(_dbPath);
        bool decide = staged == BackupService.StagedRestore.NeedsDecision, pend = decide || staged == BackupService.StagedRestore.PendingApproved;
        _pending.Visibility = _btnCancelRestore.Visibility = pend ? Visibility.Visible : Visibility.Collapsed;
        _btnRetry.Visibility = decide ? Visibility.Visible : Visibility.Collapsed;
        if (pend) _pending.Text = decide ? "⚠ استعادة لم تكتمل ولن تُطبَّق من تلقاء نفسها: أعد المحاولة أو ألغها." : "⏳ استعادة معلّقة: ستُطبَّق عند إغلاق البرنامج وفتحه من جديد.";
    }

    private Row? Selected() { if (_grid.SelectedItem is Row r) return r; _msg.Text = "اختر نسخة من القائمة أولاً."; _msg.Foreground = Ui.F(B("#9A5B00")); return null; }

    private async Task NowAsync()
    {
        _msg.Text = "جارٍ أخذ النسخة..."; _msg.Foreground = Ui.F(B("#33414E"));
        try
        {
            var r = await _backupNow("manual");
            if (r is null) { _msg.Text = "تعذّر أخذ النسخة (انظر شريط التنبيه)."; _msg.Foreground = Ui.F(B("#B03A3F")); }
            else { _msg.Text = "✓ تمت النسخة وتم فحصها: " + System.IO.Path.GetFileName(r.File) + (r.ExtraCopy != null ? "\n✓ نُسخت أيضاً إلى: " + r.ExtraCopy : r.ExtraError != null ? "\n⚠ تعذّرت النسخة الخارجية: " + r.ExtraError : ""); _msg.Foreground = Ui.F(B(r.ExtraError != null ? "#9A5B00" : "#14803C")); }
        }
        catch (Exception ex) { _msg.Text = "فشل: " + ex.Message; _msg.Foreground = Ui.F(B("#B03A3F")); }
        Reload();
    }

    private void Verify()
    {
        if (Selected() is not { } s) return;
        var v = BackupService.Verify(s.Path);
        _msg.Text = (v.Ok ? "✓ " : "✗ ") + s.Name + ": " + v.Message; _msg.Foreground = Ui.F(B(v.Ok ? "#14803C" : "#B03A3F"));
    }

    /// <summary>True while a restore is being prepared; the program is not closed under it.</summary>
    public bool Restoring { get; private set; }
    /// <summary>The yes/no question put to the user (title, text); replaced by tests.</summary>
    public Func<string, string, bool> Confirm { get; set; } = (title, text) =>
        MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void Say(string text, string color) { _msg.Text = text; _msg.Foreground = Ui.F(B(color)); }
    private void SetRestoring(bool on) { Restoring = on; _btnRestore.IsEnabled = _btnRetry.IsEnabled = _btnCancelRestore.IsEnabled = !on; }

    private Task RestoreSelectedAsync() => Selected() is { } s ? RestoreAsync(s.Path, s.Name + "\n(" + s.Date + ")") : Task.CompletedTask;
    private Task RetryAsync()
    {
        if (BackupService.StagedSource(_dbPath) is { } source) return RestoreAsync(source, System.IO.Path.GetFileName(source));
        Say("النسخة الأصلية لم تعد موجودة: ألغِ الاستعادة المعلّقة واختر نسخة من القائمة.", "#9A5B00");
        return Task.CompletedTask;
    }

    /// <summary>Verify, ask, take a safety backup, stage. Every wait is an await: the window stays alive and the backup may post to it.</summary>
    private async Task RestoreAsync(string path, string label)   // the file is fixed here, whatever is selected later
    {
        if (Restoring || !MayRestore()) return;
        SetRestoring(true);
        try
        {
            Say("جارٍ التحقق من النسخة الاحتياطية...", "#33414E");
            var v = await Task.Run(() => BackupService.Verify(path));
            if (!v.Ok) { Say("✗ لا يمكن الاستعادة: " + v.Message, "#B03A3F"); return; }
            string busy = _busyReason();
            string warn = busy.Length > 0 ? "\n\n⚠ تنبيه: " + busy + "\nلا تُغلق البرنامج أثناء الإنتاج." : "";
            if (!Confirm("استعادة نسخة احتياطية", "استعادة النسخة:\n" + label + "\n\n• تُؤخذ الآن نسخة كاملة من الحالة الحالية («قبل استعادة») لتتمكن من الرجوع.\n• لا تُستبدل البيانات الآن؛ تُطبَّق عند إغلاق البرنامج وفتحه من جديد.\n• كل ما أُدخل بعد تاريخ هذه النسخة سيختفي من القاعدة الفعّالة (ويبقى في نسخة «قبل استعادة»)." + warn + "\n\nمتابعة؟")) { Say("", "#33414E"); return; }
            Say("جارٍ إنشاء نسخة الأمان...", "#33414E");
            var safety = await _backupNow("before-restore");
            if (safety is null) { Say("✗ أُلغيت الاستعادة: تعذّرت نسخة الأمان قبل الاستعادة.", "#B03A3F"); return; }
            Say("جارٍ تجهيز الاستعادة...", "#33414E");
            await Task.Run(() => BackupService.StageRestore(path, _dbPath));
            Reload(); Say("✓ جُهّزت الاستعادة. أُخذت نسخة أمان: " + System.IO.Path.GetFileName(safety.File), "#14803C");
            SetRestoring(false);
            if (busy.Length == 0 && Confirm("تطبيق الاستعادة", "أغلق البرنامج الآن لتطبيق الاستعادة؟ (افتحه بعد ذلك يدوياً)")) _requestClose();
        }
        catch (Exception ex) { Say("✗ فشل تجهيز الاستعادة: " + ex.Message, "#B03A3F"); }
        finally { SetRestoring(false); }
    }

    private void CancelRestore()
    {
        if (Restoring) return;
        var (ok, message) = BackupService.CancelPendingRestore(_dbPath);
        Reload(); Say((ok ? "✓ " : "✗ ") + message, ok ? "#14803C" : "#B03A3F");
    }

    private void CopyTo()
    {
        if (Selected() is not { } s) return;
        var d = new SaveFileDialog { FileName = s.Name, Filter = "نسخة احتياطية|*.zip;*.sqlite|الكل|*.*", Title = "نسخ النسخة الاحتياطية إلى..." };
        if (d.ShowDialog() != true) return;
        try { File.Copy(s.Path, d.FileName, true); _msg.Text = "✓ نُسخت إلى " + d.FileName; _msg.Foreground = Ui.F(B("#14803C")); }
        catch (Exception ex) { _msg.Text = "✗ فشل النسخ: " + ex.Message; _msg.Foreground = Ui.F(B("#B03A3F")); }
    }

    private void Open()
    {
        try { Directory.CreateDirectory(BackupDir); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = BackupDir, UseShellExecute = true }); }
        catch (Exception ex) { _msg.Text = "تعذّر فتح المجلد: " + ex.Message; _msg.Foreground = Ui.F(B("#B03A3F")); }
    }
}
