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

    internal MimeMessagePart(MimeMessage message, MimeHeaderCollection headers, MimeContentType? defaultContentType)
        : base(headers, defaultContentType)
    {
        Message = message;
    }

    /// <summary>Gets or sets the message.</summary>
    public MimeMessage Message { get; set; }

    private string? TransferEncoding => Headers.Find("Content-Transfer-Encoding")?.TransferEncoding;

    private protected override bool IsContentUnchanged => ReferenceEquals(Message, _sourceMessage) && Message.IsUnchanged && (!AreHeadersChanged || TransferEncoding == _sourceEncoding);

    internal override void SetSource(ReadOnlyMemory<byte> content)
    {
        base.SetSource(content);
        _sourceMessage = Message;
        _sourceEncoding = TransferEncoding;
    }

    private protected override void FormatTo(Stream stream)
    {
        if (stream is Internals.MimeOutput output)
        {
            FormatTo(output);
        }
        else
        {
            Internals.MimeOutput.Write(stream, FormatTo);
        }
    }

    private void FormatTo(Internals.MimeOutput output)
    {
        Headers.NormalizeTransferEncoding();
        var encoding = TransferEncoding;
        if (encoding is not ("base64" or "quoted-printable"))
        {
            Internals.MimeWriter.WriteHeaders(output, Headers);
            var count = output.NonAsciiWriteCount;
            Message.WriteTo(output);
            if (!output.IsChecking)
            {
                return;
            }

            // The message is written as it is: only an encoding that does not transform it applies (RFC 2046, section 5.2.1),
            // and it is 7bit when the part has none. The header is set by the check, before the part is written.
            if (encoding is not ("8bit" or "binary") && output.NonAsciiWriteCount != count)
            {
                Headers.Set("Content-Transfer-Encoding", MimeHeader.CreateRaw("Content-Transfer-Encoding", "8bit"));
            }
            else if (encoding is not (null or "7bit" or "8bit" or "binary"))
            {
                Headers.RemoveAll("Content-Transfer-Encoding");
            }

            return;
        }

        // A message read encoded is written in base64: its decoded lines can be the delimiters of an enclosing multipart, which
        // quoted-printable writes as they are. Base64 cannot contain a delimiter, and keeps the line breaks of the message.
        if (encoding is not "base64")
        {
            Headers.Set("Content-Transfer-Encoding", MimeHeader.CreateRaw("Content-Transfer-Encoding", "base64"));
        }

        Internals.MimeWriter.WriteHeaders(output, Headers);
        using var buffer = new MemoryStream();
        using (var nested = output.CreateNested(buffer))
        {
            Message.WriteTo(nested);
        }

        if (!output.IsChecking)
        {
            output.Write(Internals.MimeEncoding.EncodeBase64(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
        }
    }
}
