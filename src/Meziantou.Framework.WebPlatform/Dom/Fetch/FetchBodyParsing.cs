using System.Text;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;
using File = Meziantou.Framework.WebPlatform.Dom.FileApi.File;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The parsing of the bodies of the Fetch API (<c>formData()</c>, https://fetch.spec.whatwg.org/#body-mixin).</summary>
internal static class FetchBodyParsing
{
    /// <summary>
    /// Parses a body as a <see cref="FormData"/> (the formData() steps of https://fetch.spec.whatwg.org/#dom-body-formdata):
    /// <c>multipart/form-data</c> or <c>application/x-www-form-urlencoded</c>. Throws a TypeError on failure.
    /// </summary>
    public static FormData ParseFormData(byte[] bytes, string? mimeTypeString)
    {
        var mimeType = mimeTypeString is null ? null : MimeType.Parse(mimeTypeString);
        if (mimeType?.Essence == "multipart/form-data")
            return new FormData(ParseMultipart(bytes, mimeType) ?? throw new TypeErrorException("The body is not valid multipart/form-data"));

        if (mimeType?.Essence == "application/x-www-form-urlencoded")
        {
            var entries = new List<KeyValuePair<string, FormDataEntryValue>>();
            foreach (var (name, value) in FormUrlEncoded.Parse(bytes))
            {
                entries.Add(new(name, value));
            }

            return new FormData(entries);
        }

        throw new TypeErrorException("The MIME type of the body is not multipart/form-data or application/x-www-form-urlencoded");
    }

    /// <summary>https://andreubotella.github.io/multipart-form-data/#multipart-form-data-parser: null on failure.</summary>
    private static List<KeyValuePair<string, FormDataEntryValue>>? ParseMultipart(ReadOnlySpan<byte> input, MimeType mimeType)
    {
        if (mimeType.GetParameter("boundary") is not { } boundaryParameter)
            return null;

        var boundary = FetchHeaders.IsomorphicEncode(boundaryParameter);
        var entries = new List<KeyValuePair<string, FormDataEntryValue>>();
        var position = 0;
        if (!StartsWith(input, position, "--"u8) || !StartsWith(input, position + 2, boundary))
            return null;

        position += 2 + boundary.Length;
        var delimiter = new byte[4 + boundary.Length];
        "\r\n--"u8.CopyTo(delimiter);
        boundary.CopyTo(delimiter, 4);
        while (true)
        {
            // The close delimiter, followed by the transport padding and the end of the body or a CRLF and the epilogue
            // (https://www.rfc-editor.org/rfc/rfc2046#section-5.1.1). A body without part is the serialization of an
            // empty FormData.
            if (StartsWith(input, position, "--"u8))
            {
                position += 2;
                while (position < input.Length && input[position] is (byte)' ' or (byte)'\t')
                {
                    position++;
                }

                return position == input.Length || StartsWith(input, position, "\r\n"u8) ? entries : null;
            }

            // The transport padding (https://www.rfc-editor.org/rfc/rfc2046#section-5.1.1)
            while (position < input.Length && input[position] is (byte)' ' or (byte)'\t')
            {
                position++;
            }

            if (!StartsWith(input, position, "\r\n"u8))
                return null;

            position += 2;
            if (ParseHeaders(input, ref position) is not var (name, filename, contentType))
                return null;

            var end = input[position..].IndexOf(delimiter);
            if (end < 0)
                return null;

            var body = input.Slice(position, end);
            position += end + delimiter.Length;
            FormDataEntryValue value;
            if (filename is not null)
            {
                value = new File([body.ToArray()], filename, new FilePropertyBag { Type = contentType ?? "text/plain" });
            }
            else
            {
                value = DecodeUtf8WithoutBom(body);
            }

            entries.Add(new(name, value));
        }
    }

    /// <summary>https://andreubotella.github.io/multipart-form-data/#parse-multipart-form-data-headers</summary>
    private static (string Name, string? Filename, string? ContentType)? ParseHeaders(ReadOnlySpan<byte> input, ref int position)
    {
        string? name = null;
        string? filename = null;
        string? contentType = null;
        while (true)
        {
            if (StartsWith(input, position, "\r\n"u8))
            {
                position += 2;
                return name is null ? null : (name, filename, contentType);
            }

            var headerNameStart = position;
            while (position < input.Length && input[position] is not ((byte)'\n' or (byte)'\r' or (byte)':'))
            {
                position++;
            }

            var headerName = FetchHeaders.IsomorphicDecode(input[headerNameStart..position]).TrimEnd('\t', ' ');
            if (!FetchHeaders.IsHeaderName(headerName) || position >= input.Length || input[position] != ':')
                return null;

            position++;
            while (position < input.Length && input[position] is (byte)'\t' or (byte)' ')
            {
                position++;
            }

            switch (InfraAscii.ToAsciiLowercase(headerName))
            {
                case "content-disposition":
                    name = null;
                    filename = null;
                    if (!ParseContentDisposition(input, ref position, ref name, ref filename))
                        return null;

                    break;

                case "content-type":
                {
                    var valueStart = position;
                    while (position < input.Length && input[position] is not ((byte)'\n' or (byte)'\r'))
                    {
                        position++;
                    }

                    contentType = FetchHeaders.IsomorphicDecode(input[valueStart..position]).TrimEnd('\t', ' ');
                    break;
                }

                default:
                    while (position < input.Length && input[position] is not ((byte)'\n' or (byte)'\r'))
                    {
                        position++;
                    }

                    break;
            }

            if (!StartsWith(input, position, "\r\n"u8))
                return null;

            position += 2;
        }
    }

    /// <summary>
    /// Parses the value of a <c>Content-Disposition</c> header: <c>form-data</c> followed by parameters. As in the browsers, the
    /// parser is more lenient than https://andreubotella.github.io/multipart-form-data/#parse-multipart-form-data-headers: the
    /// whitespace around the separators is optional, the names are ASCII case-insensitive and the values may be tokens.
    /// </summary>
    private static bool ParseContentDisposition(ReadOnlySpan<byte> input, ref int position, ref string? name, ref string? filename)
    {
        if (!StartsWithAsciiCaseInsensitive(input, position, "form-data"u8))
            return false;

        position += "form-data"u8.Length;
        while (true)
        {
            SkipWhitespace(input, ref position);
            if (position >= input.Length || input[position] is (byte)'\r' or (byte)'\n')
                return true;

            if (input[position] != ';')
                return false;

            position++;
            SkipWhitespace(input, ref position);
            var parameterNameStart = position;
            while (position < input.Length && input[position] is not ((byte)'=' or (byte)';' or (byte)'\r' or (byte)'\n' or (byte)' ' or (byte)'\t'))
            {
                position++;
            }

            var parameterName = InfraAscii.ToAsciiLowercase(FetchHeaders.IsomorphicDecode(input[parameterNameStart..position]));
            SkipWhitespace(input, ref position);
            if (position >= input.Length || input[position] != '=')
            {
                if (parameterName.Length == 0)
                    return false;

                continue;
            }

            position++;
            SkipWhitespace(input, ref position);
            string? value;
            if (position < input.Length && input[position] == '"')
            {
                value = ParseQuotedString(input, ref position);
                if (value is null)
                    return false;
            }
            else
            {
                var valueStart = position;
                while (position < input.Length && input[position] is not ((byte)';' or (byte)'\r' or (byte)'\n'))
                {
                    position++;
                }

                value = DecodeUtf8WithoutBom(input[valueStart..position]).TrimEnd('\t', ' ');
            }

            switch (parameterName)
            {
                case "name":
                    name ??= value;
                    break;

                case "filename":
                    filename ??= value;
                    break;
            }
        }
    }

    private static void SkipWhitespace(ReadOnlySpan<byte> input, ref int position)
    {
        while (position < input.Length && input[position] is (byte)'\t' or (byte)' ')
        {
            position++;
        }
    }

    private static bool StartsWithAsciiCaseInsensitive(ReadOnlySpan<byte> input, int position, ReadOnlySpan<byte> value)
    {
        if (position > input.Length || input.Length - position < value.Length)
            return false;

        for (var i = 0; i < value.Length; i++)
        {
            var b = input[position + i];
            if (b is >= (byte)'A' and <= (byte)'Z')
            {
                b = (byte)(b + 0x20);
            }

            if (b != value[i])
                return false;
        }

        return true;
    }

    /// <summary>https://andreubotella.github.io/multipart-form-data/#parse-a-multipart-form-data-name: the escapes %0A, %0D and %22 are decoded.</summary>
    private static string? ParseQuotedString(ReadOnlySpan<byte> input, ref int position)
    {
        if (position >= input.Length || input[position] != '"')
            return null;

        position++;
        var start = position;
        while (position < input.Length && input[position] is not ((byte)'"' or (byte)'\n' or (byte)'\r'))
        {
            position++;
        }

        if (position >= input.Length || input[position] != '"')
            return null;

        var value = DecodeUtf8WithoutBom(input[start..position]);
        position++;
        return value.Replace("%0A", "\n", StringComparison.Ordinal).Replace("%0D", "\r", StringComparison.Ordinal).Replace("%22", "\"", StringComparison.Ordinal);
    }

    private static bool StartsWith(ReadOnlySpan<byte> input, int position, ReadOnlySpan<byte> value) => position <= input.Length && input[position..].StartsWith(value);

    /// <summary>https://encoding.spec.whatwg.org/#utf-8-decode</summary>
    public static string DecodeUtf8(ReadOnlySpan<byte> bytes) => DecodeUtf8WithoutBom(bytes.StartsWith("\U0000FEFF"u8) ? bytes[3..] : bytes);

    /// <summary>
    /// Decodes consecutive parts as <see cref="DecodeUtf8"/> decodes the array of all their bytes, which is
    /// not created.
    /// </summary>
    public static string DecodeUtf8Parts(IReadOnlyList<ReadOnlyMemory<byte>> parts)
    {
        if (parts is [var single])
            return DecodeUtf8(single.Span);

        // The parts are cut where a sequence starts. A sequence that continues in the next part is moved to a part of its own
        var segments = new List<ReadOnlyMemory<byte>>(parts.Count);
        var pending = Array.Empty<byte>();
        foreach (var part in parts)
        {
            var bytes = part;
            if (pending.Length > 0)
            {
                var count = 0;
                while (count < bytes.Length && IsUtf8Continuation(bytes.Span[count]) && pending.Length + count < 4)
                {
                    count++;
                }

                pending = [.. pending, .. bytes.Span[..count]];
                bytes = bytes[count..];

                // All the bytes of the part continue the sequence, which can also continue in the next one
                if (bytes.IsEmpty && pending.Length < 4)
                    continue;

                segments.Add(pending);
                pending = [];
            }

            var end = bytes.Length;
            for (var i = bytes.Length - 1; i >= 0 && i >= bytes.Length - 3; i--)
            {
                var value = bytes.Span[i];
                if (IsUtf8Continuation(value))
                    continue;

                if (value >= 0xC0)
                {
                    end = i;
                }

                break;
            }

            if (end > 0)
            {
                segments.Add(bytes[..end]);
            }

            pending = bytes[end..].ToArray();
        }

        if (pending.Length > 0)
        {
            segments.Add(pending);
        }

        // The byte order mark is a sequence, so it is in one segment
        if (segments.Count > 0 && segments[0].Span.StartsWith("\U0000FEFF"u8))
        {
            segments[0] = segments[0][3..];
        }

        var length = 0;
        foreach (var segment in segments)
        {
            length = checked(length + System.Text.Encoding.UTF8.GetCharCount(segment.Span));
        }

        return string.Create(length, segments, static (output, segments) =>
        {
            foreach (var segment in segments)
            {
                output = output[System.Text.Encoding.UTF8.GetChars(segment.Span, output)..];
            }
        });
    }

    private static bool IsUtf8Continuation(byte value) => (value & 0xC0) == 0x80;

    /// <summary>https://encoding.spec.whatwg.org/#utf-8-decode-without-bom: a byte order mark is kept (a U+FEFF character).</summary>
    private static string DecodeUtf8WithoutBom(ReadOnlySpan<byte> bytes) => System.Text.Encoding.UTF8.GetString(bytes);
}
