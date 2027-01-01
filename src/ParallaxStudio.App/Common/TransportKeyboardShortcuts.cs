using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ParallaxStudio.App.ViewModels;

namespace ParallaxStudio.App.Common;

/// <summary>
/// Shared transport keyboard handling for the main window and the floating fullscreen
/// controls window. The two windows never receive the same key event (separate HWNDs),
/// so handling these keys in both cannot duplicate a command, and AsyncRelayCommand
/// rejects re-entry while a previous execution is still in flight.
/// </summary>
public static class TransportKeyboardShortcuts
{
    /// <summary>The key handling of every Parallax window that shows native media.</summary>
    public static bool TryHandle(MainViewModel viewModel, KeyEventArgs e)
    {
        if (TryHandleGlobal(viewModel, e.Key, Keyboard.Modifiers)) return true;

        // Selectors keep their arrow keys and type-to-select letters (including F/M), and
        // other interactive controls keep their own keyboard behavior.
        if (VisualSearch.IsWithin<ComboBox>(e.OriginalSource) ||
            VisualSearch.IsWithin<ComboBoxItem>(e.OriginalSource) ||
            VisualSearch.IsWithin<TextBoxBase>(e.OriginalSource) ||
            VisualSearch.IsWithin<CheckBox>(e.OriginalSource) ||
            VisualSearch.IsWithin<Slider>(e.OriginalSource)) return false;

        // Combinations belong to Windows or to a shortcut of their own.
        if (Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift) && e.Key is Key.I or Key.T or Key.P) return false;

        return TryHandle(viewModel, e.Key);
    }

    /// <summary>Shortcuts with a modifier work wherever the focus is. The dialog is modal, so
    /// they cannot repeat while it is open.</summary>
    public static bool TryHandleGlobal(MainViewModel viewModel, Key key, ModifierKeys modifiers)
    {
        if (key != Key.U || modifiers != ModifierKeys.Control) return false;
        viewModel.OpenNetworkStreamCommand.Execute(null);
        return true;
    }

    public static bool TryHandle(MainViewModel viewModel, Key key)
    {
        switch (key)
        {
            case Key.Space:
                viewModel.PlayPauseCommand.Execute(null);
                return true;
            case Key.Left:
                viewModel.SeekBackCommand.Execute(null);
                return true;
            case Key.Right:
                viewModel.SeekForwardCommand.Execute(null);
                return true;
            case Key.Up:
                viewModel.Volume = Math.Min(100, viewModel.Volume + 5);
                return true;
            case Key.Down:
                viewModel.Volume = Math.Max(0, viewModel.Volume - 5);
                return true;
            case Key.M:
                viewModel.ToggleMuteCommand.Execute(null);
                return true;
            case Key.F:
                viewModel.ToggleFullscreenCommand.Execute(null);
                return true;
            case Key.P:
                return viewModel.ToggleMiniPlayer();
            // The Mini Player has no room for panels.
            case Key.I or Key.T when viewModel.IsMiniPlayer:
                return false;
            case Key.I:
                viewModel.ToggleInfoCommand.Execute(null);
                return true;
            case Key.T:
                viewModel.ToggleTracksCommand.Execute(null);
                return true;
            // One step at a time: an open panel first, then fullscreen.
            case Key.Escape when viewModel.TryStepBack():
                return true;
            case Key.Escape when viewModel.IsFullscreen && viewModel.EscapeExitsFullscreen:
                viewModel.ToggleFullscreenCommand.Execute(null);
                return true;
            default:
                return false;
        }
    }
}
