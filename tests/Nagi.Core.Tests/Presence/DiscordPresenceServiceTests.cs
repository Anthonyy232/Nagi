using Nagi.Core.Model;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Artwork;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Playback;
using Nagi.Core.Presence;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Presence;

public class DiscordPresenceServiceTests
{
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly IAlbumCoverService _albumCovers = Substitute.For<IAlbumCoverService>();
    private readonly SettingsService _settings = TestSettings.Create();

    public DiscordPresenceServiceTests() => _playback.PlaybackRate.Returns(1.0);

    [Fact]
    public async Task TurningRichPresenceOffAndOn_ReconnectsWithANewClient()
    {
        var configuration = Substitute.For<IConfiguration>();
        configuration["Discord:AppId"].Returns("123456789");
        await using var discord = new FakeDiscord();
        var clients = 0;
        using var service = new DiscordPresenceService(configuration,
            NullLogger<DiscordPresenceService>.Instance, _playback, _albumCovers, _settings, appId =>
            {
                clients++;
                return new DiscordIpcClient(appId, NullLogger.Instance, () => [discord.PipeName]);
            });

        service.Start();
        clients.Should().Be(0);
        VerifyNoPlaybackReads();
        var first = discord.AcceptAsync();
        _settings.Set(PresenceSettings.DiscordRichPresence, true);
        await first;
        _settings.Set(PresenceSettings.DiscordRichPresence, false);
        await discord.WaitForCloseAsync();
        VerifyNoPlaybackReads();
        _playback.CurrentTrack.Returns(new Song { Title = "While disconnected", Duration = TimeSpan.FromMinutes(3) });
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(45));
        var second = discord.AcceptAsync();
        _settings.Set(PresenceSettings.DiscordRichPresence, true);
        await second;

        clients.Should().Be(2);
        var activity = JsonElement.Parse(await discord.ReadActivityAsync());
        activity.GetProperty("details").GetString().Should().Be("While disconnected");
        activity.GetProperty("state").GetString().Should().Contain("0:45");
        service.Stop();
        await discord.WaitForCloseAsync();
        VerifyNoPlaybackReads();

        void VerifyNoPlaybackReads()
        {
            _playback.ClearReceivedCalls();
            _playback.TrackChanged += Raise.Event<Action>();
            _playback.PlaybackStateChanged += Raise.Event<Action>();
            _playback.PositionChanged += Raise.Event<Action>();
            _ = _playback.DidNotReceive().CurrentTrack;
            _ = _playback.DidNotReceive().CurrentPosition;
            _ = _playback.DidNotReceive().Duration;
        }
    }

    [Fact]
    public async Task ClearingTheTrack_ReplacesTheSongWithBrowsingActivity()
    {
        await using var discord = new FakeDiscord();
        using var service = await StartPlayingAsync(discord);

        _playback.CurrentTrack.Returns((Song?)null);
        _playback.TrackChanged += Raise.Event<Action>();

        var activity = JsonElement.Parse(await discord.ReadActivityAsync());
        activity.GetProperty("details").GetString().Should().Be(Nagi.Core.Resources.Strings.Presence_BrowsingLibrary);
    }

    [Fact]
    public async Task Pausing_KeepsTheArtistOnTheStatus()
    {
        await using var discord = new FakeDiscord();
        using var service = await StartPlayingAsync(discord);

        _playback.IsPlaying.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();

        var paused = JsonElement.Parse(await discord.ReadActivityAsync()).GetProperty("state").GetString()!;
        _playback.CurrentTrack!.ArtistName = string.Join(", ", Enumerable.Repeat("Kalimba Orchestra", 12));
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        var longCredit = JsonElement.Parse(await discord.ReadActivityAsync()).GetProperty("state").GetString();

        paused.Should().Contain("Kalimba").And.Contain("3:00");
        longCredit.Should().HaveLength(128).And.StartWith(paused.Replace("Kalimba", "", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PausingAndResuming_UsesThePlayerPositionNotTheLastSample()
    {
        await using var discord = new FakeDiscord();
        using var service = await StartPlayingAsync(discord);
        var position = TimeSpan.FromSeconds(49);
        _playback.CurrentPosition.Returns(position);

        _playback.IsPlaying.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        var paused = JsonElement.Parse(await discord.ReadActivityAsync()).GetProperty("state").GetString();
        _playback.IsPlaying.Returns(true);
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var start = JsonElement.Parse(await discord.ReadActivityAsync())
            .GetProperty("timestamps").GetProperty("start").GetInt64();

        paused.Should().Contain("0:49");
        start.Should().BeInRange(before - (long)position.TotalMilliseconds, after - (long)position.TotalMilliseconds);
    }

    [Fact]
    public async Task Pausing_WhenHiddenWhilePaused_ClearsTheStatusUntilPlaybackResumes()
    {
        await using var discord = new FakeDiscord();
        _settings.Set(PresenceSettings.DiscordHideWhenPaused, true);
        using var service = await StartPlayingAsync(discord);

        _playback.IsPlaying.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        var (_, cleared) = await discord.ReadAsync();
        _playback.IsPlaying.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();

        IsClear(cleared).Should().BeTrue();
        (await discord.ReadActivityAsync()).Should().Contain("Kalimba");
    }

    [Fact]
    public async Task TogglingHideWhilePaused_ClearsAndRestoresThePausedStatus()
    {
        await using var discord = new FakeDiscord();
        using var service = await StartPlayingAsync(discord);
        _playback.IsPlaying.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        var paused = await discord.ReadActivityAsync();

        _settings.Set(PresenceSettings.DiscordHideWhenPaused, true);
        var (_, cleared) = await discord.ReadAsync();
        _settings.Set(PresenceSettings.DiscordHideWhenPaused, false);

        IsClear(cleared).Should().BeTrue();
        (await discord.ReadActivityAsync()).Should().Be(paused);
    }

    [Fact]
    public async Task CustomStatusText_FillsTheSongFieldsAndKeepsTheProgressWhilePaused()
    {
        await using var discord = new FakeDiscord();
        using var service = await StartPlayingAsync(discord);
        _playback.CurrentTrack!.Album = new Album { Title = "Bloom" };

        _settings.Set(PresenceSettings.DiscordDetailsFormat, "{artist} - {title}");
        var details = JsonElement.Parse(await discord.ReadActivityAsync());
        _settings.Set(PresenceSettings.DiscordStateFormat, "from {album}");
        var playing = JsonElement.Parse(await discord.ReadActivityAsync());
        _playback.IsPlaying.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        var paused = JsonElement.Parse(await discord.ReadActivityAsync());

        details.GetProperty("details").GetString().Should().Be("Kalimba - Song");
        playing.GetProperty("details").GetString().Should().Be("Kalimba - Song");
        playing.GetProperty("state").GetString().Should().Be("from Bloom");
        paused.GetProperty("details").GetString().Should().Be("Kalimba - Song");
        paused.GetProperty("state").GetString().Should().Contain("3:00").And.Contain("Kalimba").And.NotContain("Bloom");
    }

    [Fact]
    public async Task CustomStatusText_ExpandsOnlyFieldsInTheFormat()
    {
        await using var discord = new FakeDiscord();
        using var service = await StartPlayingAsync(discord);
        var song = _playback.CurrentTrack!;
        song.Title = "My {artist}";
        song.Album = new Album { ArtistName = "Alice & Bob" };
        song.Genres = [new Genre { Name = "Soul" }, new Genre { Name = "Jazz" }];
        song.Year = 1998;
        song.DiscNumber = 2;
        song.TrackNumber = 7;

        _settings.Set(PresenceSettings.DiscordDetailsFormat, "{disc}.{track} {title} ({year})");
        var details = JsonElement.Parse(await discord.ReadActivityAsync());
        _settings.Set(PresenceSettings.DiscordStateFormat, "{albumArtist} / {genre} / {path}");
        var playing = JsonElement.Parse(await discord.ReadActivityAsync());

        details.GetProperty("details").GetString().Should().Be("2.7 My {artist} (1998)");
        playing.GetProperty("state").GetString().Should().Be("Alice & Bob / Jazz, Soul / {path}");
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("{year}{genre}{track}{disc}{albumArtist}")]
    [InlineData("{album}")]
    [InlineData("{album}!")]
    public async Task CustomStatusText_WhenBlankOrTooShortForDiscord_ShowsTheDefaultText(string format)
    {
        await using var discord = new FakeDiscord();
        using var service = await StartPlayingAsync(discord);
        _settings.Set(PresenceSettings.DiscordDetailsFormat, "{title}!");
        await discord.ReadActivityAsync();

        _settings.Set(PresenceSettings.DiscordDetailsFormat, format);
        _settings.Set(PresenceSettings.DiscordStateFormat, format);
        var activity = JsonElement.Parse(await discord.ReadActivityAsync());

        activity.GetProperty("details").GetString().Should().Be("Song");
        activity.GetProperty("state").GetString().Should()
            .Be(string.Format(Nagi.Core.Resources.Strings.Presence_ByArtist, "Kalimba"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Start_WhenAppIdIsMissing_DoesNotCreateClient(string? appId)
    {
        var configuration = Substitute.For<IConfiguration>();
        configuration["Discord:AppId"].Returns(appId);
        var createClient = Substitute.For<Func<string, DiscordIpcClient>>();
        _settings.Set(PresenceSettings.DiscordRichPresence, true);
        using var service = new DiscordPresenceService(configuration,
            NullLogger<DiscordPresenceService>.Instance, _playback, _albumCovers, _settings, createClient);

        service.Start();

        createClient.DidNotReceive().Invoke(Arg.Any<string>());
    }

    [Theory]
    [InlineData(1.0, 1, false)]
    [InlineData(1.0, 30, true)]
    [InlineData(1.0, -30, true)]
    [InlineData(1.5, 1, false)]
    public void IsOutOfSync_DetectsSeeksButNotReportingLagOrPlaybackSpeed(double playbackRate,
        int secondsFromExpected, bool expected)
    {
        var now = DateTimeOffset.UtcNow;
        var timestamps = new DiscordTimestamps((now - TimeSpan.FromMinutes(1)).ToUnixTimeMilliseconds(), null);
        var progress = TimeSpan.FromMinutes(1) * playbackRate + TimeSpan.FromSeconds(secondsFromExpected);

        DiscordPresenceService.IsOutOfSync(timestamps, progress, playbackRate, now).Should().Be(expected);
    }

    [Theory]
    [InlineData(true, 40, true)]
    [InlineData(true, 257, false)]
    [InlineData(false, 40, false)]
    public async Task FindCoverUrlAsync_LooksUpEachAlbumOnceWhenOnlineMetadataIsOn(bool onlineMetadata, int urlLength,
        bool expectCover)
    {
        var url = "https://covers.test/".PadRight(urlLength, 'x');
        var expected = expectCover ? url : null;
        _albumCovers.FindCoverUrlAsync(default!, default)
            .ReturnsForAnyArgs(onlineMetadata ? ServiceResult<string>.FromSuccess(url) : null);
        var album = new Album { Title = "Album" };
        using var service = new DiscordPresenceService(Substitute.For<IConfiguration>(),
            NullLogger<DiscordPresenceService>.Instance, _playback, _albumCovers, _settings,
            Substitute.For<Func<string, DiscordIpcClient>>());

        var first = await service.FindCoverUrlAsync(new Song { Title = "One", Album = album, MusicBrainzReleaseId = "release" });
        var second = await service.FindCoverUrlAsync(new Song { Title = "Two", Album = album });

        first.Should().Be(expected);
        second.Should().Be(expected);
        await _albumCovers.Received(onlineMetadata ? 1 : 2).FindCoverUrlAsync(Arg.Any<AlbumCoverQuery>(), Arg.Any<CancellationToken>());
        await _albumCovers.Received(1).FindCoverUrlAsync(
            Arg.Is<AlbumCoverQuery>(q => q.Title == "Album" && q.ReleaseId == "release"), Arg.Any<CancellationToken>());
    }

    private static bool IsClear(JsonElement frame) =>
        frame.GetProperty("cmd").GetString() == "SET_ACTIVITY" &&
        (!frame.GetProperty("args").TryGetProperty("activity", out var activity) || activity.ValueKind == JsonValueKind.Null);

    private async Task<DiscordPresenceService> StartPlayingAsync(FakeDiscord discord)
    {
        var configuration = Substitute.For<IConfiguration>();
        configuration["Discord:AppId"].Returns("123456789");
        _playback.CurrentTrack.Returns(new Song
        {
            Title = "Song",
            ArtistName = "Kalimba",
            Duration = TimeSpan.FromMinutes(3)
        });
        _playback.IsPlaying.Returns(true);
        _settings.Set(PresenceSettings.DiscordRichPresence, true);
        var service = new DiscordPresenceService(configuration, NullLogger<DiscordPresenceService>.Instance,
            _playback, _albumCovers, _settings,
            appId => new DiscordIpcClient(appId, NullLogger.Instance, () => [discord.PipeName]));
        var accepted = discord.AcceptAsync();
        service.Start();
        await accepted;
        await discord.ReadActivityAsync();
        return service;
    }
}
