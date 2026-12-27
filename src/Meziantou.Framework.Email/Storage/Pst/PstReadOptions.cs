namespace Meziantou.Framework.Email.Storage;

/// <summary>The options of <see cref="PstFile"/>, <see cref="MsgFile"/> and <see cref="TnefFile"/>. The limits protect the reader from files crafted to make it use too much memory or time.</summary>
public sealed class PstReadOptions
{
    internal static PstReadOptions Default { get; } = new();

    /// <summary>Gets or sets whether the reader checks the CRC of the pages and the blocks it reads. The default is <see langword="true"/>.</summary>
    public bool VerifyChecksums { get; set; } = true;

    /// <summary>Gets or sets the maximum number of levels of the B-trees (pages, data trees, subnode trees, heaps). The default is 32.</summary>
    public int MaxTreeDepth { get; set; } = 32;

    /// <summary>Gets or sets the maximum depth of embedded messages (a message attached to a message). The default is 32.</summary>
    public int MaxEmbeddedMessageDepth { get; set; } = 32;

    /// <summary>Gets or sets the maximum number of embedded messages of an item, the embedded messages of its embedded messages included. The default is 10,000.</summary>
    public int MaxEmbeddedMessageCount { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum depth of the folders of an Outlook data file, below its root folder. The default is 300.</summary>
    public int MaxFolderDepth { get; set; } = 300;

    /// <summary>Gets or sets the maximum size, in bytes, of a property value or a structure the reader loads in memory. The default is 256 MB. Attachment contents read with <see cref="MapiAttachment.OpenRead"/> are not limited.</summary>
    public long MaxPropertySize { get; set; } = 256L * 1024 * 1024;

    /// <summary>Gets or sets the maximum total size, in bytes, of the bodies and the attachments <see cref="EmailMessage.FromMapi"/> loads for an item, the ones of its embedded messages included. The default is 1 GB.</summary>
    public long MaxItemContentSize { get; set; } = 1024L * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of pages and blocks kept in memory. The default is 256.</summary>
    public int CacheSize { get; set; } = 256;

    /// <summary>Gets or sets the code page of the 8-bit strings of the objects that do not give theirs: the folders and the store of an ANSI file, and the messages without <c>PidTagMessageCodepage</c>. The default is 1252 (Western European).</summary>
    public int DefaultCodePage { get; set; } = 1252;
}
