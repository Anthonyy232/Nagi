using AwesomeAssertions;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public class TransientTrackCacheTests
{
    [Fact]
    public void FindsByNativePathAndForgetsUnretainedTracks()
    {
        var cache = new TransientTrackCache();
        var kept = new Song { FilePath = Path.Combine("Music", "Kept.mp3") };
        var dropped = new Song { FilePath = Path.Combine("Music", "Dropped.mp3") };
        cache.GetOrAdd(kept);
        cache.GetOrAdd(dropped);

        var queue = new PlaybackQueue();
        queue.Add([kept.Id]);
        cache.RetainOnly(queue);

        cache.TryGetByPath(kept.FilePath, out var found).Should().BeTrue();
        found.Should().BeSameAs(kept);
        var variant = new Song { FilePath = Path.Combine("Music", "KEPT.mp3") };
        cache.GetOrAdd(variant).Should().BeSameAs(OperatingSystem.IsWindows() ? kept : variant);
        cache.ContainsKey(dropped.Id).Should().BeFalse();
        cache.TryGetByPath(dropped.FilePath, out _).Should().BeFalse();
    }
}
