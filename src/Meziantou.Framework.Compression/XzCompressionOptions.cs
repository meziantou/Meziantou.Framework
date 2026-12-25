using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression;

/// <summary>The options of the compression of an <see cref="XzStream"/>.</summary>
public sealed class XzCompressionOptions
{
    /// <summary>Gets or sets the preset of xz, from 0 (fastest) to 9 (smallest output). The default is 6.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 0 and 9.</exception>
    public int Preset
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 9);
            field = value;
        }
    } = 6;

    /// <summary>Gets or sets the dictionary size in bytes, from 4 KiB to 1.5 GiB, or <see langword="null"/> to use the one of the preset.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 4 KiB and 1.5 GiB.</exception>
    public int? DictionarySize
    {
        get;
        set
        {
            if (value is { } size)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(size, LzmaConstants.MinDictionarySize, nameof(value));
                ArgumentOutOfRangeException.ThrowIfGreaterThan(size, LzmaEncoderSettings.MaxDictionarySize, nameof(value));
            }

            field = value;
        }
    }

    /// <summary>Gets or sets the integrity check of the blocks. The default is <see cref="XzCheck.Crc64"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a member of <see cref="XzCheck"/>.</exception>
    public XzCheck Check
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The check is not supported.");

            field = value;
        }
    } = XzCheck.Crc64;

    /// <summary>
    /// Gets or sets the number of bytes of uncompressed data of each block. The default, 0, writes a single block or, when
    /// <see cref="MaxDegreeOfParallelism"/> is not 1, blocks of 3 times the dictionary size (at least 1 MiB), as xz.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long BlockSize
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>Gets or sets the maximum number of threads that compress the data. The default is 1.</summary>
    /// <value>1 to compress on the calling thread, a larger value to compress blocks of <see cref="BlockSize"/> bytes on several threads, or -1 to use <see cref="Environment.ProcessorCount"/>.</value>
    /// <remarks>
    /// <para>
    /// The blocks are compressed independently, so the output is a bit larger than with 1 thread. It is the same for all the
    /// values other than 1, on all the machines. From the preset 4, up to 3 other threads find the matches of each block, so even
    /// data of a single block is compressed faster.
    /// </para>
    /// <para>
    /// An even number of threads is best from the preset 4: with an odd number, one of the blocks has a single thread.
    /// </para>
    /// <para>
    /// The blocks are kept in memory, and each thread has its own dictionary. The number of blocks compressed at the same time
    /// is limited to use at most about half of the memory available to the process. Use a smaller <see cref="DictionarySize"/>
    /// or <see cref="BlockSize"/> to use less memory. The browser and WASI compress the blocks on the calling thread.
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
    /// Gets or sets the filters applied to the data before the compression, in their order: at most 3. The default is no filter.
    /// A filter improves the compression of the data it is made for only, such as the executables of an architecture for a branch filter.
    /// </summary>
    /// <exception cref="ArgumentException">There are more than 3 filters, or one of them is <see langword="null"/>.</exception>
    public IReadOnlyList<XzFilter> Filters
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            XzFilter[] filters = [.. value];
            if (filters.Length > XzFormat.MaxFilterCount - 1)
                throw new ArgumentException("An XZ block has at most 3 filters before the compression.", nameof(value));

            if (Array.IndexOf(filters, null) >= 0)
                throw new ArgumentException("A filter is null.", nameof(value));

            field = filters;
        }
    } = [];

    /// <summary>Gets or sets a value indicating whether to use the slower variant of the preset, which may compress better (<c>xz --extreme</c>).</summary>
    public bool Extreme { get; set; }

    internal LzmaEncoderSettings CreateSettings()
    {
        var settings = LzmaEncoderSettings.FromPreset(Preset, Extreme);
        if (DictionarySize is { } dictionarySize)
        {
            settings.DictionarySize = dictionarySize;
        }

        return settings;
    }

    internal int GetCheckType() => Check switch
    {
        XzCheck.None => 0,
        XzCheck.Crc32 => 1,
        XzCheck.Crc64 => 4,
        _ => 10,
    };
}
