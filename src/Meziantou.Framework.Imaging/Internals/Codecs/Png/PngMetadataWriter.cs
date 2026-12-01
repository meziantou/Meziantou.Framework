using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Serializes the metadata of a <see cref="MetadataWritePlan"/> (already reconciled and filtered by the save-time policy)
/// as PNG ancillary chunks, all written before the image data, in this order:
/// <list type="bullet">
/// <item><description>
/// <c>cICP</c>: the color primaries and the transfer characteristics of the CICP color description, matrix coefficients 0
/// and full range (the samples are RGB and full range, whatever the source they were decoded from), when no ICC profile is
/// written; then <c>mDCV</c> and <c>cLLI</c> (light levels in units of 0.0001 cd/m2);
/// </description></item>
/// <item><description><c>iCCP</c>: profile name <c>ICC profile</c>, zlib-compressed profile (the plan checked that its color space matches the pixels);</description></item>
/// <item><description>
/// <c>pHYs</c>: nearest pixels per meter, unit 1 (<see cref="ResolutionConversion.ToPngPhys(ImageResolution)"/>), or without
/// resolution the pixel aspect ratio, unit 0 (<see cref="ResolutionConversion.ToPngPhys(PixelAspectRatio)"/>);
/// </description></item>
/// <item><description><c>eXIf</c>: the TIFF-structured EXIF data with the typed orientation and the canvas dimensions reconciled;</description></item>
/// <item><description><c>iTXt</c> <c>XML:com.adobe.xmp</c>: the XMP packet, uncompressed (as the XMP specification recommends), empty language and translated keyword;</description></item>
/// <item><description>
/// text entries in order: <c>tEXt</c> for Latin-1 values without language tag or translated keyword, <c>iTXt</c> (UTF-8)
/// otherwise; a value of at least <see cref="CompressionThreshold"/> bytes is compressed (<c>zTXt</c>, or a compressed
/// <c>iTXt</c>) when the compression level is not <see cref="CompressionLevel.NoCompression"/> and compression makes it smaller.
/// </description></item>
/// <item><description>
/// the raw chunks of <see cref="MetadataWritePlan.PngChunks"/> placed before the palette, in order; the encoder writes the
/// ones placed before the image data after the palette (<see cref="WriteChunks"/>), and the ones placed after the image
/// data before <c>IEND</c>.
/// </description></item>
/// </list>
/// Each chunk is produced by one call (<see cref="Write"/>), so the encoder writes the metadata in bounded steps; sizes are
/// checked on creation so that an unrepresentable payload fails before any output.
/// </summary>
internal sealed class PngMetadataWriter
{
    /// <summary>The encoded text length from which compression is attempted.</summary>
    public const int CompressionThreshold = 1024;

    private const string IccProfileName = "ICC profile";
    private const string XmpKeyword = "XML:com.adobe.xmp";

    private readonly MetadataWritePlan _plan;
    private readonly CompressionLevel _compressionLevel;
    private readonly AllocationScope _scope;
    private readonly List<Item> _items = [];

    /// <summary>Plans the chunks of the metadata.</summary>
    /// <exception cref="UnsupportedImageFeatureException">A payload is too large for a PNG chunk.</exception>
    public PngMetadataWriter(MetadataWritePlan plan, CompressionLevel compressionLevel, AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(scope);
        _plan = plan;
        _compressionLevel = compressionLevel;
        _scope = scope;
        if (plan.Cicp is not null)
        {
            _items.Add(new Item(ItemKind.Cicp, -1));
        }

        if (plan.MasteringDisplay is not null)
        {
            _items.Add(new Item(ItemKind.MasteringDisplay, -1));
        }

        if (plan.ContentLightLevel is not null)
        {
            _items.Add(new Item(ItemKind.ContentLightLevel, -1));
        }

        if (plan.IccProfile is { } icc)
        {
            // The compressed profile is checked again when written; a stored deflate block adds 5 bytes per 16 KiB at most
            EnsureFits(IccProfileName.Length + 2 + GetMaxCompressedLength(icc.Data.Length), "ICC color profile");
            _items.Add(new Item(ItemKind.Icc, -1));
        }

        // The plan has at most one of them: there is one pHYs chunk
        if (plan.Resolution is not null || plan.PixelAspectRatio is not null)
        {
            _items.Add(new Item(ItemKind.Resolution, -1));
        }

        if (plan.Exif is { } exif)
        {
            EnsureFits(exif.Length, "EXIF profile");
            _items.Add(new Item(ItemKind.Exif, -1));
        }

        if (plan.XmpProfile is { } xmp)
        {
            EnsureFits(XmpKeyword.Length + 5L + xmp.Data.Length, "XMP packet");
            _items.Add(new Item(ItemKind.Xmp, -1));
        }

        for (var i = 0; i < plan.TextEntries.Count; i++)
        {
            var entry = plan.TextEntries[i];
            // At most 3 UTF-8 bytes per UTF-16 code unit
            var maxLength = entry.Keyword.Length + 5L + (3L * ((entry.LanguageTag?.Length ?? 0) + (entry.TranslatedKeyword?.Length ?? 0) + (long)entry.Value.Length));
            EnsureFits(maxLength, string.Create(CultureInfo.InvariantCulture, $"text entry '{entry.Keyword}'"));
            _items.Add(new Item(ItemKind.Text, i));
        }

        for (var i = 0; i < plan.PngChunks.Count; i++)
        {
            var chunk = plan.PngChunks[i];
            EnsureFits(chunk.Data.Length, string.Create(CultureInfo.InvariantCulture, $"chunk '{chunk.Type}'"));
            if (chunk.Position == PngChunkPosition.BeforePalette)
            {
                _items.Add(new Item(ItemKind.Chunk, i));
            }
        }
    }

    private enum ItemKind
    {
        Cicp,
        MasteringDisplay,
        ContentLightLevel,
        Icc,
        Resolution,
        Exif,
        Xmp,
        Text,
        Chunk,
    }

    /// <summary>Gets the number of chunks.</summary>
    public int Count => _items.Count;

    /// <summary>Writes one chunk.</summary>
    /// <param name="index">The chunk index, 0 to <see cref="Count"/> - 1.</param>
    /// <param name="output">The output.</param>
    public void Write(int index, IBufferWriter<byte> output)
    {
        var item = _items[index];
        switch (item.Kind)
        {
            case ItemKind.Cicp:
                var cicp = _plan.Cicp!;
                PngChunkWriter.Write(output, PngChunkWriter.Cicp, [cicp.ColorPrimaries, cicp.TransferCharacteristics, 0, 1]);
                break;

            case ItemKind.MasteringDisplay:
                WriteMasteringDisplay(output, _plan.MasteringDisplay!);
                break;

            case ItemKind.ContentLightLevel:
                var lightLevel = _plan.ContentLightLevel!;
                Span<byte> levels = stackalloc byte[8];
                BinaryPrimitives.WriteUInt32BigEndian(levels, lightLevel.MaxContentLightLevel * 10_000u);
                BinaryPrimitives.WriteUInt32BigEndian(levels[4..], lightLevel.MaxPictureAverageLightLevel * 10_000u);
                PngChunkWriter.Write(output, PngChunkWriter.Clli, levels);
                break;

            case ItemKind.Icc:
                WriteIccProfile(output, _plan.IccProfile!);
                break;

            case ItemKind.Resolution:
                WritePhysicalDimensions(output, _plan);
                break;

            case ItemKind.Exif:
                PngChunkWriter.Write(output, PngChunkWriter.Exif, _plan.Exif);
                break;

            case ItemKind.Xmp:
                WriteInternationalText(output, XmpKeyword, languageTag: "", translatedKeyword: "", _plan.XmpProfile!.Data.Span, allowCompression: false);
                break;

            case ItemKind.Chunk:
                WriteChunk(output, _plan.PngChunks[item.TextIndex]);
                break;

            default:
                WriteText(output, _plan.TextEntries[item.TextIndex]);
                break;
        }
    }

    /// <summary>Writes the raw chunks placed after the palette (<see cref="PngChunkPosition.BeforeImageData"/>) or after the image data.</summary>
    /// <param name="position">The position, <see cref="PngChunkPosition.BeforeImageData"/> or <see cref="PngChunkPosition.AfterImageData"/>.</param>
    /// <param name="output">The output.</param>
    public void WriteChunks(PngChunkPosition position, IBufferWriter<byte> output)
    {
        foreach (var chunk in _plan.PngChunks)
        {
            if (chunk.Position == position)
            {
                WriteChunk(output, chunk);
            }
        }
    }

    private static void WriteChunk(IBufferWriter<byte> output, PngChunk chunk)
    {
        Span<byte> type = stackalloc byte[4];
        for (var i = 0; i < 4; i++)
        {
            type[i] = (byte)chunk.Type[i];
        }

        PngChunkWriter.Write(output, BinaryPrimitives.ReadUInt32BigEndian(type), chunk.Data.Span);
    }

    private static long GetMaxCompressedLength(long length) => length + (5 * ((length / 16_383) + 1)) + 6;

    private static void EnsureFits(long length, string item)
    {
        if (length > PngChunkWriter.MaxDataLength)
            throw new UnsupportedImageFeatureException($"The {item} is too large for a PNG chunk (at most {PngChunkWriter.MaxDataLength.ToString(CultureInfo.InvariantCulture)} bytes).", ImageFormat.Png, "Metadata: " + item);
    }

    private static void WriteMasteringDisplay(IBufferWriter<byte> output, MasteringDisplayColorVolume display)
    {
        // The primaries in the order red, green, blue, then the white point, in units of 0.00002; the luminances in units of 0.0001 cd/m2
        Span<byte> data = stackalloc byte[24];
        BinaryPrimitives.WriteUInt16BigEndian(data, display.RedX);
        BinaryPrimitives.WriteUInt16BigEndian(data[2..], display.RedY);
        BinaryPrimitives.WriteUInt16BigEndian(data[4..], display.GreenX);
        BinaryPrimitives.WriteUInt16BigEndian(data[6..], display.GreenY);
        BinaryPrimitives.WriteUInt16BigEndian(data[8..], display.BlueX);
        BinaryPrimitives.WriteUInt16BigEndian(data[10..], display.BlueY);
        BinaryPrimitives.WriteUInt16BigEndian(data[12..], display.WhitePointX);
        BinaryPrimitives.WriteUInt16BigEndian(data[14..], display.WhitePointY);
        BinaryPrimitives.WriteUInt32BigEndian(data[16..], display.MaxLuminance);
        BinaryPrimitives.WriteUInt32BigEndian(data[20..], display.MinLuminance);
        PngChunkWriter.Write(output, PngChunkWriter.Mdcv, data);
    }

    private static void WritePhysicalDimensions(IBufferWriter<byte> output, MetadataWritePlan plan)
    {
        var (x, y) = plan.Resolution is { } resolution
            ? ResolutionConversion.ToPngPhys(resolution)
            : ResolutionConversion.ToPngPhys(plan.PixelAspectRatio!) ?? throw new InvalidOperationException("The metadata plan keeps the pixel aspect ratios that a pHYs chunk can store.");
        Span<byte> data = stackalloc byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(data, x);
        BinaryPrimitives.WriteUInt32BigEndian(data[4..], y);
        data[8] = plan.Resolution is null ? (byte)0 : (byte)1; // unit: unknown, or meter
        PngChunkWriter.Write(output, PngChunkWriter.Phys, data);
    }

    private void WriteIccProfile(IBufferWriter<byte> output, IccProfile profile)
    {
        // Profile name, NUL, compression method 0, zlib datastream (always compressed, as iCCP requires)
        using var compressed = Compress(profile.Data.Span);
        var data = compressed.WrittenMemory.Span;
        var crc = PngChunkWriter.Begin(output, PngChunkWriter.Iccp, IccProfileName.Length + 2L + data.Length);
        PngChunkWriter.Append(output, ref crc, Encoding.Latin1.GetBytes(IccProfileName));
        PngChunkWriter.Append(output, ref crc, [0, 0]);
        PngChunkWriter.Append(output, ref crc, data);
        PngChunkWriter.End(output, crc);
    }

    private void WriteText(IBufferWriter<byte> output, ImageTextEntry entry)
    {
        if (entry.LanguageTag is null && entry.TranslatedKeyword is null && !entry.Value.AsSpan().ContainsAnyExceptInRange('\0', 'ÿ'))
        {
            WriteLatin1Text(output, entry.Keyword, entry.Value);
        }
        else
        {
            WriteInternationalText(output, entry.Keyword, entry.LanguageTag ?? "", entry.TranslatedKeyword ?? "", Encoding.UTF8.GetBytes(entry.Value), allowCompression: true);
        }
    }

    private void WriteLatin1Text(IBufferWriter<byte> output, string keyword, string value)
    {
        var keywordBytes = Encoding.Latin1.GetBytes(keyword);
        var text = Encoding.Latin1.GetBytes(value);
        using var compressed = TryCompress(text);
        if (compressed is not null)
        {
            // zTXt: keyword, NUL, compression method 0, zlib datastream
            var data = compressed.WrittenMemory.Span;
            var crc = PngChunkWriter.Begin(output, PngChunkWriter.Ztxt, keywordBytes.Length + 2L + data.Length);
            PngChunkWriter.Append(output, ref crc, keywordBytes);
            PngChunkWriter.Append(output, ref crc, [0, 0]);
            PngChunkWriter.Append(output, ref crc, data);
            PngChunkWriter.End(output, crc);
        }
        else
        {
            // tEXt: keyword, NUL, text
            var crc = PngChunkWriter.Begin(output, PngChunkWriter.Text, keywordBytes.Length + 1L + text.Length);
            PngChunkWriter.Append(output, ref crc, keywordBytes);
            PngChunkWriter.Append(output, ref crc, 0);
            PngChunkWriter.Append(output, ref crc, text);
            PngChunkWriter.End(output, crc);
        }
    }

    private void WriteInternationalText(IBufferWriter<byte> output, string keyword, string languageTag, string translatedKeyword, ReadOnlySpan<byte> text, bool allowCompression)
    {
        // iTXt: keyword, NUL, compression flag, compression method, language tag, NUL, translated keyword (UTF-8), NUL, text (UTF-8)
        var keywordBytes = Encoding.Latin1.GetBytes(keyword);
        var languageBytes = Encoding.ASCII.GetBytes(languageTag);
        var translatedBytes = Encoding.UTF8.GetBytes(translatedKeyword);
        using var compressed = allowCompression ? TryCompress(text) : null;
        var payload = compressed is null ? text : compressed.WrittenMemory.Span;
        var crc = PngChunkWriter.Begin(output, PngChunkWriter.Itxt, keywordBytes.Length + 5L + languageBytes.Length + translatedBytes.Length + payload.Length);
        PngChunkWriter.Append(output, ref crc, keywordBytes);
        PngChunkWriter.Append(output, ref crc, [0, compressed is null ? (byte)0 : (byte)1, 0]);
        PngChunkWriter.Append(output, ref crc, languageBytes);
        PngChunkWriter.Append(output, ref crc, 0);
        PngChunkWriter.Append(output, ref crc, translatedBytes);
        PngChunkWriter.Append(output, ref crc, 0);
        PngChunkWriter.Append(output, ref crc, payload);
        PngChunkWriter.End(output, crc);
    }

    /// <summary>Compresses a text payload when it is long enough and compression makes it smaller.</summary>
    private ImageOutputBuffer? TryCompress(ReadOnlySpan<byte> text)
    {
        if (text.Length < CompressionThreshold || _compressionLevel == CompressionLevel.NoCompression)
            return null;

        var compressed = Compress(text);
        if (compressed.Length < text.Length)
            return compressed;

        compressed.Dispose();
        return null;
    }

    /// <summary>Compresses a payload as a zlib datastream into a buffer charged to the writer scope.</summary>
    private ImageOutputBuffer Compress(ReadOnlySpan<byte> data)
    {
        var buffer = new ImageOutputBuffer(_scope);
        try
        {
            using (var output = new BufferWriterStream(buffer))
            using (var zlib = PngZlib.Create(output, _compressionLevel, leaveOpen: true))
            {
                zlib.Write(data);
            }

            EnsureFits(buffer.Length, "compressed metadata");
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Item(ItemKind Kind, int TextIndex);

    /// <summary>A write-only stream appending to a buffer writer.</summary>
    private sealed class BufferWriterStream(IBufferWriter<byte> output) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            buffer.CopyTo(output.GetSpan(buffer.Length));
            output.Advance(buffer.Length);
        }

        public override void WriteByte(byte value) => Write([value]);

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
