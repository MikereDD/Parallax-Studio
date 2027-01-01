using System.Windows;
using System.Windows.Input;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Services;

namespace ParallaxStudio.App.ViewModels;

// Data obtained from TMDB: its limited life, and its deletion by the user or when TMDB ends access.
public sealed partial class MainViewModel
{
    public ICommand DeleteTmdbDataCommand { get; private set; } = null!;

    /// <summary>Asks before the TMDB data is deleted.</summary>
    internal Func<bool> TmdbDeletionPrompt { get; set; } = () => StudioMessageDialog.Confirm(
        Application.Current?.MainWindow,
        "Delete TMDB data?",
        "This removes the posters, plots and titles that TMDB supplied from this computer, and turns online posters off.\n\n" +
        "Your own artwork, settings, saved positions and streaming services are not affected. You can turn online posters on again at any time.",
        "Delete TMDB data",
        destructive: true);

    private void InitializeTmdb()
    {
        DeleteTmdbDataCommand = new AsyncRelayCommand(DeleteTmdbDataAsync);
        _tmdbArtworkService.AccessEnded += deletion =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess()) FinishTmdbDeletion(deletion);
            else dispatcher.BeginInvoke(() => FinishTmdbDeletion(deletion));
        };
    }

    private async Task RemoveExpiredTmdbDataAsync()
    {
        try
        {
            var deleted = await _tmdbArtworkService.SweepAsync();
            if (deleted > 0) await _logger.InfoAsync($"Artwork: deleted {deleted} cached TMDB files that reached their time limit or were marked for deletion.");
        }
        catch (Exception ex) { await _logger.WarningAsync($"Expired TMDB data could not be checked: {ex.Message}"); }
    }

    private async Task DeleteTmdbDataAsync()
    {
        if (!TmdbDeletionPrompt()) return;
        try
        {
            // Lookups stop first, so that nothing starts between the deletion and the change of the setting.
            TurnTmdbLookupsOff();
            var deletion = await _tmdbArtworkService.DeleteDataAsync();
            await _logger.InfoAsync($"Artwork: the user deleted the TMDB data. Files deleted: {deletion.Deleted}, not deleted: {deletion.Failed}.");
            FinishTmdbDeletion(deletion);
        }
        catch (Exception ex)
        {
            ReportProblem($"The TMDB data could not be deleted: {ex.Message}");
            await _logger.ErrorAsync("Could not delete the TMDB data.", ex);
        }
    }

    private void TurnTmdbLookupsOff()
    {
        _artworkCancellation?.Cancel();
        _artworkRequestId++;
        if (!_settings.OnlineArtworkEnabled) return;
        _settings.OnlineArtworkEnabled = false;
        OnPropertyChanged(nameof(OnlineArtworkEnabled));
        QueueSettingsSave();
    }

    private void FinishTmdbDeletion(TmdbDeletion deletion)
    {
        if (_shutdown) return;
        TurnTmdbLookupsOff();
        // Takes TMDB's poster, title and plot off the screen, and loads artwork beside the film again.
        RestartArtworkLookup();
        UpdateIdentityText(_playback.Snapshot);
        OnPropertyChanged(nameof(OnlineArtworkStatus));
        if (deletion.IsComplete) StatusText = "TMDB data deleted. Online posters are off.";
        else ReportProblem($"{deletion.Failed} TMDB files are in use and could not be deleted. They are no longer shown, and Parallax Studio deletes them at the next start.");
    }
}
