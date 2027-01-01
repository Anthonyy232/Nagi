using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Core.Tests.Utils;
using Xunit;

namespace Nagi.Core.Tests.Listening;

public class ListeningServiceTests : LibraryTestBase
{
    [Theory]
    [InlineData(1)]
    [InlineData(5_000)]
    public async Task GetMixCandidatesAsync_FiltersRequestedSongsAtTheHistoryBoundary(int missing)
    {
        var (_, songs) = await _dbHelper.SeedPlaylistAsync(1, 2, 3, 4, 5, 6, 7);
        var now = _time.GetUtcNow().UtcDateTime;
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var tracks = await context.Songs.OrderBy(song => song.Title).ToListAsync();
            foreach (var song in tracks.Skip(1)) song.PlayCount = 5;
            tracks[0].Duration = TimeSpan.FromMinutes(3);
            tracks[1].LastPlayedDate = now.AddDays(-30).AddTicks(-1);
            tracks[2].LastPlayedDate = now.AddDays(-30);
            tracks[3].LastPlayedDate = now.AddDays(-1);
            tracks[4].LastPlayedDate = now.AddDays(-1).AddTicks(-1);
            tracks[6].LastPlayedDate = now.AddDays(-90);
            await context.SaveChangesAsync();
        }

        Guid[] ids = [.. songs.Take(6).Select(s => s.Id), .. Enumerable.Range(0, missing).Select(_ => Guid.NewGuid()), songs[0].Id];
        var listening = _library.Listening;
        var candidates = await listening.GetMixCandidatesAsync(ids);
        candidates.Select(s => s.Id).Should().BeEquivalentTo(songs.Take(6).Select(s => s.Id));
        (await listening.GetMixCandidatesAsync(ids, ShuffleMode.Unheard)).Should().Equal(
            new MixCandidate(songs[0].Id, songs[0].PrimaryArtistName, TimeSpan.FromMinutes(3).Ticks));
        (await listening.GetMixCandidatesAsync(ids, ShuffleMode.Rediscover)).Should().Equal(
            new MixCandidate(songs[1].Id, songs[1].PrimaryArtistName, 0));
        (await listening.GetMixCandidatesAsync(ids, ShuffleMode.Rediscover, 60)).Should().BeEmpty();
        (await listening.GetMixCandidatesAsync(ids, ShuffleMode.MoreVariety)).Select(s => s.Id)
            .Should().BeEquivalentTo(new[] { songs[0].Id, songs[1].Id, songs[2].Id, songs[4].Id, songs[5].Id });
        (await listening.GetMixCandidatesAsync(ids, ShuffleMode.MoreVariety, 30)).Select(s => s.Id)
            .Should().BeEquivalentTo(new[] { songs[0].Id, songs[1].Id, songs[5].Id });
    }

    [Fact]
    public async Task StartListenSessionAsync_CreatesHistoryEntry_WithCorrectContext()
    {
        var folder = new Folder { Name = "Test Folder", Path = "C:\\Test" };
        var song = new Song { Title = "Test Song", Folder = folder, FilePath = "C:\\Test\\song.mp3" };

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var playbackContext = new PlaybackContext(PlaybackContextType.Album, Guid.NewGuid());

        var sessionId = await _library.Listening.StartListenSessionAsync(song.Id, playbackContext);

        sessionId.Should().NotBeNull();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var historyEntry = await assertContext.ListenHistory.FindAsync(sessionId);

        historyEntry.Should().NotBeNull();
        historyEntry!.SongId.Should().Be(song.Id);
        historyEntry.ContextType.Should().Be(PlaybackContextType.Album);
        historyEntry.ContextId.Should().Be(playbackContext.ContextId);
        historyEntry.ListenTimestampUtc.Should().Be(_time.GetUtcNow().UtcDateTime);
        historyEntry.ListenDurationTicks.Should().Be(0);
        historyEntry.EndReason.Should().Be(ListenRules.UnfinishedEndReason);
        historyEntry.IsEligibleForScrobbling.Should().BeFalse();
    }

    [Fact]
    public async Task StartListenSessionAsync_NeverFinalized_ReadsBackAsAbandonedNotSkipped()
    {
        var folder = new Folder { Name = "Test Folder", Path = "C:\\Test" };
        var song = new Song { Title = "Test Song", Folder = folder, FilePath = "C:\\Test\\song.mp3" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var sessionId = await _library.Listening.StartListenSessionAsync(song.Id, new PlaybackContext(PlaybackContextType.Library, null));
        await _library.Listening.MarkListenAsEligibleForScrobblingAsync(sessionId!.Value);

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var listen = await assertContext.ListenHistory.SingleAsync(h => h.Id == sessionId);
        listen.EndReason.Should().Be(PlaybackEndReason.PausedAndAbandoned);
        ListenRules.CountsAsSkip(listen).Should().BeFalse();
        ListenRules.CountsAsPlay.Compile()(listen).Should().BeTrue();
        (await assertContext.Songs.SingleAsync(s => s.Id == song.Id)).SkipCount.Should().Be(0);
    }

    [Fact]
    public async Task StartListenSessionAsync_WithInvalidSongId_ReturnsNull()
    {
        var sessionId = await _library.Listening.StartListenSessionAsync(Guid.NewGuid(), new PlaybackContext(PlaybackContextType.Library, null));

        sessionId.Should().BeNull();
    }

    [Fact]
    public async Task FinalizeListenSessionAsync_WhenCalled_UpdatesDurationAndEndReason()
    {
        var folder = new Folder { Name = "Test Folder", Path = "C:\\Test" };
        var song = new Song { Title = "Test Song", Folder = folder, FilePath = "C:\\Test\\song.mp3", TotalListenTimeTicks = 1000 };
        var listenHistory = new ListenHistory { Song = song, EndReason = PlaybackEndReason.PausedAndAbandoned, ListenDurationTicks = 0, IsEligibleForScrobbling = true };

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            context.ListenHistory.Add(listenHistory);
            await context.SaveChangesAsync();
        }

        var finalDuration = TimeSpan.FromSeconds(150);

        await _library.Listening.FinalizeListenSessionAsync(listenHistory.Id, finalDuration, PlaybackEndReason.Finished);

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var updatedHistory = await assertContext.ListenHistory.FindAsync(listenHistory.Id);
        var updatedSong = await assertContext.Songs.FindAsync(song.Id);

        updatedHistory!.EndReason.Should().Be(PlaybackEndReason.Finished);
        updatedHistory.ListenDurationTicks.Should().Be(finalDuration.Ticks);

        updatedSong!.TotalListenTimeTicks.Should().Be(1000 + finalDuration.Ticks);
    }

    [Fact]
    public async Task FinalizeListenSessionAsync_WhenSkippedAndNotEligible_IncrementsSkipCount()
    {
        var folder = new Folder { Name = "Test Folder", Path = "C:\\Test" };
        var song = new Song { Title = "Test Song", Folder = folder, FilePath = "C:\\Test\\song.mp3", SkipCount = 2, TotalListenTimeTicks = 0 };

        var listenHistory = new ListenHistory { Song = song, EndReason = PlaybackEndReason.PausedAndAbandoned, ListenDurationTicks = 0, IsEligibleForScrobbling = false };

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            context.ListenHistory.Add(listenHistory);
            await context.SaveChangesAsync();
        }

        var finalDuration = TimeSpan.FromSeconds(10);

        await _library.Listening.FinalizeListenSessionAsync(listenHistory.Id, finalDuration, PlaybackEndReason.Skipped);
        await _library.Listening.FinalizeListenSessionAsync(listenHistory.Id, finalDuration, PlaybackEndReason.Skipped);

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var updatedHistory = await assertContext.ListenHistory.FindAsync(listenHistory.Id);
        var updatedSong = await assertContext.Songs.FindAsync(song.Id);

        updatedHistory!.EndReason.Should().Be(PlaybackEndReason.Skipped);
        updatedHistory.ListenDurationTicks.Should().Be(finalDuration.Ticks);

        updatedSong!.SkipCount.Should().Be(3);
        updatedSong.TotalListenTimeTicks.Should().Be(finalDuration.Ticks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ListenCallbacks_PreserveCountsRegardlessOfEligibilityOrder(bool eligibilityFirst)
    {
        var song = new Song
        {
            Folder = new Folder { Path = @"C:\Music", Name = "Music" },
            FilePath = @"C:\Music\song.mp3",
            PlayCount = 5,
            SkipCount = 2
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var id = (await _library.Listening.StartListenSessionAsync(song.Id, new PlaybackContext(PlaybackContextType.Library, null)))!.Value;
        _time.Advance(TimeSpan.FromMinutes(1));
        if (eligibilityFirst)
            await _library.Listening.MarkListenAsEligibleForScrobblingAsync(id);
        await _library.Listening.FinalizeListenSessionAsync(id, TimeSpan.FromMinutes(3), PlaybackEndReason.Skipped);
        (await _library.Listening.MarkListenAsEligibleForScrobblingAsync(id)).Should().BeTrue();
        await _library.Listening.MarkListenAsEligibleForScrobblingAsync(id);
        await _library.Listening.FinalizeListenSessionAsync(id, TimeSpan.FromMinutes(3), PlaybackEndReason.Skipped);

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.ListenHistory.SingleAsync()).IsEligibleForScrobbling.Should().BeTrue();
        var updatedSong = await assertContext.Songs.SingleAsync();
        updatedSong.PlayCount.Should().Be(6);
        updatedSong.SkipCount.Should().Be(2);
        updatedSong.LastPlayedDate.Should().Be(_time.GetUtcNow().UtcDateTime);
        updatedSong.TotalListenTimeTicks.Should().Be(TimeSpan.FromMinutes(3).Ticks);
    }

    [Fact]
    public async Task FinalizeListenSessionAsync_CorrectedListenAppliesOnlyTheDeltaAndKeepsSubmissionState()
    {
        var song = new Song
        {
            Folder = new Folder { Path = @"C:\Music", Name = "Music" },
            FilePath = @"C:\Music\song.mp3",
            TotalListenTimeTicks = 100,
            SkipCount = 3
        };
        var entry = new ListenHistory
        {
            Song = song,
            ListenDurationTicks = 30,
            EndReason = PlaybackEndReason.Skipped,
            IsSubmittedToListenBrainz = true,
            IsSubmittedToServer = true
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.ListenHistory.Add(entry);
            await context.SaveChangesAsync();
        }

        await _library.Listening.FinalizeListenSessionAsync(entry.Id, TimeSpan.FromTicks(20), PlaybackEndReason.Finished);

        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        var corrected = await verify.ListenHistory.Include(lh => lh.Song).SingleAsync();
        corrected.ListenDurationTicks.Should().Be(20);
        corrected.Song.TotalListenTimeTicks.Should().Be(90);
        corrected.Song.SkipCount.Should().Be(2);
        corrected.IsSubmittedToListenBrainz.Should().BeTrue();
        corrected.IsSubmittedToServer.Should().BeTrue();
    }

    [Fact]
    public async Task ListenCallbacks_ConcurrentSessionsPreserveCounters()
    {
        using var database = new DbContextFactoryTestHelper(useFileDatabase: true);
        using var library = CreateLibrary(database);
        var song = new Song { FilePath = @"C:\Music\song.mp3", Folder = new Folder { Path = @"C:\Music", Name = "Music" } };
        await using (var context = database.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }
        var playbackContext = new PlaybackContext(PlaybackContextType.Library, null);
        var first = (await library.Listening.StartListenSessionAsync(song.Id, playbackContext))!.Value;
        var second = (await library.Listening.StartListenSessionAsync(song.Id, playbackContext))!.Value;

        await Task.WhenAll(new[] { first, second }.SelectMany(id => new Func<Task>[]
        {
            () => library.Listening.MarkListenAsEligibleForScrobblingAsync(id),
            () => library.Listening.MarkListenAsEligibleForScrobblingAsync(id),
            () => library.Listening.FinalizeListenSessionAsync(id, TimeSpan.FromSeconds(40), PlaybackEndReason.Skipped),
            () => library.Listening.FinalizeListenSessionAsync(id, TimeSpan.FromSeconds(40), PlaybackEndReason.Skipped)
        }).Select(callback => Task.Run(callback)));

        await using var assertContext = database.ContextFactory.CreateDbContext();
        var updated = await assertContext.Songs.SingleAsync();
        updated.PlayCount.Should().Be(2);
        updated.SkipCount.Should().Be(0);
        updated.TotalListenTimeTicks.Should().Be(TimeSpan.FromSeconds(80).Ticks);
        (await assertContext.ListenHistory.CountAsync(history => history.IsEligibleForScrobbling)).Should().Be(2);
    }

    [Fact]
    public async Task ListenCallbacks_ForMissingHistory_DoNotRecreateEntries()
    {
        await _library.Listening.FinalizeListenSessionAsync(99999L, TimeSpan.FromSeconds(10), PlaybackEndReason.Finished);
        (await _library.Listening.MarkListenAsEligibleForScrobblingAsync(99999L)).Should().BeFalse();
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.ListenHistory.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ClearListenHistoryAsync_DeletesHistoryWithoutRemovingSongs()
    {
        var folder = new Folder { Name = "F", Path = "C:\\Music" };
        var song = new Song { Title = "S", Folder = folder, FilePath = "C:\\Music\\s.mp3" };
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Folders.Add(folder);
            ctx.Songs.Add(song);
            ctx.ListenHistory.AddRange(
                new ListenHistory { Song = song },
                new ListenHistory { Song = song }
            );
            await ctx.SaveChangesAsync();
        }

        await _library.Listening.ClearListenHistoryAsync();

        await using var assertCtx = _dbHelper.ContextFactory.CreateDbContext();
        (await assertCtx.ListenHistory.CountAsync()).Should().Be(0, "history should be cleared");
        (await assertCtx.Songs.CountAsync()).Should().Be(1, "songs should not be deleted");
    }

    [Fact]
    public async Task Favorites_SearchPagingAndPlaybackIdsUseTheSameFilteredCollection()
    {
        var folder = new Folder { Name = "Music", Path = "C:\\Music" };
        Song[] songs = [
            new() { Folder = folder, Title = "Keep 100%", FilePath = "C:\\Music\\1.mp3" },
            new() { Folder = folder, Title = "Keep 100% again", FilePath = "C:\\Music\\2.mp3" },
            new() { Folder = folder, Title = "Other", FilePath = "C:\\Music\\3.mp3" },
            new() { Folder = folder, Title = "Keep 1000", FilePath = "C:\\Music\\4.mp3" }
        ];
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }
        await _library.Listening.SetSongsLovedAsync(songs.Select(s => s.Id).Append(Guid.NewGuid()), true);
        await _library.Listening.SetSongsLovedAsync([songs[2].Id], false);

        var page = await _libraryReader.GetSongsAsync(SongScope.Favorites, "100%", SongSortOrder.TitleAsc, 2, 1);
        var ids = await _libraryReader.GetSongIdsAsync(SongScope.Favorites, "100%", SongSortOrder.TitleAsc);

        page.TotalCount.Should().Be(2);
        page.Items.Should().ContainSingle().Which.Id.Should().Be(ids[1]);
        ids.Should().Equal(songs.Take(2).Select(s => s.Id));
    }

    [Fact]
    public async Task Rediscovery_UsesEstablishedListeningHistoryAndPrioritizesOldFavorites()
    {
        var folder = new Folder { Name = "Music", Path = "C:\\Music" };
        var now = _time.GetUtcNow().UtcDateTime;
        var old = now.AddDays(-120);
        Song[] songs = [
            new() { Folder = folder, Title = "Favorite", FilePath = "C:\\Music\\1.mp3", PlayCount = 3, LastPlayedDate = old, IsLoved = true },
            new() { Folder = folder, Title = "Popular", FilePath = "C:\\Music\\2.mp3", PlayCount = 20, LastPlayedDate = old },
            new() { Folder = folder, Title = "Recent", FilePath = "C:\\Music\\3.mp3", PlayCount = 100, LastPlayedDate = now, IsLoved = true },
            new() { Folder = folder, Title = "Unheard", FilePath = "C:\\Music\\4.mp3", IsLoved = true }
        ];
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        (await _library.Listening.GetRediscoverySuggestionAsync())!.SongId.Should().Be(songs[0].Id);
        await _library.Listening.SetSongsLovedAsync([songs[0].Id], false);
        (await _library.Listening.GetRediscoverySuggestionAsync())!.SongId.Should().Be(songs[1].Id);
    }

    [Fact]
    public async Task RecentListens_PreservesRepeatedListensAndStablePagingWhenTimestampsMatch()
    {
        var folder = new Folder { Name = "Music", Path = "C:\\Music" };
        var song = new Song { Folder = folder, Title = "Same song", ArtistName = "Artist", FilePath = "C:\\Music\\1.mp3" };
        var time = _time.GetUtcNow().UtcDateTime;
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(song);
            context.ListenHistory.AddRange(Enumerable.Range(0, 3).Select(_ => new ListenHistory { Song = song, ListenTimestampUtc = time }));
            await context.SaveChangesAsync();
        }

        var first = await _library.Listening.GetRecentListensAsync("Same song", 0, 2);
        var second = await _library.Listening.GetRecentListensAsync("Same song", 2, 2);

        first.Should().HaveCount(2);
        second.Should().ContainSingle();
        first.Concat(second).Select(h => h.Id).Should().BeInDescendingOrder().And.OnlyHaveUniqueItems();
        first.Concat(second).Should().OnlyContain(h => h.SongId == song.Id);
    }
}
