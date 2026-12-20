using MaterialColorUtilities.Score;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Memory;

namespace Nagi.Core.Artwork;

internal static class CoverColorQuantizer
{
    private const int MaxColors = 128;

    private const int Bits = 5;
    private const int Side = (1 << Bits) + 1;

    public static uint SeedColor(ReadOnlySpan<uint> pixels) => Scorer.Score(Quantize(pixels))[0];

    private static Dictionary<uint, uint> Quantize(ReadOnlySpan<uint> pixels)
    {
        using var storage = Configuration.Default.MemoryAllocator.Allocate<Moment>(Side * Side * Side, AllocationOptions.Clean);
        var totals = storage.Memory.Span;
        AddPixels(pixels, totals);
        Accumulate(totals, stackalloc Moment[Side]);
        return BuildPalette(totals, stackalloc Box[MaxColors], stackalloc double[MaxColors]);
    }

    private static void AddPixels(ReadOnlySpan<uint> pixels, Span<Moment> totals)
    {
        foreach (var pixel in pixels)
        {
            if (pixel >> 24 != 0xFF) continue;
            int r = (int)(pixel >> 16 & 0xFF), g = (int)(pixel >> 8 & 0xFF), b = (int)(pixel & 0xFF);
            totals[Index((r >> 8 - Bits) + 1, (g >> 8 - Bits) + 1, (b >> 8 - Bits) + 1)] += new Moment(1, r, g, b, r * r + g * g + b * b);
        }
    }

    private static void Accumulate(Span<Moment> totals, Span<Moment> area)
    {
        for (var r = 1; r < Side; r++)
        {
            area.Clear();
            for (var g = 1; g < Side; g++)
            {
                var line = default(Moment);
                for (var b = 1; b < Side; b++)
                {
                    var index = Index(r, g, b);
                    line += totals[index];
                    area[b] += line;
                    totals[index] = totals[index - Side * Side] + area[b];
                }
            }
        }
    }

    private static Dictionary<uint, uint> BuildPalette(ReadOnlySpan<Moment> totals, Span<Box> boxes, Span<double> variances)
    {
        boxes[0] = new Box(0, Side - 1, 0, Side - 1, 0, Side - 1);
        var image = Total(totals, boxes[0]);
        if (image.Count == 0) return [];
        variances[0] = image.Variance;
        var count = 1;
        while (count < MaxColors)
        {
            var next = 0;
            for (var i = 1; i < count; i++)
                if (variances[i] > variances[next]) next = i;
            if (variances[next] <= 0) break;

            var box = boxes[next];
            var whole = Total(totals, box);
            var best = 0.0;
            var bestCut = default((Box Low, Box High));
            for (var cut = box.R0 + 1; cut < box.R1; cut++)
                Consider(box with { R1 = cut }, box with { R0 = cut }, totals);
            for (var cut = box.G0 + 1; cut < box.G1; cut++)
                Consider(box with { G1 = cut }, box with { G0 = cut }, totals);
            for (var cut = box.B0 + 1; cut < box.B1; cut++)
                Consider(box with { B1 = cut }, box with { B0 = cut }, totals);

            void Consider(Box low, Box high, ReadOnlySpan<Moment> values)
            {
                var lower = Total(values, low);
                var upper = whole - lower;
                if (lower.Count == 0 || upper.Count == 0) return;

                var score = lower.SquaredSumOverCount + upper.SquaredSumOverCount;
                if (score <= best) return;
                best = score;
                bestCut = (low, high);
            }

            if (best == 0)
            {
                variances[next] = 0;
                continue;
            }

            boxes[next] = bestCut.Low;
            variances[next] = Total(totals, bestCut.Low).Variance;
            boxes[count] = bestCut.High;
            variances[count++] = Total(totals, bestCut.High).Variance;
        }

        var colors = new Dictionary<uint, uint>(count);
        foreach (var box in boxes[..count])
        {
            var total = Total(totals, box);
            var argb = 0xFF000000 | (uint)(total.R / total.Count) << 16 | (uint)(total.G / total.Count) << 8 | (uint)(total.B / total.Count);
            colors[argb] = colors.GetValueOrDefault(argb) + (uint)total.Count;
        }

        return colors;
    }

    private static Moment Total(ReadOnlySpan<Moment> totals, Box box) =>
        totals[Index(box.R1, box.G1, box.B1)] - totals[Index(box.R1, box.G1, box.B0)]
        - totals[Index(box.R1, box.G0, box.B1)] + totals[Index(box.R1, box.G0, box.B0)]
        - totals[Index(box.R0, box.G1, box.B1)] + totals[Index(box.R0, box.G1, box.B0)]
        + totals[Index(box.R0, box.G0, box.B1)] - totals[Index(box.R0, box.G0, box.B0)];

    private static int Index(int r, int g, int b) => (r * Side + g) * Side + b;

    private readonly record struct Box(int R0, int R1, int G0, int G1, int B0, int B1);

    private readonly record struct Moment(int Count, int R, int G, int B, double SquaredMagnitudes)
    {
        public double SquaredSumOverCount => ((double)R * R + (double)G * G + (double)B * B) / Count;

        public double Variance => SquaredMagnitudes - SquaredSumOverCount;

        public static Moment operator +(Moment a, Moment b) =>
            new(a.Count + b.Count, a.R + b.R, a.G + b.G, a.B + b.B, a.SquaredMagnitudes + b.SquaredMagnitudes);

        public static Moment operator -(Moment a, Moment b) =>
            new(a.Count - b.Count, a.R - b.R, a.G - b.G, a.B - b.B, a.SquaredMagnitudes - b.SquaredMagnitudes);
    }
}
