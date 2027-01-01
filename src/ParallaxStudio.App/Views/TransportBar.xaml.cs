using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.ViewModels;

namespace ParallaxStudio.App.Views;

/// <summary>Playback controls and timeline, shared by every presentation.</summary>
public partial class TransportBar : UserControl
{
    private bool _isTimelineKeyboardScrubbing;

    public TransportBar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => FitTimes();
    }

    /// <summary>The Mini Player keeps play, position and mute. Everything else is one click away in the full window.</summary>
    public bool IsCompact
    {
        get => TitleRow.Visibility != Visibility.Visible;
        init
        {
            foreach (var part in new UIElement[] { TitleRow, BackButton, ForwardButton, StopButton, VolumeSlider, MoreButtons })
                part.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            // A stream without a timeline shows none, instead of one that does nothing.
            if (value) TimelineSlider.SetBinding(VisibilityProperty, new Binding(nameof(MainViewModel.CanSeek)) { Converter = new BooleanToVisibilityConverter() });
        }
    }

    // In a narrow window the timeline is worth more than the numbers beside it.
    private void FitTimes()
    {
        if (!IsCompact) return;
        PositionLabel.Visibility = DurationLabel.Visibility = ActualWidth < 400 ? Visibility.Collapsed : Visibility.Visible;
    }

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
