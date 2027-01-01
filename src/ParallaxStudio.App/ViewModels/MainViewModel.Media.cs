using System.Windows;
using System.Windows.Input;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.App.Services;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;

namespace ParallaxStudio.App.ViewModels;

/// <summary>What is known for certain about the current media, its introduction, and the Mini Player.</summary>
public sealed partial class MainViewModel
{
    private string? _confirmedTitle;
    private string? _confirmedFacts;
    private string _mediaTitle = "Nothing playing";
    private string _mediaFacts = string.Empty;
    private bool _areDetailsSettled;
    private (string? Source, string? Title, string? Item) _revealItem;
    private double _displayAspect;
    private double _subtitleLift;
    private bool _isLiftingSubtitles;

    public MediaReveal Reveal { get; } = new();
    public ICommand OpenInfoCommand { get; private set; } = null!;
    public ICommand DismissRevealCommand { get; private set; } = null!;
    public ICommand ToggleMiniPlayerCommand { get; private set; } = null!;
    public ICommand CloseMiniPlayerCommand { get; private set; } = null!;

    /// <summary>The film's title when a match is confirmed, otherwise the name of the file or disc.</summary>
    public string MediaTitle
    {
        get => _mediaTitle;
        private set => SetProperty(ref _mediaTitle, value);
    }

    /// <summary>Year, running time and kind. The year only from a confirmed match, the time only from the player.</summary>
    public string MediaFacts
    {
        get => _mediaFacts;
        private set => SetProperty(ref _mediaFacts, value);
    }

    public bool IsMediaConfirmed => _confirmedTitle is not null;

    /// <summary>Shape of the current picture; the last known one while the next is loading. Zero before the first.</summary>
    public double DisplayAspect
    {
        get => _displayAspect;
        private set => SetProperty(ref _displayAspect, value);
    }

    public bool MediaRevealEnabled
    {
        get => _settings.MediaRevealEnabled;
        set => UpdateCinemaSetting(_settings.MediaRevealEnabled, value, v => _settings.MediaRevealEnabled = v, nameof(MediaRevealEnabled));
    }

    public IReadOnlyList<int> MediaRevealSecondOptions { get; } = [4, 6, 8, 10, 15];

    public int MediaRevealSeconds
    {
        get => _settings.MediaRevealSeconds;
        set
        {
            var seconds = Math.Clamp(value, 3, 20);
            if (_settings.MediaRevealSeconds == seconds) return;
            _settings.MediaRevealSeconds = seconds;
            Reveal.Duration = TimeSpan.FromSeconds(seconds);
            OnPropertyChanged();
            QueueSettingsSave();
        }
    }

    public bool IsMiniPlayer => Presentation.IsMini;
    public bool CanUseMiniPlayer => HasActiveMedia || IsStreamingServiceActive;

    public bool IsMiniPlayerOnTop
    {
        get => _settings.MiniPlayerAlwaysOnTop;
        set
        {
            if (_settings.MiniPlayerAlwaysOnTop == value) return;
            _settings.MiniPlayerAlwaysOnTop = value;
            OnPropertyChanged();
            QueueSettingsSave();
        }
    }

    private void InitializeMedia()
    {
        OpenInfoCommand = new RelayCommand(() => IsInfoOpen = true);
        DismissRevealCommand = new RelayCommand(Reveal.End);
        ToggleMiniPlayerCommand = new RelayCommand(() => ToggleMiniPlayer());
        CloseMiniPlayerCommand = new RelayCommand(() =>
        {
            // Both end in the normal window, because nothing is left to show in the small one.
            if (IsStreamingServiceActive) CloseStreamingService();
            else StopCommand.Execute(null);
        });
    }

    private void NotifyMediaSettings()
    {
        Reveal.Duration = TimeSpan.FromSeconds(_settings.MediaRevealSeconds);
        OnPropertyChanged(nameof(MediaRevealEnabled));
        OnPropertyChanged(nameof(MediaRevealSeconds));
        OnPropertyChanged(nameof(IsMiniPlayerOnTop));
    }

    /// <returns>False when there is nothing to show, so the key is free for something else.</returns>
    public bool ToggleMiniPlayer()
    {
        if (!IsMiniPlayer)
        {
            if (!CanUseMiniPlayer) return false;
            CloseSideRegions(keepPinned: PresentationLayout == PresentationLayout.Immersive);
        }

        Presentation.ToggleMini();
        return true;
    }

    private void LeaveMiniWithoutMedia()
    {
        if (IsMiniPlayer && !CanUseMiniPlayer) Presentation.TrySetShape(WindowShape.Normal);
    }

    /// <param name="length">Longer side of the picture. For the usual wide picture that is the width.</param>
    public void CaptureMiniPlacement(Point place, double length)
    {
        _settings.MiniPlayerWidth = Math.Clamp(length, MiniPlayerGeometry.MinimumWidth, 3840);
        _settings.MiniPlayerLeft = place.X;
        _settings.MiniPlayerTop = place.Y;
        QueueSettingsSave();
    }

    /// <param name="isHeld">The pointer is on the card.</param>
    /// <param name="hasRoom">The card would not lie on another region.</param>
    public RevealFacts GetRevealFacts(bool isHeld, bool hasRoom)
    {
        var snapshot = _playback.Snapshot;
        return new RevealFacts(
            RevealItem(snapshot),
            snapshot.State == PlaybackState.Playing && snapshot.Position > TimeSpan.Zero,
            hasRoom && MediaRevealEnabled && IsOverlayPresentation && !IsMiniPlayer && snapshot.Network is null && !IsInfoOpen,
            _areDetailsSettled && _presentationTracks.Count > 0,
            isHeld);
    }

    // The lookup identity leaves out the drive and the title number, so another title of the same disc is the same item.
    private string? RevealItem(PlaybackSnapshot snapshot)
    {
        if (_revealItem.Source != snapshot.Source || _revealItem.Title != snapshot.Title)
            _revealItem = (snapshot.Source, snapshot.Title, TmdbArtworkQuery.Create(snapshot.Source, snapshot.Title)?.CacheIdentity ?? snapshot.Source);
        return _revealItem.Item;
    }

    private void ClearIdentity()
    {
        _confirmedTitle = _confirmedFacts = null;
        _areDetailsSettled = false;
        OnPropertyChanged(nameof(IsMediaConfirmed));
    }

    // Without an id the title is only what the file is called, for example from an old cache entry.
    private void ApplyIdentity(TmdbMediaResult? match)
    {
        if (match is not { TmdbId: not null }) return;
        _confirmedTitle = match.Title;
        _confirmedFacts = Join(match.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture), "{0}", match.MediaType switch { "movie" => "Film", "tv" => "TV series", _ => null });
        OnPropertyChanged(nameof(IsMediaConfirmed));
        UpdateIdentityText(_playback.Snapshot);
        Reveal.DetailsArrived();
    }

    private void UpdateIdentityText(PlaybackSnapshot snapshot)
    {
        MediaTitle = _confirmedTitle ?? NowPlayingTitle;
        var time = Runtime(snapshot.Duration);
        MediaFacts = !HasActiveMedia ? string.Empty
            : _confirmedFacts is { } facts ? Join([.. facts.Split(" · ").Select(part => part == "{0}" ? time : part)])
            : Join(MediaPresentation.SourceKind(snapshot.Source), time);
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part)));

    internal static string? Runtime(TimeSpan duration)
    {
        var minutes = (int)Math.Round(duration.TotalMinutes);
        return minutes < 1 ? null : minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }

    /// <summary>
    /// Keeps subtitles readable while controls cover the lower edge. Controls can appear and vanish faster
    /// than the engine answers, so only the latest wish is sent, one at a time.
    /// </summary>
    public void SetSubtitleLift(double percent)
    {
        if (Math.Abs(percent - _subtitleLift) < 0.5 && percent > 0 == _subtitleLift > 0) return;
        _subtitleLift = percent;
        if (!_isLiftingSubtitles) _ = LiftSubtitlesAsync();
    }

    private async Task LiftSubtitlesAsync()
    {
        _isLiftingSubtitles = true;
        try
        {
            double sent;
            do
            {
                sent = _subtitleLift;
                await _playback.SetSubtitleLiftAsync(sent);
            }
            while (!_shutdown && sent != _subtitleLift);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Cosmetic only. Playback and its messages must not be affected.
            await _logger.WarningAsync($"Subtitle position could not be changed: {ex.Message}");
        }
        finally { _isLiftingSubtitles = false; }
    }
}
