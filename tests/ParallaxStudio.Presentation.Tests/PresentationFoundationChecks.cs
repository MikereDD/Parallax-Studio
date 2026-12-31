using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ParallaxStudio.App;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.App.Views;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;
using ParallaxStudio.Infrastructure;
using ParallaxStudio.Infrastructure.Persistence;

/// <summary>PX-512 foundation: presentation state, window placement, settings 7, theme meanings and text size.</summary>
internal static partial class ViewModelChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void PresentationStateChecks()
    {
        var state = new PresentationState();
        var shapes = new List<string>();
        state.ShapeChanged += (_, e) => shapes.Add($"{e.Previous}>{e.Current}");
        Require(state is { Layout: PresentationLayout.Immersive, Shape: WindowShape.Normal, IsFullscreen: false }, "Immersive in a normal window is the default");
        state.Layout = PresentationLayout.Basic;
        state.ToggleFullscreen();
        Require(state is { IsFullscreen: true, Layout: PresentationLayout.Basic }, "Fullscreen must not change the layout");
        Require(state.TrySetShape(WindowShape.Mini) && !state.IsFullscreen, "One shape at a time: Mini Player replaces fullscreen");
        Require(state.TrySetShape(WindowShape.Normal) && state.Layout == PresentationLayout.Basic, "Leaving returns to the chosen layout");
        Require(!state.TrySetShape(WindowShape.Normal), "Setting the same shape is not a change");
        Require(string.Join(" ", shapes) == "Normal>Fullscreen Fullscreen>Mini Mini>Normal", $"Each change is announced once: {string.Join(" ", shapes)}");

        foreach (var (text, layout) in new (string?, PresentationLayout)[]
                 { ("Basic", PresentationLayout.Basic), ("Immersive", PresentationLayout.Immersive), (null, PresentationLayout.Immersive), ("7", PresentationLayout.Immersive), ("basic ", PresentationLayout.Immersive) })
            Require(PresentationState.ParseLayout(text) == layout, $"Layout '{text}'");
    }

    public static void WindowPlacementChecks()
    {
        // Two monitors that touch only along part of their height, and one to the left with a negative origin.
        Rect left = new(-2560, -66, 2560, 1552), main = new(0, 0, 1920, 1040), right = new(1920, 600, 1280, 984);
        Rect[] all = [main, left, right];
        var minimum = new Size(1020, 680);
        foreach (var kept in new Rect[] { new(100, 80, 1380, 860), new(-2500, 0, 1380, 860), new(-600, 200, 1380, 860), new(1700, 100, 1380, 860), new(2000, 700, 1100, 700) })
            Require(WindowPlacementPolicy.Restore(kept, all, minimum) == kept, $"A reachable window must stay exactly where it was: {kept}");

        var gap = new Rect(2000, 100, 1100, 700); // inside the desktop's bounding box, on no monitor
        Require(right.Contains(WindowPlacementPolicy.Restore(gap, all, minimum)), "A title bar in a gap between monitors must move to a real one");
        var gone = new Rect(-2500, 100, 1380, 860);
        Require(main.Contains(WindowPlacementPolicy.Restore(gone, [main], minimum)), "A window on a disconnected monitor must move to a visible one");
        var above = new Rect(100, -400, 1380, 860);
        Require(main.Contains(WindowPlacementPolicy.Restore(above, [main], minimum)), "A title bar above the screen cannot be dragged back");
        var huge = WindowPlacementPolicy.Restore(new Rect(5000, 5000, 4000, 3000), [main], minimum);
        Require(huge == main, $"A moved window must fit the work area: {huge}");
        Require(WindowPlacementPolicy.Restore(gone, [], minimum) == gone, "Without monitor information nothing is changed");
    }

    /// <summary>The real settings file, written by the previous version.</summary>
    public static async Task<int> RunSettingsMigrationChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }

        var root = Path.Combine(Path.GetTempPath(), "ParallaxStudio-PX512-Tests-" + Guid.NewGuid().ToString("N")[..8]);
        const string old = """
            { "SchemaVersion": 6, "Volume": 41, "LastOpenDirectory": "D:\\Films", "WindowWidth": 1500, "WindowHeight": 900, "WindowLeft": 12, "WindowTop": 34,
              "IsMaximized": true, "ThemeName": "Obsidian Gold", "TypographyProfile": "Precision", "TextSize": "Large", "ReduceMotion": true, "InterfaceDensity": "Compact",
              "OnlineArtworkEnabled": false, "CacheOnlineArtwork": false, "CinemaAutoExpand": false, "RestoreSidebarWhenPlaybackStops": false, "ShowSidebarWhenPaused": true,
              "ResumePlayback": false, "ResumeMinimumSeconds": 45, "ResumeCompletionThresholdSeconds": 90, "SeekStepSeconds": 30, "RememberVolume": false, "DoubleClickFullscreen": false,
              "FullscreenHideTransport": false, "FullscreenShowControlsOnMouseMove": false, "FullscreenControlsAutoHideSeconds": 7, "FullscreenCursorAutoHide": false,
              "EscapeExitsFullscreen": false, "RememberWindowGeometry": false }
            """;
        try
        {
            var paths = new AppPaths(root);
            paths.EnsureCreated();
            File.WriteAllText(paths.SettingsFile, old);
            async Task<AppSettings> SessionAsync(Action<MainViewModel>? change = null)
            {
                var vm = new MainViewModel(DispatchProxy.Create<IPlaybackService, PlaybackDouble>(), new JsonSettingsService(paths, new LoggerDouble()), new ResumeDouble(),
                    new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
                await vm.InitializeViewAsync();
                change?.Invoke(vm);
                await vm.ShutdownAsync();
                return vm.GetWindowSettings();
            }

            var migrated = JsonSerializer.SerializeToElement(await SessionAsync());
            foreach (var value in JsonDocument.Parse(old).RootElement.EnumerateObject().Where(p => p.Name != "SchemaVersion"))
                Check(migrated.GetProperty(value.Name).ToString() == value.Value.ToString(), $"{value.Name} must survive: {value.Value} became {migrated.GetProperty(value.Name)}");
            Check(migrated.GetProperty("SchemaVersion").GetInt32() == 8 && migrated.GetProperty("PresentationLayout").GetString() == "Immersive" &&
                migrated.GetProperty("MiniPlayerAlwaysOnTop").GetBoolean() && migrated.GetProperty("MediaRevealEnabled").GetBoolean() && migrated.GetProperty("MediaRevealSeconds").GetInt32() == 6,
                "New choices start at the approved defaults");
            var backup = paths.SettingsFile + ".schema6.bak";
            Check(File.ReadAllText(backup) == old, "The previous file must be kept unchanged once");
            Check(File.ReadAllText(paths.SettingsFile).Contains("\"SchemaVersion\": 8", StringComparison.Ordinal), "The migrated file must be saved");

            var next = await SessionAsync(vm => { vm.PresentationLayout = PresentationLayout.Basic; vm.SelectedTextSize = "Extra Large"; });
            Check(next is { PresentationLayout: "Basic", TextSize: "Extra Large" } && File.ReadAllText(backup) == old, "Later saves must not touch the kept file");
            next = await SessionAsync(vm => Check(vm.PresentationLayout == PresentationLayout.Basic && vm.Presentation.Layout == PresentationLayout.Basic &&
                (double)Application.Current.Resources["StudioFontBody"] == 16.5, "Layout and text size must be applied after a restart"));

            File.WriteAllText(paths.SettingsFile, """{ "SchemaVersion": 6, "Volume": 12 }""");
            Check((await SessionAsync()).Volume == 12 && File.ReadAllText(backup) == old, "Going back a version and forward again must not replace the first kept file");
            File.WriteAllText(paths.SettingsFile, """{ "SchemaVersion": 9, "PresentationLayout": "Sideways", "TextSize": "Gigantic", "MediaRevealSeconds": 9000, "MiniPlayerWidth": -5, "FutureSetting": 1 }""");
            next = await SessionAsync();
            Check(next is { SchemaVersion: 9, PresentationLayout: "Immersive", TextSize: "Standard", MediaRevealSeconds: 20, MiniPlayerWidth: 320 }, "Unusable values must fall back or be limited");
            Check(Directory.GetFiles(root, "*.bak").Length == 1, "A newer file is not an older one to keep");
        }
        finally
        {
            StudioAppearanceService.ApplyTheme(null);
            StudioAppearanceService.ApplyTypography(null, null);
            StudioAppearanceService.ApplyDensity(null);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        return passed;
    }

    /// <summary>The real window: fullscreen keeps the video surface and never becomes the saved window size.</summary>
    public static async Task<int> RunPresentationWindowChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }

        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        var window = new MainWindow(vm) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            vm.FullscreenHideTransport = false;
            window.WindowState = WindowState.Normal;
            (window.Left, window.Top, window.Width, window.Height) = (60, 50, 1200, 760);
            backend.Publish(Stream(PlaybackState.Playing, position: 100, length: 600));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            var host = (HwndHost)window.FindName("VideoHost");
            var surface = host.Handle;
            Check(surface != 0, "Precondition: the video surface exists");
            for (var cycle = 0; cycle < 3; cycle++)
            {
                vm.ToggleFullscreenCommand.Execute(null);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                Check(window.Topmost && window.Width > 1200 && host.Handle == surface, "Fullscreen must cover the monitor with the same video surface");
                vm.ToggleFullscreenCommand.Execute(null);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                Check(!window.Topmost && (window.Left, window.Top, window.Width, window.Height) == (60, 50, 1200, 760) && host.Handle == surface,
                    $"Leaving must restore the window exactly: {window.Left},{window.Top} {window.Width}x{window.Height}");
            }
            Check(backend.Stops == 0 && backend.SeekPositions.Count == 0 && backend.RelativeSeeks == 0 && vm.PositionSeconds == 100, "Presentation changes must not reach playback");

            vm.ToggleFullscreenCommand.Execute(null);
            window.Close();
            var saved = vm.GetWindowSettings();
            Check((saved.WindowLeft, saved.WindowTop, saved.WindowWidth, saved.WindowHeight, saved.IsMaximized) == (60, 50, 1200, 760, false),
                $"Closing in fullscreen must save the normal window: {saved.WindowLeft},{saved.WindowTop} {saved.WindowWidth}x{saved.WindowHeight}");
        }
        finally
        {
            window.Close();
            await vm.ShutdownAsync();
        }

        return passed;
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value) => value / 255.0 is var c && c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    public static void ThemeMeaningChecks()
    {
        string[]? keys = null;
        try
        {
            foreach (var theme in StudioAppearanceService.Themes)
            {
                StudioAppearanceService.ApplyTheme(theme);
                var palette = Application.Current.Resources.MergedDictionaries.Single(d => d.Contains("WindowColor"));
                var own = palette.Keys.Cast<object>().Select(k => k.ToString()!).Order().ToArray();
                keys ??= own;
                Require(own.SequenceEqual(keys), $"{theme}: every theme must define the same resources");
                Color Of(string brush) => ((SolidColorBrush)Application.Current.FindResource(brush)).Color;
                void AtLeast(double needed, string text, params string[] surfaces)
                {
                    foreach (var surface in surfaces)
                        Require(Contrast(Of(text), Of(surface)) >= needed, $"{theme}: {text} on {surface} is {Contrast(Of(text), Of(surface)):0.00}, needs {needed}");
                }

                AtLeast(7, "TextBrush", "WindowBrush", "SurfaceBrush", "SurfaceRaisedBrush", "SurfaceHoverBrush");
                AtLeast(4.5, "TextSecondaryBrush", "WindowBrush", "SurfaceBrush", "SurfaceRaisedBrush", "SurfaceHoverBrush");
                AtLeast(4.5, "TextMutedBrush", "WindowBrush", "SurfaceBrush", "SurfaceRaisedBrush", "SurfaceHoverBrush");
                AtLeast(4.5, "EyebrowBrush", "WindowBrush", "SurfaceBrush", "SurfaceRaisedBrush");
                AtLeast(4.5, "DangerBrush", "SurfaceBrush", "SurfaceRaisedBrush");
                AtLeast(4.5, "AccentTextBrush", "AccentBrush");
                AtLeast(3, "ControlBorderBrush", "WindowBrush", "SurfaceBrush", "SurfaceRaisedBrush");
                AtLeast(3, "FocusRingBrush", "WindowBrush", "SurfaceBrush", "SurfaceRaisedBrush", "SurfaceHoverBrush");

                var overlay = (SolidColorBrush)Application.Current.FindResource("OverlaySurfaceBrush");
                byte OverWhite(byte value) => (byte)Math.Round(value * overlay.Opacity + 255 * (1 - overlay.Opacity));
                var scrim = Color.FromRgb(OverWhite(overlay.Color.R), OverWhite(overlay.Color.G), OverWhite(overlay.Color.B));
                Require(Contrast(Of("TextBrush"), scrim) >= 7 && Contrast(Of("TextSecondaryBrush"), scrim) >= 4.5, $"{theme}: text over pure white video must stay readable");
            }
        }
        finally { StudioAppearanceService.ApplyTheme(null); }
    }

    private static IEnumerable<FrameworkElement> Shown(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { Visibility: not Visibility.Visible }) continue;
            if (child is FrameworkElement element) yield return element;
            foreach (var inner in Shown(child)) yield return inner;
        }
    }

    /// <summary>Every window and panel, at every text size, at the smallest window: readable, scaled and not cut off.</summary>
    public static async Task<int> RunTypographyChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }

        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        backend.Tracks = Tracks("3840×2160 • 23.976 fps • HDR (PQ)", "truehd");
        vm.Discs.Add(new DiscSource(@"E:\", "SAMPLE_DISC", DiscKind.BluRay, true));
        vm.StreamingServices.Add(new StreamingServiceEntry { Id = "sample", Name = "Sample service", Url = "https://service.example/" });
        var main = new MainWindow(vm);
        var profile = new PreservedServiceProfile { Id = "sample", Name = "Sample service", Url = "https://service.example/" };
        var windows = new Window[]
        {
            main, new OverlayWindow("Playback controls", new TransportBar(), default) { DataContext = vm, Width = 772, Height = 120 }, new OverlayWindow("Now playing", new MediaRevealView(), default) { DataContext = vm, Width = 520, Height = 420 },
            new OverlayWindow("Mini Player", new MiniPlayerBar(), default) { DataContext = vm, Width = 320, Height = 72 }, new OverlayWindow("Mini controls", new TransportBar { IsCompact = true }, default) { DataContext = vm, Width = 320, Height = 96 }, new OpenNetworkStreamWindow(), new StreamingServiceDialog(), new RemoveStreamingServiceDialog(vm.StreamingServices[0], true),
            new PreservedProfilesDialog([profile], () => Task.FromResult<IReadOnlyList<PreservedServiceProfile>>([profile]), _ => Task.CompletedTask, _ => Task.CompletedTask),
            new StreamingAuthPopupWindow("Sample service", "https://service.example", false), new StudioMessageDialog("Heading", "A message that explains what will happen.", "Delete permanently", "Cancel", true)
        };
        try
        {
            var defined = typeof(MainWindow).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Window))).ToArray();
            Check(defined.All(t => windows.Any(w => w.GetType() == t)), "A new window must be added to this check");
            vm.CinemaAutoExpand = false;
            vm.PresentationLayout = PresentationLayout.Basic;
            backend.Publish(Playing(@"C:\presentation-fixture\Sample.mkv", "Sample film") with { Position = TimeSpan.FromMinutes(75) });
            vm.NowPlayingOverview = "A synopsis that is long enough to wrap over several lines in the media information card.";
            for (var i = 0; i < 2; i++) vm.BluRayTitles.Add(new BluRayTitle(i, i == 0, TimeSpan.FromMinutes(100 + i), 12, $"0080{i}.mpls", IsLikelyMainFeature: i == 0));

            var problems = new SortedSet<string>();
            void Note(bool fine, string problem) { if (!fine) problems.Add(problem); }
            string[] tokens = ["StudioFontCaption", "StudioFontBody", "StudioFontEmphasis", "StudioFontTitle", "StudioFontHeading", "StudioFontHeadline", "StudioFontDisplay"];
            foreach (var size in StudioAppearanceService.TextSizes)
            foreach (var density in StudioAppearanceService.InterfaceDensities)
            foreach (var type in StudioAppearanceService.TypographyProfiles)
            {
                (vm.SelectedTextSize, vm.InterfaceDensity, vm.SelectedTypography) = (size, density, type);
                var sizes = tokens.Select(token => (double)Application.Current.Resources[token]).ToHashSet();
                Require((double)Application.Current.Resources["StudioFontCaption"] == size switch { "Large" => 13.5, "Extra Large" => 15, _ => 12 }, $"{size} must scale the smallest text");
                foreach (var window in windows)
                foreach (var panel in window == main ? new[] { "info", "tracks", "titles", "settings", "problem" } : ["window"])
                {
                    (vm.IsTracksPanelOpen, vm.IsBluRayPanelOpen, vm.IsSettingsPanelOpen) = (panel == "tracks", panel == "titles", panel == "settings");
                    if (window == main) ShowSampleNotice(vm, panel == "problem");
                    var place = $"{window.GetType().Name}/{panel} at {size}, {density}, {type}";
                    var content = (FrameworkElement)window.Content;
                    await content.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                    var area = window == main ? new Size(1020, 680) : new Size(window.Width, double.IsNaN(window.Height) ? 700 : window.Height);
                    content.Measure(area);
                    content.Arrange(new Rect(area));
                    content.UpdateLayout();
                    var family = ((FontFamily)Application.Current.Resources["StudioFontFamily"]).Source;
                    Require(window.FontFamily.Source == family, $"{place}: the window must use the chosen typeface, not {window.FontFamily.Source}");

                    foreach (var text in Shown(content).OfType<TextBlock>().Where(t => !string.IsNullOrWhiteSpace(t.Text) && t.Foreground is not SolidColorBrush { Color.A: 0 }))
                    {
                        var icon = text.FontFamily.Source.Contains("Icons", StringComparison.Ordinal);
                        if (icon)
                        {
                            Note(text.FontWeight == FontWeights.Normal, $"{place}: icon '{(int)text.Text[0]:X}' must not be artificially thickened");
                            continue;
                        }

                        Note(text.FontSize >= 12, $"{place}: '{text.Text}' is {text.FontSize}");
                        Note(sizes.Contains(text.FontSize), $"{place}: '{text.Text}' is {text.FontSize}, which is not one of the shared sizes");
                        Note(text.FontSize >= 14 || text.FontWeight.ToOpenTypeWeight() >= 600, $"{place}: small text '{text.Text}' is thin");
                        if (text.TextTrimming == TextTrimming.None)
                            Note(LayoutInformation.GetLayoutClip(text) is null, $"{place}: '{text.Text}' is cut off");
                    }

                    passed++;
                }
            }

            Check(problems.Count == 0, $"{problems.Count} text problems: {string.Join(" | ", problems.Take(30))}");
            foreach (var (key, value) in Application.Current.Resources.MergedDictionaries.Single(d => d.Contains("StudioFontCaption")).Cast<DictionaryEntry>())
            {
                if (value is not double standard) continue;
                StudioAppearanceService.ApplyTypography(null, "Standard");
                Check((double)Application.Current.Resources[key] == standard, $"{key}: the XAML default and the Standard size must agree");
            }
        }
        finally
        {
            foreach (var window in windows) { window.Content = null; window.Close(); }
            StudioAppearanceService.ApplyTypography(null, null);
            StudioAppearanceService.ApplyDensity(null);
            await vm.ShutdownAsync();
        }

        return passed;
    }

    // Collapsed text escapes a check of what is on screen, so both notices are shown for real (F-G1-01).
    private static void ShowSampleNotice(MainViewModel vm, bool show)
    {
        void Set(string property, object? value) => typeof(MainViewModel).GetProperty(property)!.SetValue(vm, value);
        Set("ProblemText", show ? "The file could not be opened. It may have been moved or it may be damaged." : null);
        Set("IsEngineProblem", show); // The widest form of the notice: two buttons.
        Set("ProviderNoticeMessage", "Playing it needs a component that is not installed on this computer.");
        Set("ProviderNoticeDetail", "Unprotected discs and files are not affected.");
        Set("IsProviderNoticeVisible", show);
    }

    public static void MessageDialogChecks()
    {
        var dialog = new StudioMessageDialog("Delete?", "This cannot be undone.", "Delete", "Cancel", destructive: true);
        var (confirm, cancel) = ((Button)dialog.FindName("ConfirmButton"), (Button)dialog.FindName("CancelButton"));
        Require(!confirm.IsDefault && cancel is { IsDefault: true, IsCancel: true }, "Enter and Escape must both cancel something that cannot be undone");
        dialog = new StudioMessageDialog("Continue?", "Message", "Continue", "Cancel", destructive: false);
        Require(((Button)dialog.FindName("ConfirmButton")).IsDefault && !((Button)dialog.FindName("CancelButton")).IsDefault, "Enter confirms an ordinary question");
        dialog = new StudioMessageDialog("Note", "Message", "OK", null, destructive: false);
        Require(((Button)dialog.FindName("ConfirmButton")) is { IsCancel: true, IsDefault: true } && ((Button)dialog.FindName("CancelButton")).Visibility == Visibility.Collapsed, "A message has one button, and Escape closes it");
    }
}
