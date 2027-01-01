using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using ParallaxStudio.App.Common;
using ParallaxStudio.Core;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;

namespace ParallaxStudio.App.ViewModels;

public sealed class StreamingServiceActivationEventArgs(StreamingServiceEntry service, string profileDirectory) : EventArgs
{
    public StreamingServiceEntry Service { get; } = service;
    public string ProfileDirectory { get; } = profileDirectory;
}

public sealed partial class MainViewModel
{
    private StreamingServiceEntry? _activeStreamingService;
    private bool _servicesLoadFailed;

    public event EventHandler<StreamingServiceActivationEventArgs>? StreamingServiceActivationRequested;
    public event EventHandler? StreamingServiceClosed;

    public ObservableCollection<StreamingServiceEntry> StreamingServices { get; } = [];
    public ObservableCollection<PreservedServiceProfile> PreservedProfiles { get; } = [];

    public StreamingServiceEntry? ActiveStreamingService
    {
        get => _activeStreamingService;
        private set
        {
            if (!SetProperty(ref _activeStreamingService, value)) return;
            OnPropertyChanged(nameof(IsStreamingServiceActive));
            OnPropertyChanged(nameof(EmptyStateVisibility));
            if (value is not null) Reveal.End();
            NotifyArrangement();
            MediaPresentationChanged?.Invoke(this, EventArgs.Empty);
            LeaveMiniWithoutMedia();
        }
    }

    public bool IsStreamingServiceActive => _activeStreamingService is not null;
    public bool HasStreamingServices => StreamingServices.Count > 0;
    public bool HasPreservedProfiles => PreservedProfiles.Count > 0;
    public Visibility EmptyStreamingServicesVisibility => HasStreamingServices ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PreservedProfilesVisibility => HasPreservedProfiles ? Visibility.Visible : Visibility.Collapsed;
    public string PreservedProfilesLabel => $"Saved profiles ({PreservedProfiles.Count})";

    public ICommand AddStreamingServiceCommand { get; private set; } = null!;
    public ICommand EditStreamingServiceCommand { get; private set; } = null!;
    public ICommand RemoveStreamingServiceCommand { get; private set; } = null!;
    public ICommand OpenStreamingServiceCommand { get; private set; } = null!;
    public ICommand CloseStreamingServiceCommand { get; private set; } = null!;
    public ICommand ManagePreservedProfilesCommand { get; private set; } = null!;

    internal Func<StreamingServiceEntry?, bool, Func<Task>?, StreamingServiceDialogResult?> ServiceDialogPrompt { get; set; } =
        StreamingServiceDialog.Prompt;

    internal Func<StreamingServiceEntry, bool, RemoveStreamingServiceResult> RemoveServiceDialogPrompt { get; set; } =
        RemoveStreamingServiceDialog.Prompt;

    private void InitializeStreamingServiceCommands()
    {
        AddStreamingServiceCommand = new AsyncRelayCommand(PromptAddStreamingServiceAsync);
        EditStreamingServiceCommand = new AsyncRelayCommand<StreamingServiceEntry>(PromptEditStreamingServiceAsync, s => s is not null);
        RemoveStreamingServiceCommand = new AsyncRelayCommand<StreamingServiceEntry>(PromptRemoveStreamingServiceAsync, s => s is not null);
        OpenStreamingServiceCommand = new AsyncRelayCommand<StreamingServiceEntry>(OpenStreamingServiceAsync, s => s is not null);
        CloseStreamingServiceCommand = new RelayCommand(CloseStreamingService);
        ManagePreservedProfilesCommand = new AsyncRelayCommand(OpenPreservedProfilesAsync);
    }

    public async Task LoadStreamingServicesAsync()
    {
        if (_streamingServiceStore is null) return;
        try
        {
            var items = await _streamingServiceStore.LoadAsync();
            _servicesLoadFailed = false;
            StreamingServices.Clear();
            foreach (var item in items) StreamingServices.Add(item);
            await RefreshPreservedProfilesAsync();
            NotifyStreamingServicesChanged();
        }
        catch (Exception ex)
        {
            _servicesLoadFailed = true;
            ReportProblem("Could not load My Services (services.json unreadable). Existing file was left untouched.");
            await _logger.WarningAsync($"Could not load My Services: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<PreservedServiceProfile>> RefreshPreservedProfilesAsync()
    {
        PreservedProfiles.Clear();
        if (_streamingServiceStore is null)
        {
            NotifyPreservedProfilesChanged();
            return [];
        }

        var activeIds = StreamingServices.Select(s => s.Id).ToArray();
        var preserved = await _streamingServiceStore.ListPreservedProfilesAsync(activeIds);
        foreach (var profile in preserved) PreservedProfiles.Add(profile);
        NotifyPreservedProfilesChanged();
        return preserved;
    }

    public async Task<StreamingServiceEntry> AddStreamingServiceAsync(string name, string url, bool allowHttpForLocal = false)
    {
        await EnsureServicesWritableAsync();
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Enter a name for the streaming service.", nameof(name));
        if (!StreamingServiceUrl.TryCreate(url, allowHttpForLocal, out var address, out var problem))
            throw new ArgumentException(problem, nameof(url));

        var entry = new StreamingServiceEntry
        {
            Id = StreamingServiceUrl.CreateNewProfileId(),
            Name = name.Trim(),
            Url = address!.AbsoluteUri,
            AllowHttpForLocal = allowHttpForLocal
        };

        StreamingServices.Add(entry);
        await PersistStreamingServicesAsync();
        NotifyStreamingServicesChanged();
        StatusText = $"Added streaming service: {entry.Name}.";
        await _logger.InfoAsync($"Added streaming service '{entry.Name}' ({entry.DisplayOrigin}).");
        return entry;
    }

    public async Task UpdateStreamingServiceAsync(StreamingServiceEntry entry, string name, string url, bool allowHttpForLocal = false)
    {
        await EnsureServicesWritableAsync();
        var index = StreamingServices.IndexOf(entry);
        if (index < 0) return;

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Enter a name for the streaming service.", nameof(name));
        if (!StreamingServiceUrl.TryCreate(url, allowHttpForLocal, out var address, out var problem))
            throw new ArgumentException(problem, nameof(url));

        var updated = new StreamingServiceEntry
        {
            Id = entry.Id,
            Name = name.Trim(),
            Url = address!.AbsoluteUri,
            AllowHttpForLocal = allowHttpForLocal
        };

        StreamingServices[index] = updated;
        await PersistStreamingServicesAsync();
        NotifyStreamingServicesChanged();

        if (ActiveStreamingService?.Id == updated.Id && _streamingServiceStore is not null)
        {
            var profileDir = _streamingServiceStore.GetProfileDirectory(updated.Id);
            ActiveStreamingService = updated;
            NowPlayingTitle = updated.Name;
            SourceText = $"Streaming service • {updated.DisplayOrigin}";
            StreamingServiceActivationRequested?.Invoke(this, new StreamingServiceActivationEventArgs(updated, profileDir));
        }

        StatusText = $"Updated streaming service: {updated.Name}.";
        await _logger.InfoAsync($"Updated streaming service '{updated.Name}' ({updated.DisplayOrigin}).");
    }

    public async Task RemoveStreamingServiceAsync(StreamingServiceEntry entry, bool deleteBrowserData = false)
    {
        await EnsureServicesWritableAsync();
        if (!StreamingServices.Contains(entry)) return;

        if (ActiveStreamingService?.Id == entry.Id)
        {
            CloseStreamingService();
        }

        // Delete browser data BEFORE removing the entry so a failed deletion leaves the service
        // visible in My Services and immediately retryable.
        if (deleteBrowserData && _streamingServiceStore is not null)
        {
            await _streamingServiceStore.DeleteProfileDataAsync(entry.Id);
        }

        StreamingServices.Remove(entry);
        await PersistStreamingServicesAsync();
        NotifyStreamingServicesChanged();

        if (!deleteBrowserData && _streamingServiceStore is not null && _streamingServiceStore.HasProfileData(entry.Id))
        {
            await _streamingServiceStore.RecordPreservedProfileAsync(entry);
        }

        await RefreshPreservedProfilesAsync();

        StatusText = deleteBrowserData
            ? $"Removed {entry.Name} and deleted its browser data."
            : $"Removed {entry.Name}. Saved browser data was preserved.";

        await _logger.InfoAsync($"Removed streaming service '{entry.Name}' (deleteBrowserData={deleteBrowserData}).");
    }

    public async Task<StreamingServiceEntry> RestorePreservedProfileAsync(PreservedServiceProfile profile)
    {
        await EnsureServicesWritableAsync();
        if (!profile.CanRestore)
            throw new InvalidOperationException("This profile cannot be restored because its original service metadata is unavailable.");

        if (StreamingServices.Any(s => string.Equals(s.Id, profile.Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("This service profile is already active in My Services.");

        var entry = new StreamingServiceEntry
        {
            Id = StreamingServiceUrl.SanitizeProfileId(profile.Id),
            Name = profile.Name.Trim(),
            Url = profile.Url,
            AllowHttpForLocal = profile.AllowHttpForLocal
        };

        StreamingServices.Add(entry);
        await PersistStreamingServicesAsync();
        if (_streamingServiceStore is not null)
            await _streamingServiceStore.RemovePreservedMetadataAsync(entry.Id);
        await RefreshPreservedProfilesAsync();
        NotifyStreamingServicesChanged();

        StatusText = $"Restored streaming service: {entry.Name}.";
        await _logger.InfoAsync($"Restored preserved streaming service '{entry.Name}' ({entry.DisplayOrigin}).");
        return entry;
    }

    public async Task DeletePreservedProfileAsync(PreservedServiceProfile profile)
    {
        if (_streamingServiceStore is null) return;
        await _streamingServiceStore.DeleteProfileDataAsync(profile.Id);
        await RefreshPreservedProfilesAsync();
        StatusText = $"Permanently deleted browser data for {profile.DisplayName}.";
    }

    public async Task DeleteStreamingServiceBrowserDataAsync(StreamingServiceEntry entry)
    {
        if (_streamingServiceStore is null) return;
        if (ActiveStreamingService?.Id == entry.Id)
        {
            CloseStreamingService();
        }

        await _streamingServiceStore.DeleteProfileDataAsync(entry.Id);
        await RefreshPreservedProfilesAsync();
        StatusText = $"Deleted browser data for {entry.Name}.";
    }

    public async Task OpenStreamingServiceAsync(StreamingServiceEntry? entry)
    {
        if (entry is null) return;

        if (_streamingServiceStore is null)
        {
            ReportProblem("Streaming service storage is unavailable.");
            return;
        }

        if (!StreamingServiceUrl.TryCreate(entry.Url, entry.AllowHttpForLocal, out _, out var problem))
        {
            ReportProblem(problem);
            return;
        }

        // Cancel any pending native open (including asynchronous optical disc opens waiting on
        // discovery gates) before stopping active playback. This also releases the film's
        // saved-position owner, so its position is taken first, as Stop does.
        var owner = _resumeOwner;
        var playing = _playback.Snapshot;
        var intent = BeginIntent(replacing: false);
        CancelBluRayTitleDiscovery();

        if (HasActiveMedia || playing.State is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Loading)
        {
            try
            {
                await PersistResumeCheckpointAsync(owner, playing, force: true);
                if (intent.IsCancellationRequested) return;
                await _playback.StopAsync(intent);
            }
            catch (OperationCanceledException) when (intent.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (intent.IsCancellationRequested) return;
                ReportProblem($"Could not stop active playback before opening {entry.Name}: {ex.Message}");
                await _logger.WarningAsync($"Aborted opening streaming service '{entry.Name}' because native playback failed to stop: {ex.Message}");
                return;
            }

            // Media opened while this waited is newer. It wins, so both can never be live.
            if (intent.IsCancellationRequested) return;
        }

        ClearProblem();
        CloseSideRegions();

        var profileDir = _streamingServiceStore.GetProfileDirectory(entry.Id);
        ActiveStreamingService = entry;
        NowPlayingTitle = entry.Name;
        SourceText = $"Streaming service • {entry.DisplayOrigin}";
        StatusText = $"Streaming service active: {entry.Name}.";

        await _logger.InfoAsync($"Opening streaming service '{entry.Name}' ({entry.DisplayOrigin}).");
        StreamingServiceActivationRequested?.Invoke(this, new StreamingServiceActivationEventArgs(entry, profileDir));
    }

    public void CloseStreamingService()
    {
        if (ActiveStreamingService is null) return;
        var closedName = ActiveStreamingService.Name;

        if (IsFullscreen)
        {
            ToggleFullscreen();
        }

        ActiveStreamingService = null;
        StreamingServiceClosed?.Invoke(this, EventArgs.Empty);

        if (!HasActiveMedia)
        {
            NowPlayingTitle = "No media loaded";
            SourceText = "Drop a local video, open a file, or scan an optical drive.";
            StatusText = $"Closed streaming service: {closedName}.";
        }
    }

    public void SetFullscreen(bool fullscreen)
    {
        if (IsFullscreen != fullscreen)
        {
            ToggleFullscreen();
        }
    }

    public void ReportStreamingServiceStatus(string message)
    {
        if (!string.IsNullOrWhiteSpace(message)) StatusText = message;
    }

    private async Task EnsureServicesWritableAsync()
    {
        if (!_servicesLoadFailed || _streamingServiceStore is null) return;
        // Retry loading once in case a transient file lock cleared; refuse to overwrite if still unreadable.
        try
        {
            var items = await _streamingServiceStore.LoadAsync();
            _servicesLoadFailed = false;
            StreamingServices.Clear();
            foreach (var item in items) StreamingServices.Add(item);
            await RefreshPreservedProfilesAsync();
            NotifyStreamingServicesChanged();
        }
        catch (Exception ex)
        {
            throw new IOException("My Services cannot be modified while services.json is unreadable.", ex);
        }
    }

    private async Task OpenPreservedProfilesAsync()
    {
        var profiles = await RefreshPreservedProfilesAsync();
        PreservedProfilesDialog.ShowDialog(
            profiles,
            RefreshPreservedProfilesAsync,
            async p => await RestorePreservedProfileAsync(p),
            DeletePreservedProfileAsync);
    }

    private async Task PromptAddStreamingServiceAsync()
    {
        if (ServiceDialogPrompt(null, false, null) is not { } result) return;
        try
        {
            await AddStreamingServiceAsync(result.Name, result.Url, result.AllowHttpForLocal);
        }
        catch (Exception ex)
        {
            ReportProblem(ex.Message);
        }
    }

    private async Task PromptEditStreamingServiceAsync(StreamingServiceEntry? entry)
    {
        if (entry is null) return;
        var hasData = _streamingServiceStore?.HasProfileData(entry.Id) == true;
        if (ServiceDialogPrompt(entry, hasData, () => DeleteStreamingServiceBrowserDataAsync(entry)) is not { } result) return;
        try
        {
            await UpdateStreamingServiceAsync(entry, result.Name, result.Url, result.AllowHttpForLocal);
        }
        catch (Exception ex)
        {
            ReportProblem(ex.Message);
        }
    }

    private async Task PromptRemoveStreamingServiceAsync(StreamingServiceEntry? entry)
    {
        if (entry is null) return;
        var hasData = _streamingServiceStore?.HasProfileData(entry.Id) == true;
        var result = RemoveServiceDialogPrompt(entry, hasData);
        if (!result.Confirmed) return;
        try
        {
            await RemoveStreamingServiceAsync(entry, result.DeleteBrowserData);
        }
        catch (Exception ex)
        {
            ReportProblem(ex.Message);
        }
    }

    private async Task PersistStreamingServicesAsync()
    {
        if (_streamingServiceStore is null) return;
        await _streamingServiceStore.SaveAsync(StreamingServices.ToList());
    }

    private void NotifyStreamingServicesChanged()
    {
        OnPropertyChanged(nameof(HasStreamingServices));
        OnPropertyChanged(nameof(EmptyStreamingServicesVisibility));
    }

    private void NotifyPreservedProfilesChanged()
    {
        OnPropertyChanged(nameof(HasPreservedProfiles));
        OnPropertyChanged(nameof(PreservedProfilesVisibility));
        OnPropertyChanged(nameof(PreservedProfilesLabel));
    }
}
