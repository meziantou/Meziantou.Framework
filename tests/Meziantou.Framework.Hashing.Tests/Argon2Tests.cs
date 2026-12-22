using System.Runtime.Intrinsics;
using System.Security.Cryptography;

namespace Meziantou.Framework.Hashing.Tests;

// Argon2 (RFC 9106)
public sealed class Argon2Tests
{
    // https://www.rfc-editor.org/rfc/rfc9106#section-5, also in WPT WebCryptoAPI/derive_bits_keys/argon2_vectors.js
    [Theory]
    [InlineData("Argon2d", "512b391b6f1162975371d30919734294f868e3be3984f3c1a13a4db9fabe4acb")]
    [InlineData("Argon2i", "c814d9d1dc7f37aa13f0d77f2494bda1c8de6b016dd388d29952a4c4672b6ce8")]
    [InlineData("Argon2id", "0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659")]
    public void DeriveBytes_Rfc9106(string type, string expected)
    {
        var password = Enumerable.Repeat((byte)0x01, 32).ToArray();
        var nonce = Enumerable.Repeat((byte)0x02, 16).ToArray();
        var secret = Enumerable.Repeat((byte)0x03, 8).ToArray();
        var associatedData = Enumerable.Repeat((byte)0x04, 12).ToArray();
        var result = Argon2.DeriveBytes(Enum.Parse<Argon2Type>(type), password, nonce, parallelism: 4, memorySizeInKiB: 32, passes: 3, outputLength: 32, secret, associatedData);
        Assert.Equal(expected, Convert.ToHexStringLower(result));
    }

    // The expected values are computed by OpenSSL (openssl kdf ... ARGON2I/ARGON2D/ARGON2ID); the first ones are the test
    // vectors of the reference implementation (password "password", salt "somesalt", t = 2, m = 2^16, p = 1)
    [Theory]
    [InlineData("Argon2i", 0x13, 1, 65536, 2, "", "", 32, "c1628832147d9720c5bd1cfd61367078729f6dfb6f8fea9ff98158e0d7816ed0")]
    [InlineData("Argon2i", 0x10, 1, 65536, 2, "", "", 32, "f6c4db4a54e2a370627aff3db6176b94a2a209a62c8e36152711802f7b30c694")]
    [InlineData("Argon2id", 0x13, 1, 65536, 2, "", "", 32, "09316115d5cf24ed5a15a31a3ba326e5cf32edc24702987c02b6566f61913cf7")]
    [InlineData("Argon2d", 0x13, 1, 65536, 2, "", "", 32, "955e5d5b163a1b60bba35fc36d0496474fba4f6b59ad53628666f07fb2f93eaf")]
    [InlineData("Argon2id", 0x13, 3, 37, 1, "", "", 100, "0a4d9e55c70a3e77deeb4d1c636f22817f1b17a622017b77290ca78bdf8e66df4515bdb8d2d16ebfec9483e6c0bfd0554bb2792b66b3399b2c876ba51d293821ba32feefce9beef01f3abfc33afd1a4bb810d7c4715c417a979f24b53a12693aa7d9f85a")]
    [InlineData("Argon2d", 0x10, 2, 1000, 4, "", "", 64, "0061e7ed889702498408728dafcf90b0eb9f455efaa3dd47aaa5a9faf05e9afa0d74c55f7e77ab03275345a3c87b5603730fcbc2ab063e4fa87caf915773f763")]
    [InlineData("Argon2i", 0x13, 1, 300, 3, "key", "data", 65, "511195b44fe2bbc12d2ed3e7ed0aa3701aef8e48c163845d0fb07ec3c462e3394bb2d97dfdd0bbfe30aa9780efb2dca08415e5d93447b6f6b50144e95ce283b8de")]
    [InlineData("Argon2id", 0x13, 1, 8, 1, "", "", 4, "6b7a947d")]
    public void DeriveBytes_OpenSsl(string type, int version, int parallelism, int memoryKiB, int passes, string secret, string associatedData, int outputLength, string expected)
    {
        var result = Argon2.DeriveBytes(Enum.Parse<Argon2Type>(type), "password"u8, "somesalt"u8, parallelism, memoryKiB, passes, outputLength, Encoding.ASCII.GetBytes(secret), Encoding.ASCII.GetBytes(associatedData), (Argon2Version)version);
        Assert.Equal(expected, Convert.ToHexStringLower(result));
    }

    [Theory]
    [InlineData(0, 8, 1, 0x13, 32)]
    [InlineData(16777216, 134217728, 1, 0x13, 32)]
    [InlineData(4, 31, 1, 0x13, 32)]
    [InlineData(1, 8, 0, 0x13, 32)]
    [InlineData(1, 8, 1, 0x12, 32)]
    [InlineData(1, 8, 1, 0x13, 3)]
    [InlineData(1, -1, 1, 0x13, 32)]
    public void DeriveBytes_InvalidParameters_Throws(int parallelism, int memoryKiB, int passes, int version, int outputLength)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, "somesalt"u8, parallelism, memoryKiB, passes, outputLength, [], [], (Argon2Version)version));
    }

    [Fact]
    public void DeriveBytes_InvalidType_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>("type", () => Argon2.DeriveBytes((Argon2Type)3, "password"u8, "somesalt"u8, 1, 8, 1, 32));
    }

    [Fact]
    public void Argon2_Usage()
    {
        #region Argon2_Usage
        // A random salt of 16 bytes, stored next to the hash
        var salt = RandomNumberGenerator.GetBytes(16);

        // RFC 9106 section 4: Argon2id with 64 MiB of memory, 3 passes and 4 lanes
        var hash = Argon2.DeriveBytes(Argon2Type.Argon2id, "my password"u8, salt, parallelism: 4, memorySizeInKiB: 64 * 1024, passes: 3, outputLength: 32);

        // To verify a password, compute the hash with the same parameters and compare in constant time
        var other = Argon2.DeriveBytes(Argon2Type.Argon2id, "my password"u8, salt, parallelism: 4, memorySizeInKiB: 64 * 1024, passes: 3, outputLength: 32);
        Assert.True(CryptographicOperations.FixedTimeEquals(hash, other));
        #endregion
    }

    [Fact]
    public void DeriveBytes_Destination_MatchesTheArrayOverload()
    {
        var expected = Argon2.DeriveBytes(Argon2Type.Argon2i, "password"u8, "somesalt"u8, 1, 300, 3, 65, "key"u8, "data"u8, Argon2Version.Version13);
        var destination = new byte[65];
        Argon2.DeriveBytes(Argon2Type.Argon2i, "password"u8, "somesalt"u8, 1, 300, 3, destination, "key"u8, "data"u8, Argon2Version.Version13);
        Assert.Equal(expected, destination);
    }

    [Fact]
    public void DeriveBytes_DestinationTooShort_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>("destination", () => Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, "somesalt"u8, 1, 8, 1, new byte[3]));
    }

    [Theory]
    [InlineData(-1, "outputLength")]
    [InlineData(3, "outputLength")]
    public void DeriveBytes_InvalidOutputLength_Throws(int outputLength, string parameterName)
    {
        Assert.Throws<ArgumentOutOfRangeException>(parameterName, () => Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, "somesalt"u8, 1, 8, 1, outputLength));
        Assert.Throws<ArgumentOutOfRangeException>(parameterName, () => Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, "somesalt"u8, 1, 8, 1, outputLength, maxDegreeOfParallelism: 2));
    }

    [Fact]
    public void DeriveBytes_ValidatesTheParametersBeforeAllocatingTheOutput()
    {
        // An array of int.MaxValue bytes cannot be allocated: the exception would be an OutOfMemoryException
        Assert.Throws<ArgumentOutOfRangeException>("passes", () => Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, "somesalt"u8, 1, 8, passes: 0, outputLength: int.MaxValue));
    }

    [Fact]
    public void DeriveBytes_MoreMemoryThanAvailable_ThrowsOutOfMemoryException()
    {
        // 2 TiB
        global::Xunit.Assert.SkipUnless(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 1024L * int.MaxValue, "The computer has enough memory");
        Assert.ThrowsAny<OutOfMemoryException>(() => Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, "somesalt"u8, 1, int.MaxValue, 1, 32));
    }

    // The number of threads does not change the tag: fewer, as many, and more threads than lanes
    [Theory]
    [InlineData("Argon2i", 0x13)]
    [InlineData("Argon2d", 0x13)]
    [InlineData("Argon2id", 0x13)]
    [InlineData("Argon2id", 0x10)]
    public void DeriveBytes_MaxDegreeOfParallelism_DoesNotChangeTheTag(string typeName, int version)
    {
        var type = Enum.Parse<Argon2Type>(typeName);
        foreach (var parallelism in (int[])[1, 2, 5, 8])
        {
            var expected = Argon2.DeriveBytes(type, "password"u8, "somesalt"u8, parallelism, 1000, 3, 65, "key"u8, "data"u8, (Argon2Version)version);
            foreach (var maxDegreeOfParallelism in (int[])[1, 2, 3, 8, int.MaxValue])
            {
                Assert.Equal(expected, Argon2.DeriveBytes(type, "password"u8, "somesalt"u8, parallelism, 1000, 3, 65, maxDegreeOfParallelism, "key"u8, "data"u8, (Argon2Version)version));

                var destination = new byte[65];
                Argon2.DeriveBytes(type, "password"u8, "somesalt"u8, parallelism, 1000, 3, destination, maxDegreeOfParallelism, "key"u8, "data"u8, (Argon2Version)version);
                Assert.Equal(expected, destination);
            }
        }
    }

    [Fact]
    public void DeriveBytes_InvalidMaxDegreeOfParallelism_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>("maxDegreeOfParallelism", () => Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, "somesalt"u8, 1, 8, 1, 32, maxDegreeOfParallelism: 0));
        Assert.Throws<ArgumentOutOfRangeException>("maxDegreeOfParallelism", () => Argon2.HashPassword("password", maxDegreeOfParallelism: 0));
        Assert.Throws<ArgumentOutOfRangeException>("maxDegreeOfParallelism", () => Argon2.Verify("password", "", 8, 1, maxDegreeOfParallelism: 0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Cancellation_StopsTheComputation(int maxDegreeOfParallelism)
    {
        // The number of passes would take days
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Assert.Throws<OperationCanceledException>(() => Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, "somesalt"u8, 4, 65536, int.MaxValue, 32, maxDegreeOfParallelism, cancellationToken: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => Argon2.HashPassword("password", passes: int.MaxValue, maxDegreeOfParallelism: maxDegreeOfParallelism, cancellationToken: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => Argon2.Verify("password", "$argon2id$v=19$m=65536,t=2147483647,p=4$c29tZXNhbHQ$CTFhFdXPJO1aFaMaO6Mm5c8y7cJHAph8ArZWb2GRPPc", 65536, int.MaxValue, maxDegreeOfParallelism: maxDegreeOfParallelism, cancellationToken: cancellation.Token));
    }

    [Fact]
    public void Argon2_Threads()
    {
        #region Argon2_Threads
        var salt = RandomNumberGenerator.GetBytes(16);

        // Stop the computation if it is not complete after a minute
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(1));

        // Compute the 4 lanes on 4 threads. The number of threads does not change the key, unlike the parallelism.
        var key = Argon2.DeriveBytes(Argon2Type.Argon2id, "my password"u8, salt, parallelism: 4, memorySizeInKiB: 64 * 1024, passes: 3, outputLength: 32, maxDegreeOfParallelism: 4, cancellationToken: cancellation.Token);
        #endregion

        Assert.Equal(Argon2.DeriveBytes(Argon2Type.Argon2id, "my password"u8, salt, 4, 64 * 1024, 3, 32), key);
    }

    [Fact]
    public void Argon2_HashPassword()
    {
        #region Argon2_HashPassword
        // Argon2id with 64 MiB of memory, 3 passes and 4 lanes: "$argon2id$v=19$m=65536,t=3,p=4$<salt>$<tag>"
        var hash = Argon2.HashPassword("my password");

        // The parameters come from the hash: reject the hashes that need more than 256 MiB of memory or 10 passes
        var ok = Argon2.Verify("my password", hash, maxMemorySizeInKiB: 256 * 1024, maxPasses: 10);
        Assert.True(ok);
        #endregion

        Assert.StartsWith("$argon2id$v=19$m=65536,t=3,p=4$", hash);
    }

    [Fact]
    public void Argon2_RehashOnLogin()
    {
        #region Argon2_NeedsRehash
        var password = "my password";

        // The hash stored for the user, created with weaker parameters than the default ones
        var hash = Argon2.HashPassword(password, memorySizeInKiB: 19 * 1024, passes: 2, parallelism: 1);

        if (Argon2.Verify(password, hash, maxMemorySizeInKiB: 256 * 1024, maxPasses: 10) && Argon2.NeedsRehash(hash))
        {
            // The password is correct: this is the only moment the application knows it, so replace the hash now
            hash = Argon2.HashPassword(password);
        }

        var info = Argon2.ParseHash(hash);
        Assert.Equal(64 * 1024, info.MemorySizeInKiB);
        Assert.Equal(3, info.Passes);
        #endregion
    }

    // The first two hashes are test vectors of the reference implementation (test.c), and the others are computed by OpenSSL
    [Theory]
    [InlineData("password", "$argon2id$v=19$m=65536,t=2,p=1$c29tZXNhbHQ$CTFhFdXPJO1aFaMaO6Mm5c8y7cJHAph8ArZWb2GRPPc", "")]
    [InlineData("password", "$argon2i$m=65536,t=2,p=1$c29tZXNhbHQ$9sTbSlTio3Biev89thdrlKKiCaYsjjYVJxGAL3swxpQ", "")]
    [InlineData("password", "$argon2i$v=16$m=256,t=2,p=1$c29tZXNhbHQ$/U3YPXYsSb3q9XxHvc0MLxur+GP960kN9j7emXX8zwY", "")]
    [InlineData("password", "$argon2i$m=256,t=2,p=1$c29tZXNhbHQ$/U3YPXYsSb3q9XxHvc0MLxur+GP960kN9j7emXX8zwY", "")]
    [InlineData("p\u00E4ssword", "$argon2d$v=19$m=256,t=2,p=2$MDEyMzQ1Njc4OWFiY2RlZg$Pfm/VhrQRnfWP/pyBM/3JJGli0KsJJ+0", "")]
    [InlineData("password", "$argon2id$v=19$m=1024,t=3,p=4$MDEyMzQ1Njc4OWFiY2RlZg$d9E5frsYVs+fBXNhnoQKcRDjH4kZjpYzHRPf2CbKk0M", "pepper")]
    public void Verify_HashesOfOtherImplementations(string password, string hash, string secret)
    {
        var secretBytes = Encoding.ASCII.GetBytes(secret);
        Assert.True(Argon2.Verify(password, hash, 65536, 3, secretBytes));

        // The large hashes are slow in a debug build
        if (Argon2.ParseHash(hash).MemorySizeInKiB < 65536)
        {
            Assert.True(Argon2.Verify(password.AsSpan(), hash.AsSpan(), 65536, 3, secretBytes, maxDegreeOfParallelism: 2));
            Assert.False(Argon2.Verify(password + " ", hash, 65536, 3, secretBytes));
            Assert.False(Argon2.Verify(password, hash, 65536, 3, "other"u8));
        }
    }

    [Fact]
    public void Verify_ParametersAboveTheLimits_ReturnsFalse()
    {
        var hash = Argon2.HashPassword("password", memorySizeInKiB: 64, passes: 2, parallelism: 1);
        Assert.True(Argon2.Verify("password", hash, maxMemorySizeInKiB: 64, maxPasses: 2));
        Assert.False(Argon2.Verify("password", hash, maxMemorySizeInKiB: 63, maxPasses: 2));
        Assert.False(Argon2.Verify("password", hash, maxMemorySizeInKiB: 64, maxPasses: 1));
        Assert.Throws<ArgumentOutOfRangeException>("maxMemorySizeInKiB", () => Argon2.Verify("password", hash, 7, 1));
        Assert.Throws<ArgumentOutOfRangeException>("maxPasses", () => Argon2.Verify("password", hash, 8, 0));
    }

    [Theory]
    [InlineData("Argon2d", "$argon2d$")]
    [InlineData("Argon2i", "$argon2i$")]
    [InlineData("Argon2id", "$argon2id$")]
    public void HashPassword_RoundTrips(string typeName, string prefix)
    {
        var type = Enum.Parse<Argon2Type>(typeName);
        var hash = Argon2.HashPassword("p\0\u00E4ssword", memorySizeInKiB: 100, passes: 2, parallelism: 3, type, "pepper"u8, maxDegreeOfParallelism: 2);
        Assert.StartsWith(prefix + "v=19$m=100,t=2,p=3$", hash);
        Assert.Equal(new Argon2HashInfo(type, Argon2Version.Version13, 100, 2, 3), Argon2.ParseHash(hash));

        // 16 bytes of salt and 32 bytes of tag, without padding
        var parts = hash.Split('$');
        Assert.HasCount(22, parts[4]);
        Assert.HasCount(43, parts[5]);

        Assert.True(Argon2.Verify("p\0\u00E4ssword", hash, 100, 2, "pepper"u8));
        Assert.False(Argon2.Verify("p", hash, 100, 2, "pepper"u8));
        Assert.False(Argon2.Verify("p\0\u00E4ssword", hash, 100, 2));

        // The salt is random
        Assert.NotEqual(hash, Argon2.HashPassword("p\0\u00E4ssword", 100, 2, 3, type, "pepper"u8));
    }

    [Fact]
    public void Password_WithUnpairedSurrogate()
    {
        var password = "a" + (char)0xD800;
        Assert.Throws<ArgumentException>("password", () => Argon2.HashPassword(password, 8, 1, 1));

        // Encoding.UTF8 would encode the surrogate as U+FFFD
        var hash = Argon2.HashPassword("a\uFFFD", 8, 1, 1);
        Assert.True(Argon2.Verify("a\uFFFD", hash, 8, 1));
        Assert.False(Argon2.Verify(password, hash, 8, 1));
    }

    [Theory]
    [InlineData(1024, 1024, true)]
    [InlineData(1025, 32, false)]
    [InlineData(16, 1025, false)]
    public void Verify_LimitsTheLengthOfTheSaltAndOfTheTag(int saltLength, int tagLength, bool expected)
    {
        var salt = new byte[saltLength];
        var tag = Argon2.DeriveBytes(Argon2Type.Argon2id, "password"u8, salt, parallelism: 1, memorySizeInKiB: 8, passes: 1, tagLength);
        var hash = $"$argon2id$v=19$m=8,t=1,p=1${Convert.ToBase64String(salt).TrimEnd('=')}${Convert.ToBase64String(tag).TrimEnd('=')}";

        Assert.Equal(expected, Argon2.TryParseHash(hash, out _));
        Assert.Equal(expected, Argon2.Verify("password", hash, maxMemorySizeInKiB: 8, maxPasses: 1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("$argon2id")]
    [InlineData("$argon2x$v=19$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$Argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=18$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=019$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$t=1,m=8,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=08,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=+8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8, t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8\0,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19\0$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=7,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=15,t=1,p=2$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8,t=0,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=0$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=2147483648,t=1,p=1$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=2147483647,t=1,p=16777216$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1,keyid=AAAA$c29tZXNhbHQ$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbA$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ$CTFh")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ=$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHR$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhb-Q$CTFhFdXP")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXP$")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ$CTFh FdXP")]
    [InlineData("$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ$CTFhFdXPA")]
    public void ParseHash_InvalidHash(string hash)
    {
        Assert.False(Argon2.TryParseHash(hash, out _));
        Assert.False(Argon2.TryParseHash(hash.AsSpan(), out _));
        Assert.Throws<FormatException>(() => Argon2.ParseHash(hash));
        Assert.Throws<FormatException>(() => Argon2.NeedsRehash(hash));
        Assert.False(Argon2.Verify("password", hash, int.MaxValue, int.MaxValue));
    }

    [Theory]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=4", 65536, 3, 4, "Argon2id", false)]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=4", 65536, 4, 4, "Argon2id", true)]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=4", 131072, 3, 4, "Argon2id", true)]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=4", 65536, 2, 4, "Argon2id", false)]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=4", 65536, 3, 1, "Argon2id", false)]
    [InlineData("$argon2id$v=19$m=65536,t=2,p=1", 131072, 1, 1, "Argon2id", true)]
    [InlineData("$argon2id$v=19$m=131072,t=1,p=1", 65536, 2, 1, "Argon2id", false)]
    [InlineData("$argon2i$v=19$m=65536,t=3,p=4", 65536, 3, 4, "Argon2id", true)]
    [InlineData("$argon2id$m=65536,t=3,p=4", 65536, 3, 4, "Argon2id", true)]
    [InlineData("$argon2i$v=16$m=131072,t=3,p=4", 65536, 3, 4, "Argon2id", false)]
    [InlineData("$argon2id$v=19$m=2147483647,t=2147483647,p=1", 65536, 3, 4, "Argon2id", false)]
    public void NeedsRehash_ReturnsExpectedValue(string parameters, int memorySizeInKiB, int passes, int parallelism, string type, bool expected)
    {
        var hash = parameters + "$c29tZXNhbHQ$CTFhFdXPJO1aFaMaO6Mm5c8y7cJHAph8ArZWb2GRPPc";
        Assert.Equal(expected, Argon2.NeedsRehash(hash, memorySizeInKiB, passes, parallelism, Enum.Parse<Argon2Type>(type)));
        Assert.Equal(expected, Argon2.NeedsRehash(hash.AsSpan(), memorySizeInKiB, passes, parallelism, Enum.Parse<Argon2Type>(type)));
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => Argon2.HashPassword(password: null!));
        Assert.Throws<ArgumentNullException>(() => Argon2.Verify(password: null!, hash: "", 8, 1));
        Assert.Throws<ArgumentNullException>(() => Argon2.Verify(password: "", hash: null!, 8, 1));
        Assert.Throws<ArgumentNullException>(() => Argon2.ParseHash(hash: null!));
        Assert.Throws<ArgumentNullException>(() => Argon2.NeedsRehash(hash: null!));
        Assert.False(Argon2.TryParseHash(null, out _));
    }

    [Fact]
    public void Argon2HashInfo_EqualityMembers()
    {
        var info = new Argon2HashInfo(Argon2Type.Argon2id, Argon2Version.Version13, 64, 3, 4);
        var same = new Argon2HashInfo(Argon2Type.Argon2id, Argon2Version.Version13, 64, 3, 4);
        Assert.True(info == same);
        Assert.False(info != same);
        Assert.Equal((object)same, (object)info);
        Assert.Equal(info.GetHashCode(), same.GetHashCode());
        Assert.False(info == new Argon2HashInfo(Argon2Type.Argon2i, Argon2Version.Version13, 64, 3, 4));
        Assert.False(info == new Argon2HashInfo(Argon2Type.Argon2id, Argon2Version.Version10, 64, 3, 4));
        Assert.False(info == new Argon2HashInfo(Argon2Type.Argon2id, Argon2Version.Version13, 65, 3, 4));
        Assert.False(info == new Argon2HashInfo(Argon2Type.Argon2id, Argon2Version.Version13, 64, 2, 4));
        Assert.False(info.Equals((object)new Argon2HashInfo(Argon2Type.Argon2id, Argon2Version.Version13, 64, 3, 5)));
    }

    [Fact]
    public void FillBlock_Vector128_MatchesTheScalarReference()
    {
        AssertFillBlockMatchesTheScalarReference<Argon2Vector128Operations, Vector128<ulong>>();
    }

    [Fact]
    public void FillBlock_Avx2_MatchesTheScalarReference()
    {
        AssertFillBlockMatchesTheScalarReference<Argon2Avx2Operations, Vector256<ulong>>();
    }

    [Fact]
    public void FillBlock_Avx512_MatchesTheScalarReference()
    {
        AssertFillBlockMatchesTheScalarReference<Argon2Avx512Operations, Vector512<ulong>>();
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static void AssertFillBlockMatchesTheScalarReference<TOperations, TVector>()
        where TOperations : struct, IArgon2Operations<TVector>
        where TVector : struct
    {
        global::Xunit.Assert.SkipUnless(TOperations.IsSupported, "The instructions are not supported on this processor");

        var random = new Random(33);
        var r = new ulong[128];
        var z = new ulong[128];
        for (var iteration = 0; iteration < 16; iteration++)
        {
            foreach (var withXor in (bool[])[false, true])
            {
                foreach (var nextIsReference in (bool[])[false, true])
                {
                    var previous = CreateBlock(random);
                    var reference = CreateBlock(random);
                    var next = CreateBlock(random);

                    var expected = (ulong[])next.Clone();
                    Argon2Compression.FillBlockScalar(previous, nextIsReference ? expected : reference, expected, withXor, r, z);

                    var actual = (ulong[])next.Clone();
                    Argon2Compression.FillBlockVector<TOperations, TVector>(previous, nextIsReference ? actual : reference, actual, withXor, r);
                    Assert.Equal(expected, actual);
                }
            }
        }

        static ulong[] CreateBlock(Random random)
        {
            var block = new ulong[128];
            for (var i = 0; i < block.Length; i++)
            {
                block[i] = (ulong)random.NextInt64() ^ ((ulong)random.Next() << 63);
            }

            return block;
        }
    }

    [Fact]
    public void DeriveBytes_EmptyInputs()
    {
        // RFC 9106 does not require a minimum length for the password and the nonce
        var result = Argon2.DeriveBytes(Argon2Type.Argon2id, [], [], 1, 8, 1, 32);
        Assert.HasCount(32, result);
    }
}
