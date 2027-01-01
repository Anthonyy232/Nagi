using Nagi.Core.Model;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using System.Diagnostics.CodeAnalysis;

namespace Nagi.Core.MusicServers;

public sealed class MusicServerService : IMusicServerService, IListenSubmitter, IDisposable
{
    internal const string HttpClientName = "MusicServer";
    private const string CredentialResourcePrefix = "MusicServer/";
    private static readonly TimeSpan PeriodicSyncInterval = TimeSpan.FromMinutes(30);

    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly IServerLibrarySync _library;
    private readonly ILibraryNotifier _libraryNotifier;
    private readonly LibraryWriteLock _writeLock;
    private readonly ICredentialLockerService _credentials;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IReadOnlyDictionary<MusicServerKind, MusicServerConnector> _connectors;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MusicServerService> _logger;
    private readonly ConcurrentDictionary<Guid, IMusicServerClient> _clients = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _syncLocks = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _runningSyncs = new();
    private readonly SemaphoreSlim _playsLock = new(1, 1);
    private readonly CancellationTokenSource _shutdownCts = new();

    public MusicServerService(
        IDbContextFactory<MusicDbContext> contextFactory,
        IServerLibrarySync library,
        ILibraryNotifier libraryNotifier,
        LibraryWriteLock writeLock,
        ICredentialLockerService credentials,
        IHttpClientFactory httpClientFactory,
        AppIdentity appInfo,
        ILogger<MusicServerService> logger,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory;
        _library = library;
        _libraryNotifier = libraryNotifier;
        _writeLock = writeLock;
        _credentials = credentials;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _connectors = new Dictionary<MusicServerKind, MusicServerConnector>
        {
            [MusicServerKind.OpenSubsonic] = new OpenSubsonicConnector(appInfo.Name),
            [MusicServerKind.Jellyfin] = new JellyfinConnector(appInfo)
        };
        _libraryNotifier.Changed += OnLibraryChanged;
    }

    public event Action<Guid>? SignInRejected;

    public bool SupportsApiKey(MusicServerKind kind) => _connectors[kind].SupportsApiKey;

    public Task<Folder> AddAsync(MusicServerKind kind, string address, string userName, string password) =>
        AddCoreAsync(kind, address, userName.Trim(), password, false);

    public Task<Folder> AddWithApiKeyAsync(MusicServerKind kind, string address, string apiKey) =>
        SupportsApiKey(kind)
            ? AddCoreAsync(kind, address, string.Empty, apiKey.Trim(), true)
            : throw new MusicServerException(MusicServerError.SignInMethodUnsupported, $"{kind} servers don't take API keys.");

    public async Task SignInAsync(Guid folderId, string password)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var server = await context.MusicServers.FirstOrDefaultAsync(s => s.FolderId == folderId).ConfigureAwait(false)
                     ?? throw new MusicServerException(MusicServerError.NotFound, $"Server folder {folderId} is no longer in the library.");

        var signIn = await ConnectAsync(server, server.UsesApiKey ? password.Trim() : password).ConfigureAwait(false);
        if (!string.Equals(signIn.UserName, server.UserName, StringComparison.OrdinalIgnoreCase))
            throw new MusicServerException(MusicServerError.DifferentAccount, $"The API key is for {signIn.UserName}, not {server.UserName}.");
        if (!_credentials.SaveCredential(CredentialResource(folderId), server.UserName, signIn.Secret))
            throw new MusicServerException(MusicServerError.SignInNotSaved, $"The sign-in for {server.BaseUrl} couldn't be saved.");
        server.UserId = signIn.UserId;
        await context.SaveChangesAsync().ConfigureAwait(false);
        _clients.TryRemove(folderId, out _);
        _logger.LogInformation("Signed in to server folder {FolderId} again.", folderId);
    }

    public async Task<bool> RemoveAsync(Guid folderId)
    {
        IMusicServerClient? client = null;
        try
        {
            client = await GetClientAsync(folderId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (MusicServerException ex)
        {
            _logger.LogDebug(ex, "Server folder {FolderId} has no sign-in to end.", folderId);
        }

        CancelSync(folderId);
        if (!await _library.RemoveAsync(folderId).ConfigureAwait(false)) return false;
        ForgetServer(folderId);
        if (client is not null) _ = SignOutAsync(folderId, client);
        return true;
    }

    public async Task<MusicServer?> GetServerAsync(Guid folderId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.MusicServers.AsNoTracking().Include(s => s.Folder)
            .FirstOrDefaultAsync(s => s.FolderId == folderId).ConfigureAwait(false);
    }

    public async Task SyncAsync(Guid folderId, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var syncCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdownCts.Token);
        var syncLock = SyncLockFor(folderId);
        await syncLock.WaitAsync(syncCts.Token).ConfigureAwait(false);
        _runningSyncs[folderId] = syncCts;
        try
        {
            var client = await GetClientAsync(folderId, syncCts.Token).ConfigureAwait(false)
                         ?? throw new OperationCanceledException($"Server folder {folderId} was removed.");

            await PushPendingFavoritesAsync(folderId, syncCts.Token).ConfigureAwait(false);
            await ReportPlaysAsync(folderId, syncCts.Token).ConfigureAwait(false);
            await _library.SyncAsync(folderId, client, progress, syncCts.Token).ConfigureAwait(false);
        }
        finally
        {
            _runningSyncs.TryRemove(KeyValuePair.Create(folderId, syncCts));
            syncLock.Release();
        }
    }

    public void CancelSyncs()
    {
        foreach (var folderId in _runningSyncs.Keys) CancelSync(folderId);
    }

    private void CancelSync(Guid folderId)
    {
        if (!_runningSyncs.TryGetValue(folderId, out var sync)) return;
        try
        {
            sync.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async Task SyncAllAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        List<Guid> folderIds;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            folderIds = await context.MusicServers.Select(s => s.FolderId).ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var folderId in folderIds)
        {
            try
            {
                await SyncAsync(folderId, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_shutdownCts.IsCancellationRequested)
            {
                _logger.LogDebug("Server folder {FolderId} was removed while it synced.", folderId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Couldn't sync server folder {FolderId}.", folderId);
                if (ex is MusicServerException { Error: MusicServerError.SignInFailed }) SignInRejected?.Invoke(folderId);
                progress?.Report(new ScanProgress
                {
                    StatusText = Resources.Strings.Status_ServerSyncIncomplete,
                    IsWarning = true,
                    Percentage = 100
                });
            }
        }
    }

    public void StartPeriodicSync() => _ = Task.Run(() => SyncPeriodicallyAsync(_shutdownCts.Token));

    public string Name => "music servers";

    public IReadOnlyCollection<Setting> Settings => [];

    public Task UpdateNowPlayingAsync(Song song) => Task.CompletedTask;

    public Task SubmitPendingAsync(CancellationToken cancellationToken) => ReportPlaysAsync(null, cancellationToken);

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task ReportPlaysAsync(Guid? folderId, CancellationToken cancellationToken)
    {
        await _playsLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (folderId == null && !await context.MusicServers.AnyAsync(cancellationToken).ConfigureAwait(false)) return;

            var pending = await context.ListenHistory
                .Where(lh => lh.Song.RemoteId != null && (folderId == null || lh.Song.FolderId == folderId)
                             && lh.IsEligibleForScrobbling && !lh.IsSubmittedToServer)
                .OrderBy(lh => lh.ListenTimestampUtc)
                .Select(lh => new { lh.Id, lh.SongId, lh.Song.FolderId, RemoteId = lh.Song.RemoteId!, lh.ListenTimestampUtc })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            foreach (var server in pending.GroupBy(play => play.FolderId))
            {
                try
                {
                    var client = await GetClientAsync(server.Key, cancellationToken).ConfigureAwait(false);
                    if (client is null) continue;
                    foreach (var play in server)
                    {
                        try
                        {
                            await client.ReportPlayedAsync(play.RemoteId, play.ListenTimestampUtc, cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (MusicServerException ex) when (ex.Error == MusicServerError.NotFound)
                        {
                            _logger.LogWarning("Dropping a play of song {SongId}: it is no longer on its server.", play.SongId);
                        }

                        await context.ListenHistory.Where(lh => lh.Id == play.Id)
                            .ExecuteUpdateAsync(setters => setters.SetProperty(lh => lh.IsSubmittedToServer, true),
                                CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                }
                catch (MusicServerException ex)
                {
                    _logger.LogWarning(ex, "Couldn't report plays to server folder {FolderId}; will retry.", server.Key);
                }
            }
        }
        finally
        {
            _playsLock.Release();
        }
    }

    public async Task<Uri?> GetStreamUriAsync(Song song)
    {
        if (!song.IsFromServer) return null;
        try
        {
            var client = await GetClientAsync(song.FolderId, CancellationToken.None).ConfigureAwait(false);
            return client?.GetStreamUri(song.RemoteId!);
        }
        catch (MusicServerException ex)
        {
            _logger.LogWarning(ex, "Can't stream song {SongId}.", song.Id);
            return null;
        }
    }

    public async Task CheckSongAsync(Song song, CancellationToken cancellationToken = default)
    {
        if (!song.IsFromServer) return;
        var client = await GetClientAsync(song.FolderId, cancellationToken).ConfigureAwait(false)
                     ?? throw new MusicServerException(MusicServerError.NotFound, $"Server folder {song.FolderId} is no longer in the library.");
        await client.CheckSongAsync(song.RemoteId!, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> GetLyricsAsync(Song song, CancellationToken cancellationToken = default)
    {
        if (!song.IsFromServer) return null;
        try
        {
            var client = await GetClientAsync(song.FolderId, cancellationToken).ConfigureAwait(false);
            return client is null ? null : await client.GetLyricsAsync(song.RemoteId!, cancellationToken).ConfigureAwait(false);
        }
        catch (MusicServerException ex) when (ex.Error is MusicServerError.UnsupportedServer or MusicServerError.ServerError
                                                  or MusicServerError.NotFound)
        {
            _logger.LogDebug(ex, "Couldn't get lyrics for song {SongId} from its server.", song.Id);
            return null;
        }
    }

    public void Dispose()
    {
        if (_shutdownCts.IsCancellationRequested) return;
        _libraryNotifier.Changed -= OnLibraryChanged;
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
    }

    private async Task SyncPeriodicallyAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PeriodicSyncInterval, _timeProvider);
        try
        {
            do
            {
                try
                {
                    await SyncAllAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Syncing music servers failed.");
                }
            } while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<Folder> AddCoreAsync(MusicServerKind kind, string address, string userName, string secret,
        bool usesApiKey)
    {
        var server = new MusicServer
        {
            FolderId = Guid.NewGuid(),
            Kind = kind,
            BaseUrl = _connectors[kind].NormalizeAddress(address),
            UserName = userName,
            UsesApiKey = usesApiKey
        };
        if (!usesApiKey) await EnsureNotAddedAsync(server).ConfigureAwait(false);
        var signIn = await ConnectAsync(server, secret).ConfigureAwait(false);
        server.UserName = signIn.UserName;
        server.UserId = signIn.UserId;
        try
        {
            if (usesApiKey) await EnsureNotAddedAsync(server).ConfigureAwait(false);
            var name = await GetUniqueNameAsync(signIn.ServerName, server).ConfigureAwait(false);

            var resource = CredentialResource(server.FolderId);
            if (!_credentials.SaveCredential(resource, server.UserName, signIn.Secret))
                throw new MusicServerException(MusicServerError.SignInNotSaved, $"The sign-in for {server.BaseUrl} couldn't be saved.");
            try
            {
                var folder = await _library.AddAsync(server, name).ConfigureAwait(false);
                _logger.LogInformation("Added {Kind} server {BaseUrl} as folder {FolderId}.", kind, server.BaseUrl, folder.Id);
                return folder;
            }
            catch
            {
                _credentials.RemoveCredential(resource);
                throw;
            }
        }
        catch
        {
            var client = _connectors[kind].CreateClient(_httpClientFactory.CreateClient(HttpClientName), server, signIn.Secret);
            _ = SignOutAsync(server.FolderId, client);
            throw;
        }
    }

    private Task<ServerSignIn> ConnectAsync(MusicServer server, string secret) =>
        _connectors[server.Kind].SignInAsync(_httpClientFactory.CreateClient(HttpClientName), server, secret);

    private async Task<string> GetUniqueNameAsync(string name, MusicServer server)
    {
        var host = new Uri(server.BaseUrl).Authority;
        string[] candidates = [name, $"{name} ({host})", $"{name} ({server.UserName}@{host})"];
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var taken = await context.Folders.Where(f => f.ParentFolderId == null && candidates.Contains(f.Name))
            .Select(f => f.Name).ToListAsync().ConfigureAwait(false);
        return candidates.FirstOrDefault(candidate => !taken.Contains(candidate)) ?? candidates[^1];
    }

    private async Task EnsureNotAddedAsync(MusicServer server)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        if (await context.MusicServers
                .AnyAsync(s => s.Kind == server.Kind && s.BaseUrl == server.BaseUrl && s.UserName == server.UserName)
                .ConfigureAwait(false))
            throw new MusicServerException(MusicServerError.AlreadyAdded, $"{server.UserName} on {server.BaseUrl} is already in the library.");
    }

    public void ForgetSignIns(IEnumerable<Guid> folderIds)
    {
        foreach (var folderId in folderIds) ForgetServer(folderId);
    }

    private async void OnLibraryChanged(object? sender, LibraryChange change)
    {
        if (!change.AffectsFavorites) return;
        try
        {
            var token = _shutdownCts.Token;
            List<Guid> folders;
            await using (var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false))
                folders = await context.Songs.Where(s => s.IsLovedSyncPending)
                    .Select(s => s.FolderId).Distinct().ToListAsync(token).ConfigureAwait(false);
            await Task.WhenAll(folders.Select(id => SyncFavoritesAsync(id, token))).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send changed favorites to music servers.");
        }
    }

    private async Task SignOutAsync(Guid folderId, IMusicServerClient client)
    {
        try
        {
            await client.SignOutAsync(_shutdownCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MusicServerException or OperationCanceledException)
        {
            _logger.LogWarning(ex, "Couldn't sign out of server folder {FolderId}.", folderId);
        }
    }

    private void ForgetServer(Guid folderId)
    {
        _clients.TryRemove(folderId, out _);
        _syncLocks.TryRemove(folderId, out _);
        _credentials.RemoveCredential(CredentialResource(folderId));
    }

    private SemaphoreSlim SyncLockFor(Guid folderId) => _syncLocks.GetOrAdd(folderId, _ => new SemaphoreSlim(1, 1));

    private async Task SyncFavoritesAsync(Guid folderId, CancellationToken cancellationToken)
    {
        var syncLock = SyncLockFor(folderId);
        await syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await PushPendingFavoritesAsync(folderId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            syncLock.Release();
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task PushPendingFavoritesAsync(Guid folderId, CancellationToken cancellationToken)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var pending = await context.Songs
                .Where(s => s.IsLovedSyncPending && s.FolderId == folderId)
                .Select(s => new { s.Id, RemoteId = s.RemoteId!, s.IsLoved })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (pending.Count == 0) return;

            var client = await GetClientAsync(folderId, cancellationToken).ConfigureAwait(false);
            if (client is null) return;
            foreach (var change in pending.GroupBy(song => song.IsLoved))
            {
                await client.SetFavoriteAsync(change.Select(song => song.RemoteId).ToList(), change.Key, cancellationToken)
                    .ConfigureAwait(false);
                var ids = change.Select(song => song.Id).ToList();
                await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await context.Songs.Where(s => ids.Contains(s.Id) && s.IsLoved == change.Key)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.IsLovedSyncPending, false)
                            .SetProperty(s => s.RemoteHash, (string?)null), cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    _writeLock.Release();
                }
            }
        }
        catch (MusicServerException ex)
        {
            _logger.LogWarning(ex, "Couldn't send favorites to server folder {FolderId}; will retry.", folderId);
        }
    }

    private async Task<IMusicServerClient?> GetClientAsync(Guid folderId, CancellationToken cancellationToken)
    {
        if (_clients.TryGetValue(folderId, out var cached)) return cached;

        MusicServer? server;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            server = await context.MusicServers.AsNoTracking().FirstOrDefaultAsync(s => s.FolderId == folderId, cancellationToken)
                .ConfigureAwait(false);
        if (server is null) return null;

        var secret = _credentials.RetrieveCredential(CredentialResource(folderId))?.Password
                     ?? throw new MusicServerException(MusicServerError.SignInFailed, $"No saved sign-in for {server.BaseUrl}.");
        var client = _connectors[server.Kind].CreateClient(_httpClientFactory.CreateClient(HttpClientName), server, secret);
        return _clients.GetOrAdd(folderId, client);
    }

    private static string CredentialResource(Guid folderId) => CredentialResourcePrefix + folderId.ToString("N");
}
