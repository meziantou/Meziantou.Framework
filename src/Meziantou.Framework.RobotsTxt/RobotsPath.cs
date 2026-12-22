using System.Buffers;
using System.Diagnostics;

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

    /// <summary>The largest number of UTF-8 octets that are converted using buffers on the stack.</summary>
    public const int StackallocThreshold = 256;

    /// <summary>
    /// Gets the length of the buffers on the stack that hold the octets and the tokens of a path: large enough for any
    /// path whose UTF-8 text fits in <see cref="StackallocThreshold"/> octets, and no larger than the path can need,
    /// so short paths do not pay for clearing the whole buffer.
    /// </summary>
    public static int GetStackBufferLength(ReadOnlySpan<char> path)
    {
        // A UTF-16 code unit is at most 3 UTF-8 octets: a surrogate pair is 4 octets, and a lone surrogate becomes U+FFFD
        const int MaxBytesPerChar = 3;
        return path.Length <= StackallocThreshold / MaxBytesPerChar ? path.Length * MaxBytesPerChar : StackallocThreshold;
    }

    /// <summary>Converts a pattern. The unencoded <c>*</c> are wildcards.</summary>
    public static ushort[] NormalizePattern(ReadOnlySpan<char> pattern) => Normalize(pattern, isPattern: true);

    /// <summary>Converts the path and the optional query of a URL.</summary>
    public static ushort[] NormalizePath(ReadOnlySpan<char> path) => Normalize(path, isPattern: false);

    /// <summary>
    /// Converts the path and the optional query of a URL into <paramref name="destination"/>, using
    /// <paramref name="utf8Buffer"/> as scratch space. Both buffers have the same length.
    /// </summary>
    /// <returns><see langword="false"/> when the UTF-8 text of <paramref name="path"/> does not fit in the buffers.</returns>
    public static bool TryNormalizePath(ReadOnlySpan<char> path, Span<byte> utf8Buffer, Span<ushort> destination, out int tokenCount)
    {
        Debug.Assert(utf8Buffer.Length == destination.Length);
        if (!Encoding.UTF8.TryGetBytes(path, utf8Buffer, out var byteCount))
        {
            tokenCount = 0;
            return false;
        }

        // An escape is the only construct that produces fewer tokens than octets
        tokenCount = Normalize(utf8Buffer[..byteCount], destination, isPattern: false);
        return true;
    }

    /// <summary>
    /// Converts the path and the optional query of a URL into an array rented from <see cref="ArrayPool{T}.Shared"/>,
    /// which the caller returns.
    /// </summary>
    public static ushort[] RentNormalizedPath(ReadOnlySpan<char> path, out int tokenCount)
    {
        var bytes = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(path));
        try
        {
            var byteCount = Encoding.UTF8.GetBytes(path, bytes);
            var tokens = ArrayPool<ushort>.Shared.Rent(byteCount);
            tokenCount = Normalize(bytes.AsSpan(0, byteCount), tokens, isPattern: false);
            return tokens;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    /// <summary>
    /// Gets the tokens that match the query of a path, where <c>/</c> and <c>?</c> are the same as their encoded form.
    /// </summary>
    /// <returns><paramref name="pattern"/> when its tokens are the same in the query.</returns>
    public static ushort[] ToQueryPattern(ushort[] pattern)
    {
        const ushort EncodedSlash = '/' | EncodedFlag;
        const ushort EncodedQuestionMark = '?' | EncodedFlag;
        if (!pattern.AsSpan().ContainsAny(EncodedSlash, EncodedQuestionMark))
            return pattern;

        var result = new ushort[pattern.Length];
        for (var i = 0; i < result.Length; i++)
        {
            var token = pattern[i];
            result[i] = token is EncodedSlash or EncodedQuestionMark ? (ushort)(token & ~EncodedFlag) : token;
        }

        return result;
    }

    private static ushort[] Normalize(ReadOnlySpan<char> text, bool isPattern)
    {
        var byteCount = Encoding.UTF8.GetByteCount(text);
        byte[]? rentedBytes = null;
        var bytes = byteCount <= StackallocThreshold
            ? stackalloc byte[StackallocThreshold]
            : (rentedBytes = ArrayPool<byte>.Shared.Rent(byteCount));

        try
        {
            bytes = bytes[..Encoding.UTF8.GetBytes(text, bytes)];

            // An escape is the only construct that produces fewer tokens than octets
            var tokens = new ushort[bytes.Length];
            var count = Normalize(bytes, tokens, isPattern);
            return count == tokens.Length ? tokens : tokens[..count];
        }
        finally
        {
            if (rentedBytes is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedBytes);
            }
        }
    }

    private static int Normalize(ReadOnlySpan<byte> bytes, Span<ushort> tokens, bool isPattern)
    {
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
                        token = (ushort)(token & ~EncodedFlag);
                }
                else if (token == '?')
                {
                    inQuery = true;
                }
            }

            tokens[count++] = token;
        }

        return count;
    }

    private static int HexValue(byte digit) => char.IsAsciiDigit((char)digit) ? digit - '0' : (digit | 0x20) - 'a' + 10;
}
