using AwesomeAssertions;
using Nagi.Core.Lyrics;
using Xunit;

namespace Nagi.Core.Tests.Lyrics;

public class LrcCacheTests
{
    private const string CacheRoot = @"C:\Lyrics";

    [Fact]
    public void Paths_PreserveSavedEditsAndSanitizeOnlyInvalidNameCharacters()
    {
        var cache = new LrcCache(CacheRoot, @"C:\Music\Song.flac");

        cache.OverridePath.Should().Be(@"C:\Lyrics\36E22101FAB33CC1DD400A69.override.lrc");
        cache.CachedPath("Cafe\u0301", " Album ", "Song/One")
            .Should().Be(@"C:\Lyrics\Café - Album - SongOne - 36E22101FAB33CC1DD400A69.lrc");
    }

    [Fact]
    public void CachedPath_SameMetadataDifferentFilesProducesDifferentNames()
    {
        var first = new LrcCache(CacheRoot, @"C:\Music\Disc 1\Song.flac").CachedPath("Artist", "Album", "Song");
        var second = new LrcCache(CacheRoot, @"C:\Music\Disc 2\Song.flac").CachedPath("Artist", "Album", "Song");

        first.Should().NotBe(second);
    }

    [Fact]
    public void CachedPath_PathFormattingDifferencesProduceSameName()
    {
        var first = new LrcCache(CacheRoot, @"c:\music\Song.flac").CachedPath("Artist", "Album", "Song");
        var second = new LrcCache(CacheRoot, "C:/MUSIC/Song.flac").CachedPath("Artist", "Album", "Song");

        first.Should().Be(second);
    }

    [Fact]
    public void CachedPath_CapsLongMetadataPrefix()
    {
        var longValue = new string('x', 300);

        var result = Path.GetFileName(new LrcCache(CacheRoot, @"C:\Music\Song.flac").CachedPath(longValue, longValue, longValue));

        result.Should().EndWith(".lrc");
        result.Length.Should().BeLessThanOrEqualTo(171);
    }
}
