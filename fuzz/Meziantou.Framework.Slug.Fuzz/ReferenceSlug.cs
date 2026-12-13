using System.Globalization;
using System.Text;

namespace Meziantou.Framework.SlugFuzz;

#pragma warning disable MFGS0001 // The library normalizes with the same API, so the comparison does not depend on ICU

/// <summary>
/// A reference implementation of <see cref="Slug.Create(string?, SlugOptions?)"/> that only uses strings: it splits the
/// decomposed text into characters, and keeps the ones whose composed form fits in the maximum length.
/// </summary>
internal static class ReferenceSlug
{
    public static string Create(string text, SlugOptions options)
    {
        var maximumLength = options.MaximumLength > 0 ? options.MaximumLength : int.MaxValue;
        var separator = options.Separator;
        var separatorLength = Normalize(separator, NormalizationForm.FormC).Length;

        var result = new StringBuilder();
        var composedLength = 0;
        var separatorStart = -1;

        // The character being read: null when it is not allowed, so its combining marks are dropped
        StringBuilder? character = null;
        var previousRuneWasJamo = false;

        foreach (var rune in Normalize(text, NormalizationForm.FormD).EnumerateRunes())
        {
            var isMark = Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
            var isContinuation = isMark || (previousRuneWasJamo && IsVowelOrTrailingJamo(rune));
            var isAllowed = options.IsAllowed(rune);

            if (isAllowed && isContinuation)
            {
                // A mark without a base character is dropped
                if (character is null or { Length: 0 })
                    continue;

                character.Append(options.Replace(rune));
            }
            else if (isAllowed)
            {
                if (!TryEndCharacter())
                    return End();

                character = new StringBuilder(options.Replace(rune));
            }
            else if (!isMark)
            {
                if (!TryEndCharacter())
                    return End();

                if (result.Length > 0 && !EndsWithSeparator())
                {
                    if (separatorLength > maximumLength - composedLength)
                        return End();

                    separatorStart = result.Length;
                    result.Append(separator);
                    composedLength += separatorLength;
                }
            }

            previousRuneWasJamo = isAllowed && (rune.Value is >= 0x1100 and <= 0x1112 || IsVowelOrTrailingJamo(rune));
        }

        TryEndCharacter();
        return End();

        bool TryEndCharacter()
        {
            var value = character?.ToString() ?? "";
            character = null;

            var length = value.Normalize(NormalizationForm.FormC).Length;
            if (length > maximumLength - composedLength)
                return false;

            result.Append(value);
            composedLength += length;
            return true;
        }

        bool EndsWithSeparator() => separatorStart >= 0 && separatorStart + separator.Length == result.Length;

        string End()
        {
            if (!options.CanEndWithSeparator && EndsWithSeparator())
            {
                result.Length = separatorStart;
            }

            return Normalize(result.ToString(), NormalizationForm.FormC);
        }
    }

    private static string Normalize(string text, NormalizationForm form)
    {
        try
        {
            return text.Normalize(form);
        }
        catch (ArgumentException)
        {
            return string.Concat(text.EnumerateRunes().Select(rune => (IsNoncharacter(rune) ? Rune.ReplacementChar : rune).ToString())).Normalize(form);
        }
    }

    private static bool IsVowelOrTrailingJamo(Rune rune) => rune.Value is (>= 0x1161 and <= 0x1175) or (>= 0x11A8 and <= 0x11C2);

    private static bool IsNoncharacter(Rune rune) => (rune.Value & 0xFFFE) == 0xFFFE || rune.Value is >= 0xFDD0 and <= 0xFDEF;
}
