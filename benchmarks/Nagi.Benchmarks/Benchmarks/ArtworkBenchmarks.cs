using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Artwork;
using Nagi.Core.Platform;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class ArtworkBenchmarks : IDisposable
{
    private readonly uint[] _pixels = new uint[112 * 112];
    private DirectoryInfo _root = null!;
    private ImageSharpProcessor _images = null!;
    private byte[] _jpeg = [];

    [GlobalSetup]
    public void Setup()
    {
        _root = Directory.CreateTempSubdirectory("NagiArtwork-");
        _images = new ImageSharpProcessor(new PathConfiguration(_root.FullName), new FileSystemService(),
            NullLogger<ImageSharpProcessor>.Instance);
        var random = new Random(96);
        using var cover = new Image<Bgra32>(600, 600);
        for (var y = 0; y < cover.Height; y++)
        {
            for (var x = 0; x < cover.Width; x++)
            {
                var tint = (x - 260) * (x - 260) + (y - 210) * (y - 210) < 160 * 160 ? 90 : 0;
                cover[x, y] = new Bgra32((byte)(x / 4 + tint + random.Next(15)), (byte)(y / 3 + random.Next(30)),
                    (byte)(200 - tint + random.Next(30)));
            }
        }

        using var buffer = new MemoryStream();
        cover.SaveAsJpeg(buffer, new JpegEncoder { Quality = 90 });
        _jpeg = buffer.ToArray();
        cover.Mutate(image => image.Resize(112, 112));
        cover.CopyPixelDataTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(_pixels.AsSpan()));
    }

    [Benchmark]
    public uint ThemeColor() => CoverColorQuantizer.SeedColor(_pixels);

    [Benchmark]
    public async Task CacheCover()
    {
        var (path, light, dark) = await _images.SaveCoverArtAndExtractColorsAsync(_jpeg);
        if (path is null || light is null || dark is null || !File.Exists(path))
            throw new InvalidOperationException("Cached artwork or colors missing.");
        File.Delete(path);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        if (_root is not null && Directory.Exists(_root.FullName)) _root.Delete(true);
    }
}
