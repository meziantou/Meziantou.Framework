namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>A block of fragments.</summary>
internal sealed class ZpaqDataBlock
{
    private readonly int[] _ends;
    private readonly byte[] _hashes;

    /// <param name="position">The position of the block in the archive.</param>
    /// <param name="firstFragment">The identifier of the first fragment.</param>
    /// <param name="ends">The position, in the decoded block, of the end of each fragment.</param>
    /// <param name="hashes">The SHA-1 of the fragments.</param>
    public ZpaqDataBlock(long position, long firstFragment, int[] ends, byte[] hashes)
    {
        Position = position;
        FirstFragment = firstFragment;
        _ends = ends;
        _hashes = hashes;
    }

    public long Position { get; }

    public long FirstFragment { get; }

    public int FragmentCount => _ends.Length;

    /// <summary>Gets the number of bytes of the fragments.</summary>
    public int Length => _ends.Length is 0 ? 0 : _ends[^1];

    public int GetStart(int index) => index is 0 ? 0 : _ends[index - 1];

    public int GetLength(int index) => _ends[index] - GetStart(index);

    public ReadOnlySpan<byte> GetHash(int index) => _hashes.AsSpan(index * ZpaqBlockReader.HashLength, ZpaqBlockReader.HashLength);
}
