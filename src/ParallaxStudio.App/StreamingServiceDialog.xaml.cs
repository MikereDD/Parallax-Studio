using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using ParallaxStudio.Core;
using ParallaxStudio.Core.Models;

namespace ParallaxStudio.App;

public sealed record StreamingServiceDialogResult(string Name, string Url, bool AllowHttpForLocal);

public partial class StreamingServiceDialog : Window
{
    private readonly Func<Task>? _deleteProfileDataAsync;

    public StreamingServiceDialog(
        StreamingServiceEntry? existing = null,
        bool hasProfileData = false,
        Func<Task>? deleteProfileDataAsync = null)
    {
        InitializeComponent();
        _deleteProfileDataAsync = deleteProfileDataAsync;

        if (existing is not null)
        {
            Title = "Edit streaming service";
            DialogTitleText.Text = "Edit streaming service";
            SaveButton.Content = "_Save";
            NameBox.Text = existing.Name;
            UrlBox.Text = existing.Url;
            AllowHttpCheckBox.IsChecked = existing.AllowHttpForLocal;

            ProfileDataSection.Visibility = Visibility.Visible;
            UpdateProfileDataUi(hasProfileData);
        }

        UpdateSaveEnabled();
    }

    public StreamingServiceDialogResult? Result { get; private set; }

    public static StreamingServiceDialogResult? Prompt(
        StreamingServiceEntry? existing = null,
        bool hasProfileData = false,
        Func<Task>? deleteProfileDataAsync = null)
    {
        var owner = Application.Current?.MainWindow;
        var window = new StreamingServiceDialog(existing, hasProfileData, deleteProfileDataAsync);
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
            window.Topmost = owner.Topmost;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return window.ShowDialog() == true ? window.Result : null;
    }

    internal bool TryAccept()
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowProblem("Enter a name for the streaming service.");
            NameBox.Focus();
            return false;
        }

        var allowHttp = AllowHttpCheckBox.IsChecked == true;
        if (!StreamingServiceUrl.TryCreate(UrlBox.Text, allowHttp, out var address, out var problem))
        {
            ShowProblem(problem);
            UrlBox.Focus();
            UrlBox.SelectAll();
            return false;
        }

        Result = new StreamingServiceDialogResult(name, address!.AbsoluteUri, allowHttp);
        return true;
    }

    private void UpdateProfileDataUi(bool hasData)
    {
        ProfileDataStatusText.Text = hasData
            ? "Saved sign-in and browser data are stored in an isolated profile for this service."
            : "No saved sign-in or browser data on disk.";
        DeleteProfileDataButton.IsEnabled = hasData && _deleteProfileDataAsync is not null;
    }

    private void ShowProblem(string message)
    {
        ProblemText.Text = message;
        UIElementAutomationPeer.CreatePeerForElement(ProblemText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void UpdateSaveEnabled()
    {
        SaveButton.IsEnabled = !string.IsNullOrWhiteSpace(NameBox.Text) && !string.IsNullOrWhiteSpace(UrlBox.Text);
    }

    private void Input_Changed(object sender, RoutedEventArgs e)
    {
        ProblemText.Text = string.Empty;
        UpdateSaveEnabled();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (TryAccept()) DialogResult = true;
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : string.Empty;
            if (text.Length > 0) UrlBox.Text = text;
            else ShowProblem("The clipboard does not contain text.");
        }
        catch (ExternalException)
        {
            ShowProblem("The clipboard is in use. Try again.");
        }

        UrlBox.Focus();
        UrlBox.CaretIndex = UrlBox.Text.Length;
    }

    private async void DeleteProfileData_Click(object sender, RoutedEventArgs e)
    {
        if (_deleteProfileDataAsync is null) return;
        DeleteProfileDataButton.IsEnabled = false;
        ProblemText.Text = string.Empty;
        try
        {
            await _deleteProfileDataAsync();
            UpdateProfileDataUi(false);
        }
        catch (Exception ex)
        {
            ShowProblem(ex.Message);
            DeleteProfileDataButton.IsEnabled = true;
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
