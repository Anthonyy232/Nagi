using AwesomeAssertions;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Shell;
using Nagi.WinUI.Services.Implementations;
using NSubstitute;
using Xunit;

namespace Nagi.WinUI.Tests.Services;

public class WindowEfficiencyModeTests
{
    private readonly IWindowService _window = Substitute.For<IWindowService>();
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly IDispatcherService _dispatcher = Substitute.For<IDispatcherService>();
    private readonly List<bool> _changes = [];

    [Fact]
    public void StartingHidden_UsesEfficiencyModeUntilPlaybackOrRestore()
    {
        _dispatcher.HasThreadAccess.Returns(true);
        using var mode = new WindowEfficiencyMode(_window, _playback, _dispatcher, _changes.Add);

        mode.Update();
        _changes.Should().Equal(true);

        _playback.IsPlaying.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _changes.Should().Equal(true, false);

        _playback.IsPlaying.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _window.IsVisible.Returns(true);
        _window.UIStateChanged += Raise.Event<Action>();
        _changes.Should().Equal(true, false, true, false);
    }

    [Fact]
    public void Shutdown_DisablesEfficiencyModeAndIgnoresQueuedPlaybackChanges()
    {
        var pending = new Queue<Action>();
        _dispatcher.TryEnqueue(Arg.Do<Action>(pending.Enqueue)).Returns(true);
        _window.IsVisible.Returns(true);
        using (var mode = new WindowEfficiencyMode(_window, _playback, _dispatcher, _changes.Add))
        {
            _window.IsMinimized.Returns(true);
            _window.UIStateChanged += Raise.Event<Action>();
            _playback.PlaybackStateChanged += Raise.Event<Action>();
        }

        pending.Dequeue()();
        _changes.Should().Equal(true, false);
    }
}
