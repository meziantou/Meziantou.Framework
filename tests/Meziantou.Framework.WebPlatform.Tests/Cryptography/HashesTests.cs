using System.Security.Cryptography;
using Meziantou.Framework.WebPlatform.Cryptography;

namespace Meziantou.Framework.WebPlatform.Tests.Cryptography;

// The hash functions and the derivations of the Web Cryptography API
public sealed class HashesTests
{
    // The long derivations are computed by the library, so that they can be interrupted
    [Theory]
    [InlineData("SHA-1", 45)]
    [InlineData("SHA-256", 70)]
    [InlineData("SHA-384", 96)]
    [InlineData("SHA-512", 65)]
    public void Pbkdf2_InterruptibleDerivation_MatchesBaseClassLibrary(string hash, int outputLength)
    {
        const int Iterations = 5000;
        var password = "password"u8.ToArray();
        var salt = "salt"u8.ToArray();
        var checks = 0;
        var actual = Hashes.Pbkdf2WithInterruption(hash, password, salt, Iterations, outputLength, () => checks++);
        Assert.InRange(checks, 2, 10);
        Assert.Equal(Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, Hashes.GetHashAlgorithmName(hash), outputLength), actual);

        // Empty password and salt, and many blocks of one iteration
        checks = 0;
        actual = Hashes.Pbkdf2WithInterruption(hash, [], [], iterations: 1, outputLength: 1_000_001, () => checks++);
        Assert.InRange(checks, 3, 20);
        Assert.True(Rfc2898DeriveBytes.Pbkdf2(Array.Empty<byte>(), Array.Empty<byte>(), 1, Hashes.GetHashAlgorithmName(hash), 1_000_001).AsSpan().SequenceEqual(actual));
    }

    [Fact]
    public void Pbkdf2_IsInterrupted()
    {
        var checks = 0;
        Assert.Throws<OperationCanceledException>(() => Hashes.Pbkdf2("SHA-512", [1], [2], int.MaxValue, 64, () =>
        {
            if (++checks == 10)
                throw new OperationCanceledException();
        }));
        Assert.Equal(10, checks);

        // A long salt is hashed for each block of the output
        checks = 0;
        Assert.Throws<OperationCanceledException>(() => Hashes.Pbkdf2("SHA-512", [1], new byte[16 * 1024 * 1024], 1, 64 * 1024 * 1024, () =>
        {
            if (++checks == 10)
                throw new OperationCanceledException();
        }));
        Assert.Equal(10, checks);

        // The other derivations are computed by the base class library in one call
        Hashes.Pbkdf2("SHA-512", [1], [2], 1000, 64, () => checks++);
        Assert.Equal(10, checks);
    }
}
