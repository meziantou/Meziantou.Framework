namespace Meziantou.Framework.Email;

/// <summary>The options of the MIME reader. The limits protect it from messages crafted to make it use too much memory or time.</summary>
public sealed class MimeReadOptions
{
    internal static MimeReadOptions Default { get; } = new();

    /// <summary>Gets or sets the maximum depth of the multiparts and of the embedded messages. A deeper entity is read as a leaf part. The default is 64.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of parts of one multipart. The default is 10,000. A message can have several multiparts: see <see cref="MaxTotalParts"/>.</summary>
    public int MaxParts { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum number of parts of a message: the parts of all its multiparts and its embedded messages, with their own parts. The default is 100,000.</summary>
    public int MaxTotalParts { get; set; } = 100_000;

    /// <summary>Gets or sets the maximum number of headers of a message, of a part or of an embedded message. The default is 10,000.</summary>
    public int MaxHeaders { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum size, in bytes, of a message read from a stream or a file. The default is 1 GB. It does not apply to a message read from bytes, which are already in memory.</summary>
    public long MaxSize { get; set; } = 1024L * 1024 * 1024;
}
