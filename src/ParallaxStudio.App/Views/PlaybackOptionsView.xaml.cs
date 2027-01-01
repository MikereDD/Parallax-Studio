using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.Core.Models;

namespace ParallaxStudio.App.Views;

public partial class PlaybackOptionsView : UserControl
{
    private readonly (TabItem Tab, SidePage Page)[] _pages;
    private bool _following;

    public PlaybackOptionsView()
    {
        InitializeComponent();
        _pages = [(InfoPage, SidePage.Info), (AudioPage, SidePage.Audio), (SubtitlesPage, SidePage.Subtitles), (ChaptersPage, SidePage.Chapters), (TitlesPage, SidePage.Titles)];
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.PropertyChanged -= OnViewModelChanged;
            if (e.NewValue is not MainViewModel) return;
            ViewModel.PropertyChanged += OnViewModelChanged;
            Follow();
        };
    }

    /// <summary>Basic shows information here. Over video it has a region of its own.</summary>
    public bool ShowsInfo
    {
        get => InfoPage.Visibility == Visibility.Visible;
        init => InfoPage.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SidePage)) Follow();
    }

    private void Follow()
    {
        // While a floating panel fades out it keeps its page; Info belongs to another region there.
        if (ViewModel.SidePage == SidePage.Info && !ShowsInfo) return;
        _following = true;
        Pages.SelectedItem = _pages.First(page => page.Page == ViewModel.SidePage).Tab;
        _following = false;
    }

    private void Pages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Lists inside the pages raise the same event.
        if (_following || e.OriginalSource != Pages || DataContext is not MainViewModel || Pages.SelectedItem is not TabItem tab) return;
        ViewModel.SelectSidePage(_pages.First(page => page.Tab == tab).Page);
    }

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
