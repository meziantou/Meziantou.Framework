using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// The encryption of a ZPAQ archive: AES-256 in CTR mode, over the whole archive. The archive starts with a salt of 32 bytes.
/// The key is derived from the SHA-256 of the password and from the salt with scrypt. Nothing authenticates the data.
/// </summary>
internal sealed class ZpaqCipher : IDisposable
{
    public const int SaltLength = 32;

    private const int BlockLength = 16;
    private const int ChunkLength = 4096;
    private const int ScryptBlockSize = 8;
    private const int ScryptCost = 16384;
    private const int KeyLength = 32;

    private readonly Aes _aes;
    private readonly byte[] _salt;

    [UnsupportedOSPlatform("browser")]
    private ZpaqCipher(byte[] key, byte[] salt)
    {
        _aes = Aes.Create();
        _aes.Key = key;
        _salt = salt;
    }

    /// <summary>Gets the salt, the first bytes of the archive.</summary>
    public ReadOnlySpan<byte> Salt => _salt;

    /// <param name="password">The password.</param>
    /// <param name="salt">The first 32 bytes of the archive.</param>
    /// <exception cref="PlatformNotSupportedException">The platform is the browser.</exception>
    public static ZpaqCipher Create(string password, ReadOnlySpan<byte> salt)
    {
        // AES is not available on the browser (WebAssembly)
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("AES encryption is not supported on the browser.");

        var key = DeriveKey(SHA256.HashData(Encoding.UTF8.GetBytes(password)), salt, ScryptCost, ScryptBlockSize, KeyLength);
        return new ZpaqCipher(key, salt.ToArray());
    }

    /// <summary>Creates a salt whose first byte tells that the archive is encrypted: an archive that is not encrypted starts with <c>7</c> or <c>z</c>.</summary>
    public static byte[] CreateSalt()
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        if (!IsEncrypted(salt))
        {
            salt[0] ^= 0x80;
        }

        return salt;
    }

    /// <summary>Gets a value indicating whether an archive that starts with these bytes can be encrypted.</summary>
    public static bool IsEncrypted(ReadOnlySpan<byte> header) => header.Length >= SaltLength && header[0] is not ((byte)'7' or (byte)'z');

    /// <summary>Encrypts or decrypts data.</summary>
    /// <param name="data">The data.</param>
    /// <param name="position">The position of the data in the archive, the salt included.</param>
    public void Transform(Span<byte> data, long position)
    {
        Span<byte> keyStream = stackalloc byte[ChunkLength];
        while (!data.IsEmpty)
        {
            var offset = (int)(position % BlockLength);
            var length = Math.Min(data.Length, ChunkLength - offset);
            var blocks = keyStream[..((offset + length + BlockLength - 1) / BlockLength * BlockLength)];
            var index = (ulong)position / BlockLength;
            for (var i = 0; i < blocks.Length; i += BlockLength)
            {
                _salt.AsSpan(0, 8).CopyTo(blocks[i..]);
                BinaryPrimitives.WriteUInt64BigEndian(blocks[(i + 8)..], index);
                index++;
            }

            _aes.EncryptEcb(blocks, blocks, PaddingMode.None);
            Xor(data[..length], blocks.Slice(offset, length));
            data = data[length..];
            position += length;
        }
    }

    private static void Xor(Span<byte> data, ReadOnlySpan<byte> keyStream)
    {
        var i = 0;
        for (; i <= data.Length - Vector<byte>.Count; i += Vector<byte>.Count)
        {
            var destination = data.Slice(i, Vector<byte>.Count);
            (new Vector<byte>(destination) ^ new Vector<byte>(keyStream.Slice(i, Vector<byte>.Count))).CopyTo(destination);
        }

        for (; i < data.Length; i++)
        {
            data[i] ^= keyStream[i];
        }
    }

    /// <summary>Derives a key with scrypt (RFC 7914), without parallelization.</summary>
    /// <param name="password">The password.</param>
    /// <param name="salt">The salt.</param>
    /// <param name="cost">The number of blocks of the memory: a power of 2.</param>
    /// <param name="blockSize">The size of a block, in units of 128 bytes.</param>
    /// <param name="length">The length of the key.</param>
    internal static byte[] DeriveKey(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int cost, int blockSize, int length)
    {
        var bytes = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations: 1, HashAlgorithmName.SHA256, 128 * blockSize);
        var words = 32 * blockSize;
        var x = new uint[words];
        for (var i = 0; i < words; i++)
        {
            x[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4));
        }

        var y = new uint[words];
        var memory = new uint[words * cost];
        for (var i = 0; i < cost; i++)
        {
            x.CopyTo(memory.AsSpan(i * words));
            MixBlock(x, y);
            (x, y) = (y, x);
        }

        for (var i = 0; i < cost; i++)
        {
            var index = (int)(x[words - 16] & (uint)(cost - 1));
            var block = memory.AsSpan(index * words, words);
            for (var j = 0; j < words; j++)
            {
                x[j] ^= block[j];
            }

            MixBlock(x, y);
            (x, y) = (y, x);
        }

        for (var i = 0; i < words; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), x[i]);
        }

        return Rfc2898DeriveBytes.Pbkdf2(password, bytes, iterations: 1, HashAlgorithmName.SHA256, length);
    }

    private static void MixBlock(ReadOnlySpan<uint> input, Span<uint> output)
    {
        Span<uint> x = stackalloc uint[16];
        input[^16..].CopyTo(x);
        for (var i = 0; i < input.Length; i += 16)
        {
            for (var j = 0; j < 16; j++)
            {
                x[j] ^= input[i + j];
            }

            Salsa20(x);

            // The even blocks come first
            x.CopyTo(output[((i / 32 * 16) + ((i & 16) is 0 ? 0 : input.Length / 2))..]);
        }
    }

    /// <summary>The Salsa20/8 core.</summary>
    private static void Salsa20(Span<uint> block)
    {
        Span<uint> x = stackalloc uint[16];
        block.CopyTo(x);
        for (var i = 0; i < 4; i++)
        {
            QuarterRound(ref x[0], ref x[4], ref x[8], ref x[12]);
            QuarterRound(ref x[5], ref x[9], ref x[13], ref x[1]);
            QuarterRound(ref x[10], ref x[14], ref x[2], ref x[6]);
            QuarterRound(ref x[15], ref x[3], ref x[7], ref x[11]);
            QuarterRound(ref x[0], ref x[1], ref x[2], ref x[3]);
            QuarterRound(ref x[5], ref x[6], ref x[7], ref x[4]);
            QuarterRound(ref x[10], ref x[11], ref x[8], ref x[9]);
            QuarterRound(ref x[15], ref x[12], ref x[13], ref x[14]);
        }

        for (var i = 0; i < 16; i++)
        {
            block[i] += x[i];
        }
    }

    private static void QuarterRound(ref uint a, ref uint b, ref uint c, ref uint d)
    {
        b ^= BitOperations.RotateLeft(a + d, 7);
        c ^= BitOperations.RotateLeft(b + a, 9);
        d ^= BitOperations.RotateLeft(c + b, 13);
        a ^= BitOperations.RotateLeft(d + c, 18);
    }

    public void Dispose() => _aes.Dispose();
}
