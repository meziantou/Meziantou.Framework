using System.Buffers;
using Meziantou.Framework.Barcodes;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Locates the PDF417 symbols of a photograph taken at an angle. The start and stop patterns run along the whole height of
/// the symbol: the lines of the image that cross them give its two sides, and the ends of the sides give its corners. The
/// rows are read from one side to the other, whatever their angle, and each codeword gives its own module size: the
/// modules of the farthest side are narrower.
/// </summary>
/// <param name="vertical">Whether the lines are the columns of the image.</param>
internal sealed class Pdf417SideLocator(bool vertical)
{
    private const int CodewordRuns = 8;
    private const int CodewordModules = 17;
    private const int StopRuns = 9;

    // The tangent of the largest angle between the rows of the symbol and the lines
    private const double MaximumSlope = 1.5;

    // The most lines read between the two sides: more than 4 for each of the 90 rows of the highest symbol
    private const int MaximumSampledRows = 400;

    // The sides of each kind to pair, the longest ones: the textures of an image can look like many more
    private const int MaximumSides = 512;

    // The pairs of sides to try: the sides of the symbols that are already read are not tried
    private const int MaximumPairsPerSide = 4;
    private const int MaximumPairs = 256;

    private readonly List<Side> _sides = [];
    private readonly List<Side> _activeSides = [];

    private enum SideKind
    {
        // The start pattern, on the left of the symbol, and the stop pattern on its right
        Start,
        Stop,

        // The symbol is read from the right: the stop pattern is on the left, and the start pattern on the right
        ReversedStop,
        ReversedStart,
    }

    /// <summary>Adds the start and stop patterns of a line. The lines are added in order.</summary>
    /// <param name="runs">The runs of the line, starting with a light one.</param>
    /// <param name="positions">The position of each run, and the end of the last one.</param>
    /// <param name="line">The line.</param>
    public void AddLine(ReadOnlySpan<int> runs, ReadOnlySpan<double> positions, int line)
    {
        for (var i = _activeSides.Count - 1; i >= 0; i--)
        {
            var side = _activeSides[i];
            if (line - side.LastLine > side.MaximumGap)
            {
                _activeSides.RemoveAt(i);
            }
        }

        for (var i = 1; i < runs.Length; i += 2)
        {
            // Each pattern has a wide dark run with two narrow ones next to it, after it or before it when it is reversed:
            // the runs that match a pattern pass this test (its tolerance is a module, or 0.6 module, at most), most do not
            var third = runs[i] / 3;
            if (i + CodewordRuns <= runs.Length && runs[i + 1] <= third && runs[i + 2] <= third)
            {
                AddPattern(runs, positions, line, i, Barcode2DLocator.Pdf417Start, SideKind.Start);
                AddPattern(runs, positions, line, i, Barcode2DLocator.Pdf417Stop, SideKind.Stop);
            }

            if (i >= CodewordRuns - 1 && runs[i - 1] <= third && runs[i - 2] <= third)
            {
                AddPattern(runs, positions, line, i + 1 - Barcode2DLocator.Pdf417StartReversed.Length, Barcode2DLocator.Pdf417StartReversed, SideKind.ReversedStart);
                if (i >= StopRuns)
                {
                    AddPattern(runs, positions, line, i + 1 - Barcode2DLocator.Pdf417StopReversed.Length, Barcode2DLocator.Pdf417StopReversed, SideKind.ReversedStop);
                }
            }
        }
    }

    private void AddPattern(ReadOnlySpan<int> runs, ReadOnlySpan<double> positions, int line, int index, int[] pattern, SideKind kind)
    {
        if (index + pattern.Length > runs.Length || !Barcode2DLocator.MatchesPattern(runs, index, pattern, out var moduleSize))
            return;

        // The outer edge of the pattern is the side of the symbol
        var position = positions[kind is SideKind.Start or SideKind.ReversedStop ? index : index + pattern.Length];
        foreach (var side in _activeSides)
        {
            if (side.Kind == kind && side.LastLine < line && Math.Abs(position - side.LastPosition) <= Math.Max(2, moduleSize) + ((line - side.LastLine) * MaximumSlope))
            {
                side.Add(line, position, moduleSize);
                return;
            }
        }

        var newSide = new Side(kind);
        newSide.Add(line, position, moduleSize);
        _sides.Add(newSide);
        _activeSides.Add(newSide);
    }

    /// <summary>
    /// Adds the symbols between the sides to the results, except those that are already there, and those that cannot be read
    /// to the unread ones.
    /// </summary>
    public void Locate(BinaryImage image, List<Barcode2DImageResult> results, List<UnreadPattern> unread, int maximumResults, CancellationToken cancellationToken)
    {
        // A symbol has at least 3 rows, usually 3 modules high
        _sides.RemoveAll(side => side.Points.Count < 4 || side.LastLine - side.FirstLine < 3 * side.ModuleSize);
        var pairs = 0;
        LocatePairs(image, GetSides(SideKind.Start), GetSides(SideKind.Stop), results, unread, maximumResults, ref pairs, cancellationToken);
        LocatePairs(image, GetSides(SideKind.ReversedStop), GetSides(SideKind.ReversedStart), results, unread, maximumResults, ref pairs, cancellationToken);
    }

    private List<Side> GetSides(SideKind kind)
    {
        var sides = _sides.FindAll(side => side.Kind == kind);
        if (sides.Count > MaximumSides)
        {
            sides.Sort((a, b) => b.Points.Count.CompareTo(a.Points.Count));
            sides.RemoveRange(MaximumSides, sides.Count - MaximumSides);
        }

        return sides;
    }

    private void LocatePairs(BinaryImage image, List<Side> lefts, List<Side> rights, List<Barcode2DImageResult> results, List<UnreadPattern> unread, int maximumResults, ref int pairs, CancellationToken cancellationToken)
    {
        var candidates = new List<(Side Right, double Mismatch)>();
        foreach (var left in lefts)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Inside the pattern: a symbol that is already read has its own side
            if (IsInResult(results, ToPoint(left.MeanPosition + (2 * left.ModuleSize), left.MeanLine)))
                continue;

            candidates.Clear();
            foreach (var right in rights)
            {
                if (CanBeSymbol(left, right))
                {
                    candidates.Add((right, GetMismatch(left, right)));
                }
            }

            candidates.Sort((a, b) => a.Mismatch.CompareTo(b.Mismatch));
            var pairsOfSide = 0;
            foreach (var (right, _) in candidates)
            {
                if (results.Count >= maximumResults || pairs >= MaximumPairs)
                    return;

                // Symbols do not overlap: the sides of two symbols can have a third one between them
                var center = ToPoint((left.MeanPosition + right.MeanPosition) / 2, (left.MeanLine + right.MeanLine) / 2);
                if (IsInResult(results, center) || IsInResult(results, ToPoint(right.MeanPosition - (2 * right.ModuleSize), right.MeanLine)))
                    continue;

                cancellationToken.ThrowIfCancellationRequested();
                pairs++;
                if (TryDecode(image, left, right, cancellationToken) is { } result)
                {
                    Barcode2DLocator.Add(results, result);
                    break;
                }

                unread.Add(new UnreadPattern(center, left.ModuleSize, IsWhole: false));
                if (++pairsOfSide >= MaximumPairsPerSide)
                    break;
            }
        }
    }

    private static bool IsInResult(List<Barcode2DImageResult> results, PointD point)
    {
        foreach (var result in results)
        {
            if (Barcode2DLocator.Contains(result.Corners, point))
                return true;
        }

        return false;
    }

    // The two sides of a symbol face each other: the line between their middles is perpendicular to them, except in
    // perspective, where it is about perpendicular to their mean direction. The sides of the other symbols of the image are
    // shifted along this direction, or farther.
    private static double GetMismatch(Side left, Side right)
    {
        const double DistanceWeight = 0.1;
        var (along, across) = (right.MeanPosition - left.MeanPosition, right.MeanLine - left.MeanLine);
        var (x, y) = (left.Line.Direction.X + right.Line.Direction.X, left.Line.Direction.Y + right.Line.Direction.Y);
        var shift = Math.Abs((along * x) + (across * y)) / Math.Sqrt((x * x) + (y * y));
        return shift + (DistanceWeight * Math.Sqrt((along * along) + (across * across)));
    }

    private static bool CanBeSymbol(Side left, Side right)
    {
        var (smallest, largest) = (Math.Min(left.ModuleSize, right.ModuleSize), Math.Max(left.ModuleSize, right.ModuleSize));
        if (largest > smallest * 2)
            return false;

        // The rows are at most at 45° from the lines, and a bit more in perspective
        var along = right.MeanPosition - left.MeanPosition;
        var across = right.MeanLine - left.MeanLine;
        if (along <= 0 || Math.Abs(across) > along * MaximumSlope)
            return false;

        // From 1 data column to 30, with the module size of the two sides. A line crosses the modules of a turned symbol
        // at an angle: they are wider along the line than along the rows.
        var width = ((along * along) + (across * across)) / along;
        return width >= smallest * 60 && width <= largest * Barcode2DLocator.MaximumPdf417Width;
    }

    private Barcode2DImageResult? TryDecode(BinaryImage image, Side left, Side right, CancellationToken cancellationToken)
    {
        var (leftFirst, leftLast) = GetEnds(image, left);
        var (rightFirst, rightLast) = GetEnds(image, right);
        var isReversed = left.Kind is SideKind.ReversedStop;
        var (startFirst, startLast) = isReversed ? (rightFirst, rightLast) : (leftFirst, leftLast);
        var (stopFirst, stopLast) = isReversed ? (leftFirst, leftLast) : (rightFirst, rightLast);
        var startHeight = startFirst.DistanceTo(startLast);
        var stopHeight = stopFirst.DistanceTo(stopLast);
        if (Math.Max(startHeight, stopHeight) > 2.5 * Math.Min(startHeight, stopHeight))
            return null;

        // The sides of two symbols can lean in different directions
        PointD[] corners = [startFirst, stopFirst, stopLast, startLast];
        if (!Geometry.IsConvexQuadrilateral(corners) || Homography.Create([new(0, 0), new(1, 0), new(1, 1), new(0, 1)], corners) is not { } transform)
            return null;

        // The most common number of columns: a line of a symbol of n columns has 8 runs for each of its codewords, start
        // pattern included, and 9 for its stop pattern
        var rowCount = (int)Math.Clamp(Math.Max(startHeight, stopHeight), 8, MaximumSampledRows);
        var rows = new List<int[]>(rowCount);
        var columnVotes = new int[31];
        var moduleSize = isReversed ? right.ModuleSize : left.ModuleSize;
        for (var i = 0; i < rowCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var across = (i + 0.5) / rowCount;
            var runs = GetRuns(image, transform.Transform(0, across), transform.Transform(1, across), moduleSize);
            if (runs.Length < 1 + (CodewordRuns * 4) + StopRuns || !Barcode2DLocator.MatchesPattern(runs, 1, Barcode2DLocator.Pdf417Start, out _))
                continue;

            rows.Add(runs);
            var (columns, rest) = Math.DivRem(GetDarkEnd(runs) - StopRuns - 1, CodewordRuns);
            if (rest is 0 && columns - 3 is >= 1 and <= 30 && Barcode2DLocator.MatchesPattern(runs, GetDarkEnd(runs) - StopRuns, Barcode2DLocator.Pdf417Stop, out _))
            {
                columnVotes[columns - 3]++;
            }
        }

        var columnCount = Array.IndexOf(columnVotes, columnVotes.Max());
        if (columnCount is 0 || rows.Count < 3)
            return null;

        var modules = new bool[rows.Count, (CodewordModules * (columnCount + 4)) + 1];
        for (var i = 0; i < rows.Count; i++)
        {
            ReadModules(rows[i], columnCount, modules, i);
        }

        if (!Barcode2DDecoder.TryDecode(modules, Barcode2DType.Pdf417, out var result))
            return null;

        return new Barcode2DImageResult(result, Barcode2DLocator.OrderCorners(corners));
    }

    // The ends of a side. A line that crosses the top or the bottom of a turned symbol does not cross the whole pattern:
    // the outer bar of the pattern is followed from the points of the side to its ends.
    private (PointD First, PointD Last) GetEnds(BinaryImage image, Side side)
    {
        var (point, direction) = side.Line;

        // Inside the outer bar: 8 modules wide for the start pattern, and 1 for the stop pattern
        var inside = side.ModuleSize * (side.Kind is SideKind.Start or SideKind.ReversedStart ? 2 : 0.5);
        if (side.Kind is SideKind.Stop or SideKind.ReversedStart)
        {
            inside = -inside;
        }

        var first = Follow(side.FirstLine + 0.5, -1);
        var last = Follow(side.LastLine + 0.5, 1);
        return (first, last);

        PointD Follow(double line, int sign)
        {
            var from = (line - point.Y) / direction.Y;
            var light = 0;
            var end = from;
            for (var along = from; light < 3; along += 0.5 * sign)
            {
                var (position, across) = (point.X + (direction.X * along), point.Y + (direction.Y * along));
                if (image.IsDark(ToPoint(position + inside, across)))
                {
                    end = along;
                    light = 0;
                }
                else
                {
                    light++;
                }
            }

            return ToPoint(point.X + (direction.X * end), point.Y + (direction.Y * end));
        }
    }

    private PointD ToPoint(double position, double line) => vertical ? new PointD(line, position) : new PointD(position, line);

    // The runs of a row from the start pattern to the stop pattern, starting with a light one. The samples are half a
    // pixel apart, from a few modules before the start pattern to a few modules after the stop pattern.
    private static int[] GetRuns(BinaryImage image, PointD start, PointD stop, double moduleSize)
    {
        var length = start.DistanceTo(stop);
        var margin = 1.5 * moduleSize;
        var count = (int)Math.Ceiling(2 * (length + (2 * margin)));
        var buffer = ArrayPool<int>.Shared.Rent(count + 2);
        try
        {
            var runs = new RunBuilder(buffer);
            for (var i = 0; i < count; i++)
            {
                runs.Add(image.IsDark(Geometry.Lerp(start, stop, ((i * 0.5) - margin) / length)), 1);
            }

            return runs.ToArray();
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buffer);
        }
    }

    // The index after the last dark run: the dark runs have odd indices
    private static int GetDarkEnd(int[] runs) => runs.Length - (runs.Length % 2);

    // Writes the modules of a row, codeword by codeword. A codeword is 17 modules in 8 runs: its own width gives the size of
    // its modules. The codeword of a damaged row whose runs have another width stays light: the decoder does not read it, and
    // the next one starts at the bar nearest to its place.
    private static void ReadModules(int[] runs, int columnCount, bool[,] modules, int row)
    {
        WritePattern(Barcode2DLocator.Pdf417Start, 0);
        WritePattern(Barcode2DLocator.Pdf417Stop, CodewordModules * (columnCount + 3));

        // The narrow bars of the start pattern against its narrow spaces: the ink spreads, or the threshold is not in the
        // middle of the edges
        var startWidth = GetWidth(runs, 1);
        var spread = ((runs[3] + runs[5] + runs[7]) - (runs[2] + runs[4] + runs[6])) / 6.0;
        var width = (double)startWidth;
        var index = 1 + CodewordRuns;
        double position = startWidth;
        double expected = position;
        for (var codeword = 0; codeword < columnCount + 2; codeword++)
        {
            // The dark run nearest to the expected position of the codeword
            while (index + 1 < runs.Length && Math.Abs(position + runs[index] + runs[index + 1] - expected) < Math.Abs(position - expected))
            {
                position += runs[index] + runs[index + 1];
                index += 2;
            }

            while (index > 2 && Math.Abs(position - runs[index - 1] - runs[index - 2] - expected) < Math.Abs(position - expected))
            {
                position -= runs[index - 1] + runs[index - 2];
                index -= 2;
            }

            if (index + CodewordRuns > runs.Length)
                return;

            var codewordWidth = GetWidth(runs, index);
            if (Math.Abs(codewordWidth - width) > width * 0.15)
            {
                expected += width;
                continue;
            }

            WriteCodeword(index, codewordWidth, CodewordModules * (codeword + 1));
            width = codewordWidth;
            position += codewordWidth;
            expected = position;
            index += CodewordRuns;
        }

        static int GetWidth(int[] runs, int index)
        {
            var width = 0;
            for (var i = 0; i < CodewordRuns; i++)
            {
                width += runs[index + i];
            }

            return width;
        }

        void WriteCodeword(int first, int codewordWidth, int offset)
        {
            var end = 0;
            var start = 0;
            for (var i = 0; i < CodewordRuns; i++)
            {
                // The bars end too far by the spread, and the spaces end at the start of a bar, too early by the spread:
                // the start of the codeword is too early too
                end += runs[first + i];
                var edge = i % 2 is 0 ? end - spread : end;
                var module = i is CodewordRuns - 1 ? CodewordModules : (int)Math.Round(edge * CodewordModules / codewordWidth, MidpointRounding.AwayFromZero);
                for (var x = start; x < module && i % 2 is 0; x++)
                {
                    modules[row, offset + x] = true;
                }

                start = module;
            }
        }

        void WritePattern(int[] pattern, int offset)
        {
            for (var i = 0; i < pattern.Length; i++)
            {
                for (var x = 0; x < pattern[i]; x++)
                {
                    modules[row, offset++] = i % 2 is 0;
                }
            }
        }
    }

    /// <summary>A side of a symbol: the outer edge of its start or stop pattern, on consecutive lines.</summary>
    private sealed class Side(SideKind kind)
    {
        private double _moduleSizes;
        private double _positions;
        private (PointD Point, PointD Direction)? _line;

        public SideKind Kind { get; } = kind;

        // The position along the line, and the line
        public List<PointD> Points { get; } = [];

        public int FirstLine { get; private set; }

        public int LastLine { get; private set; }

        public double LastPosition { get; private set; }

        public double ModuleSize => _moduleSizes / Points.Count;

        public double MeanPosition => _positions / Points.Count;

        public double MeanLine => (FirstLine + LastLine + 1) / 2.0;

        /// <summary>Gets a point of the side and its direction, toward the next lines.</summary>
        public (PointD Point, PointD Direction) Line => _line ??= FitLine();

        /// <summary>Gets the most lines between two points of the side: a few lines can be unreadable.</summary>
        public double MaximumGap => Math.Max(3, 3 * ModuleSize);

        public void Add(int line, double position, double moduleSize)
        {
            if (Points.Count is 0)
            {
                FirstLine = line;
            }

            Points.Add(new PointD(position, line + 0.5));
            LastLine = line;
            LastPosition = position;
            _moduleSizes += moduleSize;
            _positions += position;
            _line = null;
        }

        private (PointD Point, PointD Direction) FitLine()
        {
            var (point, direction) = Geometry.FitLine(Points);
            return (point, direction.Y < 0 ? new PointD(-direction.X, -direction.Y) : direction);
        }
    }
}
