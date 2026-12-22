namespace Meziantou.Framework.Compression;

/// <summary>Options to compress data with <see cref="BZip2Stream"/>.</summary>
public sealed class BZip2CompressionOptions
{
    /// <summary>
    /// Gets or sets the size of the blocks, in hundreds of kB, from 1 to 9 (the options <c>-1</c> to <c>-9</c> of bzip2). Larger
    /// blocks compress better and need more memory to compress and decompress. The default is 9.
    /// </summary>
    public int BlockSize
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 9);
            field = value;
        }
    } = 9;

    /// <summary>Gets or sets the maximum number of threads that compress the data. The default is 1.</summary>
    /// <value>1 to compress on the calling thread, a larger value to compress the blocks on several threads, or -1 to use <see cref="Environment.ProcessorCount"/>.</value>
    /// <remarks>
    /// The output is the same for all the values. The calling thread writes the blocks to the output, and compresses some of them.
    /// At most 2 blocks per thread are in memory, and each thread uses up to 23 MiB for the blocks of 900 kB. The number of
    /// threads is limited to use at most about half of the memory available to the process. The browser and WASI compress the
    /// blocks on the calling thread.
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
}
