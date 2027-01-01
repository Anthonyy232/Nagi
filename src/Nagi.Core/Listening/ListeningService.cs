using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using System.Text.Json;

namespace Nagi.Core.Listening;

public sealed class ListeningService : IListeningService
{
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly LibraryNotifier _notifier;
    private readonly ILogger<ListeningService> _logger;
    private readonly TimeProvider _timeProvider;

    public ListeningService(IDbContextFactory<MusicDbContext> contextFactory, LibraryNotifier notifier,
        ILogger<ListeningService> logger, TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory;
        _notifier = notifier;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task<bool> SetSongsLovedAsync(IEnumerable<Guid> songIds, bool loved)
    {
        var ids = songIds.ToArray();
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var updated = await context.Songs.Where(s => ids.Contains(s.Id) && s.IsLoved != loved)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(s => s.IsLoved, loved)
                .SetProperty(s => s.IsLovedSyncPending, s => s.RemoteId != null)
                .SetProperty(s => s.RemoteHash, (string?)null))
            .ConfigureAwait(false);
        if (updated > 0) _notifier.Raise(LibraryChangeKind.FavoritesChanged);
        return updated > 0;
    }

    public async Task<long?> StartListenSessionAsync(Guid songId, PlaybackContext context)
    {
        await using var dbContext = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var ids = await dbContext.Database.SqlQuery<long>($"""
            INSERT INTO ListenHistory (SongId, ListenTimestampUtc, ContextType, ContextId, EndReason, ListenDurationTicks,
                                       IsEligibleForScrobbling, IsSubmittedToListenBrainz, IsSubmittedToServer)
            SELECT Id, {UtcNow}, {context.Type.ToString()}, {context.ContextId}, {ListenRules.UnfinishedEndReason.ToString()}, 0, 0, 0, 0
            FROM Songs WHERE Id = {songId}
            RETURNING Id
            """).ToListAsync().ConfigureAwait(false);
        return ids.Count == 0 ? null : ids[0];
    }

    public async Task FinalizeListenSessionAsync(long listenHistoryId, TimeSpan finalDuration, PlaybackEndReason endReason)
    {
        await using var dbContext = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync().ConfigureAwait(false);
        var historyEntry = await dbContext.ListenHistory.AsNoTracking()
            .FirstOrDefaultAsync(lh => lh.Id == listenHistoryId)
            .ConfigureAwait(false);

        if (historyEntry is null || (historyEntry.ListenDurationTicks == finalDuration.Ticks && historyEntry.EndReason == endReason))
            return;

        var wasSkip = ListenRules.CountsAsSkip(historyEntry);
        var durationChange = finalDuration.Ticks - historyEntry.ListenDurationTicks;
        historyEntry.EndReason = endReason;
        var skipChange = SkipCountChange(wasSkip, historyEntry);
        await dbContext.Database.ExecuteSqlAsync($"""
            UPDATE Songs SET TotalListenTimeTicks = TotalListenTimeTicks + {durationChange}, SkipCount = SkipCount + {skipChange}
            WHERE Id = {historyEntry.SongId};
            UPDATE ListenHistory SET ListenDurationTicks = {finalDuration.Ticks}, EndReason = {endReason.ToString()}
            WHERE Id = {listenHistoryId};
            """).ConfigureAwait(false);
        await transaction.CommitAsync().ConfigureAwait(false);
    }

    public async Task<bool> MarkListenAsEligibleForScrobblingAsync(long listenHistoryId)
    {
        await using var dbContext = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync().ConfigureAwait(false);
        var historyEntry = await dbContext.ListenHistory.AsNoTracking()
            .FirstOrDefaultAsync(lh => lh.Id == listenHistoryId)
            .ConfigureAwait(false);

        if (historyEntry is null) return false;

        if (!historyEntry.IsEligibleForScrobbling)
        {
            var wasSkip = ListenRules.CountsAsSkip(historyEntry);
            historyEntry.IsEligibleForScrobbling = true;
            var skipChange = SkipCountChange(wasSkip, historyEntry);
            await dbContext.Database.ExecuteSqlAsync($"""
                UPDATE Songs SET PlayCount = PlayCount + 1, LastPlayedDate = {UtcNow}, SkipCount = SkipCount + {skipChange}
                WHERE Id = {historyEntry.SongId};
                UPDATE ListenHistory SET IsEligibleForScrobbling = 1 WHERE Id = {listenHistoryId};
                """).ConfigureAwait(false);
        }

        await transaction.CommitAsync().ConfigureAwait(false);
        return true;
    }

    private static int SkipCountChange(bool wasSkip, ListenHistory listen) =>
        (ListenRules.CountsAsSkip(listen) ? 1 : 0) - (wasSkip ? 1 : 0);

    public async Task ClearListenHistoryAsync()
    {
        _logger.LogInformation("Clearing all listen history.");
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        await context.ListenHistory.ExecuteDeleteAsync().ConfigureAwait(false);
        _logger.LogInformation("Listen history cleared.");
        _notifier.Raise(LibraryChangeKind.ListenHistoryCleared);
    }

    public async Task<IReadOnlyList<RecentListen>> GetRecentListensAsync(string searchTerm, int skip, int take, CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var query = context.ListenHistory.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var songs = SongQuery.Matching(context, context.Songs, searchTerm).Select(s => s.Id);
            query = query.Where(h => songs.Contains(h.SongId));
        }
        return await query.OrderByDescending(h => h.ListenTimestampUtc).ThenByDescending(h => h.Id)
            .Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, RecentListen.MaxPageSize))
            .Select(h => new RecentListen(h.Id, h.SongId, h.Song.Title, h.Song.ArtistName, h.ListenTimestampUtc))
            .ToListAsync(token).ConfigureAwait(false);
    }

    public async Task<RediscoverySuggestion?> GetRediscoverySuggestionAsync(CancellationToken token = default)
    {
        var cutoff = UtcNow.AddDays(-90);
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await context.Songs.AsNoTracking().Where(s => s.PlayCount >= 3 && s.LastPlayedDate < cutoff)
            .OrderByDescending(s => s.IsLoved).ThenByDescending(s => s.PlayCount).ThenBy(s => s.LastPlayedDate).ThenBy(s => s.Id)
            .Select(s => new RediscoverySuggestion(s.Id, s.Title, s.ArtistName, s.LastPlayedDate!.Value))
            .FirstOrDefaultAsync(token).ConfigureAwait(false);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    public async Task<IReadOnlyList<MixCandidate>> GetMixCandidatesAsync(IEnumerable<Guid> songIds, ShuffleMode mode = ShuffleMode.Random,
        int avoidRecentDays = PlaybackLimits.DefaultAvoidRecentDays, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ids = songIds as HashSet<Guid> ?? songIds.ToHashSet();
        if (ids.Count == 0) return [];
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var scan = await SongQuery.PreferScanAsync(context, ids.Count, token).ConfigureAwait(false);
        var songs = context.Songs.AsNoTracking();
        if (mode == ShuffleMode.Unheard)
            songs = songs.Where(s => s.PlayCount == 0);
        else if (mode == ShuffleMode.Rediscover)
        {
            var cutoff = UtcNow.AddDays(-Math.Max(30, avoidRecentDays));
            songs = songs.Where(s => s.LastPlayedDate != null && s.LastPlayedDate < cutoff && s.PlayCount > 0);
        }
        else if (mode == ShuffleMode.MoreVariety)
        {
            var cutoff = UtcNow.AddDays(-avoidRecentDays);
            var recent = songs.Where(s => s.LastPlayedDate >= cutoff).Select(s => s.Id);
            songs = scan
                ? songs.Where(s => !recent.Contains(s.Id))
                : songs.Where(s => s.LastPlayedDate == null || s.LastPlayedDate < cutoff);
        }

        if (!scan)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(ids, CoreJsonContext.Default.HashSetGuid);
            var selected = context.Database.SqlQuery<Guid>($"SELECT upper(value) AS Value FROM json_each(CAST({json} AS TEXT))");
            songs = from id in selected join song in songs on id equals song.Id select song;
        }

        await context.Database.OpenConnectionAsync(token).ConfigureAwait(false);
        await using var command = songs.Select(s => new { s.Id, s.PrimaryArtistName, s.DurationTicks }).CreateDbCommand();
        await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var candidates = new List<MixCandidate>(mode is ShuffleMode.Random or ShuffleMode.MoreVariety ? ids.Count : 0);
        var buffer = new char[256];
        string? artist = null;
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var id = reader.ReadGuid(0);
            if (scan && !ids.Contains(id)) continue;
            var name = reader.ReadText(1, buffer);
            if (artist is null || !name.SequenceEqual(artist)) artist = name.ToString();
            candidates.Add(new MixCandidate(id, artist, reader.GetInt64(2)));
        }
        return candidates;
    }
}
