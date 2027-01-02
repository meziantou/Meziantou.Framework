using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Gives the rows of pixels of a JPEG XR file, from top to bottom: the upsampling of the chroma, the inverse color transform
/// and the conversion to the type of the samples (ITU-T T.832 clause 9.10).
/// </summary>
/// <remarks>
/// The specification does not define the upsampling filter: this is the one of jxrlib (<c>interpolateUV</c> of
/// <c>image/decode/strdec.c</c>, BSD 2-Clause, see THIRD-PARTY-NOTICES.md), which averages the two nearest samples.
/// </remarks>
internal sealed class JpegXrRowReader : IDisposable
{
    private readonly JpegXrCodestreamHeader _header;
    private readonly JpegXrPlaneHeader _plane;
    private readonly JpegXrCodestreamDecoder _decoder;
    private readonly JpegXrCodestreamHeader? _alphaHeader;
    private readonly JpegXrCodestreamDecoder? _alphaDecoder;
    private readonly JpegXrPixelFormat _format;
    private readonly PixelFormat _pixelFormat;
    private readonly int _width;
    private readonly bool _isExact;
    private readonly bool _isAlphaExact;

    // The samples of the 4 components of a row, and a row of upsampled chroma with the margins
    private readonly PooledBuffer _row;

    public JpegXrRowReader(JpegXrDocument document, JpegXrCodestreamHeader header, JpegXrCodestreamDecoder decoder, JpegXrCodestreamHeader? alphaHeader, JpegXrCodestreamDecoder? alphaDecoder, AllocationScope scope)
    {
        _header = header;
        _plane = header.Plane;
        _decoder = decoder;
        _alphaHeader = alphaHeader;
        _alphaDecoder = alphaDecoder;
        _format = document.PixelFormat;
        _pixelFormat = document.Output.SourcePixelFormat;
        _width = document.Size.Width;
        _isExact = header.Plane.IsLossless && !header.HasTrimmedFlexbits;
        _isAlphaExact = alphaHeader is null ? header.AlphaPlane is { IsLossless: true } && !header.HasTrimmedFlexbits : alphaHeader.Plane.IsLossless && !alphaHeader.HasTrimmedFlexbits;
        _row = scope.Rent(checked(((_width * 4) + (header.MacroblockColumns * JpegXrFormat.MacroblockSize)) * sizeof(int)), AllocationKind.DecoderState);
    }

    public void Dispose() => _row.Dispose();

    /// <summary>Gets a row.</summary>
    /// <param name="y">The index of the row, not before the one of the last call.</param>
    /// <param name="destination">Receives the pixels, in the layout of <see cref="JpegXrOutput.SourcePixelFormat"/>.</param>
    public void ReadRow(int y, Span<byte> destination)
    {
        var values = JpegXrFormat.AsInt32(_row);
        var c0 = values[.._width];
        var c1 = values.Slice(_width, _width);
        var c2 = values.Slice(_width * 2, _width);
        var c3 = values.Slice(_width * 3, _width);
        var row = y + _header.TopMargin;
        _decoder.MoveTo(row / JpegXrFormat.MacroblockSize);
        row %= JpegXrFormat.MacroblockSize;
        _decoder.GetComponent(0).GetRow(row).Slice(_header.LeftMargin, _width).CopyTo(c0);
        var isGray = _format.ColorModel == JpegXrColorModel.Gray;
        if (_plane.ColorFormat == JpegXrInternalColorFormat.Yuvk)
        {
            ReadComponent(1, row, c1);
            ReadComponent(2, row, c2);
            ReadComponent(3, row, c3);
            ConvertInks(c0, c1, c2, c3);
        }
        else if (!isGray)
        {
            ReadColors(y, row, c0, c1, c2);
        }

        if (_header.IsBlueFirst)
        {
            var blue = c0;
            c0 = c2;
            c2 = blue;
        }

        var hasAlpha = _format.HasAlpha;
        if (hasAlpha)
        {
            ReadAlpha(y, row, c3);
        }

        Scale(c0, _plane, 0);
        if (!isGray)
        {
            Scale(c1, _plane, 1);
            Scale(c2, _plane, 2);
        }

        if (hasAlpha)
        {
            Scale(c3, _alphaHeader?.Plane ?? _header.AlphaPlane!, 3);
        }
        else if (_format.ColorModel == JpegXrColorModel.Cmyk)
        {
            Scale(c3, _plane, 3);
        }

        switch (_pixelFormat)
        {
            case PixelFormat.Gray8:
                WriteGray8(c0, destination);
                break;
            case PixelFormat.Gray16:
                WriteGray16(c0, destination);
                break;
            case PixelFormat.GrayHalf:
                for (var x = 0; x < c0.Length; x++)
                {
                    c0[x] = GetHalf(c0[x], _isExact);
                }

                WriteGray16(c0, destination);
                break;
            case PixelFormat.GrayFloat:
                var floats = unsafe(MemoryMarshal.Cast<byte, float>(destination));
                ConvertToSingle(c0, _plane, _isExact);
                for (var x = 0; x < c0.Length; x++)
                {
                    floats[x] = BitConverter.Int32BitsToSingle(c0[x]);
                }

                break;
            case PixelFormat.Rgb24 or PixelFormat.Rgba32 or PixelFormat.Cmyk32:
                WriteBytes(c0, c1, c2, c3, destination);
                break;
            case PixelFormat.Rgb48 or PixelFormat.Rgba64 or PixelFormat.Cmyk64:
                WriteWords(c0, c1, c2, c3, destination);
                break;
            case PixelFormat.RgbaHalf:
                WriteHalves(c0, c1, c2, c3, destination);
                break;
            default:
                WriteSingles(c0, c1, c2, c3, destination);
                break;
        }
    }

    private void ReadComponent(int component, int row, Span<int> destination) => _decoder.GetComponent(component).GetRow(row).Slice(_header.LeftMargin, _width).CopyTo(destination);

    /// <summary>Gets the red, green and blue samples, without their bias (T.832 clause 9.10.4.3).</summary>
    private void ReadColors(int y, int row, Span<int> c0, Span<int> c1, Span<int> c2)
    {
        if (_plane.ColorFormat == JpegXrInternalColorFormat.Gray)
        {
            c0.CopyTo(c1);
            c0.CopyTo(c2);
            return;
        }

        if (_plane.IsSubsampled)
        {
            ReadSubsampled(1, y, row, c1);
            ReadSubsampled(2, y, row, c2);
        }
        else
        {
            ReadComponent(1, row, c1);
            ReadComponent(2, row, c2);
        }

        InvertColors(c0, c1, c2);
    }

    /// <summary>Inverts the color transform in place: the luma and the two chroma samples become the red, green and blue ones.</summary>
    internal static void InvertColors(Span<int> c0, Span<int> c1, Span<int> c2)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; x <= c0.Length - Vector128<int>.Count; x += Vector128<int>.Count)
            {
                var first = c0.Slice(x, Vector128<int>.Count);
                var second = c1.Slice(x, Vector128<int>.Count);
                var third = c2.Slice(x, Vector128<int>.Count);
                var t = -Vector128.Create<int>(second);
                var v = Vector128.Create<int>(third);
                var green = Vector128.Create<int>(first) - (t >> 1);
                var red = t + green - ((v + Vector128<int>.One) >> 1);
                red.CopyTo(first);
                green.CopyTo(second);
                (v + red).CopyTo(third);
            }
        }

        InvertColorsScalar(c0, c1, c2, x);
    }

    /// <summary>The scalar reference of <see cref="InvertColors"/>, from the sample <paramref name="start"/> on.</summary>
    internal static void InvertColorsScalar(Span<int> c0, Span<int> c1, Span<int> c2, int start = 0)
    {
        for (var x = start; x < c0.Length; x++)
        {
            var t = -c1[x];
            var v = c2[x];
            var green = c0[x] - (t >> 1);
            var red = t + green - ((v + 1) >> 1);
            c0[x] = red;
            c1[x] = green;
            c2[x] = v + red;
        }
    }

    private void ReadSubsampled(int component, int y, int row, Span<int> destination)
    {
        var plane = _decoder.GetComponent(component);
        ReadOnlySpan<int> source;
        var line = JpegXrFormat.AsInt32(_row).Slice(_width * 4, plane.Stride * 2);
        if (_plane.ColorFormat == JpegXrInternalColorFormat.Yuv420)
        {
            source = plane.GetRow(row / 2);
            var isLastRow = row == JpegXrFormat.MacroblockSize - 1 && (y + _header.TopMargin) / JpegXrFormat.MacroblockSize == _header.MacroblockRows - 1;
            if ((row & 1) != 0 && !isLastRow)
            {
                var next = plane.GetRow((row / 2) + 1);
                var average = line[plane.Stride..];
                for (var x = 0; x < average.Length; x++)
                {
                    average[x] = (source[x] + next[x] + 1) >> 1;
                }

                source = average;
            }
        }
        else
        {
            source = plane.GetRow(row);
        }

        // The samples before the last written one are read before they are overwritten: the averages are in the second half
        for (var x = 0; x < destination.Length; x++)
        {
            var position = x + _header.LeftMargin;
            var index = position / 2;
            destination[x] = (position & 1) == 0 || index + 1 == source.Length ? source[index] : (source[index] + source[index + 1] + 1) >> 1;
        }
    }

    /// <summary>Gets the amounts of cyan, magenta, yellow and black, without their bias (T.832 clauses 9.10.4.4 and 9.10.4.5).</summary>
    private void ConvertInks(Span<int> c0, Span<int> c1, Span<int> c2, Span<int> c3)
    {
        for (var x = 0; x < c0.Length; x++)
        {
            var (y, u, v, k) = (c0[x], c1[x], c2[x], c3[x]);
            if (_header.ColorFormat == JpegXrOutputColorFormat.CmykDirect)
            {
                (c0[x], c1[x], c2[x], c3[x]) = (u, v, k, y);
                continue;
            }

            var black = k + (y >> 1);
            var magenta = black - y - (u >> 1);
            var cyan = u + magenta + (v >> 1);
            (c0[x], c1[x], c2[x], c3[x]) = (cyan, magenta, cyan - v, black);
        }
    }

    private void ReadAlpha(int y, int row, Span<int> destination)
    {
        if (_alphaDecoder is null)
        {
            _decoder.GetAlpha().GetRow(row).Slice(_header.LeftMargin, _width).CopyTo(destination);
            return;
        }

        row = y + _alphaHeader!.TopMargin;
        _alphaDecoder.MoveTo(row / JpegXrFormat.MacroblockSize);
        _alphaDecoder.GetComponent(0).GetRow(row % JpegXrFormat.MacroblockSize).Slice(_alphaHeader.LeftMargin, _width).CopyTo(destination);
    }

    /// <summary>Adds the bias of the unsigned samples, then removes the bits that the transform added and restores the ones that are not stored (T.832 clauses 9.10.5 to 9.10.7.2).</summary>
    private void Scale(Span<int> values, JpegXrPlaneHeader plane, int component)
    {
        var bitDepth = _header.BitDepth;
        var bias = _header.ColorFormat == JpegXrOutputColorFormat.Rgbe ? 0 : bitDepth switch
        {
            JpegXrBitDepth.Rgb555 => 1 << 4,
            JpegXrBitDepth.Rgb565 => 1 << 5,
            JpegXrBitDepth.UInt8 => 1 << 7,
            JpegXrBitDepth.Rgb101010 => 1 << 9,
            JpegXrBitDepth.UInt16 => (1 << 15) >> plane.ShiftBits,
            _ => 0,
        };
        if (_header.ColorFormat == JpegXrOutputColorFormat.Cmyk)
        {
            bias = component == 3 ? -(bias >> 1) : bias >> 1;
        }

        var shift = plane.IsScaled ? 3 : 0;
        bias <<= shift;
        if (plane.IsScaled)
        {
            bias += bitDepth is JpegXrBitDepth.White1 or JpegXrBitDepth.Black1 or JpegXrBitDepth.UInt16 ? 4 : 3;
        }

        // The red and blue samples of 5 bits are computed with the 6 bits of the green ones
        if (bitDepth == JpegXrBitDepth.Rgb565 && component != 1)
        {
            shift++;
        }

        Scale(values, bias, shift, plane.ShiftBits);
    }

    /// <summary>Adds the bias to each value, then shifts it to the right and to the left.</summary>
    internal static void Scale(Span<int> values, int bias, int rightShift, int leftShift)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var biases = Vector128.Create(bias);
            for (; x <= values.Length - Vector128<int>.Count; x += Vector128<int>.Count)
            {
                var block = values.Slice(x, Vector128<int>.Count);
                (((Vector128.Create<int>(block) + biases) >> rightShift) << leftShift).CopyTo(block);
            }
        }

        ScaleScalar(values[x..], bias, rightShift, leftShift);
    }

    /// <summary>The scalar reference of <see cref="Scale(Span{int}, int, int, int)"/>.</summary>
    internal static void ScaleScalar(Span<int> values, int bias, int rightShift, int leftShift)
    {
        foreach (ref var value in values)
        {
            value = ((value + bias) >> rightShift) << leftShift;
        }
    }

    private void WriteGray8(Span<int> values, Span<byte> destination)
    {
        switch (_header.BitDepth)
        {
            case JpegXrBitDepth.White1:
                for (var x = 0; x < values.Length; x++)
                {
                    destination[x] = values[x] > 0 ? byte.MaxValue : (byte)0;
                }

                break;
            case JpegXrBitDepth.Black1:
                for (var x = 0; x < values.Length; x++)
                {
                    destination[x] = values[x] > 0 ? (byte)0 : byte.MaxValue;
                }

                break;
            default:
                for (var x = 0; x < values.Length; x++)
                {
                    destination[x] = ClampToByte(values[x]);
                }

                break;
        }
    }

    private static void WriteGray16(ReadOnlySpan<int> values, Span<byte> destination)
    {
        var words = unsafe(MemoryMarshal.Cast<byte, ushort>(destination));
        for (var x = 0; x < values.Length; x++)
        {
            words[x] = ClampToWord(values[x]);
        }
    }

    private void WriteBytes(Span<int> c0, Span<int> c1, Span<int> c2, Span<int> c3, Span<byte> destination)
    {
        if (_header.BitDepth is JpegXrBitDepth.Rgb555 or JpegXrBitDepth.Rgb565)
        {
            Expand(c0, 31, 255);
            Expand(c1, _header.BitDepth == JpegXrBitDepth.Rgb565 ? 63 : 31, 255);
            Expand(c2, 31, 255);
        }

        if (_pixelFormat == PixelFormat.Rgb24)
        {
            JpegXlDecoder.WriteRgb24Row(c0, c1, c2, byte.MaxValue, destination);
            return;
        }

        JpegXlDecoder.WriteRgba32Row(c0, c1, c2, c3, byte.MaxValue, byte.MaxValue, destination);
        if (_format.IsPremultiplied)
        {
            for (var x = 0; x < c0.Length; x++)
            {
                var pixel = destination.Slice(x * 4, 4);
                int alpha = pixel[3];
                pixel[0] = (byte)Unpremultiply(pixel[0], alpha, 255);
                pixel[1] = (byte)Unpremultiply(pixel[1], alpha, 255);
                pixel[2] = (byte)Unpremultiply(pixel[2], alpha, 255);
            }
        }
    }

    private void WriteWords(Span<int> c0, Span<int> c1, Span<int> c2, Span<int> c3, Span<byte> destination)
    {
        if (_header.BitDepth == JpegXrBitDepth.Rgb101010)
        {
            Expand(c0, 1023, ushort.MaxValue);
            Expand(c1, 1023, ushort.MaxValue);
            Expand(c2, 1023, ushort.MaxValue);
        }

        var words = unsafe(MemoryMarshal.Cast<byte, ushort>(destination));
        var stride = _pixelFormat == PixelFormat.Rgb48 ? 3 : 4;
        for (var x = 0; x < c0.Length; x++)
        {
            var pixel = words.Slice(x * stride, stride);
            pixel[0] = ClampToWord(c0[x]);
            pixel[1] = ClampToWord(c1[x]);
            pixel[2] = ClampToWord(c2[x]);
            if (stride == 4)
            {
                pixel[3] = ClampToWord(c3[x]);
                if (_format.IsPremultiplied)
                {
                    int alpha = pixel[3];
                    pixel[0] = (ushort)Unpremultiply(pixel[0], alpha, ushort.MaxValue);
                    pixel[1] = (ushort)Unpremultiply(pixel[1], alpha, ushort.MaxValue);
                    pixel[2] = (ushort)Unpremultiply(pixel[2], alpha, ushort.MaxValue);
                }
            }
        }
    }

    private void WriteHalves(ReadOnlySpan<int> c0, ReadOnlySpan<int> c1, ReadOnlySpan<int> c2, ReadOnlySpan<int> c3, Span<byte> destination)
    {
        var words = unsafe(MemoryMarshal.Cast<byte, ushort>(destination));
        for (var x = 0; x < c0.Length; x++)
        {
            var pixel = words.Slice(x * 4, 4);
            pixel[0] = GetHalf(c0[x], _isExact);
            pixel[1] = GetHalf(c1[x], _isExact);
            pixel[2] = GetHalf(c2[x], _isExact);

            // 1.0, without an alpha channel
            pixel[3] = _format.HasAlpha ? GetHalf(c3[x], _isAlphaExact) : (ushort)0x3C00;
        }
    }

    private void WriteSingles(Span<int> c0, Span<int> c1, Span<int> c2, Span<int> c3, Span<byte> destination)
    {
        var values = unsafe(MemoryMarshal.Cast<byte, float>(destination));
        if (_header.ColorFormat == JpegXrOutputColorFormat.Rgbe)
        {
            for (var x = 0; x < c0.Length; x++)
            {
                WriteSharedExponent(c0[x], c1[x], c2[x], values.Slice(x * 4, 4));
            }

            return;
        }

        ConvertToSingle(c0, _plane, _isExact);
        ConvertToSingle(c1, _plane, _isExact);
        ConvertToSingle(c2, _plane, _isExact);
        if (_format.HasAlpha)
        {
            ConvertToSingle(c3, _alphaHeader?.Plane ?? _header.AlphaPlane!, _isAlphaExact);
        }
        else
        {
            c3.Fill(BitConverter.SingleToInt32Bits(1));
        }

        for (var x = 0; x < c0.Length; x++)
        {
            var pixel = values.Slice(x * 4, 4);
            pixel[0] = BitConverter.Int32BitsToSingle(c0[x]);
            pixel[1] = BitConverter.Int32BitsToSingle(c1[x]);
            pixel[2] = BitConverter.Int32BitsToSingle(c2[x]);
            pixel[3] = BitConverter.Int32BitsToSingle(c3[x]);
        }

        if (_format.IsPremultiplied)
        {
            ExrDecoder.Unpremultiply(destination, _width);
        }
    }

    /// <summary>Replaces the samples with the bits of their single-precision values.</summary>
    private void ConvertToSingle(Span<int> values, JpegXrPlaneHeader plane, bool isExact)
    {
        switch (_header.BitDepth)
        {
            case JpegXrBitDepth.Fixed16:
                foreach (ref var value in values)
                {
                    value = BitConverter.SingleToInt32Bits(Math.Clamp(value, short.MinValue, short.MaxValue) / 8192f);
                }

                break;
            case JpegXrBitDepth.Fixed32:
                foreach (ref var value in values)
                {
                    value = BitConverter.SingleToInt32Bits(value / 16777216f);
                }

                break;
            default:
                foreach (ref var value in values)
                {
                    value = GetSingleBits(value, plane.MantissaLength, plane.ExponentBias, isExact);
                }

                break;
        }
    }

    /// <summary>Gets the bits of a half-precision number from its sign and magnitude (T.832 clause 9.10.7.3).</summary>
    /// <param name="value">The sign and the magnitude.</param>
    /// <param name="isExact">
    /// Whether the sample is the one of the source, which can be infinite or not a number. The error of a lossy sample next to
    /// the largest number would make it one too, so it is limited to this number, which the specification does not ask for.
    /// </param>
    private static ushort GetHalf(int value, bool isExact)
    {
        var max = isExact ? 0x7FFF : 0x7BFF;
        return value < 0 ? (ushort)(0x8000 | Math.Min(-(long)value, max)) : (ushort)Math.Min(value, max);
    }

    /// <summary>Gets the bits of a single-precision number from a number with a shorter mantissa and another exponent bias (T.832 clause 9.10.7.3).</summary>
    /// <param name="value">The number.</param>
    /// <param name="mantissaLength">The number of bits of its mantissa.</param>
    /// <param name="exponentBias">The bias of its exponent.</param>
    /// <param name="isExact">Whether a number out of range is infinite, instead of the largest number as in <see cref="GetHalf"/>.</param>
    public static int GetSingleBits(int value, int mantissaLength, int exponentBias, bool isExact)
    {
        var sign = value & int.MinValue;
        var magnitude = (uint)JpegXrTransform.Magnitude(value);
        var hiddenBit = 1 << mantissaLength;
        var exponent = (int)(magnitude >> mantissaLength);
        var mantissa = (int)(magnitude & (uint)(hiddenBit - 1));
        if (exponent == 0)
        {
            exponent = 1;
        }
        else
        {
            mantissa |= hiddenBit;
        }

        exponent += 127 - exponentBias;
        while (mantissa < hiddenBit && exponent > 1 && mantissa > 0)
        {
            exponent--;
            mantissa <<= 1;
        }

        if (mantissa < hiddenBit)
        {
            exponent = 0;
        }
        else
        {
            mantissa ^= hiddenBit;
        }

        // The exponent can be out of range: the number is then infinite or the largest one, or zero
        if (exponent >= 255)
            return sign | (isExact ? 0x7F800000 : 0x7F7FFFFF);

        return exponent < 0 ? sign : sign | (exponent << 23) | (mantissa << (23 - mantissaLength));
    }

    /// <summary>Writes a pixel whose components share their exponent (RGBE, T.832 clause 9.10.7.4).</summary>
    private static void WriteSharedExponent(int red, int green, int blue, Span<float> pixel)
    {
        var (redMantissa, redExponent) = Split(red);
        var (greenMantissa, greenExponent) = Split(green);
        var (blueMantissa, blueExponent) = Split(blue);
        var exponent = Math.Max(redExponent, Math.Max(greenExponent, blueExponent));
        var scale = MathF.ScaleB(1, exponent - 136);
        pixel[0] = Align(redMantissa, exponent - redExponent) * scale;
        pixel[1] = Align(greenMantissa, exponent - greenExponent) * scale;
        pixel[2] = Align(blueMantissa, exponent - blueExponent) * scale;
        pixel[3] = 1;

        static (int Mantissa, int Exponent) Split(int value) => value switch
        {
            <= 0 => (0, 0),
            < 256 => (value, 1),
            _ => ((value & 0x7F) | 0x80, Math.Min(value >> 7, 255)),
        };

        static int Align(int mantissa, int shift) => shift == 0 ? mantissa : ((2 * mantissa) + 1) >> Math.Min(shift + 1, 31);
    }

    private static void Expand(Span<int> values, int max, int target)
    {
        foreach (ref var value in values)
        {
            value = ((Math.Clamp(value, 0, max) * target) + (max / 2)) / max;
        }
    }

    private static int Unpremultiply(int value, int alpha, int max) => alpha == 0 ? 0 : (int)Math.Min(max, (((long)value * max) + (alpha / 2)) / alpha);

    private static byte ClampToByte(int value) => (byte)Math.Clamp(value, 0, byte.MaxValue);

    private static ushort ClampToWord(int value) => (ushort)Math.Clamp(value, 0, ushort.MaxValue);
}
