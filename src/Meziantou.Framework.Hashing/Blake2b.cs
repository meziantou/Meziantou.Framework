using System.Security.Cryptography;

namespace Meziantou.Framework.Hashing;

/// <summary>Computes the BLAKE2b hash function (RFC 7693), with a digest of 1 to 64 bytes.</summary>
/// <remarks>
/// <para>
/// Use the static <see cref="HashData(ReadOnlySpan{byte}, int)"/> methods to hash data in one call, or an instance to append
/// the data in several calls. With a key, BLAKE2b is a message authentication code (MAC): compare two codes in constant time,
/// with <see cref="CryptographicOperations.FixedTimeEquals(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>.
/// </para>
/// <para>Instances are not thread-safe. Dispose them to clear the key and the end of the message from the memory.</para>
/// </remarks>
public sealed class Blake2b : IIncrementalHash, IDisposable
{
    /// <summary>The maximum size of a digest, in bytes (RFC 7693 section 2.1, nn).</summary>
    public const int MaxHashSize = 64;

    /// <summary>The maximum size of a key, in bytes (RFC 7693 section 2.1, kk).</summary>
    public const int MaxKeySize = 64;

    /// <summary>The maximum size of a salt, in bytes.</summary>
    public const int MaxSaltSize = 16;

    /// <summary>The maximum size of a personalization string, in bytes.</summary>
    public const int MaxPersonalizationSize = 16;

    // The state before the message: it contains the key
    private Blake2bHasher _initialHasher;
    private Blake2bHasher _hasher;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="Blake2b"/> class.</summary>
    /// <param name="hashSize">The size of the digest, in bytes: 1 to <see cref="MaxHashSize"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSize"/> is not in the range 1 to <see cref="MaxHashSize"/>.</exception>
    public Blake2b(int hashSize = MaxHashSize)
    {
        _initialHasher = new Blake2bHasher(hashSize);
        _hasher = _initialHasher;
    }

    /// <summary>Initializes a new instance of the <see cref="Blake2b"/> class with a key, a salt and a personalization string.</summary>
    /// <param name="hashSize">The size of the digest, in bytes: 1 to <see cref="MaxHashSize"/>.</param>
    /// <param name="key">The secret key: 0 to <see cref="MaxKeySize"/> bytes. An empty key computes the hash without a key.</param>
    /// <param name="salt">The salt: 0 to <see cref="MaxSaltSize"/> bytes. A shorter salt is padded with zeros.</param>
    /// <param name="personalization">The personalization string, different for each use of the hash function: 0 to <see cref="MaxPersonalizationSize"/> bytes. A shorter string is padded with zeros.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSize"/> is not in the range 1 to <see cref="MaxHashSize"/>, or the key, the salt or the personalization string is too long.</exception>
    public Blake2b(int hashSize, ReadOnlySpan<byte> key, ReadOnlySpan<byte> salt = default, ReadOnlySpan<byte> personalization = default)
    {
        ValidateParameters(key, salt, personalization);
        _initialHasher = new Blake2bHasher(hashSize, key, salt, personalization);
        _hasher = _initialHasher;
    }

    /// <summary>Gets the size of the digest, in bytes.</summary>
    public int HashSize => _hasher.HashSize;

    /// <summary>Computes the BLAKE2b digest of data.</summary>
    /// <param name="source">The data to hash.</param>
    /// <param name="hashSize">The size of the digest, in bytes: 1 to <see cref="MaxHashSize"/>.</param>
    /// <returns>The digest, of <paramref name="hashSize"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSize"/> is not in the range 1 to <see cref="MaxHashSize"/>.</exception>
    public static byte[] HashData(ReadOnlySpan<byte> source, int hashSize = MaxHashSize)
    {
        var hasher = new Blake2bHasher(hashSize);
        hasher.AppendData(source);
        var destination = new byte[hashSize];
        hasher.GetHashAndReset(destination);
        return destination;
    }

    /// <summary>Computes the BLAKE2b digest of data into a buffer.</summary>
    /// <param name="source">The data to hash.</param>
    /// <param name="destination">The buffer that receives the digest: its length, 1 to <see cref="MaxHashSize"/> bytes, is the size of the digest.</param>
    /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="destination"/> is not in the range 1 to <see cref="MaxHashSize"/>.</exception>
    public static void HashData(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        ValidateDestination(destination);
        var hasher = new Blake2bHasher(destination.Length);
        hasher.AppendData(source);
        hasher.GetHashAndReset(destination);
    }

    /// <summary>Computes the BLAKE2b digest of data with a key, a salt and a personalization string.</summary>
    /// <param name="source">The data to hash.</param>
    /// <param name="hashSize">The size of the digest, in bytes: 1 to <see cref="MaxHashSize"/>.</param>
    /// <param name="key">The secret key: 0 to <see cref="MaxKeySize"/> bytes. An empty key computes the hash without a key.</param>
    /// <param name="salt">The salt: 0 to <see cref="MaxSaltSize"/> bytes. A shorter salt is padded with zeros.</param>
    /// <param name="personalization">The personalization string, different for each use of the hash function: 0 to <see cref="MaxPersonalizationSize"/> bytes. A shorter string is padded with zeros.</param>
    /// <returns>The digest, of <paramref name="hashSize"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSize"/> is not in the range 1 to <see cref="MaxHashSize"/>, or the key, the salt or the personalization string is too long.</exception>
    public static byte[] HashData(ReadOnlySpan<byte> source, int hashSize, ReadOnlySpan<byte> key, ReadOnlySpan<byte> salt = default, ReadOnlySpan<byte> personalization = default)
    {
        ValidateParameters(key, salt, personalization);
        var hasher = new Blake2bHasher(hashSize, key, salt, personalization);
        hasher.AppendData(source);
        var destination = new byte[hashSize];
        hasher.GetHashAndReset(destination);
        return destination;
    }

    /// <summary>Computes the BLAKE2b digest of data with a key, a salt and a personalization string into a buffer.</summary>
    /// <param name="source">The data to hash.</param>
    /// <param name="destination">The buffer that receives the digest: its length, 1 to <see cref="MaxHashSize"/> bytes, is the size of the digest.</param>
    /// <param name="key">The secret key: 0 to <see cref="MaxKeySize"/> bytes. An empty key computes the hash without a key.</param>
    /// <param name="salt">The salt: 0 to <see cref="MaxSaltSize"/> bytes. A shorter salt is padded with zeros.</param>
    /// <param name="personalization">The personalization string, different for each use of the hash function: 0 to <see cref="MaxPersonalizationSize"/> bytes. A shorter string is padded with zeros.</param>
    /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="destination"/> is not in the range 1 to <see cref="MaxHashSize"/>, or the key, the salt or the personalization string is too long.</exception>
    public static void HashData(ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> key, ReadOnlySpan<byte> salt = default, ReadOnlySpan<byte> personalization = default)
    {
        ValidateDestination(destination);
        ValidateParameters(key, salt, personalization);
        var hasher = new Blake2bHasher(destination.Length, key, salt, personalization);
        hasher.AppendData(source);
        hasher.GetHashAndReset(destination);
    }

    /// <summary>Computes the BLAKE2b digest of the content of a stream.</summary>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="hashSize">The size of the digest, in bytes: 1 to <see cref="MaxHashSize"/>.</param>
    /// <param name="key">The secret key: 0 to <see cref="MaxKeySize"/> bytes. An empty key computes the hash without a key.</param>
    /// <param name="salt">The salt: 0 to <see cref="MaxSaltSize"/> bytes. A shorter salt is padded with zeros.</param>
    /// <param name="personalization">The personalization string, different for each use of the hash function: 0 to <see cref="MaxPersonalizationSize"/> bytes. A shorter string is padded with zeros.</param>
    /// <returns>The digest, of <paramref name="hashSize"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSize"/> is not in the range 1 to <see cref="MaxHashSize"/>, or the key, the salt or the personalization string is too long.</exception>
    public static byte[] HashData(Stream source, int hashSize = MaxHashSize, ReadOnlySpan<byte> key = default, ReadOnlySpan<byte> salt = default, ReadOnlySpan<byte> personalization = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var hash = new Blake2b(hashSize, key, salt, personalization);
        StreamHashing.AppendStream(hash, source);
        return hash.GetHashAndReset();
    }

    /// <summary>Computes the BLAKE2b digest of the content of a stream.</summary>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="hashSize">The size of the digest, in bytes: 1 to <see cref="MaxHashSize"/>.</param>
    /// <param name="key">The secret key: 0 to <see cref="MaxKeySize"/> bytes. An empty key computes the hash without a key.</param>
    /// <param name="salt">The salt: 0 to <see cref="MaxSaltSize"/> bytes. A shorter salt is padded with zeros.</param>
    /// <param name="personalization">The personalization string, different for each use of the hash function: 0 to <see cref="MaxPersonalizationSize"/> bytes. A shorter string is padded with zeros.</param>
    /// <param name="cancellationToken">A token to stop reading the stream.</param>
    /// <returns>The digest, of <paramref name="hashSize"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hashSize"/> is not in the range 1 to <see cref="MaxHashSize"/>, or the key, the salt or the personalization string is too long.</exception>
    public static ValueTask<byte[]> HashDataAsync(Stream source, int hashSize = MaxHashSize, ReadOnlySpan<byte> key = default, ReadOnlySpan<byte> salt = default, ReadOnlySpan<byte> personalization = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return HashStreamAsync(new Blake2b(hashSize, key, salt, personalization), source, cancellationToken);
    }

    /// <summary>Appends data to the message.</summary>
    /// <param name="data">The data to append.</param>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public void AppendData(ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _hasher.AppendData(data);
    }

    /// <summary>Computes the digest of the appended data, and restarts the computation of a new digest with the same parameters.</summary>
    /// <returns>The digest, of <see cref="HashSize"/> bytes.</returns>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public byte[] GetHashAndReset()
    {
        var destination = new byte[HashSize];
        GetHashAndReset(destination);
        return destination;
    }

    /// <summary>Computes the digest of the appended data into a buffer, and restarts the computation of a new digest with the same parameters.</summary>
    /// <param name="destination">The buffer that receives the digest: its length must be <see cref="HashSize"/>.</param>
    /// <exception cref="ArgumentException">The length of <paramref name="destination"/> is not <see cref="HashSize"/>.</exception>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public void GetHashAndReset(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _hasher.GetHashAndReset(destination);
        _hasher = _initialHasher;
    }

    /// <summary>Clears the key and the state of the computation from the memory.</summary>
    public void Dispose()
    {
        _initialHasher.Clear();
        _hasher.Clear();
        _disposed = true;
    }

    private static async ValueTask<byte[]> HashStreamAsync(Blake2b hash, Stream source, CancellationToken cancellationToken)
    {
        using (hash)
        {
            await StreamHashing.AppendStreamAsync(hash, source, cancellationToken).ConfigureAwait(false);
            return hash.GetHashAndReset();
        }
    }

    private static void ValidateDestination(ReadOnlySpan<byte> destination)
    {
        if (destination.Length is < 1 or > MaxHashSize)
            throw new ArgumentOutOfRangeException(nameof(destination), destination.Length, $"The length of the destination must be in the range 1 to {MaxHashSize}.");
    }

    private static void ValidateParameters(ReadOnlySpan<byte> key, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> personalization)
    {
        if (key.Length > MaxKeySize)
            throw new ArgumentOutOfRangeException(nameof(key), key.Length, $"The key must have at most {MaxKeySize} bytes.");

        if (salt.Length > MaxSaltSize)
            throw new ArgumentOutOfRangeException(nameof(salt), salt.Length, $"The salt must have at most {MaxSaltSize} bytes.");

        if (personalization.Length > MaxPersonalizationSize)
            throw new ArgumentOutOfRangeException(nameof(personalization), personalization.Length, $"The personalization string must have at most {MaxPersonalizationSize} bytes.");
    }
}
