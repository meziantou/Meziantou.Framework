using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes ETC1, ETC2 and EAC blocks of 4×4 texels (Khronos Data Format Specification 1.4, sections 21 and 22).
/// </summary>
/// <remarks>
/// <para>
/// A 64-bit block is read big-endian (<c>q0</c> is the high byte). The color blocks are in the individual or the
/// differential mode of ETC1, or, when a sum of the differential mode leaves [0, 31], in the T, H or planar mode of ETC2
/// (section 22.1). With punchthrough alpha (section 22.9) the bit of the individual mode is the opaque bit: a block without
/// it has no small modifiers, and its pixel index 2 is transparent black.
/// </para>
/// <para>
/// An EAC block gives 8-bit alpha (section 22.3), or 11-bit values (sections 22.5 and 22.7): the unsigned ones are written
/// as 16-bit samples by bit replication, as the specification extends them, and the signed ones as floats, the value
/// divided by 1023.
/// </para>
/// </remarks>
internal static partial class Etc2BlockDecoder
{
    // Table 142 (and 148): the intensity modifiers of the individual and differential modes, by table codeword
    public static ReadOnlySpan<short> IntensityModifiers =>
    [
        -8, -2, 2, 8,
        -17, -5, 5, 17,
        -29, -9, 9, 29,
        -42, -13, 13, 42,
        -60, -18, 18, 60,
        -80, -24, 24, 80,
        -106, -33, 33, 106,
        -183, -47, 47, 183,
    ];

    // Table 144: the distances of the T and H modes
    public static ReadOnlySpan<byte> Distances => [3, 6, 11, 16, 23, 32, 41, 64];

    // Table 146: the modifiers of the alpha blocks and of EAC
    public static ReadOnlySpan<sbyte> AlphaModifiers =>
    [
        -3, -6, -9, -15, 2, 5, 8, 14,
        -3, -7, -10, -13, 2, 6, 9, 12,
        -2, -5, -8, -13, 1, 4, 7, 12,
        -2, -4, -6, -13, 1, 3, 5, 12,
        -3, -6, -8, -12, 2, 5, 7, 11,
        -3, -7, -9, -11, 2, 6, 8, 10,
        -4, -7, -8, -11, 3, 6, 7, 10,
        -3, -5, -8, -11, 2, 4, 7, 10,
        -2, -6, -8, -10, 1, 5, 7, 9,
        -2, -5, -8, -10, 1, 4, 7, 9,
        -2, -4, -8, -10, 1, 3, 7, 9,
        -2, -5, -7, -10, 1, 4, 6, 9,
        -3, -4, -7, -10, 2, 3, 6, 9,
        -1, -2, -3, -10, 0, 1, 2, 9,
        -4, -6, -8, -9, 3, 5, 7, 8,
        -3, -5, -7, -9, 2, 4, 6, 8,
    ];

    /// <summary>Decodes an ETC2 color block (RGB, or RGB with punchthrough alpha) to 8-bit RGBA texels.</summary>
    /// <param name="block">The block, read big-endian.</param>
    /// <param name="punchthrough">The block has punchthrough alpha.</param>
    /// <param name="destination">The top-left texel of the block in a strip of RGBA texels.</param>
    /// <param name="stride">The length of a row of the strip, in bytes.</param>
    public static void DecodeColor(ulong block, bool punchthrough, Span<byte> destination, int stride)
    {
        var high = (uint)(block >> 32);
        var low = (uint)block;
        var differential = (high & 2) != 0;
        var opaque = !punchthrough || differential;
        Span<byte> paint = stackalloc byte[16];
        if (!punchthrough && !differential)
        {
            // Individual mode: two 4-bit base colors
            var color1 = (Extend4((high >> 28) & 0xF), Extend4((high >> 20) & 0xF), Extend4((high >> 12) & 0xF));
            var color2 = (Extend4((high >> 24) & 0xF), Extend4((high >> 16) & 0xF), Extend4((high >> 8) & 0xF));
            DecodeSubblocks(high, low, color1, color2, opaque: true, destination, stride);
            return;
        }

        // Differential mode, unless a sum overflows: T, H or planar mode
        var r = (int)((high >> 27) & 0x1F);
        var g = (int)((high >> 19) & 0x1F);
        var b = (int)((high >> 11) & 0x1F);
        var rd = SignExtend3((high >> 24) & 7);
        var gd = SignExtend3((high >> 16) & 7);
        var bd = SignExtend3((high >> 8) & 7);
        if (r + rd is < 0 or > 31)
        {
            // T mode
            var red1 = (((high >> 27) & 3) << 2) | ((high >> 24) & 3);
            var color1 = (Extend4(red1), Extend4((high >> 20) & 0xF), Extend4((high >> 16) & 0xF));
            var color2 = (Extend4((high >> 12) & 0xF), Extend4((high >> 8) & 0xF), Extend4((high >> 4) & 0xF));
            var distance = Distances[(int)((((high >> 2) & 3) << 1) | (high & 1))];
            SetPaint(paint, 0, color1, 0);
            SetPaint(paint, 1, color2, distance);
            SetPaint(paint, 2, color2, 0);
            SetPaint(paint, 3, color2, -distance);
            WritePaint(paint, low, opaque, destination, stride);
        }
        else if (g + gd is < 0 or > 31)
        {
            // H mode
            var green1 = (((high >> 24) & 7) << 1) | ((high >> 20) & 1);
            var blue1 = (((high >> 19) & 1) << 3) | ((high >> 15) & 7);
            var color1 = (Extend4((high >> 27) & 0xF), Extend4(green1), Extend4(blue1));
            var color2 = (Extend4((high >> 11) & 0xF), Extend4((high >> 7) & 0xF), Extend4((high >> 3) & 0xF));
            var value1 = (color1.Item1 << 16) | (color1.Item2 << 8) | color1.Item3;
            var value2 = (color2.Item1 << 16) | (color2.Item2 << 8) | color2.Item3;
            var index = (int)((((high >> 2) & 1) << 2) | ((high & 1) << 1)) | (value1 >= value2 ? 1 : 0);
            var distance = Distances[index];
            SetPaint(paint, 0, color1, distance);
            SetPaint(paint, 1, color1, -distance);
            SetPaint(paint, 2, color2, distance);
            SetPaint(paint, 3, color2, -distance);
            WritePaint(paint, low, opaque, destination, stride);
        }
        else if (b + bd is < 0 or > 31)
        {
            // Planar mode: always opaque (section 22.9)
            DecodePlanar(block, destination, stride);
        }
        else
        {
            var color1 = (Extend5((uint)r), Extend5((uint)g), Extend5((uint)b));
            var color2 = (Extend5((uint)(r + rd)), Extend5((uint)(g + gd)), Extend5((uint)(b + bd)));
            DecodeSubblocks(high, low, color1, color2, opaque, destination, stride);
        }
    }

    private static void DecodeSubblocks(uint high, uint low, (int R, int G, int B) color1, (int R, int G, int B) color2, bool opaque, Span<byte> destination, int stride)
    {
        var paint1 = GetSubblockPaint(color1, (int)((high >> 5) & 7), opaque);
        var paint2 = GetSubblockPaint(color2, (int)((high >> 2) & 7), opaque);
        if ((high & 1) != 0)
        {
            // The subblocks are the two first rows and the two last ones
            WriteRow(paint1, low, 0, destination, stride);
            WriteRow(paint1, low, 1, destination, stride);
            WriteRow(paint2, low, 2, destination, stride);
            WriteRow(paint2, low, 3, destination, stride);
            return;
        }

        // The subblocks are the two first columns and the two last ones
        for (var y = 0; y < 4; y++)
        {
            var order = GetPaintOrder(low, y);
            Vector128.ConditionalSelect(Vector128.Create(ulong.MaxValue, 0).AsByte(), Vector128.Shuffle(paint1, order), Vector128.Shuffle(paint2, order)).CopyTo(destination.Slice(y * stride, 16));
        }
    }

    /// <summary>Gets the four colors of a subblock of the individual and differential modes, in the order of the pixel indices.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> GetSubblockPaint((int R, int G, int B) color, int table, bool opaque)
    {
        // Table 143: 00 is +a, 01 +b, 10 -a, 11 -b; without the opaque bit, the small modifiers are 0 (tables 149 and 151)
        // and the index 2 is transparent black
        var modifiers = IntensityModifiers.Slice(table * 4, 4);
        var small = opaque ? modifiers[2] : (short)0;
        var large = modifiers[3];
        var colors = Vector128.Create((short)color.R, (short)color.G, (short)color.B, 255, (short)color.R, (short)color.G, (short)color.B, 255);
        var channels = Vector128.Create(-1, -1, -1, 0, -1, -1, -1, 0).AsInt16();
        var offsets = Vector128.Create(Vector64.Create(small), Vector64.Create(large)) & channels;
        var paint = Vector128.Narrow(Clamp255(colors + offsets), Clamp255(colors - offsets));
        return opaque ? paint : paint & Vector128.Create(uint.MaxValue, uint.MaxValue, 0, uint.MaxValue).AsByte();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> Clamp255(Vector128<short> values) => Vector128.Min(Vector128.Max(values, Vector128<short>.Zero), Vector128.Create((short)255)).AsUInt16();

    /// <summary>Gets the bytes of the paint colors that a row of texels selects.</summary>
    /// <param name="low">The pixel indices: the low bits of the texels, column by column, then their high bits.</param>
    /// <param name="y">The row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> GetPaintOrder(uint low, int y)
    {
        // The index of the column x in the bits 4x and 4x + 1; each lane moves its index to the bits 12 and 13
        var indexes = ((low >> y) & 0x1111) | ((low >> (15 + y)) & 0x2222);
        var lanes = ((Vector128.Create(indexes) * Vector128.Create(1u << 12, 1 << 8, 1 << 4, 1)) >>> 12) & Vector128.Create(3u);
        return ((lanes * Vector128.Create(0x04040404u)) + Vector128.Create(0x03020100u)).AsByte();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteRow(Vector128<byte> paint, uint low, int y, Span<byte> destination, int stride)
        => Vector128.Shuffle(paint, GetPaintOrder(low, y)).CopyTo(destination.Slice(y * stride, 16));

    private static void SetPaint(Span<byte> paint, int index, (int R, int G, int B) color, int distance)
    {
        paint[index * 4] = Clamp255(color.R + distance);
        paint[(index * 4) + 1] = Clamp255(color.G + distance);
        paint[(index * 4) + 2] = Clamp255(color.B + distance);
        paint[(index * 4) + 3] = 255;
    }

    private static void WritePaint(ReadOnlySpan<byte> paint, uint low, bool opaque, Span<byte> destination, int stride)
    {
        var colors = Vector128.Create(paint);
        if (!opaque)
        {
            // The index 2 is transparent black
            colors &= Vector128.Create(uint.MaxValue, uint.MaxValue, 0, uint.MaxValue).AsByte();
        }

        for (var y = 0; y < 4; y++)
        {
            WriteRow(colors, low, y, destination, stride);
        }
    }

    private static void DecodePlanar(ulong block, Span<byte> destination, int stride)
    {
        // Table 141 part g: three colors of 6, 7 and 6 bits, some split in pieces
        var r = Extend6((uint)(block >> 57) & 0x3F);
        var g = Extend7((uint)((((block >> 56) & 1) << 6) | ((block >> 49) & 0x3F)));
        var b = Extend6((uint)((((block >> 48) & 1) << 5) | (((block >> 43) & 3) << 3) | ((block >> 39) & 7)));
        var rh = Extend6((uint)((((block >> 34) & 0x1F) << 1) | ((block >> 32) & 1)));
        var gh = Extend7((uint)(block >> 25) & 0x7F);
        var bh = Extend6((uint)(block >> 19) & 0x3F);
        var rv = Extend6((uint)(block >> 13) & 0x3F);
        var gv = Extend7((uint)(block >> 6) & 0x7F);
        var bv = Extend6((uint)block & 0x3F);

        // (x × (H - O) + y × (V - O) + 4 × O + 2) / 4, for two texels of a row in each vector: at most 2552
        var horizontal = Vector128.Create((short)(rh - r), (short)(gh - g), (short)(bh - b), 0, (short)(rh - r), (short)(gh - g), (short)(bh - b), 0);
        var vertical = Vector128.Create((short)(rv - r), (short)(gv - g), (short)(bv - b), 0, (short)(rv - r), (short)(gv - g), (short)(bv - b), 0);
        var origin = Vector128.Create((short)((4 * r) + 2), (short)((4 * g) + 2), (short)((4 * b) + 2), 4 * 255, (short)((4 * r) + 2), (short)((4 * g) + 2), (short)((4 * b) + 2), 4 * 255);
        var left = origin + (horizontal * Vector128.Create(0, 0, 0, 0, 1, 1, 1, 1));
        var right = origin + (horizontal * Vector128.Create(2, 2, 2, 2, 3, 3, 3, 3));
        for (var y = 0; y < 4; y++)
        {
            Vector128.Narrow(Clamp255(left >> 2), Clamp255(right >> 2)).CopyTo(destination.Slice(y * stride, 16));
            left += vertical;
            right += vertical;
        }
    }

    /// <summary>Decodes the 8-bit alpha block of RGBA ETC2 (section 22.3) into the alpha of the texels, whose colors are kept.</summary>
    /// <param name="block">The block, read big-endian.</param>
    /// <param name="destination">The top-left texel of the block in a strip of RGBA texels.</param>
    /// <param name="stride">The length of a row of the strip, in bytes.</param>
    public static void DecodeAlpha(ulong block, Span<byte> destination, int stride)
    {
        var baseCodeword = (int)(block >> 56);
        var multiplier = (int)((block >> 52) & 0xF);
        var table = (int)((block >> 48) & 0xF);
        var modifiers = Vector128.WidenLower(Vector128.CreateScalar(unsafe(MemoryMarshal.Read<ulong>(MemoryMarshal.AsBytes(AlphaModifiers.Slice(table * 8, 8))))).AsSByte());
        var palette = Vector128.Narrow(Clamp255(Vector128.Create((short)baseCodeword) + (modifiers * (short)multiplier)), Vector128<ushort>.Zero);

        // The 12 bits of each column, the first texel in the most significant ones
        var columns = Vector128.Create((uint)(block >> 36) & 0xFFF, (uint)(block >> 24) & 0xFFF, (uint)(block >> 12) & 0xFFF, (uint)block & 0xFFF);
        for (var y = 0; y < 4; y++)
        {
            // The index goes to the alpha byte; the other bytes select an entry after the palette, which is 0
            var indexes = (columns >>> (9 - (3 * y))) & Vector128.Create(7u);
            var alphas = Vector128.Shuffle(palette, ((indexes << 24) | Vector128.Create(0x00080808u)).AsByte());
            var row = destination.Slice(y * stride, 16);
            ((Vector128.Create(row) & Vector128.Create(0x00FFFFFFu).AsByte()) | alphas).CopyTo(row);
        }
    }

    /// <summary>Decodes an R11 EAC block (sections 22.5 and 22.7) into 11-bit values, in the order a..p.</summary>
    public static void DecodeEleven(ulong block, bool signed, Span<short> values)
    {
        var baseCodeword = signed ? Math.Max((int)(sbyte)(byte)(block >> 56), -127) : (int)(block >> 56);
        var multiplier = (int)((block >> 52) & 0xF);
        var table = (int)((block >> 48) & 0xF);
        for (var i = 0; i < 16; i++)
        {
            var index = (int)((block >> (45 - (3 * i))) & 7);
            var modifier = AlphaModifiers[(table * 8) + index];

            // A multiplier of 0 is 1/8 (equations 6 and 9)
            var term = multiplier == 0 ? modifier : modifier * multiplier * 8;
            values[i] = signed
                ? (short)Math.Clamp((baseCodeword * 8) + term, -1023, 1023)
                : (short)Math.Clamp((baseCodeword * 8) + 4 + term, 0, 2047);
        }
    }

    private static int Extend4(uint value) => (int)((value << 4) | value);

    private static int Extend5(uint value) => (int)((value << 3) | (value >> 2));

    private static int Extend6(uint value) => (int)((value << 2) | (value >> 4));

    private static int Extend7(uint value) => (int)((value << 1) | (value >> 6));

    private static int SignExtend3(uint value) => ((int)value << 29) >> 29;

    private static byte Clamp255(int value) => (byte)Math.Clamp(value, 0, 255);
}
