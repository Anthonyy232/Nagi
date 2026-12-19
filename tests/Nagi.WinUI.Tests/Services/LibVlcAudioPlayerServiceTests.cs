using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Audio.LibVlc;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using NSubstitute;
using Xunit;

namespace Nagi.WinUI.Tests.Services;

public class LibVlcAudioPlayerServiceTests
{
    [Fact]
    public async Task SeekingBeforeFirstPlay_UpdatesThePausedPositionOnlyForTheLoadedTrack()
    {
        var store = Substitute.For<ISettingsStore>();
        store.Values.Returns(new Dictionary<string, object>());
        var settings = new SettingsService(store, [], NullLogger<SettingsService>.Instance);
        await using var player = new LibVlcAudioPlayerService(
            Substitute.For<IDispatcherService>(), Substitute.For<IAppInfoService>(), settings,
            NullLogger<LibVlcAudioPlayerService>.Instance);

        await player.LoadAsync(new Song { FilePath = Path.Combine(Path.GetTempPath(), "first.mp3") });
        await player.SeekAsync(TimeSpan.FromSeconds(23));
        await player.SeekAsync(TimeSpan.FromSeconds(4.125));

        player.CurrentPosition.Should().Be(TimeSpan.FromSeconds(4.125));
        player.IsPlaying.Should().BeFalse();
        player.IsOpening.Should().BeFalse();

        await player.LoadAsync(new Song { FilePath = Path.Combine(Path.GetTempPath(), "second.mp3") });
        player.CurrentPosition.Should().Be(TimeSpan.Zero);
        await player.SeekAsync(TimeSpan.FromSeconds(5));
        await player.SeekAsync(TimeSpan.Zero);
        player.CurrentPosition.Should().Be(TimeSpan.Zero);
    }
}
