// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>The constants and the symbols of the Deflate format (RFC 1951), and of Deflate64.</summary>
internal static class DeflateConstants
{
    public const int WindowSize = 1 << 15;
    public const int Deflate64WindowSize = 1 << 16;
    public const int MinMatchLength = 3;
    public const int MaxMatchLength = 258;

    /// <summary>
    /// The longest match the encoder uses with Deflate64, as 7-Zip: from this length to 65,538, the symbol of
    /// <see cref="MaxMatchLength"/> has 16 extra bits.
    /// </summary>
    public const int Deflate64MaxMatchLength = 257;
    public const int MaxCodeLength = 15;
    public const int MaxCodeLengthCodeLength = 7;
    public const int LiteralLengthSymbolCount = 286;

    /// <summary>The number of distance symbols of Deflate64: Deflate does not use the last 2 ones.</summary>
    public const int DistanceSymbolCount = 32;
    public const int CodeLengthSymbolCount = 19;
    public const int EndOfBlock = 256;
    public const int FirstLengthSymbol = 257;
    public const int MaxStoredLength = ushort.MaxValue;

    /// <summary>Gets the order in which the lengths of the codes of the code lengths are written.</summary>
    public static ReadOnlySpan<byte> CodeLengthOrder => [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    /// <summary>Gets the number of extra bits of the length symbols, from <see cref="FirstLengthSymbol"/>.</summary>
    public static ReadOnlySpan<byte> LengthExtraBits => [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];

    /// <summary>Gets the smallest length of the length symbols, from <see cref="FirstLengthSymbol"/>.</summary>
    public static ReadOnlySpan<ushort> LengthBases => [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];

    /// <summary>Gets the index of the length symbol of each length.</summary>
    public static byte[] LengthSlots { get; } = CreateLengthSlots();

    /// <summary>Gets the number of extra bits of a distance symbol.</summary>
    public static int GetDistanceExtraBits(int slot) => slot < 2 ? 0 : (slot >> 1) - 1;

    /// <summary>Gets the smallest distance of a distance symbol, minus 1.</summary>
    public static int GetDistanceBase(int slot) => slot < 2 ? slot : (2 | (slot & 1)) << GetDistanceExtraBits(slot);

    /// <summary>Gets the symbol of a distance minus 1.</summary>
    public static uint GetDistanceSlot(uint distance)
    {
        if (distance < 2)
            return distance;

        var log = (uint)System.Numerics.BitOperations.Log2(distance);
        return (log << 1) | ((distance >> (int)(log - 1)) & 1);
    }

    private static byte[] CreateLengthSlots()
    {
        var slots = new byte[MaxMatchLength + 1];
        for (var slot = 0; slot < LengthBases.Length; slot++)
        {
            for (var length = (int)LengthBases[slot]; length <= MaxMatchLength; length++)
            {
                slots[length] = (byte)slot;
            }
        }

        return slots;
    }
}
