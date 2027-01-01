using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.MusicServers;

public sealed class MusicServerPrompts : IDisposable
{
    private readonly IMusicServerService _musicServers;
    private readonly ILibraryNotifier _libraryNotifier;
    private readonly IMusicPlaybackService _playback;
    private readonly IUIService _ui;
    private readonly IDispatcherService _dispatcher;
    private readonly ILogger<MusicServerPrompts> _logger;
    private bool _isExplainingSongFailure;
    private readonly HashSet<Guid> _offeredSignIns = [];

    public MusicServerPrompts(IMusicServerService musicServers, ILibraryNotifier libraryNotifier,
        IMusicPlaybackService playback, IUIService ui, IDispatcherService dispatcher, ILogger<MusicServerPrompts> logger)
    {
        _musicServers = musicServers;
        _libraryNotifier = libraryNotifier;
        _playback = playback;
        _ui = ui;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    public void Start()
    {
        _playback.ServerSongFailed += OnServerSongFailed;
        _musicServers.SignInRejected += OnSignInRejected;
        _libraryNotifier.Changed += OnLibraryChanged;
        _musicServers.StartPeriodicSync();
    }

    public void Dispose()
    {
        _playback.ServerSongFailed -= OnServerSongFailed;
        _musicServers.SignInRejected -= OnSignInRejected;
        _libraryNotifier.Changed -= OnLibraryChanged;
    }

    private void OnLibraryChanged(object? sender, LibraryChange change)
    {
        if (change.Kind == LibraryChangeKind.LibraryCleared)
            _dispatcher.TryEnqueue(_offeredSignIns.Clear);
        else if (change is { Kind: LibraryChangeKind.RootRemoved, FolderId: { } folderId })
            _dispatcher.TryEnqueue(() => _offeredSignIns.Remove(folderId));
    }

    private void OnServerSongFailed(Song song) => _ = ExplainServerSongFailureAsync(song);

    // Jellyfin keeps streaming with a sign-in it no longer accepts, so playback alone wouldn't reveal it.
    private void OnSignInRejected(Guid folderId) => _dispatcher.TryEnqueue(() => _ = OfferSignInAsync(folderId));

    private async Task ExplainServerSongFailureAsync(Song song)
    {
        if (_isExplainingSongFailure) return;
        _isExplainingSongFailure = true;
        try
        {
            MusicServerError? error = null;
            try
            {
                await _musicServers.CheckSongAsync(song);
            }
            catch (MusicServerException ex)
            {
                error = ex.Error;
                _logger.LogWarning(ex, "Server song {SongId} couldn't be played.", song.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Server song {SongId} couldn't be played.", song.Id);
            }

            if (await _musicServers.GetServerAsync(song.FolderId) is not { } server) return;
            var name = server.Folder.Name;
            await MusicServerErrors.ShowAsync(_ui, song.FolderId, name, error, error == MusicServerError.NotFound
                ? ResourceFormatter.Format(Strings.Player_ServerSongGone_Format, song.Title, name)
                : ResourceFormatter.Format(Strings.Player_ServerSongFailed_Format, song.Title, name));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to explain why server song {SongId} couldn't be played.", song.Id);
        }
        finally
        {
            _isExplainingSongFailure = false;
        }
    }

    private async Task OfferSignInAsync(Guid folderId)
    {
        if (!_offeredSignIns.Add(folderId)) return;
        try
        {
            var server = await _musicServers.GetServerAsync(folderId);
            if (server is null)
                _offeredSignIns.Remove(folderId);
            else if (_offeredSignIns.Contains(folderId))
                await MusicServerErrors.OfferSignInAsync(_ui, folderId, server.Folder.Name);
        }
        catch (Exception ex)
        {
            _offeredSignIns.Remove(folderId);
            _logger.LogError(ex, "Failed to offer to sign in to server folder {FolderId} again.", folderId);
        }
    }
}
