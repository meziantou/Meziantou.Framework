namespace Meziantou.Framework.Hashing;

/// <summary>Computes the extendable-output functions KT128 and KT256 (KangarooTwelve, RFC 9861).</summary>
/// <remarks>
/// <para>
/// KangarooTwelve is a tree hash over TurboSHAKE: the data is split in chunks of 8 KiB, whose hashes are combined. Several
/// chunks are hashed at the same time when the processor has vector instructions and when a call provides enough data, from
/// 16 KiB (Arm64), 32 KiB (AVX2) or 64 KiB (AVX-512).
/// </para>
/// <para>
/// Use the static <see cref="HashData(int, ReadOnlySpan{byte}, int, ReadOnlySpan{byte})"/> methods to hash data in one call,
/// or an instance to append the data in several calls and read the output in several calls.
/// </para>
/// <para>Instances are not thread-safe.</para>
/// </remarks>
public sealed class KangarooTwelve : IIncrementalHash
{
    private readonly byte[] _customization;
    private KangarooTwelveTree _tree;

    /// <summary>Initializes a new instance of the <see cref="KangarooTwelve"/> class.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KT128) or 256 (KT256).</param>
    /// <param name="customization">The customization string C.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256.</exception>
    public KangarooTwelve(int securityStrength, ReadOnlySpan<byte> customization = default)
    {
        _tree = new KangarooTwelveTree(securityStrength);
        _customization = customization.ToArray();
        SecurityStrength = securityStrength;
    }

    /// <summary>Gets the security strength, in bits: 128 or 256.</summary>
    public int SecurityStrength { get; }

    /// <summary>Appends data to the input.</summary>
    /// <param name="data">The data to append.</param>
    /// <exception cref="InvalidOperationException">The output was read: call <see cref="Reset"/> to hash new data.</exception>
    public void AppendData(ReadOnlySpan<byte> data)
    {
        if (_tree.IsSqueezing)
            throw new InvalidOperationException("Data cannot be appended once the output has been read. Call Reset to hash new data.");

        _tree.Absorb(data);
    }

    /// <summary>Reads the next bytes of the output. The first call ends the input: no more data can be appended.</summary>
    /// <param name="destination">The buffer to fill with the next bytes of the output.</param>
    public void Read(Span<byte> destination)
    {
        if (!_tree.IsSqueezing)
        {
            _tree.Finish(_customization);
        }

        _tree.Squeeze(destination);
    }

    /// <summary>Discards the input and the output, which may depend on secret data, so that the instance can hash new data.</summary>
    public void Reset()
    {
        _tree.Clear();
        _tree = new KangarooTwelveTree(SecurityStrength);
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
        if (_tree.IsSqueezing)
            throw new InvalidOperationException("The start of the output has been read. Call Reset to hash new data.");

        Read(destination);
        Reset();
    }

    /// <summary>Computes the output of KangarooTwelve for data.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KT128) or 256 (KT256).</param>
    /// <param name="source">The data to hash.</param>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <param name="customization">The customization string C.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is negative.</exception>
    public static byte[] HashData(int securityStrength, ReadOnlySpan<byte> source, int outputLength, ReadOnlySpan<byte> customization = default)
    {
        var destination = Keccak.AllocateOutput(outputLength);
        Keccak.KangarooTwelve(securityStrength, source, destination, customization);
        return destination;
    }

    /// <summary>Computes the output of KangarooTwelve for data into a buffer.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KT128) or 256 (KT256).</param>
    /// <param name="source">The data to hash.</param>
    /// <param name="destination">The buffer to fill with the output.</param>
    /// <param name="customization">The customization string C.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256.</exception>
    public static void HashData(int securityStrength, ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> customization = default)
    {
        Keccak.KangarooTwelve(securityStrength, source, destination, customization);
    }

    /// <summary>Computes the output of KangarooTwelve of the content of a stream.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KT128) or 256 (KT256).</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <param name="customization">The customization string C.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is negative.</exception>
    public static byte[] HashData(int securityStrength, Stream source, int outputLength, ReadOnlySpan<byte> customization = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(outputLength);
        var hash = new KangarooTwelve(securityStrength, customization);
        StreamHashing.AppendStream(hash, source);
        return hash.GetHashAndReset(outputLength);
    }

    /// <summary>Computes the output of KangarooTwelve of the content of a stream.</summary>
    /// <param name="securityStrength">The security strength, in bits: 128 (KT128) or 256 (KT256).</param>
    /// <param name="source">The stream to hash, read from its current position to its end.</param>
    /// <param name="outputLength">The length of the output, in bytes.</param>
    /// <param name="customization">The customization string C.</param>
    /// <param name="cancellationToken">A token to stop reading the stream.</param>
    /// <returns>The output, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="securityStrength"/> is not 128 or 256, or <paramref name="outputLength"/> is negative.</exception>
    public static ValueTask<byte[]> HashDataAsync(int securityStrength, Stream source, int outputLength, ReadOnlySpan<byte> customization = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(outputLength);
        return HashStreamAsync(new KangarooTwelve(securityStrength, customization), source, outputLength, cancellationToken);
    }

    private static async ValueTask<byte[]> HashStreamAsync(KangarooTwelve hash, Stream source, int outputLength, CancellationToken cancellationToken)
    {
        await StreamHashing.AppendStreamAsync(hash, source, cancellationToken).ConfigureAwait(false);
        return hash.GetHashAndReset(outputLength);
    }
}
