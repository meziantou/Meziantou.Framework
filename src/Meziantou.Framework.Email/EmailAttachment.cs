namespace Meziantou.Framework.Email;

/// <summary>An attachment of an <see cref="EmailMessage"/>: a file, or an embedded message.</summary>
public sealed class EmailAttachment
{
    /// <summary>Gets or sets the file name.</summary>
    /// <remarks>The name of an attachment that was read is the one the sender wrote. It is not a safe file name: it can contain directory separators, <c>..</c>, a drive or characters that a file name cannot have. Do not combine it with a path without checking it.</remarks>
    public string? FileName { get; set; }

    /// <summary>Gets or sets the MIME type of the content, such as <c>image/png</c>.</summary>
    public string ContentType { get; set; } = "application/octet-stream";

    /// <summary>Gets or sets the identifier of the content, without angle brackets, which an HTML body references with <c>cid:</c> URLs.</summary>
    public string? ContentId { get; set; }

    /// <summary>Gets or sets whether the attachment is shown in the body, such as an image of an HTML body, rather than listed as a file.</summary>
    public bool IsInline { get; set; }

    /// <summary>Gets or sets the content of a file attachment.</summary>
    public ReadOnlyMemory<byte> Content { get; set; }

    /// <summary>Gets or sets the message of an attachment that is a message, or <see langword="null"/> for a file.</summary>
    /// <remarks><see cref="EmailMessage.FromMime(MimeMessage)"/> reads 32 levels of embedded messages: a deeper one is a <c>message/rfc822</c> attachment without this property, whose <see cref="Content"/> has the bytes of the message.</remarks>
    public EmailMessage? EmbeddedMessage { get; set; }

    /// <summary>Returns the file name.</summary>
    /// <returns>The file name.</returns>
    public override string ToString() => FileName ?? "";
}
