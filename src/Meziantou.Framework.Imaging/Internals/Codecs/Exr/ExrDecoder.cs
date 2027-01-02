using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The OpenEXR pixel sink, shared by eager loads and sequential readers: <see cref="ExrStructureParser"/> gives it the
/// chunks of the full-resolution image as they arrive (in the order of the file), and it decompresses each one and writes its
/// samples to the rows of the frame in <see cref="PixelFormat.RgbaHalf"/> (only HALF channels) or
/// <see cref="PixelFormat.RgbaFloat"/> (also when there is an alpha channel).
/// </summary>
/// <remarks>
/// <para>
/// The image is the display window: the pixels of the data window are placed at their position in it, the others stay
/// transparent black. A missing red, green or blue channel is 0, a missing alpha channel is 1, and a luminance channel
/// gives the three colors. UINT samples become the floating-point number of the same value, which must be exact. The
/// colors of an image with alpha are divided by it (<see cref="Unpremultiply"/>).
/// </para>
/// <para>
/// A chunk only covers part of the rows (a tile, or the data window of a scan line), so the rows are written in place:
/// directly in the frame when it holds the source layout, otherwise in a staging image of the source layout, converted
/// to the frame once every chunk is decoded (a conversion that tone maps needs the peak of the whole image first).
/// </para>
/// <para>
/// With several workers (<see cref="GetWorkerCount"/>), the chunks are copied to a batch as they arrive, and the workers
/// decode the batch at once. The chunks are independent: each one is compressed on its own, and covers pixels that no other
/// chunk covers (the offset table gives one offset to each chunk, and a chunk must carry the coordinates of its entry), so a
/// worker writes only the pixels of its chunk. The structure parser has the batch decoded before it asks for more input and
/// before it reports an error, and the error of a batch is the one of its first chunk that fails (a cancellation first):
/// the errors are those of one worker.
/// </para>
/// </remarks>
internal sealed class ExrDecoder : IImageDecodeObserver
{
    // A batch holds at least two chunks per worker, so that the workers that finish early take the chunks left (a batch
    // waits for its slowest chunk), and at least 1 MiB of uncompressed data per worker, for chunks of one scan line
    private const int ChunksPerWorker = 2;
    private const int BatchBytesPerWorker = 1 << 20;

    // The stored data of a batch is copied to buffers of this size (or of the largest chunk), rented as they are needed: a
    // small file needs only one, and the pool keeps them
    private const int BatchSegmentBytes = 4 << 20;

    // The units of the work budget of an ignored channel in a line of a chunk, and those a pixel of the data window covers:
    // the ignored channels of a layered file cost less than its pixels unless there are thousands of them in narrow chunks
    private const int IgnoredChannelLineUnits = 8;
    private const int IgnoredChannelUnitsPerPixel = 128;

    private readonly ImageDecodeRequest _request;
    private readonly ImageCodecContext _context;
    private int _workers = 1;
    private ChunkBatch? _batch;
    private ExrStructureParser? _structure;
    private ExrHeader? _header;
    private DecodedFrameSink? _sink;
    private ExrChunkDecompressor? _decompressor;
    private PooledBuffer? _data;
    private Image? _staging;
    private bool _frameStarted;

    // Whether the chunks are converted straight to the pixels of the frame, through a row per worker, without a staging image
    private bool _convertsChunks;
    private PooledBuffer? _rows;
    private int _rowLength;

    // Whether the chunks give every component of every pixel of the image, which then does not need to be zeroed
    private bool _writesEveryPixel;
    private LinePlanes _planes;

    public ExrDecoder(ImageDecodeRequest request, ImageCodecContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        _request = request;
        _context = context;
    }

    /// <summary>Gets the largest number of chunks of a batch, or 0 when the chunks are decoded one by one as they arrive.</summary>
    public int BatchChunkCount { get; private set; }

    /// <summary>Gets the largest number of bytes of stored data of a batch.</summary>
    public int BatchByteCount { get; private set; }

    /// <summary>Gets a value indicating whether the batch holds chunks that are not decoded yet (<see cref="DecodeBatch"/>).</summary>
    public bool HasPendingChunks => _batch is { Count: > 0 };

    public void OnHeaderComplete(ExrStructureParser structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        _structure = structure;
        _header = structure.Header;
        _planes = LinePlanes.Create(_header);
        _writesEveryPixel = WritesEveryPixel(_header);
        ChargeIgnoredChannels(_header);

        // The chunks are written to a staging image of RGBA samples: a luminance image has its level in the three colors
        var format = structure.DefaultPixelFormat;
        _sink = DecodedFrameSink.Create(_context, _request, ImageFormat.OpenExr, structure.Size, format, PixelFormatWidening.GetWidenedFormat(format), ExrColorDescription.GetProfile(_header, structure.Metadata, _request.PixelFormat));
        _workers = GetWorkerCount(_context.Configuration.EffectiveMaxDegreeOfParallelism, _header);
        if (_workers > 1)
        {
            var maxChunk = Math.Max(_header.MaxChunkDataLength, 1);
            var bytes = Math.Min(Math.Max((long)ChunksPerWorker * _workers * maxChunk, (long)BatchBytesPerWorker * _workers), CheckedSizes.MaxBufferLength);
            var count = Math.Min(bytes / maxChunk, _header.FirstLevelChunkCount);
            if (count < 2)
            {
                // A batch cannot hold two of the largest chunks
                _workers = 1;
                return;
            }

            BatchChunkCount = (int)count;
            BatchByteCount = (int)bytes;
        }

        _convertsChunks = CanConvertChunks(_sink, _header, out _rowLength);
    }

    /// <summary>
    /// Determines whether the chunks give every component of every pixel of the image: the data window covers the image and
    /// no color is missing (the alpha is written when it is missing). The structure parser completes only once it gave every
    /// chunk, and a decoding that fails disposes of the image. Deep data are flattened over zeros.
    /// </summary>
    private static bool WritesEveryPixel(ExrHeader header)
    {
        var (data, image) = (header.DataWindow, header.ImageWindow);
        if (header.IsDeep || data.MinX > image.MinX || data.MinY > image.MinY || data.MaxX < image.MaxX || data.MaxY < image.MaxY)
            return false;

        ReadOnlySpan<ExrChannelRole> roles = header.Roles.AsSpan();
        return roles.Contains(ExrChannelRole.Luminance) || (roles.Contains(ExrChannelRole.Red) && roles.Contains(ExrChannelRole.Green) && roles.Contains(ExrChannelRole.Blue));
    }

    /// <summary>
    /// Determines whether the pixels of a chunk may be converted before the other chunks are decoded: the conversion needs
    /// nothing of the whole image and never fails, so the errors are those of a staging image. A sequential reader keeps the
    /// staging image, which leaves the destination of its caller untouched when the decoding fails, and so does HTJ2K, whose
    /// work budget must not count the pixels of the frame before its chunks are decoded.
    /// </summary>
    private bool CanConvertChunks(DecodedFrameSink sink, ExrHeader header, out int rowLength)
    {
        rowLength = 0;
        var plan = sink.Plan;
        if (plan.IsIdentity || plan.RequiresValidation || plan.RequiresPeak || plan.ConvertsCmykColors || _context.Sequential is not null || header.IsDeep || header.Compression is ExrCompressionMethod.Htj2k256 or ExrCompressionMethod.Htj2k32)
            return false;

        var length = Math.Min(header.IsTiled ? header.TileWidth : header.DataWindow.Width, header.ImageWindow.Width) * (header.UsesHalfPixels ? 8 : 16);
        if (length * _workers > CheckedSizes.MaxBufferLength)
            return false;

        rowLength = (int)length;
        return true;
    }

    /// <summary>
    /// Charges the passes over the channels that a layer ignores to the work budget: every line of every chunk walks all the
    /// channels of the file to find its samples, also those that are sub-sampled and have none there.
    /// </summary>
    private void ChargeIgnoredChannels(ExrHeader header)
    {
        long ignored = header.Roles.AsSpan().Count(ExrChannelRole.Ignored);
        if (ignored == 0)
            return;

        // The chunks of a tiled image cover each line once per column of tiles
        var data = header.DataWindow;
        var chunksAcross = header.IsTiled ? header.GetTileCount(header.LevelX, horizontal: true) : 1;
        var units = (Int128)ignored * IgnoredChannelLineUnits * data.Height * chunksAcross;
        var excess = units - ((Int128)data.Width * data.Height * IgnoredChannelUnitsPerPixel);
        if (excess > 0)
        {
            _context.Tracker.Work.Charge((long)Int128.Min(excess, long.MaxValue));
        }
    }

    /// <summary>
    /// Gets the number of workers that decode the chunks of an image: several for at least two chunks of the full-resolution
    /// image and <see cref="RowBands.MinPixelsForParallelism"/> pixels in its data window, at most one per chunk.
    /// </summary>
    internal static int GetWorkerCount(int maxDegreeOfParallelism, ExrHeader header)
    {
        var data = header.DataWindow;
        if (header.IsDeep || maxDegreeOfParallelism <= 1 || header.FirstLevelChunkCount < 2 || data.Width * data.Height < RowBands.MinPixelsForParallelism)
            return 1;

        return (int)Math.Min(maxDegreeOfParallelism, header.FirstLevelChunkCount);
    }

    /// <summary>Decodes a chunk of the full-resolution image and writes its samples, or adds it to the batch of the workers.</summary>
    /// <param name="index">The index of the chunk in the offset table.</param>
    /// <param name="stored">The stored data of the chunk.</param>
    public void OnChunk(long index, ReadOnlySpan<byte> stored)
    {
        var header = _header ?? throw new InvalidOperationException("The OpenEXR header was not parsed.");
        if (header.IsDeep)
        {
            DecodeDeep(header, index, stored);
            return;
        }

        if (_workers > 1)
        {
            AddToBatch(header, index, stored);
            return;
        }

        DecodeAlone(header, index, stored);
    }

    /// <summary>
    /// Decodes the chunks of the batch with the workers. The error is the one of the first chunk of the batch that fails, a
    /// cancellation first; the chunks after it are not decoded.
    /// </summary>
    public void DecodeBatch()
    {
        if (_batch is not { Count: > 0 } batch)
            return;

        var count = batch.Count;
        batch.Clear();
        var failures = batch.Failures;
        Array.Clear(failures, 0, count);
        var cancellationToken = _context.CancellationToken;
        var next = -1;
        var firstFailure = int.MaxValue;
        using (var lease = AcquireTarget())
        {
            var storage = lease.Storage;
            RowBands.RunParallel(Math.Min(_workers, count), worker =>
            {
                var decompressor = worker == 0 ? _decompressor! : batch.Decompressors[worker]!;
                var buffer = worker == 0 ? _data! : batch.Buffers[worker]!;
                while (true)
                {
                    var k = Interlocked.Increment(ref next);
                    if (k >= count || k > Volatile.Read(ref firstFailure))
                        return;

                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        DecodeChunk(decompressor, buffer, storage, batch.Indexes[k], batch.Chunks[k], GetConversionRow(worker));
                    }
                    catch (Exception exception)
                    {
                        failures[k] = exception;
                        var current = Volatile.Read(ref firstFailure);
                        while (k < current)
                        {
                            var previous = Interlocked.CompareExchange(ref firstFailure, k, current);
                            if (previous == current)
                                break;

                            current = previous;
                        }
                    }
                }
            });
        }

        for (var k = 0; k < count; k++)
        {
            if (failures[k] is OperationCanceledException canceled)
            {
                ExceptionDispatchInfo.Throw(canceled);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (firstFailure != int.MaxValue)
        {
            ExceptionDispatchInfo.Throw(failures[firstFailure]!);
        }
    }

    public void OnEnd(ExrStructureParser structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        var sink = _sink ?? throw new InvalidOperationException("The OpenEXR header was not parsed.");
        DecodeBatch();

        // The state of the workers is released before the conversion allocates the frame
        _batch?.Dispose();
        _batch = null;
        _rows?.Dispose();
        _rows = null;
        if (_staging is { } staging)
        {
            // The peak of a tone mapping, and the samples a conversion rejects, are those of the whole image
            var frame = staging.FrameCore(0);
            Image.PrepareConversion(sink.Plan, [frame], sink.GetRowWorkerCount());
            sink.BeginFrame(FrameDuration.Zero, isFullyWritten: _context.Sequential is null);
            _frameStarted = true;
            using var source = frame.GetStorage().AcquireLease();
            sink.WriteRows(source.Storage);
        }
        else if (!_frameStarted)
        {
            throw new InvalidOperationException("The OpenEXR image has no chunk.");
        }

        sink.UpdateMetadata(structure.Metadata);
        sink.EndImage();
    }

    public Image GetResult()
    {
        var structure = _structure ?? throw new InvalidOperationException("The OpenEXR data was not decoded.");
        return _sink!.Build(structure.Metadata, animation: null);
    }

    public void Dispose()
    {
        _sink?.Dispose();
        _sink = null;
        _decompressor?.Dispose();
        _decompressor = null;
        _data?.Dispose();
        _data = null;
        _staging?.Dispose();
        _staging = null;
        _rows?.Dispose();
        _rows = null;
        _batch?.Dispose();
        _batch = null;
    }

    /// <summary>Gets the position of a chunk of the decoded level (the full resolution by default) in its data window, and its geometry.</summary>
    private static ExrChunkLayout GetChunk(ExrHeader header, long index, out int x0, out int y0)
    {
        var data = header.DataWindow;
        if (header.IsTiled)
        {
            var tilesX = header.GetTileCount(header.LevelX, horizontal: true);
            var tx = (int)(index % tilesX);
            var ty = (int)(index / tilesX);
            x0 = data.MinX + (tx * header.TileWidth);
            y0 = data.MinY + (ty * header.TileHeight);
            var width = (int)Math.Min(header.TileWidth, data.MaxX - (long)x0 + 1);
            var height = (int)Math.Min(header.TileHeight, data.MaxY - (long)y0 + 1);
            return new ExrChunkLayout(header.Channels, width, 0, height);
        }

        x0 = data.MinX;
        y0 = (int)(data.MinY + (index * header.LinesPerChunk));
        var lines = (int)Math.Min(header.LinesPerChunk, data.MaxY - (long)y0 + 1);
        return new ExrChunkLayout(header.Channels, (int)data.Width, y0, lines);
    }

    /// <summary>
    /// Writes the uncompressed data of a chunk to the pixels of the image it covers: the lines and the columns of the chunk
    /// outside the image window are not written. The pixels are written to <paramref name="conversionRow"/> first when it is not
    /// empty, and converted from there.
    /// </summary>
    private void WriteChunk(ExrHeader header, in LinePlanes planes, PixelStorage target, in ExrChunkLayout layout, int x0, int y0, ReadOnlySpan<byte> uncompressed, Span<byte> conversionRow)
    {
        var image = header.ImageWindow;
        var first = Math.Max(x0, image.MinX);
        var last = Math.Min((long)x0 + layout.Width - 1, image.MaxX);
        if (first > last)
            return;

        var bytesPerPixel = header.UsesHalfPixels ? 8 : 16;
        var column = (int)(first - (long)image.MinX);
        var count = (int)(last - first + 1);
        if (!conversionRow.IsEmpty)
        {
            conversionRow = conversionRow[..(count * bytesPerPixel)];
        }

        var channels = header.Channels;
        var position = 0;
        if (planes.IsSupported)
        {
            WriteChunkPlanes(header, planes, target, layout, y0, uncompressed, first - x0, column, count, conversionRow);
            return;
        }

        for (var line = 0; line < layout.Lines; line++)
        {
            // The samples of the line start where those of the line before end: a channel that is ignored may be sub-sampled
            var start = position;
            for (var c = 0; c < channels.Count; c++)
            {
                if (layout.HasLine(c, line))
                {
                    position += channels[c].BytesPerSample * layout.GetSampleCount(c);
                }
            }

            var y = (long)y0 + line;
            if (y < image.MinY || y > image.MaxY)
                continue;

            var row = target.GetRowSpanCore((int)(y - image.MinY));
            if (conversionRow.IsEmpty)
            {
                WriteLine(header, layout, line, uncompressed[start..position], first - x0, row.Slice(column * bytesPerPixel, count * bytesPerPixel), count);
                continue;
            }

            // A missing color channel is not written
            conversionRow.Clear();
            WriteLine(header, layout, line, uncompressed[start..position], first - x0, conversionRow, count);
            ConvertPixels(conversionRow, row, column, count);
        }
    }

    /// <summary>
    /// Writes the lines of a chunk whose channels are those of <paramref name="planes"/>: each line holds a plane of samples per
    /// channel, of the width of the chunk.
    /// </summary>
    private void WriteChunkPlanes(ExrHeader header, in LinePlanes planes, PixelStorage target, in ExrChunkLayout layout, int y0, ReadOnlySpan<byte> uncompressed, int firstColumn, int column, int count, Span<byte> conversionRow)
    {
        var bytesPerPixel = header.UsesHalfPixels ? 8 : 16;
        var image = header.ImageWindow;
        var lineLength = planes.LineBytes * layout.Width;
        var convertsToSingle = _sink!.Plan.DestinationFormat == PixelFormat.RgbaFloat;
        for (var line = 0; line < layout.Lines; line++)
        {
            var y = (long)y0 + line;
            if (y < image.MinY || y > image.MaxY)
                continue;

            var row = target.GetRowSpanCore((int)(y - image.MinY));
            var pixels = conversionRow.IsEmpty ? row.Slice(column * bytesPerPixel, count * bytesPerPixel) : conversionRow;
            var samples = uncompressed.Slice(line * lineLength, lineLength);
            if (planes.IsSingle)
            {
                const int Size = sizeof(float);
                ExrLineKernels.WriteSinglePixels(
                    samples.Slice((planes.Red * layout.Width) + (firstColumn * Size), count * Size),
                    samples.Slice((planes.Green * layout.Width) + (firstColumn * Size), count * Size),
                    samples.Slice((planes.Blue * layout.Width) + (firstColumn * Size), count * Size),
                    planes.Alpha >= 0 ? samples.Slice((planes.Alpha * layout.Width) + (firstColumn * Size), count * Size) : [],
                    unsafe(MemoryMarshal.Cast<byte, float>(pixels)));
            }
            else
            {
                var red = unsafe(MemoryMarshal.Cast<byte, ushort>(samples.Slice((planes.Red * layout.Width) + (firstColumn * 2), count * 2)));
                var green = unsafe(MemoryMarshal.Cast<byte, ushort>(samples.Slice((planes.Green * layout.Width) + (firstColumn * 2), count * 2)));
                var blue = unsafe(MemoryMarshal.Cast<byte, ushort>(samples.Slice((planes.Blue * layout.Width) + (firstColumn * 2), count * 2)));
                if (planes.Alpha >= 0)
                {
                    var alpha = unsafe(MemoryMarshal.Cast<byte, ushort>(samples.Slice((planes.Alpha * layout.Width) + (firstColumn * 2), count * 2)));
                    ExrLineKernels.WriteFloatPixels(red, green, blue, alpha, unsafe(MemoryMarshal.Cast<byte, float>(pixels)));
                }
                else if (!conversionRow.IsEmpty && convertsToSingle)
                {
                    WriteOpaqueSinglePixels(red, green, blue, conversionRow, row, column);
                    continue;
                }
                else
                {
                    ExrLineKernels.WriteHalfPixels(red, green, blue, unsafe(MemoryMarshal.Cast<byte, ushort>(pixels)));
                }
            }

            if (!conversionRow.IsEmpty)
            {
                ConvertPixels(conversionRow, row, column, count);
            }
        }
    }

    /// <summary>
    /// Writes RGB HALF samples to <see cref="RgbaFloat"/> pixels of a row of the frame: straight from the samples, but through
    /// <paramref name="conversionRow"/> for the blocks that <see cref="ExrLineKernels.WriteOpaqueFloatPixels"/> does not take.
    /// </summary>
    private void WriteOpaqueSinglePixels(ReadOnlySpan<ushort> red, ReadOnlySpan<ushort> green, ReadOnlySpan<ushort> blue, Span<byte> conversionRow, Span<byte> row, int column)
    {
        var pixels = unsafe(MemoryMarshal.Cast<byte, float>(row.Slice(column * 16, red.Length * 16)));
        var x = 0;
        while (true)
        {
            x += ExrLineKernels.WriteOpaqueFloatPixels(red[x..], green[x..], blue[x..], pixels[(x * 4)..]);
            var count = Math.Min(red.Length - x, ExrLineKernels.OpaquePixelBlock);
            if (count == 0)
                return;

            var block = conversionRow[..(count * 8)];
            ExrLineKernels.WriteHalfPixels(red.Slice(x, count), green.Slice(x, count), blue.Slice(x, count), unsafe(MemoryMarshal.Cast<byte, ushort>(block)));
            ConvertPixels(block, row, column + x, count);
            x += count;
        }
    }

    /// <summary>Converts pixels of the staging layout to those of a row of the frame that start at <paramref name="column"/>.</summary>
    private void ConvertPixels(ReadOnlySpan<byte> pixels, Span<byte> row, int column, int count)
    {
        var plan = _sink!.Plan;
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(plan.DestinationFormat);
        _ = plan.ConvertRow(pixels, row.Slice(column * bytesPerPixel, count * bytesPerPixel));
    }

    /// <summary>
    /// Writes the samples of the line <paramref name="lineIndex"/> of a chunk to pixels of the source layout: those of its
    /// columns <paramref name="firstColumn"/> to <paramref name="firstColumn"/> + <paramref name="count"/> - 1. The line
    /// holds the samples of every channel that has a sample line there, in name order: the channels of the image are not
    /// sub-sampled, an ignored channel may be.
    /// </summary>
    private static void WriteLine(ExrHeader header, in ExrChunkLayout layout, int lineIndex, ReadOnlySpan<byte> line, int firstColumn, Span<byte> pixels, int count)
    {
        var half = header.UsesHalfPixels;
        var componentSize = half ? 2 : 4;

        // Colors 0, alpha 1, before the channels the image has are written
        if (!header.HasAlpha)
        {
            for (var x = 0; x < count; x++)
            {
                var alpha = pixels[(((x * 4) + 3) * componentSize)..];
                if (half)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(alpha, BitConverter.HalfToUInt16Bits(Half.One));
                }
                else
                {
                    BinaryPrimitives.WriteSingleLittleEndian(alpha, 1f);
                }
            }
        }

        var offset = 0;
        var channels = header.Channels;
        for (var c = 0; c < channels.Count; c++)
        {
            var channel = channels[c];
            var role = header.Roles[c];
            if (role == ExrChannelRole.Ignored)
            {
                if (layout.HasLine(c, lineIndex))
                {
                    offset += channel.BytesPerSample * layout.GetSampleCount(c);
                }

                continue;
            }

            var first = role == ExrChannelRole.Luminance ? 0 : (int)role;
            var last = role == ExrChannelRole.Luminance ? 2 : first;
            var samples = line.Slice(offset + (firstColumn * channel.BytesPerSample), count * channel.BytesPerSample);
            offset += layout.Width * channel.BytesPerSample;
            for (var x = 0; x < count; x++)
            {
                for (var component = first; component <= last; component++)
                {
                    var target = pixels[(((x * 4) + component) * componentSize)..];
                    if (half)
                    {
                        // Only HALF channels: the bits are copied
                        target[0] = samples[2 * x];
                        target[1] = samples[(2 * x) + 1];
                        continue;
                    }

                    switch (channel.PixelType)
                    {
                        case ExrPixelType.Half:
                            BinaryPrimitives.WriteSingleLittleEndian(target, (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(samples[(2 * x)..])));
                            break;

                        case ExrPixelType.Float:
                            samples.Slice(4 * x, 4).CopyTo(target);
                            break;

                        default:
                            var value = BinaryPrimitives.ReadUInt32LittleEndian(samples[(4 * x)..]);
                            if (value > (1 << 24) && (value >> BitOperations.TrailingZeroCount(value)) >= (1 << 24))
                                throw ExrFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The OpenEXR channel '{channel.Name}' has the UINT sample {value}, which a 32-bit floating-point number cannot hold exactly."), "UINT samples above 2^24");

                            BinaryPrimitives.WriteSingleLittleEndian(target, value);
                            break;
                    }
                }
            }
        }

        if (header.HasAlpha)
        {
            Unpremultiply(pixels, count);
        }
    }

    /// <summary>
    /// Divides the colors by the alpha of their pixel: OpenEXR colors are premultiplied by alpha (Technical Introduction,
    /// "Premultiplied vs. Un-Premultiplied Color Channels"), the pixels of the library are not. A pixel whose alpha is 0
    /// keeps its color, which is the light it emits (<see cref="ExrEncoderCodec"/> writes it back unchanged).
    /// </summary>
    internal static void Unpremultiply(Span<byte> pixels, int width)
    {
        for (var x = 0; x < width; x++)
        {
            var pixel = pixels.Slice(x * 16, 16);
            var alpha = BinaryPrimitives.ReadSingleLittleEndian(pixel[12..]);
            if (alpha == 0)
                continue;

            for (var c = 0; c < 12; c += 4)
            {
                BinaryPrimitives.WriteSingleLittleEndian(pixel[c..], (float)(BinaryPrimitives.ReadSingleLittleEndian(pixel[c..]) / (double)alpha));
            }
        }
    }

    /// <summary>Decodes a chunk on the calling thread, with the state of the first worker, and writes its samples.</summary>
    private void DecodeAlone(ExrHeader header, long index, ReadOnlySpan<byte> stored)
    {
        var layout = GetChunk(header, index, out var x0, out var y0);
        RentFirstWorker(header);
        var uncompressed = _data!.Span[..layout.GetDataLength()];
        _decompressor!.Decompress(stored, uncompressed, layout);
        using (var lease = AcquireTarget())
        {
            WriteChunk(header, _planes, lease.Storage, layout, x0, y0, uncompressed, GetConversionRow(worker: 0));
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Decodes a chunk of the batch on a worker, and writes its samples.</summary>
    private void DecodeChunk(ExrChunkDecompressor decompressor, PooledBuffer buffer, PixelStorage target, long index, ArraySegment<byte> stored, Span<byte> conversionRow)
    {
        var header = _header!;
        var layout = GetChunk(header, index, out var x0, out var y0);
        var uncompressed = buffer.Span[..layout.GetDataLength()];
        decompressor.Decompress(stored, uncompressed, layout);
        WriteChunk(header, _planes, target, layout, x0, y0, uncompressed, conversionRow);
    }

    /// <summary>
    /// Decodes a deep chunk (compression notes, section 1.6) and flattens its pixels: the three sizes, the sample count
    /// table and the samples. Every chunk of deep data is one line or one tile.
    /// </summary>
    private void DecodeDeep(ExrHeader header, long index, ReadOnlySpan<byte> payload)
    {
        var layout = GetChunk(header, index, out var x0, out var y0);
        var tableStored = (int)BinaryPrimitives.ReadUInt64LittleEndian(payload);
        var samplesStored = (int)BinaryPrimitives.ReadUInt64LittleEndian(payload[8..]);
        var sampleLength = BinaryPrimitives.ReadUInt64LittleEndian(payload[16..]);
        if (sampleLength > (ulong)CheckedSizes.MaxBufferLength)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"a deep chunk has {sampleLength} bytes of samples."));

        RentFirstWorker(header);
        var width = layout.Width;
        var rows = layout.Lines;
        var tableLength = ExrDeepPixels.GetTableLength(width, rows);
        using var tableBuffer = _context.Scope.Rent(Math.Max(tableLength, 4), AllocationKind.DecoderState, clear: false);
        var table = tableBuffer.Span[..tableLength];
        _decompressor!.DecompressDeepTable(payload.Slice(24, tableStored), table, width, header.IsTiled ? header.TileWidth * header.TileHeight * 4 : 0);
        Span<int> rowTotals = rows <= 256 ? stackalloc int[rows] : new int[rows];
        var counts = unsafe(MemoryMarshal.Cast<byte, int>(table));
        if (!BitConverter.IsLittleEndian)
        {
            BinaryPrimitives.ReverseEndianness(counts, counts);
        }

        var required = ExrDeepPixels.GetRowTotals(counts, width, rows, header.Channels, rowTotals);
        if (required > (long)sampleLength)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"a deep chunk has {required} bytes of samples according to its sample counts, but {sampleLength} bytes."));

        using var sampleBuffer = _context.Scope.Rent(Math.Max((int)sampleLength, 1), AllocationKind.DecoderState, clear: false);
        var samples = sampleBuffer.Span[..(int)sampleLength];
        _decompressor.DecompressDeepSamples(payload.Slice(24 + tableStored, samplesStored), samples, header.Channels, rowTotals);
        using (var lease = AcquireTarget())
        {
            ExrDeepPixels.Flatten(header, lease.Storage, counts, width, rows, rowTotals, samples, x0, y0);
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
    }

    private void RentFirstWorker(ExrHeader header)
    {
        _decompressor ??= new ExrChunkDecompressor(_context, header.Compression, (int)header.MaxChunkDataLength);
        _data ??= _context.Scope.Rent((int)Math.Max(header.MaxChunkDataLength, 1), AllocationKind.DecoderState, clear: false);
    }

    /// <summary>Creates the image the chunks are written to (the staging image, or the frame of the sink), and leases it.</summary>
    private PixelLease AcquireTarget()
    {
        var sink = _sink!;
        if (_convertsChunks && !_frameStarted)
        {
            _convertsChunks = TryStartConversion(sink);
        }

        if (!sink.Plan.IsIdentity && !_convertsChunks)
        {
            _staging ??= CreateStagingImage();
            return _staging.FrameCore(0).GetStorage().AcquireLease();
        }

        if (!_frameStarted)
        {
            sink.BeginFrame(FrameDuration.Zero, isFullyWritten: _writesEveryPixel && _context.Sequential is null);
            _frameStarted = true;
        }

        return sink.LeaseCurrentFrame();
    }

    /// <summary>
    /// Starts the frame that the chunks are converted to. A frame that exceeds a limit goes through the staging image, so
    /// that an error of a chunk still comes before the one of the limit.
    /// </summary>
    private bool TryStartConversion(DecodedFrameSink sink)
    {
        try
        {
            _rows = _context.Scope.Rent(_rowLength * _workers, AllocationKind.DecoderState, clear: false);
            sink.BeginFrame(FrameDuration.Zero, isFullyWritten: _writesEveryPixel && _context.Sequential is null);
            _frameStarted = true;
            return true;
        }
        catch (ImageResourceLimitException)
        {
            _rows?.Dispose();
            _rows = null;
            return false;
        }
    }

    /// <summary>Gets the row a worker writes the pixels of a chunk to before they are converted, or an empty span when they are not.</summary>
    private Span<byte> GetConversionRow(int worker) => _convertsChunks ? _rows!.Span.Slice(worker * _rowLength, _rowLength) : default;

    /// <summary>Copies a chunk to the batch, which is decoded once it is full; a chunk larger than a batch is decoded alone.</summary>
    private void AddToBatch(ExrHeader header, long index, ReadOnlySpan<byte> stored)
    {
        var batch = _batch ??= CreateBatch(header);
        if (stored.Length > BatchByteCount - batch.Bytes || !batch.TryAdd(index, stored))
        {
            DecodeBatch();
            if (stored.Length > BatchByteCount || !batch.TryAdd(index, stored))
            {
                DecodeAlone(header, index, stored);
                return;
            }
        }

        if (batch.Count == batch.Chunks.Length)
        {
            DecodeBatch();
        }
    }

    /// <summary>
    /// Rents the state of every worker on the calling thread, before any chunk is decoded: the state of the first worker and
    /// the frame, in the order of one worker, then the state of the other workers, as many as the live-allocation limit allows.
    /// </summary>
    private ChunkBatch CreateBatch(ExrHeader header)
    {
        RentFirstWorker(header);
        using (AcquireTarget())
        {
        }

        if (header.Compression is ExrCompressionMethod.B44 or ExrCompressionMethod.B44A && header.Channels.Any(channel => channel.PLinear))
        {
            // The table is built before the workers read it
            _ = ExrB44.GetFromPerceptualTable();
        }

        var segmentLength = (int)Math.Min(Math.Max(Math.Min(header.FirstLevelChunkCount * header.MaxChunkDataLength, BatchSegmentBytes), Math.Max(header.MaxChunkDataLength, 1)), BatchByteCount);
        var batch = new ChunkBatch(_context.Scope, segmentLength, _workers, BatchChunkCount);
        var workers = 1;
        try
        {
            for (; workers < _workers; workers++)
            {
                batch.Decompressors[workers] = new ExrChunkDecompressor(_context, header.Compression, (int)header.MaxChunkDataLength);
                batch.Buffers[workers] = _context.Scope.Rent((int)Math.Max(header.MaxChunkDataLength, 1), AllocationKind.DecoderState, clear: false);
            }
        }
        catch (ImageResourceLimitException)
        {
            // The memory of the workers never fails a file that one worker decodes
            batch.Decompressors[workers]?.Dispose();
            batch.Decompressors[workers] = null;
            _workers = workers;
        }
        catch
        {
            batch.Dispose();
            throw;
        }

        return batch;
    }

    private Image CreateStagingImage()
    {
        var size = _structure!.Size;
        return _header!.UsesHalfPixels
            ? new Image<RgbaHalf>(_context.Configuration, size, _context.Scope, layoutOptions: null, clearPixels: !_writesEveryPixel)
            : new Image<RgbaFloat>(_context.Configuration, size, _context.Scope, layoutOptions: null, clearPixels: !_writesEveryPixel);
    }

    /// <summary>
    /// The position of the red, green, blue and alpha samples in a line of the common layouts that <see cref="ExrLineKernels"/>
    /// writes: one channel of each color, an alpha channel or none, all HALF or all FLOAT, no luminance, and no sub-sampled
    /// channel (an ignored channel included), on a little-endian processor. The positions are in bytes per pixel of the chunk width.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LinePlanes(bool IsSupported, bool IsSingle, int Red, int Green, int Blue, int Alpha, int LineBytes)
    {
        public static LinePlanes Create(ExrHeader header)
        {
            if (!BitConverter.IsLittleEndian || header.IsLuminance)
                return default;

            Span<int> positions = [-1, -1, -1, -1];
            var offset = 0;
            ExrPixelType? pixelType = null;
            var channels = header.Channels;
            for (var c = 0; c < channels.Count; c++)
            {
                var channel = channels[c];
                if (channel.XSampling != 1 || channel.YSampling != 1)
                    return default;

                var role = header.Roles[c];
                if (role != ExrChannelRole.Ignored)
                {
                    if (role is not (ExrChannelRole.Red or ExrChannelRole.Green or ExrChannelRole.Blue or ExrChannelRole.Alpha) || channel.PixelType is not (ExrPixelType.Half or ExrPixelType.Float) || positions[(int)role] >= 0)
                        return default;

                    pixelType ??= channel.PixelType;
                    if (pixelType != channel.PixelType)
                        return default;

                    positions[(int)role] = offset;
                }

                offset += channel.BytesPerSample;
            }

            if (positions[0] < 0 || positions[1] < 0 || positions[2] < 0)
                return default;

            return new LinePlanes(IsSupported: true, IsSingle: pixelType == ExrPixelType.Float, positions[0], positions[1], positions[2], positions[3], offset);
        }
    }

    /// <summary>The chunks the workers decode at once, and the state of the workers other than the first one.</summary>
    private sealed class ChunkBatch : IDisposable
    {
        private readonly AllocationScope _scope;
        private readonly int _segmentLength;
        private readonly List<PooledBuffer> _segments = [];

        // The segment that receives the next chunk, and the bytes of it that are used
        private int _segment;
        private int _position;

        public ChunkBatch(AllocationScope scope, int segmentLength, int workers, int capacity)
        {
            _scope = scope;
            _segmentLength = segmentLength;
            Decompressors = new ExrChunkDecompressor?[workers];
            Buffers = new PooledBuffer?[workers];
            Indexes = new long[capacity];
            Chunks = new ArraySegment<byte>[capacity];
            Failures = new Exception?[capacity];
        }

        /// <summary>Gets the decompressor of each worker (none for the first one, which has the decoder's).</summary>
        public ExrChunkDecompressor?[] Decompressors { get; }

        /// <summary>Gets the buffer of the uncompressed data of each worker (none for the first one).</summary>
        public PooledBuffer?[] Buffers { get; }

        /// <summary>Gets the indexes of the chunks in the offset table.</summary>
        public long[] Indexes { get; }

        /// <summary>Gets the stored data of the chunks, in the segments of the batch.</summary>
        public ArraySegment<byte>[] Chunks { get; }

        /// <summary>Gets the error of each chunk of the batch being decoded.</summary>
        public Exception?[] Failures { get; }

        /// <summary>Gets the number of chunks in the batch.</summary>
        public int Count { get; private set; }

        /// <summary>Gets the number of bytes of stored data the chunks hold.</summary>
        public int Bytes { get; private set; }

        /// <summary>Copies the stored data of a chunk to the batch.</summary>
        /// <returns><see langword="false"/> when no segment can hold them: the chunk is larger than a segment, or another segment would exceed the live-allocation limit.</returns>
        public bool TryAdd(long index, ReadOnlySpan<byte> stored)
        {
            if (stored.Length > _segmentLength)
                return false;

            if (_segment < _segments.Count && stored.Length > _segmentLength - _position)
            {
                _segment++;
                _position = 0;
            }

            if (_segment == _segments.Count)
            {
                try
                {
                    _segments.Add(_scope.Rent(_segmentLength, AllocationKind.DecoderState, clear: false));
                }
                catch (ImageResourceLimitException)
                {
                    return false;
                }
            }

            var chunk = new ArraySegment<byte>(_segments[_segment].RawBuffer, _position, stored.Length);
            stored.CopyTo(chunk);
            Indexes[Count] = index;
            Chunks[Count] = chunk;
            Count++;
            Bytes += stored.Length;
            _position += stored.Length;
            return true;
        }

        /// <summary>Empties the batch; the data of its chunks stay in place until the next one is added.</summary>
        public void Clear()
        {
            Count = 0;
            Bytes = 0;
            _segment = 0;
            _position = 0;
        }

        public void Dispose()
        {
            foreach (var decompressor in Decompressors)
            {
                decompressor?.Dispose();
            }

            foreach (var buffer in Buffers)
            {
                buffer?.Dispose();
            }

            foreach (var segment in _segments)
            {
                segment.Dispose();
            }

            _segments.Clear();
            Clear();
        }
    }
}
