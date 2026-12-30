using System.Collections.ObjectModel;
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

    public event EventHandler<StreamingServiceActivationEventArgs>? StreamingServiceActivationRequested;
    public event EventHandler? StreamingServiceClosed;

    public ObservableCollection<StreamingServiceEntry> StreamingServices { get; } = [];

    public StreamingServiceEntry? ActiveStreamingService
    {
        get => _activeStreamingService;
        private set
        {
            if (!SetProperty(ref _activeStreamingService, value)) return;
            OnPropertyChanged(nameof(IsStreamingServiceActive));
            OnPropertyChanged(nameof(EmptyStateVisibility));
            MediaPresentationChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsStreamingServiceActive => _activeStreamingService is not null;
    public bool HasStreamingServices => StreamingServices.Count > 0;
    public Visibility EmptyStreamingServicesVisibility => HasStreamingServices ? Visibility.Collapsed : Visibility.Visible;

    public ICommand AddStreamingServiceCommand { get; private set; } = null!;
    public ICommand EditStreamingServiceCommand { get; private set; } = null!;
    public ICommand RemoveStreamingServiceCommand { get; private set; } = null!;
    public ICommand OpenStreamingServiceCommand { get; private set; } = null!;
    public ICommand CloseStreamingServiceCommand { get; private set; } = null!;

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
    }

    public async Task LoadStreamingServicesAsync()
    {
        if (_streamingServiceStore is null) return;
        try
        {
            var items = await _streamingServiceStore.LoadAsync();
            StreamingServices.Clear();
            foreach (var item in items) StreamingServices.Add(item);
            NotifyStreamingServicesChanged();
        }
        catch (Exception ex)
        {
            await _logger.WarningAsync($"Could not load My Services: {ex.Message}");
        }
    }

    public async Task<StreamingServiceEntry> AddStreamingServiceAsync(string name, string url, bool allowHttpForLocal = false)
    {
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

        if (ActiveStreamingService?.Id == updated.Id)
        {
            ActiveStreamingService = updated;
            NowPlayingTitle = updated.Name;
            SourceText = $"Streaming service • {updated.DisplayOrigin}";
        }

        StatusText = $"Updated streaming service: {updated.Name}.";
        await _logger.InfoAsync($"Updated streaming service '{updated.Name}' ({updated.DisplayOrigin}).");
    }

    public async Task RemoveStreamingServiceAsync(StreamingServiceEntry entry, bool deleteBrowserData = false)
    {
        if (!StreamingServices.Contains(entry)) return;

        if (ActiveStreamingService?.Id == entry.Id)
        {
            CloseStreamingService();
        }

        StreamingServices.Remove(entry);
        await PersistStreamingServicesAsync();
        NotifyStreamingServicesChanged();

        if (deleteBrowserData && _streamingServiceStore is not null)
        {
            await _streamingServiceStore.DeleteProfileDataAsync(entry.Id);
            StatusText = $"Removed {entry.Name} and deleted its browser data.";
        }
        else
        {
            StatusText = $"Removed {entry.Name}. Saved browser data was preserved.";
        }

        await _logger.InfoAsync($"Removed streaming service '{entry.Name}' (deleteBrowserData={deleteBrowserData}).");
    }

    public async Task DeleteStreamingServiceBrowserDataAsync(StreamingServiceEntry entry)
    {
        if (_streamingServiceStore is null) return;
        if (ActiveStreamingService?.Id == entry.Id)
        {
            CloseStreamingService();
        }

        await _streamingServiceStore.DeleteProfileDataAsync(entry.Id);
        StatusText = $"Deleted browser data for {entry.Name}.";
    }

    public async Task OpenStreamingServiceAsync(StreamingServiceEntry? entry)
    {
        if (entry is null) return;

        if (_streamingServiceStore is null)
        {
            StatusText = "Streaming service storage is unavailable.";
            return;
        }

        if (!StreamingServiceUrl.TryCreate(entry.Url, entry.AllowHttpForLocal, out _, out var problem))
        {
            StatusText = problem;
            return;
        }

        // Stop active native playback so libmpv releases audio and its child HWND before switching surfaces.
        if (HasActiveMedia || _playback.Snapshot.State is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Loading)
        {
            await StopAsync();
        }

        IsTracksPanelOpen = false;
        IsBluRayPanelOpen = false;
        IsSettingsPanelOpen = false;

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

    private async Task PromptAddStreamingServiceAsync()
    {
        if (ServiceDialogPrompt(null, false, null) is not { } result) return;
        try
        {
            await AddStreamingServiceAsync(result.Name, result.Url, result.AllowHttpForLocal);
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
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
            StatusText = ex.Message;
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
            StatusText = ex.Message;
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
}
