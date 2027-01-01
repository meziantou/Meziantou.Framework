// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>The number of times each symbol is used: the literals and the lengths, then the distances.</summary>
internal static class DeflateSymbolCounts
{
    /// <summary>The number of symbols of the 2 alphabets.</summary>
    public const int Length = DeflateConstants.LiteralLengthSymbolCount + DeflateConstants.DistanceSymbolCount;

    public static Span<int> LiteralsAndLengths(Span<int> counts) => counts[..DeflateConstants.LiteralLengthSymbolCount];

    public static Span<int> Distances(Span<int> counts) => counts.Slice(DeflateConstants.LiteralLengthSymbolCount, DeflateConstants.DistanceSymbolCount);
}
