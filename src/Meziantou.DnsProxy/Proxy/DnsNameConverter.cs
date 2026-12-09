using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Meziantou.DnsProxy.Proxy;

/// <summary>
/// Converts domain names between the formats of the two libraries the proxy connects, so that a name reaches the other side
/// with the same octets on the wire.
/// </summary>
/// <remarks>
/// <para>
/// Meziantou.Framework.DnsClient uses the presentation format of RFC 1035 section 5.1: <c>\.</c> and <c>\\</c> are a dot and a
/// backslash inside a label, and <c>\DDD</c> is the octet of decimal value <c>DDD</c>, used for the octets outside
/// <c>0x21-0x7E</c> such as the space of the DNS-SD instance name <c>My\032Printer._ipp._tcp.local</c>.
/// </para>
/// <para>
/// Meziantou.Framework.DnsServer uses the labels joined with dots, without escape sequences: a backslash is a backslash, and
/// a label cannot hold a dot or an octet above <c>0x7F</c>.
/// </para>
/// </remarks>
internal static class DnsNameConverter
{
    /// <summary>Converts a name in presentation format (DnsClient) to the text DnsServer writes as the same octets.</summary>
    /// <param name="name">The name, in presentation format.</param>
    /// <param name="result">The name, as DnsServer represents it.</param>
    /// <returns>
    /// <see langword="false"/> when a label holds a dot or an octet above <c>0x7F</c>, which DnsServer cannot represent, or when
    /// <paramref name="name"/> has an invalid escape sequence.
    /// </returns>
    public static bool TryConvertToServerName(string name, [NotNullWhen(true)] out string? result)
    {
        // The presentation format escapes the octets above 0x7F, and DnsServer only writes ASCII
        if (!Ascii.IsValid(name))
        {
            result = null;
            return false;
        }

        // Without escape sequences, both libraries write the same octets for the same text
        var escapeIndex = name.IndexOf('\\', StringComparison.Ordinal);
        if (escapeIndex < 0)
        {
            result = name;
            return true;
        }

        // An escape sequence is longer than the octet it stands for
        var builder = new StringBuilder(name.Length);
        builder.Append(name.AsSpan(0, escapeIndex));
        for (var i = escapeIndex; i < name.Length; i++)
        {
            var c = name[i];
            if (c is not '\\')
            {
                builder.Append(c);
                continue;
            }

            i++;
            if (i >= name.Length)
            {
                result = null;
                return false;
            }

            var value = (int)name[i];
            if (char.IsAsciiDigit(name[i]))
            {
                if (i + 2 >= name.Length || !char.IsAsciiDigit(name[i + 1]) || !char.IsAsciiDigit(name[i + 2]))
                {
                    result = null;
                    return false;
                }

                value = ((name[i] - '0') * 100) + ((name[i + 1] - '0') * 10) + (name[i + 2] - '0');
                i += 2;
            }

            // An escaped dot belongs to the label: DnsServer would read it as the end of the label
            if (value is '.' or > 0x7F)
            {
                result = null;
                return false;
            }

            builder.Append((char)value);
        }

        result = builder.ToString();
        return true;
    }

    /// <summary>Converts a name decoded by DnsServer to presentation format, so that DnsClient writes the same octets.</summary>
    /// <param name="name">The name, as DnsServer represents it.</param>
    /// <returns>The name in presentation format.</returns>
    public static string ConvertToClientName(string name)
    {
        var span = name.AsSpan();
        if (!span.Contains('\\') && span.IndexOfAnyExceptInRange('!', '~') < 0)
            return name;

        // The dots of a DnsServer name separate the labels, so they are not escaped
        var builder = new StringBuilder(name.Length + 8);
        foreach (var c in span)
        {
            switch (c)
            {
                case '\\':
                    builder.Append(@"\\");
                    break;

                case < '!' or '\u007F':
                    builder.Append('\\').Append(((int)c).ToString("D3", CultureInfo.InvariantCulture));
                    break;

                // DnsServer does not decode the octets above 0x7F, and DnsClient rejects the characters above 0x7F
                default:
                    builder.Append(c);
                    break;
            }
        }

        return builder.ToString();
    }
}
