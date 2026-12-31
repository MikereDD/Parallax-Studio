using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ParallaxStudio.App;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.App.Views;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;

/// <summary>PX-512 Gate 2: when controls show, where they go, and what the keyboard and pointer do.</summary>
internal static partial class ViewModelChecks
{
    public static void OverlayRuleChecks()
    {
        static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);
        static OverlayPointer P(double x, double y, OverlayRegion? over = null) => new(x, y, 1000, 600, over);
        var none = new HashSet<OverlayRegion>();
        string Seen(OverlayVisibility r) => string.Join(" ", Enum.GetValues<OverlayRegion>().Where(r.IsVisible));

        var rules = new OverlayVisibility();
        rules.Update(At(0), P(500, 100), none);
        Require(Seen(rules) == "", "Where the pointer happens to be is not a movement");
        rules.Update(At(1), P(505, 100), none);
        Require(Seen(rules) == "Top", $"Upper half: {Seen(rules)}");
        rules.Update(At(2), P(505, 500), none);
        Require(Seen(rules) == "Top Bottom", "Lower half adds the bottom region");
        rules.Update(At(4.1), P(505, 500), none);
        Require(Seen(rules) == "Bottom", "Each region keeps its own time");
        rules.Update(At(5.1), P(505, 500), none);
        Require(Seen(rules) == "" && rules.IsQuiet(At(5.1)), "Everything fades when nothing happens");

        rules.Update(At(6), P(505, 560, OverlayRegion.Bottom), none);
        rules.Update(At(60), P(505, 560, OverlayRegion.Bottom), none);
        Require(Seen(rules) == "Bottom", "A region never fades under the pointer, even a resting one");
        rules.Update(At(70), null, new HashSet<OverlayRegion> { OverlayRegion.Bottom });
        rules.Update(At(72), null, none);
        Require(Seen(rules) == "Bottom", "The time starts after a held button, menu or focus is let go");
        rules.Update(At(80), null, none);
        Require(Seen(rules) == "", "Leaving the window lets regions fade");

        // Side regions: rest at the edge, not a brush past it.
        rules.Update(At(100), P(4, 300), none);
        rules.Update(At(100.1), P(4, 300), none);
        Require(!rules.IsVisible(OverlayRegion.Left), "Passing the edge does nothing");
        rules.Update(At(100.35), P(4, 300), none);
        Require(rules.IsVisible(OverlayRegion.Left), "Resting at the edge opens its region");
        rules.Close(OverlayRegion.Left);
        rules.Update(At(100.5), P(4, 300), none);
        rules.Update(At(101), P(4, 300), none);
        Require(!rules.IsVisible(OverlayRegion.Left), "A region closed at the edge must not open again while the pointer is still there");
        rules.Update(At(102), P(400, 300), none);
        rules.Update(At(103), P(998, 300), none);
        rules.Update(At(103.3), P(998, 300), none);
        Require(rules.IsVisible(OverlayRegion.Right), "The other edge has the other region");

        rules.SetPinned(OverlayRegion.Right, true, At(104));
        rules.Update(At(500), null, none);
        Require(Seen(rules) == "Right", "A pinned region stays");
        rules.SetPinned(OverlayRegion.Right, false, At(500));
        rules.Update(At(502), null, none);
        Require(Seen(rules) == "Right", "Unpinning gives the usual time");
        rules.Update(At(504), null, none);
        Require(Seen(rules) == "", "and then it fades");

        rules.RevealOnMovement = false;
        rules.Update(At(600), P(1, 1), none);
        rules.Update(At(601), P(2, 2), none);
        rules.Update(At(602), P(2, 3), none);
        Require(Seen(rules) == "", "Movement can be switched off, edges included");
        rules.Reveal(OverlayRegion.Bottom, At(603));
        rules.Update(At(603), null, none);
        Require(Seen(rules) == "Bottom", "Keys still show controls then");
        rules.KeepBars = true;
        rules.Update(At(900), null, none);
        Require(Seen(rules) == "Top Bottom" && !rules.IsQuiet(At(900)), "The bars can be kept, and the pointer with them");
    }

    public static async Task<int> RunPresentationStateFlowChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }
        var (vm, backend, _, settings, _) = await NewStreamViewModelAsync();
        try
        {
            var raised = new List<string>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);
            Check(vm.PresentationLayout == PresentationLayout.Immersive && !vm.IsOverlayPresentation && !vm.IsSidePanelVisible, "Without media Immersive is an ordinary start screen");

            // F-G1-02
            vm.PresentationLayout = PresentationLayout.Basic;
            Check(raised.Contains(nameof(vm.PresentationLayout)) && raised.Contains(nameof(vm.OtherLayoutName)) && vm.OtherLayoutName == "Immersive", "A layout change must reach the interface");
            Check(vm.IsSidePanelVisible && !vm.IsOverlayPresentation, "Basic keeps its panel");
            raised.Clear();
            vm.Presentation.Layout = PresentationLayout.Immersive; // as loading settings does
            Check(raised.Contains(nameof(vm.PresentationLayout)) && raised.Contains(nameof(vm.IsOverlayPresentation)), "Also when it is loaded rather than chosen");

            raised.Clear();
            backend.Publish(Stream(PlaybackState.Playing, position: 5, length: 600));
            Check(vm.IsOverlayPresentation && raised.Contains(nameof(vm.IsOverlayPresentation)), "Media turns Immersive into video with floating controls");
            vm.PresentationLayout = PresentationLayout.Basic;
            Check(!vm.IsOverlayPresentation, "Basic surrounds the video");
            await Task.Delay(700); // saving is delayed
            Check(settings.Saved?.PresentationLayout == "Basic", $"The layout must be saved, not {settings.Saved?.PresentationLayout ?? "nothing"}");
            vm.ToggleFullscreenCommand.Execute(null);
            Check(vm.IsOverlayPresentation && vm.PresentationLayout == PresentationLayout.Basic, "Fullscreen floats its controls and remembers Basic");
            vm.ToggleFullscreenCommand.Execute(null);
            Check(!vm.IsOverlayPresentation && vm.IsSidePanelVisible, "Leaving fullscreen returns to Basic");

            vm.ToggleSidebarCommand.Execute(null);
            Check(!vm.IsSidePanelVisible, "The panel can be hidden");
            vm.ToggleTracksCommand.Execute(null);
            Check(vm.IsSidePanelVisible && vm.IsTracksPanelOpen, "Tracks can still be opened then");
            vm.ToggleTracksCommand.Execute(null);
            Check(!vm.IsSidePanelVisible, "and closed again at once");
            vm.ToggleSidebarCommand.Execute(null);

            // One page, whoever opens it.
            vm.IsBluRayPanelOpen = true;
            Check(vm.SidePage == SidePage.Titles && vm.IsOptionsOpen, "Browsing a disc opens its page");
            vm.SelectSidePage(SidePage.Subtitles);
            Check(vm.IsTracksPanelOpen && !vm.IsBluRayPanelOpen, "Choosing another page leaves the disc page");
            vm.IsTracksPanelOpen = false;
            Check(vm.SidePage == SidePage.Info && !vm.IsOptionsOpen, "Closing returns to information");
            vm.IsTracksPanelOpen = true;
            Check(vm.SidePage == SidePage.Subtitles, "Reopening returns to the last tracks page");
            vm.IsSettingsPanelOpen = true;
            vm.IsSettingsPanelOpen = false;
            Check(vm.SidePage == SidePage.Subtitles, "Settings must not lose the page behind them");

            // Escape goes back one step at a time.
            vm.PresentationLayout = PresentationLayout.Immersive;
            vm.ToggleFullscreenCommand.Execute(null);
            vm.IsInfoOpen = true;
            vm.OpenOptions();
            vm.IsSettingsPanelOpen = true;
            string Step() => TransportKeyboardStep(vm) + $" settings={vm.IsSettingsPanelOpen} options={vm.IsOptionsOpen} info={vm.IsInfoOpen} full={vm.IsFullscreen}";
            Check(Step() == "True settings=False options=True info=True full=True", "First settings");
            Check(Step() == "True settings=False options=False info=True full=True", "then options");
            vm.IsInfoPinned = true;
            Check(Step() == "True settings=False options=False info=True full=False", "A pinned region is skipped; fullscreen is next");
            Check(Step().StartsWith("False", StringComparison.Ordinal), "Then Escape has nothing left to do");
            vm.EscapeExitsFullscreen = false;
            vm.ToggleFullscreenCommand.Execute(null);
            Check(vm.IsInfoOpen && vm.IsInfoPinned, "A pinned region stays open through fullscreen");
            vm.IsInfoPinned = false;
            vm.ToggleFullscreenCommand.Execute(null);
            vm.ToggleFullscreenCommand.Execute(null);
            Check(!vm.IsInfoOpen, "One that is not pinned closes with the change");
            Check(Step().StartsWith("False", StringComparison.Ordinal) && vm.IsFullscreen, "The existing Escape setting still counts");
            vm.ToggleFullscreenCommand.Execute(null);

            // Problems stay; a dismissed one does not come back by itself.
            backend.OpenFailure = new InvalidOperationException("The file is damaged.");
            await vm.OpenPathAsync(@"C:\presentation-fixture\broken.mkv");
            Check(vm.HasProblem && vm.HasNotice && vm.ProblemText == "The file is damaged." && vm.StatusText == vm.ProblemText, "A failure must be shown");
            vm.IsMutedStatusProbe();
            Check(vm.HasProblem, "Ordinary status messages must not remove it");
            vm.DismissProblemCommand.Execute(null);
            Check(!vm.HasProblem && !vm.HasNotice, "It can be dismissed");
            await vm.OpenPathAsync(@"C:\presentation-fixture\broken.mkv");
            Check(vm.HasProblem, "A new attempt reports again");
            backend.OpenFailure = null;
            await vm.OpenPathAsync(@"C:\presentation-fixture\good.mkv");
            Check(!vm.HasProblem, "Opening something else clears it");
            backend.Publish(Stream(PlaybackState.Loading, request: 9));
            await vm.OpenNetworkAsync(StreamAddress);
            var faulted = Stream(PlaybackState.Faulted, request: 9);
            backend.Publish(faulted);
            Check(vm.HasProblem, "Precondition: a fault during playback is reported");
            vm.DismissProblemCommand.Execute(null);
            backend.Publish(faulted);
            Check(!vm.HasProblem, "Playback repeating its state must not bring a dismissed problem back");
        }
        finally { await vm.ShutdownAsync(); }

        foreach (var schema in new[] { 6, 7 })
        {
            var stored = new MainViewModel(System.Reflection.DispatchProxy.Create<IPlaybackService, PlaybackDouble>(), new FixedSettings(new AppSettings { SchemaVersion = schema, CinemaAutoExpand = true }), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
            await stored.InitializeViewAsync();
            Check(stored.CinemaAutoExpand == (schema >= 7), $"Hiding the panel, schema {schema}: only a choice made in this version counts");
            await stored.ShutdownAsync();
        }

        // F-G1-03: a damaged file must still open a window.
        foreach (var (width, height, left) in new[] { (-5.0, 700.0, 10.0), (double.NaN, double.NegativeInfinity, double.NaN), (0, 1e300, double.PositiveInfinity) })
        {
            var damaged = new AppSettings { SchemaVersion = 7, WindowWidth = width, WindowHeight = height, WindowLeft = left, WindowTop = 20, CinemaAutoExpand = true };
            var other = new MainViewModel(System.Reflection.DispatchProxy.Create<IPlaybackService, PlaybackDouble>(), new FixedSettings(damaged), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
            await other.InitializeViewAsync();
            var used = other.GetWindowSettings();
            _ = new Size(used.WindowWidth, used.WindowHeight);
            Check(used.WindowWidth is > 0 and <= 16384 && used.WindowHeight is > 0 and <= 16384 && (used.WindowLeft is null || double.IsFinite(used.WindowLeft.Value)), $"Unusable size {width}x{height} at {left} became {used.WindowWidth}x{used.WindowHeight}");
            Check(used.CinemaAutoExpand, "A choice made in this version is kept");
            await other.ShutdownAsync();
        }

        return passed;
    }

    /// <summary>
    /// The application waits for shutdown on the UI thread. The disc watcher may have queued work for that
    /// same thread a moment earlier, and must not wait for it any longer.
    /// </summary>
    public static async Task ClosingDuringDiscScanChecks()
    {
        var discs = new SecondScanDiscs();
        var vm = new MainViewModel(System.Reflection.DispatchProxy.Create<IPlaybackService, PlaybackDouble>(), new SettingsDouble(), new ResumeDouble(), discs, new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
        await vm.InitializeViewAsync();
        await discs.Started.Task;
        Require(Application.Current.Dispatcher.CheckAccess(), "Precondition: this must be the UI thread");
        discs.Finish.Set();
        Thread.Sleep(500); // the UI thread is busy while the watcher queues its result
        Require(vm.ShutdownAsync().Wait(TimeSpan.FromSeconds(5)), "Closing hung: shutdown and the disc watcher wait for each other");
    }

    private sealed class SecondScanDiscs : IDiscService
    {
        private int _scans;
        public TaskCompletionSource Started { get; } = new();
        public ManualResetEventSlim Finish { get; } = new();

        public Task<IReadOnlyList<DiscSource>> GetAvailableDiscsAsync(CancellationToken token = default)
        {
            if (Interlocked.Increment(ref _scans) == 1) return Task.FromResult<IReadOnlyList<DiscSource>>([]);
            Started.TrySetResult();
            Finish.Wait(CancellationToken.None);
            return Task.FromResult<IReadOnlyList<DiscSource>>([]);
        }
    }

    private sealed class FixedSettings(AppSettings value) : ISettingsService
    {
        public Task<AppSettings> LoadAsync(CancellationToken token = default) => Task.FromResult(value);
        public Task SaveAsync(AppSettings settings, CancellationToken token = default) => Task.CompletedTask;
    }

    private static bool TransportKeyboardStep(MainViewModel vm) => ParallaxStudio.App.Common.TransportKeyboardShortcuts.TryHandle(vm, Key.Escape);
    private static void IsMutedStatusProbe(this MainViewModel vm) => vm.ReportStreamingServiceStatus("Something ordinary happened.");

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Edges rectangle);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    /// <summary>The real window with real overlay windows. Playback is a stand-in and the pointer is supplied.</summary>
    public static async Task<int> RunOverlayWindowChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }

        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        vm.ReduceMotion = true; // fades finish at once
        var window = new MainWindow(vm) { ShowActivated = false, ShowInTaskbar = false };
        (Point, nint)? pointer = null;
        window.Overlays.PointerSource = () => pointer;
        nint Handle(Window w) => new WindowInteropHelper(w).Handle;
        async Task SettleAsync(int milliseconds = 150)
        {
            await Task.Delay(milliseconds);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        }

        Edges Place(nint handle) { GetWindowRect(handle, out var r); return r; }
        bool InFront(Window overlay)
        {
            for (var next = Handle(overlay); next != 0; next = GetWindow(next, 2)) if (next == Handle(window)) return true;
            return false;
        }

        bool IsShown(OverlayRegion region) => window.Overlays.WindowFor(region) is { IsShown: true, IsVisible: true };
        T Named<T>(string name) where T : class => (T)window.FindName(name);
        try
        {
            window.Show();
            (window.Left, window.Top, window.Width, window.Height) = (60, 50, 1200, 760);
            vm.FullscreenControlsAutoHideSeconds = 1;
            await SettleAsync();
            Check(!window.Overlays.IsActive && Named<Border>("TopBarFrame").IsVisible, "The start screen has its bar in the window");
            var host = Named<HwndHost>("VideoHost");
            var surface = host.Handle;

            backend.Publish(Stream(PlaybackState.Playing, position: 100, length: 600));
            await SettleAsync();
            Check(window.Overlays.IsActive && !Named<Border>("TopBarFrame").IsVisible && !Named<Border>("TransportDeck").IsVisible && !Named<Border>("SidePanel").IsVisible, "Immersive leaves only the video in the window");
            var (main, video) = (Place(Handle(window)), Place(surface));
            Check((video.Left, video.Top, video.Right, video.Bottom) == (main.Left, main.Top, main.Right, main.Bottom), "The video fills the whole window");
            Check(IsShown(OverlayRegion.Top) && IsShown(OverlayRegion.Bottom) && !IsShown(OverlayRegion.Left) && !IsShown(OverlayRegion.Right), "The bars show themselves once");
            var (top, bottom) = (window.Overlays.WindowFor(OverlayRegion.Top)!, window.Overlays.WindowFor(OverlayRegion.Bottom)!);
            Check(InFront(top) && InFront(bottom), "Overlays must be in front of the video");
            await SettleAsync(1300);
            Check(!top.IsVisible && !bottom.IsVisible, "Idle: the overlay windows are gone, not merely transparent");

            // Moving, resizing and minimizing take them along.
            vm.IsInfoOpen = true;
            vm.OpenOptions();
            vm.IsInfoPinned = vm.IsOptionsPinned = true;
            await SettleAsync();
            var (left, right) = (window.Overlays.WindowFor(OverlayRegion.Left)!, window.Overlays.WindowFor(OverlayRegion.Right)!);
            Check(IsShown(OverlayRegion.Left) && IsShown(OverlayRegion.Right), "Both side regions fit beside each other");
            var before = Place(Handle(left)).Left - Place(Handle(window)).Left;
            (window.Left, window.Top) = (140, 90);
            await SettleAsync();
            Check(Place(Handle(left)).Left - Place(Handle(window)).Left == before, "Overlays move with the window");
            var rightGap = Place(Handle(window)).Right - Place(Handle(right)).Right;
            window.Width = 1300;
            await SettleAsync();
            Check(Place(Handle(window)).Right - Place(Handle(right)).Right == rightGap, "and follow its edges");
            window.WindowState = WindowState.Minimized;
            await SettleAsync();
            Check(!window.Overlays.IsActive && !left.IsVisible && !right.IsVisible, "Minimizing takes them away");
            window.WindowState = WindowState.Normal;
            await SettleAsync();
            Check(window.Overlays.IsActive && IsShown(OverlayRegion.Bottom), "and restoring brings the controls back");
            await SettleAsync(1300);
            Check(IsShown(OverlayRegion.Left) && IsShown(OverlayRegion.Right) && vm.IsInfoPinned && vm.IsOptionsPinned, "with the regions that were pinned");
            vm.IsInfoOpen = false;
            vm.CloseOptionsCommand.Execute(null);
            window.Width = 860;
            await SettleAsync();
            vm.IsInfoOpen = true;
            await SettleAsync();
            vm.OpenOptions();
            await SettleAsync();
            Check(IsShown(OverlayRegion.Right) && !IsShown(OverlayRegion.Left) && !vm.IsInfoOpen, "In a narrow window one side region replaces the other");
            vm.CloseOptionsCommand.Execute(null);
            window.Width = 1200;

            // The pointer, supplied by the check.
            pointer = (new Point(700, 600), Handle(window));
            await SettleAsync(1400);
            pointer = (new Point(702, 600), Handle(window));
            await SettleAsync();
            Check(IsShown(OverlayRegion.Bottom) && !IsShown(OverlayRegion.Top), "Movement in the lower half shows the bottom region only");
            pointer = (new Point(720, 780), Handle(bottom));
            await SettleAsync(1500);
            Check(IsShown(OverlayRegion.Bottom), "It stays while the pointer is on it");
            vm.OpenOptions();
            await SettleAsync();
            pointer = (new Point(1200, 300), Handle(right));
            await SettleAsync();
            ((Button)right.FindName("CloseButton")).Command.Execute(null);
            await SettleAsync(300);
            Check(!IsShown(OverlayRegion.Right) && !vm.IsOptionsOpen, "Close works although the pointer is on the region it closes");
            pointer = (new Point(720, 780), Handle(bottom));
            await SettleAsync();
            pointer = (new Point(5000, 5000), 12345);
            await SettleAsync(1400);
            Check(!IsShown(OverlayRegion.Bottom), "Another application's window does not count");

            // Window edges stay usable although the video covers them.
            nint Hit(nint target, int x, int y) => SendMessage(target, 0x84, 0, (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF)));
            main = Place(Handle(window));
            var middle = (main.Top + main.Bottom) / 2;
            Check(Hit(surface, main.Left + 2, middle) == -1 && Hit(surface, main.Right - 2, main.Bottom - 2) == -1 && Hit(surface, main.Left + 300, middle) != -1, "The video gives up only its outer edge");
            Check(Hit(Handle(window), main.Left + 2, middle) == 10 && Hit(Handle(window), main.Right - 2, main.Bottom - 2) == 17, "and the window resizes there");
            window.Overlays.RevealBars();
            await SettleAsync();
            Check(Hit(Handle(top), main.Left + 300, main.Top + 2) == -1 && Hit(Handle(top), main.Left + 300, main.Top + 30) != -1, "The top region gives up the window's edge too");

            // Fullscreen: same surface, always-on-top, still in front.
            vm.ToggleFullscreenCommand.Execute(null);
            await SettleAsync();
            Check(window.Topmost && top.Topmost && InFront(top) && InFront(bottom) && host.Handle == surface, "Fullscreen keeps the surface, and overlays stay in front of an always-on-top window");
            main = Place(Handle(window));
            Check(Hit(surface, main.Left + 2, main.Top + 400) != -1, "Fullscreen has no edges to drag");
            vm.ToggleFullscreenCommand.Execute(null);
            await SettleAsync();
            Check(!window.Topmost && !top.Topmost && InFront(top) && window.Width == 1200, "and everything returns");

            // Layouts: one surface, one session.
            vm.PresentationLayout = PresentationLayout.Basic;
            await SettleAsync();
            Check(!window.Overlays.IsActive && !top.IsVisible && !bottom.IsVisible && Named<Border>("TransportDeck").IsVisible && Named<Border>("SidePanel").IsVisible, "Basic docks the controls");
            var hide = Descendants(Named<FrameworkElement>("DockedTopBar")).OfType<Button>().Single(b => b.Command == vm.ToggleSidebarCommand);
            Check(hide.IsVisible, "Basic offers to hide its panel");
            var height = Named<Border>("TransportDeck").ActualHeight;
            vm.InterfaceDensity = "Compact";
            await SettleAsync();
            Check(Named<Border>("TransportDeck").ActualHeight < height, "Compact density must reach the transport");
            vm.InterfaceDensity = "Comfortable";
            Check(host.Handle == surface && host.IsVisible && window.MinWidth == 1020, "Basic keeps the surface and asks for its own minimum size");
            vm.ToggleFullscreenCommand.Execute(null);
            await SettleAsync();
            Check(window.Overlays.IsActive && IsShown(OverlayRegion.Bottom), "Basic fullscreen floats the same controls");
            vm.ToggleFullscreenCommand.Execute(null);
            await SettleAsync();
            Check(!window.Overlays.IsActive && Named<Border>("SidePanel").IsVisible, "and returns to Basic");
            vm.PresentationLayout = PresentationLayout.Immersive;
            await SettleAsync();
            Check(host.Handle == surface && window.Overlays.IsActive && backend.Stops == 0 && backend.SeekPositions.Count == 0 && vm.PositionSeconds == 100, "Nothing of this reached playback");

            // Notices are independent of the controls.
            await SettleAsync(1300);
            ShowSampleNotice(vm, true);
            await SettleAsync(1300);
            Check(window.Overlays.Notice is { IsShown: true, IsVisible: true } notice && InFront(notice) && !IsShown(OverlayRegion.Bottom), "A problem stays when the controls have faded");
            ShowSampleNotice(vm, false);
            await SettleAsync();
            Check(window.Overlays.Notice is { IsVisible: false }, "until it is dismissed");

            // Keeping the bars, and settings that stay while they are read.
            vm.FullscreenHideTransport = false;
            await SettleAsync(1400);
            Check(IsShown(OverlayRegion.Top) && IsShown(OverlayRegion.Bottom), "Controls can be kept on screen");
            vm.FullscreenHideTransport = true;
            vm.IsSettingsPanelOpen = true;
            await SettleAsync(1500);
            Check(IsShown(OverlayRegion.Right) && ((ContentControl)right.View).Content is SettingsView && !IsShown(OverlayRegion.Bottom), "Settings stay while they are open");
            vm.PresentationLayout = PresentationLayout.Basic;
            await SettleAsync();
            Check(vm.IsSettingsPanelOpen && Named<ContentControl>("SidePanelHost").Content is SettingsView, "Choosing a layout in settings keeps settings open");
            vm.PresentationLayout = PresentationLayout.Immersive;
            vm.IsSettingsPanelOpen = false;

            window.Close();
            Check(!top.IsVisible && PresentationSource.FromVisual(top) is null, "Closing takes the overlays along");
        }
        finally
        {
            window.Close();
            await vm.ShutdownAsync();
        }

        return passed;
    }

    /// <summary>Keyboard focus moves between windows here, which needs an activated window.</summary>
    public static async Task<int> RunOverlayKeyboardChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }
        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        vm.ReduceMotion = true;
        var window = new MainWindow(vm) { ShowInTaskbar = false };
        window.Overlays.PointerSource = () => null;
        async Task SettleAsync(int milliseconds = 150)
        {
            await Task.Delay(milliseconds);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        }

        bool Press(Key key)
        {
            var target = Keyboard.FocusedElement as UIElement ?? window;
            var source = PresentationSource.FromVisual(target)!;
            var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(preview);
            if (preview.Handled) return true;
            var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
            target.RaiseEvent(down);
            return down.Handled;
        }

        OverlayRegion? Focused() => Enum.GetValues<OverlayRegion>().Where(r => window.Overlays.WindowFor(r) is { IsKeyboardFocusWithin: true }).Select(r => (OverlayRegion?)r).FirstOrDefault();
        try
        {
            window.Show();
            window.Activate();
            vm.FullscreenControlsAutoHideSeconds = 1;
            await SettleAsync(300);
            if (!window.IsActive)
            {
                Console.WriteLine("SKIP: overlay keyboard checks need a window that Windows lets become active.");
                return 0;
            }

            // Opening a film from a button that then leaves the window must not strand the keyboard.
            var open = Descendants((FrameworkElement)window.FindName("DockedTopBar")).OfType<Button>().First();
            open.Focus();
            await SettleAsync();
            Keyboard.ClearFocus(); // what a closed file dialog leaves behind
            backend.Publish(Stream(PlaybackState.Playing, position: 100, length: 600));
            await SettleAsync(300);
            Check(Keyboard.FocusedElement == window, $"The window must take the keyboard, not {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}");
            Check(Press(Key.I) && vm.IsInfoOpen && Press(Key.T) && vm.IsTracksPanelOpen, "I and T open their regions");
            Check(Press(Key.T) && !vm.IsOptionsOpen && Press(Key.I) && !vm.IsInfoOpen, "and close them");
            await SettleAsync(1300);

            Check(Press(Key.Tab) && Focused() == OverlayRegion.Bottom, "Tab reveals the controls and moves into them");
            await SettleAsync(1500);
            Check(Focused() == OverlayRegion.Bottom && window.Overlays.WindowFor(OverlayRegion.Bottom)!.IsVisible, "A region never fades while the keyboard is in it");
            Check(Press(Key.F6) && Focused() == OverlayRegion.Top, "F6 goes on to the next region");
            Check(Press(Key.F6) && Focused() is null && Keyboard.FocusedElement == window, "and back to the video");
            Press(Key.Tab);
            Check(Press(Key.Escape) && Focused() is null && Keyboard.FocusedElement == window, "Escape returns to the video");
            vm.OpenOptions();
            await SettleAsync();
            Check(window.Overlays.FocusRegion(OverlayRegion.Right) && Focused() == OverlayRegion.Right, "Precondition: focus in the options");
            vm.CloseOptionsCommand.Execute(null);
            await SettleAsync(300);
            Check(Keyboard.FocusedElement == window && window.IsActive, "Closing a focused region must not lose the keyboard");
            Check(Press(Key.F) && vm.IsFullscreen, "Shortcuts work straight away");
            await SettleAsync(200);
            Check(Keyboard.FocusedElement == window && Press(Key.Escape) && !vm.IsFullscreen, "in fullscreen too");
        }
        finally
        {
            window.Close();
            await vm.ShutdownAsync();
        }

        return passed;
    }
}
