using System.Security.Cryptography;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Platform;
using NSubstitute;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Nagi.Core.Tests.Artwork;

public class ImageSharpProcessorTests
{
    private const string AlbumArtPath = "C:\\cache\\art";
    private readonly IFileSystemService _fileSystem;
    private readonly ImageSharpProcessor _imageProcessor;

    public ImageSharpProcessorTests()
    {
        var pathConfig = Substitute.For<IPathConfiguration>();
        _fileSystem = Substitute.For<IFileSystemService>();
        _fileSystem.CreateFile(Arg.Any<string>()).Returns(_ => new MemoryStream());
        var logger = Substitute.For<ILogger<ImageSharpProcessor>>();

        pathConfig.AlbumArtCachePath.Returns(AlbumArtPath);

        _imageProcessor = new ImageSharpProcessor(pathConfig, _fileSystem, logger);
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_WhenFileAlreadyExists_SkipsSaveAndExtractsColors()
    {
        var pictureData = CreateTestImageBytes();
        var contentHash = GenerateContentHash(pictureData);
        var cachedPath = Path.Combine(AlbumArtPath, $"{contentHash}.abcdef.123456.fetched.jpg");
        _fileSystem.EnumerateFiles(AlbumArtPath, $"{contentHash}.*.fetched.jpg").Returns(Matches());

        IEnumerable<string> Matches()
        {
            yield return cachedPath;
            throw new IOException("Listing interrupted after a matching cover.");
        }

        var (uri, lightSwatch, darkSwatch) =
            await _imageProcessor.SaveCoverArtAndExtractColorsAsync(pictureData);

        uri.Should().Be(cachedPath);
        lightSwatch.Should().Be("abcdef");
        darkSwatch.Should().Be("123456");
        _fileSystem.DidNotReceive().CreateFile(Arg.Any<string>());
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_ConcurrentCopiesShareOneLookupAndWrite()
    {
        var picture = CreateTestImageBytes();
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fileSystem.CreateFile(Arg.Any<string>()).Returns(_ => new PendingOutput(written.Task));

        var first = _imageProcessor.SaveCoverArtAndExtractColorsAsync(picture);
        var second = _imageProcessor.SaveCoverArtAndExtractColorsAsync(picture.ToArray());
        written.SetResult();

        var saved = await first;
        saved.uri.Should().NotBeNull();
        (await second).Should().Be(saved);
        _fileSystem.Received(1).EnumerateFiles(AlbumArtPath, Arg.Any<string>());
        _fileSystem.Received(1).CreateFile(Arg.Any<string>());
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_WhenTheCacheCannotBeListed_SavesTheImage()
    {
        _fileSystem.EnumerateFiles(AlbumArtPath, Arg.Any<string>()).Returns(_ => throw new DirectoryNotFoundException());

        var (uri, _, _) = await _imageProcessor.SaveCoverArtAndExtractColorsAsync(CreateTestImageBytes());

        uri.Should().EndWith(".fetched.jpg");
        _fileSystem.Received(1).MoveFile(Arg.Any<string>(), uri!, true);
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_WithDistinctLargePngs_SavesEveryConcurrentImage()
    {
        var pictures = Enumerable.Range(0, 4).Select(index =>
            CreateTestImageBytes(width: 4000 + index, height: 4000)).ToArray();

        var results = await Task.WhenAll(pictures.Select(data => Task.Run(() =>
            _imageProcessor.SaveCoverArtAndExtractColorsAsync(data))));

        results.Select(result => result.uri).Should().OnlyContain(uri => uri != null)
            .And.OnlyHaveUniqueItems();
        _fileSystem.Received(4).CreateFile(Arg.Any<string>());
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_WithInvalidImageData_ReturnsNullValues()
    {
        var invalidPictureData = new byte[] { 1, 2, 3, 4 };

        var (uri, lightSwatch, darkSwatch) =
            await _imageProcessor.SaveCoverArtAndExtractColorsAsync(invalidPictureData);

        uri.Should().BeNull();
        lightSwatch.Should().BeNull();
        darkSwatch.Should().BeNull();
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_WhenTheStreamIsFull_DiscardsOnlyTheTemporaryFile()
    {
        _fileSystem.CreateFile(Arg.Any<string>()).Returns(_ => new MemoryStream(new byte[4]));
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);

        var result = await _imageProcessor.SaveCoverArtAndExtractColorsAsync(CreateTestImageBytes(60, 60));

        result.Should().Be((null, null, null));
        _fileSystem.DidNotReceive().MoveFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        _fileSystem.Received(1).DeleteFile(Arg.Is<string>(path => path.EndsWith(".tmp")));
        _fileSystem.DidNotReceive().DeleteFile(Arg.Is<string>(path => !path.EndsWith(".tmp")));
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_WhenMoveFails_DoesNotReturnMissingImageAndCanRetry()
    {
        var pictureData = CreateTestImageBytes();
        _fileSystem.FileExists(Arg.Is<string>(path => path.EndsWith(".tmp"))).Returns(true);
        var failMove = true;
        _fileSystem.When(fs => fs.MoveFile(Arg.Any<string>(), Arg.Any<string>(), true))
            .Do(_ =>
            {
                if (failMove) throw new IOException("Destination unavailable");
            });

        var failed = await _imageProcessor.SaveCoverArtAndExtractColorsAsync(pictureData);

        failed.Should().Be((null, null, null));
        _fileSystem.Received(1).DeleteFile(Arg.Is<string>(path => path.EndsWith(".tmp")));

        failMove = false;
        var retried = await _imageProcessor.SaveCoverArtAndExtractColorsAsync(pictureData);

        retried.uri.Should().NotBeNull();
        _fileSystem.Received(2).MoveFile(Arg.Any<string>(), Arg.Any<string>(), true);
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_PreservesRedAndBlueChannels()
    {
        var pictureData = CreateTestImageBytes(20, 10);
        using var savedImage = new MemoryStream();
        _fileSystem.CreateFile(Arg.Any<string>()).Returns(savedImage);

        var (_, light, dark) = await _imageProcessor.SaveCoverArtAndExtractColorsAsync(pictureData);

        using var image = Image.Load<Rgba32>(savedImage.ToArray());
        image[0, 0].R.Should().BeGreaterThan(240);
        image[0, 0].B.Should().BeLessThan(15);
        var palette = MaterialColorUtilities.Palettes.CorePalette.ContentOf(0xFFFF0000);
        light.Should().Be((new MaterialColorUtilities.Schemes.LightSchemeMapper().Map(palette).Primary & 0x00FFFFFF).ToString("x6"));
        dark.Should().Be((new MaterialColorUtilities.Schemes.DarkSchemeMapper().Map(palette).Primary & 0x00FFFFFF).ToString("x6"));
    }

    [Fact]
    public async Task SaveCoverArtAndExtractColorsAsync_WithPng_SavesLossyJpegRatherThanSourceQuality()
    {
        using var savedImage = new MemoryStream();
        _fileSystem.CreateFile(Arg.Any<string>()).Returns(savedImage);

        await _imageProcessor.SaveCoverArtAndExtractColorsAsync(CreateTestImageBytes(800, 800));

        var jpeg = Image.Identify(savedImage.ToArray()).Metadata.GetJpegMetadata();
        jpeg.Quality.Should().BeLessThan(100);
        jpeg.ColorType.Should().NotBe(JpegColorType.Rgb);
    }

    [Fact]
    public async Task ProcessImageBytesAsync_WhenImageIsWithinBounds_ReturnsOriginalBytes()
    {
        var imageData = CreateTestImageBytes();

        var result = await _imageProcessor.ProcessImageBytesAsync(imageData);

        result.Should().Equal(imageData);
    }

    [Fact]
    public async Task ProcessImageBytesAsync_WhenImageExceedsBounds_ResizesToMaxDimension()
    {
        var imageData = CreateTestImageBytes(width: 1200, height: 600);

        var result = await _imageProcessor.ProcessImageBytesAsync(imageData);

        result.Should().NotEqual(imageData);
        using var image = Image.Load<Rgba32>(result);
        image.Width.Should().Be(600);
        image.Height.Should().Be(300);
    }

    private sealed class PendingOutput(Task completed) : MemoryStream
    {
        public override async ValueTask DisposeAsync()
        {
            await completed;
            await base.DisposeAsync();
        }
    }

    private static byte[] CreateTestImageBytes()
    {
        return Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    }

    private static byte[] CreateTestImageBytes(int width, int height)
    {
        using var image = new Image<Rgba32>(width, height, new Rgba32(255, 0, 0));
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private static string GenerateContentHash(byte[] pictureData)
    {
        var hashBytes = SHA256.HashData(pictureData);
        return Convert.ToHexStringLower(hashBytes);
    }
}
