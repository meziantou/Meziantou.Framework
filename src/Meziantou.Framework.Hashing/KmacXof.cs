namespace Meziantou.Framework.Hashing;

/// <summary>Computes the keyed extendable-output functions KMACXOF128 and KMACXOF256 (NIST SP 800-185 section 4.3.1).</summary>
/// <remarks>
/// <para>
/// KMACXOF is <see cref="Kmac"/> with an output of any length, which does not need to be known in advance: a shorter output is
/// a prefix of a longer one, and no output is a KMAC. Use <see cref="Kmac"/> for a code of a fixed length.
/// </para>
/// <para>
/// Use the static <see cref="HashData(int, ReadOnlySpan{byte}, ReadOnlySpan{byte}, int, ReadOnlySpan{byte})"/> methods to
/// compute the output in one call, or an instance to append the data in several calls and read the output in several calls.
/// </para>
/// <para>Instances are not thread-safe. Dispose them to clear the key from the memory.</para>
/// </remarks>
public sealed class KmacXof : IIncrementalHash, IDisposable
{
    // The state after the absorption of the key: it is enough to compute the code of any message
    private KeccakSponge _initialState;
    private KeccakSponge _sponge;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="KmacXof"/> class.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMACXOF128) or 256 (KMACXOF256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="customization">The customization string S.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256.</exception>
    public KmacXof(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> customization = default)
    {
        _initialState = Keccak.CreateKmac(securityStrength, key, customization);
        _sponge = _initialState;
        SecurityStrength = securityStrength;
    }

    /// <summary>Gets the security strength, in bits: 128 or 256.</summary>
    public int SecurityStrength { get; }

    /// <summary>Appends data to the input.</summary>
    /// <param name="data">The data to append.</param>
    /// <exception cref="InvalidOperationException">The output was read: call <see cref="Reset"/> to hash new data.</exception>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public void AppendData(ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sponge.IsSqueezing)
            throw new InvalidOperationException("Data cannot be appended once the output has been read. Call Reset to hash new data.");

        _sponge.Absorb(data);
    }

    /// <summary>Reads the next bytes of the output. The first call ends the input: no more data can be appended.</summary>
    /// <param name="destination">The buffer to fill with the next bytes of the output.</param>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public void Read(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_sponge.IsSqueezing)
        {
            Keccak.AbsorbRightEncode(ref _sponge, 0);
        }

        _sponge.Squeeze(destination);
    }

    /// <summary>Discards the input and the output, so that the instance can hash new data with the same key.</summary>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sponge = _initialState;
    }

    /// <summary>Computes the output for the appended data, then resets the instance so that it can hash new data.</summary>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="outputLength"/> is less than 1.</exception>
    /// <exception cref="InvalidOperationException">The start of the output was read: call <see cref="Read"/> to read the rest, or <see cref="Reset"/> to hash new data.</exception>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public byte[] GetHashAndReset(int outputLength)
    {
        var destination = Keccak.AllocateCode(outputLength);
        GetHashAndReset(destination);
        return destination;
    }

    /// <summary>Computes the output for the appended data into a buffer, then resets the instance so that it can hash new data.</summary>
    /// <param name="destination">The buffer to fill with the output.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="destination"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">The start of the output was read: call <see cref="Read"/> to read the rest, or <see cref="Reset"/> to hash new data.</exception>
    /// <exception cref="ObjectDisposedException">The instance is disposed.</exception>
    public void GetHashAndReset(Span<byte> destination)
    {
        Keccak.ValidateCodeDestination(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sponge.IsSqueezing)
            throw new InvalidOperationException("The start of the output has been read. Call Reset to hash new data.");

        Read(destination);
        Reset();
    }

    /// <summary>Clears the key and the data from the memory of the instance, which cannot be used anymore.</summary>
    public void Dispose()
    {
        _sponge.Clear();
        _initialState.Clear();
        _disposed = true;
    }

    /// <summary>Computes the KMACXOF of data.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMACXOF128) or 256 (KMACXOF256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="source">The data X to authenticate.</param>
    /// <param name="outputLength">The length of the output, in bytes: at least 1.</param>
    /// <param name="customization">The customization string S.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is less than 1.</exception>
    public static byte[] HashData(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> source, int outputLength, ReadOnlySpan<byte> customization = default)
    {
        var destination = Keccak.AllocateCode(outputLength);
        Keccak.KmacXof(securityStrength, key, source, destination, customization);
        return destination;
    }

    /// <summary>Computes the KMACXOF of data into a buffer.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMACXOF128) or 256 (KMACXOF256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="source">The data X to authenticate.</param>
    /// <param name="destination">The buffer that receives the output, at least 1 byte.</param>
    /// <param name="customization">The customization string S.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="destination"/> is empty.</exception>
    public static void HashData(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> customization = default)
    {
        Keccak.ValidateCodeDestination(destination);
        Keccak.KmacXof(securityStrength, key, source, destination, customization);
    }

    /// <summary>Computes the KMACXOF of the content of a stream.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMACXOF128) or 256 (KMACXOF256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <param name="customization">The customization string S.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is less than 1.</exception>
    public static byte[] HashData(int securityStrength, ReadOnlySpan<byte> key, Stream source, int outputLength, ReadOnlySpan<byte> customization = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputLength);
        using var hash = new KmacXof(securityStrength, key, customization);
        StreamHashing.AppendStream(hash, source);
        return hash.GetHashAndReset(outputLength);
    }

    /// <summary>Computes the KMACXOF of the content of a stream.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KMACXOF128) or 256 (KMACXOF256).</param>
    /// <param name="key">The key K.</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <param name="customization">The customization string S.</param>
    /// <param name="cancellationToken">A token to stop reading the stream.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is less than 1.</exception>
    public static ValueTask<byte[]> HashDataAsync(int securityStrength, ReadOnlySpan<byte> key, Stream source, int outputLength, ReadOnlySpan<byte> customization = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputLength);
        return HashStreamAsync(new KmacXof(securityStrength, key, customization), source, outputLength, cancellationToken);
    }

    private static async ValueTask<byte[]> HashStreamAsync(KmacXof hash, Stream source, int outputLength, CancellationToken cancellationToken)
    {
        using (hash)
        {
            await StreamHashing.AppendStreamAsync(hash, source, cancellationToken).ConfigureAwait(false);
            return hash.GetHashAndReset(outputLength);
        }
    }
}
