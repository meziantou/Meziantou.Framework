using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>
/// Modified UTF-7 ([RFC 3501] 5.1.3), the encoding of the names of mailboxes: the printable ASCII characters are written as they
/// are, except <c>&amp;</c>, written <c>&amp;-</c>, and the others are in UTF-16 (big endian) and base64 between <c>&amp;</c> and <c>-</c>.
/// </summary>
internal static class ModifiedUtf7
{
    public static string Encode(string text)
    {
        var result = new StringBuilder(text.Length);
        var position = 0;
        while (position < text.Length)
        {
            var c = text[position];
            if (IsLiteral(c))
            {
                result.Append(c);
                if (c == '&')
                {
                    result.Append('-');
                }

                position++;
                continue;
            }

            var end = position + 1;
            while (end < text.Length && !IsLiteral(text[end]))
            {
                end++;
            }

            var bytes = new byte[(end - position) * 2];
            for (var i = position; i < end; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan((i - position) * 2), text[i]);
            }

            result.Append('&').Append(Convert.ToBase64String(bytes).TrimEnd('=').Replace('/', ',')).Append('-');
            position = end;
        }

        return result.ToString();
    }

    /// <summary>Decodes a name, or returns <see langword="false"/> when it is not the encoding of a text, such as a name in UTF-8 or with a lone <c>&amp;</c>.</summary>
    public static bool TryDecode(string value, out string text)
    {
        text = value;
        var result = new StringBuilder(value.Length);
        var position = 0;
        while (position < value.Length)
        {
            var c = value[position++];
            if (c != '&')
            {
                result.Append(c);
                continue;
            }

            var end = value.IndexOf("-", position, StringComparison.Ordinal);
            if (end < 0)
            {
                return false;
            }

            if (end == position)
            {
                result.Append('&');
                position++;
                continue;
            }

            var base64 = value[position..end].Replace(',', '/');
            var bytes = new byte[base64.Length];
            if (!Convert.TryFromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '='), bytes, out var length) || length % 2 != 0)
            {
                return false;
            }

            for (var i = 0; i < length; i += 2)
            {
                result.Append((char)BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i)));
            }

            position = end + 1;
        }

        // A text has only one encoding: anything else is a name that looks like one
        var decoded = result.ToString();
        if (Encode(decoded) != value)
        {
            return false;
        }

        text = decoded;
        return true;
    }

    private static bool IsLiteral(char c) => c is >= ' ' and <= '~';
}
