namespace Meziantou.Framework.Compression;

/// <summary>Options to extract the entries of an archive to a directory.</summary>
public sealed class ArchiveExtractionOptions
{
    /// <summary>Gets or sets a value indicating whether the existing files are replaced. Otherwise, an <see cref="IOException"/> is thrown when a file exists. The default is <see langword="false"/>.</summary>
    public bool OverwriteFiles { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of entries to extract. The extraction throws an <see cref="InvalidDataException"/>
    /// before it writes the first entry over the limit. There is no limit by default.
    /// </summary>
    public int MaxEntryCount { get; set; } = int.MaxValue;

    /// <summary>
    /// Gets or sets the maximum number of bytes to write for all the entries. The bytes are counted while they are written,
    /// so the sizes that the archive declares are not trusted. The extraction throws an <see cref="InvalidDataException"/>
    /// when it reaches the limit. There is no limit by default.
    /// </summary>
    public long MaxTotalSize { get; set; } = long.MaxValue;

    /// <summary>
    /// Gets or sets a function that returns the path of an entry, relative to the destination directory, or
    /// <see langword="null"/> to skip the entry. The path is checked as the names of the archive are: it cannot leave the
    /// destination directory. The entries are extracted at their <see cref="ArchiveEntry.FullName"/> by default.
    /// </summary>
    public Func<ArchiveEntry, string?>? EntryPathSelector { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of threads that decompress the entries. Only the 7z archives, whose folders (solid
    /// blocks) are independent, use more than one. The default is 1.
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 1;
}
