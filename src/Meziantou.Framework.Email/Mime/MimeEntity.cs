namespace Meziantou.Framework.Email;

/// <summary>A MIME entity: a leaf part (<see cref="MimePart"/>), a multipart (<see cref="MimeMultipart"/>) or an embedded message (<see cref="MimeMessagePart"/>).</summary>
public abstract class MimeEntity
{
    private ReadOnlyMemory<byte>? _source;
    private int _sourceHeadersVersion;

    private MimeContentType? _defaultContentType;

    private protected MimeEntity()
    {
        Headers = new();
    }

    /// <summary>Initializes a new instance of the <see cref="MimeEntity"/> class for an entity that is read.</summary>
    /// <param name="headers">The headers.</param>
    /// <param name="defaultContentType">The content type of the entity when it has no Content-Type header, or <see langword="null"/> for <c>text/plain</c>.</param>
    private protected MimeEntity(MimeHeaderCollection headers, MimeContentType? defaultContentType)
    {
        Headers = headers;
        _defaultContentType = defaultContentType;
    }

    /// <summary>Gets the headers of the entity: Content-Type, Content-Disposition, Content-Transfer-Encoding...</summary>
    public MimeHeaderCollection Headers { get; }

    /// <summary>Gets or sets the content type. The default is <c>text/plain</c> ([RFC 2045] 5.2).</summary>
    public MimeContentType ContentType
    {
        get => Headers.Find("Content-Type") is { } header ? header.SharedContentType.Clone() : DefaultContentType;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Headers.Set("Content-Type", MimeHeader.CreateRaw("Content-Type", value.ToString()));
        }
    }

    /// <summary>Gets or sets the content disposition, or <see langword="null"/> when the entity has none.</summary>
    public MimeContentDisposition? ContentDisposition
    {
        get => Headers.Find("Content-Disposition") is { } header ? header.SharedContentDisposition.Clone() : null;
        set => Headers.Set("Content-Disposition", value is null ? null : MimeHeader.CreateRaw("Content-Disposition", value.ToString()));
    }

    /// <summary>Gets the content type without copying it: it must not be modified, nor returned to the user.</summary>
    internal MimeContentType SharedContentType => Headers.Find("Content-Type")?.SharedContentType ?? DefaultContentType;

    /// <summary>Gets the content disposition without copying it: it must not be modified, nor returned to the user.</summary>
    internal MimeContentDisposition? SharedContentDisposition => Headers.Find("Content-Disposition")?.SharedContentDisposition;

    /// <summary>Gets or sets the identifier of the content, without its angle brackets, which an HTML body references with <c>cid:</c> URLs. The angle brackets and the control characters of the identifier are not written.</summary>
    public string? ContentId
    {
        // A msg-id cannot contain encoded words (RFC 2047, section 5): decoding them can give line breaks, which a header
        // cannot hold, so that the identifier is written as another one
        get => Headers.Find("Content-ID") is { } header ? TrimAngleBrackets(header.RawValue) : null;
        set
        {
            var id = GetWrittenContentId(value);
            Headers.Set("Content-ID", id is null ? null : MimeHeader.CreateRaw("Content-ID", "<" + id + ">"));
        }
    }

    /// <summary>Returns an identifier without the white space and the angle brackets around it.</summary>
    internal static string TrimAngleBrackets(string value) => value.Trim().TrimStart('<').TrimEnd('>');

    /// <summary>Returns a content identifier as it is written, or <see langword="null"/> when it has no character that can be written: the entity then has no Content-ID.</summary>
    internal static string? GetWrittenContentId(string? value)
    {
        var id = value is null ? "" : string.Concat(value.Where(c => c is not ('<' or '>' or '\u2028' or '\u2029') && !char.IsControl(c))).Trim();
        return id.Length == 0 ? null : id;
    }

    /// <summary>Gets the content type an entity has when it has no Content-Type header: <c>text/plain</c>, or <c>message/rfc822</c> in a <c>multipart/digest</c>.</summary>
    private MimeContentType DefaultContentType
    {
        get
        {
            if (_defaultContentType is null)
            {
                Interlocked.CompareExchange(ref _defaultContentType, new MimeContentType("text", "plain"), comparand: null);
            }

            return _defaultContentType;
        }
    }

    /// <summary>Gets or sets the bytes the entity was read from, with its headers, when it is a part of a multipart or an entity read alone. An entity that was not modified is written with them, as a signature covers its exact bytes.</summary>
    internal ReadOnlyMemory<byte>? RawData { get; set; }

    /// <summary>Gets whether the entity was read and not modified since: its headers, its content and its descendants.</summary>
    internal bool IsUnchanged => _source is not null && !AreHeadersChanged && IsContentUnchanged;

    /// <summary>Gets whether the headers were modified since the entity was read.</summary>
    private protected bool AreHeadersChanged => Headers.Version != _sourceHeadersVersion;

    /// <summary>Gets whether the content of an entity that was read is still the one of its source, for its current headers.</summary>
    private protected abstract bool IsContentUnchanged { get; }

    /// <summary>Sets the bytes the content was read from, encoded and without the headers, once the entity is read.</summary>
    internal virtual void SetSource(ReadOnlyMemory<byte> content)
    {
        _source = content;
        _sourceHeadersVersion = Headers.Version;
    }

    /// <summary>Writes the entity: its headers and its content.</summary>
    internal void WriteTo(Stream stream)
    {
        if (RawData is { } raw && IsUnchanged)
        {
            stream.Write(raw.Span);
            return;
        }

        WriteHeadersAndContentTo(stream);
    }

    /// <summary>Writes the headers, the empty line that ends them and the content, after the headers of the message for its body: <see cref="RawData"/> may not have the empty line.</summary>
    internal void WriteHeadersAndContentTo(Stream stream)
    {
        if (_source is { } source && IsContentUnchanged)
        {
            Internals.MimeWriter.WriteHeaders(stream, Headers);
            stream.Write(source.Span);
            return;
        }

        FormatTo(stream);
    }

    /// <summary>Writes the headers and the content of a new or modified entity.</summary>
    private protected abstract void FormatTo(Stream stream);
}
