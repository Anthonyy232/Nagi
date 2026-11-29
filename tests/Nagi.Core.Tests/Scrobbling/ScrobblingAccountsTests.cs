using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Scrobbling;

public class ScrobblingAccountsTests
{
    private readonly ICredentialLockerService _credentials = Substitute.For<ICredentialLockerService>();
    private readonly ILastFmAuthService _lastFmAuth = Substitute.For<ILastFmAuthService>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
    private readonly SettingsService _settings;
    private readonly ScrobblingAccounts _accounts;

    public ScrobblingAccountsTests()
    {
        _credentials.SaveCredential(default!, default!, default!).ReturnsForAnyArgs(true);
        _settings = TestSettings.Create();
        _lastFmAuth.GetAuthenticationTokenAsync().Returns(("token", "https://last.fm/auth"));
        _lastFmAuth.GetSessionAsync("token").Returns(("user", "session"));
        _accounts = TestSettings.Accounts(_settings, _credentials, _lastFmAuth, _time);
    }

    [Fact]
    public async Task DisconnectLastFm_TurnsSubmissionOffAndDropsThePendingSignIn()
    {
        await _accounts.BeginLastFmSignInAsync();
        await _accounts.FinishLastFmSignInAsync();
        await _accounts.BeginLastFmSignInAsync();

        await _accounts.DisconnectLastFmAsync();

        _credentials.Received(1).RemoveCredential("Nagi/LastFm");
        _settings.Get(ScrobblingSettings.LastFmScrobbling).Should().BeFalse();
        _settings.Get(ScrobblingSettings.LastFmNowPlaying).Should().BeFalse();
        _settings.Get(ScrobblingSettings.LastFmAuthToken).Should().BeNull();
    }

    [Fact]
    public async Task BeginLastFmSignIn_TellsACancelledSignInFromAnUnreachableLastFm()
    {
        var reply = new TaskCompletionSource<(string Token, string AuthUrl)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _lastFmAuth.GetAuthenticationTokenAsync().Returns(reply.Task, Task.FromResult<(string Token, string AuthUrl)?>(null));
        var cancelled = _accounts.BeginLastFmSignInAsync();
        _accounts.CancelLastFmSignIn();
        reply.SetResult(("late", "https://last.fm/auth"));

        (await cancelled).Should().Be(new LastFmSignInStart(null, WasCancelled: true));
        (await _accounts.BeginLastFmSignInAsync()).Should().Be(new LastFmSignInStart(null));
        _settings.Get(ScrobblingSettings.LastFmAuthToken).Should().BeNull();
    }

    [Fact]
    public async Task ListenBrainz_CountsListensFromTheFirstConnectionUntilDisconnected()
    {
        var connected = _time.GetUtcNow().UtcDateTime;
        (await _accounts.ConnectListenBrainzAsync("token")).Should().BeTrue();
        _time.Advance(TimeSpan.FromDays(1));
        (await _accounts.ConnectListenBrainzAsync("new-token")).Should().BeTrue();
        _settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().Be(connected);
        _settings.Set(ScrobblingSettings.ListenBrainzScrobbling, true);

        await _accounts.DisconnectListenBrainzAsync();

        _credentials.Received(1).RemoveCredential("Nagi/ListenBrainz");
        _settings.Get(ScrobblingSettings.ListenBrainzScrobbling).Should().BeFalse();
        _settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
    }

    [Fact]
    public async Task Connect_TokenTheCredentialStoreRefuses_ChangesNoSettings()
    {
        _credentials.SaveCredential(default!, default!, default!).ReturnsForAnyArgs(false);
        var credentialChanges = 0;
        _accounts.CredentialsChanged += _ => credentialChanges++;

        await _accounts.BeginLastFmSignInAsync();
        (await _accounts.FinishLastFmSignInAsync()).Should().Be(LastFmSignInResult.NotSaved);
        (await _accounts.ConnectListenBrainzAsync("token")).Should().BeFalse();

        _settings.Get(ScrobblingSettings.LastFmScrobbling).Should().BeFalse();
        _settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
        credentialChanges.Should().Be(0);
    }
}
