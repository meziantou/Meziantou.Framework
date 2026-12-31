using System.Buffers;

namespace Meziantou.Framework;

/// <summary>
/// Provides methods for generating URL-friendly slugs from text.
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Slug.Tests/SlugTests.cs" ref:region="Slug_Example" ref:dedent="true">
/// var slug = Slug.Create("This is a test!");
/// Assert.Equal("This-is-a-test", slug);
///
/// var lowerSlug = Slug.Create("Hello World", new SlugOptions { CasingTransformation = CasingTransformation.ToLowerCase });
/// Assert.Equal("hello-world", lowerSlug);
/// </code>
/// </example>
/// </summary>
public static class Slug
{
    /// <summary>The number of UTF-16 characters needed to encode any single rune.</summary>
    private const int MaxUtf16CharsPerRune = 2;

    /// <summary>Extra buffer room for the character that turns out not to fit and is removed again.</summary>
    private const int TruncationHeadroom = 8;

    /// <summary>The length, in characters, of the stack-allocated buffers that hold the slug. Longer slugs use a pooled buffer.</summary>
    private const int StackBufferLength = 256;

    /// <summary>The length, in characters, of the stack-allocated buffer used to measure one composed character.</summary>
    private const int CharacterBufferLength = 32;

    /// <summary>
    /// The room reserved for each character of the text to decompose. A few characters need more, such as U+1F82 which
    /// decomposes into 4 characters, so a text made of them may not fit.
    /// </summary>
    private const int DecompositionExpansionFactor = 3;

    /// <summary>The longest text decomposed into a pooled buffer, so that a huge text does not leave a huge array in the pool.</summary>
    private const int MaxPooledTextLength = 1024 * 1024;

    private const char CombiningDotAbove = '\u0307'; // U+0307 COMBINING DOT ABOVE

    // A Hangul syllable decomposes into a leading jamo, a vowel jamo and an optional trailing jamo. Those are
    // letters rather than marks, so the mark test alone does not recognize them as part of the same character.
    private const int HangulLeadingJamoFirst = 0x1100;
    private const int HangulLeadingJamoLast = 0x1112;
    private const int HangulVowelJamoFirst = 0x1161;
    private const int HangulVowelJamoLast = 0x1175;
    private const int HangulTrailingJamoFirst = 0x11A8;
    private const int HangulTrailingJamoLast = 0x11C2;

    /// <summary>Creates a slug from the specified text using default options.</summary>
    /// <param name="text">The text to convert to a slug.</param>
    /// <returns>A slug generated from the input text, or <see langword="null"/> if <paramref name="text"/> is <see langword="null"/>.</returns>
    /// <remarks>Text that is not well-formed Unicode is accepted: each ill-formed character is treated as <see cref="Rune.ReplacementChar"/>. In invariant globalization mode, where the normalizer accepts ill-formed text, such characters are left as they are.
    /// <para>The result is an empty string when no character of <paramref name="text"/> is allowed, which is the case for any text
    /// written outside the default <see cref="SlugOptions.AllowedRanges"/> - every Cyrillic, Greek, Arabic or CJK title, for
    /// instance. Callers that put the slug in a URL segment or a file path should handle that before using it.</para></remarks>
    [return: NotNullIfNotNull(parameterName: nameof(text))]
    public static string? Create(string? text)
    {
        return Create(text, options: null);
    }

    /// <summary>Creates a slug from the specified text using the specified options.</summary>
    /// <param name="text">The text to convert to a slug.</param>
    /// <param name="options">The options to use for slug generation, or <see langword="null"/> to use default options.</param>
    /// <returns>A slug generated from the input text, or <see langword="null"/> if <paramref name="text"/> is <see langword="null"/>.</returns>
    /// <remarks>Text that is not well-formed Unicode is accepted: each ill-formed character is treated as <see cref="Rune.ReplacementChar"/>. In invariant globalization mode, where the normalizer accepts ill-formed text, such characters are left as they are.
    /// <para>The result is an empty string when no character of <paramref name="text"/> is allowed, which is the case for any text
    /// written outside the default <see cref="SlugOptions.AllowedRanges"/> - every Cyrillic, Greek, Arabic or CJK title, for
    /// instance. Callers that put the slug in a URL segment or a file path should handle that before using it.</para></remarks>
    [return: NotNullIfNotNull(parameterName: nameof(text))]
    public static string? Create(string? text, SlugOptions? options)
    {
        if (text is null)
            return null;

        options ??= SlugOptions.Default;

        var separator = options.Separator;
        var maximumLength = options.MaximumLength > 0 ? options.MaximumLength : int.MaxValue;

        char[]? rentedArray = null;
        try
        {
            var decomposedText = Decompose(text, ref rentedArray);

            // AppendSlug writes a character before it can measure it, so the buffer briefly holds one character more
            // than the limit allows. Sizing for that avoids growing the buffer in the common case.
            var capacity = decomposedText.Length <= maximumLength ? decomposedText.Length : Math.Min(decomposedText.Length, maximumLength + TruncationHeadroom);
            var sb = capacity <= StackBufferLength ? new ValueStringBuilder(stackalloc char[StackBufferLength]) : new ValueStringBuilder(capacity);
            try
            {
                AppendSlug(ref sb, decomposedText, options, separator, maximumLength, out var trailingSeparatorStart);

                // Only a separator AppendSlug emitted is trimmed. A character that came from the input is content, even
                // when it matches the separator, so CanEndWithSeparator never deletes something the caller typed.
                if (!options.CanEndWithSeparator && separator.Length > 0 && trailingSeparatorStart >= 0)
                    sb.Length = trailingSeparatorStart;

                return Compose(sb.AsSpan());
            }
            finally
            {
                sb.Dispose();
            }
        }
        finally
        {
            if (rentedArray is not null)
                ArrayPool<char>.Shared.Return(rentedArray);
        }
    }

    /// <summary>Builds the slug into <paramref name="sb"/>, keeping the composed result within <paramref name="maximumLength"/>.</summary>
    /// <param name="trailingSeparatorStart">
    /// The offset of the separator this method emitted at the end of <paramref name="sb"/>, or -1 when the buffer does
    /// not end with one. A separator character that came from the input is content and never reported here.
    /// </param>
    /// <remarks>
    /// The buffer is decomposed while the returned slug is composed, and composing merges each combining mark back into
    /// the character it follows, so the two have different lengths. The limit applies to the composed slug, so the budget
    /// is spent in composed characters: each character is measured once it is complete, and dropped whole when it does
    /// not fit. That keeps the limit an upper bound on the result while still filling it, in a single pass over the text.
    /// </remarks>
    private static void AppendSlug(ref ValueStringBuilder sb, scoped ReadOnlySpan<char> text, SlugOptions options, string separator, int maximumLength, out int trailingSeparatorStart)
    {
        // Offset of the most recent separator this method emitted. It is not cleared when more characters are
        // appended, so that dropping a character below still leaves it describing the buffer correctly.
        var lastSeparatorStart = -1;
        var usesDefaultReplace = options.UsesDefaultReplace;
        Span<char> transformed = stackalloc char[MaxUtf16CharsPerRune];

        // Length of the composed slug built so far, and the character still being accumulated: it is only measured
        // once the next character starts, because a combining mark can still shorten it.
        var composedLength = 0;
        var characterStart = -1;
        var characterRuneCount = 0;
        var separatorLength = separator.Length == 0 ? 0 : Normalize(separator, NormalizationForm.FormC).Length;
        var previousRuneWasHangulJamo = false;

        // Without a filter, the marks at the start of the text are content: no character was removed before them
        var canStartWithCombiningMark = options.AllowedRanges.Count == 0;

        // In Turkish and Azerbaijani, the case of this letter depends on the marks that follow it
        var letterWithTurkicCasing = options.LetterWithTurkicCasing;
        var removedDotIndex = -1;
        var nextIndex = 0;

        foreach (var decomposedRune in text.EnumerateRunes())
        {
            var rune = decomposedRune;
            var index = nextIndex;
            nextIndex += rune.Utf16SequenceLength;

            // The lower case of the letter this dot belongs to has no combining dot
            if (index == removedDotIndex)
                continue;

            var isCombiningMark = IsCombiningMark(rune);

            // Everything that composes back into the character before it has to travel with it, so that the
            // maximum length only ever cuts between characters.
            var continuesCharacter = isCombiningMark || (previousRuneWasHangulJamo && IsHangulSyllableContinuation(rune));
            var appended = false;
            if (!continuesCharacter)
            {
                canStartWithCombiningMark = false;
            }

            if (options.IsAllowed(rune))
            {
                if (rune == letterWithTurkicCasing)
                {
                    var marks = text.Slice(nextIndex, GetCombiningMarksLength(text[nextIndex..]));
                    // U+0049 LATIN CAPITAL LETTER I
                    var dotOffset = rune.Value is 'I' ? IndexOfComposingDotAbove(marks) : -1;
                    if (dotOffset >= 0)
                    {
                        removedDotIndex = nextIndex + dotOffset;
                    }

                    // The culture only changes the letter without marks: U+00CE (LATIN CAPITAL LETTER I WITH CIRCUMFLEX) and
                    // U+00EE (LATIN SMALL LETTER I WITH CIRCUMFLEX) are the two cases of the same letter. This is the
                    // final case, which the transformation below does not change.
                    if (dotOffset >= 0 || ComposesWithCombiningMarks(text.Slice(index, 1 + marks.Length)))
                    {
                        // U+0049 LATIN CAPITAL LETTER I, U+0069 LATIN SMALL LETTER I
                        rune = new Rune(rune.Value is 'I' ? 'i' : 'I');
                    }
                }

                // Append the replacement atomically, so the maximum length can never split a
                // surrogate pair or a multi-character replacement.
                scoped ReadOnlySpan<char> replacement;
                if (usesDefaultReplace)
                {
                    // Replace allocates a string for every rune of the input. Its default implementation
                    // is just a casing transformation, so write the result straight into the buffer instead.
                    replacement = transformed[..options.Transform(rune).EncodeToUtf16(transformed)];
                }
                else
                {
                    replacement = options.Replace(rune);
                }

                if (!continuesCharacter)
                {
                    if (!TryEndCharacter(ref sb, characterStart, characterRuneCount, maximumLength, ref composedLength))
                        break;

                    characterStart = sb.Length;
                    characterRuneCount = 0;
                }
                else if (characterStart < 0 || characterStart == sb.Length)
                {
                    // Nothing was written for the current character, so this continuation has no base to attach to
                    // and would leave a floating accent or a bare jamo at the start of the slug or right after a
                    // separator. Drop it, the way a disallowed character's marks are dropped below.
                    if (!canStartWithCombiningMark)
                        continue;

                    characterStart = sb.Length;
                }

                replacement.CopyTo(sb.AppendSpan(replacement.Length));
                characterRuneCount++;
                appended = true;
            }
            else if (!isCombiningMark)
            {
                // A disallowed combining mark is dropped rather than emitting a separator, because it is part of
                // the character before it and not a word boundary.
                if (!TryEndCharacter(ref sb, characterStart, characterRuneCount, maximumLength, ref composedLength))
                    break;

                characterStart = -1;
                characterRuneCount = 0;

                // A slug never starts with a separator, and separators are never repeated.
                if (sb.Length == 0 || EndsWithEmittedSeparator(ref sb, lastSeparatorStart, separator))
                    continue;

                if (separatorLength > maximumLength - composedLength)
                    break;

                lastSeparatorStart = sb.Length;
                sb.Append(separator);
                composedLength += separatorLength;
            }

            previousRuneWasHangulJamo = appended && IsHangulJamo(rune);
        }

        TryEndCharacter(ref sb, characterStart, characterRuneCount, maximumLength, ref composedLength);
        trailingSeparatorStart = TrailingSeparatorStart(ref sb, lastSeparatorStart, separator);
    }

    private static bool IsCombiningMark(Rune rune)
    {
        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
    }

    /// <summary>Returns the length of the combining marks at the start of <paramref name="text"/>.</summary>
    private static int GetCombiningMarksLength(ReadOnlySpan<char> text)
    {
        var length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!IsCombiningMark(rune))
                break;

            length += rune.Utf16SequenceLength;
        }

        return length;
    }

    /// <summary>Determines whether the letter that starts <paramref name="character"/> and one of its marks compose into another letter.</summary>
    /// <param name="character">A letter and the marks that follow it, in normalization form D.</param>
    private static bool ComposesWithCombiningMarks(ReadOnlySpan<char> character)
    {
        if (character.Length is 1)
            return false;

        Span<char> buffer = stackalloc char[CharacterBufferLength];
        var composedLetter = character.TryNormalize(buffer, out _, NormalizationForm.FormC) ? buffer[0] : LinearNormalization.Normalize(character.ToString(), NormalizationForm.FormC)[0];
        return composedLetter != character[0];
    }

    /// <summary>
    /// Returns the offset of the U+0307 that belongs to the letter before <paramref name="marks"/>, or -1 when there is none.
    /// </summary>
    /// <param name="marks">The combining marks that follow the letter, in normalization form D.</param>
    private static int IndexOfComposingDotAbove(ReadOnlySpan<char> marks)
    {
        Span<char> reordered = stackalloc char[1 + MaxUtf16CharsPerRune];
        reordered[0] = CombiningDotAbove;

        var offset = 0;
        foreach (var rune in marks.EnumerateRunes())
        {
            if (rune.Value is CombiningDotAbove)
                return offset;

            // A mark placed elsewhere on the letter, such as a dot below, sorts before U+0307 and does not separate it
            // from the letter. The other ones do: they are not reordered when they follow U+0307.
            var length = rune.EncodeToUtf16(reordered[1..]);
            if (((ReadOnlySpan<char>)reordered[..(1 + length)]).IsNormalized(NormalizationForm.FormD))
                return -1;

            offset += length;
        }

        return -1;
    }

    /// <summary>Returns <paramref name="text"/> in normalization form D, substituting anything the normalizer rejects.</summary>
    /// <param name="rentedArray">The pooled array that holds the result, if any. The caller returns it to the pool.</param>
    private static ReadOnlySpan<char> Decompose(string text, ref char[]? rentedArray)
    {
        try
        {
            if (text.IsNormalized(NormalizationForm.FormD))
                return text;

            text = LinearNormalization.OrderLongMarkRuns(text);
            if (text.Length <= MaxPooledTextLength)
            {
                // Asking for the exact length first would decompose the text twice
                rentedArray = ArrayPool<char>.Shared.Rent(text.Length * DecompositionExpansionFactor);
                if (text.AsSpan().TryNormalize(rentedArray, out var charsWritten, NormalizationForm.FormD))
                    return rentedArray.AsSpan(0, charsWritten);
            }
        }
        catch (ArgumentException)
        {
            // The text is ill-formed: Normalize substitutes the characters the normalizer rejects
        }

        return Normalize(text, NormalizationForm.FormD);
    }

    /// <summary>Returns <paramref name="slug"/> in normalization form C, substituting anything the normalizer rejects.</summary>
    private static string Compose(ReadOnlySpan<char> slug)
    {
        try
        {
            if (slug.IsNormalized(NormalizationForm.FormC))
                return slug.ToString();

            // The marks of a long run are only in the wrong order when a custom Replace changed them
            if (slug.Length > StackBufferLength)
                return Normalize(slug.ToString(), NormalizationForm.FormC);

            Span<char> buffer = stackalloc char[StackBufferLength];
            if (slug.TryNormalize(buffer, out var charsWritten, NormalizationForm.FormC))
                return buffer[..charsWritten].ToString();
        }
        catch (ArgumentException)
        {
            // A custom Replace can return ill-formed text: Normalize substitutes the characters the normalizer rejects
        }

        return Normalize(slug.ToString(), NormalizationForm.FormC);
    }

    /// <summary>Normalizes <paramref name="text"/>, substituting anything the normalizer rejects.</summary>
    private static string Normalize(string text, NormalizationForm normalizationForm)
    {
        try
        {
            return LinearNormalization.Normalize(text, normalizationForm);
        }
        catch (ArgumentException)
        {
            // string.Normalize rejects text that is not well-formed UTF-16 - an unpaired surrogate, which a
            // caller produces by cutting a string in the middle of a surrogate pair - and the code points the
            // normalizer treats as ill-formed. Substituting them costs nothing on the well-formed path, which
            // never reaches this handler, and lets arbitrary user text through instead of throwing.
            return LinearNormalization.Normalize(ReplaceIllFormedCharacters(text), normalizationForm);
        }
    }

    /// <summary>Replaces every character the normalizer rejects with <see cref="Rune.ReplacementChar"/>.</summary>
    private static string ReplaceIllFormedCharacters(string text)
    {
        var sb = new StringBuilder(text.Length);
        Span<char> encoded = stackalloc char[MaxUtf16CharsPerRune];

        // EnumerateRunes already yields the replacement character for an unpaired surrogate, so only the
        // noncharacters have to be substituted here.
        foreach (var rune in text.EnumerateRunes())
        {
            var replacement = IsNoncharacter(rune) ? Rune.ReplacementChar : rune;
            sb.Append(encoded[..replacement.EncodeToUtf16(encoded)]);
        }

        return sb.ToString();
    }

    /// <summary>Determines whether the rune is one of the Unicode noncharacters, which never appear in well-formed text.</summary>
    private static bool IsNoncharacter(Rune rune)
    {
        return (rune.Value & 0xFFFE) == 0xFFFE || rune.Value is >= 0xFDD0 and <= 0xFDEF;
    }

    /// <summary>
    /// Charges the character accumulated since <paramref name="characterStart"/> to <paramref name="composedLength"/>,
    /// or removes it from <paramref name="sb"/> when it no longer fits.
    /// </summary>
    /// <returns><see langword="true"/> if the character fit; otherwise, <see langword="false"/>.</returns>
    private static bool TryEndCharacter(ref ValueStringBuilder sb, int characterStart, int characterRuneCount, int maximumLength, ref int composedLength)
    {
        if (characterStart < 0 || characterStart == sb.Length)
            return true;

        // A character made of a single rune has nothing to compose with, so its composed length is the length it
        // already occupies. Only the ones carrying combining marks or jamo are worth normalizing to measure.
        var length = sb.Length - characterStart;
        if (characterRuneCount > 1)
        {
            length = GetComposedLength(sb.AsSpan(characterStart, length));
        }

        if (length > maximumLength - composedLength)
        {
            sb.Length = characterStart;
            return false;
        }

        composedLength += length;
        return true;
    }

    /// <summary>Gets the length of <paramref name="character"/> in normalization form C.</summary>
    private static int GetComposedLength(ReadOnlySpan<char> character)
    {
        // GetNormalizedLength is not usable here: it only returns an estimate when .NET uses NLS instead of ICU
        Span<char> buffer = stackalloc char[CharacterBufferLength];
        if (character.Length <= CharacterBufferLength && character.TryNormalize(buffer, out var charsWritten, NormalizationForm.FormC))
            return charsWritten;

        return LinearNormalization.Normalize(character.ToString(), NormalizationForm.FormC).Length;
    }

    /// <summary>Determines whether the rune is one of the Hangul jamo a syllable decomposes into.</summary>
    private static bool IsHangulJamo(Rune rune)
    {
        return rune.Value is (>= HangulLeadingJamoFirst and <= HangulLeadingJamoLast)
            or (>= HangulVowelJamoFirst and <= HangulVowelJamoLast)
            or (>= HangulTrailingJamoFirst and <= HangulTrailingJamoLast);
    }

    /// <summary>Determines whether the rune continues the Hangul syllable started by the jamo before it.</summary>
    private static bool IsHangulSyllableContinuation(Rune rune)
    {
        return rune.Value is (>= HangulVowelJamoFirst and <= HangulVowelJamoLast)
            or (>= HangulTrailingJamoFirst and <= HangulTrailingJamoLast);
    }

    /// <summary>Determines whether <paramref name="sb"/> ends with the separator emitted at <paramref name="lastSeparatorStart"/>.</summary>
    private static bool EndsWithEmittedSeparator(ref ValueStringBuilder sb, int lastSeparatorStart, string separator)
    {
        return lastSeparatorStart >= 0 && lastSeparatorStart + separator.Length == sb.Length;
    }

    /// <summary>Returns the offset of the emitted separator at the end of <paramref name="sb"/>, or -1 when there is none.</summary>
    private static int TrailingSeparatorStart(ref ValueStringBuilder sb, int lastSeparatorStart, string separator)
    {
        return EndsWithEmittedSeparator(ref sb, lastSeparatorStart, separator) ? lastSeparatorStart : -1;
    }

}
