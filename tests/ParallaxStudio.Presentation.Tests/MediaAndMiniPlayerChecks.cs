using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ParallaxStudio.App;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.App.Views;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Playback;

/// <summary>PX-512 Gate 3: introducing a film, the Mini Player, and subtitles under floating controls.</summary>
internal static partial class ViewModelChecks
{
    public static void MediaRevealRuleChecks()
    {
        static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);
        static RevealFacts F(string item = "a", bool playing = true, bool allowed = true, bool ready = true, bool held = false) => new(item, playing, allowed, ready, held);
        MediaReveal New(string item = "a") { var r = new MediaReveal(); r.Begin(item); return r; }

        var reveal = New();
        reveal.Update(At(0), F(playing: false));
        reveal.Update(At(30), F(playing: false));
        Require(!reveal.IsVisible, "An open request alone must not show anything, however long it takes");
        reveal.Update(At(31), F());
        Require(reveal.IsVisible, "Playing with complete details shows it at once");
        reveal.Update(At(36.9), F());
        Require(reveal.IsVisible, "It stays six seconds");
        reveal.Update(At(37), F());
        Require(!reveal.IsVisible, "and then leaves");
        reveal.DetailsArrived();
        reveal.Update(At(38), F());
        Require(!reveal.IsVisible, "Details that arrive after it left must not bring it back");
        reveal.Begin("a");
        reveal.Update(At(40), F());
        reveal.Update(At(50), F());
        Require(!reveal.IsVisible, "The same item is introduced once");
        reveal.Begin("b");
        reveal.Update(At(51), F("b"));
        Require(reveal.IsVisible, "Another item gets its own introduction");

        reveal = New();
        reveal.Update(At(0), F(ready: false));
        reveal.Update(At(1.4), F(ready: false));
        Require(!reveal.IsVisible, "It waits for details");
        reveal.Update(At(1.5), F(ready: false));
        Require(reveal.IsVisible, "but not longer than a second and a half of playback");
        reveal.Update(At(5), F());
        reveal.DetailsArrived();
        reveal.Update(At(9.9), F());
        Require(reveal.IsVisible, "Late details leave five seconds to read them");
        reveal.Update(At(10), F());
        Require(!reveal.IsVisible, "and no more");

        reveal = New();
        reveal.Update(At(0), F());
        reveal.Update(At(5.9), F(held: true));
        reveal.Update(At(60), F(held: true));
        Require(reveal.IsVisible, "Pointing at it holds it");
        reveal.Update(At(61.4), F());
        Require(reveal.IsVisible, "It does not vanish the moment the pointer leaves");
        reveal.Update(At(61.5), F());
        Require(!reveal.IsVisible, "Then it does");

        reveal = New();
        reveal.Update(At(0), F());
        reveal.Update(At(1), F(allowed: false));
        reveal.Update(At(1.1), F());
        Require(!reveal.IsVisible, "Opening the information ends it for good");
        reveal = New();
        reveal.Update(At(0), F(allowed: false));
        reveal.Update(At(5), F());
        Require(!reveal.IsVisible, "A chance that passed, for example in Basic, does not return later in the film");
        reveal.Begin("a");
        reveal.Update(At(6), F());
        Require(!reveal.IsVisible, "nor when the same item is opened again");

        reveal = New();
        reveal.Update(At(0), F());
        reveal.Begin("b");
        Require(!reveal.IsVisible, "New media ends the previous card at once");
        reveal = New();
        reveal.Update(At(0), F());
        reveal.Begin("a");
        Require(reveal.IsVisible, "A disc that reports its final source is still the same item");
        reveal.End();
        reveal.Update(At(1), F());
        Require(!reveal.IsVisible, "Stopping or dismissing is final");
    }

    public static void MiniPlayerGeometryChecks()
    {
        Rect main = new(0, 0, 1920, 1040), left = new(-2560, -66, 2560, 1552);
        Rect[] all = [main, left];
        Require(MiniPlayerGeometry.Fit(480, 16d / 9, 0, main.Size) == new Size(480, 270), "The usual size");
        Require(MiniPlayerGeometry.Fit(480, 0, 0, main.Size) == new Size(480, 270), "An unknown shape counts as 16:9");
        Require(MiniPlayerGeometry.Fit(480, 4d / 3, 0, main.Size) == new Size(480, 360), "4:3 keeps its shape");
        Require(MiniPlayerGeometry.Fit(100, 2.39, 0, main.Size).Width == 320, "Never narrower than its controls");
        Require(MiniPlayerGeometry.Fit(double.NaN, 16d / 9, 0, main.Size).Width == 480, "A damaged width");
        Require(MiniPlayerGeometry.Fit(640, 9d / 16, 0, main.Size) == new Size(360, 640), "Upright video uses the length for its height");
        Require(MiniPlayerGeometry.Length(new Size(360, 640), 0) == 640 && MiniPlayerGeometry.Length(new Size(480, 314), 44) == 480, "and gives it back for the next wide film");
        var tall = MiniPlayerGeometry.Fit(1900, 9d / 16, 0, main.Size);
        Require(tall.Height <= 1040 * 0.9 + 1 && Math.Abs(tall.Width / tall.Height - 9d / 16) < 0.01, $"A tall picture is limited by the screen: {tall}");
        Require(MiniPlayerGeometry.Fit(480, 16d / 9, 44, main.Size) == new Size(480, 314), "A bar above the picture adds to the height");

        var size = new Size(480, 270);
        Require(MiniPlayerGeometry.Place(size, null, all, main) == new Rect(1416, 746, 480, 270), "First use: lower right");
        Require(MiniPlayerGeometry.Place(size, new Point(-2000, 300), all, main) == new Rect(-2000, 300, 480, 270), "A remembered place on another screen");
        Require(MiniPlayerGeometry.Place(size, new Point(1750, 900), all, main) == new Rect(1750, 900, 480, 270), "Partly outside, but reachable: the user's choice");
        Require(main.Contains(MiniPlayerGeometry.Place(size, new Point(5000, 5000), all, main)), "A place that no longer exists");
        Require(left.Contains(MiniPlayerGeometry.Place(size, new Point(-2600, 4000), all, main)), "goes to the nearest screen");
        Require(main.Contains(MiniPlayerGeometry.Place(size, new Point(double.NaN, 5), all, main)), "A damaged place");
        Require(MiniPlayerGeometry.Reshape(new Rect(1416, 746, 480, 270), new Size(480, 360), all) == new Rect(1416, 680, 480, 360), "A taller picture stays on its screen");

        // Dragging: the shape holds and the opposite side stays.
        foreach (var edge in Enumerable.Range(1, 8))
        {
            Rect start = new(500, 400, 480, 270), proposed = edge switch
            {
                1 => new(400, 400, 580, 270), 2 => new(500, 400, 580, 270), 3 => new(500, 340, 480, 330), 4 => new(400, 390, 580, 280),
                5 => new(500, 390, 580, 280), 6 => new(500, 400, 480, 330), 7 => new(400, 400, 580, 280), _ => new(500, 400, 580, 280)
            };
            var next = MiniPlayerGeometry.Resize(edge, proposed, 16d / 9, 0, 320, new Size(1920, 1040));
            Require(Math.Abs(next.Width / next.Height - 16d / 9) < 0.01, $"Edge {edge} lost the shape: {next}");
            Require(edge is 1 or 4 or 7 ? Math.Abs(next.Right - start.Right) <= 1 : next.Left == start.Left, $"Edge {edge} moved the other side: {next}");
            Require(edge is 3 or 4 or 5 ? Math.Abs(next.Bottom - start.Bottom) <= 1 : next.Top == start.Top, $"Edge {edge} moved the other end: {next}");
            Require(next.Width > 500, $"Edge {edge} did not resize");
        }

        Require(MiniPlayerGeometry.Resize(2, new Rect(0, 0, 90, 270), 16d / 9, 0, 320, main.Size).Width == 320, "The smallest width while dragging");
        Require(MiniPlayerGeometry.Resize(8, new Rect(0, 0, 9000, 270), 16d / 9, 0, 320, main.Size).Height <= 1040, "The largest size while dragging");

        foreach (var (w, h, turn, aspect) in new (string?, string?, string?, double)[]
                 { ("1920", "1080", "0", 1.7778), ("853", "480", null, 1.7771), ("1280", "720", "270", 0.5625), ("1280", "720", "90", 0.5625), ("1280", "720", "180", 1.7778), (null, "720", "0", 0), ("0", "0", "0", 0), ("99999", "2", "0", 0) })
            Require(DisplayAspect.Calculate(w, h, turn) == aspect, $"Shape of {w}x{h} turned {turn}: {DisplayAspect.Calculate(w, h, turn)}");
    }

    private static PlaybackSnapshot Film(PlaybackState state = PlaybackState.Playing, string name = "The Long Harbor (1987)", long request = 7, double position = 5, double aspect = 16d / 9, string? source = null) =>
        new(state, source ?? $@"C:\presentation-fixture\{name}.mkv", name, TimeSpan.FromSeconds(position), TimeSpan.FromMinutes(118), 68, false) { RequestId = request, DisplayAspect = aspect };

    private static readonly MediaTrack[] FilmTracks =
        [new(1, MediaTrackKind.Video, "", null, "h264", "1920×1080 • 24 fps", true, false, true), new(1, MediaTrackKind.Audio, "English", "eng", "ac3", "5.1", true, false, true)];

    // The lookup itself has its own suite. Here only its answer matters.
    private static void Confirm(MainViewModel vm, int? id, string title, int? year, string overview, string kind = "movie")
    {
        var poster = new WriteableBitmap(20, 30, 96, 96, PixelFormats.Bgr32, null);
        poster.Freeze();
        typeof(MainViewModel).GetMethod("ApplyIdentity", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [new TmdbMediaResult(poster, id, kind, title, year, overview)]);
    }

    public static async Task<int> RunMediaRevealFlowChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }
        var clock = TimeSpan.Zero;
        async Task<(MainViewModel, PlaybackDouble)> OpenAsync(PresentationLayout layout, PlaybackSnapshot film)
        {
            var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
            vm.PresentationLayout = layout;
            backend.Tracks = FilmTracks;
            backend.Publish(film with { State = PlaybackState.Loading, Position = TimeSpan.Zero });
            return (vm, backend);
        }

        bool Tick(MainViewModel vm, double seconds = 0.1, bool held = false)
        {
            clock += TimeSpan.FromSeconds(seconds);
            vm.Reveal.Update(clock, vm.GetRevealFacts(held, hasRoom: true));
            return vm.Reveal.IsVisible;
        }

        var (vm, backend) = await OpenAsync(PresentationLayout.Immersive, Film());
        try
        {
            Check(!Tick(vm, 20), "Loading must not introduce anything");
            backend.Publish(Film(position: 0));
            Check(!Tick(vm, 20) && !Tick(vm, 20), "nor a file that is loaded but shows no picture yet");
            backend.Publish(Film(position: 0.2));
            Tick(vm);
            Check(Tick(vm, 1.6), "Playback introduces it");
            Check(vm is { MediaTitle: "The Long Harbor (1987)", MediaFacts: "Local file · 1 h 58 min", IsMediaConfirmed: false } && vm.NowPlayingOverview.Length == 0, $"Without a match only what is certain: {vm.MediaTitle} | {vm.MediaFacts}");
            Confirm(vm, null, "Guessed From File", 1987, "Old cache entry");
            Check(!vm.IsMediaConfirmed && vm.MediaTitle == "The Long Harbor (1987)", "A match without an id is a file name, not a fact");
            Tick(vm, 3);
            Confirm(vm, 5, "The Long Harbor", 1987, "Plot.");
            Check(vm is { MediaTitle: "The Long Harbor", MediaFacts: "1987 · 1 h 58 min · Film", IsMediaConfirmed: true }, $"A late match fills the card: {vm.MediaFacts}");
            Check(Tick(vm, 4.9) && !Tick(vm, 0.2), "and leaves five seconds for it");
            Confirm(vm, 5, "The Long Harbor", null, "Plot.", kind: "");
            Check(vm.MediaFacts == "1 h 58 min", $"What is unknown is left out: {vm.MediaFacts}");
            backend.Publish(Film(PlaybackState.Stopped));
            backend.Publish(Film(PlaybackState.Loading, request: 8));
            backend.Publish(Film(request: 8));
            Check(!Tick(vm, 2) && !Tick(vm, 2), "Playing it again does not introduce it again");

            backend.Publish(Film(PlaybackState.Loading, "Night Ferry (1991)", 9));
            Check(!vm.IsMediaConfirmed && vm.MediaTitle == "Night Ferry (1991)", $"Nothing of the previous film may remain: {vm.MediaTitle}");
            backend.Publish(Film(name: "Night Ferry (1991)", request: 9));
            Tick(vm);
            Check(Tick(vm, 2), "Another film is introduced");
            vm.OpenInfoCommand.Execute(null);
            Check(!Tick(vm) && vm.IsInfoOpen, "Opening the information replaces the card");
            vm.IsInfoOpen = false;
            Check(!Tick(vm, 1), "which does not come back");

            backend.Publish(Film(PlaybackState.Loading, "Third", 10));
            backend.Publish(Film(name: "Third", request: 10));
            Tick(vm);
            Check(Tick(vm, 2) && vm.TryStepBack() && !Tick(vm) && vm.HasActiveMedia, "Escape dismisses it");
            backend.Publish(Film(PlaybackState.Loading, "Fourth", 11));
            backend.Publish(Film(name: "Fourth", request: 11));
            Tick(vm);
            Tick(vm, 2);
            backend.Publish(Film(PlaybackState.Faulted, "Fourth", 11));
            Check(!vm.Reveal.IsVisible, "A failure ends it at once");

            // One disc, several titles: the drive reports sources and names that differ.
            backend.Publish(Film(PlaybackState.Loading, "HARBOR — Title 1", 12, source: @"Blu-ray disc • E:\ • title 1"));
            backend.Publish(Film(name: "HARBOR — Title 1", request: 12, source: @"Blu-ray disc • E:\ • title 1"));
            Tick(vm);
            Check(Tick(vm, 2) && vm.MediaFacts.StartsWith("Blu-ray", StringComparison.Ordinal), $"A disc is introduced: {vm.MediaFacts}");
            backend.Publish(Film(PlaybackState.Loading, "HARBOR — Title 3", 13, source: @"Blu-ray disc • E:\ • title 3"));
            backend.Publish(Film(name: "HARBOR — Title 3", request: 13, source: @"Blu-ray disc • E:\ • title 3"));
            Tick(vm, 20);
            Check(!Tick(vm, 2), "Another title of the same disc is not");

            backend.Publish(Stream(PlaybackState.Loading, request: 14));
            backend.Publish(Stream(PlaybackState.Playing, request: 14, position: 5, length: 600));
            Check(!Tick(vm, 2) && !Tick(vm, 2) && !vm.IsMediaConfirmed, "A network stream never is");

            vm.MediaRevealEnabled = false;
            backend.Publish(Film(PlaybackState.Loading, "Fifth", 15));
            backend.Publish(Film(name: "Fifth", request: 15));
            Check(!Tick(vm, 2) && !Tick(vm, 2), "It can be switched off");
            vm.MediaRevealEnabled = true;
            Check(!Tick(vm, 2), "Switching it on does not interrupt the current film");
            vm.MediaRevealSeconds = 4;
            backend.Publish(Film(PlaybackState.Loading, "Sixth", 16));
            backend.Publish(Film(name: "Sixth", request: 16));
            Tick(vm);
            Check(Tick(vm, 2) && Tick(vm, 3.9) && !Tick(vm, 0.2), "Its time can be chosen");
        }
        finally { await vm.ShutdownAsync(); }

        (vm, backend) = await OpenAsync(PresentationLayout.Basic, Film());
        try
        {
            backend.Publish(Film());
            Confirm(vm, 5, "The Long Harbor", 1987, "Plot.");
            Check(!Tick(vm, 2) && vm.MediaTitle == "The Long Harbor", "Basic updates its panel instead");
            vm.PresentationLayout = PresentationLayout.Immersive;
            Check(!Tick(vm, 2) && !Tick(vm, 2), "Changing the layout during the film does not introduce it");
        }
        finally { await vm.ShutdownAsync(); }

        (vm, backend) = await OpenAsync(PresentationLayout.Immersive, Film());
        try
        {
            vm.ToggleMiniPlayer();
            backend.Publish(Film());
            Check(!Tick(vm, 2) && !Tick(vm, 2), "The Mini Player shows no card");
            vm.ToggleMiniPlayer();
            Check(!Tick(vm, 2), "nor does leaving it");
        }
        finally { await vm.ShutdownAsync(); }

        Check(MainViewModel.Runtime(TimeSpan.FromSeconds(20)) is null && MainViewModel.Runtime(TimeSpan.FromMinutes(42.2)) == "42 min" && MainViewModel.Runtime(TimeSpan.FromMinutes(120)) == "2 h", "Running times");
        return passed;
    }

    public static async Task<int> RunSubtitleLiftChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }
        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        try
        {
            string Sent() => string.Join(" ", backend.SubtitleLifts);
            vm.SetSubtitleLift(14);
            vm.SetSubtitleLift(14.2);
            Check(Sent() == "14", $"One change, one command: {Sent()}");
            vm.SetSubtitleLift(0);
            Check(Sent() == "14 0", "Zero restores the position");

            var gate = backend.SubtitleLiftGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach (var step in new double[] { 14, 0, 14, 0, 20, 0 }) vm.SetSubtitleLift(step);
            Check(Sent() == "14 0 14", $"While the engine is busy nothing piles up: {Sent()}");
            backend.SubtitleLiftGate = null;
            gate.SetResult();
            await Task.Delay(100);
            Check(Sent() == "14 0 14 0", $"Then only the latest wish is sent: {Sent()}");

            backend.SubtitleLiftFailure = new InvalidOperationException("refused");
            vm.SetSubtitleLift(14);
            await Task.Delay(50);
            Check(!vm.HasProblem && backend.Snapshot.State != PlaybackState.Faulted, "A refusal is not a playback problem");
            backend.SubtitleLiftFailure = null;
            vm.SetSubtitleLift(0);
            Check(Sent().EndsWith(" 0", StringComparison.Ordinal), "and the next change still works");
        }
        finally { await vm.ShutdownAsync(); }

        return passed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInput { public int X, Y; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetStyle(nint window, int index);

    /// <summary>The real window and overlay windows. Playback is a stand-in and the pointer is supplied.</summary>
    public static async Task<int> RunMiniPlayerWindowChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }
        var (vm, backend, _, settings, _) = await NewStreamViewModelAsync();
        vm.ReduceMotion = true;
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
        string At() => $"{window.Left},{window.Top} {window.Width}x{window.Height}";
        OverlayWindow? Bar(OverlayRegion region) => window.Overlays.WindowFor(region);
        bool InFront(Window overlay)
        {
            for (var next = Handle(overlay); next != 0; next = GetWindow(next, 2)) if (next == Handle(window)) return true;
            return false;
        }

        try
        {
            window.Show();
            (window.Left, window.Top, window.Width, window.Height) = (60, 50, 1200, 760);
            vm.FullscreenControlsAutoHideSeconds = 1;
            vm.MediaRevealEnabled = false;
            await SettleAsync();
            Check(!vm.CanUseMiniPlayer && !vm.ToggleMiniPlayer() && !vm.IsMiniPlayer, "Without media there is no Mini Player");
            var host = (HwndHost)window.FindName("VideoHost");
            var surface = host.Handle;
            backend.Tracks = FilmTracks;
            backend.Publish(Film());
            await SettleAsync();
            vm.IsInfoOpen = true;
            vm.IsInfoPinned = true;
            await SettleAsync();

            var lifts = backend.SubtitleLifts.Count;
            vm.ToggleMiniPlayerCommand.Execute(null);
            await SettleAsync();
            Check(vm.IsMiniPlayer && window is { Width: 480, Height: 270, Topmost: true }, $"The usual size, always on top: {At()}");
            Check(window.Left + window.Width <= SystemParameters.WorkArea.Right && window.Top + window.Height <= SystemParameters.WorkArea.Bottom, $"On the screen: {At()}");
            var (main, video) = (Place(Handle(window)), Place(surface));
            Check(host.Handle == surface && (video.Left, video.Top, video.Right, video.Bottom) == (main.Left, main.Top, main.Right, main.Bottom), "The same picture fills it");
            Check(Bar(OverlayRegion.Top) is { IsShown: true, Topmost: true } top && Bar(OverlayRegion.Bottom) is { IsShown: true, Topmost: true } bottom && InFront(top) && InFront(bottom), "Its two bars are in front");
            Check(Bar(OverlayRegion.Left) is null && window.Overlays.RevealCard is null or { IsShown: false }, "and nothing else");
            Check(backend.SubtitleLifts.Count > lifts && backend.SubtitleLifts[^1] is > 10 and < 40, $"Subtitles move above the bar: {string.Join(" ", backend.SubtitleLifts)}");
            var transport = (TransportBar)Bar(OverlayRegion.Bottom)!.View;
            Check(((UIElement)transport.FindName("TimelineSlider")).IsVisible && !((UIElement)transport.FindName("MoreButtons")).IsVisible && ((UIElement)transport.FindName("DurationLabel")).IsVisible, "Play, position and mute only");
            await SettleAsync(1300);
            Check(!Bar(OverlayRegion.Top)!.IsVisible && !Bar(OverlayRegion.Bottom)!.IsVisible && backend.SubtitleLifts[^1] == 0, "Idle: only the picture, and subtitles are back in place");

            pointer = (new Point(window.Left + 100, window.Top + 200), Handle(window));
            await SettleAsync();
            pointer = (new Point(window.Left + 104, window.Top + 200), Handle(window));
            await SettleAsync();
            Check(Bar(OverlayRegion.Top)!.IsShown && Bar(OverlayRegion.Bottom)!.IsShown, "Both bars come and go together");
            pointer = null;

            // Moving, resizing, maximizing.
            nint Hit(nint target, int x, int y) => SendMessage(target, 0x84, 0, (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF)));
            main = Place(Handle(window));
            Check(Hit(surface, main.Left + 200, main.Top + 150) == -1 && Hit(Handle(window), main.Left + 200, main.Top + 150) == 2, "The picture moves the window");
            Check(Hit(Handle(window), main.Right - 2, main.Bottom - 2) == 17, "Its corner resizes it");
            var sides = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.StructureToPtr(new Edges { Left = main.Left, Top = main.Top, Right = main.Left + 640, Bottom = main.Top + 280 }, sides, false);
                SendMessage(Handle(window), 0x214, 8, sides);
                var limited = Marshal.PtrToStructure<Edges>(sides);
                Check((limited.Right - limited.Left, limited.Bottom - limited.Top) == (640, 360) && limited.Left == main.Left, $"Dragging keeps the shape: {limited.Right - limited.Left}x{limited.Bottom - limited.Top}");
            }
            finally { Marshal.FreeHGlobal(sides); }
            Check((GetStyle(Handle(window), -16) & 0x10000) == 0, "It cannot be maximized or snapped");

            // Another picture shape, and the narrowest size.
            backend.Publish(Film(aspect: 4d / 3));
            await SettleAsync();
            Check(window is { Width: 480, Height: 360 } && window.Top + window.Height <= SystemParameters.WorkArea.Bottom, $"It follows the picture: {At()}");
            backend.Publish(Film());
            await SettleAsync();
            backend.Publish(Film(aspect: 9d / 16));
            await SettleAsync();
            Check(window is { Width: 320, Height: 569 }, $"Upright video: {At()}");
            backend.Publish(Film());
            await SettleAsync();
            Check(window is { Width: 480, Height: 270 }, $"The chosen size survives it: {At()}");
            (window.Width, window.Height) = (320, 180);
            window.Overlays.RevealBars();
            await SettleAsync();
            Check(!((UIElement)transport.FindName("DurationLabel")).IsVisible && ((FrameworkElement)transport.FindName("TimelineSlider")).ActualWidth > 100, "A narrow window gives the numbers' space to the timeline");
            (window.Left, window.Top, window.Width, window.Height) = (300, 200, 400, 225);

            vm.IsMiniPlayerOnTop = false;
            window.Overlays.RevealBars();
            await SettleAsync();
            Check(!window.Topmost && Bar(OverlayRegion.Top) is { Topmost: false } free && InFront(free), "The pin works at once");
            vm.IsMiniPlayerOnTop = true;
            await SettleAsync();
            Check(window.Topmost && InFront(Bar(OverlayRegion.Top)!), "both ways");
            window.WindowState = WindowState.Minimized;
            await SettleAsync();
            Check(!window.Overlays.IsActive, "Minimized: nothing floats");
            window.WindowState = WindowState.Normal;
            await SettleAsync();
            Check(vm.IsMiniPlayer && window is { Width: 400, Height: 225 } && window.Overlays.IsActive, $"Restored as it was: {At()}");

            // Keys, and the way back.
            Check(!Transport(vm, System.Windows.Input.Key.I) && !Transport(vm, System.Windows.Input.Key.T) && !vm.IsOptionsOpen, "No panels here");
            Check(Transport(vm, System.Windows.Input.Key.P) && !vm.IsMiniPlayer, "P leads back");
            await SettleAsync();
            Check(window is { Left: 60, Top: 50, Width: 1200, Height: 760, Topmost: false, MinWidth: 820 } && host.Handle == surface, $"to exactly the window before: {At()}");
            Check((GetStyle(Handle(window), -16) & 0x10000) != 0 && Hit(surface, Place(Handle(window)).Left + 300, Place(Handle(window)).Top + 300) != -1, "with its normal behavior");
            Check(vm.IsInfoOpen && vm.IsInfoPinned && Bar(OverlayRegion.Left) is { IsShown: true }, "and the panel that was pinned");
            vm.IsInfoOpen = false;
            Check(Transport(vm, System.Windows.Input.Key.P) && vm.IsMiniPlayer, "P also leads there");
            await SettleAsync();
            Check(window is { Left: 300, Top: 200, Width: 400, Height: 225 }, $"at its remembered place: {At()}");

            // Between the two temporary shapes.
            vm.ToggleFullscreenCommand.Execute(null);
            await SettleAsync();
            Check(vm.IsFullscreen && !vm.IsMiniPlayer && window.Width > 1000, "Fullscreen replaces it");
            vm.ToggleMiniPlayer();
            await SettleAsync();
            Check(vm.IsMiniPlayer && !vm.IsFullscreen && window is { Left: 300, Top: 200, Width: 400, Height: 225 }, $"and gives it back unchanged: {At()}");
            Check(Transport(vm, System.Windows.Input.Key.Escape) && !vm.IsMiniPlayer, "Escape is one step back");
            await SettleAsync();
            Check(window is { Left: 60, Top: 50, Width: 1200, Height: 760 }, $"The normal window survives both: {At()}");

            vm.PresentationLayout = PresentationLayout.Basic;
            await SettleAsync();
            (window.Width, window.Height) = (1100, 700);
            vm.ToggleMiniPlayer();
            await SettleAsync();
            Check(window is { Width: 400, Height: 225 } && !((UIElement)window.FindName("TransportDeck")).IsVisible && !((UIElement)window.FindName("SidePanel")).IsVisible, $"From Basic too: {At()}");
            vm.ToggleMiniPlayer();
            await SettleAsync();
            Check(vm.PresentationLayout == PresentationLayout.Basic && window is { Width: 1100, Height: 700 } && ((UIElement)window.FindName("TransportDeck")).IsVisible, $"and back to Basic: {At()}");
            Check(backend.Stops == 0 && backend.SeekPositions.Count == 0 && host.Handle == surface && vm.PositionSeconds == 5, "Playback noticed nothing of all this");

            // Leaving because there is nothing left to show.
            vm.PresentationLayout = PresentationLayout.Immersive;
            vm.ToggleMiniPlayer();
            await SettleAsync();
            vm.CloseMiniPlayerCommand.Execute(null);
            Check(backend.Stops == 1, "Close stops playback");
            backend.Publish(Film(PlaybackState.Stopped));
            await SettleAsync();
            Check(!vm.IsMiniPlayer && window.Width == 1100 && !window.Overlays.IsActive, "and returns to the start screen");
            backend.Publish(Film(PlaybackState.Loading, request: 8));
            backend.Publish(Film(request: 8));
            vm.ToggleMiniPlayer();
            await SettleAsync();
            backend.Publish(Film(PlaybackState.Faulted, request: 8));
            await SettleAsync();
            Check(!vm.IsMiniPlayer, "A failure is shown where there is room for it");

            backend.Publish(Film(PlaybackState.Loading, request: 9));
            backend.Publish(Film(request: 9));
            vm.ToggleMiniPlayer();
            await SettleAsync();
            (window.Left, window.Top) = (320, 210);
            await SettleAsync();
            window.Close();
            await vm.ShutdownAsync();
            Check(settings.Saved is { MiniPlayerWidth: 400, MiniPlayerLeft: 320, MiniPlayerTop: 210, MiniPlayerAlwaysOnTop: true, WindowWidth: 1100 }, $"Closing here saves both windows: {settings.Saved?.MiniPlayerWidth} at {settings.Saved?.MiniPlayerLeft},{settings.Saved?.MiniPlayerTop}; {settings.Saved?.WindowWidth}");
        }
        finally
        {
            window.Close();
            await vm.ShutdownAsync();
        }

        return passed;
    }

    private static bool Transport(MainViewModel vm, System.Windows.Input.Key key) => ParallaxStudio.App.Common.TransportKeyboardShortcuts.TryHandle(vm, key);
}
