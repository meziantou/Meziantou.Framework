using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The features of the pixels a <see cref="SeamCarver"/> compares and their mask scores, as lines of positions: the rows for
/// vertical seams, the columns for horizontal ones. Each feature is a plane of 16-bit integers. The lines keep their
/// capacity when seams are removed.
/// </summary>
internal sealed class SeamGrid : IDisposable
{
    private readonly AllocationScope _scope;
    private readonly List<PooledBuffer> _planes = [];
    private PooledBuffer? _scores;

    /// <summary>Initializes a new instance of the <see cref="SeamGrid"/> class, without any plane.</summary>
    /// <param name="scope">The scope the planes are charged to.</param>
    /// <param name="size">The size of the image.</param>
    /// <param name="maxValue">The largest feature.</param>
    /// <param name="transposed">Whether the lines are the columns of the image.</param>
    public SeamGrid(AllocationScope scope, Size size, int maxValue, bool transposed)
        : this(scope, transposed ? size.Width : size.Height, transposed ? size.Height : size.Width, transposed ? size.Height : size.Width, maxValue, transposed)
    {
    }

    private SeamGrid(AllocationScope scope, int lineCount, int length, int capacity, int maxValue, bool transposed)
    {
        _scope = scope;
        LineCount = lineCount;
        Length = length;
        Capacity = capacity;
        MaxValue = maxValue;
        IsTransposed = transposed;
    }

    /// <summary>Gets a value indicating whether the lines are the columns of the image (horizontal seams).</summary>
    public bool IsTransposed { get; }

    public int LineCount { get; }

    /// <summary>Gets the number of positions of a line.</summary>
    public int Length { get; private set; }

    /// <summary>Gets the distance between the first positions of two lines.</summary>
    public int Capacity { get; private set; }

    /// <summary>Gets the largest feature.</summary>
    public int MaxValue { get; }

    private int CellCount => checked(LineCount * Capacity);

    /// <summary>Adds a plane and returns its features, line by line.</summary>
    public Span<ushort> AddPlane()
    {
        _planes.Add(ResampleWeights.Rent<ushort>(_scope, (long)LineCount * Capacity));
        return GetPlane(_planes.Count - 1);
    }

    /// <summary>Removes the last plane when its features are all equal: it has no difference, whatever the seams.</summary>
    public void RemoveUniformPlane()
    {
        var plane = GetPlane(_planes.Count - 1);
        if (!plane.ContainsAnyExcept(plane[0]))
        {
            _planes[^1].Dispose();
            _planes.RemoveAt(_planes.Count - 1);
        }
    }

    /// <summary>Sets the scores of the pixels: one more for a protected pixel, one less for a pixel to remove.</summary>
    public void SetScores(PixelMask? protectedRegion, PixelMask? removedRegion)
    {
        if (protectedRegion is null or { Count: 0 } && removedRegion is null or { Count: 0 })
            return;

        _scores = ResampleWeights.Rent<sbyte>(_scope, (long)LineCount * Capacity);
        var scores = Scores;
        AddMask(protectedRegion, scores, 1);
        AddMask(removedRegion, scores, -1);

        void AddMask(PixelMask? mask, Span<sbyte> scores, int value)
        {
            if (mask is null)
                return;

            var width = mask.Width;
            var count = width * mask.Height;
            for (var pixel = mask.IndexOfSet(0, count); pixel < count; pixel = mask.IndexOfSet(pixel + 1, count))
            {
                var cell = IsTransposed ? (pixel % width * Capacity) + (pixel / width) : pixel;
                scores[cell] = (sbyte)(scores[cell] + value);
            }
        }
    }

    /// <summary>Gets a grid whose lines are the positions of this one (the columns of the rows).</summary>
    public SeamGrid Transpose()
    {
        var grid = new SeamGrid(_scope, Length, LineCount, LineCount, MaxValue, !IsTransposed);
        try
        {
            for (var p = 0; p < _planes.Count; p++)
            {
                TransposeCells<ushort>(GetPlane(p), grid.AddPlane());
            }

            if (_scores is not null)
            {
                grid._scores = ResampleWeights.Rent<sbyte>(_scope, (long)grid.LineCount * grid.Capacity);
                TransposeCells<sbyte>(Scores, grid.Scores);
            }
        }
        catch
        {
            grid.Dispose();
            throw;
        }

        return grid;

        void TransposeCells<T>(ReadOnlySpan<T> source, Span<T> destination)
        {
            for (var line = 0; line < LineCount; line++)
            {
                var row = source.Slice(line * Capacity, Length);
                for (var position = 0; position < row.Length; position++)
                {
                    destination[(position * LineCount) + line] = row[position];
                }
            }
        }
    }

    /// <summary>Removes <paramref name="count"/> seams, one at a time, and returns the step that removes their pixels.</summary>
    public SeamStep RemoveSeams(int count, CancellationToken cancellationToken)
    {
        var step = new SeamStep(_scope, IsTransposed, LineCount, Length, Length - count);
        try
        {
            CarveSeams(step, count, cancellationToken);
        }
        catch
        {
            step.Dispose();
            throw;
        }

        return step;
    }

    /// <summary>
    /// Finds <paramref name="count"/> seams on a copy of the grid, then inserts a position next to each of them in the grid,
    /// and returns the step that inserts the pixels.
    /// </summary>
    public SeamStep InsertSeams(int count, CancellationToken cancellationToken)
    {
        var step = new SeamStep(_scope, IsTransposed, LineCount, Length, Length + count);
        try
        {
            using (var copy = Copy())
            {
                copy.CarveSeams(step, count, cancellationToken);
            }

            Grow(step);
        }
        catch
        {
            step.Dispose();
            throw;
        }

        return step;
    }

    public void Dispose()
    {
        foreach (var plane in _planes)
        {
            plane.Dispose();
        }

        _planes.Clear();
        _scores?.Dispose();
        _scores = null;
    }

    private Span<sbyte> Scores => unsafe(MemoryMarshal.Cast<byte, sbyte>(_scores!.Span))[..CellCount];

    private Span<ushort> GetPlane(int index) => unsafe(MemoryMarshal.Cast<byte, ushort>(_planes[index].Span))[..CellCount];

    private SeamGrid Copy()
    {
        var copy = new SeamGrid(_scope, LineCount, Length, Capacity, MaxValue, IsTransposed);
        try
        {
            for (var p = 0; p < _planes.Count; p++)
            {
                GetPlane(p).CopyTo(copy.AddPlane());
            }

            if (_scores is not null)
            {
                copy._scores = ResampleWeights.Rent<sbyte>(_scope, CellCount);
                Scores.CopyTo(copy.Scores);
            }
        }
        catch
        {
            copy.Dispose();
            throw;
        }

        return copy;
    }

    /// <summary>Applies an insertion step to the grid: blended features (rounded up), and the score of the seam pixel.</summary>
    private void Grow(SeamStep step)
    {
        var length = step.OutputLength;
        using var sources = ResampleWeights.Rent<int>(_scope, 2L * length);
        var first = unsafe(MemoryMarshal.Cast<byte, int>(sources.Span))[..length];
        var second = unsafe(MemoryMarshal.Cast<byte, int>(sources.Span)).Slice(length, length);
        for (var p = 0; p < _planes.Count; p++)
        {
            var buffer = ResampleWeights.Rent<ushort>(_scope, (long)LineCount * length);
            var destination = unsafe(MemoryMarshal.Cast<byte, ushort>(buffer.Span));
            for (var line = 0; line < LineCount; line++)
            {
                step.GetSources(line, first, second);
                var source = GetPlane(p).Slice(line * Capacity, Length);
                var target = destination.Slice(line * length, length);
                for (var position = 0; position < target.Length; position++)
                {
                    target[position] = (ushort)((source[first[position]] + source[second[position]] + 1) >> 1);
                }
            }

            _planes[p].Dispose();
            _planes[p] = buffer;
        }

        if (_scores is not null)
        {
            var buffer = ResampleWeights.Rent<sbyte>(_scope, (long)LineCount * length);
            var destination = unsafe(MemoryMarshal.Cast<byte, sbyte>(buffer.Span));
            for (var line = 0; line < LineCount; line++)
            {
                step.GetSources(line, first, second);
                var source = Scores.Slice(line * Capacity, Length);
                var target = destination.Slice(line * length, length);
                for (var position = 0; position < target.Length; position++)
                {
                    target[position] = source[first[position]];
                }
            }

            _scores.Dispose();
            _scores = buffer;
        }

        Length = length;
        Capacity = length;
    }

    /// <summary>Finds and removes <paramref name="count"/> seams, one at a time, and marks their pixels in the step.</summary>
    /// <exception cref="ImageResourceLimitException">The costs do not fit in 64 bits, or the working memory exceeds the allocation limit.</exception>
    private void CarveSeams(SeamStep step, int count, CancellationToken cancellationToken)
    {
        // A cell adds at most two differences of every plane to the cost of a path. With scores, the key of a path is its
        // score times a weight above every cost, plus its cost: the scores are compared first
        long largest;
        long scoreWeight;
        try
        {
            var largestCost = checked(2L * _planes.Count * MaxValue * LineCount);
            scoreWeight = _scores is null ? 0 : largestCost + 1;
            largest = checked(largestCost + (scoreWeight * LineCount));
        }
        catch (OverflowException)
        {
            throw CheckedSizes.CreateOverflowException(_scope.Limits);
        }

        if (largest <= int.MaxValue)
        {
            CarveSeams<int>(step, count, (int)scoreWeight, cancellationToken);
        }
        else
        {
            CarveSeams<long>(step, count, scoreWeight, cancellationToken);
        }
    }

    private void CarveSeams<TCost>(SeamStep step, int count, TCost scoreWeight, CancellationToken cancellationToken)
        where TCost : unmanaged, IBinaryInteger<TCost>
    {
        // The last move of the best path to every cell, and six lines: the costs of the previous line and of the current one,
        // the differences the removal of the pixel adds for a straight path, from the left and from the right, and the moves
        using var movesBuffer = ResampleWeights.Rent<sbyte>(_scope, (long)LineCount * Length);
        using var linesBuffer = ResampleWeights.Rent<TCost>(_scope, 6L * Length);
        var moves = unsafe(MemoryMarshal.Cast<byte, sbyte>(movesBuffer.Span));
        var lines = unsafe(MemoryMarshal.Cast<byte, TCost>(linesBuffer.Span));
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var end = FindSeam(moves, lines, scoreWeight);
            RemoveSeam(step, moves, end);
            Length--;
        }
    }

    /// <summary>Finds the seam of least cost: returns its position in the last line, from which the moves go up.</summary>
    private int FindSeam<TCost>(Span<sbyte> moves, Span<TCost> lines, TCost scoreWeight)
        where TCost : unmanaged, IBinaryInteger<TCost>
    {
        var length = Length;
        var previous = lines[..length];
        var current = lines.Slice(length, length);
        var up = lines.Slice(2 * length, length);
        var left = lines.Slice(3 * length, length);
        var right = lines.Slice(4 * length, length);
        var lineMoves = lines.Slice(5 * length, length);

        // The first line: a path starts at any cell
        ComputeDifferences(0, up, left, right, scoreWeight);
        up.CopyTo(previous);
        for (var line = 1; line < LineCount; line++)
        {
            ComputeDifferences(line, up, left, right, scoreWeight);
            SeamKernels.Relax<TCost>(previous, up, left, right, current, lineMoves);
            SeamKernels.NarrowMoves<TCost>(lineMoves, moves.Slice(line * length, length));
            var swap = previous;
            previous = current;
            current = swap;
        }

        // The path that ends with the least cost, the leftmost among equal ones
        var end = 0;
        for (var position = 1; position < length; position++)
        {
            if (previous[position] < previous[end])
            {
                end = position;
            }
        }

        return end;
    }

    /// <summary>
    /// Sets the sums over the planes of the differences between the pixels that the removal of each pixel of a line makes
    /// neighbors: its left and right ones (<paramref name="up"/>, with the score of the pixel), and the pixel above with the
    /// left one or the right one (<paramref name="left"/>, <paramref name="right"/>) when the seam comes from that side. The
    /// edge pixels are repeated beyond the line, so that removing an edge pixel costs its difference with its neighbor.
    /// </summary>
    private void ComputeDifferences<TCost>(int line, Span<TCost> up, Span<TCost> left, Span<TCost> right, TCost scoreWeight)
        where TCost : unmanaged, IBinaryInteger<TCost>
    {
        var length = up.Length;
        up.Clear();
        left.Clear();
        right.Clear();
        for (var p = 0; p < _planes.Count && length > 1; p++)
        {
            ReadOnlySpan<ushort> plane = GetPlane(p);
            var row = plane.Slice(line * Capacity, length);
            up[0] += TCost.CreateTruncating(Math.Abs(row[0] - row[1]));
            up[^1] += TCost.CreateTruncating(Math.Abs(row[^2] - row[^1]));
            SeamKernels.AddDifferences(row[..^2], row[2..], up[1..^1]);
            if (line > 0)
            {
                var above = plane.Slice((line - 1) * Capacity, length);
                SeamKernels.AddDifferences(above[1..], row[..^1], left[1..]);
                SeamKernels.AddDifferences(above[..^1], row[1..], right[..^1]);
            }
        }

        if (_scores is not null)
        {
            var scores = Scores.Slice(line * Capacity, length);
            for (var position = 0; position < scores.Length; position++)
            {
                up[position] += TCost.CreateTruncating(scores[position]) * scoreWeight;
            }
        }
    }

    /// <summary>Removes the cells of the seam that ends at <paramref name="end"/> from every line, and marks their pixels in the step.</summary>
    private void RemoveSeam(SeamStep step, ReadOnlySpan<sbyte> moves, int end)
    {
        var length = Length;
        for (var line = LineCount - 1; line >= 0; line--)
        {
            var position = end;
            end += line > 0 ? moves[(line * length) + position] : 0;
            step.MarkRemaining(line, position);
            for (var p = 0; p < _planes.Count; p++)
            {
                RemoveCell(GetPlane(p).Slice(line * Capacity, length), position);
            }

            if (_scores is not null)
            {
                RemoveCell(Scores.Slice(line * Capacity, length), position);
            }
        }

        static void RemoveCell<T>(Span<T> cells, int position) => cells[(position + 1)..].CopyTo(cells[position..]);
    }
}
