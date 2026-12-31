using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Rebuilds the samples of a tile row by row, from the top: what <see cref="Jpeg2000TileDecoder.Decode"/> does with the
/// whole planes of the tile-components, in a memory that does not grow with the height of the tile.
/// </summary>
/// <remarks>
/// <para>
/// The planes of a large tile do not fit in the caches, and every stage goes through them again: the coefficients, the
/// rows and the columns of each resolution level, the component transformation, the level shift, the pixels. Here, a row of
/// samples goes through all of them while it is in the cache.
/// </para>
/// <para>
/// A resolution level holds a row of code-blocks of each of its sub-bands, decoded when its first row of coefficients is
/// needed, and the last <see cref="RingRows"/> rows of its samples. A row is made of a row of the level below and one of
/// the HL sub-band, or of a row of the LH sub-band and one of the HH sub-band; it is filtered horizontally, then the
/// vertical lifting steps run a few rows behind it, each one as soon as the rows it reads have been through the step before
/// it. They are the operations of <see cref="Jpeg2000Dwt"/> on a whole plane, in the same order for each sample, so that the
/// samples are the same, bit for bit.
/// </para>
/// <para>
/// The code-blocks are not decoded in the order of <see cref="Jpeg2000TileDecoder.Decode"/>: when one fails, or when a row
/// cannot be written, <see cref="Jpeg2000TileDecoder"/> looks for the error a decoder of whole planes reports.
/// </para>
/// </remarks>
internal sealed class Jpeg2000TileRows : IDisposable
{
    // The rows of a level the lifting steps of the 9-7 filter read at once are 6, and they move by 2 rows
    private const int RingRows = 8;

    // The strides are multiples of this number of samples, so that the rows start on a cache line of their buffer
    private const int StrideAlignment = 16;

    private static readonly AsyncLocal<bool> TestIgnoreMemoryValue = new();

    private readonly Jpeg2000TileGeometry _geometry;
    private readonly bool _usesComponentTransform;
    private readonly ComponentRows[] _components;

    /// <summary>Plans the decoding of a tile by rows; <see cref="Allocate"/> then rents its memory.</summary>
    /// <param name="geometry">The partition of the tile: every tile-component has the resolution of the decoded image (<see cref="Jpeg2000TileComponent.MissingLevels"/>).</param>
    /// <param name="usesComponentTransform">Whether the first three components go through a multiple component transformation.</param>
    /// <param name="decodeBlocks">Decodes a row of code-blocks.</param>
    public Jpeg2000TileRows(Jpeg2000TileGeometry geometry, bool usesComponentTransform, BlockRowDecoder decodeBlocks)
    {
        _geometry = geometry;
        _usesComponentTransform = usesComponentTransform;
        _components = new ComponentRows[geometry.Components.Length];
        for (var c = 0; c < _components.Length; c++)
        {
            _components[c] = new ComponentRows(geometry, geometry.Components[c], decodeBlocks);
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the tiles decoded on the current asynchronous flow are rebuilt row by row even
    /// when their rows need more memory than their planes. Tests decode small files this way.
    /// </summary>
    internal static bool TestIgnoreMemory
    {
        get => TestIgnoreMemoryValue.Value;
        set => TestIgnoreMemoryValue.Value = value;
    }

    /// <summary>Decodes a row of code-blocks of a sub-band.</summary>
    /// <param name="component">The tile-component.</param>
    /// <param name="bandIndex">The index of the sub-band.</param>
    /// <param name="blockRow">The row of code-blocks.</param>
    /// <param name="coefficients">Receives the coefficients; not written when there is none.</param>
    /// <param name="stride">The distance between two rows of <paramref name="coefficients"/>.</param>
    /// <returns><see langword="false"/> when no code-block of the row has a coding pass: its coefficients are zeros.</returns>
    public delegate bool BlockRowDecoder(Jpeg2000TileComponent component, int bandIndex, int blockRow, Span<int> coefficients, int stride);

    /// <summary>Gets the bytes that <see cref="Allocate"/> charges to a scope.</summary>
    public long GetChargedSize(AllocationScope scope)
    {
        var total = 0L;
        foreach (var component in _components)
        {
            total += scope.GetChargedSize(component.Length * sizeof(int));
        }

        return total;
    }

    /// <summary>Rents the rows of every tile-component, not cleared: each row is written before it is read.</summary>
    /// <exception cref="ImageResourceLimitException">The rows exceed the live-allocation limit.</exception>
    public void Allocate(AllocationScope scope)
    {
        foreach (var component in _components)
        {
            component.Allocate(scope);
        }
    }

    /// <summary>
    /// Gets a row of samples of a tile-component, after the component transformation and the level shift. The rows are asked
    /// from the top to the bottom; a row may be asked again until the next one is.
    /// </summary>
    /// <param name="component">The index of the component.</param>
    /// <param name="y">The row, from the top of the tile-component.</param>
    public ReadOnlySpan<int> GetRow(int component, int y)
    {
        var rows = _components[component];
        while (rows.CurrentRow < y)
        {
            if (_usesComponentTransform && component < 3)
            {
                MoveNextTransformed();
            }
            else
            {
                rows.MoveNext();
                rows.ShiftLevel();
            }
        }

        return rows.Current;
    }

    /// <summary>Decodes the code-blocks that no row needed, whose errors are those of the tile as well.</summary>
    public void Finish()
    {
        foreach (var component in _components)
        {
            component.DecodeRemainingBlocks();
        }
    }

    public void Dispose()
    {
        foreach (var component in _components)
        {
            component.Dispose();
        }
    }

    private void MoveNextTransformed()
    {
        var first = _components[0];
        var second = _components[1];
        var third = _components[2];
        first.MoveNext();
        second.MoveNext();
        third.MoveNext();
        if (_geometry.Components[0].Style.IsReversible)
        {
            Jpeg2000ColorTransform.InverseReversible(first.Current, second.Current, third.Current);
        }
        else
        {
            Jpeg2000ColorTransform.InverseIrreversible(AsSingle(first.Current), AsSingle(second.Current), AsSingle(third.Current));
        }

        first.ShiftLevel();
        second.ShiftLevel();
        third.ShiftLevel();
    }

    private static Span<float> AsSingle(Span<int> values) => unsafe(MemoryMarshal.Cast<int, float>(values));

    private static int GetStride(int width) => (int)Math.Min(int.MaxValue, ((long)width + StrideAlignment - 1) / StrideAlignment * StrideAlignment);

    /// <summary>The rows of a tile-component: those of its highest resolution level.</summary>
    private sealed class ComponentRows : IDisposable
    {
        private readonly Jpeg2000TileComponent _component;
        private readonly RowSource _source;
        private readonly BandRows[] _bands;
        private Av1PooledArray<int>? _buffer;
        private int _currentOffset;

        public ComponentRows(Jpeg2000TileGeometry geometry, Jpeg2000TileComponent component, BlockRowDecoder decodeBlocks)
        {
            _component = component;
            var length = 0L;
            var bands = new BandRows[1 + (3 * component.DecodedLevels)];
            var lowest = new BandRows(geometry, component, geometry.Resolutions[component.FirstResolution].FirstBand, decodeBlocks, ref length);
            bands[0] = lowest;
            RowSource source = lowest;
            for (var r = 1; r <= component.DecodedLevels; r++)
            {
                ref readonly var resolution = ref geometry.Resolutions[component.FirstResolution + r];
                var highLow = bands[(3 * r) - 2] = new BandRows(geometry, component, resolution.FirstBand, decodeBlocks, ref length);
                var lowHigh = bands[(3 * r) - 1] = new BandRows(geometry, component, resolution.FirstBand + 1, decodeBlocks, ref length);
                var highHigh = bands[3 * r] = new BandRows(geometry, component, resolution.FirstBand + 2, decodeBlocks, ref length);
                source = new LevelRows(in resolution, component.Style.IsReversible, source, highLow, lowHigh, highHigh, ref length);
            }

            _bands = bands;
            _source = source;
            Length = length;
        }

        /// <summary>Gets the number of samples to rent.</summary>
        public long Length { get; }

        /// <summary>Gets the index of <see cref="Current"/>; -1 before the first row.</summary>
        public int CurrentRow { get; private set; } = -1;

        public Span<int> Current => _buffer!.Span.Slice(_currentOffset, _component.Width);

        public void Allocate(AllocationScope scope) => _buffer = Av1PooledArray<int>.Rent(scope, Length, clear: false);

        public void MoveNext()
        {
            _currentOffset = _source.MoveNext(_buffer!.Span);
            CurrentRow++;
        }

        public void ShiftLevel()
        {
            var row = Current;
            if (_component.Style.IsReversible)
            {
                Jpeg2000ColorTransform.ShiftLevel(row, _component.Precision);
            }
            else
            {
                Jpeg2000ColorTransform.ShiftLevel(AsSingle(row), row, _component.Precision);
            }
        }

        public void DecodeRemainingBlocks()
        {
            foreach (var band in _bands)
            {
                band.DecodeRemainingBlocks(_buffer!.Span);
            }
        }

        public void Dispose()
        {
            _buffer?.Dispose();
            _buffer = null;
        }
    }

    /// <summary>Gives rows of a tile-component, from the top to the bottom.</summary>
    private abstract class RowSource
    {
        /// <summary>Gets the position of the next row in the buffer of the tile-component. The caller may change the row, which lives until the next call.</summary>
        public abstract int MoveNext(Span<int> buffer);
    }

    /// <summary>The coefficients of a sub-band, one row of code-blocks at a time.</summary>
    private sealed class BandRows : RowSource
    {
        private readonly Jpeg2000TileGeometry _geometry;
        private readonly Jpeg2000TileComponent _component;
        private readonly int _bandIndex;
        private readonly BlockRowDecoder _decodeBlocks;
        private readonly int _offset;
        private readonly int _stride;
        private int _nextBlockRow;
        private int _position;
        private int _end;

        public BandRows(Jpeg2000TileGeometry geometry, Jpeg2000TileComponent component, int bandIndex, BlockRowDecoder decodeBlocks, ref long length)
        {
            _geometry = geometry;
            _component = component;
            _bandIndex = bandIndex;
            _decodeBlocks = decodeBlocks;
            ref readonly var band = ref geometry.Bands[bandIndex];
            Width = (int)(band.X1 - band.X0);
            _stride = GetStride(Width);
            _offset = (int)Math.Min(length, int.MaxValue);

            // The first and the last rows of code-blocks may be cut
            var rows = 0;
            for (var row = 0; row < Math.Min(band.BlocksHigh, 3); row++)
            {
                rows = Math.Max(rows, geometry.Blocks[band.FirstBlock + (row * band.BlocksWide)].Height);
            }

            length += (long)_stride * rows;
        }

        public int Width { get; }

        /// <summary>Gets a value indicating whether the row <see cref="MoveNext"/> gave holds zeros that are not written.</summary>
        public bool IsZero { get; private set; }

        public override int MoveNext(Span<int> buffer)
        {
            var offset = MoveNextSparse(buffer);
            if (IsZero)
            {
                buffer.Slice(offset, Width).Clear();
            }

            return offset;
        }

        /// <summary>Does what <see cref="MoveNext"/> does, but leaves a row of zeros as it is (<see cref="IsZero"/>).</summary>
        public int MoveNextSparse(Span<int> buffer)
        {
            if (_position == _end)
            {
                DecodeBlocks(buffer);
            }

            return _offset + (_position++ * _stride);
        }

        public void DecodeRemainingBlocks(Span<int> buffer)
        {
            while (_nextBlockRow < _geometry.Bands[_bandIndex].BlocksHigh)
            {
                DecodeBlocks(buffer);
            }
        }

        private void DecodeBlocks(Span<int> buffer)
        {
            _position = 0;
            ref readonly var band = ref _geometry.Bands[_bandIndex];
            if (Width == 0)
            {
                // A sub-band without columns has rows, which are empty, and no code-block
                _end = int.MaxValue;
                return;
            }

            var height = _geometry.Blocks[band.FirstBlock + (_nextBlockRow * band.BlocksWide)].Height;
            IsZero = !_decodeBlocks(_component, _bandIndex, _nextBlockRow, buffer.Slice(_offset, _stride * height), _stride);
            _end = height;
            _nextBlockRow++;
        }
    }

    /// <summary>The samples of a resolution level above the lowest one: one level of the inverse wavelet transformation (F.3.2).</summary>
    private sealed class LevelRows : RowSource
    {
        private readonly RowSource _lower;
        private readonly BandRows _highLow;
        private readonly BandRows _lowHigh;
        private readonly BandRows _highHigh;
        private readonly bool _isReversible;
        private readonly int _width;
        private readonly int _height;
        private readonly int _lowWidth;
        private readonly int _parityX;
        private readonly int _parityY;
        private readonly int _offset;
        private readonly int _stride;

        // The next row to filter horizontally, the next row of the first lifting step, the rows that went through every
        // step and the rows that were given
        private int _filteredRows;
        private int _y;
        private int _finishedRows;
        private int _givenRows;

        public LevelRows(in Jpeg2000ResolutionGeometry resolution, bool isReversible, RowSource lower, BandRows highLow, BandRows lowHigh, BandRows highHigh, ref long length)
        {
            _lower = lower;
            _highLow = highLow;
            _lowHigh = lowHigh;
            _highHigh = highHigh;
            _isReversible = isReversible;
            _width = resolution.Width;
            _height = resolution.Height;
            _lowWidth = _width - highLow.Width;
            _parityX = (int)(resolution.X0 & 1);
            _parityY = (int)(resolution.Y0 & 1);
            _y = _parityY;
            _stride = GetStride(_width);
            _offset = (int)Math.Min(length, int.MaxValue);
            length += (long)_stride * Math.Min(RingRows, _height);
        }

        public override int MoveNext(Span<int> buffer)
        {
            while (_givenRows == _finishedRows)
            {
                if (_height == 1)
                {
                    // F.3.6: a signal of one sample is not filtered
                    FilterRow(buffer, 0, verticalScale: 1);
                    HalveSingleRow(GetRow(buffer, 0));
                    _finishedRows = 1;
                }
                else if (_isReversible)
                {
                    LiftReversible(buffer);
                }
                else
                {
                    LiftIrreversible(buffer);
                }
            }

            // The lifting steps that are left do not read the rows that are finished before the last call of them
            return GetRowOffset(_givenRows++);
        }

        private int GetRowOffset(int y) => _offset + ((y & (RingRows - 1)) * _stride);

        private Span<int> GetRow(Span<int> buffer, int y) => buffer.Slice(GetRowOffset(y), _width);

        private Span<float> GetSingleRow(Span<int> buffer, int y) => AsSingle(GetRow(buffer, y));

        private void HalveSingleRow(Span<int> row)
        {
            if (_parityY == 0)
                return;

            if (_isReversible)
            {
                foreach (ref var value in row)
                {
                    value >>= 1;
                }
            }
            else
            {
                foreach (ref var value in AsSingle(row))
                {
                    value *= 0.5f;
                }
            }
        }

        // F-5 on the row y, then F-6 on the row above it, as Jpeg2000Dwt does down a strip of columns
        private void LiftReversible(Span<int> buffer)
        {
            var y = _y;
            _y += 2;
            while (_filteredRows < _height && _filteredRows <= y + 1)
            {
                FilterRow(buffer, _filteredRows++, verticalScale: 1);
            }

            if (y >= 2 && y <= _height - 2)
            {
                Jpeg2000Dwt.LiftReversibleRows(GetRow(buffer, y - 2), GetRow(buffer, y - 1), GetRow(buffer, y), GetRow(buffer, y + 1));
            }
            else
            {
                if (y < _height)
                {
                    Jpeg2000Dwt.LiftRow(GetRow(buffer, y), GetRow(buffer, Jpeg2000Dwt.Mirror(y - 1, _height)), GetRow(buffer, Jpeg2000Dwt.Mirror(y + 1, _height)), bias: 2, shift: 2, subtract: true);
                }

                if (y >= 1 && y <= _height)
                {
                    Jpeg2000Dwt.LiftRow(GetRow(buffer, y - 1), GetRow(buffer, Jpeg2000Dwt.Mirror(y - 2, _height)), GetRow(buffer, Jpeg2000Dwt.Mirror(y, _height)), bias: 0, shift: 1, subtract: false);
                }
            }

            _finishedRows = Math.Min(y, _height);
        }

        // The step delta on the row y, and each step after it on the row above the one of the step before
        private void LiftIrreversible(Span<int> buffer)
        {
            var y = _y;
            _y += 2;

            // The scaling factors of the two rows that the four steps read for the first time are applied with the steps
            var isInner = y >= 4 && y <= _height - 2;
            while (_filteredRows < _height && _filteredRows <= y + 1)
            {
                var scale = isInner ? 1 : ((_filteredRows + _parityY) & 1) == 0 ? Jpeg2000Dwt.K : Jpeg2000Dwt.InverseK;
                FilterRow(buffer, _filteredRows++, scale);
            }

            if (isInner)
            {
                Jpeg2000Dwt.LiftIrreversibleRows(GetSingleRow(buffer, y - 4), GetSingleRow(buffer, y - 3), GetSingleRow(buffer, y - 2), GetSingleRow(buffer, y - 1), GetSingleRow(buffer, y), GetSingleRow(buffer, y + 1));
            }
            else
            {
                LiftRow(buffer, y, Jpeg2000Dwt.Delta);
                LiftRow(buffer, y - 1, Jpeg2000Dwt.Gamma);
                LiftRow(buffer, y - 2, Jpeg2000Dwt.Beta);
                LiftRow(buffer, y - 3, Jpeg2000Dwt.Alpha);
            }

            _finishedRows = Math.Clamp(y - 2, 0, _height);
        }

        private void LiftRow(Span<int> buffer, int y, float factor)
        {
            if (y < 0 || y >= _height)
                return;

            Jpeg2000Dwt.LiftRow(GetSingleRow(buffer, y), GetSingleRow(buffer, Jpeg2000Dwt.Mirror(y - 1, _height)), GetSingleRow(buffer, Jpeg2000Dwt.Mirror(y + 1, _height)), factor);
        }

        // HOR_SR on a row, whose two halves are in the level below and in the sub-bands
        private void FilterRow(Span<int> buffer, int y, float verticalScale)
        {
            var line = GetRow(buffer, y);
            int low;
            int high;
            if (((y + _parityY) & 1) == 0)
            {
                low = _lower.MoveNext(buffer);
                high = _highLow.MoveNext(buffer);
            }
            else
            {
                low = _lowHigh.MoveNextSparse(buffer);
                high = _highHigh.MoveNextSparse(buffer);
                if ((_lowHigh.IsZero || _lowWidth == 0) && (_highHigh.IsZero || _highHigh.Width == 0))
                {
                    // The filter gives zeros
                    line.Clear();
                    return;
                }

                if (_lowHigh.IsZero)
                {
                    buffer.Slice(low, _lowWidth).Clear();
                }

                if (_highHigh.IsZero)
                {
                    buffer.Slice(high, _highHigh.Width).Clear();
                }
            }

            var lowRow = buffer.Slice(low, _lowWidth);
            var highRow = buffer.Slice(high, _width - _lowWidth);
            if (_isReversible)
            {
                Jpeg2000Dwt.InverseReversibleRow(lowRow, highRow, _parityX, line);
            }
            else
            {
                Jpeg2000Dwt.InverseIrreversibleRow(AsSingle(lowRow), AsSingle(highRow), _parityX, AsSingle(line), verticalScale);
            }
        }
    }
}
