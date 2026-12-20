using Nagi.Core.Model;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Lists;

public abstract partial class SongListViewModelBase : PagedListViewModelBase<Song>
{
    protected readonly ILibraryReader _libraryReader;
    protected readonly IListeningService _listening;
    protected readonly IMusicPlaybackService _playbackService;
    protected readonly IPlaylistService _playlistService;
    protected readonly IUIService _uiService;
    protected readonly IMusicNavigationService _musicNavigationService;
    public bool HasLoadedPlaylists { get; private set; }

    private readonly Lock _fullSongIdsLock = new();
    private Task<ReadOnlyCollection<Guid>>? _fullSongIdLoadTask;
    private int _fullSongIdGeneration;

    private readonly Dictionary<Guid, Song> _firstTracksByAlbum = [];

    protected SongListViewModelBase(
        ILibraryReader libraryReader,
        IListeningService listening,
        ILibraryNotifier libraryNotifier,
        IPlaylistService playlistService,
        IMusicPlaybackService playbackService,
        IMusicNavigationService musicNavigationService,
        IDispatcherService dispatcherService,
        SettingsService settingsService,
        IUIService uiService,
        ILogger logger,
        IReadOnlyList<SongSortOrder> sortOrders,
        Setting<SongSortOrder>? sortOrderSetting,
        TimeProvider? timeProvider = null)
        : base(libraryNotifier, settingsService, dispatcherService, logger, timeProvider)
    {
        _libraryReader = libraryReader;
        Sort = sortOrderSetting is null
            ? new SortOrderSelection<SongSortOrder>(sortOrders, sortOrders[0], SaveSortOrderAsync, OnSortOrderChangedAsync, logger)
            : new SortOrderSelection<SongSortOrder>(sortOrders, sortOrderSetting, settingsService, OnSortOrderChangedAsync, logger);
        _listening = listening;
        _playlistService = playlistService;
        _playbackService = playbackService;
        _musicNavigationService = musicNavigationService;
        _uiService = uiService;

        _playlistService.PlaylistsChanged += OnPlaylistsChanged;

        ChosenColumns = _settingsService.Get(ListSettings.SongListColumns);
        ShowsColumnHeader = _settingsService.Get(ListSettings.ShowSongListHeader);
        _settingsService.SettingChanged += OnSettingChanged;
    }

    private void OnPlaylistsChanged(object? sender, EventArgs e)
    {
        if (!HasLoadedPlaylists || _isDisposed) return;

        _dispatcherService.TryEnqueue(() =>
        {
            if (!_isDisposed)
            {
                _ = LoadAvailablePlaylistsAsync();
            }
        });
    }

    public ObservableRangeCollection<Song> Songs { get; } = new();

    public ObservableCollection<Song> SelectedSongs { get; } = new();

    [ObservableProperty] public partial ObservableCollection<Playlist> AvailablePlaylists { get; set; } = new();

    [ObservableProperty] public partial string PageTitle { get; set; } = Strings.SongList_Songs;

    [ObservableProperty]
    public partial string SelectedItemsCountText { get; set; } = string.Empty;

    public virtual int SelectedItemsCount => SelectedSongs.Count;

    protected static readonly SongSortOrder[] CommonSortOrders =
    [
        SongSortOrder.TitleAsc, SongSortOrder.TitleDesc, SongSortOrder.YearAsc, SongSortOrder.YearDesc,
        SongSortOrder.ArtistAsc, SongSortOrder.ArtistDesc, SongSortOrder.AlbumAsc, SongSortOrder.AlbumDesc,
        SongSortOrder.FileCreatedDateAsc, SongSortOrder.FileCreatedDateDesc,
        SongSortOrder.FileModifiedDateAsc, SongSortOrder.FileModifiedDateDesc
    ];

    public SortOrderSelection<SongSortOrder> Sort { get; }

    protected virtual Task OnSortOrderChangedAsync()
    {
        ClearFullSongIds();
        CurrentPage = 1;
        return LoadAsync(CancellationToken.None);
    }

    protected virtual Task SaveSortOrderAsync(SongSortOrder sortOrder) => Task.CompletedTask;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleColumns))]
    public partial SongListColumns ChosenColumns { get; set; }

    [ObservableProperty] public partial bool ShowsColumnHeader { get; set; }

    public virtual SongListColumns VisibleColumns => ChosenColumns;

    public virtual bool ShowsGoToAlbum => true;

    public virtual bool ShowsGoToArtist => true;

    public virtual ICommand? RemoveSelectionCommand => null;

    private void OnSettingChanged(Setting setting)
    {
        if (setting != ListSettings.SongListColumns && setting != ListSettings.ShowSongListHeader) return;
        _dispatcherService.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            ChosenColumns = _settingsService.Get(ListSettings.SongListColumns);
            ShowsColumnHeader = _settingsService.Get(ListSettings.ShowSongListHeader);
        });
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowInFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowSongInfoCommand))]
    public partial bool IsSingleSongSelected { get; set; }

    public bool HasSelectedSongs => SelectedItemsCount > 0;

    protected override bool ShouldReloadOnLibraryChange(LibraryChange change) =>
        change.AffectsSongs || change.AffectsFavorites;

    protected override void OnLoadingChanged()
    {
        NotifyPlayCommandsChanged();
    }

    private void NotifyPlayCommandsChanged()
    {
        PlayAllSongsCommand.NotifyCanExecuteChanged();
        ShuffleAndPlayAllSongsCommand.NotifyCanExecuteChanged();
        PlayMixCommand.NotifyCanExecuteChanged();
        PlayForCommand.NotifyCanExecuteChanged();
    }

    protected override void OnSearchTermChangedInternal(string value)
    {
        base.OnSearchTermChangedInternal(value);
        if (HasSelectedSongs) DeselectAll();
        ClearFullSongIds();
    }

    protected sealed override Task<PagedResult<Song>> LoadPageItemsAsync(int pageNumber, int pageSize, CancellationToken token)
    {
        return LoadSongsPagedAsync(pageNumber, pageSize, Sort.Current, token);
    }

    protected override Task OnAuxiliaryLoadAsync(CancellationToken token)
    {
        ClearFullSongIds();
        return Task.CompletedTask;
    }

    private bool HasSongIds()
    {
        lock (_fullSongIdsLock) return _fullSongIdLoadTask is not null;
    }

    protected void ClearFullSongIds()
    {
        lock (_fullSongIdsLock)
        {
            _fullSongIdLoadTask = null;
            _fullSongIdGeneration++;
        }
    }

    protected async Task<ReadOnlyCollection<Guid>> GetFullSongIdsAsync(CancellationToken token = default)
    {
        Task<ReadOnlyCollection<Guid>> loadTask;
        int generation;

        lock (_fullSongIdsLock)
        {
            if (_isDisposed) return ReadOnlyCollection<Guid>.Empty;

            token.ThrowIfCancellationRequested();
            generation = _fullSongIdGeneration;
            var sortOrder = Sort.Current;
            loadTask = _fullSongIdLoadTask ??=
                Task.Run(async () => (await LoadAllSongIdsAsync(sortOrder, token)).AsReadOnly(), token);
        }

        try
        {
            await loadTask;
            lock (_fullSongIdsLock)
            {
                return !_isDisposed && generation == _fullSongIdGeneration && _fullSongIdLoadTask is { IsCompletedSuccessfully: true } current
                    ? current.Result : ReadOnlyCollection<Guid>.Empty;
            }
        }
        catch
        {
            lock (_fullSongIdsLock)
            {
                if (_isDisposed || generation != _fullSongIdGeneration)
                    return ReadOnlyCollection<Guid>.Empty;
                if (ReferenceEquals(_fullSongIdLoadTask, loadTask))
                    _fullSongIdLoadTask = null;
            }

            throw;
        }
    }

    protected bool ReplaceCachedSongIds(IEnumerable<Guid> ids)
    {
        lock (_fullSongIdsLock)
        {
            if (_fullSongIdLoadTask is { IsCompletedSuccessfully: true } current && current.Result.SequenceEqual(ids)) return false;
            _fullSongIdLoadTask = Task.FromResult((ids as List<Guid> ?? ids.ToList()).AsReadOnly());
            return true;
        }
    }

    protected int CaptureSongContext()
    {
        lock (_fullSongIdsLock) return _fullSongIdGeneration;
    }

    protected bool IsSongContextCurrent(int generation)
    {
        lock (_fullSongIdsLock) return !_isDisposed && generation == _fullSongIdGeneration;
    }

    protected override string FormatTotalItemsText(PagedResult<Song> result) =>
        ResourceFormatter.Format(Strings.SongList_TotalItems_Format, result.TotalCount);

    protected virtual SongScope? Scope => null;

    protected virtual async Task<PagedResult<Song>> LoadSongsPagedAsync(int pageNumber, int pageSize, SongSortOrder sortOrder,
        CancellationToken cancellationToken = default)
    {
        if (Scope is not { } scope) return new PagedResult<Song>();
        if (IsSearchActive && sortOrder != SongSortOrder.Random &&
            (pageNumber > 1 || !IsPaged && scope is SongScope.LibraryScope || HasSongIds()))
        {
            var ids = await GetFullSongIdsAsync(cancellationToken);
            var page = await _libraryReader.TryGetSongPageByIdsAsync(ids, pageNumber, pageSize, cancellationToken);
            if (page is not null) return page;
            cancellationToken.ThrowIfCancellationRequested();
            ClearFullSongIds();
        }

        return await _libraryReader.GetSongsAsync(scope, SearchTerm, sortOrder, pageNumber, pageSize, cancellationToken);
    }

    protected virtual Task<List<Guid>> LoadAllSongIdsAsync(SongSortOrder sortOrder, CancellationToken token = default) =>
        Scope is { } scope
            ? _libraryReader.GetSongIdsAsync(scope, SearchTerm, sortOrder, token)
            : Task.FromResult(new List<Guid>());

    protected override void ApplyItemsToCollection(PagedResult<Song> result, bool append)
    {
        if (!append) _firstTracksByAlbum.Clear();
        foreach (var song in result.Items) ShareRepeatedMetadata(song);
        if (IsPaged || !result.HasNextPage) _firstTracksByAlbum.Clear();

        Songs.AppendOrReplace(result.Items, append);
        if (result is not DirectoryPage && Songs.Count == result.TotalCount)
            ReplaceCachedSongIds(Songs.Select(song => song.Id));
        UpdateSelectionStatus();
        NotifyPlayCommandsChanged();
    }

    private void ShareRepeatedMetadata(Song song)
    {
        if (song.SortTitle == song.Title) song.SortTitle = song.Title;
        if (song.PrimaryArtistName == song.ArtistName) song.PrimaryArtistName = song.ArtistName;
        if (song.PrimaryArtistSortName == song.PrimaryArtistName) song.PrimaryArtistSortName = song.PrimaryArtistName;

        if (song.Album is not { } album || _firstTracksByAlbum.TryAdd(album.Id, song)) return;

        var first = _firstTracksByAlbum[album.Id];
        if (first.Album?.Id == album.Id) song.Album = first.Album;
        if (song.DirectoryPath == first.DirectoryPath) song.DirectoryPath = first.DirectoryPath;
        if (song.ArtistName == first.ArtistName) song.ArtistName = first.ArtistName;
        if (song.PrimaryArtistName == first.PrimaryArtistName) song.PrimaryArtistName = first.PrimaryArtistName;
        if (song.PrimaryArtistSortName == first.PrimaryArtistSortName) song.PrimaryArtistSortName = first.PrimaryArtistSortName;
        if (song.AlbumArtUriFromTrack == first.AlbumArtUriFromTrack) song.AlbumArtUriFromTrack = first.AlbumArtUriFromTrack;
        if (song.RemoteCoverArtId == first.RemoteCoverArtId) song.RemoteCoverArtId = first.RemoteCoverArtId;
        if (song.MusicBrainzReleaseId == first.MusicBrainzReleaseId) song.MusicBrainzReleaseId = first.MusicBrainzReleaseId;
    }

    public async Task LoadAvailablePlaylistsAsync()
    {
        try
        {
            var playlists = await _playlistService.GetAllPlaylistsAsync();
            if (_isDisposed) return;
            AvailablePlaylists = new ObservableCollection<Playlist>(playlists.Where(playlist => !playlist.IsFromServer));
            HasLoadedPlaylists = true;
            AddSelectedSongsToPlaylistCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load available playlists");
        }
    }

    public virtual void OnSongsSelectionChanged(IEnumerable<object> selectedItems)
    {
        SelectedSongs.Clear();
        foreach (var item in selectedItems.OfType<Song>()) SelectedSongs.Add(item);
        UpdateSelectionStatus();
    }

    public virtual void DeselectAll()
    {
        SelectedSongs.Clear();
        UpdateSelectionStatus();
    }

    protected virtual PlaybackContext GetPlaybackContext() =>
        Scope is SongScope.LibraryScope or SongScope.FavoritesScope && IsSearchActive
            ? new(PlaybackContextType.Search, null)
            : PlaybackContext.Of(Scope ?? SongScope.Library);

    protected Task RunActionAsync(Func<Task> action) => UserAction.RunAsync(action, _logger, _uiService, () => _isDisposed);

    [RelayCommand(CanExecute = nameof(CanExecutePlayAllCommands))]
    private Task PlayAllSongsAsync() => RunActionAsync(async () =>
    {
        var context = GetPlaybackContext();
        var ids = await GetFullSongIdsAsync();
        if (ids.Count == 0) return;
        await _playbackService.PlayAsync(ids, 0, null, context);
    });

    [RelayCommand(CanExecute = nameof(CanExecutePlayAllCommands))]
    private Task ShuffleAndPlayAllSongsAsync() => RunActionAsync(async () =>
    {
        var context = GetPlaybackContext();
        var ids = await GetFullSongIdsAsync();
        if (ids.Count == 0) return;
        await _playbackService.PlayAsync(ids, 0, true, context);
    });

    [RelayCommand]
    private Task PlaySongAsync(Song? song) => song is null ? Task.CompletedTask : RunActionAsync(async () =>
    {
        var generation = CaptureSongContext();
        var context = GetPlaybackContext();
        var ids = await GetFullSongIdsAsync();
        if (!IsSongContextCurrent(generation)) return;
        var startIndex = ids.IndexOf(song.Id);

        if (startIndex == -1)
        {
            await _playbackService.PlayAsync(song.Id);
            return;
        }

        await _playbackService.PlayAsync(ids, startIndex, null, context);
    });

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedSongsCommands))]
    private Task PlaySelectedSongsAsync() => RunActionAsync(async () =>
    {
        var context = GetPlaybackContext();
        var ids = await GetCurrentSelectionIdsAsync();
        if (ids.Count == 0) return;
        await _playbackService.PlayAsync(ids, 0, null, context);
    });

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedSongsCommands))]
    private Task PlaySelectedSongsNextAsync() => RunActionAsync(async () =>
    {
        await _playbackService.PlayNextAsync(await GetCurrentSelectionIdsAsync());
    });

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedSongsCommands))]
    private Task AddSelectedSongsToQueueAsync() => RunActionAsync(async () =>
    {
        var ids = await GetCurrentSelectionIdsAsync();
        if (ids.Count == 0) return;
        await _playbackService.AddRangeToQueueAsync(ids);
    });

    [RelayCommand(CanExecute = nameof(CanAddSelectedSongsToPlaylist))]
    private Task AddSelectedSongsToPlaylistAsync(Playlist? playlist) =>
        playlist is null || !HasSelectedSongs ? Task.CompletedTask : RunActionAsync(async () =>
        {
            var ids = await GetCurrentSelectionIdsAsync();
            if (ids.Count == 0) return;
            await _playlistService.AddSongsToPlaylistAsync(playlist.Id, ids);
        });

    [RelayCommand(CanExecute = nameof(CanShowInFolder))]
    private async Task ShowInFolderAsync(Song? song)
    {
        if ((song ?? SelectedSongs.FirstOrDefault()) is { IsFromServer: false } targetSong)
            await _uiService.ShowInFolderAsync(targetSong.FilePath);
    }

    private bool CanShowInFolder(Song? song) =>
        IsSingleSongSelected && (song ?? SelectedSongs.FirstOrDefault()) is { IsFromServer: false };

    [RelayCommand(CanExecute = nameof(CanExecuteSingleSongCommands))]
    private async Task ShowSongInfoAsync(Song? song)
    {
        if ((song ?? SelectedSongs.FirstOrDefault()) is { } targetSong)
            await _uiService.ShowSongInfoAsync(targetSong);
    }

    [RelayCommand]
    private Task GoToAlbumAsync(Song? song) => song is null ? Task.CompletedTask : _musicNavigationService.OpenAlbumAsync(song);

    public async Task<IReadOnlyList<Artist>?> GetArtistsForSongAsync(Song song)
    {
        try
        {
            return (await _libraryReader.GetArtistsForSongAsync(song.Id)).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the artists of song {SongId}", song.Id);
            return null;
        }
    }

    [RelayCommand]
    private Task GoToArtistAsync(ArtistNavigationRequest? request) =>
        request is null ? Task.CompletedTask : _musicNavigationService.OpenArtistAsync(request);

    protected virtual bool HasPlayableSongs => Songs.Count > 0;

    private bool CanExecutePlayAllCommands() => !IsLoading && HasPlayableSongs;

    private bool CanExecuteSelectedSongsCommands()
    {
        return SelectedItemsCount > 0;
    }

    private bool CanExecuteSingleSongCommands()
    {
        return IsSingleSongSelected;
    }

    private bool CanAddSelectedSongsToPlaylist()
    {
        return CanExecuteSelectedSongsCommands() && AvailablePlaylists.Count > 0;
    }

    protected virtual void UpdateSelectionStatus()
    {
        var count = SelectedItemsCount;
        SelectedItemsCountText = count > 0
            ? ResourceFormatter.Format(Strings.SongList_SelectedCount_Format, count)
            : string.Empty;
        IsSingleSongSelected = count == 1 && SelectedSongs.Count == 1;
        OnPropertyChanged(nameof(SelectedItemsCount));
        OnPropertyChanged(nameof(HasSelectedSongs));
        UpdateSelectionDependentCommands();
    }

    protected virtual Task<List<Guid>> GetCurrentSelectionIdsAsync()
    {
        var selected = SelectedSongs.Select(song => song.Id).ToHashSet();
        return Task.FromResult(Songs.Where(song => selected.Contains(song.Id)).Select(song => song.Id).ToList());
    }

    private void UpdateSelectionDependentCommands()
    {
        PlaySelectedSongsCommand.NotifyCanExecuteChanged();
        PlaySelectedSongsNextCommand.NotifyCanExecuteChanged();
        AddSelectedSongsToQueueCommand.NotifyCanExecuteChanged();
        AddSelectedSongsToPlaylistCommand.NotifyCanExecuteChanged();
        SetSelectedFavoritesCommand.NotifyCanExecuteChanged();
        ToggleSelectedFavoriteCommand.NotifyCanExecuteChanged();
    }

    public override void ResetState()
    {
        base.ResetState();
        _firstTracksByAlbum.Clear();
        DeselectAll();
        ClearFullSongIds();
    }

    public override void Dispose()
    {
        if (_isDisposed) return;

        ResetState();

        _playlistService.PlaylistsChanged -= OnPlaylistsChanged;
        _settingsService.SettingChanged -= OnSettingChanged;

        base.Dispose();
    }
}
