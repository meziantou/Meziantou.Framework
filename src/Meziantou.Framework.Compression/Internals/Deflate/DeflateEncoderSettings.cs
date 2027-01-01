// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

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

    /// <summary>
    /// Gets a value indicating whether a segment can continue the last block of the previous one, when its Huffman codes suit the
    /// data: it avoids a description of the codes per segment, which is most of the output for data made of long runs.
    /// </summary>
    public bool ContinueBlocks { get; init; }

    /// <summary>
    /// Gets a value indicating whether the matches of a segment where they save little are also chosen from the prices of its
    /// literals, and the smallest choice is kept. The short matches of noisy data, such as the filtered rows of a photograph, cost
    /// more than literals, but the prices of a first choice that uses them make them look cheap to the next passes.
    /// </summary>
    public bool TryLiterals { get; init; }

    /// <summary>
    /// Gets the parameters of <see cref="System.IO.Compression.CompressionLevel.SmallestSize"/>. The long matches give most of
    /// the gain; more passes, or smaller units, take up to twice the time for about 0.3% less.
    /// </summary>
    public static DeflateEncoderSettings SmallestSize { get; } = new() { NiceLength = 258, Depth = 24, SplitPasses = 0, SplitUnitLength = 1 << 12, BlockPasses = 1, ContinueBlocks = true };

    /// <summary>Gets the parameters of a level of 7-Zip, from 1, which give at most about its size in about its time or less.</summary>
    public static DeflateEncoderSettings FromSevenZipLevel(int level) => level switch
    {
        >= 9 => new() { NiceLength = 258, Depth = 128, SplitPasses = 2, SplitUnitLength = 1 << 10, BlockPasses = 8 },
        >= 7 => new() { NiceLength = 64, Depth = 48, SplitPasses = 1, SplitUnitLength = 1 << 11, BlockPasses = 3 },
        >= 5 => new() { NiceLength = 48, Depth = 24, SplitPasses = 0, SplitUnitLength = 1 << 12, BlockPasses = 1 },
        _ => new() { NiceLength = 32, Depth = 8, SplitPasses = 0, SplitUnitLength = 1 << 12, BlockPasses = 1 },
    };
}
