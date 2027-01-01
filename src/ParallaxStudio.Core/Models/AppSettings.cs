namespace ParallaxStudio.Core.Models;

public sealed class AppSettings
{
    /// <summary>7 adds presentation, Mini Player and media reveal choices; 8 adds the playback engine and
    /// video decoding. Older files load with their defaults.</summary>
    public const int CurrentSchemaVersion = 8;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public double Volume { get; set; } = 68;
    public string? LastOpenDirectory { get; set; }
    public double WindowWidth { get; set; } = 1380;
    public double WindowHeight { get; set; } = 860;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool IsMaximized { get; set; }
    public string ThemeName { get; set; } = "Dark Monochrome";
    public string TypographyProfile { get; set; } = "Cadence";
    public string TextSize { get; set; } = "Standard";
    public bool ReduceMotion { get; set; }
    public string InterfaceDensity { get; set; } = "Comfortable";

    // Metadata and artwork
    public bool OnlineArtworkEnabled { get; set; } = true;
    public bool CacheOnlineArtwork { get; set; } = true;

    // Cinema behavior
    public bool CinemaAutoExpand { get; set; }
    public bool RestoreSidebarWhenPlaybackStops { get; set; } = true;
    public bool ShowSidebarWhenPaused { get; set; }

    // Playback engine. The user supplies libmpv; decoding is "Automatic" or "Software".
    public string? PlaybackEnginePath { get; set; }
    public string VideoDecoding { get; set; } = "Automatic";

    // Playback behavior
    public bool ResumePlayback { get; set; } = true;
    public int ResumeMinimumSeconds { get; set; } = 30;
    public int ResumeCompletionThresholdSeconds { get; set; } = 60;
    public int SeekStepSeconds { get; set; } = 10;
    public bool RememberVolume { get; set; } = true;
    public bool DoubleClickFullscreen { get; set; } = true;

    // Fullscreen behavior
    public bool FullscreenHideTransport { get; set; } = true;
    public bool FullscreenShowControlsOnMouseMove { get; set; } = true;
    public int FullscreenControlsAutoHideSeconds { get; set; } = 3;
    public bool FullscreenCursorAutoHide { get; set; } = true;
    public bool EscapeExitsFullscreen { get; set; } = true;

    // Window behavior
    public bool RememberWindowGeometry { get; set; } = true;

    // Presentation. The layout is "Immersive" or "Basic".
    public string PresentationLayout { get; set; } = "Immersive";
    public bool MiniPlayerAlwaysOnTop { get; set; } = true;
    // The height follows from the video's shape, so only the width is kept.
    public double MiniPlayerWidth { get; set; } = 480;
    public double? MiniPlayerLeft { get; set; }
    public double? MiniPlayerTop { get; set; }
    public bool MediaRevealEnabled { get; set; } = true;
    public int MediaRevealSeconds { get; set; } = 6;
}
