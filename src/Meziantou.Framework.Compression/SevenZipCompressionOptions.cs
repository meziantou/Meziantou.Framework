namespace Meziantou.Framework.Compression;

/// <summary>Options to write a 7z archive. The defaults are the ones of 7-Zip: LZMA2 at level 5, solid, with compressed headers.</summary>
public sealed class SevenZipCompressionOptions
{
    private int _level = 5;
    private int? _dictionarySize;
    private long _solidBlockSize;
    private int _solidFileCount;
    private int _maxDegreeOfParallelism = 1;
    private long? _parallelBlockSize;

    /// <summary>Gets or sets the compression method. The default is <see cref="SevenZipCompressionMethod.Lzma2"/>.</summary>
    public SevenZipCompressionMethod Method { get; set; } = SevenZipCompressionMethod.Lzma2;

    /// <summary>
    /// Gets or sets the compression level, from 0 to 9, as the <c>-mx</c> switch of 7-Zip. The default is 5. Level 0 stores the
    /// data (<see cref="SevenZipCompressionMethod.Copy"/>) whatever the method.
    /// </summary>
    public int Level
    {
        get => _level;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 9);
            _level = value;
        }
    }

    /// <summary>
    /// Gets or sets the size of the dictionary of LZMA and LZMA2, the memory of the PPMd model, or the block size of BZip2 (in
    /// bytes, rounded to a multiple of 100,000 from 100,000 to 900,000). <see langword="null"/> uses the size of the level.
    /// </summary>
    public int? DictionarySize
    {
        get => _dictionarySize;
        set
        {
            if (value is < 4096)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The dictionary size must be at least 4096 bytes.");

            _dictionarySize = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the content of several files is compressed together, in one folder (a solid
    /// block). The default is <see langword="true"/>. A solid archive is smaller, but reading a file decodes the files before
    /// it in its folder.
    /// </summary>
    public bool Solid { get; set; } = true;

    /// <summary>Gets or sets the number of bytes of content after which a solid folder is closed, or 0 for no limit (the default).</summary>
    public long SolidBlockSize
    {
        get => _solidBlockSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _solidBlockSize = value;
        }
    }

    /// <summary>Gets or sets the number of files after which a solid folder is closed, or 0 for no limit (the default).</summary>
    public int SolidFileCount
    {
        get => _solidFileCount;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _solidFileCount = value;
        }
    }

    /// <summary>
    /// Gets or sets the filter applied before the compression. The default, <see cref="SevenZipFilter.Auto"/>, applies the x86
    /// filter to the executables (by their extension), and writes them to their own folders.
    /// </summary>
    public SevenZipFilter Filter { get; set; } = SevenZipFilter.Auto;

    /// <summary>
    /// Gets or sets the password that encrypts the content with AES-256, or <see langword="null"/> to not encrypt it. The names
    /// of the entries are encrypted too only with <see cref="EncryptHeaders"/>.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the headers (the names, sizes and times of the entries) are encrypted, as the
    /// <c>-mhe=on</c> switch of 7-Zip. It requires a <see cref="Password"/>.
    /// </summary>
    public bool EncryptHeaders { get; set; }

    /// <summary>Gets or sets a value indicating whether the headers are compressed with LZMA. The default is <see langword="true"/>.</summary>
    public bool CompressHeaders { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum number of threads that compress the data with <see cref="SevenZipCompressionMethod.Lzma2"/>, as the
    /// <c>-mmt</c> switch of 7-Zip. The default is 1. The other methods use 1 thread.
    /// </summary>
    /// <value>1 to compress on the calling thread, a larger value to compress blocks of <see cref="ParallelBlockSize"/> bytes on several threads, or -1 to use <see cref="Environment.ProcessorCount"/>.</value>
    /// <remarks>
    /// <para>
    /// The blocks are compressed independently, so the archive is a bit larger than with 1 thread. The compressed data is the
    /// same for all the values other than 1, on all the machines. From the level 5, a second thread finds the matches of each
    /// block, so even data of a single block is compressed faster.
    /// </para>
    /// <para>
    /// The blocks are kept in memory, and each thread has its own dictionary. The number of blocks compressed at the same time
    /// is limited to use at most about half of the memory available to the process. Use a smaller <see cref="DictionarySize"/>
    /// or <see cref="ParallelBlockSize"/> to use less memory. The browser and WASI compress the blocks on the calling thread.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is 0 or less than -1.</exception>
    public int MaxDegreeOfParallelism
    {
        get => _maxDegreeOfParallelism;
        set
        {
            if (value is 0 or < -1)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum degree of parallelism must be -1 or a positive number.");

            _maxDegreeOfParallelism = value;
        }
    }

    /// <summary>
    /// Gets or sets the number of bytes of data of the LZMA2 blocks that are compressed in parallel, when
    /// <see cref="MaxDegreeOfParallelism"/> is not 1. The default, <see langword="null"/>, uses the size of 7-Zip: 4 times the
    /// dictionary size, from 1 MiB to 256 MiB. Smaller blocks use more threads and less memory, but compress less.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 4096.</exception>
    public long? ParallelBlockSize
    {
        get => _parallelBlockSize;
        set
        {
            if (value is < 4096)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The block size must be at least 4096 bytes.");

            _parallelBlockSize = value;
        }
    }

    internal SevenZipCompressionOptions Clone() => (SevenZipCompressionOptions)MemberwiseClone();
}
