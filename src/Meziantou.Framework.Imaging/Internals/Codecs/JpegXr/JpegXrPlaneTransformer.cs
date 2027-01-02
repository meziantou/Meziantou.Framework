namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Turns the samples of a component into coefficients, one row of macroblocks at a time: the exact inverse of
/// <see cref="JpegXrPlaneReconstructor"/>, whose filters and transforms are undone from the last one.
/// </summary>
/// <remarks>
/// The filters come first: they change the samples on both sides of each boundary between blocks. So a row of macroblocks
/// is complete once the first rows of the next one are loaded: only two rows are kept. The tiles are soft ones, which the
/// filters cross: only the edges of the image are filtered apart.
/// </remarks>
internal sealed class JpegXrPlaneTransformer : IDisposable
{
    private readonly int _macroblockRows;
    private readonly int _overlap;
    private readonly bool _isScaledChroma;
    private readonly bool _isSubsampled;
    private readonly int _blockColumns;
    private readonly int _blockRows;
    private readonly int _gridWidth;
    private readonly int _stride;

    // The samples, the DC coefficients of the blocks and the coefficients, for the previous row of macroblocks, then for the current one
    private readonly PooledBuffer _samples;
    private readonly PooledBuffer _grid;
    private readonly PooledBuffer _coefficients;

    public JpegXrPlaneTransformer(JpegXrCodestreamHeader header, int component, AllocationScope scope)
    {
        var plane = header.Plane;
        _macroblockRows = header.MacroblockRows;
        _overlap = header.Overlap;
        _isScaledChroma = plane.IsScaled && component > 0;
        _isSubsampled = component > 0 && plane.IsSubsampled;
        _blockColumns = _isSubsampled ? 2 : 4;
        _blockRows = _isSubsampled && plane.ColorFormat == JpegXrInternalColorFormat.Yuv420 ? 2 : 4;
        _gridWidth = checked(header.MacroblockColumns * _blockColumns);
        _stride = checked(_gridWidth * 4);
        var length = checked(_stride * _blockRows * 4 * 2 * sizeof(int));
        PooledBuffer? samples = null;
        PooledBuffer? grid = null;
        try
        {
            samples = scope.Rent(length, AllocationKind.Temporary);
            grid = scope.Rent(length / 16, AllocationKind.Temporary);
            _coefficients = scope.Rent(length, AllocationKind.Temporary);
        }
        catch
        {
            samples?.Dispose();
            grid?.Dispose();
            throw;
        }

        _samples = samples;
        _grid = grid;
    }

    /// <summary>Gets the number of samples of a row of the component.</summary>
    public int Stride => _stride;

    /// <summary>Gets the number of rows of samples of a macroblock.</summary>
    public int RowCount => _blockRows * 4;

    /// <summary>Gets the coefficients of the last complete row of macroblocks, in the layout of <see cref="JpegXrPlaneReconstructor.Coefficients"/>.</summary>
    public Span<int> Coefficients => JpegXrFormat.AsInt32(_coefficients)[..(_stride * RowCount)];

    /// <summary>Gets a row of samples to fill, in the next row of macroblocks.</summary>
    public Span<int> GetRow(int row) => JpegXrFormat.AsInt32(_samples).Slice((RowCount + row) * _stride, _stride);

    /// <summary>
    /// Transforms the row of macroblocks whose samples were filled, which completes the coefficients of the previous one
    /// (<see cref="Coefficients"/>).
    /// </summary>
    /// <param name="row">The index of the row of macroblocks, or the number of rows to complete the last one.</param>
    public void Process(int row)
    {
        var isStart = row == 0;
        var isEnd = row == _macroblockRows;
        var samples = JpegXrFormat.AsInt32(_samples);
        var grid = JpegXrFormat.AsInt32(_grid);
        if (_overlap > 0)
        {
            FilterBoundary(samples, _stride, RowCount, hasAbove: !isStart, hasBelow: !isEnd, isSecondLevel: false);
            for (var blockRow = 1; blockRow < _blockRows && !isEnd; blockRow++)
            {
                FilterBoundary(samples, _stride, RowCount + (blockRow * 4), hasAbove: true, hasBelow: true, isSecondLevel: false);
            }
        }

        // The last row of blocks needs the filter of the next row of macroblocks
        if (!isStart)
        {
            TransformFirstLevel(0, _blockRows - 1, _blockRows, grid, samples);
        }

        if (!isEnd)
        {
            TransformFirstLevel(_blockRows, 0, _blockRows - 1, grid, samples);
        }

        if (_overlap == 2)
        {
            if (!_isSubsampled)
            {
                FilterBoundary(grid, _gridWidth, _blockRows, hasAbove: !isStart, hasBelow: !isEnd, isSecondLevel: true);
            }
            else
            {
                FilterSubsampledBoundary(grid, _blockRows, hasAbove: !isStart, hasBelow: !isEnd);
                if (_blockRows == 4 && !isEnd)
                {
                    FilterSubsampledBoundary(grid, _blockRows + 2, hasAbove: true, hasBelow: true);
                }
            }
        }

        if (!isStart)
        {
            TransformSecondLevel(grid);
        }
    }

    /// <summary>Makes the current row of macroblocks the previous one, once its coefficients were read.</summary>
    public void Advance()
    {
        foreach (var buffer in (ReadOnlySpan<PooledBuffer>)[_samples, _grid, _coefficients])
        {
            buffer.Span[(buffer.Length / 2)..].CopyTo(buffer.Span);
        }
    }

    public void Dispose()
    {
        _samples.Dispose();
        _grid.Dispose();
        _coefficients.Dispose();
    }

    private void TransformFirstLevel(int gridRow, int start, int end, Span<int> grid, ReadOnlySpan<int> samples)
    {
        var coefficients = JpegXrFormat.AsInt32(_coefficients)[(gridRow * _gridWidth * 16)..];
        for (var row = start; row < end; row++)
        {
            var values = grid.Slice((gridRow + row) * _gridWidth, _gridWidth);
            var source = samples.Slice((gridRow + row) * 4 * _stride, 4 * _stride);
            for (var column = 0; column < values.Length; column++)
            {
                var block = coefficients.Slice(((column * _blockRows) + row) * 16, 16);
                JpegXrTransform.ForwardFirstLevel(source[(column * 4)..], _stride, block);
                values[column] = block[0];
            }
        }
    }

    private void TransformSecondLevel(ReadOnlySpan<int> grid)
    {
        var coefficients = Coefficients;
        Span<int> values = stackalloc int[16];
        values = values[..(_blockColumns * _blockRows)];
        for (var column = 0; column < _gridWidth; column += _blockColumns)
        {
            for (var i = 0; i < values.Length; i++)
            {
                var value = grid[(i % _blockRows * _gridWidth) + column + (i / _blockRows)];
                values[i] = _isScaledChroma ? value >> 1 : value;
            }

            switch (values.Length)
            {
                case 4:
                    JpegXrTransform.ForwardSecondLevel420(values);
                    break;
                case 8:
                    JpegXrTransform.ForwardSecondLevel422(values);
                    break;
                default:
                    JpegXrTransform.ForwardSecondLevel(values);
                    break;
            }

            var macroblock = coefficients.Slice(column * _blockRows * 16, values.Length * 16);
            for (var i = 0; i < values.Length; i++)
            {
                macroblock[i * 16] = values[i];
            }
        }
    }

    /// <summary>Filters the values around a horizontal boundary between blocks, or around an edge of the image, where one of the sides is missing.</summary>
    private static void FilterBoundary(Span<int> values, int width, int row, bool hasAbove, bool hasBelow, bool isSecondLevel)
    {
        if (hasAbove && hasBelow)
        {
            var r0 = values.Slice((row - 2) * width, width);
            var r1 = values.Slice((row - 1) * width, width);
            var r2 = values.Slice(row * width, width);
            var r3 = values.Slice((row + 1) * width, width);
            for (var i = 0; i < 2; i++)
            {
                JpegXrTransform.ForwardOverlapEdge4(ref r0[i], ref r1[i], ref r2[i], ref r3[i]);
                JpegXrTransform.ForwardOverlapEdge4(ref r0[width - 1 - i], ref r1[width - 1 - i], ref r2[width - 1 - i], ref r3[width - 1 - i]);
            }

            for (var x = 2; x < width - 2; x += 4)
            {
                JpegXrTransform.ForwardOverlap4x4(r0.Slice(x, 4), r1.Slice(x, 4), r2.Slice(x, 4), r3.Slice(x, 4), isSecondLevel);
            }
        }
        else if (hasAbove)
        {
            FilterEdge(values.Slice((row - 2) * width, width), values.Slice((row - 1) * width, width));
        }
        else
        {
            FilterEdge(values.Slice(row * width, width), values.Slice((row + 1) * width, width));
        }
    }

    private static void FilterEdge(Span<int> r0, Span<int> r1)
    {
        var width = r0.Length;
        JpegXrTransform.ForwardOverlapEdge4(ref r0[0], ref r0[1], ref r1[0], ref r1[1]);
        JpegXrTransform.ForwardOverlapEdge4(ref r0[width - 2], ref r0[width - 1], ref r1[width - 2], ref r1[width - 1]);
        for (var x = 2; x < width - 2; x += 4)
        {
            JpegXrTransform.ForwardOverlapEdge4(ref r0[x], ref r0[x + 1], ref r0[x + 2], ref r0[x + 3]);
            JpegXrTransform.ForwardOverlapEdge4(ref r1[x], ref r1[x + 1], ref r1[x + 2], ref r1[x + 3]);
        }
    }

    /// <summary>Filters the DC coefficients of the blocks of a subsampled chroma component, whose filters have half the size.</summary>
    private void FilterSubsampledBoundary(Span<int> grid, int row, bool hasAbove, bool hasBelow)
    {
        var width = _gridWidth;
        if (hasAbove && hasBelow)
        {
            var above = grid.Slice((row - 1) * width, width);
            var below = grid.Slice(row * width, width);
            JpegXrTransform.ForwardOverlapEdge2(ref above[0], ref below[0]);
            JpegXrTransform.ForwardOverlapEdge2(ref above[width - 1], ref below[width - 1]);
            for (var x = 1; x < width - 1; x += 2)
            {
                JpegXrTransform.ForwardOverlap2x2(ref above[x], ref above[x + 1], ref below[x], ref below[x + 1]);
            }

            return;
        }

        var values = grid.Slice((hasAbove ? row - 1 : row) * width, width);

        // The corners are coded as the difference from the other block of their macroblock
        values[0] -= values[1];
        values[width - 1] -= values[width - 2];
        for (var x = 1; x < width - 1; x += 2)
        {
            JpegXrTransform.ForwardOverlapEdge2(ref values[x], ref values[x + 1]);
        }

        values[0] += values[1];
        values[width - 1] += values[width - 2];
    }
}
