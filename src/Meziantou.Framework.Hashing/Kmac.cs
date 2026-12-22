namespace Meziantou.Framework.Hashing;

/// <summary>Computes the message authentication codes KMAC128 and KMAC256 (NIST SP 800-185).</summary>
/// <remarks>
/// <para>
/// The requested length is part of the input of KMAC: a shorter code is not a prefix of a longer one. Use
/// <see cref="KmacXof"/> when the length of the output is not known in advance. The length must not come from the message to
/// verify: a code of 1 byte is easy to guess. NIST SP 800-185 requires at least 4 bytes (section 8.4.2), and 16 bytes or more
/// are recommended.
/// </para>
/// <para>
/// Use the static <see cref="HashData(int, ReadOnlySpan{byte}, ReadOnlySpan{byte}, int, ReadOnlySpan{byte})"/> methods to
/// compute the code of a message in one call, or an instance to append the message in several calls.
/// </para>
/// <para>
/// The implementation is fully managed: it does not depend on the cryptographic library of the operating system, so it is
/// available on every platform.
/// </para>
/// <para>Instances are not thread-safe. Dispose them to clear the key from the memory.</para>
/// </remarks>
public sealed class Kmac : IIncrementalHash, IDisposable
{
    // The state after the absorption of the key: it is enough to compute the code of any message
    private KeccakSponge _initialState;
    private KeccakSponge _sponge;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="Kmac"/> class.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMAC128) or 256 (KMAC256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="customization">The customization string S.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256.</exception>
    public Kmac(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> customization = default)
    {
        _initialState = Keccak.CreateKmac(securityStrength, key, customization);
        _sponge = _initialState;
        SecurityStrength = securityStrength;
    }

    /// <summary>Gets the security strength, in bits: 128 or 256.</summary>
    public int SecurityStrength { get; }

    /// <summary>Appends data to the message.</summary>
    /// <param name="data">The data to append.</param>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public void AppendData(ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sponge.Absorb(data);
    }

    /// <summary>Computes the code of the appended data, and restarts the computation of a new code with the same key.</summary>
    /// <param name="outputLength">The length L of the code, in bytes: at least 1.</param>
    /// <returns>The code, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="outputLength"/> is less than 1.</exception>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public byte[] GetHashAndReset(int outputLength)
    {
        var destination = Keccak.AllocateCode(outputLength);
        GetHashAndReset(destination);
        return destination;
    }

    /// <summary>Computes the code of the appended data into a buffer, and restarts the computation of a new code with the same key.</summary>
    /// <param name="destination">The buffer that receives the code: its length, at least 1 byte, is the length L of the code.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="destination"/> is empty.</exception>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public void GetHashAndReset(Span<byte> destination)
    {
        Keccak.ValidateCodeDestination(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        Keccak.AbsorbRightEncode(ref _sponge, (ulong)destination.Length * 8);
        _sponge.Squeeze(destination);
        _sponge = _initialState;
    }

    /// <summary>Clears the key and the data from the memory of the instance, which cannot be used anymore.</summary>
    public void Dispose()
    {
        _sponge.Clear();
        _initialState.Clear();
        _disposed = true;
    }

    /// <summary>Computes the KMAC of data.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMAC128) or 256 (KMAC256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="source">The data X to authenticate.</param>
    /// <param name="outputLength">The length L of the code, in bytes: at least 1.</param>
    /// <param name="customization">The customization string S.</param>
    /// <returns>The code, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is less than 1.</exception>
    public static byte[] HashData(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> source, int outputLength, ReadOnlySpan<byte> customization = default)
    {
        var destination = Keccak.AllocateCode(outputLength);
        Keccak.Kmac(securityStrength, key, source, destination, customization);
        return destination;
    }

    /// <summary>Computes the KMAC of data into a buffer.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMAC128) or 256 (KMAC256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="source">The data X to authenticate.</param>
    /// <param name="destination">The buffer that receives the code: its length, at least 1 byte, is the length L of the code.</param>
    /// <param name="customization">The customization string S.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="destination"/> is empty.</exception>
    public static void HashData(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> customization = default)
    {
        Keccak.ValidateCodeDestination(destination);
        Keccak.Kmac(securityStrength, key, source, destination, customization);
    }

    /// <summary>Computes the KMAC of the content of a stream.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMAC128) or 256 (KMAC256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="outputLength">The length of the code, in bytes.</param>
    /// <param name="customization">The customization string S.</param>
    /// <returns>The code, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is less than 1.</exception>
    public static byte[] HashData(int securityStrength, ReadOnlySpan<byte> key, Stream source, int outputLength, ReadOnlySpan<byte> customization = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputLength);
        using var hash = new Kmac(securityStrength, key, customization);
        StreamHashing.AppendStream(hash, source);
        return hash.GetHashAndReset(outputLength);
    }

    /// <summary>Computes the KMAC of the content of a stream.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMAC128) or 256 (KMAC256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="outputLength">The length of the code, in bytes.</param>
    /// <param name="customization">The customization string S.</param>
    /// <param name="cancellationToken">A token to stop reading the stream.</param>
    /// <returns>The code, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is less than 1.</exception>
    public static ValueTask<byte[]> HashDataAsync(int securityStrength, ReadOnlySpan<byte> key, Stream source, int outputLength, ReadOnlySpan<byte> customization = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputLength);
        return HashStreamAsync(new Kmac(securityStrength, key, customization), source, outputLength, cancellationToken);
    }

    private static async ValueTask<byte[]> HashStreamAsync(Kmac hash, Stream source, int outputLength, CancellationToken cancellationToken)
    {
        using (hash)
        {
            await StreamHashing.AppendStreamAsync(hash, source, cancellationToken).ConfigureAwait(false);
            return hash.GetHashAndReset(outputLength);
        }
    }
}
