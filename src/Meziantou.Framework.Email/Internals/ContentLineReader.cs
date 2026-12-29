using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Reads the content lines of vCards and iCalendar objects: unfolds the lines, splits the group, the name, the parameters and the value, and decodes the values in quoted-printable of vCard 2.1.</summary>
internal static class ContentLineReader
{
    /// <summary>Decodes the bytes of a file: UTF-8 (with or without its byte order mark), or Latin-1 when the bytes are not UTF-8.</summary>
    public static string DecodeFile(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            data = data[3..];
        }

        return System.Text.Unicode.Utf8.IsValid(data) ? Encoding.UTF8.GetString(data) : Encoding.Latin1.GetString(data);
    }

    public static List<ContentLine> Parse(string text)
    {
        var result = new List<ContentLine>();
        foreach (var line in Unfold(text))
        {
            if (TryParseLine(line) is { } contentLine)
            {
                result.Add(contentLine);
            }
        }

        return result;
    }

    /// <summary>
    /// Joins the soft line breaks (<c>=</c> at the end of a line) of the quoted-printable values of vCard 2.1, and the lines that
    /// start with a space or a tab to the previous line. This white space is part of the text in vCard 2.1, which folds the
    /// lines as RFC 822 does (before a white space of the text), and is removed in the other formats.
    /// </summary>
    private static IEnumerable<string> Unfold(string text)
    {
        var lines = text.Split('\n');
        var current = new StringBuilder();
        var hasCurrent = false;
        var isVCard = false;
        var isVCard21 = false;

        // Whether the value of the current line is in quoted-printable, known once the value starts: the text appended after it cannot change it
        bool? isQuotedPrintable = null;
        var valueStart = new ValueStartFinder();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i] is [.., '\r'] ? lines[i][..^1] : lines[i];

            // The line after a soft line break can start with a white space of the text (RFC 2045 6.7)
            if (hasCurrent && current.Length > 0 && current[^1] == '=' && valueStart.Position >= 0 && (isQuotedPrintable ??= IsQuotedPrintableValue(current, valueStart.Position)) is true)
            {
                current.Length--;
                current.Append(line);

                // The value has started: the text after its start is not searched
                continue;
            }

            if (hasCurrent && line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
            {
                var whiteSpace = isVCard21 ? 0 : 1;
                valueStart.Read(line.AsSpan(whiteSpace), current.Length);
                current.Append(line, whiteSpace, line.Length - whiteSpace);
                continue;
            }

            if (hasCurrent)
            {
                var result = current.ToString();
                if (result.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
                {
                    isVCard = result.AsSpan("BEGIN:".Length).Trim().Equals("VCARD", StringComparison.OrdinalIgnoreCase);
                    isVCard21 &= isVCard;
                }
                else if (isVCard && result.StartsWith("VERSION:", StringComparison.OrdinalIgnoreCase))
                {
                    isVCard21 = result.AsSpan("VERSION:".Length).Trim() is "2.1";
                }

                yield return result;
            }

            current.Clear().Append(line);
            hasCurrent = true;
            isQuotedPrintable = null;
            valueStart = new ValueStartFinder();
            valueStart.Read(line, position: 0);
        }

        if (hasCurrent)
        {
            yield return current.ToString();
        }
    }

    /// <summary>Gets whether the value of a line is in quoted-printable.</summary>
    /// <param name="line">The line.</param>
    /// <param name="colon">The position of the colon that starts the value.</param>
    private static bool IsQuotedPrintableValue(StringBuilder line, int colon)
    {
        // Only the encoding that decodes the value makes "=" a soft line break, not a parameter whose value is QUOTED-PRINTABLE (X-A=QUOTED-PRINTABLE)
        return colon > 0 && IsQuotedPrintable(SplitParameters(line.ToString(0, colon)).Skip(1).Select(ParseParameter));
    }

    /// <summary>Gets whether the value of a line is in quoted-printable: its last encoding is <c>ENCODING=QUOTED-PRINTABLE</c> or <c>QUOTED-PRINTABLE</c> (vCard 2.1).</summary>
    private static bool IsQuotedPrintable(IEnumerable<ContentLineParameter> parameters) => parameters.LastOrDefault(IsEncoding) is { } encoding && IsQuotedPrintable(encoding);

    private static bool IsQuotedPrintable(ContentLineParameter parameter) => IsEncoding(parameter) && string.Equals(parameter.Values.FirstOrDefault(), "QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);

    private static bool IsEncoding(ContentLineParameter parameter) => parameter.Name is "ENCODING" || (parameter.Name is null && parameter.Values is [var bare] && bare.Equals("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the position of the colon that starts the value: the first one outside a quoted parameter value.</summary>
    private static int FindValueStart(string line)
    {
        var finder = new ValueStartFinder();
        finder.Read(line, position: 0);
        return finder.Position;
    }

    /// <summary>Finds the colon that starts the value of a line that is read in several parts: each part is read once.</summary>
    private struct ValueStartFinder()
    {
        private bool _quoted;

        /// <summary>Gets the position of the colon, or -1 when it is not in the parts read so far.</summary>
        public int Position { get; private set; } = -1;

        /// <summary>Reads the next part of the line.</summary>
        /// <param name="text">The part.</param>
        /// <param name="position">The position of the part in the line.</param>
        public void Read(ReadOnlySpan<char> text, int position)
        {
            if (Position >= 0)
            {
                return;
            }

            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '"')
                {
                    _quoted = !_quoted;
                }
                else if (text[i] == ':' && !_quoted)
                {
                    Position = position + i;
                    return;
                }
            }
        }
    }

    private static ContentLine? TryParseLine(string line)
    {
        var colon = FindValueStart(line);
        if (colon <= 0)
        {
            return null;
        }

        var head = line[..colon];
        var parts = SplitParameters(head);
        var name = parts[0].Trim();
        string? group = null;
        var dot = name.LastIndexOf(".", StringComparison.Ordinal);
        if (dot > 0)
        {
            group = name[..dot];
            name = name[(dot + 1)..];
        }

        // A lone CR does not end a line, but it would when the group is written
        if (!ContentLineName.IsName(name) || ContentLineName.HasLineBreak(group))
        {
            return null;
        }

        var result = new ContentLine(name, line[(colon + 1)..]) { Group = group };
        string? charset = null;
        for (var i = 1; i < parts.Count; i++)
        {
            var parameter = ParseParameter(parts[i]);
            result.Parameters.Add(parameter);
            if (parameter.Name is "CHARSET")
            {
                charset = parameter.Values.FirstOrDefault();
            }
        }

        var isQuotedPrintable = IsQuotedPrintable(result.Parameters);
        if (isQuotedPrintable)
        {
            // The value becomes a text of vCard 3.0: the bytes in the charset, with ";" and "," kept as they are. All the
            // QUOTED-PRINTABLE encodings are removed: one left would decode the value again when it is read back
            var bytes = MimeEncoding.DecodeQuotedPrintable(Encoding.Latin1.GetBytes(result.Value));
            result.Value = (MimeEncoding.GetCharset(charset) ?? Encoding.UTF8).GetString(bytes);
            for (var i = result.Parameters.Count - 1; i >= 0; i--)
            {
                if (IsQuotedPrintable(result.Parameters[i]))
                {
                    result.Parameters.RemoveAt(i);
                }
            }

            result.SetParameter("CHARSET", value: null);
        }

        if (IsBase64(result.Parameters))
        {
            // The white space of the folded lines is not part of the data, nor the one of a value in base64 then in quoted-printable
            result.Value = string.Concat(result.Value.Where(c => !char.IsWhiteSpace(c)));
        }
        else if (isQuotedPrintable)
        {
            result.Value = ContentLineWriter.ReplaceLineBreaks(result.Value, "\\n");
        }

        return result;
    }

    /// <summary>Gets whether a value is in base64: <c>ENCODING=BASE64</c> or <c>BASE64</c> (vCard 2.1), or <c>ENCODING=b</c> (vCard 3.0).</summary>
    internal static bool IsBase64(IEnumerable<ContentLineParameter> parameters) => parameters.Any(parameter => parameter.Name is null or "ENCODING" && parameter.Values is [var encoding, ..]
        && (encoding.Equals("BASE64", StringComparison.OrdinalIgnoreCase) || (parameter.Name is not null && encoding.Equals("b", StringComparison.OrdinalIgnoreCase))));

    private static ContentLineParameter ParseParameter(string part)
    {
        var equal = part.IndexOf('=', StringComparison.Ordinal);
        if (equal < 0 || part[..equal].Trim() is not { Length: > 0 } candidate || !ContentLineName.IsName(candidate))
        {
            // vCard 2.1: a parameter without a name (TEL;WORK;VOICE), or an encoding (ENCODING is implied). A part
            // whose name is not a name (a quote, a semicolon...) is kept the same way, as it was read
            return new ContentLineParameter(null, part.Trim());
        }

        return new ContentLineParameter(candidate.ToUpperInvariant(), SplitValues(part[(equal + 1)..]));
    }

    /// <summary>Splits the name and the parameters on the semicolons outside quoted values.</summary>
    private static List<string> SplitParameters(string head)
    {
        var result = new List<string>();
        var quoted = false;
        var start = 0;
        for (var i = 0; i < head.Length; i++)
        {
            if (head[i] == '"')
            {
                quoted = !quoted;
            }
            else if (head[i] == ';' && !quoted)
            {
                result.Add(head[start..i]);
                start = i + 1;
            }
        }

        result.Add(head[start..]);
        return result;
    }

    /// <summary>Splits the values of a parameter on the commas outside quotes, removes the quotes and decodes the escapes of [RFC 6868] (<c>^n</c>, <c>^'</c>, <c>^^</c>).</summary>
    private static IEnumerable<string> SplitValues(string value)
    {
        var builder = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                yield return builder.ToString();
                builder.Clear();
            }
            else if (c == '^' && i + 1 < value.Length && value[i + 1] is 'n' or '\'' or '^')
            {
                builder.Append(value[++i] switch { 'n' => '\n', '\'' => '"', _ => '^' });
            }
            else
            {
                builder.Append(c);
            }
        }

        yield return builder.ToString();
    }
}
