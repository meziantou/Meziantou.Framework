namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Turns the coefficients of a component into samples: the two levels of the inverse transform and their overlap filters
/// (ITU-T T.832 clause 9.9), one row of macroblocks at a time.
/// </summary>
/// <remarks>
/// A filter changes the samples on both sides of a boundary between blocks, and the ones of different boundaries never
/// overlap. So a row of macroblocks is complete once the first half of the next row is transformed: only two rows are
/// kept. At the edges of the image, and of the tiles when they are independent, the filters only apply along the edge.
/// </remarks>
internal sealed class JpegXrPlaneReconstructor : IDisposable
{
    private readonly JpegXrCodestreamHeader _header;
    private readonly bool _isScaledChroma;
    private readonly bool _isSubsampled;
    private readonly int _blockColumns;
    private readonly int _blockRows;
    private readonly int _gridWidth;
    private readonly int _stride;
    private readonly int _carriedRows;
    private readonly bool[] _tileBoundaries;
    private readonly int _component;
    private PooledBuffer _currentCoefficients;
    private PooledBuffer _previousCoefficients;
    private PooledBuffer _currentQuantizers;
    private PooledBuffer _previousQuantizers;

    // The DC coefficient of each block, for the previous row of macroblocks, then for the current one
    private readonly PooledBuffer _grid;

    // The samples, for the previous row of macroblocks, then for the current one
    private readonly PooledBuffer _samples;

    public JpegXrPlaneReconstructor(JpegXrCodestreamHeader header, JpegXrPlaneHeader plane, int component, AllocationScope scope)
    {
        _header = header;
        _component = component;
        _isScaledChroma = plane.IsScaled && component > 0;
        _isSubsampled = component > 0 && plane.IsSubsampled;
        _blockColumns = _isSubsampled ? 2 : 4;
        _blockRows = _isSubsampled && plane.ColorFormat == JpegXrInternalColorFormat.Yuv420 ? 2 : 4;
        _carriedRows = _blockRows / 2;
        _gridWidth = checked(header.MacroblockColumns * _blockColumns);
        _stride = checked(_gridWidth * 4);
        _tileBoundaries = new bool[header.MacroblockColumns + 1];
        _tileBoundaries[0] = true;
        _tileBoundaries[^1] = true;
        if (header.HasHardTiles)
        {
            foreach (var column in header.TileColumns)
            {
                _tileBoundaries[column] = true;
            }
        }

        var rowLength = checked(_stride * _blockRows * 4 * sizeof(int));
        var buffers = new PooledBuffer?[6];
        try
        {
            buffers[0] = scope.Rent(rowLength, AllocationKind.DecoderState);
            buffers[1] = scope.Rent(rowLength, AllocationKind.DecoderState);
            buffers[2] = scope.Rent(checked(_gridWidth * _blockRows * 2 * sizeof(int)), AllocationKind.DecoderState);
            buffers[3] = scope.Rent(checked(rowLength * 2), AllocationKind.DecoderState);
            buffers[4] = scope.Rent(header.IsLegacyTransform ? header.MacroblockColumns * sizeof(int) : 0, AllocationKind.DecoderState);
            buffers[5] = scope.Rent(header.IsLegacyTransform ? header.MacroblockColumns * sizeof(int) : 0, AllocationKind.DecoderState);
        }
        catch
        {
            foreach (var buffer in buffers)
            {
                buffer?.Dispose();
            }

            throw;
        }

        _currentCoefficients = buffers[0]!;
        _previousCoefficients = buffers[1]!;
        _grid = buffers[2]!;
        _samples = buffers[3]!;
        _currentQuantizers = buffers[4]!;
        _previousQuantizers = buffers[5]!;
    }

    /// <summary>Gets the coefficients to fill for the next row of macroblocks (<see cref="JpegXrMacroblockDecoder"/>).</summary>
    public PooledBuffer Coefficients => _currentCoefficients;

    /// <summary>Gets the number of samples of a row of the component.</summary>
    public int Stride => _stride;

    /// <summary>Gets the number of rows of samples of a macroblock.</summary>
    public int RowCount => _blockRows * 4;

    /// <summary>
    /// Gets a row of samples of the last complete row of macroblocks. The first row of the next one
    /// (<see cref="RowCount"/>) is complete too, except after the last row of macroblocks.
    /// </summary>
    public Span<int> GetRow(int row) => JpegXrFormat.AsInt32(_samples).Slice(row * _stride, _stride);

    /// <summary>Sets the high-pass quantizer of a macroblock, which the legacy filters need, or <see cref="int.MaxValue"/> without high-pass coefficients.</summary>
    public void SetLegacyQuantizer(int column, int quantizer) => JpegXrFormat.AsInt32(_currentQuantizers)[column] = quantizer;

    /// <summary>
    /// Transforms the row of macroblocks whose coefficients were filled, which completes the samples of the previous one
    /// (<see cref="GetRow"/>).
    /// </summary>
    /// <param name="row">The index of the row of macroblocks, or the number of rows to complete the last one.</param>
    public void Process(int row)
    {
        var isEnd = row == _header.MacroblockRows;
        var isStart = row == 0;
        var isBoundary = isStart || isEnd || (_header.HasHardTiles && Array.BinarySearch(_header.TileRows, row) >= 0);
        if (!isEnd)
        {
            TransformSecondLevel();
        }

        var grid = JpegXrFormat.AsInt32(_grid);
        if (_header.Overlap == 2)
        {
            // The boundaries between macroblocks, or between the halves of a 4:2:2 macroblock
            var boundary = new FilterRow(_gridWidth, _blockColumns, IsSecondLevel: true);
            FilterBoundary(grid, boundary, _blockRows, isBoundary, hasAbove: !isStart, hasBelow: !isEnd, 0);
            if (!isEnd && _isSubsampled && _blockRows == 4)
            {
                FilterBoundary(grid, boundary, _blockRows + 2, isBoundary: false, hasAbove: true, hasBelow: true, 0);
            }
        }

        var samples = JpegXrFormat.AsInt32(_samples);
        if (!isStart)
        {
            TransformFirstLevel(_previousCoefficients, 0, _carriedRows, _blockRows, grid, samples);
        }

        if (!isEnd)
        {
            TransformFirstLevel(_currentCoefficients, _blockRows, 0, _carriedRows, grid, samples);
        }

        if (_header.Overlap > 0)
        {
            var boundary = new FilterRow(_stride, 4, IsSecondLevel: false);
            for (var blockRow = isStart ? _blockRows : _carriedRows; blockRow <= (isEnd ? _blockRows : _blockRows + _carriedRows - 1); blockRow++)
            {
                var isMacroblockBoundary = blockRow == _blockRows;
                FilterBoundary(samples, boundary, blockRow * 4, isMacroblockBoundary && isBoundary, hasAbove: !isMacroblockBoundary || !isStart, hasBelow: !isMacroblockBoundary || !isEnd, blockRow - _blockRows);
            }
        }
    }

    /// <summary>Makes the current row of macroblocks the previous one, once the rows of samples were read.</summary>
    public void Advance()
    {
        (_currentCoefficients, _previousCoefficients) = (_previousCoefficients, _currentCoefficients);
        (_currentQuantizers, _previousQuantizers) = (_previousQuantizers, _currentQuantizers);
        _currentCoefficients.Span.Clear();
        _grid.Span[(_grid.Length / 2)..].CopyTo(_grid.Span);
        _samples.Span[(_samples.Length / 2)..].CopyTo(_samples.Span);
    }

    public void Dispose()
    {
        _currentCoefficients.Dispose();
        _previousCoefficients.Dispose();
        _currentQuantizers.Dispose();
        _previousQuantizers.Dispose();
        _grid.Dispose();
        _samples.Dispose();
    }

    private void TransformSecondLevel()
    {
        var coefficients = JpegXrFormat.AsInt32(_currentCoefficients);
        var grid = JpegXrFormat.AsInt32(_grid)[(_gridWidth * _blockRows)..];
        Span<int> values = stackalloc int[16];
        values = values[..(_blockColumns * _blockRows)];
        for (var column = 0; column < _gridWidth; column += _blockColumns)
        {
            var macroblock = coefficients.Slice(column * _blockRows * 16, values.Length * 16);
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = macroblock[i * 16];
            }

            switch (values.Length)
            {
                case 4:
                    JpegXrTransform.InverseSecondLevel420(values);
                    break;
                case 8:
                    JpegXrTransform.InverseSecondLevel422(values);
                    break;
                default:
                    JpegXrTransform.InverseSecondLevel(values);
                    break;
            }

            for (var i = 0; i < values.Length; i++)
            {
                grid[(i % _blockRows * _gridWidth) + column + (i / _blockRows)] = _isScaledChroma ? values[i] * 2 : values[i];
            }
        }
    }

    private void TransformFirstLevel(PooledBuffer buffer, int gridRow, int start, int end, ReadOnlySpan<int> grid, Span<int> samples)
    {
        var coefficients = JpegXrFormat.AsInt32(buffer);
        for (var row = start; row < end; row++)
        {
            var values = grid.Slice((gridRow + row) * _gridWidth, _gridWidth);
            var destination = samples.Slice((gridRow + row) * 4 * _stride, 4 * _stride);
            for (var column = 0; column < values.Length; column++)
            {
                var block = coefficients.Slice(((column * _blockRows) + row) * 16, 16);
                block[0] = values[column];
                JpegXrTransform.InverseFirstLevel(block, destination[(column * 4)..], _stride);
            }
        }
    }

    /// <summary>Filters the samples around a horizontal boundary between blocks.</summary>
    /// <param name="values">The samples, or the DC coefficients of the blocks for the second level.</param>
    /// <param name="filter">The dimensions of the rows.</param>
    /// <param name="row">The first row below the boundary.</param>
    /// <param name="isBoundary">Whether the boundary is an edge of the image or of independent tiles.</param>
    /// <param name="hasAbove">Whether there are samples above the boundary.</param>
    /// <param name="hasBelow">Whether there are samples below the boundary.</param>
    /// <param name="blockRow">The number of rows of blocks between the start of the current row of macroblocks and the boundary.</param>
    private void FilterBoundary(Span<int> values, FilterRow filter, int row, bool isBoundary, bool hasAbove, bool hasBelow, int blockRow)
    {
        if (filter.IsSecondLevel && _isSubsampled)
        {
            FilterSubsampledBoundary(values, filter.Width, row, isBoundary, hasAbove, hasBelow);
            return;
        }

        if (!isBoundary)
        {
            FilterInnerBoundary(values, filter, row, blockRow);
            return;
        }

        if (hasAbove)
        {
            FilterEdge(values.Slice((row - 2) * filter.Width, filter.Width), values.Slice((row - 1) * filter.Width, filter.Width), filter);
        }

        if (hasBelow)
        {
            FilterEdge(values.Slice(row * filter.Width, filter.Width), values.Slice((row + 1) * filter.Width, filter.Width), filter);
        }
    }

    private bool IsTileBoundary(FilterRow filter, int column)
    {
        var unit = filter.IsSecondLevel ? _blockColumns : _blockColumns * 4;
        return column % unit == 0 && _tileBoundaries[column / unit];
    }

    private void FilterInnerBoundary(Span<int> values, FilterRow filter, int row, int blockRow)
    {
        var width = filter.Width;
        var isLegacy = _header.IsLegacyTransform;
        var r0 = values.Slice((row - 2) * width, width);
        var r1 = values.Slice((row - 1) * width, width);
        var r2 = values.Slice(row * width, width);
        var r3 = values.Slice((row + 1) * width, width);
        for (var x = 0; x <= width; x += filter.Spacing)
        {
            if (!IsTileBoundary(filter, x))
            {
                var quantizer = isLegacy && !filter.IsSecondLevel ? GetLegacyQuantizer(x, blockRow) : int.MaxValue;
                JpegXrTransform.Overlap4x4(r0.Slice(x - 2, 4), r1.Slice(x - 2, 4), r2.Slice(x - 2, 4), r3.Slice(x - 2, 4), filter.IsSecondLevel, isLegacy, quantizer);
                continue;
            }

            for (var i = Math.Max(0, x - 2); i < Math.Min(width, x + 2); i++)
            {
                JpegXrTransform.OverlapEdge4(ref r0[i], ref r1[i], ref r2[i], ref r3[i], isLegacy);
            }
        }
    }

    private void FilterEdge(Span<int> r0, Span<int> r1, FilterRow filter)
    {
        var isLegacy = _header.IsLegacyTransform;
        for (var x = 0; x <= filter.Width; x += filter.Spacing)
        {
            if (!IsTileBoundary(filter, x))
            {
                JpegXrTransform.OverlapEdge4(ref r0[x - 2], ref r0[x - 1], ref r0[x], ref r0[x + 1], isLegacy);
                JpegXrTransform.OverlapEdge4(ref r1[x - 2], ref r1[x - 1], ref r1[x], ref r1[x + 1], isLegacy);
                continue;
            }

            if (isLegacy)
                continue;

            if (x > 0)
            {
                JpegXrTransform.OverlapEdge4(ref r0[x - 2], ref r0[x - 1], ref r1[x - 2], ref r1[x - 1], legacy: false);
            }

            if (x < filter.Width)
            {
                JpegXrTransform.OverlapEdge4(ref r0[x], ref r0[x + 1], ref r1[x], ref r1[x + 1], legacy: false);
            }
        }
    }

    /// <summary>Filters the DC coefficients of the blocks of a subsampled chroma component, whose filters have half the size.</summary>
    private void FilterSubsampledBoundary(Span<int> grid, int width, int row, bool isBoundary, bool hasAbove, bool hasBelow)
    {
        var isLegacy = _header.IsLegacyTransform;
        if (!isBoundary)
        {
            var above = grid.Slice((row - 1) * width, width);
            var below = grid.Slice(row * width, width);
            for (var x = 0; x <= width; x += 2)
            {
                if (!_tileBoundaries[x / 2])
                {
                    JpegXrTransform.Overlap2x2(ref above[x - 1], ref above[x], ref below[x - 1], ref below[x], isLegacy);
                    continue;
                }

                for (var i = Math.Max(0, x - 1); i < Math.Min(width, x + 1); i++)
                {
                    JpegXrTransform.OverlapEdge2(ref above[i], ref below[i], isLegacy);
                }
            }

            return;
        }

        if (hasAbove)
        {
            FilterSubsampledEdge(grid.Slice((row - 1) * width, width));
        }

        if (hasBelow)
        {
            FilterSubsampledEdge(grid.Slice(row * width, width));
        }
    }

    private void FilterSubsampledEdge(Span<int> values)
    {
        // The corners are coded as the difference from the other block of their macroblock
        AddToCorners(values, -1);
        for (var x = 2; x < values.Length; x += 2)
        {
            if (!_tileBoundaries[x / 2])
            {
                JpegXrTransform.OverlapEdge2(ref values[x - 1], ref values[x], _header.IsLegacyTransform);
            }
        }

        AddToCorners(values, 1);
    }

    private void AddToCorners(Span<int> values, int sign)
    {
        if (_header.IsLegacyTransform)
            return;

        for (var x = 0; x <= values.Length; x += 2)
        {
            if (!_tileBoundaries[x / 2])
                continue;

            if (x > 0)
            {
                values[x - 1] += sign * values[x - 2];
            }

            if (x < values.Length)
            {
                values[x] += sign * values[x + 1];
            }
        }
    }

    /// <summary>
    /// Gets the quantizer that the legacy decoder uses for the filter around a corner of a block: the one of the macroblock
    /// that it was decoding when it applied the filter, which is the next one for the last two blocks of a macroblock.
    /// </summary>
    private int GetLegacyQuantizer(int x, int blockRow)
    {
        var column = Math.Min((x + (_isSubsampled ? 4 : 8)) / (_blockColumns * 4), _header.MacroblockColumns - 1);
        return JpegXrFormat.AsInt32(blockRow >= -((_blockRows == 4 && !_isSubsampled) ? 2 : 1) ? _currentQuantizers : _previousQuantizers)[column];
    }

    private readonly record struct FilterRow(int Width, int Spacing, bool IsSecondLevel);
}
