using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Tests.Css;

/// <summary>
/// The counter styles (https://drafts.csswg.org/css-counter-styles-3/): the predefined styles, the @counter-style rules and the
/// symbols() function, in the markers of the list items and in the counter() and counters() functions.
/// </summary>
public sealed partial class CounterStyleTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private Document Parse(string html, bool scripting = false) => _contexts.Create(new BrowsingContextOptions { ScriptingEnabled = scripting, Viewport = new ViewportOptions { Width = 800, Height = 600 } }).Navigate(_ => "<!DOCTYPE html>" + html);

    [GeneratedRegex("""^\s*generated-text "(?<text>.*)"$""", RegexOptions.Multiline | RegexOptions.ExplicitCapture)]
    private static partial Regex TextRegex();

    /// <summary>The generated texts of the box tree of the document (the markers and the generated content), separated by a vertical bar.</summary>
    private static string Texts(Document document) => string.Join('|', TextRegex().Matches(BoxTree.Build(document).Dump()).Select(match => match.Groups["text"].Value));

    private string Texts(string html) => Texts(Parse(html));

    /// <summary>The representation of a counter value in a predefined counter style, as code points in hexadecimal (ASCII characters as is).</summary>
    private static string Generate(string style, long value, WritingMode writingMode = WritingMode.HorizontalTb, Direction direction = Direction.Ltr)
    {
        var representation = CounterStyle.Predefined[style].Generate(value, writingMode, direction);
        if (representation is null)
            return "(fallback)";

        return ToCodePoints(representation);
    }

    private static string ToCodePoints(string text)
    {
        return string.Join(' ', text.EnumerateRunes().Select(rune => rune.IsAscii && rune.Value > ' ' ? rune.ToString() : rune.Value.ToString("X4", CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("decimal", 0, "0")]
    [InlineData("decimal", -12, "- 1 2")]
    [InlineData("decimal-leading-zero", 7, "0 7")]
    [InlineData("decimal-leading-zero", -7, "- 7")]
    [InlineData("decimal-leading-zero", 123, "1 2 3")]
    [InlineData("lower-roman", 3999, "m m m c m x c i x")]
    [InlineData("lower-roman", 4000, "(fallback)")]
    [InlineData("lower-roman", 0, "(fallback)")]
    [InlineData("upper-roman", 14, "X I V")]
    [InlineData("lower-alpha", 27, "a a")]
    [InlineData("upper-latin", 52, "A Z")]
    [InlineData("lower-alpha", 0, "(fallback)")]
    [InlineData("lower-greek", 25, "03B1 03B1")]
    [InlineData("arabic-indic", 10, "0661 0660")]
    [InlineData("persian", 42, "06F4 06F2")]
    [InlineData("devanagari", -3, "- 0969")]
    [InlineData("khmer", 5, "17E5")]
    [InlineData("cjk-decimal", 105, "4E00 3007 4E94")]
    [InlineData("cjk-decimal", -1, "(fallback)")]
    [InlineData("armenian", 1984, "054C 054B 0541 0534")]
    [InlineData("lower-armenian", 15, "056A 0565")]
    [InlineData("upper-armenian", 10000, "(fallback)")]
    [InlineData("georgian", 19999, "10F5 10F0 10E8 10DF 10D7")]
    [InlineData("hebrew", 16, "05D8 05D6")]
    [InlineData("hebrew", 1001, "05D0 05F3 05D0")]
    [InlineData("hebrew", 11000, "05D9 05D0 05F3")]
    [InlineData("hebrew", 1000000, "(fallback)")]
    [InlineData("hiragana", 49, "3042 3042")]
    [InlineData("katakana-iroha", 1, "30A4")]
    [InlineData("cjk-earthly-branch", 12, "4EA5")]
    [InlineData("cjk-earthly-branch", 13, "(fallback)")]
    [InlineData("cjk-heavenly-stem", 1, "7532")]
    [InlineData("disc", 5, "2022")]
    [InlineData("circle", -5, "25E6")]
    [InlineData("square", 0, "25AA")]
    public void PredefinedStyles(string style, long value, string expected) => Assert.Equal(expected, Generate(style, value));

    [Theory]

    // The Chinese styles: one zero for the zeros between two digits, no zero at the end of a group
    [InlineData("simp-chinese", 0, "96F6")]
    [InlineData("simp-chinese", 10, "5341")]
    [InlineData("simp-chinese", 11, "5341 4E00")]
    [InlineData("simp-chinese", 110, "4E00 767E 4E00 5341")]
    [InlineData("simp-chinese", 1001, "4E00 5343 96F6 4E00")]
    [InlineData("simp-chinese", 10010, "4E00 4E07 96F6 5341")]
    [InlineData("simp-chinese", 11000, "4E00 4E07 4E00 5343")]
    [InlineData("simp-chinese", -3, "8D1F 4E09")]
    [InlineData("simp-chinese-formal", 10, "58F9 62FE")]
    [InlineData("trad-chinese", 100000001, "4E00 5104 96F6 4E00")]
    [InlineData("trad-chinese-formal", -20, "8CA0 8CB3 62FE")]
    [InlineData("trad-chinese", 10000, "4E00 842C")]
    [InlineData("simp-chinese", 1000000000000, "4E00 4E07 4EBF")]
    [InlineData("simp-chinese", 10000000000000000, "(fallback)")]

    // The Japanese styles: no zero; the informal style omits the 1 before the markers of the digits
    [InlineData("japanese", 0, "3007")]
    [InlineData("japanese", 1111, "5343 767E 5341 4E00")]
    [InlineData("japanese", 11000, "4E00 4E07 5343")]
    [InlineData("japanese", 10010, "4E00 4E07 5341")]
    [InlineData("japanese-formal", 1010, "58F1 9621 58F1 62FE")]
    [InlineData("japanese-formal", -5, "30DE 30A4 30CA 30B9 4F0D")]

    // The Korean styles: the groups are separated by a space; the informal style omits the 1 of the ten thousands
    [InlineData("korean-hangul", 10001, "C77C B9CC 0020 C77C")]
    [InlineData("korean-hangul", 1000, "C77C CC9C")]
    [InlineData("korean-hanja", 10000, "842C")]
    [InlineData("korean-hanja", 20000, "4E8C 842C")]
    [InlineData("korean-hanja", 100001111, "4E00 5104 0020 5343 767E 5341 4E00")]
    [InlineData("korean-hanja-formal", -11, "B9C8 C774 B108 C2A4 0020 58F9 62FE 58F9")]

    // The Ethiopic numbers: groups of two digits
    [InlineData("ethiopic-numeric", 1, "1369")]
    [InlineData("ethiopic-numeric", 100, "137B")]
    [InlineData("ethiopic-numeric", 78010092, "1378 1370 137B 1369 137C 137A 136A")]
    [InlineData("ethiopic-numeric", 780100000092, "1378 1370 137B 1369 137C 137C 137A 136A")]
    [InlineData("ethiopic-numeric", 0, "(fallback)")]

    // The N'Ko ordinals: a dot above the final digit 1, below the other ones
    [InlineData("nko-ordinal", 0, "07C0 0323")]
    [InlineData("nko-ordinal", 1, "07C1 0307")]
    [InlineData("nko-ordinal", 12, "07C1 07C2 0323")]
    [InlineData("nko-ordinal", -4321, "- 07C4 07C3 07C2 07C1 0307")]
    public void ComplexPredefinedStyles(string style, long value, string expected) => Assert.Equal(expected, Generate(style, value));

    /// <summary>
    /// The styles of the Ready-made Counter Styles document (https://www.w3.org/TR/predefined-counter-styles/): the
    /// representation of a value, and the marker of another one with the prefix and the suffix. The expected values are the ones
    /// of the references of css/css-counter-styles/ready-made, which do not check the characters without glyph in the fonts of the tests.
    /// </summary>
    [Theory]
    [InlineData("adlam", 2024, "1E952 1E950 1E952 1E954", -12, "- 1E951 1E952 . 0020")]
    [InlineData("arabic-abjad", 28, "063A", 1, "0627 . 0020")]
    [InlineData("kashmiri", 1807, "0627 0627 0627", 1, "0627 ) 0020")]
    [InlineData("maghrebi-abjad", 28, "0634", 1, "0627 . 0020")]
    [InlineData("persian-abjad", 28, "063A", 1, "0627 . 0020")]
    [InlineData("persian-alphabetic", 32, "06CC", 1, "0627 . 0020")]
    [InlineData("urdu", 2024, "06F2 06F0 06F2 06F4", -12, "- 06F1 06F2 06D4 0020")]
    [InlineData("urdu-alphabetic", 38, "06CC", 1, "0627 . 0020")]
    [InlineData("urdu-abjad", 28, "063A", 1, "0627 . 0020")]
    [InlineData("balinese", 2024, "1B52 1B50 1B52 1B54", -12, "- 1B51 1B52 . 0020")]
    [InlineData("bamum", 2024, "A6E7 A6EF A6E7 A6E9", -12, "- A6E6 A6E7 . 0020")]
    [InlineData("bangla", 1333, "0995 0995 0995", 1, "0995 ) 0020")]
    [InlineData("zhuyin", 1407, "3105 3105 3105", 1, "3105 3001")]
    [InlineData("lower-belorussian", 1057, "0430 0430 0430", 1, "0430 ) 0020")]
    [InlineData("upper-belorussian", 1057, "0410 0410 0410", 1, "0410 . 0020")]
    [InlineData("lower-bulgarian", 931, "0430 0430 0430", 1, "0430 ) 0020")]
    [InlineData("upper-bulgarian", 931, "0410 0410 0410", 1, "0410 . 0020")]
    [InlineData("lower-macedonian", 993, "0430 0430 0430", 1, "0430 ) 0020")]
    [InlineData("upper-macedonian", 993, "0410 0410 0410", 1, "0410 . 0020")]
    [InlineData("lower-russian", 813, "0430 0430 0430", 1, "0430 ) 0020")]
    [InlineData("upper-russian", 813, "0410 0410 0410", 1, "0410 . 0020")]
    [InlineData("lower-russian-full", 1123, "0430 0430 0430", 1, "0430 ) 0020")]
    [InlineData("upper-russian-full", 1123, "0410 0410 0410", 1, "0410 . 0020")]
    [InlineData("lower-serbian", 931, "0430 0430 0430", 1, "0430 ) 0020")]
    [InlineData("upper-serbian", 931, "0410 0410 0410", 1, "0410 . 0020")]
    [InlineData("lower-ukrainian", 813, "0430 0430 0430", 1, "0430 ) 0020")]
    [InlineData("upper-ukrainian", 813, "0410 0410 0410", 1, "0410 . 0020")]
    [InlineData("lower-ukrainian-full", 1123, "0430 0430 0430", 1, "0430 ) 0020")]
    [InlineData("upper-ukrainian-full", 1123, "0410 0410 0410", 1, "0410 . 0020")]
    [InlineData("bodo", 1123, "0915 0915 0915", 1, "0915 ) 0020")]
    [InlineData("dogri", 1123, "0915 0915 0915", 1, "0915 ) 0020")]
    [InlineData("hindi", 1123, "0915 0915 0915", 1, "0915 . 0020")]
    [InlineData("konkani", 1191, "0915 0915 0915", 1, "0915 ) 0020")]
    [InlineData("maithili", 1123, "0915 0915 0915", 1, "0915 ) 0020")]
    [InlineData("marathi", 1191, "0915 0915 0915", 1, "0915 ) 0020")]
    [InlineData("sanskrit", 1123, "0915 0915 0915", 1, "0915 ) 0020")]
    [InlineData("sindhi", 1893, "0915 0915 0915", 1, "0915 ) 0020")]
    [InlineData("afar", 381, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("agaw", 601, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("ari", 273, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("blin", 553, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("dizi", 381, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("ethiopic-halehame", 703, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("ethiopic-halehame-am", 1123, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("ethiopic-halehame-ti-er", 993, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("ethiopic-halehame-ti-et", 1191, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("gedeo", 381, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("gumuz", 421, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("hadiyya", 343, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("harari", 307, "1210 1210 1210", 1, "1210 1366")]
    [InlineData("kaffa", 463, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("kebena", 343, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("kembata", 343, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("konso", 241, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("kunama", 183, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("meen", 421, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("oromo", 651, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("saho", 273, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("sidama", 651, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("silti", 343, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("tigre", 757, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("wolaita", 463, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("yemsa", 463, "1200 1200 1200", 1, "1200 1366")]
    [InlineData("greek-lower-modern", 999, "03E1 03DF 03B8", 1, "03B1 . 0020")]
    [InlineData("greek-upper-modern", 999, "03E0 03DE 0398", 1, "0391 . 0020")]
    [InlineData("greek-lower-ancient", 999, "03E1 03DF 03B8", 1, "03B1 . 0020")]
    [InlineData("greek-upper-ancient", 999, "03E0 03DE 0398", 1, "0391 . 0020")]
    [InlineData("gujarati-alpha", 1191, "0A95 0A95 0A95", 1, "( 0020 0A95 0020 ) 0020")]
    [InlineData("punjabi", 1261, "0A73 0A73 0A73", 1, "0A73 ) 0020")]
    [InlineData("hanifi-rohingya", 2024, "10D32 10D30 10D32 10D34", -12, "- 10D31 10D32 . 0020")]
    [InlineData("circled-ideograph", 10, "3289", 1, "3280 0020")]
    [InlineData("parenthesized-ideograph", 10, "3229", 1, "3220 0020")]
    [InlineData("cjk-tally-mark", 101, "1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D376 1D372", 0, "0 0020")]
    [InlineData("cjk-stem-branch", 61, "7532 5B50", 1, "7532 5B50 3001")]
    [InlineData("circled-katakana", 47, "32FE", 1, "32D0 0020")]
    [InlineData("javanese", 2024, "A9D2 A9D0 A9D2 A9D4", -12, "- A9D1 A9D2 . 0020")]
    [InlineData("kannada-alpha", 343, "0C85 0C85 0C85", 1, "0C85 ) 0020")]
    [InlineData("kayah-li", 2024, "A903 A901 A903 A905", -12, "- A902 A903 . 0020")]
    [InlineData("khmer-consonant", 1123, "1780 1780 1780", 1, "1780 . 0020")]
    [InlineData("circled-korean-consonant", 14, "326D", 1, "3260 0020")]
    [InlineData("circled-korean-syllable", 14, "327B", 1, "326E 0020")]
    [InlineData("hangul", 211, "AC00 AC00 AC00", 1, "AC00 . 0020")]
    [InlineData("hangul-consonant", 211, "3131 3131 3131", 1, "3131 . 0020")]
    [InlineData("korean-consonant", 211, "3131 3131 3131", 1, "3131 . 0020")]
    [InlineData("korean-syllable", 211, "AC00 AC00 AC00", 1, "AC00 . 0020")]
    [InlineData("parenthesized-hangul-consonant", 14, "320D", 1, "3200 0020")]
    [InlineData("parenthesized-hangul-syllable", 13, "321A", 1, "320E 0020")]
    [InlineData("lanna-hora", 2024, "1A82 1A80 1A82 1A84", -12, "- 1A81 1A82 . 0020")]
    [InlineData("lanna-tham", 2024, "1A92 1A90 1A92 1A94", -12, "- 1A91 1A92 . 0020")]
    [InlineData("fullwidth-lower-alpha", 703, "FF41 FF41 FF41", 1, "FF41 FF0E")]
    [InlineData("fullwidth-upper-alpha", 703, "FF21 FF21 FF21", 1, "FF21 FF0E")]
    [InlineData("lower-alpha-symbolic", 53, "a a a", 1, "a . 0020")]
    [InlineData("upper-alpha-symbolic", 53, "A A A", 1, "A . 0020")]
    [InlineData("lower-oromo-qubee", 1407, "a a a", 1, "a . 0020")]
    [InlineData("upper-oromo-qubee", 1407, "A A A", 1, "A . 0020")]
    [InlineData("parenthesized-lower-latin", 26, "24B5", 1, "249C 0020")]
    [InlineData("lepcha", 2024, "1C42 1C40 1C42 1C44", -12, "- 1C41 1C42 . 0020")]
    [InlineData("limbu", 2024, "1948 1946 1948 194A", -12, "- 1947 1948 . 0020")]
    [InlineData("malayalam-alpha", 1807, "0D15 0D15 0D15", 1, "( 0D15 ) 0020")]
    [InlineData("meetei", 2024, "ABF2 ABF0 ABF2 ABF4", -12, "- ABF1 ABF2 ) 0020")]
    [InlineData("manipuri", 757, "ABC0 ABC0 ABC0", 1, "ABC0 . 0020")]
    [InlineData("mro", 2024, "16A62 16A60 16A62 16A64", -12, "- 16A61 16A62 . 0020")]
    [InlineData("shan", 2024, "1092 1090 1092 1094", -12, "( - 1091 1092 ) 0020")]
    [InlineData("nko-cardinal", 2024, "07C3 07C1 07C3 07C5", -12, "- 07C2 07C3 0020 - 0020")]
    [InlineData("nag-mundari", 2024, "1E4F2 1E4F0 1E4F2 1E4F4", -12, "- 1E4F1 1E4F2 . 0020")]
    [InlineData("newa", 2024, "11452 11450 11452 11454", -12, "- 11451 11452 . 0020")]
    [InlineData("ol-chiki", 2024, "1C52 1C50 1C52 1C54", -12, "- 1C51 1C52 . 0020")]
    [InlineData("santali", 931, "1C5A 1C5A 1C5A", 1, "( 1C5A ) 0020")]
    [InlineData("odia", 1407, "0B15 0B15 0B15", 1, "( 0B15 ) 0020")]
    [InlineData("sundanese", 2024, "1BB2 1BB0 1BB2 1BB4", -12, "- 1BB1 1BB2 . 0020")]
    [InlineData("tai-lue", 2024, "19D2 19D0 19D2 19D4", -12, "- 19D1 19D2 . 0020")]
    [InlineData("ancient-tamil", 9999, "0BEF 0BF2 0BEF 0BF1 0BEF 0BF0 0BEF", 1, "0BE7 . 0020")]
    [InlineData("telugu-alpha", 1407, "0C15 0C15 0C15", 1, "0C15 ) 0020")]
    [InlineData("thai-alpha", 1723, "0E01 0E01 0E01", 1, "0E01 . 0020")]
    [InlineData("warang-citi", 2024, "118E2 118E0 118E2 118E4", -12, "- 118E1 118E2 . 0020")]
    [InlineData("binary", 2024, "1 1 1 1 1 1 0 1 0 0 0", -12, "- 1 1 0 0 . 0020")]
    [InlineData("tally-mark", 101, "1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D378 1D377", 0, "0 0020")]
    [InlineData("circled-decimal", 50, "32BF", 0, "24EA 0020")]
    [InlineData("circled-lower-latin", 26, "24E9", 1, "24D0 0020")]
    [InlineData("circled-upper-latin", 26, "24CF", 1, "24B6 0020")]
    [InlineData("dotted-decimal", 20, "249B", 1, "2488 0020")]
    [InlineData("double-circled-decimal", 10, "24FE", 1, "24F5 0020")]
    [InlineData("filled-circled-decimal", 20, "24F4", 1, "2776 0020")]
    [InlineData("fullwidth-decimal", 2024, "FF12 FF10 FF12 FF14", -12, "- FF11 FF12 FF0E")]
    [InlineData("fullwidth-lower-roman", 12, "217B", 1, "2170 0020")]
    [InlineData("fullwidth-upper-roman", 12, "216B", 1, "2160 0020")]
    [InlineData("lower-hexadecimal", 2024, "7 e 8", -12, "- c . 0020")]
    [InlineData("new-base-60", 3600, "1 0 0", -12, "- C . 0020")]
    [InlineData("octal", 2024, "3 7 5 0", -12, "- 1 4 . 0020")]
    [InlineData("parenthesized-decimal", 20, "2487", 1, "2474 0020")]
    [InlineData("simple-lower-roman", 4999, "m m m m d c c c c l x x x x v i i i i", 1, "i . 0020")]
    [InlineData("simple-upper-roman", 4999, "M M M M D C C C C L X X X X V I I I I", 1, "I . 0020")]
    [InlineData("super-decimal", 2024, "00B2 2070 00B2 2074", -12, "- 00B9 00B2 . 0020")]
    [InlineData("upper-hexadecimal", 2024, "7 E 8", -12, "- C . 0020")]
    public void ReadyMadeStyles(string style, long value, string expected, long markerValue, string expectedMarker)
    {
        Assert.Equal(expected, Generate(style, value));

        var counterStyle = CounterStyle.Predefined[style];
        var representation = counterStyle.Generate(markerValue, WritingMode.HorizontalTb, Direction.Ltr) ?? markerValue.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(expectedMarker, ToCodePoints(counterStyle.Prefix + representation + counterStyle.Suffix));
    }

    /// <summary>
    /// The representations and the markers of the references of css/css-counter-styles/ready-made: they use every symbol of the
    /// styles, except some of the additive ones (see <see cref="ReadyMadeAdditiveStyles"/>).
    /// </summary>
    [Fact]
    public void ReadyMadeStyles_MatchTheWebPlatformTests()
    {
        const string Suffix = "-ref.html";
        var names = new List<string>();
        foreach (var referencePath in Directory.EnumerateFiles(TestPaths.External("wpt", "css", "css-counter-styles", "ready-made"), "counter-*" + Suffix).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(referencePath)["counter-".Length..^Suffix.Length];
            names.Add(name);
            var style = CounterStyle.Predefined[name];
            var values = CounterResetRegex().Matches(File.ReadAllText(referencePath.Replace(Suffix, ".html", StringComparison.Ordinal)));
            var reference = Parse(File.ReadAllText(referencePath));
            var texts = reference.QuerySelectorAll("div").Select(div => div.TextContent).ToList();
            Assert.NotEmpty(texts);
            Assert.Equal(texts.Count, values.Count);
            for (var i = 0; i < texts.Count; i++)
            {
                var value = long.Parse(values[i].Groups["value"].Value, CultureInfo.InvariantCulture);
                Assert.Equal(name + " " + value + ": " + ToCodePoints(texts[i]!), name + " " + value + ": " + ToCodePoints(GenerateOrDecimal(style, value)));
            }

            // The markers of the references are strings, with the prefix and the suffix
            var items = MarkerRegex().Matches(File.ReadAllText(referencePath));
            Assert.NotEmpty(items);
            foreach (Match item in items)
            {
                var value = long.Parse(item.Groups["value"].Value, CultureInfo.InvariantCulture);
                Assert.Equal(name + " " + value + ": " + ToCodePoints(item.Groups["marker"].Value), name + " " + value + ": " + ToCodePoints(style.Prefix + GenerateOrDecimal(style, value) + style.Suffix));
            }
        }

        Assert.Equal(134, names.Count);

        static string GenerateOrDecimal(CounterStyle style, long value) => style.Generate(value, WritingMode.HorizontalTb, Direction.Ltr) ?? value.ToString(CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("counter-reset: n (?<value>-?[0-9]+)", RegexOptions.ExplicitCapture)]
    private static partial Regex CounterResetRegex();

    [GeneratedRegex("""<li value="(?<value>-?[0-9]+)" style="list-style-type: '(?<marker>[^']*)'">""", RegexOptions.ExplicitCapture)]
    private static partial Regex MarkerRegex();

    // The symbols of the additive styles that the web-platform-tests do not use
    [Theory]
    [InlineData("greek-lower-modern", 870, "03C9 03BF")]
    [InlineData("greek-lower-modern", 760, "03C8 03BE")]
    [InlineData("greek-lower-modern", 680, "03C7 03C0")]
    [InlineData("greek-upper-modern", 870, "03A9 039F")]
    [InlineData("greek-upper-modern", 760, "03A8 039E")]
    [InlineData("greek-upper-modern", 680, "03A7 03A0")]
    [InlineData("greek-lower-ancient", 870, "03C9 03BF")]
    [InlineData("greek-lower-ancient", 760, "03C8 03BE")]
    [InlineData("greek-lower-ancient", 680, "03C7 03C0")]
    [InlineData("greek-lower-ancient", 300, "03C4")]
    [InlineData("greek-lower-ancient", 200, "03C3")]
    [InlineData("greek-upper-ancient", 870, "03A9 039F")]
    [InlineData("greek-upper-ancient", 760, "03A8 039E")]
    [InlineData("greek-upper-ancient", 680, "03A7 03A0")]
    [InlineData("greek-upper-ancient", 300, "03A4")]
    [InlineData("greek-upper-ancient", 200, "03A3")]
    [InlineData("ancient-tamil", 9000, "0BEF 0BF2")]
    [InlineData("ancient-tamil", 8000, "0BEE 0BF2")]
    [InlineData("ancient-tamil", 7000, "0BED 0BF2")]
    [InlineData("ancient-tamil", 6000, "0BEC 0BF2")]
    [InlineData("ancient-tamil", 5000, "0BEB 0BF2")]
    [InlineData("ancient-tamil", 4000, "0BEA 0BF2")]
    [InlineData("ancient-tamil", 3000, "0BE9 0BF2")]
    [InlineData("ancient-tamil", 2000, "0BE8 0BF2")]
    [InlineData("ancient-tamil", 1000, "0BF2")]
    [InlineData("ancient-tamil", 900, "0BEF 0BF1")]
    [InlineData("ancient-tamil", 800, "0BEE 0BF1")]
    [InlineData("ancient-tamil", 700, "0BED 0BF1")]
    [InlineData("ancient-tamil", 600, "0BEC 0BF1")]
    [InlineData("ancient-tamil", 500, "0BEB 0BF1")]
    [InlineData("ancient-tamil", 400, "0BEA 0BF1")]
    [InlineData("ancient-tamil", 300, "0BE9 0BF1")]
    [InlineData("ancient-tamil", 200, "0BE8 0BF1")]
    [InlineData("ancient-tamil", 100, "0BF1")]
    [InlineData("ancient-tamil", 90, "0BEF 0BF0")]
    [InlineData("ancient-tamil", 80, "0BEE 0BF0")]
    [InlineData("ancient-tamil", 70, "0BED 0BF0")]
    [InlineData("ancient-tamil", 60, "0BEC 0BF0")]
    [InlineData("ancient-tamil", 50, "0BEB 0BF0")]
    [InlineData("ancient-tamil", 40, "0BEA 0BF0")]
    [InlineData("ancient-tamil", 30, "0BE9 0BF0")]
    [InlineData("ancient-tamil", 20, "0BE8 0BF0")]
    [InlineData("ancient-tamil", 10, "0BF0")]
    public void ReadyMadeAdditiveStyles(string style, long value, string expected) => Assert.Equal(expected, Generate(style, value));

    [Theory]
    [InlineData("disclosure-closed", WritingMode.HorizontalTb, Direction.Ltr, "25B8")]
    [InlineData("disclosure-closed", WritingMode.HorizontalTb, Direction.Rtl, "25C2")]
    [InlineData("disclosure-closed", WritingMode.VerticalRl, Direction.Ltr, "25BE")]
    [InlineData("disclosure-closed", WritingMode.VerticalLr, Direction.Rtl, "25B4")]
    [InlineData("disclosure-open", WritingMode.HorizontalTb, Direction.Rtl, "25BE")]
    [InlineData("disclosure-open", WritingMode.VerticalRl, Direction.Ltr, "25C2")]
    [InlineData("disclosure-open", WritingMode.VerticalLr, Direction.Ltr, "25B8")]
    public void DisclosureStyles(string style, object writingMode, object direction, string expected) => Assert.Equal(expected, Generate(style, 1, (WritingMode)writingMode, (Direction)direction));

    [Fact]
    public void PredefinedStyles_PrefixAndSuffix()
    {
        Assert.Equal(". ", CounterStyle.Predefined["decimal"].Suffix);
        Assert.Equal(" ", CounterStyle.Predefined["disc"].Suffix);
        Assert.Equal(", ", CounterStyle.Predefined["korean-hangul"].Suffix);
        Assert.Equal("/ ", CounterStyle.Predefined["ethiopic-numeric"].Suffix);
        Assert.Equal(0x3001, Assert.Single(CounterStyle.Predefined["hiragana"].Suffix));
        Assert.Equal("", CounterStyle.Predefined["cjk-decimal"].Prefix);
    }

    [Theory]
    [InlineData("system: cyclic; symbols: A B C", "A. |B. |C. |A. |B. ")]
    [InlineData("system: fixed; symbols: A B C", "A. |B. |C. |4. |5. ")]
    [InlineData("system: fixed 3; symbols: A B; fallback: upper-roman", "I. |II. |A. |B. |V. ")]
    [InlineData("system: symbolic; symbols: '*' '+'", "*. |+. |**. |++. |***. ")]
    [InlineData("symbols: '*' '+'", "*. |+. |**. |++. |***. ")]
    [InlineData("system: alphabetic; symbols: x y", "x. |y. |xx. |xy. |yx. ")]
    [InlineData("system: numeric; symbols: a b c", "b. |c. |ba. |bb. |bc. ")]
    [InlineData("system: additive; additive-symbols: 3 c, 2 b, 1 a", "a. |b. |c. |ca. |cb. ")]
    [InlineData("system: additive; additive-symbols: 2 b", "1. |b. |3. |bb. |5. ")]
    [InlineData("system: cyclic; symbols: A; prefix: '('; suffix: ')'", "(A)|(A)|(A)|(A)|(A)")]
    [InlineData("system: numeric; symbols: '0' '1'; pad: 3 'x'", "xx1. |x10. |x11. |100. |101. ")]
    [InlineData("system: extends decimal; range: 2 3, 5 infinite; fallback: lower-alpha", "a. |2. |3. |d. |5. ")]
    [InlineData("system: extends upper-roman; suffix: ') '", "I) |II) |III) |IV) |V) ")]
    [InlineData("system: extends unknown; prefix: '#'", "#1. |#2. |#3. |#4. |#5. ")]

    // The rules that do not define a counter style: the name is unknown, the decimal style is used
    [InlineData("system: numeric; symbols: A", "1. |2. |3. |4. |5. ")]
    [InlineData("system: additive; symbols: A B", "1. |2. |3. |4. |5. ")]
    [InlineData("system: extends decimal; symbols: A B", "1. |2. |3. |4. |5. ")]
    [InlineData("system: cyclic", "1. |2. |3. |4. |5. ")]

    // The math functions of the integers
    [InlineData("system: fixed calc(1 + 1); symbols: A B C", "1. |A. |B. |C. |5. ")]
    [InlineData("system: extends decimal; pad: calc(1 + sign(1em)) '0'", "01. |02. |03. |04. |05. ")]

    // The integers beyond the range of the 32-bit integers are clamped to it
    [InlineData("system: extends decimal; pad: 4611686020574871552 'ab'", "1. |2. |3. |4. |5. ")]
    [InlineData("system: fixed -9223372036854775808; symbols: A B C", "1. |2. |3. |4. |5. ")]
    public void CounterStyleRule(string descriptors, string expected)
        => Assert.Equal(expected, Texts("<style>@counter-style foo { " + descriptors + " } ol { list-style: foo inside }</style><ol><li><li><li><li><li></ol>"));

    [Theory]
    [InlineData("system: numeric; symbols: '0' '1'; negative: '(' ')'", "(10). |(1). |0. |1. ")]
    [InlineData("system: extends decimal; pad: 4 '0'", "-002. |-001. |0000. |0001. ")]
    [InlineData("system: extends decimal; pad: 4 '0'; negative: '(' ')'", "(02). |(01). |0000. |0001. ")]
    [InlineData("system: cyclic; symbols: A B C", "A. |B. |C. |A. ")]
    [InlineData("system: symbolic; symbols: A B C", "-2. |-1. |0. |A. ")]
    [InlineData("system: additive; additive-symbols: 1 I, 0 O; range: infinite infinite", "-II. |-I. |O. |I. ")]
    public void CounterStyleRule_NegativeValues(string descriptors, string expected)
        => Assert.Equal(expected, Texts("<style>@counter-style foo { " + descriptors + " } ol { list-style: foo inside }</style><ol start=-2><li><li><li><li></ol>"));

    [Fact]
    public void CounterStyleRule_LongRepresentationsUseTheFallback()
        => Assert.Equal("*. |121. |***. ", Texts("<style>@counter-style foo { system: symbolic; symbols: '*' } li { list-style: foo inside }</style><ol><li value=1><li value=121><li value=3></ol>"));

    [Fact]
    public void CounterStyleRule_ExtendsCycleIsDecimal()
        => Assert.Equal("(1. |[1. |a. ", Texts("""
            <style>
              @counter-style a { system: extends b; prefix: '(' }
              @counter-style b { system: extends a; prefix: '['; suffix: '! ' }
              @counter-style c { system: extends c }
              @counter-style d { system: extends lower-alpha; fallback: d }
              ol { list-style-position: inside }
            </style>
            <ol><li style="list-style-type: a"></ol><ol><li style="list-style-type: b"></ol><ol><li style="list-style-type: d"></ol>
            """).Replace("! ", ". ", StringComparison.Ordinal));

    // A long chain of extends: the counter styles are created without recursing once per link
    [Fact]
    public void CounterStyleRule_LongExtendsChain()
    {
        const int Length = 50_000;
        var rules = new StringBuilder();
        for (var i = 0; i < Length; i++)
        {
            rules.Append(CultureInfo.InvariantCulture, $"@counter-style a{i} {{ system: extends a{i + 1}; prefix: '{i % 10}' }}");
        }

        rules.Append(CultureInfo.InvariantCulture, $"@counter-style a{Length} {{ system: extends b }}");
        rules.Append("@counter-style b { system: extends c; suffix: '! ' } @counter-style c { system: extends b } ol { list-style-position: inside }");
        Assert.Equal("01! |11! |1! ", Texts($"""
            <style>{rules}</style>
            <ol style="list-style-type: a0"><li></ol><ol style="list-style-type: a1"><li></ol><ol style="list-style-type: a{Length}"><li></ol>
            """));
    }

    [Fact]
    public void CounterStyleRule_FallbackLoopIsDecimal()
        => Assert.Equal("A. |3. ", Texts("""
            <style>
              @counter-style a { system: fixed; symbols: A; fallback: b }
              @counter-style b { system: fixed; symbols: B; fallback: a }
            </style>
            <ol style="list-style: a inside"><li><li value=3></ol>
            """));

    [Fact(DisableParallelization = true)]
    public void CounterStyleRule_LongFallbackChain_GeneratedInLinearTime()
    {
        // Each style falls back to the next one, out of the range of the values, and the last one falls back to the first one:
        // the loop is the decimal style. The chain is walked in linear time, not in a quadratic one
        const int Length = 20_000;
        const int Items = 200;
        var rules = string.Concat(Enumerable.Range(0, Length).Select(i => $"@counter-style f{i} {{ system: cyclic; symbols: X; range: 1000000 infinite; fallback: f{(i + 1) % Length} }}\n"));
        var items = string.Concat(Enumerable.Repeat("<li>", Items));
        var document = Parse($"<style>{rules}</style><ol style='list-style: f0 inside'>{items}</ol>");
        var texts = CpuTimeBudget.Run("Generating the markers of a long fallback chain", TimeSpan.FromSeconds(10), () => Texts(document));

        Assert.Equal(string.Join('|', Enumerable.Range(1, Items).Select(i => $"{i}. ")), texts);
    }

    [Fact]
    public void CounterStyleRule_LastRuleWins_AndLayers()
        => Assert.Equal("C. |X. ", Texts("""
            <style>
              @counter-style a { system: cyclic; symbols: A }
              @counter-style a { system: cyclic; symbols: B }
              @counter-style a { system: cyclic; symbols: C }
              @layer l { @counter-style b { system: cyclic; symbols: Y } }
              @counter-style b { system: cyclic; symbols: X }
              @layer l { @counter-style b { system: cyclic; symbols: Z } }
            </style>
            <ol style="list-style: a inside"><li></ol><ol style="list-style: b inside"><li></ol>
            """));

    [Fact]
    public void CounterStyleRule_Names()
        => Assert.Equal("a. |*. |1. |I. |003. |A. ", Texts("""
            <style>
              @counter-style foo { system: cyclic; symbols: '*' }
              @counter-style lower-alpha { system: extends upper-roman }
              @counter-style DECIMAL-leading-ZERO { system: extends decimal; pad: 3 '0' }
              @counter-style Bar { system: cyclic; symbols: A }
              ol { list-style-position: inside }
            </style>
            <ol style="list-style-type: Lower-Latin"><li></ol>
            <ol style="list-style-type: foo"><li></ol>
            <ol style="list-style-type: Foo"><li></ol>
            <ol style="list-style-type: LOWER-ALPHA"><li></ol>
            <ol style="list-style-type: decimal-leading-zero"><li value=3></ol>
            <ol style="list-style-type: Bar"><li></ol>
            """));

    // The bullet is drawn as a shape, not as the text of the rule, which cannot redefine disc
    [Fact]
    public void CounterStyleRule_NonOverridableName()
        => Assert.Equal("", Texts("""
            <style>@counter-style DISC { system: cyclic; symbols: '!' }</style>
            <ol style="list-style: DISC inside"><li></ol>
            """));

    [Fact]
    public void CounterStyleRule_ExtendsNkoOrdinal()
        => Assert.Equal("\\7C1\\307) |\\7C2\\323) ", Texts("<style>@counter-style foo { system: extends nko-ordinal; suffix: ') ' } ol { list-style: foo inside }</style><ol><li><li></ol>"));

    // The former names of the East Asian styles are converted to the canonical names, also in the rules that redefine them
    [Fact]
    public void LegacyAliases()
        => Assert.Equal("\\5341\\4E00\\3001|A. |B. |\\5341\\4E00", Texts("""
            <style>
              @counter-style korean-hanja-informal { system: cyclic; symbols: A }
              @counter-style simp-chinese { system: cyclic; symbols: B }
              ol { list-style-position: inside }
              p::before { counter-reset: c 11; content: counter(c, CJK-Ideographic) }
            </style>
            <ol style="list-style-type: Japanese-Informal"><li value=11></ol>
            <ol style="list-style-type: korean-hanja"><li></ol>
            <ol style="list-style-type: simp-chinese-informal"><li></ol>
            <p></p>
            """));

    [Theory]
    [InlineData("list-style-type", "UPPER-ROMAN", "upper-roman")]
    [InlineData("list-style-type", "Circled-Decimal", "circled-decimal")]
    [InlineData("list-style-type", "Trad-Chinese-Informal", "trad-chinese")]
    [InlineData("list-style-type", "Foo", "Foo")]
    [InlineData("list-style-type", "NONE", "none")]
    [InlineData("list-style-type", "\\31 Foo", "\\31 Foo")]
    [InlineData("list-style", "Japanese-Informal inside", "inside japanese")]
    [InlineData("content", "counter(Hebrew, Hebrew)", "counter(Hebrew, hebrew)")]
    [InlineData("content", "counter(Hebrew)", "counter(Hebrew)")]
    [InlineData("content", "counter(a, DECIMAL)", "counter(a)")]
    [InlineData("content", "counters(a, '.', Cjk-Ideographic )", "counters(a, \".\", trad-chinese)")]
    [InlineData("content", "counter(a, Red)", "counter(a, Red)")]
    [InlineData("content", "counters(a, '.', Foo)", "counters(a, \".\", Foo)")]
    public void PredefinedNames_AreCanonicalized(string property, string value, string expected)
    {
        var style = ((HtmlElement)Parse("<p>").QuerySelector("p")!).Style;
        style.SetProperty(property, value);
        Assert.Equal(expected, style.GetPropertyValue(property));
    }

    [Fact]
    public void PredefinedNames_AreCanonicalizedInTheRules()
    {
        var document = Parse("""
            <style>
              @counter-style NKO-Ordinal { system: extends UPPER-ROMAN; fallback: Korean-Hangul-Formal; speak-as: Lower-Alpha }
              @counter-style Foo { system: extends Foo; fallback: Foo; speak-as: auto }
            </style>
            """);
        var sheet = (Meziantou.Framework.WebPlatform.Css.Om.CssStyleSheet)document.StyleSheets[0]!;
        var rule = (Meziantou.Framework.WebPlatform.Css.Om.CssCounterStyleRule)sheet.CssRules[0];
        Assert.Equal("nko-ordinal", rule.Name);
        Assert.Equal("extends upper-roman", rule.System);
        Assert.Equal("korean-hangul", rule.Fallback);
        Assert.Equal("lower-alpha", rule.SpeakAs);

        rule.Name = "Hebrew";
        Assert.Equal("hebrew", rule.Name);
        rule.Name = "CJK-Ideographic";
        Assert.Equal("cjk-ideographic", rule.Name); // a legacy alias is only converted in the values
        rule.Name = "Bar";
        Assert.Equal("Bar", rule.Name);
        rule.Name = "DISC";
        Assert.Equal("Bar", rule.Name);

        var custom = (Meziantou.Framework.WebPlatform.Css.Om.CssCounterStyleRule)sheet.CssRules[1];
        Assert.Equal("Foo", custom.Name);
        Assert.Equal("extends Foo", custom.System);
        Assert.Equal("Foo", custom.Fallback);
        Assert.Equal("auto", custom.SpeakAs);
    }

    [Fact]
    public void SymbolsFunction()
        => Assert.Equal("* |** |A |B |b |ba |x |3 |1. ", Texts("""
            <style>ol { list-style-position: inside }</style>
            <ol style="list-style-type: symbols('*')"><li><li></ol>
            <ol style="list-style-type: symbols(cyclic 'A' 'B')"><li><li></ol>
            <ol style="list-style-type: symbols(numeric 'a' 'b')"><li><li></ol>
            <ol style="list-style-type: symbols(fixed 'x')" start=1><li><li value=3></ol>
            <ol style="list-style-type: symbols(alphabetic 'x')"><li></ol>
            """));

    [Fact]
    public void CounterFunctions()
        => Assert.Equal("[iii]|[a.b]|[*]|[7]", Texts("""
            <style>
              @counter-style foo { system: cyclic; symbols: '*'; prefix: '<'; suffix: '>' }
              div { counter-reset: c 3 }
              p { counter-reset: d 1; margin: 0 }
              span { counter-reset: d 2 }
              #a::before { content: '[' counter(c, lower-roman) ']' }
              #b::before { content: '[' counters(d, '.', lower-alpha) ']' }
              #c::before { content: '[' counter(c, foo) ']' }
              #d::before { content: '[' counter(e, unknown) ']'; counter-reset: e 7 }
            </style>
            <div><i id=a></i><p><span><i id=b></i></span></p><i id=c></i><i id=d></i></div>
            """));

    // The names of the counters and of the counter styles are not color keywords
    [Fact]
    public void NamesOfColors()
        => Assert.Equal("X. |X. |X|X-X|7", Texts("""
            <style>
              @counter-style Red { system: cyclic; symbols: X }
              body { counter-reset: a 1 }
              ol { list-style: Red inside }
              #a::before { content: counter(a, Red) }
              #b { counter-reset: a 1 }
              #b::before { content: counters(a, '-', Red) }
              #c { counter-reset: Blue 7 }
              #c::before { content: counter(Blue) }
            </style>
            <ol><li></ol><ol style="--style: Red; list-style-type: var(--style)"><li></ol><p id=a></p><p id=b></p><p id=c></p>
            """));

    [Fact]
    public void Counters_DisplayContentsHasNoBox()
    {
        // The counter properties of an element without box have no effect, and the boxes of its contents are siblings of the
        // boxes of the contents of the next elements
        Assert.Equal("1|2|3", Texts("""
            <style>.c { counter-increment: s } .c::before { content: counter(s) }</style>
            <div style="display: contents"><div class=c></div></div>
            <div style="display: contents; counter-reset: s 5"><div class=c></div></div>
            <div style="display: contents; counter-set: s 9; counter-increment: s 2"><div class=c></div></div>
            """));
    }

    [Fact]
    public void Counters_ListItemsOutsideOfAListAreNumberedPerParent()
        => Assert.Equal("1|2|1|3", Texts("""
            <style>li { list-style: none } li::before { content: counter(list-item) }</style>
            <li></li><li></li><div><li></li></div><li></li>
            """));

    [Fact]
    public void Counters_TheCounterOfANestedListIsNotInheritedByTheNextSiblings()
        => Assert.Equal("3|1|2|1", Texts("""
            <style>li { list-style: none } li::before { content: counter(list-item) }</style>
            <ol reversed><li></li><ol><li></li></ol><li></li><li></li></ol>
            """));

    [Fact]
    public void Counters_IncrementThatOverflowsIsIgnored()
        => Assert.Equal("2147483646|2147483646|-2147483647|-2147483647", Texts("""
            <style>p::before { content: counter(c) } .up { counter-increment: c 5 } .down { counter-increment: c -5 }</style>
            <div style="counter-reset: c 2147483641"><p class=up></p><p class=up></p></div>
            <div style="counter-reset: c -2147483642"><p class=down></p><p class=down></p></div>
            """));

    [Fact]
    public void Counters_PseudoElementsAreChildrenOfTheirElement()
    {
        // The counter created by the ::before of an element is replaced by the counter-reset of a child of the element (a
        // following sibling box), not nested in it
        Assert.Equal("B|1|0", Texts("""
            <style>
              .b::before { counter-increment: c; content: 'B' }
              .r { counter-reset: c }
              .u::before { content: counters(c, '.') }
            </style>
            <span class=b><span class=u></span><span class=r><span class=u></span></span></span>
            """));
    }

    [Fact(Timeout = 60_000)]
    public async Task Counters_ManyCountersInScope()
    {
        await Task.Yield();

        // Each sibling instantiates a counter of a distinct name: the following boxes have all of them in scope. The child of
        // each sibling changes a counter, so the next sibling inherits the values of the child.
        const int Count = 3000;
        var resets = string.Concat(Enumerable.Range(0, Count).Select(i => $"<p style='counter-reset: c{i} {i}'><i></i></p>"));
        var plain = string.Concat(Enumerable.Repeat("<p></p>", Count));
        var document = Parse($"<style>p {{ margin: 0 }} i {{ counter-increment: c0 }} #last::before {{ content: counter(c0) '-' counter(c{Count - 1}) '-' counter(c1) }} #last {{ counter-increment: c1 5 }}</style><div>{resets}{plain}<p id=last></p></div>");
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal($"{Count}-{Count - 1}-6", Texts(document));
    }

    [Fact]
    public void TreeScopedNames()
    {
        // The name is looked up from the tree of the declaration: the style attribute of an element of the shadow tree, the
        // ::part() rule of the document; the rules of the document are visible in the shadow trees
        var document = Parse("""
            <style>
              @counter-style foo { system: cyclic; symbols: A }
              @counter-style bar { system: cyclic; symbols: B }
              #host::part(p) { list-style: foo inside }
            </style>
            <ol style="list-style: foo inside"><li></ol>
            <div id=host></div>
            """);
        var shadowRoot = document.GetElementById("host")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadowRoot.SetHtmlUnsafe("""
            <style>@counter-style foo { system: cyclic; symbols: S; fallback: bar }</style>
            <ol style="list-style: foo inside"><li></ol>
            <ol style="list-style: bar inside"><li></ol>
            <ol part=p><li></ol>
            """);
        Assert.Equal("A. |S. |B. |A. ", Texts(document));
    }

    [Fact]
    public void CssomChangesUpdateTheMarkers()
    {
        var document = Parse("<style>@counter-style foo { system: cyclic; symbols: A } @counter-style bar { system: fixed; symbols: X Y }</style><ol style='list-style: foo inside'><li></ol>");
        Assert.Equal("A. ", Texts(document));

        var sheet = (Meziantou.Framework.WebPlatform.Css.Om.CssStyleSheet)document.StyleSheets[0]!;
        var rule = (Meziantou.Framework.WebPlatform.Css.Om.CssCounterStyleRule)sheet.CssRules[0];
        rule.Symbols = "B C";
        rule.Suffix = "') '";
        Assert.Equal("B) ", Texts(document));

        // The values that are invalid, that change the algorithm, or that make the rule invalid are ignored
        rule.System = "numeric";
        rule.System = "extends decimal";
        rule.Symbols = "";
        rule.AdditiveSymbols = "1 A";
        Assert.Equal("cyclic", rule.System);
        Assert.Equal("B C", rule.Symbols);
        Assert.Equal("B) ", Texts(document));

        var bar = (Meziantou.Framework.WebPlatform.Css.Om.CssCounterStyleRule)sheet.CssRules[1];
        bar.System = "fixed 0";
        bar.Name = "foo";
        Assert.Equal("Y. ", Texts(document));

        sheet.DeleteRule(1);
        Assert.Equal("B) ", Texts(document));
    }

    /// <summary>The generated texts of the box tree of a document, in tree order.</summary>
    private static List<string> GetGeneratedTexts(BoxTree tree)
    {
        var result = new List<string>();
        for (ContainerBox? container = tree.Viewport; container is not null; container = ContainerBox.GetNextContainerInTreeOrder(container, tree.Viewport!, skipDescendants: false))
        {
            foreach (var child in container.Children)
            {
                if (child is TextRun { Kind: TextRunKind.Generated } run)
                {
                    result.Add(run.Text.ToString());
                }
            }
        }

        return result;
    }

    [Theory]
    [InlineData("p::before { content: 'TEXT' 'b' }")]
    [InlineData("p::before { content: attr(data-text) }")]
    [InlineData("p::before { quotes: 'TEXT' '>'; content: open-quote }")]
    [InlineData("p::before { counter-reset: a; content: counter(a, symbols(cyclic 'x')) 'TEXT' }")]
    [InlineData("p { display: list-item; list-style: inside 'TEXT' }")]
    public void GeneratedText_IsCutAtTheMaximumLength(string css)
    {
        // The last character of the shown text would be the first half of a surrogate pair
        var text = new string('a', GeneratedTextBudget.MaxLength - 1) + "\U0001F600" + new string('b', 100_000);
        var generated = Assert.Single(GetGeneratedTexts(BoxTree.Build(Parse("<style>" + css.Replace("TEXT", text, StringComparison.Ordinal) + "</style><p data-text='" + text + "'>"))));
        Assert.True(generated.Length is GeneratedTextBudget.MaxLength or GeneratedTextBudget.MaxLength - 1, generated.Length.ToString(CultureInfo.InvariantCulture));
        Assert.DoesNotContain('b', generated);
        Assert.False(char.IsHighSurrogate(generated[^1]));
    }

    [Fact]
    public void Counters_NestedElements_TextIsCutAtTheMaximumLength()
    {
        // The text of an element has the separator once per ancestor: 200 levels would be 20 million characters for the last one
        const int Depth = 200;
        var separator = new string('s', 1000);
        var document = Parse($$"""<style>div { counter-reset: x 7 } div::before { content: counters(x, '{{separator}}') }</style>""" + string.Concat(Enumerable.Repeat("<div>", Depth)));
        var texts = GetGeneratedTexts(BoxTree.Build(document));

        Assert.Equal(Depth, texts.Count);
        var remaining = GeneratedTextBudget.MaxTotalLength;
        var expected = new StringBuilder();
        for (var i = 0; i < texts.Count; i++)
        {
            if (expected.Length < GeneratedTextBudget.MaxLength)
            {
                expected.Append(i > 0 ? separator : "").Append('7');
            }

            var length = Math.Min(expected.Length, Math.Min(GeneratedTextBudget.MaxLength, GeneratedTextBudget.FreeLength + remaining));
            Assert.Equal(expected.ToString(0, length), texts[i]);
            remaining -= Math.Max(0, length - GeneratedTextBudget.FreeLength);
        }

        // The total of the layout is reached: the last texts have their first characters only
        Assert.Equal(GeneratedTextBudget.FreeLength, texts[^1].Length);
        Assert.Equal(0, remaining);
    }

    [Fact]
    public void GeneratedText_LongListOfShortMarkers_IsNotCut()
    {
        var document = Parse("<ol style='list-style-position: inside; list-style-type: decimal'>" + string.Concat(Enumerable.Repeat("<li>", 5000)) + "</ol>");
        var tree = BoxTree.Build(document);
        Assert.Equal(Enumerable.Range(1, 5000).Select(i => string.Create(CultureInfo.InvariantCulture, $"{i}. ")), GetGeneratedTexts(tree));
        Assert.Equal(0, tree.GeneratedTextLength);
    }

    [Theory]
    [InlineData("system: numeric; symbols: LONG B", 4)]
    [InlineData("system: alphabetic; symbols: LONG B", 3)]
    [InlineData("system: cyclic; symbols: LONGLONG", 1)]
    [InlineData("system: extends decimal; negative: LONGLONG", -1)]
    public void Representation_LongerThanTheMaximumLength_UsesTheFallbackStyle(string descriptors, int value)
    {
        var symbol = new string('x', (GeneratedTextBudget.MaxLength / 2) + 1);
        var document = Parse($$"""<style>@counter-style foo { {{descriptors.Replace("LONG", symbol, StringComparison.Ordinal)}}; fallback: lower-greek } p { counter-reset: a {{value}} } p::before { content: counter(a, foo) }</style><p>""");
        Assert.Equal([CounterStyle.Predefined[value > 0 ? "lower-greek" : "decimal"].Generate(value, WritingMode.HorizontalTb, Direction.Ltr)!], GetGeneratedTexts(BoxTree.Build(document)).Select(text => text.Length > 10 ? text.Length.ToString(CultureInfo.InvariantCulture) : text));
    }
}
