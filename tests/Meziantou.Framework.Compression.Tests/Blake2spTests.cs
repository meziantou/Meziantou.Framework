using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using Meziantou.Framework.Compression.Internals.Rar;

namespace Meziantou.Framework.Compression.Tests;

public sealed class Blake2spTests
{
    // The expected values come from Python's hashlib.blake2s with the tree parameters of BLAKE2sp (fanout 8, depth 2, inner size 32)
    [Theory]
    [InlineData(0, "dd0e891776933f43c7d032b08a917e25741f8aa9a12c12e1cac8801500f2ca4f")]
    [InlineData(512, "8d9e357863298dd8364b7caf4234317f8a49f180d788b7abffb521925f1e1ff1")]
    [InlineData(513, "8a4bc3330497e681f15daf24fc496044a1c32bf0a837a210399e1ae4af7e92be")]
    public void Hash_Modulo251(int length, string expected)
    {
        var data = new byte[length];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i % 251);
        }

        Assert.Equal(expected, Convert.ToHexStringLower(Blake2sp.Hash(data)));
    }

    [Fact]
    public void Hash_Abc()
    {
        Assert.Equal("70f75b58f1fecab821db43c88ad84edde5a52600616cd22517b7bb14d440a7d5", Convert.ToHexStringLower(Blake2sp.Hash("abc"u8)));
    }

    [Fact]
    public void Hash_Incremental()
    {
        var data = new byte[256 * 20];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)i;
        }

        // Append the data in chunks that do not align with the 64-byte blocks of the leaves
        var hash = new Blake2sp();
        var offset = 0;
        var size = 1;
        while (offset < data.Length)
        {
            var count = Math.Min(size, data.Length - offset);
            hash.Append(data.AsSpan(offset, count));
            offset += count;
            size = (size * 3) + 1;
        }

        Assert.Equal("804b2bbfd689bdb86037e7cf35fb6fdc3f9dfbb993dd63e9fd11fe79c576344e", Convert.ToHexStringLower(hash.GetHash()));
        Assert.Equal("804b2bbfd689bdb86037e7cf35fb6fdc3f9dfbb993dd63e9fd11fe79c576344e", Convert.ToHexStringLower(Blake2sp.Hash(data)));
    }

    // Blake2spFallbackTests runs this class again with instruction sets turned off: each setting must turn off what it is
    // meant to, otherwise that run silently tests the default paths a second time
    [Fact]
    public void InstructionSetsTurnedOffByTheEnvironmentAreOff()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_EnableHWIntrinsic") is "0" || Environment.GetEnvironmentVariable("DOTNET_EnableAVX2") is "0")
        {
            Assert.False(Avx2.IsSupported);
        }

        if (Environment.GetEnvironmentVariable("DOTNET_EnableAVX512") is "0")
        {
            Assert.False(Avx512F.VL.IsSupported);
        }

        if (Environment.GetEnvironmentVariable("DOTNET_EnableHWIntrinsic") is "0")
        {
            Assert.False(AdvSimd.Arm64.IsSupported);
        }
    }

    // The lengths around the stripes of 512 bytes and the 960 bytes that are pending until the end
    public static TheoryData<int> LargeLengths => [2047, 2048, 2049, 4096 + 448, 4096 + 449, 4096 + 960, 4096 + 961, 65536 + 13, (1024 * 1024) + 7];

    [Fact]
    public void Hash_MatchesReference_AllLengths()
    {
        var data = CreateData(1100, seed: 1);
        for (var length = 0; length <= data.Length; length++)
        {
            var span = data.AsSpan(0, length);
            var expected = Convert.ToHexStringLower(Blake2spReference.Hash(span));
            Assert.Equal((length, expected), (length, Convert.ToHexStringLower(Blake2sp.Hash(span))));
            Assert.Equal((length, expected), (length, Convert.ToHexStringLower(HashScalar(span))));
        }
    }

    [Theory]
    [MemberData(nameof(LargeLengths))]
    public void Hash_MatchesReference_LargeLengths(int length)
    {
        var data = CreateData(length, seed: length);
        var expected = Convert.ToHexStringLower(Blake2spReference.Hash(data));
        Assert.Equal(expected, Convert.ToHexStringLower(Blake2sp.Hash(data)));
        Assert.Equal(expected, Convert.ToHexStringLower(HashScalar(data)));
    }

    [Theory]
    [InlineData(1, 1100)]
    [InlineData(64, 4096)]
    [InlineData(1000, 1100)]
    [InlineData(2000, 20000)]
    public void Append_RandomChunks_MatchesReference(int maxChunkSize, int maxLength)
    {
#pragma warning disable CA5394 // Reproducible test data, not a secret
        var random = new Random(maxChunkSize);
        for (var iteration = 0; iteration < 50; iteration++)
        {
            var data = CreateData(random.Next(maxLength + 1), seed: iteration);
            var expected = Convert.ToHexStringLower(Blake2spReference.Hash(data));
            var hash = new Blake2sp();
            var scalar = new Blake2sp(vectorize: false);
            var offset = 0;
            while (offset < data.Length)
            {
                // Empty chunks too
                var count = Math.Min(random.Next(maxChunkSize + 1), data.Length - offset);
                hash.Append(data.AsSpan(offset, count));
                scalar.Append(data.AsSpan(offset, count));
                offset += count;
            }

            Assert.Equal((data.Length, expected), (data.Length, Convert.ToHexStringLower(hash.GetHash())));
            Assert.Equal((data.Length, expected), (data.Length, Convert.ToHexStringLower(scalar.GetHash())));
        }
#pragma warning restore CA5394
    }

    private static byte[] HashScalar(ReadOnlySpan<byte> data)
    {
        var hash = new Blake2sp(vectorize: false);
        hash.Append(data);
        return hash.GetHash();
    }

    private static byte[] CreateData(int length, int seed)
    {
#pragma warning disable CA5394 // Reproducible test data, not a secret
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
#pragma warning restore CA5394
    }

    [Fact]
    public void Rar29Sha1_MatchesSha1()
    {
        // Without the RAR 2.9 variant, the managed SHA-1 is the standard SHA-1
        var data = new byte[1000];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i * 7);
        }

        var sha1 = new Rar29Sha1();
        sha1.Append(data.AsSpan(0, 3));
        sha1.Append(data.AsSpan(3, 200));
        sha1.Append(data.AsSpan(203));
        var actual = new byte[20];
        sha1.GetHash(actual);
        using var reference = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA1);
        reference.AppendData(data);
        Assert.Equal(Convert.ToHexString(reference.GetHashAndReset()), Convert.ToHexString(actual));
    }

    /// <summary>The first implementation of BLAKE2sp, one leaf after the other without vectorization: the reference of the differential tests.</summary>
    private sealed class Blake2spReference
    {
        public const int HashSize = 32;
        private const int BlockSize = 64;
        private const int Leaves = 8;

        private readonly Blake2s[] _leaves = new Blake2s[Leaves];
        private int _stripeOffset;

        public Blake2spReference()
        {
            for (var i = 0; i < Leaves; i++)
            {
                _leaves[i] = new Blake2s(nodeOffset: (uint)i, nodeDepth: 0, lastNode: i == Leaves - 1);
            }
        }

        public static byte[] Hash(ReadOnlySpan<byte> data)
        {
            var hash = new Blake2spReference();
            hash.Append(data);
            return hash.GetHash();
        }

        public void Append(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                var leaf = _stripeOffset / BlockSize;
                var count = Math.Min(data.Length, BlockSize - (_stripeOffset % BlockSize));
                _leaves[leaf].Append(data[..count]);
                data = data[count..];
                _stripeOffset = (_stripeOffset + count) % (BlockSize * Leaves);
            }
        }

        public byte[] GetHash()
        {
            var root = new Blake2s(nodeOffset: 0, nodeDepth: 1, lastNode: true);
            Span<byte> digest = stackalloc byte[HashSize];
            foreach (var leaf in _leaves)
            {
                leaf.Finish(digest);
                root.Append(digest);
            }

            var result = new byte[HashSize];
            root.Finish(result);
            return result;
        }

        /// <summary>A BLAKE2s node of the BLAKE2sp tree (fanout 8, depth 2, inner length 32).</summary>
        private sealed class Blake2s
        {
            private static readonly uint[] Iv = [0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19];

            private static readonly byte[] Sigma =
            [
                0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
                14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
                11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
                7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
                9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
                2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
                12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
                13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
                6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
                10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
            ];

            private readonly uint[] _h = new uint[8];
            private readonly byte[] _buffer = new byte[BlockSize];
            private readonly bool _lastNode;
            private int _bufferLength;
            private ulong _counter;

            public Blake2s(uint nodeOffset, byte nodeDepth, bool lastNode)
            {
                _lastNode = lastNode;
                Iv.CopyTo(_h, 0);

                // Parameter block: digest length 32, key length 0, fanout 8, depth 2, leaf length 0, node offset, node depth, inner length 32
                _h[0] ^= 32u | (8u << 16) | (2u << 24);
                _h[2] ^= nodeOffset;
                _h[3] ^= ((uint)nodeDepth << 16) | (32u << 24);
            }

            public void Append(ReadOnlySpan<byte> data)
            {
                while (!data.IsEmpty)
                {
                    // The last block is kept until more data come: it is compressed with the final flag
                    if (_bufferLength == BlockSize)
                    {
                        _counter += BlockSize;
                        Compress(_buffer, final: false);
                        _bufferLength = 0;
                    }

                    var count = Math.Min(data.Length, BlockSize - _bufferLength);
                    data[..count].CopyTo(_buffer.AsSpan(_bufferLength));
                    _bufferLength += count;
                    data = data[count..];
                }
            }

            public void Finish(Span<byte> digest)
            {
                _counter += (ulong)_bufferLength;
                _buffer.AsSpan(_bufferLength).Clear();
                Compress(_buffer, final: true);
                for (var i = 0; i < 8; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(digest[(i * 4)..], _h[i]);
                }
            }

            private void Compress(ReadOnlySpan<byte> block, bool final)
            {
                Span<uint> m = stackalloc uint[16];
                for (var i = 0; i < 16; i++)
                {
                    m[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(i * 4)..]);
                }

                Span<uint> v = stackalloc uint[16];
                _h.CopyTo(v);
                Iv.CopyTo(v[8..]);
                v[12] ^= (uint)_counter;
                v[13] ^= (uint)(_counter >> 32);
                if (final)
                {
                    v[14] = ~v[14];
                    if (_lastNode)
                    {
                        v[15] = ~v[15];
                    }
                }

                for (var round = 0; round < 10; round++)
                {
                    var s = Sigma.AsSpan(round * 16, 16);
                    G(v, 0, 4, 8, 12, m[s[0]], m[s[1]]);
                    G(v, 1, 5, 9, 13, m[s[2]], m[s[3]]);
                    G(v, 2, 6, 10, 14, m[s[4]], m[s[5]]);
                    G(v, 3, 7, 11, 15, m[s[6]], m[s[7]]);
                    G(v, 0, 5, 10, 15, m[s[8]], m[s[9]]);
                    G(v, 1, 6, 11, 12, m[s[10]], m[s[11]]);
                    G(v, 2, 7, 8, 13, m[s[12]], m[s[13]]);
                    G(v, 3, 4, 9, 14, m[s[14]], m[s[15]]);
                }

                for (var i = 0; i < 8; i++)
                {
                    _h[i] ^= v[i] ^ v[i + 8];
                }
            }

            private static void G(Span<uint> v, int a, int b, int c, int d, uint x, uint y)
            {
                v[a] = v[a] + v[b] + x;
                v[d] = BitOperations.RotateRight(v[d] ^ v[a], 16);
                v[c] += v[d];
                v[b] = BitOperations.RotateRight(v[b] ^ v[c], 12);
                v[a] = v[a] + v[b] + y;
                v[d] = BitOperations.RotateRight(v[d] ^ v[a], 8);
                v[c] += v[d];
                v[b] = BitOperations.RotateRight(v[b] ^ v[c], 7);
            }
        }
    }
}
