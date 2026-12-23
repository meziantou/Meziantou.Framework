using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// The language, script, region and variants of a locale identifier (a unicode_language_id of UTS 35), in canonical case
/// (e.g. "zh", "Hant", "TW"). An empty string means the subtag is absent; the language "und" means unknown.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct LanguageId(string Language, string Script, string Region, string Variants = "")
{
    public bool HasScript => Script.Length > 0;

    public bool HasRegion => Region.Length > 0;

    public bool HasVariants => Variants.Length > 0;

    public bool IsUnknownLanguage => Language is "und";

    /// <summary>
    /// Parses the unicode_language_id at the start of a locale identifier ("-" or "_" separated, any case): the parsing
    /// stops at the first extension or private use singleton. Returns false when the subtags are not well-formed.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> value, out LanguageId result)
    {
        result = default;
        if (HasEmptySubtag(value))
            return false;

        // The subtag is empty after the last one
        var subtag = ReadSubtag(ref value);
        string languageText;
        if (IsAlpha(subtag) && subtag.Length is 2 or 3 or (>= 5 and <= 8))
        {
            languageText = ToLowerAscii(subtag);
            subtag = ReadSubtag(ref value);
        }
        else if (subtag.Length == 4 && IsAlpha(subtag))
        {
            // unicode_language_id allows a script without a language: "Latn" is "und-Latn"
            languageText = "und";
        }
        else
        {
            return false;
        }

        if (languageText is "root")
        {
            languageText = "und";
        }

        var script = "";
        if (subtag.Length == 4 && IsAlpha(subtag))
        {
            script = ToTitleAscii(subtag);
            subtag = ReadSubtag(ref value);
        }

        var region = "";
        if ((subtag.Length == 2 && IsAlpha(subtag)) || (subtag.Length == 3 && IsDigit(subtag)))
        {
            region = ToUpperAscii(subtag);
            subtag = ReadSubtag(ref value);
        }

        // The subtags after the first singleton are the ones of an extension
        List<string>? variants = null;
        while (subtag.Length > 1)
        {
            if (!IsAlphaNumeric(subtag) || !(subtag.Length is >= 5 and <= 8 || (subtag.Length == 4 && char.IsAsciiDigit(subtag[0]))))
                return false;

            variants ??= [];
            variants.Add(ToLowerAscii(subtag));
            subtag = ReadSubtag(ref value);
        }

        if (variants is not null)
        {
            // The duplicates are next to each other once sorted
            variants.Sort(StringComparer.Ordinal);
            for (var i = 1; i < variants.Count; i++)
            {
                if (string.Equals(variants[i - 1], variants[i], StringComparison.Ordinal))
                    return false;
            }
        }

        result = new LanguageId(languageText, script, region, variants is null ? "" : string.Join('-', variants));
        return true;
    }

    public static LanguageId Parse(string value) => TryParse(value, out var result) ? result : throw new FormatException("Invalid language identifier: " + value);

    public LanguageId WithLanguage(string language) => this with { Language = language };

    public LanguageId WithScript(string script) => this with { Script = script };

    public LanguageId WithRegion(string region) => this with { Region = region };

    public LanguageId WithoutVariants() => this with { Variants = "" };

    public override string ToString()
    {
        var builder = new StringBuilder(Language);
        if (HasScript)
        {
            builder.Append('-').Append(Script);
        }

        if (HasRegion)
        {
            builder.Append('-').Append(Region);
        }

        if (HasVariants)
        {
            builder.Append('-').Append(Variants);
        }

        return builder.ToString();
    }

    private static bool HasEmptySubtag(ReadOnlySpan<char> value)
    {
        var start = 0;
        for (var i = 0; i <= value.Length; i++)
        {
            if (i == value.Length || value[i] is '-' or '_')
            {
                if (i == start)
                    return true;

                start = i + 1;
            }
        }

        return false;
    }

    // Removes the first subtag of the value, and returns it
    private static ReadOnlySpan<char> ReadSubtag(ref ReadOnlySpan<char> value)
    {
        var index = value.IndexOfAny('-', '_');
        var result = index < 0 ? value : value[..index];
        value = index < 0 ? [] : value[(index + 1)..];
        return result;
    }

    private static bool IsAlpha(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiLetter(c))
                return false;
        }

        return true;
    }

    private static bool IsDigit(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }

        return true;
    }

    private static bool IsAlphaNumeric(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c))
                return false;
        }

        return true;
    }

    internal static string ToLowerAscii(ReadOnlySpan<char> value)
    {
        return string.Create(value.Length, value, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                span[i] = ToLower(source[i]);
            }
        });
    }

    internal static string ToUpperAscii(ReadOnlySpan<char> value)
    {
        return string.Create(value.Length, value, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                span[i] = ToUpper(source[i]);
            }
        });
    }

    private static string ToTitleAscii(ReadOnlySpan<char> value)
    {
        return string.Create(value.Length, value, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                span[i] = i == 0 ? ToUpper(source[i]) : ToLower(source[i]);
            }
        });
    }

    private static char ToLower(char c) => c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;

    private static char ToUpper(char c) => c is >= 'a' and <= 'z' ? (char)(c - ('a' - 'A')) : c;
}
