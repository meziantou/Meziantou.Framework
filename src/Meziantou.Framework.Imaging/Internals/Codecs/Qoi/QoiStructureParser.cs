using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Incremental QOI reader (QOI specification 1.0): the 14-byte header, the chunk stream and the end marker, in the three
/// walks of the codec infrastructure. QOI has no container: the end of the chunk stream is only known once every pixel is
/// accounted for, so the full scan walks the chunks (lengths and run lengths only, no pixel value is computed) and the
/// decode walk reconstructs the pixels row by row for a <see cref="QoiDecoder"/>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>Header walk: reads the header only.</description></item>
/// <item><description>Full scan: walks every chunk to the end marker, charges the image to <see cref="ImageResourceLimits.MaxFrames"/>.</description></item>
/// <item><description>
/// Decode: one row buffer and the 64-entry running index; complete rows go to the decoder. Memory does not depend on the
/// input length (no full-file buffer), and the input is consumed as it arrives.
/// </description></item>
/// </list>
/// <para>
/// Defects are <see cref="InvalidImageContentException"/>: a zero width or height, a channel count other than 3 or 4, a
/// colorspace other than 0 or 1, a run extending past the last pixel, a missing or different end marker, and truncation.
/// Bytes after the end marker are not read. The header colorspace is reported as <see cref="ImageMetadata.TransferFunction"/>
/// (1 is <see cref="ColorTransferFunction.Linear"/>), never applied. The channel count is informative too: it selects the
/// default pixel format, but the chunks of a 3-channel stream can encode alpha, which the pixels keep. A load whose pixel
/// format has no alpha, such as an untyped load of a 3-channel stream, follows the alpha policy of the conversions: pixels
/// that are not opaque are rejected, unless a background or the removal of alpha is asked for.
/// </para>
/// </remarks>
internal sealed class QoiStructureParser : ImageParser<ImageInfo>
{
    /// <summary>The number of chunks scanned between two cancellation checks of a full scan.</summary>
    private const int ScanCancellationInterval = 64 * 1024;

    private readonly ImageCodecContext _context;
    private readonly StructureWalk _walk;
    private readonly QoiDecoder? _decoder;
    private readonly DecodedMetadataBuilder _metadata;
    private readonly uint[] _index = new uint[QoiFormat.IndexLength];

    private State _state;
    private long _position;
    private uint _pixel = QoiFormat.InitialPixel;
    private long _pixelsLeft;
    private int _run;
    private int _x;
    private int _y;
    private PooledBuffer? _row;
    private ImageInfo? _result;

    public QoiStructureParser(ImageCodecContext context, StructureWalk walk, QoiDecoder? decoder = null)
        : base(ImageFormat.Qoi)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (walk == StructureWalk.Decode)
        {
            ArgumentNullException.ThrowIfNull(decoder);
        }

        _context = context;
        _walk = walk;
        _decoder = walk == StructureWalk.Decode ? decoder : null;
        _metadata = new DecodedMetadataBuilder(context.Tracker, ImageFormat.Qoi);
    }

    private enum State
    {
        Header,
        Chunks,
        EndMarker,
        Done,
    }

    /// <summary>Gets the image width.</summary>
    public int Width { get; private set; }

    /// <summary>Gets the image height.</summary>
    public int Height { get; private set; }

    public Size Size => new(Width, Height);

    /// <summary>Gets the header channel count: 3 (RGB) or 4 (RGBA).</summary>
    public int Channels { get; private set; }

    /// <summary>Gets the header colorspace: 0 (sRGB with linear alpha) or 1 (all channels linear).</summary>
    public byte ColorSpace { get; private set; }

    /// <summary>Gets the metadata: only the transfer function (QOI stores no other metadata).</summary>
    public ImageMetadata Metadata => _metadata.Metadata;

    /// <summary>Gets the default working representation: <see cref="PixelFormat.Rgba32"/> for 4 channels, otherwise <see cref="PixelFormat.Rgb24"/>.</summary>
    public PixelFormat DefaultPixelFormat => DefaultPixelFormats.ForQoi(Channels);

    public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
    {
        consumed = 0;
        while (true)
        {
            switch (_state)
            {
                case State.Header:
                {
                    if (buffer.Length < QoiFormat.HeaderLength)
                        return ParseStatus.NeedMoreData(QoiFormat.HeaderLength);

                    ProcessHeader(buffer[..QoiFormat.HeaderLength]);
                    Advance(ref consumed, QoiFormat.HeaderLength);
                    if (_walk == StructureWalk.Header)
                    {
                        _result = CreateInfo(ImageIdentifyMode.Header);
                        _state = State.Done;
                        return ParseStatus.Complete;
                    }

                    _state = State.Chunks;
                    if (_walk == StructureWalk.Decode)
                    {
                        _context.Sequential?.OnHeader(CreateInfo(ImageIdentifyMode.Header));
                        _decoder!.OnHeaderComplete(this);
                        _row = _context.Scope.Rent(Width * QoiFormat.BytesPerPixel, AllocationKind.DecoderState, clear: false);
                        if (_context.TryConsumeYield())
                            return ParseStatus.Complete;
                    }

                    break;
                }

                case State.Chunks:
                {
                    var status = _walk == StructureWalk.Decode ? DecodeChunks(buffer, ref consumed) : ScanChunks(buffer, ref consumed);
                    if (!status.IsComplete)
                        return status;

                    _state = State.EndMarker;
                    break;
                }

                case State.EndMarker:
                {
                    var remaining = buffer[consumed..];
                    if (remaining.Length < QoiFormat.EndMarkerLength)
                        return ParseStatus.NeedMoreData(QoiFormat.EndMarkerLength);

                    if (!remaining[..QoiFormat.EndMarkerLength].SequenceEqual(QoiFormat.EndMarker))
                        throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The QOI end marker (7 zero bytes and 0x01) is missing after the last pixel, at offset {_position}."));

                    Advance(ref consumed, QoiFormat.EndMarkerLength);
                    _state = State.Done;
                    _result = CreateInfo(ImageIdentifyMode.FullScan);
                    _decoder?.OnEnd(this);
                    return ParseStatus.Complete;
                }

                default:
                    return ParseStatus.Complete;
            }
        }
    }

    public override ImageInfo GetResult() => _result ?? throw new InvalidOperationException("The QOI data was not parsed.");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _row?.Dispose();
            _row = null;
        }

        base.Dispose(disposing);
    }

    private void Advance(ref int consumed, int count)
    {
        consumed += count;
        _position += count;
    }

    private void ProcessHeader(ReadOnlySpan<byte> header)
    {
        if (!QoiCodec.MatchesSignature(header))
            throw Invalid("The QOI magic 'qoif' is missing.");

        var width = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        var channels = header[12];
        var colorSpace = header[13];
        if (width == 0 || height == 0)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The QOI image is {width}x{height}: both dimensions must be positive."));

        if (channels is not (3 or 4))
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The QOI channel count is {channels}; 3 (RGB) or 4 (RGBA) is expected."));

        if (colorSpace is not (QoiFormat.ColorSpaceSrgb or QoiFormat.ColorSpaceLinear))
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The QOI colorspace is {colorSpace}; 0 (sRGB with linear alpha) or 1 (all channels linear) is expected."));

        var limits = _context.Limits;
        if (width > int.MaxValue)
            throw new ImageResourceLimitException(ImageResourceLimitKind.Width, limits.MaxWidth, width);

        if (height > int.MaxValue)
            throw new ImageResourceLimitException(ImageResourceLimitKind.Height, limits.MaxHeight, height);

        limits.EnsureCanvasWithinLimits((int)width, (int)height);
        if ((long)width * QoiFormat.BytesPerPixel > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(limits);

        Width = (int)width;
        Height = (int)height;
        Channels = channels;
        ColorSpace = colorSpace;
        _pixelsLeft = (long)Width * Height;
        _metadata.Metadata.TransferFunction = colorSpace == QoiFormat.ColorSpaceLinear ? ColorTransferFunction.Linear : ColorTransferFunction.Srgb;
        if (_walk == StructureWalk.FullScan)
        {
            _context.Tracker.ChargeScannedFrame();
        }
    }

    /// <summary>Walks chunks without computing pixels: only chunk lengths and run lengths are needed to find the end marker.</summary>
    private ParseStatus ScanChunks(ReadOnlySpan<byte> buffer, ref int consumed)
    {
        var i = consumed;
        var pixelsLeft = _pixelsLeft;
        var budget = ScanCancellationInterval;
        try
        {
            while (pixelsLeft > 0)
            {
                if (i >= buffer.Length)
                    return ParseStatus.NeedMoreData(1);

                var tag = buffer[i];
                var length = QoiFormat.GetChunkLength(tag);
                if (buffer.Length - i < length)
                    return ParseStatus.NeedMoreData(length);

                var count = tag < QoiFormat.OpRgb && (tag & QoiFormat.TagMask) == QoiFormat.OpRun ? (tag & 0x3F) + 1 : 1;
                if (count > pixelsLeft)
                    throw RunPastEnd(count, pixelsLeft, _position + (i - consumed));

                pixelsLeft -= count;
                i += length;
                if (--budget == 0)
                {
                    _context.CancellationToken.ThrowIfCancellationRequested();
                    budget = ScanCancellationInterval;
                }
            }

            return ParseStatus.Complete;
        }
        finally
        {
            _pixelsLeft = pixelsLeft;
            Advance(ref consumed, i - consumed);
        }
    }

    /// <summary>Reconstructs pixels row by row; each complete row goes to the decoder.</summary>
    private ParseStatus DecodeChunks(ReadOnlySpan<byte> buffer, ref int consumed)
    {
        var width = Width;
        var row = _row!.RawBuffer.AsSpan(0, width * QoiFormat.BytesPerPixel);
        var row32 = unsafe(MemoryMarshal.Cast<byte, uint>(row));
        var index = _index.AsSpan();
        var pixel = _pixel;
        var x = _x;
        var i = consumed;

        // DecodeCompleteChunks reads and writes without checks: the row holds the pixels of the row (AsSpan checks its
        // length), the index holds every tag and hash, and the column and the position stay in range as they only grow up
        // to the end of the row and of the buffer
        if (index.Length != QoiFormat.IndexLength || x < 0 || x > width || i < 0)
            ThrowBuffersMismatch();

        // One lease of the frame for the rows of this call, taken when the first of them is complete
        var lease = default(PixelLease);
        try
        {
            while (true)
            {
                if (_run > 0)
                {
                    // A run carried over from the previous row
                    var count = Math.Min(_run, width - x);
                    row32.Slice(x, count).Fill(pixel);
                    x += count;
                    _run -= count;
                }

                if (x == width)
                {
                    if (!lease.IsActive)
                    {
                        lease = _decoder!.LeaseRows();
                    }

                    _decoder!.WriteRow(lease, _y, row);
                    _y++;
                    x = 0;
                    if (_y == Height)
                        return ParseStatus.Complete;

                    _context.CancellationToken.ThrowIfCancellationRequested();
                    continue;
                }

                // Chunks of the current row: while a chunk of any length fits in the buffer, no length is checked
                if (i <= buffer.Length - QoiFormat.MaxChunkLength)
                {
                    DecodeCompleteChunks(buffer, ref i, consumed, row, index, ref pixel, ref x);
                    if (x == width)
                        continue;
                }

                while (x < width)
                {
                    if (i >= buffer.Length)
                        return ParseStatus.NeedMoreData(1);

                    var tag = buffer[i];
                    if (tag == QoiFormat.OpRgb)
                    {
                        if (buffer.Length - i < 4)
                            return ParseStatus.NeedMoreData(4);

                        pixel = (pixel & 0xFF000000) | buffer[i + 1] | ((uint)buffer[i + 2] << 8) | ((uint)buffer[i + 3] << 16);
                        i += 4;
                    }
                    else if (tag == QoiFormat.OpRgba)
                    {
                        if (buffer.Length - i < 5)
                            return ParseStatus.NeedMoreData(5);

                        pixel = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(i + 1, 4));
                        i += 5;
                    }
                    else
                    {
                        switch (tag & QoiFormat.TagMask)
                        {
                            case QoiFormat.OpIndex:
                                pixel = index[tag];
                                i++;
                                break;

                            case QoiFormat.OpDiff:
                            {
                                // 2-bit differences with a bias of 2, wrapping around 256
                                var r = (pixel + (uint)((tag >> 4) & 3) - 2) & 0xFF;
                                var g = ((pixel >> 8) + (uint)((tag >> 2) & 3) - 2) & 0xFF;
                                var b = ((pixel >> 16) + (uint)(tag & 3) - 2) & 0xFF;
                                pixel = (pixel & 0xFF000000) | r | (g << 8) | (b << 16);
                                i++;
                                break;
                            }

                            case QoiFormat.OpLuma:
                            {
                                if (buffer.Length - i < 2)
                                    return ParseStatus.NeedMoreData(2);

                                // Green difference with a bias of 32; red and blue differences relative to it, bias 8
                                var second = buffer[i + 1];
                                var dg = (tag & 0x3F) - 32;
                                var r = (pixel + (uint)(dg + (second >> 4) - 8)) & 0xFF;
                                var g = ((pixel >> 8) + (uint)dg) & 0xFF;
                                var b = ((pixel >> 16) + (uint)(dg + (second & 0x0F) - 8)) & 0xFF;
                                pixel = (pixel & 0xFF000000) | r | (g << 8) | (b << 16);
                                i += 2;
                                break;
                            }

                            default:
                            {
                                // QOI_OP_RUN: 1-62 repetitions of the previous pixel; the part past this row is carried over
                                var run = (tag & 0x3F) + 1;
                                var left = ((long)(Height - _y) * width) - x;
                                if (run > left)
                                    throw RunPastEnd(run, left, _position + (i - consumed));

                                index[QoiFormat.Hash(pixel)] = pixel;
                                i++;
                                var count = Math.Min(run, width - x);
                                row32.Slice(x, count).Fill(pixel);
                                x += count;
                                _run = run - count;
                                continue;
                            }
                        }
                    }

                    index[QoiFormat.Hash(pixel)] = pixel;
                    row32[x] = pixel;
                    x++;
                }
            }
        }
        finally
        {
            lease.Dispose();
            _pixel = pixel;
            _x = x;
            Advance(ref consumed, i - consumed);
        }
    }

    /// <summary>
    /// Decodes the chunks of the current row while at least <see cref="QoiFormat.MaxChunkLength"/> bytes remain from
    /// <paramref name="position"/>: no chunk can then be incomplete, so the input, the index and the row are read and written
    /// without checks. Stops at the end of the row or when fewer bytes remain; the caller decodes the rest with checks.
    /// </summary>
    /// <remarks>
    /// The runs, mostly of one or two pixels, are written in place: the remaining pixels of the image are only counted for a
    /// run that crosses the end of the row.
    /// </remarks>
    private void DecodeCompleteChunks(ReadOnlySpan<byte> buffer, ref int position, int consumed, Span<byte> row, Span<uint> index, ref uint pixel, ref int column)
    {
        var width = Width;
        var limit = buffer.Length - QoiFormat.MaxChunkLength;

        // A chunk starts at most at "limit" and is at most MaxChunkLength bytes long; an index tag and a hash are below 64;
        // the pixels are written from "column" to the end of the row. DecodeChunks checks these bounds once per call: a check
        // here, once per row, slows the decoding down by 2%.
        ref var source = ref unsafe(MemoryMarshal.GetReference(buffer));
        ref var entries = ref unsafe(MemoryMarshal.GetReference(index));
        ref var destination = ref unsafe(MemoryMarshal.GetReference(row));
        var i = position;
        var x = column;
        var current = pixel;
        while (x < width && i <= limit)
        {
            uint tag = unsafe(Unsafe.Add(ref source, i));
            if (tag < QoiFormat.OpLuma)
            {
                if (tag < QoiFormat.OpDiff)
                {
                    // QOI_OP_INDEX
                    current = unsafe(Unsafe.Add(ref entries, (int)tag));
                }
                else
                {
                    // QOI_OP_DIFF: 2-bit differences with a bias of 2, wrapping around 256
                    var dr = (int)((tag >> 4) & 3) - 2;
                    var dg = (int)((tag >> 2) & 3) - 2;
                    var db = (int)(tag & 3) - 2;
                    current = AddBytes(current, (uint)(dr & 0xFF) | ((uint)(dg & 0xFF) << 8) | ((uint)(db & 0xFF) << 16));
                }

                i++;
            }
            else if (tag < QoiFormat.OpRun)
            {
                // QOI_OP_LUMA: green difference with a bias of 32; red and blue differences relative to it, bias 8
                uint second = unsafe(Unsafe.Add(ref source, i + 1));
                var dg = (int)(tag & 0x3F) - 32;
                var dr = dg - 8 + (int)(second >> 4);
                var db = dg - 8 + (int)(second & 0x0F);
                current = AddBytes(current, (uint)(dr & 0xFF) | ((uint)(dg & 0xFF) << 8) | ((uint)(db & 0xFF) << 16));
                i += 2;
            }
            else if (tag < QoiFormat.OpRgb)
            {
                // QOI_OP_RUN: 1-62 repetitions of the previous pixel; the part past this row is carried over
                var run = (int)(tag & 0x3F) + 1;
                var count = width - x;
                if (run <= count)
                {
                    count = run;
                }
                else
                {
                    var left = ((long)(Height - _y) * width) - x;
                    if (run > left)
                        throw RunPastEnd(run, left, _position + (i - consumed));

                    _run = run - count;
                }

                unsafe { Unsafe.Add(ref entries, QoiFormat.Hash(current)) = current; }
                i++;
                for (var k = 0; k < count; k++)
                {
                    WritePixel(ref destination, x + k, current);
                }

                x += count;
                continue;
            }
            else
            {
                // QOI_OP_RGB keeps the alpha of the previous pixel; QOI_OP_RGBA replaces it
                var value = unsafe(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref source, i + 1)));
                if (!BitConverter.IsLittleEndian)
                {
                    value = BinaryPrimitives.ReverseEndianness(value);
                }

                if (tag == QoiFormat.OpRgb)
                {
                    current = (current & 0xFF000000) | (value & 0x00FFFFFF);
                    i += 4;
                }
                else
                {
                    current = value;
                    i += 5;
                }
            }

            unsafe { Unsafe.Add(ref entries, QoiFormat.Hash(current)) = current; }
            WritePixel(ref destination, x, current);
            x++;
        }

        position = i;
        column = x;
        pixel = current;
    }

    // Adds the bytes of delta to the bytes of value, each modulo 256: the low 7 bits of the bytes add without carrying into
    // the next byte, and the top bits are added (xored) apart
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint AddBytes(uint value, uint delta) => ((value & 0x7F7F7F7F) + (delta & 0x7F7F7F7F)) ^ ((value ^ delta) & 0x80808080);

    /// <summary>Writes the pixel <paramref name="x"/> of a row from a packed RGBA value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WritePixel(ref byte row, int x, uint value)
    {
        // The row is a byte buffer: nothing guarantees the alignment of a 32-bit store
        unsafe { Unsafe.WriteUnaligned(ref Unsafe.Add(ref row, x * QoiFormat.BytesPerPixel), value); }
    }

    private ImageInfo CreateInfo(ImageIdentifyMode mode)
    {
        var hasAlpha = Channels == 4;
        return new ImageInfo(
            ImageFormat.Qoi,
            Size,
            DefaultPixelFormat,
            hasAlpha ? ImageColorModel.Rgba : ImageColorModel.Rgb,
            bitsPerComponent: 8,
            frameCount: 1,
            isAnimated: false,
            hasPosterFrame: false,
            mayHaveTransparency: true,
            animation: null,
            _metadata.Metadata,
            mode);
    }

    [DoesNotReturn]
    private static void ThrowBuffersMismatch() => throw new InvalidOperationException("The buffers of the decoder do not hold the row.");

    private static InvalidImageContentException RunPastEnd(long run, long left, long position)
        => Invalid(string.Create(CultureInfo.InvariantCulture, $"The QOI run of {run} pixels at offset {position} extends past the last pixel ({left} pixels are left)."));

    private static InvalidImageContentException Invalid(string message) => new(message, ImageFormat.Qoi);
}
