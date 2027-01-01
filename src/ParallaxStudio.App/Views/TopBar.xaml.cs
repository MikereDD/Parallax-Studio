using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Services;

namespace ParallaxStudio.App.Views;

public partial class TopBar : UserControl
{
    private readonly List<TextBlock> _labels = [];
    private DateTime _menuClosedUtc;

    public TopBar()
    {
        InitializeComponent();
        CollectLabels(Root);
        // Below the button, starting at its left edge, also where Windows aligns menus to the right.
        DiscMenu.CustomPopupPlacementCallback = ServicesMenu.CustomPopupPlacementCallback = (_, target, _) =>
            [new CustomPopupPlacement(new Point(0, target.Height + 6), PopupPrimaryAxis.Horizontal)];
        SizeChanged += (_, e) => { if (e.WidthChanged) FitLabels(); };
        Loaded += (_, _) => { StudioAppearanceService.Changed -= FitLabels; StudioAppearanceService.Changed += FitLabels; };
        Unloaded += (_, _) => StudioAppearanceService.Changed -= FitLabels;
    }

    /// <summary>The window these buttons control. A floating bar lives in a window of its own.</summary>
    public MainWindow? Host { get; set; }

    /// <summary>Over video the bar moves the window itself; docked, Windows does it.</summary>
    public bool IsFloating { get; set; }

    public bool IsMenuOpen => DiscMenu.IsOpen || ServicesMenu.IsOpen;

    /// <summary>Closes an open source menu, for Escape while the keyboard is still outside it.</summary>
    public bool CloseMenu()
    {
        if (!IsMenuOpen) return false;
        DiscMenu.IsOpen = ServicesMenu.IsOpen = false;
        return true;
    }

    private void CollectLabels(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is TextBlock { Tag: "Label" } label) _labels.Add(label);
            else if (child is not Popup) CollectLabels(child);
        }
    }

    // First the name of the application gives way, then the button labels. Tooltips and names remain.
    private void FitLabels()
    {
        for (var level = 0; level < 3; level++)
        {
            AppName.Visibility = level > 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var label in _labels) label.Visibility = level > 1 ? Visibility.Collapsed : Visibility.Visible;
            Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (Root.DesiredSize.Width <= ActualWidth) break;
        }

        InvalidateMeasure();
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Host is null || Host.IsInFullscreen) return;
        if (e.ClickCount == 2) Host.ToggleMaximize();
        else if (IsFloating) Host.DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => Host!.WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => Host!.ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Host!.Close();

    private void DiscButton_Click(object sender, RoutedEventArgs e) => Toggle(DiscMenu);
    private void ServicesButton_Click(object sender, RoutedEventArgs e) => Toggle(ServicesMenu);

    private void Toggle(Popup menu)
    {
        // The press that closed an open menu must not open it again.
        if (DateTime.UtcNow - _menuClosedUtc < TimeSpan.FromMilliseconds(250)) return;
        menu.IsOpen = true;
        if (InputManager.Current.MostRecentInputDevice is KeyboardDevice)
            Dispatcher.BeginInvoke(() => menu.Child?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
    }

    private void Menu_Closed(object? sender, EventArgs e) => _menuClosedUtc = DateTime.UtcNow;

    private void Menu_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ((Popup)sender).IsOpen = false;
        (sender == DiscMenu ? DiscButton : ServicesButton).Focus();
        e.Handled = true;
    }

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Tag: not "KeepOpen" }) ((Popup)sender).IsOpen = false;
    }
}
