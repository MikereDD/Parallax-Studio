using System.Windows;
using System.Windows.Input;
using ParallaxStudio.Core.Models;

namespace ParallaxStudio.App;

public sealed record RemoveStreamingServiceResult(bool Confirmed, bool DeleteBrowserData);

public partial class RemoveStreamingServiceDialog : Window
{
    public RemoveStreamingServiceDialog(StreamingServiceEntry service, bool hasProfileData)
    {
        InitializeComponent();
        MessageText.Text = $"Remove \"{service.Name}\" ({service.DisplayOrigin}) from My Services? Saved sign-in and browser data are kept by default.";
        DeleteBrowserDataCheckBox.IsChecked = false;
        DeleteBrowserDataCheckBox.IsEnabled = hasProfileData;
        DataNoteText.Text = hasProfileData
            ? "Leave unchecked to keep the isolated browser profile on disk."
            : "No saved browser data exists on disk for this service.";
    }

    public bool DeleteBrowserData => DeleteBrowserDataCheckBox.IsChecked == true;

    public static RemoveStreamingServiceResult Prompt(StreamingServiceEntry service, bool hasProfileData)
    {
        var owner = Application.Current?.MainWindow;
        var window = new RemoveStreamingServiceDialog(service, hasProfileData);
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
            window.Topmost = owner.Topmost;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return window.ShowDialog() == true
            ? new RemoveStreamingServiceResult(true, window.DeleteBrowserData)
            : new RemoveStreamingServiceResult(false, false);
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
