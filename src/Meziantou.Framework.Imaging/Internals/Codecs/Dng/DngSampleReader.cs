using System.Buffers.Binary;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Gives the values of the stored samples of a DNG raw image in stage 1 of the pipeline: the strips or tiles are decoded by
/// <see cref="TiffBlockReader"/> (compression and predictors; <see cref="DngStoredSource"/>), and each sample becomes a
/// single-precision value: an integer divided by 65,535 (exact once multiplied back and rounded), or the value of a
/// floating-point sample.
/// </summary>
internal static class DngSampleReader
{
    /// <summary>
    /// Puts the rows and the columns stored in interleaved fields (<c>RowInterleaveFactor</c>, <c>ColumnInterleaveFactor</c>)
    /// back in their order: field f holds the rows f, f + F, f + 2F, ... of the image, and the fields are stored one after
    /// the other, over the whole raw image.
    /// </summary>
    /// <returns>The image, which the caller disposes.</returns>
    public static DngPlanes Deinterleave(DngRowSource stored, DngRawDescriptor raw, ImageCodecContext context)
    {
        var result = DngPlanes.Create(context, stored.Width, stored.Height, stored.Planes);
        try
        {
            var planes = stored.Planes;
            var storedY = 0;
            for (var rowField = 0; rowField < raw.RowInterleaveFactor; rowField++)
            {
                for (var y = rowField; y < stored.Height; y += raw.RowInterleaveFactor)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    ReadOnlySpan<float> source = stored.GetRows(storedY, storedY + 1).GetRow(storedY);
                    storedY++;
                    var destination = result.GetRow(y);
                    for (var columnField = 0; columnField < raw.ColumnInterleaveFactor; columnField++)
                    {
                        for (var x = columnField; x < stored.Width; x += raw.ColumnInterleaveFactor)
                        {
                            source[..planes].CopyTo(destination[(x * planes)..]);
                            source = source[planes..];
                        }
                    }
                }
            }

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Reads a row of blocks of a raw image compressed with JPEG XL (DNG 1.7): each block is a JPEG XL codestream or file of the
    /// size of the block, decoded by the JPEG XL decoder of the library; integer samples coded with fewer than 16 bits are
    /// given back at their own precision.
    /// </summary>
    public static void ReadJpegXlBlocks(RandomAccessSource source, TiffPage page, int blockRow, DngPlanes image, ImageCodecContext context)
    {
        var samples = page.SamplesPerPixel;
        var options = new ImageDecodeOptions { Configuration = context.Configuration };
        var pixelFormat = page.IsFloatingPoint ? PixelFormat.RgbaFloat : PixelFormat.Rgba64;
        for (var blockColumn = 0; blockColumn < page.BlocksAcross; blockColumn++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var index = (blockRow * page.BlocksAcross) + blockColumn;
            var offset = page.BlockOffsets[index];
            var length = page.BlockByteCounts[index];
            if (length == 0 || offset > (ulong)source.Length || (ulong)source.Length - offset < length)
                throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG XL block {index} of the raw image of the DNG file is outside the input."));

            using var bytes = source.ReadToBuffer((long)offset, (long)length);
            var embedded = context.ForEmbeddedDatastream();
            var top = blockRow * page.BlockHeight;
            var left = blockColumn * page.BlockWidth;
            var rows = Math.Min(page.BlockHeight, page.Size.Height - top);
            var columns = Math.Min(page.BlockWidth, page.Size.Width - left);
            int bits;
            Image decoded;
            try
            {
                using (var identify = JpegXlCodec.Instance.CreateIdentifyParser(ImageIdentifyMode.Header, embedded))
                {
                    var info = ImageInputPump.Run(bytes.Span, identify, embedded);
                    bits = info.BitsPerComponent;

                    // A block that is not of the size of the block is not decoded
                    CheckJpegXlBlockSize(page, index, info.Width, info.Height, columns, rows);
                }

                using var parser = JpegXlCodec.Instance.CreateDecodeParser(ImageDecodeRequest.Create(options, pixelFormat), embedded);
                decoded = ImageInputPump.Run(bytes.Span, parser, embedded);
            }
            catch (InvalidImageContentException exception) when (exception.Format == ImageFormat.JpegXl)
            {
                throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG XL block {index} of the raw image of the DNG file is malformed: {exception.Message}"), exception);
            }
            catch (UnsupportedImageFeatureException exception) when (exception.Format == ImageFormat.JpegXl)
            {
                throw DngFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The JPEG XL block {index} of the raw image of the DNG file is not supported: {exception.Message}"), exception.Feature ?? "JPEG XL");
            }
            catch (UnknownImageFormatException exception)
            {
                throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG XL block {index} of the raw image of the DNG file is not a JPEG XL codestream."), exception);
            }

            using (decoded)
            {
                CheckJpegXlBlockSize(page, index, decoded.Width, decoded.Height, columns, rows);
                CopyDecodedBlock(decoded, image, left, top, columns, rows, samples, page.IsFloatingPoint, bits);
            }
        }
    }

    private static void CheckJpegXlBlockSize(TiffPage page, int index, int width, int height, int columns, int rows)
    {
        if (width < columns || height < rows || width > page.BlockWidth || height > page.BlockHeight)
            throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG XL block {index} of the raw image of the DNG file is {width}x{height}; the block is {page.BlockWidth}x{page.BlockHeight}."));
    }

    private static void CopyDecodedBlock(Image decoded, DngPlanes image, int left, int top, int columns, int rows, int samples, bool isFloatingPoint, int bits)
    {
        var max = (1 << Math.Clamp(bits, 1, 16)) - 1;
        using var lease = decoded.FrameCore(0).GetStorage().AcquireLease();
        for (var y = 0; y < rows; y++)
        {
            var row = image.GetRow(top + y);
            var source = lease.GetRowBytes(y);
            for (var x = 0; x < columns; x++)
            {
                for (var s = 0; s < samples; s++)
                {
                    float value;
                    if (isFloatingPoint)
                    {
                        // RgbaFloat: four single-precision samples per pixel
                        value = BinaryPrimitives.ReadSingleLittleEndian(source[((x * 16) + (s * 4))..]);
                    }
                    else
                    {
                        // Rgba64: four 16-bit samples per pixel; the decoder scales samples of fewer bits to 16 bits, and
                        // their value is the nearest one at their precision
                        var scaled = BitConverter.IsLittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(source[((x * 8) + (s * 2))..]) : BinaryPrimitives.ReadUInt16BigEndian(source[((x * 8) + (s * 2))..]);
                        value = Normalize(max == 65535 ? scaled : (int)Math.Round(scaled * (double)max / 65535, MidpointRounding.AwayFromZero));
                    }

                    row[((left + x) * samples) + s] = value;
                }
            }
        }
    }

    /// <summary>Expands the first samples of a stored row of a block into values.</summary>
    internal static void Expand(TiffPage page, ReadOnlySpan<byte> stored, Span<float> destination)
    {
        var bits = page.DecodedBitsPerSample;
        var bigEndian = page.IsBigEndian;
        if (page.IsFloatingPoint)
        {
            for (var i = 0; i < destination.Length; i++)
            {
                destination[i] = bits switch
                {
                    16 => (float)BitConverter.UInt16BitsToHalf(bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(stored[(i * 2)..]) : BinaryPrimitives.ReadUInt16LittleEndian(stored[(i * 2)..])),
                    24 => ReadFloat24(stored.Slice(i * 3, 3), bigEndian),
                    _ => bigEndian ? BinaryPrimitives.ReadSingleBigEndian(stored[(i * 4)..]) : BinaryPrimitives.ReadSingleLittleEndian(stored[(i * 4)..]),
                };
            }

            return;
        }

        switch (bits)
        {
            case 8:
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = Normalize(stored[i]);
                }

                break;

            case 16:
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = Normalize(bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(stored[(i * 2)..]) : BinaryPrimitives.ReadUInt16LittleEndian(stored[(i * 2)..]));
                }

                break;

            default:
                // Packed most significant bit first, whatever the byte order of the file (DNG 1.7.1, chapter 3)
                var position = 0;
                var accumulator = 0u;
                var available = 0;
                var mask = (1u << bits) - 1;
                for (var i = 0; i < destination.Length; i++)
                {
                    // At most 14 bits are left of the previous bytes, and at most two bytes are missing
                    while (available < bits)
                    {
                        accumulator = (accumulator << 8) | stored[position++];
                        available += 8;
                    }

                    available -= bits;
                    destination[i] = Normalize((int)((accumulator >> available) & mask));
                }

                break;
        }
    }

    /// <summary>Gets the value of an integer sample in stage 1: the sample divided by 65,535.</summary>
    public static float Normalize(int value) => (float)(value / 65535.0);

    /// <summary>Gets the integer sample of a value of stage 1.</summary>
    public static int Denormalize(float value) => (int)Math.Round(value * 65535.0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Reads a 24-bit floating-point sample (Adobe Photoshop TIFF Technical Note 3): a sign bit, 7 bits of exponent biased
    /// by 63 and 16 bits of mantissa; the exponent 0 is the subnormal numbers, 127 the infinities and the not-a-numbers.
    /// </summary>
    public static float ReadFloat24(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        var bits = bigEndian ? (bytes[0] << 16) | (bytes[1] << 8) | bytes[2] : (bytes[2] << 16) | (bytes[1] << 8) | bytes[0];
        var sign = (bits >> 23) & 1;
        var exponent = (bits >> 16) & 0x7F;
        var mantissa = bits & 0xFFFF;
        float value;
        if (exponent == 0)
        {
            value = mantissa == 0 ? 0 : (float)(mantissa * Math.Pow(2, -62 - 16));
        }
        else if (exponent == 0x7F)
        {
            value = mantissa == 0 ? float.PositiveInfinity : float.NaN;
        }
        else
        {
            value = (float)((1 + (mantissa / 65536.0)) * Math.Pow(2, exponent - 63));
        }

        return sign == 0 ? value : -value;
    }
}
