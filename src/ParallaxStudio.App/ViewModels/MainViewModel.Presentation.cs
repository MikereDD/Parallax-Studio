using System.Windows;
using System.Windows.Input;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.Core.Services;

namespace ParallaxStudio.App.ViewModels;

/// <summary>Pages of the side panel. Immersive shows Info in its own region.</summary>
public enum SidePage { Info, Audio, Subtitles, Chapters, Titles }

/// <summary>What is open and what needs attention, shared by every presentation.</summary>
public sealed partial class MainViewModel
{
    private SidePage _sidePage;
    private SidePage _lastTracksPage = SidePage.Audio;
    private bool _isInfoOpen;
    private bool _isInfoPinned;
    private bool _isOptionsPinned;
    private string? _problemText;
    private string? _dismissedProblem;
    private bool _isEngineProblem;

    public ICommand ToggleInfoCommand { get; private set; } = null!;
    public ICommand ToggleLayoutCommand { get; private set; } = null!;
    public ICommand CloseInfoCommand { get; private set; } = null!;
    public ICommand CloseOptionsCommand { get; private set; } = null!;
    public ICommand DismissProblemCommand { get; private set; } = null!;

    public PresentationState Presentation { get; } = new();

    public PresentationLayout PresentationLayout
    {
        get => Presentation.Layout;
        set
        {
            if (Presentation.Layout == value) return;
            _settings.PresentationLayout = value.ToString();
            // The choice is made in settings, which stay open for the next one.
            SidePage = SidePage.Info;
            IsInfoOpen = false;
            Presentation.Layout = value;
            QueueSettingsSave();
        }
    }

    public IReadOnlyList<PresentationLayout> PresentationLayouts { get; } = [PresentationLayout.Immersive, PresentationLayout.Basic];
    public string OtherLayoutName => (PresentationLayout == PresentationLayout.Basic ? PresentationLayout.Immersive : PresentationLayout.Basic).ToString();

    /// <summary>Controls float over the video instead of surrounding it. Never over a provider's page.</summary>
    public bool IsOverlayPresentation =>
        !IsStreamingServiceActive && (IsFullscreen || IsMiniPlayer || (PresentationLayout == PresentationLayout.Immersive && HasActiveMedia));

    /// <summary>Whether the docked side panel is shown. Basic keeps it open; Immersive only while something in it is wanted.</summary>
    public bool IsSidePanelVisible => !IsMiniPlayer && (IsStreamingServiceActive
        ? IsSettingsPanelOpen
        : PresentationLayout == PresentationLayout.Basic
            ? !IsCinemaSidebarHidden || IsOptionsOpen
            : IsOptionsOpen);

    public SidePage SidePage
    {
        get => _sidePage;
        set
        {
            if (!SetProperty(ref _sidePage, value)) return;
            if (IsTracksPage(value)) _lastTracksPage = value;
            IsBluRayPanelOpen = value == SidePage.Titles;
            IsTracksPanelOpen = IsTracksPage(value);
        }
    }

    /// <summary>Tracks, disc titles or settings are open.</summary>
    public bool IsOptionsOpen => IsTracksPanelOpen || IsBluRayPanelOpen || IsSettingsPanelOpen;

    public bool IsInfoOpen
    {
        get => _isInfoOpen;
        set
        {
            if (!SetProperty(ref _isInfoOpen, value)) return;
            if (!value) IsInfoPinned = false;
        }
    }

    public bool IsInfoPinned
    {
        get => _isInfoPinned;
        set => SetProperty(ref _isInfoPinned, value);
    }

    public bool IsOptionsPinned
    {
        get => _isOptionsPinned;
        set => SetProperty(ref _isOptionsPinned, value);
    }

    /// <summary>The latest failure. It stays until it is dismissed or something new is opened.</summary>
    public string? ProblemText
    {
        get => _problemText;
        private set
        {
            if (!SetProperty(ref _problemText, value)) return;
            OnPropertyChanged(nameof(HasProblem));
            OnPropertyChanged(nameof(HasNotice));
        }
    }

    /// <summary>The problem shown is that playback has no usable engine, so choosing a file can solve it.</summary>
    public bool IsEngineProblem { get => _isEngineProblem; private set => SetProperty(ref _isEngineProblem, value); }

    public bool HasProblem => ProblemText is not null;
    public bool HasNotice => HasProblem || IsProviderNoticeVisible;

    private static bool IsTracksPage(SidePage page) => page is SidePage.Audio or SidePage.Subtitles or SidePage.Chapters;

    private void InitializePresentation()
    {
        ToggleInfoCommand = new RelayCommand(ToggleInfo);
        ToggleLayoutCommand = new RelayCommand(() => PresentationLayout =
            PresentationLayout == PresentationLayout.Basic ? PresentationLayout.Immersive : PresentationLayout.Basic);
        CloseInfoCommand = new RelayCommand(() => IsInfoOpen = false);
        CloseOptionsCommand = new RelayCommand(CloseOptions);
        DismissProblemCommand = new RelayCommand(() =>
        {
            _dismissedProblem = ProblemText;
            ProblemText = null;
            IsEngineProblem = false;
        });
        Presentation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PresentationState.IsFullscreen)) OnPropertyChanged(nameof(IsFullscreen));
            else if (e.PropertyName == nameof(PresentationState.IsMini)) OnPropertyChanged(nameof(IsMiniPlayer));
            else if (e.PropertyName == nameof(PresentationState.Layout))
            {
                OnPropertyChanged(nameof(PresentationLayout));
                OnPropertyChanged(nameof(OtherLayoutName));
            }
            else return;
            NotifyArrangement();
        };
    }

    /// <summary>Everything that decides where controls go. Raised whenever one of its causes changes.</summary>
    private void NotifyArrangement()
    {
        OnPropertyChanged(nameof(IsOverlayPresentation));
        OnPropertyChanged(nameof(IsSidePanelVisible));
        OnPropertyChanged(nameof(CanUseMiniPlayer));
    }

    private void OnSideFlagChanged(bool open, bool isMine, SidePage page)
    {
        if (open && !isMine) SidePage = page;
        else if (!open && isMine) SidePage = SidePage.Info;
        OnPropertyChanged(nameof(IsOptionsOpen));
        if (!IsOptionsOpen) IsOptionsPinned = false;
        NotifyArrangement();
    }

    /// <summary>A page chosen by the user, as opposed to one opened by a disc action.</summary>
    public void SelectSidePage(SidePage page)
    {
        if (SidePage == page) return;
        SidePage = page;
        if (IsTracksPage(page) && HasActiveMedia) _ = RefreshMediaNavigationWithRetryAsync(8, 150);
    }

    private void ToggleInfo()
    {
        if (IsOverlayPresentation)
        {
            IsInfoOpen = !IsInfoOpen;
            return;
        }

        IsSettingsPanelOpen = false;
        SidePage = SidePage.Info;
        if (PresentationLayout == PresentationLayout.Basic && IsCinemaSidebarHidden) ToggleSidebarVisibility();
    }

    private void CloseOptions()
    {
        if (IsBluRayPanelOpen && IsBluRayTitleDiscoveryBusy) CancelBluRayTitleDiscovery();
        IsSettingsPanelOpen = false;
        SidePage = SidePage.Info;
    }

    /// <param name="keepPinned">Immersive and its fullscreen have the same regions, so a pin holds between them.</param>
    private void CloseSideRegions(bool keepPinned = false)
    {
        if (!keepPinned || !IsOptionsPinned) CloseOptions();
        if (!keepPinned || !IsInfoPinned) IsInfoOpen = false;
    }

    /// <summary>Opens the options region at its last page, as resting at the window edge does.</summary>
    public void OpenOptions()
    {
        if (!IsOptionsOpen) SelectSidePage(_lastTracksPage);
    }

    /// <summary>One step back for Escape: out of the Mini Player, or settings, a side region that is not pinned, the introduction.</summary>
    public bool TryStepBack()
    {
        if (IsMiniPlayer) return ToggleMiniPlayer();
        if (IsSettingsPanelOpen)
        {
            IsSettingsPanelOpen = false;
            return true;
        }

        if (!IsOverlayPresentation) return false;
        if (IsOptionsOpen && !IsOptionsPinned)
        {
            CloseOptions();
            return true;
        }

        if (IsInfoOpen && !IsInfoPinned)
        {
            IsInfoOpen = false;
            return true;
        }

        if (!Reveal.IsVisible) return false;
        Reveal.End();
        return true;
    }

    private void ReportProblem(string message, bool isEngineProblem = false)
    {
        StatusText = message;
        // Playback repeats a failed state; a message that was dismissed must not come back by itself.
        if (string.IsNullOrWhiteSpace(message) || message == _dismissedProblem) return;
        IsEngineProblem = isEngineProblem;
        ProblemText = message;
    }

    // A missing engine explains itself. Any other failure keeps the message of its caller.
    private void ReportOpenProblem(Exception failure, string message) =>
        ReportProblem(failure is PlaybackEngineUnavailableException ? failure.Message : message, failure is PlaybackEngineUnavailableException);

    private void ClearProblem()
    {
        _dismissedProblem = null;
        ProblemText = null;
        IsEngineProblem = false;
    }
}
