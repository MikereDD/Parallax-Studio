using System.Windows.Controls;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.Core.Models;

namespace ParallaxStudio.App.Views;

public partial class PlaybackOptionsView : UserControl
{
    public PlaybackOptionsView() => InitializeComponent();

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private async void AudioTracks_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.IsRefreshingMediaNavigation) return;
        if (sender is ListBox { SelectedItem: MediaTrack track })
            await ViewModel.SelectAudioTrackAsync(track);
    }

    private async void SubtitleTracks_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.IsRefreshingMediaNavigation) return;
        if (sender is ListBox { SelectedItem: MediaTrack track })
            await ViewModel.SelectSubtitleTrackAsync(track);
    }

    private async void Chapters_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.IsRefreshingMediaNavigation) return;
        if (sender is ListBox { SelectedItem: MediaChapter chapter })
            await ViewModel.SelectChapterAsync(chapter);
    }
}
