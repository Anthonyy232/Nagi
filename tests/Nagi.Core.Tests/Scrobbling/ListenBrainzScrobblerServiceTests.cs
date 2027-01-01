using Nagi.Core.Model;
using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.OnlineProviders;
using Nagi.Core.OnlineProviders.Pipelines;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Scrobbling;

public class ListenBrainzScrobblerServiceTests : IDisposable
{
    private const string Token = "tok-abc";
    private readonly DbContextFactoryTestHelper _dbHelper;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TestHttpMessageHandler _httpMessageHandler;
    private readonly ILogger<ListenBrainzScrobblerService> _logger;
    private readonly ICredentialLockerService _credentials;
    private readonly SettingsService _settingsService;

    private string? _capturedRequestBody;

    private readonly ProviderPipelineProvider _pipelines;

    public ListenBrainzScrobblerServiceTests()
    {
        _credentials = TestSettings.CredentialLocker("ListenBrainz");
        _settingsService = TestSettings.Create();
        _httpMessageHandler = new TestHttpMessageHandler();
        _httpClientFactory = _httpMessageHandler.CreateFactory();
        _logger = Substitute.For<ILogger<ListenBrainzScrobblerService>>();
        _dbHelper = new DbContextFactoryTestHelper();

        TestSettings.ListenBrainzAccount(_settingsService, _credentials, new FakeTimeProvider()).Connect(Token);
        _settingsService.Set(ScrobblingSettings.ListenBrainzNowPlaying, true);
        _settingsService.Set(ScrobblingSettings.ListenBrainzScrobbling, true);

        _pipelines = TestProviderPipeline.Build(ServiceProviderIds.ListenBrainz);
    }

    public void Dispose()
    {
        _pipelines.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _httpMessageHandler.Dispose();
        _dbHelper.Dispose();
    }

    private ListenBrainzScrobblerService CreateService()
    {
        return new ListenBrainzScrobblerService(
            _httpClientFactory,
            _pipelines,
            _dbHelper.ContextFactory,
            _settingsService,
            TestSettings.ListenBrainzAccount(_settingsService, _credentials),
            new AppIdentity("Nagi", "2.3.0"),
            _logger);
    }

    [Fact]
    public async Task SubmitPendingAsync_SendsMusicBrainzIdsAndClientDetails()
    {
        SetupHttpResponse(HttpStatusCode.OK, "{\"status\":\"ok\"}");
        var song = CreateTestSong();
        song.MusicBrainzTrackId = "33333333-3333-3333-3333-333333333333";
        song.MusicBrainzReleaseId = "44444444-4444-4444-4444-444444444444";
        song.TrackNumber = 4;

        await SubmitAsync(song, DateTime.UtcNow);

        var info = JsonSerializer.Deserialize<ListenBrainzSubmitPayload>(_capturedRequestBody!, TestJson.Reflection)!
            .Payload[0].TrackMetadata.AdditionalInfo;
        info.Should().BeEquivalentTo(new ListenBrainzAdditionalInfo
        {
            RecordingMbid = "33333333-3333-3333-3333-333333333333",
            ReleaseMbid = "44444444-4444-4444-4444-444444444444",
            TrackNumber = 4,
            DurationMs = 180_000,
            MediaPlayer = "Nagi",
            SubmissionClient = "Nagi",
            SubmissionClientVersion = "2.3.0"
        });
        _capturedRequestBody.Should().NotContain("release_group_mbid");
    }

    [Fact]
    public async Task SubmitPendingAsync_OneListen_PostsCorrectJsonAndAuthHeader()
    {
        SetupHttpResponse(HttpStatusCode.OK, "{\"status\":\"ok\"}");
        var started = new DateTime(2026, 4, 22, 12, 0, 0, DateTimeKind.Unspecified);

        await SubmitAsync(CreateTestSong(), started);

        _httpMessageHandler.Requests.Should().HaveCount(1);
        var req = _httpMessageHandler.Requests[0];
        req.Method.Should().Be(HttpMethod.Post);
        req.RequestUri!.ToString().Should().Be("https://api.listenbrainz.org/1/submit-listens");
        req.Headers.Authorization.Should().NotBeNull();
        req.Headers.Authorization!.Scheme.Should().Be("Token");
        req.Headers.Authorization.Parameter.Should().Be(Token);

        _capturedRequestBody.Should().NotBeNull();
        var body = JsonElement.Parse(_capturedRequestBody!);
        body.GetProperty("listen_type").GetString().Should().Be("single");
        var listen = body.GetProperty("payload").EnumerateArray().Single();
        listen.GetProperty("listened_at").GetInt64().Should().Be(1776859200L);
        var metadata = listen.GetProperty("track_metadata");
        metadata.GetProperty("artist_name").GetString().Should().Be("Test Artist");
        metadata.GetProperty("track_name").GetString().Should().Be("Test Title");
        metadata.GetProperty("release_name").GetString().Should().Be("Test Album");
    }

    [Fact]
    public async Task UpdateNowPlayingAsync_WithoutAToken_IsOffRatherThanAFailure()
    {
        _credentials.RemoveCredential("ListenBrainz");

        await CreateService().UpdateNowPlayingAsync(CreateTestSong());

        _httpMessageHandler.Requests.Should().BeEmpty();
        _logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(call => (LogLevel)call.GetArguments()[0]!).Should().NotContain(level => level >= LogLevel.Warning);
    }

    [Fact]
    public async Task UpdateNowPlayingAsync_DisconnectingWhileRateLimitedPreventsDispatch()
    {
        var service = CreateService();
        var account = TestSettings.ListenBrainzAccount(_settingsService, _credentials);

        await TestProviderPipeline.RunWhileQueuedAsync(_pipelines, ServiceProviderIds.ListenBrainz,
            () => service.UpdateNowPlayingAsync(CreateTestSong()), account.Disconnect);

        _httpMessageHandler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateNowPlayingAsync_UsesPlayingNowListenTypeAndOmitsListenedAt()
    {
        SetupHttpResponse(HttpStatusCode.OK, "{\"status\":\"ok\"}");

        await CreateService().UpdateNowPlayingAsync(CreateTestSong());

        _capturedRequestBody.Should().NotBeNull();
        var body = JsonSerializer.Deserialize<ListenBrainzSubmitPayload>(_capturedRequestBody!, TestJson.Reflection);
        body!.ListenType.Should().Be("playing_now");
        body.Payload[0].ListenedAt.Should().BeNull();
        _capturedRequestBody.Should().NotContain("listened_at");
    }

    [Fact]
    public async Task SubmitPendingAsync_ListenWithoutATitle_IsDroppedWithoutHttpCall()
    {
        var artist = new Artist { Name = "Some Artist" };
        var song = new Song { Title = string.Empty };
        song.SongArtists.Add(new SongArtist { Artist = artist, Order = 0 });
        song.SyncDenormalizedFields();

        await SubmitAsync(song, DateTime.UtcNow);

        _httpMessageHandler.Requests.Should().BeEmpty();
        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.SingleAsync()).IsSubmittedToListenBrainz.Should().BeTrue();
    }

    [Theory]
    [InlineData("https://LB.example.com:443/music/", "https://lb.example.com/music/1/submit-listens")]
    [InlineData("http://localhost:8100/", "http://localhost:8100/1/submit-listens")]
    public async Task SubmitPendingAsync_UsesTheConnectedCustomServer(string serverUrl, string expected)
    {
        var account = TestSettings.ListenBrainzAccount(_settingsService, _credentials, new FakeTimeProvider());
        account.Connect(Token, serverUrl).Should().BeTrue();
        SetupHttpResponse(HttpStatusCode.OK, "{\"status\":\"ok\"}");

        await SubmitAsync(CreateTestSong(), DateTime.UtcNow);

        _httpMessageHandler.Requests.Should().ContainSingle().Which.RequestUri!.ToString().Should().Be(expected);
    }

    [Theory]
    [InlineData("https://other.example.test")]
    [InlineData("https://api.listenbrainz.org:8443")]
    [InlineData("https://api.listenbrainz.org/other")]
    [InlineData("http://lb.example.test")]
    [InlineData("invalid")]
    public async Task ChangedOrInvalidDestinationBlocksAnnouncementsAndPendingListensAfterImport(string serverUrl)
    {
        var running = CreateService();
        await SeedPendingListensAsync((1, DateTime.UtcNow));
        var restored = TestSettings.Create();
        restored.PrepareImport(_settingsService.Export())();
        restored.Set(ScrobblingSettings.ListenBrainzServerUrl, serverUrl);
        _settingsService.PrepareImport(restored.Export())();

        await running.UpdateNowPlayingAsync(CreateTestSong());
        await CreateService().SubmitPendingAsync(CancellationToken.None);

        _httpMessageHandler.Requests.Should().BeEmpty();
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.ListenHistory.SingleAsync()).IsSubmittedToListenBrainz.Should().BeFalse();
    }

    [Fact]
    public async Task ReconnectingToAnotherServerOnlySubmitsItsOwnListensEvenAfterRestoringAnOlderCutoff()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 4, 22, 12, 0, 0, TimeSpan.Zero));
        var account = TestSettings.ListenBrainzAccount(_settingsService, _credentials, time);
        var now = time.GetUtcNow().UtcDateTime;
        await SeedPendingListensAsync((1, now.AddMinutes(-1)), (2, now.AddMinutes(1)));
        account.Connect("replacement", "https://example.test/music").Should().BeTrue();
        _settingsService.Set(ScrobblingSettings.ListenBrainzServerUrl, "https://EXAMPLE.test:443/music/");
        _settingsService.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, now.AddDays(-1));
        SetupHttpResponse(HttpStatusCode.OK, "{}");

        await CreateService().SubmitPendingAsync(CancellationToken.None);

        var request = _httpMessageHandler.Requests.Should().ContainSingle().Which;
        request.RequestUri!.AbsoluteUri.Should().Be("https://example.test/music/1/submit-listens");
        request.Headers.Authorization!.Parameter.Should().Be("replacement");
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.ListenHistory.SingleAsync(row => row.IsSubmittedToListenBrainz)).Id.Should().Be(2);
    }

    [Fact]
    public async Task LegacyTokenHasNoKnownDestination()
    {
        _credentials.RetrieveCredential("ListenBrainz").Returns(("token", Token));

        await CreateService().UpdateNowPlayingAsync(CreateTestSong());
        await SubmitAsync(CreateTestSong(), DateTime.UtcNow);

        _httpMessageHandler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateTokenAsync_RejectsRemoteCleartextBeforeSendingTheToken()
    {
        var result = await CreateService().ValidateTokenAsync("new", "http://example.test");

        result.IsValid.Should().BeFalse();
        _httpMessageHandler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateTokenAsync_OnValidResponse_ReturnsUsername()
    {
        SetupHttpResponse(HttpStatusCode.OK, "{\"valid\":true,\"user_name\":\"alice\"}");

        var service = CreateService();
        var result = await service.ValidateTokenAsync("tok-abc", null);

        result.IsValid.Should().BeTrue();
        result.Username.Should().Be("alice");
        result.Error.Should().BeNull();
        _httpMessageHandler.Requests.Should().HaveCount(1);
        _httpMessageHandler.Requests[0].Headers.Authorization!.Scheme.Should().Be("Token");
        _httpMessageHandler.Requests[0].Headers.Authorization!.Parameter.Should().Be("tok-abc");
    }

    [Fact]
    public async Task ValidateTokenAsync_OnInvalidResponse_ReturnsError()
    {
        SetupHttpResponse(HttpStatusCode.OK, "{\"valid\":false,\"message\":\"Token invalid\"}");

        var service = CreateService();
        var result = await service.ValidateTokenAsync("bad", null);

        result.IsValid.Should().BeFalse();
        result.Username.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error.Should().ContainEquivalentOf("invalid");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SubmitPendingAsync_WithoutTheTokenOrScrobbling_SendsNothing(bool hasToken, bool scrobbling)
    {
        if (!hasToken) _credentials.RemoveCredential("ListenBrainz");
        _settingsService.Set(ScrobblingSettings.ListenBrainzScrobbling, scrobbling);
        SetupHttpResponse(HttpStatusCode.OK, "{}");

        await SubmitAsync(CreateTestSong(), DateTime.UtcNow);

        _httpMessageHandler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SubmitPendingAsync_BatchesPendingListensIntoOneRequest()
    {
        SetupHttpResponse(HttpStatusCode.OK, "{\"status\":\"ok\"}");

        await SeedPendingListensAsync((1, DateTime.UtcNow.AddMinutes(-10)), (2, DateTime.UtcNow.AddMinutes(-5)));

        var sut = CreateService();
        await sut.SubmitPendingAsync(CancellationToken.None);

        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.FindAsync(1L))!.IsSubmittedToListenBrainz.Should().BeTrue();
        (await verify.ListenHistory.FindAsync(2L))!.IsSubmittedToListenBrainz.Should().BeTrue();

        _httpMessageHandler.Requests.Should().HaveCount(1);
        _capturedRequestBody.Should().NotBeNull();
        var body = JsonSerializer.Deserialize<ListenBrainzSubmitPayload>(_capturedRequestBody!, TestJson.Reflection);
        body!.ListenType.Should().Be("import");
        body.Payload.Should().HaveCount(2);
    }

    [Fact]
    public async Task SubmitPendingAsync_RetriesOnlyUnacknowledgedBatchesInTimeOrderAfterHistoryChanges()
    {
        var start = new DateTime(2026, 4, 22, 12, 0, 0, DateTimeKind.Utc);
        await SeedPendingListensAsync(Enumerable.Range(1, 205).Select(i => ((long)i, start.AddMinutes(-i))).ToArray());
        var batches = new List<long[]>();
        _httpMessageHandler.SendAsyncFunc = async (request, token) =>
        {
            var json = await request.Content!.ReadAsStringAsync(token);
            var body = JsonSerializer.Deserialize<ListenBrainzSubmitPayload>(json, TestJson.Reflection)!;
            batches.Add(body.Payload.Select(p => p.ListenedAt!.Value).ToArray());
            if (batches.Count == 1)
            {
                await using var context = _dbHelper.ContextFactory.CreateDbContext();
                await context.ListenHistory.Where(lh => lh.Id == 101).ExecuteDeleteAsync(token);
            }
            return new HttpResponseMessage(batches.Count == 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        };
        var service = CreateService();

        await service.SubmitPendingAsync(CancellationToken.None);

        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.CountAsync(lh => lh.IsSubmittedToListenBrainz)).Should().Be(100);
        batches.Should().HaveCount(2);

        await service.SubmitPendingAsync(CancellationToken.None);

        batches.Select(batch => batch.Length).Should().Equal(100, 100, 100, 4);
        batches[2].Should().Equal(batches[1]);
        batches[0].Concat(batches[2]).Concat(batches[3]).Should().Equal(
            Enumerable.Range(1, 205).Reverse().Where(i => i != 101).Select(i => new DateTimeOffset(start.AddMinutes(-i)).ToUnixTimeSeconds()));
        (await verify.ListenHistory.AllAsync(lh => lh.IsSubmittedToListenBrainz)).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubmitPendingAsync_StopsBetweenBatchesWhenDisabledOrDestinationChanges(bool disable)
    {
        var start = DateTime.UtcNow.AddHours(-2);
        await SeedPendingListensAsync(Enumerable.Range(1, 101).Select(i => ((long)i, start)).ToArray());
        _httpMessageHandler.SendAsyncFunc = (_, _) =>
        {
            if (disable) _settingsService.Set(ScrobblingSettings.ListenBrainzScrobbling, false);
            else _settingsService.Set(ScrobblingSettings.ListenBrainzServerUrl, "https://other.example.test");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        };

        await CreateService().SubmitPendingAsync(CancellationToken.None);

        _httpMessageHandler.Requests.Should().ContainSingle();
        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.SingleAsync(lh => !lh.IsSubmittedToListenBrainz)).Id.Should().Be(101);
    }

    [Fact]
    public async Task SubmitPendingAsync_SkipsListensBeforeEnabledSince()
    {
        var cutoff = DateTime.UtcNow;
        _settingsService.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, cutoff);

        await SeedPendingListensAsync((10, cutoff.AddHours(-1)));

        var sut = CreateService();
        await sut.SubmitPendingAsync(CancellationToken.None);

        _httpMessageHandler.Requests.Should().BeEmpty();
        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.FindAsync(10L))!.IsSubmittedToListenBrainz.Should().BeFalse();
    }

    [Fact]
    public async Task SubmitPendingAsync_WithoutACutoff_SendsNothingAndLeavesItUnset()
    {
        _settingsService.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, null);
        await SeedPendingListensAsync((10, DateTime.UtcNow.AddMinutes(-5)));

        await CreateService().SubmitPendingAsync(CancellationToken.None);

        _httpMessageHandler.Requests.Should().BeEmpty();
        _settingsService.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, 1)]
    [InlineData(HttpStatusCode.Unauthorized, 1)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, 2)]
    public async Task SubmitPendingAsync_RecoverableBatchFailurePreservesListensForRetry(HttpStatusCode status, int requests)
    {
        SetupHttpResponse(status, "{}");

        await SeedPendingListensAsync((100, DateTime.UtcNow.AddMinutes(-30)), (101, DateTime.UtcNow.AddMinutes(-20)), (102, DateTime.UtcNow.AddMinutes(-10)));

        var sut = CreateService();
        await sut.SubmitPendingAsync(CancellationToken.None);

        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.FindAsync(100L))!.IsSubmittedToListenBrainz.Should().BeFalse();
        (await verify.ListenHistory.FindAsync(101L))!.IsSubmittedToListenBrainz.Should().BeFalse();
        (await verify.ListenHistory.FindAsync(102L))!.IsSubmittedToListenBrainz.Should().BeFalse();
        _httpMessageHandler.Requests.Should().HaveCount(requests);

        SetupHttpResponse(HttpStatusCode.OK, "{}");
        await sut.SubmitPendingAsync(CancellationToken.None);
        (await verify.ListenHistory.AllAsync(listen => listen.IsSubmittedToListenBrainz)).Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, 1, 21)]
    [InlineData(HttpStatusCode.BadRequest, 8, 21)]
    [InlineData(HttpStatusCode.BadRequest, 100, 103)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, 0, 11)]
    public async Task SubmitPendingAsync_RejectedBatch_RetriesOnlySmallerGroupsInOrder(
        HttpStatusCode reason, int rejectedCount, int maxRequests)
    {
        var start = new DateTime(2026, 4, 22, 12, 0, 0, DateTimeKind.Utc);
        var listens = Enumerable.Range(1, 100).Select(i => (Id: (long)i, Timestamp: start.AddMinutes(i))).ToArray();
        await SeedPendingListensAsync(listens);
        var expected = listens.Select(l => new DateTimeOffset(l.Timestamp).ToUnixTimeSeconds()).ToList();
        var rejected = expected.Skip(rejectedCount == 100 ? 0 : 41).Take(rejectedCount).ToHashSet();
        var accepted = new List<long>();
        _httpMessageHandler.SendAsyncFunc = async (request, token) =>
        {
            var json = await request.Content!.ReadAsStringAsync(token);
            var body = JsonSerializer.Deserialize<ListenBrainzSubmitPayload>(json, TestJson.Reflection)!;
            var times = body.Payload.Select(p => p.ListenedAt!.Value).ToList();
            if (rejectedCount > 0 ? times.Any(rejected.Contains) : times.Count > 10)
                return new HttpResponseMessage(reason);
            accepted.AddRange(times);
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        await CreateService().SubmitPendingAsync(CancellationToken.None);

        accepted.Should().Equal(expected.Where(timestamp => !rejected.Contains(timestamp)));
        _httpMessageHandler.Requests.Count.Should().BeLessThanOrEqualTo(maxRequests);
        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.CountAsync(l => l.IsSubmittedToListenBrainz)).Should().Be(100);
    }

    [Fact]
    public async Task SubmitPendingAsync_WhenScrobblingStopsDuringRejection_DoesNotSendRetries()
    {
        await SeedPendingListensAsync((1, DateTime.UtcNow.AddMinutes(-2)), (2, DateTime.UtcNow.AddMinutes(-1)));
        _httpMessageHandler.SendAsyncFunc = (_, _) =>
        {
            _settingsService.Set(ScrobblingSettings.ListenBrainzScrobbling, false);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        };

        await CreateService().SubmitPendingAsync(CancellationToken.None);

        _httpMessageHandler.Requests.Should().ContainSingle();
        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.AnyAsync(l => l.IsSubmittedToListenBrainz)).Should().BeFalse();
    }

    [Fact]
    public async Task SubmitPendingAsync_RejectedBatch_IsolatesBadListenAndKeepsUnacknowledgedListens()
    {
        _httpMessageHandler.RespondSequence(
            (HttpStatusCode.BadRequest, "{}"),
            (HttpStatusCode.BadRequest, "{}"),
            (HttpStatusCode.OK, "{}"),
            (HttpStatusCode.ServiceUnavailable, "{}"));
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var song = CreateTestSong();
            song.FilePath = "C:/Music/queue.mp3";
            song.Folder = new Folder { Name = "Music", Path = "C:/Music" };
            context.ListenHistory.AddRange(Enumerable.Range(1, 3).Select(id => new ListenHistory
            {
                Id = id,
                Song = song,
                IsEligibleForScrobbling = true,
                ListenTimestampUtc = DateTime.UtcNow.AddMinutes(-10 + id)
            }));
            await context.SaveChangesAsync();
        }
        var service = CreateService();

        await service.SubmitPendingAsync(CancellationToken.None);

        using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.ListenHistory.OrderBy(listen => listen.Id).Select(listen => listen.IsSubmittedToListenBrainz).ToListAsync())
            .Should().Equal(true, true, false);
        _httpMessageHandler.Requests.Should().HaveCount(4);

        SetupHttpResponse(HttpStatusCode.OK, "{}");
        await service.SubmitPendingAsync(CancellationToken.None);

        (await verify.ListenHistory.AllAsync(listen => listen.IsSubmittedToListenBrainz)).Should().BeTrue();
        _httpMessageHandler.Requests.Should().HaveCount(5);
    }

    private async Task SubmitAsync(Song song, DateTime startTime)
    {
        await SeedPendingListensAsync(song, (1, startTime));
        await CreateService().SubmitPendingAsync(CancellationToken.None);
    }

    private Task SeedPendingListensAsync(params (long Id, DateTime Timestamp)[] listens) =>
        SeedPendingListensAsync(CreateTestSong(), listens);

    private async Task SeedPendingListensAsync(Song song, params (long Id, DateTime Timestamp)[] listens)
    {
        using var context = _dbHelper.ContextFactory.CreateDbContext();
        song.FilePath = "C:/Music/song.mp3";
        song.Folder = new Folder { Name = "Music", Path = "C:/Music" };
        context.ListenHistory.AddRange(listens.Select(listen => new ListenHistory
        {
            Id = listen.Id,
            Song = song,
            ListenTimestampUtc = listen.Timestamp,
            IsEligibleForScrobbling = true
        }));
        await context.SaveChangesAsync();
    }

    private void SetupHttpResponse(HttpStatusCode statusCode, string body)
    {
        _httpMessageHandler.SendAsyncFunc = async (req, ct) =>
        {
            if (req.Content is not null)
                _capturedRequestBody = await req.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        };
    }

    private static Song CreateTestSong()
    {
        var artist = new Artist { Name = "Test Artist" };
        var album = new Album { Title = "Test Album" };
        album.AlbumArtists.Add(new AlbumArtist { Artist = artist, Order = 0 });

        var song = new Song
        {
            Title = "Test Title",
            Album = album,
            Duration = TimeSpan.FromSeconds(180)
        };
        song.SongArtists.Add(new SongArtist { Artist = artist, Order = 0 });
        song.SyncDenormalizedFields();
        return song;
    }
}
