namespace Meziantou.Framework.RobotsTxt;

/// <summary>
/// Converts patterns and paths to a form where equivalent percent-encodings are equal (RFC 9309 section 2.2.2).
/// </summary>
/// <remarks>
/// Each octet of the UTF-8 text is a token, whether the text encodes the octet or not. Only the delimiters that
/// structure a URL (<c>/</c>, <c>?</c>, <c>&amp;</c> and <c>=</c>) have a distinct token when they are encoded.
/// Working on tokens, instead of encoded text, also keeps <c>*</c> and <c>?</c> from matching part of an escape.
/// </remarks>
internal static class RobotsPath
{
    public const ushort Wildcard = 0xFFFF;
    private const ushort EncodedFlag = 0x100;
    private const ushort EitherFlag = 0x200;

    /// <summary>Converts a pattern. The unencoded <c>*</c> are wildcards.</summary>
    public static ushort[] NormalizePattern(ReadOnlySpan<char> pattern) => Normalize(pattern, isPattern: true);

    /// <summary>Converts the path and the optional query of a URL.</summary>
    public static ushort[] NormalizePath(ReadOnlySpan<char> path) => Normalize(path, isPattern: false);

    public static bool TokenEquals(ushort patternToken, ushort pathToken)
    {
        if ((pathToken & EitherFlag) != 0)
            return (patternToken & ~EncodedFlag) == (pathToken & ~EitherFlag);

        return patternToken == pathToken;
    }

    private static ushort[] Normalize(ReadOnlySpan<char> text, bool isPattern)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(text)];
        Encoding.UTF8.GetBytes(text, bytes);

        var tokens = new ushort[bytes.Length];
        var count = 0;
        var inQuery = false;
        for (var i = 0; i < bytes.Length; i++)
        {
            ushort token = bytes[i];
            if (token == '%' && i + 2 < bytes.Length && char.IsAsciiHexDigit((char)bytes[i + 1]) && char.IsAsciiHexDigit((char)bytes[i + 2]))
            {
                token = (ushort)((HexValue(bytes[i + 1]) << 4) | HexValue(bytes[i + 2]));
                if (token is '/' or '?' or '&' or '=')
                    token |= EncodedFlag;

                i += 2;
            }
            else if (isPattern && token == '*')
            {
                token = Wildcard;
            }

            if (!isPattern)
            {
                // '/' and '?' are ordinary characters in a query, so their encoding is not significant.
                // Only the path knows where its query starts: the '*' of a pattern can match the first '?'.
                if (inQuery)
                {
                    if ((token & ~EncodedFlag) is '/' or '?')
                        token = (ushort)((token & ~EncodedFlag) | EitherFlag);
                }
                else if (token == '?')
                {
                    inQuery = true;
                }
            }

            tokens[count++] = token;
        }

        return tokens[..count];
    }

    private static int HexValue(byte digit) => char.IsAsciiDigit((char)digit) ? digit - '0' : (digit | 0x20) - 'a' + 10;
}
