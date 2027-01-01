using Microsoft.Extensions.Logging;
using Nagi.Core.Metadata;
using Nagi.Core.Model;

namespace Nagi.Core.Playback;

public partial class MusicPlaybackService
{
    private void CommitQueueChanges()
    {
        ReconcileSuccessor();
        _transientTracks.RetainOnly(_queue);
        _queueId = Guid.NewGuid();
        ScheduleSave();
        QueueChanged?.Invoke();
        UpdateMediaControlsNavigation();
    }

    public Task PlayTransientFileAsync(string filePath) => RunPlaybackRequest(async request =>
    {
        _logger.LogDebug("Playing file: {FilePath}", filePath);
        var ids = await ResolveFilesAsync([filePath], request);
        if (ids is not null)
            await PlayInternalAsync(ids, 0, null,
                new PlaybackContext(PlaybackContextType.Transient, null), request);
    });

    public Task AddTransientFilesToQueueAsync(IEnumerable<string> paths)
    {
        if (_isDisposed) return Task.CompletedTask;
        var task = AddTransientFilesInternalAsync(paths);
        TrackPendingOperation(task);
        return task;
    }

    private List<string> ExpandToAudioFiles(IEnumerable<string> paths) => paths
        .SelectMany(path => _fileSystem.DirectoryExists(path)
            ? _fileSystem.ListFolder(path).Files.Select(file => file.Path).Order(StringComparer.OrdinalIgnoreCase)
            : (IEnumerable<string>)[path])
        .Where(FileExtensions.IsMusicFile)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private async Task AddTransientFilesInternalAsync(IEnumerable<string> inputPaths)
    {
        var queueEdit = _queueCts.Token;
        var request = _requestCts.Token;
        var requested = inputPaths.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        var paths = requested.Any(_fileSystem.DirectoryExists)
            ? await Task.Run(() => ExpandToAudioFiles(requested))
            : ExpandToAudioFiles(requested);
        if (paths.Count == 0) return;

        var ids = await ResolveFilesAsync(paths, queueEdit);
        if (ids is null) return;
        if (_queue.Add(ids)) CommitQueueChanges();

        if (CurrentTrack == null && !request.IsCancellationRequested)
            await RunPlaybackRequest(newRequest => PlayQueueItemInternalAsync(ids[0], newRequest,
                context: new PlaybackContext(PlaybackContextType.Transient, null)));
    }

    private async Task<Guid[]?> ResolveFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return null;
        if (paths.Count == 1 && _transientTracks.TryGetByPath(paths[0], out var cached)) return [cached.Id];

        IReadOnlyList<Guid?> libraryIds;
        try
        {
            libraryIds = await _libraryReader.GetSongIdsByFilePathsAsync(paths, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var ids = new Guid[paths.Count];
        var transient = new List<(int Index, Song Song)>();
        for (var i = 0; i < paths.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested) return null;
            if (!_transientTracks.TryGetByPath(paths[i], out var song))
            {
                if (libraryIds[i] is { } id)
                {
                    ids[i] = id;
                    continue;
                }
                song = await CreateTransientSongAsync(paths[i]);
            }
            transient.Add((i, song));
        }

        if (cancellationToken.IsCancellationRequested) return null;
        foreach (var (index, song) in transient)
            ids[index] = _transientTracks.GetOrAdd(song).Id;
        return ids;
    }

    private async Task<Song> CreateTransientSongAsync(string filePath)
    {
        var metadata = await _metadataService.ExtractMetadataAsync(filePath);
        var artists = metadata.Artists;
        var albumArtists = metadata.AlbumArtists;

        return new Song
        {
            FilePath = filePath,
            Title = metadata.Title,
            ArtistName = Artist.GetDisplayName(artists),
            PrimaryArtistName = artists[0],
            SongArtists = artists.Select((name, i) => new SongArtist { Artist = new Artist { Name = name }, Order = i }).ToList(),
            Album = new Album
            {
                Title = metadata.Album!,
                ArtistName = Artist.GetDisplayName(albumArtists),
                PrimaryArtistName = albumArtists[0],
                AlbumArtists = albumArtists.Select((name, i) => new AlbumArtist { Artist = new Artist { Name = name }, Order = i }).ToList()
            },
            Duration = metadata.Duration,
            ReplayGainTrackGain = metadata.ReplayGainTrackGain,
            ReplayGainTrackPeak = metadata.ReplayGainTrackPeak,
            Year = metadata.Year,
            TrackNumber = metadata.TrackNumber,
            DiscNumber = metadata.DiscNumber,
            Genres = metadata.Genres.Select(g => new Genre { Name = g }).ToList(),
            AlbumArtUriFromTrack = metadata.CoverArtUri,
            EmbeddedLyrics = metadata.Lyrics is { } lyrics ? new EmbeddedLyrics { Text = lyrics } : null,
            LrcFilePath = metadata.LrcFilePath
        };
    }

    public async Task<IReadOnlyDictionary<Guid, Song>> GetQueueSongsAsync(IEnumerable<Guid> songIds,
        CancellationToken cancellationToken = default)
    {
        if (_transientTracks.IsEmpty)
        {
            var snapshot = songIds.ToArray();
            return await Task.Run(() => _libraryReader.GetQueueSongsAsync(snapshot, cancellationToken), cancellationToken);
        }
        var ids = songIds.Distinct().ToArray();
        var transient = ids.Where(_transientTracks.ContainsKey).ToDictionary(id => id, id => _transientTracks[id]);
        var songs = await Task.Run(() => _libraryReader.GetQueueSongsAsync(
            ids.Where(id => !transient.ContainsKey(id)), cancellationToken), cancellationToken);
        foreach (var pair in songs) transient[pair.Key] = pair.Value;
        return transient;
    }

    public async Task<TimeSpan> GetQueueDurationAsync(IEnumerable<Guid> songIds,
        CancellationToken cancellationToken = default)
    {
        if (_transientTracks.IsEmpty)
        {
            var snapshot = songIds is ArraySegment<Guid> ? songIds : songIds.ToArray();
            return await Task.Run(() => _libraryReader.GetSongsDurationAsync(snapshot, cancellationToken), cancellationToken);
        }
        var libraryIds = new List<Guid>();
        long transientTicks = 0;
        foreach (var id in songIds.Distinct())
        {
            if (_transientTracks.TryGetValue(id, out var song)) transientTicks += song.DurationTicks;
            else libraryIds.Add(id);
        }
        var duration = await Task.Run(() => _libraryReader.GetSongsDurationAsync(libraryIds, cancellationToken),
            cancellationToken);
        return duration + TimeSpan.FromTicks(transientTicks);
    }

    public bool MoveQueueItem(Guid songId, Guid? beforeSongId)
    {
        var current = _queue.CurrentId;
        if (songId == current || (beforeSongId is { } before && before == current)) return false;
        if (beforeSongId is null && Wraps && _queue.CurrentPosition > 0) beforeSongId = current;
        if (!_queue.Move(songId, beforeSongId)) return false;
        CommitQueueChanges();
        return true;
    }

    public Task AddRangeToQueueAsync(IEnumerable<Guid> songIds)
    {
        if (_queue.Add(songIds)) CommitQueueChanges();
        return Task.CompletedTask;
    }

    public Task PlayNextAsync(IEnumerable<Guid> songIds)
    {
        if (_queue.MoveAfterCurrent(songIds)) CommitQueueChanges();
        return Task.CompletedTask;
    }

    public Task RemoveFromQueueAsync(Guid songId)
    {
        var removingCurrent = CurrentTrack?.Id == songId;
        var nextSongId = removingCurrent ? _queue.FindFromCurrent(id => id != songId, Wraps) : null;
        if (!_queue.Remove(songId)) return Task.CompletedTask;
        CommitQueueChanges();

        if (!removingCurrent) return Task.CompletedTask;
        if (nextSongId is { } next) return RunPlaybackRequest(request => PlayQueueItemInternalAsync(next, request));

        _ = EndListenSession(PlaybackEndReason.Skipped);
        return RunPlaybackRequest(StopInternalAsync);
    }

    public Task ClearQueueAsync() =>
        RunPlaybackRequest(ClearQueueInternalAsync);

    private async Task ClearQueueInternalAsync(CancellationToken request)
    {
        CancelQueueEdits();
        _logger.LogDebug("Clearing playback queue.");
        var ending = EndListenSession(PlaybackEndReason.PausedAndAbandoned);
        await StopInternalAsync(request);
        await ending;
        if (request.IsCancellationRequested) return;

        ClearQueuesInternal();
        CommitQueueChanges();
        await SaveInBackground();
    }

    private void ClearQueuesInternal()
    {
        CancelQueueEdits();
        _queue.Clear();
        _transientTracks.Clear();
        CurrentTrack = null;
        SetShuffleMode(ShuffleMode.Random, IsShuffleEnabled);
    }
}
