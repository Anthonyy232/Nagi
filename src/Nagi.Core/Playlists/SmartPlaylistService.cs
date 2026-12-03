using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Settings;

namespace Nagi.Core.Playlists;

public class SmartPlaylistService : ISmartPlaylistService
{
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly PlaylistRules _rules;
    private readonly SettingsService _settingsService;
    private readonly ILogger<SmartPlaylistService> _logger;
    private readonly TimeProvider _timeProvider;

    public event EventHandler<PlaylistUpdatedEventArgs>? PlaylistUpdated;

    public event EventHandler? PlaylistsChanged;

    public SmartPlaylistService(
        IDbContextFactory<MusicDbContext> contextFactory,
        IFileSystemService fileSystem,
        IPathConfiguration pathConfig,
        IImageProcessor imageProcessor,
        SettingsService settingsService,
        ILogger<SmartPlaylistService> logger,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory;
        _rules = new PlaylistRules(fileSystem, imageProcessor, pathConfig, logger);
        _settingsService = settingsService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private bool IgnoreArticles => _settingsService.Get(LibrarySettings.IgnoreLeadingArticlesOnSort);

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task<SmartPlaylist> CreateSmartPlaylistAsync(SmartPlaylist playlist) =>
        (await SaveSmartPlaylistAsync(playlist, isNew: true).ConfigureAwait(false))!;

    public Task<SmartPlaylist?> UpdateSmartPlaylistAsync(SmartPlaylist playlist) =>
        SaveSmartPlaylistAsync(playlist, isNew: false);

    private async Task<SmartPlaylist?> SaveSmartPlaylistAsync(SmartPlaylist draft, bool isNew)
    {
        var name = PlaylistRules.NormalizeName(draft.Name);
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var playlist = isNew ? new SmartPlaylist() : await context.SmartPlaylists
            .Include(sp => sp.Rules).FirstOrDefaultAsync(sp => sp.Id == draft.Id).ConfigureAwait(false);
        if (playlist is null) return null;

        await PlaylistRules.ThrowIfNameTakenAsync(OtherNames(context, playlist.Id), name).ConfigureAwait(false);
        playlist.Name = name;
        playlist.Description = draft.Description;
        playlist.MatchAllRules = draft.MatchAllRules;
        playlist.SortOrder = draft.SortOrder;
        playlist.SortTag = SongTags.NormalizeName(draft.SortTag);
        playlist.IsPinned = draft.IsPinned;
        if (!string.Equals(playlist.CoverImageUri, draft.CoverImageUri, StringComparison.Ordinal))
            await SetCoverAsync(playlist, draft.CoverImageUri).ConfigureAwait(false);

        context.SmartPlaylistRules.RemoveRange(playlist.Rules);
        playlist.Rules = ToStoredRules(draft.Rules, playlist.Id);
        if (isNew)
        {
            playlist.DateCreated = playlist.DateModified = UtcNow;
            context.SmartPlaylists.Add(playlist);
            await context.SaveChangesAsync().ConfigureAwait(false);
            PlaylistsChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            context.SmartPlaylistRules.AddRange(playlist.Rules);
            await SaveChangesAsync(context, playlist).ConfigureAwait(false);
        }
        return playlist;
    }

    public async Task<bool> DeleteSmartPlaylistAsync(Guid smartPlaylistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var rowsAffected = await context.SmartPlaylists
            .Where(sp => sp.Id == smartPlaylistId)
            .ExecuteDeleteAsync().ConfigureAwait(false);

        if (rowsAffected == 0) return false;

        _logger.LogInformation("Deleted smart playlist with ID {Id}", smartPlaylistId);
        _rules.DeleteCoverOfRemovedPlaylist(smartPlaylistId);
        PlaylistsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public async Task<SmartPlaylist?> GetSmartPlaylistByIdAsync(Guid smartPlaylistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.SmartPlaylists.AsNoTracking()
            .Include(sp => sp.Rules.OrderBy(r => r.Order))
            .FirstOrDefaultAsync(sp => sp.Id == smartPlaylistId).ConfigureAwait(false);
    }

    public async Task<IEnumerable<SmartPlaylist>> GetAllSmartPlaylistsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.SmartPlaylists.AsNoTracking()
            .Include(sp => sp.Rules.OrderBy(r => r.Order))
            .OrderBy(sp => sp.Name)
            .ThenBy(sp => sp.Id)
            .ToListAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SmartPlaylist>> GetPinnedSmartPlaylistsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.SmartPlaylists.AsNoTracking()
            .Where(sp => sp.IsPinned)
            .OrderBy(sp => sp.Name)
            .ThenBy(sp => sp.Id)
            .ToListAsync().ConfigureAwait(false);
    }

    public async Task<bool> RenameSmartPlaylistAsync(Guid smartPlaylistId, string newName)
    {
        var normalizedName = PlaylistRules.NormalizeName(newName);
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var smartPlaylist = await context.SmartPlaylists.FindAsync(smartPlaylistId).ConfigureAwait(false);
        if (smartPlaylist is null) return false;

        await PlaylistRules.ThrowIfNameTakenAsync(OtherNames(context, smartPlaylistId), normalizedName).ConfigureAwait(false);
        smartPlaylist.Name = normalizedName;
        await SaveChangesAsync(context, smartPlaylist).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> UpdateSmartPlaylistCoverAsync(Guid smartPlaylistId, string? newCoverImageUri)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var smartPlaylist = await context.SmartPlaylists.FindAsync(smartPlaylistId).ConfigureAwait(false);
        if (smartPlaylist is null) return false;

        if (!await SetCoverAsync(smartPlaylist, newCoverImageUri).ConfigureAwait(false)) return false;

        await SaveChangesAsync(context, smartPlaylist).ConfigureAwait(false);
        return true;
    }

    public async Task<Guid?> GetRandomSmartPlaylistIdAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.SmartPlaylists.OrderBy(_ => EF.Functions.Random())
            .Select(playlist => (Guid?)playlist.Id).FirstOrDefaultAsync().ConfigureAwait(false);
    }

    public async Task<int> GetSmartPlaylistCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.SmartPlaylists.CountAsync().ConfigureAwait(false);
    }

    public async Task<bool> SetSortOrderAsync(Guid smartPlaylistId, SongSortOrder sortOrder)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var smartPlaylist = await context.SmartPlaylists.FindAsync(smartPlaylistId).ConfigureAwait(false);
        if (smartPlaylist is null) return false;

        smartPlaylist.SortOrder = sortOrder;
        await SaveChangesAsync(context, smartPlaylist).ConfigureAwait(false);
        return true;
    }

    public async Task<PagedResult<Song>> GetMatchingSongsPagedAsync(Guid smartPlaylistId, int pageNumber, int pageSize, string? searchTerm = null, SongSortOrder? sortOrder = null, int? shuffleSeed = null, CancellationToken token = default)
    {
        Paging.Sanitize(ref pageNumber, ref pageSize);

        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var smartPlaylist = await context.SmartPlaylists.AsNoTracking()
            .Include(sp => sp.Rules)
            .FirstOrDefaultAsync(sp => sp.Id == smartPlaylistId, token).ConfigureAwait(false);

        if (smartPlaylist is null)
        {
            return new PagedResult<Song>
            {
                Items = new List<Song>(),
                TotalCount = 0,
                PageNumber = pageNumber,
                PageSize = pageSize
            };
        }

        if ((sortOrder ?? smartPlaylist.SortOrder) == SongSortOrder.Random)
        {
            var shuffledIds = await GetShuffledIdsAsync(context, smartPlaylist, searchTerm, shuffleSeed, token).ConfigureAwait(false);
            var pageIds = shuffledIds.Skip((pageNumber - 1) * pageSize).Take(pageSize).ToList();
            var songsById = await SongQuery.ExcludeHeavyFields(context, context.Songs.AsNoTracking().Where(s => EF.Parameter(pageIds).Contains(s.Id)))
                .ToDictionaryAsync(s => s.Id, token).ConfigureAwait(false);

            return new PagedResult<Song>
            {
                Items = pageIds.Where(songsById.ContainsKey).Select(id => songsById[id]).ToList(),
                TotalCount = shuffledIds.Count,
                PageNumber = pageNumber,
                PageSize = pageSize
            };
        }

        var utcNow = UtcNow;
        var query = SongQuery.ExcludeHeavyFields(context, SmartPlaylistQueryBuilder.BuildQuery(context, smartPlaylist, utcNow, IgnoreArticles, searchTerm, sortOrder));
        var totalCount = await SmartPlaylistQueryBuilder.BuildCountQuery(context, smartPlaylist, utcNow, searchTerm).CountAsync(token).ConfigureAwait(false);

        var pagedData = await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(token).ConfigureAwait(false);

        return new PagedResult<Song>
        {
            Items = pagedData,
            TotalCount = totalCount,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }

    // SQLite's random() can't be seeded, so the matching ids are put in a fixed order and shuffled here.
    private async Task<List<Guid>> GetShuffledIdsAsync(MusicDbContext context, SmartPlaylist smartPlaylist,
        string? searchTerm, int? shuffleSeed, CancellationToken token)
    {
        var ids = await SmartPlaylistQueryBuilder.BuildCountQuery(context, smartPlaylist, UtcNow, searchTerm)
            .Select(s => s.Id)
            .ToListAsync(token).ConfigureAwait(false);
        ids.Sort();
        var shuffled = ids.ToArray();
        (shuffleSeed is { } seed ? new Random(seed) : Random.Shared).Shuffle(shuffled);
        return shuffled.ToList();
    }

    public async Task<int> GetMatchingSongCountAsync(SmartPlaylist smartPlaylist, CancellationToken token = default)
    {
        var stored = new SmartPlaylist
        {
            MatchAllRules = smartPlaylist.MatchAllRules,
            Rules = ToStoredRules(smartPlaylist.Rules, smartPlaylist.Id)
        };
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await SmartPlaylistQueryBuilder.BuildCountQuery(context, stored, UtcNow).CountAsync(token).ConfigureAwait(false);
    }

    public async Task<List<Guid>> GetMatchingSongIdsAsync(Guid smartPlaylistId, string? searchTerm = null, SongSortOrder? sortOrder = null, int? shuffleSeed = null, CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var smartPlaylist = await context.SmartPlaylists.AsNoTracking()
            .Include(sp => sp.Rules)
            .FirstOrDefaultAsync(sp => sp.Id == smartPlaylistId, token).ConfigureAwait(false);

        if (smartPlaylist is null)
            return new List<Guid>();

        if ((sortOrder ?? smartPlaylist.SortOrder) == SongSortOrder.Random)
            return await GetShuffledIdsAsync(context, smartPlaylist, searchTerm, shuffleSeed, token).ConfigureAwait(false);

        return await SmartPlaylistQueryBuilder.BuildQuery(context, smartPlaylist, UtcNow, IgnoreArticles, searchTerm, sortOrder)
            .Select(s => s.Id)
            .ToListAsync(token).ConfigureAwait(false);
    }

    public async Task<Dictionary<Guid, int>> GetAllMatchingSongCountsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var smartPlaylists = await context.SmartPlaylists.AsNoTracking()
            .Include(sp => sp.Rules)
            .ToListAsync().ConfigureAwait(false);

        var counts = new Dictionary<Guid, int>(smartPlaylists.Count);
        var utcNow = UtcNow;
        foreach (var smartPlaylist in smartPlaylists)
        {
            counts[smartPlaylist.Id] = await SmartPlaylistQueryBuilder.BuildCountQuery(context, smartPlaylist, utcNow)
                .CountAsync().ConfigureAwait(false);
        }
        return counts;
    }

    private static List<SmartPlaylistRule> ToStoredRules(IEnumerable<SmartPlaylistRule> rules, Guid smartPlaylistId) =>
        rules.Select((rule, order) => new SmartPlaylistRule
        {
            SmartPlaylistId = smartPlaylistId,
            Field = rule.Field,
            Operator = rule.Operator,
            TagName = rule.Field == SmartPlaylistField.Tag ? SongTags.NormalizeName(rule.TagName) : null,
            Value = SmartPlaylistRuleValue.ToStoredValue(rule.Field, rule.Operator, rule.Value),
            SecondValue = SmartPlaylistRuleValue.ToStoredValue(rule.Field, rule.Operator, rule.SecondValue),
            Order = order
        }).ToList();

    /// <summary>
    ///     Saves a change to the playlist, stamping it as modified, and tells listeners.
    /// </summary>
    private async Task SaveChangesAsync(MusicDbContext context, SmartPlaylist playlist)
    {
        playlist.DateModified = UtcNow;
        await context.SaveChangesAsync().ConfigureAwait(false);
        PlaylistUpdated?.Invoke(this, new PlaylistUpdatedEventArgs(playlist.Id, playlist.CoverImageUri, playlist.DateModified));
        PlaylistsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static IQueryable<string> OtherNames(MusicDbContext context, Guid smartPlaylistId) =>
        context.SmartPlaylists.Where(sp => sp.Id != smartPlaylistId).Select(sp => sp.Name);

    /// <returns>False when the cover couldn't be replaced and the current one stays.</returns>
    private async Task<bool> SetCoverAsync(SmartPlaylist playlist, string? path)
    {
        var (replaced, cover) = await _rules.ReplaceCoverAsync(playlist.Id, path).ConfigureAwait(false);
        if (replaced) playlist.CoverImageUri = cover;
        return replaced;
    }
}
