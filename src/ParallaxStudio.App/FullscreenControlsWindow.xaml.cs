using System.Windows;
using System.Windows.Input;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.ViewModels;

namespace ParallaxStudio.App;

public partial class FullscreenControlsWindow : Window
{
    private readonly MainViewModel _viewModel;

    public FullscreenControlsWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    // This window only receives key events once one of its own controls has focus;
    // until then MainWindow handles the same keys, so nothing is handled twice.
    private void FullscreenControls_KeyDown(object sender, KeyEventArgs e) =>
        e.Handled = TransportKeyboardShortcuts.TryHandle(_viewModel, e);
}
