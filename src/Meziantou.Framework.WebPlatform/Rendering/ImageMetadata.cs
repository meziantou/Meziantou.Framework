using System.Buffers.Binary;
using System.IO.Compression;

namespace Meziantou.Framework.WebPlatform.Rendering;

/// <summary>
/// The orientation of an image (the Orientation tag 0x0112 of its EXIF metadata, https://drafts.csswg.org/css-images-3/#image-orientation):
/// where the first row and the first column of the encoded pixels are displayed.
/// </summary>
internal enum ExifOrientation : byte
{
    /// <summary>1: the pixels are displayed as encoded.</summary>
    TopLeft = 1,

    /// <summary>2: mirrored horizontally.</summary>
    TopRight = 2,

    /// <summary>3: rotated by 180 degrees.</summary>
    BottomRight = 3,

    /// <summary>4: mirrored vertically.</summary>
    BottomLeft = 4,

    /// <summary>5: mirrored horizontally and rotated by 270 degrees clockwise (transposed).</summary>
    LeftTop = 5,

    /// <summary>6: rotated by 90 degrees clockwise.</summary>
    RightTop = 6,

    /// <summary>7: mirrored horizontally and rotated by 90 degrees clockwise (transversed).</summary>
    RightBottom = 7,

    /// <summary>8: rotated by 270 degrees clockwise.</summary>
    LeftBottom = 8,
}

/// <summary>
/// Reads the metadata of an encoded image that the user agent applies (https://drafts.csswg.org/css-images-3/#url-metadata):
/// its EXIF orientation and its EXIF resolution (the density-corrected dimensions). As in the browsers, only the metadata that precedes the image data is used: the EXIF segment of a
/// JPEG image before its first frame, the <c>eXIf</c> chunk (or the EXIF raw profile of a text chunk) of a PNG image before
/// its <c>IDAT</c> chunk. The orientation of a JPEG XL image is the one of its codestream (its EXIF metadata is ignored, as in
/// the browsers). The metadata of the other formats is ignored.
/// </summary>
internal static class ImageMetadata
{
    /// <summary>
    /// The decompressed bytes of the text chunks of a PNG image read for an EXIF raw profile. The EXIF data of a JPEG image is
    /// at most 64 KB, about 130 KB of hexadecimal text: a longer text is ignored.
    /// </summary>
    private const int MaxInflatedRawProfileLength = 1024 * 1024;

    /// <summary>Returns the EXIF orientation of an encoded image, <see cref="ExifOrientation.TopLeft"/> when it has none.</summary>
    public static ExifOrientation GetExifOrientation(ReadOnlySpan<byte> bytes)
    {
        var orientation = 0;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            orientation = GetTiffOrientation(GetJpegExif(bytes));
        }
        else if (bytes.StartsWith(PngSignature))
        {
            orientation = GetPngOrientation(bytes);
        }
        else if (ReadJpegXlHeader(bytes) is { } header)
        {
            orientation = header.Orientation;
        }

        return orientation is >= 1 and <= 8 ? (ExifOrientation)orientation : ExifOrientation.TopLeft;
    }

    /// <summary>
    /// Returns whether the bytes start with the signature of a JPEG XL image (ISO/IEC 18181-2): a bare codestream, or the
    /// signature box of the container.
    /// </summary>
    public static bool IsJpegXl(ReadOnlySpan<byte> bytes)
        => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0x0A]) || bytes.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A]);

    /// <summary>
    /// Reads the dimensions of the encoded pixels of a JPEG XL image (its <c>SizeHeader</c>) and its orientation (the one of its
    /// <c>ImageMetadata</c>, 1 to 8: an EXIF orientation), from its codestream: the bytes, or the first <c>jxlc</c> or
    /// <c>jxlp</c> box of the container (ISO/IEC 18181-1, A.3 and A.6). Returns null when the bytes are not a JPEG XL image or
    /// end before the header.
    /// </summary>
    public static (uint Width, uint Height, int Orientation)? ReadJpegXlHeader(ReadOnlySpan<byte> bytes)
    {
        if (!IsJpegXl(bytes))
            return null;

        var codestream = bytes[0] == 0xFF ? bytes : GetJpegXlContainerCodestream(bytes);
        if (codestream.Length < 2 || codestream[0] != 0xFF || codestream[1] != 0x0A)
            return null;

        var reader = new JpegXlBitReader(codestream[2..]);

        // SizeHeader: a height multiple of 8 (small) or not, then a width given by a ratio of the height, or by its own value
        var small = reader.ReadBool();
        var height = small ? (reader.ReadBits(5) + 1) * 8 : ReadDimension(ref reader);
        var ratio = reader.ReadBits(3);
        var width = ratio switch
        {
            0 => small ? (reader.ReadBits(5) + 1) * 8 : ReadDimension(ref reader),
            1 => height,
            2 => height * 12UL / 10,
            3 => height * 4UL / 3,
            4 => height * 3UL / 2,
            5 => height * 16UL / 9,
            6 => height * 5UL / 4,
            _ => height * 2UL,
        };

        // ImageMetadata: all_default, then extra_fields, whose first field is the orientation
        var orientation = 1;
        if (!reader.ReadBool() && reader.ReadBool())
        {
            orientation = (int)reader.ReadBits(3) + 1;
        }

        if (reader.IsOverrun || width is 0 or > uint.MaxValue || height is 0 or > uint.MaxValue)
            return null;

        return ((uint)width, (uint)height, orientation);

        // U32(Bits(9), Bits(13), Bits(18), Bits(30)) + 1
        static ulong ReadDimension(ref JpegXlBitReader reader)
            => reader.ReadBits(reader.ReadBits(2) switch { 0 => 9, 1 => 13, 2 => 18, _ => 30 }) + 1;
    }

    /// <summary>The start of the codestream of a JPEG XL container: the content of its first <c>jxlc</c> or <c>jxlp</c> box (after the index of the part), or empty.</summary>
    private static ReadOnlySpan<byte> GetJpegXlContainerCodestream(ReadOnlySpan<byte> bytes)
    {
        var offset = 0;
        while (offset + 8 <= bytes.Length)
        {
            var size = (ulong)BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            var type = bytes.Slice(offset + 4, 4);
            var headerSize = 8;
            if (size == 1)
            {
                if (offset + 16 > bytes.Length)
                    return [];

                size = BinaryPrimitives.ReadUInt64BigEndian(bytes[(offset + 8)..]);
                headerSize = 16;
            }
            else if (size == 0)
            {
                // The last box extends to the end of the file
                size = (ulong)(bytes.Length - offset);
            }

            if (size < (ulong)headerSize)
                return [];

            // The content of the box, up to the end of the bytes (the header of the codestream is at its start)
            var content = bytes[(offset + headerSize)..];
            if (type.SequenceEqual("jxlc"u8))
                return content;

            if (type.SequenceEqual("jxlp"u8))
                return content.Length < 4 ? [] : content[4..];

            if (size >= (ulong)(bytes.Length - offset))
                return [];

            offset += (int)size;
        }

        return [];
    }

    /// <summary>Reads the bits of a JPEG XL codestream, from the least significant bit of each byte.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private ref struct JpegXlBitReader(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private int _position;

        /// <summary>Whether a value was read past the end of the bytes (its missing bits are zeros).</summary>
        public readonly bool IsOverrun => _position > _bytes.Length * 8;

        public bool ReadBool() => ReadBits(1) != 0;

        public ulong ReadBits(int count)
        {
            var value = 0UL;
            for (var i = 0; i < count; i++, _position++)
            {
                var index = _position >> 3;
                if (index < _bytes.Length && ((_bytes[index] >> (_position & 7)) & 1) != 0)
                {
                    value |= 1UL << i;
                }
            }

            return value;
        }
    }

    /// <summary>
    /// Returns the density-corrected dimensions of an encoded image (the "prepare an image for presentation" algorithm,
    /// https://html.spec.whatwg.org/multipage/images.html#prepare-an-image-for-presentation), or null: the
    /// <c>PixelXDimension</c> and <c>PixelYDimension</c> tags of its EXIF metadata, when its resolution (<c>XResolution</c>,
    /// <c>YResolution</c>, in pixels per inch) says that the image has this size at 72 pixels per inch. The dimensions are
    /// the ones of the encoded image, before its EXIF orientation is applied.
    /// </summary>
    /// <param name="bytes">The encoded image (a JPEG image, or a PNG image with an <c>eXIf</c> chunk).</param>
    /// <param name="physicalWidth">The width of the encoded image in pixels.</param>
    /// <param name="physicalHeight">The height of the encoded image in pixels.</param>
    public static (uint Width, uint Height)? GetDensityCorrectedSize(ReadOnlySpan<byte> bytes, uint physicalWidth, uint physicalHeight)
    {
        ReadOnlySpan<byte> tiff;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            tiff = GetJpegExif(bytes);
        }
        else if (bytes.StartsWith(PngSignature))
        {
            tiff = GetPngExifChunk(bytes);
        }
        else
        {
            return null;
        }

        if (!TiffReader.TryCreate(tiff, out var reader) || !reader.TryGetDirectory(out var directory))
            return null;

        // The resolution of the first image file directory, and the dimensions of the Exif directory it points to
        if (reader.GetRational(directory, 0x011A) is not (> 0 and var resolutionX)
            || reader.GetRational(directory, 0x011B) is not (> 0 and var resolutionY)
            || reader.GetInteger(directory, 0x0128) != 2
            || reader.GetInteger(directory, 0x8769) is not (> 0 and var exifOffset)
            || !reader.TryGetDirectory((int)Math.Min(exifOffset, int.MaxValue), out var exifDirectory)
            || reader.GetInteger(exifDirectory, 0xA002) is not (> 0 and var dimensionX)
            || reader.GetInteger(exifDirectory, 0xA003) is not (> 0 and var dimensionY))
        {
            return null;
        }

        // The resolution of EXIF is in CSS points per inch: 72 is the base (as in the browsers, the sizes are compared rounded)
        if (Math.Round(physicalWidth * 72 / resolutionX, MidpointRounding.AwayFromZero) != dimensionX || Math.Round(physicalHeight * 72 / resolutionY, MidpointRounding.AwayFromZero) != dimensionY)
            return null;

        return (dimensionX, dimensionY);
    }

    /// <summary>
    /// Returns the number of repetitions of an animated GIF or WebP image after it is played once, as the browsers interpret it
    /// (-1 for an animation that loops forever), or null for another format: the loop count of the NETSCAPE2.0 application
    /// extension of a GIF image (0: forever, n: repeated n times; without extension, played once), the loop count of the ANIM
    /// chunk of a WebP image (0: forever, n: played n times).
    /// </summary>
    public static int? GetAnimationRepetitionCount(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return GetGifRepetitionCount(bytes);

        if (bytes.Length >= 16 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
        {
            var offset = 12;
            while (offset + 8 <= bytes.Length)
            {
                var type = bytes.Slice(offset, 4);
                var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
                if (type.SequenceEqual("ANIM"u8) && length >= 6 && offset + 14 <= bytes.Length)
                {
                    var loops = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(offset + 12)..]);
                    return loops == 0 ? -1 : loops - 1;
                }

                // A chunk that extends past the end of the bytes is the last one (and the offset does not overflow)
                if (length >= (uint)(bytes.Length - offset - 8))
                    break;

                offset += 8 + (int)length + (int)(length & 1);
            }
        }

        return null;
    }

    /// <summary>
    /// Returns whether an encoded image is an animated image (https://drafts.csswg.org/css-image-animation-1/#selectordef-animated-image:
    /// "not only be in a format that is capable of animation, but must also be an actually animated image"): a GIF image with
    /// several image descriptors, an APNG image whose <c>acTL</c> chunk (before the image data) declares several frames, a WebP
    /// image with the animation flag of its <c>VP8X</c> chunk and several <c>ANMF</c> chunks, or an AVIF image sequence (the
    /// <c>avis</c> brand of its <c>ftyp</c> box). The other formats are never animated.
    /// </summary>
    public static bool IsAnimated(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return CountGifFrames(bytes, limit: 2) >= 2;

        if (bytes.StartsWith(PngSignature))
            return GetApngFrameCount(bytes) > 1;

        if (bytes.Length >= 16 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
            return IsAnimatedWebP(bytes);

        return IsAvifSequence(bytes);
    }

    /// <summary>
    /// Returns whether the start of an encoded image shows that the image is not an animation, whatever follows (see
    /// <see cref="IsAnimated"/>): a GIF image whose trailer follows its only image, a PNG image whose image data starts
    /// without an <c>acTL</c> chunk declaring several frames, a WebP image without the animation flag (a simple file, or a
    /// <c>VP8X</c> chunk without it), or an AVIF image whose <c>ftyp</c> box has no <c>avis</c> brand. False when the
    /// bytes do not tell yet, and for the other formats.
    /// </summary>
    public static bool IsStill(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return GifEndsAfterOneImage(bytes);

        if (bytes.StartsWith(PngSignature))
            return PngImageDataStartsWithoutAnimation(bytes);

        if (bytes.Length >= 21 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
        {
            var type = bytes.Slice(12, 4);
            return type.SequenceEqual("VP8 "u8) || type.SequenceEqual("VP8L"u8) || (type.SequenceEqual("VP8X"u8) && (bytes[20] & 0x02) == 0);
        }

        if (bytes.Length < 16 || !bytes[4..].StartsWith("ftyp"u8))
            return false;

        var size = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        return size >= 16 && size <= bytes.Length && !IsAvifSequence(bytes);
    }

    /// <summary>Returns whether the trailer of a GIF image follows its first image (and it has no other image).</summary>
    private static bool GifEndsAfterOneImage(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 13)
            return false;

        var offset = 13;
        if ((bytes[10] & 0x80) != 0)
        {
            offset += 3 * (1 << ((bytes[10] & 0x07) + 1));
        }

        var count = 0;
        while (offset < bytes.Length)
        {
            switch (bytes[offset])
            {
                case 0x3B:
                    return count == 1;

                case 0x21 when offset + 2 < bytes.Length:
                    offset = SkipGifSubBlocks(bytes, offset + 2);
                    break;

                case 0x2C when offset + 10 <= bytes.Length && count == 0:
                {
                    var packed = bytes[offset + 9];
                    offset += 10;
                    if ((packed & 0x80) != 0)
                    {
                        offset += 3 * (1 << ((packed & 0x07) + 1));
                    }

                    if (offset >= bytes.Length)
                        return false;

                    offset = SkipGifSubBlocks(bytes, offset + 1);
                    count++;
                    break;
                }

                default:
                    return false;
            }
        }

        return false;
    }

    /// <summary>Returns whether the image data of a PNG image starts (its first <c>IDAT</c> chunk) without an <c>acTL</c> chunk that declares several frames.</summary>
    private static bool PngImageDataStartsWithoutAnimation(ReadOnlySpan<byte> bytes)
    {
        var offset = PngSignature.Length;
        while (offset + 8 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            var type = bytes.Slice(offset + 4, 4);
            if (type.SequenceEqual("IDAT"u8))
                return true;

            if (length > int.MaxValue - 12 || offset + 8 + (long)length > bytes.Length)
                return false;

            if (type.SequenceEqual("acTL"u8))
                return length >= 8 && BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + 8)..]) <= 1;

            offset += 12 + (int)length;
        }

        return false;
    }

    /// <summary>Returns the number of image descriptors of a GIF image, counted up to a limit (the frames of its animation).</summary>
    private static int CountGifFrames(ReadOnlySpan<byte> bytes, int limit)
    {
        if (bytes.Length < 13)
            return 0;

        var offset = 13;
        if ((bytes[10] & 0x80) != 0)
        {
            offset += 3 * (1 << ((bytes[10] & 0x07) + 1));
        }

        var count = 0;
        while (offset < bytes.Length && count < limit)
        {
            switch (bytes[offset])
            {
                case 0x21 when offset + 2 < bytes.Length:
                    offset = SkipGifSubBlocks(bytes, offset + 2);
                    break;

                case 0x2C when offset + 10 <= bytes.Length:
                {
                    var packed = bytes[offset + 9];
                    offset += 10;
                    if ((packed & 0x80) != 0)
                    {
                        offset += 3 * (1 << ((packed & 0x07) + 1));
                    }

                    // The LZW minimum code size, then the image data (a truncated image is not a frame)
                    if (offset >= bytes.Length)
                        return count;

                    offset = SkipGifSubBlocks(bytes, offset + 1);
                    count++;
                    break;
                }

                default:
                    return count;
            }
        }

        return count;
    }

    /// <summary>Skips the data sub-blocks of a GIF image (each prefixed by its length, up to the empty block terminator).</summary>
    private static int SkipGifSubBlocks(ReadOnlySpan<byte> bytes, int offset)
    {
        while (offset < bytes.Length && bytes[offset] != 0)
        {
            offset += bytes[offset] + 1;
        }

        return offset + 1;
    }

    /// <summary>
    /// Returns the number of frames of an APNG image (https://w3c.github.io/png/#acTL-chunk: the <c>acTL</c> chunk, which must
    /// precede the first <c>IDAT</c> chunk; a later one is ignored, as the decoders do), or 0 for a PNG image without animation.
    /// </summary>
    private static uint GetApngFrameCount(ReadOnlySpan<byte> bytes)
    {
        var offset = PngSignature.Length;
        while (offset + 8 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            var type = bytes.Slice(offset + 4, 4);
            if (type.SequenceEqual("IDAT"u8) || length > int.MaxValue - 12 || offset + 8 + (long)length > bytes.Length)
                return 0;

            if (type.SequenceEqual("acTL"u8))
                return length >= 8 ? BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + 8)..]) : 0;

            offset += 12 + (int)length;
        }

        return 0;
    }

    /// <summary>
    /// Returns whether a WebP image is animated (https://developers.google.com/speed/webp/docs/riff_container#extended_file_format):
    /// the animation flag of its <c>VP8X</c> chunk is set and it has several <c>ANMF</c> chunks.
    /// </summary>
    private static bool IsAnimatedWebP(ReadOnlySpan<byte> bytes)
    {
        var offset = 12;
        var frames = 0;
        while (offset + 8 <= bytes.Length)
        {
            var type = bytes.Slice(offset, 4);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
            if (offset == 12)
            {
                if (!type.SequenceEqual("VP8X"u8) || length < 1 || offset + 9 > bytes.Length || (bytes[offset + 8] & 0x02) == 0)
                    return false;
            }
            else if (type.SequenceEqual("ANMF"u8) && ++frames >= 2)
            {
                return true;
            }

            // A chunk that extends past the end of the bytes is the last one (and the offset does not overflow)
            if (length >= (uint)(bytes.Length - offset - 8))
                break;

            offset += 8 + (int)length + (int)(length & 1);
        }

        return false;
    }

    /// <summary>
    /// Returns whether an image is an AVIF image sequence (https://aomediacodec.github.io/av1-avif/#image-sequence-brand): the
    /// major brand or a compatible brand of its <c>ftyp</c> box (the first box of the file) is <c>avis</c>.
    /// </summary>
    private static bool IsAvifSequence(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 16 || !bytes[4..].StartsWith("ftyp"u8))
            return false;

        var size = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if (size < 16 || size > bytes.Length)
            return false;

        // The major brand, the minor version, then the compatible brands
        var box = bytes[..(int)size];
        if (box.Slice(8, 4).SequenceEqual("avis"u8))
            return true;

        for (var offset = 16; offset + 4 <= box.Length; offset += 4)
        {
            if (box.Slice(offset, 4).SequenceEqual("avis"u8))
                return true;
        }

        return false;
    }

    /// <summary>The repetition count of a GIF image (https://www.w3.org/Graphics/GIF/spec-gif89a.txt, the NETSCAPE2.0 looping extension).</summary>
    private static int GetGifRepetitionCount(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 13)
            return 0;

        // The header, the logical screen descriptor and the global color table
        var offset = 13;
        if ((bytes[10] & 0x80) != 0)
        {
            offset += 3 * (1 << ((bytes[10] & 0x07) + 1));
        }

        while (offset < bytes.Length)
        {
            switch (bytes[offset])
            {
                case 0x21 when offset + 2 < bytes.Length:
                {
                    // An extension: the application extension NETSCAPE2.0 (or ANIMEXTS1.0) with its loop count sub-block
                    var label = bytes[offset + 1];
                    var position = offset + 2;
                    if (label == 0xFF && position + 12 <= bytes.Length && bytes[position] == 11 && (bytes.Slice(position + 1, 11).SequenceEqual("NETSCAPE2.0"u8) || bytes.Slice(position + 1, 11).SequenceEqual("ANIMEXTS1.0"u8)))
                    {
                        var subBlock = position + 12;
                        if (subBlock + 4 <= bytes.Length && bytes[subBlock] >= 3 && bytes[subBlock + 1] == 1)
                        {
                            var loops = bytes[subBlock + 2] | (bytes[subBlock + 3] << 8);
                            return loops == 0 ? -1 : loops;
                        }
                    }

                    offset = SkipSubBlocks(bytes, position);
                    break;
                }

                case 0x2C when offset + 10 <= bytes.Length:
                {
                    // An image descriptor, its local color table and its data
                    var packed = bytes[offset + 9];
                    offset += 10;
                    if ((packed & 0x80) != 0)
                    {
                        offset += 3 * (1 << ((packed & 0x07) + 1));
                    }

                    offset = SkipSubBlocks(bytes, offset + 1);
                    break;
                }

                default:
                    // The trailer (0x3B), or corrupted data
                    return 0;
            }
        }

        return 0;

        static int SkipSubBlocks(ReadOnlySpan<byte> bytes, int offset)
        {
            while (offset < bytes.Length && bytes[offset] != 0)
            {
                offset += bytes[offset] + 1;
            }

            return offset + 1;
        }
    }

    /// <summary>Whether an orientation swaps the width and the height of the image (a rotation by 90 or 270 degrees).</summary>
    public static bool SwapsAxes(this ExifOrientation orientation) => orientation >= ExifOrientation.LeftTop;

    /// <summary>The signature of the PNG images.</summary>
    internal static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The EXIF data (a TIFF structure) of the APP1 segment that precedes the first start of frame segment of a JPEG image, or empty.</summary>
    private static ReadOnlySpan<byte> GetJpegExif(ReadOnlySpan<byte> bytes)
    {
        var position = 2;
        while (position + 4 <= bytes.Length)
        {
            if (bytes[position] != 0xFF)
                return default;

            var marker = bytes[position + 1];
            if (marker is 0xD8 or 0x01 or 0xFF || (marker >= 0xD0 && marker <= 0xD7))
            {
                position += marker == 0xFF ? 1 : 2;
                continue;
            }

            // The start of frame markers (C0 to CF, except DHT C4, JPG C8 and DAC CC) and the start of scan: the metadata ends
            if ((marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) || marker == 0xDA)
                return default;

            var length = (bytes[position + 2] << 8) | bytes[position + 3];
            if (marker == 0xE1 && length >= 8 && position + 2 + length <= bytes.Length && bytes[(position + 4)..].StartsWith("Exif\0\0"u8))
                return bytes.Slice(position + 10, length - 8);

            position += 2 + length;
        }

        return default;
    }

    /// <summary>The EXIF data (a TIFF structure) of the <c>eXIf</c> chunk that precedes the image data of a PNG image (https://w3c.github.io/png/#eXIf), or empty.</summary>
    private static ReadOnlySpan<byte> GetPngExifChunk(ReadOnlySpan<byte> bytes)
    {
        var offset = PngSignature.Length;
        while (offset + 8 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            var type = bytes.Slice(offset + 4, 4);
            if (type.SequenceEqual("IDAT"u8) || length > int.MaxValue - 12 || offset + 8 + (long)length > bytes.Length)
                return default;

            if (type.SequenceEqual("eXIf"u8))
                return bytes.Slice(offset + 8, (int)length);

            offset += 12 + (int)length;
        }

        return default;
    }

    /// <summary>
    /// The orientation of a PNG image (https://w3c.github.io/png/#eXIf): its <c>eXIf</c> chunk, or the EXIF raw profile of a
    /// <c>tEXt</c>, <c>zTXt</c> or <c>iTXt</c> chunk (<c>Raw profile type exif</c>, written by ImageMagick), before the image
    /// data (a later chunk is ignored, as in the browsers), or 0.
    /// </summary>
    private static int GetPngOrientation(ReadOnlySpan<byte> bytes)
    {
        var inflateBudget = MaxInflatedRawProfileLength;
        var offset = PngSignature.Length;
        while (offset + 8 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            var type = bytes.Slice(offset + 4, 4);
            if (type.SequenceEqual("IDAT"u8) || length > int.MaxValue - 12 || offset + 8 + (long)length > bytes.Length)
                return 0;

            var data = bytes.Slice(offset + 8, (int)length);
            if (type.SequenceEqual("eXIf"u8))
                return GetTiffOrientation(data);

            if ((type.SequenceEqual("tEXt"u8) || type.SequenceEqual("zTXt"u8) || type.SequenceEqual("iTXt"u8)) && GetRawProfileExif(type, data, ref inflateBudget) is { } exif)
            {
                var orientation = GetTiffOrientation(exif.AsSpan().StartsWith("Exif\0\0"u8) ? exif.AsSpan(6) : exif);
                if (orientation != 0)
                    return orientation;
            }

            offset += 12 + (int)length;
        }

        return 0;
    }

    /// <summary>
    /// Returns the EXIF data of a text chunk whose keyword is <c>Raw profile type exif</c> or <c>Raw profile type APP1</c>: the
    /// text is a line feed, the profile name, its length, then the bytes in hexadecimal. A compressed text is ignored when
    /// it does not fit in <paramref name="inflateBudget"/>, the decompressed bytes left for the text chunks of the image.
    /// </summary>
    private static byte[]? GetRawProfileExif(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data, ref int inflateBudget)
    {
        var separator = data.IndexOf((byte)0);
        if (separator < 0)
            return null;

        var keyword = data[..separator];
        if (!keyword.SequenceEqual("Raw profile type exif"u8) && !keyword.SequenceEqual("Raw profile type APP1"u8))
            return null;

        byte[] text;
        try
        {
            if (type.SequenceEqual("tEXt"u8))
            {
                text = data[(separator + 1)..].ToArray();
            }
            else if (type.SequenceEqual("zTXt"u8))
            {
                // The compression method (0: zlib), then the compressed text
                if (separator + 2 > data.Length || data[separator + 1] != 0)
                    return null;

                if (Inflate(data[(separator + 2)..], ref inflateBudget) is not { } inflated)
                    return null;

                text = inflated;
            }
            else
            {
                // iTXt: the compression flag and method, the language tag and the translated keyword, then the text
                if (separator + 3 > data.Length)
                    return null;

                var compressed = data[separator + 1] != 0;
                var rest = data[(separator + 3)..];
                for (var i = 0; i < 2; i++)
                {
                    var end = rest.IndexOf((byte)0);
                    if (end < 0)
                        return null;

                    rest = rest[(end + 1)..];
                }

                if (!compressed)
                {
                    text = rest.ToArray();
                }
                else if (Inflate(rest, ref inflateBudget) is { } inflated)
                {
                    text = inflated;
                }
                else
                {
                    return null;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            // The source is in memory: an IOException is the one of ZLibStream for the errors that are not in the compressed
            // data, such as a preset dictionary
            return null;
        }

        // The profile name and the length are on their own lines, then the hexadecimal digits (with line feeds)
        var position = 0;
        var lines = 0;
        while (position < text.Length && lines < 3)
        {
            if (text[position] == (byte)'\n')
            {
                lines++;
            }

            position++;
        }

        var result = new List<byte>(Math.Max(0, (text.Length - position) / 2));
        var high = -1;
        for (; position < text.Length; position++)
        {
            var digit = HexValue(text[position]);
            if (digit < 0)
                continue;

            if (high < 0)
            {
                high = digit;
            }
            else
            {
                result.Add((byte)((high << 4) | digit));
                high = -1;
            }
        }

        return [.. result];

        static int HexValue(byte c) => c switch
        {
            >= (byte)'0' and <= (byte)'9' => c - '0',
            >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
            >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
            _ => -1,
        };
    }

    /// <summary>
    /// Decompresses zlib data, or returns <see langword="null"/> when it is longer than <paramref name="budget"/>, which is
    /// reduced by the length of the decompressed data.
    /// </summary>
    private static byte[]? Inflate(ReadOnlySpan<byte> data, ref int budget)
    {
        using var input = new MemoryStream(data.ToArray());
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        Span<byte> buffer = stackalloc byte[4096];
        int read;
        while ((read = zlib.Read(buffer)) > 0)
        {
            if (read > budget)
            {
                budget = 0;
                return null;
            }

            budget -= read;
            output.Write(buffer[..read]);
        }

        return output.ToArray();
    }

    /// <summary>Returns the orientation tag (0x0112) of the first image file directory of EXIF data (a TIFF structure), or 0.</summary>
    internal static int GetTiffOrientation(ReadOnlySpan<byte> tiff)
    {
        if (!TiffReader.TryCreate(tiff, out var reader) || !reader.TryGetDirectory(out var directory))
            return 0;

        return (int)Math.Min(reader.GetInteger(directory, 0x0112) ?? 0, int.MaxValue);
    }

    /// <summary>Reads the tags of the image file directories of EXIF data (a TIFF structure, https://www.cipa.jp/std/documents/e/DC-008-2012_E.pdf).</summary>
    private readonly ref struct TiffReader
    {
        private readonly ReadOnlySpan<byte> _tiff;
        private readonly bool _littleEndian;

        private TiffReader(ReadOnlySpan<byte> tiff, bool littleEndian)
        {
            _tiff = tiff;
            _littleEndian = littleEndian;
        }

        public static bool TryCreate(ReadOnlySpan<byte> tiff, out TiffReader reader)
        {
            reader = default;
            if (tiff.Length < 8)
                return false;

            var littleEndian = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
            if (!littleEndian && !(tiff[0] == (byte)'M' && tiff[1] == (byte)'M'))
                return false;

            reader = new TiffReader(tiff, littleEndian);
            return true;
        }

        private int ReadUInt16(int offset) => _littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(_tiff[offset..]) : BinaryPrimitives.ReadUInt16BigEndian(_tiff[offset..]);

        private uint ReadUInt32(int offset) => _littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(_tiff[offset..]) : BinaryPrimitives.ReadUInt32BigEndian(_tiff[offset..]);

        /// <summary>Returns the offset of the first image file directory.</summary>
        public bool TryGetDirectory(out int directory) => TryGetDirectory((int)Math.Min(ReadUInt32(4), int.MaxValue), out directory);

        /// <summary>Checks the offset of an image file directory.</summary>
        public bool TryGetDirectory(int offset, out int directory)
        {
            directory = offset;
            return offset >= 8 && offset <= _tiff.Length - 2;
        }

        /// <summary>Returns the offset of the entry of a tag in a directory, or -1.</summary>
        private int FindEntry(int directory, int tag)
        {
            var count = ReadUInt16(directory);
            for (var i = 0; i < count; i++)
            {
                var entry = directory + 2 + (i * 12);
                if (entry + 12 > _tiff.Length)
                    return -1;

                if (ReadUInt16(entry) == tag)
                    return entry;
            }

            return -1;
        }

        /// <summary>Returns the first value of a tag whose type is SHORT (3) or LONG (4), or null.</summary>
        public uint? GetInteger(int directory, int tag)
        {
            var entry = FindEntry(directory, tag);
            if (entry < 0 || ReadUInt32(entry + 4) < 1)
                return null;

            return ReadUInt16(entry + 2) switch
            {
                3 => (uint)ReadUInt16(entry + 8),
                4 => ReadUInt32(entry + 8),
                _ => null,
            };
        }

        /// <summary>Returns the first value of a tag whose type is RATIONAL (5: two LONG values, the numerator and the denominator), or null.</summary>
        public double? GetRational(int directory, int tag)
        {
            var entry = FindEntry(directory, tag);
            if (entry < 0 || ReadUInt16(entry + 2) != 5 || ReadUInt32(entry + 4) < 1)
                return null;

            var offset = ReadUInt32(entry + 8);
            if (offset > _tiff.Length - 8)
                return null;

            var denominator = ReadUInt32((int)offset + 4);
            return denominator == 0 ? null : (double)ReadUInt32((int)offset) / denominator;
        }
    }
}
