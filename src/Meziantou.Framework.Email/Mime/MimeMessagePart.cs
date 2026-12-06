namespace Meziantou.Framework.Email;

/// <summary>An entity that contains a message (<c>message/rfc822</c>), such as a forwarded message.</summary>
public sealed class MimeMessagePart : MimeEntity
{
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

    internal override void WriteTo(Stream stream)
    {
        var encoding = Headers["Content-Transfer-Encoding"]?.Trim().ToLowerInvariant();
        if (encoding is not ("base64" or "quoted-printable"))
        {
            // The message is written as it is: another transfer encoding of the original part does not apply to it
            Headers.RemoveAll("Content-Transfer-Encoding");
            Internals.MimeWriter.WriteHeaders(stream, Headers);
            Message.WriteTo(stream);
            return;
        }

        // A message read encoded is written in base64: its decoded lines can be the delimiters of an enclosing multipart, which
        // quoted-printable writes as they are. Base64 cannot contain a delimiter, and keeps the line breaks of the message.
        if (encoding is not "base64")
        {
            Headers.Set("Content-Transfer-Encoding", MimeHeader.CreateRaw("Content-Transfer-Encoding", "base64"));
        }

        using var buffer = new MemoryStream();
        Message.WriteTo(buffer);
        Internals.MimeWriter.WriteHeaders(stream, Headers);
        stream.Write(Internals.MimeEncoding.EncodeBase64(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }
}
