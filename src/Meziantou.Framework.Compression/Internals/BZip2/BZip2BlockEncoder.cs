using System.IO.Hashing;

namespace Meziantou.Framework.Compression.Internals.BZip2;

/// <summary>Compresses blocks, one after the other: its tables are reused. Each thread that compresses blocks uses its own encoder.</summary>
internal sealed class BZip2BlockEncoder
{
    // As 7-Zip, the smaller blocks are not split
    private const int MinSplitLength = 1024;

    private readonly bool _randomize;
    private readonly int _passes;
    private readonly BZip2BlockCompressor _compressor = new();
    private readonly Crc32 _partCrc = new(BZip2Constants.CrcParameters);

    /// <param name="randomize">Whether the blocks are randomized as bzip2 0.9.0 did (to test the decoders).</param>
    /// <param name="passes">
    /// The number of passes of 7-Zip. From 2, the blocks are compressed with every number of Huffman tables, and also as two
    /// halves with one pass less: the smallest result is kept.
    /// </param>
    public BZip2BlockEncoder(bool randomize, int passes)
    {
        _randomize = randomize;
        _passes = passes;
    }

    /// <summary>Compresses a block to its output.</summary>
    public void Encode(BZip2Block block)
    {
        var data = block.Data.AsSpan(0, block.Length);
        if (_randomize)
        {
            Randomize(data);
        }

        Encode(data, block.Crc, _passes, block.Output, block.OutputCrcs);
    }

    /// <summary>Compresses a part of the block as one block, or as several ones when they are smaller.</summary>
    private void Encode(ReadOnlySpan<byte> data, uint crc, int passes, BZip2BitWriter output, List<uint> crcs)
    {
        var splitSize = long.MaxValue;
        var crcCount = crcs.Count;
        var start = output.Save();
        if (passes > 1 && data.Length >= MinSplitLength && FindSplit(data) is var split && split < data.Length)
        {
            Encode(data[..split], ComputeCrc(data[..split]), passes - 1, output, crcs);
            Encode(data[split..], ComputeCrc(data[split..]), passes - 1, output, crcs);
            splitSize = output.GetBitCountSince(start);
        }

        if (_compressor.Analyze(data, optimizeTableCount: _passes > 1) >= splitSize)
            return;

        output.Restore(start);
        crcs.RemoveRange(crcCount, crcs.Count - crcCount);
        crcs.Add(crc);
        _compressor.Write(crc, _randomize, output);
    }

    /// <summary>Finds where the second half of a block can start: not inside a run, nor between a run and its length.</summary>
    private static int FindSplit(ReadOnlySpan<byte> block)
    {
        var split = block.Length / 2;
        while (split < block.Length && (block[split] == block[split - 1] || block[split - 1] == block[split - 2]))
        {
            split++;
        }

        return split;
    }

    /// <summary>Computes the CRC of the bytes a block decompresses to, whose runs of 4 bytes are followed by the number of bytes to repeat.</summary>
    private uint ComputeCrc(ReadOnlySpan<byte> block)
    {
        _partCrc.Reset();
        var hashed = 0;
        var runLength = 1;
        Span<byte> run = stackalloc byte[byte.MaxValue];
        for (var i = 1; i < block.Length; i++)
        {
            runLength = block[i] == block[i - 1] ? runLength + 1 : 1;
            if (runLength is 4)
            {
                _partCrc.Append(block[hashed..(i + 1)]);
                i++;
                run[..block[i]].Fill(block[i - 1]);
                _partCrc.Append(run[..block[i]]);
                hashed = i + 1;

                // The next byte starts a run, even when it is equal to the length
                i++;
                runLength = 1;
            }
        }

        _partCrc.Append(block[hashed..]);
        return _partCrc.GetCurrentHashAsUInt32();
    }

    private static void Randomize(Span<byte> data)
    {
        var countdown = 0;
        var index = 0;
        for (var i = 0; i < data.Length; i++)
        {
            if (countdown is 0)
            {
                countdown = BZip2Constants.RandomNumbers[index];
                index = (index + 1) & 511;
            }

            countdown--;
            if (countdown is 1)
            {
                data[i] ^= 1;
            }
        }
    }
}
