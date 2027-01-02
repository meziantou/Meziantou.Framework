namespace Meziantou.Framework.Compression;

/// <summary>Options to extract the entries of an archive to a directory.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/ArchiveFileTests.cs" ref:region="ArchiveExtractionOptions_Limits" ref:dedent="true">
/// var options = new ArchiveExtractionOptions
/// {
///     OverwriteFiles = true,
///
///     // An archive that has more entries, more content, or more nested directories, throws an InvalidDataException
///     MaxEntryCount = 10_000,
///     MaxTotalSize = 1024 * 1024 * 1024,
///     MaxDirectoryDepth = 100,
///
///     // Extracts the text files only
///     EntryPathSelector = entry =&gt; entry.FullName.EndsWith(".txt", StringComparison.Ordinal) ? entry.FullName : null,
/// };
///
/// ArchiveFile.ExtractToDirectory(path, destination, options);
/// </code>
/// </example>
public sealed class ArchiveExtractionOptions
{
    /// <summary>Gets or sets a value indicating whether the existing files are replaced. Otherwise, an <see cref="IOException"/> is thrown when a file exists. The default is <see langword="false"/>.</summary>
    public bool OverwriteFiles { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of entries to extract (files, directories and links). The entries that
    /// <see cref="EntryPathSelector"/> skips are not counted. The extraction throws an <see cref="InvalidDataException"/>
    /// before it writes the first entry over the limit. There is no limit by default.
    /// </summary>
    public int MaxEntryCount
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = int.MaxValue;

    /// <summary>
    /// Gets or sets the maximum number of bytes to write for all the entries. The bytes are counted while they are written,
    /// so the sizes that the archive declares are not trusted. A hard link is not counted, except when the file system does
    /// not support it and the content of its target is copied. The extraction throws an <see cref="InvalidDataException"/>
    /// before it writes more bytes than the limit. There is no limit by default.
    /// </summary>
    public long MaxTotalSize
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = long.MaxValue;

    /// <summary>
    /// Gets or sets the maximum number of nested directories that the path of an entry can have under the destination
    /// directory. The directory of a directory entry is counted, and the <c>.</c> and <c>..</c> segments are resolved first:
    /// <c>a/b/file.txt</c>, <c>a/b/</c> and <c>./a/c/../b/</c> have 2 directories. The extraction throws an
    /// <see cref="InvalidDataException"/> before it creates a directory for an entry over the limit. The default is 1,000.
    /// </summary>
    /// <remarks>
    /// The operating system can have a lower limit: the length of a path is limited to about 1,000 bytes on macOS and
    /// 4,000 bytes on Linux. Many applications cannot open or delete a tree of several thousands of nested directories,
    /// <see cref="Directory.Delete(string, bool)"/> included.
    /// </remarks>
    public int MaxDirectoryDepth
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 1000;

    /// <summary>
    /// Gets or sets a function that returns the path of an entry, relative to the destination directory, or
    /// <see langword="null"/> to skip the entry. The path is checked as the names of the archive are: it cannot leave the
    /// destination directory. The entries are extracted at their <see cref="ArchiveEntry.FullName"/> by default.
    /// </summary>
    /// <remarks>
    /// A hard link follows its target to the path that the function returned for it, and the extraction throws an
    /// <see cref="IOException"/> when the target is skipped. The target of a symbolic link is not changed.
    /// </remarks>
    public Func<ArchiveEntry, string?>? EntryPathSelector { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of threads that decompress the entries. Only the 7z archives, whose folders (solid
    /// blocks) are independent, and the ZPAQ archives, whose blocks are, use more than one. The default is 1.
    /// </summary>
    public int MaxDegreeOfParallelism
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1;
}
