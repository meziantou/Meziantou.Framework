namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The syntax of the language tags of BCP 47: a tag is well-formed when it conforms to the ABNF of RFC 5646, section 2.1
/// (section 2.2.9). The registry of the subtags is not consulted: a well-formed tag is not always a valid one.
/// </summary>
internal static class LanguageTagSyntax
{
    private const int MaxSubtagLength = 8;

    // The "irregular" production: the grandfathered tags that the other productions do not match
    private static readonly HashSet<string> IrregularTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "en-GB-oed", "i-ami", "i-bnn", "i-default", "i-enochian", "i-hak", "i-klingon", "i-lux", "i-mingo", "i-navajo",
        "i-pwn", "i-tao", "i-tay", "i-tsu", "sgn-BE-FR", "sgn-BE-NL", "sgn-CH-DE",
    };

    /// <summary>Determines whether a tag is well-formed.</summary>
    public static bool IsWellFormed(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (IrregularTags.Contains(tag))
            return true;

        var reader = new SubtagReader(tag);
        if (!reader.TryRead(out var subtag))
            return false;

        // privateuse: a tag can be made of it alone
        if (IsPrivateUse(subtag))
            return IsSequenceToTheEnd(ref reader);

        // language: 2 or 3 letters, then at most three extended languages of 3 letters; or 4 to 8 letters
        if (subtag.Length < 2 || !IsAlpha(subtag))
            return false;

        var allowsExtendedLanguage = subtag.Length <= 3;
        var hasNext = reader.TryRead(out subtag);
        for (var i = 0; i < 3 && allowsExtendedLanguage && hasNext && subtag.Length == 3 && IsAlpha(subtag); i++)
        {
            hasNext = reader.TryRead(out subtag);
        }

        // script: 4 letters
        if (hasNext && subtag.Length == 4 && IsAlpha(subtag))
        {
            hasNext = reader.TryRead(out subtag);
        }

        // region: 2 letters or 3 digits
        if (hasNext && ((subtag.Length == 2 && IsAlpha(subtag)) || (subtag.Length == 3 && !subtag.ContainsAnyExceptInRange('0', '9'))))
        {
            hasNext = reader.TryRead(out subtag);
        }

        // variants: 5 to 8 letters and digits, or 4 that start with a digit
        while (hasNext && (subtag.Length >= 5 || (subtag.Length == 4 && char.IsAsciiDigit(subtag[0]))))
        {
            hasNext = reader.TryRead(out subtag);
        }

        // extensions: a singleton other than x, then subtags of 2 to 8 letters and digits
        while (hasNext && subtag.Length == 1 && !IsPrivateUse(subtag))
        {
            hasNext = reader.TryRead(out subtag);
            if (!hasNext || subtag.Length < 2)
                return false;

            while (hasNext && subtag.Length >= 2)
            {
                hasNext = reader.TryRead(out subtag);
            }
        }

        // privateuse: x, then subtags of 1 to 8 letters and digits
        if (hasNext)
            return IsPrivateUse(subtag) && IsSequenceToTheEnd(ref reader);

        return reader.IsAtEnd;
    }

    private static bool IsPrivateUse(ReadOnlySpan<char> subtag) => subtag is "x" or "X";

    private static bool IsAlpha(ReadOnlySpan<char> subtag)
    {
        foreach (var c in subtag)
        {
            if (!char.IsAsciiLetter(c))
                return false;
        }

        return true;
    }

    /// <summary>Reads the subtags to the end of the tag: at least one.</summary>
    private static bool IsSequenceToTheEnd(ref SubtagReader reader)
    {
        var count = 0;
        while (reader.TryRead(out _))
        {
            count++;
        }

        return count > 0 && reader.IsAtEnd;
    }

    /// <summary>Reads the subtags of a tag: 1 to 8 ASCII letters and digits, separated by hyphens. It stops at the first one that is not.</summary>
    private ref struct SubtagReader(ReadOnlySpan<char> tag)
    {
        private ReadOnlySpan<char> _remaining = tag;
        private bool _hasMore = true;

        /// <summary>Gets a value indicating whether the whole tag was read.</summary>
        public readonly bool IsAtEnd => !_hasMore;

        public bool TryRead(out ReadOnlySpan<char> subtag)
        {
            subtag = default;
            if (!_hasMore)
                return false;

            var separator = _remaining.IndexOf('-');
            var value = separator < 0 ? _remaining : _remaining[..separator];
            if (value.Length is 0 or > MaxSubtagLength)
                return false;

            foreach (var c in value)
            {
                if (!char.IsAsciiLetterOrDigit(c))
                    return false;
            }

            subtag = value;
            _hasMore = separator >= 0;
            _remaining = separator < 0 ? default : _remaining[(separator + 1)..];
            return true;
        }
    }
}
