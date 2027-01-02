namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Estimates what the fragments of a block contain, from the byte that follows each byte. zpaq uses the same estimates to
/// choose how it compresses the blocks, and where it starts a new one.
/// </summary>
internal sealed class ZpaqBlockStatistics
{
    private const int TableCount = 4;

    // The predictions of the last fragments of the block
    private readonly byte[] _tables = new byte[TableCount * 256];
    private int _count;
    private long _redundancy;
    private int _text;
    private int _x86;

    public void Reset()
    {
        _tables.AsSpan().Clear();
        _count = 0;
        _redundancy = 0;
        _text = 0;
        _x86 = 0;
    }

    /// <summary>Gets a value indicating whether the content of a fragment is like the one of the last fragments.</summary>
    public bool IsSimilar(ReadOnlySpan<byte> predictions)
    {
        var count = 0;
        for (var i = 0; i < _tables.Length; i++)
        {
            count += _tables[i] is not 0 && _tables[i] == predictions[i & 255] ? 1 : 0;
        }

        return count > TableCount * 2;
    }

    /// <summary>Gets a value indicating whether the block has almost no redundancy.</summary>
    public bool IsIncompressible(int blockLength) => _redundancy < blockLength / 128;

    public ZpaqContentKind GetKind(int blockLength)
    {
        return new((int)Math.Min(255, _redundancy / ((blockLength / 256) + 1)), _text > _count, _x86 > _count);
    }

    /// <summary>Adds a fragment.</summary>
    public void Add(ZpaqFragmenter fragment)
    {
        long length = fragment.Content.Length;
        var predictions = fragment.Predictions;
        Span<byte> counts = stackalloc byte[256];
        counts.Clear();
        var unpredicted = length;
        var text = 0;
        var x86 = 0;
        for (var i = 0; i < 256; i++)
        {
            var prediction = predictions[i];
            ref var count = ref counts[prediction];
            if (count < 255)
            {
                unpredicted -= (length * (32768 / ((count + 1) * 204))) >> 15;
                count++;
            }

            // The text has spaces after the letters, and no control character
            if (prediction is (byte)' ' && (char.IsAsciiLetterOrDigit((char)i) || i is '.' or ','))
            {
                text++;
            }

            if (prediction is not 0 && i is < 9 or 11 or 12 or (>= 14 and <= 31) or >= 240)
            {
                text--;
            }

            // A byte that is not valid after the first one of an UTF-8 sequence
            if (i is >= 192 and < 240 && prediction is not 0 and (< 128 or >= 192))
            {
                text--;
            }

            // An instruction that loads a register
            x86 += prediction is 139 ? 1 : 0;
        }

        // The highest estimate: the bytes that are predicted, the distribution of the predictions, the bytes that do not
        // appear, and the predictions of the previous fragments
        long redundancy = fragment.PredictedCount;
        if (length > 0)
        {
            redundancy = Math.Max(redundancy, unpredicted * unpredicted / length);
        }

        redundancy = Math.Max(redundancy, counts[0] * length / 256);
        var sameCount = 0;
        for (var i = 0; i < _tables.Length; i++)
        {
            sameCount += _tables[i] == predictions[i & 255] ? 1 : 0;
        }

        redundancy = Math.Max(redundancy, sameCount * length / _tables.Length);
        _redundancy += Math.Min(redundancy, length);
        _text += text >= 3 ? 2 : 0;
        _x86 += x86 >= 5 ? 4 : 0;
        _count++;
        if (length >= ZpaqFragmenter.MinLength)
        {
            _tables.AsSpan(256).CopyTo(_tables);
            predictions.CopyTo(_tables.AsSpan(_tables.Length - 256));
        }
    }
}
