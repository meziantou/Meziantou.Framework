using System.Buffers.Binary;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// The conversions between the texels of the uncompressed color formats and their values
/// (https://gpuweb.github.io/gpuweb/#texel-formats): floats for the float, normalized and packed formats (linear for the
/// sRGB formats), exact integers for the integer formats. The missing components read as 0, and the missing alpha as 1.
/// </summary>
internal static class GpuTexelCodec
{
    /// <summary>Writes a value in a texel of an uncompressed color format.</summary>
    public static void Encode(GpuTextureFormat format, ReadOnlySpan<double> value, Span<byte> destination)
    {
        switch (format)
        {
            case GpuTextureFormat.R8unorm:
            case GpuTextureFormat.Rg8unorm:
            case GpuTextureFormat.Rgba8unorm:
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = (byte)ToUnorm(value[i], 255);
                }

                break;

            case GpuTextureFormat.Rgba8unormSrgb:
                for (var i = 0; i < 4; i++)
                {
                    destination[i] = (byte)ToUnorm(i < 3 ? LinearToSrgb(value[i]) : value[i], 255);
                }

                break;

            case GpuTextureFormat.Bgra8unorm:
            case GpuTextureFormat.Bgra8unormSrgb:
            {
                var srgb = format == GpuTextureFormat.Bgra8unormSrgb;
                destination[0] = (byte)ToUnorm(srgb ? LinearToSrgb(value[2]) : value[2], 255);
                destination[1] = (byte)ToUnorm(srgb ? LinearToSrgb(value[1]) : value[1], 255);
                destination[2] = (byte)ToUnorm(srgb ? LinearToSrgb(value[0]) : value[0], 255);
                destination[3] = (byte)ToUnorm(value[3], 255);
                break;
            }

            case GpuTextureFormat.R8snorm:
            case GpuTextureFormat.Rg8snorm:
            case GpuTextureFormat.Rgba8snorm:
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = (byte)(sbyte)ToSnorm(value[i], 127);
                }

                break;

            case GpuTextureFormat.R8uint:
            case GpuTextureFormat.Rg8uint:
            case GpuTextureFormat.Rgba8uint:
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = (byte)ToInteger(value[i], 0, byte.MaxValue);
                }

                break;

            case GpuTextureFormat.R8sint:
            case GpuTextureFormat.Rg8sint:
            case GpuTextureFormat.Rgba8sint:
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = (byte)(sbyte)ToInteger(value[i], sbyte.MinValue, sbyte.MaxValue);
                }

                break;

            case GpuTextureFormat.R16unorm:
            case GpuTextureFormat.Rg16unorm:
            case GpuTextureFormat.Rgba16unorm:
                for (var i = 0; i < destination.Length / 2; i++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(destination[(i * 2)..], (ushort)ToUnorm(value[i], ushort.MaxValue));
                }

                break;

            case GpuTextureFormat.R16snorm:
            case GpuTextureFormat.Rg16snorm:
            case GpuTextureFormat.Rgba16snorm:
                for (var i = 0; i < destination.Length / 2; i++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(destination[(i * 2)..], (short)ToSnorm(value[i], short.MaxValue));
                }

                break;

            case GpuTextureFormat.R16uint:
            case GpuTextureFormat.Rg16uint:
            case GpuTextureFormat.Rgba16uint:
                for (var i = 0; i < destination.Length / 2; i++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(destination[(i * 2)..], (ushort)ToInteger(value[i], 0, ushort.MaxValue));
                }

                break;

            case GpuTextureFormat.R16sint:
            case GpuTextureFormat.Rg16sint:
            case GpuTextureFormat.Rgba16sint:
                for (var i = 0; i < destination.Length / 2; i++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(destination[(i * 2)..], (short)ToInteger(value[i], short.MinValue, short.MaxValue));
                }

                break;

            case GpuTextureFormat.R16float:
            case GpuTextureFormat.Rg16float:
            case GpuTextureFormat.Rgba16float:
                for (var i = 0; i < destination.Length / 2; i++)
                {
                    BinaryPrimitives.WriteHalfLittleEndian(destination[(i * 2)..], (Half)value[i]);
                }

                break;

            case GpuTextureFormat.R32uint:
            case GpuTextureFormat.Rg32uint:
            case GpuTextureFormat.Rgba32uint:
                for (var i = 0; i < destination.Length / 4; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(destination[(i * 4)..], (uint)ToInteger(value[i], 0, uint.MaxValue));
                }

                break;

            case GpuTextureFormat.R32sint:
            case GpuTextureFormat.Rg32sint:
            case GpuTextureFormat.Rgba32sint:
                for (var i = 0; i < destination.Length / 4; i++)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(destination[(i * 4)..], (int)ToInteger(value[i], int.MinValue, int.MaxValue));
                }

                break;

            case GpuTextureFormat.R32float:
            case GpuTextureFormat.Rg32float:
            case GpuTextureFormat.Rgba32float:
                for (var i = 0; i < destination.Length / 4; i++)
                {
                    BinaryPrimitives.WriteSingleLittleEndian(destination[(i * 4)..], (float)value[i]);
                }

                break;

            case GpuTextureFormat.Rgb10a2unorm:
                BinaryPrimitives.WriteUInt32LittleEndian(destination, (uint)ToUnorm(value[0], 1023) | ((uint)ToUnorm(value[1], 1023) << 10) | ((uint)ToUnorm(value[2], 1023) << 20) | ((uint)ToUnorm(value[3], 3) << 30));
                break;

            case GpuTextureFormat.Rgb10a2uint:
                BinaryPrimitives.WriteUInt32LittleEndian(destination, (uint)ToInteger(value[0], 0, 1023) | ((uint)ToInteger(value[1], 0, 1023) << 10) | ((uint)ToInteger(value[2], 0, 1023) << 20) | ((uint)ToInteger(value[3], 0, 3) << 30));
                break;

            case GpuTextureFormat.Rg11b10ufloat:
                BinaryPrimitives.WriteUInt32LittleEndian(destination, ToSmallFloat(value[0], 6) | (ToSmallFloat(value[1], 6) << 11) | (ToSmallFloat(value[2], 5) << 22));
                break;

            case GpuTextureFormat.Rgb9e5ufloat:
                BinaryPrimitives.WriteUInt32LittleEndian(destination, ToRgb9e5(value[0], value[1], value[2]));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "The format is not an uncompressed color format.");
        }
    }

    /// <summary>Reads the value of a texel of an uncompressed color format: 4 components.</summary>
    public static void Decode(GpuTextureFormat format, ReadOnlySpan<byte> source, Span<double> value)
    {
        value[0] = 0;
        value[1] = 0;
        value[2] = 0;
        value[3] = 1;
        switch (format)
        {
            case GpuTextureFormat.R8unorm:
            case GpuTextureFormat.Rg8unorm:
            case GpuTextureFormat.Rgba8unorm:
                for (var i = 0; i < source.Length; i++)
                {
                    value[i] = source[i] / 255.0;
                }

                break;

            case GpuTextureFormat.Rgba8unormSrgb:
                for (var i = 0; i < 4; i++)
                {
                    value[i] = i < 3 ? SrgbToLinear(source[i]) : source[i] / 255.0;
                }

                break;

            case GpuTextureFormat.Bgra8unorm:
            case GpuTextureFormat.Bgra8unormSrgb:
            {
                var srgb = format == GpuTextureFormat.Bgra8unormSrgb;
                value[0] = srgb ? SrgbToLinear(source[2]) : source[2] / 255.0;
                value[1] = srgb ? SrgbToLinear(source[1]) : source[1] / 255.0;
                value[2] = srgb ? SrgbToLinear(source[0]) : source[0] / 255.0;
                value[3] = source[3] / 255.0;
                break;
            }

            case GpuTextureFormat.R8snorm:
            case GpuTextureFormat.Rg8snorm:
            case GpuTextureFormat.Rgba8snorm:
                for (var i = 0; i < source.Length; i++)
                {
                    value[i] = Math.Max(-1, (sbyte)source[i] / 127.0);
                }

                break;

            case GpuTextureFormat.R8uint:
            case GpuTextureFormat.Rg8uint:
            case GpuTextureFormat.Rgba8uint:
                for (var i = 0; i < source.Length; i++)
                {
                    value[i] = source[i];
                }

                break;

            case GpuTextureFormat.R8sint:
            case GpuTextureFormat.Rg8sint:
            case GpuTextureFormat.Rgba8sint:
                for (var i = 0; i < source.Length; i++)
                {
                    value[i] = (sbyte)source[i];
                }

                break;

            case GpuTextureFormat.R16unorm:
            case GpuTextureFormat.Rg16unorm:
            case GpuTextureFormat.Rgba16unorm:
                for (var i = 0; i < source.Length / 2; i++)
                {
                    value[i] = BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]) / 65535.0;
                }

                break;

            case GpuTextureFormat.R16snorm:
            case GpuTextureFormat.Rg16snorm:
            case GpuTextureFormat.Rgba16snorm:
                for (var i = 0; i < source.Length / 2; i++)
                {
                    value[i] = Math.Max(-1, BinaryPrimitives.ReadInt16LittleEndian(source[(i * 2)..]) / 32767.0);
                }

                break;

            case GpuTextureFormat.R16uint:
            case GpuTextureFormat.Rg16uint:
            case GpuTextureFormat.Rgba16uint:
                for (var i = 0; i < source.Length / 2; i++)
                {
                    value[i] = BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]);
                }

                break;

            case GpuTextureFormat.R16sint:
            case GpuTextureFormat.Rg16sint:
            case GpuTextureFormat.Rgba16sint:
                for (var i = 0; i < source.Length / 2; i++)
                {
                    value[i] = BinaryPrimitives.ReadInt16LittleEndian(source[(i * 2)..]);
                }

                break;

            case GpuTextureFormat.R16float:
            case GpuTextureFormat.Rg16float:
            case GpuTextureFormat.Rgba16float:
                for (var i = 0; i < source.Length / 2; i++)
                {
                    value[i] = (double)BinaryPrimitives.ReadHalfLittleEndian(source[(i * 2)..]);
                }

                break;

            case GpuTextureFormat.R32uint:
            case GpuTextureFormat.Rg32uint:
            case GpuTextureFormat.Rgba32uint:
                for (var i = 0; i < source.Length / 4; i++)
                {
                    value[i] = BinaryPrimitives.ReadUInt32LittleEndian(source[(i * 4)..]);
                }

                break;

            case GpuTextureFormat.R32sint:
            case GpuTextureFormat.Rg32sint:
            case GpuTextureFormat.Rgba32sint:
                for (var i = 0; i < source.Length / 4; i++)
                {
                    value[i] = BinaryPrimitives.ReadInt32LittleEndian(source[(i * 4)..]);
                }

                break;

            case GpuTextureFormat.R32float:
            case GpuTextureFormat.Rg32float:
            case GpuTextureFormat.Rgba32float:
                for (var i = 0; i < source.Length / 4; i++)
                {
                    value[i] = BinaryPrimitives.ReadSingleLittleEndian(source[(i * 4)..]);
                }

                break;

            case GpuTextureFormat.Rgb10a2unorm:
            {
                var packed = BinaryPrimitives.ReadUInt32LittleEndian(source);
                value[0] = (packed & 0x3FF) / 1023.0;
                value[1] = ((packed >> 10) & 0x3FF) / 1023.0;
                value[2] = ((packed >> 20) & 0x3FF) / 1023.0;
                value[3] = (packed >> 30) / 3.0;
                break;
            }

            case GpuTextureFormat.Rgb10a2uint:
            {
                var packed = BinaryPrimitives.ReadUInt32LittleEndian(source);
                value[0] = packed & 0x3FF;
                value[1] = (packed >> 10) & 0x3FF;
                value[2] = (packed >> 20) & 0x3FF;
                value[3] = packed >> 30;
                break;
            }

            case GpuTextureFormat.Rg11b10ufloat:
            {
                var packed = BinaryPrimitives.ReadUInt32LittleEndian(source);
                value[0] = FromSmallFloat(packed & 0x7FF, 6);
                value[1] = FromSmallFloat((packed >> 11) & 0x7FF, 6);
                value[2] = FromSmallFloat(packed >> 22, 5);
                break;
            }

            case GpuTextureFormat.Rgb9e5ufloat:
            {
                var packed = BinaryPrimitives.ReadUInt32LittleEndian(source);
                var scale = Math.Pow(2, (int)(packed >> 27) - 15 - 9);
                value[0] = (packed & 0x1FF) * scale;
                value[1] = ((packed >> 9) & 0x1FF) * scale;
                value[2] = ((packed >> 18) & 0x1FF) * scale;
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "The format is not an uncompressed color format.");
        }
    }

    /// <summary>Whether <see cref="Encode"/> and <see cref="Decode"/> support the format.</summary>
    public static bool IsSupported(GpuTextureFormat format)
    {
        var info = GpuFormats.Get(format);
        return info.IsColor && !info.IsCompressed;
    }

    public static double SrgbToLinear(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);

    /// <summary>The linear value of an 8-bit sRGB component (<see cref="SrgbToLinear(double)"/> of value / 255).</summary>
    public static double SrgbToLinear(byte value) => SrgbToLinearTable[value];

    private static readonly double[] SrgbToLinearTable = CreateSrgbToLinearTable();

    private static double[] CreateSrgbToLinearTable()
    {
        var table = new double[256];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = SrgbToLinear(i / 255.0);
        }

        return table;
    }

    public static double LinearToSrgb(double value)
    {
        if (double.IsNaN(value))
            return 0;

        value = Math.Clamp(value, 0, 1);
        return value <= 0.0031308 ? value * 12.92 : (1.055 * Math.Pow(value, 1 / 2.4)) - 0.055;
    }

    private static long ToUnorm(double value, long max)
    {
        if (double.IsNaN(value))
            return 0;

        return (long)Math.Floor((Math.Clamp(value, 0, 1) * max) + 0.5);
    }

    private static long ToSnorm(double value, long max)
    {
        if (double.IsNaN(value))
            return 0;

        return (long)Math.Round(Math.Clamp(value, -1, 1) * max, MidpointRounding.AwayFromZero);
    }

    private static long ToInteger(double value, long min, long max)
    {
        if (double.IsNaN(value))
            return 0;

        return (long)Math.Clamp(Math.Truncate(value), min, max);
    }

    // An unsigned float of 5 exponent bits (biased by 15) and a mantissa of the given width (https://gpuweb.github.io/gpuweb/#packed-formats)
    private static uint ToSmallFloat(double value, int mantissaBits)
    {
        if (double.IsNaN(value))
            return (0x1Fu << mantissaBits) | 1;

        if (value <= 0)
            return 0;

        var maxMantissa = (1u << mantissaBits) - 1;
        if (double.IsPositiveInfinity(value))
            return 0x1Fu << mantissaBits;

        var exponent = Math.ILogB(value);
        if (exponent < -14)
        {
            // Denormal
            var denormal = (uint)Math.Round(value / Math.Pow(2, -14 - mantissaBits), MidpointRounding.ToEven);
            return denormal > maxMantissa ? 1u << mantissaBits : denormal;
        }

        var mantissa = (uint)Math.Round(((value / Math.Pow(2, exponent)) - 1) * (1 << mantissaBits), MidpointRounding.ToEven);
        if (mantissa > maxMantissa)
        {
            mantissa = 0;
            exponent++;
        }

        if (exponent > 15)
            return (0x1Eu << mantissaBits) | maxMantissa; // The largest finite value

        return ((uint)(exponent + 15) << mantissaBits) | mantissa;
    }

    private static double FromSmallFloat(uint bits, int mantissaBits)
    {
        var exponent = (int)(bits >> mantissaBits);
        var mantissa = bits & ((1u << mantissaBits) - 1);
        return exponent switch
        {
            0 => mantissa * Math.Pow(2, -14 - mantissaBits),
            0x1F => mantissa == 0 ? double.PositiveInfinity : double.NaN,
            _ => (1 + (mantissa / (double)(1 << mantissaBits))) * Math.Pow(2, exponent - 15),
        };
    }

    // https://registry.khronos.org/OpenGL/extensions/EXT/EXT_texture_shared_exponent.txt
    private static uint ToRgb9e5(double red, double green, double blue)
    {
        const double MaxValue = 511.0 / 512 * 65536;
        static double Clamp(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, MaxValue);

        red = Clamp(red);
        green = Clamp(green);
        blue = Clamp(blue);
        var max = Math.Max(red, Math.Max(green, blue));
        var exponent = Math.Max(-16, max == 0 ? -16 : Math.ILogB(max)) + 1 + 15;
        var scale = Math.Pow(2, exponent - 15 - 9);
        if ((int)Math.Floor((max / scale) + 0.5) == 512)
        {
            exponent++;
            scale *= 2;
        }

        var r = (uint)Math.Floor((red / scale) + 0.5);
        var g = (uint)Math.Floor((green / scale) + 0.5);
        var b = (uint)Math.Floor((blue / scale) + 0.5);
        return r | (g << 9) | (b << 18) | ((uint)exponent << 27);
    }
}
