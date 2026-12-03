using ATL;
using AwesomeAssertions;
using Nagi.Core.Model;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Artwork;
using Nagi.Core.Library;
using Nagi.Core.Lyrics;
using Nagi.Core.Metadata;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Nagi.Core.Tests.Metadata;

public class AtlMetadataServiceTests : IDisposable
{
    private const string LrcCachePath = "C:\\cache\\lrc";

    // ATL's separator for values written as separate tags.
    private const char Separate = '\u02F5';
    private readonly IFileSystemService _fileSystem;
    private readonly IImageProcessor _imageProcessor;
    private readonly SettingsService _settingsService;
    private readonly AtlMetadataService _metadataService;
    private readonly string _tempDirectory;

    private static readonly byte[] ValidMp3Bytes = CreateValidMp3Bytes();

    public AtlMetadataServiceTests()
    {
        _imageProcessor = Substitute.For<IImageProcessor>();
        _fileSystem = Substitute.For<IFileSystemService>();
        var pathConfig = Substitute.For<IPathConfiguration>();
        var logger = Substitute.For<ILogger<AtlMetadataService>>();
        _settingsService = TestSettings.Create();

        _tempDirectory = Directory.CreateTempSubdirectory("Nagi-AtlTests-").FullName;

        pathConfig.LrcCachePath.Returns(LrcCachePath);

        _metadataService = new AtlMetadataService(_imageProcessor, _fileSystem, pathConfig, logger, _settingsService);
    }

    private static byte[] CreateValidMp3Bytes()
    {
        using var ms = new MemoryStream();

        // ID3v2.3 header with an empty tag.
        ms.Write(new byte[] { 0x49, 0x44, 0x33, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });

        // MPEG1 Layer3 frames at 128 kbps and 44100 Hz (417 bytes per frame).
        for (var i = 0; i < 10; i++)
        {
            ms.Write(new byte[] { 0xFF, 0xFB, 0x90, 0x00 });
            ms.Write(new byte[413]);
        }

        return ms.ToArray();
    }

    public void Dispose() => Directory.Delete(_tempDirectory, true);

    private string CreateTestAudioFile(string fileName, Action<Track> trackSetup)
    {
        var filePath = Path.Combine(_tempDirectory, fileName);
        File.WriteAllBytes(filePath, ValidMp3Bytes);

        var track = new Track(filePath);
        trackSetup(track);
        track.Save();

        _fileSystem.GetFileInfo(filePath).Returns(new FileInfo(filePath));
        _fileSystem.FileExists(filePath).Returns(true);

        return filePath;
    }

    [Fact]
    public async Task ExtractMetadataAsync_WithFullMetadata_ExtractsAllPropertiesCorrectly()
    {
        var pixels = new byte[256 * 256 * 3];
        new Random(42).NextBytes(pixels);
        using var image = Image.LoadPixelData<Rgb24>(pixels, 256, 256);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        var pictureData = stream.ToArray();
        var lyrics = string.Concat(Enumerable.Repeat("歌詞 — αβγ\n", 10000)) + "Final line";
        var filePath = CreateTestAudioFile("full.mp3", track =>
        {
            track.Title = "Test Title";
            track.Artist = "Test Artist";
            track.AlbumArtist = "Test Album Artist";
            track.Album = "Test Album";
            track.Year = 2023;
            track.TrackNumber = 5;
            track.TrackTotal = 10;
            track.DiscNumber = 1;
            track.DiscTotal = 2;
            track.BPM = 120;
            track.Lyrics.Add(new LyricsInfo { UnsynchronizedLyrics = lyrics });
            track.Genre = "Rock;Pop";
            track.AdditionalFields.Add("GROUPING", "Test Grouping");
            track.EmbeddedPictures.Add(PictureInfo.fromBinaryData(pictureData));
        });

        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns(Task.FromResult<(string?, string?, string?)>(("C:/art/1.jpg", "light1", "dark1")));
        var result = await _metadataService.ExtractMetadataAsync(filePath);
        result.Failure.Should().BeNull();
        result.Title.Should().Be("Test Title");
        result.Artists.Should().ContainSingle().Which.Should().Be("Test Artist");
        result.AlbumArtists.Should().ContainSingle().Which.Should().Be("Test Album Artist");
        result.Album.Should().Be("Test Album");
        result.Year.Should().Be(2023);
        result.TrackNumber.Should().Be(5);
        result.TrackCount.Should().Be(10);
        result.DiscNumber.Should().Be(1);
        result.DiscCount.Should().Be(2);
        result.Bpm.Should().Be(120);
        result.Lyrics.Should().Be(lyrics);
        result.Genres.Should().ContainSingle().Which.Should().Be("Rock;Pop");
        result.CoverArtUri.Should().Be("C:/art/1.jpg");
        result.Grouping.Should().Be("Test Grouping");
        result.LightSwatchId.Should().Be("light1");
        result.DarkSwatchId.Should().Be("dark1");
        await _imageProcessor.Received(1).SaveCoverArtAndExtractColorsAsync(
            Arg.Is<byte[]>(bytes => bytes.SequenceEqual(pictureData)));
    }

    [Theory]
    [InlineData("MusicBrainz {0} Id")]
    [InlineData("MUSICBRAINZ_{1}ID")]
    [InlineData("MusicBrainz/{0} Id")]
    public async Task ExtractMetadataAsync_ReadsMusicBrainzIdsWhateverTheTagSpelling(string keyFormat)
    {
        const string first = "11111111-1111-1111-1111-111111111111";
        const string second = "22222222-2222-2222-2222-222222222222";
        string Key(string label) => string.Format(keyFormat, label, label.Replace(" ", "").ToUpperInvariant());
        var filePath = CreateTestAudioFile("musicbrainz.mp3", track =>
        {
            track.AdditionalFields.Add(Key("Track"), "33333333-3333-3333-3333-333333333333");
            track.AdditionalFields.Add(Key("Album"), "44444444-4444-4444-4444-444444444444");
            track.AdditionalFields.Add(Key("Release Group"), "55555555-5555-5555-5555-555555555555");
            track.AdditionalFields.Add(Key("Artist"), $"{first.ToUpperInvariant()}/{second}");
            track.AdditionalFields.Add(Key("Album Artist"), first);
        });

        var result = await _metadataService.ExtractMetadataAsync(filePath);

        result.MusicBrainzTrackId.Should().Be("33333333-3333-3333-3333-333333333333");
        result.MusicBrainzReleaseId.Should().Be("44444444-4444-4444-4444-444444444444");
        result.MusicBrainzReleaseGroupId.Should().Be("55555555-5555-5555-5555-555555555555");
        result.MusicBrainzArtistIds.Should().Equal(first, second);
        result.MusicBrainzAlbumArtistIds.Should().Equal(first);
    }

    [Fact]
    public async Task ExtractMetadataAsync_KeepsTagsWithoutAFieldByUppercaseName()
    {
        var filePath = CreateTestAudioFile("custom.mp3", track =>
        {
            track.AdditionalFields.Add("My \"Mood\"", " Calm ");
            track.AdditionalFields.Add("Notes", new string('n', SongTags.MaxValueLength + 1));
        });

        var result = await _metadataService.ExtractMetadataAsync(filePath);

        result.Tags.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["MY MOOD"] = "Calm",
            ["NOTES"] = new string('n', SongTags.MaxValueLength)
        });
    }

    [Fact]
    public async Task ExtractMetadataAsync_ReadsRecordingIdFromPicardUfidFrame()
    {
        const string recordingId = "33333333-3333-3333-3333-333333333333";
        byte[] body = [.. "http://musicbrainz.org"u8, 0, .. Encoding.ASCII.GetBytes(recordingId)];
        byte[] frame = [.. "UFID"u8, 0, 0, 0, (byte)body.Length, 0, 0, .. body];
        var mpegFrames = ValidMp3Bytes[10..];
        var filePath = Path.Combine(_tempDirectory, "ufid.mp3");
        File.WriteAllBytes(filePath, [0x49, 0x44, 0x33, 0x03, 0x00, 0x00, 0, 0, 0, (byte)frame.Length, .. frame, .. mpegFrames]);
        _fileSystem.GetFileInfo(filePath).Returns(new FileInfo(filePath));
        _fileSystem.FileExists(filePath).Returns(true);

        var result = await _metadataService.ExtractMetadataAsync(filePath);

        result.MusicBrainzTrackId.Should().Be(recordingId);
    }

    [Fact]
    public async Task ExtractMetadataAsync_WithCustomGenreSplitCharacters_SplitsGenresCorrectly()
    {
        var filePath = CreateTestAudioFile("genresplit.mp3", track =>
        {
            track.Genre = "Rock;Pop/Indie\\Jazz";
        });

        _settingsService.Set(LibrarySettings.GenreSplitCharacters, ";/\\");
        var result = await _metadataService.ExtractMetadataAsync(filePath);
        result.Genres.Should().ContainInOrder("Rock", "Pop", "Indie", "Jazz");
    }

    [Fact]
    public async Task ExtractMetadataAsync_KeepsSeparatelyTaggedValuesApartWithoutSplitCharacters()
    {
        var filePath = CreateTestAudioFile("multivalue.mp3", track =>
        {
            track.Artist = $"Jennifer Lopez{Separate}Pitbull/Ne-Yo";
            track.AlbumArtist = $"Jennifer Lopez{Separate}Pitbull";
            track.Genre = $"2-Step{Separate}Funky Breaks";
            track.Composer = $"Composer A{Separate}Composer B";
            track.Conductor = $"Conductor A{Separate}Conductor B";
            track.Comment = $"First{Separate}Second";
        });

        var result = await _metadataService.ExtractMetadataAsync(filePath, includeMediaAssets: false);

        result.Artists.Should().Equal("Jennifer Lopez", "Pitbull/Ne-Yo");
        result.AlbumArtists.Should().Equal("Jennifer Lopez", "Pitbull");
        result.Genres.Should().Equal("2-Step", "Funky Breaks");
        result.Composer.Should().Be("Composer A; Composer B");
        result.Conductor.Should().Be("Conductor A; Conductor B");
        result.Comment.Should().Be("First; Second");
    }

    [Fact]
    public async Task ExtractMetadataAsync_ReadsArtistSortTagsInTagOrder()
    {
        var filePath = CreateTestAudioFile("sort.mp3", track =>
        {
            track.Artist = $"Jennifer Lopez{Separate}Pitbull";
            track.SortArtist = $"Lopez, Jennifer{Separate}Pitbull";
        });

        var result = await _metadataService.ExtractMetadataAsync(filePath, includeMediaAssets: false);

        result.ArtistSortNames.Should().Equal("Lopez, Jennifer", "Pitbull");
    }

    [Fact]
    public async Task ExtractMetadataAsync_SplitsId3v23ValuesOnNullsButNotSlashes()
    {
        static byte[] Frame(string id, string first, string second)
        {
            byte[] body = [0, .. Encoding.ASCII.GetBytes(first), 0, .. Encoding.ASCII.GetBytes(second)];
            return [.. Encoding.ASCII.GetBytes(id), 0, 0, 0, (byte)body.Length, 0, 0, .. body];
        }
        byte[] frames = [.. Frame("TPE1", "AC/DC", "Pitbull"), .. Frame("TIT2", "On the Floor", "Radio Edit")];
        var filePath = Path.Combine(_tempDirectory, "v23.mp3");
        File.WriteAllBytes(filePath, [0x49, 0x44, 0x33, 0x03, 0x00, 0x00, 0, 0, 0, (byte)frames.Length, .. frames, .. ValidMp3Bytes[10..]]);
        _fileSystem.GetFileInfo(filePath).Returns(new FileInfo(filePath));

        var result = await _metadataService.ExtractMetadataAsync(filePath, includeMediaAssets: false);

        result.Artists.Should().Equal("AC/DC", "Pitbull");
        result.Title.Should().Be("On the Floor; Radio Edit");
    }

    [Fact]
    public async Task ExtractMetadataAsync_WithMinimalMetadata_ProvidesSaneDefaults()
    {
        var filePath = CreateTestAudioFile("minimal.mp3", track =>
        {
            track.Title = "";
            track.Artist = "";
            track.Album = "";
        });
        var result = await _metadataService.ExtractMetadataAsync(filePath);
        result.Title.Should().Be("minimal");
        result.Artists.Should().ContainSingle().Which.Should().Be("Unknown Artist");
        result.Album.Should().Be("Unknown Album");
        result.AlbumArtists.Should().ContainSingle().Which.Should().Be("Unknown Artist");
        result.Year.Should().BeNull();
        result.CoverArtUri.Should().BeNull();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    public async Task ExtractMetadataAsync_UsesTheLrcCacheOnlyWhileItIsNewerThanTheAudioFile(int cacheAgeHours, bool usesCache)
    {
        var audioFilePath = CreateTestAudioFile("cached.mp3", track =>
        {
            track.Title = "Cached Song";
            track.Artist = "Cache Artist";
        });
        var audioFileTime = new DateTime(2023, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(audioFilePath, audioFileTime);
        var cachePath = LrcCache.CachedPath(LrcCachePath, audioFilePath, "Cache Artist", null, "Cached Song");
        _fileSystem.FileExists(cachePath).Returns(true);
        _fileSystem.GetLastWriteTimeUtc(cachePath).Returns(audioFileTime.AddHours(cacheAgeHours));

        var result = await _metadataService.ExtractMetadataAsync(audioFilePath);

        // A stale cache is re-extracted, and this file has no embedded lyrics to extract.
        result.LrcFilePath.Should().Be(usesCache ? cachePath : null);
    }

    [Fact]
    public async Task ExtractMetadataAsync_LrcOverrideWinsOverASidecarAndAFreshCache()
    {
        var audioFilePath = CreateTestAudioFile("override.mp3", track =>
        {
            track.Title = "Override Song";
            track.Artist = "Override Artist";
        });
        var overridePath = LrcCache.OverridePath(LrcCachePath, audioFilePath);
        var cachePath = LrcCache.CachedPath(LrcCachePath, audioFilePath, "Override Artist", null, "Override Song");
        _fileSystem.FileExists(overridePath).Returns(true);
        _fileSystem.FileExists(cachePath).Returns(true);
        _fileSystem.GetLastWriteTimeUtc(cachePath).Returns(DateTime.UtcNow.AddDays(1));
        _fileSystem.GetFiles(_tempDirectory, "*.*").Returns([Path.Combine(_tempDirectory, "override.lrc")]);

        var result = await _metadataService.ExtractMetadataAsync(audioFilePath);

        result.LrcFilePath.Should().Be(overridePath);
    }

    [Theory]
    [InlineData("lrc")]
    [InlineData("ttml")]
    [InlineData("txt")]
    public async Task ExtractMetadataAsync_LyricsSidecarWinsOverEmbeddedSyncedLyrics(string extension)
    {
        var audioFilePath = CreateTestAudioFile("external.mp3", track =>
            track.Lyrics.Add(new LyricsInfo { SynchronizedLyrics = [new LyricsInfo.LyricsPhrase(1000, "Embedded line")] }));
        var sidecarPath = Path.Combine(_tempDirectory, "external." + extension);
        _fileSystem.GetFiles(_tempDirectory, "*.*").Returns([sidecarPath]);

        var result = await _metadataService.ExtractMetadataAsync(audioFilePath);

        result.LrcFilePath.Should().Be(sidecarPath);
    }

    [Fact]
    public async Task ExtractMetadataAsync_WithDamagedFile_FailsAsUnsupportedFormatWithCleanedUpTags()
    {
        var filePath = Path.Combine(_tempDirectory, "corrupt.mp3");
        File.WriteAllBytes(filePath, new byte[] { 0xFF, 0xFB, 0x00 });
        _fileSystem.GetFileInfo(filePath).Returns(new FileInfo(filePath));
        _fileSystem.FileExists(filePath).Returns(true);
        var result = await _metadataService.ExtractMetadataAsync(filePath);
        result.Failure.Should().Be(ExtractionFailure.UnsupportedFormat);
        result.Title.Should().Be("corrupt");
        result.Artists.Should().Equal(Artist.UnknownArtistName);
        result.AlbumArtists.Should().Equal(Artist.UnknownArtistName);
        result.Album.Should().Be(Album.UnknownAlbumName);
    }

    [Fact]
    public async Task ExtractMetadataAsync_DirectoryArtTakesPriorityOverEmbeddedArt()
    {
        var embeddedPictureData = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }; // PNG header
        var audioFilePath = CreateTestAudioFile("botharts.mp3", track =>
        {
            track.Title = "Both Arts Song";
            track.EmbeddedPictures.Add(PictureInfo.fromBinaryData(embeddedPictureData));
        });

        var coverJpgPath = Path.Combine(_tempDirectory, "cover.jpg");
        var directoryArtBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }; // JPEG SOI header (distinct from embedded)
        _fileSystem.GetFiles(_tempDirectory, "*.*").Returns(new[] { coverJpgPath });
        _fileSystem.ReadAllBytesAsync(coverJpgPath).Returns(Task.FromResult(directoryArtBytes));

        _imageProcessor.SaveCoverArtAndExtractColorsAsync(directoryArtBytes)
            .Returns(Task.FromResult<(string?, string?, string?)>(("C:/art/directory.jpg", "dir-light", "dir-dark")));
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(embeddedPictureData)
            .Returns(Task.FromResult<(string?, string?, string?)>(("C:/art/embedded.jpg", "emb-light", "emb-dark")));
        var result = await _metadataService.ExtractMetadataAsync(audioFilePath);
        result.CoverArtUri.Should().Be("C:/art/directory.jpg");
        result.LightSwatchId.Should().Be("dir-light");
        await _imageProcessor.DidNotReceive().SaveCoverArtAndExtractColorsAsync(embeddedPictureData);
    }

    [Theory]
    [InlineData("folder", "cover")]
    [InlineData("album", "front")]
    public async Task ExtractMetadataAsync_SelectsCoverByPriorityRatherThanEnumerationOrder(string otherName, string preferredName)
    {
        var audioPath = CreateTestAudioFile("cover-priority.mp3", _ => { });
        var otherPath = Path.Combine(_tempDirectory, otherName + ".jpg");
        var preferredPath = Path.Combine(_tempDirectory, preferredName + ".jpg");
        byte[] preferredBytes = [0x11, 0x22, 0x33];
        _fileSystem.GetFiles(_tempDirectory, "*.*").Returns([otherPath, preferredPath]);
        _fileSystem.ReadAllBytesAsync(preferredPath).Returns(preferredBytes);
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(preferredBytes)
            .Returns(("C:/art/preferred.jpg", "light", "dark"));

        var result = await _metadataService.ExtractMetadataAsync(audioPath);

        result.CoverArtUri.Should().Be("C:/art/preferred.jpg");
        await _fileSystem.Received(1).ReadAllBytesAsync(preferredPath);
        await _fileSystem.DidNotReceive().ReadAllBytesAsync(otherPath);
    }

    [Fact]
    public async Task ExtractMetadataAsync_SongsSharingAFinderListTheirDirectoryAndStoreItsCoverOnce()
    {
        var firstPath = CreateTestAudioFile("first.mp3", _ => { });
        var secondPath = CreateTestAudioFile("second.mp3", _ => { });
        var coverPath = Path.Combine(_tempDirectory, "cover.jpg");
        byte[] coverBytes = [0x11, 0x22, 0x33];
        _fileSystem.GetFiles(_tempDirectory, "*.*").Returns([firstPath, secondPath, coverPath]);
        _fileSystem.ReadAllBytesAsync(coverPath).Returns(coverBytes);
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(coverBytes).Returns(("C:/art/cover.jpg", "light", "dark"));
        var mediaFiles = new MediaFileFinder(_fileSystem, NullLogger.Instance);

        var first = await _metadataService.ExtractMetadataAsync(firstPath, _tempDirectory, mediaFiles: mediaFiles);
        var second = await _metadataService.ExtractMetadataAsync(secondPath, _tempDirectory, mediaFiles: mediaFiles);

        first.CoverArtUri.Should().Be("C:/art/cover.jpg");
        second.CoverArtUri.Should().Be("C:/art/cover.jpg");
        _fileSystem.Received(1).GetFiles(_tempDirectory, "*.*");
        await _fileSystem.Received(1).ReadAllBytesAsync(coverPath);
    }

    [Fact]
    public async Task ExtractMetadataAsync_DirectoryScanException_FallsBackToEmbeddedArt()
    {
        byte[] embeddedBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var audioPath = CreateTestAudioFile("scan-failure.mp3", track =>
            track.EmbeddedPictures.Add(PictureInfo.fromBinaryData(embeddedBytes)));
        _fileSystem.GetFiles(_tempDirectory, "*.*").Throws(new IOException("Access denied"));
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns(("C:/art/embedded.jpg", "light", "dark"));

        var result = await _metadataService.ExtractMetadataAsync(audioPath);

        result.CoverArtUri.Should().Be("C:/art/embedded.jpg");
        await _imageProcessor.Received(1).SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>());
    }

    [Fact]
    public async Task GetLyricsPathAsync_CachesEmbeddedSyncedLyricsUnderTheNameAScanGivesThem()
    {
        var audioPath = CreateTestAudioFile("own.mp3", track =>
        {
            track.Title = "Own Song";
            track.Artist = "Own Artist";
            track.Album = "Own Album";
            track.Lyrics.Add(new LyricsInfo { SynchronizedLyrics = [new LyricsInfo.LyricsPhrase(1000, "Embedded line")] });
            track.EmbeddedPictures.Add(PictureInfo.fromBinaryData([0x89, 0x50, 0x4E, 0x47]));
        });

        var result = await _metadataService.GetLyricsPathAsync(audioPath);

        result.Should().Be(LrcCache.CachedPath(LrcCachePath, audioPath, "Own Artist", "Own Album", "Own Song"));
        await _imageProcessor.DidNotReceive().SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>());
    }

    [Fact]
    public async Task ExtractMetadataAsync_EmbeddedSyncedLyrics_KeepLongTimestampsAndReplaceTheCacheAfterWriting()
    {
        var audioPath = CreateTestAudioFile("synced.mp3", track =>
        {
            track.Title = "Synced Song";
            track.Artist = "Synced Artist";
            track.Lyrics.Add(new LyricsInfo
            {
                SynchronizedLyrics =
                [
                    new LyricsInfo.LyricsPhrase(3600120, "Second line"),
                    new LyricsInfo.LyricsPhrase(1120, "First line")
                ]
            });
        });
        var expectedPath = LrcCache.CachedPath(LrcCachePath, audioPath, "Synced Artist", null, "Synced Song");
        string? writtenContent = null;
        _fileSystem.WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
        {
            writtenContent = call.ArgAt<string>(1);
            return Task.CompletedTask;
        });

        var result = await _metadataService.ExtractMetadataAsync(audioPath);

        _fileSystem.Received(1).CreateDirectory(LrcCachePath);
        await _fileSystem.Received(1).WriteAllTextAsync(
            Arg.Is<string>(path => path.StartsWith(expectedPath + ".") && path.EndsWith(".tmp")), Arg.Any<string>());
        _fileSystem.Received(1).MoveFile(Arg.Any<string>(), expectedPath, true);
        var lines = ModernLrc.LrcParser.Parse(writtenContent!).Document.Lines;
        lines.Select(line => line.Timestamp.ToTimeSpan()).Should().Equal(
            TimeSpan.FromMilliseconds(1120), TimeSpan.FromMilliseconds(3600120));
        result.LrcFilePath.Should().Be(expectedPath);
    }

    [Fact]
    public async Task ReplayGainWriting_WithCommaDecimalCulture_RoundTripsThroughMetadata()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var filePath = CreateTestAudioFile("replaygain-culture.mp3", track => track.Title = "ReplayGain");
            using var database = new DbContextFactoryTestHelper();
            var song = new Song
            {
                FilePath = filePath,
                Folder = new Folder { Path = _tempDirectory }
            };
            await using (var context = database.ContextFactory.CreateDbContext())
            {
                context.Songs.Add(song);
                await context.SaveChangesAsync();
            }

            var analyzer = Substitute.For<ILoudnessAnalyzer>();
            analyzer.AnalyzeAsync(filePath, Arg.Any<CancellationToken>()).Returns((-9.03, 0.5));
            var service = new ReplayGainService(database.ContextFactory, analyzer, _metadataService,
                Substitute.For<ILogger<ReplayGainService>>());

            await service.ScanLibraryAsync();

            await using var savedContext = database.ContextFactory.CreateDbContext();
            var savedSong = await savedContext.Songs.FindAsync(song.Id);
            savedSong!.ReplayGainTrackGain.Should().NotBeNull();
            var metadata = await _metadataService.ExtractMetadataAsync(filePath);
            metadata.ReplayGainTrackGain.Should().BeApproximately(savedSong.ReplayGainTrackGain!.Value, 0.005);
            metadata.ReplayGainTrackPeak.Should().BeApproximately(0.5, 0.000001);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void WriteReplayGain_WhenTheFileCantBeWritten_DoesNotThrow()
    {
        var missingFile = Path.Combine(_tempDirectory, "missing.mp3");

        var write = () => _metadataService.WriteReplayGain(missingFile, -4, 0.5);

        write.Should().NotThrow();
    }

    [Theory]
    [InlineData("-6.54 dB", "0.985432", -6.54, 0.985432)]
    [InlineData("+2.5dB (more info)", "1.1 peak value", 2.5, 1.1)]
    [InlineData("+2.5e-1 dB", "9.85432e-3", 0.25, 0.00985432)]
    public async Task ExtractMetadataAsync_WithReplayGainTags_ExtractsCorrectly(string gain, string peak, double expectedGain, double expectedPeak)
    {
        var filePath = CreateTestAudioFile("replaygain.mp3", track =>
        {
            track.Title = "ReplayGain Song";
            track.AdditionalFields.Add("REPLAYGAIN_TRACK_GAIN", gain);
            track.AdditionalFields.Add("REPLAYGAIN_TRACK_PEAK", peak);
        });
        var result = await _metadataService.ExtractMetadataAsync(filePath);
        result.ReplayGainTrackGain.Should().Be(expectedGain);
        result.ReplayGainTrackPeak.Should().Be(expectedPeak);
    }

    [Fact]
    public async Task ExtractMetadataAsync_WithMultiArtistDelimiters_SplitsCorrectlyAndAlignsLrc()
    {
        var filePath = CreateTestAudioFile("multiartist.mp3", track =>
        {
            track.Title = "Multi Artist Song";
            track.Artist = "Artist A / Artist B; Artist C; Artist D";
            track.Album = "Multi Album";
        });

        _settingsService.Set(LibrarySettings.ArtistSplitCharacters, ";/\\");

        var expectedCachePath = LrcCache.CachedPath(LrcCachePath, filePath, "Artist A", "Multi Album", "Multi Artist Song");

        _fileSystem.FileExists(expectedCachePath).Returns(true);
        _fileSystem.GetLastWriteTimeUtc(expectedCachePath).Returns(DateTime.UtcNow.AddHours(1));
        var result = await _metadataService.ExtractMetadataAsync(filePath);
        result.Artists.Should().HaveCount(4);
        result.Artists.Should().ContainInOrder("Artist A", "Artist B", "Artist C", "Artist D");
        result.LrcFilePath.Should().Be(expectedCachePath);
    }

    [Fact]
    public async Task ExtractMetadataAsync_WhenSplitSettingsChange_NextScanUsesNewSettings()
    {
        var filePath = CreateTestAudioFile("settings-change.mp3", track =>
        {
            track.Artist = "Artist A / Artist B";
            track.Genre = "Rock/Pop";
        });
        var firstScan = await _metadataService.ExtractMetadataAsync(filePath, includeMediaAssets: false);
        firstScan.Artists.Should().Equal("Artist A / Artist B");

        _settingsService.Set(LibrarySettings.ArtistSplitCharacters, "/");
        _settingsService.Set(LibrarySettings.GenreSplitCharacters, "/");

        var result = await _metadataService.ExtractMetadataAsync(filePath, includeMediaAssets: false);

        result.Artists.Should().Equal("Artist A", "Artist B");
        result.Genres.Should().Equal("Rock", "Pop");
    }
}
