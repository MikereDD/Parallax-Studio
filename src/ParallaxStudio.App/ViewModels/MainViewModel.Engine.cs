using System.IO;
using System.Windows.Input;
using ParallaxStudio.App.Common;

namespace ParallaxStudio.App.ViewModels;

// The user-supplied playback engine (libmpv): choosing, connecting and decoding.
public sealed partial class MainViewModel
{
    internal const string AutomaticDecoding = "Automatic";
    internal const string SoftwareDecoding = "Software";

    // The video surface can exist before the settings, which name the engine, have been read.
    private readonly TaskCompletionSource _settingsLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private nint _videoSurface;
    private string _engineStatus = "Checking the playback engine...";
    private bool _isEngineMissing;

    public ICommand ChooseEngineCommand { get; private set; } = null!;
    public IReadOnlyList<string> VideoDecodingModes { get; } = [AutomaticDecoding, SoftwareDecoding];
    public string EngineStatus { get => _engineStatus; private set => SetProperty(ref _engineStatus, value); }
    public bool IsEngineMissing { get => _isEngineMissing; private set => SetProperty(ref _isEngineMissing, value); }

    /// <summary>Asks for the engine file; returns null when the user cancels.</summary>
    internal Func<string?, string?> EnginePrompt { get; set; } = null!;

    public string VideoDecoding
    {
        get => _settings.VideoDecoding;
        set
        {
            var normalized = value == SoftwareDecoding ? SoftwareDecoding : AutomaticDecoding;
            if (_settings.VideoDecoding == normalized) return;
            _settings.VideoDecoding = normalized;
            OnPropertyChanged();
            QueueSettingsSave();
            _ = ApplyDecodingAsync();
        }
    }

    private void InitializeEngine()
    {
        EnginePrompt = _filePicker.PickEngineFile;
        ChooseEngineCommand = new AsyncRelayCommand(ChooseEngineAsync);
    }

    public async Task AttachVideoAsync(nint handle)
    {
        _videoSurface = handle;
        await _settingsLoaded.Task;
        await ConnectEngineAsync();
    }

    private Task ConfigureEngineAsync() =>
        _playback.ConfigureEngineAsync(_settings.PlaybackEnginePath, _settings.VideoDecoding != SoftwareDecoding);

    private async Task ConnectEngineAsync()
    {
        try
        {
            await ConfigureEngineAsync();
            var backend = await _playback.ProbeAsync();
            BackendText = backend.Description;
            if (!backend.IsAvailable)
            {
                var reason = backend.Error ?? "The playback engine is unavailable.";
                EngineStatus = reason;
                IsEngineMissing = true;
                // Not having chosen one yet is not a fault: services, discs and settings work without it.
                if (backend.IsEngineSelected) ReportProblem(reason, isEngineProblem: true);
                else StatusText = reason;
                await _logger.WarningAsync(reason);
                return;
            }

            await _playback.InitializeAsync(_videoSurface);
            await _playback.SetVolumeAsync(Volume);
            BackendText = _playback.BackendDescription;
            EngineStatus = $"In use: {backend.LibraryPath}";
            IsEngineMissing = false;
            StatusText = "Playback engine ready.";
        }
        catch (Exception ex)
        {
            BackendText = "libmpv unavailable";
            EngineStatus = ex.Message;
            IsEngineMissing = true;
            ReportProblem(ex.Message, isEngineProblem: true);
            await _logger.ErrorAsync("Could not attach libmpv to the WPF video surface.", ex);
        }
    }

    // A file that cannot be used is refused here and never replaces a working choice.
    private async Task ChooseEngineAsync()
    {
        try
        {
            if (EnginePrompt(Path.GetDirectoryName(_settings.PlaybackEnginePath)) is not { } path) return;
            _dismissedProblem = null; // the same refusal has to be visible again
            StatusText = "Checking the playback engine...";
            if (await _playback.CheckEngineAsync(path) is { } refusal)
            {
                ReportProblem(refusal, isEngineProblem: true);
                return;
            }

            _settings.PlaybackEnginePath = path;
            QueueSettingsSave();
            if (_playback.IsInitialized)
            {
                await ConfigureEngineAsync();
                if (IsEngineProblem) ClearProblem();
                StatusText = "Saved. The chosen file is used from the next start.";
            }
            else if (_videoSurface != nint.Zero)
            {
                // Whatever was refused is not opened again by itself; the user decides that.
                ClearProblem();
                await ConnectEngineAsync();
            }
        }
        catch (Exception ex)
        {
            ReportProblem(ex.Message);
            await _logger.ErrorAsync("Could not select the playback engine.", ex);
        }
    }

    private async Task ApplyDecodingAsync()
    {
        try
        {
            await ConfigureEngineAsync();
        }
        catch (Exception ex)
        {
            ReportProblem(ex.Message);
            await _logger.ErrorAsync("Could not change video decoding.", ex);
        }
    }
}
