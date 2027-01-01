// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>
/// The number of bits of the symbols of a block, with their extra bits, in fractions of a bit. The lowest bits
/// (<see cref="LengthMask"/>) are not a part of the price: they are the length in <see cref="Lengths"/>, and 0 elsewhere.
/// </summary>
internal sealed class DeflatePrices
{
    /// <summary>The number of bits of the fractional part of the prices.</summary>
    private const int FractionBits = 5;

    private const int LengthBits = 9;

    /// <summary>The bits of the items of <see cref="Lengths"/> that contain the length.</summary>
    public const int LengthMask = (1 << LengthBits) - 1;

    // The symbols that have no code in the previous pass have a price, so that the next pass can use them
    private const int UnusedLiteralPrice = 13;
    private const int UnusedLengthPrice = 10;
    private const int UnusedDistancePrice = 7;

    // The prices of the first matches of data made of literals
    private const int RareLengthPrice = 9;
    private const int RareDistancePrice = 4;

    /// <summary>Gets the prices of the literals.</summary>
    public uint[] Literals { get; } = new uint[256];

    /// <summary>Gets the prices of the lengths, by length, with the length in the lowest bits.</summary>
    public uint[] Lengths { get; } = new uint[DeflateConstants.MaxMatchLength + 1];

    /// <summary>Gets the prices of the distances, by symbol.</summary>
    public uint[] Distances { get; } = new uint[32];

    /// <summary>Sets prices that suit most data.</summary>
    public void SetDefault()
    {
        Span<uint> prices = stackalloc uint[DeflateConstants.LiteralLengthSymbolCount];
        prices.Fill(8 << FractionBits);
        prices[DeflateConstants.FirstLengthSymbol..].Fill(6 << FractionBits);
        SetLiteralsAndLengths(prices);
        prices = prices[..DeflateConstants.DistanceSymbolCount];
        prices.Fill(5 << FractionBits);
        SetDistances(prices);
    }

    /// <summary>Sets the prices of an ideal code for the frequencies of the symbols.</summary>
    public void SetFromFrequencies(ReadOnlySpan<int> literalsAndLengths, ReadOnlySpan<int> distances)
    {
        Span<uint> prices = stackalloc uint[DeflateConstants.LiteralLengthSymbolCount];
        GetEntropyPrices(literalsAndLengths, prices);
        SetLiteralsAndLengths(prices);
        prices = prices[..DeflateConstants.DistanceSymbolCount];
        GetEntropyPrices(distances, prices);
        SetDistances(prices);
    }

    /// <summary>
    /// Sets the prices of data made of literals only, from their frequencies. The matches have the prices of rare symbols, so that
    /// only the ones that save many literals are used.
    /// </summary>
    public void SetFromLiteralFrequencies(ReadOnlySpan<int> literals)
    {
        Span<uint> prices = stackalloc uint[DeflateConstants.LiteralLengthSymbolCount];
        prices.Fill(RareLengthPrice << FractionBits);
        GetEntropyPrices(literals, prices);
        SetLiteralsAndLengths(prices);
        prices = prices[..DeflateConstants.DistanceSymbolCount];
        prices.Fill(RareDistancePrice << FractionBits);
        SetDistances(prices);
    }

    /// <summary>Sets the prices of the Huffman codes of a block.</summary>
    public void SetFromCodeLengths(ReadOnlySpan<byte> literalsAndLengths, ReadOnlySpan<byte> distances)
    {
        Span<uint> prices = stackalloc uint[DeflateConstants.LiteralLengthSymbolCount];
        for (var i = 0; i < prices.Length; i++)
        {
            var unusedPrice = i < DeflateConstants.FirstLengthSymbol ? UnusedLiteralPrice : UnusedLengthPrice;
            prices[i] = (uint)(literalsAndLengths[i] == 0 ? unusedPrice : literalsAndLengths[i]) << FractionBits;
        }

        SetLiteralsAndLengths(prices);
        prices = prices[..DeflateConstants.DistanceSymbolCount];
        for (var i = 0; i < prices.Length; i++)
        {
            prices[i] = (uint)(distances[i] == 0 ? UnusedDistancePrice : distances[i]) << FractionBits;
        }

        SetDistances(prices);
    }

    private static void GetEntropyPrices(ReadOnlySpan<int> frequencies, Span<uint> prices)
    {
        long total = 0;
        foreach (var frequency in frequencies)
        {
            total += frequency;
        }

        var totalBits = DeflateMath.Log2(Math.Max(total, 1));
        for (var i = 0; i < frequencies.Length; i++)
        {
            var bits = frequencies[i] == 0 ? totalBits + 1 : totalBits - DeflateMath.Log2(frequencies[i]);
            prices[i] = (uint)(Math.Clamp(bits, 0.05, DeflateConstants.MaxCodeLength) * (1 << FractionBits));
        }
    }

    private void SetLiteralsAndLengths(ReadOnlySpan<uint> prices)
    {
        for (var i = 0; i < Literals.Length; i++)
        {
            Literals[i] = prices[i] << LengthBits;
        }

        for (var length = DeflateConstants.MinMatchLength; length <= DeflateConstants.MaxMatchLength; length++)
        {
            var slot = DeflateConstants.LengthSlots[length];
            Lengths[length] = ((prices[DeflateConstants.FirstLengthSymbol + slot] + ((uint)DeflateConstants.LengthExtraBits[slot] << FractionBits)) << LengthBits) | (uint)length;
        }
    }

    private void SetDistances(ReadOnlySpan<uint> prices)
    {
        for (var slot = 0; slot < prices.Length; slot++)
        {
            Distances[slot] = (prices[slot] + ((uint)DeflateConstants.GetDistanceExtraBits(slot) << FractionBits)) << LengthBits;
        }
    }
}
