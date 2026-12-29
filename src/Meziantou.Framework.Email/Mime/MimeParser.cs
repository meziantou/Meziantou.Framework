using System.Buffers;
using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Parses messages ([RFC 5322]) and their MIME structure ([RFC 2045], [RFC 2046]), leniently: a malformed message gives a best-effort tree, not an exception.</summary>
internal static class MimeParser
{
    /// <summary>The number of bytes of a delimiter searched in the content of a multipart, before the rest is compared.</summary>
    private const int MaxSearchedDelimiterLength = 32;

    /// <summary>The UTF-8 byte order mark, which some applications write at the start of a file.</summary>
    public static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    /// <summary>Parses a message, after the byte order mark and the separator of an mbox file that can precede it in a file.</summary>
    public static MimeMessage ParseMessage(ReadOnlyMemory<byte> data, MimeReadOptions options) => ParseMessage(data[GetFilePrefixLength(data.Span)..], new MimeParseContext(options), depth: 0);

    private static MimeMessage ParseMessage(ReadOnlyMemory<byte> data, MimeParseContext context, int depth)
    {
        var position = 0;
        var contentHeaders = new List<MimeHeader>();
        var headers = ReadHeaders(data, ref position, context.Options.MaxHeaders, contentHeaders);
        var body = ParseEntity(contentHeaders, data[position..], defaultContentType: null, context, depth);
        return new MimeMessage(new MimeHeaderCollection(headers), body, data);
    }

    /// <summary>Returns the length of what a file can have before the headers of its message: a UTF-8 byte order mark, then the separator line of an mbox file.</summary>
    public static int GetFilePrefixLength(ReadOnlySpan<byte> data)
    {
        var length = data.StartsWith(ByteOrderMark) ? ByteOrderMark.Length : 0;
        data = data[length..];
        if (!data.StartsWith("From "u8))
        {
            return length;
        }

        var lineEnd = data.IndexOf((byte)'\n');
        var line = lineEnd < 0 ? data : data[..lineEnd];
        var colon = line.IndexOf((byte)':');
        if (colon > 0 && IsFieldName(line[..colon]))
        {
            // A From header with a space before its colon
            return length;
        }

        return length + (lineEnd < 0 ? data.Length : lineEnd + 1);
    }

    /// <summary>Parses an entity: its headers, then its content, such as the content of an S/MIME signature or encryption.</summary>
    public static MimeEntity ParseEntity(ReadOnlyMemory<byte> data, MimeReadOptions options)
    {
        var position = 0;
        var headers = ReadHeaders(data, ref position, options.MaxHeaders);
        var entity = ParseEntity(headers, data[position..], defaultContentType: null, new MimeParseContext(options), depth: 1);
        entity.RawData = data;
        return entity;
    }

    private static MimeEntity ParseEntity(List<MimeHeader> headers, ReadOnlyMemory<byte> content, MimeContentType? defaultContentType, MimeParseContext context, int depth)
    {
        var contentTypeHeader = MimeHeaderCollection.Find(headers, "Content-Type");
        if (contentTypeHeader is null)
        {
            defaultContentType ??= new MimeContentType("text", "plain");
        }

        var contentType = contentTypeHeader?.SharedContentType ?? defaultContentType!;
        var headerCollection = new MimeHeaderCollection(headers);
        MimeEntity entity;
        if (contentType.IsMimeType("multipart", "*") && depth < context.Options.MaxDepth)
        {
            // A multipart without a boundary has no parts: its content is its preamble
            var multipart = new MimeMultipart(headerCollection, defaultContentType);
            entity = multipart;
            if (string.IsNullOrEmpty(contentType.Boundary))
            {
                multipart.Preamble = content;
            }
            else
            {
                ParseMultipart(multipart, content, contentType, context, depth);
            }
        }
        else if ((contentType.IsMimeType("message", "rfc822") || contentType.IsMimeType("message", "global")) && depth < context.Options.MaxDepth)
        {
            var encoding = headerCollection.Find("Content-Transfer-Encoding")?.TransferEncoding;
            var messageContent = encoding switch
            {
                "base64" => MimeEncoding.DecodeBase64(content.Span),
                "quoted-printable" => MimeEncoding.DecodeQuotedPrintable(content.Span),
                _ => content,
            };

            context.AddPart();
            entity = new MimeMessagePart(ParseMessage(messageContent, context, depth + 1), headerCollection, defaultContentType);
        }
        else
        {
            entity = new MimePart(content, headerCollection, defaultContentType);
        }

        entity.SetSource(content);
        return entity;
    }

    private static void ParseMultipart(MimeMultipart multipart, ReadOnlyMemory<byte> content, MimeContentType contentType, MimeParseContext context, int depth)
    {
        var delimiter = Encoding.UTF8.GetBytes("--" + contentType.Boundary);
        var partDefault = contentType.IsMimeType("multipart", "digest") ? new MimeContentType("message", "rfc822") : new MimeContentType("text", "plain");
        var span = content.Span;
        var position = 0;
        var partStart = -1;
        var closed = false;
        while (!closed && FindDelimiterLine(span, delimiter, ref position, out var lineStart, out var isClose))
        {
            var next = position;

            // The line break before a delimiter belongs to the delimiter ([RFC 2046] 5.1.1)
            var contentEnd = TrimLineBreak(span, lineStart);
            if (partStart < 0)
            {
                multipart.Preamble = content[..contentEnd];
                multipart.HasEmptyPreambleLine = contentEnd == 0 && lineStart > 0;
            }
            else
            {
                AddPart(multipart, content[partStart..Math.Max(partStart, contentEnd)], partDefault, context, depth);
            }

            partStart = next;
            closed = isClose;
            if (isClose)
            {
                // Keep the transport padding and the line break after the close delimiter, so the message is written back as it was read
                multipart.CloseDelimiterSuffix = content[(lineStart + delimiter.Length + 2)..next];
            }
        }

        if (partStart < 0)
        {
            // No delimiter: the whole content is the preamble, written back as it is
            multipart.Preamble = content;
            multipart.IsClosed = false;
        }
        else if (!closed)
        {
            AddPart(multipart, content[partStart..], partDefault, context, depth);
            multipart.IsClosed = false;
        }
        else if (position < span.Length)
        {
            multipart.Epilogue = content[position..];
        }
    }

    /// <summary>
    /// Finds the next delimiter line at or after <paramref name="position"/>: a line that starts with the delimiter, followed by
    /// <c>--</c> for the close delimiter, then only spaces, tabs and its line break.
    /// </summary>
    /// <param name="span">The content of the multipart.</param>
    /// <param name="delimiter">The delimiter, <c>--</c> and the boundary.</param>
    /// <param name="position">The start of a line where the search starts; set to the end of the delimiter line, after its line break, or to the end of the content when there is none.</param>
    /// <param name="lineStart">The start of the delimiter line.</param>
    /// <param name="isClose">Whether the line is the close delimiter.</param>
    /// <returns><see langword="true"/> when a delimiter line is found.</returns>
    internal static bool FindDelimiterLine(ReadOnlySpan<byte> span, ReadOnlySpan<byte> delimiter, ref int position, out int lineStart, out bool isClose)
    {
        // A line never contains a line feed, so neither can a delimiter that starts one
        if (delimiter.Contains((byte)'\n'))
        {
            position = span.Length;
            lineStart = -1;
            isClose = false;
            return false;
        }

        // Search the delimiter in the rest of the content instead of each line: the lines of an attachment are skipped at once.
        // Only its first bytes are searched, so a long delimiter does not make each candidate position costly.
        var prefix = delimiter[..Math.Min(delimiter.Length, MaxSearchedDelimiterLength)];
        while (position < span.Length)
        {
            var index = span[position..].IndexOf(prefix);
            if (index < 0)
            {
                break;
            }

            var start = position + index;
            var lineEnd = span[start..].IndexOf((byte)'\n');
            var next = lineEnd < 0 ? span.Length : start + lineEnd + 1;
            position = next;
            if ((start > 0 && span[start - 1] != '\n') || !span[start..].StartsWith(delimiter))
            {
                // Not a delimiter at the start of a line: a delimiter can only start the next lines
                continue;
            }

            var rest = span[(start + delimiter.Length)..(lineEnd < 0 ? span.Length : start + lineEnd)];
            isClose = rest.StartsWith("--"u8);
            if (isClose)
            {
                rest = rest[2..];
            }

            if (rest.TrimEnd(" \t\r"u8).IsEmpty)
            {
                lineStart = start;
                return true;
            }
        }

        position = span.Length;
        lineStart = -1;
        isClose = false;
        return false;
    }

    private static void AddPart(MimeMultipart multipart, ReadOnlyMemory<byte> part, MimeContentType defaultContentType, MimeParseContext context, int depth)
    {
        if (multipart.Parts.Count >= context.Options.MaxParts)
        {
            throw new EmailResourceLimitException($"A multipart has more than {context.Options.MaxParts} parts.");
        }

        context.AddPart();
        var position = 0;
        var headers = ReadHeaders(part, ref position, context.Options.MaxHeaders);
        var entity = ParseEntity(headers, part[position..], defaultContentType, context, depth + 1);
        entity.RawData = part;
        multipart.Parts.Add(entity);
    }

    private static int TrimLineBreak(ReadOnlySpan<byte> span, int end)
    {
        if (end > 0 && span[end - 1] == '\n')
        {
            end--;
            if (end > 0 && span[end - 1] == '\r')
            {
                end--;
            }
        }

        return end;
    }

    /// <summary>Reads the header fields until the empty line, which <paramref name="position"/> moves after. A line that is not a header field ends the headers, and starts the body.</summary>
    /// <param name="data">The headers, and what follows them.</param>
    /// <param name="position">The position of the first header.</param>
    /// <param name="maxHeaders">The maximum number of headers.</param>
    /// <param name="contentHeaders">The list the Content-* headers are added to, or <see langword="null"/> to return them with the others.</param>
    /// <returns>The headers.</returns>
    /// <exception cref="EmailResourceLimitException">There are more than <paramref name="maxHeaders"/> headers.</exception>
    public static List<MimeHeader> ReadHeaders(ReadOnlyMemory<byte> data, ref int position, int maxHeaders = int.MaxValue, List<MimeHeader>? contentHeaders = null)
    {
        var span = data.Span;
        var headers = new List<MimeHeader>();
        var headerStart = -1;
        var headerEnd = -1;
        while (position < span.Length)
        {
            var lineEnd = span[position..].IndexOf((byte)'\n');
            var next = lineEnd < 0 ? span.Length : position + lineEnd + 1;
            var line = span[position..(lineEnd < 0 ? span.Length : position + lineEnd)];
            if (line.Length > 0 && line[^1] == '\r')
            {
                line = line[..^1];
            }

            if (line.IsEmpty)
            {
                AddHeader(headers, contentHeaders, span, headerStart, headerEnd);
                position = next;
                return headers;
            }

            if (line[0] is (byte)' ' or (byte)'\t' && headerStart >= 0)
            {
                headerEnd = next;
                position = next;
                continue;
            }

            var colon = line.IndexOf((byte)':');
            if (colon > 0 && IsFieldName(line[..colon]))
            {
                AddHeader(headers, contentHeaders, span, headerStart, headerEnd);
                if (headers.Count + (contentHeaders?.Count ?? 0) >= maxHeaders)
                {
                    throw new EmailResourceLimitException($"A message or a part has more than {maxHeaders} headers.");
                }

                headerStart = position;
                headerEnd = next;
                position = next;
                continue;
            }

            // Not a header field: the body starts here
            break;
        }

        AddHeader(headers, contentHeaders, span, headerStart, headerEnd);
        return headers;
    }

    private static bool IsFieldName(ReadOnlySpan<byte> name)
    {
        // Some messages have spaces between the name and the colon
        name = name.TrimEnd(" \t"u8);
        if (name.IsEmpty)
        {
            return false;
        }

        return !name.ContainsAnyExceptInRange((byte)33, (byte)126);
    }

    private static void AddHeader(List<MimeHeader> headers, List<MimeHeader>? contentHeaders, ReadOnlySpan<byte> data, int start, int end)
    {
        if (start < 0)
        {
            return;
        }

        // The header has its own copy of its bytes, so that it does not keep the message in memory
        var raw = data[start..end];
        var name = GetHeaderName(raw[..raw.IndexOf((byte)':')].TrimEnd(" \t"u8));
        var header = new MimeHeader(name, raw.ToArray());
        if (contentHeaders is not null && name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
        {
            contentHeaders.Add(header);
        }
        else
        {
            headers.Add(header);
        }
    }

    /// <summary>Returns the name of a header, without allocating the most common ones.</summary>
    private static string GetHeaderName(ReadOnlySpan<byte> name)
    {
        var knownName = name.Length switch
        {
            2 => name[0] == 'T' ? "To" : "Cc",
            4 => name[0] == 'F' ? "From" : "Date",
            7 => "Subject",
            8 => "Received",
            10 => "Message-ID",
            12 => name[0] == 'M' ? "MIME-Version" : "Content-Type",
            19 => "Content-Disposition",
            25 => "Content-Transfer-Encoding",
            _ => null,
        };

        return knownName is not null && Ascii.Equals(name, knownName) ? knownName : Encoding.ASCII.GetString(name);
    }

    /// <summary>Returns the value of a header from its bytes: unfolded, decoded, and without the whitespace around it.</summary>
    public static string DecodeRawValue(ReadOnlySpan<byte> rawHeader)
    {
        // The whitespace around the value includes its last line break
        var value = rawHeader[(rawHeader.IndexOf((byte)':') + 1)..].Trim(" \t\r\n"u8);
        if (value.IndexOfAny((byte)'\r', (byte)'\n') < 0)
        {
            return MimeEncoding.DecodeUtf8OrLatin1(value).Trim();
        }

        // Unfold: remove the line breaks; the whitespace that follows them stays
        var buffer = ArrayPool<byte>.Shared.Rent(value.Length);
        try
        {
            var length = 0;
            foreach (var b in value)
            {
                if (b is not ((byte)'\r' or (byte)'\n'))
                {
                    buffer[length++] = b;
                }
            }

            return MimeEncoding.DecodeUtf8OrLatin1(buffer.AsSpan(0, length)).Trim();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
