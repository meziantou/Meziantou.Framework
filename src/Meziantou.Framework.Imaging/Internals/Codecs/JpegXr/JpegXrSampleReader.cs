using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Turns rows of pixels into the samples that a JPEG XR codestream encodes: the inverse of <see cref="JpegXrRowReader"/>, with
/// the subtraction of the bias, the color transform, and the subsampling of the chroma.
/// </summary>
/// <remarks>
/// The specification does not define the subsampling filter: this is the one of jxrlib (<c>downsampleUV</c> of
/// <c>image/encode/strenc.c</c>, BSD 2-Clause, see THIRD-PARTY-NOTICES.md), a binomial filter of 5 samples centered on the
/// samples that are kept.
/// </remarks>
internal sealed class JpegXrSampleReader : IDisposable
{
    /// <summary>The number of rows of chroma around a row of macroblocks that the vertical filter reads: 2 above and 1 below.</summary>
    private const int ChromaRows = JpegXrFormat.MacroblockSize + 3;

    private readonly JpegXrCodestreamHeader _header;
    private readonly PixelFormat _pixelFormat;
    private readonly int _firstComponent;
    private readonly int _componentCount;
    private readonly int _width;
    private readonly int _height;
    private readonly int _paddedWidth;
    private readonly int _shift;
    private readonly bool _isSubsampled;

    // The components of a row, then the halved chroma rows of the two chroma components
    private readonly PooledBuffer _buffer;

    /// <summary>Creates a reader.</summary>
    /// <param name="header">The header of the codestream.</param>
    /// <param name="pixelFormat">The pixel format of the rows.</param>
    /// <param name="isAlpha">Whether the codestream encodes the alpha channel of the pixels instead of their colors.</param>
    /// <param name="scope">The scope of the buffers.</param>
    public JpegXrSampleReader(JpegXrCodestreamHeader header, PixelFormat pixelFormat, bool isAlpha, AllocationScope scope)
    {
        _header = header;
        _pixelFormat = pixelFormat;
        _firstComponent = isAlpha ? 3 : 0;
        _componentCount = header.Plane.ComponentCount;
        _width = (int)header.Width;
        _height = (int)header.Height;
        _paddedWidth = checked(header.MacroblockColumns * JpegXrFormat.MacroblockSize);
        _shift = header.Plane.IsScaled ? 3 : 0;
        _isSubsampled = header.Plane.IsSubsampled;
        _buffer = scope.Rent(checked(((_paddedWidth * _componentCount) + (_isSubsampled ? _paddedWidth * ChromaRows : 0)) * sizeof(int)), AllocationKind.Temporary);
    }

    public void Dispose() => _buffer.Dispose();

    /// <summary>Gives the samples of a row of macroblocks to an encoder.</summary>
    /// <param name="lease">The pixels.</param>
    /// <param name="macroblockRow">The index of the row of macroblocks.</param>
    /// <param name="encoder">The encoder.</param>
    public void Read(in PixelLease lease, int macroblockRow, JpegXrCodestreamEncoder encoder)
    {
        var start = macroblockRow * JpegXrFormat.MacroblockSize;
        var isHalvedVertically = _header.Plane.ColorFormat == JpegXrInternalColorFormat.Yuv420;
        for (var row = isHalvedVertically ? -2 : 0; row < (isHalvedVertically ? JpegXrFormat.MacroblockSize + 1 : JpegXrFormat.MacroblockSize); row++)
        {
            // The first rows are mirrored, and the last one is repeated
            var values = ReadRow(lease.GetRowBytes(Math.Min(Math.Abs(start + row), _height - 1)));
            var isInside = row is >= 0 and < JpegXrFormat.MacroblockSize;
            if (isInside)
            {
                values[.._paddedWidth].CopyTo(encoder.GetComponent(0).GetRow(row));
            }

            for (var component = 1; component < _componentCount; component++)
            {
                var source = values.Slice(component * _paddedWidth, _paddedWidth);
                if (!_isSubsampled)
                {
                    source.CopyTo(encoder.GetComponent(component).GetRow(row));
                }
                else
                {
                    HalveRow(source, isHalvedVertically ? GetChromaRow(component, row) : encoder.GetComponent(component).GetRow(row));
                }
            }
        }

        if (!isHalvedVertically)
            return;

        for (var component = 1; component < _componentCount; component++)
        {
            for (var row = 0; row < JpegXrFormat.MacroblockSize / 2; row++)
            {
                var destination = encoder.GetComponent(component).GetRow(row);
                var r0 = GetChromaRow(component, (row * 2) - 2);
                var r1 = GetChromaRow(component, (row * 2) - 1);
                var r2 = GetChromaRow(component, row * 2);
                var r3 = GetChromaRow(component, (row * 2) + 1);
                var r4 = GetChromaRow(component, (row * 2) + 2);
                for (var x = 0; x < destination.Length; x++)
                {
                    destination[x] = Filter(r0[x], r1[x], r2[x], r3[x], r4[x]);
                }
            }
        }
    }

    private Span<int> GetChromaRow(int component, int row)
    {
        var width = _paddedWidth / 2;
        return JpegXrFormat.AsInt32(_buffer).Slice((_paddedWidth * _componentCount) + ((((component - 1) * ChromaRows) + row + 2) * width), width);
    }

    private static int Filter(int a, int b, int c, int d, int e) => (((b + c + d) << 2) + (c << 1) + a + e + 8) >> 4;

    private static void HalveRow(ReadOnlySpan<int> source, Span<int> destination)
    {
        var last = source.Length - 1;
        for (var i = 0; i < destination.Length; i++)
        {
            var x = i * 2;
            destination[i] = Filter(source[Math.Abs(x - 2)], source[Math.Abs(x - 1)], source[x], source[x + 1], source[Math.Min(x + 2, last)]);
        }
    }

    /// <summary>Gets the components of a row, one after the other; the last sample is repeated up to the end of the last macroblock.</summary>
    private Span<int> ReadRow(ReadOnlySpan<byte> row)
    {
        var values = JpegXrFormat.AsInt32(_buffer)[..(_paddedWidth * _componentCount)];
        for (var component = 0; component < _componentCount; component++)
        {
            ReadComponent(row, _firstComponent + component, values.Slice(component * _paddedWidth, _width));
        }

        if (_header.ColorFormat != JpegXrOutputColorFormat.Gray)
        {
            ConvertColors(values);
        }

        for (var component = 0; component < _componentCount; component++)
        {
            var samples = values.Slice(component * _paddedWidth, _paddedWidth);
            samples[_width..].Fill(samples[_width - 1]);
        }

        return values;
    }

    private void ReadComponent(ReadOnlySpan<byte> row, int component, Span<int> destination)
    {
        var stride = PixelFormats.GetBytesPerPixel(_pixelFormat);
        switch (_header.BitDepth)
        {
            case JpegXrBitDepth.UInt8:
            {
                var bias = GetBias(component);
                var offset = _pixelFormat == PixelFormat.Bgra32 && component != 3 ? 2 - component : component;
                offset = stride == 1 ? 0 : offset;
                for (var x = 0; x < destination.Length; x++)
                {
                    destination[x] = (row[(x * stride) + offset] - bias) << _shift;
                }

                break;
            }

            case JpegXrBitDepth.UInt16:
            {
                var bias = GetBias(component);
                var words = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
                stride /= sizeof(ushort);
                for (var x = 0; x < destination.Length; x++)
                {
                    destination[x] = (words[(x * stride) + component] - bias) << _shift;
                }

                break;
            }

            case JpegXrBitDepth.Half:
            {
                var words = unsafe(MemoryMarshal.Cast<byte, short>(row));
                stride /= sizeof(ushort);
                for (var x = 0; x < destination.Length; x++)
                {
                    // The sign and the magnitude become a number
                    int value = words[(x * stride) + component];
                    var sign = value >> 31;
                    destination[x] = (((value & 0x7FFF) ^ sign) - sign) << _shift;
                }

                break;
            }

            default:
            {
                var singles = unsafe(MemoryMarshal.Cast<byte, float>(row));
                stride /= sizeof(float);
                for (var x = 0; x < destination.Length; x++)
                {
                    destination[x] = GetNumber(singles[(x * stride) + component], _header.Plane.MantissaLength, _header.Plane.ExponentBias) << _shift;
                }

                break;
            }
        }
    }

    private int GetBias(int component)
    {
        var bias = _header.BitDepth == JpegXrBitDepth.UInt8 ? 1 << 7 : 1 << 15;
        if (_header.ColorFormat != JpegXrOutputColorFormat.Cmyk)
            return bias;

        return component == 3 ? -(bias >> 1) : bias >> 1;
    }

    private void ConvertColors(Span<int> values)
    {
        var c0 = values[.._width];
        var c1 = values.Slice(_paddedWidth, _width);
        var c2 = values.Slice(_paddedWidth * 2, _width);
        if (_header.ColorFormat == JpegXrOutputColorFormat.Rgb)
        {
            for (var x = 0; x < c0.Length; x++)
            {
                var (red, green) = (c0[x], c1[x]);
                var v = c2[x] - red;
                var t = red - green + ((v + 1) >> 1);
                c0[x] = green + (t >> 1);
                c1[x] = -t;
                c2[x] = v;
            }

            return;
        }

        var c3 = values.Slice(_paddedWidth * 3, _width);
        for (var x = 0; x < c0.Length; x++)
        {
            var (cyan, magenta, black) = (c0[x], c1[x], c3[x]);
            var v = cyan - c2[x];
            var u = cyan - magenta - (v >> 1);
            var y = black - magenta - (u >> 1);
            c0[x] = y;
            c1[x] = u;
            c2[x] = v;
            c3[x] = black - (y >> 1);
        }
    }

    /// <summary>
    /// Rounds a single-precision number to one with a shorter mantissa and another exponent bias, whose bits make a number:
    /// the inverse of <see cref="JpegXrRowReader.GetSingleBits"/>.
    /// </summary>
    /// <remarks>Ported from <c>float2pixel</c> of <c>image/encode/strenc.c</c> of jxrlib (BSD 2-Clause, see THIRD-PARTY-NOTICES.md).</remarks>
    public static int GetNumber(float value, int mantissaLength, int exponentBias)
    {
        const int HiddenBit = 1 << 23;
        var bits = BitConverter.SingleToInt32Bits(value);
        var exponent = (bits >> 23) & 0xFF;
        var mantissa = bits & (HiddenBit - 1);
        if (exponent == 0)
        {
            exponent = 1;
        }
        else
        {
            mantissa |= HiddenBit;
        }

        exponent += exponentBias - 127;
        if (exponent < 1)
        {
            mantissa = exponent <= -24 ? 0 : mantissa >> (1 - exponent);
            exponent = 1;
        }

        // A number without its hidden bit has the exponent 0; rounding can give it back, or go to the next exponent. The
        // largest numbers are not rounded to infinity
        var magnitude = ((exponent - 1) << mantissaLength) + ((mantissa + (1 << (22 - mantissaLength))) >> (23 - mantissaLength));
        magnitude = Math.Min(magnitude, ((128 + exponentBias) << mantissaLength) - 1);
        return bits < 0 ? -magnitude : magnitude;
    }
}
