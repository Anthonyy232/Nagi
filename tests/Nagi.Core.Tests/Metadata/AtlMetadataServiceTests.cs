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

        ms.Write(new byte[] { 0x49, 0x44, 0x33, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });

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
        WriteTaggedFile(filePath, ValidMp3Bytes, trackSetup);

        _fileSystem.GetFileInfo(filePath).Returns(new FileInfo(filePath));
        _fileSystem.FileExists(filePath).Returns(true);

        return filePath;
    }

    private static void WriteTaggedFile(string path, byte[] audio, Action<Track> setup)
    {
        using var input = new MemoryStream(audio, writable: false);
        var track = new Track(input, Path.GetExtension(path), new ReadWriteOptions { DisplayValueSeparator = Separate });
        setup(track);
        using var output = new MemoryStream();
        track.SaveTo(output).Should().BeTrue();
        File.WriteAllBytes(path, output.GetBuffer().AsSpan(0, (int)output.Length));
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
        const string first = "abcdef01-2345-6789-abcd-ef0123456789";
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
    public async Task ExtractMetadataAsync_ReadsTheNativeContentGroup()
    {
        var path = CreateTestAudioFile("group.mp3", track => track.Group = "Suite");

        var result = await _metadataService.ExtractMetadataAsync(path);

        result.Grouping.Should().Be("Suite");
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
    public async Task ExtractMetadataAsync_ReadsTitleAlbumAndAlbumArtistSortTags()
    {
        var filePath = CreateTestAudioFile("sort.mp3", track =>
        {
            track.AlbumArtist = $"Simon{Separate}Garfunkel";
            track.SortAlbumArtist = $"Simon, Paul{Separate}Garfunkel, Art";
            track.SortTitle = "Boxer";
            track.SortAlbum = "Bridge";
        });

        var result = await _metadataService.ExtractMetadataAsync(filePath, includeMediaAssets: false);

        result.AlbumArtistSortNames.Should().Equal("Simon, Paul", "Garfunkel, Art");
        result.SortTitle.Should().Be("Boxer");
        result.AlbumSortTitle.Should().Be("Bridge");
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
        var cachePath = new LrcCache(LrcCachePath, audioFilePath).CachedPath("Cache Artist", null, "Cached Song");
        _fileSystem.FileExists(cachePath).Returns(true);
        _fileSystem.GetLastWriteTimeUtc(cachePath).Returns(audioFileTime.AddHours(cacheAgeHours));

        var result = await _metadataService.ExtractMetadataAsync(audioFilePath);

        result.LrcFilePath.Should().Be(usesCache ? cachePath : null);
    }

    [Theory]
    [InlineData("sidecar")]
    [InlineData("synced")]
    [InlineData("missing")]
    public async Task ExtractMetadataAsync_EmptyLyricsCacheNeedsNoPerSongFileChecks(string source)
    {
        var path = CreateTestAudioFile("example.mp3", track =>
        {
            if (source == "synced")
                track.Lyrics.Add(new LyricsInfo { SynchronizedLyrics = [new LyricsInfo.LyricsPhrase(1000, "Line")] });
        });
        var sidecar = Path.ChangeExtension(path, ".lrc");
        if (source == "sidecar") _fileSystem.GetFiles(_tempDirectory, "*.*").Returns([sidecar]);
        _fileSystem.EnumerateFiles(LrcCachePath, "*.lrc").Returns([]);
        var media = new MediaFileFinder(_fileSystem, NullLogger.Instance);
        media.ListCachedLyrics(LrcCachePath, 200);

        var metadata = await _metadataService.ExtractMetadataAsync(path, mediaFiles: media);

        metadata.Failure.Should().BeNull();
        if (source == "sidecar") metadata.LrcFilePath.Should().Be(sidecar);
        else if (source == "synced") metadata.LrcFilePath.Should().StartWith(LrcCachePath);
        else metadata.LrcFilePath.Should().BeNull();
        _fileSystem.DidNotReceive().FileExists(Arg.Is<string>(p =>
            p.StartsWith(LrcCachePath, StringComparison.OrdinalIgnoreCase) && p.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractMetadataAsync_LrcOverrideWinsOverASidecarAndAFreshCache(bool listCache)
    {
        var audioFilePath = CreateTestAudioFile("override.mp3", track =>
        {
            track.Title = "Override Song";
            track.Artist = "Override Artist";
        });
        var overridePath = new LrcCache(LrcCachePath, audioFilePath).OverridePath;
        var cachePath = new LrcCache(LrcCachePath, audioFilePath).CachedPath("Override Artist", null, "Override Song");
        _fileSystem.FileExists(overridePath).Returns(true);
        _fileSystem.FileExists(cachePath).Returns(true);
        _fileSystem.GetLastWriteTimeUtc(cachePath).Returns(DateTime.UtcNow.AddDays(1));
        _fileSystem.GetFiles(_tempDirectory, "*.*").Returns([Path.Combine(_tempDirectory, "override.lrc")]);

        var media = new MediaFileFinder(_fileSystem, NullLogger.Instance);
        if (listCache)
        {
            var listedPath = OperatingSystem.IsWindows() ? overridePath.ToLowerInvariant() : overridePath;
            _fileSystem.EnumerateFiles(LrcCachePath, "*.lrc").Returns([listedPath, cachePath]);
            media.ListCachedLyrics(LrcCachePath, 200);
        }

        var result = await _metadataService.ExtractMetadataAsync(audioFilePath, mediaFiles: media);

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
    public async Task ExtractMetadataAsync_WithIncorrectFileExtension_StillRecognizesTheAudio()
    {
        var mp3 = CreateTestAudioFile("original.mp3", track => track.Title = "Still here");
        var path = Path.ChangeExtension(mp3, ".flac");
        File.Copy(mp3, path);
        _fileSystem.GetFileInfo(path).Returns(new FileInfo(path));

        var metadata = await _metadataService.ExtractMetadataAsync(path);

        metadata.Failure.Should().BeNull();
        metadata.Title.Should().Be("Still here");
    }

    [Theory]
    [InlineData(".Mp3")]
    [InlineData(".FLAC")]
    public async Task ExtractMetadataAsync_ReadsFilesWithAndWithoutEmbeddedArtwork(string extension)
    {
        var path = Path.Combine(_tempDirectory, "No title" + extension);
        await TestFFmpeg.RunAsync("-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo", "-t", "0.25",
            "-metadata", "artist=Test Artist", path);
        _fileSystem.GetFileInfo(path).Returns(_ => new FileInfo(path));

        var withoutArt = await _metadataService.ExtractMetadataAsync(path);
        withoutArt.Failure.Should().BeNull();
        withoutArt.Title.Should().Be("No title");
        withoutArt.Artists.Should().Equal("Test Artist");
        withoutArt.CoverArtUri.Should().BeNull();
        await _imageProcessor.DidNotReceive().SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>());

        using var image = new Image<Rgb24>(4, 4);
        using var png = new MemoryStream();
        image.SaveAsPng(png);
        var bytes = png.ToArray();
        WriteTaggedFile(path, await File.ReadAllBytesAsync(path), track =>
            track.EmbeddedPictures.Add(PictureInfo.fromBinaryData(bytes)));

        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Is<byte[]>(data => data.SequenceEqual(bytes)))
            .Returns(("embedded.jpg", "light", "dark"));

        var withArt = await _metadataService.ExtractMetadataAsync(path);
        withArt.Failure.Should().BeNull();
        withArt.CoverArtUri.Should().Be("embedded.jpg");
    }

    private const string FlacCoverPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

    [Theory]
    [InlineData("CoVeRaRt", FlacCoverPng)]
    [InlineData("METADATA_BLOCK_PICTURE", "AAAAAwAAAAlpbWFnZS9wbmcAAAAAAAAAAQAAAAEAAAAQAAAAAAAAAESJUE5HDQoaCgAAAA1JSERSAAAAAQAAAAEIBAAAALUcDAIAAAALSURBVHjaY2T4DwABBQEBJxjjZgAAAABJRU5ErkJggg==")]
    public async Task FlacPictureComments_OnlyDecodeMetadataBlockPictures(string field, string picture)
    {
        var path = Path.Combine(_tempDirectory, "comment.flac");
        await TestFFmpeg.RunAsync("-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo", "-t", "0.25",
            "-metadata", $"{field}={picture}", path);
        _fileSystem.GetFileInfo(path).Returns(new FileInfo(path));
        var expected = field == "METADATA_BLOCK_PICTURE" ? Convert.FromBase64String(FlacCoverPng) : null;

        var result = await _metadataService.ExtractMetadataAsync(path);

        result.Failure.Should().BeNull();
        if (expected is null)
            await _imageProcessor.DidNotReceive().SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>());
        else
            await _imageProcessor.Received(1).SaveCoverArtAndExtractColorsAsync(Arg.Is<byte[]>(data => data.SequenceEqual(expected)));
    }

    [Fact]
    public async Task ExtractMetadataAsync_UnreadableFolderCoverUsesTheEmbeddedImage()
    {
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var path = CreateTestAudioFile("fallback.mp3", track => track.EmbeddedPictures.Add(PictureInfo.fromBinaryData(bytes)));
        var cover = Path.Combine(_tempDirectory, "cover.jpg");
        _fileSystem.GetFiles(_tempDirectory, "*.*").Returns([cover]);
        _fileSystem.ReadAllBytesAsync(cover).ThrowsAsync(new IOException("unreadable"));
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Is<byte[]>(data => data.SequenceEqual(bytes)))
            .Returns(("embedded.jpg", "light", "dark"));

        var result = await _metadataService.ExtractMetadataAsync(path);

        result.Failure.Should().BeNull();
        result.CoverArtUri.Should().Be("embedded.jpg");
    }

    [Fact]
    public async Task ExtractMetadataAsync_DirectoryArtTakesPriorityOverEmbeddedArt()
    {
        var embeddedPictureData = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var audioFilePath = CreateTestAudioFile("botharts.mp3", track =>
        {
            track.Title = "Both Arts Song";
            track.EmbeddedPictures.Add(PictureInfo.fromBinaryData(embeddedPictureData));
        });

        var coverJpgPath = Path.Combine(_tempDirectory, "cover.jpg");
        var directoryArtBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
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

        result.Should().Be(new LrcCache(LrcCachePath, audioPath).CachedPath("Own Artist", "Own Album", "Own Song"));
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
        var expectedPath = new LrcCache(LrcCachePath, audioPath).CachedPath("Synced Artist", null, "Synced Song");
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
            var filePath = CreateTestAudioFile("replaygain-culture.mp3", track =>
            {
                track.Title = "ReplayGain";
                track.AdditionalFields["CUSTOM"] = "Retained";
            });
            File.SetLastWriteTimeUtc(filePath, DateTime.UtcNow.AddDays(-1));
            using var database = new DbContextFactoryTestHelper();
            var song = new Song
            {
                FilePath = filePath,
                FileModifiedDate = File.GetLastWriteTimeUtc(filePath),
                Folder = new Folder { Path = _tempDirectory }
            };
            await using (var context = database.ContextFactory.CreateDbContext())
            {
                context.Songs.Add(song);
                await context.SaveChangesAsync();
            }

            var analyzer = Substitute.For<ILoudnessAnalyzer>();
            analyzer.AnalyzeAsync(filePath, Arg.Any<CancellationToken>()).Returns((-9.031, 0.5));
            var notifier = new LibraryNotifier();
            var changes = new List<LibraryChangeKind>();
            notifier.Changed += (_, change) => changes.Add(change.Kind);
            var service = new ReplayGainService(database.ContextFactory, analyzer, _metadataService, notifier,
                Substitute.For<ILogger<ReplayGainService>>());

            await service.ScanLibraryAsync();
            await service.ScanLibraryAsync();

            changes.Should().Equal(LibraryChangeKind.SongsChanged);
            await using var savedContext = database.ContextFactory.CreateDbContext();
            var savedSong = await savedContext.Songs.FindAsync(song.Id);
            savedSong!.FileModifiedDate.Should().Be(File.GetLastWriteTimeUtc(filePath));
            savedSong.ReplayGainTrackGain.Should().Be(-8.97);
            savedSong.ReplayGainTrackPeak.Should().Be(0.5);
            var tags = SongTags.Parse(savedSong.Tags);
            tags["REPLAYGAIN_TRACK_GAIN"].Should().Be("-8.97 dB");
            tags["REPLAYGAIN_TRACK_PEAK"].Should().Be("0.500000");
            tags["CUSTOM"].Should().Be("Retained");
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
    public void WriteReplayGain_SkipsFilesChangedSinceImport()
    {
        var file = CreateTestAudioFile("edited.mp3", track => track.AdditionalFields["REPLAYGAIN_TRACK_GAIN"] = "-7.20 dB");
        var modified = File.GetLastWriteTimeUtc(file);

        var result = _metadataService.WriteReplayGain(file, modified.AddSeconds(-1), -4, 0.5);

        result.Should().BeNull();
        new Track(file).AdditionalFields["REPLAYGAIN_TRACK_GAIN"].Should().Be("-7.20 dB");
    }

    [Fact]
    public void WriteReplayGain_WhenTheFileCantBeWritten_ReturnsOnlyTheCalculatedGain()
    {
        var missingFile = Path.Combine(_tempDirectory, "missing.mp3");

        var result = _metadataService.WriteReplayGain(missingFile, DateTime.UtcNow, -4, 0.5);

        result.Should().Be(new ReplayGainWrite(-4, 0.5));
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

        var expectedCachePath = new LrcCache(LrcCachePath, filePath).CachedPath("Artist A", "Multi Album", "Multi Artist Song");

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
