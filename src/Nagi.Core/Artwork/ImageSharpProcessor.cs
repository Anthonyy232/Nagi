using System.Collections.Concurrent;
using System.Security.Cryptography;
using MaterialColorUtilities.Palettes;
using MaterialColorUtilities.Schemes;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Nagi.Core.Artwork;

public class ImageSharpProcessor : IImageProcessor
{
    private const int CachedImageMaxDimension = 600;

    private const int ColorExtractionDimension = 112;

    private const int MaxImageSharpActiveAllocationMegabytes = 128;
    private static readonly SemaphoreSlim DecodeGate = new(1, 1);

    // Left unset, both come from the source: quality 100 and RGB for a PNG.
    private static readonly JpegEncoder CachedJpegEncoder = new() { Quality = 85, ColorType = JpegColorType.YCbCrRatio420 };

    private readonly string _albumArtStoragePath;
    private readonly IFileSystemService _fileSystem;
    private readonly ILogger<ImageSharpProcessor> _logger;

    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _inFlightSaves = new();

    static ImageSharpProcessor()
    {
        Configuration.Default.MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            MaximumPoolSizeMegabytes = 32,
            AccumulativeAllocationLimitMegabytes = MaxImageSharpActiveAllocationMegabytes
        });
    }

    public ImageSharpProcessor(IPathConfiguration pathConfig, IFileSystemService fileSystem,
        ILogger<ImageSharpProcessor> logger)
    {
        _fileSystem = fileSystem;
        _logger = logger;
        _albumArtStoragePath = pathConfig.AlbumArtCachePath;
    }

    public async Task<(string? uri, string? lightSwatchId, string? darkSwatchId)> SaveCoverArtAndExtractColorsAsync(
        byte[] pictureData)
    {
        if (pictureData.Length == 0)
            return (null, null, null);

        try
        {
            var contentHash = Convert.ToHexStringLower(SHA256.HashData(pictureData));

            var save = _inFlightSaves.GetOrAdd(contentHash, static (hash, args) =>
                new Lazy<Task<string>>(() => args.Owner.FindOrSaveAsync(hash, args.Data)), (Owner: this, Data: pictureData));
            try
            {
                var path = await save.Value.ConfigureAwait(false);
                var (lightHex, darkHex) = ParseColorsFromFilename(path);
                return (path, lightHex, darkHex);
            }
            finally
            {
                _inFlightSaves.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(contentHash, save));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save cover art and extract colors.");
            return (null, null, null);
        }
    }

    private string? FindCachedFileByHash(string contentHash)
    {
        try
        {
            var searchPattern = $"{contentHash}.*{CachedImageKind.Fetched.Suffix()}.jpg";
            var matches = _fileSystem.GetFiles(_albumArtStoragePath, searchPattern);
            return matches.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Error searching for cached file with hash {Hash}", contentHash);
            return null;
        }
    }

    private static (string? lightHex, string? darkHex) ParseColorsFromFilename(string filePath)
    {
        var filename = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(filePath.AsSpan()));
        var dark = filename.LastIndexOf('.');
        if (dark < 0) return (null, null);
        var light = filename[..dark].LastIndexOf('.');
        return light < 0 ? (null, null) : (filename[(light + 1)..dark].ToString(), filename[(dark + 1)..].ToString());
    }

    private async Task<string> FindOrSaveAsync(string contentHash, byte[] pictureData)
    {
        var existingFile = FindCachedFileByHash(contentHash);
        if (existingFile != null)
            return existingFile;

        using var image = await LoadImageAsync(pictureData, CachedImageMaxDimension).ConfigureAwait(false);

        var (lightHex, darkHex) = ExtractColorsFromLoadedImage(image);

        var safeLight = lightHex ?? "000000";
        var safeDark = darkHex ?? "000000";
        var baseFileName = $"{contentHash}.{safeLight}.{safeDark}";

        return await ImageStorageHelper.SaveImageAsync(_fileSystem, _albumArtStoragePath,
            baseFileName, CachedImageKind.Fetched, async path =>
            {
                await using var output = new BufferedStream(_fileSystem.CreateFile(path), 32 * 1024);
                EncodeCachedJpeg(image, output);
            }).ConfigureAwait(false);
    }

    private (string? lightHex, string? darkHex) ExtractColorsFromLoadedImage(Image<Bgra32> originalImage)
    {
        try
        {
            using var colorImage = originalImage.Clone(x => x.Resize(new ResizeOptions
            {
                Size = new Size(ColorExtractionDimension, ColorExtractionDimension),
                Mode = ResizeMode.Max
            }));

            using var pixels = colorImage.Configuration.MemoryAllocator.Allocate<uint>(colorImage.Width * colorImage.Height);
            // Read as little-endian integers, BGRA bytes are MaterialColorUtilities' ARGB values.
            colorImage.CopyPixelDataTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.Memory.Span));

            var corePalette = CorePalette.ContentOf(CoverColorQuantizer.SeedColor(pixels.Memory.Span));
            var lightScheme = new LightSchemeMapper().Map(corePalette);
            var darkScheme = new DarkSchemeMapper().Map(corePalette);

            var lightHex = (lightScheme.Primary & 0x00FFFFFF).ToString("x6");
            var darkHex = (darkScheme.Primary & 0x00FFFFFF).ToString("x6");

            return (lightHex, darkHex);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to extract colors from album art.");
            return (null, null);
        }
    }

    public async Task<byte[]> ProcessImageBytesAsync(byte[] imageData)
    {
        if (imageData.Length == 0) return imageData;

        try
        {
            var imageInfo = Image.Identify(CreateDecoderOptions(), imageData);
            if (imageInfo.Width <= CachedImageMaxDimension && imageInfo.Height <= CachedImageMaxDimension)
                return imageData;

            using var image = await LoadImageAsync(imageData, CachedImageMaxDimension).ConfigureAwait(false);
            using var output = new MemoryStream();
            EncodeCachedJpeg(image, output);
            var resized = output.ToArray();
            _logger.LogDebug("Resized image from {OrigWidth}x{OrigHeight} to {Width}x{Height}",
                imageInfo.Width, imageInfo.Height, image.Width, image.Height);
            return resized;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process image, returning original bytes.");
            return imageData;
        }
    }

    private static void EncodeCachedJpeg(Image<Bgra32> image, Stream output)
    {
        // The decoder's target size is only a hint, and some formats still decode at full size.
        if (image.Width > CachedImageMaxDimension || image.Height > CachedImageMaxDimension)
        {
            image.Mutate(x => x.Resize(new ResizeOptions
            {
                Size = new Size(CachedImageMaxDimension, CachedImageMaxDimension),
                Mode = ResizeMode.Max
            }));
        }

        image.SaveAsJpeg(output, CachedJpegEncoder);
    }

    private static async Task<Image<Bgra32>> LoadImageAsync(byte[] imageData, int maxDimension)
    {
        // PNG decoding can allocate a full-size frame before resizing within the shared memory limit.
        await DecodeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            return Image.Load<Bgra32>(CreateDecoderOptions(maxDimension), imageData);
        }
        finally
        {
            DecodeGate.Release();
        }
    }

    private static DecoderOptions CreateDecoderOptions(int? maxDimension = null)
    {
        return new DecoderOptions
        {
            ColorProfileHandling = ColorProfileHandling.Convert,
            MaxFrames = 1,
            TargetSize = maxDimension.HasValue ? new Size(maxDimension.Value, maxDimension.Value) : null
        };
    }
}
