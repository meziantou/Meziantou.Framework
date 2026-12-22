namespace Meziantou.Framework.Email;

/// <summary>An entity that contains a message (<c>message/rfc822</c>), such as a forwarded message.</summary>
public sealed class MimeMessagePart : MimeEntity
{
    private MimeMessage? _sourceMessage;
    private string? _sourceEncoding;

    /// <summary>Initializes a new instance of the <see cref="MimeMessagePart"/> class.</summary>
    /// <param name="message">The message.</param>
    public MimeMessagePart(MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Message = message;
        ContentType = new MimeContentType("message", "rfc822");
    }

    internal MimeMessagePart(MimeMessage message, bool parsed)
    {
        _ = parsed;
        Message = message;
    }

    /// <summary>Gets or sets the message.</summary>
    public MimeMessage Message { get; set; }

    private string? TransferEncoding => Headers["Content-Transfer-Encoding"]?.Trim().ToLowerInvariant();

    private protected override bool IsContentUnchanged => ReferenceEquals(Message, _sourceMessage) && Message.IsUnchanged && (!AreHeadersChanged || TransferEncoding == _sourceEncoding);

    internal override void SetSource(ReadOnlyMemory<byte> content)
    {
        base.SetSource(content);
        _sourceMessage = Message;
        _sourceEncoding = TransferEncoding;
    }

    private protected override void FormatTo(Stream stream)
    {
        using var buffer = new MemoryStream();
        Message.WriteTo(buffer);
        var content = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        var encoding = TransferEncoding;
        if (encoding is not ("base64" or "quoted-printable"))
        {
            // The message is written as it is: only an encoding that does not transform it applies (RFC 2046, section 5.2.1),
            // and it is 7bit when the part has none
            if (encoding is not ("8bit" or "binary") && !System.Text.Ascii.IsValid(content))
            {
                Headers.Set("Content-Transfer-Encoding", MimeHeader.CreateRaw("Content-Transfer-Encoding", "8bit"));
            }
            else if (encoding is not (null or "7bit" or "8bit" or "binary"))
            {
                Headers.RemoveAll("Content-Transfer-Encoding");
            }

            Internals.MimeWriter.WriteHeaders(stream, Headers);
            stream.Write(content);
            return;
        }

        // A message read encoded is written in base64: its decoded lines can be the delimiters of an enclosing multipart, which
        // quoted-printable writes as they are. Base64 cannot contain a delimiter, and keeps the line breaks of the message.
        if (encoding is not "base64")
        {
            Headers.Set("Content-Transfer-Encoding", MimeHeader.CreateRaw("Content-Transfer-Encoding", "base64"));
        }

        Internals.MimeWriter.WriteHeaders(stream, Headers);
        stream.Write(Internals.MimeEncoding.EncodeBase64(content));
    }
}
