using System.Numerics;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Finds the finder patterns of QR codes (ISO/IEC 18004, 12): a row crosses them dark, light, dark 3 modules wide,
/// light, dark (1:1:3:1:1), and the column and row through their center confirm them.
/// </summary>
internal static class PatternFinder
{
    public static readonly int[] FinderRatios = [1, 1, 3, 1, 1];

    // How many times larger a side of a pattern can be than the other one: a symbol photographed at 60° looks twice as wide
    // as it is high, or as high as it is wide when it is turned
    private const double MaximumStretch = 2.6;

    public static List<PatternCenter> Find(BinaryImage image, int[] ratios, CancellationToken cancellationToken)
    {
        var modules = ratios.Sum();
        var centers = new List<PatternCenter>();
        var grid = new CenterGrid();
        var buffer = new int[image.RunBufferLength];
        var matches = new int[buffer.Length];
        for (var y = 0; y < image.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var runs = image.GetRowRuns(y, buffer);
            var x = 0;
            var next = 0;
            foreach (var last in matches.AsSpan(0, FindRatios(runs, ratios, modules, matches)))
            {
                // The end of the last run of the pattern
                for (; next <= last; next++)
                {
                    x += runs[next];
                }

                var counts = runs.Slice(last - 4, 5);
                var centerX = x - counts[4] - counts[3] - (counts[2] / 2.0);
                var total = counts[0] + counts[1] + counts[2] + counts[3] + counts[4];
                if (TryConfirm(image, centerX, y + 0.5, ratios, modules, total) is { } center)
                {
                    Add(centers, grid, center);
                }
            }
        }

        return centers;
    }

    /// <summary>Finds the groups of 5 runs, of which the first and the last ones are dark, that have the widths of a pattern.</summary>
    /// <param name="runs">The runs of a row, the first one light.</param>
    /// <param name="ratios">The widths of the runs of the pattern, in modules.</param>
    /// <param name="modules">The sum of the widths.</param>
    /// <param name="matches">Receives the index of the last run of each group.</param>
    /// <returns>The number of groups.</returns>
    internal static int FindRatios(ReadOnlySpan<int> runs, int[] ratios, int modules, Span<int> matches)
    {
        // The dark runs have an odd index
        const uint DarkRuns = 0b10101010;
        var count = 0;
        var i = 4;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= runs.Length - Vector256<int>.Count; i += Vector256<int>.Count)
            {
                var first = Vector256.Create(runs.Slice(i - 4, Vector256<int>.Count));
                var second = Vector256.Create(runs.Slice(i - 3, Vector256<int>.Count));
                var center = Vector256.Create(runs.Slice(i - 2, Vector256<int>.Count));
                var fourth = Vector256.Create(runs.Slice(i - 1, Vector256<int>.Count));
                var last = Vector256.Create(runs.Slice(i, Vector256<int>.Count));
                var total = first + second + center + fourth + last;
                var mismatches = Mismatches256(center, ratios[2], modules, total)
                    | Mismatches256(first, ratios[0], modules, total)
                    | Mismatches256(second, ratios[1], modules, total)
                    | Mismatches256(fourth, ratios[3], modules, total)
                    | Mismatches256(last, ratios[4], modules, total)
                    | Vector256.LessThan(total, Vector256.Create(modules));
                for (var bits = ~mismatches.ExtractMostSignificantBits() & DarkRuns; bits is not 0; bits &= bits - 1)
                {
                    matches[count++] = i + BitOperations.TrailingZeroCount(bits);
                }
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= runs.Length - Vector128<int>.Count; i += Vector128<int>.Count)
            {
                var first = Vector128.Create(runs.Slice(i - 4, Vector128<int>.Count));
                var second = Vector128.Create(runs.Slice(i - 3, Vector128<int>.Count));
                var center = Vector128.Create(runs.Slice(i - 2, Vector128<int>.Count));
                var fourth = Vector128.Create(runs.Slice(i - 1, Vector128<int>.Count));
                var last = Vector128.Create(runs.Slice(i, Vector128<int>.Count));
                var total = first + second + center + fourth + last;
                var mismatches = Mismatches128(center, ratios[2], modules, total)
                    | Mismatches128(first, ratios[0], modules, total)
                    | Mismatches128(second, ratios[1], modules, total)
                    | Mismatches128(fourth, ratios[3], modules, total)
                    | Mismatches128(last, ratios[4], modules, total)
                    | Vector128.LessThan(total, Vector128.Create(modules));
                if (mismatches == Vector128<int>.AllBitsSet)
                    continue;

                for (var bits = ~mismatches.ExtractMostSignificantBits() & (DarkRuns & 0b1111); bits is not 0; bits &= bits - 1)
                {
                    matches[count++] = i + BitOperations.TrailingZeroCount(bits);
                }
            }
        }

        for (i |= 1; i < runs.Length; i += 2)
        {
            if (MatchesRatios(runs.Slice(i - 4, 5), ratios, modules))
            {
                matches[count++] = i;
            }
        }

        return count;

        static Vector256<int> Mismatches256(Vector256<int> counts, int ratio, int modules, Vector256<int> total)
            => Vector256.GreaterThan(Vector256.Abs((counts * modules) - (total * ratio)) * ToleranceScale, total * GetTolerance(ratio));

        static Vector128<int> Mismatches128(Vector128<int> counts, int ratio, int modules, Vector128<int> total)
            => Vector128.GreaterThan(Vector128.Abs((counts * modules) - (total * ratio)) * ToleranceScale, total * GetTolerance(ratio));
    }

    // Each run is as wide as its number of modules, within 0.6 module, or 1.5 modules for the center of a pattern, 3 modules
    // wide. The width of a module is a fraction of the total: both sides are multiplied by the number of modules.
    private const int ToleranceScale = 10;

    private static int GetTolerance(int ratio) => ratio is 1 ? 6 : 15;

    private static bool MatchesRatios(ReadOnlySpan<int> counts, int[] ratios, int modules)
    {
        // The center is the widest run of the pattern, and the one that rejects the most runs
        var total = counts[0] + counts[1] + counts[2] + counts[3] + counts[4];
        return total >= modules
            && Matches(counts[2], ratios[2], modules, total)
            && Matches(counts[0], ratios[0], modules, total)
            && Matches(counts[1], ratios[1], modules, total)
            && Matches(counts[3], ratios[3], modules, total)
            && Matches(counts[4], ratios[4], modules, total);

        static bool Matches(int count, int ratio, int modules, int total)
            => Math.Abs((count * modules) - (ratio * total)) * ToleranceScale <= GetTolerance(ratio) * total;
    }

    // The column through the center must cross the pattern too, with about the same size; then the row through the center
    // of the column gives the center of the pattern
    private static PatternCenter? TryConfirm(BinaryImage image, double x, double y, int[] ratios, int modules, int horizontalTotal)
    {
        var columnCenter = CrossCheck(image, x, y, vertical: true, ratios, modules, horizontalTotal);
        if (columnCenter is not { } centerY)
            return null;

        var rowCenter = CrossCheck(image, x, centerY.Center, vertical: false, ratios, modules, horizontalTotal);
        if (rowCenter is not { } centerX)
            return null;

        var moduleSize = (centerX.Total + centerY.Total) / 2.0 / modules;
        return new PatternCenter(centerX.Center, centerY.Center, moduleSize, 1);
    }

    private static (double Center, int Total)? CrossCheck(BinaryImage image, double x, double y, bool vertical, int[] ratios, int modules, int expectedTotal)
    {
        var px = (int)Math.Floor(x);
        var py = (int)Math.Floor(y);
        if (!image.IsDark(px, py))
            return null;

        // From the center: the center run, then two runs on each side
        var pixels = image.Pixels;
        var center = (py * image.Width) + px;
        var stride = vertical ? image.Width : 1;
        var (position, length) = vertical ? (py, image.Height) : (px, image.Width);
        var limit = (int)(expectedTotal * MaximumStretch);
        Span<int> counts = stackalloc int[5];
        if (!TryCountRuns(pixels, center, -stride, Math.Min(position + 1, limit), position + 1, out var centerBefore, out counts[1], out counts[0])
            || !TryCountRuns(pixels, center, stride, Math.Min(length - position, limit), length - position, out var centerAfter, out counts[3], out counts[4]))
        {
            return null;
        }

        // The pixel of the center is in both halves
        counts[2] = centerBefore + centerAfter - 1;
        if (!MatchesRatios(counts, ratios, modules))
            return null;

        var total = counts[0] + counts[1] + counts[2] + counts[3] + counts[4];
        if (total > expectedTotal * MaximumStretch || expectedTotal > total * MaximumStretch)
            return null;

        var centerOffset = 1 - centerBefore + (counts[2] / 2.0);
        return (position + centerOffset, total);
    }

    // Counts the pixels of the dark, light and dark runs from a pixel, among a number of pixels. The last run must be followed
    // by a light pixel, or by the edge of the image.
    private static bool TryCountRuns(ReadOnlySpan<byte> pixels, int start, int step, int limit, int available, out int center, out int light, out int dark)
    {
        light = 0;
        dark = 0;
        var offset = 0;
        var index = start;
        for (; offset < limit && pixels[index] is not 0; offset++)
        {
            index += step;
        }

        center = offset;
        for (; offset < limit && pixels[index] is 0; offset++)
        {
            index += step;
        }

        light = offset - center;
        for (; offset < limit && pixels[index] is not 0; offset++)
        {
            index += step;
        }

        dark = offset - center - light;
        return light > 0 && dark > 0 && (offset == available || pixels[index] is 0);
    }

    // Merges the detections of the same pattern on consecutive rows
    private static void Add(List<PatternCenter> centers, CenterGrid grid, PatternCenter center)
    {
        var index = grid.FindFirst(center.X, center.Y, index =>
        {
            var existing = centers[index];
            return Math.Abs(existing.X - center.X) <= existing.ModuleSize * 1.5 && Math.Abs(existing.Y - center.Y) <= existing.ModuleSize * 1.5 && Math.Abs(existing.ModuleSize - center.ModuleSize) <= existing.ModuleSize * 0.5;
        });

        if (index < 0)
        {
            grid.Add(centers.Count, center.X, center.Y, center.ModuleSize * 1.5);
            centers.Add(center);
            return;
        }

        var existing = centers[index];
        var count = existing.Count + 1;
        var merged = new PatternCenter(
            ((existing.X * existing.Count) + center.X) / count,
            ((existing.Y * existing.Count) + center.Y) / count,
            ((existing.ModuleSize * existing.Count) + center.ModuleSize) / count,
            count);
        grid.Move(index, (existing.X, existing.Y, existing.ModuleSize * 1.5), (merged.X, merged.Y, merged.ModuleSize * 1.5));
        centers[index] = merged;
    }
}
