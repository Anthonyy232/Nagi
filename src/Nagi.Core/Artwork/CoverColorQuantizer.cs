using MaterialColorUtilities.Score;

namespace Nagi.Core.Artwork;

/// <summary>
///     Picks a cover's seed colour: Wu's quantizer splits the pixels into boxes of like colours, and MaterialColorUtilities'
///     scorer picks the box colour that is both common and colourful.
/// </summary>
internal static class CoverColorQuantizer
{
    private const int MaxColors = 128;

    // Picks as well as 5 bits for a fraction of the work.
    private const int Bits = 4;
    private const int Side = (1 << Bits) + 1;

    public static uint SeedColor(uint[] pixels) => Scorer.Score(Quantize(pixels))[0];

    private static Dictionary<uint, uint> Quantize(uint[] pixels)
    {
        // Running totals from the origin, with an empty plane on each low side, so a box's total is eight lookups.
        var totals = new Moment[Side * Side * Side];
        foreach (var pixel in pixels)
        {
            // A transparent background doesn't show.
            if (pixel >> 24 != 0xFF) continue;
            int r = (int)(pixel >> 16 & 0xFF), g = (int)(pixel >> 8 & 0xFF), b = (int)(pixel & 0xFF);
            totals[Index((r >> 8 - Bits) + 1, (g >> 8 - Bits) + 1, (b >> 8 - Bits) + 1)] += new Moment(1, r, g, b, r * r + g * g + b * b);
        }

        for (var r = 1; r < Side; r++)
        {
            for (var g = 1; g < Side; g++)
            {
                for (var b = 1; b < Side; b++)
                {
                    totals[Index(r, g, b)] += totals[Index(r - 1, g, b)] + totals[Index(r, g - 1, b)] + totals[Index(r, g, b - 1)]
                        - totals[Index(r - 1, g - 1, b)] - totals[Index(r - 1, g, b - 1)] - totals[Index(r, g - 1, b - 1)]
                        + totals[Index(r - 1, g - 1, b - 1)];
                }
            }
        }

        var boxes = new List<Box> { new(0, Side - 1, 0, Side - 1, 0, Side - 1) };
        if (Total(totals, boxes[0]).Count == 0) return [];
        var variances = new List<double> { Total(totals, boxes[0]).Variance };
        while (boxes.Count < MaxColors)
        {
            var next = variances.IndexOf(variances.Max());
            if (variances[next] <= 0) break;

            // The cut leaving the least variance in the two halves.
            var whole = Total(totals, boxes[next]);
            var best = 0.0;
            var bestCut = default((Box Low, Box High));
            foreach (var (low, high) in Cuts(boxes[next]))
            {
                var lower = Total(totals, low);
                var upper = whole - lower;
                if (lower.Count == 0 || upper.Count == 0) continue;

                var score = lower.SquaredSumOverCount + upper.SquaredSumOverCount;
                if (score > best)
                {
                    best = score;
                    bestCut = (low, high);
                }
            }

            if (best == 0)
            {
                variances[next] = 0;
                continue;
            }

            boxes[next] = bestCut.Low;
            variances[next] = Total(totals, bestCut.Low).Variance;
            boxes.Add(bestCut.High);
            variances.Add(Total(totals, bestCut.High).Variance);
        }

        var colors = new Dictionary<uint, uint>();
        foreach (var box in boxes)
        {
            var total = Total(totals, box);
            var argb = 0xFF000000 | (uint)(total.R / total.Count) << 16 | (uint)(total.G / total.Count) << 8 | (uint)(total.B / total.Count);
            colors[argb] = colors.GetValueOrDefault(argb) + (uint)total.Count;
        }

        return colors;
    }

    private static IEnumerable<(Box Low, Box High)> Cuts(Box box)
    {
        for (var cut = box.R0 + 1; cut < box.R1; cut++) yield return (box with { R1 = cut }, box with { R0 = cut });
        for (var cut = box.G0 + 1; cut < box.G1; cut++) yield return (box with { G1 = cut }, box with { G0 = cut });
        for (var cut = box.B0 + 1; cut < box.B1; cut++) yield return (box with { B1 = cut }, box with { B0 = cut });
    }

    private static Moment Total(Moment[] totals, Box box) =>
        totals[Index(box.R1, box.G1, box.B1)] - totals[Index(box.R1, box.G1, box.B0)]
        - totals[Index(box.R1, box.G0, box.B1)] + totals[Index(box.R1, box.G0, box.B0)]
        - totals[Index(box.R0, box.G1, box.B1)] + totals[Index(box.R0, box.G1, box.B0)]
        + totals[Index(box.R0, box.G0, box.B1)] - totals[Index(box.R0, box.G0, box.B0)];

    private static int Index(int r, int g, int b) => (r * Side + g) * Side + b;

    // Exclusive low bounds, inclusive high ones.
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
