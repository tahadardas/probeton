using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Propeton.Infrastructure.Database;

namespace Propeton.Desktop.Views;

/// <summary>Multi-select cement-silo configuration. Actual screw outputs are still owned by the PLC recipe sequence.</summary>
public sealed class SiloSelectView : UserControl
{
    private readonly SqlitePlantStore _store; private readonly Border[] _cards = new Border[4]; private readonly TextBlock _status = new();
    public event Action? Changed;
    /// <summary>Open the change-silo window (acts on the PLC while cement is being weighed).</summary>
    public event Action? SwitchRequested;
    public SiloSelectView(SqlitePlantStore store)
    {
        _store = store; FlowDirection = FlowDirection.RightToLeft;
        var root = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Center };
        root.Children.Add(new TextBlock { Text = "اختيار سايلو السمنت", FontSize = 27, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock { Text = "يمكن اختيار سايلو واحد أو عدة سيلوهات. هذا يحدد السيلوهات المسموح استخدامها في الوصفة؛ السحب الفعلي وترتيبه يقرره PLC من أوزان الإسمنت في الوصفة وتشابكاته.", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.FindResource("FgMuted"), Margin = new Thickness(0, 0, 0, 12) });
        var row = new UniformGrid { Rows = 1 };
        for (int i = 0; i < 4; i++)
        {
            int silo = i + 1; var sp = new StackPanel { Margin = new Thickness(6) };
            sp.Children.Add(new TextBlock { Text = "سايلو " + silo, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 17 });
            sp.Children.Add(new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Propeton.Next;component/Assets/silosys.png")), Height = 110, Margin = new Thickness(0, 6, 0, 6) });
            var mode = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, Foreground = Ui.F(Brushes.IndianRed), Tag = "mode" }; sp.Children.Add(mode);
            var b = new Border { Child = sp, BorderThickness = new Thickness(2), BorderBrush = Ui.Bd(Brushes.Gray), CornerRadius = new CornerRadius(4), Cursor = System.Windows.Input.Cursors.Hand, Background = Brushes.Transparent };
            b.MouseLeftButtonUp += (_, _) => { var current = _store.GetSiloSlots().Single(s => s.Silo == silo); _store.SetSiloSelected(silo, !current.Selected); Refresh(); Changed?.Invoke(); }; _cards[i] = b; row.Children.Add(b);
        }
        root.Children.Add(row);
        var now = new Button { Content = "تحويل السحب الآن (أثناء الخلطة)…", FontSize = 18, Padding = new Thickness(20, 8, 20, 8), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        now.Click += (_, _) => SwitchRequested?.Invoke(); root.Children.Add(now);
        root.Children.Add(new TextBlock { Text = "الحالة في شاشة الإنتاج: رمادي = غير مختار، أزرق = مختار وجاهز، أخضر نابض = خرج السايلو يعمل فعلياً من PLC.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), Foreground = Ui.F(Brushes.DarkSlateGray) });
        _status.Margin = new Thickness(0, 8, 0, 0); root.Children.Add(_status); Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Refresh();
    }
    public void Refresh()
    {
        var slots = _store.GetSiloSlots();
        for (int i = 0; i < 4; i++)
        {
            bool selected = slots[i].Selected;
            _cards[i].BorderBrush = Ui.Bd(selected ? Brushes.DodgerBlue : Brushes.Gray); _cards[i].Background = Ui.Bg(selected ? new SolidColorBrush(Color.FromArgb(50, 30, 144, 255)) : Brushes.Transparent);
            _cards[i].Opacity = selected ? 1 : .55;
            if (((StackPanel)_cards[i].Child).Children[2] is TextBlock t) t.Text = slots[i].Mode;
        }
        var picked = slots.Where(s => s.Selected).Select(s => s.Silo).ToArray();
        _status.Text = picked.Length == 0 ? "لم يُختر أي سايلو — سيُمنع بدء وصفة تحتوي إسمنتاً." : "السيلوهات المختارة: " + string.Join("، ", picked.Select(x => "سايلو " + x));
        _status.Foreground = Ui.F(picked.Length == 0 ? Brushes.OrangeRed : Brushes.DarkGreen);
    }
}
