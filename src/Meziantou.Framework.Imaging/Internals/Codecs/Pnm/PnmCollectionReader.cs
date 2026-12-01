namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The <see cref="ImageCollectionReader"/> of a Netpbm file: the images of a concatenation (PBM, PGM, PPM and PAM images
/// one after the other, of any variant) are the pages of a document.
/// </summary>
/// <remarks>
/// <para>
/// The images are located when the collection is loaded: the header of each image is read, the raster of a binary image is
/// skipped by its length (its rows have a fixed length), and the raster of a plain image is scanned, since its numbers have
/// no fixed length. The pixels of an image are read only when it is decoded.
/// </para>
/// <para>
/// White space between two images and after the last one is skipped, as Netpbm reads a concatenation
/// (<c>pnm_nextimage</c>); any other byte after a binary image must start the next one.
/// </para>
/// <para>
/// A plain image is the only image of its file and can be followed by any text that starts with white space (PBM
/// specification, "Plain PBM"). An image that follows it, after white space and comments, is still read, as ImageMagick reads
/// it: the text is an image when it starts with a magic number, and ends the collection otherwise, unread.
/// </para>
/// </remarks>
internal sealed class PnmCollectionReader : ImageCollectionReader
{
    private const int ScanChunkLength = 64 * 1024;

    private readonly Entry[] _entries;

    private PnmCollectionReader(RandomAccessInput input, ImageConfiguration configuration, Entry[] entries)
        : base(input, configuration)
        => _entries = entries;

    public override ImageFormat Format => ImageFormat.Pnm;

    /// <summary>Gets the kind: the images of a concatenation are the pages of a document, never animation frames.</summary>
    public override ImageCollectionKind Kind => ImageCollectionKind.Pages;

    public override int Count => _entries.Length;

    /// <summary>Locates every image of a concatenation.</summary>
    /// <param name="input">The random-access input; the reader takes ownership.</param>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The reader.</returns>
    /// <exception cref="ImageResourceLimitException">The file has more images than <see cref="ImageResourceLimits.MaxFrames"/>.</exception>
    public static PnmCollectionReader Create(RandomAccessInput input, ImageConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(configuration);
        var context = new ImageCodecContext(configuration, "PnmDocument", CancellationToken.None);
        var source = new RandomAccessSource(input, context, ImageFormat.Pnm);
        var entries = new List<Entry>();
        var offset = 0L;
        Span<byte> magic = stackalloc byte[2];
        do
        {
            if (entries.Count >= configuration.Limits.MaxFrames)
                throw new ImageResourceLimitException(ImageResourceLimitKind.Frames, configuration.Limits.MaxFrames, (long)configuration.Limits.MaxFrames + 1);

            // A plain image (P1 to P3) is scanned whole and a binary one walked to the end of its header: each byte is read
            // by one walk, so a limit of encoded bytes equal to the length of the input is enough
            var isPlain = false;
            if (source.Length - offset >= magic.Length)
            {
                source.Read(offset, magic, charge: false);
                isPlain = magic[0] == (byte)'P' && magic[1] is (byte)'1' or (byte)'2' or (byte)'3';
            }

            var (info, header, length) = Walk(source, offset, isPlain ? StructureWalk.FullScan : StructureWalk.Header, context);
            if (!header.IsPlain)
            {
                var headerLength = length;
                var rasterLength = (long)header.StoredRowLength * header.Height;
                if (rasterLength > source.Length - offset - headerLength)
                    throw PnmFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The Netpbm image {entries.Count} is truncated: its raster needs {rasterLength} bytes after its header, and the file has {source.Length - offset - headerLength}."));

                length += rasterLength;
            }

            entries.Add(new Entry(offset, length, info, header.HasAlpha));
            offset += length;
            if (!header.IsPlain)
            {
                offset = SkipSeparators(source, offset, context, skipComments: false, inComment: false);
                continue;
            }

            // The raster of a plain image ends at the white space or the comment that ends its last sample. The digits of a
            // plain PBM need no separator, so an image or a comment can also follow the last one immediately
            source.Read(offset - 1, magic[..1], charge: false);
            var inComment = magic[0] == (byte)'#';
            var rasterEnd = offset;
            var isSeparated = inComment || PnmFormat.IsWhiteSpace(magic[0]);
            offset = SkipSeparators(source, offset, context, skipComments: true, inComment);
            if ((isSeparated || offset > rasterEnd) && !IsMagicNumber(source, offset))
                break;
        }
        while (offset < source.Length);

        return new PnmCollectionReader(input, configuration, [.. entries]);
    }

    public override ImageCollectionEntryDescriptor GetDescriptor(int index)
    {
        var info = _entries[index].Info;
        return new ImageCollectionEntryDescriptor(
            info.Size,
            info.PixelFormat,
            info.ColorModel,
            info.BitsPerComponent,
            _entries[index].HasAlpha,
            PayloadFormat: ImageFormat.Pnm,
            Hotspot: null,
            info.Metadata);
    }

    protected override Image DecodeCore(int index, RandomAccessSource source, ImageDecodeRequest request, ImageCodecContext context)
    {
        var entry = _entries[index];

        // The parser charges the bytes it reads itself; an input held in memory is decoded where it is
        PooledBuffer? copy = null;
        if (!source.TryGetSpan(entry.Offset, entry.Length, out var data, charge: false))
        {
            copy = source.ReadToBuffer(entry.Offset, entry.Length, charge: false);
            data = copy.Span;
        }

        using var owner = copy;
        using var parser = PnmCodec.Instance.CreateDecodeParser(request, context);
        return ImageInputPump.Run(data, parser, context);
    }

    /// <summary>Determines whether a magic number starts at an offset: the input may end right after it, and before its white space.</summary>
    private static bool IsMagicNumber(RandomAccessSource source, long offset)
    {
        Span<byte> bytes = stackalloc byte[3];
        bytes = bytes[..(int)Math.Min(bytes.Length, source.Length - offset)];
        source.Read(offset, bytes, charge: false);
        return bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] is >= (byte)'1' and <= (byte)'7' && (bytes.Length == 2 || PnmFormat.IsWhiteSpace(bytes[2]));
    }

    /// <summary>Skips the white space, and the comments after a plain image, that follow an image, reading the input in bounded chunks.</summary>
    /// <param name="source">The input.</param>
    /// <param name="offset">The offset of the first byte after the image.</param>
    /// <param name="context">The context, charged for the skipped bytes.</param>
    /// <param name="skipComments"><see langword="true"/> to skip the comments too.</param>
    /// <param name="inComment"><see langword="true"/> when <paramref name="offset"/> is inside a comment.</param>
    /// <returns>The offset of the first byte that is not skipped, or the length of the input.</returns>
    private static long SkipSeparators(RandomAccessSource source, long offset, ImageCodecContext context, bool skipComments, bool inComment)
    {
        while (offset < source.Length)
        {
            var length = (int)Math.Min(source.Length - offset, ScanChunkLength);
            int skipped;
            using (var chunk = source.ReadToBuffer(offset, length, charge: false))
            {
                skipped = 0;
                var bytes = chunk.Span[..length];
                while (skipped < length)
                {
                    if (inComment)
                    {
                        var end = bytes[skipped..].IndexOfAny((byte)'\n', (byte)'\r');
                        inComment = end < 0;
                        skipped = inComment ? length : skipped + end;
                    }
                    else if (skipComments && bytes[skipped] == (byte)'#')
                    {
                        inComment = true;
                    }
                    else if (PnmFormat.IsWhiteSpace(bytes[skipped]))
                    {
                        skipped++;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            // The byte that ends the run is the first byte of the next image, which its walk charges
            context.Tracker.ChargeEncodedBytes(skipped);
            offset += skipped;
            if (skipped < length)
                break;
        }

        return offset;
    }

    /// <summary>Runs a structure walk of the image at <paramref name="offset"/>, reading the input in bounded chunks.</summary>
    /// <returns>The description of the image, its header, and the number of bytes the walk consumed.</returns>
    private static (ImageInfo Info, PnmImageHeader Header, long Length) Walk(RandomAccessSource source, long offset, StructureWalk walk, ImageCodecContext context)
    {
        using var parser = new PnmStructureParser(context, walk);
        var position = offset;
        var required = 1;
        while (true)
        {
            var available = source.Length - position;
            var length = (int)Math.Min(available, Math.Max(ScanChunkLength, required));
            if (length < required)
                throw parser.CreateTruncatedException(position - offset);

            // Only the bytes the parser consumes are charged: the rest of the chunk is read again by the next step
            ParseStatus status;
            int consumed;
            using (var chunk = source.ReadToBuffer(position, length, charge: false))
            {
                status = parser.Parse(chunk.Span, isEndOfInput: length == available, out consumed);
            }

            context.Tracker.ChargeEncodedBytes(consumed);
            position += consumed;
            if (status.IsComplete)
                return (parser.GetResult(), parser.Header, position - offset);

            if (consumed == 0 && status.RequiredBytes <= length)
                throw new InvalidOperationException("The Netpbm parser made no progress.");

            required = consumed == 0 ? status.RequiredBytes : 1;
        }
    }

    private sealed record Entry(long Offset, long Length, ImageInfo Info, bool HasAlpha);
}
