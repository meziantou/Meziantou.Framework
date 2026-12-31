using System.Globalization;
using System.Text;

namespace Meziantou.Framework.SlugFuzz;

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

        // The marks at the start of the text are a character of their own when there is no filter
        var isLeadingMark = options.AllowedRanges.Count == 0;

        var runes = Normalize(text, NormalizationForm.FormD).EnumerateRunes().ToList();
        for (var i = 0; i < runes.Count; i++)
        {
            var rune = runes[i];
            var isMark = IsMark(rune);
            var isContinuation = isMark || (previousRuneWasJamo && IsVowelOrTrailingJamo(rune));
            isLeadingMark &= isMark;
            var isAllowed = options.IsAllowed(rune);
            if (isAllowed && HasTurkicCasing(options, rune))
            {
                rune = GetTurkicLetter(options, runes, i);
            }

            if (isAllowed && isContinuation)
            {
                if (isLeadingMark)
                {
                    character ??= new StringBuilder();
                }
                else if (character is null or { Length: 0 })
                {
                    // A mark without a base character is dropped
                    continue;
                }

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

    private static bool HasTurkicCasing(SlugOptions options, Rune rune) => (options.CasingTransformation, rune.Value) switch
    {
        (CasingTransformation.ToLowerCase, 'I') => options.Culture is not null && "I".ToLower(options.Culture) is "\u0131",
        (CasingTransformation.ToUpperCase, 'i') => options.Culture is not null && "i".ToUpper(options.Culture) is "\u0130",
        _ => false,
    };

    /// <summary>Returns the base character of the letter that <see cref="string.ToLower(CultureInfo)"/> or <see cref="string.ToUpper(CultureInfo)"/> gives for the composed letter.</summary>
    private static Rune GetTurkicLetter(SlugOptions options, List<Rune> runes, int index)
    {
        var letter = runes[index];
        if (letter.Value is 'I' && TryRemoveDot(runes, index + 1))
            return new Rune('i');

        var composedLetter = Normalize(letter + string.Concat(runes.Skip(index + 1).TakeWhile(IsMark)), NormalizationForm.FormC).EnumerateRunes().First();
        if (composedLetter == letter)
            return letter;

        var transformed = letter.Value is 'I' ? Rune.ToLower(composedLetter, options.Culture!) : Rune.ToUpper(composedLetter, options.Culture!);
        return Normalize(transformed.ToString(), NormalizationForm.FormD).EnumerateRunes().First();
    }

    /// <summary>Removes the dot of the letter U+0130 from the marks at <paramref name="start"/>, when they are the ones of this letter.</summary>
    private static bool TryRemoveDot(List<Rune> runes, int start)
    {
        var marks = runes.Skip(start).TakeWhile(IsMark).ToList();
        var dotIndex = marks.IndexOf(new Rune('\u0307'));
        if (dotIndex < 0)
            return false;

        // The dot belongs to the letter when the text is equivalent to U+0130 followed by the other marks
        var otherMarks = string.Concat(marks.Where((_, index) => index != dotIndex));
        if (Normalize("\u0130" + otherMarks, NormalizationForm.FormD) != "I" + string.Concat(marks))
            return false;

        runes.RemoveAt(start + dotIndex);
        return true;
    }

    private static bool IsMark(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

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
