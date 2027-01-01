using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Audio.Mpv;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using NSubstitute;
using Xunit;

namespace Nagi.WinUI.Tests.Services;

public class AudioPlayerTests
{
    private readonly IDispatcherService _dispatcher = Substitute.For<IDispatcherService>();

    private MpvAudioPlayer CreatePlayer()
    {
        var store = Substitute.For<ISettingsStore>();
        store.Values.Returns(new Dictionary<string, object>());
        var settings = new SettingsService(store, [], NullLogger<SettingsService>.Instance);
        return new MpvAudioPlayer(_dispatcher, new AppIdentity("Nagi", "3.0.0"), settings, NullLogger<MpvAudioPlayer>.Instance);
    }

    [Fact]
    public async Task SeekingBeforeFirstPlay_UpdatesThePausedPositionOnlyForTheLoadedTrack()
    {
        await using var player = CreatePlayer();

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

    [Fact]
    public async Task SeekQueuedBeforeATrackChangeIsReported_DoesNotMoveTheIncomingSong()
    {
        await using var player = CreatePlayer();
        var song = new Song { FilePath = Path.Combine(Path.GetTempPath(), "same.flac") };
        await player.LoadAsync(song, new Uri("file:///C:/invalid.flac"));
        Task? reload = null;
        Task? seek = null;
        player.ErrorOccurred += () =>
        {
            reload = player.LoadAsync(song);
            seek = player.SeekAsync(TimeSpan.FromSeconds(90));
        };
        _dispatcher.TryEnqueue(Arg.Any<Action>()).Returns(call =>
        {
            call.Arg<Action>()();
            return true;
        });

        await player.PlayAsync();
        await Task.WhenAll(reload!, seek!);

        player.CurrentPosition.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task MissingFile_ReportsFailureWithoutNaturalEnd()
    {
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ends = 0;
        _dispatcher.TryEnqueue(Arg.Any<Action>()).Returns(call =>
        {
            call.Arg<Action>()();
            return true;
        });
        await using var player = CreatePlayer();
        player.ErrorOccurred += () => failure.TrySetResult();
        player.PlaybackEnded += () => Interlocked.Increment(ref ends);

        await player.LoadAsync(new Song { FilePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.flac") });
        await player.PlayAsync();
        await failure.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await player.StopAsync();

        ends.Should().Be(0);
        player.IsOpening.Should().BeFalse();
        player.IsPlaying.Should().BeFalse();
    }

    [Fact]
    public async Task PauseWhileWaitingForStreamHeaders_CancelsThePendingPlayUntilResumed()
    {
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        await using var player = CreatePlayer();
        await player.LoadAsync(new Song { FilePath = "track.flac" }, new Uri($"http://{server.LocalEndpoint}/track"));
        await player.PlayAsync();

        player.IsOpening.Should().BeTrue();
        player.IsPlaying.Should().BeFalse();
        await player.PauseAsync();
        player.IsOpening.Should().BeFalse();
        await player.PlayAsync();
        player.IsOpening.Should().BeTrue();
        await player.StopAsync();
        player.IsOpening.Should().BeFalse();
        player.IsPlaying.Should().BeFalse();
    }

    [Fact]
    public async Task QueuedVolumeChange_SkipsListenersRemovedBeforeDispatch()
    {
        var pending = new Queue<Action>();
        _dispatcher.TryEnqueue(Arg.Any<Action>()).Returns(call =>
        {
            pending.Enqueue(call.Arg<Action>());
            return true;
        });
        await using var player = CreatePlayer();
        var removed = 0;
        var active = 0;
        void OnVolumeChanged() => removed++;
        player.VolumeChanged += OnVolumeChanged;
        player.VolumeChanged += () => active++;

        await player.SetVolumeAsync(0.25);
        player.VolumeChanged -= OnVolumeChanged;
        while (pending.TryDequeue(out var notify)) notify();

        removed.Should().Be(0);
        active.Should().Be(1);
    }

    [Fact]
    public async Task UnsupportedStream_ReportsAnErrorOnlyWhileItsLoadIsCurrent()
    {
        var pending = new Queue<Action>();
        void DeliverEvents()
        {
            while (pending.TryDequeue(out var notify)) notify();
        }

        _dispatcher.TryEnqueue(Arg.Any<Action>()).Returns(call =>
        {
            pending.Enqueue(call.Arg<Action>());
            return true;
        });
        await using var player = CreatePlayer();
        var failures = 0;
        player.ErrorOccurred += () => failures++;
        var song = new Song { FilePath = Path.Combine(Path.GetTempPath(), "track.flac") };
        var invalid = new Uri("file:///C:/track.flac");

        await player.LoadAsync(song, invalid);
        (await player.PlayAsync()).Should().BeNull();
        DeliverEvents();
        failures.Should().Be(1);

        await player.LoadAsync(song, invalid);
        await player.PlayAsync();
        await player.LoadAsync(song);
        DeliverEvents();
        failures.Should().Be(1);
    }
}
