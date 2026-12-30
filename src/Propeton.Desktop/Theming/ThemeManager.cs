using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Propeton.Desktop.Theming;

/// <summary>Where a colour is used: text, a filled surface, or a line/border. The same authored colour maps differently per role in dark themes.</summary>
public enum Role { Fg, Bg, Bd }

public sealed record ThemePalette(string Key, string Title, string Hint, bool Dark, bool HighContrast, double NeutralHue, double NeutralSat, IReadOnlyDictionary<string, string> Tokens);
public sealed record AccentPreset(string Key, string Title, string Light, string Dark, string LightText, string DarkText);

/// <summary>
/// Central theme engine. Palette tokens live in Application.Resources as SolidColorBrush instances that are MUTATED on a theme change, so every
/// DynamicResource / FindResource holder updates live. Colours authored in code go through <see cref="Ui"/> which maps them per role and keeps
/// the resulting brushes registered, so they follow the theme too. The choice is stored per Windows user (not in the plant database).
/// </summary>
public static class ThemeManager
{
    private static IReadOnlyDictionary<string, string> T(params (string, string)[] kv) => kv.ToDictionary(x => x.Item1, x => x.Item2);

    public static readonly IReadOnlyList<ThemePalette> Themes = new ThemePalette[]
    {
        new("light", ThemeText.ThemeLight, ThemeText.HintLight, false, false, 215, 0.10, T(
            ("PageBg", "#F2F5F9"), ("PanelBg", "#FFFFFF"), ("PanelAlt", "#F6F8FB"), ("PanelBorder", "#D6DEE9"), ("FgMain", "#162234"), ("FgMuted", "#586A80"),
            ("Accent", "#2563EB"), ("AccentFg", "#FFFFFF"), ("AccentText", "#1D4ED8"), ("InputBg", "#FFFFFF"), ("InputBorder", "#B4C0CF"),
            ("ListBg", "#FFFFFF"), ("ListAlt", "#F5F8FC"), ("GridLine", "#E3E9F1"), ("HeaderBg", "#EBF0F7"), ("HeaderFg", "#2E4057"),
            ("MenuBg", "#FFFFFF"), ("MenuFg", "#162234"), ("TopBarBg", "#FFFFFF"), ("BarBg", "#E8EDF4"), ("Sel", "#D9E6FD"), ("SelFg", "#0B1B33"),
            ("Ok", "#15803D"), ("Warn", "#A85A00"), ("Danger", "#C62828"), ("Info", "#1D4ED8"), ("OkBg", "#DCF3E4"), ("WarnBg", "#FFF1CF"), ("DangerBg", "#FBE1E1"))),
        new("dark", ThemeText.ThemeDark, ThemeText.HintDark, true, false, 215, 0.22, T(
            ("PageBg", "#0E131A"), ("PanelBg", "#171E28"), ("PanelAlt", "#1E2733"), ("PanelBorder", "#2C3747"), ("FgMain", "#E7ECF3"), ("FgMuted", "#97A5B8"),
            ("Accent", "#2F6AE6"), ("AccentFg", "#FFFFFF"), ("AccentText", "#79A8FF"), ("InputBg", "#10161E"), ("InputBorder", "#3B485B"),
            ("ListBg", "#121922"), ("ListAlt", "#171F2A"), ("GridLine", "#252F3E"), ("HeaderBg", "#1F2937"), ("HeaderFg", "#C9D4E2"),
            ("MenuBg", "#161D27"), ("MenuFg", "#E7ECF3"), ("TopBarBg", "#121922"), ("BarBg", "#0A0E14"), ("Sel", "#25437A"), ("SelFg", "#FFFFFF"),
            ("Ok", "#4ADE80"), ("Warn", "#FBBF24"), ("Danger", "#F87171"), ("Info", "#79A8FF"), ("OkBg", "#123324"), ("WarnBg", "#3A2D0D"), ("DangerBg", "#3C1A1C"))),
        new("industrial", ThemeText.ThemeIndustrial, ThemeText.HintIndustrial, true, false, 30, 0.07, T(
            ("PageBg", "#1A1C1F"), ("PanelBg", "#25282C"), ("PanelAlt", "#2D3136"), ("PanelBorder", "#3D4248"), ("FgMain", "#EEEDEA"), ("FgMuted", "#A5A6A1"),
            ("Accent", "#E8791C"), ("AccentFg", "#17181A"), ("AccentText", "#FFA24D"), ("InputBg", "#1A1C1F"), ("InputBorder", "#4B5058"),
            ("ListBg", "#202327"), ("ListAlt", "#25282C"), ("GridLine", "#34383D"), ("HeaderBg", "#30343A"), ("HeaderFg", "#E2E0DA"),
            ("MenuBg", "#202327"), ("MenuFg", "#EEEDEA"), ("TopBarBg", "#16181A"), ("BarBg", "#111214"), ("Sel", "#5A3A14"), ("SelFg", "#FFFFFF"),
            ("Ok", "#7BD88F"), ("Warn", "#FFB74D"), ("Danger", "#FF7A6E"), ("Info", "#7FB6FF"), ("OkBg", "#1E3526"), ("WarnBg", "#3F2F12"), ("DangerBg", "#43211F"))),
        new("contrast", ThemeText.ThemeContrast, ThemeText.HintContrast, true, true, 0, 0.0, T(
            ("PageBg", "#000000"), ("PanelBg", "#000000"), ("PanelAlt", "#141414"), ("PanelBorder", "#FFFFFF"), ("FgMain", "#FFFFFF"), ("FgMuted", "#E6E6E6"),
            ("Accent", "#FFD400"), ("AccentFg", "#000000"), ("AccentText", "#FFD400"), ("InputBg", "#000000"), ("InputBorder", "#FFFFFF"),
            ("ListBg", "#000000"), ("ListAlt", "#101010"), ("GridLine", "#8C8C8C"), ("HeaderBg", "#222222"), ("HeaderFg", "#FFFFFF"),
            ("MenuBg", "#000000"), ("MenuFg", "#FFFFFF"), ("TopBarBg", "#000000"), ("BarBg", "#000000"), ("Sel", "#FFD400"), ("SelFg", "#000000"),
            ("Ok", "#33FF99"), ("Warn", "#FFD400"), ("Danger", "#FF6B6B"), ("Info", "#7DB8FF"), ("OkBg", "#003B1F"), ("WarnBg", "#3B3000"), ("DangerBg", "#4A0000"))),
    };

    public static readonly IReadOnlyList<AccentPreset> Accents = new AccentPreset[]
    {
        new("theme", ThemeText.AccentTheme, "", "", "", ""),
        new("blue", ThemeText.AccentBlue, "#2563EB", "#2F6AE6", "#1D4ED8", "#79A8FF"),
        new("teal", ThemeText.AccentTeal, "#0F766E", "#12857C", "#0F766E", "#4FD1C5"),
        new("green", ThemeText.AccentGreen, "#15803D", "#1B8F47", "#15803D", "#5BE08A"),
        new("orange", ThemeText.AccentOrange, "#C2570C", "#E8791C", "#B45309", "#FFA24D"),
        new("purple", ThemeText.AccentPurple, "#7C3AED", "#7C4DEB", "#6D28D9", "#B79BFF"),
    };

    public const string AutoKey = "auto";
    private static readonly string[] TokenNames = { "PageBg", "PanelBg", "PanelAlt", "PanelBorder", "FgMain", "FgMuted", "Accent", "AccentFg", "AccentText", "InputBg", "InputBorder", "ListBg", "ListAlt", "GridLine", "HeaderBg", "HeaderFg", "MenuBg", "MenuFg", "TopBarBg", "BarBg", "Sel", "SelFg", "Ok", "Warn", "Danger", "Info", "OkBg", "WarnBg", "DangerBg" };
    private static readonly Dictionary<string, SolidColorBrush> Tokens = new();
    private static readonly Dictionary<(Color, Role, double), SolidColorBrush> Cache = new();
    // "Is this one of ours?" without keeping it alive: a replaced theme brush goes once nothing draws with it.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Brush, object> Owned = new();
    // WPF freezes whatever sits in the application resources, so a token there is replaced, never recoloured. Code gets these instead.
    private static readonly Dictionary<string, SolidColorBrush> Followers = new();
    internal static Brush Follow(string name)
    {
        if (!Followers.TryGetValue(name, out var b)) { b = new SolidColorBrush(((SolidColorBrush)Application.Current.Resources[name]).Color); Followers[name] = b; Owned.AddOrUpdate(b, b); }
        return b;
    }
    private static bool _installed;

    /// <summary>Stored choice: theme key (or "auto") and accent key.</summary>
    public static string Choice { get; private set; } = AutoKey;
    public static string AccentKey { get; private set; } = "theme";
    public static ThemePalette Current { get; private set; } = Themes[0];
    public static event Action? Changed;

    private static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PropetonNext", "ui.json");

    /// <summary>Call once, before the first window is created.</summary>
    public static void Install(Application app)
    {
        if (_installed) return; _installed = true;
        foreach (var n in TokenNames) { var b = new SolidColorBrush(Colors.Magenta); Tokens[n] = b; Owned.AddOrUpdate(b, b); app.Resources[n] = b; }
        BindAliases(app);
        // every Window (including subclasses such as LoginWindow) gets the themed background/text unless it sets its own
        static void Skin(object s, EventArgs e)
        {
            if (s is not Window w) return;
            if (w.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue) w.SetResourceReference(Control.BackgroundProperty, "PageBg");
            if (w.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue) w.SetResourceReference(Control.ForegroundProperty, "FgMain");
        }
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, e) => Skin(s, e)));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Theming/Controls.xaml", UriKind.Relative) });
        Load();
        Apply(Choice, AccentKey, false);
        try { SystemEvents.UserPreferenceChanged += (_, e) => { if (Choice == AutoKey && e.Category == UserPreferenceCategory.General) app.Dispatcher.BeginInvoke(() => Apply(Choice, AccentKey, false)); }; } catch { }
    }
    private static void BindAliases(Application app)
    {
        app.Resources["ListMint"] = Tokens["ListBg"]; app.Resources["XpBlue"] = Tokens["Accent"];   // legacy names used by older XAML
        Sys(app, SystemColors.HighlightBrushKey, "Sel"); Sys(app, SystemColors.HighlightTextBrushKey, "SelFg");
        Sys(app, SystemColors.InactiveSelectionHighlightBrushKey, "Sel"); Sys(app, SystemColors.InactiveSelectionHighlightTextBrushKey, "SelFg");
        Sys(app, SystemColors.WindowBrushKey, "InputBg"); Sys(app, SystemColors.WindowTextBrushKey, "FgMain");
        Sys(app, SystemColors.ControlBrushKey, "PanelBg"); Sys(app, SystemColors.ControlTextBrushKey, "FgMain");
        Sys(app, SystemColors.ControlLightBrushKey, "PanelAlt"); Sys(app, SystemColors.ControlLightLightBrushKey, "PanelBg");
        Sys(app, SystemColors.ControlDarkBrushKey, "PanelBorder"); Sys(app, SystemColors.ControlDarkDarkBrushKey, "FgMuted");
        Sys(app, SystemColors.GrayTextBrushKey, "FgMuted"); Sys(app, SystemColors.MenuBrushKey, "MenuBg"); Sys(app, SystemColors.MenuTextBrushKey, "MenuFg");
        Sys(app, SystemColors.InfoBrushKey, "PanelBg"); Sys(app, SystemColors.InfoTextBrushKey, "FgMain");
    }
    private static void Sys(Application app, ResourceKey key, string token) => app.Resources[key] = Tokens[token];

    private static void Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                using var d = JsonDocument.Parse(File.ReadAllText(SettingsFile));
                if (d.RootElement.TryGetProperty("theme", out var t) && t.GetString() is { } tk && (tk == AutoKey || Themes.Any(x => x.Key == tk))) Choice = tk;
                if (d.RootElement.TryGetProperty("accent", out var a) && a.GetString() is { } ak && Accents.Any(x => x.Key == ak)) AccentKey = ak;
            }
        }
        catch { /* a broken preference file must never stop the plant program */ }
#if DEBUG
        if (Environment.GetEnvironmentVariable("PROPETON_THEME") is { Length: > 0 } env) { var p = env.Split(':'); Choice = p[0]; if (p.Length > 1) AccentKey = p[1]; }
#endif
    }
    private static void Save()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!); File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new { theme = Choice, accent = AccentKey })); } catch { }
    }

    public static bool WindowsPrefersDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v == 0; } catch { return false; }
    }
    public static ThemePalette Resolve(string choice) => choice == AutoKey ? Themes.First(x => x.Key == (WindowsPrefersDark() ? "dark" : "light")) : Themes.FirstOrDefault(x => x.Key == choice) ?? Themes[0];

    public static void Apply(string choice, string accentKey, bool save = true)
    {
        Choice = choice; AccentKey = Accents.Any(x => x.Key == accentKey) ? accentKey : "theme";
        var pal = Resolve(choice); Current = pal;
        var acc = Accents.First(x => x.Key == AccentKey);
        var app = Application.Current;
        foreach (var n in TokenNames)
        {
            var hex = pal.Tokens[n];
            if (!pal.HighContrast && AccentKey != "theme")
            {
                // an explicitly chosen accent replaces the theme's own accent colour (high contrast always keeps its yellow)
                if (n == "Accent") hex = pal.Dark ? acc.Dark : acc.Light;
                else if (n == "AccentText") hex = pal.Dark ? acc.DarkText : acc.LightText;
                else if (n == "Sel") hex = pal.Dark ? Mix(pal.Tokens["PanelBg"], acc.Dark, 0.45) : Mix("#FFFFFF", acc.Light, 0.16);
                else if (n == "AccentFg") hex = "#FFFFFF";
            }
            var nb = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); Owned.AddOrUpdate(nb, nb); Tokens[n] = nb; app.Resources[n] = nb;
        }
        BindAliases(app);
        foreach (var f in Followers) f.Value.Color = Tokens[f.Key].Color;
        foreach (var kv in Cache) kv.Value.Color = Map(kv.Key.Item1, kv.Key.Item2, pal);
        if (save) Save();
        Changed?.Invoke();
    }

    private static string Mix(string a, string b, double t)
    {
        var ca = (Color)ColorConverter.ConvertFromString(a); var cb = (Color)ColorConverter.ConvertFromString(b);
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return $"#{M(ca.R, cb.R):X2}{M(ca.G, cb.G):X2}{M(ca.B, cb.B):X2}";
    }

    // ---------- colour mapping for colours authored in code (all written for the light theme) ----------
    internal static Brush Themed(Brush? b, Role role)
    {
        if (b is not SolidColorBrush s || Owned.TryGetValue(s, out _) || s.Color.A == 0) return b!;
        var key = (s.Color, role, s.Opacity);
        if (!Cache.TryGetValue(key, out var tb)) { tb = new SolidColorBrush(Map(s.Color, role, Current)); if (s.Opacity != 1) tb.Opacity = s.Opacity; Cache[key] = tb; Owned.AddOrUpdate(tb, tb); }
        return tb;
    }
    public static Color Map(Color c, Role role) => Map(c, role, Current);
    public static Color Map(Color c, Role role, ThemePalette t)
    {
        if (!t.Dark) return c;
        Hsl(c, out double h, out double s, out double l);
        if (t.HighContrast)
        {
            switch (role)
            {
                case Role.Bd: return Color.FromArgb(c.A, 255, 255, 255);
                case Role.Bg:
                    if (l >= 0.78 || s < 0.25 && l < 0.30) return Color.FromArgb(c.A, 0, 0, 0);   // mid greys (pipes, belts, steel) stay visible on black
                    if (l >= 0.55) return c;                           // vivid lamps / status colours stay
                    return FromHsl(c.A, h, s, Math.Min(l, 0.34));      // saturated button fills stay dark enough for white text
                default:
                    if (l >= 0.9 || s < 0.25) return Color.FromArgb(c.A, 255, 255, 255);
                    return FromHsl(c.A, h, 1.0, 0.70);
            }
        }
        double nh = h, ns = s, nl = l; bool neutral = s < 0.22;
        switch (role)
        {
            case Role.Bg:
                if (l >= 0.78) { nl = 0.09 + (1 - l) * 0.62; if (neutral) { nh = t.NeutralHue; ns = t.NeutralSat; } else ns = s * 0.55; }
                else if (neutral && l >= 0.5) { nl = 0.30; nh = t.NeutralHue; ns = t.NeutralSat; }
                break;
            case Role.Fg:
                if (l >= 0.9) break;
                if (neutral) { if (l < 0.55) { nl = 0.93 - l * 0.35; nh = t.NeutralHue; ns = Math.Min(0.25, t.NeutralSat + 0.05); } else nl = Math.Max(l, 0.62); }
                else if (l < 0.72) { nl = Math.Clamp(0.62 + (0.5 - l) * 0.25, 0.58, 0.76); ns = Math.Min(s, 0.85); }
                break;
            default:
                if (l >= 0.6) { nl = 0.27; ns = s * 0.4; if (neutral) { nh = t.NeutralHue; ns = t.NeutralSat; } }
                else if (l < 0.25) nl = 0.32;
                break;
        }
        return FromHsl(c.A, nh, ns, nl);
    }

    public static double Contrast(Color a, Color b)
    {
        static double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static double Lum(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        double l1 = Lum(a), l2 = Lum(b); if (l1 < l2) (l1, l2) = (l2, l1); return (l1 + 0.05) / (l2 + 0.05);
    }
    public static Color Token(ThemePalette t, string name) => (Color)ColorConverter.ConvertFromString(t.Tokens[name]);

    private static void Hsl(Color c, out double h, out double s, out double l)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)); l = (mx + mn) / 2; h = 0; s = 0;
        if (mx == mn) return;
        double d = mx - mn; s = l > 0.5 ? d / (2 - mx - mn) : d / (mx + mn);
        h = mx == r ? (g - b) / d + (g < b ? 6 : 0) : mx == g ? (b - r) / d + 2 : (r - g) / d + 4; h *= 60;
    }
    private static Color FromHsl(byte a, double h, double s, double l)
    {
        s = Math.Clamp(s, 0, 1); l = Math.Clamp(l, 0, 1); h = ((h % 360) + 360) % 360;
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        static double Hue(double p, double q, double t) { if (t < 0) t += 1; if (t > 1) t -= 1; return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p; }
        double r = s == 0 ? l : Hue(p, q, h / 360 + 1.0 / 3), g = s == 0 ? l : Hue(p, q, h / 360), b = s == 0 ? l : Hue(p, q, h / 360 - 1.0 / 3);
        return Color.FromArgb(a, (byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }
}

/// <summary>Wrappers used where code assigns colours: <c>Foreground = Ui.F(brush)</c>, <c>Background = Ui.Bg(brush)</c>, <c>BorderBrush = Ui.Bd(brush)</c>.</summary>
public static class Ui
{
    public static Brush F(Brush? b) => ThemeManager.Themed(b, Role.Fg);
    public static Brush Bg(Brush? b) => ThemeManager.Themed(b, Role.Bg);
    public static Brush Bd(Brush? b) => ThemeManager.Themed(b, Role.Bd);
    /// <summary>A theme token as a live brush (follows theme changes).</summary>
    public static Brush Tok(string name) => ThemeManager.Follow(name);
}
