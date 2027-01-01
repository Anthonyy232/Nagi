using Nagi.Core.Model;
using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Library;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.MusicServers;

public class ServerLibrarySyncTests : LibraryTestBase
{
    [Fact]
    public async Task SyncServerFolder_AddsTheServersSongsUnderItsRoot()
    {
        var folder = await AddServerAsync();
        var added = new DateTime(2024, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var played = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var client = ServerWith(ServerSong("s1", "Breakwater", isFavorite: true, playCount: 7, lastPlayed: played, added: added));

        await _library.Servers.SyncAsync(folder.Id, client);

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var song = await context.Songs.Include(s => s.Album).Include(s => s.SongArtists).ThenInclude(sa => sa.Artist).SingleAsync();
        song.RemoteId.Should().Be("s1");
        song.FolderId.Should().Be(folder.Id);
        song.DirectoryPath.Should().Be(folder.Path, "folder browsing lists a server's songs at its root");
        song.Album!.Title.Should().Be("Saltwater Hymns");
        song.SongArtists.Single().Artist.Name.Should().Be("Harbor Lights");
        song.IsLoved.Should().BeTrue();
        song.PlayCount.Should().Be(7);
        song.LastPlayedDate.Should().Be(played);
        song.DateAddedToLibrary.Should().Be(added);
        song.FileCreatedDate.Should().Be(added, "date created sorts and smart playlists need a date");
    }

    [Theory]
    [InlineData("s1", "FLAC", "/s1.flac")]
    [InlineData("s1.flac", "mp3", "/s1%2Eflac.mp3")]
    [InlineData("s1.flac", null, "/s1%2Eflac")]
    public async Task SyncServerFolder_EndsASongsKeyInItsFilesExtensionAndNoOther(string id, string? extension, string expected)
    {
        var folder = await AddServerAsync();

        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong(id, "Breakwater", fileExtension: extension)));

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.SingleAsync()).FilePath.Should().Be(folder.Path + expected);
    }

    [Fact]
    public async Task SyncServerFolder_TracksCaseDistinctRemoteIdsIndependently()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("Ab", "First"), ServerSong("ab", "Second")));

        await using var before = _dbHelper.ContextFactory.CreateDbContext();
        var legacy = await before.Songs.SingleAsync(song => song.RemoteId == "ab");
        legacy.FilePath = $@"{folder.Path}\ab";
        await before.SaveChangesAsync();

        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("ab", "Updated"), ServerSong("Ab", "First")));

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var tracks = await context.Songs.ToDictionaryAsync(song => song.RemoteId!, song => song.Title);
        tracks["Ab"].Should().Be("First");
        tracks["ab"].Should().Be("Updated");
        (await context.Songs.SingleAsync(song => song.RemoteId == "ab")).Id.Should().Be(legacy.Id);
    }

    [Fact]
    public async Task SyncServerFolder_UpdatesChangedSongsAndRemovesTheOnesNoLongerListed()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Old title"), ServerSong("s2", "Gone")));

        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "New title")));

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var song = await context.Songs.SingleAsync();
        song.RemoteId.Should().Be("s1");
        song.Title.Should().Be("New title");
    }

    [Fact]
    public async Task SyncServerFolder_SharedAlbumPreservesDistinctGuestsAndGenresOnUpdateAndInsert()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Old title", playCount: 5)));
        Guid originalId;
        await using (var before = _dbHelper.ContextFactory.CreateDbContext())
            originalId = await before.Songs.Select(song => song.Id).SingleAsync();

        await _library.Servers.SyncAsync(folder.Id, UpdatedLibrary());

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var songs = await context.Songs.Include(song => song.SongArtists).ThenInclude(credit => credit.Artist)
            .Include(song => song.Genres).AsSplitQuery().OrderBy(song => song.RemoteId).ToListAsync();
        songs.Should().HaveCount(2);
        songs[0].Id.Should().Be(originalId);
        songs[0].GetCreditedArtists().Select(artist => artist.Name).Should().Equal("Band", "Guest A");
        songs[1].GetCreditedArtists().Select(artist => artist.Name).Should().Equal("Band", "Guest B");
        songs[0].Genres.Select(genre => genre.Name).Order().Should().Equal("Pop", "Rock");
        songs[1].Genres.Select(genre => genre.Name).Order().Should().Equal("Folk", "Rock");
        var album = await context.Albums.SingleAsync();
        songs.Should().OnlyContain(song => song.AlbumId == album.Id);
        album.PrimaryArtistName.Should().Be("Band");
        (await SyncChangesLibraryAsync(folder.Id, UpdatedLibrary())).Should().BeFalse();

        static IMusicServerClient UpdatedLibrary()
        {
            var first = ServerSong("s1", "First", "New album");
            var next = ServerSong("s2", "Second", "New album");
            first.Artists = ["Band", "Guest A"];
            next.Artists = ["Band", "Guest B"];
            first.AlbumArtists = next.AlbumArtists = ["Band"];
            first.Genres = ["Rock", "Pop"];
            next.Genres = ["Rock", "Folk"];
            return ServerWith(first, next);
        }
    }

    [Fact]
    public async Task SyncServerFolder_SongsTheServerDescribesTheSameWay_ChangeNothing()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Breakwater")));
        var events = 0;
        _library.Notifier.Changed += (_, _) => events++;
        _library.Playlists.PlaylistsChanged += (_, _) => events++;

        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Breakwater")));

        events.Should().Be(0);
    }

    [Fact]
    public async Task SyncServerFolder_SongWithoutATitleAlbumOrArtist_GetsTheDefaultsTagsGet()
    {
        var folder = await AddServerAsync();
        _settingsService.Set(LibrarySettings.ArtistSplitCharacters, " ");
        var song = ServerSong("s1", " ");
        song.Album = null;
        song.Artists = [];

        await _library.Servers.SyncAsync(folder.Id, ServerWith(song));

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var stored = await context.Songs.Include(s => s.Album).Include(s => s.SongArtists).ThenInclude(sa => sa.Artist)
            .SingleAsync();
        stored.Title.Should().Be(Song.UnknownTitle);
        stored.Album!.Title.Should().Be(Album.UnknownAlbumName);
        stored.SongArtists.Single().Artist.Name.Should().Be(Artist.UnknownArtistName, "the song belongs on that artist's page");
    }

    [Fact]
    public async Task SyncServerFolder_SongWithoutAlbumArtists_AddsNoUnknownArtist()
    {
        var folder = await AddServerAsync();
        var song = ServerSong("s1", "One");
        song.AlbumArtists = [];

        await _library.Servers.SyncAsync(folder.Id, ServerWith(song));

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Artists.Select(a => a.Name).ToListAsync()).Should().Equal("Harbor Lights");
        (await context.Albums.SingleAsync()).ArtistName.Should().Be("Harbor Lights");
    }

    [Fact]
    public async Task SyncServerFolder_AfterTheSplitCharactersChange_SplitsTheServersNamesLikeTags()
    {
        var folder = await AddServerAsync();
        var song = ServerSong("s1", "Breakwater");
        song.Artists = ["Mareen Holt; Kiko Mori", "Kiko Mori"];
        song.Genres = ["Folk/Ambient"];
        var client = ServerWith(song);
        await _library.Servers.SyncAsync(folder.Id, client);

        _settingsService.Set(LibrarySettings.ArtistSplitCharacters, ";");
        _settingsService.Set(LibrarySettings.GenreSplitCharacters, "/");
        await _library.Servers.SyncAsync(folder.Id, client);

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var stored = await context.Songs.Include(s => s.SongArtists).ThenInclude(sa => sa.Artist).Include(s => s.Genres)
            .SingleAsync();
        stored.SongArtists.OrderBy(sa => sa.Order).Select(sa => sa.Artist.Name).Should().Equal("Mareen Holt", "Kiko Mori");
        stored.Genres.Select(g => g.Name).Should().BeEquivalentTo("Folk", "Ambient");
    }

    [Fact]
    public async Task SyncServerFolder_KeepsAFavoriteTheServerHasNotHeardAbout()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Breakwater")));
        Guid songId;
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
            songId = await context.Songs.Select(s => s.Id).SingleAsync();

        await _library.Listening.SetSongsLovedAsync([songId], true);
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Breakwater", playCount: 3)));

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        var song = await check.Songs.SingleAsync();
        song.PlayCount.Should().Be(3, "the server's details were imported");
        song.IsLoved.Should().BeTrue();
        song.IsLovedSyncPending.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncAsync_FavoriteChangedDuringASongFetch_IsKeptAndSentEvenIfTheFetchIsCancelled(bool cancel)
    {
        var folder = await AddJellyfinAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "One")));
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var id = await context.Songs.Select(song => song.Id).SingleAsync();
        using var service = CreateServerService();
        using var cancellation = new CancellationTokenSource();
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _httpMessageHandler.SendAsyncFunc = async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/UserFavoriteItems/s1" && request.Method == HttpMethod.Post)
            {
                sent.TrySetResult();
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            var favorite = sent.Task.IsCompleted;
            if (!favorite && request.RequestUri.Query.Contains("includeItemTypes=Audio"))
            {
                requested.SetResult();
                await resume.Task.WaitAsync(token);
            }
            return JellyfinListing(request, [new { Id = "s1", Name = "Edited", UserData = new { IsFavorite = favorite } }]);
        };

        var sync = service.SyncAsync(folder.Id, cancellationToken: cancellation.Token);
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await _library.Listening.SetSongsLovedAsync([id], true).WaitAsync(TimeSpan.FromSeconds(5));
        if (cancel)
        {
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sync.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        else
        {
            resume.SetResult();
            await sync.WaitAsync(TimeSpan.FromSeconds(5));
        }

        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        (await context.Songs.Select(song => song.IsLoved).SingleAsync()).Should().BeTrue();
        await service.SyncAsync(folder.Id).WaitAsync(TimeSpan.FromSeconds(5));
        _httpMessageHandler.Requests.Count(request => request.Method == HttpMethod.Post).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncServerFolder_AfterFavoriteRetry_AcceptsAReversalMatchingThePendingRead(bool retryDuringImport)
    {
        var folder = await AddJellyfinAsync();
        var writeStatus = HttpStatusCode.ServiceUnavailable;
        _httpMessageHandler.SendAsyncFunc = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/UserFavoriteItems/s1" => new HttpResponseMessage(writeStatus),
            _ => JellyfinListing(request, [new { Id = "s1", Name = "One", UserData = new { IsFavorite = false } }])
        });
        using var service = CreateServerService();
        await service.SyncAsync(folder.Id);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var songs = context.Songs.AsNoTracking();
        var original = await songs.SingleAsync();
        await _library.Listening.SetSongsLovedAsync([original.Id], true);

        if (retryDuringImport)
        {
            var listing = new ServerSongMetadata { RemoteId = "s1", Title = "One", FilePath = original.FilePath };
            listing.NormalizeTags(string.Empty, string.Empty);
            await _library.WriteLock.WaitAsync(default);
            try
            {
                await using var import = await _library.Importer.BeginAsync(folder.Id, path => path, _ => true, default);
                await import.WriteBatchAsync(new[] { listing }, default, (song, _, _) =>
                {
                    song.RemoteHash = original.RemoteHash;
                    writeStatus = HttpStatusCode.NoContent;
                    _library.Notifier.Raise(LibraryChangeKind.FavoritesChanged);
                });
            }
            finally
            {
                _library.WriteLock.Release();
            }
        }
        else
        {
            await service.SyncAsync(folder.Id);
            var pending = await songs.SingleAsync();
            pending.IsLoved.Should().BeTrue();
            pending.IsLovedSyncPending.Should().BeTrue();
            writeStatus = HttpStatusCode.NoContent;
        }

        await service.SyncAsync(folder.Id);

        var synced = await songs.SingleAsync();
        synced.IsLovedSyncPending.Should().BeFalse();
        synced.IsLoved.Should().BeFalse();
    }

    [Fact]
    public async Task SyncServerFolder_AfterAFavoriteChangedHere_TakesTheServersValueOnceItIsSent()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Breakwater", isFavorite: true)));
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
            await _library.Listening.SetSongsLovedAsync([await context.Songs.Select(s => s.Id).SingleAsync()], false);
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
            await context.Songs.ExecuteUpdateAsync(setters => setters.SetProperty(s => s.IsLovedSyncPending, false));

        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Breakwater", isFavorite: true)));

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        (await check.Songs.SingleAsync()).IsLoved.Should().BeTrue();
    }

    [Fact]
    public async Task SetSongsLoved_MarksOnlyServerSongsForTheServer()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Remote")));
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var local = new Folder { Name = "Music", Path = @"C:\Music" };
            context.Songs.Add(new Song { Title = "Local", FilePath = @"C:\Music\a.flac", DirectoryPath = local.Path, Folder = local });
            await context.SaveChangesAsync();
        }

        List<Guid> ids;
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
            ids = await context.Songs.Select(s => s.Id).ToListAsync();
        await _library.Listening.SetSongsLovedAsync(ids, true);

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        var songs = await check.Songs.ToListAsync();
        songs.Should().OnlyContain(s => s.IsLoved);
        songs.Single(s => s.Title == "Remote").IsLovedSyncPending.Should().BeTrue();
        songs.Single(s => s.Title == "Local").IsLovedSyncPending.Should().BeFalse();
    }

    [Fact]
    public async Task SyncServerFolder_ServerThatListsNothing_KeepsItsSongsAndPlaylists()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "Breakwater"));
        client.GetPlaylistsAsync(default).ReturnsForAnyArgs([new ServerPlaylist("p1", "Road Trip", null, ["s1"])]);
        await _library.Servers.SyncAsync(folder.Id, client);

        var changed = await SyncChangesLibraryAsync(folder.Id, ServerWith());

        changed.Should().BeFalse();
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.CountAsync()).Should().Be(1);
        (await context.PlaylistSongs.Select(entry => entry.Song.Title).SingleAsync()).Should().Be("Breakwater");
    }

    [Fact]
    public async Task SyncServerFolder_PartialListingUpdatesVisibleSongsAndKeepsMissingOnes()
    {
        var folder = await AddServerAsync();
        var songs = Enumerable.Range(0, 60).Select(i => ServerSong($"s{i}", $"Song {i}")).ToArray();
        var client = ServerWith(songs);
        client.GetPlaylistsAsync(default).ReturnsForAnyArgs([new ServerPlaylist("p1", "Road Trip", null, ["s59"])]);
        await _library.Servers.SyncAsync(folder.Id, client);

        var progress = Substitute.For<IProgress<ScanProgress>>();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s0", "New title")), progress);

        progress.Received().Report(Arg.Is<ScanProgress>(report => report.IsWarning));
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.CountAsync()).Should().Be(60, "a library offline on the server mustn't take playlists and history with it");
        (await context.Songs.SingleAsync(song => song.RemoteId == "s0")).Title.Should().Be("New title");
        (await context.PlaylistSongs.Select(entry => entry.Song.Title).SingleAsync()).Should().Be("Song 59");
    }

    [Fact]
    public async Task SyncServerFolder_MissingSubsonicSearchResultKeepsTheLibraryUntilACompleteListing()
    {
        var folder = await AddServerAsync();
        var initial = ServerWith(ServerSong("a", "Original"), ServerSong("b", "Keep"));
        initial.GetPlaylistsAsync(default).ReturnsForAnyArgs([new ServerPlaylist("p", "Trip", null, ["b"])]);
        await _library.Servers.SyncAsync(folder.Id, initial);

        using var service = CreateServerService();
        var page = Enumerable.Range(0, 500).Select(i => new { id = i == 0 ? "a" : $"v{i}", title = "Edited", isVideo = i > 0 });
        var first = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["subsonic-response"] = new { status = "ok", searchResult3 = new { song = page } }
        }, TestJson.Reflection);
        _httpMessageHandler.Respond(HttpStatusCode.OK, """{"subsonic-response":{"status":"ok","playlists":{}}}""");
        _httpMessageHandler.RespondSequence(
            (HttpStatusCode.OK, first),
            (HttpStatusCode.OK, """{"subsonic-response":{"status":"ok"}}"""));

        var sync = () => service.SyncAsync(folder.Id);
        var failure = await Record.ExceptionAsync(sync);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.Select(s => s.Title).ToListAsync()).Should().BeEquivalentTo("Original", "Keep");
        (await context.PlaylistSongs.Select(ps => ps.Song.Title).SingleAsync()).Should().Be("Keep");
        failure.Should().BeOfType<MusicServerException>().Which.Error.Should().Be(MusicServerError.ServerError);

        _httpMessageHandler.RespondSequence(
            (HttpStatusCode.OK, first),
            (HttpStatusCode.OK, """{"subsonic-response":{"status":"ok","searchResult3":{}}}"""));
        await sync();

        (await context.Songs.Select(s => s.Title).SingleAsync()).Should().Be("Edited");
        (await context.Playlists.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task SyncServerFolder_ShortJellyfinPageKeepsTheMissingSongUntilTheCountMatches()
    {
        var folder = await AddJellyfinAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("a", "Original"), ServerSong("b", "Keep")));
        using var service = CreateServerService();
        const string views = """{"Items":[{"Id":"lib","CollectionType":"music"}]}""";
        _httpMessageHandler.Respond(HttpStatusCode.OK, """{"Items":[]}""");
        _httpMessageHandler.RespondSequence(
            (HttpStatusCode.OK, views),
            (HttpStatusCode.OK, """{"Items":[{"Id":"a","Name":"Edited"}],"TotalRecordCount":2}"""));

        var sync = () => service.SyncAsync(folder.Id);
        var failure = await Record.ExceptionAsync(sync);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.Select(s => s.Title).ToListAsync()).Should().BeEquivalentTo("Original", "Keep");
        failure.Should().BeOfType<MusicServerException>().Which.Error.Should().Be(MusicServerError.ServerError);

        _httpMessageHandler.RespondSequence(
            (HttpStatusCode.OK, views),
            (HttpStatusCode.OK, """{"Items":[{"Id":"a","Name":"Edited"}],"TotalRecordCount":1}"""));
        await sync();
        (await context.Songs.Select(s => s.Title).SingleAsync()).Should().Be("Edited");
    }

    [Fact]
    public async Task SyncServerFolder_DownloadsEachCoverOnce_AndAgainOnceItIsGoneFromTheCache()
    {
        var folder = await AddServerAsync();
        var songs = new[] { ServerSong("s1", "One", coverArtId: "al-1"), ServerSong("s2", "Two", coverArtId: "al-1") };
        var client = ServerWith(songs);
        client.GetCoverArtAsync("al-1", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3 });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns((CoverPath("cover.jpg"), "light", "dark"));
        _fileSystem.FileExists(CoverPath("cover.jpg")).Returns(true);

        await _library.Servers.SyncAsync(folder.Id, client);
        await _library.Servers.SyncAsync(folder.Id, client);
        await client.Received(1).GetCoverArtAsync("al-1", Arg.Any<CancellationToken>());

        _fileSystem.FileExists(CoverPath("cover.jpg")).Returns(false);
        await _library.Servers.SyncAsync(folder.Id, client);

        await client.Received(2).GetCoverArtAsync("al-1", Arg.Any<CancellationToken>());
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.ToListAsync()).Should().OnlyContain(s =>
            s.AlbumArtUriFromTrack == CoverPath("cover.jpg") && s.LightSwatchId == "light" && s.DarkSwatchId == "dark");
        (await context.Albums.SingleAsync()).CoverArtUri.Should().Be(CoverPath("cover.jpg"));
    }

    [Fact]
    public async Task SyncServerFolder_ParallelDownloadsKeepEachCoversPathAndOptionalSwatchesTogether()
    {
        var folder = await AddServerAsync();
        var songs = Enumerable.Range(1, 12).Select(i =>
            ServerSong($"s{i}", $"Song {i}", $"Album {i}", coverArtId: $"al-{i}")).ToArray();
        var client = ServerWith(songs);
        foreach (var i in Enumerable.Range(1, songs.Length))
            client.GetCoverArtAsync($"al-{i}", Arg.Any<CancellationToken>()).Returns(new byte[] { (byte)i });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>()).Returns(call => SaveAsync(call.Arg<byte[]>()[0]));

        static async Task<(string?, string?, string?)> SaveAsync(byte id)
        {
            await Task.Yield();
            return (CoverPath($"{id}.jpg"), id % 2 == 0 ? $"light{id}" : null, id % 3 == 0 ? $"dark{id}" : null);
        }

        await _library.Servers.SyncAsync(folder.Id, client);

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var saved = await context.Songs.ToDictionaryAsync(song => song.RemoteId!);
        foreach (var i in Enumerable.Range(1, songs.Length))
        {
            var song = saved[$"s{i}"];
            song.RemoteCoverArtId.Should().Be($"al-{i}");
            song.AlbumArtUriFromTrack.Should().Be(CoverPath($"{i}.jpg"));
            song.LightSwatchId.Should().Be(i % 2 == 0 ? $"light{i}" : null);
            song.DarkSwatchId.Should().Be(i % 3 == 0 ? $"dark{i}" : null);
        }
    }

    [Fact]
    public async Task SyncServerFolder_NewTracksReuseTheirServersCachedCoverAndColors()
    {
        var folder = await AddServerAsync();
        var path = CoverPath("shared.jpg");
        var first = ServerWith(ServerSong("s1", "One", coverArtId: "album"));
        first.GetCoverArtAsync("album", Arg.Any<CancellationToken>()).Returns(new byte[] { 1 });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>()).Returns((path, "light", "dark"));
        _fileSystem.FileExists(path).Returns(true);
        await _library.Servers.SyncAsync(folder.Id, first);

        var expanded = ServerWith(ServerSong("s1", "One", coverArtId: "album"),
            ServerSong("s2", "Two", coverArtId: "album"));
        await _library.Servers.SyncAsync(folder.Id, expanded);
        (await SyncChangesLibraryAsync(folder.Id, expanded)).Should().BeFalse();

        await expanded.DidNotReceiveWithAnyArgs().GetCoverArtAsync(default!, default);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var added = await context.Songs.SingleAsync(s => s.RemoteId == "s2");
        added.RemoteCoverArtId.Should().Be("album");
        added.AlbumArtUriFromTrack.Should().Be(path);
        added.LightSwatchId.Should().Be("light");
        added.DarkSwatchId.Should().Be("dark");
    }

    [Fact]
    public async Task SyncServerFolder_StoresADownloadedCoverUnderTheWriteLock()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "One", coverArtId: "al-1"));
        client.GetCoverArtAsync("al-1", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3 });
        bool? lockHeldDuringSave = null;
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>()).Returns(_ => SaveCoverAsync());

        async Task<(string?, string?, string?)> SaveCoverAsync()
        {
            using var cancellation = new CancellationTokenSource();
            var probe = _library.WriteLock.WaitAsync(cancellation.Token);
            cancellation.Cancel();
            try
            {
                await probe;
                _library.WriteLock.Release();
                lockHeldDuringSave = false;
            }
            catch (OperationCanceledException)
            {
                lockHeldDuringSave = true;
            }
            return (CoverPath("cover.jpg"), "light", "dark");
        }

        await _library.Servers.SyncAsync(folder.Id, client);

        lockHeldDuringSave.Should().BeTrue();
    }

    [Fact]
    public async Task LibraryIsReadyBeforeTheFirstArtworkResponse()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "One", coverArtId: "al-1"));
        var progress = Substitute.For<IProgress<ScanProgress>>();
        var covers = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GetCoverArtAsync("al-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            requested.TrySetResult();
            return covers.Task;
        });

        var sync = _library.Servers.SyncAsync(folder.Id, client, progress);
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            progress.Received().Report(Arg.Is<ScanProgress>(report => report.LibraryReady));
            sync.IsCompleted.Should().BeFalse();
        }
        finally
        {
            covers.SetResult(null);
            await sync;
        }
    }

    [Fact]
    public async Task SyncServerFolder_CancelledAfterAnUpdate_AnnouncesTheCommittedChangeEvenIfRetryIsUnchanged()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("a", "Old")));
        using var cancellation = new CancellationTokenSource();
        var progress = Substitute.For<IProgress<ScanProgress>>();
        progress.When(p => p.Report(Arg.Is<ScanProgress>(r => r.StatusText == Resources.Strings.Status_AddingServerSongs)))
            .Do(_ => cancellation.Cancel());
        var changes = new List<LibraryChange>();
        _library.Notifier.Changed += (_, change) => changes.Add(change);
        var client = ServerWith(ServerSong("a", "Updated"));

        var sync = () => _library.Servers.SyncAsync(folder.Id, client, progress, cancellation.Token);

        await sync.Should().ThrowAsync<OperationCanceledException>();
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.Select(song => song.Title).SingleAsync()).Should().Be("Updated");
        changes.Should().Equal(new LibraryChange(LibraryChangeKind.FolderRescanned, folder.Id));
        (await SyncChangesLibraryAsync(folder.Id, client)).Should().BeFalse();
    }

    [Fact]
    public async Task SyncServerFolder_AnnouncesTheSongsAndThenTheirCovers()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "One", coverArtId: "al-1"));
        client.GetCoverArtAsync("al-1", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3 });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns((CoverPath("cover.jpg"), "light", "dark"));
        var changes = new List<LibraryChange>();
        _library.Notifier.Changed += (_, e) => changes.Add(e);

        await _library.Servers.SyncAsync(folder.Id, client);

        changes.Should().Equal(new LibraryChange(LibraryChangeKind.FolderRescanned, folder.Id),
            new LibraryChange(LibraryChangeKind.SongsChanged));
    }

    [Fact]
    public async Task SyncServerFolder_ARetaggedSongGivesItsCoverToItsNewAlbum()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "One", coverArtId: "al-1"));
        client.GetCoverArtAsync("al-1", Arg.Any<CancellationToken>()).Returns(new byte[] { 1 });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>()).Returns((CoverPath("cover.jpg"), "light", "dark"));
        _fileSystem.FileExists(CoverPath("cover.jpg")).Returns(true);
        await _library.Servers.SyncAsync(folder.Id, client);
        var retagged = ServerWith(ServerSong("s1", "One", album: "Homeport", coverArtId: "al-1"));

        await _library.Servers.SyncAsync(folder.Id, retagged);

        await retagged.DidNotReceiveWithAnyArgs().GetCoverArtAsync(default!, default);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var album = await context.Albums.SingleAsync();
        album.Title.Should().Be("Homeport", "the album the retag left empty is gone");
        album.CoverArtUri.Should().Be(CoverPath("cover.jpg"));
    }

    [Theory]
    [InlineData(true, "/Items/album%201/Images/Primary", false)]
    [InlineData(false, "/Items/track%201/Images/Primary", false)]
    [InlineData(false, "/Items/track%201/Images/Primary", true)]
    public async Task SyncServerFolder_JellyfinReplacesAnImageOnTheSameItemOncePerTag(bool shared, string imagePath,
        bool cancelAfterDownload)
    {
        var folder = await AddJellyfinAsync();
        using var http = _httpClientFactory.CreateClient("Jellyfin");
        var client = new JellyfinClient(http, "https://music.example.com", "user", "test-token",
            new JellyfinClientIdentity("Nagi", "2.6.0", "Desk", "test"));
        var tag = "A";
        _httpMessageHandler.SendAsyncFunc = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == imagePath
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(tag) }
            : JellyfinListing(request, Enumerable.Range(1, 2).Select(i => new
            {
                Id = $"track {i}",
                Name = $"Track {i}",
                Album = "Waves",
                AlbumId = "album 1",
                Artists = new[] { "Band" },
                AlbumPrimaryImageTag = shared ? tag : null,
                ImageTags = shared || i == 1 ? new { Primary = shared ? "other" : tag } : null
            })));
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns(call =>
            {
                var version = Encoding.UTF8.GetString(call.Arg<byte[]>());
                return (CoverPath($"{version}.jpg"), $"light-{version}", $"dark-{version}");
            });
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);

        await _library.Servers.SyncAsync(folder.Id, client);
        await CheckCoverAsync(CoverPath("A.jpg"));
        tag = "B";
        if (cancelAfterDownload)
        {
            using var cancellation = new CancellationTokenSource();
            var progress = Substitute.For<IProgress<ScanProgress>>();
            progress.When(p => p.Report(Arg.Is<ScanProgress>(r =>
                r.StatusText == Resources.Strings.Status_DownloadingServerCovers && r.Percentage == 100)))
                .Do(_ => cancellation.Cancel());
            var sync = () => _library.Servers.SyncAsync(folder.Id, client, progress, cancellation.Token);
            await sync.Should().ThrowAsync<OperationCanceledException>();

            await using var context = _dbHelper.ContextFactory.CreateDbContext();
            (await context.Songs.SingleAsync(s => s.RemoteId == "track 1")).AlbumArtUriFromTrack.Should().Be(CoverPath("B.jpg"));
            (await context.Albums.SingleAsync()).CoverArtUri.Should().Be(CoverPath("A.jpg"));
        }

        (await SyncChangesLibraryAsync(folder.Id, client)).Should().BeTrue();
        await CheckCoverAsync(CoverPath("B.jpg"));
        (await SyncChangesLibraryAsync(folder.Id, client)).Should().BeFalse();
        _httpMessageHandler.Requests.Count(r => r.RequestUri!.AbsolutePath == imagePath).Should().Be(2);
        _fileSystem.Received(1).DeleteFile(CoverPath("A.jpg"));

        async Task CheckCoverAsync(string path)
        {
            await using var context = _dbHelper.ContextFactory.CreateDbContext();
            var tracks = await context.Songs.ToListAsync();
            tracks.Should().HaveCount(2).And.OnlyContain(s => s.AlbumArtUriFromTrack == path &&
                s.LightSwatchId == "light-" + tag && s.DarkSwatchId == "dark-" + tag);
            (await context.Albums.SingleAsync()).CoverArtUri.Should().Be(path);
        }
    }

    [Fact]
    public async Task SyncServerFolder_RemovedServerArtRemainsAFallbackUntilAnotherTrackSuppliesACover()
    {
        var folder = await AddServerAsync();
        var shared = ServerWith(ServerSong("one", "One", coverArtId: "A"), ServerSong("two", "Two", coverArtId: "A"));
        var without = ServerWith(ServerSong("one", "One"), ServerSong("two", "Two"));
        var replacement = ServerWith(ServerSong("one", "One", coverArtId: "B"), ServerSong("two", "Two"));
        shared.GetCoverArtAsync("A", Arg.Any<CancellationToken>()).Returns(new byte[] { 1 });
        replacement.GetCoverArtAsync("B", Arg.Any<CancellationToken>()).Returns(new byte[] { 2 });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns((CoverPath("A.jpg"), "light-A", "dark-A"), (CoverPath("B.jpg"), "light-B", "dark-B"));
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);
        await _library.Servers.SyncAsync(folder.Id, shared);

        await _library.Servers.SyncAsync(folder.Id, without);
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            (await context.Songs.ToListAsync()).Should().OnlyContain(s => s.RemoteCoverArtId == null &&
                s.AlbumArtUriFromTrack == CoverPath("A.jpg") && s.LightSwatchId == "light-A");
        }

        await _library.Servers.SyncAsync(folder.Id, replacement);
        (await SyncChangesLibraryAsync(folder.Id, replacement)).Should().BeFalse();
        await using var updated = _dbHelper.ContextFactory.CreateDbContext();
        (await updated.Albums.SingleAsync()).CoverArtUri.Should().Be(CoverPath("B.jpg"));
        (await updated.Songs.SingleAsync(s => s.RemoteId == "two")).DarkSwatchId.Should().Be("dark-B");
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task SyncServerFolder_WithdrawnTrackCoverOnlyYieldsToAnAvailableAlbumSource(
        bool keepAlbumSource, bool cachedAlbumImage, bool referencedElsewhere)
    {
        var a = CoverPath("A.jpg");
        var b = CoverPath("B.jpg");
        var folder = await AddServerAsync();

        IMusicServerClient Listing(bool initial)
        {
            var songs = new List<ServerSongMetadata>
            {
                ServerSong("a", "One", coverArtId: initial || keepAlbumSource ? "A" : null),
                ServerSong("b", "Two", coverArtId: initial ? "B" : null)
            };
            if (referencedElsewhere) songs.Add(ServerSong("c", "Three", "Other", coverArtId: "B"));
            return ServerWith(songs.ToArray());
        }

        var first = Listing(true);
        first.GetCoverArtAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Encoding.UTF8.GetBytes(call.Arg<string>()));
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns(call => Encoding.UTF8.GetString(call.Arg<byte[]>()) == "A" ? (a, "light-A", "dark-A") : (b, "light-B", "dark-B"));
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);
        await _library.Servers.SyncAsync(folder.Id, first);
        (await _library.Covers.NeedsServerCoverSyncAsync(folder.Id, default)).Should().BeFalse();
        _fileSystem.FileExists(a).Returns(cachedAlbumImage);

        var changed = Listing(false);
        await _library.Servers.SyncAsync(folder.Id, changed);
        (await SyncChangesLibraryAsync(folder.Id, changed)).Should().BeFalse();

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var track = await context.Songs.Include(s => s.Album).SingleAsync(s => s.RemoteId == "b");
        track.Album!.CoverArtUri.Should().Be(cachedAlbumImage ? a : null);
        track.AlbumArtUriFromTrack.Should().Be(keepAlbumSource ? a : b);
        track.LightSwatchId.Should().Be(keepAlbumSource ? "light-A" : "light-B");
        _fileSystem.Received(keepAlbumSource && !referencedElsewhere ? 1 : 0).DeleteFile(b);
    }

    [Fact]
    public async Task SyncServerFolder_CoverTheServerChanged_DownloadsAgainAndDeletesTheOldOne()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "One", coverArtId: "mf-1"), ServerSong("s2", "Two", coverArtId: "mf-2"));
        var changed = ServerWith(ServerSong("s1", "One", coverArtId: "mf-1"), ServerSong("s2", "Two", coverArtId: "mf-2-new"));
        foreach (var server in new[] { client, changed })
            server.GetCoverArtAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(call => Encoding.UTF8.GetBytes(call.Arg<string>()));
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns(call => (CoverPath($"{Encoding.UTF8.GetString(call.Arg<byte[]>())}.jpg"), "light", "dark"));
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);
        await _library.Servers.SyncAsync(folder.Id, client);

        await _library.Servers.SyncAsync(folder.Id, changed);

        await changed.DidNotReceive().GetCoverArtAsync("mf-1", Arg.Any<CancellationToken>());
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.SingleAsync(s => s.RemoteId == "s2")).AlbumArtUriFromTrack.Should().Be(CoverPath("mf-2-new.jpg"));
        _fileSystem.Received(1).DeleteFile(CoverPath("mf-2.jpg"));
    }

    [Fact]
    public async Task SyncServerFolder_PlaylistTimeoutKeepsSongsAndPreviousPlaylistsUntilNextSync()
    {
        var folder = await AddServerAsync();
        var initial = ServerWith(ServerSong("s1", "Original"), ServerSong("s2", "Keep"));
        initial.GetPlaylistsAsync(default).ReturnsForAnyArgs([new ServerPlaylist("p1", "Trip", null, ["s1"])]);
        await _library.Servers.SyncAsync(folder.Id, initial);

        var client = ServerWith(ServerSong("s1", "Edited"), ServerSong("s2", "Keep"), ServerSong("s3", "Added"));
        var progress = Substitute.For<IProgress<ScanProgress>>();
        var pending = new TaskCompletionSource<IReadOnlyList<ServerPlaylist>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GetPlaylistsAsync(default).ReturnsForAnyArgs(_ =>
        {
            requested.SetResult();
            return pending.Task;
        }, _ => Task.FromResult<IReadOnlyList<ServerPlaylist>>([new ServerPlaylist("p1", "Trip", null, ["s3"])]));

        var sync = _library.Servers.SyncAsync(folder.Id, client, progress);
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        progress.Received().Report(Arg.Is<ScanProgress>(report => report.LibraryReady));
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.Select(s => s.Title).ToListAsync()).Should().BeEquivalentTo("Edited", "Keep", "Added");
        pending.SetException(new MusicServerException(MusicServerError.Unreachable, "Timeout"));
        await sync;

        progress.Received().Report(Arg.Is<ScanProgress>(report => report.IsWarning));
        (await context.PlaylistSongs.Select(ps => ps.Song.Title).SingleAsync()).Should().Be("Edited");

        await _library.Servers.SyncAsync(folder.Id, client);
        (await context.PlaylistSongs.Select(ps => ps.Song.Title).SingleAsync()).Should().Be("Added");
    }

    [Fact]
    public async Task RemovingServerDuringPlaylistFetchPreventsStalePlaylistWrites()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "One"));
        client.GetPlaylistsAsync(default).ReturnsForAnyArgs(_ => RemoveDuringFetchAsync());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _library.Servers.SyncAsync(folder.Id, client));

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Playlists.AnyAsync()).Should().BeFalse();

        async Task<IReadOnlyList<ServerPlaylist>> RemoveDuringFetchAsync()
        {
            await _library.Servers.RemoveAsync(folder.Id).WaitAsync(TimeSpan.FromSeconds(5));
            return [new ServerPlaylist("p1", "Trip", null, ["s1"])];
        }
    }

    [Fact]
    public async Task SyncServerFolder_RemovalBetweenPagesCancelsTheImport()
    {
        var folder = await AddServerAsync();
        var client = ServerWith();
        client.GetSongsAsync(Arg.Any<CancellationToken>()).Returns(_ => RemoveBetweenPages());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _library.Servers.SyncAsync(folder.Id, client));

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Folders.AnyAsync()).Should().BeFalse();
        (await context.Songs.AnyAsync()).Should().BeFalse();

        async IAsyncEnumerable<IReadOnlyList<ServerSongMetadata>> RemoveBetweenPages()
        {
            yield return [ServerSong("s1", "One")];
            (await _library.Servers.RemoveAsync(folder.Id).WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
            yield return [ServerSong("s2", "Two")];
        }
    }

    [Fact]
    public async Task SyncServerFolder_SongListedOnTwoPages_IsAddedOnce()
    {
        var folder = await AddServerAsync();
        var client = ServerWith();
        client.GetSongsAsync(Arg.Any<CancellationToken>()).Returns(_ => Pages(
            [ServerSong("s1", "One"), ServerSong("s2", "Two")],
            [ServerSong("s2", "Two"), ServerSong("s3", "Three")]));

        await _library.Servers.SyncAsync(folder.Id, client);
        (await SyncChangesLibraryAsync(folder.Id, client)).Should().BeFalse();

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.Select(s => s.RemoteId).ToListAsync()).Should().BeEquivalentTo("s1", "s2", "s3");
    }

    [Fact]
    public async Task SyncServerFolder_WhenTheServerGoesAwayDuringCovers_StopsAskingForThemAndKeepsTheSongs()
    {
        var folder = await AddServerAsync();
        var songs = Enumerable.Range(0, 20).Select(i => ServerSong($"s{i}", $"Song {i}", coverArtId: $"al-{i}")).ToArray();
        var client = ServerWith(songs);
        var asked = 0;
        client.GetCoverArtAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (Interlocked.Increment(ref asked) == 1) throw new MusicServerException(MusicServerError.Unreachable, "Offline");
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return (byte[]?)null;
        });

        await _library.Servers.SyncAsync(folder.Id, client).WaitAsync(TimeSpan.FromSeconds(5));

        asked.Should().BeInRange(1, songs.Length - 1);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.CountAsync()).Should().Be(songs.Length);
    }

    [Fact]
    public async Task SyncAllAsync_SignInExpiresDuringCoverDownload_ReportsTheServerAndKeepsItsSongs()
    {
        var folder = await AddJellyfinAsync();
        using var service = CreateServerService();
        var rejected = new List<Guid>();
        service.SignInRejected += rejected.Add;
        _httpMessageHandler.SendAsyncFunc = (request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/Items/s1/Images/Primary"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : JellyfinListing(request, [new { Id = "s1", Name = "One", ImageTags = new { Primary = "cover" } }]));

        await service.SyncAllAsync();

        rejected.Should().Equal(folder.Id);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.SingleAsync()).Title.Should().Be("One");
    }

    [Fact]
    public async Task SyncServerFolder_AddsThePlaylistsWithTheSongsTheLibraryHas()
    {
        var folder = await AddServerAsync();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Playlists.Add(new Playlist { Name = "Road Trip" });
            await context.SaveChangesAsync();
        }

        var client = ServerWith(ServerSong("s1", "Breakwater"), ServerSong("s2", "Gulls"));
        client.GetPlaylistsAsync(default).ReturnsForAnyArgs([new ServerPlaylist("p1", "Road Trip", Created, ["s2", "unknown", "s1", "s2"])]);

        await _library.Servers.SyncAsync(folder.Id, client);

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        var playlist = await check.Playlists.SingleAsync(p => p.ServerFolderId == folder.Id);
        playlist.Name.Should().Be("Road Trip", "a server's playlist can share a name with one made in Nagi");
        playlist.DateCreated.Should().Be(Created, "sorting by date created goes by the server's date");
        (await check.PlaylistSongs.Where(ps => ps.PlaylistId == playlist.Id).OrderBy(ps => ps.Order).Select(ps => ps.Song.Title)
            .ToListAsync()).Should().Equal("Gulls", "Breakwater");
    }

    [Fact]
    public async Task SyncServerFolder_FollowsThePlaylistsTheServerChangesAndRemoves()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "Breakwater"), ServerSong("s2", "Gulls"));
        client.GetPlaylistsAsync(default).ReturnsForAnyArgs(
            [new ServerPlaylist("p1", "Road Trip", null, ["s1", "s2"]), new ServerPlaylist("p2", "Deleted", null, ["s1"])],
            [new ServerPlaylist("p1", "Night Drive", null, ["s2", "s1"])]);
        await _library.Servers.SyncAsync(folder.Id, client);

        (await SyncChangesLibraryAsync(folder.Id, client)).Should().BeTrue();
        (await SyncChangesLibraryAsync(folder.Id, client)).Should().BeFalse();

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var playlist = await context.Playlists.SingleAsync();
        playlist.Name.Should().Be("Night Drive");
        (await context.PlaylistSongs.OrderBy(ps => ps.Order).Select(ps => ps.Song.Title).ToListAsync())
            .Should().Equal("Gulls", "Breakwater");
    }

    [Fact]
    public async Task SyncServerFolder_EmptyPlaylistsClearEntriesAndRemovedPlaylistsWithoutAffectingLocalOnes()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "Breakwater"));
        client.GetPlaylistsAsync(default).ReturnsForAnyArgs(
            [new ServerPlaylist("p1", "Road Trip", null, ["s1"])],
            [new ServerPlaylist("p1", "Road Trip", null, [])],
            []);
        var local = await _library.Playlists.CreatePlaylistAsync("Local");
        await _library.Servers.SyncAsync(folder.Id, client);
        (await SyncChangesLibraryAsync(folder.Id, client)).Should().BeTrue();
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.PlaylistSongs.AnyAsync()).Should().BeFalse();
        (await context.Playlists.CountAsync()).Should().Be(2);

        (await SyncChangesLibraryAsync(folder.Id, client)).Should().BeTrue();
        (await context.Playlists.SingleAsync()).Id.Should().Be(local.Id);
    }

    [Fact]
    public async Task RemoveServer_RemovesItsPlaylists()
    {
        var folder = await AddServerAsync();
        var client = ServerWith(ServerSong("s1", "Breakwater"));
        client.GetPlaylistsAsync(default).ReturnsForAnyArgs([new ServerPlaylist("p1", "Road Trip", null, ["s1"])]);
        await _library.Servers.SyncAsync(folder.Id, client);

        await _library.Servers.RemoveAsync(folder.Id);

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Playlists.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task ClearAllLibraryData_CancelsServerSyncsAndForgetsEachServersSignIn()
    {
        var folder = await AddServerAsync();

        await _library.Reset.ClearAllLibraryDataAsync();

        _library.MusicServers.Received(1).CancelSyncs();
        _library.MusicServers.Received(1).ForgetSignIns(Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { folder.Id })));
    }

    [Fact]
    public async Task ServerRoots_AreLeftAloneByFolderScans()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Breakwater")));
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(false);

        var rescanned = await _library.Folders.RescanFolderForMusicAsync(folder.Id);
        var refreshed = await _library.Folders.RefreshAllFoldersAsync();
        var removed = await _library.Folders.RemoveFolderAsync(folder.Id);

        rescanned.Should().BeFalse();
        refreshed.Should().BeFalse();
        removed.Should().BeFalse("a server is removed with its sign-in");
        _fileSystem.DidNotReceive().DirectoryExists(folder.Path);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Songs.CountAsync()).Should().Be(1);
        (await context.MusicServers.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task DeduplicateLibrary_LeavesServerKeysAlone()
    {
        var folder = await AddServerAsync();
        await _library.Servers.SyncAsync(folder.Id, ServerWith(ServerSong("s1", "Breakwater")));
        _fileSystem.NormalizePath(Arg.Any<string>()).Returns(call => @"C:\Nagi\" + call.Arg<string>());

        await _library.Folders.DeduplicateLibraryAsync();

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Folders.SingleAsync()).Path.Should().Be(folder.Path);
        (await context.Songs.SingleAsync()).FilePath.Should().Be($"{folder.Path}/s1");
    }

    private static readonly DateTime Created = new(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc);

    private MusicServerService CreateServerService()
    {
        var credentials = Substitute.For<ICredentialLockerService>();
        credentials.RetrieveCredential(Arg.Any<string>()).Returns(("alex", "test-token"));
        var app = new AppIdentity("Nagi", "2.6.0");
        return new MusicServerService(_dbHelper.ContextFactory, _library.Servers, _library.Notifier, _library.WriteLock,
            credentials, _httpClientFactory, app, NullLogger<MusicServerService>.Instance, _time);
    }

    private Task<Folder> AddJellyfinAsync() => _library.Servers.AddAsync(new MusicServer
    {
        FolderId = Guid.NewGuid(),
        Kind = MusicServerKind.Jellyfin,
        BaseUrl = "https://music.example.com",
        UserName = "alex",
        UserId = "user"
    }, "Jellyfin");

    private static HttpResponseMessage JellyfinListing(HttpRequestMessage request, IEnumerable<object> songs)
    {
        IEnumerable<object> items = request.RequestUri!.AbsolutePath switch
        {
            "/UserViews" => [new { Id = "lib", CollectionType = "music" }],
            "/Items" when request.RequestUri.Query.Contains("includeItemTypes=Audio") => songs,
            "/Items" => [],
            _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { Items = items }, TestJson.Reflection), Encoding.UTF8, "application/json")
        };
    }

    private Task<Folder> AddServerAsync() => _library.Servers.AddAsync(
        new MusicServer
        {
            FolderId = Guid.NewGuid(),
            Kind = MusicServerKind.OpenSubsonic,
            BaseUrl = "https://music.example.com",
            UserName = "alex"
        },
        "Navidrome");

    private async Task<bool> SyncChangesLibraryAsync(Guid folderId, IMusicServerClient client)
    {
        var changed = false;
        EventHandler<LibraryChange> onLibraryChanged = (_, _) => changed = true;
        EventHandler onPlaylistsChanged = (_, _) => changed = true;
        _library.Notifier.Changed += onLibraryChanged;
        _library.Playlists.PlaylistsChanged += onPlaylistsChanged;
        try
        {
            await _library.Servers.SyncAsync(folderId, client);
        }
        finally
        {
            _library.Notifier.Changed -= onLibraryChanged;
            _library.Playlists.PlaylistsChanged -= onPlaylistsChanged;
        }

        return changed;
    }

    private static IMusicServerClient ServerWith(params ServerSongMetadata[] songs)
    {
        var client = Substitute.For<IMusicServerClient>();
        client.GetSongsAsync(Arg.Any<CancellationToken>()).Returns(_ => Pages(songs));
        client.GetPlaylistsAsync(Arg.Any<CancellationToken>(), Arg.Any<Action<int, int>?>()).Returns([]);
        return client;
    }

    private static async IAsyncEnumerable<IReadOnlyList<ServerSongMetadata>> Pages(params IReadOnlyList<ServerSongMetadata>[] pages)
    {
        await Task.Yield();
        foreach (var page in pages) yield return page;
    }

    private static ServerSongMetadata ServerSong(string id, string title, string album = "Saltwater Hymns",
        bool isFavorite = false, int playCount = 0, DateTime? lastPlayed = null, DateTime? added = null,
        string? coverArtId = null, string? fileExtension = null) => new()
        {
            RemoteId = id,
            FileExtension = fileExtension,
            Title = title,
            Album = album,
            Artists = ["Harbor Lights"],
            Duration = TimeSpan.FromMinutes(3),
            IsFavorite = isFavorite,
            PlayCount = playCount,
            LastPlayedUtc = lastPlayed,
            AddedUtc = added,
            CoverArtId = coverArtId
        };
}
