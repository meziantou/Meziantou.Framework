using System.Buffers;
using System.Globalization;
using System.Text;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Unicode;

/// <summary>
/// The automatic hyphenation opportunities of the words of a text (https://drafts.csswg.org/css-text-4/#hyphenation), found
/// with the dictionaries of <c>Meziantou.Framework.Unicode.Hyphenation</c> and the limits of Chrome (<c>third_party/blink/renderer/platform/text/hyphenation.cc</c>):
/// the punctuation around a word, the limits of <c>hyphenate-limit-chars: auto</c> (5 characters in the word, 2 before and
/// 2 after the hyphen), and the capitalized words, which are not hyphenated in English.
/// </summary>
internal static class HyphenationOpportunities
{
    // https://drafts.csswg.org/css-text-4/#propdef-hyphenate-limit-chars: the values of auto (Chrome's hyphenation.h)
    private const int DefaultMinWordLength = 5;
    private const int DefaultMinPrefixLength = 2;
    private const int DefaultMinSuffixLength = 2;

    // The longest word that Chrome hyphenates, in UTF-16 code units: MAX_HYPHENATED_SIZE minus the two word boundaries (hyphenator_aosp.h)
    private const int MaxWordLength = 62;

    /// <summary>The dictionaries of the package, in a registry of the library: the one of the application is not modified.</summary>
    private static readonly HyphenatorRegistry BundledDictionaries = CreateBundledDictionaries();

    /// <summary>
    /// Returns the hyphenator of a language: the one that the application registered in <see cref="HyphenatorRegistry.Default"/>, or the
    /// bundled dictionary. It is null when the language is unknown or has no hyphenator.
    /// </summary>
    public static Hyphenator? GetHyphenator(string? language) => HyphenatorRegistry.Default.Get(language) ?? BundledDictionaries.Get(language);

    private static HyphenatorRegistry CreateBundledDictionaries()
    {
        var registry = new HyphenatorRegistry();
        HyphenationDictionaries.Register(registry);
        return registry;
    }

    /// <summary>
    /// Finds the automatic hyphenation opportunities of a word, as Chrome does (<c>Hyphenation::HyphenLocations</c>): sets
    /// <c>opportunities[i]</c> when the word may be hyphenated before <c>text[i]</c>, and returns whether there is one. The text
    /// is the content between two soft wrap opportunities: the leading spaces, opening punctuation and quotes and the trailing
    /// spaces, punctuation and controls are not part of the word.
    /// </summary>
    /// <param name="minWordLength">The minimum number of characters of the word, 0 for auto (<c>hyphenate-limit-chars</c>).</param>
    /// <param name="minPrefixLength">The minimum number of characters before the hyphen, 0 for auto.</param>
    /// <param name="minSuffixLength">The minimum number of characters after the hyphen, 0 for auto (the value before the hyphen when it is set).</param>
    public static bool FindOpportunities(this Hyphenator hyphenator, ReadOnlySpan<char> text, int minWordLength, int minPrefixLength, int minSuffixLength, Span<bool> opportunities)
    {
        // Hyphenation::SetLimits
        var prefix = minPrefixLength > 0 ? minPrefixLength : DefaultMinPrefixLength;
        var suffix = minSuffixLength > 0 ? minSuffixLength : minPrefixLength > 0 ? minPrefixLength : DefaultMinSuffixLength;
        var wordLength = Math.Max(minWordLength > 0 ? minWordLength : DefaultMinWordLength, prefix + suffix);

        // HyphenationMinikin::WordToHyphenate
        var start = 0;
        while (start < text.Length && Rune.DecodeFromUtf16(text[start..], out var rune, out var length) == OperationStatus.Done && IsLeadingCharacter(rune.Value))
        {
            start += length;
        }

        var end = text.Length;
        while (end > start && Rune.DecodeLastFromUtf16(text[start..end], out var rune, out var length) == OperationStatus.Done && IsTrailingCharacter(rune.Value))
        {
            end -= length;
        }

        // Hyphenation::ShouldHyphenateWord
        var word = text[start..end];
        if (word.Length < wordLength || word.Length > MaxWordLength)
            return false;

        if (!hyphenator.HyphenatesCapitalizedWords && Rune.DecodeFromUtf16(word, out var first, out _) == OperationStatus.Done && UnicodeProperties.GetGeneralCategory(first.Value) == UnicodeCategory.UppercaseLetter)
            return false;

        Span<int> positions = stackalloc int[MaxWordLength];
        var found = false;
        foreach (var position in positions[..hyphenator.Hyphenate(word, positions)])
        {
            if (position >= prefix && position <= word.Length - suffix)
            {
                opportunities[start + position] = true;
                found = true;
            }
        }

        return found;

        // Character::TreatAsSpace, and the opening punctuation and the quotes (Line_Break OP and QU)
        static bool IsLeadingCharacter(int codePoint) => codePoint is ' ' or '\t' or '\n' or 0xA0 || CharacterProperties.GetLineBreakClass(codePoint) is LineBreakClass.OP or LineBreakClass.QU;

        // The space separators, the punctuation and the controls
        static bool IsTrailingCharacter(int codePoint) => UnicodeProperties.GetGeneralCategory(codePoint) is UnicodeCategory.SpaceSeparator or UnicodeCategory.Control
            or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
            or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
    }
}
