using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Encodes the image datastream of one PNG image incrementally (the encoder side of <see cref="PngImageDataDecoder"/>):
/// conversion of stored rows to PNG samples (<see cref="PngEncodedLayout"/>), Adam7 pass extraction (empty passes have no
/// scanline), forward filtering (a fixed filter type or the adaptive heuristic), BCL zlib compression, and emission of the
/// compressed bytes as <c>IDAT</c> chunks of at most <see cref="ChunkCapacity"/> bytes, or as APNG <c>fdAT</c> chunks (a
/// 4-byte sequence number followed by at most <see cref="ChunkCapacity"/> compressed bytes) for the frames of an animation.
/// </summary>
/// <remarks>
/// <para>
/// Push-model use: <see cref="Start"/> (or <see cref="StartFrameData"/>) begins a datastream; each <see cref="Encode"/> call processes a bounded band of
/// scanlines (about <see cref="BandBytes"/> unfiltered bytes, at least one scanline, fewer when the output buffer should be
/// flushed) read straight from the frame storage, and returns <see langword="true"/> once the zlib datastream is finished and
/// its last chunk written. Memory is bounded by four scanlines (current, previous, and two filtered ones that are compared), one stored row for Adam7, one
/// chunk buffer and the BCL deflater state, whatever the image size; the image is never copied or buffered as a whole, and
/// neither is the compressed datastream. The pooled buffers are charged to the writer scope; the native deflater state is
/// not (as for the decoder's inflater).
/// </para>
/// <para>
/// Indexed output (color type 3) maps the pixels of each scanline to palette indexes (<see cref="PngIndexedRows"/>, only the
/// pixels of the pass for Adam7) and packs them at the bit depth of the palette, which is only known once the palette is
/// final (<see cref="SetIndexedLayout"/>): the buffers are sized for 8-bit indexes. The filters work on the packed bytes
/// with a distance of one byte.
/// </para>
/// <para>
/// Adaptive filtering applies the heuristic recommended by the PNG specification (section 12.8): every filter type is tried
/// for each scanline and the one with the smallest sum of absolute signed filtered bytes is kept (ties keep the lowest type).
/// The data of a noisy image, such as a photograph, is smaller without a search for matches: a sample of the scanlines tells
/// it before the first one is written (<see cref="ChooseStrategy"/>), and the filter type with the smallest entropy is kept then.
/// Indexed output uses filter type 0 instead, as the same section recommends for palette images and for bit depths below 8:
/// the difference between two indexes is unrelated to the difference between their colors.
/// </para>
/// <para>
/// The encoder of the output of the effort 9 takes its scanlines from a
/// <see cref="PngScanlineSource"/> instead (<see cref="StartSource"/>), with a size, a filter strategy and a source per
/// datastream. Such a datastream can also be counted instead of written: its compressed bytes and the overhead of their
/// chunks are added up (<see cref="CountedBytes"/>) and nothing reaches an output, which is how the candidate encodings
/// are compared.
/// </para>
/// </remarks>
internal sealed partial class PngImageDataEncoder : IDisposable
{
    /// <summary>The largest data length of the emitted <c>IDAT</c> chunks.</summary>
    public const int ChunkCapacity = 32 * 1024;

    /// <summary>The number of unfiltered scanline bytes processed per <see cref="Encode"/> call (at least one scanline).</summary>
    public const int BandBytes = 64 * 1024;

    private readonly PngIndexedRows? _indexedRows;
    private readonly int _passCount;
    private readonly int _maxScanlineLength;
    private PngDataSettings _settings;
    private int _width;
    private int _height;
    private int _fixedFilter;
    private PngEncodedLayout _layout;
    private PngScanlineSource? _source;
    private PngOptimalData? _compressed;
    private int _compressedOffset;
    private PooledBuffer? _current;
    private PooledBuffer? _previous;
    private PooledBuffer? _filtered;
    private PooledBuffer? _otherFiltered;
    private PooledBuffer? _row;
    private PooledBuffer? _chunkBuffer;
    private ChunkStream? _chunks;
    private PngZlibStream? _zlib;

    private int _pass;
    private int _passWidth;
    private int _passHeight;
    private int _passRow;
    private bool _started;
    private bool _strategyPending;
    private bool _choosesStrategy;
    private bool _filterFollowsContent;
    private PngRowContent _content;

    /// <summary>Creates the encoder of images of one size and pixel format, and rents its working buffers.</summary>
    /// <param name="scope">The writer scope, charged for every buffer.</param>
    /// <param name="pixelFormat">The stored pixel format.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="interlaced">Whether Adam7 interlacing is used.</param>
    /// <param name="filter">The filter strategy.</param>
    /// <param name="compressionLevel">The zlib compression level.</param>
    /// <param name="indexedRows">
    /// The palette of indexed output (borrowed, not disposed), or <see langword="null"/> for the layout of the pixel format.
    /// </param>
    /// <exception cref="ImageResourceLimitException">The working buffers exceed the allocation limit.</exception>
    public PngImageDataEncoder(AllocationScope scope, PixelFormat pixelFormat, int width, int height, bool interlaced, PngFilter filter, int compressionLevel, PngIndexedRows? indexedRows = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        // The bit depth of indexed output follows the palette: until it is final, the layout is the widest one
        _indexedRows = indexedRows;
        _layout = indexedRows is null ? PngEncodedLayout.Get(pixelFormat) : PngEncodedLayout.GetIndexed(pixelFormat, bitDepth: 8);
        _maxScanlineLength = -1;
        _width = width;
        _height = height;
        _passCount = interlaced ? PngInterlace.PassCount : 1;
        _settings = new PngDataSettings(filter, compressionLevel);
        _fixedFilter = filter switch
        {
            PngFilter.None => PngFilters.None,
            PngFilter.Sub => PngFilters.Sub,
            PngFilter.Up => PngFilters.Up,
            PngFilter.Average => PngFilters.Average,
            PngFilter.Paeth => PngFilters.Paeth,
            _ when indexedRows is not null => PngFilters.None,
            _ => -1, // Adaptive
        };
        _choosesStrategy = _fixedFilter < 0 && compressionLevel != PngZlib.StoredLevel;

        // The widest scanline is the full width (non-interlaced, or the last Adam7 passes)
        var rowLength = (long)width * _layout.BytesPerPixel;
        if (rowLength + 1 > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(scope.Limits);

        try
        {
            _current = scope.Rent((int)rowLength, AllocationKind.Temporary, clear: false);
            _previous = scope.Rent((int)rowLength, AllocationKind.Temporary);
            _filtered = scope.Rent((int)rowLength + 1, AllocationKind.Temporary, clear: false);
            if (_choosesStrategy)
            {
                _otherFiltered = scope.Rent((int)rowLength + 1, AllocationKind.Temporary, clear: false);
            }

            // One stored row for Adam7, or the indexes of a scanline before they are packed
            if (interlaced || indexedRows is not null)
            {
                _row = scope.Rent((int)rowLength, AllocationKind.Temporary, clear: false);
            }

            _chunkBuffer = scope.Rent(ChunkCapacity, AllocationKind.Temporary, clear: false);
            _chunks = new ChunkStream(_chunkBuffer.RawBuffer.AsMemory(0, ChunkCapacity));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates the encoder of the datastreams of scanline sources (<see cref="StartSource"/>), and rents its working buffers.
    /// </summary>
    /// <param name="scope">The writer scope, charged for every buffer.</param>
    /// <param name="maxScanlineLength">The length of the longest scanline of every source, without its filter type byte.</param>
    /// <param name="interlaced">Whether Adam7 interlacing is used.</param>
    /// <exception cref="ImageResourceLimitException">The working buffers exceed the allocation limit.</exception>
    public PngImageDataEncoder(AllocationScope scope, int maxScanlineLength, bool interlaced)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxScanlineLength);
        if ((long)maxScanlineLength + 1 > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(scope.Limits);

        _layout = PngEncodedLayout.Get(PixelFormat.Rgba32);
        _maxScanlineLength = maxScanlineLength;
        _passCount = interlaced ? PngInterlace.PassCount : 1;
        try
        {
            _current = scope.Rent(maxScanlineLength, AllocationKind.Temporary, clear: false);
            _previous = scope.Rent(maxScanlineLength, AllocationKind.Temporary);
            _filtered = scope.Rent(maxScanlineLength + 1, AllocationKind.Temporary, clear: false);
            _otherFiltered = scope.Rent(maxScanlineLength + 1, AllocationKind.Temporary, clear: false);
            _chunkBuffer = scope.Rent(ChunkCapacity, AllocationKind.Temporary, clear: false);
            _chunks = new ChunkStream(_chunkBuffer.RawBuffer.AsMemory(0, ChunkCapacity));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the number of bytes the last counted datastream (<see cref="StartSource"/>) would write: its compressed bytes and
    /// the length, type, CRC and sequence number fields of their chunks.
    /// </summary>
    public long CountedBytes => _chunks?.CountedBytes ?? 0;

    /// <summary>
    /// Gets a lower bound of the <see cref="CountedBytes"/> of the counted datastream in progress: the bytes counted so far
    /// and the compressed bytes not yet in a chunk. The datastream only grows.
    /// </summary>
    public long CountedLowerBound => _chunks is { } chunks ? chunks.CountedBytes + chunks.PendingBytes : 0;

    /// <summary>
    /// Gets the sequence number of the next <c>fdAT</c> chunk: the value given to <see cref="StartFrameData"/>, incremented
    /// for every emitted chunk.
    /// </summary>
    public uint NextSequenceNumber => _chunks?.SequenceNumber ?? 0;

    /// <summary>Sets the layout of indexed output, once its palette is final and before the first datastream.</summary>
    /// <param name="layout">The indexed layout.</param>
    public void SetIndexedLayout(PngEncodedLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ObjectDisposedException.ThrowIf(_chunks is null, this);
        if (_indexedRows is null || !layout.IsIndexed)
            throw new InvalidOperationException("Only indexed PNG output takes its layout from the palette.");

        if (_started)
            throw new InvalidOperationException("The layout cannot change during a PNG datastream.");

        _layout = layout;
    }

    /// <summary>Starts a new datastream emitted as <c>IDAT</c> chunks (the previous one, if any, must be complete).</summary>
    public void Start() => StartCore(frameData: false, sequenceNumber: 0);

    /// <summary>Starts a new datastream emitted as APNG <c>fdAT</c> chunks (the previous one, if any, must be complete).</summary>
    /// <param name="sequenceNumber">The sequence number of the first <c>fdAT</c> chunk; read <see cref="NextSequenceNumber"/> once the datastream is finished.</param>
    public void StartFrameData(uint sequenceNumber) => StartCore(frameData: true, sequenceNumber);

    /// <summary>Starts a new datastream of the scanlines of a source (the previous one, if any, must be complete).</summary>
    /// <param name="source">The scanlines, borrowed until the datastream is finished.</param>
    /// <param name="settings">The filters and the compression; <see cref="PngFilter.Adaptive"/> is a heuristic, whatever the samples.</param>
    /// <param name="frameData">Whether the datastream is emitted as APNG <c>fdAT</c> chunks.</param>
    /// <param name="sequenceNumber">The sequence number of the first <c>fdAT</c> chunk.</param>
    /// <param name="count">Whether the datastream is only counted (<see cref="CountedBytes"/>): nothing is written.</param>
    /// <param name="filterFollowsContent">Whether <see cref="PngFilter.Adaptive"/> follows the content of the rows of a rendered page (<see cref="PngRowContent"/>): a repeated row is written as zeros, text and flat areas without a filter, and continuous tones with the heuristic.</param>
    /// <param name="choosesStrategy">Whether a sample of the scanlines chooses the zlib strategy (<see cref="ChooseStrategy"/>) when the filter is <see cref="PngFilter.Adaptive"/>.</param>
    /// <param name="keptData">Receives the compressed bytes of a counted datastream, borrowed until it is finished (<see cref="StartCompressed"/> writes them).</param>
    public void StartSource(PngScanlineSource source, PngDataSettings settings, bool frameData, uint sequenceNumber, bool count, bool filterFollowsContent = false, bool choosesStrategy = false, PngOptimalData? keptData = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_chunks is null, this);
        if (_maxScanlineLength < 0)
            throw new InvalidOperationException("This PNG datastream encoder reads stored rows, not scanline sources.");

        if (_started)
            throw new InvalidOperationException("The previous PNG datastream is not complete.");

        if (source.GetScanlineLength(source.Width) > _maxScanlineLength)
            throw new ArgumentException("The scanlines of the source are longer than the buffers of the encoder.", nameof(source));

        _source = source;
        _width = source.Width;
        _height = source.Height;
        _fixedFilter = GetFilterType(settings.Filter);
        _settings = settings;
        _choosesStrategy = choosesStrategy && _fixedFilter < 0 && source.SuitsAdaptiveFilter && settings.Level != PngZlib.StoredLevel;
        _filterFollowsContent = filterFollowsContent;
        _content = default;
        StartCore(frameData, sequenceNumber, count);
        _chunks.KeptData = keptData;
    }

    /// <summary>Starts a new datastream whose compressed bytes are known (the previous one, if any, must be complete); <see cref="EncodeCompressed"/> writes it.</summary>
    /// <param name="data">The datastream, borrowed until it is written.</param>
    /// <param name="frameData">Whether the datastream is emitted as APNG <c>fdAT</c> chunks.</param>
    /// <param name="sequenceNumber">The sequence number of the first <c>fdAT</c> chunk.</param>
    public void StartCompressed(PngOptimalData data, bool frameData, uint sequenceNumber)
    {
        ArgumentNullException.ThrowIfNull(data);
        ObjectDisposedException.ThrowIf(_chunks is null, this);
        if (_started)
            throw new InvalidOperationException("The previous PNG datastream is not complete.");

        _chunks.Reset(frameData, sequenceNumber, counting: false);
        _compressed = data;
        _compressedOffset = 0;
        _started = true;
    }

    /// <summary>Gets the filter type of a strategy that uses one type for every scanline, or -1 for the heuristic.</summary>
    /// <param name="filter">The filter strategy.</param>
    /// <returns>The filter type, or -1.</returns>
    private static int GetFilterType(PngFilter filter) => filter switch
    {
        PngFilter.None => PngFilters.None,
        PngFilter.Sub => PngFilters.Sub,
        PngFilter.Up => PngFilters.Up,
        PngFilter.Average => PngFilters.Average,
        PngFilter.Paeth => PngFilters.Paeth,
        _ => -1, // Adaptive
    };

    private void StartCore(bool frameData, uint sequenceNumber, bool count = false)
    {
        ObjectDisposedException.ThrowIf(_chunks is null, this);
        if (_started)
            throw new InvalidOperationException("The previous PNG datastream is not complete.");

        _chunks.Reset(frameData, sequenceNumber, count);

        // The strategy is chosen once the scanlines can be read: the deflater is created then
        _strategyPending = _choosesStrategy;
        _zlib = _strategyPending ? null : CreateZlib();
        _pass = -1;
        _started = true;
        StartNextPass();
    }

    /// <summary>Encodes the next band of scanlines of <paramref name="storage"/>, appending complete chunks to <paramref name="output"/>.</summary>
    /// <param name="storage">The pixels of the image (leased for the duration of the call).</param>
    /// <param name="output">The output buffer.</param>
    /// <returns><see langword="true"/> when the datastream is finished (its last chunk written).</returns>
    public bool Encode(PixelStorage storage, ImageOutputBuffer output)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(output);
        if (_source is not null)
            throw new InvalidOperationException("The PNG datastream in progress reads a scanline source.");

        if (!_started)
            throw new InvalidOperationException("No PNG datastream is in progress.");

        var chunks = _chunks!;
        chunks.Output = output;
        try
        {
            PngZlibStream zlib;
            using (var lease = storage.AcquireLease())
            {
                if (_strategyPending)
                {
                    ChooseStrategy(in lease);
                    _zlib = CreateZlib();
                }

                zlib = _zlib!;
                long processed = 0;
                while (_pass < _passCount)
                {
                    if (processed >= BandBytes || (processed > 0 && output.ShouldFlush))
                        return false;

                    processed += EncodeScanline(in lease, zlib);
                }
            }

            // Finishing the zlib stream writes the last deflate block and the Adler-32 trailer, then the last chunk
            _zlib = null;
            zlib.Dispose();
            chunks.FlushChunk();
            _started = false;
            return true;
        }
        finally
        {
            chunks.Output = null;
        }
    }

    /// <summary>
    /// Encodes the next band of scanlines of the source of the datastream (<see cref="StartSource"/>), appending complete
    /// chunks to <paramref name="output"/>.
    /// </summary>
    /// <param name="output">The output buffer, or <see langword="null"/> for a counted datastream.</param>
    /// <returns><see langword="true"/> when the datastream is finished (its last chunk written or counted).</returns>
    public bool EncodeSource(ImageOutputBuffer? output)
    {
        if (_source is null)
            throw new InvalidOperationException("No PNG datastream of a scanline source is in progress.");

        var chunks = _chunks!;
        if (output is null && !chunks.Counting)
            throw new ArgumentNullException(nameof(output), "A PNG datastream that is written needs an output.");

        chunks.Output = output;
        try
        {
            if (_strategyPending)
            {
                ChooseStrategy(default);
                _zlib = CreateZlib();
            }

            var zlib = _zlib!;
            long processed = 0;
            while (_pass < _passCount)
            {
                if (processed >= BandBytes || (processed > 0 && output is { ShouldFlush: true }))
                    return false;

                processed += EncodeScanline(default, zlib);
            }

            _zlib = null;
            zlib.Dispose();
            chunks.FlushChunk();
            _started = false;
            _source = null;
            return true;
        }
        finally
        {
            chunks.Output = null;
        }
    }

    /// <summary>Writes the next chunks of the datastream of <see cref="StartCompressed"/>.</summary>
    /// <param name="output">The output buffer.</param>
    /// <returns><see langword="true"/> when the datastream is finished (its last chunk written).</returns>
    public bool EncodeCompressed(ImageOutputBuffer output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (_compressed is null)
            throw new InvalidOperationException("No compressed PNG datastream is in progress.");

        var chunks = _chunks!;
        chunks.Output = output;
        try
        {
            var data = _compressed.Datastream[_compressedOffset..];
            var count = Math.Min(data.Length, ChunkCapacity);
            chunks.Write(data[..count]);
            _compressedOffset += count;
            if (count < data.Length)
                return false;

            chunks.FlushChunk();
            _started = false;
            _compressed = null;
            return true;
        }
        finally
        {
            chunks.Output = null;
        }
    }

    /// <summary>Stops the counted datastream in progress (<see cref="StartSource"/>): nothing more is compressed or counted.</summary>
    public void AbandonSource()
    {
        var chunks = _chunks!;
        if (!chunks.Counting)
            throw new InvalidOperationException("Only a counted PNG datastream can be abandoned.");

        // Closing the deflater finishes its stream: the bytes it gives are discarded
        var zlib = _zlib;
        _zlib = null;
        chunks.Discard = true;
        try
        {
            zlib?.Abandon();
        }
        finally
        {
            chunks.Discard = false;
            chunks.KeptData = null;
        }

        _started = false;
        _source = null;
    }

    public void Dispose()
    {
        if (_chunks is not null)
        {
            // An aborted datastream is discarded: nothing reaches the output any more
            _chunks.Output = null;
            _chunks.Discard = true;
        }

        _compressed = null;
        _zlib?.Abandon();
        _zlib = null;
        _chunks?.Dispose();
        _chunks = null;
        _chunkBuffer?.Dispose();
        _chunkBuffer = null;
        _row?.Dispose();
        _row = null;
        _filtered?.Dispose();
        _filtered = null;
        _otherFiltered?.Dispose();
        _otherFiltered = null;
        _previous?.Dispose();
        _previous = null;
        _current?.Dispose();
        _current = null;
    }

    /// <summary>Reads the samples of pixels <c>(x0 + i * dx, y)</c> of the image, for <c>i</c> below <paramref name="count"/>.</summary>
    /// <param name="lease">The pixels of the image, unused when the datastream reads a scanline source.</param>
    /// <param name="y">The row of the image.</param>
    /// <param name="x0">The first column.</param>
    /// <param name="dx">The column step (1, or the step of an Adam7 pass).</param>
    /// <param name="count">The number of pixels.</param>
    /// <param name="scanline">The unfiltered scanline.</param>
    private void ReadScanline(scoped in PixelLease lease, int y, int x0, int dx, int count, Span<byte> scanline)
    {
        if (_source is not null)
        {
            _source.WriteScanline(y, x0, dx, count, scanline);
        }
        else if (_indexedRows is not null)
        {
            // Only the pixels of the pass are mapped; 8-bit indexes are the scanline itself
            var source = lease.GetRowBytes(y);
            if (_layout.BitDepth == 8)
            {
                _indexedRows.Map(source, x0, dx, scanline);
            }
            else
            {
                var indexes = _row!.RawBuffer.AsSpan(0, count);
                _indexedRows.Map(source, x0, dx, indexes);
                _layout.PackIndexes(indexes, scanline);
            }
        }
        else if (dx == 1 && count == _width)
        {
            _layout.ToSamples(lease.GetRowBytes(y), scanline);
        }
        else
        {
            var bytesPerPixel = _layout.BytesPerPixel;
            var row = _row!.RawBuffer.AsSpan(0, _width * bytesPerPixel);
            _layout.ToSamples(lease.GetRowBytes(y), row);
            PngInterlace.CopyPixels(row[(x0 * bytesPerPixel)..], dx, scanline, 1, count, bytesPerPixel);
        }
    }

    private int EncodeScanline(scoped in PixelLease lease, PngZlibStream zlib)
    {
        var length = GetScanlineLength(_passWidth);
        var current = _current!.RawBuffer.AsSpan(0, length);
        var previous = _previous!.RawBuffer.AsSpan(0, length);
        var (x0, y0, dx, dy) = _passCount == 1 ? (0, 0, 1, 1) : PngInterlace.GetPass(_pass);
        ReadScanline(in lease, y0 + (_passRow * dy), x0, dx, _passWidth, current);

        var bytesPerPixel = FilterDistance;
        Span<byte> filtered;
        if (_fixedFilter >= 0)
        {
            filtered = _filtered!.RawBuffer.AsSpan(0, length + 1);
            filtered[0] = (byte)_fixedFilter;
            PngFilters.Filter((byte)_fixedFilter, current, previous, bytesPerPixel, filtered[1..]);
        }
        else if (_filterFollowsContent)
        {
            filtered = FilterScreenContent(current, previous, bytesPerPixel, length, _source!.SuitsAdaptiveFilter);
        }
        else
        {
            filtered = FilterAdaptive(current, previous, bytesPerPixel, length);
        }

        zlib.Write(filtered);

        // The unfiltered scanline is the "previous" one of the next scanline of the pass
        (_current, _previous) = (_previous, _current);
        _passRow++;
        if (_passRow == _passHeight)
        {
            StartNextPass();
        }

        // The work of a scanline follows its pixels: a packed scanline is up to eight times shorter than its pixels
        return Math.Max(length, _passWidth) + 1;
    }

    private int FilterDistance => _source?.FilterDistance ?? _layout.BytesPerPixel;

    private int GetScanlineLength(int width) => _source?.GetScanlineLength(width) ?? _layout.GetScanlineLength(width);

    private PngZlibStream CreateZlib() => _settings.Optimal
        ? new(_chunks!, PngZlib.OptimalSettings, leaveOpen: true)
        : new(_chunks!, _settings.Level, leaveOpen: true, _settings.Strategy);

    private Span<byte> FilterScreenContent(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, int bytesPerPixel, int length, bool suitsAdaptiveFilter)
    {
        // The adaptive filter also writes the repeated rows as zeros, which cost less than a copy of the row
        if (current.SequenceEqual(previous))
            return FilterAdaptive(current, previous, bytesPerPixel, length);

        if (suitsAdaptiveFilter)
        {
            _content.Fade();
            _content.Add(current, previous, bytesPerPixel);
            if (_content.IsContinuousTone)
                return FilterAdaptive(current, previous, bytesPerPixel, length);
        }

        var filtered = _filtered!.RawBuffer.AsSpan(0, length + 1);
        filtered[0] = PngFilters.None;
        current.CopyTo(filtered[1..]);
        return filtered;
    }

    private Span<byte> FilterAdaptive(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, int bytesPerPixel, int length)
    {
        var filtered = _filtered!.RawBuffer.AsSpan(0, length + 1);
        if (current.SequenceEqual(previous))
        {
            // The rows of flat drawings repeat (barcodes, charts, screenshots). Up only gives zeros: no filter costs less, and
            // None is the only one before it, when the row itself is made of zeros (as with Sub, whose first pixel is the one of the row)
            filtered[0] = current.ContainsAnyExcept((byte)0) ? PngFilters.Up : PngFilters.None;
            filtered[1..].Clear();
            return filtered;
        }

        // The filter of the smallest cost, the lowest type on a tie. The costs come with the Paeth bytes, the slowest to
        // compute again; another winner is written over them
        Span<long> costs = stackalloc long[5];
        PngFilters.GetAdaptiveCosts(current, previous, bytesPerPixel, costs, filtered[1..]);
        if (_settings.ByEntropy)
            return FilterByEntropy(current, previous, bytesPerPixel, length, costs);

        byte best = PngFilters.None;
        for (byte type = PngFilters.Sub; type <= PngFilters.Paeth; type++)
        {
            if (costs[type] < costs[best])
            {
                best = type;
            }
        }

        filtered[0] = best;
        if (best != PngFilters.Paeth)
        {
            PngFilters.Filter(best, current, previous, bytesPerPixel, filtered[1..]);
        }

        return filtered;
    }

    /// <summary>
    /// Filters a scanline with the filter type whose bytes have the lowest entropy, among the ones whose sum of magnitudes is
    /// not much larger than the smallest one. The Paeth bytes are already in the buffer of filtered bytes.
    /// </summary>
    private Span<byte> FilterByEntropy(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, int bytesPerPixel, int length, scoped ReadOnlySpan<long> costs)
    {
        var smallest = costs[PngFilters.None];
        foreach (var cost in costs)
        {
            smallest = Math.Min(smallest, cost);
        }

        var limit = smallest + (smallest / 4);
        var best = long.MinValue;
        for (var type = PngFilters.Paeth; ; type--)
        {
            if (costs[type] <= limit)
            {
                // The first candidate is filtered in place, and the next ones in the other buffer, which becomes the first one when it is better
                var candidate = (best == long.MinValue ? _filtered : _otherFiltered)!.RawBuffer.AsSpan(0, length + 1);
                candidate[0] = type;
                if (type != PngFilters.Paeth)
                {
                    PngFilters.Filter(type, current, previous, bytesPerPixel, candidate[1..]);
                }

                var redundancy = PngRowEntropy.GetRedundancy(candidate[1..]);
                if (best == long.MinValue)
                {
                    best = redundancy;
                }
                else if (redundancy > best)
                {
                    best = redundancy;
                    (_filtered, _otherFiltered) = (_otherFiltered, _filtered);
                }
            }

            if (type == PngFilters.None)
                break;
        }

        return _filtered!.RawBuffer.AsSpan(0, length + 1);
    }

    private void StartNextPass()
    {
        while (++_pass < _passCount)
        {
            (_passWidth, _passHeight) = _passCount == 1 ? (_width, _height) : PngInterlace.GetPassSize(_width, _height, _pass);
            if (_passWidth == 0)
                continue; // empty pass: no scanline at all, not even filter bytes

            _passRow = 0;
            _previous!.RawBuffer.AsSpan(0, GetScanlineLength(_passWidth)).Clear();
            return;
        }
    }

    /// <summary>The sink of the deflater: buffers compressed bytes and writes them to the current output as chunks.</summary>
    private sealed class ChunkStream(Memory<byte> buffer) : Stream
    {
        private int _length;

        /// <summary>Gets or sets the output of the current <see cref="Encode"/> call.</summary>
        public ImageOutputBuffer? Output { get; set; }

        /// <summary>Gets or sets a value indicating whether the datastream is aborted (bytes are dropped).</summary>
        public bool Discard { get; set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>Gets the sequence number of the next <c>fdAT</c> chunk.</summary>
        public uint SequenceNumber { get; private set; }

        /// <summary>Gets a value indicating whether the chunks are counted instead of written.</summary>
        public bool Counting { get; private set; }

        /// <summary>Gets the bytes of the chunks counted since the datastream started.</summary>
        public long CountedBytes { get; private set; }

        /// <summary>Gets the number of bytes written since the last chunk.</summary>
        public int PendingBytes => _length;

        private bool FrameData { get; set; }

        /// <summary>Gets or sets what keeps the compressed bytes of a counted datastream.</summary>
        public PngOptimalData? KeptData { get; set; }

        public void Reset(bool frameData, uint sequenceNumber, bool counting)
        {
            KeptData = null;
            _length = 0;
            FrameData = frameData;
            SequenceNumber = sequenceNumber;
            Counting = counting;
            CountedBytes = 0;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Discard)
                return;

            KeptData?.Append(buffer);
            while (!buffer.IsEmpty)
            {
                var count = Math.Min(buffer.Length, ChunkCapacity - _length);
                buffer[..count].CopyTo(Chunk[_length..]);
                _length += count;
                buffer = buffer[count..];
                if (_length == ChunkCapacity)
                {
                    FlushChunk();
                }
            }
        }

        public override void WriteByte(byte value) => Write([value]);

        /// <summary>Writes the buffered bytes as one chunk (nothing when empty).</summary>
        public void FlushChunk()
        {
            if (Discard || _length == 0)
                return;

            if (Counting)
            {
                // Length, type and CRC fields, plus the sequence number of fdAT
                CountedBytes += _length + 12 + (FrameData ? 4 : 0);
                SequenceNumber++;
                _length = 0;
                return;
            }

            var output = Output ?? throw new InvalidOperationException("Compressed PNG data was produced outside an encoding step.");
            if (FrameData)
            {
                // fdAT: the sequence number, then the same bytes an IDAT chunk would hold (APNG specification)
                PngEncoderCodec.EnsureSequenceNumber(SequenceNumber);
                var crc = PngChunkWriter.Begin(output, PngChunkWriter.Fdat, 4 + _length);
                Span<byte> sequence = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(sequence, SequenceNumber);
                PngChunkWriter.Append(output, ref crc, sequence);
                PngChunkWriter.Append(output, ref crc, Chunk[.._length]);
                PngChunkWriter.End(output, crc);
                SequenceNumber++;
            }
            else
            {
                PngChunkWriter.Write(output, PngChunkWriter.Idat, Chunk[.._length]);
            }

            _length = 0;
        }

        public override void Flush()
        {
            // Chunks are emitted when full and at the end of the datastream; a deflater flush never forces a short chunk
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        private Span<byte> Chunk => buffer.Span;
    }
}
