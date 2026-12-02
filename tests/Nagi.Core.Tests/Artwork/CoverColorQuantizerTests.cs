using AwesomeAssertions;
using MaterialColorUtilities.ColorAppearance;
using Nagi.Core.Artwork;
using Xunit;

namespace Nagi.Core.Tests.Artwork;

public class CoverColorQuantizerTests
{
    private const int PixelCount = 112 * 112;

    [Theory]
    [InlineData(0xFFC62828u)]
    [InlineData(0xFF2E7D32u)]
    [InlineData(0xFF1565C0u)]
    [InlineData(0xFFF9A825u)]
    public void SeedColor_TakesTheHueOfAColourThatFillsTheCover(uint color)
    {
        var random = new Random(1);
        var pixels = Enumerable.Range(0, PixelCount).Select(_ => Jitter(color, random)).ToArray();

        HueDistance(CoverColorQuantizer.SeedColor(pixels), color).Should().BeLessThan(10);
    }

    [Fact]
    public void SeedColor_PrefersASmallColourfulPatchToALargeGreyBackground()
    {
        const uint blue = 0xFF1E88E5;
        var random = new Random(2);
        var pixels = Enumerable.Range(0, PixelCount)
            .Select(i => i % 10 == 0 ? Jitter(blue, random) : Jitter(0xFF808080, random)).ToArray();

        HueDistance(CoverColorQuantizer.SeedColor(pixels), blue).Should().BeLessThan(10);
    }

    [Fact]
    public void SeedColor_PicksOneOfTwoColoursRatherThanTheirMix()
    {
        const uint red = 0xFFD32F2F, blue = 0xFF1976D2;
        var random = new Random(3);
        var pixels = Enumerable.Range(0, PixelCount).Select(i => Jitter(i < PixelCount / 2 ? red : blue, random)).ToArray();

        var seed = CoverColorQuantizer.SeedColor(pixels);

        Math.Min(HueDistance(seed, red), HueDistance(seed, blue)).Should().BeLessThan(10);
    }

    [Fact]
    public void SeedColor_FallsBackToTheScorersBlueForAGreyCover()
    {
        var random = new Random(4);
        var pixels = Enumerable.Range(0, PixelCount)
            .Select(_ => 0xFF000000 | (uint)random.Next(256) * 0x010101).ToArray();

        CoverColorQuantizer.SeedColor(pixels).Should().Be(0xFF4285F4);
    }

    [Fact]
    public void SeedColor_IgnoresTransparentPixels()
    {
        const uint red = 0xFFD32F2F;
        var random = new Random(5);
        var pixels = Enumerable.Range(0, PixelCount).Select(i => i % 10 == 0 ? Jitter(red, random) : 0x001976D2u).ToArray();

        HueDistance(CoverColorQuantizer.SeedColor(pixels), red).Should().BeLessThan(10);
    }

    [Fact]
    public void SeedColor_FallsBackToTheScorersBlueForATransparentCover()
    {
        CoverColorQuantizer.SeedColor(new uint[PixelCount]).Should().Be(0xFF4285F4);
    }

    private static uint Jitter(uint color, Random random)
    {
        int Channel(int shift) => Math.Clamp((int)(color >> shift & 0xFF) + random.Next(-12, 13), 0, 255);
        return 0xFF000000 | (uint)Channel(16) << 16 | (uint)Channel(8) << 8 | (uint)Channel(0);
    }

    private static double HueDistance(uint a, uint b)
    {
        var distance = Math.Abs(Hct.FromInt(a).Hue - Hct.FromInt(b).Hue);
        return Math.Min(distance, 360 - distance);
    }
}
