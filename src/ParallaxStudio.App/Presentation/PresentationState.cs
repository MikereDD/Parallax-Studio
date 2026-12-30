using ParallaxStudio.App.Common;

namespace ParallaxStudio.App.Presentation;

/// <summary>How the interface is arranged. The user's lasting preference.</summary>
public enum PresentationLayout { Immersive, Basic }

/// <summary>What the window currently is. Temporary, and independent of the layout.</summary>
public enum WindowShape { Normal, Fullscreen, Mini }

public sealed class WindowShapeChangedEventArgs(WindowShape previous, WindowShape current) : EventArgs
{
    public WindowShape Previous { get; } = previous;
    public WindowShape Current { get; } = current;
}

/// <summary>
/// The single record of layout and window shape. One shape at a time, so fullscreen and Mini Player
/// can never overlap, and leaving either always returns to the normal window in the chosen layout.
/// It knows nothing about windows or playback.
/// </summary>
public sealed class PresentationState : ObservableObject
{
    private PresentationLayout _layout;
    private WindowShape _shape;

    public event EventHandler<WindowShapeChangedEventArgs>? ShapeChanged;

    public PresentationLayout Layout
    {
        get => _layout;
        set => SetProperty(ref _layout, value);
    }

    public WindowShape Shape => _shape;
    public bool IsFullscreen => _shape == WindowShape.Fullscreen;
    public bool IsMini => _shape == WindowShape.Mini;

    public bool TrySetShape(WindowShape shape)
    {
        if (shape == _shape) return false;
        var previous = _shape;
        _shape = shape;
        OnPropertyChanged(nameof(Shape));
        if (previous == WindowShape.Fullscreen || shape == WindowShape.Fullscreen) OnPropertyChanged(nameof(IsFullscreen));
        if (previous == WindowShape.Mini || shape == WindowShape.Mini) OnPropertyChanged(nameof(IsMini));
        ShapeChanged?.Invoke(this, new(previous, shape));
        return true;
    }

    public void ToggleFullscreen() => TrySetShape(IsFullscreen ? WindowShape.Normal : WindowShape.Fullscreen);
    public void ToggleMini() => TrySetShape(IsMini ? WindowShape.Normal : WindowShape.Mini);

    /// <summary>Unknown or missing values mean the default, Immersive.</summary>
    public static PresentationLayout ParseLayout(string? value) =>
        value == nameof(PresentationLayout.Basic) ? PresentationLayout.Basic : PresentationLayout.Immersive;
}
