using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Nagi.Core.Model;
using Nagi.Presentation.Lists;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
using Nagi.WinUI.Controls;
using Nagi.WinUI.Converters;
using Nagi.WinUI.Helpers;
using Windows.System;

namespace Nagi.WinUI.Pages;

public abstract class SongListPage : ViewModelPage
{
    private readonly List<NowPlayingIndicatorBinder> _nowPlayingBinders = new();
    private SongListViewModelBase? _viewModel;
    private PlayerViewModel? _player;
    private ListView[] _songLists = [];

    protected void InitializeSongList(SongListViewModelBase viewModel, Border columnHeaderHost, params ListView[] songLists)
    {
        _viewModel = viewModel;
        _songLists = songLists;
        _player = GetViewModel<PlayerViewModel>();
        columnHeaderHost.Child = CreateColumnHeader(viewModel);
        foreach (var list in songLists)
        {
            list.SelectionChanged += OnSelectionChanged;
            list.DoubleTapped += OnDoubleTapped;
            list.PreviewKeyDown += OnPreviewKeyDown;
            list.ContainerContentChanging += OnContainerContentChanging;
        }
        Loaded += AttachNowPlayingBinders;
        Unloaded += DetachNowPlayingBinders;
    }

    protected virtual ListView ActiveSongList => _songLists[0];

    protected virtual Song? GetSong(object? item) => item as Song;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (!_viewModel!.HasLoadedPlaylists) _ = _viewModel.LoadAvailablePlaylistsAsync();
        if (_viewModel is IDetailListViewModel detail && e.Parameter is INavigationParameter parameter)
            await detail.OpenAsync(parameter);
    }

    internal SongListViewModelBase SongList => _viewModel!;

    internal bool ClearSelection()
    {
        if (ActiveSongList.SelectedItems.Count == 0) return false;
        ActiveSongList.SelectedItems.Clear();
        return true;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListViewBase listView) _viewModel!.OnSongsSelectionChanged(listView.SelectedItems);
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is SongRow row) row.ViewModel = _viewModel;
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || e.OriginalSource is not ListViewItem { Content: var item } ||
            GetSong(item) is not { } song) return;

        e.Handled = true;
        var play = _viewModel!.PlaySongCommand;
        if (!e.KeyStatus.WasKeyDown && play.CanExecute(song)) play.Execute(song);
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: var item } && GetSong(item) is { } song)
            _viewModel!.PlaySongCommand.Execute(song);
    }

    private static SongRow CreateColumnHeader(SongListViewModelBase viewModel)
    {
        var header = new SongRow(isHeader: true) { ViewModel = viewModel };
        header.SetBinding(VisibilityProperty, new Binding
        {
            Source = viewModel,
            Path = new PropertyPath(nameof(SongListViewModelBase.ShowsColumnHeader)),
            Converter = new BooleanToVisibilityConverter()
        });
        return header;
    }

    private void AttachNowPlayingBinders(object sender, RoutedEventArgs e)
    {
        if (_nowPlayingBinders.Count > 0) return;
        foreach (var list in _songLists)
            _nowPlayingBinders.Add(new NowPlayingIndicatorBinder(list, _player!, item => GetSong(item)?.Id));
    }

    private void DetachNowPlayingBinders(object sender, RoutedEventArgs e)
    {
        foreach (var binder in _nowPlayingBinders) binder.Dispose();
        _nowPlayingBinders.Clear();
    }
}
