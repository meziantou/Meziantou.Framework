namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>The content of the headers of an archive.</summary>
internal sealed class SevenZipDatabase
{
    public List<SevenZipFolder> Folders { get; } = [];

    public List<SevenZipFileItem> Files { get; } = [];

    /// <summary>Gets or sets the headers, decoded.</summary>
    public byte[] Header { get; set; } = [];

    /// <summary>Gets or sets the properties of the archive, as stored in the headers, with their end marker.</summary>
    public byte[] ArchiveProperties { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether the headers have data that the writer cannot write again, such as comments.</summary>
    public bool HasUnsupportedProperties { get; set; }

    /// <summary>Gets or sets a value indicating whether the headers are encrypted.</summary>
    public bool HasEncryptedHeaders { get; set; }
}
