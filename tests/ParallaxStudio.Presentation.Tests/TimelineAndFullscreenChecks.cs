using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ParallaxStudio.App;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.App.Views;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;

internal static partial class ViewModelChecks
{
    // The real slider and its real handlers, in a window that is never shown.
    private static async Task<int> WithTimelineAsync(bool floating, Func<Action<bool, string>, MainViewModel, PlaybackDouble, Slider, Thumb, Task> checks)
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }

        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        vm.PresentationLayout = PresentationLayout.Basic; // docked controls
        var main = floating ? null : new MainWindow(vm);
        var transport = main?.DockedTransport ?? new TransportBar();
        Window window = main ?? (Window)new OverlayWindow("Playback controls", transport, default) { DataContext = vm };
        try
        {
            backend.Publish(Stream(PlaybackState.Playing, position: 100, length: 600));
            await vm.OpenNetworkAsync(StreamAddress);
            var content = (FrameworkElement)window.Content;
            await content.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            content.Measure(new Size(1380, 860));
            content.Arrange(new Rect(0, 0, 1380, 860));
            content.UpdateLayout();
            var slider = (Slider)transport.FindName("TimelineSlider");
            var thumb = Descendants(slider).OfType<Thumb>().Single();
            Check(slider.Value == 100 && slider.Maximum == 600 && slider.ActualWidth > 100, "Precondition: the timeline shows the stream");
            await checks(Check, vm, backend, slider, thumb);
        }
        finally
        {
            window.Content = null;
            await vm.ShutdownAsync();
        }

        return passed;
    }

    private static void Drag(Thumb thumb, params double[] moves)
    {
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
        foreach (var move in moves) thumb.RaiseEvent(new DragDeltaEventArgs(move, 0));
        thumb.RaiseEvent(new DragCompletedEventArgs(moves.Sum(), 0, false));
    }

    /// <summary>Pressing and releasing the handle is not a seek (COR-01).</summary>
    public static Task<int> RunHandleClickChecksAsync(bool floating) => WithTimelineAsync(floating, async (check, vm, backend, slider, thumb) =>
    {
        const string file = @"C:\presentation-fixture\local.mkv";
        foreach (var snapshot in new[]
                 {
                     Stream(PlaybackState.Playing, position: 120, length: 600), Stream(PlaybackState.Paused, position: 130, length: 600),
                     Playing(file, "Local film") with { RequestId = 40, Position = TimeSpan.FromSeconds(140) }
                 })
        {
            backend.Publish(snapshot);
            var position = snapshot.Position.TotalSeconds;
            check(slider.Value == position, $"Precondition: {snapshot.State} at {position}");
            var status = vm.StatusText;
            Drag(thumb);
            await Task.Delay(300);
            check(backend.SeekPositions.Count == 0 && backend.RelativeSeeks == 0, $"{snapshot.State}, {snapshot.Source}: a click on the handle must not seek");
            check(vm.StatusText == status, $"A click on the handle must leave the status alone: '{status}' became '{vm.StatusText}'");
            check(!vm.IsScrubbing, "Releasing the handle must end scrubbing");
            backend.Publish(snapshot with { Position = TimeSpan.FromSeconds(position + 5) });
            check(slider.Value == position + 5, "The timeline must follow playback again");
        }
    });

    /// <summary>A drag still seeks once, to where the handle was released.</summary>
    public static Task<int> RunHandleDragChecksAsync(bool floating) => WithTimelineAsync(floating, async (check, vm, backend, slider, thumb) =>
    {
        Drag(thumb, 40, 60);
        await Task.Delay(50);
        check(backend.SeekPositions.Count == 1 && backend.SeekPositions[0] > 105 && backend.SeekPositions[0] < 595, $"One seek after a drag: {string.Join(", ", backend.SeekPositions)}");
        check(backend.SeekPositions[0] == vm.ScrubPosition && vm.StatusText.StartsWith("Seeking to", StringComparison.Ordinal) && !vm.IsScrubbing, $"The seek goes to the released position: {vm.StatusText}");

        // Playback goes on during a drag. The handle must stay with the pointer.
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
        thumb.RaiseEvent(new DragDeltaEventArgs(30, 0));
        var held = slider.Value;
        backend.Publish(Stream(PlaybackState.Playing, position: 101, length: 600));
        check(slider.Value == held, "Playback must not move a held handle");
        thumb.RaiseEvent(new DragCompletedEventArgs(30, 0, false));
        check(backend.SeekPositions.Count == 2 && backend.SeekPositions[1] == held, "A drag during playback seeks once");

        // A click directly after a drag must not repeat the seek of the drag.
        Drag(thumb);
        check(backend.SeekPositions.Count == 2, "A later click must not repeat an earlier drag");
    });

    public static void FullscreenGeometryChecks()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        // Taskbar at each edge, hidden, and a monitor left of and above the primary one.
        foreach (var (name, monitor, work, maximized) in new (string, Int32Rect, Int32Rect, Int32Rect)[]
                 {
                     ("bottom", new(0, 0, 2560, 1440), new(0, 0, 2560, 1392), new(0, 0, 2560, 1392)),
                     ("top", new(0, 0, 1920, 1080), new(0, 48, 1920, 1032), new(0, 48, 1920, 1032)),
                     ("left", new(2560, 0, 2560, 1440), new(2622, 0, 2498, 1440), new(62, 0, 2498, 1440)),
                     ("right", new(0, 0, 1920, 1080), new(0, 0, 1858, 1080), new(0, 0, 1858, 1080)),
                     ("negative origin", new(-2560, -66, 2560, 1600), new(-2560, -66, 2560, 1552), new(0, 0, 2560, 1552)),
                     ("no taskbar", new(0, 0, 1920, 1080), new(0, 0, 1920, 1080), new(0, 0, 1920, 1080))
                 })
        {
            Check(FullscreenGeometry.MaximumBounds(monitor, work, false) == maximized, $"{name}: a maximized window must end at the work area");
            Check(FullscreenGeometry.MaximumBounds(monitor, work, true) == new Int32Rect(0, 0, monitor.Width, monitor.Height), $"{name}: fullscreen must cover the monitor");
            foreach (var scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0 })
            {
                var units = FullscreenGeometry.ToWindowUnits(monitor, new DpiScale(scale, scale));
                Check((int)Math.Round(units.X * scale) == monitor.X && (int)Math.Round(units.Y * scale) == monitor.Y &&
                    (int)Math.Round(units.Width * scale) == monitor.Width && (int)Math.Round(units.Height * scale) == monitor.Height,
                    $"{name} at {scale:P0}: {units} must be exactly the monitor");
            }
        }

        Check(FullscreenGeometry.ToWindowUnits(new(0, 0, 3840, 2160), new DpiScale(1.5, 1.5)) == new Rect(0, 0, 2560, 1440), "4K at 150% is 2560x1440 units");
    }

    /// <summary>Asks the real window procedure for its limits, as Windows does before it sizes the window (OA-F2).</summary>
    public static async Task<int> RunFullscreenWindowChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }

        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        var window = new MainWindow(vm);
        var procedure = typeof(MainWindow).GetMethod("WindowProc", BindingFlags.NonPublic | BindingFlags.Instance)!;
        (int Width, int Height) Limit()
        {
            var memory = Marshal.AllocHGlobal(40); // MINMAXINFO: five points
            try
            {
                Marshal.Copy(new int[10], 0, memory, 10);
                procedure.Invoke(window, [(nint)0, 0x0024, (nint)0, memory, false]);
                return (Marshal.ReadInt32(memory, 32), Marshal.ReadInt32(memory, 36));
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        try
        {
            // The window has no handle yet, so all of this refers to the primary monitor.
            var dpi = VisualTreeHelper.GetDpi(window);
            (int, int) Pixels(double width, double height) => ((int)Math.Round(width * dpi.DpiScaleX), (int)Math.Round(height * dpi.DpiScaleY));
            var monitor = Pixels(SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            var workArea = Pixels(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);
            vm.FullscreenHideTransport = false; // the floating controls need a shown owner
            backend.Publish(Stream(PlaybackState.Playing, position: 1, length: 600));
            Check(Limit() == workArea, $"A normal or maximized window ends at the work area: {Limit()}, not {workArea}");
            vm.ToggleFullscreenCommand.Execute(null);
            Check(vm.IsFullscreen && Limit() == monitor, $"Fullscreen must be allowed to cover the taskbar: {Limit()}, not {monitor}");
            Check(Pixels(window.Width, window.Height) == monitor && window.Left == 0 && window.Top == 0, $"Fullscreen must ask for exactly the monitor: {window.Left},{window.Top} {window.Width}x{window.Height}");
            vm.ToggleFullscreenCommand.Execute(null);
            Check(!vm.IsFullscreen && Limit() == workArea, "The work area limit must return with the normal window");

            // The same window at other display scalings: fewer units, the same pixels.
            foreach (var scale in new[] { 1.25, 1.5, 2.0 })
            {
                VisualTreeHelper.SetRootDpi(window, new DpiScale(scale, scale));
                vm.ToggleFullscreenCommand.Execute(null);
                var asked = ((int)Math.Round(window.Width * scale), (int)Math.Round(window.Height * scale));
                vm.ToggleFullscreenCommand.Execute(null);
                Check(asked == monitor, $"Fullscreen at {scale:P0} asks for {asked} pixels, not {monitor}");
            }
        }
        finally
        {
            if (vm.IsFullscreen) vm.ToggleFullscreenCommand.Execute(null);
            window.Content = null;
            await vm.ShutdownAsync();
        }

        return passed;
    }
}
