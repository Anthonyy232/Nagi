using Microsoft.UI.Xaml.Controls;
using Nagi.Presentation.Lists;

namespace Nagi.WinUI.Pages;

public sealed partial class AlbumViewPage : SongListPage
{
    public AlbumViewPage()
    {
        InitializeComponent();
        ViewModel = GetViewModel<AlbumViewViewModel>();
        InitializeSongList(ViewModel, ColumnHeaderHost, SongsListView, GroupedSongsListView);
    }

    public AlbumViewViewModel ViewModel { get; }

    protected override ListView ActiveSongList => ViewModel.IsGroupedByDisc ? GroupedSongsListView : SongsListView;
}
