using System.Net;
using System.Web;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Model;
using Nagi.Core.OnlineProviders;
using Nagi.Core.OnlineProviders.Pipelines;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Scrobbling;

public sealed class LastFmTests : IDisposable
{
    private const string Token = "<lfm status='ok'><token>auth-token-123</token></lfm>";
    private const string Session = "<lfm status='ok'><session><name>Listener</name><key>session-key</key></session></lfm>";
    private const string Accepted = "<lfm status='ok'><scrobbles><scrobble><ignoredMessage code='0'/></scrobble></scrobbles></lfm>";
    private readonly DbContextFactoryTestHelper _database = new();
    private readonly ProviderPipelineProvider _pipelines = TestProviderPipeline.Build("lastfm");
    private readonly TestHttpMessageHandler _http = new();
    private readonly FakeTimeProvider _time = new();
    private readonly SettingsService _settings = TestSettings.Create();
    private readonly IApiKeyService _keys = Substitute.For<IApiKeyService>();
    private readonly LastFmAccount _account;
    private readonly LastFmScrobbler _submitter;

    public LastFmTests()
    {
        _keys.GetApiKeyAsync("lastfm", Arg.Any<CancellationToken>()).Returns("test-api-key");
        _keys.GetApiKeyAsync("lastfm-secret", Arg.Any<CancellationToken>()).Returns("test-api-secret");
        var client = new LastFmClient(_http.CreateFactory(), _pipelines, _keys, NullLogger<LastFmClient>.Instance);
        _account = new LastFmAccount(client, TestSettings.CredentialLocker("LastFm"), _settings, _time);
        _submitter = new LastFmScrobbler(client, _account, _settings, _database.ContextFactory,
            NullLogger<LastFmScrobbler>.Instance);
    }

    public void Dispose()
    {
        _pipelines.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
        _database.Dispose();
    }

    [Fact]
    public async Task SignIn_SignsBothCallsAndWaitsForExplicitSharing()
    {
        var page = await SignInAsync();
        page.Should().Be(new Uri("https://www.last.fm/api/auth/?api_key=test-api-key&token=auth-token-123"));
        _http.Requests[0].RequestUri!.Query.Should().Contain("api_sig=050abf1f3226ab7ef429858d6a602d70");
        _http.Requests[1].RequestUri!.Query.Should().Contain("api_sig=245ea1b9f387cc3b8018285f5271b065");
        _account.UserName.Should().Be("Listener");
        _settings.Export().Should().NotContain("session-key");

        await SeedAsync(0);
        await _submitter.UpdateNowPlayingAsync(new Song { Title = "Song", PrimaryArtistName = "Artist" });
        await SubmitAsync();
        _http.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task SignIn_CancelledWhileExchangingTokenDoesNotStoreSession()
    {
        _http.RespondSequence((HttpStatusCode.OK, Token));
        using var cancellation = new CancellationTokenSource();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exchanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.SendAsyncFunc = (_, _) =>
        {
            exchanging.SetResult();
            return response.Task;
        };

        var signingIn = _account.SignInAsync(_ => Task.FromResult(true), cancellation.Token);
        await exchanging.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        response.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Session) });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signingIn);
        _account.UserName.Should().BeNull();
    }

    [Fact]
    public async Task SignIn_RefreshesRejectedKeyAndSecretOnce()
    {
        _keys.RefreshApiKeyAsync("lastfm").Returns("replaced");
        _keys.RefreshApiKeyAsync("lastfm-secret").Returns("replaced-secret");
        _http.RespondSequence((HttpStatusCode.Forbidden, "<lfm status='failed'><error code='10'/></lfm>"),
            (HttpStatusCode.OK, Token));

        Uri? page = null;
        await _account.SignInAsync(uri =>
        {
            page = uri;
            return Task.FromResult(false);
        }, CancellationToken.None);
        page!.Query.Should().Contain("api_key=replaced");
        var retry = HttpUtility.ParseQueryString(_http.Requests[1].RequestUri!.Query);
        retry["api_key"].Should().Be("replaced");
        retry["api_sig"].Should().Be("3959cb8a5f82a4362d4811616c31e6d7");
    }

    [Fact]
    public async Task NowPlaying_IsIndependentOfScrobblingAndStopsOnDisconnect()
    {
        await SignInAsync();
        _settings.Set(ScrobblingSettings.LastFmNowPlaying, true);
        var forms = CaptureSubmissions();
        var song = new Song { Title = "A + B", PrimaryArtistName = "Björk" };
        await _submitter.UpdateNowPlayingAsync(song);
        _account.Disconnect();
        await _submitter.UpdateNowPlayingAsync(song);

        var form = HttpUtility.ParseQueryString(forms.Should().ContainSingle().Which);
        form["method"].Should().Be("track.updateNowPlaying");
        form["artist"].Should().Be("Björk");
        form["track"].Should().Be("A + B");
        form["timestamp"].Should().BeNull();
        _account.UserName.Should().BeNull();
    }

    [Fact]
    public async Task NowPlaying_OptingOutWhileRateLimitedPreventsDispatch()
    {
        await SignInAsync();
        _settings.Set(ScrobblingSettings.LastFmNowPlaying, true);
        var forms = CaptureSubmissions();
        var song = new Song { Title = "Song", PrimaryArtistName = "Artist" };

        await TestProviderPipeline.RunWhileQueuedAsync(_pipelines, "lastfm",
            () => _submitter.UpdateNowPlayingAsync(song),
            () => _settings.Set(ScrobblingSettings.LastFmNowPlaying, false));

        forms.Should().BeEmpty();
    }

    [Fact]
    public async Task Queue_OnlySendsEligibleListensAfterOptInAndLeavesOtherDestinationsPending()
    {
        await SignInAsync();
        await SeedAsync(0, 1, 2);
        await using var db = _database.ContextFactory.CreateDbContext();
        await db.ListenHistory.Where(l => l.Id == 3).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsEligibleForScrobbling, false));
        _settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, _time.GetUtcNow().UtcDateTime.AddSeconds(1));
        var forms = CaptureSubmissions();
        await SubmitAsync();
        await SubmitAsync();

        var form = HttpUtility.ParseQueryString(forms.Should().ContainSingle().Which);
        form["method"].Should().Be("track.scrobble");
        form["timestamp"].Should().Be("946684801");
        form["sk"].Should().Be("session-key");
        var sent = await db.ListenHistory.SingleAsync(l => l.IsSubmittedToLastFm);
        sent.Id.Should().Be(2);
        sent.IsSubmittedToListenBrainz.Should().BeFalse();
        sent.IsSubmittedToServer.Should().BeFalse();
    }

    [Theory]
    [InlineData("<lfm status='ok'><scrobbles><scrobble><ignoredMessage code='5'/></scrobble></scrobbles></lfm>")]
    [InlineData("<lfm status='ok'/>")]
    [InlineData("bad response")]
    public async Task Queue_RetriesUnacknowledgedListenWithoutReplayingAcceptedOne(string failure)
    {
        await SignInAsync();
        _settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, _time.GetUtcNow().UtcDateTime);
        await SeedAsync(0, 1);
        _http.RespondSequence((HttpStatusCode.OK, Accepted), (HttpStatusCode.OK, failure));

        await SubmitAsync();
        var forms = CaptureSubmissions();
        await SubmitAsync();

        HttpUtility.ParseQueryString(forms.Should().ContainSingle().Which)["timestamp"].Should().Be("946684801");
    }

    [Fact]
    public async Task Queue_AccountSwitchedWhileOfflineDoesNotSendPreviousUsersListens()
    {
        await SignInAsync();
        await SeedAsync(0, 10);
        _account.Disconnect();
        _time.Advance(TimeSpan.FromSeconds(10));
        await SignInAsync();
        _settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, DateTime.UnixEpoch);
        var forms = CaptureSubmissions();

        await SubmitAsync();

        HttpUtility.ParseQueryString(forms.Should().ContainSingle().Which)["timestamp"].Should().Be("946684810");
    }

    [Fact]
    public async Task Queue_DisablingWhileKeysLoadStopsThePendingRequest()
    {
        await SignInAsync();
        await SeedAsync(0);
        _settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, _time.GetUtcNow().UtcDateTime);
        _keys.GetApiKeyAsync("lastfm", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, null);
            return Task.FromResult<string?>("test-api-key");
        });
        var forms = CaptureSubmissions();

        await SubmitAsync();

        forms.Should().BeEmpty();
        await using var db = _database.ContextFactory.CreateDbContext();
        (await db.ListenHistory.SingleAsync()).IsSubmittedToLastFm.Should().BeFalse();
    }

    [Fact]
    public async Task NowPlaying_LateRejectionDoesNotDisconnectANewerSignIn()
    {
        await SignInAsync();
        _settings.Set(ScrobblingSettings.LastFmNowPlaying, true);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.SendAsyncFunc = (_, _) => response.Task;
        var playing = _submitter.UpdateNowPlayingAsync(new Song { Title = "Song", PrimaryArtistName = "Artist" });

        _account.Disconnect();
        _time.Advance(TimeSpan.FromSeconds(1));
        await SignInAsync();
        response.SetResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("<lfm status='failed'><error code='9'/></lfm>")
        });
        await playing;

        _account.UserName.Should().Be("Listener");
    }

    [Fact]
    public async Task Queue_RevokedSessionDisconnectsWithoutAcknowledgingTheListen()
    {
        await SignInAsync();
        await SeedAsync(0);
        _settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, _time.GetUtcNow().UtcDateTime);
        _http.Respond(HttpStatusCode.Forbidden, "<lfm status='failed'><error code='9'/></lfm>");

        await SubmitAsync();

        _account.UserName.Should().BeNull();
        _settings.Get(ScrobblingSettings.LastFmEnabledSinceUtc).Should().BeNull();
        await using var db = _database.ContextFactory.CreateDbContext();
        (await db.ListenHistory.SingleAsync()).IsSubmittedToLastFm.Should().BeFalse();
    }

    [Fact]
    public async Task Queue_SkipsAnInvalidTrackAndContinuesInOrder()
    {
        await SignInAsync();
        await SeedAsync(0, 1);
        _settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, _time.GetUtcNow().UtcDateTime);
        _http.RespondSequence((HttpStatusCode.BadRequest, "<lfm status='failed'><error code='6'/></lfm>"));
        var forms = CaptureSubmissions();

        await SubmitAsync();

        HttpUtility.ParseQueryString(forms.Should().ContainSingle().Which)["timestamp"].Should().Be("946684801");
    }

    private Task SubmitAsync() => _submitter.SubmitPendingAsync(CancellationToken.None);

    private async Task<Uri?> SignInAsync()
    {
        _http.RespondSequence((HttpStatusCode.OK, Token), (HttpStatusCode.OK, Session));
        Uri? page = null;
        var result = await _account.SignInAsync(uri =>
        {
            page = uri;
            return Task.FromResult(true);
        }, CancellationToken.None);
        result.Should().Be(LastFmSignInResult.Connected);
        return page;
    }

    private List<string> CaptureSubmissions()
    {
        var forms = new List<string>();
        _http.SendAsyncFunc = async (request, ct) =>
        {
            forms.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Accepted) };
        };
        return forms;
    }

    private async Task SeedAsync(params int[] seconds)
    {
        await using var db = _database.ContextFactory.CreateDbContext();
        var song = new Song
        {
            Title = "Song",
            PrimaryArtistName = "Artist",
            FilePath = "C:/Music/song.mp3",
            Folder = new Folder { Name = "Music", Path = "C:/Music" }
        };
        db.ListenHistory.AddRange(seconds.Select((offset, i) => new ListenHistory
        {
            Id = i + 1,
            Song = song,
            ListenTimestampUtc = _time.GetUtcNow().UtcDateTime.AddSeconds(offset),
            IsEligibleForScrobbling = true
        }));
        await db.SaveChangesAsync();
    }
}
