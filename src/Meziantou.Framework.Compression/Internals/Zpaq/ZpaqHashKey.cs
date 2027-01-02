using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The hash of a fragment, as the key of a dictionary.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ZpaqHashKey(ulong Part1, ulong Part2, uint Part3)
{
    public static ZpaqHashKey Create(ReadOnlySpan<byte> hash)
    {
        return new(BinaryPrimitives.ReadUInt64LittleEndian(hash), BinaryPrimitives.ReadUInt64LittleEndian(hash[8..]), BinaryPrimitives.ReadUInt32LittleEndian(hash[16..]));
    }

    // The bits of a hash are random
    public override int GetHashCode() => (int)Part1;
}
