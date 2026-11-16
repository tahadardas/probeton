using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Propeton.Desktop.Views;

/// <summary>Appearance page: theme cards (each drawn in its own palette), accent colours and a live preview made of the real controls.</summary>
public sealed class AppearanceView : UserControl
{
    private readonly StackPanel _root = new() { Margin = new Thickness(2) };
    public AppearanceView()
    {
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _root };
        Build();
        ThemeManager.Changed += () => Dispatcher.BeginInvoke(new Action(Build));
    }

    private static SolidColorBrush Hx(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    private static string AccentOf(ThemePalette p)
    {
        if (p.HighContrast || ThemeManager.AccentKey == "theme") return p.Tokens["Accent"];
        var a = ThemeManager.Accents.First(x => x.Key == ThemeManager.AccentKey); return p.Dark ? a.Dark : a.Light;
    }

    private void Build()
    {
        _root.Children.Clear();
        _root.Children.Add(new TextBlock { Text = ThemeText.PageTitle, FontSize = 26, FontWeight = FontWeights.Bold });
        _root.Children.Add(new TextBlock { Text = ThemeText.PageSubtitle, Foreground = Ui.Tok("FgMuted"), FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 18) });

        _root.Children.Add(Section(ThemeText.ThemeSection));
        var cards = new WrapPanel { Margin = new Thickness(0, 6, 0, 8) };
        cards.Children.Add(Card(ThemeManager.AutoKey, ThemeText.ThemeAuto, ThemeText.HintAuto, null));
        foreach (var p in ThemeManager.Themes) cards.Children.Add(Card(p.Key, p.Title, p.Hint, p));
        _root.Children.Add(cards);

        _root.Children.Add(Section(ThemeText.AccentSection));
        var acc = new WrapPanel { Margin = new Thickness(0, 6, 0, 8) };
        foreach (var a in ThemeManager.Accents) acc.Children.Add(AccentPill(a));
        _root.Children.Add(acc);
        if (ThemeManager.Current.HighContrast) _root.Children.Add(new TextBlock { Text = ThemeText.HintContrast, Foreground = Ui.Tok("FgMuted"), FontSize = 12.5, Margin = new Thickness(2, 0, 0, 6) });

        _root.Children.Add(Section(ThemeText.PreviewSection));
        _root.Children.Add(Preview());
        _root.Children.Add(new TextBlock { Text = ThemeText.FontScaleNote, Foreground = Ui.Tok("FgMuted"), FontSize = 12.5, Margin = new Thickness(2, 12, 0, 24), TextWrapping = TextWrapping.Wrap });
    }

    private static TextBlock Section(string t) => new() { Text = t, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0), Foreground = Ui.Tok("AccentText") };

    private Border Card(string key, string title, string hint, ThemePalette? pal)
    {
        bool selected = ThemeManager.Choice == key;
        var bd = new Border
        {
            Width = 236, Margin = new Thickness(0, 0, 14, 14), CornerRadius = new CornerRadius(14), Padding = new Thickness(12), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(selected ? 3 : 1), Background = Ui.Tok("PanelBg"), BorderBrush = selected ? Ui.Tok("Accent") : Ui.Tok("PanelBorder"),
            Effect = selected ? null : (System.Windows.Media.Effects.Effect)Application.Current.Resources["CardShadow"],
        };
        var st = new StackPanel();
        if (pal != null) st.Children.Add(Mini(pal, 208));
        else
        {
            var two = new Grid { Height = 84 }; two.ColumnDefinitions.Add(new ColumnDefinition()); two.ColumnDefinitions.Add(new ColumnDefinition());
            var l = Mini(ThemeManager.Themes.First(x => x.Key == "light"), 100); var d = Mini(ThemeManager.Themes.First(x => x.Key == "dark"), 100); Grid.SetColumn(d, 1);
            l.HorizontalAlignment = HorizontalAlignment.Left; d.HorizontalAlignment = HorizontalAlignment.Right; two.Children.Add(l); two.Children.Add(d); st.Children.Add(two);
        }
        var head = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
        if (selected) { var chip = new Border { Background = Ui.Tok("Accent"), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = "✓ " + ThemeText.Current, Foreground = Ui.Tok("AccentFg"), FontSize = 11.5, FontWeight = FontWeights.SemiBold } }; DockPanel.SetDock(chip, Dock.Right); head.Children.Add(chip); }
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold, FontSize = 15, TextWrapping = TextWrapping.Wrap });
        st.Children.Add(head);
        st.Children.Add(new TextBlock { Text = hint, FontSize = 12.5, Foreground = Ui.Tok("FgMuted"), TextWrapping = TextWrapping.Wrap });
        bd.Child = st; bd.MouseLeftButtonUp += (_, _) => ThemeManager.Apply(key, ThemeManager.AccentKey);
        return bd;
    }

    /// <summary>A small picture of the application drawn with the palette's own colours (independent of the active theme).</summary>
    private static Border Mini(ThemePalette p, double w)
    {
        SolidColorBrush T(string n) => Hx(p.Tokens[n]);
        var accent = Hx(AccentOf(p));
        var root = new Border { Width = w, Height = 84, CornerRadius = new CornerRadius(8), Background = T("PageBg"), BorderBrush = T("PanelBorder"), BorderThickness = new Thickness(1), ClipToBounds = true };
        var g = new Grid(); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(17) }); g.RowDefinitions.Add(new RowDefinition());
        var top = new Border { Background = T("TopBarBg"), BorderBrush = T("PanelBorder"), BorderThickness = new Thickness(0, 0, 0, 1) };
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        topRow.Children.Add(new Rectangle { Width = 10, Height = 8, RadiusX = 2, RadiusY = 2, Fill = accent }); topRow.Children.Add(new Rectangle { Width = 22, Height = 4, RadiusX = 2, RadiusY = 2, Fill = T("FgMuted"), Margin = new Thickness(5, 0, 0, 0) });
        top.Child = topRow; g.Children.Add(top);
        var card = new Border { Margin = new Thickness(7), CornerRadius = new CornerRadius(5), Background = T("PanelBg"), BorderBrush = T("PanelBorder"), BorderThickness = new Thickness(1), Padding = new Thickness(6, 5, 6, 5) };
        var s = new StackPanel { FlowDirection = FlowDirection.LeftToRight };
        s.Children.Add(new Rectangle { Width = Math.Max(30, w * 0.38), Height = 5, RadiusX = 2, RadiusY = 2, Fill = T("FgMain"), HorizontalAlignment = HorizontalAlignment.Left });
        s.Children.Add(new Rectangle { Width = Math.Max(22, w * 0.26), Height = 4, RadiusX = 2, RadiusY = 2, Fill = T("FgMuted"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 6) });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Rectangle { Width = 30, Height = 11, RadiusX = 4, RadiusY = 4, Fill = accent });
        foreach (var n in new[] { "Ok", "Warn", "Danger" }) row.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = T(n), Margin = new Thickness(5, 2, 0, 0) });
        s.Children.Add(row); card.Child = s; Grid.SetRow(card, 1); g.Children.Add(card);
        root.Child = g; return root;
    }

    private Border AccentPill(AccentPreset a)
    {
        bool selected = ThemeManager.AccentKey == a.Key; var cur = ThemeManager.Current;
        string hex = a.Key == "theme" ? cur.Tokens["Accent"] : cur.Dark ? a.Dark : a.Light;
        var pill = new Border
        {
            Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10, 7, 14, 7), CornerRadius = new CornerRadius(20), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(selected ? 2.5 : 1), BorderBrush = selected ? Ui.Tok("Accent") : Ui.Tok("PanelBorder"), Background = Ui.Tok("PanelBg"),
            IsEnabled = !cur.HighContrast, Opacity = cur.HighContrast ? 0.5 : 1,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Ellipse { Width = 22, Height = 22, Fill = Hx(hex), Stroke = Ui.Tok("InputBorder"), StrokeThickness = 1, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(new TextBlock { Text = a.Title, VerticalAlignment = VerticalAlignment.Center, FontSize = 14, FontWeight = selected ? FontWeights.Bold : FontWeights.Normal });
        pill.Child = row; pill.MouseLeftButtonUp += (_, _) => ThemeManager.Apply(ThemeManager.Choice, a.Key);
        return pill;
    }

    private sealed record Row(string Name, string Value, string State);
    private static Border Pill(string text, string fg, string bg) => new()
    {
        Background = Ui.Tok(bg), CornerRadius = new CornerRadius(13), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0),
        Child = new TextBlock { Text = text, Foreground = Ui.Tok(fg), FontWeight = FontWeights.SemiBold, FontSize = 13 },
    };
    private Border Preview()
    {
        var box = new Border { Background = Ui.Tok("PanelBg"), BorderBrush = Ui.Tok("PanelBorder"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(18), Margin = new Thickness(0, 6, 0, 0), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = ThemeText.PreviewSample, FontSize = 16, FontWeight = FontWeights.SemiBold });
        s.Children.Add(new TextBlock { Text = ThemeText.PreviewMuted, Foreground = Ui.Tok("FgMuted"), Margin = new Thickness(0, 2, 0, 12) });
        var r1 = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        r1.Children.Add(new Button { Content = ThemeText.PreviewButton });
        r1.Children.Add(new Button { Content = ThemeText.PreviewGhost, Style = (Style)Application.Current.Resources["GhostButton"] });
        r1.Children.Add(new Border { Width = 10 });
        r1.Children.Add(Pill(ThemeText.PreviewOk, "Ok", "OkBg")); r1.Children.Add(Pill(ThemeText.PreviewWarn, "Warn", "WarnBg")); r1.Children.Add(Pill(ThemeText.PreviewDanger, "Danger", "DangerBg"));
        s.Children.Add(r1);
        var r2 = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        r2.Children.Add(new TextBox { Text = ThemeText.PreviewInput, Width = 200, Margin = new Thickness(3, 3, 12, 3) });
        var cb = new ComboBox { Width = 170, Margin = new Thickness(3, 3, 12, 3), SelectedIndex = 0 }; foreach (var t in new[] { ThemeText.ThemeLight, ThemeText.ThemeDark, ThemeText.ThemeIndustrial }) cb.Items.Add(t);
        r2.Children.Add(cb); r2.Children.Add(new CheckBox { Content = ThemeText.PreviewCheck, IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) });
        r2.Children.Add(new RadioButton { Content = ThemeText.PreviewSample, IsChecked = true, VerticalAlignment = VerticalAlignment.Center });
        s.Children.Add(r2);
        var grid = new DataGrid { ItemsSource = new[] { new Row("A-100", "12.5", ThemeText.PreviewOk), new Row("B-205", "8.0", ThemeText.PreviewWarn), new Row("C-310", "0.0", ThemeText.PreviewDanger) }, Height = 150, HeadersVisibility = DataGridHeadersVisibility.Column };
        foreach (var (h, b) in new[] { ("ID", "Name"), ("kg", "Value"), ("State", "State") }) grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(b) { Mode = System.Windows.Data.BindingMode.OneWay }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        s.Children.Add(grid);
        box.Child = s; return box;
    }
}
