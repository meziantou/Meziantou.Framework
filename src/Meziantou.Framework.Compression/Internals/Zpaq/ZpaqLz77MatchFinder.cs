using System.Numerics;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Finds the previous occurrences of the data of a block.</summary>
internal abstract class ZpaqLz77MatchFinder
{
    /// <summary>Finds the best match at a position, or after it.</summary>
    /// <param name="position">The position.</param>
    /// <param name="hasLiterals">Whether literals precede the position: adding others to them costs less.</param>
    public abstract ZpaqLz77Match Find(int position, bool hasLiterals);

    /// <summary>Moves after bytes that are encoded.</summary>
    public abstract void Advance(int position, int length);

    protected static int GetMatchLength(ReadOnlySpan<byte> data, int position, int candidate)
    {
        return data[position..].CommonPrefixLength(data[candidate..]);
    }

    protected static int GetBitLength(int value) => 32 - BitOperations.LeadingZeroCount((uint)value);
}
