using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The prefix codes of the main images, chosen and written so that the codes and their symbols are smallest together.</summary>
internal sealed partial class Vp8LEncoder
{
    private const int CodeLengthSymbols = 19;

    /// <summary>The most code length tokens on the stack: the usual alphabets, without a large color cache.</summary>
    private const int StackCodeLengths = 512;

    /// <summary>
    /// Builds the code lengths of a histogram of at least 3 used symbols, or those of its smoothed counts
    /// (<see cref="SmoothCounts"/>) when the symbols and the description of the code are smaller together.
    /// </summary>
    private void BuildCompactLengths(ReadOnlySpan<uint> histogram, Span<byte> lengths)
    {
        CanonicalHuffmanBuilder.BuildLengths(_scope, histogram, Vp8LPrefixCodes.MaxCodeLength, lengths);
        using var buffer = histogram.Length > StackCodeLengths ? _scope.Rent(histogram.Length * (sizeof(uint) + 1), AllocationKind.Temporary, clear: false) : null;
        Span<uint> smoothed = buffer is null ? stackalloc uint[StackCodeLengths] : unsafe(MemoryMarshal.Cast<byte, uint>(buffer.RawBuffer.AsSpan(0, histogram.Length * sizeof(uint))));
        Span<byte> smoothedLengths = buffer is null ? stackalloc byte[StackCodeLengths] : buffer.RawBuffer.AsSpan(histogram.Length * sizeof(uint), histogram.Length);
        smoothed = smoothed[..histogram.Length];
        smoothedLengths = smoothedLengths[..histogram.Length];
        histogram.CopyTo(smoothed);
        SmoothCounts(smoothed);
        if (smoothed.SequenceEqual(histogram))
            return;

        CanonicalHuffmanBuilder.BuildLengths(_scope, smoothed, Vp8LPrefixCodes.MaxCodeLength, smoothedLengths);
        if (MeasureCode(histogram, smoothedLengths) < MeasureCode(histogram, lengths))
        {
            smoothedLengths.CopyTo(lengths);
        }
    }

    /// <summary>The bits of a code: its description and the symbols it codes.</summary>
    private long MeasureCode(ReadOnlySpan<uint> histogram, ReadOnlySpan<byte> lengths)
    {
        long bits = 0;
        for (var i = 0; i < histogram.Length; i++)
        {
            bits += (long)histogram[i] * lengths[i];
        }

        using var tokenBuffer = lengths.Length > StackCodeLengths ? _scope.Rent(lengths.Length * sizeof(ushort), AllocationKind.Temporary, clear: false) : null;
        Span<ushort> tokens = tokenBuffer is null ? stackalloc ushort[StackCodeLengths] : unsafe(MemoryMarshal.Cast<byte, ushort>(tokenBuffer.RawBuffer.AsSpan()));
        Span<byte> codeLengths = stackalloc byte[CodeLengthSymbols];
        return bits + ChooseCodeLengthTokens(lengths, tokens, codeLengths).Bits;
    }

    /// <summary>
    /// Replaces the counts of consecutive symbols that are close to each other by their mean, in place: their codes get the
    /// same length, which a repetition describes in a few bits.
    /// </summary>
    internal static void SmoothCounts(Span<uint> counts)
    {
        var length = counts.Length;
        while (length > 0 && counts[length - 1] == 0)
        {
            length--;
        }

        var start = 0;
        long sum = 0;
        for (var i = 0; i <= length; i++)
        {
            // A run of at least 5 equal zeros, or 7 equal counts, is already cheap: it is left as it is
            var run = 0;
            if (i < length)
            {
                run = 1;
                while (i + run < length && counts[i + run] == counts[i])
                {
                    run++;
                }
            }

            var isCheapRun = i < length && run >= (counts[i] == 0 ? 5 : 7);
            var stride = i - start;
            var mean = stride == 0 ? 0 : (sum + (stride / 2)) / stride;
            if (i == length || isCheapRun || (stride > 0 && Math.Abs(counts[i] - mean) * 4 > Math.Max(mean, 4) + 3))
            {
                if (stride >= 4 || (stride >= 3 && sum == 0))
                {
                    counts.Slice(start, stride).Fill(sum == 0 ? 0 : (uint)Math.Clamp(mean, 1, uint.MaxValue));
                }

                start = i;
                sum = 0;
                if (isCheapRun)
                {
                    i += run - 1;
                    start = i + 1;
                    continue;
                }
            }

            if (i < length)
            {
                sum += counts[i];
            }
        }
    }

    /// <summary>Writes the code lengths of a prefix code in the smallest form (<see cref="ChooseCodeLengthTokens"/>).</summary>
    private void WriteCompactCodeLengths(ReadOnlySpan<byte> lengths)
    {
        using var tokenBuffer = lengths.Length > StackCodeLengths ? _scope.Rent(lengths.Length * sizeof(ushort), AllocationKind.Temporary, clear: false) : null;
        Span<ushort> tokens = tokenBuffer is null ? stackalloc ushort[StackCodeLengths] : unsafe(MemoryMarshal.Cast<byte, ushort>(tokenBuffer.RawBuffer.AsSpan()));
        Span<byte> codeLengths = stackalloc byte[CodeLengthSymbols];
        var (count, trimmed, _) = ChooseCodeLengthTokens(lengths, tokens, codeLengths);
        Span<ushort> codes = stackalloc ushort[CodeLengthSymbols];
        CanonicalHuffmanBuilder.BuildCodes(codeLengths, codes);
        var ordered = CountOrderedCodeLengths(codeLengths);
        _writer.WriteBits(0, 1); // normal code length code
        _writer.WriteBits((uint)(ordered - 4), 4);
        for (var i = 0; i < ordered; i++)
        {
            _writer.WriteBits(codeLengths[CodeLengthCodeOrder[i]], 3);
        }

        if (trimmed)
        {
            // The number of tokens, minus 2: the lengths after the last one are zero
            var countBits = GetTokenCountBits(count);
            _writer.WriteBits(1, 1);
            _writer.WriteBits((uint)(countBits - 2) / 2, 3);
            _writer.WriteBits((uint)(count - 2), countBits);
        }
        else
        {
            _writer.WriteBits(0, 1); // the code lengths cover the whole alphabet
        }

        var single = codeLengths.Length - codeLengths.Count((byte)0) == 1;
        foreach (var token in tokens[..count])
        {
            var symbol = token & 0x1F;
            if (!single)
            {
                _writer.WriteBits(codes[symbol], codeLengths[symbol]);
            }

            _writer.WriteBits((uint)token >> 5, GetCodeLengthExtraBits(symbol));
        }
    }

    /// <summary>
    /// Gets the smallest tokens of code lengths: with or without the repetitions of a length (16), and with or without the zeros
    /// that end the alphabet.
    /// </summary>
    /// <param name="lengths">The code lengths.</param>
    /// <param name="tokens">Receives the tokens, at most one per length.</param>
    /// <param name="codeLengths">Receives the lengths of the code of the tokens (19).</param>
    /// <returns>The number of tokens, whether the lengths after them are left out, and the size of the whole description in bits.</returns>
    private (int Count, bool Trimmed, long Bits) ChooseCodeLengthTokens(ReadOnlySpan<byte> lengths, Span<ushort> tokens, Span<byte> codeLengths)
    {
        Span<byte> candidate = stackalloc byte[CodeLengthSymbols];
        var best = (Count: 0, Trimmed: false, Bits: long.MaxValue);
        var bestRepeats = false;
        var lastRepeats = false;
        for (var form = 0; form < 4; form++)
        {
            var repeats = form < 2;
            var trimmed = (form & 1) != 0;
            var count = GetCodeLengthTokens(lengths, repeats, tokens);
            lastRepeats = repeats;
            if (trimmed)
            {
                var all = count;
                while (count > 2 && (tokens[count - 1] & 0x1F) is 0 or 17 or 18)
                {
                    count--;
                }

                if (count == all || count < 2)
                    continue;
            }

            var bits = MeasureTokens(tokens[..count], candidate) + (trimmed ? 3 + GetTokenCountBits(count) : 0);
            if (bits < best.Bits)
            {
                best = (count, trimmed, bits);
                bestRepeats = repeats;
                candidate.CopyTo(codeLengths);
            }
        }

        if (bestRepeats != lastRepeats)
        {
            GetCodeLengthTokens(lengths, bestRepeats, tokens);
        }

        return best;
    }

    /// <summary>The number of bits that hold a number of tokens minus 2: an even number from 2 to 16.</summary>
    private static int GetTokenCountBits(int count) => count <= 5 ? 2 : (BitOperations.Log2((uint)(count - 2)) / 2 * 2) + 2;

    private static int GetCodeLengthExtraBits(int symbol) => symbol switch
    {
        16 => 2,
        17 => 3,
        18 => 7,
        _ => 0,
    };

    private static int CountOrderedCodeLengths(ReadOnlySpan<byte> codeLengths)
    {
        var count = CodeLengthSymbols;
        while (count > 4 && codeLengths[CodeLengthCodeOrder[count - 1]] == 0)
        {
            count--;
        }

        return count;
    }

    /// <summary>Builds the code of the tokens of code lengths, and returns the bits of both.</summary>
    private long MeasureTokens(ReadOnlySpan<ushort> tokens, Span<byte> codeLengths)
    {
        Span<uint> histogram = stackalloc uint[CodeLengthSymbols];
        histogram.Clear();
        foreach (var token in tokens)
        {
            histogram[token & 0x1F]++;
        }

        CanonicalHuffmanBuilder.BuildLengths(_scope, histogram, 7, codeLengths);
        var single = codeLengths.Length - codeLengths.Count((byte)0) == 1;
        long bits = 1 + 4 + (3 * CountOrderedCodeLengths(codeLengths)) + 1;
        for (var symbol = 0; symbol < CodeLengthSymbols; symbol++)
        {
            bits += (long)histogram[symbol] * ((single ? 0 : codeLengths[symbol]) + GetCodeLengthExtraBits(symbol));
        }

        return bits;
    }

    /// <summary>Gets the tokens of code lengths: a length, zeros (17 and 18) and, with <paramref name="repeats"/>, repetitions of the last length that is not zero (16).</summary>
    private static int GetCodeLengthTokens(ReadOnlySpan<byte> lengths, bool repeats, Span<ushort> tokens)
    {
        var count = 0;
        var previous = 8;
        for (var i = 0; i < lengths.Length;)
        {
            var value = lengths[i];
            var run = 1;
            while (i + run < lengths.Length && lengths[i + run] == value)
            {
                run++;
            }

            i += run;
            if (value == 0)
            {
                for (; run >= 11; run -= Math.Min(run, 138))
                {
                    tokens[count++] = CodeLengthToken(18, Math.Min(run, 138) - 11);
                }

                if (run >= 3)
                {
                    tokens[count++] = CodeLengthToken(17, run - 3);
                    run = 0;
                }
            }
            else if (repeats)
            {
                if (value != previous)
                {
                    tokens[count++] = CodeLengthToken(value, 0);
                    previous = value;
                    run--;
                }

                for (; run >= 3; run -= Math.Min(run, 6))
                {
                    tokens[count++] = CodeLengthToken(16, Math.Min(run, 6) - 3);
                }
            }

            for (; run > 0; run--)
            {
                tokens[count++] = CodeLengthToken(value, 0);
            }
        }

        return count;
    }
}
