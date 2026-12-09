using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Scrobbling;

public class ListenBrainzAccountTests
{
    private readonly ICredentialLockerService _credentials = Substitute.For<ICredentialLockerService>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
    private readonly SettingsService _settings;
    private readonly ListenBrainzAccount _account;

    public ListenBrainzAccountTests()
    {
        _credentials.SaveCredential(default!, default!, default!).ReturnsForAnyArgs(true);
        _settings = TestSettings.Create();
        _account = TestSettings.ListenBrainzAccount(_settings, _credentials, _time);
    }

    [Fact]
    public void CountsListensFromTheFirstConnectionUntilDisconnected()
    {
        var connected = _time.GetUtcNow().UtcDateTime;
        _account.Connect("token").Should().BeTrue();
        _time.Advance(TimeSpan.FromDays(1));
        _account.Connect("new-token").Should().BeTrue();
        _settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().Be(connected);
        _settings.Set(ScrobblingSettings.ListenBrainzScrobbling, true);
        _settings.Set(ScrobblingSettings.ListenBrainzNowPlaying, true);

        _account.Disconnect();

        _credentials.Received(1).RemoveCredential("Nagi/ListenBrainz");
        _settings.Get(ScrobblingSettings.ListenBrainzScrobbling).Should().BeFalse();
        _settings.Get(ScrobblingSettings.ListenBrainzNowPlaying).Should().BeFalse();
        _settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
    }

    [Fact]
    public void Connect_TokenTheCredentialStoreRefuses_ChangesNoSettings()
    {
        _credentials.SaveCredential(default!, default!, default!).ReturnsForAnyArgs(false);
        var changes = 0;
        _account.Changed += () => changes++;

        _account.Connect("token").Should().BeFalse();

        _settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
        changes.Should().Be(0);
    }
}
