using System.Runtime.InteropServices;

namespace ParallaxStudio.App.Interop;

/// <summary>
/// Native video and overlay windows reach the edge of the main window and would otherwise take the
/// pointer there, so the window could not be resized. They let the outer few pixels through.
/// </summary>
internal static class WindowEdges
{
    public const int HitTestMessage = 0x0084;
    public const int Transparent = -1;
    private const int Thickness = 7;

    /// <param name="mainWindow">The resizable window whose edges count, in the same thread.</param>
    /// <param name="packedPoint">Screen position as Windows passes it with the hit test.</param>
    public static bool Contains(nint mainWindow, nint packedPoint)
    {
        if (mainWindow == 0 || !GetWindowRect(mainWindow, out var window)) return false;
        var x = (short)(packedPoint & 0xFFFF);
        var y = (short)((packedPoint >> 16) & 0xFFFF);
        return x < window.Left + Thickness || x >= window.Right - Thickness || y < window.Top + Thickness || y >= window.Bottom - Thickness;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);
}
