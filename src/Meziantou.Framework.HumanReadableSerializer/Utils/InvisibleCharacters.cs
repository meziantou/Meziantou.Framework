using System.Buffers;

namespace Meziantou.Framework.HumanReadable.Utils;

/// <summary>Finds the characters that are displayed as nothing, or as a regular space.</summary>
internal static class InvisibleCharacters
{
    private const int BlackFlag = 0x1F3F4;
    private const int CancelTag = 0xE007F;
    private const int CombiningEnclosingKeycap = 0x20E3;

    // The characters whose presentation (text or emoji) can be chosen by U+FE0E or U+FE0F, as pairs of first and last code points.
    // The digits, '#' and '*' are not included: they are part of an emoji only when a keycap follows the selector.
    // https://www.unicode.org/Public/UCD/latest/ucd/emoji/emoji-variation-sequences.txt
    private static ReadOnlySpan<int> EmojiPresentationBases =>
    [
        0x00A9, 0x00A9, 0x00AE, 0x00AE, 0x203C, 0x203C, 0x2049, 0x2049, 0x2122, 0x2122, 0x2139, 0x2139,
        0x2194, 0x2199, 0x21A9, 0x21AA, 0x231A, 0x231B, 0x2328, 0x2328, 0x23CF, 0x23CF, 0x23E9, 0x23F3,
        0x23F8, 0x23FA, 0x24C2, 0x24C2, 0x25AA, 0x25AB, 0x25B6, 0x25B6, 0x25C0, 0x25C0, 0x25FB, 0x25FE,
        0x2600, 0x2604, 0x260E, 0x260E, 0x2611, 0x2611, 0x2614, 0x2615, 0x2618, 0x2618, 0x261D, 0x261D,
        0x2620, 0x2620, 0x2622, 0x2623, 0x2626, 0x2626, 0x262A, 0x262A, 0x262E, 0x262F, 0x2638, 0x263A,
        0x2640, 0x2640, 0x2642, 0x2642, 0x2648, 0x2653, 0x265F, 0x2660, 0x2663, 0x2663, 0x2665, 0x2666,
        0x2668, 0x2668, 0x267B, 0x267B, 0x267E, 0x267F, 0x2692, 0x2697, 0x2699, 0x2699, 0x269B, 0x269C,
        0x26A0, 0x26A1, 0x26A7, 0x26A7, 0x26AA, 0x26AB, 0x26B0, 0x26B1, 0x26BD, 0x26BE, 0x26C4, 0x26C5,
        0x26C8, 0x26C8, 0x26CE, 0x26CF, 0x26D1, 0x26D1, 0x26D3, 0x26D4, 0x26E9, 0x26EA, 0x26F0, 0x26F5,
        0x26F7, 0x26FA, 0x26FD, 0x26FD, 0x2702, 0x2702, 0x2705, 0x2705, 0x2708, 0x270D, 0x270F, 0x270F,
        0x2712, 0x2712, 0x2714, 0x2714, 0x2716, 0x2716, 0x271D, 0x271D, 0x2721, 0x2721, 0x2728, 0x2728,
        0x2733, 0x2734, 0x2744, 0x2744, 0x2747, 0x2747, 0x274C, 0x274C, 0x274E, 0x274E, 0x2753, 0x2755,
        0x2757, 0x2757, 0x2763, 0x2764, 0x2795, 0x2797, 0x27A1, 0x27A1, 0x27B0, 0x27B0, 0x27BF, 0x27BF,
        0x2934, 0x2935, 0x2B05, 0x2B07, 0x2B1B, 0x2B1C, 0x2B50, 0x2B50, 0x2B55, 0x2B55, 0x3030, 0x3030,
        0x303D, 0x303D, 0x3297, 0x3297, 0x3299, 0x3299, 0x1F004, 0x1F004, 0x1F170, 0x1F171, 0x1F17E, 0x1F17F,
        0x1F202, 0x1F202, 0x1F21A, 0x1F21A, 0x1F22F, 0x1F22F, 0x1F237, 0x1F237, 0x1F30D, 0x1F30F, 0x1F315, 0x1F315,
        0x1F31C, 0x1F31C, 0x1F321, 0x1F321, 0x1F324, 0x1F32C, 0x1F336, 0x1F336, 0x1F378, 0x1F378, 0x1F37D, 0x1F37D,
        0x1F393, 0x1F393, 0x1F396, 0x1F397, 0x1F399, 0x1F39B, 0x1F39E, 0x1F39F, 0x1F3A7, 0x1F3A7, 0x1F3AC, 0x1F3AE,
        0x1F3C2, 0x1F3C2, 0x1F3C4, 0x1F3C4, 0x1F3C6, 0x1F3C6, 0x1F3CA, 0x1F3CE, 0x1F3D4, 0x1F3E0, 0x1F3ED, 0x1F3ED,
        0x1F3F3, 0x1F3F3, 0x1F3F5, 0x1F3F5, 0x1F3F7, 0x1F3F7, 0x1F408, 0x1F408, 0x1F415, 0x1F415, 0x1F41F, 0x1F41F,
        0x1F426, 0x1F426, 0x1F43F, 0x1F43F, 0x1F441, 0x1F442, 0x1F446, 0x1F449, 0x1F44D, 0x1F44E, 0x1F453, 0x1F453,
        0x1F46A, 0x1F46A, 0x1F47D, 0x1F47D, 0x1F4A3, 0x1F4A3, 0x1F4B0, 0x1F4B0, 0x1F4B3, 0x1F4B3, 0x1F4BB, 0x1F4BB,
        0x1F4BF, 0x1F4BF, 0x1F4CB, 0x1F4CB, 0x1F4DA, 0x1F4DA, 0x1F4DF, 0x1F4DF, 0x1F4E4, 0x1F4E6, 0x1F4EA, 0x1F4ED,
        0x1F4F7, 0x1F4F7, 0x1F4F9, 0x1F4FB, 0x1F4FD, 0x1F4FD, 0x1F508, 0x1F508, 0x1F50D, 0x1F50D, 0x1F512, 0x1F513,
        0x1F549, 0x1F54A, 0x1F550, 0x1F567, 0x1F56F, 0x1F570, 0x1F573, 0x1F579, 0x1F587, 0x1F587, 0x1F58A, 0x1F58D,
        0x1F590, 0x1F590, 0x1F5A5, 0x1F5A5, 0x1F5A8, 0x1F5A8, 0x1F5B1, 0x1F5B2, 0x1F5BC, 0x1F5BC, 0x1F5C2, 0x1F5C4,
        0x1F5D1, 0x1F5D3, 0x1F5DC, 0x1F5DE, 0x1F5E1, 0x1F5E1, 0x1F5E3, 0x1F5E3, 0x1F5E8, 0x1F5E8, 0x1F5EF, 0x1F5EF,
        0x1F5F3, 0x1F5F3, 0x1F5FA, 0x1F5FA, 0x1F610, 0x1F610, 0x1F687, 0x1F687, 0x1F68D, 0x1F68D, 0x1F691, 0x1F691,
        0x1F694, 0x1F694, 0x1F698, 0x1F698, 0x1F6AD, 0x1F6AD, 0x1F6B2, 0x1F6B2, 0x1F6B9, 0x1F6BA, 0x1F6BC, 0x1F6BC,
        0x1F6CB, 0x1F6CB, 0x1F6CD, 0x1F6CF, 0x1F6E0, 0x1F6E5, 0x1F6E9, 0x1F6E9, 0x1F6F0, 0x1F6F0, 0x1F6F3, 0x1F6F3,
    ];

    /// <summary>Indicates whether a character is a space other than U+0020, or a character without a glyph.</summary>
    public static bool IsInvisible(Rune value)
    {
        return Rune.IsWhiteSpace(value)
            || Rune.GetUnicodeCategory(value) is UnicodeCategory.Control or UnicodeCategory.Format
            || IsDefaultIgnorable(value.Value)
            || value.Value is 0x2800; // Blank Braille pattern
    }

    // The characters of the Default_Ignorable_Code_Point property that are not in the category Format, some of them not assigned
    // https://www.unicode.org/Public/UCD/latest/ucd/DerivedCoreProperties.txt
    private static bool IsDefaultIgnorable(int value)
    {
        return value is 0x034F // Combining grapheme joiner
            or 0x115F or 0x1160 or 0x3164 or 0xFFA0 // Hangul fillers
            or 0x17B4 or 0x17B5 // Khmer inherent vowels
            or (>= 0x180B and <= 0x180F) // Mongolian variation selectors and vowel separator
            or 0x2065
            or (>= 0xFE00 and <= 0xFE0F) // Variation selectors
            or (>= 0xFFF0 and <= 0xFFF8)
            or (>= 0xE0000 and <= 0xE0FFF); // Tags and variation selectors supplement
    }

    /// <summary>Indicates whether the variation selector at <paramref name="index"/> chooses the presentation of an emoji.</summary>
    public static bool IsEmojiVariationSelector(ReadOnlySpan<char> value, int index)
    {
        if (value[index] is not ('\uFE0E' or '\uFE0F') || Rune.DecodeLastFromUtf16(value[..index], out var previous, out _) is not OperationStatus.Done)
            return false;

        if (previous.Value is (>= '0' and <= '9') or '#' or '*')
            return index + 1 < value.Length && value[index + 1] is (char)CombiningEnclosingKeycap;

        var bases = EmojiPresentationBases;
        for (var i = 0; i < bases.Length; i += 2)
        {
            if (previous.Value < bases[i])
                return false;

            if (previous.Value <= bases[i + 1])
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the length of the tag characters at the start of <paramref name="value"/> when they make the flag of a subdivision (e.g. Scotland)
    /// with the black flag that ends <paramref name="previousText"/>, or 0. Any other sequence of tags is displayed as a black flag at best.
    /// </summary>
    /// <remarks>The tags spell a region, two letters or three digits, then the code of its subdivision, one to four letters or digits.</remarks>
    public static int GetSubdivisionFlagTagsLength(ReadOnlySpan<char> previousText, ReadOnlySpan<char> value)
    {
        if (Rune.DecodeLastFromUtf16(previousText, out var previous, out _) is not OperationStatus.Done || previous.Value is not BlackFlag)
            return 0;

        Span<char> tags = stackalloc char[7];
        var count = 0;
        var length = 0;
        while (Rune.DecodeFromUtf16(value[length..], out var rune, out var charsConsumed) is OperationStatus.Done)
        {
            length += charsConsumed;
            if (rune.Value is CancelTag)
                return IsSubdivision(tags[..count]) ? length : 0;

            var tag = (char)(rune.Value - 0xE0000);
            if (rune.Value is < 0xE0020 or > 0xE007E || !(char.IsAsciiDigit(tag) || char.IsAsciiLetterLower(tag)) || count == tags.Length)
                return 0;

            tags[count++] = tag;
        }

        return 0;

        static bool IsSubdivision(ReadOnlySpan<char> tags)
        {
            if (tags.Length < 3)
                return false;

            var regionLength = char.IsAsciiLetterLower(tags[0]) && char.IsAsciiLetterLower(tags[1]) ? 2 : 3;
            if (regionLength is 3 && !(char.IsAsciiDigit(tags[0]) && char.IsAsciiDigit(tags[1]) && char.IsAsciiDigit(tags[2])))
                return false;

            return tags.Length - regionLength is >= 1 and <= 4;
        }
    }
}
