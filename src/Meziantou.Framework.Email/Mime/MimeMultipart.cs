using System.Security.Cryptography;

namespace Meziantou.Framework.Email;

/// <summary>A multipart entity ([RFC 2046] 5.1): parts separated by a boundary, such as <c>multipart/mixed</c> or <c>multipart/alternative</c>.</summary>
public sealed class MimeMultipart : MimeEntity
{
    private MimeEntity[] _sourceParts = [];
    private ReadOnlyMemory<byte> _sourcePreamble;
    private ReadOnlyMemory<byte> _sourceEpilogue;
    private string? _sourceBoundary;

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
    public ReadOnlyMemory<byte> Preamble
    {
        get;
        set
        {
            field = value;
            HasEmptyPreambleLine = false;
        }
    }

    /// <summary>Gets or sets the text after the last part.</summary>
    public ReadOnlyMemory<byte> Epilogue { get; set; }

    /// <summary>Gets or sets whether an empty line precedes the first delimiter of a multipart that was read: an empty preamble and the line break of the delimiter.</summary>
    internal bool HasEmptyPreambleLine { get; set; }

    /// <summary>Gets or sets whether the multipart ends with a close delimiter; a multipart read from a message without one is written without one.</summary>
    internal bool IsClosed { get; set; } = true;

    /// <summary>Gets or sets the bytes read after the close delimiter, up to and including its line break: the transport padding and the line break, if any.</summary>
    internal ReadOnlyMemory<byte> CloseDelimiterSuffix { get; set; }

    private protected override bool IsContentUnchanged
    {
        get
        {
            if (Parts.Count != _sourceParts.Length || !Preamble.Equals(_sourcePreamble) || !Epilogue.Equals(_sourceEpilogue) || (AreHeadersChanged && ContentType.Boundary != _sourceBoundary))
            {
                return false;
            }

            for (var i = 0; i < _sourceParts.Length; i++)
            {
                if (!ReferenceEquals(Parts[i], _sourceParts[i]) || !Parts[i].IsUnchanged)
                {
                    return false;
                }
            }

            return true;
        }
    }

    internal override void SetSource(ReadOnlyMemory<byte> content)
    {
        base.SetSource(content);
        _sourceParts = [.. Parts];
        _sourcePreamble = Preamble;
        _sourceEpilogue = Epilogue;
        _sourceBoundary = ContentType.Boundary;
    }

    private protected override void FormatTo(Stream stream)
    {
        var contentType = ContentType;
        if (Parts.Count == 0 && (string.IsNullOrEmpty(contentType.Boundary) || !IsClosed))
        {
            // A multipart read without a boundary or without a delimiter: its content is its preamble
            Internals.MimeWriter.WriteHeaders(stream, Headers);
            stream.Write(Preamble.Span);
            return;
        }

        if (string.IsNullOrEmpty(contentType.Boundary))
        {
            SetNewBoundary(contentType);
        }

        // The multipart is written in memory, and written again with another boundary when a part has a line that starts with
        // the delimiter. The multiparts it contains are written in the same buffer.
        if (stream is Buffer buffer)
        {
            FormatTo(buffer, contentType);
            return;
        }

        using var newBuffer = new Buffer();
        FormatTo(newBuffer, contentType);
        newBuffer.WriteTo(stream);
    }

    private void FormatTo(Buffer buffer, MimeContentType contentType)
    {
        var start = (int)buffer.Length;
        while (!TryFormatTo(buffer, contentType.Boundary!))
        {
            buffer.SetLength(start);
            SetNewBoundary(contentType);
        }
    }

    private void SetNewBoundary(MimeContentType contentType)
    {
        contentType.Boundary = "=_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        ContentType = contentType;
    }

    /// <summary>Writes the multipart, and returns <see langword="false"/> when its preamble or one of its parts has a line that starts with its delimiter.</summary>
    private bool TryFormatTo(Buffer buffer, string boundary)
    {
        // Encoded as the parser decodes it: a boundary read from raw UTF-8 bytes is written back with the same bytes
        var delimiter = System.Text.Encoding.UTF8.GetBytes("--" + boundary);
        if (HasLineStartingWith(Preamble.Span, delimiter))
        {
            return false;
        }

        Internals.MimeWriter.WriteHeaders(buffer, Headers);
        // The line break before a delimiter belongs to the delimiter ([RFC 2046] 5.1.1)
        if (!Preamble.IsEmpty || HasEmptyPreambleLine)
        {
            buffer.Write(Preamble.Span);
            buffer.Write("\r\n"u8);
        }

        for (var i = 0; i < Parts.Count; i++)
        {
            buffer.Write(delimiter);
            buffer.Write("\r\n"u8);
            var partStart = (int)buffer.Length;
            Parts[i].WriteTo(buffer);
            if (HasLineStartingWith(buffer.GetBuffer().AsSpan(partStart, (int)buffer.Length - partStart), delimiter))
            {
                return false;
            }

            if (IsClosed || i < Parts.Count - 1)
            {
                buffer.Write("\r\n"u8);
            }
        }

        if (!IsClosed)
        {
            return true;
        }

        // The line break before the next delimiter of the enclosing multipart is written by the enclosing multipart
        buffer.Write(delimiter);
        buffer.Write("--"u8);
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

        buffer.Write(padding);
        if (hasLineBreak || !Epilogue.IsEmpty)
        {
            buffer.Write("\r\n"u8);
        }

        buffer.Write(Epilogue.Span);
        return true;
    }

    private static bool HasLineStartingWith(ReadOnlySpan<byte> content, ReadOnlySpan<byte> delimiter)
    {
        var position = 0;
        while (position < content.Length)
        {
            var index = content[position..].IndexOf(delimiter);
            if (index < 0)
            {
                return false;
            }

            position += index;
            if (position == 0 || content[position - 1] == '\n')
            {
                return true;
            }

            position++;
        }

        return false;
    }

    /// <summary>The bytes of a multipart and of the entities it contains, which are written in the same buffer.</summary>
    private sealed class Buffer : MemoryStream;
}
