using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ParallaxStudio.App.ViewModels;

namespace ParallaxStudio.App.Views;

public partial class MiniPlayerBar : UserControl
{
    public const double BarHeight = 44;

    public MiniPlayerBar() => InitializeComponent();

    /// <summary>The window this bar moves while it floats in a window of its own. Docked, Windows does it.</summary>
    public MainWindow? Host { get; set; }

    /// <summary>A service has no controls below it, so its bar also mutes.</summary>
    public event EventHandler? MuteRequested;

    public void ShowService(string title, bool isMuted, bool canMute)
    {
        TitleText.Text = title;
        MuteButton.Visibility = Visibility.Visible;
        MuteButton.IsEnabled = canMute;
        MuteButton.Content = isMuted ? "\uE74F" : "\uE767";
    }

    private void Mute_Click(object sender, RoutedEventArgs e) => MuteRequested?.Invoke(this, EventArgs.Empty);

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Host is null) return;
        if (e.ClickCount == 2 && ((MainViewModel)DataContext).DoubleClickFullscreen) ((MainViewModel)DataContext).ToggleFullscreenCommand.Execute(null);
        else if (e.ClickCount == 1) Host.DragMove();
    }
}
