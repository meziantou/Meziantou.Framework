using System.Buffers.Binary;
using System.IO.Hashing;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// The number of the records of an XZ index, and a hash of them. As in liblzma, the summary of the blocks is compared with
/// the one of the index, so that the memory does not grow with the number of blocks.
/// </summary>
internal sealed class XzBlockSummary
{
    private readonly XxHash128 _hash = new();

    public ulong Count { get; private set; }

    public void Add(ulong unpaddedSize, ulong uncompressedSize)
    {
        Span<byte> record = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(record, unpaddedSize);
        BinaryPrimitives.WriteUInt64LittleEndian(record[8..], uncompressedSize);
        _hash.Append(record);
        Count++;
    }

    public bool IsSameAs(XzBlockSummary other) => Count == other.Count && _hash.GetCurrentHashAsUInt128() == other._hash.GetCurrentHashAsUInt128();

    public void Reset()
    {
        _hash.Reset();
        Count = 0;
    }
}
