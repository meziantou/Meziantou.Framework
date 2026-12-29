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

    internal MimeMultipart(MimeHeaderCollection headers, MimeContentType? defaultContentType)
        : base(headers, defaultContentType)
    {
    }

    /// <summary>Gets the parts.</summary>
    public IList<MimeEntity> Parts => PartList;

    /// <summary>Gets the parts, to enumerate them without allocating.</summary>
    internal List<MimeEntity> PartList { get; } = [];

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
            if (Parts.Count != _sourceParts.Length || !Preamble.Equals(_sourcePreamble) || !Epilogue.Equals(_sourceEpilogue) || (AreHeadersChanged && SharedContentType.Boundary != _sourceBoundary))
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
        _sourceBoundary = SharedContentType.Boundary;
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
            SetNewBoundary();
        }

        // Another boundary is chosen when a part has a line that starts with the delimiter
        if (stream is Internals.MimeOutput output)
        {
            FormatTo(output);
        }
        else
        {
            Internals.MimeOutput.Write(stream, FormatTo);
        }
    }

    /// <summary>Replaces the boundary with a random one.</summary>
    internal void SetNewBoundary()
    {
        var contentType = ContentType;
        contentType.Boundary = "=_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        ContentType = contentType;
    }

    private void FormatTo(Internals.MimeOutput output)
    {
        // Encoded as the parser decodes it: a boundary read from raw UTF-8 bytes is written back with the same bytes
        var delimiter = System.Text.Encoding.UTF8.GetBytes("--" + SharedContentType.Boundary);
        Internals.MimeWriter.WriteHeaders(output, Headers);
        // The line break before a delimiter belongs to the delimiter ([RFC 2046] 5.1.1)
        if (!Preamble.IsEmpty || HasEmptyPreambleLine)
        {
            output.StartPart(this, delimiter);
            output.Write(Preamble.Span);
            output.EndPart();
            output.Write("\r\n"u8);
        }

        for (var i = 0; i < Parts.Count; i++)
        {
            output.Write(delimiter);
            output.Write("\r\n"u8);
            output.StartPart(this, delimiter);
            Parts[i].WriteTo(output);
            output.EndPart();
            if (IsClosed || i < Parts.Count - 1)
            {
                output.Write("\r\n"u8);
            }
        }

        if (!IsClosed)
        {
            return;
        }

        // The line break before the next delimiter of the enclosing multipart is written by the enclosing multipart
        output.Write(delimiter);
        output.Write("--"u8);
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

        output.Write(padding);
        if (hasLineBreak || !Epilogue.IsEmpty)
        {
            output.Write("\r\n"u8);
        }

        output.Write(Epilogue.Span);
    }
}
