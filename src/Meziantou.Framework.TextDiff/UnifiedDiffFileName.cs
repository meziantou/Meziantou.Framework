using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace Meziantou.Framework;

/// <summary>Writes and reads the file names of a unified diff that git puts between quotes, with the escapes of C.</summary>
internal static class UnifiedDiffFileName
{
    // The character after the backslash, and the character it stands for
    private const string EscapeCodes = "abtnvfr\"\\";
    private const string EscapedCharacters = "\a\b\t\n\v\f\r\"\\";

    /// <summary>Appends a name, between quotes when it would not be read back otherwise.</summary>
    internal static void Append(StringBuilder builder, string name)
    {
        if (!MustQuote(name))
        {
            builder.Append(name);
            return;
        }

        builder.Append('"');
        foreach (var c in name)
        {
            var escape = EscapedCharacters.IndexOf(c, StringComparison.Ordinal);
            if (escape >= 0)
            {
                builder.Append('\\').Append(EscapeCodes[escape]);
            }
            else if (IsControl(c))
            {
                // Three octal digits
                builder.Append('\\').Append((char)('0' + (c >> 6))).Append((char)('0' + ((c >> 3) & 7))).Append((char)('0' + (c & 7)));
            }
            else
            {
                builder.Append(c);
            }
        }

        builder.Append('"');
    }

    /// <summary>
    /// Reads a name between quotes. It returns <see langword="false"/> when <paramref name="value"/> is not one: the name
    /// is then the text as it is. This is also the case when the escaped bytes are not UTF-8, since the characters that
    /// replace them would give the same name to different files. The text after the closing quote, a timestamp, is ignored
    /// when a white space precedes it.
    /// </summary>
    internal static bool TryUnquote(ReadOnlySpan<char> value, [NotNullWhen(true)] out string? name)
    {
        name = null;
        if (value is not ['"', ..])
            return false;

        var builder = new StringBuilder(value.Length);
        var bytes = new List<byte>(); // git escapes each byte of the UTF-8 form of a character
        for (var i = 1; i < value.Length; i++)
        {
            var c = value[i];
            if (c is '\\')
            {
                var code = value[(i + 1)..];
                if (code is [>= '0' and <= '3', >= '0' and <= '7', >= '0' and <= '7', ..])
                {
                    bytes.Add((byte)(((code[0] - '0') << 6) | ((code[1] - '0') << 3) | (code[2] - '0')));
                    i += 3;
                    continue;
                }

                var escape = code.IsEmpty ? -1 : EscapeCodes.IndexOf(code[0], StringComparison.Ordinal);
                if (escape < 0)
                    return false;

                if (!TryAppendBytes(builder, bytes))
                    return false;

                builder.Append(EscapedCharacters[escape]);
                i++;
                continue;
            }

            if (!TryAppendBytes(builder, bytes))
                return false;

            if (c is '"')
            {
                if (i + 1 < value.Length && value[i + 1] is not (' ' or '\t'))
                    return false;

                name = builder.ToString();
                return true;
            }

            builder.Append(c);
        }

        return false;
    }

    private static bool TryAppendBytes(StringBuilder builder, List<byte> bytes)
    {
        if (bytes.Count is 0)
            return true;

        var span = CollectionsMarshal.AsSpan(bytes);
        if (!Utf8.IsValid(span))
            return false;

        builder.Append(Encoding.UTF8.GetString(span));
        bytes.Clear();
        return true;
    }

    // A line feed ends the header line, a tab ends the name, and a carriage return at the end is part of the line terminator.
    // A quoted name that is read as it is, since its bytes are not UTF-8, is also written as it is.
    private static bool MustQuote(string name)
    {
        if (TryUnquote(name, out _))
            return true;

        foreach (var c in name)
        {
            if (IsControl(c))
                return true;
        }

        return false;
    }

    private static bool IsControl(char c) => c is < ' ' or '\u007F';
}
