using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ParallaxStudio.App.Interop;

public sealed class VideoSurfaceHost : HwndHost
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int SsBlackRect = 0x00000004;
    private const int SsNotify = 0x00000100;
    private const int WmLButtonUp = 0x0202;
    private nint _handle;
    private DateTime _lastClickUtc = DateTime.MinValue;

    /// <summary>The window that is resized at its edges while video fills it; zero when the video is not at an edge.</summary>
    public nint ResizableWindow { get; set; }

    /// <summary>The Mini Player is moved by its picture: the window behind it takes the pointer.</summary>
    public bool IsPointerPassedOn { get; set; }

    public event EventHandler<VideoHandleCreatedEventArgs>? HandleCreated;
    public event EventHandler? DoubleClicked;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _handle = CreateWindowEx(
            0,
            "STATIC",
            string.Empty,
            WsChild | WsVisible | SsBlackRect | SsNotify,
            0,
            0,
            1,
            1,
            hwndParent.Handle,
            nint.Zero,
            nint.Zero,
            nint.Zero);

        if (_handle == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the native video surface.");
        }

        Dispatcher.BeginInvoke(new Action(() => HandleCreated?.Invoke(this, new VideoHandleCreatedEventArgs(_handle))));
        return new HandleRef(this, _handle);
    }

    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WindowEdges.HitTestMessage && (IsPointerPassedOn || WindowEdges.Contains(ResizableWindow, lParam)))
        {
            handled = true;
            return WindowEdges.Transparent;
        }

        if (msg == WmLButtonUp)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastClickUtc).TotalMilliseconds <= GetDoubleClickTime())
            {
                _lastClickUtc = DateTime.MinValue;
                DoubleClicked?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                _lastClickUtc = now;
            }
        }

        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        if (hwnd.Handle != nint.Zero)
        {
            DestroyWindow(hwnd.Handle);
        }
        _handle = nint.Zero;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(
        int extendedStyle,
        string className,
        string windowName,
        int style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint parameter);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hwnd);
}