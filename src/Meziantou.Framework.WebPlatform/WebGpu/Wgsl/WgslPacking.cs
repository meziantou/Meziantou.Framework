namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The data packing and unpacking built-in functions (https://gpuweb.github.io/gpuweb/wgsl/#pack-builtin-functions).</summary>
internal static class WgslPacking
{
    public static uint Pack4x8Snorm(ReadOnlySpan<double> values) => Pack(values, 8, static value => (long)Math.Floor(0.5 + (127 * Math.Clamp(value, -1, 1))));

    public static uint Pack4x8Unorm(ReadOnlySpan<double> values) => Pack(values, 8, static value => (long)Math.Floor(0.5 + (255 * Math.Clamp(value, 0, 1))));

    public static uint Pack4xI8(ReadOnlySpan<double> values) => Pack(values, 8, static value => (long)value);

    public static uint Pack4xU8(ReadOnlySpan<double> values) => Pack(values, 8, static value => (long)value);

    public static uint Pack4xI8Clamp(ReadOnlySpan<double> values) => Pack(values, 8, static value => (long)Math.Clamp(value, -128, 127));

    public static uint Pack4xU8Clamp(ReadOnlySpan<double> values) => Pack(values, 8, static value => (long)Math.Min(value, 255));

    public static uint Pack2x16Snorm(ReadOnlySpan<double> values) => Pack(values, 16, static value => (long)Math.Floor(0.5 + (32767 * Math.Clamp(value, -1, 1))));

    public static uint Pack2x16Unorm(ReadOnlySpan<double> values) => Pack(values, 16, static value => (long)Math.Floor(0.5 + (65535 * Math.Clamp(value, 0, 1))));

    public static uint Pack2x16Float(ReadOnlySpan<double> values) => Pack(values, 16, static value => BitConverter.HalfToUInt16Bits((Half)value));

    public static void Unpack4x8Snorm(uint value, Span<double> result) => Unpack(value, result, 8, static bits => Math.Max((sbyte)bits / 127.0, -1));

    public static void Unpack4x8Unorm(uint value, Span<double> result) => Unpack(value, result, 8, static bits => (byte)bits / 255.0);

    public static void Unpack4xI8(uint value, Span<double> result) => Unpack(value, result, 8, static bits => (sbyte)bits);

    public static void Unpack4xU8(uint value, Span<double> result) => Unpack(value, result, 8, static bits => (byte)bits);

    public static void Unpack2x16Snorm(uint value, Span<double> result) => Unpack(value, result, 16, static bits => Math.Max((short)bits / 32767.0, -1));

    public static void Unpack2x16Unorm(uint value, Span<double> result) => Unpack(value, result, 16, static bits => (ushort)bits / 65535.0);

    public static void Unpack2x16Float(uint value, Span<double> result) => Unpack(value, result, 16, static bits => (double)BitConverter.UInt16BitsToHalf((ushort)bits));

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

    private static uint Pack(ReadOnlySpan<double> values, int bits, Func<double, long> convert)
    {
        var mask = (1u << bits) - 1;
        uint result = 0;
        for (var i = 0; i < values.Length; i++)
        {
            result |= ((uint)convert(values[i]) & mask) << (i * bits);
        }

        return result;
    }

    private static void Unpack(uint value, Span<double> result, int bits, Func<uint, double> convert)
    {
        var mask = (1u << bits) - 1;
        for (var i = 0; i < 32 / bits; i++)
        {
            result[i] = convert((value >> (i * bits)) & mask);
        }
    }
}
