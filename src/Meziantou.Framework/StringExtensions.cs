using System.Buffers;

namespace Meziantou.Framework;

#if PUBLIC_STRING_EXTENSIONS
public
#else
internal
#endif
static partial class StringExtensions
{
    public static string? Nullify(this string? str, bool trim)
    {
        if (str is null)
            return null;

        if (trim)
        {
            str = str.Trim();
        }

        if (string.IsNullOrEmpty(str))
            return null;

        return str;
    }

    public static bool EqualsOrdinal(this string? str1, string? str2)
    {
        return string.Equals(str1, str2, StringComparison.Ordinal);
    }

    public static bool EqualsIgnoreCase(this string? str1, string? str2)
    {
        return string.Equals(str1, str2, StringComparison.OrdinalIgnoreCase);
    }

    public static bool ContainsIgnoreCase(this string str, string value)
    {
        return str.Contains(value, StringComparison.OrdinalIgnoreCase);
    }

    public static string ReplaceAny(this string text, SearchValues<char> values, char newValue)
    {
        if (!text.ContainsAny(values))
            return text;

        return string.Create(text.Length, (text, values, newValue), static (span, state) =>
        {
            var source = state.text.AsSpan();
            source.CopyTo(span);

            var start = 0;
            while (start < source.Length)
            {
                var index = source[start..].IndexOfAny(state.values);
                if (index < 0)
                    break;

                start += index;
                span[start] = state.newValue;
                start++;
            }
        });
    }

    /// <summary>Removes the non-spacing marks, such as the accents, of a string, and composes the other characters (<see cref="NormalizationForm.FormC"/>).</summary>
    /// <remarks>The unpaired surrogates and U+FFFE, which <see cref="string.Normalize()"/> rejects, are kept as is.</remarks>
    [return: NotNullIfNotNull(parameterName: nameof(str))]
    public static string? RemoveDiacritics(this string? str)
    {
        if (str is null)
            return null;

        var firstNonAsciiIndex = str.AsSpan().IndexOfAnyExceptInRange('\0', '\u007F');
        if (firstNonAsciiIndex < 0)
            return str;

        // ASCII characters have no diacritics and are not changed by the normalization, so the ASCII prefix is copied as-is.
        // The last ASCII character is processed with the rest of the string, as it can combine with the next character.
        var prefixLength = Math.Max(0, firstNonAsciiIndex - 1);
        var start = prefixLength;
        var index = IndexOfNotNormalizable(str, start);
        if (index < 0)
            return prefixLength is 0 ? RemoveDiacriticsCore(str) : string.Concat(str.AsSpan(0, prefixLength), RemoveDiacriticsCore(str[prefixLength..]));

        // Such a character does not combine with the other ones, so the parts between them can be processed independently
        var result = new StringBuilder(str.Length);
        result.Append(str, 0, prefixLength);
        while (index >= 0)
        {
            result.Append(RemoveDiacriticsCore(str[start..index]));
            result.Append(str[index]);
            start = index + 1;
            index = IndexOfNotNormalizable(str, start);
        }

        result.Append(RemoveDiacriticsCore(str[start..]));
        return result.ToString();
    }

    // The characters that string.Normalize rejects: the unpaired surrogates and U+FFFE
    private static int IndexOfNotNormalizable(string str, int start)
    {
        for (var i = start; i < str.Length; i++)
        {
            var c = str[i];
            if (c == '\uFFFE')
                return i;

            if (!char.IsSurrogate(c))
                continue;

            if (i + 1 == str.Length || !char.IsSurrogatePair(c, str[i + 1]))
                return i;

            i++;
        }

        return -1;
    }

    private static string RemoveDiacriticsCore(string str)
    {
        var normalizedString = LinearNormalization.Normalize(str, NormalizationForm.FormD);
        var stringBuilder = new StringBuilder(normalizedString.Length);

        // InvariantMode doesn't support string normalization, so the decomposed characters are replaced using a table
        // generated from the Unicode Character Database (StringExtensions.g.cs)
        // https://source.dot.net/#System.Private.CoreLib/Normalization.cs,25
        var replaceDecomposableCharacters = GlobalizationMode.Invariant;
        for (var i = 0; i < normalizedString.Length; i++)
        {
            var c = normalizedString[i];
            if (char.IsHighSurrogate(c))
            {
                // The string has no unpaired surrogates
                if (CharUnicodeInfo.GetUnicodeCategory(normalizedString, i) != UnicodeCategory.NonSpacingMark)
                {
                    stringBuilder.Append(normalizedString, i, 2);
                }

                i++;
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                stringBuilder.Append(replaceDecomposableCharacters ? RemoveDiacritic(c) : c);
            }
        }

        return LinearNormalization.Normalize(stringBuilder.ToString(), NormalizationForm.FormC);
    }

    /// <summary>Removes the trailing occurrence of a specified string from the current string.</summary>
    public static string RemoveSuffix(this string str, string suffix)
    {
        return RemoveSuffix(str, suffix, StringComparison.Ordinal);
    }

    /// <summary>Removes the trailing occurrence of a specified string from the current string.</summary>
    public static string RemoveSuffix(this string str, string suffix, StringComparison stringComparison)
    {
        // Ordinal comparisons always match exactly suffix.Length characters
        if (stringComparison is StringComparison.Ordinal or StringComparison.OrdinalIgnoreCase)
            return str.EndsWith(suffix, stringComparison) ? str[..^suffix.Length] : str;

        // A linguistic comparison can match a number of characters that differs from suffix.Length,
        // so the length of the match is what must be removed.
        var (compareInfo, options) = GetCompareInfo(stringComparison);

        // A suffix made only of ignorable characters matches everywhere and stands for nothing,
        // so there is nothing to remove. IsSuffix would report the whole string as the match.
        if (compareInfo.Compare(suffix, "", options) is 0)
            return str;

        return compareInfo.IsSuffix(str, suffix, options, out var matchLength) ? str[..^matchLength] : str;
    }

    /// <summary>Removes the leading occurrence of a specified string from the current string.</summary>
    public static string RemovePrefix(this string str, string prefix)
    {
        return RemovePrefix(str, prefix, StringComparison.Ordinal);
    }

    /// <summary>Removes the leading occurrence of a specified string from the current string.</summary>
    public static string RemovePrefix(this string str, string prefix, StringComparison stringComparison)
    {
        // Ordinal comparisons always match exactly prefix.Length characters
        if (stringComparison is StringComparison.Ordinal or StringComparison.OrdinalIgnoreCase)
            return str.StartsWith(prefix, stringComparison) ? str[prefix.Length..] : str;

        // A linguistic comparison can match a number of characters that differs from prefix.Length,
        // so the length of the match is what must be removed.
        var (compareInfo, options) = GetCompareInfo(stringComparison);

        // A prefix made only of ignorable characters matches everywhere and stands for nothing,
        // so there is nothing to remove. IsPrefix would report the whole string as the match.
        if (compareInfo.Compare(prefix, "", options) is 0)
            return str;

        return compareInfo.IsPrefix(str, prefix, options, out var matchLength) ? str[matchLength..] : str;
    }

    private static (CompareInfo CompareInfo, CompareOptions Options) GetCompareInfo(StringComparison stringComparison)
    {
        return stringComparison switch
        {
            StringComparison.CurrentCulture => (CultureInfo.CurrentCulture.CompareInfo, CompareOptions.None),
            StringComparison.CurrentCultureIgnoreCase => (CultureInfo.CurrentCulture.CompareInfo, CompareOptions.IgnoreCase),
#pragma warning disable RS0030 // The banned invariant comparisons are mapped here, not chosen: the caller decides which comparison to use
            StringComparison.InvariantCulture => (CultureInfo.InvariantCulture.CompareInfo, CompareOptions.None),
            StringComparison.InvariantCultureIgnoreCase => (CultureInfo.InvariantCulture.CompareInfo, CompareOptions.IgnoreCase),
#pragma warning restore RS0030
            _ => throw new ArgumentException($"The string comparison type '{stringComparison}' is not supported.", nameof(stringComparison)),
        };
    }
}
