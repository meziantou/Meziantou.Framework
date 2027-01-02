using System.Numerics;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Finds the finder patterns of QR codes (ISO/IEC 18004, 12): a row crosses them dark, light, dark 3 modules wide,
/// light, dark (1:1:3:1:1), and the column and row through their center confirm them.
/// </summary>
internal static class PatternFinder
{
    // The width of a pattern, in modules
    private const int Modules = 7;

    // How many times larger a side of a pattern can be than the other one: a symbol photographed at 60° looks twice as wide
    // as it is high, or as high as it is wide when it is turned
    private const double MaximumStretch = 2.6;

    public static List<PatternCenter> Find(BinaryImage image, CancellationToken cancellationToken)
    {
        return image.Width <= MaximumUInt16Width ? Find<ushort>(image, cancellationToken) : Find<int>(image, cancellationToken);
    }

    // The type holds the columns of the image: more of the smallest numbers are in a vector
    private static List<PatternCenter> Find<T>(BinaryImage image, CancellationToken cancellationToken)
        where T : struct, IBinaryInteger<T>
    {
        var centers = new MergedCenters();

        // The edges of the runs of a row, from the left of the image to its right: the first run is light
        var edges = new T[image.Width + 2];
        var matches = new int[edges.Length];
        var rowCenters = new List<PatternCenter>();
        for (var y = 0; y < image.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A generated image repeats each row over the height of a module, and the blank areas of a page too: the same row
            // crosses the same patterns, in the same runs of their columns
            if (y > 0 && image.GetRow(y).SequenceEqual(image.GetRow(y - 1)))
            {
                foreach (var center in rowCenters)
                {
                    centers.Add(center);
                }

                continue;
            }

            rowCenters.Clear();
            var changes = image.GetRowChanges(y, edges.AsSpan(1));
            edges[changes + 1] = T.CreateTruncating(image.Width);
            foreach (var last in matches.AsSpan(0, FindRatios<T>(edges.AsSpan(0, changes + 2), matches)))
            {
                var start = int.CreateTruncating(edges[last - 4]);
                var centerStart = int.CreateTruncating(edges[last - 2]);
                var centerEnd = int.CreateTruncating(edges[last - 1]);
                var end = int.CreateTruncating(edges[last + 1]);
                var centerX = centerEnd - ((centerEnd - centerStart) / 2.0);
                if (TryConfirm(image, centerX, y + 0.5, end - start) is { } center)
                {
                    rowCenters.Add(center);
                    centers.Add(center);
                }
            }
        }

        return centers.Centers;
    }

    // Each run is as wide as its number of modules, within 0.6 module, or 1.5 modules for the center of the pattern, 3 modules
    // wide. A module is a seventh of the total: from 2/35 to 8/35 of the total for a run of a module, and from 3/14 to 9/14 for
    // the center.
    private const int SideScale = 35;
    private const int MinimumSide = 2;
    private const int MaximumSide = 8;
    private const int CenterScale = 14;
    private const int MinimumCenter = 3;
    private const int MaximumCenter = 9;

    // The products of the widths, up to the one of the image, fit in 16 bits
    internal const int MaximumUInt16Width = ushort.MaxValue / SideScale;

    /// <summary>Finds the groups of 5 runs, of which the first and the last ones are dark, that have the widths of a pattern.</summary>
    /// <param name="edges">The edges of the runs of a row: the start of each run, the first one light, then the end of the last one.</param>
    /// <param name="matches">Receives the index of the last run of each group.</param>
    /// <returns>The number of groups.</returns>
    internal static int FindRatios<T>(ReadOnlySpan<T> edges, Span<int> matches)
        where T : struct, IBinaryInteger<T>
    {
        // The dark runs have an odd index
        const uint DarkRuns = 0xAAAA_AAAA;
        var count = 0;
        var i = 4;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i < edges.Length - Vector256<T>.Count; i += Vector256<T>.Count)
            {
                var edge0 = Vector256.Create(edges.Slice(i - 4, Vector256<T>.Count));
                var edge1 = Vector256.Create(edges.Slice(i - 3, Vector256<T>.Count));
                var edge2 = Vector256.Create(edges.Slice(i - 2, Vector256<T>.Count));
                var edge3 = Vector256.Create(edges.Slice(i - 1, Vector256<T>.Count));
                var edge4 = Vector256.Create(edges.Slice(i, Vector256<T>.Count));
                var edge5 = Vector256.Create(edges.Slice(i + 1, Vector256<T>.Count));
                var total = edge5 - edge0;
                var center = (edge3 - edge2) * T.CreateTruncating(CenterScale);
                var minimumSide = Vector256.Min(Vector256.Min(edge1 - edge0, edge2 - edge1), Vector256.Min(edge4 - edge3, edge5 - edge4)) * T.CreateTruncating(SideScale);
                var maximumSide = Vector256.Max(Vector256.Max(edge1 - edge0, edge2 - edge1), Vector256.Max(edge4 - edge3, edge5 - edge4)) * T.CreateTruncating(SideScale);
                var isMatch = Vector256.GreaterThanOrEqual(center, total * T.CreateTruncating(MinimumCenter))
                    & Vector256.LessThanOrEqual(center, total * T.CreateTruncating(MaximumCenter))
                    & Vector256.GreaterThanOrEqual(minimumSide, total * T.CreateTruncating(MinimumSide))
                    & Vector256.LessThanOrEqual(maximumSide, total * T.CreateTruncating(MaximumSide))
                    & Vector256.GreaterThanOrEqual(total, Vector256.Create(T.CreateTruncating(Modules)));
                if (isMatch == Vector256<T>.Zero)
                    continue;

                for (var bits = isMatch.ExtractMostSignificantBits() & DarkRuns; bits is not 0; bits &= bits - 1)
                {
                    matches[count++] = i + BitOperations.TrailingZeroCount(bits);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i < edges.Length - Vector128<T>.Count; i += Vector128<T>.Count)
            {
                var edge0 = Vector128.Create(edges.Slice(i - 4, Vector128<T>.Count));
                var edge1 = Vector128.Create(edges.Slice(i - 3, Vector128<T>.Count));
                var edge2 = Vector128.Create(edges.Slice(i - 2, Vector128<T>.Count));
                var edge3 = Vector128.Create(edges.Slice(i - 1, Vector128<T>.Count));
                var edge4 = Vector128.Create(edges.Slice(i, Vector128<T>.Count));
                var edge5 = Vector128.Create(edges.Slice(i + 1, Vector128<T>.Count));
                var total = edge5 - edge0;
                var center = (edge3 - edge2) * T.CreateTruncating(CenterScale);
                var minimumSide = Vector128.Min(Vector128.Min(edge1 - edge0, edge2 - edge1), Vector128.Min(edge4 - edge3, edge5 - edge4)) * T.CreateTruncating(SideScale);
                var maximumSide = Vector128.Max(Vector128.Max(edge1 - edge0, edge2 - edge1), Vector128.Max(edge4 - edge3, edge5 - edge4)) * T.CreateTruncating(SideScale);
                var isMatch = Vector128.GreaterThanOrEqual(center, total * T.CreateTruncating(MinimumCenter))
                    & Vector128.LessThanOrEqual(center, total * T.CreateTruncating(MaximumCenter))
                    & Vector128.GreaterThanOrEqual(minimumSide, total * T.CreateTruncating(MinimumSide))
                    & Vector128.LessThanOrEqual(maximumSide, total * T.CreateTruncating(MaximumSide))
                    & Vector128.GreaterThanOrEqual(total, Vector128.Create(T.CreateTruncating(Modules)));
                if (isMatch == Vector128<T>.Zero)
                    continue;

                for (var bits = isMatch.ExtractMostSignificantBits() & DarkRuns; bits is not 0; bits &= bits - 1)
                {
                    matches[count++] = i + BitOperations.TrailingZeroCount(bits);
                }
            }
        }

        Span<int> counts = stackalloc int[5];
        for (i |= 1; i < edges.Length - 1; i += 2)
        {
            for (var run = 0; run < counts.Length; run++)
            {
                counts[run] = int.CreateTruncating(edges[i - 3 + run] - edges[i - 4 + run]);
            }

            if (MatchesRatios(counts))
            {
                matches[count++] = i;
            }
        }

        return count;
    }

    private static bool MatchesRatios(ReadOnlySpan<int> counts)
    {
        // The center is the widest run of the pattern, and the one that rejects the most runs
        var total = counts[0] + counts[1] + counts[2] + counts[3] + counts[4];
        return total >= Modules
            && counts[2] * CenterScale >= total * MinimumCenter
            && counts[2] * CenterScale <= total * MaximumCenter
            && IsSide(counts[0], total)
            && IsSide(counts[1], total)
            && IsSide(counts[3], total)
            && IsSide(counts[4], total);

        static bool IsSide(int count, int total) => count * SideScale >= total * MinimumSide && count * SideScale <= total * MaximumSide;
    }

    // The column through the center must cross the pattern too, with about the same size; then the row through the center
    // of the column gives the center of the pattern
    private static PatternCenter? TryConfirm(BinaryImage image, double x, double y, int horizontalTotal)
    {
        var columnCenter = CrossCheck(image, x, y, vertical: true, horizontalTotal);
        if (columnCenter is not { } centerY)
            return null;

        var rowCenter = CrossCheck(image, x, centerY.Center, vertical: false, horizontalTotal);
        if (rowCenter is not { } centerX)
            return null;

        var moduleSize = (centerX.Total + centerY.Total) / 2.0 / Modules;
        return new PatternCenter(centerX.Center, centerY.Center, moduleSize, 1);
    }

    private static (double Center, int Total)? CrossCheck(BinaryImage image, double x, double y, bool vertical, int expectedTotal)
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
        int centerBefore;
        int centerAfter;
        if (vertical && limit <= BinaryImage.MaximumColumnRuns)
        {
            // The small patterns of the grain of a photograph, most of them on this row only: their runs are counted without a
            // branch for each pixel, that the processor would not predict
            if (!TryCountRunsUp(image.GetColumnBitsUp(px, py), limit, out centerBefore, out counts[1], out counts[0])
                || !TryCountRunsDown(image.GetColumnBitsDown(px, py), limit, out centerAfter, out counts[3], out counts[4]))
            {
                return null;
            }
        }
        else if (!TryCountRuns(pixels, center, -stride, Math.Min(position + 1, limit), position + 1, out centerBefore, out counts[1], out counts[0])
            || !TryCountRuns(pixels, center, stride, Math.Min(length - position, limit), length - position, out centerAfter, out counts[3], out counts[4]))
        {
            return null;
        }

        // The pixel of the center is in both halves
        counts[2] = centerBefore + centerAfter - 1;
        if (!MatchesRatios(counts))
            return null;

        var total = counts[0] + counts[1] + counts[2] + counts[3] + counts[4];
        if (total > expectedTotal * MaximumStretch || expectedTotal > total * MaximumStretch)
            return null;

        var centerOffset = 1 - centerBefore + (counts[2] / 2.0);
        return (position + centerOffset, total);
    }

    // Counts the pixels of the dark, light and dark runs from a pixel, among a number of pixels. The last run must be followed
    // by a light pixel, or by the edge of the image.
    internal static bool TryCountRuns(ReadOnlySpan<byte> pixels, int start, int step, int limit, int available, out int center, out int light, out int dark)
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

    // The same, for the pixels of a column up to the one of the center, in the highest bit. There are more pixels than the limit,
    // and those outside the image are light: a run ends at the edge of the image.
    internal static bool TryCountRunsUp(ulong pixels, int limit, out int center, out int light, out int dark)
    {
        center = BitOperations.LeadingZeroCount(~pixels);
        pixels <<= center;
        light = BitOperations.LeadingZeroCount(pixels);
        dark = BitOperations.LeadingZeroCount(~(pixels << light));
        return pixels is not 0 && center + light + dark <= limit;
    }

    // The same, for the pixels of a column from the one of the center, in the lowest bit
    internal static bool TryCountRunsDown(ulong pixels, int limit, out int center, out int light, out int dark)
    {
        center = BitOperations.TrailingZeroCount(~pixels);
        pixels >>= center;
        light = BitOperations.TrailingZeroCount(pixels);
        dark = BitOperations.TrailingZeroCount(~(pixels >> light));
        return pixels is not 0 && center + light + dark <= limit;
    }

    // Merges the detections of the same pattern on consecutive rows
    private sealed class MergedCenters
    {
        private readonly CenterGrid _grid = new();

        // Created once, not for each detection: a photograph has thousands of them
        private readonly Func<int, bool> _isCurrentPattern;
        private PatternCenter? _current;

        public MergedCenters() => _isCurrentPattern = index => IsSamePattern(Centers[index], _current!);

        public List<PatternCenter> Centers { get; } = [];

        public void Add(PatternCenter center)
        {
            _current = center;
            var index = FindFirst(center);
            if (index < 0)
            {
                _grid.Add(Centers.Count, center.X, center.Y, center.ModuleSize * 1.5);
                Centers.Add(center);
                return;
            }

            var existing = Centers[index];
            var count = existing.Count + 1;
            var merged = new PatternCenter(
                ((existing.X * existing.Count) + center.X) / count,
                ((existing.Y * existing.Count) + center.Y) / count,
                ((existing.ModuleSize * existing.Count) + center.ModuleSize) / count,
                count);
            _grid.Move(index, (existing.X, existing.Y, existing.ModuleSize * 1.5), (merged.X, merged.Y, merged.ModuleSize * 1.5));
            Centers[index] = merged;
        }

        // The first center that matches, compared one by one as long as there are few of them
        private int FindFirst(PatternCenter center)
        {
            const int MaximumComparedCenters = 48;
            if (Centers.Count > MaximumComparedCenters)
                return _grid.FindFirst(center.X, center.Y, _isCurrentPattern);

            for (var i = 0; i < Centers.Count; i++)
            {
                if (IsSamePattern(Centers[i], center))
                    return i;
            }

            return -1;
        }
    }

    private static bool IsSamePattern(PatternCenter existing, PatternCenter center)
        => Math.Abs(existing.X - center.X) <= existing.ModuleSize * 1.5 && Math.Abs(existing.Y - center.Y) <= existing.ModuleSize * 1.5 && Math.Abs(existing.ModuleSize - center.ModuleSize) <= existing.ModuleSize * 0.5;
}
