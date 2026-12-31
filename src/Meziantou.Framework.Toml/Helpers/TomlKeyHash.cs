using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Meziantou.Framework.Toml.Helpers;

// The hash of the keys of a document. Most keys are a few bytes long: two multiplications hash them, where HashCode goes through
// each byte that does not fill an integer. The seeds are different in each process, so the keys that collide cannot be computed in
// advance.
internal static class TomlKeyHash
{
    private const int MaxFingerprintKeyLength = 24;

    private static readonly ulong Seed0 = CreateSeed();
    private static readonly ulong Seed1 = CreateSeed();
    private static readonly ulong Seed2 = CreateSeed();
    private static readonly ulong Seed3 = CreateSeed();

    public static int Compute(int parent, ReadOnlySpan<byte> key)
    {
        var length = key.Length;
        ulong first;
        ulong last;
        var state = Seed0;
        if (length <= 16)
        {
            // The two reads overlap, and cover every byte of the key
            if (length >= 8)
            {
                first = BinaryPrimitives.ReadUInt64LittleEndian(key);
                last = BinaryPrimitives.ReadUInt64LittleEndian(key[(length - 8)..]);
            }
            else if (length >= 4)
            {
                first = BinaryPrimitives.ReadUInt32LittleEndian(key);
                last = BinaryPrimitives.ReadUInt32LittleEndian(key[(length - 4)..]);
            }
            else if (length > 0)
            {
                first = ((ulong)key[0] << 16) | ((ulong)key[length >> 1] << 8) | key[length - 1];
                last = 0;
            }
            else
            {
                first = 0;
                last = 0;
            }
        }
        else
        {
            var remaining = key;
            while (remaining.Length > 16)
            {
                state = Mix(BinaryPrimitives.ReadUInt64LittleEndian(remaining) ^ Seed2, BinaryPrimitives.ReadUInt64LittleEndian(remaining[8..]) ^ state);
                remaining = remaining[16..];
            }

            first = BinaryPrimitives.ReadUInt64LittleEndian(key[(length - 16)..]);
            last = BinaryPrimitives.ReadUInt64LittleEndian(key[(length - 8)..]);
        }

        // The length tells apart the keys whose reads give the same values, such as "a" and "aa"
        var hash = Mix(first ^ Seed1, last ^ state);
        hash = Mix(hash ^ Seed3 ^ (uint)length, (uint)parent ^ Seed2);
        return (int)(hash ^ (hash >> 32));
    }

    // Tells apart most of the keys of a small table, which are compared one by one. The number of keys that have the same fingerprint
    // is limited by the size of the table, but a document can choose them: a long key, which is slow to compare, is hashed.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ComputeFingerprint(ReadOnlySpan<byte> key)
    {
        var length = key.Length;
        if (length > MaxFingerprintKeyLength)
        {
            return Compute(parent: 0, key);
        }

        return length == 0 ? 0 : key[0] | (key[length >> 1] << 8) | (key[length - 1] << 16) | (length << 24);
    }

    // One of 64 bits
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetFingerprintBit(int fingerprint) => 1UL << (int)((uint)fingerprint * 0x9E3779B1u >> 26);

    // Both halves of the 128-bit product
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Mix(ulong left, ulong right)
    {
        var high = Math.BigMul(left, right, out var low);
        return high ^ low;
    }

    private static ulong CreateSeed()
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        RandomNumberGenerator.Fill(bytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }
}
