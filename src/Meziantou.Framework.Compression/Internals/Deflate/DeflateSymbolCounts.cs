namespace Meziantou.Framework.Compression.Internals.Deflate;

/// <summary>The number of times each symbol is used: the literals and the lengths, then the distances.</summary>
internal static class DeflateSymbolCounts
{
    /// <summary>The number of symbols of the 2 alphabets.</summary>
    public const int Length = DeflateConstants.LiteralLengthSymbolCount + DeflateConstants.DistanceSymbolCount;

    // The size of the description of the Huffman codes, estimated from the number of symbols used
    private const float HeaderBits = 60f;
    private const float HeaderBitsPerSymbol = 3.6f;

    private static readonly float[] WeightedLogs = CreateWeightedLogs();

    public static Span<int> LiteralsAndLengths(Span<int> counts) => counts[..DeflateConstants.LiteralLengthSymbolCount];

    public static Span<int> Distances(Span<int> counts) => counts.Slice(DeflateConstants.LiteralLengthSymbolCount, DeflateConstants.DistanceSymbolCount);

    /// <summary>
    /// Estimates the size of a block, in bits, without the extra bits (they do not depend on the split), from the counts at its
    /// start and at its end. The counts must be less than 2^24.
    /// </summary>
    public static float EstimateBlockBits(ReadOnlySpan<int> start, ReadOnlySpan<int> end)
    {
        return HeaderBits
            + EstimateBits(start[..DeflateConstants.LiteralLengthSymbolCount], end[..DeflateConstants.LiteralLengthSymbolCount])
            + EstimateBits(start[DeflateConstants.LiteralLengthSymbolCount..Length], end[DeflateConstants.LiteralLengthSymbolCount..Length]);
    }

    private static float EstimateBits(ReadOnlySpan<int> start, ReadOnlySpan<int> end)
    {
        end = end[..start.Length];
        var weightedLogs = WeightedLogs;
        var total = 0;
        var used = 0;
        var sum = 0f;
        for (var i = 0; i < start.Length; i++)
        {
            var count = end[i] - start[i];
            total += count;
            used += count == 0 ? 0 : 1;
            sum += (uint)count < (uint)weightedLogs.Length ? weightedLogs[count] : count * MathF.Log2(count);
        }

        return total == 0 ? 0 : (total * MathF.Log2(total)) - sum + (used * HeaderBitsPerSymbol);
    }

    private static float[] CreateWeightedLogs()
    {
        var result = new float[1 << 12];
        for (var i = 1; i < result.Length; i++)
        {
            result[i] = i * MathF.Log2(i);
        }

        return result;
    }
}
