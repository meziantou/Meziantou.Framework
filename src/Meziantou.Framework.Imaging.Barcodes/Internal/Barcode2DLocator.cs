using System.Buffers;
using System.Runtime.InteropServices;
using Meziantou.Framework.Barcodes;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Locates the Data Matrix, PDF417 and Aztec symbols of a binary image, samples their modules and decodes them:
/// <list type="bullet">
/// <item>Data Matrix: the region of dark pixels that holds the solid sides of the finder pattern; its minimum-area
/// rectangle has two solid sides, and the alternating modules of the two other sides give the number of modules;</item>
/// <item>Aztec: the concentric squares of the bullseye, whose inner ring gives the orientation;</item>
/// <item>PDF417: the start and stop patterns of the rows, then of the sides of the symbol (<see cref="Pdf417SideLocator"/>).</item>
/// </list>
/// The decoder finds the orientation of a Data Matrix or Aztec symbol by itself.
/// </summary>
internal static class Barcode2DLocator
{

    private static readonly (double Cos, double Sin)[] BullseyeRayDirections = CreateBullseyeRayDirections();

    private static readonly (int Height, int Width)[] DataMatrixSizes =
    [
        (10, 10), (12, 12), (14, 14), (16, 16), (18, 18), (20, 20), (22, 22), (24, 24), (26, 26), (32, 32), (36, 36), (40, 40),
        (44, 44), (48, 48), (52, 52), (64, 64), (72, 72), (80, 80), (88, 88), (96, 96), (104, 104), (120, 120), (132, 132), (144, 144),
        (8, 18), (8, 32), (12, 26), (12, 36), (16, 36), (16, 48),

        // The rectangular extension (DMRE, ISO/IEC 21471)
        (8, 48), (8, 64), (8, 80), (8, 96), (8, 120), (8, 144), (12, 64), (12, 88), (16, 64), (20, 36), (20, 44), (20, 64),
        (22, 48), (24, 48), (24, 64), (26, 40), (26, 48), (26, 64),
    ];

    /// <summary>Adds the symbols of a binary image to the results.</summary>
    /// <returns>What the image shows of the symbols that are not in the results.</returns>
    public static UnreadSymbols Locate(BinaryImage image, Func<Barcode2DType, bool> isIncluded, List<Barcode2DImageResult> results, int maximumResults, CancellationToken cancellationToken)
    {
        var unread = new List<UnreadPattern>();
        if (isIncluded(Barcode2DType.Aztec) && results.Count < maximumResults)
        {
            LocateAztec(image, results, unread, maximumResults, cancellationToken);
        }

        if (isIncluded(Barcode2DType.DataMatrix) && results.Count < maximumResults)
        {
            LocateDataMatrix(image, results, unread, maximumResults, cancellationToken);
        }

        if (isIncluded(Barcode2DType.Pdf417) && results.Count < maximumResults)
        {
            LocatePdf417(image, results, unread, maximumResults, cancellationToken);
        }

        var symbols = UnreadSymbols.None;
        foreach (var pattern in unread)
        {
            if (!results.Exists(result => Contains(result.Corners, pattern.Point)))
            {
                symbols |= pattern.Symbols;
            }
        }

        return symbols;
    }

    // ───── Data Matrix ─────

    private static void LocateDataMatrix(BinaryImage image, List<Barcode2DImageResult> results, List<UnreadPattern> unread, int maximumResults, CancellationToken cancellationToken)
    {
        foreach (var hull in FindComponentHulls(image, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (results.Count >= maximumResults)
                return;

            // The smallest rectangle around the region, then the quadrilateral of its edges: in a photograph taken at an
            // angle, the symbol is not a rectangle
            if (Geometry.GetMinimumAreaRectangle(hull) is not { } rectangle)
                continue;

            var unreadCount = unread.Count;
            var hasSolidSides = false;
            var result = TryDecodeDataMatrix(image, rectangle, unread, ref hasSolidSides) ??
                (Geometry.FitToEdges(image, rectangle) is { } quadrilateral ? TryDecodeDataMatrix(image, quadrilateral, unread, ref hasSolidSides) : null) ??
                (hasSolidSides && Geometry.FitToEdges(image, rectangle, outermost: true) is { } outermost ? TryDecodeDataMatrix(image, outermost, unread, ref hasSolidSides) : null);
            if (result is not null)
            {
                unread.RemoveRange(unreadCount, unread.Count - unreadCount);
                Add(results, result);
            }
            else if (LooksLikeSmallDataMatrix(image, rectangle))
            {
                unread.Add(new UnreadPattern(Geometry.GetCenter(rectangle), ModuleSize: 1, IsWhole: false));
            }
        }
    }

    private static Barcode2DImageResult? TryDecodeDataMatrix(BinaryImage image, PointD[] corners, List<UnreadPattern> unread, ref bool hasSolidSides)
    {
        // Two adjacent sides are solid: the finder pattern
        var center = Geometry.GetCenter(corners);
        // Each side is solid (darker than 0.8) or not (lighter than 0.75): a side between them is neither, and the symbol is
        // not a Data Matrix
        Span<bool> solid = stackalloc bool[4];
        // A symbol has at least 8 modules in each direction
        var largestModuleSize = Math.Min(corners[0].DistanceTo(corners[1]), corners[1].DistanceTo(corners[2])) / 8;
        for (var side = 0; side < 4; side++)
        {
            // The edges of a turned symbol are jagged: the darkest of a few depths into the side, which is solid as soon as
            // one of them is. The modules next to the finder pattern do not count: the 6 ones of a column of data can all be dark.
            var darkness = 0.0;
            foreach (var inset in (ReadOnlySpan<double>)[1, 1.5, 2.5])
            {
                if (inset > 1 && inset > largestModuleSize)
                    break;

                darkness = Math.Max(darkness, GetDarkness(image, corners[side], corners[(side + 1) % 4], center, inset));
                if (darkness > 0.8)
                    break;
            }

            if (darkness is <= 0.8 and >= 0.75)
                return null;

            solid[side] = darkness > 0.8;

            // The finder pattern is two adjacent solid sides and two other sides: stop when the sides measured so far
            // already exclude it
            if (!CanBeFinderPattern(solid, side + 1))
                return null;
        }

        var solidCorner = -1;
        for (var side = 0; side < 4; side++)
        {
            if (solid[side] && solid[(side + 1) % 4] && !solid[(side + 2) % 4] && !solid[(side + 3) % 4])
            {
                solidCorner = side;
            }
        }

        if (solidCorner < 0)
            return null;

        hasSolidSides = true;

        // The module is as thick as a solid side where no dark module is next to it; the alternating sides have a dark
        // module every other module
        // The second thinnest of the bands along both sides
        var thinnest = new SolidThickness();
        AddSolidThicknesses(image, corners[solidCorner], corners[(solidCorner + 1) % 4], center, ref thinnest);
        AddSolidThicknesses(image, corners[(solidCorner + 1) % 4], corners[(solidCorner + 2) % 4], center, ref thinnest);
        var moduleSize = thinnest.Count > 1 ? thinnest.Second : 0;
        if (moduleSize < 1)
            return null;

        var timing1 = (solidCorner + 2) % 4;
        var timing2 = (solidCorner + 3) % 4;
        var count1 = 2 * CountDarkRuns(image, corners[timing1], corners[(timing1 + 1) % 4], center, moduleSize / 2, moduleSize);
        var count2 = 2 * CountDarkRuns(image, corners[timing2], corners[(timing2 + 1) % 4], center, moduleSize / 2, moduleSize);

        // The sides 0 and 2 have the width of the rectangle in modules, the sides 1 and 3 its height
        var (width, height) = timing1 % 2 == 0 ? (count1, count2) : (count2, count1);
        var hasFinderPattern = false;
        foreach (var (h, w) in GetDataMatrixSizeCandidates(height, width))
        {
            hasFinderPattern |= h == height && w == width;
            if (Homography.Create([new(0, 0), new(w, 0), new(w, h), new(0, h)], corners) is not { } transform)
                continue;

            var modules = Sample(image, transform, h, w);
            if (Barcode2DDecoder.TryDecode(modules, Barcode2DType.DataMatrix, out var result))
                return new Barcode2DImageResult(result, OrderCorners(corners));
        }

        if (TryDecodeStretchedDataMatrix(image, corners, height, width) is { } stretched)
            return stretched;

        if (hasFinderPattern)
        {
            unread.Add(new UnreadPattern(center, moduleSize, IsWhole: true));
        }

        return null;
    }

    /// <summary>
    /// Indicates whether a region looks like a Data Matrix symbol whose modules are 1 to 4 pixels wide, which are not exact
    /// enough to read it: two adjacent sides are darker than the other two, which alternate between narrow dark and light runs
    /// of about the same width.
    /// </summary>
    private static bool LooksLikeSmallDataMatrix(BinaryImage image, PointD[] corners)
    {
        // From 8 modules of 1.25 pixels to 144 of 3.5 pixels, the longest symbol (8 x 144 modules) being 18 times as wide as high
        var (length, otherLength) = (corners[0].DistanceTo(corners[1]), corners[1].DistanceTo(corners[2]));
        if (Math.Min(length, otherLength) < 10 || Math.Max(length, otherLength) > Math.Min(500, 19 * Math.Min(length, otherLength)))
            return false;

        var center = Geometry.GetCenter(corners);
        Span<double> darkness = stackalloc double[4];
        Span<int> transitions = stackalloc int[4];
        for (var side = 0; side < 4; side++)
        {
            var samples = (int)(2 * corners[side].DistanceTo(corners[(side + 1) % 4]));
            var inward = GetInwardNormal(corners[side], corners[(side + 1) % 4], center);
            foreach (var inset in (ReadOnlySpan<double>)[0.5, 1, 1.5, 2])
            {
                var dark = 0;
                var changes = 0;
                var previous = false;
                for (var i = 0; i < samples; i++)
                {
                    var isDark = image.IsDark(Move(Geometry.Lerp(corners[side], corners[(side + 1) % 4], (i + 0.5) / samples), inward, inset));
                    dark += isDark ? 1 : 0;
                    changes += isDark != previous ? 1 : 0;
                    previous = isDark;
                }

                darkness[side] = Math.Max(darkness[side], dark / (double)samples);
                transitions[side] = Math.Max(transitions[side], changes);
            }
        }

        for (var side = 0; side < 4; side++)
        {
            var (third, fourth) = ((side + 2) % 4, (side + 3) % 4);
            var solid = Math.Min(darkness[side], darkness[(side + 1) % 4]);
            if (solid < 0.7 || solid < Math.Max(darkness[third], darkness[fourth]) + 0.1 || Math.Min(darkness[third], darkness[fourth]) < 0.2)
                continue;

            if (Math.Min(transitions[third], transitions[fourth]) < 6)
                continue;

            // The opposite sides of the rectangle have the same length
            var width = (third % 2 is 0 ? length : otherLength) / transitions[third];
            var otherWidth = (fourth % 2 is 0 ? length : otherLength) / transitions[fourth];
            if (Math.Max(width, otherWidth) <= Math.Min(4, 1.3 * Math.Min(width, otherWidth)))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Decodes a Data Matrix symbol whose modules do not have the same size (a label around a cylinder, a printer that slips):
    /// the alternating modules of two sides of the symbol give the position of each column and of each row.
    /// </summary>
    private static Barcode2DImageResult? TryDecodeStretchedDataMatrix(BinaryImage image, PointD[] corners, int height, int width)
    {
        const int SmallestSize = 8;
        if (height < SmallestSize || width < SmallestSize || !Geometry.IsConvexQuadrilateral(corners) || Homography.Create([new(0, 0), new(1, 0), new(1, 1), new(0, 1)], corners) is not { } transform)
            return null;

        // The alternating sides are the ones that have as many runs as modules: a solid side has a single run. The narrowest
        // modules can be half as wide as the others: the runs are searched near the edge first.
        foreach (var inset in (ReadOnlySpan<double>)[0.3, 0.5])
        {
            var columns = FindModuleCenters(image, transform, inset / height, horizontal: true) ?? FindModuleCenters(image, transform, 1 - (inset / height), horizontal: true);
            var rows = FindModuleCenters(image, transform, inset / width, horizontal: false) ?? FindModuleCenters(image, transform, 1 - (inset / width), horizontal: false);
            if (columns is null || rows is null)
                continue;

            var (h, w) = (rows.Count, columns.Count);
            if (!DataMatrixSizes.Contains((h, w)) && !DataMatrixSizes.Contains((w, h)))
                continue;

            var modules = new bool[h, w];
            for (var row = 0; row < h; row++)
            {
                for (var column = 0; column < w; column++)
                {
                    modules[row, column] = image.IsDark(transform.Transform(columns[column], rows[row]));
                }
            }

            if (Barcode2DDecoder.TryDecode(modules, Barcode2DType.DataMatrix, out var result))
                return new Barcode2DImageResult(result, OrderCorners(corners));
        }

        return null;
    }

    // The middle of each dark or light run along a side, from 0 to 1, or null when the side is not made of alternating modules
    private static List<double>? FindModuleCenters(BinaryImage image, Homography transform, double position, bool horizontal)
    {
        PointD GetPoint(double along) => horizontal ? transform.Transform(along, position) : transform.Transform(position, along);

        var samples = Math.Max(16, (int)(GetPoint(0).DistanceTo(GetPoint(1)) * 4));
        var centers = new List<double>();
        var start = 0;
        var isDark = image.IsDark(GetPoint(0.5 / samples));
        var shortest = samples;
        var longest = 0;
        for (var i = 1; i <= samples; i++)
        {
            if (i < samples && image.IsDark(GetPoint((i + 0.5) / samples)) == isDark)
                continue;

            centers.Add((start + i) / 2.0 / samples);
            shortest = Math.Min(shortest, i - start);
            longest = Math.Max(longest, i - start);
            start = i;
            isDark = !isDark;
        }

        return centers.Count >= 8 && longest <= shortest * 4 ? centers : null;
    }

    private static IEnumerable<(int Height, int Width)> GetDataMatrixSizeCandidates(int height, int width)
    {
        // The counts can be one or two modules off on a blurred edge: the closest sizes first. A rectangular symbol can be
        // in portrait in the image, which samples it transposed: the decoder turns it back
        return DataMatrixSizes
            .Concat(DataMatrixSizes.Where(size => size.Height != size.Width).Select(size => (Height: size.Width, Width: size.Height)))
            .Select(size => (Size: size, Distance: Math.Abs(size.Height - height) + Math.Abs(size.Width - width)))
            .Where(candidate => candidate.Distance <= 4)
            .OrderBy(candidate => candidate.Distance)
            .Select(candidate => candidate.Size);
    }

    // Whether two adjacent sides can be solid and the two others not, given the first sides
    private static bool CanBeFinderPattern(ReadOnlySpan<bool> solid, int knownSides)
    {
        for (var first = 0; first < 4; first++)
        {
            var matches = true;
            for (var side = 0; side < knownSides; side++)
            {
                matches &= solid[side] == (side == first || side == (first + 1) % 4);
            }

            if (matches)
                return true;
        }

        return false;
    }

    // The share of dark pixels along a side, just inside the rectangle. The callers only compare it with 0.75 and 0.8: the
    // count stops once the share is above 0.8, or below 0.75 whatever the remaining samples are, and returns a share on
    // the same side of these limits
    private static double GetDarkness(BinaryImage image, PointD from, PointD to, PointD center, double inset)
    {
        var length = from.DistanceTo(to);
        var samples = Math.Max(8, (int)length);
        var inward = GetInwardNormal(from, to, center);
        var dark = 0;
        for (var i = 0; i < samples; i++)
        {
            var point = Move(Geometry.Lerp(from, to, (i + 0.5) / samples), inward, inset);
            if (image.IsDark(point.X, point.Y))
            {
                dark++;
                if (dark / (double)samples > 0.8)
                    break;
            }
            else if ((dark + samples - 1 - i) / (double)samples < 0.75)
            {
                return (dark + samples - 1 - i) / (double)samples;
            }
        }

        return dark / (double)samples;
    }

    // The widths of the dark band along a solid side, at a few places: the thickness of the finder pattern, or more where
    // dark modules are next to it
    // The positive widths are kept as the two smallest ones and their count: a band is measured until it is wider than the
    // second smallest one so far, which it cannot replace. The widths are multiples of 0.25, without rounding.
    private static void AddSolidThicknesses(BinaryImage image, PointD from, PointD to, PointD center, ref SolidThickness thinnest)
    {
        // A band goes to the middle of the symbol at most
        var inward = GetInwardNormal(from, to, center);
        var (directionX, directionY) = (inward.X, inward.Y);
        var distance = ((center.X - from.X) * directionX) + ((center.Y - from.Y) * directionY);
        for (var i = 1; i < 10; i++)
        {
            // From the first dark pixel, which a jagged edge can push a pixel or two inside
            var start = Geometry.Lerp(from, to, i / 10.0);
            var offset = 0.25;
            while (offset < 3 && !image.IsDark(start.X + (directionX * offset), start.Y + (directionY * offset)))
            {
                offset += 0.25;
            }

            var end = offset;
            while (end < distance && end - offset <= thinnest.Second && image.IsDark(start.X + (directionX * end), start.Y + (directionY * end)))
            {
                end += 0.25;
            }

            var thickness = end - offset;
            if (thickness > 0)
            {
                thinnest.Count++;
                if (thickness < thinnest.First)
                {
                    (thinnest.First, thinnest.Second) = (thickness, thinnest.First);
                }
                else if (thickness < thinnest.Second)
                {
                    thinnest.Second = thickness;
                }
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct SolidThickness()
    {
        public int Count;
        public double First = double.PositiveInfinity;
        public double Second = double.PositiveInfinity;
    }

    // The dark runs along a side, a run counting once it is a third of a module long
    private static int CountDarkRuns(BinaryImage image, PointD from, PointD to, PointD center, double inset, double moduleSize)
    {
        var length = from.DistanceTo(to);
        const double Step = 0.5;
        var inward = GetInwardNormal(from, to, center);
        var runs = 0;
        var runLength = 0d;
        var counted = false;
        for (var position = 0d; position <= length; position += Step)
        {
            if (image.IsDark(Move(Geometry.Lerp(from, to, position / length), inward, inset)))
            {
                runLength += Step;
                if (!counted && runLength >= moduleSize / 3)
                {
                    runs++;
                    counted = true;
                }
            }
            else
            {
                runLength = 0;
                counted = false;
            }
        }

        return runs;
    }

    // The unit vector perpendicular to a side, toward the center. The direction of the center itself is almost the one of the
    // side near the ends of a long and narrow symbol (8 x 144 modules).
    private static PointD GetInwardNormal(PointD from, PointD to, PointD center)
    {
        var length = from.DistanceTo(to);
        if (length < 1e-9)
            return default;

        var normal = new PointD(-(to.Y - from.Y) / length, (to.X - from.X) / length);
        return ((center.X - from.X) * normal.X) + ((center.Y - from.Y) * normal.Y) < 0 ? new PointD(-normal.X, -normal.Y) : normal;
    }

    private static PointD Move(PointD point, PointD direction, double distance) => new(point.X + (direction.X * distance), point.Y + (direction.Y * distance));

    // The convex hull of each region of connected dark pixels (8-connectivity) large enough to be a symbol
    private static IEnumerable<ArraySegment<PointD>> FindComponentHulls(BinaryImage image, CancellationToken cancellationToken)
    {
        var width = image.Width;
        using var regions = DarkComponents.Create(image, cancellationToken);

        // A region has 4 points by row at most, and the hull twice as many while it is built
        var points = ArrayPool<PointD>.Shared.Rent(4 * image.Height);
        var keys = ArrayPool<long>.Shared.Rent(4 * image.Height);
        var hull = ArrayPool<PointD>.Shared.Rent(8 * image.Height);
        var columnCounts = ArrayPool<int>.Shared.Rent(width + 2);
        try
        {
            var component = new Component(image.Height);
            for (var region = 0; region < regions.Count; region++)
            {
                if (regions.GetPixelCount(region) < 30 || regions.GetRowCount(region) < 6)
                    continue;

                cancellationToken.ThrowIfCancellationRequested();
                (component.FirstRow, component.LastRow) = regions.GetRowExtents(region, component.Minimums, component.Maximums);

                // The hull of the pixels: the corners of the first and last pixel of each row. The coordinates are whole and
                // positive: a key of X then Y sorts them as numbers, without comparing points. The buffers are reused: the
                // caller is done with a hull when it asks for the next one.
                var count = GetSortedCornerKeys(component, keys, columnCounts);
                var distinct = 0;
                for (var i = 0; i < count; i++)
                {
                    if (i is 0 || keys[i] != keys[i - 1])
                    {
                        points[distinct++] = new PointD((int)(keys[i] >> 32), (int)keys[i]);
                    }
                }

                var hullCount = Geometry.GetConvexHull(points.AsSpan(0, distinct), hull);
                yield return new ArraySegment<PointD>(hull, 0, hullCount);
            }
        }
        finally
        {
            ArrayPool<PointD>.Shared.Return(points);
            ArrayPool<long>.Shared.Return(keys);
            ArrayPool<PointD>.Shared.Return(hull);
            ArrayPool<int>.Shared.Return(columnCounts);
        }
    }

    // The keys of the corners of the first and last pixel of each row of a region, sorted. The rows of a connected region
    // are contiguous: listed from its first row, the keys of a column come in the order of the rows, and a counting sort by
    // column keeps that order, which is the order of the keys.
    private static int GetSortedCornerKeys(Component component, long[] keys, int[] columnCounts)
    {
        var (firstRow, lastRow) = (component.FirstRow, component.LastRow);
        var (firstColumn, lastColumn) = (int.MaxValue, int.MinValue);
        for (var y = firstRow; y <= lastRow; y++)
        {
            (firstColumn, lastColumn) = (Math.Min(firstColumn, component.Minimums[y]), Math.Max(lastColumn, component.Maximums[y] + 1));
        }

        // The start of each column in the keys, from the number of keys of the columns before it
        var starts = columnCounts.AsSpan(0, lastColumn - firstColumn + 2);
        starts.Clear();
        for (var y = firstRow; y <= lastRow; y++)
        {
            starts[component.Minimums[y] - firstColumn + 1] += 2;
            starts[component.Maximums[y] + 1 - firstColumn + 1] += 2;
        }

        for (var i = 1; i < starts.Length; i++)
        {
            starts[i] += starts[i - 1];
        }

        for (var y = firstRow; y <= lastRow; y++)
        {
            var (min, max) = (component.Minimums[y], component.Maximums[y]);
            ref var minStart = ref starts[min - firstColumn];
            keys[minStart++] = GetPointKey(min, y);
            keys[minStart++] = GetPointKey(min, y + 1);
            ref var maxStart = ref starts[max + 1 - firstColumn];
            keys[maxStart++] = GetPointKey(max + 1, y);
            keys[maxStart++] = GetPointKey(max + 1, y + 1);
        }

        return 4 * (lastRow - firstRow + 1);
    }

    private static long GetPointKey(int x, int y) => ((long)x << 32) | (uint)y;

    /// <summary>
    /// A region of connected dark pixels: its size, and the first and last pixel of each of its rows. The buffers are reused
    /// from one region to the next: most regions of an image are a few pixels of noise.
    /// </summary>
    // The rows of a region, and the first and last pixel of each row
    private sealed class Component(int imageHeight)
    {
        public int[] Minimums { get; } = new int[imageHeight];

        public int[] Maximums { get; } = new int[imageHeight];

        public int FirstRow { get; set; }

        public int LastRow { get; set; }
    }

    // ───── Aztec ─────

    // More than a thousand symbols in an image, and the few patterns of a photograph that look like a bullseye
    private const int MaximumBullseyes = 4096;

    // The modules looked at in a binary image to read its Aztec symbols: more than a hundred symbols of the largest size,
    // which is the last one tried, or thousands of small ones
    internal const long MaximumSampledModules = 1 << 24;

    // The dark center of the bullseye and the 4 rings around it
    private const int BullseyeRadius = 4;
    private const int BullseyeModules = ((2 * BullseyeRadius) + 1) * ((2 * BullseyeRadius) + 1);

    /// <summary>Adds the Aztec symbols of a binary image to the results.</summary>
    /// <returns>The number of modules looked at, which <see cref="MaximumSampledModules"/> limits.</returns>
    internal static long LocateAztec(BinaryImage image, List<Barcode2DImageResult> results, List<UnreadPattern> unread, int maximumResults, CancellationToken cancellationToken)
    {
        var sampledModules = 0L;
        foreach (var (center, bullseyeModuleSize, isFullRange) in FindBullseyes(image, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (results.Count >= maximumResults || sampledModules > MaximumSampledModules)
                break;

            var angle = EstimateBullseyeAngle(image, center, bullseyeModuleSize);
            var moduleSize = EstimateBullseyeModuleSize(image, center, bullseyeModuleSize, angle);
            var u = new PointD(Math.Cos(angle), Math.Sin(angle));
            var v = new PointD(-u.Y, u.X);

            // The rings of a compact bullseye can continue in the mode message as if it were a full-range one: both are tried
            var isRead = false;
            foreach (var compact in isFullRange ? (ReadOnlySpan<bool>)[true, false] : [true])
            {
                if ((TryDecodeAztec(image, center, u, v, moduleSize, compact, ref sampledModules) ?? TryDecodeAztecInPerspective(image, center, bullseyeModuleSize, compact, ref sampledModules)) is { } result)
                {
                    Add(results, result);
                    isRead = true;
                    break;
                }
            }

            if (!isRead)
            {
                unread.Add(new UnreadPattern(center, bullseyeModuleSize, IsWhole: true));
            }
        }

        return sampledModules;
    }

    private static Barcode2DImageResult? TryDecodeAztec(BinaryImage image, PointD center, PointD u, PointD v, double moduleSize, bool compact, ref long sampledModules)
    {
        // The orientation marks around the bullseye: 3, 2, 1 and 0 dark modules at the corners of the mode message ring
        if (!HasOrientationMarks(image, center, u, v, moduleSize, compact ? 5 : 7))
            return null;

        // The module size is measured on a few pixels: the error grows towards the edges of a large symbol
        ReadOnlySpan<double> scales = [1, 0.99, 1.01, 0.98, 1.02];

        // The bullseye is at the center of every size: it is checked once for each module size, on a transform from the
        // center, before the transform of each size checks it again
        Span<bool> hasBullseye = stackalloc bool[scales.Length];
        for (var i = 0; i < scales.Length; i++)
        {
            var module = moduleSize * scales[i];
            hasBullseye[i] = Homography.Create(
                [new(0, 0), new(1, 0), new(0, 1)],
                [center, new(center.X + (module * u.X), center.Y + (module * u.Y)), new(center.X + (module * v.X), center.Y + (module * v.Y))]) is { } centered && HasBullseye(image, centered, 0);
        }

        if (!hasBullseye.Contains(true))
            return null;

        for (var layers = 1; layers <= (compact ? 4 : 32); layers++)
        {
            var size = GetAztecSize(compact, layers);
            if (size * moduleSize > 2 * Math.Max(image.Width, image.Height))
                break;

            for (var i = 0; i < scales.Length; i++)
            {
                var scale = scales[i];
                if (!hasBullseye[i])
                {
                    if (layers > 2 && scale is 1 && size * moduleSize * 0.01 < 0.25)
                        break;

                    continue;
                }

                var module = moduleSize * scale;
                var origin = new PointD(center.X - (size / 2.0 * module * (u.X + v.X)), center.Y - (size / 2.0 * module * (u.Y + v.Y)));
                var created = Homography.Create(
                    [new(0, 0), new(size, 0), new(0, size)],
                    [origin, new(origin.X + (size * module * u.X), origin.Y + (size * module * u.Y)), new(origin.X + (size * module * v.X), origin.Y + (size * module * v.Y))]);
                if (created is not { } transform)
                    continue;

                if (TryDecodeAztec(image, transform, size, compact, ref sampledModules) is { } result)
                    return result;

                if (layers > 2 && scale is 1 && size * moduleSize * 0.01 < 0.25)
                    break;
            }
        }

        return null;
    }

    /// <summary>
    /// Decodes an Aztec symbol photographed at an angle: the corners of a ring of the bullseye give the perspective. The
    /// light ring 3 modules from the center of a compact bullseye has its outer edge 3.5 modules from it, the light ring 5
    /// modules from the center of a full-range bullseye 5.5 modules: the larger square extrapolates better.
    /// </summary>
    private static Barcode2DImageResult? TryDecodeAztecInPerspective(BinaryImage image, PointD center, double moduleSize, bool compact, ref long sampledModules)
    {
        var ring = compact ? 3 : 5;
        if (PatternCorners.Find(image, center, moduleSize, transitions: ring + 1) is not { } corners)
            return null;

        // The corners of a single edge are a fraction of a pixel off, which the largest symbols multiply: the edges of the
        // rings inside it average these errors, and the spread of the ink, which moves every other edge the other way
        return TryDecodeAztecInPerspective(image, corners, ring, moduleSize, compact, ref sampledModules) ??
            (FitRingCorners(image, center, moduleSize, corners, ring) is { } fitted ? TryDecodeAztecInPerspective(image, fitted, ring, moduleSize, compact, ref sampledModules) : null);
    }

    // The corners of the outer edge of a light ring, on the transform that fits the corners of this edge and of the edges inside it
    private static PointD[]? FitRingCorners(BinaryImage image, PointD center, double moduleSize, PointD[] corners, int ring)
    {
        var source = new List<PointD>();
        var destination = new List<PointD>();
        AddSquare(ring + 0.5, corners);
        for (var transitions = ring; transitions >= 3; transitions--)
        {
            if (PatternCorners.Find(image, center, moduleSize, transitions) is not { } inner)
                continue;

            // Both are clockwise, but the first corner can be another one
            var first = 0;
            var bestDistance = double.MaxValue;
            for (var i = 0; i < 4; i++)
            {
                var distance = 0d;
                for (var k = 0; k < 4; k++)
                {
                    distance += inner[(i + k) % 4].DistanceTo(corners[k]);
                }

                if (distance < bestDistance)
                {
                    (first, bestDistance) = (i, distance);
                }
            }

            AddSquare(transitions - 0.5, [.. inner[first..], .. inner[..first]]);
        }

        if (source.Count is 4 || Homography.Fit([.. source], [.. destination]) is not { } transform)
            return null;

        var edge = ring + 0.5;
        return [transform.Transform(-edge, -edge), transform.Transform(edge, -edge), transform.Transform(edge, edge), transform.Transform(-edge, edge)];

        void AddSquare(double distance, PointD[] points)
        {
            source.AddRange([new(-distance, -distance), new(distance, -distance), new(distance, distance), new(-distance, distance)]);
            destination.AddRange(points);
        }
    }

    private static Barcode2DImageResult? TryDecodeAztecInPerspective(BinaryImage image, PointD[] corners, int ring, double moduleSize, bool compact, ref long sampledModules)
    {
        // The bullseye is at the center of every size: it is checked once on a transform from the center, before the
        // transform of each size checks it again
        var edge = ring + 0.5;
        if (Homography.Create([new(-edge, -edge), new(edge, -edge), new(edge, edge), new(-edge, edge)], corners) is not { } centered || !HasBullseye(image, centered, 0))
            return null;

        // The decoder finds the orientation: any corner can be the first one, clockwise
        for (var layers = 1; layers <= (compact ? 4 : 32); layers++)
        {
            var size = GetAztecSize(compact, layers);
            if (size * moduleSize > 2 * Math.Max(image.Width, image.Height))
                break;

            var middle = (size / 2) + 0.5;
            var low = middle - ring - 0.5;
            var high = middle + ring + 0.5;
            if (Homography.Create([new(low, low), new(high, low), new(high, high), new(low, high)], corners) is not { } transform)
                return null;

            if (TryDecodeAztec(image, transform, size, compact, ref sampledModules) is { } result)
                return result;
        }

        return null;
    }

    // Samples and decodes the modules of a symbol, once its bullseye is where the transform puts it: most sizes and scales
    // tried are wrong, and the bullseye is checked on 81 modules rather than on the whole symbol
    private static Barcode2DImageResult? TryDecodeAztec(BinaryImage image, Homography transform, int size, bool compact, ref long sampledModules)
    {
        sampledModules += BullseyeModules;
        if (!HasBullseye(image, transform, (size / 2) + 0.5))
            return null;

        if (!compact && !HasReferenceGrid(image, transform, size, ref sampledModules))
            return null;

        sampledModules += size * size;
        var modules = Sample(image, transform, size, size);
        if (Barcode2DDecoder.TryDecode(modules, Barcode2DType.Aztec, out var result))
            return new Barcode2DImageResult(result, OrderCorners([transform.Transform(0, 0), transform.Transform(size, 0), transform.Transform(size, size), transform.Transform(0, size)]));

        return null;
    }

    /// <summary>
    /// Indicates whether the sampled modules have a bullseye at their center: the dark center and the 4 rings around it, 9x9
    /// modules in a compact symbol as in a full-range one. The decoder does not read them, so without this check the data
    /// of another symbol, whose modules only look like a bullseye along a row and a column, can be read as an Aztec symbol
    /// that has few error correction codewords. A fifth of the modules can be wrong: the bullseye can be damaged.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="transform">The transform of the modules to the image.</param>
    /// <param name="center">The coordinate of the center of the central module, along both axes.</param>
    private static bool HasBullseye(BinaryImage image, Homography transform, double center)
    {
        const int MaximumErrors = BullseyeModules / 5;
        var errors = 0;
        for (var y = -BullseyeRadius; y <= BullseyeRadius; y++)
        {
            for (var x = -BullseyeRadius; x <= BullseyeRadius; x++)
            {
                var isDark = Math.Max(Math.Abs(x), Math.Abs(y)) % 2 is 0;
                var point = transform.Transform(center + x, center + y);
                if (image.IsDark(point.X, point.Y) != isDark && ++errors > MaximumErrors)
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Indicates whether the modules have the reference grid of a full-range symbol outside its 15x15 core: every 16th row
    /// and column from the center has alternating modules, dark where they are an even number of modules from the center.
    /// The decoder does not read them, and the mode message can declare as few as 1 or 2 check codewords: without this
    /// check, modules sampled on a wrong grid can have their mode message and their data corrected to a wrong text. A fifth
    /// of the modules can be wrong: the grid can be damaged. Most sizes tried are wrong, so the grid is looked at before
    /// the other modules of the symbol are sampled.
    /// </summary>
    private static bool HasReferenceGrid(BinaryImage image, Homography transform, int size, ref long sampledModules)
    {
        const int Spacing = 16;
        const int CoreRadius = 7;
        const int CoreModules = (2 * ((2 * CoreRadius) + 1)) - 1;
        var center = size / 2;
        var lines = (2 * (center / Spacing)) + 1;
        var maximumErrors = ((2 * lines * size) - (lines * lines) - CoreModules) / 5;
        var errors = 0;
        for (var line = -(center / Spacing) * Spacing; line <= center; line += Spacing)
        {
            for (var i = -center; i <= center; i++)
            {
                if (Math.Max(Math.Abs(line), Math.Abs(i)) <= CoreRadius)
                    continue;

                var isDark = i % 2 is 0;
                sampledModules++;
                if (IsDark(i, line) != isDark && ++errors > maximumErrors)
                    return false;

                // The modules where a row and a column cross are in the row
                if (i % Spacing is 0)
                    continue;

                sampledModules++;
                if (IsDark(line, i) != isDark && ++errors > maximumErrors)
                    return false;
            }
        }

        return true;

        bool IsDark(int x, int y)
        {
            var point = transform.Transform(center + x + 0.5, center + y + 0.5);
            return image.IsDark(point.X, point.Y);
        }
    }

    private static bool HasOrientationMarks(BinaryImage image, PointD center, PointD u, PointD v, double moduleSize, int radius)
    {
        bool IsDark(int column, int row) => image.IsDark(center.X + (((column * u.X) + (row * v.X)) * moduleSize), center.Y + (((column * u.Y) + (row * v.Y)) * moduleSize));

        // The corner module and its two neighbors on the ring, at each corner
        Span<int> counts = stackalloc int[4];
        ReadOnlySpan<(int X, int Y)> corners = [(-1, -1), (1, -1), (1, 1), (-1, 1)];
        for (var k = 0; k < 4; k++)
        {
            var (sx, sy) = corners[k];
            counts[k] = (IsDark(sx * radius, sy * radius) ? 1 : 0) + (IsDark(sx * (radius - 1), sy * radius) ? 1 : 0) + (IsDark(sx * radius, sy * (radius - 1)) ? 1 : 0);
        }

        counts.Sort();
        var errors = 0;
        for (var k = 0; k < 4; k++)
        {
            errors += Math.Abs(counts[k] - k);
        }

        return errors <= 1;
    }

    // ISO/IEC 24778: compact symbols are 11 + 4 layers modules wide; full-range ones have a reference grid line every 16 modules
    private static int GetAztecSize(bool compact, int layers)
    {
        if (compact)
            return 11 + (4 * layers);

        var baseSize = 14 + (4 * layers);
        return baseSize + 1 + (2 * (((baseSize / 2) - 1) / 15));
    }

    // The bullseye: a row and a column through its center cross 9 (compact) or 13 (full-range) runs of one module, alternately dark and light
    private static List<(PointD Center, double ModuleSize, bool IsFullRange)> FindBullseyes(BinaryImage image, CancellationToken cancellationToken)
    {
        // The count is the number of rows averaged for the center, or 0 when the center is the one of the center module
        var found = new List<(PointD Center, double ModuleSize, bool IsFullRange, int Count)>();
        var grid = new CenterGrid();
        var rowBuffer = new int[image.RunBufferLength];
        for (var y = 0; y < image.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var runs = image.GetRowRuns(y, rowBuffer);

            // A dark center run with 3 runs of the same width on each side, then the outer dark ring, which can merge with the
            // dark modules of the mode message around it. The position of the center run is the sum of the runs before it.
            var position = 0;
            for (var i = 0; i < 5 && i < runs.Length; i++)
            {
                position += runs[i];
            }

            for (var c = 5; c + 4 < runs.Length; position += runs[c] + runs[c + 1], c += 2)
            {
                // Equal runs are within half their mean of it, or within 1 of it: two of them, at least 1 wide inside the
                // line, are never more than 3 times as wide as each other. Most runs are not in a bullseye.
                var (before, middle, after) = (runs[c - 1], runs[c], runs[c + 1]);
                if (middle > 3 * before || before > 3 * middle || middle > 3 * after || after > 3 * middle || !IsBullseye(runs, c, 3))
                    continue;

                var isFullRange = IsBullseye(runs, c, 5);
                var centerX = position + (runs[c] / 2.0);
                var moduleSize = SumRuns(runs, c - 3, 7) / 7.0;
                if (FindBullseyeInColumn(image, (int)centerX, y, moduleSize) is not var (centerY, verticalModule))
                    continue;

                var center = new PointD(centerX, centerY);
                var index = grid.FindFirst(centerX, centerY, i => found[i].Center.DistanceTo(center) < found[i].ModuleSize * 2);
                if (index >= 0 && found[index].Count is 0)
                {
                    found[index] = found[index] with { IsFullRange = found[index].IsFullRange || isFullRange };
                    continue;
                }

                // The rows and columns of a turned symbol that cross the center module beside its center are not centered on
                // it, and those that cross a corner of a ring look like a bullseye too. The middle of the pixels of the center
                // module is its center at any angle: it replaces the average of these rows.
                var averageModule = (moduleSize + verticalModule) / 2;
                var moduleCenter = FindCenterOfModule(image, (int)centerX, y, averageModule);
                if (index < 0)
                {
                    var foundCenter = moduleCenter ?? center;
                    grid.Add(found.Count, foundCenter.X, foundCenter.Y, averageModule * 2);
                    found.Add((foundCenter, averageModule, isFullRange, moduleCenter is null ? 1 : 0));
                }
                else if (moduleCenter is { } replacement)
                {
                    var item = found[index];
                    grid.Move(index, (item.Center.X, item.Center.Y, item.ModuleSize * 2), (replacement.X, replacement.Y, averageModule * 2));
                    found[index] = (replacement, averageModule, item.IsFullRange || isFullRange, 0);
                }
                else
                {
                    var item = found[index];
                    var merged = new PointD(((item.Center.X * item.Count) + center.X) / (item.Count + 1), ((item.Center.Y * item.Count) + center.Y) / (item.Count + 1));
                    grid.Move(index, (item.Center.X, item.Center.Y, item.ModuleSize * 2), (merged.X, merged.Y, item.ModuleSize * 2));
                    found[index] = (merged, item.ModuleSize, item.IsFullRange || isFullRange, item.Count + 1);
                }
            }
        }

        // A texture, such as a checkerboard, can look like a bullseye every few pixels: the largest patterns are more likely
        // to be the ones of a symbol
        var bullseyes = found.Count <= MaximumBullseyes ? found : found.OrderByDescending(item => item.ModuleSize).Take(MaximumBullseyes);
        return [.. bullseyes.Select(item => (item.Center, item.ModuleSize, item.IsFullRange))];
    }

    /// <summary>
    /// Finds the center of a dark module surrounded by light ones: the middle of the connected dark pixels around a pixel.
    /// </summary>
    /// <returns>The center, or <see langword="null"/> when the dark pixels are not a single module: the blur can join the center of a bullseye and the ring around it.</returns>
    private static PointD? FindCenterOfModule(BinaryImage image, int x, int y, double moduleSize)
    {
        // The rows of the module are contiguous runs, each one below or above a run of the row next to it. A turned module is
        // 1.41 modules high at most.
        var maximumRun = (int)Math.Ceiling(moduleSize * 2) + 1;
        if (GetDarkRun(x, y) is not var (start, end))
            return null;

        var (firstStart, firstEnd) = (start, end);
        double sumX = 0;
        double sumY = 0;
        long count = 0;
        AddRun(y, start, end);
        foreach (var direction in (ReadOnlySpan<int>)[-1, 1])
        {
            (start, end) = (firstStart, firstEnd);
            for (var row = y + direction; ; row += direction)
            {
                // The dark run of the next row that touches the run of this one
                var next = start;
                while (next < end && !image.IsDark(next, row))
                {
                    next++;
                }

                if (next == end)
                    break;

                if (Math.Abs(row - y) > maximumRun || GetDarkRun(next, row) is not var (nextStart, nextEnd))
                    return null;

                // A second run below or above this one: a corner of a ring
                for (var column = nextEnd; column < end; column++)
                {
                    if (image.IsDark(column, row))
                        return null;
                }

                (start, end) = (nextStart, nextEnd);
                AddRun(row, start, end);
            }
        }

        return new PointD(sumX / count, sumY / count);

        void AddRun(int row, int runStart, int runEnd)
        {
            var length = runEnd - runStart;
            sumX += length * (runStart + runEnd) / 2.0;
            sumY += length * (row + 0.5);
            count += length;
        }

        (int Start, int End)? GetDarkRun(int column, int row)
        {
            var runStart = column;
            while (image.IsDark(runStart - 1, row) && column - runStart <= maximumRun)
            {
                runStart--;
            }

            var runEnd = column + 1;
            while (image.IsDark(runEnd, row) && runEnd - column <= maximumRun)
            {
                runEnd++;
            }

            return runEnd - runStart > maximumRun ? null : (runStart, runEnd);
        }
    }

    /// <summary>
    /// Checks that a column crosses a bullseye like a row does: the runs of <see cref="IsBullseye"/> around the run of a pixel,
    /// with about the same module size. Only the pixels around it are read: the pattern can be in every few rows of the image.
    /// </summary>
    /// <returns>The row of the center and the module size of the column, or <see langword="null"/>.</returns>
    private static (double Center, double ModuleSize)? FindBullseyeInColumn(BinaryImage image, int x, int y, double moduleSize)
    {
        if (!image.IsDark(x, y))
            return null;

        // The runs from 4 before the center run to 4 after it; the first and last ones only need to be wide enough. The 7
        // runs inside are 1 module wide, within half a module or a pixel, and the modules within 40% of those of the row.
        const int Center = 4;
        var maximumRun = (int)Math.Ceiling(moduleSize * 1.4 * 1.5) + 2;
        Span<int> runs = stackalloc int[9];
        var top = y;
        while (image.IsDark(x, top - 1) && y - top <= maximumRun)
        {
            top--;
        }

        var bottom = y + 1;
        while (image.IsDark(x, bottom) && bottom - top <= maximumRun)
        {
            bottom++;
        }

        runs[Center] = bottom - top;
        var start = top;
        for (var i = Center - 1; i >= 0; i--)
        {
            var isDark = i % 2 is 0;
            while (runs[i] <= maximumRun && start > 0 && image.IsDark(x, start - 1) == isDark)
            {
                runs[i]++;
                start--;
            }
        }

        for (var i = Center + 1; i < runs.Length; i++)
        {
            var isDark = i % 2 is 0;
            while (runs[i] <= maximumRun && bottom < image.Height && image.IsDark(x, bottom) == isDark)
            {
                runs[i]++;
                bottom++;
            }
        }

        var sum = 0;
        for (var i = 1; i < runs.Length - 1; i++)
        {
            if (runs[i] is 0 || runs[i] > maximumRun)
                return null;

            sum += runs[i];
        }

        // A mean of 1 module at least, as in a row
        var verticalModule = sum / 7.0;
        if (runs[0] is 0 || runs[^1] is 0 || runs[0] < verticalModule * 0.6 || runs[^1] < verticalModule * 0.6 || Math.Abs(verticalModule - moduleSize) > moduleSize * 0.4)
            return null;

        for (var i = 1; i < runs.Length - 1; i++)
        {
            if (Math.Abs(runs[i] - verticalModule) > Math.Max(1, verticalModule * 0.5))
                return null;
        }

        return (top + (runs[Center] / 2.0), verticalModule);
    }

    // The sum of `count` runs from `start` (from the first run when it is negative), up to the end of the runs
    private static int SumRuns(ReadOnlySpan<int> runs, int start, int count)
    {
        var sum = 0;
        var first = Math.Max(0, start);
        for (var i = first; i < Math.Min(runs.Length, first + count); i++)
        {
            sum = checked(sum + runs[i]);
        }

        return sum;
    }

    // The center run and the rings around it: `rings` runs on each side of the same width, then a dark run at least as wide
    private static bool IsBullseye(ReadOnlySpan<int> runs, int center, int rings)
    {
        if (center - rings - 1 < 1 || center + rings + 1 >= runs.Length || !AreEqualRuns(runs, center - rings, (2 * rings) + 1))
            return false;

        var mean = (double)SumRuns(runs, center - rings, (2 * rings) + 1) / ((2 * rings) + 1);
        return runs[center - rings - 1] >= mean * 0.6 && runs[center + rings + 1] >= mean * 0.6;
    }

    private static bool AreEqualRuns(ReadOnlySpan<int> runs, int start, int count)
    {
        if (start < 1 || start + count > runs.Length)
            return false;

        var total = 0;
        for (var i = start; i < start + count; i++)
        {
            total += runs[i];
        }

        var mean = total / (double)count;
        if (mean < 1)
            return false;

        for (var i = start; i < start + count; i++)
        {
            if (Math.Abs(runs[i] - mean) > Math.Max(1, mean * 0.5))
                return false;
        }

        return true;
    }

    // The inner dark ring (2 modules from the center) is a square: it is farthest from the center at its corners
    private static double EstimateBullseyeAngle(BinaryImage image, PointD center, double moduleSize)
    {
        var directions = BullseyeRayDirections;
        Span<double> scores = stackalloc double[180];
        var bestScore = double.MinValue;
        for (var tenths = 0; tenths < 900; tenths += 5)
        {
            var score = 0d;
            for (var k = 0; k < 4; k++)
            {
                score += GetRingRadius(image, center, moduleSize, directions[((tenths / 5) * 4) + k], transitions: 3);
            }

            scores[tenths / 5] = score;
            bestScore = Math.Max(bestScore, score);
        }

        // Several angles around the corners have about the same score when the modules are a few pixels wide: their middle is
        // the angle of the corners. The angles are modulo 90°, so they are averaged as directions 4 times as large.
        var (sumX, sumY) = (0d, 0d);
        for (var i = 0; i < scores.Length; i++)
        {
            var weight = scores[i] - bestScore + moduleSize;
            if (weight > 0)
            {
                var angle = 4 * GetBullseyeAngle(i * 5);
                sumX += weight * Math.Cos(angle);
                sumY += weight * Math.Sin(angle);
            }
        }

        return Math.Atan2(sumY, sumX) / 4;
    }

    /// <summary>
    /// Estimates the size of the modules of a bullseye from the distances of its rings along the axes of the symbol: the rows
    /// and columns that found it are at an angle of the axes, and can cross it beside its center.
    /// </summary>
    private static double EstimateBullseyeModuleSize(BinaryImage image, PointD center, double moduleSize, double angle)
    {
        // The edges of the light ring 3 modules from the center are 2.5 and 3.5 modules from it. When the ink spreads, they
        // move in opposite directions: their middle does not.
        var sum = 0d;
        for (var k = 0; k < 4; k++)
        {
            var direction = (Math.Cos(angle + (k * Math.PI / 2)), Math.Sin(angle + (k * Math.PI / 2)));
            var inner = GetRingRadius(image, center, moduleSize, direction, transitions: 3);
            var outer = GetRingRadius(image, center, moduleSize, direction, transitions: 4);

            // The ring is damaged: a row through the center crosses the rings of a turned symbol 1 / cos(angle) modules wide
            if (inner is 0 || outer is 0)
                return moduleSize * Math.Cos(Math.IEEERemainder(angle, Math.PI / 2));

            sum += (inner + outer) / 2;
        }

        return sum / 4 / 3;
    }

    private static double GetBullseyeAngle(int tenths) => tenths / 10.0 * Math.PI / 180;

    // The cosine and the sine of the rays of EstimateBullseyeAngle: the 4 diagonals of each angle, every half degree
    private static (double Cos, double Sin)[] CreateBullseyeRayDirections()
    {
        var directions = new (double Cos, double Sin)[180 * 4];
        for (var tenths = 0; tenths < 900; tenths += 5)
        {
            for (var k = 0; k < 4; k++)
            {
                var angle = GetBullseyeAngle(tenths) + (Math.PI / 4) + (k * Math.PI / 2);
                directions[((tenths / 5) * 4) + k] = (Math.Cos(angle), Math.Sin(angle));
            }
        }

        return directions;
    }

    // The distance from the center to an edge of the rings along a direction, or 0. The edge is between two samples of the ray.
    private static double GetRingRadius(BinaryImage image, PointD center, double moduleSize, (double Cos, double Sin) direction, int transitions)
    {
        var step = Math.Max(0.2, moduleSize / 10);
        var dx = direction.Cos * step;
        var dy = direction.Sin * step;
        var count = 0;
        var dark = true;
        for (var i = 1; i * step < moduleSize * 5; i++)
        {
            var isDark = image.IsDark(center.X + (dx * i), center.Y + (dy * i));
            if (isDark == dark)
                continue;

            dark = isDark;
            count++;
            if (count == transitions)
                return (i - 0.5) * step;
        }

        return 0;
    }

    // ───── PDF417 ─────

    internal static readonly int[] Pdf417Start = [8, 1, 1, 1, 1, 1, 1, 3];
    internal static readonly int[] Pdf417Stop = [7, 1, 1, 3, 1, 1, 1, 2, 1];
    internal static readonly int[] Pdf417StopReversed = [1, 2, 1, 1, 1, 3, 1, 1, 7];
    internal static readonly int[] Pdf417StartReversed = [1, 1, 1, 1, 1, 1, 8];

    // Rounded up from 587.5 modules 1.2 times as wide as those of the start pattern
    internal const int MaximumPdf417Width = 706;

    private static void LocatePdf417(BinaryImage image, List<Barcode2DImageResult> results, List<UnreadPattern> unread, int maximumResults, CancellationToken cancellationToken)
    {
        // The rows of the symbol are rows of the image, or its columns for a turned symbol
        var buffer = new int[image.RunBufferLength];
        foreach (var vertical in (ReadOnlySpan<bool>)[false, true])
        {
            var lines = vertical ? image.Width : image.Height;
            var rows = new List<(int Line, double Start, double End, int Columns, bool[] Modules)>();
            var sides = new Pdf417SideLocator(vertical);
            for (var line = 0; line < lines; line++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var runs = vertical ? image.GetColumnRuns(line, buffer) : image.GetRowRuns(line, buffer);
                FindPdf417Rows(image, runs, line, vertical, rows, sides);
            }

            // The rows of a symbol have the same columns and start at the same place. Each row has its own modules: the rows
            // are split in one pass between the group of the first one and the others.
            var others = new List<(int Line, double Start, double End, int Columns, bool[] Modules)>();
            while (rows.Count > 0 && results.Count < maximumResults)
            {
                var first = rows[0];
                var group = new List<(int Line, double Start, double End, int Columns, bool[] Modules)>();
                others.Clear();
                foreach (var row in rows)
                {
                    var isInGroup = row.Columns == first.Columns && Math.Abs(row.Start - first.Start) < (first.End - first.Start) * 0.1 && Math.Abs(row.End - first.End) < (first.End - first.Start) * 0.1;
                    (isInGroup ? group : others).Add(row);
                }

                (rows, others) = (others, rows);

                // Labels printed above each other at the same place are separated by their quiet zones: the lines of a
                // label are contiguous, except where a line is unreadable
                var width = (17 * (first.Columns + 4)) + 1;
                var maximumGap = Math.Max(2, 2 * (first.End - first.Start) / width);
                var labels = new List<List<(int Line, double Start, double End, int Columns, bool[] Modules)>>();
                foreach (var row in group.OrderBy(row => row.Line))
                {
                    if (labels.Count is 0 || row.Line - labels[^1][^1].Line > maximumGap)
                    {
                        labels.Add([]);
                    }

                    labels[^1].Add(row);
                }

                // A label whose unreadable rows split it is decoded from a few consecutive parts together
                for (var i = 0; i < labels.Count && results.Count < maximumResults; i++)
                {
                    for (var j = i; j < labels.Count && j < i + 4; j++)
                    {
                        if (TryDecodePdf417([.. labels.Skip(i).Take(j - i + 1).SelectMany(label => label)], width, vertical) is { } result)
                        {
                            Add(results, result);
                            i = j;
                            break;
                        }
                    }
                }
            }

            // The symbols that these rows do not read: turned, or photographed at an angle
            sides.Locate(image, results, unread, maximumResults, cancellationToken);
        }
    }

    private static Barcode2DImageResult? TryDecodePdf417(List<(int Line, double Start, double End, int Columns, bool[] Modules)> rows, int width, bool vertical)
    {
        if (rows.Count < 3)
            return null;

        var modules = new bool[rows.Count, width];
        for (var i = 0; i < rows.Count; i++)
        {
            for (var x = 0; x < width; x++)
            {
                modules[i, x] = rows[i].Modules[x];
            }
        }

        if (!Barcode2DDecoder.TryDecode(modules, Barcode2DType.Pdf417, out var result))
            return null;

        var firstLine = rows.Min(row => row.Line);
        var lastLine = rows.Max(row => row.Line) + 1;
        var start = rows.Min(row => row.Start);
        var end = rows.Max(row => row.End);
        PointD At(double along, double across) => vertical ? new PointD(across, along) : new PointD(along, across);
        return new Barcode2DImageResult(result, OrderCorners([At(start, firstLine), At(end, firstLine), At(end, lastLine), At(start, lastLine)]));
    }

    // The rows of a line: a start pattern, then a stop pattern, in either direction, sampled as modules
    private static void FindPdf417Rows(BinaryImage image, ReadOnlySpan<int> runs, int line, bool vertical, List<(int Line, double Start, double End, int Columns, bool[] Modules)> rows, Pdf417SideLocator sides)
    {
        var buffer = ArrayPool<double>.Shared.Rent(runs.Length + 1);
        try
        {
            var positions = buffer.AsSpan(0, runs.Length + 1);
            positions[0] = 0;
            for (var i = 0; i < runs.Length; i++)
            {
                positions[i + 1] = positions[i] + runs[i];
            }

            FindPdf417Rows(image, runs, positions, line, vertical, rows);
            sides.AddLine(runs, positions, line);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(buffer);
        }
    }

    /// <returns>The number of places compared with a stop pattern.</returns>
    internal static long FindPdf417Rows(BinaryImage image, ReadOnlySpan<int> runs, ReadOnlySpan<double> positions, int line, bool vertical, List<(int Line, double Start, double End, int Columns, bool[] Modules)> rows)
    {
        var comparisons = 0L;
        for (var i = 1; i + 8 <= runs.Length; i += 2)
        {
            foreach (var reversed in (ReadOnlySpan<bool>)[false, true])
            {
                // Read from the left: the start pattern, then the stop pattern. Read from the right: the stop pattern reversed
                // first, then the start pattern reversed, from its first dark run (its 3 light modules come first)
                var first = reversed ? Pdf417StopReversed : Pdf417Start;
                var last = reversed ? Pdf417StartReversed : Pdf417Stop;
                if (i + first.Length > runs.Length)
                    continue;

                // The wide run of the first pattern against a narrow one, with integers: the runs that match the pattern pass
                // it (its tolerance is a module, or 0.6 module, at most), most others do not
                if (reversed ? runs[i + 8] <= 2 * runs[i] : runs[i] <= 3 * runs[i + 1])
                    continue;

                if (!MatchesPattern(runs, i, first, out var moduleSize))
                    continue;

                // The stop pattern of the same row, starting with a dark run: 17 modules per codeword, the module size of the
                // start pattern. The widest rows have 30 data columns (587.5 modules with the rounding below), whose modules
                // are at most 20% wider than those of the start pattern: a stop pattern farther is the one of another row.
                var firstStop = i + first.Length + ((i + first.Length) % 2 == 0 ? 1 : 0);
                var maximumEnd = positions[i] + (moduleSize * MaximumPdf417Width);
                for (var j = firstStop; j + last.Length <= runs.Length && positions[j + last.Length] <= maximumEnd; j += 2)
                {
                    comparisons++;
                    if (!MatchesPattern(runs, j, last, out var lastModuleSize) || Math.Abs(lastModuleSize - moduleSize) > moduleSize * 0.4)
                        continue;

                    var start = positions[i];
                    var end = positions[j + last.Length];
                    var width = (end - start) / ((moduleSize + lastModuleSize) / 2);
                    var columns = (int)Math.Round((width - 1) / 17, MidpointRounding.AwayFromZero) - 4;
                    if (columns is < 1 or > 30)
                        continue;

                    var modules = (17 * (columns + 4)) + 1;
                    var module = (end - start) / modules;
                    var row = new bool[modules];
                    for (var k = 0; k < modules; k++)
                    {
                        var along = start + ((k + 0.5) * module);
                        row[k] = vertical ? image.IsDark(line + 0.5, along) : image.IsDark(along, line + 0.5);
                    }

                    if (reversed)
                    {
                        Array.Reverse(row);
                    }

                    rows.Add((line, start, end, columns, row));
                    break;
                }
            }
        }

        return comparisons;
    }

    internal static bool MatchesPattern(ReadOnlySpan<int> runs, int start, int[] pattern, out double moduleSize)
    {
        var total = 0;
        var modules = 0;
        for (var k = 0; k < pattern.Length; k++)
        {
            total += runs[start + k];
            modules += pattern[k];
        }

        moduleSize = total / (double)modules;
        if (moduleSize < 1)
            return false;

        for (var k = 0; k < pattern.Length; k++)
        {
            if (Math.Abs(runs[start + k] - (pattern[k] * moduleSize)) > Math.Max(1, moduleSize * 0.6))
                return false;
        }

        return true;
    }

    // ───── Shared ─────

    private static bool[,] Sample(BinaryImage image, Homography transform, int height, int width)
    {
        var modules = new bool[height, width];
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                var point = transform.Transform(column + 0.5, row + 0.5);
                modules[row, column] = image.IsDark(point.X, point.Y);
            }
        }

        return modules;
    }

    // Clockwise in the image, from the corner nearest to its top-left
    internal static PointD[] OrderCorners(PointD[] corners)
    {
        var center = new PointD(corners.Average(corner => corner.X), corners.Average(corner => corner.Y));
        var ordered = corners.OrderBy(corner => Math.Atan2(corner.Y - center.Y, corner.X - center.X)).ToArray();
        var first = Array.IndexOf(ordered, ordered.MinBy(corner => corner.X + corner.Y));
        return [.. ordered[first..], .. ordered[..first]];
    }

    internal static void Add(List<Barcode2DImageResult> results, Barcode2DImageResult result)
    {
        var center = new PointD(result.Corners.Average(corner => corner.X), result.Corners.Average(corner => corner.Y));
        for (var i = 0; i < results.Count; i++)
        {
            var existing = results[i];
            var existingCenter = new PointD(existing.Corners.Average(corner => corner.X), existing.Corners.Average(corner => corner.Y));
            if (existing.Result.Type == result.Result.Type && existing.Result.Text == result.Result.Text && existingCenter.DistanceTo(center) < existing.Corners[0].DistanceTo(existing.Corners[2]) / 2)
                return;

            // Symbols do not overlap: a symbol whose center is inside another one is read from the modules of the other one
            // (the bullseye of an Aztec symbol in the data of a Data Matrix symbol). The larger one is the symbol.
            if (Contains(existing.Corners, center) || Contains(result.Corners, existingCenter))
            {
                if (GetArea(result.Corners) > GetArea(existing.Corners))
                {
                    results[i] = result;
                }

                return;
            }
        }

        results.Add(result);
    }

    /// <summary>Indicates whether a point is inside a convex quadrilateral: on the same side of its 4 edges.</summary>
    internal static bool Contains(IReadOnlyList<PointD> corners, PointD point)
    {
        var sign = 0;
        for (var i = 0; i < corners.Count; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Count];
            var cross = ((b.X - a.X) * (point.Y - a.Y)) - ((b.Y - a.Y) * (point.X - a.X));
            var side = Math.Sign(cross);
            if (side == 0)
                continue;

            if (sign == 0)
            {
                sign = side;
            }
            else if (side != sign)
            {
                return false;
            }
        }

        return sign != 0;
    }

    /// <summary>The area of a polygon (shoelace formula).</summary>
    private static double GetArea(IReadOnlyList<PointD> corners)
    {
        var sum = 0d;
        for (var i = 0; i < corners.Count; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Count];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }

        return Math.Abs(sum) / 2;
    }
}
