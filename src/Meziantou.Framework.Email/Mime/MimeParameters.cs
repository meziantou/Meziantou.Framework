using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Parses and formats the parameters of Content-Type and Content-Disposition ([RFC 2045] 5.1, [RFC 2231]).</summary>
internal static class MimeParameters
{
    /// <summary>Parses the parameters that follow the value, after the first ';', in the order in which their names first appear. Continuations and charsets ([RFC 2231]) are resolved, and encoded words ([RFC 2047]) are decoded, except in a boundary.</summary>
    /// <returns>The parameters, or <see langword="null"/> when there are none.</returns>
    public static Dictionary<string, string>? Parse(ref MimeTokenizer tokenizer)
    {
        Dictionary<string, string>? result = null;
        Dictionary<string, SortedDictionary<int, (string Value, bool Encoded)>>? sections = null;
        while (!tokenizer.IsAtEnd)
        {
            if (!tokenizer.TryConsume(';'))
            {
                // Garbage between parameters: skip to the next ';'
                tokenizer.SkipCfws();
                if (tokenizer.IsAtEnd)
                {
                    break;
                }

                tokenizer.ReadValue(";");
                continue;
            }

            var name = tokenizer.ReadTokenSpan("=;");
            if (name.Length == 0 || !tokenizer.TryConsume('='))
            {
                continue;
            }

            var value = tokenizer.ReadValue(";");

            // name*=charset'language'value, name*0=value, name*1*=value
            var star = name.IndexOf('*');
            if (star < 0)
            {
                // The first value is kept. The sections of a parameter with the same name replace it, at the end
                var simpleName = MimeTokenizer.GetTokenString(name);
                result ??= new(StringComparer.OrdinalIgnoreCase);
                ref var simpleValue = ref CollectionsMarshal.GetValueRefOrAddDefault(result, simpleName, out var exists);
                if (!exists)
                {
                    // Encoded words are not allowed in parameters (RFC 2047, section 5), but common in file names. The delimiters
                    // of a multipart have the text of the boundary as it is written
                    simpleValue = IsBoundary(simpleName) ? value : MimeEncoding.DecodeHeaderValue(value);
                }

                continue;
            }

            var baseName = MimeTokenizer.GetTokenString(name[..star]);
            if (baseName.Length == 0)
            {
                // *=value: a parameter without a name cannot be written
                continue;
            }

            var rest = name[(star + 1)..];
            var encoded = rest.EndsWith('*') || rest.Length == 0;
            var sectionText = rest.TrimEnd('*');
            var section = 0;
            if (sectionText.Length > 0 && !int.TryParse(sectionText, NumberStyles.None, CultureInfo.InvariantCulture, out section))
            {
                continue;
            }

            sections ??= new(StringComparer.OrdinalIgnoreCase);
            if (!sections.TryGetValue(baseName, out var parts))
            {
                parts = [];
                sections[baseName] = parts;
                result ??= new(StringComparer.OrdinalIgnoreCase);
                result.TryAdd(baseName, "");
            }

            if (parts.Count < 1000)
            {
                parts.TryAdd(section, (value, encoded));
            }
        }

        if (sections is not null)
        {
            foreach (var (name, parts) in sections)
            {
                result![name] = Combine(parts);
            }
        }

        return result;
    }

    private static bool IsBoundary(string name) => name.Equals("boundary", StringComparison.OrdinalIgnoreCase);

    private static string Combine(SortedDictionary<int, (string Value, bool Encoded)> parts)
    {
        // The charset is in the first section: charset'language'value
        string? charset = null;
        var bytes = new List<byte>();
        var first = true;
        foreach (var (_, (value, encoded)) in parts)
        {
            var text = value;
            if (first && encoded)
            {
                var firstQuote = text.IndexOf('\'', StringComparison.Ordinal);
                var secondQuote = firstQuote < 0 ? -1 : text.IndexOf("'", firstQuote + 1, StringComparison.Ordinal);
                if (secondQuote >= 0)
                {
                    charset = text[..firstQuote];
                    text = text[(secondQuote + 1)..];
                }
            }

            first = false;
            if (encoded)
            {
                for (var i = 0; i < text.Length; i++)
                {
                    if (text[i] == '%' && i + 2 < text.Length && byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                    {
                        bytes.Add(b);
                        i += 2;
                    }
                    else
                    {
                        bytes.AddRange(Encoding.UTF8.GetBytes(text[i].ToString()));
                    }
                }
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(text));
            }
        }

        return MimeEncoding.DecodeText(bytes.ToArray(), charset);
    }

    /// <summary>Checks that a type or the name of a parameter is read back as it is written: the text after a delimiter would be another parameter. The other characters that a token cannot contain ([RFC 2045] 5.1) are accepted, as messages that are read can have them.</summary>
    /// <param name="value">The value.</param>
    /// <param name="delimiters">The characters that end the value, in addition to the white spaces, the comments and the semicolon.</param>
    /// <param name="parameterName">The name of the parameter of the caller.</param>
    public static void ValidateToken(string value, string delimiters, string parameterName)
    {
        ArgumentException.ThrowIfNullOrEmpty(value, parameterName);
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c) || c is ';' or '(' || delimiters.Contains(c, StringComparison.Ordinal))
            {
                throw new ArgumentException($"The value is not a token: it contains the character U+{(int)c:X4}.", parameterName);
            }
        }
    }

    /// <summary>Formats parameters: quoted when needed, encoded as UTF-8 ([RFC 2231]) when they are not ASCII, and in several sections when they do not fit on a line.</summary>
    public static void Format(StringBuilder builder, IEnumerable<KeyValuePair<string, string>> parameters)
    {
        foreach (var (name, value) in parameters)
        {
            builder.Append("; ");
            // A value that looks like an encoded word is encoded too, as readers decode encoded words in parameters. A boundary is
            // written as in the delimiters
            if (MimeEncoding.IsPrintableAscii(value) && (IsBoundary(name) || !value.Contains("=?", StringComparison.Ordinal)) && MimeTokenizer.Quote(value) is var quoted && !MimeEncoding.HasLongWord(quoted))
            {
                builder.Append(name).Append('=').Append(quoted);
                continue;
            }

            var encoded = Encode(value);
            if (encoded.Length <= MimeEncoding.MaxUnbrokenLength)
            {
                builder.Append(name).Append("*=utf-8''").Append(encoded);
                continue;
            }

            var position = 0;
            for (var section = 0; position < encoded.Length; section++)
            {
                var end = Math.Min(position + MimeEncoding.MaxUnbrokenLength, encoded.Length);
                if (end < encoded.Length)
                {
                    // Each section is decoded alone: an encoded byte (%C3) is not split
                    end -= encoded[end - 1] == '%' ? 1 : encoded[end - 2] == '%' ? 2 : 0;
                }

                builder.Append(section == 0 ? "" : "; ").Append(name).Append('*').Append(section.ToString(CultureInfo.InvariantCulture)).Append("*=").Append(section == 0 ? "utf-8''" : "");
                builder.Append(encoded, position, end - position);
                position = end;
            }
        }
    }

    private static string Encode(string value)
    {
        var builder = new StringBuilder(value.Length * 3);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if (b is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9') or (byte)'-' or (byte)'.' or (byte)'_')
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }
}
