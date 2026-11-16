using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Propeton.Infrastructure.Security;

namespace Propeton.Desktop.Views;

/// <summary>Pages that can be granted to a user (derived from the menu, so new pages appear here automatically).</summary>
public static class PageCatalog
{
    public static readonly HashSet<string> AlwaysAllowed = new(StringComparer.Ordinal) { "exit", "about", "placeholder", "appearance" };
    public const string UsersPage = "users";
    public static string Key(string page) { int c = page.IndexOf(':'); return c > 0 ? page[..c] : page; }

    /// <summary>(group title, key, title) — one row per distinct page key.</summary>
    public static IReadOnlyList<(string Group, string Key, string Title)> All()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { UsersPage }; var l = new List<(string, string, string)>();
        foreach (var g in LegacyMenu.Groups)
            foreach (var it in g.Items)
                if (it?.Page is { } p && !AlwaysAllowed.Contains(p) && seen.Add(Key(p))) l.Add((g.Title, Key(p), it.Title));
        foreach (var (t, p) in LegacyMenu.Extras) if (seen.Add(Key(p))) l.Add(("أدوات", Key(p), t));
        return l;
    }
    public static bool Allowed(AppUser? u, string page)
    {
        if (u is null) return false; string k = Key(page);
        if (AlwaysAllowed.Contains(k)) return true;
        if (u.IsAdmin) return true;
        if (k == UsersPage) return false;
        return u.Pages.Contains(k);
    }
}

/// <summary>User administration (administrators only): accounts, per-user page permissions, control right, sign-in log.</summary>
public sealed class UsersView : UserControl
{
    private readonly UserService _svc; private readonly Func<string> _actor; private readonly Action<AppUser> _changed;
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, FontSize = 14, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 28 };
    private readonly DataGrid _log = new() { AutoGenerateColumns = false, IsReadOnly = true, FontSize = 13, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column };
    private readonly TextBox _user = new() { FontSize = 15, FlowDirection = FlowDirection.LeftToRight }, _display = new() { FontSize = 15 };
    private readonly PasswordBox _pw = new() { FontSize = 15 };
    private readonly CheckBox _admin = new() { Content = "مدير (كل الصلاحيات وإدارة المستخدمين)" }, _active = new() { Content = "الحساب فعّال", IsChecked = true }, _control = new() { Content = "يحق له التحكم بالمعدات (بدء/إيقاف الإنتاج وأوامر الـPLC)" };
    private readonly StackPanel _pages = new(); private readonly Dictionary<string, CheckBox> _boxes = new();
    private readonly TextBlock _msg = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 8, 0, 0) };
    private int _editId; // 0 = new user

    public UsersView(UserService svc, Func<string> actor, Action<AppUser> changed)
    {
        _svc = svc; _actor = actor; _changed = changed; FlowDirection = FlowDirection.RightToLeft;
        void Col(DataGrid g, string h, string path, double w = 0) => g.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(path), Width = w > 0 ? new DataGridLength(w) : DataGridLength.Auto });
        Col(_grid, "اسم الدخول", "Username"); Col(_grid, "الاسم", "Shown"); Col(_grid, "الدور", "Role"); Col(_grid, "الحالة", "State"); Col(_grid, "تحكم", "Control"); Col(_grid, "آخر دخول", "Last");
        Col(_log, "الوقت", "At"); Col(_log, "المستخدم", "Username"); Col(_log, "الحدث", "Event"); Col(_log, "تفصيل", "Detail");
        _grid.SelectionChanged += (_, _) => { if (_grid.SelectedItem is UserRow r) Load(r.U); };
        foreach (var grp in PageCatalog.All().GroupBy(x => x.Group))
        {
            _pages.Children.Add(new TextBlock { Text = grp.Key, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 2), Foreground = Ui.F(Brushes.DimGray) });
            foreach (var (_, key, title) in grp) { var cb = new CheckBox { Content = title, Margin = new Thickness(10, 1, 0, 1) }; _boxes[key] = cb; _pages.Children.Add(cb); }
        }
        _admin.Checked += (_, _) => SyncAdmin(); _admin.Unchecked += (_, _) => SyncAdmin();

        var form = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        form.Children.Add(new TextBlock { Text = "بيانات المستخدم", FontSize = 18, FontWeight = FontWeights.Bold });
        void Row(string l, Control c) { form.Children.Add(new TextBlock { Text = l, Margin = new Thickness(0, 6, 0, 2) }); form.Children.Add(c); }
        Row("اسم الدخول", _user); Row("الاسم الظاهر", _display); Row("كلمة المرور (للمستخدم الجديد فقط)", _pw);
        foreach (var c in new[] { _admin, _active, _control }) { c.Margin = new Thickness(0, 6, 0, 0); form.Children.Add(c); }
        form.Children.Add(new TextBlock { Text = "الصفحات المسموحة (غير المحددة تختفي من القائمة عند دخوله)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) });
        var all = new Button { Content = "تحديد الكل", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) }; all.Click += (_, _) => { foreach (var b in _boxes.Values) b.IsChecked = true; };
        var none = new Button { Content = "إلغاء الكل", Padding = new Thickness(10, 3, 10, 3) }; none.Click += (_, _) => { foreach (var b in _boxes.Values) b.IsChecked = false; };
        var qr = new StackPanel { Orientation = Orientation.Horizontal }; qr.Children.Add(all); qr.Children.Add(none); form.Children.Add(qr);
        form.Children.Add(new Border { BorderBrush = Ui.Bd(Brushes.LightGray), BorderThickness = new Thickness(1), Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(6), Child = new ScrollViewer { Height = 230, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _pages } });
        var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        Button B(string t, Action a) { var b = new Button { Content = t, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 6) }; b.Click += (_, _) => { try { a(); } catch (Exception ex) { Say(ex.Message, true); } }; bar.Children.Add(b); return b; }
        B("＋ مستخدم جديد", NewUser); B("حفظ", Save); B("كلمة مرور جديدة", ResetPw); B("حذف", Delete);
        form.Children.Add(bar); form.Children.Add(_msg);

        var left = new DockPanel(); var lt = new TextBlock { Text = "المستخدمون", FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) }; DockPanel.SetDock(lt, Dock.Top); left.Children.Add(lt);
        var logHead = new TextBlock { Text = "سجل الدخول والأحداث (آخر 200)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) }; DockPanel.SetDock(logHead, Dock.Bottom);
        _log.Height = 190; DockPanel.SetDock(_log, Dock.Bottom); left.Children.Add(_log); left.Children.Add(logHead); left.Children.Add(_grid);
        var g2 = new Grid { Margin = new Thickness(18) }; g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(470) });
        Grid.SetColumn(left, 0); Grid.SetColumn(form, 1); g2.Children.Add(left); g2.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        g2.Children.RemoveAt(1); var sv = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetColumn(sv, 1); g2.Children.Add(sv);
        Content = g2;
    }

    private sealed record UserRow(AppUser U)
    {
        public string Username => U.Username; public string Shown => U.Shown; public string Role => U.IsAdmin ? "مدير" : "مستخدم"; public string State => U.IsActive ? "فعّال" : "معطّل";
        public string Control => U.IsAdmin || U.CanControl ? "نعم" : "لا"; public string Last => U.LastLogin is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "—";
    }
    private sealed record LogRow(UserEvent E) { public string At => E.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); public string Username => E.Username; public string Event => E.Event; public string Detail => E.Detail; }

    public void Reload()
    {
        int keep = _editId; _grid.ItemsSource = _svc.List().Select(u => new UserRow(u)).ToList();
        _log.ItemsSource = _svc.Events().Select(e => new LogRow(e)).ToList();
        if (keep > 0) { var r = ((IEnumerable<UserRow>)_grid.ItemsSource).FirstOrDefault(x => x.U.Id == keep); if (r != null) _grid.SelectedItem = r; } else NewUser();
    }
    private void SyncAdmin() { bool a = _admin.IsChecked == true; foreach (var b in _boxes.Values) b.IsEnabled = !a; _control.IsEnabled = !a; }
    private void Say(string t, bool err) { _msg.Text = t; _msg.Foreground = Ui.F(err ? Brushes.OrangeRed : Brushes.SeaGreen); }
    private void NewUser()
    {
        _editId = 0; _user.IsEnabled = true; _user.Clear(); _display.Clear(); _pw.Clear(); _pw.IsEnabled = true; _admin.IsChecked = false; _active.IsChecked = true; _control.IsChecked = false;
        foreach (var b in _boxes.Values) b.IsChecked = false; SyncAdmin(); _grid.SelectedItem = null; _msg.Text = "";
    }
    private void Load(AppUser u)
    {
        _editId = u.Id; _user.Text = u.Username; _user.IsEnabled = false; _display.Text = u.DisplayName; _pw.Clear(); _pw.IsEnabled = false;
        _admin.IsChecked = u.IsAdmin; _active.IsChecked = u.IsActive; _control.IsChecked = u.CanControl;
        foreach (var (k, b) in _boxes) b.IsChecked = u.Pages.Contains(k); SyncAdmin(); _msg.Text = "";
    }
    private string[] Checked() => _boxes.Where(x => x.Value.IsChecked == true).Select(x => x.Key).ToArray();
    private void Save()
    {
        bool admin = _admin.IsChecked == true; string? err;
        if (_editId == 0) err = _svc.Create(_user.Text, _display.Text, _pw.Password, admin, _control.IsChecked == true, Checked(), _actor());
        else err = _svc.Update(_editId, _display.Text, admin, _active.IsChecked == true, _control.IsChecked == true, Checked(), _actor());
        if (err is not null) { Say(err, true); return; }
        string name = _user.Text.Trim(); Say("تم الحفظ. تسري الصلاحيات عند دخول المستخدم في المرة القادمة.", false);
        _editId = 0; Reload();
        var me = _svc.List().FirstOrDefault(u => u.Username.Equals(_actor(), StringComparison.OrdinalIgnoreCase)); if (me != null) _changed(me);
        if (_grid.ItemsSource is IEnumerable<UserRow> rows && rows.FirstOrDefault(r => r.Username.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } sel) _grid.SelectedItem = sel;
    }
    private void ResetPw()
    {
        if (_editId == 0) { Say("اختر مستخدماً من القائمة أولاً", true); return; }
        var w = new PasswordPromptWindow("كلمة مرور جديدة: " + _user.Text) { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() != true) return;
        var err = _svc.ResetPassword(_editId, w.Password, _actor()); if (err is not null) Say(err, true); else { Say("تم تغيير كلمة المرور", false); Reload(); }
    }
    private void Delete()
    {
        if (_editId == 0) { Say("اختر مستخدماً من القائمة أولاً", true); return; }
        if (MessageBox.Show($"حذف المستخدم {_user.Text} نهائياً؟ (سجل أحداثه يبقى)", "حذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var err = _svc.Delete(_editId, _actor()); if (err is not null) { Say(err, true); return; }
        _editId = 0; Reload(); Say("تم الحذف", false);
    }
}
