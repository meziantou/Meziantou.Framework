namespace Meziantou.Framework.Compression.Internals.Deflate;

/// <summary>The parameters of <see cref="OptimalDeflateEncoder"/>.</summary>
internal sealed record DeflateEncoderSettings
{
    /// <summary>Gets the length from which a match is good enough to stop the search, and to skip the positions it covers.</summary>
    public required int NiceLength { get; init; }

    /// <summary>Gets the maximum number of candidates to check per position.</summary>
    public required int Depth { get; init; }

    /// <summary>Gets the number of times the matches are chosen to refine the prices before the data is split into blocks.</summary>
    public required int SplitPasses { get; init; }

    /// <summary>Gets the length of the parts the blocks are made of: a smaller one gives a better split.</summary>
    public required int SplitUnitLength { get; init; }

    /// <summary>Gets the maximum number of times the matches of a block are chosen, with the Huffman codes of the previous pass.</summary>
    public required int BlockPasses { get; init; }

    /// <summary>Gets the parameters of a level of 7-Zip, from 1, which give at most about its size in about its time or less.</summary>
    public static DeflateEncoderSettings FromSevenZipLevel(int level) => level switch
    {
        >= 9 => new() { NiceLength = 258, Depth = 128, SplitPasses = 2, SplitUnitLength = 1 << 10, BlockPasses = 8 },
        >= 7 => new() { NiceLength = 64, Depth = 48, SplitPasses = 1, SplitUnitLength = 1 << 11, BlockPasses = 3 },
        >= 5 => new() { NiceLength = 48, Depth = 24, SplitPasses = 0, SplitUnitLength = 1 << 12, BlockPasses = 1 },
        _ => new() { NiceLength = 32, Depth = 8, SplitPasses = 0, SplitUnitLength = 1 << 12, BlockPasses = 1 },
    };
}
