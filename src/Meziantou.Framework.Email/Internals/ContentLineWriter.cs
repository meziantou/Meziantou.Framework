using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Writes content lines: the parameters quoted when they need it, and the lines folded at 75 bytes. In vCard 2.1, which has no escape for the line breaks and folds the lines only at a white space of the text, the values that are not ASCII, that have a line break or that do not fit on a line are in quoted-printable.</summary>
internal static class ContentLineWriter
{
    private const int MaxLineLength = 75;

    public static void Write(StringBuilder output, ContentLine line, bool vcard21)
    {
        var text = Format(line, vcard21);
        if (!vcard21)
        {
            Fold(output, text, length: 0);
            return;
        }

        if (IsAscii(line.Value) && ContentLineReader.IsBase64(line.Parameters))
        {
            // The white space is not part of the data, but it would be part of the parameters
            var value = line.Value.Length;
            output.Append(text, 0, text.Length - value);
            Fold(output, text[^value..], text.Length - value);
        }
        else if (text.Length > MaxLineLength || !IsAscii(line.Value) || HasEscapedLineBreak(line.Value))
        {
            WriteQuotedPrintable(output, line);
        }
        else
        {
            output.Append(text).Append("\r\n");
        }
    }

    public static string Format(ContentLine line, bool vcard21)
    {
        var builder = new StringBuilder();
        if (line.Group is not null)
        {
            builder.Append(line.Group).Append('.');
        }

        builder.Append(line.Name);
        foreach (var parameter in line.Parameters)
        {
            builder.Append(';');
            if (parameter.Name is null)
            {
                // A parameter without a name (vCard 2.1) is written as it was read, but a line break would end the line
                builder.AppendJoin(';', parameter.Values.Select(value => ReplaceLineBreaks(value, "^n")));
                continue;
            }

            if (vcard21 && parameter.Name == "TYPE")
            {
                // vCard 2.1 writes the types without a name (TEL;WORK;VOICE), except the ones that are not words
                builder.AppendJoin(';', parameter.Values.Select(value => IsTypeWithoutName(value) ? value.ToUpperInvariant() : "TYPE=" + FormatParameterValue(value)));
                continue;
            }

            builder.Append(parameter.Name).Append('=');
            builder.AppendJoin(',', parameter.Values.Select(FormatParameterValue));
        }

        // A line break would end the line, so it is escaped in all the values, a lone CR included
        builder.Append(':').Append(ReplaceLineBreaks(line.Value, "\\n"));
        return builder.ToString();
    }

    /// <summary>Replaces the line breaks (CRLF, CR and LF, not the other characters <see cref="string.ReplaceLineEndings()"/> knows, such as the form feed).</summary>
    internal static string ReplaceLineBreaks(string value, string replacement) => value.AsSpan().IndexOfAny('\r', '\n') < 0 ? value : value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", replacement, StringComparison.Ordinal);

    /// <summary>Replaces the escaped line breaks of a text (<c>\n</c>, not <c>\\n</c>) by CRLF, and keeps the other escapes: quoted-printable writes the line breaks as <c>=0D=0A</c>.</summary>
    private static string UnescapeLineBreaks(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                var next = value[++i];
                if (next is 'n' or 'N')
                {
                    builder.Append("\r\n");
                }
                else
                {
                    builder.Append('\\').Append(next);
                }
            }
            else
            {
                builder.Append(value[i]);
            }
        }

        return ReplaceLineBreaks(builder.ToString(), "\r\n");
    }

    private static bool HasEscapedLineBreak(string value)
    {
        for (var i = 0; i < value.Length - 1; i++)
        {
            if (value[i] == '\\' && value[++i] is 'n' or 'N')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gets whether a type can be written without a name in vCard 2.1: a word that is not the name of an encoding, which a parameter without a name can also be.</summary>
    internal static bool IsTypeWithoutName(string value) => value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
        && !value.Equals("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase) && !value.Equals("BASE64", StringComparison.OrdinalIgnoreCase)
        && !value.Equals("8BIT", StringComparison.OrdinalIgnoreCase) && !value.Equals("7BIT", StringComparison.OrdinalIgnoreCase);

    private static string FormatParameterValue(string value)
    {
        if (value.AsSpan().IndexOfAny("^\r\n\"") >= 0)
        {
            // [RFC 6868]; vCard 2.1 has no escaping, so the reader decodes it in all the versions. A lone CR is a line break too.
            value = ReplaceLineBreaks(value.Replace("^", "^^", StringComparison.Ordinal), "^n").Replace("\"", "^'", StringComparison.Ordinal);
        }

        return value.AsSpan().IndexOfAny(":;,") >= 0 ? "\"" + value + "\"" : value;
    }

    /// <summary>Folds a line: a line break then a space every 75 bytes of UTF-8, without splitting a character.</summary>
    private static void Fold(StringBuilder output, string line, int length)
    {
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            var size = char.IsHighSurrogate(c) && i + 1 < line.Length ? 4 : Encoding.UTF8.GetByteCount([c]);
            if (length + size > MaxLineLength)
            {
                output.Append("\r\n ");
                length = 1;
            }

            output.Append(c);
            if (size == 4)
            {
                output.Append(line[++i]);
            }

            length += size;
        }

        output.Append("\r\n");
    }

    /// <summary>Writes a value of vCard 2.1 in quoted-printable, in UTF-8, with soft line breaks.</summary>
    private static void WriteQuotedPrintable(StringBuilder output, ContentLine line)
    {
        var copy = new ContentLine(line.Name, "") { Group = line.Group };
        foreach (var parameter in line.Parameters)
        {
            copy.Parameters.Add(parameter);
        }

        copy.SetParameter("CHARSET", Ascii.IsValid(line.Value) ? null : "UTF-8");
        copy.SetParameter("ENCODING", "QUOTED-PRINTABLE");
        var head = Format(copy, vcard21: true);
        output.Append(head);
        var length = head.Length;
        var value = UnescapeLineBreaks(line.Value);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var encoded = b is >= 33 and <= 126 and not (byte)'=' ? ((char)b).ToString() : "=" + b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
            if (length + encoded.Length > MaxLineLength)
            {
                output.Append("=\r\n");
                length = 0;
            }

            output.Append(encoded);
            length += encoded.Length;
        }

        output.Append("\r\n");
    }

    private static bool IsAscii(string value)
    {
        foreach (var c in value)
        {
            if (c > 0x7E || (c < 0x20 && c != '\t'))
            {
                return false;
            }
        }

        return true;
    }
}
