using System.Windows;
using System.Windows.Input;

namespace ParallaxStudio.App;

/// <summary>Themed messages and confirmations. A fatal startup error still uses the plain Windows box.</summary>
public partial class StudioMessageDialog : Window
{
    public StudioMessageDialog(string heading, string message, string confirm, string? cancel, bool destructive)
    {
        InitializeComponent();
        Title = HeadingText.Text = heading;
        MessageText.Text = message;
        ConfirmButton.Content = confirm;
        ConfirmButton.Style = (Style)FindResource(destructive ? "DangerButton" : "PrimaryButton");
        CancelButton.Content = cancel;
        CancelButton.Visibility = cancel is null ? Visibility.Collapsed : Visibility.Visible;

        // Enter must never confirm something that cannot be undone.
        ConfirmButton.IsDefault = !destructive;
        ConfirmButton.IsCancel = cancel is null;
        CancelButton.IsDefault = destructive && cancel is not null;
        Loaded += (_, _) => (CancelButton.IsDefault ? CancelButton : ConfirmButton).Focus();
    }

    public static bool Confirm(Window? owner, string heading, string message, string confirm, bool destructive = false) =>
        Show(owner, new(heading, message, confirm, "Cancel", destructive));

    public static void Inform(Window? owner, string heading, string message) =>
        Show(owner, new(heading, message, "OK", null, false));

    private static bool Show(Window? owner, StudioMessageDialog dialog)
    {
        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
            dialog.Topmost = owner.Topmost;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
