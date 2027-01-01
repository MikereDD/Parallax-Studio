using System.Runtime.InteropServices;
using System.Windows;

namespace ParallaxStudio.App.Interop;

/// <summary>Monitor geometry in pixels, as Windows reports it.</summary>
internal static class Monitors
{
    private const uint DefaultToNearest = 2;

    public readonly record struct Monitor(Int32Rect Bounds, Int32Rect WorkArea);

    public static Monitor? Nearest(nint window) => Read(MonitorFromWindow(window, DefaultToNearest));

    public static IReadOnlyList<Monitor> All()
    {
        var found = new List<Monitor>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            if (Read(monitor) is { } item) found.Add(item);
            return true;
        }, 0);
        return found;
    }

    private static Monitor? Read(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != 0 && GetMonitorInfo(monitor, ref info) ? new(info.Monitor.ToRect(), info.WorkArea.ToRect()) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly Int32Rect ToRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }

    private delegate bool MonitorCallback(nint monitor, nint deviceContext, nint rectangle, nint parameter);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint windowHandle, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint deviceContext, nint clip, MonitorCallback callback, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo monitorInfo);
}
