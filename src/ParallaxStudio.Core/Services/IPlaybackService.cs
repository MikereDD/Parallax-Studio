using ParallaxStudio.Core.Events;
using ParallaxStudio.Core.Models;

namespace ParallaxStudio.Core.Services;

public interface IPlaybackService : IAsyncDisposable
{
    event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;

    PlaybackSnapshot Snapshot { get; }
    bool IsInitialized { get; }
    string BackendDescription { get; }
    string? LastPlaybackError { get; }
    /// <summary>True only when a statically valid MakeMKV LibMMBD provider is staged beside
    /// this build (development staging). A provider that is merely installed is not
    /// available, and this does not say that the provider was loaded.</summary>
    bool IsMakeMkvLibMmbdAvailable();
    string DiscDecryptionProvider { get; }

    /// <summary>Sets where the user keeps the playback engine and whether video may be decoded by the
    /// graphics hardware. The location is used until an engine is loaded; the decoding choice applies at
    /// once, except to a DVD that is already open.</summary>
    Task ConfigureEngineAsync(string? libraryPath, bool hardwareDecoding, CancellationToken cancellationToken = default);
    /// <summary>Checks an engine file without loading it. Null means it can be used; otherwise the reason.</summary>
    Task<string?> CheckEngineAsync(string libraryPath, CancellationToken cancellationToken = default);
    Task<PlaybackBackendStatus> ProbeAsync(CancellationToken cancellationToken = default);
    Task InitializeAsync(nint windowHandle, CancellationToken cancellationToken = default);
    Task OpenFileAsync(string path, CancellationToken cancellationToken = default);
    /// <summary>Opens an HTTP or HTTPS stream under the network security policy. Returns once the
    /// request is submitted; loading, failure and the end are reported through <see cref="Snapshot"/>.</summary>
    Task OpenNetworkAsync(Uri address, CancellationToken cancellationToken = default);
    Task OpenBluRayAsync(DiscSource disc, CancellationToken cancellationToken = default);
    Task OpenBluRayTitleAsync(DiscSource disc, int titleIndex, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BluRayTitle>> GetBluRayTitlesAsync(DiscSource disc, CancellationToken cancellationToken = default);
    Task OpenDvdAsync(DiscSource disc, CancellationToken cancellationToken = default);
    Task OpenDvdTitleAsync(DiscSource disc, int titleIndex, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BluRayTitle>> GetDvdTitlesAsync(DiscSource disc, CancellationToken cancellationToken = default);
    Task TogglePauseAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    Task SeekRelativeAsync(double seconds, CancellationToken cancellationToken = default);
    Task SeekAbsoluteAsync(double seconds, CancellationToken cancellationToken = default);
    Task SetMutedAsync(bool muted, CancellationToken cancellationToken = default);
    Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MediaTrack>> GetTracksAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MediaChapter>> GetChaptersAsync(CancellationToken cancellationToken = default);
    Task SelectTrackAsync(MediaTrack track, CancellationToken cancellationToken = default);
    Task SelectChapterAsync(int chapterIndex, CancellationToken cancellationToken = default);
    Task LoadExternalSubtitleAsync(string path, CancellationToken cancellationToken = default);
    Task SetSubtitleDelayAsync(double seconds, CancellationToken cancellationToken = default);
    /// <summary>Moves subtitles up by a percentage of the picture area while controls cover them; zero restores
    /// the original position. Cosmetic: it never fails playback. DVDs play in their own process, which has no such command.</summary>
    Task SetSubtitleLiftAsync(double percent, CancellationToken cancellationToken = default);
}
