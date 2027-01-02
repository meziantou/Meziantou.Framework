using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The hash of the format, SHA-1. It identifies the fragments, and detects the errors.</summary>
[SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "The format uses SHA-1")]
internal static class ZpaqHash
{
    public const int Length = SHA1.HashSizeInBytes;

    public static void Compute(ReadOnlySpan<byte> data, Span<byte> destination) => SHA1.HashData(data, destination);

    public static bool Matches(ReadOnlySpan<byte> data, ReadOnlySpan<byte> expected)
    {
        Span<byte> hash = stackalloc byte[Length];
        Compute(data, hash);
        return hash.SequenceEqual(expected);
    }

    public static IncrementalHash CreateIncremental() => IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
}
