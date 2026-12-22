namespace Meziantou.Framework.Hashing;

/// <summary>Computes the SHA-3 hash functions SHA3-224, SHA3-256, SHA3-384 and SHA3-512 (FIPS 202).</summary>
/// <remarks>
/// <para>
/// Use the static <see cref="HashData(int, ReadOnlySpan{byte})"/> methods to hash data in one call, or an instance to append
/// the data in several calls.
/// </para>
/// <para>
/// The implementation is fully managed: unlike the SHA-3 types of <c>System.Security.Cryptography</c>, it does not depend on
/// the cryptographic library of the operating system, so it is available on every platform (including macOS).
/// </para>
/// <para>Instances are not thread-safe.</para>
/// </remarks>
public sealed class Sha3 : IIncrementalHash
{
    private KeccakSponge _sponge;

    /// <summary>Initializes a new instance of the <see cref="Sha3"/> class.</summary>
    /// <param name="hashSizeInBits">The size of the digest, in bits: 224, 256, 384 or 512.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSizeInBits"/> is not 224, 256, 384 or 512.</exception>
    public Sha3(int hashSizeInBits)
    {
        _sponge = Keccak.CreateSha3(hashSizeInBits);
        HashSize = hashSizeInBits / 8;
    }

    /// <summary>Gets the size of the digest, in bytes.</summary>
    public int HashSize { get; }

    /// <summary>Appends data to the message.</summary>
    /// <param name="data">The data to append.</param>
    public void AppendData(ReadOnlySpan<byte> data)
    {
        _sponge.Absorb(data);
    }

    /// <summary>Computes the digest of the appended data, and restarts the computation of a new digest of the same size.</summary>
    /// <returns>The digest, of <see cref="HashSize"/> bytes.</returns>
    public byte[] GetHashAndReset()
    {
        var destination = new byte[HashSize];
        GetHashAndReset(destination);
        return destination;
    }

    /// <summary>Computes the digest of the appended data into a buffer, and restarts the computation of a new digest of the same size.</summary>
    /// <param name="destination">The buffer that receives the digest: its length must be <see cref="HashSize"/>.</param>
    /// <exception cref="ArgumentException">The length of <paramref name="destination"/> is not <see cref="HashSize"/>.</exception>
    public void GetHashAndReset(Span<byte> destination)
    {
        if (destination.Length != HashSize)
            throw new ArgumentException("The length of the destination must be the size of the digest.", nameof(destination));

        _sponge.Squeeze(destination);
        _sponge.Clear();
    }

    /// <summary>Computes the SHA-3 digest of data.</summary>
    /// <param name="hashSizeInBits">The size of the digest, in bits: 224, 256, 384 or 512.</param>
    /// <param name="source">The data to hash.</param>
    /// <returns>The digest, of <paramref name="hashSizeInBits"/> / 8 bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSizeInBits"/> is not 224, 256, 384 or 512.</exception>
    public static byte[] HashData(int hashSizeInBits, ReadOnlySpan<byte> source)
    {
        var destination = new byte[Keccak.GetSha3Length(hashSizeInBits)];
        Keccak.Sha3(hashSizeInBits, source, destination);
        return destination;
    }

    /// <summary>Computes the SHA-3 digest of data into a buffer.</summary>
    /// <param name="hashSizeInBits">The size of the digest, in bits: 224, 256, 384 or 512.</param>
    /// <param name="source">The data to hash.</param>
    /// <param name="destination">The buffer that receives the digest: its length must be <paramref name="hashSizeInBits"/> / 8 bytes.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSizeInBits"/> is not 224, 256, 384 or 512.</exception>
    /// <exception cref="ArgumentException">The length of <paramref name="destination"/> is not the size of the digest.</exception>
    public static void HashData(int hashSizeInBits, ReadOnlySpan<byte> source, Span<byte> destination)
    {
        Keccak.Sha3(hashSizeInBits, source, destination);
    }

    /// <summary>Computes the SHA-3 digest of the content of a stream.</summary>
    /// <param name="hashSizeInBits">The size of the digest, in bits: 224, 256, 384 or 512.</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <returns>The digest, of <paramref name="hashSizeInBits"/> / 8 bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSizeInBits"/> is not 224, 256, 384 or 512.</exception>
    public static byte[] HashData(int hashSizeInBits, Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var hash = new Sha3(hashSizeInBits);
        StreamHashing.AppendStream(hash, source);
        return hash.GetHashAndReset();
    }

    /// <summary>Computes the SHA-3 digest of the content of a stream.</summary>
    /// <param name="hashSizeInBits">The size of the digest, in bits: 224, 256, 384 or 512.</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="cancellationToken">A token to stop reading the stream.</param>
    /// <returns>The digest, of <paramref name="hashSizeInBits"/> / 8 bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSizeInBits"/> is not 224, 256, 384 or 512.</exception>
    public static ValueTask<byte[]> HashDataAsync(int hashSizeInBits, Stream source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return HashStreamAsync(new Sha3(hashSizeInBits), source, cancellationToken);
    }

    private static async ValueTask<byte[]> HashStreamAsync(Sha3 hash, Stream source, CancellationToken cancellationToken)
    {
        await StreamHashing.AppendStreamAsync(hash, source, cancellationToken).ConfigureAwait(false);
        return hash.GetHashAndReset();
    }
}
