using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using ParallaxStudio.App.Interop;
using ParallaxStudio.App.Services;

namespace ParallaxStudio.App.Presentation;

/// <summary>One group of controls floating over the video. It fades, and is fully hidden when faded.</summary>
public partial class OverlayWindow : Window
{
    private static readonly TimeSpan FadeIn = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(240);
    private readonly Vector _slideFrom;
    private bool _shown;

    public OverlayWindow(string name, UIElement content, Vector slideFrom)
    {
        InitializeComponent();
        _slideFrom = slideFrom;
        Host.Content = content;
        AutomationProperties.SetName(this, name);
        FollowTheme();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WindowProc);
    }

    /// <summary>The main window while it can be resized at its edges; zero otherwise.</summary>
    internal nint ResizableWindow { get; set; }

    internal UIElement View => (UIElement)Host.Content;
    internal bool IsShown => _shown;
    internal nint Handle => new WindowInteropHelper(this).Handle;

    internal void UseHeader(string text, string pinPath, ICommand close)
    {
        Header.Visibility = Visibility.Visible;
        HeaderText.Text = text;
        PinButton.SetBinding(ToggleButton.IsCheckedProperty, new Binding(pinPath) { Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(PinButton, $"Keep {text.ToLowerInvariant()} open");
        AutomationProperties.SetName(CloseButton, $"Close {text.ToLowerInvariant()}");
        CloseButton.Command = close;
    }

    internal void SetHeader(string text) => HeaderText.Text = text;

    /// <summary>Muted text is too faint over moving pictures, so it uses the secondary color here.</summary>
    internal void FollowTheme()
    {
        var secondary = Application.Current.FindResource("TextSecondaryBrush");
        Resources["TextMutedBrush"] = secondary;
        Resources["EyebrowBrush"] = secondary;
    }

    internal void Fade(bool show, Action? hidden = null)
    {
        if (show == _shown) return;
        _shown = show;
        var instant = StudioAppearanceService.Motion.ReduceMotion;
        if (show && !IsVisible) Show();
        if (instant)
        {
            Animate(null, show ? 1 : 0, default);
            if (!show) Hide();
            hidden?.Invoke();
            return;
        }

        var fade = Animate(show ? FadeIn : FadeOut, show ? 1 : 0, show ? default : _slideFrom);
        if (show) return;
        fade!.Completed += (_, _) =>
        {
            if (_shown) return;
            Hide();
            hidden?.Invoke();
        };
        Surface.BeginAnimation(OpacityProperty, fade);
    }

    // The fade-out is started by the caller, once its completion is wired.
    private DoubleAnimation? Animate(TimeSpan? duration, double opacity, Vector offset)
    {
        if (duration is not { } time)
        {
            Surface.BeginAnimation(OpacityProperty, null);
            Surface.Opacity = opacity;
            Slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
            Slide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
            (Slide.X, Slide.Y) = (0, 0);
            return null;
        }

        var ease = new CubicEase { EasingMode = opacity > 0 ? EasingMode.EaseOut : EasingMode.EaseIn };
        DoubleAnimation To(double value) => new(value, time) { EasingFunction = ease };
        if (opacity > 0 && Surface.Opacity < 0.05) (Slide.X, Slide.Y) = (_slideFrom.X, _slideFrom.Y);
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, To(offset.X));
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, To(offset.Y));
        var fade = To(opacity);
        if (opacity > 0) Surface.BeginAnimation(OpacityProperty, fade);
        return fade;
    }

    private nint WindowProc(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WindowEdges.HitTestMessage || !WindowEdges.Contains(ResizableWindow, lParam)) return 0;
        handled = true;
        return WindowEdges.Transparent;
    }
}
