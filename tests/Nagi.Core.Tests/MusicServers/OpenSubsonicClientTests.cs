using Nagi.Core.Model;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using AwesomeAssertions;
using Nagi.Core.MusicServers;
using Nagi.Core.Tests.Utils;
using Xunit;

namespace Nagi.Core.Tests.MusicServers;

public class OpenSubsonicClientTests : IDisposable
{
    private const string BaseUrl = "https://music.example.com";
    private readonly TestHttpMessageHandler _handler = new();
    private readonly HttpClient _httpClient;

    public OpenSubsonicClientTests()
    {
        _httpClient = new HttpClient(_handler);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _handler.Dispose();
    }

    [Theory]
    [InlineData("music.example.com", "https://music.example.com")]
    [InlineData("http://192.168.1.20:4533/", "http://192.168.1.20:4533")]
    [InlineData("HTTPS://Music.Example.com/navidrome/rest", "https://music.example.com/navidrome")]
    public void NormalizeAddress_MeansHttpsUnlessToldAndDropsThePastedApiPath(string address, string expected)
    {
        new OpenSubsonicConnector("Nagi").NormalizeAddress(address).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://alex:secret@music.example.com")]
    [InlineData("https://music.example.com/?u=alex")]
    [InlineData("ftp://music.example.com")]
    [InlineData("not a server")]
    public void NormalizeAddress_RejectsAddressesThatCantBeAServer(string address)
    {
        var normalize = () => new OpenSubsonicConnector("Nagi").NormalizeAddress(address);

        normalize.Should().Throw<MusicServerException>().Which.Error.Should().Be(MusicServerError.InvalidAddress);
    }

    [Fact]
    public async Task SignInAsync_SignsInWithASaltedTokenRatherThanThePassword()
    {
        _handler.RespondSequence((HttpStatusCode.OK, Response(new { status = "ok", type = "navidrome", openSubsonic = true })));

        var signIn = await SignInAsync("alex", "secret", false);

        signIn.ServerName.Should().Be("Navidrome");
        signIn.UserName.Should().Be("alex");
        var query = HttpUtility.ParseQueryString(_handler.Requests.Single().RequestUri!.Query);
        query["p"].Should().BeNull();
        query["apiKey"].Should().BeNull();
        query["u"].Should().Be("alex");
        query["t"].Should().Be(Md5Hex("secret" + query["s"]));
    }

    [Fact]
    public async Task SignInAsync_WithAnApiKey_SendsOnlyTheKeyAndLearnsTheUserName()
    {
        _handler.RespondSequence(
            (HttpStatusCode.OK, Response(new { status = "ok", type = "lms", openSubsonic = true })),
            (HttpStatusCode.OK, Response(new { status = "ok", openSubsonic = true, tokenInfo = new { username = "alex" } })));

        var signIn = await SignInAsync("", "key-123", true);

        signIn.UserName.Should().Be("alex");
        _handler.Requests.Select(r => HttpUtility.ParseQueryString(r.RequestUri!.Query)).Should().OnlyContain(q =>
            q["apiKey"] == "key-123" && q["u"] == null && q["t"] == null && q["s"] == null && q["p"] == null);
    }

    [Theory]
    [InlineData(HttpRequestError.SecureConnectionError, MusicServerError.SecureConnectionFailed)]
    [InlineData(HttpRequestError.ConnectionError, MusicServerError.Unreachable)]
    public async Task SignInAsync_FailedHttpsHandshake_IsToldApartFromAnUnreachableServer(HttpRequestError failure,
        MusicServerError expected)
    {
        _handler.SendAsyncFunc = (_, _) => throw new HttpRequestException(failure, "The connection failed.");

        var connect = () => SignInAsync("alex", "secret", false);

        (await connect.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(expected);
    }

    [Fact]
    public async Task ReportPlayedAsync_TimingOut_IsUnreachableUnlikeCancelling()
    {
        _handler.SendAsyncFunc = (_, _) => throw new TaskCanceledException();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var timedOut = () => Client().ReportPlayedAsync("s1", DateTime.UtcNow, CancellationToken.None);
        var cancelled = () => Client().ReportPlayedAsync("s1", DateTime.UtcNow, cancellation.Token);

        (await timedOut.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.Unreachable);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task SignInAsync_RejectsASubsonicServerWithoutOpenSubsonic()
    {
        _handler.RespondSequence((HttpStatusCode.OK, Response(new { status = "ok", type = "subsonic", openSubsonic = false })));

        var connect = () => SignInAsync("alex", "secret", false);

        (await connect.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.UnsupportedServer);
    }

    [Theory]
    [InlineData(40, MusicServerError.SignInFailed)]
    [InlineData(44, MusicServerError.SignInFailed)]
    [InlineData(41, MusicServerError.SignInMethodUnsupported)]
    [InlineData(42, MusicServerError.SignInMethodUnsupported)]
    public async Task SignInAsync_TellsAWrongSignInFromOneTheServerDoesNotTake(int code, MusicServerError expected)
    {
        _handler.RespondSequence((HttpStatusCode.OK, Response(new
        {
            status = "failed",
            openSubsonic = true,
            error = new { code, message = "Rejected" }
        })));

        var connect = () => SignInAsync("alex", "secret", false);

        (await connect.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(expected);
    }

    [Fact]
    public async Task GetSongsAsync_PagesThroughEverySongAndMapsOpenSubsonicFields()
    {
        var firstPage = Enumerable.Range(0, 500).Select(i => (object)new { id = $"s{i}", title = $"Song {i}" }).ToList();
        firstPage[0] = new
        {
            id = "s0",
            title = "Glass Harbor",
            suffix = "m4a",
            album = "Low Tide",
            artist = "A & B",
            artists = new[] { new { id = "ar1", name = "A" }, new { id = "ar2", name = "B" } },
            albumArtists = new[] { new { id = "ar1", name = "A" } },
            genres = new[] { new { name = "Dream Pop" }, new { name = "Shoegaze" } },
            track = 3,
            discNumber = 1,
            year = 2021,
            duration = 245,
            displayComposer = "Ada Brook",
            contributors = new[]
            {
                new { role = "composer", artist = new { id = "ar3", name = "Ada Brook" } },
                new { role = "conductor", artist = new { id = "ar4", name = "Lena Hart" } }
            },
            groupings = new[] { "Harbor Suite" },
            replayGain = new { trackGain = -7.5, trackPeak = 0.98 },
            coverArt = "al-1",
            starred = "2026-05-01T10:00:00Z",
            playCount = 12,
            played = "2026-10-01T09:30:00Z",
            created = "2024-01-02T03:04:05Z"
        };
        _handler.RespondSequence(
            (HttpStatusCode.OK, Response(new { status = "ok", openSubsonic = true, searchResult3 = new { song = firstPage } })),
            (HttpStatusCode.OK, Response(new
            {
                status = "ok",
                openSubsonic = true,
                searchResult3 = new
                {
                    song = new object[]
                    {
                        new { id = "legacy", title = "Old Tags", artist = "Solo", artists = Array.Empty<object>() },
                        new
                        {
                            id = "partial", artist = "Solo", artists = new[] { new { name = " " } },
                            genre = "Rock", genres = new[] { new { name = "" }, new { name = " " } },
                            albumArtists = new[] { new { name = "A" }, new { name = "" }, new { name = "B" } }
                        },
                        new { id = "clip", title = "Video", isVideo = true }
                    }
                }
            })));

        var songs = new List<ServerSongMetadata>();
        await foreach (var page in Client().GetSongsAsync(CancellationToken.None)) songs.AddRange(page);

        songs.Should().HaveCount(502, "videos are not songs");
        _handler.Requests.Select(r => HttpUtility.ParseQueryString(r.RequestUri!.Query)["songOffset"]).Should().Equal("0", "500");

        var song = songs[0];
        song.RemoteId.Should().Be("s0");
        song.FileExtension.Should().Be("m4a");
        song.Artists.Should().Equal("A", "B");
        song.AlbumArtists.Should().Equal("A");
        song.Genres.Should().Equal("Dream Pop", "Shoegaze");
        song.Composer.Should().Be("Ada Brook");
        song.Conductor.Should().Be("Lena Hart");
        song.Grouping.Should().Be("Harbor Suite");
        song.Duration.Should().Be(TimeSpan.FromSeconds(245));
        song.ReplayGainTrackGain.Should().Be(-7.5);
        song.ReplayGainTrackPeak.Should().Be(0.98);
        song.CoverArtId.Should().Be("al-1");
        song.IsFavorite.Should().BeTrue();
        song.PlayCount.Should().Be(12);
        song.LastPlayedUtc.Should().Be(new DateTime(2026, 10, 1, 9, 30, 0, DateTimeKind.Utc));
        song.AddedUtc.Should().Be(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        songs[1].IsFavorite.Should().BeFalse();
        songs.Single(s => s.RemoteId == "legacy").Artists.Should().Equal("Solo");
        var partial = songs.Single(s => s.RemoteId == "partial");
        partial.Artists.Should().Equal("Solo");
        partial.AlbumArtists.Should().Equal("A", "B");
        partial.Genres.Should().Equal("Rock");
    }

    [Fact]
    public async Task GetSongsAsync_RevalidatesEachOffsetBeforeFilteringVideosAndKeepsTheLastCompletedListing()
    {
        var client = Client();
        var revision = 1;
        _handler.SendAsyncFunc = (request, _) =>
        {
            var offset = HttpUtility.ParseQueryString(request.RequestUri!.Query)["songOffset"];
            var tag = $"\"{offset}-{revision}\"";
            if (request.Headers.IfNoneMatch.SingleOrDefault()?.Tag == tag)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            var count = offset == "0" ? 500 : 1;
            var songs = Enumerable.Range(0, count).Select(i => new { id = $"{offset}-{i}", isVideo = i != 0 });
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Response(new { status = "ok", searchResult3 = new { song = songs } }),
                    Encoding.UTF8, "application/json")
            };
            response.Headers.ETag = new(tag);
            return Task.FromResult(response);
        };

        await CheckSongsAsync();
        revision = 2;
        await foreach (var page in client.GetSongsAsync(CancellationToken.None))
        {
            page.Should().ContainSingle();
            break;
        }

        revision = 1;
        await CheckSongsAsync();
        _handler.Requests.Select(request => request.Headers.IfNoneMatch.SingleOrDefault()?.Tag)
            .Should().Equal(null, null, "\"0-1\"", "\"0-1\"", "\"500-1\"");

        async Task CheckSongsAsync()
        {
            var ids = new List<string>();
            await foreach (var page in client.GetSongsAsync(CancellationToken.None))
                ids.AddRange(page.Select(song => song.RemoteId));
            ids.Should().Equal("0-0", "500-0");
        }
    }

    [Fact]
    public async Task GetPlaylistsAsync_ReadsEachPlaylistsSongsAndSkipsOneDeletedMeanwhile()
    {
        _handler.RespondSequence(
            (HttpStatusCode.OK, Response(new
            {
                status = "ok",
                openSubsonic = true,
                playlists = new { playlist = new[] { new { id = "p1", name = "Road Trip" }, new { id = "p2", name = "Deleted" } } }
            })),
            (HttpStatusCode.OK, Response(new
            {
                status = "ok",
                openSubsonic = true,
                playlist = new { id = "p1", name = "Road Trip", created = "2026-05-03T20:02:01-07:00", entry = new[] { new { id = "s2" }, new { id = "s1" }, new { id = "s2" } } }
            })),
            (HttpStatusCode.OK, Response(new { status = "failed", openSubsonic = true, error = new { code = 70, message = "not found" } })));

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
    public async Task GetPlaylistsAsync_ReusesOnlyRevalidatedDetailsAndDropsDeletedEntries(bool usesApiKey)
    {
        var client = new OpenSubsonicClient(_httpClient, BaseUrl, "alex", "secret", usesApiKey, "Nagi");
        var revision = 1;
        _handler.SendAsyncFunc = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/getPlaylists.view", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(new
                {
                    status = "ok",
                    playlists = new { playlist = new[] { new { id = "p1" } } }
                }));

            if (revision == 3) return Task.FromResult(JsonResponse(new { status = "failed", error = new { code = 70 } }));
            var tag = new System.Net.Http.Headers.EntityTagHeaderValue($"\"r{revision}\"");
            if (request.Headers.IfNoneMatch.Contains(tag))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));

            var ids = revision == 1 ? new[] { "a", "b", "a" } : ["b", "a", "a"];
            var response = JsonResponse(new
            {
                status = "ok",
                playlist = new { id = "p1", name = $"Playlist {revision}", entry = ids.Select(id => new { id }) }
            });
            response.Headers.ETag = tag;
            if (revision == 4) response.Headers.CacheControl = new() { NoStore = true };
            return Task.FromResult(response);
        };

        foreach (var current in new[] { 1, 1, 2, 3, 4, 4 })
        {
            revision = current;
            var playlists = await client.GetPlaylistsAsync(CancellationToken.None);
            if (revision == 3)
            {
                playlists.Should().BeEmpty();
                continue;
            }

            var playlist = playlists.Should().ContainSingle().Which;
            playlist.Name.Should().Be($"Playlist {revision}");
            playlist.SongIds.Should().Equal(revision == 1 ? new[] { "a", "b", "a" } : ["b", "a", "a"]);
        }

        _handler.Requests.Where(request => request.RequestUri!.AbsolutePath.EndsWith("/getPlaylist.view", StringComparison.Ordinal))
            .Select(request => request.Headers.IfNoneMatch.SingleOrDefault()?.Tag)
            .Should().Equal(null, "\"r1\"", "\"r1\"", "\"r2\"", null, null);

        static HttpResponseMessage JsonResponse(object body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(Response(body), Encoding.UTF8, "application/json")
        };
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"subsonic-response":{"status":"ok"}}""")]
    [InlineData("""{"subsonic-response":{"status":"ok","playlist":{"id":"p1","songCount":2,"entry":[{"id":"s1"}]}}}""")]
    [InlineData("""{"subsonic-response":{"status":"ok","playlist":{"id":"p2","entry":[]}}}""")]
    public async Task GetPlaylistsAsync_RejectsIncompleteListings(string? details)
    {
        var listed = details is null
            ? Response(new { status = "ok" })
            : Response(new { status = "ok", playlists = new { playlist = new[] { new { id = "p1" } } } });
        _handler.RespondSequence((HttpStatusCode.OK, listed));
        if (details is not null) _handler.RespondSequence((HttpStatusCode.OK, details));

        var fetch = () => Client().GetPlaylistsAsync(CancellationToken.None);
        (await fetch.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.ServerError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetPlaylistsAsync_RejectsFewerEntriesThanTheSummaryReports(bool revalidated)
    {
        var client = Client();
        static string Listing(int songCount) =>
            Response(new { status = "ok", playlists = new { playlist = new[] { new { id = "p1", songCount } } } });

        var details = Response(new { status = "ok", playlist = new { id = "p1", entry = new[] { new { id = "s1" } } } });
        if (revalidated)
        {
            _handler.RespondSequence((HttpStatusCode.OK, Listing(1)));
            _handler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(details),
                Headers = { ETag = new("\"v1\"") }
            });
            await client.GetPlaylistsAsync(CancellationToken.None);
        }

        _handler.RespondSequence((HttpStatusCode.OK, Listing(2)),
            revalidated ? (HttpStatusCode.NotModified, "") : (HttpStatusCode.OK, details));
        var fetch = () => client.GetPlaylistsAsync(CancellationToken.None);
        (await fetch.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.ServerError);
    }

    [Fact]
    public async Task GetCoverArtAsync_MissingImage_ReturnsNull()
    {
        _handler.RespondSequence((HttpStatusCode.OK, Response(new
        {
            status = "failed",
            openSubsonic = true,
            error = new { code = 70, message = "Artwork not found" }
        })));

        var image = await Client().GetCoverArtAsync("al-404", CancellationToken.None);

        image.Should().BeNull();
    }

    [Fact]
    public async Task GetCoverArtAsync_RejectedSignIn_FailsInsteadOfReportingNoImage()
    {
        _handler.RespondSequence((HttpStatusCode.OK, Response(new
        {
            status = "failed",
            openSubsonic = true,
            error = new { code = 40, message = "Wrong username or password" }
        })));

        var download = () => Client().GetCoverArtAsync("al-1", CancellationToken.None);

        (await download.Should().ThrowAsync<MusicServerException>()).Which.Error.Should().Be(MusicServerError.SignInFailed);
    }

    [Fact]
    public async Task GetLyricsAsync_PrefersTimedLyricsAndShiftsThemByTheirOffset()
    {
        _handler.RespondSequence((HttpStatusCode.OK, Response(new
        {
            status = "ok",
            openSubsonic = true,
            lyricsList = new
            {
                structuredLyrics = new object[]
                {
                    new { synced = false, line = new[] { new { value = "Salt on the window" } } },
                    new
                    {
                        synced = true,
                        offset = 500,
                        line = new[] { new { start = 1500, value = "Salt on the window" }, new { start = 6000, value = "Ropes in the harbor" } }
                    }
                }
            }
        })));

        var lyrics = await Client().GetLyricsAsync("s1", CancellationToken.None);

        lyrics!.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Should().Equal("[00:01.000]Salt on the window", "[00:05.500]Ropes in the harbor");
    }

    [Fact]
    public async Task GetLyricsAsync_SongWithoutLyrics_ReturnsNull()
    {
        _handler.RespondSequence((HttpStatusCode.OK, Response(new { status = "ok", openSubsonic = true, lyricsList = new { } })));

        (await Client().GetLyricsAsync("s1", CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public void GetStreamUri_StreamsTheOriginalFileWithTokenSignIn()
    {
        var query = HttpUtility.ParseQueryString(Client().GetStreamUri("s1").Query);
        query["id"].Should().Be("s1");
        query["format"].Should().Be("raw");
        query["p"].Should().BeNull();
        query["t"].Should().Be(Md5Hex("secret" + query["s"]));
    }

    private OpenSubsonicClient Client() => new(_httpClient, BaseUrl, "alex", "secret", false, "Nagi");

    private Task<ServerSignIn> SignInAsync(string userName, string secret, bool usesApiKey) =>
        new OpenSubsonicConnector("Nagi").SignInAsync(_httpClient,
            new MusicServer { BaseUrl = BaseUrl, UserName = userName, UsesApiKey = usesApiKey }, secret);

    private static string Response(object body) =>
        JsonSerializer.Serialize(new Dictionary<string, object> { ["subsonic-response"] = body }, TestJson.Reflection);

    [SuppressMessage("Security", "CA5351", Justification = "Mirrors the protocol's MD5 token.")]
    private static string Md5Hex(string value) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(value)));
}
