using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Incremental reader of a Truevision TGA file: the 18-byte header, the image identification field, the color map, the
/// raw or run-length encoded pixels and the TGA 2.0 trailer, in the three walks of the codec infrastructure.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>Header walk: reads the header only.</description></item>
/// <item><description>Full scan: also walks the identification field, the color map, every packet and the trailer, and charges the image to <see cref="ImageResourceLimits.MaxFrames"/>.</description></item>
/// <item><description>Decode: expands every packet into one stored row, converts it to <see cref="SourcePixelFormat"/> and writes it at its displayed position (bottom-up and right-to-left storage are resolved here), then validates the trailer before the image is complete.</description></item>
/// </list>
/// <para>
/// Pixels are accumulated into one private row, so the parser never asks the driver for more than a few contiguous bytes of
/// image data and its memory never depends on the size of the image. The color map of a color-mapped image (at most 65,535
/// entries) is the only other decoder state; it is only kept by the decode walk.
/// </para>
/// <para>
/// The TGA 2.0 footer is the last 26 bytes of the file, and it holds the offset of the extension area: nothing after the
/// image data can be interpreted before the end of the input is known. The parser therefore reads every byte that follows
/// the last pixel (<see cref="ParseStatus.NeedMoreDataOrEnd"/>) and keeps the last ones, with what an extension area at
/// each of the others would declare (<see cref="TgaExtensionAreas"/>), and reads the trailer once the input ended. A file without a footer is a TGA 1.0 file, whose trailing bytes mean nothing. The extension area can only
/// <em>reject</em> the image (premultiplied alpha): the representation was fixed from the image descriptor before the first
/// pixel, so the descriptor stays the only source of the alpha channel. The developer area is application data and is not
/// interpreted.
/// </para>
/// </remarks>
internal sealed class TgaStructureParser : ImageParser<ImageInfo>
{
    private readonly ImageCodecContext _context;
    private readonly StructureWalk _walk;
    private readonly TgaDecoder? _decoder;
    private readonly DecodedMetadataBuilder _metadata;
    // A packet of at most this many bytes is expanded by one 16-byte store: the stored row has as many spare bytes after it
    private const int ShortPacketLength = 16;

    /// <summary>The number of bytes at the end of the input that are kept while it is read after the image data.</summary>
    private const int TrailerWindowLength = 4096;

    private readonly byte[] _runPixel = new byte[4];

    private State _state;
    private long _position;
    private int _skipRemaining;
    private int _colorMapFilled;
    private long _pixelsLeft;
    private int _packetRemaining;
    private bool _packetIsRun;
    private int _storedFilled;
    private int _rowIndex;
    private PooledBuffer? _storedRow;
    private PooledBuffer? _sourceRow;
    private PooledBuffer? _colorMap;
    private ImageInfo? _result;
    private long _trailerStart = -1;
    private TgaExtensionAreas? _extensionAreas;

    public TgaStructureParser(ImageCodecContext context, StructureWalk walk, TgaDecoder? decoder = null)
        : base(ImageFormat.Tga)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (walk == StructureWalk.Decode)
        {
            ArgumentNullException.ThrowIfNull(decoder);
        }

        _context = context;
        _walk = walk;
        _decoder = walk == StructureWalk.Decode ? decoder : null;
        _metadata = new DecodedMetadataBuilder(context.Tracker, ImageFormat.Tga);
    }

    private enum State
    {
        Header,
        ImageId,
        ColorMap,
        Pixels,
        Trailer,
        Done,
    }

    /// <summary>Gets the resolved layout, available once the header is parsed.</summary>
    public TgaPixelLayout Layout { get; private set; } = null!;

    /// <summary>Gets the parsed header.</summary>
    public TgaHeader Header => Layout.Header;

    /// <summary>Gets the canvas size.</summary>
    public Size Size => new(Header.Width, Header.Height);

    /// <summary>Gets a value indicating whether the image descriptor declares a real alpha channel.</summary>
    public bool HasAlpha => Layout.HasAlpha;

    /// <summary>Gets the metadata: TGA stores none this version exposes.</summary>
    public ImageMetadata Metadata => _metadata.Metadata;

    /// <summary>Gets the layout of the rows handed to the decoder.</summary>
    public PixelFormat SourcePixelFormat => Layout.SourcePixelFormat;

    /// <summary>Gets the default working representation.</summary>
    public PixelFormat DefaultPixelFormat => Layout.DefaultPixelFormat;

    public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
    {
        consumed = 0;
        while (true)
        {
            switch (_state)
            {
                case State.Header:
                {
                    if (buffer.Length < TgaFormat.HeaderLength)
                        return ParseStatus.NeedMoreData(TgaFormat.HeaderLength);

                    OnHeaderComplete(TgaHeader.Parse(buffer[..TgaFormat.HeaderLength]));
                    Advance(ref consumed, TgaFormat.HeaderLength);
                    if (_walk == StructureWalk.Header)
                    {
                        _result = CreateInfo(ImageIdentifyMode.Header);
                        _state = State.Done;
                        return ParseStatus.Complete;
                    }

                    _skipRemaining = Header.IdLength;
                    _state = State.ImageId;
                    if (_walk == StructureWalk.Decode)
                    {
                        _context.Sequential?.OnHeader(CreateInfo(ImageIdentifyMode.Header));
                        _decoder!.OnHeaderComplete(this);
                        _storedRow = _context.Scope.Rent(Layout.StoredRowLength + ShortPacketLength, AllocationKind.DecoderState, clear: false);
                        _sourceRow = _context.Scope.Rent(GetExpandedRowLength(), AllocationKind.DecoderState, clear: false);
                        if (Layout.ColorMapStorageLength > 0)
                        {
                            // Every entry is stored before the first pixel is expanded
                            _colorMap = _context.Scope.Rent(Layout.ColorMapStorageLength, AllocationKind.DecoderState, clear: false);
                            Layout.SetColorMapStorage(_colorMap.Memory);
                        }

                        if (_context.TryConsumeYield())
                            return ParseStatus.Complete;
                    }

                    break;
                }

                case State.ImageId:
                {
                    if (_skipRemaining > 0)
                    {
                        var remaining = buffer[consumed..];
                        if (remaining.IsEmpty)
                            return ParseStatus.NeedMoreData(1);

                        var skip = Math.Min(remaining.Length, _skipRemaining);
                        Advance(ref consumed, skip);
                        _skipRemaining -= skip;
                        break;
                    }

                    _state = State.ColorMap;
                    break;
                }

                case State.ColorMap:
                {
                    var status = ReadColorMap(buffer, ref consumed);
                    if (!status.IsComplete)
                        return status;

                    _state = State.Pixels;
                    break;
                }

                case State.Pixels:
                {
                    var status = Header.IsRunLengthEncoded ? ReadRlePixels(buffer, ref consumed) : ReadRawPixels(buffer, ref consumed);
                    if (!status.IsComplete)
                        return status;

                    _state = State.Trailer;
                    break;
                }

                case State.Trailer:
                {
                    if (_trailerStart < 0)
                    {
                        _trailerStart = _position;
                    }

                    var trailer = buffer[consumed..];
                    if (!isEndOfInput)
                    {
                        // What the footer can need of the bytes is kept, not the bytes
                        var extra = trailer.Length - TrailerWindowLength;
                        if (extra > 0)
                        {
                            _extensionAreas ??= new TgaExtensionAreas(_context.Scope);
                            _extensionAreas.Add(trailer[..(extra + TgaFormat.ExtensionAreaLength - 1)]);
                            Advance(ref consumed, extra);
                            trailer = trailer[extra..];
                        }

                        return ParseStatus.NeedMoreDataOrEnd(trailer.Length + 1);
                    }

                    ValidateTrailer(trailer);
                    Advance(ref consumed, trailer.Length);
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

    public override ImageInfo GetResult() => _result ?? throw new InvalidOperationException("The TGA data was not parsed.");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _storedRow?.Dispose();
            _storedRow = null;
            _sourceRow?.Dispose();
            _sourceRow = null;
            _extensionAreas?.Dispose();
            _extensionAreas = null;
            if (_colorMap is not null)
            {
                // The layout outlives the parser (the decoder keeps it): it must not keep a view of the returned buffer
                Layout.ReleaseColorMapStorage();
                _colorMap.Dispose();
                _colorMap = null;
            }
        }

        base.Dispose(disposing);
    }

    private void Advance(ref int consumed, int count)
    {
        consumed += count;
        _position += count;
    }

    private void OnHeaderComplete(TgaHeader header)
    {
        Layout = TgaPixelLayout.Create(header);
        var limits = _context.Limits;
        limits.EnsureCanvasWithinLimits(header.Width, header.Height);
        if (CheckedSizes.GetRowLength(header.Width, header.BytesPerStoredPixel) > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(limits);

        _pixelsLeft = (long)header.Width * header.Height;
        if (_walk == StructureWalk.FullScan)
        {
            _context.Tracker.ChargeScannedFrame();
        }
    }

    private ParseStatus ReadColorMap(ReadOnlySpan<byte> buffer, ref int consumed)
    {
        if (!Header.HasColorMap)
            return ParseStatus.Complete;

        var entryBytes = Header.BytesPerColorMapEntry;
        while (_colorMapFilled < Header.ColorMapLength)
        {
            var remaining = buffer[consumed..];
            if (remaining.Length < entryBytes)
                return ParseStatus.NeedMoreData(entryBytes);

            Layout.SetColorMapEntry(Header.ColorMapFirstEntry + _colorMapFilled, remaining[..entryBytes]);
            _colorMapFilled++;
            Advance(ref consumed, entryBytes);
        }

        return ParseStatus.Complete;
    }

    private ParseStatus ReadRawPixels(ReadOnlySpan<byte> buffer, ref int consumed)
    {
        var storedRowLength = Layout.StoredRowLength;

        // One lease of the frame for the rows of this call, taken when the first of them is complete
        var lease = default(PixelLease);
        try
        {
            while (_rowIndex < Header.Height)
            {
                var remaining = buffer[consumed..];
                if (remaining.IsEmpty)
                    return ParseStatus.NeedMoreData(1);

                if (_storedFilled == 0 && remaining.Length >= storedRowLength)
                {
                    // The whole row is in the input: it is expanded from there
                    Advance(ref consumed, storedRowLength);
                    EmitRow(ref lease, remaining[..storedRowLength]);
                    continue;
                }

                var take = Math.Min(remaining.Length, storedRowLength - _storedFilled);
                if (_walk == StructureWalk.Decode)
                {
                    remaining[..take].CopyTo(_storedRow!.Span[_storedFilled..]);
                }

                _storedFilled += take;
                Advance(ref consumed, take);
                if (_storedFilled < storedRowLength)
                    continue;

                _storedFilled = 0;
                EmitRow(ref lease, _walk == StructureWalk.Decode ? _storedRow!.Span[..storedRowLength] : default);
            }

            return ParseStatus.Complete;
        }
        finally
        {
            lease.Dispose();
        }
    }

    private ParseStatus ReadRlePixels(ReadOnlySpan<byte> buffer, ref int consumed)
    {
        var bytesPerPixel = Header.BytesPerStoredPixel;
        var storedRowLength = Layout.StoredRowLength;

        // One lease of the frame for the rows of this call, taken when the first of them is complete
        var lease = default(PixelLease);
        try
        {
            while (_rowIndex < Header.Height)
            {
                if (_packetRemaining == 0 && _walk == StructureWalk.Decode && ReadRowPackets(buffer, ref consumed))
                {
                    _storedFilled = 0;
                    EmitRow(ref lease, _storedRow!.Span[..storedRowLength]);
                    continue;
                }

                if (_packetRemaining == 0)
                {
                    var remaining = buffer[consumed..];
                    if (remaining.IsEmpty)
                        return ParseStatus.NeedMoreData(1);

                    var packet = remaining[0];
                    _packetIsRun = (packet & TgaFormat.RunLengthPacketFlag) != 0;
                    var count = (packet & 0x7F) + 1;
                    if (count > _pixelsLeft)
                        throw TgaFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The TGA packet of {count} pixels at offset {_position} extends past the last pixel ({_pixelsLeft} pixels are left)."));

                    if (_packetIsRun)
                    {
                        if (remaining.Length < 1 + bytesPerPixel)
                            return ParseStatus.NeedMoreData(1 + bytesPerPixel);

                        remaining.Slice(1, bytesPerPixel).CopyTo(_runPixel);
                        Advance(ref consumed, 1 + bytesPerPixel);
                    }
                    else
                    {
                        Advance(ref consumed, 1);
                    }

                    _pixelsLeft -= count;
                    _packetRemaining = count;
                }

                if (_packetIsRun)
                {
                    var count = Math.Min(_packetRemaining, Header.Width - (_storedFilled / bytesPerPixel));
                    if (_walk == StructureWalk.Decode)
                    {
                        var destination = _storedRow!.Span.Slice(_storedFilled, count * bytesPerPixel);
                        for (var offset = 0; offset < destination.Length; offset += bytesPerPixel)
                        {
                            _runPixel.AsSpan(0, bytesPerPixel).CopyTo(destination[offset..]);
                        }
                    }

                    _storedFilled += count * bytesPerPixel;
                    _packetRemaining -= count;
                }
                else
                {
                    var remaining = buffer[consumed..];
                    if (remaining.Length < bytesPerPixel)
                        return ParseStatus.NeedMoreData(bytesPerPixel);

                    var available = Math.Min(remaining.Length / bytesPerPixel, _packetRemaining);
                    var count = Math.Min(available, Header.Width - (_storedFilled / bytesPerPixel));
                    if (_walk == StructureWalk.Decode)
                    {
                        remaining[..(count * bytesPerPixel)].CopyTo(_storedRow!.Span[_storedFilled..]);
                    }

                    _storedFilled += count * bytesPerPixel;
                    _packetRemaining -= count;
                    Advance(ref consumed, count * bytesPerPixel);
                }

                if (_storedFilled == storedRowLength)
                {
                    _storedFilled = 0;
                    EmitRow(ref lease, _walk == StructureWalk.Decode ? _storedRow!.Span[..storedRowLength] : default);
                }
            }

            return ParseStatus.Complete;
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>
    /// Expands the whole packets of the current row that are complete in the input, as long as each one ends within the
    /// row: the common case, without the state of a packet split across calls. The other packets (incomplete, crossing the
    /// end of the row, or invalid) are left to the general loop.
    /// </summary>
    /// <returns><see langword="true"/> when the row is complete.</returns>
    private bool ReadRowPackets(ReadOnlySpan<byte> buffer, ref int consumed)
    {
        var bytesPerPixel = Header.BytesPerStoredPixel;
        var storage = _storedRow!.Span[..(Layout.StoredRowLength + ShortPacketLength)];
        var row = storage[..Layout.StoredRowLength];
        var filled = _storedFilled;
        var pixelsLeft = _pixelsLeft;
        var offset = consumed;
        while (filled < row.Length && offset < buffer.Length)
        {
            var packet = buffer[offset];
            var count = (packet & 0x7F) + 1;
            var length = count * bytesPerPixel;
            if (count > pixelsLeft || length > row.Length - filled)
                break;

            if ((packet & TgaFormat.RunLengthPacketFlag) != 0)
            {
                if (buffer.Length - offset < 1 + bytesPerPixel)
                    break;

                var pixel = buffer.Slice(offset + 1, bytesPerPixel);
                if (length <= ShortPacketLength && bytesPerPixel != 3)
                {
                    // One store of the repeated pixel; the bytes after the run are written again by the next packets
                    var repeated = bytesPerPixel switch
                    {
                        1 => Vector128.Create(pixel[0]),
                        2 => Vector128.Create(unsafe(MemoryMarshal.Read<ushort>(pixel))).AsByte(),
                        _ => Vector128.Create(unsafe(MemoryMarshal.Read<uint>(pixel))).AsByte(),
                    };
                    repeated.CopyTo(storage[filled..]);
                }
                else
                {
                    FillPixels(row.Slice(filled, length), pixel);
                }

                offset += 1 + bytesPerPixel;
            }
            else
            {
                if (buffer.Length - offset < 1 + length)
                    break;

                if (length <= ShortPacketLength && buffer.Length - offset > ShortPacketLength)
                {
                    // One 16-byte copy; the bytes after the packet are written again by the next packets
                    Vector128.Create(buffer.Slice(offset + 1, ShortPacketLength)).CopyTo(storage[filled..]);
                }
                else
                {
                    buffer.Slice(offset + 1, length).CopyTo(row[filled..]);
                }

                offset += 1 + length;
            }

            filled += length;
            pixelsLeft -= count;
        }

        _position += offset - consumed;
        consumed = offset;
        _storedFilled = filled;
        _pixelsLeft = pixelsLeft;
        return filled == row.Length;
    }

    /// <summary>Repeats one stored pixel over <paramref name="destination"/>.</summary>
    private static void FillPixels(Span<byte> destination, ReadOnlySpan<byte> pixel)
    {
        switch (pixel.Length)
        {
            case 1:
                destination.Fill(pixel[0]);
                break;

            case 2:
                unsafe { MemoryMarshal.Cast<byte, ushort>(destination).Fill(MemoryMarshal.Read<ushort>(pixel)); }
                break;

            case 4:
                unsafe { MemoryMarshal.Cast<byte, uint>(destination).Fill(MemoryMarshal.Read<uint>(pixel)); }
                break;

            default:
                for (var offset = 0; offset < destination.Length; offset += 3)
                {
                    destination[offset] = pixel[0];
                    destination[offset + 1] = pixel[1];
                    destination[offset + 2] = pixel[2];
                }

                break;
        }
    }

    /// <summary>Reads the TGA 2.0 footer and the extension area it points at.</summary>
    /// <param name="trailer">The last bytes of the input, from the current position: every byte after the image data, or the window that is kept of them.</param>
    private void ValidateTrailer(ReadOnlySpan<byte> trailer)
    {
        // Without the signature in its last bytes, the file is a TGA 1.0 file: what follows the image data is not a trailer
        if (trailer.Length < TgaFormat.FooterLength || !trailer.EndsWith(TgaFormat.FooterSignature))
            return;

        var imageDataEnd = _trailerStart;
        var footerOffset = _position + trailer.Length - TgaFormat.FooterLength;
        long extensionOffset = BinaryPrimitives.ReadUInt32LittleEndian(trailer[^TgaFormat.FooterLength..]);
        if (extensionOffset == 0)
            return;

        if (extensionOffset < imageDataEnd || extensionOffset > footerOffset - TgaFormat.ExtensionAreaLength)
            throw TgaFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The TGA footer locates the {TgaFormat.ExtensionAreaLength}-byte extension area at offset {extensionOffset}, outside the bytes between the end of the image data ({imageDataEnd}) and the footer ({footerOffset})."));

        // The area is in the bytes that are kept, or its fields were noted when its bytes were read
        TgaExtensionAreaKind kind;
        if (extensionOffset >= _position)
        {
            kind = TgaExtensionAreas.GetKind(trailer.Slice((int)(extensionOffset - _position), TgaFormat.ExtensionAreaLength));
        }
        else
        {
            kind = _extensionAreas!.Get(extensionOffset - imageDataEnd);
        }

        if (kind == TgaExtensionAreaKind.TooShort)
            throw TgaFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The TGA extension area at offset {extensionOffset} declares fewer bytes than the {TgaFormat.ExtensionAreaLength} bytes of a TGA 2.0 extension area."));

        // The other attributes types say whether the alpha data is meaningful, which the image descriptor already decided
        // before the first pixel was read
        if (kind == TgaExtensionAreaKind.PremultipliedAlpha && HasAlpha)
            throw TgaFormat.Unsupported("The TGA extension area declares premultiplied alpha (attributes type 4); the working pixel formats store straight alpha and this version never divides it out.", "Attributes type: premultiplied alpha");
    }

    /// <summary>Emits a stored row through a lease of the frame, taken on the first row a parser call emits.</summary>
    private void EmitRow(scoped ref PixelLease lease, ReadOnlySpan<byte> stored)
    {
        if (_walk == StructureWalk.Decode)
        {
            DecodeRow(ref lease, stored);
        }

        _rowIndex++;
        _context.CancellationToken.ThrowIfCancellationRequested();
    }

    private void DecodeRow(scoped ref PixelLease lease, ReadOnlySpan<byte> stored)
    {
        var decoder = _decoder!;
        var y = Header.IsTopToBottom ? _rowIndex : Header.Height - 1 - _rowIndex;

        // The first row is expanded before the frame starts, so that a malformed row is reported before a frame limit
        if (_rowIndex > 0)
        {
            if (!lease.IsActive)
            {
                lease = decoder.LeaseRows();
            }

            var destination = decoder.GetDirectRow(lease, y);
            if (!destination.IsEmpty)
            {
                ExpandRow(stored, destination);
                return;
            }
        }

        var source = _sourceRow!.Span[..GetExpandedRowLength()];
        ExpandRow(stored, source);
        if (!lease.IsActive)
        {
            lease = decoder.LeaseRows();
        }

        decoder.WriteRow(lease, y, source);
    }

    private int GetExpandedRowLength() => _decoder!.OpaqueRgbaRows ? Header.Width * 4 : Layout.SourceRowLength;

    private void ExpandRow(ReadOnlySpan<byte> stored, Span<byte> destination)
    {
        if (_decoder!.OpaqueRgbaRows)
        {
            Layout.ExpandRowToOpaqueRgba(stored, destination);
            return;
        }

        Layout.ExpandRow(stored, destination);
    }

    private ImageInfo CreateInfo(ImageIdentifyMode mode)
        => new(
            ImageFormat.Tga,
            Size,
            DefaultPixelFormat,
            Layout.ColorModel,
            bitsPerComponent: 8,
            frameCount: 1,
            isAnimated: false,
            hasPosterFrame: false,
            mayHaveTransparency: HasAlpha,
            animation: null,
            _metadata.Metadata,
            mode);
}
