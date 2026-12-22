namespace Meziantou.Framework.Compression;

/// <summary>The options of the decompression of an <see cref="XzStream"/>.</summary>
public sealed class XzDecompressionOptions
{
    /// <summary>
    /// Gets or sets the number of bytes the decoders may allocate for the dictionaries, whose size comes from the data. Data
    /// that need more are rejected with an <see cref="InvalidDataException"/>. The default is 2 GiB.
    /// </summary>
    /// <remarks>
    /// The memory grows with the decompressed data up to the size of the dictionary, unless the limit is close to that size:
    /// the memory is then allocated at once. When <see cref="MaxDegreeOfParallelism"/> is not 1, the limit applies to the
    /// total of the blocks in memory and of their dictionaries: fewer blocks are decompressed at the same time when they need
    /// more. When <see cref="EnableSeeking"/> is <see langword="true"/>, it also applies to the list of the blocks.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxMemoryUsage
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 2L * 1024 * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of threads that decompress the data. The default is 1.</summary>
    /// <value>1 to decompress on the calling thread, a larger value to decompress blocks on several threads, or -1 to use <see cref="Environment.ProcessorCount"/>.</value>
    /// <remarks>
    /// <para>
    /// Only the blocks whose header contains their sizes are decompressed on several threads: the ones that
    /// <see cref="XzCompressionOptions.MaxDegreeOfParallelism"/> and <c>xz --threads</c> write. Data that are compressed on one
    /// thread usually have a single block, without its sizes.
    /// </para>
    /// <para>
    /// The compressed and the decompressed blocks are kept in memory: see <see cref="MaxMemoryUsage"/>. A read may wait for the
    /// following blocks of the base stream before it returns the data of the first one, so use 1 thread when the base stream
    /// is a connection that sends the data little by little. The value is ignored when <see cref="EnableSeeking"/> is
    /// <see langword="true"/>, on the browser and on WASI.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is 0 or less than -1.</exception>
    public int MaxDegreeOfParallelism
    {
        get;
        set
        {
            if (value is 0 or < -1)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum degree of parallelism must be -1 or a positive number.");

            field = value;
        }
    } = 1;

    /// <summary>
    /// Gets or sets a value indicating whether the stream supports <see cref="XzStream.Seek"/>, <see cref="XzStream.Position"/>
    /// and <see cref="XzStream.Length"/>. The base stream must be seekable. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The XZ data are the data from the position of the base stream to its end. The position of the blocks comes from the
    /// index at the end of the data, which is read by the first operation that needs it. The base stream must not be used by
    /// anything else.
    /// </para>
    /// <para>
    /// A read decompresses the block that contains the position from its start, so random access is only fast in data that
    /// have several blocks: see <see cref="XzCompressionOptions.BlockSize"/>. The integrity check of a block is verified when
    /// the block is read to its end.
    /// </para>
    /// </remarks>
    public bool EnableSeeking { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to throw a <see cref="NotSupportedException"/> when the data have an integrity
    /// check whose type is not known, and which therefore cannot be verified. The default is <see langword="false"/>: the data
    /// are decompressed without being verified, as xz does with a warning.
    /// </summary>
    public bool ThrowOnUnsupportedCheck { get; set; }

    internal int GetThreadCount()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
            return 1;

        return MaxDegreeOfParallelism is -1 ? Environment.ProcessorCount : MaxDegreeOfParallelism;
    }
}
