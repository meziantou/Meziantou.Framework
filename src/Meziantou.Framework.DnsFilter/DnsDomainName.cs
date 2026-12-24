using System.Buffers;
using System.Globalization;

namespace Meziantou.Framework.DnsFilter;

/// <summary>
/// The single definition of how a domain name is normalized, used for both rule patterns and
/// queried names so the two can never drift apart.
/// </summary>
internal static class DnsDomainName
{
    private const int MaxLabelLength = 63;
    private const int MaxNameLength = 253;

    /// <summary>
    /// The character that stands for the octet 0 in a normalized queried name. The octets that are not printable ASCII,
    /// and the dots inside a label, are replaced by the character at this position plus the octet, in the Unicode private
    /// use area: a name keeps one character for each octet, <c>.</c> always separates two labels, and there is no line
    /// feed, which the <c>.</c> of a regular expression does not match.
    /// </summary>
    private const int StandInBase = 0xE000;

    private static readonly SearchValues<char> NameCharacters = SearchValues.Create("-.0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz");
    private static readonly IdnMapping IdnMapping = new() { AllowUnassigned = true, UseStd3AsciiRules = false };

    /// <summary>
    /// Trims, strips the root label, lowercases, and converts internationalized names to their
    /// A-label (punycode) form, which is what DNS actually carries on the wire.
    /// </summary>
    /// <returns><see langword="false"/> when the value is not usable as a domain name.</returns>
    public static bool TryNormalize(string value, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;

        var trimmed = value.AsSpan().Trim().TrimEnd('.');
        if (trimmed.IsEmpty)
            return false;

        // Most names are already normalized: return the same string, so that a rule does not keep a copy of its text
        var candidate = trimmed.Length == value.Length ? value : trimmed.ToString();
        if (!Ascii.IsValid(candidate) && !TryConvertToAscii(candidate, out candidate))
            return false;

        candidate = candidate.ToLowerInvariant();
        if (!IsValid(candidate))
            return false;

        normalized = candidate;
        return true;
    }

    /// <summary>
    /// Normalizes a queried name. Unlike the names of the rules, the labels can hold any octet, since DNS has no
    /// restriction (RFC 2181 section 11): <see cref="TryNormalize"/> would let such a name bypass the rules of its parents.
    /// </summary>
    /// <param name="value">The name in presentation format (RFC 1035 section 5.1): <c>\.</c> is a dot inside a label and
    /// <c>\032</c> the octet 32. The characters that do not need to be escaped can be escaped or not.</param>
    /// <param name="normalized">The normalized name: see <see cref="StandInBase"/> for the octets that are not printable.</param>
    /// <returns><see langword="false"/> when no DNS message can hold the name.</returns>
    public static bool TryNormalizeQueriedName(string value, [NotNullWhen(true)] out string? normalized)
    {
        return TryNormalize(value, out normalized) || TryNormalizeUnusualName(value.AsSpan().Trim(), out normalized);
    }

    /// <summary>
    /// Converts the labels of a wildcard pattern to punycode. A label that has a wildcard cannot be converted.
    /// </summary>
    public static bool TryConvertPatternToAscii(string pattern, [NotNullWhen(true)] out string? result)
    {
        result = pattern;
        if (Ascii.IsValid(pattern))
            return true;

        var labels = pattern.Split('.');
        foreach (ref var label in labels.AsSpan())
        {
            if (Ascii.IsValid(label))
                continue;

            if (label.Contains('*', StringComparison.Ordinal) || !TryConvertToAscii(label, out label))
            {
                result = null;
                return false;
            }
        }

        result = string.Join('.', labels);
        return true;
    }

    private static bool TryConvertToAscii(string value, [NotNullWhen(true)] out string? result)
    {
        try
        {
            result = IdnMapping.GetAscii(value);
            return true;
        }
        catch (ArgumentException)
        {
            result = null;
            return false;
        }
    }

    private static bool TryNormalizeUnusualName(ReadOnlySpan<char> value, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;

        var name = new StringBuilder(value.Length);
        var label = new StringBuilder(MaxLabelLength);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is '.' or '\u3002' or '\uFF0E' or '\uFF61')
            {
                if (label.Length is 0)
                {
                    // Only the root label is empty
                    if (value[i..].TrimEnd('.').IsEmpty)
                        break;

                    return false;
                }

                AppendLabel(name, label);
            }
            else if (c is '\\' && TryReadEscapeSequence(value[i..], out var octet, out var length))
            {
                label.Append(ToCharacter(octet));
                i += length - 1;
            }
            else if (char.IsAscii(c))
            {
                label.Append(ToCharacter((byte)c));
            }
            else if (IsStandIn(c))
            {
                // Not valid in an internationalized name, and must not be confused with the octets of the name
                AppendUtf8(label, new Rune(c));
            }
            else
            {
                label.Append(c);
            }
        }

        if (label.Length > 0)
        {
            AppendLabel(name, label);
        }

        var candidate = name.ToString();
        if (!HasValidLengths(candidate))
            return false;

        normalized = candidate;
        return true;
    }

    /// <summary>Reads <c>\DDD</c> or <c>\X</c>. A backslash that does not start an escape sequence is a character of the label.</summary>
    private static bool TryReadEscapeSequence(ReadOnlySpan<char> value, out byte octet, out int length)
    {
        octet = 0;
        length = 0;
        if (value.Length < 2 || !char.IsAscii(value[1]))
            return false;

        if (char.IsAsciiDigit(value[1]))
        {
            length = 4;
            return value.Length >= 4 && byte.TryParse(value[1..4], NumberStyles.None, CultureInfo.InvariantCulture, out octet);
        }

        octet = (byte)value[1];
        length = 2;
        return true;
    }

    private static char ToCharacter(byte octet) => octet switch
    {
        >= (byte)'A' and <= (byte)'Z' => (char)(octet | 0x20),
        (byte)'.' or < (byte)' ' or > (byte)'~' => (char)(StandInBase + octet),
        _ => (char)octet,
    };

    private static bool IsStandIn(int value) => value is >= StandInBase and <= StandInBase + byte.MaxValue;

    /// <summary>Appends <paramref name="label"/> to <paramref name="name"/>, and clears it.</summary>
    private static void AppendLabel(StringBuilder name, StringBuilder label)
    {
        if (name.Length > 0)
        {
            name.Append('.');
        }

        var text = label.ToString();
        label.Clear();

        if (text.All(c => char.IsAscii(c) || IsStandIn(c)))
        {
            name.Append(text);
            return;
        }

        if (!text.Any(c => IsStandIn(c)) && TryConvertToAscii(text, out var ascii) && Ascii.IsValid(ascii))
        {
            name.Append(ascii.ToLowerInvariant());
            return;
        }

        // Not an internationalized name: the octets of the text
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.IsAscii || IsStandIn(rune.Value))
            {
                name.Append((char)rune.Value);
            }
            else
            {
                AppendUtf8(name, rune);
            }
        }
    }

    private static void AppendUtf8(StringBuilder builder, Rune rune)
    {
        Span<byte> octets = stackalloc byte[4];
        var length = rune.EncodeToUtf8(octets);
        foreach (var octet in octets[..length])
        {
            builder.Append(ToCharacter(octet));
        }
    }

    /// <summary>
    /// Checks that a normalized value is shaped like a domain name. This is deliberately permissive
    /// about characters real blocklists use (underscores, digits) and strict about the ones that
    /// indicate the value is not a domain at all — most importantly whitespace, which is what a
    /// mis-detected hosts line (<c>0.0.0.0 ads.example.com</c>) would carry.
    /// </summary>
    private static bool IsValid(string value)
    {
        return !value.AsSpan().ContainsAnyExcept(NameCharacters) && HasValidLengths(value);
    }

    private static bool HasValidLengths(string value)
    {
        if (value.Length is 0 or > MaxNameLength)
            return false;

        var remaining = value.AsSpan();
        while (true)
        {
            var dotIndex = remaining.IndexOf('.');
            var labelLength = dotIndex < 0 ? remaining.Length : dotIndex;
            if (labelLength is 0 or > MaxLabelLength)
                return false;

            if (dotIndex < 0)
                return true;

            remaining = remaining[(dotIndex + 1)..];
        }
    }
}
