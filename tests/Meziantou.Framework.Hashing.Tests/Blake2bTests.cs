using System.Security.Cryptography;

namespace Meziantou.Framework.Hashing.Tests;

// BLAKE2b (RFC 7693)
public sealed class Blake2bTests
{
    [Fact]
    public void Hash_Abc()
    {
        // https://www.rfc-editor.org/rfc/rfc7693#appendix-A
        var digest = new byte[64];
        Blake2b.HashData("abc"u8, digest);
        Assert.Equal("ba80a53f981c4d0d6a2797b69f12f6e94c212f14685ac4b74b12bb6fdbffa2d17d87c5392aab792dc252d5de4533cc9518d38aa8dbf1925ab92386edd4009923", Convert.ToHexStringLower(digest));
    }

    // The expected values are computed by hashlib.blake2b of Python
    [Theory]
    [InlineData(0, 64, "786a02f742015903c6c6fd852552d272912f4740e15847618a86e217f71f5419d25e1031afee585313896444934eb04b903a685b1448b755d56f701afe9be2ce")]
    [InlineData(1, 1, "a1")]
    [InlineData(127, 32, "f2fe67ff342e21b8f45e8f2e0bcd1d9243245d50ee6c78042e9c491388791c72")]
    [InlineData(128, 64, "2319e3789c47e2daa5fe807f61bec2a1a6537fa03f19ff32e87eecbfd64b7e0e8ccff439ac333b040f19b0c4ddd11a61e24ac1fe0f10a039806c5dcc0da3d115")]
    [InlineData(129, 48, "a95db6e5ccd191793ad20179bfd63e8c7aedf0cc1084549f73127e3fccc738b405ac2a93d692e76214320089121073e5")]
    [InlineData(256, 64, "93463ac058b6163eb43be3f5bb32b28541498f4e3366f1effe253ad44e1e076e41c3616046027c82a7124f8f4746668ad10b12e8e25a95ac8f3151df01cd5a93")]
    [InlineData(1000, 17, "825409d4f8f96ba454bab52cc819d5e720")]
    public void Hash_Lengths(int length, int hashSize, string expected)
    {
        var data = Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();
        var digest = new byte[hashSize];
        Blake2b.HashData(data, digest);
        Assert.Equal(expected, Convert.ToHexStringLower(digest));
        Assert.Equal(expected, Convert.ToHexStringLower(Blake2b.HashData(data, hashSize)));

        // The same digest when the data is appended in parts that are smaller than a block, of a block or larger
        using var blake2b = new Blake2b(hashSize);
        foreach (var partLength in (int[])[1, 7, 127, 128, 129, 300])
        {
            for (var i = 0; i < length; i += partLength)
            {
                blake2b.AppendData(data.AsSpan(i, Math.Min(partLength, length - i)));
            }

            var incremental = new byte[hashSize];
            blake2b.GetHashAndReset(incremental);
            Assert.Equal(expected, Convert.ToHexStringLower(incremental));
        }

        // A part of the block size after a partial block
        if (length > 3)
        {
            blake2b.AppendData(data.AsSpan(0, 3));
            blake2b.AppendData(data.AsSpan(3));
            Assert.Equal(expected, Convert.ToHexStringLower(blake2b.GetHashAndReset()));
        }
    }

    [Fact]
    public void Blake2b_Usage()
    {
        #region Blake2b_Usage
        // A digest of 32 bytes (BLAKE2b-256); the default size is 64 bytes (BLAKE2b-512)
        var digest = Blake2b.HashData("abc"u8, hashSize: 32);

        // The same digest, with the data appended in several parts
        using var blake2b = new Blake2b(hashSize: 32);
        blake2b.AppendData("a"u8);
        blake2b.AppendData("bc"u8);
        Assert.Equal(digest, blake2b.GetHashAndReset());
        #endregion
    }

    // The key is 00 01 02 .., the salt 80 81 .. and the personalization string 40 41 ..: the first rows are test vectors of the
    // BLAKE2 project (blake2b-kat.txt), and all the values are computed by hashlib.blake2b of Python
    [Theory]
    [InlineData(0, 64, 64, 0, 0, "10ebb67700b1868efb4417987acf4690ae9d972fb7a590c2f02871799aaa4786b5e996e8f0f4eb981fc214b005f42d2ff4233499391653df7aefcbc13fc51568")]
    [InlineData(1, 64, 64, 0, 0, "961f6dd1e4dd30f63901690c512e78e4b45e4742ed197c3c5e45c549fd25f2e4187b0bc9fe30492b16b0d0bc4ef9b0f34c7003fac09a5ef1532e69430234cebd")]
    [InlineData(3, 32, 16, 0, 0, "d9ee8ce577dcfe6b083fd02d89e5140c944d9dbc8be3eb1cb695fd67d6e67aa2")]
    [InlineData(128, 64, 1, 16, 16, "32b0ba59598ac7be3de827ca0be4f12c5c6e912cc7d641a351303d338890bc15a2f44879a2f8b5de3e0daadfa4b17f473a9df744427b51969c3a6c373a60b406")]
    [InlineData(129, 20, 0, 8, 5, "56d536179765427c70f98b406c96507c2efd5d96")]
    [InlineData(0, 16, 0, 0, 16, "9a64f729b1a948c08f50d629afabd801")]
    [InlineData(1000, 48, 33, 16, 3, "0fd00888bfec90f08759e9655553dca703fdf07605010c3144094ed599a1b4db5f8c10d0f4e7debb3cfd2bc430f01b2f")]
    public async Task Hash_KeySaltAndPersonalization(int length, int hashSize, int keyLength, int saltLength, int personalizationLength, string expected)
    {
        var data = Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();
        var key = Enumerable.Range(0, keyLength).Select(i => (byte)i).ToArray();
        var salt = Enumerable.Range(0x80, saltLength).Select(i => (byte)i).ToArray();
        var personalization = Enumerable.Range(0x40, personalizationLength).Select(i => (byte)i).ToArray();
        Assert.Equal(expected, Convert.ToHexStringLower(Blake2b.HashData(data, hashSize, key, salt, personalization)));

        var destination = new byte[hashSize];
        Blake2b.HashData(data, destination, key, salt, personalization);
        Assert.Equal(expected, Convert.ToHexStringLower(destination));

        Assert.Equal(expected, Convert.ToHexStringLower(Blake2b.HashData(new MemoryStream(data), hashSize, key, salt, personalization)));
        Assert.Equal(expected, Convert.ToHexStringLower(await Blake2b.HashDataAsync(new MemoryStream(data), hashSize, key, salt, personalization, global::Xunit.TestContext.Current.CancellationToken)));

        // The reset restores the key: the second digest is the same
        using var blake2b = new Blake2b(hashSize, key, salt, personalization);
        for (var iteration = 0; iteration < 2; iteration++)
        {
            for (var i = 0; i < length; i += 7)
            {
                blake2b.AppendData(data.AsSpan(i, Math.Min(7, length - i)));
            }

            Assert.Equal(expected, Convert.ToHexStringLower(blake2b.GetHashAndReset()));
        }
    }

    [Fact]
    public void Blake2b_Keyed()
    {
        #region Blake2b_Keyed
        var key = RandomNumberGenerator.GetBytes(32);
        var message = "the message to authenticate"u8;

        // A code of 32 bytes. The personalization string separates the uses of the same key (at most 16 bytes).
        var code = Blake2b.HashData(message, hashSize: 32, key, personalization: "My Application"u8);

        // To verify a message, compute the code again and compare in constant time
        var expected = Blake2b.HashData(message, hashSize: 32, key, personalization: "My Application"u8);
        Assert.True(CryptographicOperations.FixedTimeEquals(code, expected));
        #endregion

        Assert.NotEqual(code, Blake2b.HashData(message, hashSize: 32, key));
        Assert.NotEqual(code, Blake2b.HashData(message, hashSize: 32));
    }

    [Fact]
    public void KeySaltAndPersonalization_TooLong_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>("key", () => new Blake2b(32, new byte[65]));
        Assert.Throws<ArgumentOutOfRangeException>("salt", () => new Blake2b(32, [], new byte[17]));
        Assert.Throws<ArgumentOutOfRangeException>("personalization", () => new Blake2b(32, [], [], new byte[17]));
        Assert.Throws<ArgumentOutOfRangeException>("key", () => Blake2b.HashData([], 32, new byte[65]));
        Assert.Throws<ArgumentOutOfRangeException>("key", () => Blake2b.HashData([], new byte[32], new byte[65]));
        Assert.Throws<ArgumentOutOfRangeException>("key", () => Blake2b.HashData(Stream.Null, 32, new byte[65]));
        Assert.Throws<ArgumentOutOfRangeException>("hashSize", () => new Blake2b(65, [1]));
        Assert.Throws<ArgumentOutOfRangeException>("destination", () => Blake2b.HashData([], new byte[65], [1]));
    }

    [Fact]
    public void Dispose_ClearsTheKeyAndPreventsTheUseOfTheInstance()
    {
        var blake2b = new Blake2b(32, [1, 2, 3]);
        blake2b.Dispose();
        blake2b.Dispose();
        Assert.Throws<ObjectDisposedException>(() => blake2b.AppendData([1]));
        Assert.Throws<ObjectDisposedException>(() => blake2b.GetHashAndReset());
        Assert.Throws<ObjectDisposedException>(() => blake2b.GetHashAndReset(new byte[32]));
    }

    [Fact]
    public void GetHashAndReset_StartsANewDigestOfTheSameSize()
    {
        using var blake2b = new Blake2b(48);
        Assert.Equal(48, blake2b.HashSize);
        blake2b.AppendData([1, 2, 3]);
        Assert.Equal(Blake2b.HashData([1, 2, 3], 48), blake2b.GetHashAndReset());

        blake2b.AppendData([4, 5]);
        Assert.Equal(Blake2b.HashData([4, 5], 48), blake2b.GetHashAndReset());
        Assert.Equal(Blake2b.HashData([], 48), blake2b.GetHashAndReset());
    }

    [Fact]
    public void DefaultHashSize_Is64()
    {
        using var blake2b = new Blake2b();
        Assert.Equal(64, blake2b.HashSize);
        Assert.HasCount(64, Blake2b.HashData("abc"u8));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65)]
    public void Constructor_InvalidHashSize_Throws(int size)
    {
        Assert.Throws<ArgumentOutOfRangeException>("hashSize", () => new Blake2b(size));
        Assert.Throws<ArgumentOutOfRangeException>("hashSize", () => Blake2b.HashData([], size));
        Assert.Throws<ArgumentOutOfRangeException>("destination", () => Blake2b.HashData([], new byte[size]));
    }

    [Fact]
    public void GetHashAndReset_DestinationOfAnotherLength_Throws()
    {
        using var blake2b = new Blake2b(32);
        Assert.Throws<ArgumentException>("destination", () => blake2b.GetHashAndReset(new byte[31]));
    }
}
