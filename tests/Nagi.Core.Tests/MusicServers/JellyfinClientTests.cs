using Nagi.Core.Model;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Web;
using AwesomeAssertions;
using Nagi.Core.MusicServers;
using Nagi.Core.Tests.Utils;
using Xunit;

namespace Nagi.Core.Tests.MusicServers;

public class JellyfinClientTests : IDisposable
{
    private const string BaseUrl = "https://jellyfin.example.com";
    private static readonly JellyfinClientIdentity Identity = new("Nagi", "2.6.0", "Desk PC", "device-1");
    private readonly TestHttpMessageHandler _handler = new();
    private readonly HttpClient _httpClient;

    public JellyfinClientTests()
    {
        _httpClient = new HttpClient(_handler);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _handler.Dispose();
    }

    [Theory]
    [InlineData("10.10.7", false)]
    [InlineData("10.11.0", true)]
    [InlineData("12.1.0-dev", true)]
    public async Task SignInAsync_SupportsJellyfin10_11AndLater(string version, bool supported)
    {
        RouteServer(version, hasMusicLibrary: true);

        var signIn = () => JellyfinClient.SignInAsync(_httpClient, new MusicServer { BaseUrl = BaseUrl, UserName = "alex" }, "secret", Identity);

        if (supported)
            await signIn.Should().NotThrowAsync();
        else
            (await signIn.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.ServerTooOld);
    }

    [Fact]
    public async Task SignInAsync_SignsEveryRequestWithTheCurrentAuthorizationHeader()
    {
        RouteServer("12.0.0", hasMusicLibrary: true);

        var signIn = await JellyfinClient.SignInAsync(_httpClient, new MusicServer { BaseUrl = BaseUrl, UserName = "alex" }, "secret", Identity);

        signIn.Should().Be(new ServerSignIn("Living Room", "alex", "user-1", "token-1"));
        _handler.Requests.Should().OnlyContain(r => !r.Headers.Contains("X-Emby-Authorization") && !r.Headers.Contains("X-Emby-Token"));
        var headers = _handler.Requests.Select(r => r.Headers.GetValues("Authorization").Single()).ToList();
        headers.Should().OnlyContain(h => h.StartsWith("MediaBrowser ") && h.Contains("DeviceId=\"device-1\""));
        headers.Last().Should().Contain("Token=\"token-1\"", "requests after signing in carry the access token");
    }

    [Fact]
    public async Task SignInAsync_AccountWithoutAMusicLibrary_FailsAndSignsOutAgain()
    {
        RouteServer("12.0.0", hasMusicLibrary: false);

        var signIn = () => JellyfinClient.SignInAsync(_httpClient, new MusicServer { BaseUrl = BaseUrl, UserName = "alex" }, "secret", Identity);

        (await signIn.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.NoMusicLibrary);
        _handler.Requests.Last().RequestUri!.AbsolutePath.Should().Be("/Sessions/Logout");
    }

    [Fact]
    public void GetStreamUri_PassesTheTokenAsApiKeyNotTheLegacyParameter()
    {
        var uri = Client().GetStreamUri("song-1").ToString();

        uri.Should().Be($"{BaseUrl}/Audio/song-1/stream?static=true&ApiKey=token-1");
    }

    [Fact]
    public async Task GetSongsAsync_ReadsEveryMusicLibraryAndMapsAudioItems()
    {
        _handler.SendAsyncFunc = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/UserViews" => Json(new
            {
                Items = new object[]
                {
                    new { Id = "lib-music", CollectionType = "music" },
                    new { Id = "lib-movies", CollectionType = "movies" },
                    new { Id = "lib-live", CollectionType = "music" }
                }
            }),
            "/Items" when request.RequestUri!.Query.Contains("parentId=lib-live") => Json(new { Items = Array.Empty<object>() }),
            "/Items" => Json(new
            {
                Items = new object[]
                {
                    new
                    {
                        Id = "song-1",
                        Name = "Copper Skies",
                        Path = "/music/Selene Grey/Copper Skies/02 Copper Skies.opus",
                        Album = "Copper Skies",
                        AlbumId = "album-1",
                        AlbumPrimaryImageTag = "tag",
                        AlbumArtists = new[] { new { Name = "Selene Grey", Id = "ar-1" } },
                        Artists = new[] { "Selene Grey", "Guest" },
                        Genres = new[] { "Folk" },
                        People = new[]
                        {
                            new { Name = "Ada Brook", Type = "Composer" },
                            new { Name = "Selene Grey", Type = "Artist" },
                            new { Name = "Ivo Marsh", Type = "Composer" }
                        },
                        RunTimeTicks = TimeSpan.FromMinutes(3).Ticks,
                        IndexNumber = 2,
                        ParentIndexNumber = 1,
                        ProductionYear = 2021,
                        NormalizationGain = -6.2,
                        DateCreated = "2025-02-03T04:05:06.0000000Z",
                        ProviderIds = new Dictionary<string, string> { ["MusicBrainzRecording"] = "rec-1", ["MusicBrainzAlbum"] = "rel-1" },
                        MediaSources = new[]
                        {
                            new { Bitrate = 920000, MediaStreams = new[] { new { Type = "Audio", SampleRate = 48000, Channels = 2 } } }
                        },
                        UserData = new { IsFavorite = true, PlayCount = 4, LastPlayedDate = "2026-10-20T08:00:00Z" }
                    }
                }
            }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var songs = new List<ServerSongMetadata>();
        await foreach (var page in Client().GetSongsAsync(CancellationToken.None)) songs.AddRange(page);

        _handler.Requests.Where(r => r.RequestUri!.AbsolutePath == "/Items")
            .Select(r => HttpUtility.ParseQueryString(r.RequestUri!.Query)["parentId"]).Should().Equal("lib-music", "lib-live");
        var song = songs.Should().ContainSingle().Subject;
        song.RemoteId.Should().Be("song-1");
        song.FileExtension.Should().Be("opus");
        song.Artists.Should().Equal("Selene Grey", "Guest");
        song.AlbumArtists.Should().Equal("Selene Grey");
        song.Composer.Should().Be("Ada Brook, Ivo Marsh");
        song.Duration.Should().Be(TimeSpan.FromMinutes(3));
        song.TrackNumber.Should().Be(2);
        song.Bitrate.Should().Be(920);
        song.SampleRate.Should().Be(48000);
        song.ReplayGainTrackGain.Should().Be(-6.2);
        song.MusicBrainzTrackId.Should().Be("rec-1");
        song.MusicBrainzReleaseId.Should().Be("rel-1");
        song.CoverArtId.Should().Be("album-1", "songs share their album's cover");
        song.IsFavorite.Should().BeTrue();
        song.PlayCount.Should().Be(4);
        song.AddedUtc.Should().Be(new DateTime(2025, 2, 3, 4, 5, 6, DateTimeKind.Utc));
    }

    [Fact]
    public async Task GetSongsAsync_RevalidatesPerLibraryAndRestoresTheOriginalTags()
    {
        var client = Client();
        var revision = 1;
        _handler.SendAsyncFunc = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/UserViews")
                return Task.FromResult(Json(new
                {
                    Items = new[] { new { Id = "a", CollectionType = "music" }, new { Id = "b", CollectionType = "music" } }
                }));

            var library = HttpUtility.ParseQueryString(uri.Query)["parentId"];
            var version = library == "b" ? revision : 1;
            var tag = new EntityTagHeaderValue($"\"r{version}\"", isWeak: true);
            if (request.Headers.IfNoneMatch.Contains(tag))
            {
                var same = new HttpResponseMessage(HttpStatusCode.NotModified);
                if (revision == 3) same.Headers.CacheControl = new() { NoStore = true };
                return Task.FromResult(same);
            }
            var response = Json(new
            {
                Items = new[]
                {
                    new
                    {
                        Id = library, Name = $"Track {library} {version}", Artists = new[] { "First;Next" },
                        People = new[] { new { Type = "Composer", Name = "Composer" } }
                    }
                }
            });
            response.Headers.ETag = tag;
            return Task.FromResult(response);
        };

        foreach (var version in new[] { 1, 1, 2, 3, 4 })
        {
            revision = version;
            var songs = new List<ServerSongMetadata>();
            await foreach (var page in client.GetSongsAsync(CancellationToken.None)) songs.AddRange(page);
            songs.Select(song => song.Title).Should().Equal("Track a 1", $"Track b {version}");
            songs[0].Artists.Should().Equal("First;Next");
            songs[0].Composer.Should().Be("Composer");
            songs[0].NormalizeTags(";", ";");
            songs[0].Title = "Locally edited";
        }

        _handler.Requests.Where(request => request.RequestUri!.AbsolutePath == "/Items")
            .Select(request => request.Headers.IfNoneMatch.SingleOrDefault()?.Tag)
            .Should().Equal(null, null, "\"r1\"", "\"r1\"", "\"r1\"", "\"r1\"", "\"r1\"", "\"r2\"", null, "\"r3\"");
    }

    [Fact]
    public async Task GetSongsAsync_RevalidatedFirstPageStillProtectsAgainstATruncatedLastPage()
    {
        var client = Client();
        var truncated = false;
        _handler.SendAsyncFunc = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/UserViews")
                return Task.FromResult(Json(new { Items = new[] { new { Id = "lib", CollectionType = "music" } } }));
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            if (query["startIndex"] == "500")
                return Task.FromResult(Json(new { Items = truncated ? [] : new[] { new { Id = "last" } }, StartIndex = 500 }));
            if (request.Headers.IfNoneMatch.Count != 0)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));

            var response = Json(new
            {
                Items = Enumerable.Range(0, 500).Select(i => new { Id = $"s{i}" }),
                TotalRecordCount = query["enableTotalRecordCount"] == "false" ? 0 : 501
            });
            response.Headers.ETag = new("\"first\"");
            return Task.FromResult(response);
        };

        async Task<int> ReadSongsAsync()
        {
            var count = 0;
            await foreach (var page in client.GetSongsAsync(CancellationToken.None)) count += page.Count;
            return count;
        }

        (await ReadSongsAsync()).Should().Be(501);
        truncated = true;
        var fetch = ReadSongsAsync;
        (await fetch.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.ServerError);
    }

    [Fact]
    public async Task GetPlaylistsAsync_ReadsEachPlaylistsSongsAndSkipsOneDeletedMeanwhile()
    {
        _handler.SendAsyncFunc = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/Items" => Json(new { Items = new[] { new { Id = "p1", Name = "Road Trip", DateCreated = "2026-05-04T03:02:01Z" }, new { Id = "p2", Name = "Deleted", DateCreated = "2026-05-04T03:02:01Z" } } }),
            "/Playlists/p1/Items" => Json(new { Items = new[] { new { Id = "s2" }, new { Id = "s1" }, new { Id = "s2" } } }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var progress = new List<(int, int)>();
        var playlists = await Client().GetPlaylistsAsync(CancellationToken.None, (index, total) => progress.Add((index, total)));

        progress.Should().Equal((1, 2), (2, 2));

        playlists.Should().ContainSingle();
        playlists[0].Should().BeEquivalentTo(new { RemoteId = "p1", Name = "Road Trip", CreatedUtc = new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc) });
        playlists[0].SongIds.Should().Equal("s2", "s1", "s2");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetPlaylistsAsync_RevalidatesTheTrackOrderAndRefreshesTheName(bool weak)
    {
        var client = Client();
        var revision = 1;
        var calls = 0;
        _handler.SendAsyncFunc = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/Items")
                return Task.FromResult(Json(new { Items = new[] { new { Id = "p1", Name = $"Name {calls}" } } }));

            calls++;
            var tag = new EntityTagHeaderValue($"\"r{revision}\"", weak);
            if (request.Headers.IfNoneMatch.Contains(tag))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            var response = Json(new { Items = new[] { new { Id = "s1" }, new { Id = $"s{revision}" } } });
            response.Headers.ETag = tag;
            return Task.FromResult(response);
        };

        var first = (await client.GetPlaylistsAsync(CancellationToken.None)).Single();
        var same = (await client.GetPlaylistsAsync(CancellationToken.None)).Single();
        revision++;
        var changed = (await client.GetPlaylistsAsync(CancellationToken.None)).Single();
        var refreshed = (await client.GetPlaylistsAsync(CancellationToken.None)).Single();

        first.SongIds.Should().Equal("s1", "s1");
        same.Name.Should().Be("Name 1");
        same.SongIds.Should().BeSameAs(first.SongIds);
        changed.SongIds.Should().Equal("s1", "s2");
        refreshed.SongIds.Should().BeSameAs(changed.SongIds);
        _handler.Requests.Where(request => request.RequestUri!.AbsolutePath == "/Playlists/p1/Items")
            .Select(request => request.Headers.IfNoneMatch.SingleOrDefault()?.Tag).Should().Equal(null, "\"r1\"", "\"r1\"", "\"r2\"");
    }

    [Theory]
    [InlineData("no-store")]
    [InlineData("no-store-304")]
    [InlineData("vary")]
    [InlineData("untagged")]
    [InlineData("deleted")]
    public async Task GetPlaylistsAsync_ForgetsIneligibleTrackLists(string reason)
    {
        var client = Client();
        var call = 0;
        _handler.SendAsyncFunc = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/Items")
                return Task.FromResult(Json(new { Items = new[] { new { Id = "p1" } } }));
            call++;
            if (call == 2 && reason == "deleted") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var response = Json(new { Items = new[] { new { Id = $"s{call}" } } });
            if (call != 2 || reason != "untagged") response.Headers.ETag = new($"\"r{call}\"");
            if (call == 2 && reason == "no-store-304") response.StatusCode = HttpStatusCode.NotModified;
            if (call == 2 && reason.StartsWith("no-store", StringComparison.Ordinal)) response.Headers.CacheControl = new() { NoStore = true };
            if (call == 2 && reason == "vary") response.Headers.Vary.Add("*");
            return Task.FromResult(response);
        };

        await client.GetPlaylistsAsync(CancellationToken.None);
        await client.GetPlaylistsAsync(CancellationToken.None);
        var latest = (await client.GetPlaylistsAsync(CancellationToken.None)).Single();

        latest.SongIds.Should().Equal("s3");
        _handler.Requests[^1].Headers.IfNoneMatch.Should().BeEmpty();
    }

    [Fact]
    public async Task GetPlaylistsAsync_BoundsCachedIdsAcrossPlaylistsWithoutTruncatingTheResult()
    {
        var client = Client();
        var body = JsonSerializer.Serialize(new { Items = Enumerable.Range(0, 10_000).Select(i => new { Id = $"s{i}" }) },
            TestJson.Reflection);
        _handler.SendAsyncFunc = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/Items")
                return Task.FromResult(Json(new { Items = new[] { new { Id = "p1" }, new { Id = "p2" } } }));
            if (request.Headers.IfNoneMatch.Count != 0) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
            response.Headers.ETag = new("\"v1\"");
            return Task.FromResult(response);
        };

        await client.GetPlaylistsAsync(CancellationToken.None);
        var playlists = await client.GetPlaylistsAsync(CancellationToken.None);

        playlists.Should().HaveCount(2);
        playlists.Should().OnlyContain(playlist => playlist.SongIds.Count == 10_000);
        _handler.Requests.Count(request => request.Headers.IfNoneMatch.Count > 0).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetPlaylistsAsync_InterruptedResponseBody_IsUnreachableAndClosed(bool timedOut)
    {
        _httpClient.Timeout = TimeSpan.FromMilliseconds(250);
        var body = new InterruptedBody(timedOut);
        _handler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(body)
        });

        var load = () => Client().GetPlaylistsAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        (await load.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.Unreachable);
        body.CanRead.Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"Items":[],"TotalRecordCount":1}""", null)]
    [InlineData("""{"Items":[{"Id":"p1"}]}""", """{"Items":[],"TotalRecordCount":1}""")]
    [InlineData("""{"Items":[{"Id":"p1"}]}""", """{"Items":[{}]}""")]
    public async Task GetPlaylistsAsync_RejectsIncompleteListings(string listed, string? details)
    {
        _handler.RespondSequence((HttpStatusCode.OK, listed));
        if (details is not null) _handler.RespondSequence((HttpStatusCode.OK, details));

        var fetch = () => Client().GetPlaylistsAsync(CancellationToken.None);
        (await fetch.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.ServerError);
    }

    [Fact]
    public async Task SetFavoriteAsync_SkipsSongsDeletedFromTheServer()
    {
        _handler.SendAsyncFunc = (request, _) => Task.FromResult(new HttpResponseMessage(
            request.RequestUri!.AbsolutePath.EndsWith("gone", StringComparison.Ordinal) ? HttpStatusCode.NotFound : HttpStatusCode.OK));

        await Client().SetFavoriteAsync(["gone", "song-1"], false, CancellationToken.None);

        _handler.Requests.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, MusicServerError.SignInFailed)]
    [InlineData(HttpStatusCode.NotFound, MusicServerError.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError, MusicServerError.ServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable, MusicServerError.Unreachable)]
    public async Task ReportPlayedAsync_SaysWhyTheServerRefused(HttpStatusCode status, MusicServerError expected)
    {
        _handler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(status));

        var report = () => Client().ReportPlayedAsync("song-1", new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc),
            CancellationToken.None);

        (await report.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(expected);
    }

    [Fact]
    public async Task GetLyricsAsync_TimedLyrics_BecomeLrcFromTheirTicks()
    {
        _handler.Respond(HttpStatusCode.OK, new
        {
            Lyrics = new[] { new { Text = "Salt on the window", Start = 10_000_000L }, new { Text = "Ropes in the harbor", Start = 55_000_000L } }
        });

        var lyrics = await Client().GetLyricsAsync("song-1", CancellationToken.None);

        lyrics!.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Should().Equal("[00:01.000]Salt on the window", "[00:05.500]Ropes in the harbor");
    }

    [Fact]
    public async Task GetLyricsAsync_UntimedLyrics_StayPlainText()
    {
        _handler.Respond(HttpStatusCode.OK, new
        {
            Lyrics = new[] { new { Text = "Gulls over the pier" }, new { Text = "Calling the morning in" }, new { Text = "" } }
        });

        var lyrics = await Client().GetLyricsAsync("song-1", CancellationToken.None);

        lyrics.Should().Be("Gulls over the pier\nCalling the morning in");
    }

    [Fact]
    public async Task GetLyricsAsync_SongWithoutLyrics_ReturnsNull()
    {
        _handler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        (await Client().GetLyricsAsync("song-1", CancellationToken.None)).Should().BeNull();
    }

    private JellyfinClient Client() => new(_httpClient, BaseUrl, "user-1", "token-1", Identity);

    private sealed class InterruptedBody(bool timedOut) : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!timedOut) throw new IOException("Connection closed during download.");
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private void RouteServer(string version, bool hasMusicLibrary)
    {
        _handler.SendAsyncFunc = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/System/Info/Public" => Json(new { ServerName = "Living Room", Version = version, Id = "server-1" }),
            "/Users/AuthenticateByName" => Json(new { AccessToken = "token-1", User = new { Id = "user-1", Name = "alex" } }),
            "/UserViews" => Json(new { Items = new[] { new { Id = "lib", CollectionType = hasMusicLibrary ? "music" : "movies" } } }),
            "/Sessions/Logout" => new HttpResponseMessage(HttpStatusCode.NoContent),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
    }

    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body, TestJson.Reflection), Encoding.UTF8, "application/json") };
}
