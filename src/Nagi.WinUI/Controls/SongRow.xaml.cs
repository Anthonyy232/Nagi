using System.Windows.Input;
using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Nagi.Core.Model;
using Nagi.Presentation.Lists;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;
using Nagi.WinUI.Helpers;
using Nagi.WinUI.Styles;

namespace Nagi.WinUI.Controls;

public sealed partial class SongRow : UserControl, INowPlayingRow
{
    public static readonly DependencyProperty SongProperty = DependencyProperty.Register(
        nameof(Song), typeof(Song), typeof(SongRow),
        new PropertyMetadata(null, (d, _) => ((SongRow)d).UpdateTextCells()));

    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(SongListViewModelBase), typeof(SongRow),
        new PropertyMetadata(null, (d, e) => ((SongRow)d).BindColumns((SongListViewModelBase?)e.NewValue)));

    private static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(SongListColumns), typeof(SongRow),
        new PropertyMetadata(SongListColumns.None, (d, _) => ((SongRow)d).ApplyColumns()));

    public static readonly DependencyProperty ShowDiscNumberProperty = DependencyProperty.Register(
        nameof(ShowDiscNumber), typeof(bool), typeof(SongRow),
        new PropertyMetadata(true, (d, _) => ((SongRow)d).UpdateTextCells()));

    private readonly List<(SongListColumns Column, TextBlock Cell)> _textCells = [];
    private readonly bool _isHeader;
    private FrameworkElement _titleCell;
    private FrameworkElement _artistCell;
    private FrameworkElement _albumCell;

    public SongRow() : this(isHeader: false)
    {
    }

    public SongRow(bool isHeader)
    {
        _isHeader = isHeader;
        InitializeComponent();
        _titleCell = SongTitle;
        _artistCell = ArtistCell;
        _albumCell = AlbumLink;

        if (isHeader) BecomeHeader();
        ApplyColumns();
    }

    public Song? Song
    {
        get => (Song?)GetValue(SongProperty);
        set => SetValue(SongProperty, value);
    }

    public SongListViewModelBase? ViewModel
    {
        get => (SongListViewModelBase?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private SongListColumns Columns => (SongListColumns)GetValue(ColumnsProperty);

    public bool ShowDiscNumber
    {
        get => (bool)GetValue(ShowDiscNumberProperty);
        set => SetValue(ShowDiscNumberProperty, value);
    }

    private void BindColumns(SongListViewModelBase? viewModel)
    {
        if (viewModel is null) ClearValue(ColumnsProperty);
        else SetBinding(ColumnsProperty, new Binding { Source = viewModel, Path = new PropertyPath(nameof(SongListViewModelBase.VisibleColumns)) });
    }

    private static Style SecondaryTextStyle => (Style)Application.Current.Resources[AppResourceKeys.SongListViewPageSecondaryTextBlockStyle];

    private static (double Width, TextAlignment Alignment) GetCellLayout(SongListColumns column) => column switch
    {
        SongListColumns.TrackNumber => (30, TextAlignment.Center),
        SongListColumns.Year or SongListColumns.Bpm => (40, TextAlignment.Center),
        SongListColumns.Bitrate => (56, TextAlignment.Right),
        SongListColumns.PlayCount => (48, TextAlignment.Right),
        SongListColumns.LastPlayed or SongListColumns.DateAdded or SongListColumns.FileCreatedDate => (84, TextAlignment.Right),
        SongListColumns.Duration => (58, TextAlignment.Right),
        _ => throw new ArgumentOutOfRangeException(nameof(column), column, null)
    };

    private void AddTextCell(SongListColumns column, int gridColumn)
    {
        var (width, alignment) = GetCellLayout(column);
        var cell = new TextBlock
        {
            Width = width,
            Margin = new Thickness(12, 0, 0, 0),
            TextAlignment = alignment,
            Style = SecondaryTextStyle
        };
        if (_isHeader)
        {
            var label = SongListColumnsHelper.GetLabel(column);
            cell.Text = column == SongListColumns.TrackNumber ? "#" : label;
            ToolTipService.SetToolTip(cell, label);
        }
        Grid.SetColumn(cell, gridColumn);
        RowGrid.Children.Add(cell);
        _textCells.Add((column, cell));
    }

    private void UpdateTextCells()
    {
        if (_isHeader) return;
        var song = Song;
        foreach (var (column, cell) in _textCells)
            cell.Text = song is null ? string.Empty : SongListColumnsHelper.GetText(column, song, ShowDiscNumber);
    }

    private void BecomeHeader()
    {
        RowGrid.Height = 32;
        RowGrid.ContextFlyout = null;
        PlayButton.Opacity = 0;
        PlayButton.IsHitTestVisible = false;
        PlayButton.IsTabStop = false;
        AutomationProperties.SetAccessibilityView(PlayButton, AccessibilityView.Raw);
        SongTitle.Visibility = Visibility.Collapsed;
        ArtistCell.Visibility = Visibility.Collapsed;
        AlbumLink.Visibility = Visibility.Collapsed;
        _titleCell = AddHeaderLabel(2, SongListColumnsHelper.GetLabel(SongListColumns.Title));
        _artistCell = AddHeaderLabel(3, SongListColumnsHelper.GetLabel(SongListColumns.Artist));
        _albumCell = AddHeaderLabel(4, SongListColumnsHelper.GetLabel(SongListColumns.Album));
    }

    private TextBlock AddHeaderLabel(int gridColumn, string text)
    {
        var label = new TextBlock { Text = text, Margin = new Thickness(12, 0, 0, 0), Style = SecondaryTextStyle };
        Grid.SetColumn(label, gridColumn);
        RowGrid.Children.Add(label);
        return label;
    }

    // A hidden cell collapses its Auto column, but a star column keeps its share and MinWidth.
    private void ApplyColumns()
    {
        var columns = Columns;
        SetStarColumn(TitleColumn, _titleCell, columns.HasFlag(SongListColumns.Title), minWidth: 0);
        SetStarColumn(ArtistColumn, _artistCell, columns.HasFlag(SongListColumns.Artist), minWidth: 112);
        SetStarColumn(AlbumColumn, _albumCell, columns.HasFlag(SongListColumns.Album), minWidth: 112);

        foreach (var (column, cell) in _textCells)
        {
            RowGrid.Children.Remove(cell);
            if (column != SongListColumns.TrackNumber)
                RowGrid.ColumnDefinitions.RemoveAt(RowGrid.ColumnDefinitions.Count - 1);
        }
        _textCells.Clear();

        foreach (var column in SongListColumnsHelper.All)
        {
            if (!columns.HasFlag(column)) continue;
            if (column is SongListColumns.Title or SongListColumns.Artist or SongListColumns.Album) continue;
            if (column != SongListColumns.TrackNumber)
                RowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            AddTextCell(column, column == SongListColumns.TrackNumber ? 1 : RowGrid.ColumnDefinitions.Count - 1);
        }
        UpdateTextCells();
    }

    private static void SetStarColumn(ColumnDefinition column, FrameworkElement cell, bool isVisible, double minWidth)
    {
        column.Width = isVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        column.MinWidth = isVisible ? minWidth : 0;
        cell.Visibility = ToVisibility(isVisible);
    }

    private static Visibility ToVisibility(bool isVisible) => isVisible ? Visibility.Visible : Visibility.Collapsed;

    public void SetNowPlaying(bool isCurrent, bool isPlaying)
    {
        NowPlayingIndicator.IsActive = isCurrent;
        NowPlayingIndicator.IsPlaying = isPlaying;
        INowPlayingRow.HighlightTitle(SongTitle, isCurrent);
    }

    private void SongMenu_Opening(object sender, object e)
    {
        if (ViewModel is not { } viewModel || Song is not { } song) return;

        if (this.FindAscendant<ListViewItem>() is { } container
            && ItemsControl.ItemsControlFromItemContainer(container) is ListViewBase list
            && !list.SelectedItems.Contains(container.Content))
            list.SelectedItem = container.Content;

        var items = ((MenuFlyout)sender).Items;
        items.Add(MenuItem(Strings.Generic_Play, viewModel.PlaySelectedSongsCommand));
        items.Add(MenuItem(Strings.SongList_Context_PlayNext, viewModel.PlaySelectedSongsNextCommand));
        items.Add(MenuItem(Strings.SongList_Context_AddToQueue, viewModel.AddSelectedSongsToQueueCommand));

        if (viewModel.IsSingleSongSelected)
            items.Add(MenuItem(viewModel.SelectedFavoriteActionText, viewModel.ToggleSelectedFavoriteCommand));
        else
        {
            var favorites = new MenuFlyoutSubItem { Text = Strings.Listening_Favorites };
            favorites.Items.Add(MenuItem(Strings.Listening_AddFavorite, viewModel.SetSelectedFavoritesCommand, true));
            favorites.Items.Add(MenuItem(Strings.Listening_RemoveFavorite, viewModel.SetSelectedFavoritesCommand, false));
            items.Add(favorites);
        }

        var playlists = new MenuFlyoutSubItem { Text = Strings.SongList_Context_AddToPlaylist };
        PlaylistMenuFlyoutHelper.Populate(playlists, viewModel.AvailablePlaylists, viewModel.AddSelectedSongsToPlaylistCommand);
        items.Add(playlists);

        if (viewModel.IsSingleSongSelected)
        {
            items.Add(new MenuFlyoutSeparator());
            if (viewModel.ShowsGoToAlbum)
                items.Add(MenuItem(Strings.SongList_Context_GoToAlbum, viewModel.GoToAlbumCommand, song));
            if (viewModel.ShowsGoToArtist)
            {
                var artists = new MenuFlyoutSubItem { Text = Strings.SongList_Context_GoToArtist };
                items.Add(artists);
                _ = PopulateArtistMenuAsync(artists, song, viewModel);
            }
            if (viewModel.ShowInFolderCommand.CanExecute(song))
                items.Add(MenuItem(Strings.SongList_Context_ShowInExplorer, viewModel.ShowInFolderCommand, song));
            items.Add(MenuItem(Strings.SongList_Context_SongInfo, viewModel.ShowSongInfoCommand, song));
        }

        if (viewModel.RemoveSelectionCommand is { } remove)
        {
            items.Add(new MenuFlyoutSeparator());
            items.Add(MenuItem(Strings.SongList_Context_RemoveFromPlaylist, remove));
        }
    }

    private void SongMenu_Closed(object sender, object e) => ((MenuFlyout)sender).Items.Clear();

    private static MenuFlyoutItem MenuItem(string text, ICommand command, object? parameter = null) =>
        new() { Text = text, Command = command, CommandParameter = parameter };

    private static async Task PopulateArtistMenuAsync(MenuFlyoutSubItem menu, Song song, SongListViewModelBase viewModel)
    {
        IReadOnlyList<Artist>? artists = song.GetCreditedArtists();
        if (artists.Count == 0)
        {
            var loading = new MenuFlyoutItem { Text = Strings.Status_Loading, IsEnabled = false };
            menu.Items.Add(loading);
            artists = await viewModel.GetArtistsForSongAsync(song);
            if (artists is null)
            {
                loading.Text = Strings.Error_FailedToLoadArtists;
                return;
            }
            menu.Items.Remove(loading);
        }

        if (artists.Count == 0)
            menu.Items.Add(new MenuFlyoutItem { Text = Artist.UnknownArtistName, IsEnabled = false });

        foreach (var artist in artists)
            menu.Items.Add(MenuItem(artist.Name, viewModel.GoToArtistCommand,
                new ArtistNavigationRequest { ArtistId = artist.Id, ArtistName = artist.Name }));
    }
}
