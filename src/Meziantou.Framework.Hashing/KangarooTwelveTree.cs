using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Hashing;

/// <summary>
/// The tree of KangarooTwelve (RFC 9861 §3.2) over S = M || C || length_encode(|C|), received in any number of calls. When S
/// fits in a chunk, the output is TurboSHAKE(S, 0x07, L). Otherwise, the first chunk S_0 is absorbed in the final node,
/// followed by 0x03 0x00^7; each other chunk S_i is a leaf whose chaining value TurboSHAKE(S_i, 0x0B, 32 or 64) is absorbed
/// in the final node; the final node ends with length_encode(n - 1) || 0xFF 0xFF and is squeezed with the domain separation
/// byte 0x06.
/// </summary>
/// <remarks>The struct is mutable: it must be passed by reference.</remarks>
[StructLayout(LayoutKind.Auto)]
internal struct KangarooTwelveTree
{
    /// <summary>The size of a chunk, in bytes (RFC 9861 §3.2).</summary>
    public const int ChunkSize = 8192;

    public const byte LeafDomainSeparation = 0x0B;
    private const byte SingleNodeDomainSeparation = 0x07;
    private const byte FinalNodeDomainSeparation = 0x06;

    private readonly int _rate;
    private readonly int _chainingValueLength;

    // The single node or the final node: the two only differ by the domain separation byte, which is used at the end
    private KeccakSponge _root;
    private KeccakSponge _leaf;

    // The number of bytes of the current chunk: the first one until _hasLeaves is set, then a leaf. A leaf is closed as soon
    // as it is complete.
    private int _chunkPosition;
    private bool _hasLeaves;
    private ulong _leafCount;

    public KangarooTwelveTree(int securityStrength)
    {
        _rate = Keccak.GetRate(securityStrength);
        _chainingValueLength = securityStrength == 128 ? 32 : 64;
        _root = new KeccakSponge(_rate, SingleNodeDomainSeparation, rounds: 12);
    }

    /// <summary>Gets a value indicating whether the output is being squeezed: no more data can be absorbed.</summary>
    public readonly bool IsSqueezing => _root.IsSqueezing;

    public void Absorb(ReadOnlySpan<byte> data)
    {
        if (!_hasLeaves)
        {
            var count = Math.Min(ChunkSize - _chunkPosition, data.Length);
            _root.Absorb(data[..count]);
            _chunkPosition += count;
            data = data[count..];
            if (data.IsEmpty)
                return;

            // More data follows the first chunk
            _root.Absorb([0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
            _root.DomainSeparation = FinalNodeDomainSeparation;
            _hasLeaves = true;
            _chunkPosition = 0;
        }

        while (!data.IsEmpty)
        {
            if (_chunkPosition == 0)
            {
                var hashed = AbsorbWholeLeaves(data);
                if (hashed != 0)
                {
                    data = data[hashed..];
                    continue;
                }

                _leaf = new KeccakSponge(_rate, LeafDomainSeparation, rounds: 12);
            }

            var count = Math.Min(ChunkSize - _chunkPosition, data.Length);
            _leaf.Absorb(data[..count]);
            _chunkPosition += count;
            data = data[count..];
            if (_chunkPosition == ChunkSize)
            {
                CloseLeaf();
            }
        }
    }

    /// <summary>Absorbs the end of S, the customization string C and its length, then ends the tree. The output can then be read with <see cref="Squeeze"/>.</summary>
    public void Finish(ReadOnlySpan<byte> customization)
    {
        Absorb(customization);
        Span<byte> suffix = stackalloc byte[11];
        Absorb(suffix[..Keccak.LengthEncode((ulong)customization.Length, suffix)]);

        if (!_hasLeaves)
            return;

        if (_chunkPosition != 0)
        {
            CloseLeaf();
        }

        var length = Keccak.LengthEncode(_leafCount, suffix);
        suffix[length] = 0xFF;
        suffix[length + 1] = 0xFF;
        _root.Absorb(suffix[..(length + 2)]);
    }

    public void Squeeze(Span<byte> output) => _root.Squeeze(output);

    /// <summary>Clears the state, which may depend on secret data. The tree cannot be used anymore.</summary>
    public void Clear()
    {
        _root.Clear();
        _leaf.Clear();
    }

    private void CloseLeaf()
    {
        Span<byte> chainingValue = stackalloc byte[64];
        chainingValue = chainingValue[.._chainingValueLength];
        _leaf.Squeeze(chainingValue);
        _root.Absorb(chainingValue);
        _leafCount++;
        _chunkPosition = 0;
    }

    /// <summary>Hashes the leaves at the start of <paramref name="data"/> several at a time, and returns the number of bytes hashed: 0 when there is not enough data, or no vector instructions.</summary>
    private int AbsorbWholeLeaves(ReadOnlySpan<byte> data)
    {
        if (KeccakAvx512Operations.IsSupported && data.Length >= ChunkSize * KeccakAvx512Operations.StateCount)
            return AbsorbWholeLeaves<KeccakAvx512Operations, Vector512<ulong>>(data);

        if (KeccakAvx2Operations.IsSupported && data.Length >= ChunkSize * KeccakAvx2Operations.StateCount)
            return AbsorbWholeLeaves<KeccakAvx2Operations, Vector256<ulong>>(data);

#if NET11_0_OR_GREATER
        if (KeccakArmSha3Operations.IsSupported)
            return data.Length >= ChunkSize * KeccakArmSha3Operations.StateCount ? AbsorbWholeLeaves<KeccakArmSha3Operations, Vector128<ulong>>(data) : 0;
#endif

        if (KeccakAdvSimdOperations.IsSupported && data.Length >= ChunkSize * KeccakAdvSimdOperations.StateCount)
            return AbsorbWholeLeaves<KeccakAdvSimdOperations, Vector128<ulong>>(data);

        return 0;
    }

    private int AbsorbWholeLeaves<TOperations, TVector>(ReadOnlySpan<byte> data)
        where TOperations : struct, IKeccakOperations<TVector>
        where TVector : struct
    {
        // At most 8 leaves with a chaining value of 64 bytes
        Span<byte> chainingValues = stackalloc byte[512];
        chainingValues = chainingValues[..(TOperations.StateCount * _chainingValueLength)];
        var size = ChunkSize * TOperations.StateCount;
        var hashed = 0;
        while (data.Length - hashed >= size)
        {
            KeccakVectorPermutation.HashLeaves<TOperations, TVector>(data.Slice(hashed, size), _rate, chainingValues);
            _root.Absorb(chainingValues);
            _leafCount += (ulong)TOperations.StateCount;
            hashed += size;
        }

        return hashed;
    }
}
