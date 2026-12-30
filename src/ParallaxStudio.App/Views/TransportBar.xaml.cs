using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.ViewModels;

namespace ParallaxStudio.App.Views;

/// <summary>Playback controls and timeline, shared by every presentation.</summary>
public partial class TransportBar : UserControl
{
    private bool _isTimelineKeyboardScrubbing;

    public TransportBar() => InitializeComponent();

    /// <summary>Set when the bar floats over video: no status line, and a way out of fullscreen.</summary>
    public bool IsFloating { get; set; }

    public Visibility DockedVisibility => IsFloating ? Visibility.Collapsed : Visibility.Visible;
    public Visibility FloatingVisibility => IsFloating ? Visibility.Visible : Visibility.Collapsed;

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private async void TimelineSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || slider.ActualWidth <= 0) return;
        // Let the thumb receive the press so its existing drag events can scrub.
        if (VisualSearch.IsWithin<Thumb>(e.OriginalSource)) return;
        if (slider.Template.FindName("PART_Track", slider) is not Track track) return;
        var target = Math.Clamp(track.ValueFromPoint(e.GetPosition(track)), slider.Minimum, slider.Maximum);
        e.Handled = true;
        ViewModel.ScrubPosition = target;
        await ViewModel.CommitSeekAsync(target);
    }

    private void TimelineSlider_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsTimelineNavigationKey(e.Key)) return;
        _isTimelineKeyboardScrubbing = true;
        ViewModel.IsScrubbing = true;
    }

    private async void TimelineSlider_KeyUp(object sender, KeyEventArgs e)
    {
        if (IsTimelineNavigationKey(e.Key)) await CommitKeyboardSeekAsync();
    }

    private async void TimelineSlider_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        await CommitKeyboardSeekAsync();

    private async Task CommitKeyboardSeekAsync()
    {
        if (!_isTimelineKeyboardScrubbing) return;
        _isTimelineKeyboardScrubbing = false;
        var target = ViewModel.ScrubPosition;
        ViewModel.IsScrubbing = false;
        await ViewModel.CommitSeekAsync(target);
    }

    private static bool IsTimelineNavigationKey(Key key) =>
        key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;

    private void TimelineSlider_DragStarted(object sender, DragStartedEventArgs e) => ViewModel.BeginHandleDrag();

    private async void TimelineSlider_DragCompleted(object sender, DragCompletedEventArgs e) =>
        await ViewModel.CompleteHandleDragAsync();
}
