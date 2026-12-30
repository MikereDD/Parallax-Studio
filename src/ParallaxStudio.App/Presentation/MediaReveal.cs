namespace ParallaxStudio.App.Presentation;

/// <param name="Item">Identity of the current media, the same for every title of one disc.</param>
/// <param name="IsPlaying">The picture is running, not merely requested.</param>
/// <param name="IsAllowed">Nothing speaks against a card: right presentation, switched on, information not already open.</param>
/// <param name="AreDetailsReady">The lookup has finished, with or without a match, and the tracks are known.</param>
/// <param name="IsHeld">The pointer is on the card.</param>
public readonly record struct RevealFacts(string? Item, bool IsPlaying, bool IsAllowed, bool AreDetailsReady, bool IsHeld);

/// <summary>
/// Decides when the card that introduces a film appears. Like <see cref="OverlayVisibility"/> it has no
/// timer and no window. One item gets one chance: whatever ends it, the card does not return by itself.
/// </summary>
public sealed class MediaReveal
{
    private static readonly TimeSpan DetailsWait = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan LateReadingTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AfterHold = TimeSpan.FromSeconds(1.5);

    private readonly HashSet<string> _introduced = new(StringComparer.Ordinal);
    private TimeSpan? _playingSince;
    private TimeSpan _until;
    private TimeSpan _now;
    private string? _item;
    private bool _waiting;

    public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(6);
    public bool IsVisible { get; private set; }

    /// <summary>New media was opened. A card for the previous one ends at once.</summary>
    public void Begin(string? item)
    {
        // A disc can report its final source a moment after it started. That is still the same item.
        if (item is not null && item == _item && (IsVisible || _waiting)) return;
        End();
        _item = item;
        _waiting = true;
    }

    /// <summary>Playback stopped or failed, something else took over, or the user is done with the card.</summary>
    public void End()
    {
        IsVisible = false;
        _waiting = false;
        _playingSince = null;
    }

    /// <summary>A match was confirmed. If the card is still there, it stays long enough to be read.</summary>
    public void DetailsArrived()
    {
        if (IsVisible && _until - _now < LateReadingTime) _until = _now + LateReadingTime;
    }

    public void Update(TimeSpan now, RevealFacts facts)
    {
        _now = now;
        if (IsVisible)
        {
            if (facts.IsHeld && _until - now < AfterHold) _until = now + AfterHold;
            if (!facts.IsAllowed || now >= _until) End();
            return;
        }

        if (!_waiting || !facts.IsPlaying) return;
        _playingSince ??= now;
        if (!facts.IsAllowed || (facts.Item is { } known && _introduced.Contains(known)))
        {
            Introduce(facts.Item);
            End();
            return;
        }

        if (!facts.AreDetailsReady && now - _playingSince < DetailsWait) return;
        Introduce(facts.Item);
        _item = facts.Item;
        _waiting = false;
        _until = now + Duration;
        IsVisible = true;
    }

    private void Introduce(string? item)
    {
        if (item is not null) _introduced.Add(item);
    }
}
