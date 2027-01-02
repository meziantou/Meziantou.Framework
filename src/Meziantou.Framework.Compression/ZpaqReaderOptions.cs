namespace Meziantou.Framework.Compression;

/// <summary>The options that are specific to the ZPAQ archives: the version whose entries are read. The latest version is read by default.</summary>
public sealed class ZpaqReaderOptions
{
    /// <summary>
    /// Gets or sets the number of the version to read, from 1. Opening an archive that does not have this version throws an
    /// <see cref="ArgumentException"/>.
    /// </summary>
    public int? Version { get; set; }

    /// <summary>
    /// Gets or sets a date: the last version whose date is not after it is read. The archive has no entry when its first
    /// version is after this date.
    /// </summary>
    public DateTimeOffset? UntilDate { get; set; }
}
