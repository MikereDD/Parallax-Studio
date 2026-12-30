namespace ParallaxStudio.App.Presentation;

public enum OverlayRegion { Top, Bottom, Left, Right }

/// <summary>The pointer relative to the video area, and the region it is on, if any.</summary>
public readonly record struct OverlayPointer(double X, double Y, double Width, double Height, OverlayRegion? Over);

/// <summary>
/// Decides which regions are shown over the video. It has no timer and no windows: the caller supplies
/// the time and the facts, so every rule can be tested on its own.
/// </summary>
public sealed class OverlayVisibility
{
    private const double EdgeWidth = 16;
    private static readonly TimeSpan EdgeRest = TimeSpan.FromMilliseconds(200);

    private readonly TimeSpan?[] _lastUse = new TimeSpan?[4];
    private readonly bool[] _pinned = new bool[4];
    private readonly bool[] _visible = new bool[4];
    private (double X, double Y)? _lastPosition;
    private TimeSpan _lastMove;
    private (OverlayRegion Side, TimeSpan Since)? _resting;
    private OverlayRegion? _dismissedAtEdge;

    public TimeSpan IdleTime { get; set; } = TimeSpan.FromSeconds(3);
    public bool RevealOnMovement { get; set; } = true;

    /// <summary>Keeps the top and bottom regions on screen, for people who do not want controls to hide.</summary>
    public bool KeepBars { get; set; }

    /// <summary>A small window: both bars show and hide together, and there are no side regions.</summary>
    public bool IsCompact { get; set; }

    public bool IsVisible(OverlayRegion region) => _visible[(int)region];
    public bool IsPinned(OverlayRegion region) => _pinned[(int)region];

    /// <summary>Nothing is shown and the pointer has not moved for the idle time.</summary>
    public bool IsQuiet(TimeSpan now) => !_visible.Contains(true) && now - _lastMove >= IdleTime;

    public void Reveal(OverlayRegion region, TimeSpan now) => _lastUse[(int)region] = now;

    public void Close(OverlayRegion region)
    {
        _lastUse[(int)region] = null;
        _pinned[(int)region] = false;
        // A panel closed at the edge must not reopen while the pointer is still there.
        if (region is OverlayRegion.Left or OverlayRegion.Right) _dismissedAtEdge = region;
        _resting = null;
    }

    public void SetPinned(OverlayRegion region, bool pinned, TimeSpan now)
    {
        _pinned[(int)region] = pinned;
        Reveal(region, now);
    }

    public void Reset()
    {
        Array.Clear(_lastUse);
        Array.Clear(_pinned);
        Array.Clear(_visible);
        _resting = null;
        _dismissedAtEdge = null;
        _lastPosition = null;
    }

    /// <param name="pointer">Null when the pointer is outside, or over another application's window.</param>
    /// <param name="held">Regions in use: a held button, an open menu or keyboard focus.</param>
    public void Update(TimeSpan now, OverlayPointer? pointer, IReadOnlySet<OverlayRegion> held)
    {
        if (pointer is { } p)
        {
            // The first position is where the pointer happens to be, not a movement.
            var moved = _lastPosition is { } last && last != (p.X, p.Y);
            _lastPosition = (p.X, p.Y);
            if (moved) _lastMove = now;
            if (p.Over is { } over)
            {
                Use(over, now);
                _resting = null;
            }
            else
            {
                if (moved && RevealOnMovement) Use(p.Y < p.Height / 2 ? OverlayRegion.Top : OverlayRegion.Bottom, now);
                if (!IsCompact) RestAtEdge(p, now);
            }
        }
        else
        {
            _lastPosition = null;
            _resting = null;
        }

        foreach (var region in held) Use(region, now);
        for (var i = 0; i < _visible.Length; i++)
            _visible[i] = _pinned[i] || (KeepBars && (OverlayRegion)i is OverlayRegion.Top or OverlayRegion.Bottom) ||
                _lastUse[i] is { } used && now - used < IdleTime;
    }

    private void Use(OverlayRegion region, TimeSpan now)
    {
        Reveal(region, now);
        if (IsCompact) Reveal(region == OverlayRegion.Top ? OverlayRegion.Bottom : OverlayRegion.Top, now);
    }

    private void RestAtEdge(OverlayPointer p, TimeSpan now)
    {
        OverlayRegion? side = p.X <= EdgeWidth ? OverlayRegion.Left : p.X >= p.Width - EdgeWidth ? OverlayRegion.Right : null;
        if (side is null)
        {
            _resting = null;
            _dismissedAtEdge = null;
            return;
        }

        if (!RevealOnMovement || side == _dismissedAtEdge) return;
        if (_resting?.Side != side) _resting = (side.Value, now);
        else if (now - _resting.Value.Since >= EdgeRest) Reveal(side.Value, now);
    }
}
