using System.Security.Cryptography;

namespace Meziantou.Framework.Email;

/// <summary>A multipart entity ([RFC 2046] 5.1): parts separated by a boundary, such as <c>multipart/mixed</c> or <c>multipart/alternative</c>.</summary>
public sealed class MimeMultipart : MimeEntity
{
    /// <summary>Initializes a new instance of the <see cref="MimeMultipart"/> class.</summary>
    /// <param name="mediaSubtype">The subtype, such as <c>mixed</c>, <c>alternative</c> or <c>related</c>.</param>
    public MimeMultipart(string mediaSubtype = "mixed")
    {
        ArgumentNullException.ThrowIfNull(mediaSubtype);
        ContentType = new MimeContentType("multipart", mediaSubtype);
    }

    internal MimeMultipart(bool parsed)
    {
        _ = parsed;
    }

    /// <summary>Gets the parts.</summary>
    public IList<MimeEntity> Parts { get; } = [];

    /// <summary>Gets or sets the text before the first part, which MIME clients do not show.</summary>
    public ReadOnlyMemory<byte> Preamble { get; set; }

    /// <summary>Gets or sets the text after the last part.</summary>
    public ReadOnlyMemory<byte> Epilogue { get; set; }

    /// <summary>Gets or sets whether the multipart ends with a close delimiter; a multipart read from a message without one is written without one.</summary>
    internal bool IsClosed { get; set; } = true;

    /// <summary>Gets or sets the bytes read after the close delimiter, up to and including its line break: the transport padding and the line break, if any.</summary>
    internal ReadOnlyMemory<byte> CloseDelimiterSuffix { get; set; }

    internal override void WriteTo(Stream stream)
    {
        var contentType = ContentType;
        var boundary = contentType.Boundary;
        if (Parts.Count == 0 && (string.IsNullOrEmpty(boundary) || !IsClosed))
        {
            // A multipart read without a boundary or without a delimiter: its content is its preamble
            Internals.MimeWriter.WriteHeaders(stream, Headers);
            stream.Write(Preamble.Span);
            return;
        }

        if (string.IsNullOrEmpty(boundary))
        {
            boundary = "=_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
            contentType.Boundary = boundary;
            ContentType = contentType;
        }

        Internals.MimeWriter.WriteHeaders(stream, Headers);
        // The line break before a delimiter belongs to the delimiter ([RFC 2046] 5.1.1)
        if (!Preamble.IsEmpty)
        {
            stream.Write(Preamble.Span);
            stream.Write("\r\n"u8);
        }

        // Encoded as the parser decodes it: a boundary read from raw UTF-8 bytes is written back with the same bytes
        var delimiter = System.Text.Encoding.UTF8.GetBytes("--" + boundary);
        for (var i = 0; i < Parts.Count; i++)
        {
            stream.Write(delimiter);
            stream.Write("\r\n"u8);
            Parts[i].WriteTo(stream);
            if (IsClosed || i < Parts.Count - 1)
            {
                stream.Write("\r\n"u8);
            }
        }

        if (!IsClosed)
        {
            return;
        }

        // The line break before the next delimiter of the enclosing multipart is written by the enclosing multipart
        stream.Write(delimiter);
        stream.Write("--"u8);
        // A multipart read from a message keeps the transport padding and the line break that followed its close delimiter.
        // The delimiters are written with CRLF, so that line break is written as CRLF too.
        var padding = CloseDelimiterSuffix.Span;
        var hasLineBreak = !padding.IsEmpty && padding[^1] == '\n';
        if (hasLineBreak)
        {
            padding = padding[..^1];
            if (!padding.IsEmpty && padding[^1] == '\r')
            {
                padding = padding[..^1];
            }
        }

        stream.Write(padding);
        if (hasLineBreak || !Epilogue.IsEmpty)
        {
            stream.Write("\r\n"u8);
        }

        stream.Write(Epilogue.Span);
    }
}
