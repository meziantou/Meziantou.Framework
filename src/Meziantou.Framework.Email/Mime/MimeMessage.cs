using System.Text;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email;

/// <summary>A message in the Internet Message Format ([RFC 5322]) with its MIME structure ([RFC 2045]): the content of an <c>.eml</c> file.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Email.Tests/MimeMessageTests.cs" ref:region="MimeMessage_Load" ref:dedent="true">
/// var message = MimeMessage.Load(path);
/// Assert.Equal("Attachments", message.Subject);
/// Assert.Equal("alice@example.com", message.From[0].Address);
/// Assert.Equal("See the attachments.", message.TextBody?.TrimEnd());
///
/// foreach (var attachment in message.Attachments.OfType&lt;MimePart&gt;())
/// {
///     // The file name is decoded (RFC 2047 and RFC 2231), and the content is decoded from base64 or quoted-printable
///     var fileName = attachment.FileName;
///     var content = attachment.GetContent();
///     Assert.NotNull(content);
///     _ = fileName;
/// }
/// </code>
/// </example>
public sealed class MimeMessage
{
    private const string MimeVersion = "MIME-Version";

    private readonly bool _parsed;

    // The bytes, the headers and the body that were read
    private readonly ReadOnlyMemory<byte>? _source;
    private readonly int _sourceHeadersVersion;
    private readonly MimeEntity? _sourceBody;

    /// <summary>Initializes a new instance of the <see cref="MimeMessage"/> class with an empty text body.</summary>
    public MimeMessage()
    {
        Headers = new();
        var body = new MimePart();
        body.SetText("");
        Body = body;
    }

    /// <summary>Initializes a new instance of the <see cref="MimeMessage"/> class for a message that is read.</summary>
    internal MimeMessage(MimeHeaderCollection headers, MimeEntity body, ReadOnlyMemory<byte> source)
    {
        _parsed = true;
        Headers = headers;
        Body = body;
        _source = source;
        _sourceHeadersVersion = headers.Version;
        _sourceBody = body;
    }

    /// <summary>Gets the headers of the message, except the Content-* headers, which are the headers of <see cref="Body"/>.</summary>
    public MimeHeaderCollection Headers { get; }

    /// <summary>Gets or sets the body: a text part, a multipart, or any other entity.</summary>
    public MimeEntity Body { get; set; }

    /// <summary>Gets or sets the subject.</summary>
    public string? Subject
    {
        get => Headers["Subject"];
        set => Headers.Set("Subject", value);
    }

    /// <summary>Gets or sets the authors of the message.</summary>
    public IReadOnlyList<MailboxAddress> From
    {
        get => GetAddresses("From");
        set => SetAddresses("From", value);
    }

    /// <summary>Gets or sets the sender, when it is not the author.</summary>
    public MailboxAddress? Sender
    {
        get => MailboxAddress.Parse(Headers.Find("Sender")?.RawValue);
        set => SetAddresses("Sender", value is null ? null : [value]);
    }

    /// <summary>Gets or sets the addresses replies go to.</summary>
    public IReadOnlyList<MailboxAddress> ReplyTo
    {
        get => GetAddresses("Reply-To");
        set => SetAddresses("Reply-To", value);
    }

    /// <summary>Gets or sets the primary recipients.</summary>
    public IReadOnlyList<MailboxAddress> To
    {
        get => GetAddresses("To");
        set => SetAddresses("To", value);
    }

    /// <summary>Gets or sets the carbon copy recipients.</summary>
    public IReadOnlyList<MailboxAddress> Cc
    {
        get => GetAddresses("Cc");
        set => SetAddresses("Cc", value);
    }

    /// <summary>Gets or sets the blind carbon copy recipients.</summary>
    public IReadOnlyList<MailboxAddress> Bcc
    {
        get => GetAddresses("Bcc");
        set => SetAddresses("Bcc", value);
    }

    /// <summary>Gets or sets the date of the message, or <see langword="null"/> when it has none or it is invalid.</summary>
    public DateTimeOffset? Date
    {
        get => MimeDate.Parse(Headers.Find("Date")?.RawValue);
        set => Headers.Set("Date", value is null ? null : MimeHeader.CreateRaw("Date", MimeDate.Format(value.Value)));
    }

    /// <summary>Gets or sets the identifier of the message, without its angle brackets.</summary>
    public string? MessageId
    {
        get => ParseIds(Headers.Find("Message-ID")?.RawValue) is [var id, ..] ? id : null;
        set => Headers.Set("Message-ID", FormatIds("Message-ID", value is null ? [] : [value]));
    }

    /// <summary>Gets or sets the identifier of the message this one replies to, without its angle brackets.</summary>
    public string? InReplyTo
    {
        get => ParseIds(Headers.Find("In-Reply-To")?.RawValue) is [var id, ..] ? id : null;
        set => Headers.Set("In-Reply-To", FormatIds("In-Reply-To", value is null ? [] : [value]));
    }

    /// <summary>Gets or sets the identifiers of the messages of the thread, without their angle brackets.</summary>
    public IReadOnlyList<string> References
    {
        get => ParseIds(Headers.Find("References")?.RawValue);
        set => Headers.Set("References", FormatIds("References", value ?? []));
    }

    /// <summary>Gets the plain text body: the first <c>text/plain</c> part that is not an attachment, nor in a multipart that is one. The root of a <c>multipart/related</c> (its <c>start</c> parameter) comes before its other parts.</summary>
    public string? TextBody => FindBody("plain")?.GetText();

    /// <summary>Gets the HTML body: the first <c>text/html</c> part that is not an attachment, nor in a multipart that is one. The root of a <c>multipart/related</c> (its <c>start</c> parameter) comes before its other parts.</summary>
    public string? HtmlBody => FindBody("html")?.GetText();

    /// <summary>Gets the calendar body: the first <c>text/calendar</c> part that is not an attachment, nor in a multipart that is one, such as the invitation of a meeting (iMIP, RFC 6047).</summary>
    public string? CalendarBody => FindBody("calendar")?.GetText();

    /// <summary>Gets the attachments: the leaf parts and the embedded messages, except the text, HTML and calendar bodies.</summary>
    public IEnumerable<MimeEntity> Attachments
    {
        get
        {
            var text = FindBody("plain");
            var html = FindBody("html");
            var calendar = FindBody("calendar");
            foreach (var entity in EnumerateLeaves(Body, depth: 0))
            {
                if (entity != text && entity != html && entity != calendar)
                {
                    yield return entity;
                }
            }
        }
    }

    /// <summary>Reads a message.</summary>
    /// <param name="data">The content of the message.</param>
    /// <param name="options">The options, or <see langword="null"/> for the default options.</param>
    /// <returns>The message.</returns>
    /// <exception cref="EmailResourceLimitException">The message exceeds a limit of <paramref name="options"/>.</exception>
    public static MimeMessage Load(ReadOnlyMemory<byte> data, MimeReadOptions? options = null) => MimeParser.ParseMessage(data, options ?? MimeReadOptions.Default);

    /// <summary>Reads a message from a stream, until its end.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="options">The options, or <see langword="null"/> for the default options.</param>
    /// <returns>The message.</returns>
    /// <exception cref="EmailResourceLimitException">The message is larger than <see cref="MimeReadOptions.MaxSize"/>.</exception>
    public static MimeMessage Load(Stream stream, MimeReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= MimeReadOptions.Default;
        return Load(StreamHelper.ReadAll(stream, options.MaxSize), options);
    }

    /// <summary>Reads a message from a file, such as an <c>.eml</c> file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The options, or <see langword="null"/> for the default options.</param>
    /// <returns>The message.</returns>
    public static MimeMessage Load(string path, MimeReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var stream = File.OpenRead(path);
        return Load(stream, options);
    }

    /// <summary>
    /// Writes the message. A message that was read and not modified is written byte for byte as it was read, except the byte
    /// order mark and the separator of an mbox file before its headers. In a modified message, the headers and the parts that
    /// were not modified are written as they were read.
    /// </summary>
    /// <param name="stream">The stream.</param>
    public void WriteTo(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        // A body that starts as a prefix of a file does would be read without it
        if (IsUnchanged && MimeParser.GetFilePrefixLength(_source!.Value.Span) == 0)
        {
            stream.Write(_source.Value.Span);
            return;
        }

        if (!_parsed && Headers.Find(MimeVersion) is null && Body.Headers.Count > 0)
        {
            Headers.Add(MimeHeader.CreateRaw(MimeVersion, "1.0"));
        }

        MimeWriter.WriteHeaders(stream, Headers, endOfHeaders: false);
        Body.WriteHeadersAndContentTo(stream);
    }

    /// <summary>Writes the message to a file.</summary>
    /// <param name="path">The path of the file.</param>
    public void WriteTo(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var stream = File.Create(path);
        WriteTo(stream);
    }

    /// <summary>Returns the bytes of the message.</summary>
    /// <returns>The bytes of the message.</returns>
    public byte[] ToByteArray()
    {
        using var stream = new MemoryStream();
        WriteTo(stream);
        return stream.ToArray();
    }

    /// <summary>Gets whether the message was read and not modified since: its headers, its body and its descendants.</summary>
    internal bool IsUnchanged => _source is not null && Headers.Version == _sourceHeadersVersion && ReferenceEquals(Body, _sourceBody) && Body.IsUnchanged;

    internal static IEnumerable<MimeEntity> EnumerateLeaves(MimeEntity entity, int depth)
    {
        if (entity is MimeMultipart multipart && depth < 128)
        {
            foreach (var part in multipart.PartList)
            {
                foreach (var leaf in EnumerateLeaves(part, depth + 1))
                {
                    yield return leaf;
                }
            }
        }
        else
        {
            yield return entity;
        }
    }

    private MimePart? FindBody(string subtype) => FindBody(Body, subtype, depth: 0);

    /// <summary>Finds the first text part of a subtype among the leaves that <see cref="EnumerateLeaves"/> returns, without allocating.</summary>
    private static MimePart? FindBody(MimeEntity entity, string subtype, int depth)
    {
        if (entity is MimeMultipart multipart && depth < 128)
        {
            // The root of a multipart/related is the part its start parameter identifies, wherever it is (RFC 2387, section 3.2)
            var root = FindRelatedRoot(multipart);
            if (root is not null && FindBodyInPart(root, subtype, depth + 1) is { } rootResult)
            {
                return rootResult;
            }

            foreach (var part in multipart.PartList)
            {
                if (part != root && FindBodyInPart(part, subtype, depth + 1) is { } result)
                {
                    return result;
                }
            }

            return null;
        }

        return entity is MimePart leaf && leaf.SharedContentType.IsMimeType("text", subtype) && !leaf.IsAttachment ? leaf : null;
    }

    /// <summary>Finds the body in a part of a multipart: the parts of a multipart that is an attachment are not displayed.</summary>
    private static MimePart? FindBodyInPart(MimeEntity part, string subtype, int depth)
        => part is MimeMultipart && part.SharedContentDisposition?.IsAttachment == true ? null : FindBody(part, subtype, depth);

    /// <summary>Returns the part that the start parameter of a <c>multipart/related</c> identifies, or <see langword="null"/> when there is none.</summary>
    private static MimeEntity? FindRelatedRoot(MimeMultipart multipart)
    {
        var contentType = multipart.SharedContentType;
        if (!contentType.IsMimeType("multipart", "related") || !contentType.Parameters.TryGetValue("start", out var start))
        {
            return null;
        }

        start = MimeEntity.TrimAngleBrackets(start);
        if (start.Length == 0)
        {
            return null;
        }

        foreach (var part in multipart.PartList)
        {
            if (part.ContentId == start)
            {
                return part;
            }
        }

        return null;
    }

    private List<MailboxAddress> GetAddresses(string name)
    {
        var result = new List<MailboxAddress>();
        for (var i = 0; i < Headers.Count; i++)
        {
            if (Headers[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                MailboxAddress.ParseTo(Headers[i].RawValue, result);
            }
        }

        return result;
    }

    private void SetAddresses(string name, IEnumerable<MailboxAddress>? addresses)
    {
        var list = addresses?.Where(address => address.CanBeWritten).ToList();
        Headers.Set(name, list is null or { Count: 0 } ? null : MimeHeader.CreateRaw(name, MailboxAddress.FormatList(list)));
    }

    /// <summary>Formats identifiers between angle brackets; the characters an identifier cannot contain (angle brackets, whitespace) are removed.</summary>
    private static MimeHeader? FormatIds(string name, IEnumerable<string> ids)
    {
        var values = ids.Select(id => string.Concat(id.Where(c => c is not ('<' or '>') && !char.IsWhiteSpace(c) && !char.IsControl(c)))).Where(id => id.Length > 0).ToList();
        return values.Count == 0 ? null : MimeHeader.CreateRaw(name, string.Join(' ', values.Select(id => "<" + id + ">")));
    }

    /// <summary>Reads the identifiers between angle brackets, or the one the value is when it has no angle brackets. The brackets of the comments and of the quoted strings (the obsolete phrases of [RFC 5322] 4.5.4) are not the ones of an identifier.</summary>
    private static List<string> ParseIds(string? value)
    {
        var result = new List<string>();
        if (value is null)
        {
            return result;
        }

        // The text outside the angle brackets and the comments: an identifier without angle brackets
        var bare = new StringBuilder();

        // The opening character of a comment or of a quoted string that does not end is an ordinary character, as the next ones:
        // the identifiers after it are read, and the text is not searched again for each one
        var hasComments = true;
        var hasQuotedStrings = true;
        var tokenizer = new MimeTokenizer(value);
        while (!tokenizer.IsAtEnd)
        {
            var start = tokenizer.Position;
            switch (tokenizer.Current)
            {
                case '<':
                    var length = tokenizer.Remaining.IndexOf('>');
                    if (length < 0)
                    {
                        return result;
                    }

                    var id = tokenizer.Remaining[1..length].Trim();
                    if (id.Length > 0)
                    {
                        result.Add(id.ToString());
                    }

                    bare.Clear();
                    tokenizer.Position += length + 1;
                    continue;

                case '(' when hasComments:
                    if (tokenizer.TrySkipComment())
                    {
                        continue;
                    }

                    hasComments = false;
                    tokenizer.Position = start + 1;
                    break;

                case '"' when hasQuotedStrings:
                    if (!tokenizer.TrySkipQuotedString())
                    {
                        hasQuotedStrings = false;
                        tokenizer.Position = start + 1;
                    }

                    break;

                default:
                    tokenizer.Position++;
                    break;
            }

            if (result.Count == 0)
            {
                bare.Append(value, start, tokenizer.Position - start);
            }
        }

        if (result.Count == 0 && bare.ToString().Trim() is { Length: > 0 } bareId && !bareId.Contains(' ', StringComparison.Ordinal))
        {
            result.Add(bareId);
        }

        return result;
    }
}
