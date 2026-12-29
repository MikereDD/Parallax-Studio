using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using ParallaxStudio.Core;

namespace ParallaxStudio.App;

/// <summary>Asks for the address of a stream. The address is returned to the caller and kept nowhere else.</summary>
public partial class OpenNetworkStreamWindow : Window
{
    public OpenNetworkStreamWindow() => InitializeComponent();

    public Uri? Address { get; private set; }

    public static Uri? Prompt()
    {
        var owner = Application.Current?.MainWindow;
        var window = new OpenNetworkStreamWindow();
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
            window.Topmost = owner.Topmost; // fullscreen
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return window.ShowDialog() == true ? window.Address : null;
    }

    /// <summary>Validates the entered address. Shows the problem and keeps the text if it is not usable.</summary>
    internal bool TryAccept()
    {
        if (NetworkMediaUrl.TryCreate(AddressBox.Text, out var address, out var problem))
        {
            Address = address;
            return true;
        }

        ProblemText.Text = problem;
        UIElementAutomationPeer.CreatePeerForElement(ProblemText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        AddressBox.Focus();
        AddressBox.SelectAll();
        return false;
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (TryAccept()) DialogResult = true;
    }

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ProblemText.Text = string.Empty;
        PlayButton.IsEnabled = !string.IsNullOrWhiteSpace(AddressBox.Text);
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : string.Empty;
            if (text.Length > 0) AddressBox.Text = text;
            else ProblemText.Text = "The clipboard does not contain text.";
        }
        catch (ExternalException)
        {
            // Another program holds the clipboard open.
            ProblemText.Text = "The clipboard is in use. Try again.";
        }

        AddressBox.Focus();
        AddressBox.CaretIndex = AddressBox.Text.Length;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
