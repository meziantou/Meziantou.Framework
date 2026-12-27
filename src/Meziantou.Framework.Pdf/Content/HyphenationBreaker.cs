using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The hyphenation of the word that does not fit at the end of a line, shared by the text boxes of the content builder
/// (<see cref="PdfTextWrapper"/>) and the paragraphs of the flow documents: the word is the first run of letters and
/// combining marks of the text, and it is broken at the last position of the hyphenator where the line, ended by a
/// hyphen, fits.
/// </summary>
internal static class HyphenationBreaker
{
    /// <summary>Gets whether a character is part of a word that can be hyphenated: a letter or a combining mark.</summary>
    public static bool IsWordCharacter(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.UppercaseLetter or
        UnicodeCategory.LowercaseLetter or
        UnicodeCategory.TitlecaseLetter or
        UnicodeCategory.ModifierLetter or
        UnicodeCategory.OtherLetter or
        UnicodeCategory.NonSpacingMark or
        UnicodeCategory.SpacingCombiningMark;

    /// <summary>Gets whether the character at an index of a text is part of a word.</summary>
    public static bool IsWordCharacterAt(string text, int index) => Rune.TryGetRuneAt(text, index, out var rune) && IsWordCharacter(rune);

    /// <summary>Finds the first word of a part of a text: an empty range at the end of the part when it has no letter.</summary>
    public static (int Start, int End) FindWord(string text, int start, int end)
    {
        var wordStart = start;
        while (wordStart < end && !IsWordCharacterAt(text, wordStart))
        {
            wordStart++;
        }

        var wordEnd = wordStart;
        while (wordEnd < end && IsWordCharacterAt(text, wordEnd))
        {
            wordEnd += char.IsHighSurrogate(text[wordEnd]) && wordEnd + 1 < end ? 2 : 1;
        }

        return (wordStart, wordEnd);
    }

    /// <summary>
    /// Finds the last position of a word where the line can end with a hyphen: after <paramref name="lineStart"/>, and
    /// accepted by a function, which measures the line from its start to the position, with the hyphen.
    /// </summary>
    /// <exception cref="InvalidOperationException">The hyphenator returned an invalid number of positions.</exception>
    public static bool TryFindBreak<TState>(IPdfHyphenator hyphenator, string text, int wordStart, int wordEnd, int lineStart, ref int[] positions, TState state, Func<TState, int, bool> fits, out int hyphenIndex)
    {
        var count = Hyphenate(hyphenator, text.AsSpan(wordStart, wordEnd - wordStart), ref positions);
        return TryFindBreak(text, positions.AsSpan(0, count), wordStart, wordEnd, lineStart, state, fits, out hyphenIndex);
    }

    /// <summary>Gets the positions of a word before which a hyphen can be inserted, in an array reused for the next words.</summary>
    /// <returns>The number of positions, at the start of <paramref name="positions"/>.</returns>
    /// <exception cref="InvalidOperationException">The hyphenator returned an invalid number of positions.</exception>
    public static int Hyphenate(IPdfHyphenator hyphenator, ReadOnlySpan<char> word, ref int[] positions)
    {
        if (word.Length < 2)
            return 0;

        if (positions.Length < word.Length)
        {
            positions = new int[word.Length];
        }

        var buffer = positions.AsSpan(0, word.Length);
        buffer.Clear();
        var count = hyphenator.Hyphenate(word, buffer);
        if (count < 0 || count > buffer.Length)
            throw new InvalidOperationException("The hyphenator returned an invalid number of positions");

        return count;
    }

    /// <summary>
    /// Finds the last position of the hyphenation of a word where the line can end with a hyphen: after
    /// <paramref name="lineStart"/>, and accepted by a function, which measures the line from its start to the position,
    /// with the hyphen.
    /// </summary>
    public static bool TryFindBreak<TState>(string text, ReadOnlySpan<int> positions, int wordStart, int wordEnd, int lineStart, TState state, Func<TState, int, bool> fits, out int hyphenIndex)
    {
        hyphenIndex = -1;
        for (var i = positions.Length - 1; i >= 0; i--)
        {
            var position = positions[i];
            if (position <= 0 || position >= wordEnd - wordStart)
                continue;

            var candidate = wordStart + position;
            if (candidate <= lineStart)
                continue;

            // The two halves of a surrogate pair are one character
            if (char.IsLowSurrogate(text[candidate]) && char.IsHighSurrogate(text[candidate - 1]))
                continue;

            if (fits(state, candidate))
            {
                hyphenIndex = candidate;
                return true;
            }
        }

        return false;
    }
}
