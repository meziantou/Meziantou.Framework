namespace Meziantou.Framework.Compression;

/// <summary>The options to create or update a ZPAQ archive.</summary>
public sealed class ZpaqCompressionOptions
{
    private int _level = 1;
    private int _maxDegreeOfParallelism = 1;

    /// <summary>
    /// Gets or sets the compression level, as in the zpaq tool: 0 only deduplicates, 1 and 2 use LZ77, 3 and 4 use BWT, LZ77 or a
    /// context model, and 5 uses a large context model. Reading the levels 4 and 5 is as slow as writing them. The default is 1.
    /// </summary>
    public int Level
    {
        get => _level;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 5);
            _level = value;
        }
    }

    /// <summary>
    /// Gets or sets the password that encrypts the whole archive, its names included, with AES-256. An update uses the encryption
    /// of the archive: the password must be the one of the archive, or <see langword="null"/> when it is in
    /// <see cref="ArchiveReaderOptions.Password"/>.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of threads that compress the blocks, or -1 to use one thread per processor. The archive does
    /// not depend on it. A block has at most 16 MiB at the levels 0 and 1, and 64 MiB at the other ones. A thread needs up to 12
    /// times the size of its block, and about 850 MB at the level 5. The default is 1.
    /// </summary>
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
    /// Gets or sets the date of the version, with a precision of a second, or <see langword="null"/> for the current time. It is
    /// also the last write time of the entries that do not come from a file. The dates of the versions increase: when the previous
    /// version is not older, the date of the new one is a second after it.
    /// </summary>
    public DateTimeOffset? VersionDate { get; set; }

    internal ZpaqCompressionOptions Clone() => (ZpaqCompressionOptions)MemberwiseClone();
}
