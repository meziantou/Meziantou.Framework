namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The data packing and unpacking built-in functions (https://gpuweb.github.io/gpuweb/wgsl/#pack-builtin-functions).</summary>
internal static class WgslPacking
{
    public static uint Pack4x8Snorm(double[] values) => Pack(values, 8, value => (long)Math.Floor(0.5 + (127 * Math.Clamp(value, -1, 1))));

    public static uint Pack4x8Unorm(double[] values) => Pack(values, 8, value => (long)Math.Floor(0.5 + (255 * Math.Clamp(value, 0, 1))));

    public static uint Pack4xI8(double[] values) => Pack(values, 8, value => (long)value);

    public static uint Pack4xU8(double[] values) => Pack(values, 8, value => (long)value);

    public static uint Pack4xI8Clamp(double[] values) => Pack(values, 8, value => (long)Math.Clamp(value, -128, 127));

    public static uint Pack4xU8Clamp(double[] values) => Pack(values, 8, value => (long)Math.Min(value, 255));

    public static uint Pack2x16Snorm(double[] values) => Pack(values, 16, value => (long)Math.Floor(0.5 + (32767 * Math.Clamp(value, -1, 1))));

    public static uint Pack2x16Unorm(double[] values) => Pack(values, 16, value => (long)Math.Floor(0.5 + (65535 * Math.Clamp(value, 0, 1))));

    public static uint Pack2x16Float(double[] values) => Pack(values, 16, value => BitConverter.HalfToUInt16Bits((Half)value));

    public static double[] Unpack4x8Snorm(uint value) => Unpack(value, 8, bits => Math.Max((sbyte)bits / 127.0, -1));

    public static double[] Unpack4x8Unorm(uint value) => Unpack(value, 8, bits => (byte)bits / 255.0);

    public static double[] Unpack4xI8(uint value) => Unpack(value, 8, bits => (sbyte)bits);

    public static double[] Unpack4xU8(uint value) => Unpack(value, 8, bits => (byte)bits);

    public static double[] Unpack2x16Snorm(uint value) => Unpack(value, 16, bits => Math.Max((short)bits / 32767.0, -1));

    public static double[] Unpack2x16Unorm(uint value) => Unpack(value, 16, bits => (ushort)bits / 65535.0);

    public static double[] Unpack2x16Float(uint value) => Unpack(value, 16, bits => (double)BitConverter.UInt16BitsToHalf((ushort)bits));

    public static uint Dot4U8Packed(uint left, uint right)
    {
        uint sum = 0;
        for (var i = 0; i < 32; i += 8)
        {
            sum += ((left >> i) & 0xFF) * ((right >> i) & 0xFF);
        }

        return sum;
    }

    public static int Dot4I8Packed(uint left, uint right)
    {
        var sum = 0;
        for (var i = 0; i < 32; i += 8)
        {
            sum += (sbyte)(left >> i) * (sbyte)(right >> i);
        }

        return sum;
    }

    private static uint Pack(double[] values, int bits, Func<double, long> convert)
    {
        var mask = (1u << bits) - 1;
        uint result = 0;
        for (var i = 0; i < values.Length; i++)
        {
            result |= ((uint)convert(values[i]) & mask) << (i * bits);
        }

        return result;
    }

    private static double[] Unpack(uint value, int bits, Func<uint, double> convert)
    {
        var count = 32 / bits;
        var mask = (1u << bits) - 1;
        var result = new double[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = convert((value >> (i * bits)) & mask);
        }

        return result;
    }
}
