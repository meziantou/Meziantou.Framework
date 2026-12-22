namespace Meziantou.Framework.Compression;

/// <summary>The options of the decompression of an <see cref="LzmaStream"/>.</summary>
public sealed class LzmaDecompressionOptions
{
    /// <summary>
    /// Gets or sets the number of bytes the decoder may allocate for the dictionary, whose size comes from the data. Data that
    /// need more are rejected with an <see cref="InvalidDataException"/>. The default is 2 GiB.
    /// </summary>
    /// <remarks>The memory grows with the decompressed data up to the size of the dictionary, unless the limit is close to that size: the memory is then allocated at once.</remarks>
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

    /// <summary>
    /// Gets or sets a value indicating whether to throw an <see cref="InvalidDataException"/> when other data follow the LZMA
    /// data, as xz does. The default is <see langword="false"/>: the other data are ignored.
    /// </summary>
    /// <remarks>The end of the data is then reported only when the base stream ends.</remarks>
    public bool ThrowOnTrailingData { get; set; }
}
