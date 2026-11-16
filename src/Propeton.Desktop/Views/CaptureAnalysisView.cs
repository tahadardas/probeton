using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.Views;

/// <summary>Offline viewer for serial captures (SerialTap CSV or Portmon log). Reads a file; never touches a port.</summary>
public sealed class CaptureAnalysisView : UserControl
{
    private readonly DataGrid _grid = new(); private readonly TextBox _summary = new(); private readonly TextBlock _status = new(); private CaptureReport? _report;
    public CaptureAnalysisView()
    {
        FlowDirection = FlowDirection.RightToLeft;
        var root = new Grid(); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition());
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock { Text = "تحليل التقاط المنفذ التسلسلي", FontSize = 27, FontWeight = FontWeights.Bold });
        head.Children.Add(new TextBlock { Text = "حمّل ملف CSV من أداة ProbetonSerialTap (tools\\serial-tap) أو سجل Portmon. التحليل بلا اتصال بأي منفذ. هذا ما سيثبت أو ينفي أن البرنامج القديم يستخدم Host Link وأي عناوين يقرؤها/يكتبها.", Foreground = (Brush)Application.Current.FindResource("FgMuted"), TextWrapping = TextWrapping.Wrap });
        var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        bar.Children.Add(Btn("📂 فتح ملف التقاط…", Open)); bar.Children.Add(Btn("📝 حفظ التقرير (.md)", () => Save("md"))); bar.Children.Add(Btn("🧪 حفظ إطارات ذهبية (.json)", () => Save("json")));
        _status.VerticalAlignment = VerticalAlignment.Center; _status.Margin = new Thickness(10, 0, 0, 0); bar.Children.Add(_status); head.Children.Add(bar); root.Children.Add(head);
        var body = new Grid(); Grid.SetRow(body, 1); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) }); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        _grid.AutoGenerateColumns = false; _grid.IsReadOnly = true;
        DataGridTextColumn C(string h, string p, double w, string? f = null) => new() { Header = h, Binding = new Binding(p) { Mode = BindingMode.OneWay, StringFormat = f }, Width = w };
        _grid.Columns.Add(C("الزمن م.ث", "TimeMs", 80, "0")); _grid.Columns.Add(C("الاتجاه", "Direction", 75)); _grid.Columns.Add(C("الإطار", "Frame.Summary", 330)); _grid.Columns.Add(C("FCS", "Frame.FcsOk", 50));
        _grid.Columns.Add(new DataGridTextColumn { Header = "الخام", Binding = new Binding("Frame.Raw") { Mode = BindingMode.OneWay, Converter = new RawConv() }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _summary.IsReadOnly = true; _summary.TextWrapping = TextWrapping.Wrap; _summary.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; _summary.Margin = new Thickness(10, 0, 0, 0); _summary.FontFamily = new FontFamily("Consolas"); _summary.AcceptsReturn = true;
        _summary.Background = (Brush)Application.Current.FindResource("PanelBg"); _summary.Foreground = Ui.F(Brushes.Black); Grid.SetColumn(_summary, 1);
        body.Children.Add(_grid); body.Children.Add(_summary); root.Children.Add(body); Content = root;
        _summary.Text = "لا يوجد ملف محمّل.\n\nلا توجد التقاطات حقيقية حتى الآن، لذلك بوابة القراءة وعناوين الـPLC تبقى فرضية.";
    }
    private sealed class RawConv : IValueConverter
    {
        public object Convert(object v, Type t, object p, System.Globalization.CultureInfo c) => ((string)v).Replace("\r", "\\r");
        public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }
    private static Button Btn(string t, Action a) { var b = new Button { Content = t }; b.Click += (_, _) => a(); return b; }
    private void Open()
    {
        var d = new OpenFileDialog { Filter = "التقاط (CSV/LOG/TXT)|*.csv;*.log;*.txt|الكل|*.*" }; if (d.ShowDialog() != true) return;
        try
        {
            _report = SerialCaptureParser.Parse(System.IO.Path.GetFileName(d.FileName), System.IO.File.ReadAllText(d.FileName, System.Text.Encoding.Latin1));
            _grid.ItemsSource = _report.Frames; _summary.Text = _report.ToMarkdown();
            _status.Text = $"{_report.Frames.Count} إطار · {_report.NonReadCommands.Count()} غير قراءة";
        }
        catch (Exception ex) when (ex is System.IO.IOException or FormatException or ArgumentException) { MessageBox.Show("تعذر قراءة الملف: " + ex.Message); }
    }
    private void Save(string kind)
    {
        if (_report == null) { _status.Text = "حمّل ملفاً أولاً"; return; }
        var d = new SaveFileDialog { FileName = "capture-report." + kind, Filter = kind == "md" ? "Markdown|*.md" : "JSON|*.json" };
        if (d.ShowDialog() == true) System.IO.File.WriteAllText(d.FileName, kind == "md" ? _report.ToMarkdown() : _report.ToGoldenJson(), new System.Text.UTF8Encoding(false));
    }
}
