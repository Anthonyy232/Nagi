using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Lists;

public interface IDetailListViewModel
{
    Task OpenAsync(INavigationParameter parameter);
}

public abstract class DetailSongListViewModelBase<TParameter> : SongListViewModelBase, IDetailListViewModel
    where TParameter : INavigationParameter
{
    private CancellationTokenSource _openCts = new();

    protected DetailSongListViewModelBase(ILibraryReader libraryReader, IListeningService listening,
        ILibraryNotifier libraryNotifier, IPlaylistService playlistService, IMusicPlaybackService playbackService,
        IMusicNavigationService musicNavigationService, IDispatcherService dispatcherService,
        SettingsService settingsService, IUIService uiService, ILogger logger,
        IReadOnlyList<SongSortOrder> sortOrders, Setting<SongSortOrder>? sortOrderSetting, TimeProvider? timeProvider = null)
        : base(libraryReader, listening, libraryNotifier, playlistService, playbackService, musicNavigationService,
            dispatcherService, settingsService, uiService, logger, sortOrders, sortOrderSetting, timeProvider)
    {
    }

    protected CancellationToken OpenToken => _openCts.Token;

    protected virtual bool LoadsSongsWithDetails => false;

    protected virtual string NotFoundTitle => Strings.Generic_NoItems;

    protected virtual string? OpenErrorTitle => null;

    protected abstract Task<bool> OpenDetailsAsync(TParameter parameter, CancellationToken token);

    protected virtual void ClearDetails()
    {
    }

    Task IDetailListViewModel.OpenAsync(INavigationParameter parameter) => OpenAsync((TParameter)parameter);

    public async Task OpenAsync(TParameter parameter)
    {
        if (_isDisposed) return;
        ResetState();
        var token = OpenToken;
        CurrentPage = 1;
        TotalItemCount = 0;
        Songs.Clear();
        _logger.LogDebug("Opening {Parameter}", parameter);

        try
        {
            var details = OpenDetailsAsync(parameter, token);
            var songs = LoadsSongsWithDetails ? LoadAsync(token) : Task.CompletedTask;
            await Task.WhenAll(details, songs);
            if (token.IsCancellationRequested || _isDisposed) return;

            if (!details.Result)
            {
                _logger.LogWarning("Could not find {Parameter}", parameter);
                PageTitle = NotFoundTitle;
                TotalItemsText = FormatTotalItemsText(new PagedResult<Song>());
                Songs.Clear();
                ClearDetails();
                return;
            }

            if (!LoadsSongsWithDetails) await LoadAsync(token);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || _isDisposed) return;
            _logger.LogError(ex, "Failed to open {Parameter}", parameter);
            if (OpenErrorTitle is { } title) PageTitle = title;
            TotalItemsText = LoadErrorText;
            HasLoadError = true;
            Songs.Clear();
            ClearDetails();
        }
    }

    public override void ResetState()
    {
        _openCts.Cancel();
        _openCts.Dispose();
        _openCts = new CancellationTokenSource();
        base.ResetState();
    }
}
