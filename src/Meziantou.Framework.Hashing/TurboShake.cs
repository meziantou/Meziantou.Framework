namespace Meziantou.Framework.Hashing;

/// <summary>Computes the extendable-output functions TurboSHAKE128 and TurboSHAKE256 (RFC 9861).</summary>
/// <remarks>
/// <para>TurboSHAKE is the sponge of SHAKE with 12 rounds of the permutation instead of 24, which makes it about twice as fast.</para>
/// <para>
/// Use the static <see cref="HashData(int, ReadOnlySpan{byte}, int, byte)"/> methods to hash data in one call, or an instance
/// to append the data in several calls and read the output in several calls.
/// </para>
/// <para>Instances are not thread-safe.</para>
/// </remarks>
public sealed class TurboShake : IIncrementalHash
{
    /// <summary>The default domain separation byte D.</summary>
    public const byte DefaultDomainSeparation = 0x1F;

    private readonly KeccakSponge _initialState;
    private KeccakSponge _sponge;

    /// <summary>Initializes a new instance of the <see cref="TurboShake"/> class.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (TurboSHAKE128) or 256 (TurboSHAKE256).</param>
    /// <param name="domainSeparation">The domain separation byte D, in the range 0x01 to 0x7F.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="domainSeparation"/> is not in the range 0x01 to 0x7F.</exception>
    public TurboShake(int securityStrength, byte domainSeparation = DefaultDomainSeparation)
    {
        _initialState = Keccak.CreateTurboShake(securityStrength, domainSeparation);
        _sponge = _initialState;
        SecurityStrength = securityStrength;
    }

    /// <summary>Gets the security strength, in bits: 128 or 256.</summary>
    public int SecurityStrength { get; }

    /// <summary>Appends data to the input.</summary>
    /// <param name="data">The data to append.</param>
    /// <exception cref="InvalidOperationException">The output was read: call <see cref="Reset"/> to hash new data.</exception>
    public void AppendData(ReadOnlySpan<byte> data)
    {
        if (_sponge.IsSqueezing)
            throw new InvalidOperationException("Data cannot be appended once the output has been read. Call Reset to hash new data.");

        _sponge.Absorb(data);
    }

    /// <summary>Reads the next bytes of the output. The first call ends the input: no more data can be appended.</summary>
    /// <param name="destination">The buffer to fill with the next bytes of the output.</param>
    public void Read(Span<byte> destination)
    {
        _sponge.Squeeze(destination);
    }

    /// <summary>Discards the input and the output, which may depend on secret data, so that the instance can hash new data.</summary>
    public void Reset()
    {
        _sponge.Clear();
        _sponge = _initialState;
    }

    /// <summary>Computes the output for the appended data, then resets the instance so that it can hash new data.</summary>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="outputLength"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">The start of the output was read: call <see cref="Read"/> to read the rest, or <see cref="Reset"/> to hash new data.</exception>
    public byte[] GetHashAndReset(int outputLength)
    {
        var destination = Keccak.AllocateOutput(outputLength);
        GetHashAndReset(destination);
        return destination;
    }

    /// <summary>Computes the output for the appended data into a buffer, then resets the instance so that it can hash new data.</summary>
    /// <param name="destination">The buffer to fill with the output.</param>
    /// <exception cref="InvalidOperationException">The start of the output was read: call <see cref="Read"/> to read the rest, or <see cref="Reset"/> to hash new data.</exception>
    public void GetHashAndReset(Span<byte> destination)
    {
        if (_sponge.IsSqueezing)
            throw new InvalidOperationException("The start of the output has been read. Call Reset to hash new data.");

        Read(destination);
        Reset();
    }

    /// <summary>Computes the output of TurboSHAKE for data.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (TurboSHAKE128) or 256 (TurboSHAKE256).</param>
    /// <param name="source">The data to hash.</param>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <param name="domainSeparation">The domain separation byte D, in the range 0x01 to 0x7F.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, <paramref name="outputLength"/> is negative, or <paramref name="domainSeparation"/> is not in the range 0x01 to 0x7F.</exception>
    public static byte[] HashData(int securityStrength, ReadOnlySpan<byte> source, int outputLength, byte domainSeparation = DefaultDomainSeparation)
    {
        var destination = Keccak.AllocateOutput(outputLength);
        Keccak.TurboShake(securityStrength, source, destination, domainSeparation);
        return destination;
    }

    /// <summary>Computes the output of TurboSHAKE for data into a buffer.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (TurboSHAKE128) or 256 (TurboSHAKE256).</param>
    /// <param name="source">The data to hash.</param>
    /// <param name="destination">The buffer to fill with the output.</param>
    /// <param name="domainSeparation">The domain separation byte D, in the range 0x01 to 0x7F.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="domainSeparation"/> is not in the range 0x01 to 0x7F.</exception>
    public static void HashData(int securityStrength, ReadOnlySpan<byte> source, Span<byte> destination, byte domainSeparation = DefaultDomainSeparation)
    {
        Keccak.TurboShake(securityStrength, source, destination, domainSeparation);
    }

    /// <summary>Computes the output of TurboSHAKE of the content of a stream.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (TurboSHAKE128) or 256 (TurboSHAKE256).</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <param name="domainSeparation">The domain separation byte D, in the range 0x01 to 0x7F.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, <paramref name="outputLength"/> is negative, or <paramref name="domainSeparation"/> is not in the range 0x01 to 0x7F.</exception>
    public static byte[] HashData(int securityStrength, Stream source, int outputLength, byte domainSeparation = DefaultDomainSeparation)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(outputLength);
        var hash = new TurboShake(securityStrength, domainSeparation);
        StreamHashing.AppendStream(hash, source);
        return hash.GetHashAndReset(outputLength);
    }

    /// <summary>Computes the output of TurboSHAKE of the content of a stream.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (TurboSHAKE128) or 256 (TurboSHAKE256).</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <param name="domainSeparation">The domain separation byte D, in the range 0x01 to 0x7F.</param>
    /// <param name="cancellationToken">A token to stop reading the stream.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, <paramref name="outputLength"/> is negative, or <paramref name="domainSeparation"/> is not in the range 0x01 to 0x7F.</exception>
    public static ValueTask<byte[]> HashDataAsync(int securityStrength, Stream source, int outputLength, byte domainSeparation = DefaultDomainSeparation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(outputLength);
        return HashStreamAsync(new TurboShake(securityStrength, domainSeparation), source, outputLength, cancellationToken);
    }

    private static async ValueTask<byte[]> HashStreamAsync(TurboShake hash, Stream source, int outputLength, CancellationToken cancellationToken)
    {
        await StreamHashing.AppendStreamAsync(hash, source, cancellationToken).ConfigureAwait(false);
        return hash.GetHashAndReset(outputLength);
    }
}
