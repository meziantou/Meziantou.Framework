namespace Meziantou.Framework.Compression;

/// <summary>The mode of a <see cref="ZpaqArchive"/>.</summary>
public enum ZpaqArchiveMode
{
    /// <summary>The archive is read: its entries can be opened for reading.</summary>
    Read,

    /// <summary>The archive is created, with one version: entries can be added, and the archive is complete when it is disposed. The stream must be writable and seekable.</summary>
    Create,

    /// <summary>
    /// A version is added to the archive: entries can be read, added and deleted. The version is written after the previous ones,
    /// which do not change, and it is complete when the archive is disposed. The stream must be readable, writable and seekable.
    /// </summary>
    Update,
}
