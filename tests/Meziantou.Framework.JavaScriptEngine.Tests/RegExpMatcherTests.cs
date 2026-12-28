namespace Meziantou.Framework.JavaScriptEngine.Tests;

public sealed class RegExpMatcherTests
{
    private static RegExpProgram Compile(string pattern, string flags)
    {
        Assert.True(RegExpFlagsExtensions.TryParse(flags, out var parsedFlags), "flags: " + flags);
        var program = RegExpProgram.Compile(pattern, parsedFlags, out var error);
        if (program is null)
        {
            Assert.Fail(error);
        }

        return program;
    }

    private static string?[]? Exec(string pattern, string flags, string input, int lastIndex = 0)
    {
        var program = Compile(pattern, flags);
        var captures = program.Exec(input, lastIndex, flags.Contains('y', StringComparison.Ordinal), engine: null);
        if (captures is null)
            return null;

        var result = new string?[captures.Length / 2];
        for (var i = 0; i < result.Length; i++)
        {
            var start = captures[i * 2];
            var end = captures[(i * 2) + 1];
            result[i] = start < 0 || end < 0 ? null : input[start..end];
        }

        return result;
    }

    private static int Index(string pattern, string flags, string input, int lastIndex = 0)
    {
        var captures = Compile(pattern, flags).Exec(input, lastIndex, flags.Contains('y', StringComparison.Ordinal), engine: null);
        return captures is null ? -1 : captures[0];
    }

    private static bool Test(string pattern, string flags, string input) => Exec(pattern, flags, input) is not null;

    [Theory]
    [InlineData("a|ab", "", "abc", new[] { "a" })]
    [InlineData("((a)|(ab))((c)|(bc))", "", "abc", new[] { "abc", "a", "a", null, "bc", null, "bc" })]
    [InlineData("a[a-z]{2,4}", "", "abcdefghi", new[] { "abcde" })]
    [InlineData("a[a-z]{2,4}?", "", "abcdefghi", new[] { "abc" })]
    [InlineData("(aa|aabaac|ba|b|c)*", "", "aabaac", new[] { "aaba", "ba" })]
    [InlineData("^(a+)\\1*,\\1+$", "", "aaaaaaaaaa,aaaaaaaaaaaaaaa", new[] { "aaaaaaaaaa,aaaaaaaaaaaaaaa", "aaaaa" })]
    [InlineData("(z)((a+)?(b+)?(c))*", "", "zaacbbbcac", new[] { "zaacbbbcac", "z", "ac", "a", null, "c" })]
    [InlineData("(a*)*", "", "b", new[] { "", null })]
    [InlineData("(a*)+", "", "b", new[] { "", "" })]
    [InlineData("(a*)b\\1+", "", "baaaac", new[] { "b", "" })]
    [InlineData("(?=(a+))", "", "baaabac", new[] { "", "aaa" })]
    [InlineData("(?=(a+))a*b\\1", "", "baaabac", new[] { "aba", "a" })]
    [InlineData("(.*?)a(?!(a+)b\\2c)\\2(.*)", "", "baaabaac", new[] { "baaabaac", "ba", null, "abaac" })]
    [InlineData("(a)|b", "", "b", new[] { "b", null })]
    [InlineData("(?:(a)|b)+", "", "ab", new[] { "ab", null })]
    [InlineData("(?:(a)|b)*?c", "", "abc", new[] { "abc", null })]
    [InlineData("(a)?\\1b", "", "b", new[] { "b", null })]
    [InlineData("\\1(a)", "", "aa", new[] { "a", "a" })]
    [InlineData("(a\\1)", "", "aa", new[] { "a", "a" })]
    [InlineData("(?:a?)*?b", "", "aab", new[] { "aab" })]
    [InlineData("(?:x|())*y", "", "xxy", new[] { "xxy", null })]
    [InlineData("(a|ab)(c|bcd)(d*)", "", "abcd", new[] { "abcd", "a", "bcd", "" })]
    [InlineData("x*", "", "", new[] { "" })]
    [InlineData("[^]", "", "\n", new[] { "\n" })]
    [InlineData("a{0}b", "", "ab", new[] { "b" })]
    [InlineData("(a){0}b", "", "ab", new[] { "b", null })]
    [InlineData("(?:a{2})*b", "", "aaab", new[] { "aab" })]
    [InlineData("(a{2,3})+?b", "", "aaaaab", new[] { "aaaaab", "aa" })]
    [InlineData("(?:(?=(abc)))a", "", "abc", new[] { "a", "abc" })]
    [InlineData("(?:(?=(abc)))?a", "", "abc", new[] { "a", null })]
    [InlineData("(?:(?=(abc))){1,1}a", "", "abc", new[] { "a", "abc" })]
    [InlineData("(?:(?=(abc))){0,1}a", "", "abc", new[] { "a", null })]
    [InlineData("(a?b??)*", "", "ab", new[] { "ab", "b" })]
    [InlineData("(?:(?:(?<x>a)|(?<x>b)|c)\\k<x>){2}", "", "aac", new[] { "aac", null, null })]
    [InlineData("(?:(?<x>a)|(?<y>a)(?<x>b))(?:(?<z>c)|(?<z>d))", "", "abc", new[] { "abc", null, "a", "b", "c", null })]
    public void Exec_SpecificationExamples(string pattern, string flags, string input, string?[] expected)
    {
        Assert.Equal(expected, Exec(pattern, flags, input));
    }

    [Theory]
    [InlineData("(?<=\\$)\\d+(\\.\\d*)?", "", "$10.53", new[] { "10.53", ".53" })]
    [InlineData("(?<!\\$)\\d+(?:\\.\\d*)", "", "$10.53 \u20AC9.25", new[] { "0.53" })]
    [InlineData("(?<=(\\d+)(\\d+))$", "", "1053", new[] { "", "1", "053" })]
    [InlineData("(?<=(\\d+?)(\\d+?))$", "", "1053", new[] { "", "5", "3" })]
    [InlineData("(?<=\\1(a))b", "", "aab", new[] { "b", "a" })]
    [InlineData("(?<=(a)\\1)b", "", "aab", new[] { "b", "a" })]
    [InlineData("(?<=([ab])+)c", "", "abc", new[] { "c", "a" })]
    [InlineData("(?<!abc)\\w\\w\\w", "", "abcdef", new[] { "abc" })]
    [InlineData("(?<=^abc)def", "", "abcdef", new[] { "def" })]
    [InlineData("(?<=a(?=b))b", "", "ab", new[] { "b" })]
    [InlineData("(?<=\\u{1F600})x", "u", "\uD83D\uDE00x", new[] { "x" })]
    [InlineData("(?<=.)x", "u", "\uD83D\uDE00x", new[] { "x" })]
    [InlineData("(?<=^.)x", "u", "\uD83D\uDE00x", new[] { "x" })]
    [InlineData("(?<=^.*)x", "u", "\uD83D\uDE00\uD83D\uDE00x", new[] { "x" })]
    [InlineData("(?<=(?<a>\\w){3})f", "", "abcdef", new[] { "f", "c" })]
    public void Exec_Lookbehind(string pattern, string flags, string input, string?[] expected)
    {
        Assert.Equal(expected, Exec(pattern, flags, input));
    }

    [Theory]
    [InlineData("(?<!(^|[ab]))\\w{2}", "", "abcdefg", new[] { "de", null })]
    [InlineData("(?<!(a))b", "", "ab cb", new[] { "b", null })]
    [InlineData("(?=(a))a|b", "", "b", new[] { "b", null })]
    [InlineData("(?!(a))b\\1", "", "b", new[] { "b", null })]
    public void Exec_NegativeAssertionsUndoCaptures(string pattern, string flags, string input, string?[] expected)
    {
        Assert.Equal(expected, Exec(pattern, flags, input));
    }

    [Theory]
    [InlineData("[a-z]", "i", "K", true)]
    [InlineData("[a-z]", "i", "\u212A", false)] // the Kelvin sign is not matched without the "u" flag
    [InlineData("[a-z]", "iu", "\u212A", true)]
    [InlineData("[a-z]", "iv", "\u212A", true)]
    [InlineData("\u212A", "i", "k", false)]
    [InlineData("\u212A", "iu", "k", true)]
    [InlineData("\u212A", "iu", "K", true)]
    [InlineData("\u017F", "i", "s", false)]
    [InlineData("\u017F", "iu", "S", true)]
    [InlineData("\u00DF", "i", "SS", false)]
    [InlineData("\u00DF", "iu", "\u1E9E", true)]
    [InlineData("\u00DF", "i", "\u1E9E", false)]
    [InlineData("[\u03C9]", "iu", "\u2126", true)]
    [InlineData("[\u03C9]", "i", "\u2126", false)]
    [InlineData("\u03C3", "i", "\u03C2", true)]
    [InlineData("[^a]", "i", "A", false)]
    [InlineData("[^a]", "iu", "A", false)]
    [InlineData("[^a]", "iv", "A", false)]
    [InlineData("\\w", "iu", "\u017F", true)]
    [InlineData("\\w", "i", "\u017F", false)]
    [InlineData("\\W", "iu", "\u017F", false)]
    [InlineData("\\W", "iu", "S", false)]
    [InlineData("[\\W]", "iv", "\u017F", false)]
    [InlineData("[^\\W]", "iu", "\u017F", true)]
    [InlineData("\\bx", "iu", "\u017Fx", false)]
    [InlineData("\\bx", "i", "\u017Fx", true)]
    [InlineData("\\u{10400}", "iu", "\uD801\uDC28", true)]
    [InlineData("[\\u{10400}-\\u{10410}]", "iu", "\uD801\uDC28", true)]
    [InlineData("(a)\\1", "i", "aA", true)]
    [InlineData("(\\u{10400})\\1", "iu", "\uD801\uDC00\uD801\uDC28", true)]
    [InlineData("\\p{Lu}", "iu", "a", true)]
    [InlineData("\\P{Lu}", "iu", "A", true)]
    [InlineData("\\p{Lowercase}", "iu", "A", true)]
    [InlineData("\\P{Lu}", "iv", "c", false)]
    [InlineData("\\P{Lu}", "iv", "C", false)]
    [InlineData("\\P{Lu}", "iv", "1", true)]
    [InlineData("\\P{gc=Lu}", "iv", "c", false)]
    [InlineData("[^\\p{Lu}]", "iv", "c", false)]
    [InlineData("[^\\p{Lu}]", "iv", "C", false)]
    [InlineData("[^\\p{gc=Lu}]", "iv", "c", false)]
    [InlineData("[^\\P{Lu}]", "iv", "c", true)]
    [InlineData("[\\p{Lu}&&[^c]]", "iv", "C", false)]
    [InlineData("[\\p{Lu}&&[^c]]", "iv", "d", true)]
    [InlineData("[[a-z]--\\p{Lu}]", "iv", "c", false)]
    [InlineData("[\\p{Lu}--[A-Z]]", "iv", "a", false)]
    [InlineData("[\\p{Lowercase}--[a-z]]", "iv", "A", false)]
    [InlineData("i", "i", "\u0130", false)]
    [InlineData("\u0131", "i", "I", false)]
    [InlineData("\u01C5", "i", "\u01C4", true)]
    [InlineData("\u01C5", "i", "\u01C6", true)]
    [InlineData("\u0390", "iu", "\u1FD3", true)]
    [InlineData("\u0390", "i", "\u1FD3", false)]
    public void Test_IgnoreCase(string pattern, string flags, string input, bool expected)
    {
        Assert.Equal(expected, Test(pattern, flags, input));
    }

    [Theory]
    [InlineData("(?i:a)b", "", "Ab", true)]
    [InlineData("(?i:a)b", "", "AB", false)]
    [InlineData("(?-i:a)b", "i", "aB", true)]
    [InlineData("(?-i:a)b", "i", "AB", false)]
    [InlineData("(?m:^b)", "", "a\nb", true)]
    [InlineData("^b", "", "a\nb", false)]
    [InlineData("(?s:.)", "", "\n", true)]
    [InlineData("(?-s:.)", "s", "\n", false)]
    [InlineData("(?i:\\bk)", "u", "\u017Fk", false)]
    [InlineData("(?i:\\Bk)", "u", "\u017Fk", true)]
    [InlineData("(?i:(a))\\1", "", "aA", false)]
    [InlineData("(a)(?i:\\1)", "", "aA", true)]
    public void Test_Modifiers(string pattern, string flags, string input, bool expected)
    {
        Assert.Equal(expected, Test(pattern, flags, input));
    }

    [Theory]
    [InlineData("^.$", "u", "\uD83D\uDE00", true)]
    [InlineData("^.$", "", "\uD83D\uDE00", false)]
    [InlineData("^..$", "", "\uD83D\uDE00", true)]
    [InlineData("\\uD83D", "u", "\uD83D\uDE00", false)]
    [InlineData("\\uD83D", "", "\uD83D\uDE00", true)]
    [InlineData("\\udf06", "u", "\uD834\uDF06", false)]
    [InlineData("^[\\uD83D\\uDE00]$", "u", "\uD83D\uDE00", true)]
    [InlineData("^[\\uD83D\\uDE00]$", "", "\uD83D\uDE00", false)]
    [InlineData("^[\\uD83D\\uDE00]{2}$", "", "\uD83D\uDE00", true)]
    [InlineData("^\\S$", "u", "\uD83D\uDE00", true)]
    [InlineData("^[^x]$", "u", "\uD83D\uDE00", true)]
    [InlineData("^\\W$", "u", "\uD83D\uDE00", true)]
    [InlineData("^\\uD83D\\uDE00$", "u", "\uD83D\uDE00", true)]
    [InlineData("^[\\u{1F600}-\\u{1F64F}]+$", "u", "\uD83D\uDE00\uD83D\uDE4F", true)]
    [InlineData("^\\p{Emoji_Presentation}$", "u", "\uD83D\uDE00", true)]
    [InlineData("^.+?$", "u", "\uD83D\uDE00\uD83D\uDE00", true)]
    [InlineData("^(.)\\1$", "u", "\uD83D\uDE00\uD83D\uDE00", true)]
    [InlineData("\\uDE00", "u", "\uD83D\uDE00", false)]
    [InlineData("(\\uD83D)\\uDE00", "", "\uD83D\uDE00", true)]
    public void Test_Unicode(string pattern, string flags, string input, bool expected)
    {
        Assert.Equal(expected, Test(pattern, flags, input));
    }

    [Fact]
    public void Test_LoneSurrogates()
    {
        // Not in InlineData: the attribute data is encoded as UTF-8, which does not keep a lone surrogate
        Assert.True(Test("\\uD83D", "u", "\uD83Dx"));
        Assert.True(Test("\\uDE00", "u", "x\uDE00"));
        Assert.True(Test("^.$", "u", "\uDE00"));
        Assert.True(Test("^[^x]$", "u", "\uD83D"));
        Assert.Equal(["\uD83D", "\uD83D"], Exec("(.)", "u", "\uD83D\uD83D"));
        Assert.Equal(-1, Index("\\uD83D", "u", "\uD83D\uD83D\uDE00", 1));
        Assert.Equal(-1, Index("\\uD83D$", "u", "\uD83D\uD83D\uDE00"));
    }

    [Fact]
    public void Exec_UnicodeBackreferenceDoesNotSplitAPair()
    {
        // \1 is a lone high surrogate: it must not match the first half of the pair
        Assert.Null(Exec("(\\uD83D)x?\\1", "u", "\uD83D\uD83D\uDE00"));
        Assert.Equal(["\uD83D\uD83D", "\uD83D"], Exec("(\\uD83D)x?\\1", "u", "\uD83D\uD83Dx"));
    }

    [Fact]
    public void Exec_UnicodeLastIndexInsideAPair()
    {
        // The character of element lastIndex is the pair: the match starts with it
        var captures = Compile(".", "gu").Exec("\uD834\uDF06", 1, sticky: false, engine: null);
        Assert.NotNull(captures);
        Assert.Equal(0, captures[0]);
        Assert.Equal(2, captures[1]);
        Assert.Null(Compile("\\udf06", "u").Exec("\uD834\uDF06", 1, sticky: false, engine: null));
    }

    [Theory]
    [InlineData("[\\p{RGI_Emoji_Flag_Sequence}]", "v", "\uD83C\uDDEB\uD83C\uDDF7", "\uD83C\uDDEB\uD83C\uDDF7")]
    [InlineData("\\p{RGI_Emoji}", "v", "\uD83D\uDC68\u200D\u2764\uFE0F\u200D\uD83D\uDC68", "\uD83D\uDC68\u200D\u2764\uFE0F\u200D\uD83D\uDC68")]
    [InlineData("\\p{Emoji_Keycap_Sequence}", "v", "#\uFE0F\u20E3", "#\uFE0F\u20E3")]
    [InlineData("\\p{Basic_Emoji}", "v", "\u231A", "\u231A")]
    [InlineData("[\\q{abc|ab}]", "v", "abc", "abc")]
    [InlineData("[\\q{ab|abc}]", "v", "abc", "abc")]
    [InlineData("[\\q{}a]", "v", "b", "")]
    [InlineData("[\\q{a\\|b}]", "v", "a|b", "a|b")]
    [InlineData("[\\q{\\u{1F600}x}]", "v", "\uD83D\uDE00x", "\uD83D\uDE00x")]
    [InlineData("[[a-z]--[aeiou]]+", "v", "abcde", "bcd")]
    [InlineData("[\\w&&\\d]+", "v", "ab12", "12")]
    [InlineData("[^\\d]+", "v", "12ab", "ab")]
    [InlineData("[[^\\d]&&[a-c]]+", "v", "12abcd", "abc")]
    [InlineData("[\\q{ABC}]", "iv", "abc", "abc")]
    [InlineData("[\\q{ABC}--\\q{abc}]", "iv", "abc", null)]
    [InlineData("[\\p{ASCII}--\\p{Lowercase}]+", "v", "ABc", "AB")]
    [InlineData("[[a-c]&&b]", "v", "abc", "b")]
    [InlineData("[\\q{abc|a}--\\q{abc}]", "v", "abc", "a")]
    public void Exec_UnicodeSets(string pattern, string flags, string input, string? expected)
    {
        Assert.Equal(expected, Exec(pattern, flags, input)?[0]);
    }

    [Fact]
    public void Exec_UnicodeSetsIgnoreCase_ManyPropertiesOfStrings()
    {
        // Each \p{RGI_Emoji} is an alternation of thousands of strings, and each character of a string is matched
        // ignoring case: the case equivalents of a character are found without walking all the case-folding classes
        const int Count = 20;
        var pattern = string.Concat(Enumerable.Repeat("\\p{RGI_Emoji}", Count));
        var input = string.Concat(Enumerable.Repeat("👨‍❤️‍👨⌚", Count / 2));
        Assert.Equal(input, Exec(pattern, "iv", input)?[0]);
    }

    [Theory]
    [InlineData(new[] { 'k', 'k' }, true, new[] { 'K', 'K', 'k', 'k', 'K', 'K' })]
    [InlineData(new[] { 'k', 'k' }, false, new[] { 'K', 'K', 'k', 'k' })]
    [InlineData(new[] { 's', 's' }, true, new[] { 'S', 'S', 's', 's', 'ſ', 'ſ' })]
    [InlineData(new[] { 'a', 'c', 'x', 'z' }, true, new[] { 'A', 'C', 'X', 'Z', 'a', 'c', 'x', 'z' })]
    [InlineData(new[] { '0', '9', 'A', 'c' }, false, new[] { '0', '9', 'A', 'z' })]
    [InlineData(new[] { '0', '9', '⌚', '⌚' }, true, new[] { '0', '9', '⌚', '⌚' })]
    public void AddCaseEquivalents(char[] ranges, bool unicode, char[] expected)
    {
        var set = new CodePointSet();
        for (var i = 0; i < ranges.Length; i += 2)
        {
            set.AddRange(ranges[i], ranges[i + 1]);
        }

        Assert.Equal(expected.Select(c => (int)c), RegExpCaseFolding.AddCaseEquivalents(set, unicode).ToRangeArray());
    }

    [Fact]
    public void Exec_NamedGroups()
    {
        var program = Compile("(?<year>\\d{4})-(?<month>\\d{2})", "");
        Assert.True(program.HasNamedGroups);
        Assert.Equal([null, "year", "month"], program.GroupNames);
        Assert.Equal(["2020-12", "2020", "12"], Exec("(?<year>\\d{4})-(?<month>\\d{2})", "", "x2020-12"));
        Assert.Equal(["aa", "a"], Exec("(?<a>.)\\k<a>", "", "baa"));
        Assert.Equal(["k<a>"], Exec("\\k<a>", "", "k<a>"));
    }

    [Fact]
    public void Exec_DuplicateNamedGroups()
    {
        Assert.Equal(["y", null, "y"], Exec("(?<a>x)|(?<a>y)", "", "y"));
        Assert.Equal(["yy", null, "y"], Exec("(?:(?<a>x)|(?<a>y))\\k<a>", "", "yy"));
        Assert.Equal(["xx", "x", null], Exec("(?:(?<a>x)|(?<a>y))\\k<a>", "", "xx"));
        Assert.Null(Exec("(?:(?<a>x)|(?<a>y))\\k<a>", "", "xy"));
        Assert.Equal(["b", null, null, "b"], Exec("(?:(?:(?<a>x)|(?<a>y))\\k<a>)?b(?<=(?<b>b))", "", "bab"));
    }

    [Theory]
    [InlineData("a", "y", "ba", 0, -1)]
    [InlineData("a", "y", "ba", 1, 1)]
    [InlineData("a", "g", "ba", 0, 1)]
    [InlineData("a", "g", "ba", 2, -1)]
    [InlineData("^a", "gy", "aa", 1, -1)]
    [InlineData("^a", "gmy", "a\na", 2, 2)]
    [InlineData("", "g", "ab", 2, 2)]
    [InlineData("b", "", "abcb", 0, 1)]
    [InlineData("b|c", "", "abcb", 2, 2)]
    [InlineData("[bc]", "", "abcb", 3, 3)]
    [InlineData("\\u{1F600}", "u", "x\uD83D\uDE00", 0, 1)]
    public void Exec_LastIndexAndSticky(string pattern, string flags, string input, int lastIndex, int expectedIndex)
    {
        Assert.Equal(expectedIndex, Index(pattern, flags, input, lastIndex));
    }

    [Theory]
    [InlineData("^b", "m", "a\nb", 2)]
    [InlineData("a$", "m", "a\nb", 0)]
    [InlineData("a$", "", "a\nb", -1)]
    [InlineData("^b", "m", "a\u2028b", 2)]
    [InlineData("^b", "m", "a\u2029b", 2)]
    [InlineData("^b", "m", "a\rb", 2)]
    [InlineData("^b", "m", "a\u0085b", -1)]
    [InlineData(".", "", "\n\r\u2028\u2029a", 4)]
    [InlineData(".", "s", "\n", 0)]
    [InlineData("\\bb", "", "a b", 2)]
    [InlineData("\\Bb", "", "a bab", 4)]
    [InlineData("\\s", "", "a\uFEFFb", 1)]
    [InlineData("\\s", "", "a\u0085b", -1)]
    [InlineData("\\s", "", "a\u3000b", 1)]
    [InlineData("\\S", "", "\u00A0a", 1)]
    public void Exec_Assertions(string pattern, string flags, string input, int expectedIndex)
    {
        Assert.Equal(expectedIndex, Index(pattern, flags, input));
    }

    // A failed match of a leading greedy loop skips the run of characters the loop consumed
    [Theory]
    [InlineData("\\s+$", "", "   x  ", 0, "  ")]
    [InlineData("\\s+$", "", "   x", 0, null)]
    [InlineData("\\s+$", "m", "  x  \n y", 0, "  ")]
    [InlineData("\\s*$", "", "  x", 0, "")]
    [InlineData("\\s+$", "y", "  x", 1, null)]
    [InlineData("\\s+$", "y", "x  ", 1, "  ")]
    [InlineData("\\s+$", "g", "  x  ", 1, "  ")]
    [InlineData("a*b", "", "aaaac", 0, null)]
    [InlineData("a*b", "", "aacab", 0, "ab")]
    [InlineData("a{2,}b", "", "abaab", 0, "aab")]
    [InlineData("a+(?<=ba+)c", "", "aaabaac", 0, "aac")]
    [InlineData("a+(?=(c))\\1", "", "aaabaac", 0, "aac")]
    [InlineData("[a-z]+\\d", "", "abc def1", 0, "def1")]
    [InlineData("\\u{1F600}+$", "u", "\U0001F600\U0001F600x\U0001F600", 0, "\U0001F600")]
    [InlineData(".+$", "u", "\U0001F600\U0001F600\nx", 0, "x")]
    [InlineData("k+$", "iu", "kKKx", 0, null)]
    [InlineData("k+$", "iu", "xkKK", 0, "kKK")]
    [InlineData("\\d+(?:px|em)", "", "12 34pt 56em", 0, "56em")]
    [InlineData("\\s+?$", "", "   x  ", 0, "  ")]
    [InlineData("\\s*?$", "", "  x", 0, "")]
    [InlineData("a{2,}?b", "", "abaab", 0, "aab")]
    [InlineData("a+?(?<=ba+)c", "", "aaabaac", 0, "aac")]
    [InlineData("(a+)(?<=ba+)c", "", "aaabaac", 0, "aac")]
    [InlineData("(a+)(?<!^a+)$", "", "aaxaa", 0, "aa")]
    [InlineData("(a+)(?<!^a+)$", "", "aa", 0, null)]
    [InlineData("(a+)b|(a+)c", "", "aaac", 0, "aaac")]
    [InlineData("(\\s+)$", "y", "  x", 1, null)]
    [InlineData("(\\s+)$", "gy", "x  ", 1, "  ")]
    [InlineData("(\\u{1F600}+)$", "u", "\U0001F600\U0001F600x\U0001F600", 0, "\U0001F600")]
    [InlineData("(?<x>a+)\\k<x>b", "", "aaab", 0, "aab")]
    public void Exec_LeadingGreedyLoop(string pattern, string flags, string input, int lastIndex, string? expected)
    {
        var captures = Exec(pattern, flags, input, lastIndex);
        Assert.Equal(expected, captures?[0]);
    }

    [Theory]
    [InlineData("(\\s+)$", "", "  x  ", new[] { "  ", "  " })]
    [InlineData("(a+)b", "", "aaac aab", new[] { "aab", "aa" })]
    [InlineData("((a+))b", "", "aaac aab", new[] { "aab", "aa", "aa" })]
    [InlineData("((a+?)(a*))b", "d", "aaac aab", new[] { "aab", "aa", "a", "a" })]
    [InlineData("((a+)c)+b", "", "aac aacacb", new[] { "aacacb", "ac", "a" })]
    [InlineData("(a+)\\1b", "", "caaab", new[] { "aab", "a" })]
    [InlineData("(a+)(?=\\1b)", "", "caaab", new[] { "a", "a" })]
    [InlineData("(a+)(?<!^\\1)b", "", "aaab", new[] { "aab", "aa" })]
    public void Exec_LeadingGreedyLoopCaptures(string pattern, string flags, string input, string[] expected)
    {
        Assert.Equal(expected, Exec(pattern, flags, input));
    }

    // A loop at the start of the pattern, in groups or not, is tried once per run: the match took a time quadratic in the
    // length of the run
    [Theory]
    [InlineData("\\s+$")]
    [InlineData("\\s+?$")]
    [InlineData("(\\s+)$")]
    [InlineData("(\\s+?)$")]
    [InlineData("((\\s{2,}))$")]
    [InlineData("(?<a>(?<b>\\s*))c")]
    [InlineData("(\\s+)(?<!x)$")]
    public void Exec_LeadingLoopIsLinear(string pattern)
    {
        const int Length = 400_000;
        var input = "a" + new string(' ', Length) + "b";
        using var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromSeconds(20) });
        foreach (var flags in new[] { "", "u" })
        {
            Assert.Null(Compile(pattern, flags).Exec(input, 0, sticky: false, engine));
        }
    }

    // The searches of a prefix or of the first characters scan the input in chunks of 16384 code units
    [Fact]
    public void Exec_SearchAcrossScanChunks()
    {
        foreach (var start in new[] { 16370, 32755, 49140 })
        {
            for (var n = start; n < start + 30; n++)
            {
                var padding = new string('x', n);
                Assert.Equal(n, Index("ab", "", padding + "ab"));
                Assert.Equal(n, Index("abcdef", "", padding + "abcdef"));
                Assert.Equal(n, Index("abc", "i", padding + "aBC"));
                Assert.Equal(n, Index("[ab]", "", padding + "b"));
                Assert.Equal(n, Index("[ab]", "u", padding + "b"));
                Assert.Equal(n, Index("[^x]", "", padding + "y"));
                Assert.Equal(-1, Index("ab", "", padding + "a"));
                Assert.Equal(-1, Index("[ab]", "", padding));

                // Under "u", a low surrogate of a pair is not the start of a character
                Assert.Equal(n + 2, Index("\\uDE00", "u", padding + "😀\uDE00"));
                Assert.Equal(n + 1, Index("\\uDE00", "", padding + "😀\uDE00"));
            }
        }
    }

    // A case-insensitive literal prefix is searched with OrdinalIgnoreCase when its characters have only ASCII case
    // equivalents
    [Theory]
    [InlineData("hello", "i", "xxHeLLo", 2)]
    [InlineData("hello", "iu", "xxHeLLo", 2)]
    [InlineData("1-ab", "i", "x1-aB", 1)]
    [InlineData("abé", "i", "xABÉ", 1)]
    [InlineData("éab", "i", "xÉAB", 1)]
    [InlineData("kelvin", "i", "Kelvin", -1)]
    [InlineData("kelvin", "iu", "Kelvin", 0)]
    [InlineData("kelvin", "iu", "xKELVIN", 1)]
    [InlineData("ask", "i", "aſk", -1)]
    [InlineData("ask", "iu", "aſk", 0)]
    [InlineData("ask", "iu", "xASK", 1)]
    [InlineData("a(?i:b)c", "", "xAbc aBc", 5)]
    [InlineData("a(?-i:b)c", "i", "xABC AbC", 5)]
    [InlineData("Été", "i", "éTÉ", 0)]
    [InlineData("😀a", "iu", "x😀A", 1)]
    public void Exec_IgnoreCasePrefix(string pattern, string flags, string input, int expectedIndex)
    {
        Assert.Equal(expectedIndex, Index(pattern, flags, input));
    }

    // A greedy loop of a class of code units searches the end of its run with a vectorized search
    [Theory]
    [InlineData("\\w+", "", "  abcdefghij_klmn op", "abcdefghij_klmn")]
    [InlineData("\\S+", "", "   abcdefghijk  ", "abcdefghijk")]
    [InlineData("[^a-z]+", "", "abc1234567890xyz", "1234567890")]
    [InlineData("[^\"]*\"", "", "aaaaaaaaaaaaaaaaaa\"b", "aaaaaaaaaaaaaaaaaa\"")]
    [InlineData("[à-ÿ]+", "", "xxàáâãäåæçèéx", "àáâãäåæçèé")]
    [InlineData("[a-zĀ-Ȁ]+", "", "1abŐőcdȀefȁ", "abŐőcdȀef")]
    [InlineData("[a-z]+", "i", "1abCDEFGhijKLM2", "abCDEFGhijKLM")]
    [InlineData("[\\s\\S]+", "", "abcdefghij", "abcdefghij")]
    [InlineData("[^\\s\\S]+", "", "abcdefghij", null)]
    public void Exec_ClassRuns(string pattern, string flags, string input, string? expected)
    {
        Assert.Equal(expected, Exec(pattern, flags, input)?[0]);
    }

    [Theory]
    [InlineData("\\8", "", "8", new[] { "8" })]
    [InlineData("\\9", "", "9", new[] { "9" })]
    [InlineData("[\\8]", "", "8", new[] { "8" })]
    [InlineData("\\10", "", "\b", new[] { "\b" })]
    [InlineData("\\377", "", "\u00FF", new[] { "\u00FF" })]
    [InlineData("\\400", "", " 0", new[] { " 0" })]
    [InlineData("\\0", "", "\0", new[] { "\0" })]
    [InlineData("[\\1]", "", "\u0001", new[] { "\u0001" })]
    [InlineData("\\c", "", "\\c", new[] { "\\c" })]
    [InlineData("\\c1", "", "\\c1", new[] { "\\c1" })]
    [InlineData("[\\c]+", "", "c\\", new[] { "c\\" })]
    [InlineData("[\\c1]", "", "\u0011", new[] { "\u0011" })]
    [InlineData("[\\c_]", "", "\u001F", new[] { "\u001F" })]
    [InlineData("\\cJ", "", "\n", new[] { "\n" })]
    [InlineData("\\c*", "", "\\ccc", new[] { "\\ccc" })]
    [InlineData("[\\c-]+", "", "c-\\", new[] { "c-\\" })]
    [InlineData("[\\c*]+", "", "*\\c", new[] { "*\\c" })]
    [InlineData("[\\cJ-\\cM]", "", "\u000B", new[] { "\u000B" })]
    [InlineData("[\\c\\d]+", "", "5c\\", new[] { "5c\\" })]
    [InlineData("\\cj", "", "\n", new[] { "\n" })]
    [InlineData("a{", "", "a{", new[] { "a{" })]
    [InlineData("a{1", "", "a{1", new[] { "a{1" })]
    [InlineData("{}", "", "{}", new[] { "{}" })]
    [InlineData("]", "", "]", new[] { "]" })]
    [InlineData("x{1,2}{", "", "xx{", new[] { "xx{" })]
    [InlineData("\\a", "", "a", new[] { "a" })]
    [InlineData("\\x4", "", "x4", new[] { "x4" })]
    [InlineData("\\u12", "", "u12", new[] { "u12" })]
    [InlineData("[\\d-a]+", "", "1-a", new[] { "1-a" })]
    [InlineData("[a-\\d]+", "", "1-a", new[] { "1-a" })]
    [InlineData("(?=a)*a", "", "a", new[] { "a" })]
    [InlineData("(?!a)+b", "", "b", new[] { "b" })]
    [InlineData("\\k", "", "k", new[] { "k" })]
    [InlineData("\\2(a)", "", "\u0002a", new[] { "\u0002a", "a" })]
    public void Exec_AnnexB(string pattern, string flags, string input, string?[] expected)
    {
        Assert.Equal(expected, Exec(pattern, flags, input));
    }

    [Theory]
    [InlineData("(", "")]
    [InlineData("a**", "")]
    [InlineData("[z-a]", "")]
    [InlineData("a{2,1}", "")]
    [InlineData("\\p{Foo}", "u")]
    [InlineData("\\p{WSpace}", "u")]
    [InlineData("\\p{Script=Foo}", "u")]
    [InlineData("\\p{RGI_Emoji}", "u")]
    [InlineData("[^\\p{RGI_Emoji}]", "v")]
    [InlineData("\\P{RGI_Emoji}", "v")]
    [InlineData("(?<a>x)(?<a>y)", "")]
    [InlineData("\\u{110000}", "u")]
    [InlineData("\\1", "u")]
    [InlineData("\\k<a>", "u")]
    [InlineData("(?<=a)+", "")]
    [InlineData("(?=a)+", "u")]
    [InlineData("[a&&&b]", "v")]
    [InlineData("[a-z&&b]", "v")]
    [InlineData("(?ii:a)", "")]
    [InlineData("(?i-i:a)", "")]
    [InlineData("a{", "u")]
    [InlineData("]", "u")]
    [InlineData("\\c", "u")]
    [InlineData("[(]", "v")]
    [InlineData("[\\c-a]", "")]
    [InlineData("[a-\\c]", "")]
    [InlineData("[a-c&&b]", "v")]
    [InlineData("[\\q{abc}--\\q{abc}a]", "v")]
    public void Compile_SyntaxErrors(string pattern, string flags)
    {
        Assert.True(RegExpFlagsExtensions.TryParse(flags, out var parsedFlags));
        Assert.Null(RegExpProgram.Compile(pattern, parsedFlags, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Cache_SharesProgramsBetweenFlagsThatDoNotChangeTheMatcher()
    {
        var cache = new RegExpProgramCache(maxSize: 16);
        var program = cache.GetOrCompile("a+", RegExpFlags.Global, out var error);
        Assert.NotNull(program);
        Assert.Null(error);
        Assert.Same(program, cache.GetOrCompile("a+", RegExpFlags.Sticky | RegExpFlags.HasIndices, out _));
        Assert.NotSame(program, cache.GetOrCompile("a+", RegExpFlags.IgnoreCase, out _));
        Assert.NotSame(program, cache.GetOrCompile("a*", RegExpFlags.Global, out _));
    }

    [Fact]
    public void Cache_ConcurrentCallersShareTheCachedProgram()
    {
        const int ThreadCount = 8;
        const int IterationCount = 200;
        var cache = new RegExpProgramCache(maxSize: 1024);
        var programs = new RegExpProgram?[IterationCount][];
        for (var iteration = 0; iteration < IterationCount; iteration++)
        {
            programs[iteration] = new RegExpProgram?[ThreadCount];
        }

        using var barrier = new Barrier(ThreadCount);
        var threads = new Thread[ThreadCount];
        for (var i = 0; i < ThreadCount; i++)
        {
            var index = i;
            threads[i] = new Thread(() =>
            {
                for (var iteration = 0; iteration < IterationCount; iteration++)
                {
                    barrier.SignalAndWait();
                    var pattern = "(a|b)+c" + iteration.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    programs[iteration][index] = cache.GetOrCompile(pattern, RegExpFlags.None, out _);
                }
            });
            threads[i].Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        foreach (var results in programs)
        {
            Assert.NotNull(results[0]);
            foreach (var program in results)
            {
                Assert.Same(results[0], program);
            }
        }
    }

    [Fact]
    public void Cache_KeepsTheEntriesInUseWhenFull()
    {
        var cache = new RegExpProgramCache(maxSize: 8);
        var hot = cache.GetOrCompile("hot", RegExpFlags.None, out _);
        var hotIgnoreCase = cache.GetOrCompile("hot", RegExpFlags.IgnoreCase, out _);
        for (var i = 0; i < 100; i++)
        {
            cache.GetOrCompile("cold" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), RegExpFlags.None, out _);
            Assert.Same(hot, cache.GetOrCompile("hot", RegExpFlags.Global, out _));
            Assert.Same(hotIgnoreCase, cache.GetOrCompile("hot", RegExpFlags.IgnoreCase | RegExpFlags.Sticky, out _));
            Assert.True(cache.Count <= 8);
        }
    }

    [Fact]
    public void Cache_EvictsTheEntriesNotUsedWhenFull()
    {
        var cache = new RegExpProgramCache(maxSize: 4);
        var a = cache.GetOrCompile("a", RegExpFlags.None, out _);
        Assert.Same(a, cache.GetOrCompile("a", RegExpFlags.None, out _));
        for (var i = 0; i < 10; i++)
        {
            cache.GetOrCompile("b" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), RegExpFlags.None, out _);
        }

        Assert.True(cache.Count <= 4);
        Assert.NotSame(a, cache.GetOrCompile("a", RegExpFlags.None, out _));
    }

    [Fact]
    public void Cache_BoundedByTheSizeOfThePrograms()
    {
        var cache = new RegExpProgramCache(maxSize: 1000, maxWeight: 2000);
        for (var i = 0; i < 100; i++)
        {
            Assert.NotNull(cache.GetOrCompile("[a-z]+[0-9]{2}" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), RegExpFlags.None, out _));
        }

        Assert.InRange(cache.Count, 1, 30);

        // A program larger than the bound is compiled, but not cached
        var large = new string('a', 5000);
        var program = cache.GetOrCompile(large, RegExpFlags.None, out _);
        Assert.NotNull(program);
        Assert.NotSame(program, cache.GetOrCompile(large, RegExpFlags.None, out _));
    }

    // The weight is in units of 4 bytes: everything a program keeps counts, whatever the length of its code
    [Fact]
    public void Cache_WeightOfThePrograms()
    {
        (string Name, Func<int, string> CreatePattern, string Flags, int WeightPerItem)[] cases =
        [
            ("characters", count => new string('a', count), "", 1),
            ("ranges", count => "[" + string.Concat(Enumerable.Range(0, count).Select(i => (char)(0x4E00 + (i * 2)))) + "]", "", 2),
            ("classes", count => string.Concat(Enumerable.Range(0, count).Select(i => "[a" + (char)(0x4E00 + i) + "]")), "", 64),
            ("groups", count => string.Concat(Enumerable.Repeat("()", count)), "", 6),
            ("named groups", count => string.Concat(Enumerable.Range(0, count).Select(i => "(?<a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ">)")), "", 20),
            ("lookarounds", count => string.Concat(Enumerable.Repeat("(?=)", count)), "", 7),
            ("backreferences", count => "()" + string.Concat(Enumerable.Repeat("\\1", count)), "", 10),
        ];

        foreach (var (name, createPattern, flags, weightPerItem) in cases)
        {
            var small = RegExpProgramCache.GetWeight(Compile(createPattern(10), flags));
            var large = RegExpProgramCache.GetWeight(Compile(createPattern(1010), flags));
            Assert.True(large - small >= 1000 * weightPerItem, $"{name}: {small}, {large}");
        }

        // A short pattern can have thousands of ranges: the cache keeps a part of the programs
        var cache = new RegExpProgramCache(maxSize: 1000, maxWeight: 10_000);
        for (var i = 0; i < 100; i++)
        {
            Assert.NotNull(cache.GetOrCompile("\\p{L}" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), RegExpFlags.Unicode, out _));
        }

        Assert.InRange(cache.Count, 0, 10);
    }

    [Fact]
    public void Cache_InvalidPattern()
    {
        var cache = new RegExpProgramCache(maxSize: 16);
        Assert.Null(cache.GetOrCompile("(", RegExpFlags.None, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("dgimsuy")]
    [InlineData("v")]
    [InlineData("")]
    public void Flags_Valid(string flags) => Assert.True(RegExpFlagsExtensions.TryParse(flags, out _));

    [Theory]
    [InlineData("uv")]
    [InlineData("gg")]
    [InlineData("x")]
    [InlineData("G")]
    public void Flags_Invalid(string flags) => Assert.False(RegExpFlagsExtensions.TryParse(flags, out _));

    [Theory]
    [InlineData("\\p{Script=Greek}", "u", "\u03B1", true)]
    [InlineData("\\p{sc=Grek}", "u", "\u03B1", true)]
    [InlineData("\\p{Script=Latin}", "u", "\u03B1", false)]
    [InlineData("\\p{scx=Hira}", "u", "\u30FC", true)]
    [InlineData("\\p{sc=Hira}", "u", "\u30FC", false)]
    [InlineData("\\p{General_Category=Decimal_Number}", "u", "\u0661", true)]
    [InlineData("\\p{gc=Nd}", "u", "a", false)]
    [InlineData("\\p{L}", "u", "\u00E9", true)]
    [InlineData("\\p{LC}", "u", "\u01C5", true)]
    [InlineData("\\p{Cased_Letter}", "u", "\u02B0", false)]
    [InlineData("\\p{Any}", "u", "\uD83D\uDE00", true)]
    [InlineData("\\p{ASCII}", "u", "\u0080", false)]
    [InlineData("\\p{Assigned}", "u", "\u0378", false)]
    [InlineData("\\p{Cn}", "u", "\u0378", true)]
    [InlineData("\\P{Any}", "u", "a", false)]
    [InlineData("\\p{White_Space}", "u", "\u3000", true)]
    [InlineData("\\p{space}", "u", "\u3000", true)]
    [InlineData("\\p{Alpha}", "u", "\u0345", true)]
    [InlineData("\\p{Extended_Pictographic}", "u", "\u00A9", true)]
    [InlineData("\\p{punct}", "u", "!", true)]
    [InlineData("\\p{Lu}", "", "p{Lu}", true)]
    public void Test_PropertyEscapes(string pattern, string flags, string input, bool expected)
    {
        Assert.Equal(expected, Test(pattern, flags, input));
    }

    [Fact]
    public void Exec_DeepBacktrackingDoesNotOverflowTheStack()
    {
        var input = new string('a', 200_000) + "c";
        Assert.Equal(input, Exec("(a|b)*c", "", input)?[0]);
        Assert.Equal(input, Exec("(?:a|b)*c", "", input)?[0]);
        Assert.Equal(input, Exec("(?:(a)|b)*?c", "", input)?[0]);
        Assert.Equal(input, Exec("(?:a(?=a|c))*c", "", input)?[0]);
        Assert.Equal(input, Exec("(?<=^a*)c", "", input) is null ? null : input);
        Assert.Null(Exec("(a|b)*d", "", input[..2000]));
    }

    // The matcher checks the limits after a number of steps, and a step whose cost depends on the length of a capture or on
    // the number of groups counts for several ones: these matches have a few steps, and exceed the time limit
    [Fact]
    public void Exec_StepsOnLargeCapturesCheckTheLimits()
    {
        var literal = new string('a', 500_000);
        var groups = string.Concat(Enumerable.Repeat("()", 100_000));
        (string Name, string Pattern, string Input)[] cases =
        [
            ("backreference", $"({literal})\\1\\1\\1", new string('a', 2_000_000)),
            ("backreference that ignores the case", $"({literal})(?i:\\1)", new string('a', 1_000_000)),
            ("literals", $"^(?:{literal}b|{literal}c|{literal}d|{literal}e)", literal),
            ("starts", $"a(?:b|c{groups})", new string('a', 20)),
            ("iterations", $"^(?:a|b{groups})*c", "aaaa"),
            ("lookarounds", $"^(?=a|b{groups})(?=a)(?=a|b{groups})(?=a|b{groups})(?!b{groups})c", "a"),
        ];

        foreach (var (name, pattern, input) in cases)
        {
            foreach (var flags in new[] { "", "u" })
            {
                var program = Compile(pattern, flags);
                Exception? exception = null;

                // A new thread has a new matcher, that did not count any step
                var thread = new Thread(() =>
                {
                    using var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromTicks(1) });
                    exception = Record.Exception(() => program.Exec(input, 0, sticky: false, engine));
                });
                thread.Start();
                thread.Join();
                Assert.True(exception is JsTerminationException { Reason: JsTerminationReason.Timeout }, $"{name} (flags: '{flags}'): {exception}");
            }
        }
    }

    // The search of a long prefix uses smaller chunks
    [Fact]
    public void Exec_LongPrefix()
    {
        var literal = string.Concat(Enumerable.Repeat("abc", 10_000));
        foreach (var start in new[] { 0, 1, 2235, 2236, 2237, 2238, 4473, 50_000 })
        {
            var padding = new string('x', start);
            Assert.Equal(start, Index(literal, "", padding + literal + "x"));
            Assert.Equal(start, Index(literal + "d", "", padding + literal + "d"));
            Assert.Equal(start, Index(literal + "d", "i", padding + literal + "D"));
            Assert.Equal(-1, Index(literal + "d", "", padding + literal + "abc"));
        }

        // The first and the last characters of the prefix are found at each position, and its middle is not
        var half = new string('a', 3_000_000);
        var program = Compile(half + "b" + half.Replace('a', 'c'), "");
        var input = half + half + half.Replace('a', 'c') + half.Replace('a', 'c');
        using var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromMilliseconds(50) });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var exception = Assert.Throws<JsTerminationException>(() => program.Exec(input, 0, sticky: false, engine));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Elapsed: {stopwatch.Elapsed}");
    }

    [Fact]
    public void Exec_DeepNesting()
    {
        var pattern = new string('(', 200) + "a" + new string(')', 200);
        Assert.Equal("a", Exec(pattern, "", "a")?[0]);

        var tooDeep = new string('(', 100_000) + "a" + new string(')', 100_000);
        Assert.Null(RegExpProgram.Compile(tooDeep, RegExpFlags.None, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Exec_NestedPlusLoops()
    {
        // The body of a+ is emitted once: nested loops must not double the program at each level
        var pattern = string.Concat(Enumerable.Repeat("(?:a", 200)) + string.Concat(Enumerable.Repeat(")+?", 200));
        var program = Compile(pattern, "i");
        Assert.InRange(program.Code.Length, 1, 200 * 16);
        Assert.Equal(new string('A', 200), Exec(pattern, "i", new string('A', 300))?[0]);

        Assert.Equal("ababab", Exec("(?:ab)+", "", "abababa")?[0]);
        Assert.Equal("ab", Exec("(?:ab)+?", "", "abababa")?[0]);
        Assert.Equal("ababab", Exec("(?:ab)+?$", "", "ababab")?[0]);
        Assert.Equal("ababab", Exec("(?:ab)+ab", "", "abababx")?[0]);
        Assert.Equal("abcabc", Exec("(?:(?:ab)+c)+", "", "abcabcab")?[0]);
        Assert.Equal("abc", Exec("(?:(?:ab)+?c)+?", "", "abcabc")?[0]);
        Assert.Null(Exec("(?:ab)+", "", "ba"));
        Assert.Equal(4, Index("(?<=^(?:ab)+)x", "", "ababx"));
        Assert.Equal(new[] { "x", "abab" }, Exec("(?<=((?:ab)+))x", "", "cababx"));
        Assert.Equal(new[] { "x", "ab" }, Exec("(?<=((?:ab)+?))x", "", "cababx"));
        Assert.Equal(-1, Index("(?<=^(?:ab)+)x", "", "cababx"));
    }

    [Fact]
    public void Exec_LargeQuantifiers()
    {
        Assert.Equal(new string('a', 1000), Exec("a{1000}", "", new string('a', 1500))?[0]);
        Assert.Null(Exec("a{1001,}", "", new string('a', 1000)));
        Assert.Null(Exec("(?:a|b){4294967295}", "", "ab"));
        Assert.Equal("", Exec("a{0,4294967295}?", "", "aaa")?[0]);
    }

    // The mandatory iterations that match the empty string are not run one by one: the backtracking stack of these patterns exceeded its limit
    [Theory]
    [InlineData("(?:){2147483647}", "ab", new[] { "" })]
    [InlineData("(?:a?){2147483647}", "aab", new[] { "aa" })]
    [InlineData("(?:a?){2147483647,}b", "aab", new[] { "aab" })]
    [InlineData("(a?){2000000000}", "aab", new[] { "aa", "" })]
    [InlineData("(a?){2000000000}?b", "aab", new[] { "aab", "" })]
    [InlineData("(?:(a)|b|){2000000000}$", "ab", new[] { "ab", null })]
    [InlineData("(?:\\b){2000000000}a", "-a", new[] { "a" })]
    [InlineData("(?:(?=(a))){2000000000}", "-a", new[] { "", "a" })]
    [InlineData("(?:(?:a?){50000}b?){50000}", "aabab", new[] { "aabab" })]
    [InlineData("(?<=(a?){2000000000})b", "aab", new[] { "b", "" })]
    [InlineData("(?:x*){2000000000}y", "xxz", null)]
    [InlineData("(b)(?:\\1|){2000000000}c", "abbbc", new[] { "bbbc", "b" })]
    public void Exec_LargeQuantifiers_EmptyIterations(string pattern, string input, string?[]? expected)
    {
        using var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromSeconds(20) });
        foreach (var flags in new[] { "", "u" })
        {
            var captures = Compile(pattern, flags).Exec(input, 0, sticky: false, engine);
            Assert.Equal(expected, captures?.Chunk(2).Select(range => range[0] < 0 ? null : input[range[0]..range[1]]).ToArray());
        }
    }

    // The expected results are the ones of V8
    [Theory]
    [InlineData("^(?:|a|aab){2}(?=$|b)", "aab", new[] { "aab" })]
    [InlineData("^(?:|(a)){3}$", "a", new[] { "a", "a" })]
    [InlineData("^(?:(a)|){3}$", "a", new[] { "a", null })]
    [InlineData("^(?:a|()){3}\\1$", "a", new[] { "a", "" })]
    [InlineData("^(?:(a)|){2}\\1b", "aab", new[] { "aab", "a" })]
    public void Exec_EmptyIterationsBelowTheMinimum(string pattern, string input, string?[]? expected)
    {
        Assert.Equal(expected, Exec(pattern, "", input));
    }

    // The programs without the shortcuts run every iteration
    [Fact]
    public void Exec_EmptyIterationsBelowTheMinimum_MatchUnoptimizedPrograms()
    {
        string[] bodies =
        [
            "", "a?", "a??", "a*", "|a", "a|", "a||b", "(a)|", "|(a)", "(a?)", "(a??)", "(a)?", "(a)?(b)?", "(|a)(b|)", "a|(b)|", "a|b?", "ab|a|", "ab|b|a|", "|ab|b", "(ab|a|)b?",
            "\\b", "\\b|a", "a|\\b", "^", "^|a", "(?=a)", "(?=(a))", "(?=(a)|)", "(?!a)", "(?!a)|a", "(?:(?=(a))|b)?", "(?<=a)|a", "(?<=(a)|)a?", "(?:a?){2}", "(?:(a)?){2,3}", "(?:a|){2}b?", "(?:(a)|b|){3}",
            "\\1", "\\1|", "\\1|a", "(a?)\\1", "(a|)\\2?", "(?:\\1|(a))?", "()", "()|a", "a|()",
        ];
        string[] quantifiers = ["{2}", "{3}", "{4}", "{2}?", "{3,}", "{3,}?", "{2,3}", "{3,5}", "{3,5}?"];
        string[] contexts = ["%", "^%$", "^%b", "%(?=$|b)", "(b|)%\\1$", "^%\\1b", "(?<=%)b", "(?<=^%)b", "(?:%b|a)*$", "(?=%b)a", "^(?:%|.)c"];
        string[] inputs = ["", "a", "b", "aab", "abab", "baac", "aaaaab", "abbaab"];
        var comparisons = 0;
        foreach (var body in bodies)
        {
            foreach (var quantifier in quantifiers)
            {
                foreach (var context in contexts)
                {
                    var pattern = context.Replace("%", $"(?:{body}){quantifier}", StringComparison.Ordinal);
                    var optimized = RegExpProgram.Compile(pattern, RegExpFlags.None, out _)!;
                    var unoptimized = RegExpProgram.CompileUnoptimized(pattern, RegExpFlags.None, out _)!;
                    foreach (var input in inputs)
                    {
                        comparisons++;
                        var expected = unoptimized.Exec(input, 0, sticky: false, engine: null);
                        var actual = optimized.Exec(input, 0, sticky: false, engine: null);
                        Assert.True(expected is null ? actual is null : actual is not null && expected.AsSpan().SequenceEqual(actual), $"/{pattern}/ on \"{input}\"");
                    }
                }
            }
        }

        Assert.Equal(bodies.Length * quantifiers.Length * contexts.Length * inputs.Length, comparisons);
    }

    /// <summary>
    /// Replays random patterns and subjects whose results were recorded with V8 (node 24): see <c>Corpus/RegExpV8.md</c>.
    /// The engine runs <c>Corpus/RegExpV8.run.js</c>, the script that recorded them, and compares the results: the
    /// SyntaxErrors, exec (the index, the captures, the groups, the indices and lastIndex), split and replace.
    /// </summary>
    [Fact]
    public void Exec_MatchesV8() => AssertMatchesCorpus("Meziantou.Framework.JavaScriptEngine.Tests.Corpus.RegExpV8.jsonl", minimumSubjects: 25_000);

    /// <summary>
    /// Replays the patterns and the subjects of the test suite of PCRE, as V8 ported them to JavaScript, with the results
    /// of V8 (node 24): see <c>Corpus/RegExpPcre.md</c>.
    /// </summary>
    [Fact]
    public void Exec_MatchesV8OnPcreTests() => AssertMatchesCorpus("Meziantou.Framework.JavaScriptEngine.Tests.Corpus.RegExpPcre.jsonl", minimumSubjects: 3_000);

    private static void AssertMatchesCorpus(string resourceName, int minimumSubjects)
    {
        var script = ReadResource("Corpus.RegExpV8.run.js");
        var lines = ReadResource(resourceName).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var subjects = 0;
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Parallel.ForEach(lines.Chunk(200), chunk =>
        {
            // A match that backtracks too long fails the test instead of hanging it
            using var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromSeconds(10) });
            var realm = engine.CreateRealm();
            realm.Execute(script);
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("corpus", string.Join('\n', chunk));
            }

            try
            {
                using var result = System.Text.Json.JsonDocument.Parse(realm.Execute("JSON.stringify(checkRegExpCorpus(corpus))").AsString());
                Interlocked.Add(ref subjects, result.RootElement.GetProperty("subjects").GetInt32());
                foreach (var failure in result.RootElement.GetProperty("failures").EnumerateArray())
                {
                    failures.Enqueue(failure.GetString()!);
                }
            }
            catch (JsTerminationException exception)
            {
                failures.Enqueue($"{exception.Message} in the lines from {chunk[0]}");
            }
        });

        if (!failures.IsEmpty)
        {
            Assert.Fail($"{failures.Count} differences:\n" + string.Join('\n', failures.Order(StringComparer.Ordinal).Take(50)));
        }

        Assert.InRange(subjects, minimumSubjects, int.MaxValue);
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(RegExpMatcherTests).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Missing the resource " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void CompileUnoptimized_UsesNoShortcut()
    {
        Assert.True(RegExpFlagsExtensions.TryParse("", out var flags));
        var optimized = RegExpProgram.Compile("abc+d", flags, out _)!;
        var unoptimized = RegExpProgram.CompileUnoptimized("abc+d", flags, out _)!;
        Assert.Equal("ab", optimized.Search.Prefix);
        Assert.Single(optimized.Strings);
        Assert.Null(unoptimized.Search.Prefix);
        Assert.Null(unoptimized.Search.FirstCharacters);
        Assert.Empty(unoptimized.Strings);
        Assert.Equal(2, unoptimized.RegisterCount); // the counter of the general RepeatMatcher of c+
        Assert.Equal([2, 7], unoptimized.Exec("xxabccd", 0, sticky: false, engine: null));
        Assert.Null(RegExpProgram.CompileUnoptimized("(", flags, out var error));
        Assert.NotNull(error);
    }

    /// <summary>
    /// The minimum of the quantifier is clamped to 2^31 - 1: the program does not run the iterations that match the empty
    /// string, and the unoptimized program, which runs them all, stops at the limit of the backtracking stack.
    /// </summary>
    [Fact]
    public void Exec_HugeMinimumOfEmptyIterations_DoesNotFillTheStack()
    {
        const string Pattern = "(\u03C3+(?<n1>(?:){27777777777777777777771,}))]";
        var optimized = RegExpProgram.Compile(Pattern, RegExpFlags.None, out _)!;
        var unoptimized = RegExpProgram.CompileUnoptimized(Pattern, RegExpFlags.None, out _)!;

        Assert.Equal([1, 4, 1, 3, 3, 3], optimized.Exec("C\u03C3\u03C3]", 0, sticky: false, engine: null));
        Assert.Null(optimized.Exec("C\u03C3kb", 0, sticky: false, engine: null));
        var exception = Assert.Throws<InvalidOperationException>(() => unoptimized.Exec("C\u03C3\u03C3]", 0, sticky: false, engine: null));
        Assert.Equal(RegExpRunner.StackLimitMessage, exception.Message);
    }

    /// <summary>
    /// Compares the programs with and without the shortcuts of the matchers (<see cref="RegExpProgram.CompileUnoptimized"/>)
    /// on the patterns and the subjects of the corpora, from several positions, with and without the sticky mode.
    /// </summary>
    [Fact]
    public void Exec_UnoptimizedProgramsMatchOptimizedPrograms()
    {
        var lines = ReadResource("Meziantou.Framework.JavaScriptEngine.Tests.Corpus.RegExpV8.jsonl").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Concat(ReadResource("Meziantou.Framework.JavaScriptEngine.Tests.Corpus.RegExpPcre.jsonl").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
        var comparisons = 0;
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Parallel.ForEach(lines.Chunk(200), chunk =>
        {
            using var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromSeconds(10) });
            foreach (var line in chunk)
            {
                using var document = System.Text.Json.JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.TryGetProperty("e", out _))
                    continue;

                var pattern = Decode(root.GetProperty("p").GetString()!);
                var flagsText = root.GetProperty("f").GetString()!;
                Assert.True(RegExpFlagsExtensions.TryParse(flagsText, out var flags));
                var optimized = RegExpProgram.Compile(pattern, flags, out _)!;
                var unoptimized = RegExpProgram.CompileUnoptimized(pattern, flags, out _)!;
                foreach (var test in root.GetProperty("t").EnumerateArray())
                {
                    var subject = Decode(test.GetProperty("s").GetString()!);
                    foreach (var start in new[] { 0, 1, subject.Length / 2, subject.Length - 1, subject.Length }.Where(start => start >= 0 && start <= subject.Length).Distinct())
                    {
                        foreach (var sticky in new[] { false, true })
                        {
                            try
                            {
                                var expected = unoptimized.Exec(subject, start, sticky, engine);
                                var actual = optimized.Exec(subject, start, sticky, engine);
                                Interlocked.Increment(ref comparisons);
                                if (expected is null ? actual is not null : actual is null || !expected.AsSpan().SequenceEqual(actual))
                                {
                                    failures.Enqueue($"/{Escape(pattern)}/{flagsText} on \"{Escape(subject)}\" from {start}{(sticky ? " (sticky)" : "")}: expected {Format(expected)}, got {Format(actual)}");
                                }
                            }
                            catch (JsTerminationException exception)
                            {
                                failures.Enqueue($"/{Escape(pattern)}/{flagsText} on \"{Escape(subject)}\" from {start}: {exception.Message}");
                            }
                        }
                    }
                }
            }
        });

        if (!failures.IsEmpty)
        {
            Assert.Fail($"{failures.Count} differences:\n" + string.Join('\n', failures.Order(StringComparer.Ordinal).Take(50)));
        }

        Assert.InRange(comparisons, 100_000, int.MaxValue);

        static string Format(int[]? slots) => slots is null ? "null" : "[" + string.Join(", ", slots) + "]";
    }

    /// <summary>Decodes a string of the corpus: <c>%XXXX</c> is a UTF-16 code unit (the JSON readers reject lone surrogates).</summary>
    private static string Decode(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '%')
            {
                builder.Append((char)int.Parse(value.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));
                i += 4;
            }
            else
            {
                builder.Append(value[i]);
            }
        }

        return builder.ToString();
    }

    private static string Escape(string value)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var c in value)
        {
            if (c is >= ' ' and <= '~')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append(System.Globalization.CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            }
        }

        return builder.ToString();
    }

    [Theory]
    [InlineData("a+b", "", "aaac aab", 5, "aab")]
    [InlineData("[\\w.-]+@[\\w-]+\\.\\w+", "", "foo bar.baz@example.com", 4, "bar.baz@example.com")]
    [InlineData("\\d+px", "", "12em 34px", 5, "34px")]
    [InlineData("a*b", "", "aac ab", 4, "ab")]
    [InlineData("a*b", "", "aac b", 4, "b")]
    [InlineData("[^,]+,x", "", "ab,cd,x", 3, "cd,x")]
    [InlineData("\\u{1F600}+x", "u", "\uD83D\uDE00\uD83D\uDE00y\uD83D\uDE00x", 5, "\uD83D\uDE00x")]
    [InlineData("a{2,}b", "", "ab aaab", 3, "aaab")]
    [InlineData("a{0,2}b", "", "aaab", 1, "aab")]
    [InlineData("\\s+x", "", "  y  x", 3, "  x")]
    [InlineData(".+;", "", "ab\ncd;", 3, "cd;")]
    [InlineData("[a-c]+(?=d)", "", "abce abcd", 5, "abc")]
    public void Exec_GreedyLoopsThatDoNotBacktrack(string pattern, string flags, string input, int expectedIndex, string expected)
    {
        Assert.Equal(expectedIndex, Index(pattern, flags, input));
        Assert.Equal(expected, Exec(pattern, flags, input)?[0]);
    }

    [Fact]
    public void Exec_StringsAndPrefixes()
    {
        Assert.Equal(7, Index("hello", "", "abcdefghello"));
        Assert.Equal(7, Index("hel+o", "", "abcdefghelllo"));
        Assert.Equal(-1, Index("hello", "", "abcdefghell"));
        Assert.Equal(1, Index("(?:ab|cd)e", "", "xcde"));
        Assert.Equal(["abc", "b"], Exec("a(b)c", "", "xxabc"));
    }

    /// <summary>
    /// Replays the conformance corpus of Meziantou.Framework.Language.Regex (its <c>Corpus/conformance.md</c>): patterns
    /// with no flag, "u" or "v", and the verdict of V8 (node 24): whether the pattern is valid, and its number of
    /// capturing groups and its group names.
    /// </summary>
    [Fact]
    public void Parse_MatchesV8Conformance()
    {
        using var stream = typeof(RegExpMatcherTests).Assembly.GetManifestResourceStream("Corpus.JavaScriptConformance.jsonl")!;
        using var reader = new StreamReader(stream);
        var failures = new List<string>();
        var count = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
                continue;

            count++;
            using var document = System.Text.Json.JsonDocument.Parse(line);
            var root = document.RootElement;
            var pattern = root.GetProperty("pattern").GetString()!;
            var flags = root.GetProperty("flags").GetString()!;
            Assert.True(RegExpFlagsExtensions.TryParse(flags, out var parsedFlags));
            var description = $"/{Escape(pattern)}/{flags}";
            var isValid = RegExpParser.TryParse(pattern, parsedFlags, out var result, out var error);
            if (isValid != root.GetProperty("valid").GetBoolean())
            {
                failures.Add(isValid ? $"{description}: expected a SyntaxError" : $"{description}: unexpected SyntaxError: {error}");
                continue;
            }

            if (!isValid)
                continue;

            var captures = root.GetProperty("captures").GetInt32();
            if (result!.GroupCount != captures)
            {
                failures.Add($"{description}: expected {captures} groups, got {result.GroupCount}");
            }

            var expectedNames = root.GetProperty("names").EnumerateArray().Select(name => name.GetString()!).Order(StringComparer.Ordinal).ToArray();
            var actualNames = result.GroupNames.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (!expectedNames.SequenceEqual(actualNames, StringComparer.Ordinal))
            {
                failures.Add($"{description}: expected the names [{string.Join(", ", expectedNames)}], got [{string.Join(", ", actualNames)}]");
            }
        }

        Assert.True(count > 5000);
        if (failures.Count > 0)
        {
            Assert.Fail($"{failures.Count} differences:\n" + string.Join('\n', failures.Take(50)));
        }
    }

    [Theory]
    [InlineData("(?<a>.)[\\k]", "", false)]
    [InlineData("[\\k]", "", true)]
    [InlineData("\\k<a>(?<a>x)", "", true)]
    [InlineData("\\k<b>(?<a>x)", "", false)]
    [InlineData("[^\\q{ab}--\\q{ab}]", "v", false)]
    [InlineData("[^[\\q{ab}&&a]]", "v", true)]
    [InlineData("[^\\q{a}]", "v", true)]
    [InlineData("[^\\q{}]", "v", false)]
    [InlineData("a{2}{3}", "", false)]
    [InlineData("{", "", true)]
    [InlineData("a{,5}", "", true)]
    [InlineData("}", "u", false)]
    [InlineData("a{99999999999,99999999998}", "", false)]
    [InlineData("(?i-:a)", "", true)]
    [InlineData("(?-:a)", "", false)]
    [InlineData("(?i-i:a)", "", false)]
    [InlineData("(?i)a", "", false)]
    [InlineData("\\c*", "", true)]
    [InlineData("[\\c1]", "", true)]
    [InlineData("(?<a>x)|(?<a>y)", "", true)]
    [InlineData("(?<a>x)(?<a>y)", "", false)]
    [InlineData("^*", "", false)]
    [InlineData("(?=a)*", "", true)]
    [InlineData("(?=a)*", "u", false)]
    [InlineData("(?<=a)*", "", false)]
    [InlineData("[a-\\d]", "", true)]
    [InlineData("[a-\\d]", "u", false)]
    [InlineData("\\-", "u", false)]
    [InlineData("[\\-]", "u", true)]
    [InlineData("\\u{110000}", "u", false)]
    [InlineData("(?<\\u{1d4d0}>.)", "", true)]
    [InlineData("[&&]", "v", false)]
    [InlineData("[a&&&b]", "v", false)]
    [InlineData("[\\&]", "v", true)]
    [InlineData("[!!]", "v", false)]
    [InlineData("[!]", "v", true)]
    [InlineData("[a-z&&b]", "v", false)]
    [InlineData("[ab--c]", "v", false)]
    [InlineData("[\\p{RGI_Emoji}--\\q{x}]", "v", true)]
    [InlineData("\\P{RGI_Emoji}", "v", false)]
    [InlineData("\\p{RGI_Emoji}", "u", false)]
    [InlineData("\\1(a)", "u", true)]
    [InlineData("\\2(a)", "u", false)]
    [InlineData("\\00", "u", false)]
    [InlineData(")", "", false)]
    [InlineData("(", "", false)]
    [InlineData("[", "", false)]
    [InlineData("\\", "", false)]
    public void Parse_EarlyErrors(string pattern, string flags, bool expected)
    {
        Assert.True(RegExpFlagsExtensions.TryParse(flags, out var parsedFlags));
        Assert.Equal(expected, RegExpParser.TryParse(pattern, parsedFlags, out _, out _));
    }

    [Fact]
    public void Parse_AnnexBEscapes()
    {
        // A decimal escape is a backreference when there are that many groups, else a legacy octal escape or the digit
        Assert.Equal(["aa", "a"], Exec("(a)\\1", "", "aa"));
        Assert.Equal(["a\u0001"], Exec("a\\1", "", "a\u0001"));
        Assert.Equal(["\u0008"], Exec("\\10", "", "\u0008"));
        Assert.Equal(["\u00FF"], Exec("\\377", "", "\u00FF"));
        Assert.Equal(["\u00208"], Exec("\\408", "", "\u00208"));
        Assert.Equal(["8"], Exec("\\8", "", "8"));

        // "\c" not followed by a control letter is a backslash, and the quantifier applies to the "c" only
        Assert.Equal(["\\ccc"], Exec("\\c+", "", "\\ccc"));
        Assert.Equal(["\u0011"], Exec("[\\c1]", "", "\u0011"));

        // "\u{...}" is "u" repeated without the "u" flag
        Assert.Equal(["uuu"], Exec("\\u{3}", "", "uuu"));
    }

    // Two groups may have the same name when at most one of them participates in a match. V8 gives the same results
    [Theory]
    [InlineData("(?<a>x)|(?<a>y)", true)]
    [InlineData("(?<a>x)(?<a>y)", false)]
    [InlineData("(?:(?<a>x)|(?<a>y))(?<a>z)", false)]
    [InlineData("(?:(?<a>x)|(?<a>y))|(?<a>z)", true)]
    [InlineData("(?<a>(?<a>x))", false)]
    [InlineData("(?<a>x(?:b|(?<a>y)))", false)]
    [InlineData("(?:(?<a>x)|(?:(?<a>y)|(?<a>z)))|(?<a>w)", true)]
    [InlineData("(?:(?:(?<a>x)|b)c|d)(?<a>e)", false)]
    [InlineData("(?:(?:(?<a>x)|b)c|(?<a>e))", true)]
    [InlineData("(?<a>x)|(?<b>y)(?<a>z)|(?<b>w)", true)]
    [InlineData("(?<a>x)|(?<b>y)|(?<a>z)(?<b>w)(?<b>v)", false)]
    [InlineData("(?=(?<a>x))|(?<a>y)", true)]
    [InlineData("(?=(?<a>x))(?<a>y)", false)]
    [InlineData("(?:(?<a>1)|2)|(?:(?<a>3)|(?:4|(?<a>5)))", true)]
    [InlineData("(?:(?<a>1)|(?:(?<a>3)|(?:4|(?<a>5)))6)(?<a>7)|8", false)]

    // V8 accepts this one, although both groups participate in the match of "xe" (MightBothParticipate)
    [InlineData("(?:(?<a>x)|b)(?:c|(?<a>e))", false)]
    public void Parse_DuplicateGroupNames(string pattern, bool expected)
    {
        Assert.Equal(expected, RegExpParser.TryParse(pattern, RegExpFlags.None, out _, out _));
        Assert.Equal(expected, RegExpParser.TryParse(pattern, RegExpFlags.UnicodeSets, out _, out _));
    }

    // The parser shares the sets of the escapes and of the properties: an operation must not change them. The expected results
    // are the ones of V8
    [Theory]
    [InlineData("[\\p{L}--[a-z]--[A-Y]]+", "v", "abZY\u00E9", "Z")]
    [InlineData("[[a-z]&&[b-y]&&[c-x]]+", "v", "abcxyz", "cx")]
    [InlineData("[\\q{ab|cd|e}&&\\q{ab|e}&&\\q{e|ab|x}]+", "v", "cdabex", "abe")]
    [InlineData("[\\q{ab|cd|e}--\\q{ab|x}--e]+", "v", "abecd", "cd")]
    [InlineData("[\\w!]\\w", "v", "!!a", "!a")]
    [InlineData("[\\w!]\\w", "iv", "!!\u017F", "!\u017F")]
    [InlineData("[\\w--[a-y]]\\w", "iv", "ab_ab", "_a")]
    [InlineData("[^\\W]\\W", "iv", "!a!", "a!")]
    [InlineData("[\\p{Lu}x]\\p{Lu}", "iv", "xXa", "xX")]
    [InlineData("[\\p{Lu}x]\\p{Lu}", "v", "xxA", "xA")]
    [InlineData("[\\p{RGI_Emoji}--\\q{\U0001F468\u200D\U0001F469\u200D\U0001F467}]\\p{RGI_Emoji}", "v", "\U0001F468\u200D\U0001F469\u200D\U0001F467\U0001F600\U0001F468\u200D\U0001F469\u200D\U0001F467", "\U0001F469\u200D\U0001F467\U0001F600")]
    [InlineData("[\\p{RGI_Emoji}&&\\q{\U0001F468\u200D\U0001F469\u200D\U0001F467|a}]+", "v", "a\U0001F600\U0001F468\u200D\U0001F469\u200D\U0001F467", "\U0001F468\u200D\U0001F469\u200D\U0001F467")]
    [InlineData("[\\s\\d\\s\\dx]+\\s", "", "1 x 2 ", "1 x 2 ")]
    [InlineData("[z-|b-da-cx-y]+", "", "xabcd", "xabcd")]
    [InlineData("[\\u{10400}-\\u{10410}\\u212A]+", "iv", "k\U00010428K", "k\U00010428K")]
    public void Exec_ClassSetOperations(string pattern, string flags, string input, string expected)
    {
        Assert.Equal(expected, Exec(pattern, flags, input)?[0]);
        Assert.Equal(expected, Exec($"(?:{pattern}|{pattern}){{1}}", flags, input)?[0]);
    }

    // The compilation of these patterns took a time and a memory quadratic in their length, or thousands of times the ones
    // of their first element
    [Fact]
    public void Compile_LargePatterns()
    {
        var characters = string.Concat(Enumerable.Range(0, 60_000).Select(i => (char)(0x4E00 + (i * 7919 % 20_000))));
        (string Name, string Pattern, string Flags, int MaxMegabytes)[] cases =
        [
            ("characters", "[" + characters + "]", "", 50),
            ("characters in a set", "[" + characters + "]", "v", 50),
            ("characters in a set that ignores the case", "[" + characters + "]", "iv", 50),
            ("strings", "[\\q{" + string.Join('|', characters.AsEnumerable()) + "}]", "v", 50),
            ("properties of strings", string.Concat(Enumerable.Repeat("\\p{RGI_Emoji}", 500)), "v", 200),
            ("differences", "[\\p{RGI_Emoji}" + string.Concat(Enumerable.Repeat("--\\p{RGI_Emoji}", 500)) + "]", "v", 50),
            ("group names", string.Join('|', Enumerable.Repeat("(?<a>)", 150_000)), "", 200),
            ("named backreferences", string.Join('|', Enumerable.Repeat("(?<a>)", 10_000)) + string.Concat(Enumerable.Repeat("\\k<a>", 10_000)), "", 100),
            ("escapes", string.Concat(Enumerable.Repeat("\\W", 20_000)), "iv", 50),
            ("nested sequences", string.Concat(Enumerable.Repeat("(?:", 200)) + string.Concat(Enumerable.Repeat("a*", 50_000)) + string.Concat(Enumerable.Repeat("a*)", 200)), "", 100),
        ];

        foreach (var (name, pattern, flags, maxMegabytes) in cases)
        {
            // The first use of a property creates its tables
            Compile("\\p{RGI_Emoji}\\W[\\p{L}a]", "iv");
            var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            Compile(pattern, flags);
            allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;
            Assert.True(allocatedBytes < maxMegabytes * 1024L * 1024L, $"{name}: {allocatedBytes / 1024 / 1024} MB");
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"{name}: {stopwatch.Elapsed}");
        }
    }

    [Fact]
    public void Parse_TooDeep()
    {
        var pattern = new string('(', 1501) + new string(')', 1501);
        Assert.False(RegExpParser.TryParse(pattern, RegExpFlags.None, out _, out var error));
        Assert.Equal(RegExpParser.TooLargeMessage, error);

        // The default size of the stack of a thread depends on the platform, and the frames are larger in Debug
        pattern = new string('(', 1500) + new string(')', 1500);
        var groupCount = 0;
        var thread = new Thread(() => groupCount = RegExpParser.TryParse(pattern, RegExpFlags.None, out var result, out _) ? result!.GroupCount : -1, maxStackSize: 16 * 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal(1500, groupCount);
    }

    // The nesting that the browsers accept is compiled and matched. On a small stack, the pattern is rejected instead of
    // overflowing the stack
    [Theory]
    [InlineData("(", "a", ")", "", "a", "a")]
    [InlineData("(?:", "a", ")", "", "a", "a")]
    [InlineData("(?:", "a", ")+", "", "aa", "aa")]
    [InlineData("(?:", "a", "|b)", "", "a", "a")]
    [InlineData("(?:x|", "a", ")", "", "a", "a")]
    [InlineData("(?:", "a", ")??", "", "a", "")]
    [InlineData("(?:", "a", "b?)", "", "a", "a")]
    [InlineData("(?=", "a", ")", "", "a", "")]
    [InlineData("(?!(?!", "a", "))", "", "a", "")]
    [InlineData("(?<=", "a", ")", "", "a", "")]
    [InlineData("(?i:", "a", ")", "", "A", "A")]
    [InlineData("(", "^a", ")", "", "a", "a")]
    [InlineData("[", "a", "]", "v", "a", "a")]
    [InlineData("[^", "a", "]", "v", "a", "a")]
    public void Compile_DeepNesting(string open, string body, string close, string flags, string input, string expected)
    {
        var levels = 1500 / open.Count(c => c is '(' or '[');
        var pattern = string.Concat(Enumerable.Repeat(open, levels)) + body + string.Concat(Enumerable.Repeat(close, levels));

        RunOnThread(16 * 1024 * 1024, () => Assert.Equal(expected, Exec(pattern, flags, input)![0]));
        RunOnThread(256 * 1024, () =>
        {
            if (RegExpProgram.Compile(pattern, ParseFlags(flags), out var error) is null)
            {
                Assert.Equal(RegExpParser.TooLargeMessage, error);
            }

            if (RegExpProgram.CompileUnoptimized(pattern, ParseFlags(flags), out error) is null)
            {
                Assert.Equal(RegExpParser.TooLargeMessage, error);
            }
        });

        static RegExpFlags ParseFlags(string flags)
        {
            Assert.True(RegExpFlagsExtensions.TryParse(flags, out var result));
            return result;
        }

        static void RunOnThread(int stackSize, Action action)
        {
            Exception? exception = null;
            var thread = new Thread(() => exception = Record.Exception(action), stackSize);
            thread.Start();
            thread.Join();
            Assert.Null(exception);
        }
    }
}
