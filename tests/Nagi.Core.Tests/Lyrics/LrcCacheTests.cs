using AwesomeAssertions;
using Nagi.Core.Lyrics;
using Xunit;

namespace Nagi.Core.Tests.Lyrics;

public class LrcCacheTests
{
    private static readonly string CacheRoot = OperatingSystem.IsWindows() ? @"C:\Lyrics" : "/Lyrics";

    [Fact]
    public void Paths_PreserveSavedEditsAndSanitizeOnlyInvalidNameCharacters()
    {
        var cache = new LrcCache(CacheRoot, OperatingSystem.IsWindows() ? @"C:\Music\Song.flac" : "/Music/Song.flac");
        var hash = OperatingSystem.IsWindows() ? "36E22101FAB33CC1DD400A69" : "8750A9CAD2E3B124985C3EAD";

        cache.OverridePath.Should().Be(Path.Combine(CacheRoot, $"{hash}.override.lrc"));
        cache.CachedPath("Cafe\u0301", " Album ", "Song/One")
            .Should().Be(Path.Combine(CacheRoot, $"Café - Album - SongOne - {hash}.lrc"));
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
        var first = new LrcCache(CacheRoot, OperatingSystem.IsWindows() ? @"c:\music\Song.flac" : "/Music//Song.flac");
        var second = new LrcCache(CacheRoot, OperatingSystem.IsWindows() ? "C:/MUSIC/Song.flac" : "/Music/Song.flac");

        first.CachedPath("Artist", "Album", "Song").Should().Be(second.CachedPath("Artist", "Album", "Song"));
    }

    [Fact]
    public void Paths_KeepServerIdsCaseSensitiveAcrossSeparatorChanges()
    {
        var first = new LrcCache(CacheRoot, "nagi-server:library/Track.flac");
        var second = new LrcCache(CacheRoot, "nagi-server:library/track.flac");
        var legacy = new LrcCache(CacheRoot, @"nagi-server:library\Track.flac");

        first.OverridePath.Should().NotBe(second.OverridePath);
        first.CachedPath("Artist", "Album", "Song").Should().Be(legacy.CachedPath("Artist", "Album", "Song"));
    }

    [Fact]
    public void IsStale_AfterAMove_PreservesTheStoredEditButInvalidatesDownloadedLyrics()
    {
        var original = new LrcCache(CacheRoot, "/Music/Original.flac");
        const string moved = "/Music/Renamed.flac";

        LrcCache.IsStale(CacheRoot, original.OverridePath, moved).Should().BeFalse();
        LrcCache.IsStale(CacheRoot, original.CachedPath("Artist", "Album", "Song"), moved).Should().BeTrue();
    }

    [Fact]
    public void Contains_DoesNotClaimFilesUnderSubdirectoriesOfTheFlatCache()
    {
        LrcCache.Contains(CacheRoot, Path.Combine(CacheRoot, "linked", "Song.lrc")).Should().BeFalse();
    }

    [Fact]
    public void Contains_OnlyTreatsCaseVariantsAsManagedFilesOnWindows()
    {
        var path = Path.Combine(CacheRoot, "..", "lyrics", "Song.lrc");

        LrcCache.Contains(CacheRoot, path).Should().Be(OperatingSystem.IsWindows());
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
