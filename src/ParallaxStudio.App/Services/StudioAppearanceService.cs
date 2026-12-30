using System.Windows;
using System.Windows.Media;
using ParallaxStudio.App.Common;

namespace ParallaxStudio.App.Services;

public static class StudioAppearanceService
{
    public static StudioMotionPreferences Motion { get; } = new();

    static StudioAppearanceService()
    {
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or null or "")) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess()) Motion.RefreshSystemPreference();
            else dispatcher.BeginInvoke(new Action(Motion.RefreshSystemPreference));
        };
    }

    public static void ApplyMotion(bool reduceMotion) => Motion.SetPreference(reduceMotion);
    public static IReadOnlyList<string> Themes { get; } =
    [
        "Dark Monochrome", "OLED Black", "Graphite", "Midnight Indigo", "Obsidian Gold", "Aurora Pulse"
    ];

    public static IReadOnlyList<string> TypographyProfiles { get; } = ["Cadence", "Precision", "Clear"];
    public static IReadOnlyList<string> TextSizes { get; } = ["Standard", "Large", "Extra Large"];

    public static IReadOnlyList<string> InterfaceDensities { get; } = ["Comfortable", "Compact"];

    // Text sizes at Standard. Typography.xaml holds the same values for the time before settings load.
    private static readonly (string Key, double Size)[] TextTokens =
    [
        ("StudioFontCaption", 12), ("StudioFontBody", 13), ("StudioFontEmphasis", 14), ("StudioFontTitle", 16),
        ("StudioFontHeading", 20), ("StudioFontHeadline", 24), ("StudioFontDisplay", 28),
        ("StudioLineBody", 19), ("StudioLineHeadline", 32), ("StudioPlotMaxHeight", 76), ("StudioTitleMaxHeight", 81)
    ];

    /// <summary>Raised after a theme, typeface, text size or density change has been applied.</summary>
    public static event Action? Changed;

    private static bool _compact;
    private static double _textScale = 1;

    public static string NormalizeTextSize(string? value) => value is not null && TextSizes.Contains(value) ? value : "Standard";

    // The sidebar follows both density and text size, so that larger labels still fit beside each other.
    private static void ApplySidebarWidth()
    {
        var resources = Application.Current.Resources;
        resources["StudioTextScale"] = _textScale;
        resources["StudioSidebarWidth"] = Math.Round((_compact ? 372 : 392) * (1 + (_textScale - 1) * 0.8));
        resources["StudioSettingsWidth"] = Math.Round((_compact ? 460 : 480) * (1 + (_textScale - 1) * 0.6));
        Changed?.Invoke();
    }

    public static void ApplyDensity(string? density)
    {
        var compact = _compact = density == "Compact";
        var resources = Application.Current.Resources;
        ApplySidebarWidth();
        resources["StudioSidebarItemPadding"] = compact ? new Thickness(12, 9, 12, 9) : new Thickness(14, 12, 14, 12);
        resources["StudioTransportPadding"] = compact ? new Thickness(10, 6, 10, 6) : new Thickness(14, 12, 14, 12);
        resources["StudioIconButtonSize"] = compact ? 36d : 42d;
        resources["StudioPlayButtonWidth"] = compact ? 54d : 62d;
        resources["StudioPlayButtonHeight"] = compact ? 42d : 48d;
    }
    public static void ApplyTheme(string? name)
    {
        var file = name switch
        {
            "OLED Black" => "OLEDBlack.xaml",
            "Graphite" => "Graphite.xaml",
            "Midnight Indigo" => "MidnightIndigo.xaml",
            "Obsidian Gold" => "ObsidianGold.xaml",
            "Aurora Pulse" => "AuroraPulse.xaml",
            _ => "DarkMonochrome.xaml"
        };

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var current = dictionaries.FirstOrDefault(d =>
        {
            var source = d.Source?.OriginalString;
            return source is not null
                && (source.StartsWith("Themes/", StringComparison.Ordinal)
                    || source.StartsWith("pack://application:,,,/ParallaxStudio.App;component/Themes/", StringComparison.Ordinal))
                && !source.EndsWith("Themes/Typography.xaml", StringComparison.Ordinal)
                && !source.EndsWith("Themes/Controls.xaml", StringComparison.Ordinal);
        });
        var replacement = new ResourceDictionary { Source = new Uri($"pack://application:,,,/ParallaxStudio.App;component/Themes/{file}", UriKind.Absolute) };
        if (current is null) dictionaries.Insert(0, replacement);
        else dictionaries[dictionaries.IndexOf(current)] = replacement;
        Changed?.Invoke();
    }

    public static void ApplyTypography(string? profile, string? textSize)
    {
        var (body, display) = profile switch
        {
            "Precision" => ("Bahnschrift, Segoe UI", "Bahnschrift SemiBold, Segoe UI"),
            "Clear" => ("Segoe UI", "Segoe UI Semibold"),
            _ => ("Segoe UI Variable Text, Segoe UI", "Segoe UI Variable Display, Segoe UI")
        };
        var resources = Application.Current.Resources;
        resources["StudioFontFamily"] = new FontFamily(body);
        resources["StudioDisplayFontFamily"] = new FontFamily(display);
        _textScale = NormalizeTextSize(textSize) switch
        {
            "Large" => 1.12,
            "Extra Large" => 1.25,
            _ => 1.0
        };
        // Half units keep the steps even; whole sizes stay exact at Standard.
        foreach (var (key, size) in TextTokens) resources[key] = Math.Round(size * _textScale * 2, MidpointRounding.AwayFromZero) / 2;
        ApplySidebarWidth();
    }
}

// Shared by templates regardless of their item DataContext, including floating controls.
public sealed class StudioMotionPreferences : ObservableObject
{
    private bool _requestedReduceMotion;
    private bool _reduceMotion = !SystemParameters.ClientAreaAnimation;

    public bool ReduceMotion => _reduceMotion;

    internal void SetPreference(bool reduceMotion)
    {
        _requestedReduceMotion = reduceMotion;
        RefreshSystemPreference();
    }

    internal void RefreshSystemPreference() =>
        SetProperty(ref _reduceMotion, _requestedReduceMotion || !SystemParameters.ClientAreaAnimation, nameof(ReduceMotion));
}
