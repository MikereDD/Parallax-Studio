using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ParallaxStudio.Core.Models;

namespace ParallaxStudio.App;

public partial class PreservedProfilesDialog : Window
{
    private readonly Func<Task<IReadOnlyList<PreservedServiceProfile>>> _loadAsync;
    private readonly Func<PreservedServiceProfile, Task> _restoreAsync;
    private readonly Func<PreservedServiceProfile, Task> _deleteAsync;

    public PreservedProfilesDialog(
        IReadOnlyList<PreservedServiceProfile> initialProfiles,
        Func<Task<IReadOnlyList<PreservedServiceProfile>>> loadAsync,
        Func<PreservedServiceProfile, Task> restoreAsync,
        Func<PreservedServiceProfile, Task> deleteAsync)
    {
        InitializeComponent();
        _loadAsync = loadAsync;
        _restoreAsync = restoreAsync;
        _deleteAsync = deleteAsync;
        BindProfiles(initialProfiles);
    }

    public static void ShowDialog(
        IReadOnlyList<PreservedServiceProfile> initialProfiles,
        Func<Task<IReadOnlyList<PreservedServiceProfile>>> loadAsync,
        Func<PreservedServiceProfile, Task> restoreAsync,
        Func<PreservedServiceProfile, Task> deleteAsync)
    {
        var owner = Application.Current?.MainWindow;
        var window = new PreservedProfilesDialog(initialProfiles, loadAsync, restoreAsync, deleteAsync);
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
            window.Topmost = owner.Topmost;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        window.ShowDialog();
    }

    private void BindProfiles(IReadOnlyList<PreservedServiceProfile> profiles)
    {
        ProfilesList.ItemsSource = profiles;
        EmptyText.Visibility = profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PreservedServiceProfile profile }) return;
        ProblemText.Text = string.Empty;
        try
        {
            await _restoreAsync(profile);
            BindProfiles(await _loadAsync());
        }
        catch (Exception ex)
        {
            ProblemText.Text = ex.Message;
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PreservedServiceProfile profile }) return;
        var confirm = MessageBox.Show(
            this,
            $"Permanently delete saved sign-in and browser data for \"{profile.DisplayName}\"? This cannot be undone.",
            "Delete browser profile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        ProblemText.Text = string.Empty;
        try
        {
            await _deleteAsync(profile);
            BindProfiles(await _loadAsync());
        }
        catch (Exception ex)
        {
            ProblemText.Text = ex.Message;
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
