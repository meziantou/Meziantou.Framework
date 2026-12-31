using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Turns the samples of the tile-components of a tile into rows of pixels: the palette, the replication of the
/// sub-sampled chrominances, the conversion of sYCC to RGB, the scaling to 8 or 16 bits, and the order of the channels.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Depths: samples of 8 bits (in an image without deeper channel) and of 16 bits are stored as they are; the others are
/// scaled exactly, <c>(v * targetMax + max / 2) / max</c>, to 8 bits when no channel has more, to 16 bits otherwise. The
/// scaled values of a depth are tabulated once when the image has at least as many pixels as the depth has values.
/// </description></item>
/// <item><description>
/// Sub-sampling: a pixel at the column <c>x</c> of the reference grid takes the sample <c>floor(x / XRsiz)</c> of a
/// component, or the first sample of the component when that one is before it; likewise for the rows. The tile of the pixel
/// may not hold this sample: <see cref="WriteTileEdges"/> writes these pixels (<see cref="Jpeg2000TileEdges"/>). A
/// chrominance without any sample in the image is neutral.
/// </description></item>
/// <item><description>
/// sYCC (IEC 61966-2-1, Amendment 1): <c>R = Y + 1.402 Cr</c>, <c>G = Y - 0.344136 Cb - 0.714136 Cr</c>,
/// <c>B = Y + 1.772 Cb</c>, where the chrominances are offset by half of their range. The products use constants with 16
/// fractional bits (91881, 22553, 46802 and 116130), the sum is rounded half up and clamped to the range of the depth.
/// </description></item>
/// <item><description>
/// CMYK: the samples are amounts of ink, 0 for none (T.801, Table M.25). They are scaled like the other samples, then
/// converted to the destination profile of the load, with the opacity channel copied.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class Jpeg2000RowWriter : IDisposable
{
    private const int FixedPointBits = 16;
    private const int MaxPrecision = 16;
    private const long RedFromRedDifference = 91881;
    private const long GreenFromBlueDifference = 22553;
    private const long GreenFromRedDifference = 46802;
    private const long BlueFromBlueDifference = 116130;

    private readonly ImageCodecContext _context;
    private readonly Jpeg2000Siz _siz;
    private readonly Jpeg2000ChannelLayout _layout;
    private readonly DecodedFrameSink _sink;
    private readonly Jpeg2000Channel[] _channels;
    private readonly IccPipeline? _inkConversion;
    private readonly int _reduction;
    private readonly Jpeg2000Area _window;

    // The scaled value of every sample, by depth: null for a depth that is not scaled or not worth a table
    private readonly Av1PooledArray<ushort>?[] _scaleTables = new Av1PooledArray<ushort>?[MaxPrecision + 1];
    private bool _hasScaleTables;
    private bool _hasEdges;
    private Jpeg2000TileEdges? _edges;
    private Av1PooledArray<int>? _values;
    private PooledBuffer? _row;
    private PooledBuffer? _inks;

    /// <summary>Initializes a writer of the pixels of an area of the image.</summary>
    /// <param name="context">The decoding context.</param>
    /// <param name="siz">The image and tile size.</param>
    /// <param name="layout">The channels of the image.</param>
    /// <param name="sink">The frame the pixels are written to: as large as <paramref name="window"/>.</param>
    /// <param name="inkConversion">The conversion of CMYK inks, or <see langword="null"/>.</param>
    /// <param name="reduction">The number of resolution levels the decoder discards.</param>
    /// <param name="window">The area of the reference grid, at the decoded resolution (<see cref="Jpeg2000TileGeometry.OutputX0"/>), that the frame holds.</param>
    public Jpeg2000RowWriter(ImageCodecContext context, Jpeg2000Siz siz, Jpeg2000ChannelLayout layout, DecodedFrameSink sink, IccPipeline? inkConversion, int reduction, Jpeg2000Area window)
    {
        _reduction = reduction;
        _window = window;
        _context = context;
        _siz = siz;
        _layout = layout;
        _sink = sink;
        _inkConversion = inkConversion;
        _channels = layout.Alpha is { } alpha ? [.. layout.Colors, alpha] : layout.Colors;
    }

    /// <summary>Writes the pixels of a tile whose tile-components hold their samples, in the window of the frame.</summary>
    /// <param name="geometry">The partition of the tile.</param>
    /// <param name="rows">The samples of the tile-components, when they are rebuilt row by row; otherwise, their planes hold them.</param>
    /// <exception cref="InvalidImageContentException">A sample is not an index of the palette.</exception>
    public void WriteTile(Jpeg2000TileGeometry geometry, Jpeg2000TileRows? rows = null)
    {
        if (!_hasEdges)
        {
            _hasEdges = true;
            _edges = Jpeg2000TileEdges.Create(_context.Scope, _siz, _reduction, _window, _channels);
        }

        if (_edges is not null)
        {
            KeepEdgeSamples(_edges, geometry);
        }

        var area = new Jpeg2000Area(geometry.OutputX0, geometry.OutputY0, geometry.OutputX1, geometry.OutputY1).Intersect(_window);
        if (area.IsEmpty)
            return;

        var width = (int)(area.X1 - area.X0);
        var height = (int)(area.Y1 - area.Y0);
        var left = (int)(area.X0 - _window.X0);
        var top = (int)(area.Y0 - _window.Y0);
        var channelCount = _channels.Length;
        var destinationBytesPerPixel = PixelFormats.GetBytesPerPixel(_sink.DestinationPixelFormat);
        var values = RentRow(width, out var row);
        using var lease = _sink.LeaseCurrentFrame();
        for (var y = 0; y < height; y++)
        {
            if ((y & 63) == 0)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
            }

            for (var k = 0; k < channelCount; k++)
            {
                ReadChannel(geometry, rows, _channels[k], area.X0, area.Y0 + y, values.Slice(k * width, width));
            }

            ConvertRow(values, width, row);
            var destination = lease.GetRowBytes(top + y).Slice(left * destinationBytesPerPixel, width * destinationBytesPerPixel);
            StoreRow(row, destination);
        }
    }

    /// <summary>
    /// Writes the pixels whose channels come from several tiles, once every tile is written: the edges of the tiles, whose
    /// first pixels take a sub-sampled chrominance of the tile before.
    /// </summary>
    public void WriteTileEdges()
    {
        if (_edges is not { } edges)
            return;

        var windowWidth = (int)(_window.X1 - _window.X0);
        var sourceBytesPerPixel = PixelFormats.GetBytesPerPixel(_sink.SourcePixelFormat);
        var destinationBytesPerPixel = PixelFormats.GetBytesPerPixel(_sink.DestinationPixelFormat);
        using var lease = _sink.LeaseCurrentFrame();
        if (edges.ColumnCount > 0)
        {
            var values = RentRow(edges.ColumnCount, out var row);
            for (var y = _window.Y0; y < _window.Y1; y++)
            {
                if ((y & 63) == 0)
                {
                    _context.CancellationToken.ThrowIfCancellationRequested();
                }

                for (var k = 0; k < _channels.Length; k++)
                {
                    Widen(edges.GetColumnSamples(k, y), values.Slice(k * edges.ColumnCount, edges.ColumnCount));
                }

                ConvertRow(values, edges.ColumnCount, row);
                var destination = lease.GetRowBytes((int)(y - _window.Y0));
                foreach (var run in edges.Columns)
                {
                    var length = (int)(run.End - run.Start);
                    StoreRow(row.Slice(run.Offset * sourceBytesPerPixel, length * sourceBytesPerPixel), destination.Slice((int)(run.Start - _window.X0) * destinationBytesPerPixel, length * destinationBytesPerPixel));
                }
            }
        }

        foreach (var run in edges.Rows)
        {
            var values = RentRow(windowWidth, out var row);
            for (var y = run.Start; y < run.End; y++)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                for (var k = 0; k < _channels.Length; k++)
                {
                    Widen(edges.GetRowSamples(k, run.Offset + (int)(y - run.Start)), values.Slice(k * windowWidth, windowWidth));
                }

                ConvertRow(values, windowWidth, row);
                StoreRow(row, lease.GetRowBytes((int)(y - _window.Y0))[..(windowWidth * destinationBytesPerPixel)]);
            }
        }

        static void Widen(ReadOnlySpan<ushort> source, Span<int> destination)
        {
            for (var x = 0; x < source.Length; x++)
            {
                destination[x] = source[x];
            }
        }
    }

    public void Dispose()
    {
        _edges?.Dispose();
        _edges = null;
        _values?.Dispose();
        _values = null;
        _row?.Dispose();
        _row = null;
        _inks?.Dispose();
        _inks = null;
        for (var i = 0; i < _scaleTables.Length; i++)
        {
            _scaleTables[i]?.Dispose();
            _scaleTables[i] = null;
        }
    }

    /// <summary>Gets an upper bound of the bytes that the rows of a tile of a width, and the tables, charge to the scope.</summary>
    public long GetMaxChargedSize(long width)
    {
        // The inks of a pixel take 5 samples of 16 bits at most (ConvertInks)
        var scope = _context.Scope;
        var total = scope.GetChargedSize(width * _channels.Length * sizeof(int)) + scope.GetChargedSize(width * PixelFormats.GetBytesPerPixel(_sink.SourcePixelFormat));
        if (_inkConversion is not null)
        {
            total += scope.GetChargedSize(width * 5 * sizeof(ushort));
        }

        foreach (var channel in _channels)
        {
            total += scope.GetChargedSize((1L << channel.Precision) * sizeof(ushort));
        }

        return total;
    }

    /// <summary>Gets the values of the channels of a row, one channel after the other, and the bytes of its pixels in the source format of the sink.</summary>
    private Span<int> RentRow(int width, out Span<byte> row)
    {
        var length = (long)width * _channels.Length;
        if (_values is null || _values.Length < length)
        {
            _values?.Dispose();
            _values = null;
            _values = Av1PooledArray<int>.Rent(_context.Scope, length, clear: false);
        }

        var rowLength = checked(width * PixelFormats.GetBytesPerPixel(_sink.SourcePixelFormat));
        if (_row is null || _row.Length < rowLength)
        {
            _row?.Dispose();
            _row = null;
            _row = _context.Scope.Rent(rowLength, AllocationKind.DecoderState, clear: false);
        }

        EnsureScaleTables(TargetMax);
        row = _row.RawBuffer.AsSpan(0, rowLength);
        return _values.Span;
    }

    /// <summary>Converts the samples of the channels of a row to pixels in the source format of the sink; the samples are overwritten.</summary>
    private void ConvertRow(Span<int> values, int width, Span<byte> row)
    {
        if (_layout.Kind == Jpeg2000ColorKind.Sycc)
        {
            ConvertSycc(values[..width], values.Slice(width, width), values.Slice(2 * width, width), _layout.Colors[0].Precision);
        }

        for (var k = 0; k < _channels.Length; k++)
        {
            var precision = _channels[k].Precision;
            if (_scaleTables[precision] is { } table)
            {
                Scale(values.Slice(k * width, width), table.Span);
            }
            else
            {
                Scale(values.Slice(k * width, width), precision, TargetMax);
            }
        }

        if (_inkConversion is { } inkConversion)
        {
            ConvertInks(inkConversion, values, width, row);
        }
        else
        {
            Pack(values, width, _sink.SourcePixelFormat, row);
        }
    }

    /// <summary>Writes pixels of the source format of the sink to a row of the frame.</summary>
    private void StoreRow(ReadOnlySpan<byte> row, Span<byte> destination)
    {
        if (_sink.Plan.IsIdentity)
        {
            row.CopyTo(destination);
        }
        else
        {
            _sink.Plan.ConvertRow(row, destination);
        }
    }

    /// <summary>
    /// Keeps the samples of a tile that the edge pixels of the image take, in its own pixels or in those of the tiles after it.
    /// </summary>
    private void KeepEdgeSamples(Jpeg2000TileEdges edges, Jpeg2000TileGeometry geometry)
    {
        for (var k = 0; k < _channels.Length; k++)
        {
            var channel = _channels[k];
            var size = _siz.Components[channel.Component];
            var samples = geometry.Components[channel.Component].SampleArea;
            if (samples.IsEmpty)
                continue;

            // The pixels that take a sample of the tile-component: those before the first sample of the component take it too
            var image = _siz.GetComponentArea(channel.Component, _reduction);
            var x0 = samples.X0 == image.X0 ? _window.X0 : Math.Max(_window.X0, samples.X0 * size.XSubsampling);
            var y0 = samples.Y0 == image.Y0 ? _window.Y0 : Math.Max(_window.Y0, samples.Y0 * size.YSubsampling);
            var x1 = Math.Min(_window.X1, samples.X1 * size.XSubsampling);
            var y1 = Math.Min(_window.Y1, samples.Y1 * size.YSubsampling);
            for (var i = FindRun(edges.Columns, x0); i < edges.Columns.Length && edges.Columns[i].Start < x1; i++)
            {
                var run = edges.Columns[i];
                var start = Math.Max(run.Start, x0);
                var width = (int)(Math.Min(run.End, x1) - start);
                for (var y = y0; y < y1; y++)
                {
                    Keep(geometry, channel, start, y, width, edges.GetColumnSamples(k, y).Slice(run.Offset + (int)(start - run.Start), width));
                }
            }

            for (var i = FindRun(edges.Rows, y0); i < edges.Rows.Length && edges.Rows[i].Start < y1; i++)
            {
                var run = edges.Rows[i];
                var width = (int)(x1 - x0);
                for (var y = Math.Max(run.Start, y0); y < Math.Min(run.End, y1); y++)
                {
                    Keep(geometry, channel, x0, y, width, edges.GetRowSamples(k, run.Offset + (int)(y - run.Start)).Slice((int)(x0 - _window.X0), width));
                }
            }
        }

        // The first run that ends after a position
        static int FindRun(Jpeg2000TileEdges.Run[] runs, long position)
        {
            var low = 0;
            var high = runs.Length;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (runs[middle].End <= position)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }

    private void Keep(Jpeg2000TileGeometry geometry, Jpeg2000Channel channel, long x, long y, int width, Span<ushort> destination)
    {
        var values = RentRow(width, out _)[..width];
        ReadChannel(geometry, rows: null, channel, x, y, values);
        for (var i = 0; i < values.Length; i++)
        {
            destination[i] = (ushort)values[i];
        }
    }

    /// <summary>Converts luminance and chrominance samples to red, green and blue samples of the same depth, in place.</summary>
    internal static void ConvertSycc(Span<int> first, Span<int> second, Span<int> third, int precision)
    {
        var offset = 1 << (precision - 1);
        var maximum = (1 << precision) - 1;
        const long Half = 1L << (FixedPointBits - 1);
        for (var i = 0; i < first.Length; i++)
        {
            long luminance = first[i];
            long blueDifference = second[i] - offset;
            long redDifference = third[i] - offset;
            var red = luminance + (((RedFromRedDifference * redDifference) + Half) >> FixedPointBits);
            var green = luminance + ((Half - (GreenFromBlueDifference * blueDifference) - (GreenFromRedDifference * redDifference)) >> FixedPointBits);
            var blue = luminance + (((BlueFromBlueDifference * blueDifference) + Half) >> FixedPointBits);
            first[i] = (int)Math.Clamp(red, 0, maximum);
            second[i] = (int)Math.Clamp(green, 0, maximum);
            third[i] = (int)Math.Clamp(blue, 0, maximum);
        }
    }

    /// <summary>Scales samples of <paramref name="precision"/> bits to the range 0 to <paramref name="targetMax"/>, in place.</summary>
    internal static void Scale(Span<int> values, int precision, int targetMax)
    {
        var max = (1 << precision) - 1;
        if (max == targetMax)
            return;

        var half = max / 2;
        foreach (ref var value in values)
        {
            value = (int)((((long)value * targetMax) + half) / max);
        }
    }

    /// <summary>Writes the scaled value of every sample of <paramref name="precision"/> bits: <c>table[v]</c> is what <see cref="Scale(Span{int}, int, int)"/> gives for <c>v</c>.</summary>
    /// <param name="table">Receives <c>2^precision</c> values.</param>
    /// <param name="precision">The number of bits of the samples, 1 to 16.</param>
    /// <param name="targetMax">The largest scaled value, at most 65535.</param>
    internal static void BuildScaleTable(Span<ushort> table, int precision, int targetMax)
    {
        var max = (1 << precision) - 1;
        var half = max / 2;
        table = table[..(max + 1)];
        for (var value = 0; value < table.Length; value++)
        {
            table[value] = (ushort)((((long)value * targetMax) + half) / max);
        }
    }

    /// <summary>Scales samples in place with the table of their depth (<see cref="BuildScaleTable"/>).</summary>
    /// <exception cref="IndexOutOfRangeException">A sample is out of the range of the depth.</exception>
    internal static void Scale(Span<int> values, ReadOnlySpan<ushort> table)
    {
        foreach (ref var value in values)
        {
            value = table[value];
        }
    }

    private int TargetMax => _layout.IsSixteenBit ? ushort.MaxValue : byte.MaxValue;

    private void EnsureScaleTables(int targetMax)
    {
        if (_hasScaleTables)
            return;

        // A table costs one division per value of the depth, the samples one per pixel and per channel
        _hasScaleTables = true;
        var pixelCount = _siz.Width * _siz.Height;
        foreach (var channel in _channels)
        {
            var precision = channel.Precision;
            var valueCount = 1 << precision;
            if (valueCount - 1 == targetMax || valueCount > pixelCount || _scaleTables[precision] is not null)
                continue;

            var table = Av1PooledArray<ushort>.Rent(_context.Scope, valueCount, clear: false);
            _scaleTables[precision] = table;
            BuildScaleTable(table.Span, precision, targetMax);
        }
    }

    private void ReadChannel(Jpeg2000TileGeometry geometry, Jpeg2000TileRows? rows, Jpeg2000Channel channel, long x, long y, Span<int> values)
    {
        var size = _siz.Components[channel.Component];
        var component = geometry.Components[channel.Component];
        // The plane holds the samples of its sample area, which has every sample of the tile the window of the frame reads
        var area = component.SampleArea;
        if (area.IsEmpty)
        {
            // Only a chrominance is sub-sampled, so only a chrominance has no sample for a pixel. The neutral one is right
            // when the component has no sample in the image; otherwise, the pixel is an edge that is written again
            values.Fill(1 << (channel.Precision - 1));
            return;
        }

        var sampleWidth = (int)(area.X1 - area.X0);
        var rowIndex = (int)(Math.Clamp(y / size.YSubsampling, area.Y0, area.Y1 - 1) - area.Y0);
        var samples = rows is null ? component.Samples.Slice(rowIndex * sampleWidth, sampleWidth) : rows.GetRow(channel.Component, rowIndex);
        if (size.XSubsampling == 1)
        {
            samples.Slice((int)(x - area.X0), values.Length).CopyTo(values);
        }
        else
        {
            ReplicateColumns(samples, values, x, size.XSubsampling, area.X0);
        }

        if (channel.PaletteColumn >= 0)
        {
            var column = _layout.Palette!.GetColumn(channel.PaletteColumn);
            foreach (ref var value in values)
            {
                if ((uint)value >= (uint)column.Length)
                    throw Jpeg2000Format.Invalid(string.Create(CultureInfo.InvariantCulture, $"a sample is the index {value} of a palette of {column.Length} entries."));

                value = column[value];
            }
        }
    }

    /// <summary>
    /// Gives each pixel of a row the sample of a sub-sampled component under it: the pixel at the column <c>x</c> of the
    /// reference grid takes the sample <c>clamp(floor(x / subsampling), x0, x0 + samples.Length - 1) - x0</c>.
    /// </summary>
    /// <param name="samples">The samples of the row of the tile-component.</param>
    /// <param name="values">Receives the sample of each pixel.</param>
    /// <param name="left">The column of the first pixel on the reference grid.</param>
    /// <param name="subsampling">The horizontal sub-sampling of the component (XRsiz).</param>
    /// <param name="x0">The column of the first sample of the tile-component, on the grid of the component.</param>
    internal static void ReplicateColumns(ReadOnlySpan<int> samples, Span<int> values, long left, int subsampling, long x0)
    {
        // The pixels are taken by runs of the same component column: the first and the last runs may be shorter
        var column = left / subsampling;
        var run = subsampling - (int)(left % subsampling);
        var last = samples.Length - 1;
        var i = 0;
        while (i < values.Length)
        {
            var sample = samples[(int)Math.Clamp(column - x0, 0, last)];
            var end = Math.Min(i + run, values.Length);
            for (; i < end; i++)
            {
                values[i] = sample;
            }

            column++;
            run = subsampling;
        }
    }

    private void ConvertInks(IccPipeline conversion, ReadOnlySpan<int> values, int width, Span<byte> row)
    {
        // The four inks of each pixel, then its opacity: bytes become Rgb24 or Rgba32, 16-bit samples become Rgba64
        var channelCount = _channels.Length;
        var isSixteenBit = _layout.IsSixteenBit;
        var samplesPerPixel = isSixteenBit ? 5 : channelCount;
        var length = checked(width * samplesPerPixel * (isSixteenBit ? sizeof(ushort) : 1));
        if (_inks is null || _inks.Length < length)
        {
            _inks?.Dispose();
            _inks = null;
            _inks = _context.Scope.Rent(length, AllocationKind.DecoderState, clear: false);
        }

        if (!isSixteenBit)
        {
            var inks = _inks.RawBuffer.AsSpan(0, length);
            for (var k = 0; k < channelCount; k++)
            {
                var channel = values.Slice(k * width, width);
                for (var x = 0; x < width; x++)
                {
                    inks[(x * channelCount) + k] = (byte)channel[x];
                }
            }

            ColorConversionKernels.Convert<byte, IccByteSample>(conversion, inks, row, channelCount, channelCount - 1);
            return;
        }

        var deepInks = unsafe(MemoryMarshal.Cast<byte, ushort>(_inks.RawBuffer.AsSpan(0, length)));
        for (var k = 0; k < 5; k++)
        {
            if (k >= channelCount)
            {
                for (var x = 0; x < width; x++)
                {
                    deepInks[(x * 5) + k] = ushort.MaxValue;
                }

                continue;
            }

            var channel = values.Slice(k * width, width);
            for (var x = 0; x < width; x++)
            {
                deepInks[(x * 5) + k] = (ushort)channel[x];
            }
        }

        ColorConversionKernels.Convert<ushort, IccUInt16Sample>(conversion, deepInks, unsafe(MemoryMarshal.Cast<byte, ushort>(row)), 5, 4);
    }

    private void Pack(ReadOnlySpan<int> values, int width, PixelFormat format, Span<byte> row)
    {
        var colorCount = _layout.Colors.Length;
        var first = values[..width];
        var second = colorCount >= 3 ? values.Slice(width, width) : first;
        var third = colorCount >= 3 ? values.Slice(2 * width, width) : first;
        var alpha = _layout.Alpha is null ? default : values.Slice(colorCount * width, width);
        switch (format)
        {
            case PixelFormat.Gray8:
                PackGray8(first, row);
                break;

            case PixelFormat.Gray16:
            {
                var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
                for (var x = 0; x < width; x++)
                {
                    samples[x] = (ushort)first[x];
                }

                break;
            }

            case PixelFormat.Rgb24:
                PackRgb24(first, second, third, row);
                break;

            case PixelFormat.Rgba32:
                PackRgba32(first, second, third, alpha, row);
                break;

            case PixelFormat.Rgba64:
            {
                var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
                for (var x = 0; x < width; x++)
                {
                    samples[4 * x] = (ushort)first[x];
                    samples[(4 * x) + 1] = (ushort)second[x];
                    samples[(4 * x) + 2] = (ushort)third[x];
                    samples[(4 * x) + 3] = alpha.IsEmpty ? ushort.MaxValue : (ushort)alpha[x];
                }

                break;
            }

            default:
                throw new InvalidOperationException($"The pixel format {format} is not a layout of the JPEG 2000 decoder.");
        }
    }

    /// <summary>Packs three channels of samples into 8-bit RGB pixels: the low 8 bits of each sample.</summary>
    /// <param name="red">The first channel.</param>
    /// <param name="green">The second channel; as long as <paramref name="red"/>.</param>
    /// <param name="blue">The third channel; as long as <paramref name="red"/>.</param>
    /// <param name="row">Receives three bytes per pixel.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void PackRgb24(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, Span<byte> row)
    {
        var width = red.Length;
        green = green[..width];
        blue = blue[..width];
        row = row[..(3 * width)];
        var x = 0;
        if (Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            // Four pixels are four 32-bit lanes (red, green, blue in their three low bytes) whose low three bytes are
            // gathered into the first 12 bytes; the last 4 bytes, written past the four pixels, belong to the pixels that
            // follow and are written after them
            var bytes = Vector128.Create(0xFF);
            var gather = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 0xFF, 0xFF, 0xFF, 0xFF);
            for (; x <= width - 4 && (3 * x) + 16 <= row.Length; x += 4)
            {
                var pixels = (Vector128.Create(red[x..]) & bytes) | ((Vector128.Create(green[x..]) & bytes) << 8) | ((Vector128.Create(blue[x..]) & bytes) << 16);
                Vector128.Shuffle(pixels.AsByte(), gather).CopyTo(row[(3 * x)..]);
            }
        }

        PackRgb24Scalar(red[x..], green[x..], blue[x..], row[(3 * x)..]);
    }

    /// <summary>The scalar reference of <see cref="PackRgb24"/>.</summary>
    internal static void PackRgb24Scalar(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, Span<byte> row)
    {
        for (var x = 0; x < red.Length; x++)
        {
            row[3 * x] = (byte)red[x];
            row[(3 * x) + 1] = (byte)green[x];
            row[(3 * x) + 2] = (byte)blue[x];
        }
    }

    /// <summary>Packs four channels of samples into 8-bit RGBA pixels: the low 8 bits of each sample, the opacity 255 when <paramref name="alpha"/> is empty.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void PackRgba32(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, ReadOnlySpan<int> alpha, Span<byte> row)
    {
        var width = red.Length;
        green = green[..width];
        blue = blue[..width];
        row = row[..(4 * width)];
        var x = 0;
        if (Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            var bytes = Vector128.Create(0xFF);
            var opaque = Vector128.Create(unchecked((int)0xFF000000));
            for (; x <= width - 4; x += 4)
            {
                var pixels = (Vector128.Create(red[x..]) & bytes) | ((Vector128.Create(green[x..]) & bytes) << 8) | ((Vector128.Create(blue[x..]) & bytes) << 16);
                pixels |= alpha.IsEmpty ? opaque : Vector128.Create(alpha[x..]) << 24;
                pixels.AsByte().CopyTo(row[(4 * x)..]);
            }
        }

        PackRgba32Scalar(red[x..], green[x..], blue[x..], alpha.IsEmpty ? alpha : alpha[x..], row[(4 * x)..]);
    }

    /// <summary>The scalar reference of <see cref="PackRgba32"/>.</summary>
    internal static void PackRgba32Scalar(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, ReadOnlySpan<int> alpha, Span<byte> row)
    {
        for (var x = 0; x < red.Length; x++)
        {
            row[4 * x] = (byte)red[x];
            row[(4 * x) + 1] = (byte)green[x];
            row[(4 * x) + 2] = (byte)blue[x];
            row[(4 * x) + 3] = alpha.IsEmpty ? byte.MaxValue : (byte)alpha[x];
        }
    }

    /// <summary>Packs a channel of samples into 8-bit gray pixels: the low 8 bits of each sample.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void PackGray8(ReadOnlySpan<int> gray, Span<byte> row)
    {
        row = row[..gray.Length];
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var bytes = Vector128.Create(0xFF);
            for (; x <= gray.Length - 16; x += 16)
            {
                var low = Vector128.Narrow(Vector128.Create(gray[x..]) & bytes, Vector128.Create(gray[(x + 4)..]) & bytes);
                var high = Vector128.Narrow(Vector128.Create(gray[(x + 8)..]) & bytes, Vector128.Create(gray[(x + 12)..]) & bytes);
                Vector128.Narrow(low.AsUInt16(), high.AsUInt16()).CopyTo(row[x..]);
            }
        }

        PackGray8Scalar(gray[x..], row[x..]);
    }

    /// <summary>The scalar reference of <see cref="PackGray8"/>.</summary>
    internal static void PackGray8Scalar(ReadOnlySpan<int> gray, Span<byte> row)
    {
        for (var x = 0; x < gray.Length; x++)
        {
            row[x] = (byte)gray[x];
        }
    }
}
