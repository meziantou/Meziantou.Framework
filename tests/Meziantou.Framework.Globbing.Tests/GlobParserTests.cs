using Meziantou.Framework.Globbing.Internals;
using Meziantou.Framework.Globbing.Internals.Segments;

namespace Meziantou.Framework.Globbing.Tests;

public class GlobParserTests
{
    private static Segment[] GetSegments(string pattern)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        return glob._segments;
    }

    private static Segment[] GetSubSegments(string pattern)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.All(glob._segments, item => Assert.IsType<RaggedSegment>(item));
        return ((RaggedSegment)glob._segments[0])._segments;
    }

    [Theory]
    [InlineData("*")]
    public void ValidPatterns(string content)
    {
        Glob.Parse(content, GlobDialect.Standard);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("./")]
    [InlineData("./.")]
    [InlineData("a/..")]
    [InlineData("a/../")]
    public void InvalidPatterns(string? content)
    {
        Assert.Throws<ArgumentException>(() => Glob.Parse(content!, GlobDialect.Standard));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("./")]
    [InlineData("a/..")]
    public void PatternsWithoutAnySegmentAreRejected(string pattern)
    {
        Assert.False(Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.None, out var result));
        Assert.Null(result);
    }

    [Theory]
    [InlineData("a/./b")]
    [InlineData("a/b/../c")]
    [InlineData("./a")]
    public void PatternsThatStillHaveSegmentsAfterNormalizationAreAccepted(string pattern)
    {
        Assert.True(Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.None, out var result));
        Assert.NotNull(result);
    }

    [Fact]
    public void OptimizeSegmentEndsWith()
    {
        var segments = GetSegments("*.txt");
        Assert.Collection(segments, item => Assert.IsType<EndsWithSegment>(item));
    }

    [Fact]
    public void OptimizeSegmentEndsWithWithPrefix()
    {
        var segments = GetSubSegments("p*.txt");
        Assert.Collection(segments,
            item => Assert.IsType<LiteralSegment>(item),
            item => Assert.IsType<EndsWithSegment>(item));
    }

    [Fact]
    public void OptimizeSegmentStartsWith()
    {
        var segments = GetSegments("file*");
        Assert.Collection(segments, item => Assert.IsType<StartsWithSegment>(item));
    }

    [Fact]
    public void OptimizeSegmentContains()
    {
        var segments = GetSegments("*file*");
        Assert.Collection(segments, item => Assert.IsType<ContainsSegment>(item));
    }

    [Fact]
    public void OptimizeSegmentConsecutiveStarts()
    {
        var segments = GetSegments("*file**");
        Assert.Collection(segments, item => Assert.IsType<ContainsSegment>(item));
    }

    [Fact]
    public void OptimizeSegmentStartsWithAndContains()
    {
        var segments = GetSubSegments("file*test*");
        Assert.Collection(segments,
            item => Assert.IsType<LiteralSegment>(item),
            item => Assert.IsType<ContainsSegment>(item));
    }

    [Fact]
    public void OptimizeSegmentLiteral()
    {
        var segments = GetSegments("test");
        Assert.Collection(segments, item => Assert.IsType<LiteralSegment>(item));
    }

    [Fact]
    public void OptimizeCombineTwoConsecutiveRecursiveMatchAll()
    {
        var segments = GetSegments("src/**/**/a/b");
        Assert.Collection(segments,
            item => Assert.IsType<LiteralSegment>(item),
            item => Assert.IsType<PathSuffixSegment>(item));
    }

    [Fact]
    public void OptimizeMatchLast()
    {
        var segments = GetSegments("a/**/b");
        Assert.Collection(segments,
            item => Assert.IsType<LiteralSegment>(item),
            item => Assert.IsType<LastSegment>(item));
    }

    [Fact]
    public void OptimizeMatchPathSuffix()
    {
        var segments = GetSegments("a/**/b/c");
        Assert.Collection(segments,
            item => Assert.IsType<LiteralSegment>(item),
            item => Assert.IsType<PathSuffixSegment>(item));
    }

    [Fact]
    public void OptimizeMatchNonEmpty()
    {
        var segments = GetSegments("a/**/*");
        Assert.Collection(segments,
            item => Assert.IsType<LiteralSegment>(item),
            item => Assert.IsType<MatchNonEmptyTextSegment>(item));
    }

    [Fact]
    public void OptimizeStarConsumeUntil()
    {
        var segments = GetSubSegments("*[abc][b-c]");
        Assert.Collection(segments,
            item => Assert.IsType<ConsumeSegmentUntilSegment>(item),
            item => Assert.IsType<MatchAllSubSegment>(item),
            item => Assert.IsType<CharacterSetSegment>(item),
            item => Assert.IsType<CharacterRangeSegment>(item));
    }

    [Fact]
    public void OptimizeSingleCharSet()
    {
        var segments = GetSubSegments("*[a-b]def[a][b][c]abc[a][a-b]");

        Assert.Collection(segments,
            item => Assert.IsType<ConsumeSegmentUntilSegment>(item),
            item => Assert.IsType<MatchAllSubSegment>(item),
            item => Assert.IsType<CharacterRangeSegment>(item),
            item => Assert.IsType<LiteralSegment>(item),
            item => Assert.IsType<CharacterRangeSegment>(item));
    }

    [Theory]
    [InlineData("a/**/b")]
    [InlineData("a/**/*.txt")]
    [InlineData("a/**/*")]
    [InlineData("**/b/c")]
    [InlineData("a*")]
    [InlineData("*.txt")]
    [InlineData("*file*")]
    [InlineData("a/b")]
    [InlineData("a/**/b/c")]
    [InlineData("{a,b}.cs")]
    [InlineData("[a-z].cs")]
    [InlineData("p?th/a")]
    [InlineData("*[abc]d")]
    [InlineData("*{a,ab}c")]
    [InlineData("*.{cs,*proj}")]
    [InlineData("{a,[bc],?,{d,e{f,g}}}")]
    [InlineData(@"{\*,\,,\},\{,\?,\[,\\}")]
    [InlineData("{src/**,tests}/*.cs")]
    public void ToStringRoundTripsToAnEquivalentPattern(string pattern)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        var text = glob.ToString();

        Assert.DoesNotContain("Meziantou.Framework.Globbing", text);

        // The text must parse back into a glob that matches exactly the same paths.
        var roundTripped = Glob.Parse(text, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.Equal(text, roundTripped.ToString());
    }

    [Theory]
    [InlineData(GlobDialect.Standard, @"\*", "*", "a")]
    [InlineData(GlobDialect.Standard, @"*\*", "a*", "ab")]
    [InlineData(GlobDialect.Standard, @"**/a/\*", "x/a/*", "x/a/b")]
    [InlineData(GlobDialect.Standard, "a[?]", "a?", "ab")]
    [InlineData(GlobDialect.Standard, @"\[ab]", "[ab]", "a")]
    [InlineData(GlobDialect.Standard, @"\{a,b\}", "{a,b}", "a")]
    [InlineData(GlobDialect.Standard, @"{a\,,b}", "a,", "a", "b")]
    [InlineData(GlobDialect.Standard, @"{a\*,b?}", "a*", "ab", "bc", "b")]
    [InlineData(GlobDialect.Standard, "{a,[bc]}", "c", "a", "d", "[bc]")]
    [InlineData(GlobDialect.Standard, "{a,{b,c}d}", "cd", "a", "c", "bd")]
    [InlineData(GlobDialect.Standard, "{src/**,tests}/*.cs", "src/a/b.cs", "tests/a.cs", "tests/a/b.cs")]
    [InlineData(GlobDialect.Standard, @"\!a", "!a", "a")]
    [InlineData(GlobDialect.Standard, @"\.\.", "..")]
    [InlineData(GlobDialect.Standard, @"**/\./a", "x/./a", "x/a")]
    [InlineData(GlobDialect.Standard, "a/", "a/", "a")]
    [InlineData(GlobDialect.Standard, "a/**/", "a/b/", "a/b")]
    [InlineData(GlobDialect.Standard, "[a-bd]", "a", "d", "c")]
    [InlineData(GlobDialect.Standard, "[!a-bd]", "c", "a", "d")]
    [InlineData(GlobDialect.Git, "/a", "a", "b/a")]
    [InlineData(GlobDialect.Git, "!/a/", "a/", "b/a/")]
    [InlineData(GlobDialect.Git, @"\!a", "!a", "a")]
    [InlineData(GlobDialect.Git, @"[\]a-]", "]", "-", "b")]
    [InlineData(GlobDialect.Git, "[[:digit:]x]", "1", "x", "a")]
    [InlineData(GlobDialect.MSBuild, "%2A.cs", "*.cs", "a.cs")]
    [InlineData(GlobDialect.MSBuild, "%2541", "%41", "A")]
    [InlineData(GlobDialect.MSBuild, "*%2E*", "a.b", "ab")]
    [InlineData(GlobDialect.MSBuild, "a/%2E%2E/b", "a/../b", "b")]
    [InlineData(GlobDialect.MSBuild, "/a/", "/a/", "a/")]
    [InlineData(GlobDialect.Posix, @"a\*", "a*", "ab")]
    [InlineData(GlobDialect.Posix, "[[:alpha:]-]", "a", "-", "1")]
    [InlineData(GlobDialect.Posix, @"[[=]\=]", "[=]", "==]", "[==]")]
    [InlineData(GlobDialect.Posix, "[[=a]x", "[x", "=x", "ax", "[=a]x")]
    [InlineData(GlobDialect.PosixPath, @"[[=]\=]", "[=]", "==]", "[==]")]
    [InlineData(GlobDialect.PosixPath, "//a/", "//a/", "/a/")]
    [InlineData(GlobDialect.GitHubCodeOwners, "docs", "docs", "a/docs/b", "docs2")]
    [InlineData(GlobDialect.GitHubCodeOwners, "/docs", "docs/a", "a/docs")]
    [InlineData(GlobDialect.GitHubCodeOwners, "docs/", "a/docs/b", "docs")]
    [InlineData(GlobDialect.GitHubCodeOwners, "docs/*", "docs/a", "docs/a/b")]
    [InlineData(GlobDialect.GitHubCodeOwners, "*", "a/b", "a")]
    [InlineData(GlobDialect.GitHubCodeOwners, "[ab]", "[ab]", "a")]
    [InlineData(GlobDialect.GitHubCodeOwners, "!a", "!a", "a")]
    [InlineData(GlobDialect.GitLabCodeOwners, "docs", "a/docs", "docs/a")]
    [InlineData(GlobDialect.GitLabCodeOwners, "/docs", "docs", "a/docs")]
    [InlineData(GlobDialect.GitLabCodeOwners, "docs/", "a/docs/b", "docs")]
    [InlineData(GlobDialect.GitLabCodeOwners, "/docs/**", "docs/a", "docs/a/b")]
    [InlineData(GlobDialect.GitLabCodeOwners, "/", "a/b")]
    [InlineData(GlobDialect.GitLabCodeOwners, "/[z-a]", "z", "a", "m")]
    [InlineData(GlobDialect.GitLabCodeOwners, @"a\", "a", "x/a", "ab")]
    [InlineData(GlobDialect.GitLabCodeOwners, "[!]", "a", "ab")]
    public void ToStringParsesBackToAnEquivalentGlob(GlobDialect dialect, string pattern, params string[] paths)
    {
        var glob = Glob.Parse(pattern, dialect);
        var text = glob.ToString();
        Assert.True(glob.IsMatch(paths[0]));

        Assert.True(Glob.TryParse(text, dialect, GlobOptions.None, out var roundTripped), $"'{text}' is not a valid pattern");
        foreach (var path in paths)
        {
            Assert.Equal(glob.IsMatch(path), roundTripped.IsMatch(path));
        }
    }

    [Fact]
    public void GitLabCodeOwnersToStringKeepsAnEmptyLastSegment()
    {
        // fnmatch ignores a trailing '\', so "a/\" ends with an empty segment and matches no file. Written with a
        // trailing '/', the pattern would match the content of 'a'.
        var glob = Glob.Parse(@"a/\", GlobDialect.GitLabCodeOwners);
        Assert.False(glob.IsMatch("a/b"));
        Assert.Equal(@"**/a/\", glob.ToString());
        Assert.False(Glob.Parse(glob.ToString(), GlobDialect.GitLabCodeOwners).IsMatch("a/b"));
    }

    [Fact]
    public void ToStringEscapesABackslash()
    {
        // '\' is a path separator on Windows, so no path can check this one by matching
        Assert.Equal(@"a\\b", Glob.Parse(@"a\\b", GlobDialect.Standard).ToString());
    }

    [Fact]
    public void ToStringEscapesABracketThatDoesNotOpenAnEquivalenceClass()
    {
        // glibc reads "[=" that is not followed by "c=]" as two ordinary characters, so this pattern matches "[=]" and
        // "==]". Written back as is, the bracket expression would be followed by "=]" and hold the equivalence class "[=]=]".
        var glob = Glob.Parse(@"[[=]\=]", GlobDialect.Posix);

        Assert.Equal(@"[\[=]=]", glob.ToString());
        Assert.True(glob.IsMatch("[=]"));
        Assert.True(glob.IsMatch("==]"));
        Assert.False(glob.IsMatch("[==]"));
    }

    [Fact]
    public void ToStringDoesNotTurnABracketExpressionIntoALeadingDot()
    {
        // '[.]' does not match a leading dot by default, whereas the '.' of '.a' does
        var glob = Glob.Parse("[.]a", GlobDialect.Standard);
        var roundTripped = Glob.Parse(glob.ToString(), GlobDialect.Standard);

        Assert.False(glob.IsMatch(".a"));
        Assert.False(roundTripped.IsMatch(".a"));
    }

    [Theory]
    [InlineData("a/**/b/c")]
    [InlineData("a/**/*")]
    public void RecursiveWildcardIsNotOptimizedWhenLeadingDotsMustBeExcluded(string pattern)
    {
        // The optimized segments jump to the end of the path and skip the per-segment leading-dot checks, so they
        // are only sound when GlobOptions.MatchLeadingDot is set.
        var optimized = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot)._segments;
        var notOptimized = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.None)._segments;

        Assert.Contains(notOptimized, item => item is RecursiveMatchAllSegment);
        Assert.DoesNotContain(optimized, item => item is RecursiveMatchAllSegment);
    }

    [Theory]
    [InlineData("a/**/b")]
    [InlineData("a/**/*.txt")]
    [InlineData("**/[Bb]in")]
    public void TrailingRecursiveWildcardIsOptimizedWhenLeadingDotsMustBeExcluded(string pattern)
    {
        // A '**' followed by the last segment becomes a segment that matches the last segment of the path, and that
        // rejects a path holding a segment that starts with a dot.
        var segments = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.None)._segments;

        Assert.DoesNotContain(segments, item => item is RecursiveMatchAllSegment);
    }

    [Theory]
    [InlineData("a/**/b", "a/.hidden/b")]
    [InlineData("a/**/b/c", "a/.hidden/b/c")]
    [InlineData("a/**/*.txt", "a/.hidden/b.txt")]
    [InlineData("**/*.txt", ".hidden/b.txt")]
    [InlineData("**/*.txt", "a/b/.hidden/c/d.txt")]
    [InlineData("**/*.txt", ".txt")]
    [InlineData("**/*.txt", "a/.txt")]
    [InlineData("**/b", ".hidden/b")]
    [InlineData("**/b", "a/./b")]
    [InlineData("**/[a-c]", "x/.y/b")]
    [InlineData("**/*b*", "a/.b/cbc")]
    [InlineData("**/*b*", "a/.cbc")]
    public void RecursiveWildcardDoesNotCrossADotSegmentWithoutMatchLeadingDot(string pattern, string path)
    {
        Assert.False(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.None).IsMatch(path));
        Assert.True(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot).IsMatch(path));

        // The same path given as a directory and a file name
        var separator = path.LastIndexOf('/', StringComparison.Ordinal);
        if (separator >= 0)
        {
            Assert.False(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.None).IsMatch(path[..separator], path[(separator + 1)..]));
        }
    }

    [Theory]
    [InlineData("**/*.txt", "a/b.c/d.txt")]
    [InlineData("**/*.txt", "a.b/c.txt")]
    [InlineData("**/b", "a.x/b")]
    [InlineData("**/*b*", "a/c.b")]
    public void RecursiveWildcardCrossesASegmentHoldingADotWithoutMatchLeadingDot(string pattern, string path)
    {
        Assert.True(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.None).IsMatch(path));
    }

    [Fact]
    public void OptimizeSingleCharSet2()
    {
        var segments = GetSubSegments("*[!a]def[a][b][c]abc[a][a-b]");

        Assert.Collection(segments,
            item => Assert.IsType<MatchAllSubSegment>(item),
            item => Assert.IsType<CharacterSetInverseSegment>(item),
            item => Assert.IsType<LiteralSegment>(item),
            item => Assert.IsType<CharacterRangeSegment>(item));
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    [InlineData(100_000, false)]
    public void NestedBraces_AreLimited(int depth, bool isValid)
    {
        var pattern = string.Concat(Enumerable.Repeat("{a,", depth)) + "b" + new string('}', depth);

        Assert.Equal(isValid, Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.None, out var glob));
        if (isValid)
        {
            Assert.True(glob!.IsMatch("b"));
        }
    }

    [Fact]
    public void UnclosedNestedBraces_AreInvalid()
    {
        Assert.False(Glob.TryParse(new string('{', 100_000), GlobDialect.Standard, GlobOptions.None, out _));
    }

    [Theory]
    [InlineData(GlobDialect.Standard)]
    [InlineData(GlobDialect.Git)]
    [InlineData(GlobDialect.GitHubCodeOwners)]
    public void RecursiveWildcards_AreLimited(GlobDialect dialect)
    {
        Assert.True(Glob.TryParse(string.Concat(Enumerable.Repeat("**/a/", 128)) + "b", dialect, GlobOptions.None, out var glob));
        Assert.True(glob.IsMatch(string.Concat(Enumerable.Repeat("x/a/", 128)) + "b"));
        Assert.True(glob.IsPartialMatch(string.Concat(Enumerable.Repeat("x/a/", 100)) + "x"));

        Assert.False(Glob.TryParse(string.Concat(Enumerable.Repeat("**/a/", 129)) + "b", dialect, GlobOptions.None, out _));
        Assert.False(Glob.TryParse(string.Concat(Enumerable.Repeat("**/a/", 30_000)) + "b*c", dialect, GlobOptions.None, out _));
    }

    [Fact]
    public void ExpandedBraces_AreLimited()
    {
        Assert.False(Glob.TryParse(string.Concat(Enumerable.Repeat("{a/}", 10_000)), GlobDialect.Standard, GlobOptions.None, out _));
        Assert.True(Glob.Parse("{a/}{b/}c", GlobDialect.Standard).IsMatch("a/b/c"));
    }

    // The patterns that still hold a brace expression count too: {a/,b}{a/,b} gives 2 patterns, then 4
    [Theory]
    [InlineData("{a/,b}", 9, "", true)] // 1022 patterns
    [InlineData("{a/,b}", 9, "{a/}", false)] // 1534 patterns
    [InlineData("{a/,b}", 9, "{a,b}[{a,**}][!{a,**}]\\{a\\/,b\\}", true)]
    [InlineData("{a/,b}", 9, "{[}],\\},\\,}", true)]
    [InlineData("{a/,b}", 9, "{[}],\\/}", false)]
    [InlineData("{a/,b}", 9, "{a,**}", false)]
    [InlineData("{a,{b/,c}}", 6, "", false)] // 1456 patterns: 'a', '{b/,c}', 'b/' and 'c' at each level
    [InlineData("{a,{b/,c}}", 5, "", true)] // 484 patterns
    [InlineData("{a,{b,c}/}", 9, "", true)]
    [InlineData("{a/}", 64, "", true)]
    [InlineData("{a/}", 65, "", false)]
    public void ExpandedBraces_AreCounted(string unit, int count, string end, bool isValid)
    {
        Assert.Equal(isValid, Glob.TryParse(string.Concat(Enumerable.Repeat(unit, count)) + end, GlobDialect.Standard, GlobOptions.None, out _));
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public void ExpandedBraces_AlternativesAreLimited(int count, bool isValid)
    {
        var pattern = "{" + string.Join(',', Enumerable.Range(0, count).Select(i => $"a/{i}")) + "}";

        Assert.Equal(isValid, Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.None, out var glob));
        if (isValid)
        {
            Assert.True(glob!.IsMatch("a/1023"));
        }
    }

    // The pattern used to be parsed 1024 times before it was rejected, which allocated 736 MB for the first one
    [Theory]
    [InlineData("{?,ad/?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad}", 31, "", "more than 1024 patterns")]
    [InlineData("ad{?,b}", 500, "{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}", "more than 1024 patterns")]
    [InlineData("{a/}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}ad{?,b}", 80, "", "more than 64 brace expressions")]
    public void ExpandedBraces_AreRejectedWithoutParsingEveryPattern(string unit, int count, string end, string message)
    {
        var pattern = string.Concat(Enumerable.Repeat(unit, count)) + end;

        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        var exception = Assert.Throws<ArgumentException>(() => Glob.Parse(pattern, GlobDialect.Standard));
        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;

        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
        Assert.True(allocatedBytes < 5_000_000, $"{allocatedBytes} bytes allocated");
    }

    // Each of the 1022 patterns used to have its own segments, which allocated up to 1.3 GB
    [Theory]
    [InlineData("*{a,b}", 650)]
    [InlineData("ad{?,b}", 560)]
    [InlineData("x?*", 1300)]
    [InlineData("a?/", 1300)]
    public void ExpandedBraces_ShareTheirSegments(string unit, int count)
    {
        var text = string.Concat(Enumerable.Repeat(unit, count));
        var pattern = text + string.Concat(Enumerable.Repeat("{a/,b}", 9));

        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;

        Assert.Equal(pattern, glob.ToString());
        Assert.True(allocatedBytes < 150_000_000, $"{allocatedBytes} bytes allocated");
    }

    // The patterns are long enough to share their segments, which must not depend on the text around them
    [Theory]
    [InlineData("x/./y/../*.cs", "x/n.cs", "x/y/n.cs")]
    [InlineData("x/**/**/y", "x/z/z/y", "x/z/z/z")]
    [InlineData("x/**", "x/y/z", "y/x")]
    [InlineData("x\\/y\\/z", "x/y/z", "x/yz")]
    [InlineData("x//.y/[.]z", "x/.y/z", "x/.y/.z", false)]
    [InlineData("**/{.y,z}*/y", "x/.yy/y", "x/.zy/y")]
    [InlineData("x\\*/x*", "x*/xy", "xy/xy")]
    public void ExpandedBraces_SharedSegmentsMatch(string end, string matchingEnd, string otherEnd, bool isMatch = true)
    {
        // 254 patterns
        var glob = Glob.Parse(string.Concat(Enumerable.Repeat("{x/,y}", 7)) + "/" + string.Concat(Enumerable.Repeat("name/", 10)) + end, GlobDialect.Standard);
        var names = string.Concat(Enumerable.Repeat("name/", 10));
        foreach (var start in (string[])["yyyyyyy/", "x/x/x/x/x/x/x/", "x/yyx/yyy/", "yx/x/yyyx/"])
        {
            Assert.Equal(isMatch, glob.IsMatch(start + names + matchingEnd));
            Assert.False(glob.IsMatch(start + names + otherEnd));
        }

        Assert.False(glob.IsMatch("yyyyyyz/" + names + matchingEnd));
    }

    [Fact]
    public void Parse_ReportsTheLimitInTheMessage()
    {
        var exception = Assert.Throws<ArgumentException>(() => Glob.Parse(string.Concat(Enumerable.Repeat("**/a/", 200)), GlobDialect.Standard));
        Assert.Contains("more than 128 '**'", exception.Message, StringComparison.Ordinal);
    }

    // The time was quadratic: with these lengths, the test would take more than an hour
    [Theory]
    [InlineData("[")]
    [InlineData("[a")]
    [InlineData("[[:alpha:]")]
    [InlineData("[\\]")]
    [InlineData("[!")]
    [InlineData("[a-")]
    public void Posix_UnterminatedBrackets_AreParsedInLinearTime(string text)
    {
        var pattern = string.Concat(Enumerable.Repeat(text, 1_000_000 / text.Length));
        foreach (var dialect in (GlobDialect[])[GlobDialect.Posix, GlobDialect.PosixPath])
        {
            Assert.True(Glob.TryParse(pattern, dialect, GlobOptions.None, out _));
        }
    }

    // The end of the pattern, or the next ']', was searched again for each "[:": with these lengths, the test would take minutes
    [Theory]
    [InlineData("", false)]
    [InlineData("]", true)]
    [InlineData(":]", false)]
    public void Git_UnterminatedCharacterClasses_AreParsedInLinearTime(string end, bool expected)
    {
        var pattern = "[" + string.Concat(Enumerable.Repeat("[:", 2_000_000)) + "a" + end;
        var stopwatch = ThreadCpuStopwatch.StartNew();
        Assert.Equal(expected, Glob.TryParse(pattern, GlobDialect.Git, GlobOptions.None, out _));
        var elapsed = stopwatch.Elapsed;
        Assert.True(elapsed < TimeSpan.FromSeconds(10), $"Parsing {pattern.Length} characters took {elapsed} of CPU time");
    }

    // Each wildcard and each literal moved the parts after it: 1,000,000 characters took more than 30 seconds of CPU time
    [Fact]
    public void ManyWildcardsInASegment_AreParsedInLinearTime()
    {
        var pattern = string.Concat(Enumerable.Repeat("*a", 500_000));
        var stopwatch = ThreadCpuStopwatch.StartNew();
        Assert.True(Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.None, out _));
        var elapsed = stopwatch.Elapsed;
        Assert.True(elapsed < TimeSpan.FromSeconds(10), $"Parsing {pattern.Length} characters took {elapsed} of CPU time");
    }

    // The literal was copied for each character set that it ends with: 100,000 characters allocated 1 to 2 GB
    [Theory]
    [InlineData("[a][b]")]
    [InlineData("a[b]")]
    public void ManyCharacterSetsInASegment_AreParsedInLinearMemory(string text)
    {
        var pattern = string.Concat(Enumerable.Repeat(text, 100_000 / text.Length));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.True(allocated < 200_000_000, $"Parsing {pattern.Length} characters allocates {allocated} bytes");
        Assert.True(glob.IsMatch(string.Concat(Enumerable.Repeat("ab", 100_000 / text.Length))));
        Assert.False(glob.IsMatch(string.Concat(Enumerable.Repeat("ab", (100_000 / text.Length) - 1))));
    }

    [Theory]
    [InlineData("a[b]c[d]*[e]f", "abcdxef", true)]
    [InlineData("a[b]c[d]*[e]f", "abcdxe", false)]
    [InlineData("*a[b]*c[d]*", "xabxcdx", true)]
    [InlineData("*a[b]*c[d]*", "xabxdcx", false)]
    [InlineData("[a]?[b][c]", "axbc", true)]
    [InlineData("[a]?[b][c]", "axcb", false)]
    [InlineData("?[a][b]*[c]*[d][e]", "xabcde", true)]
    [InlineData("?[a][b]*[c]*[d][e]", "xabde", false)]
    public void LiteralsAndCharacterSetsAroundWildcards(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Standard).IsMatch(path));
    }

    [Theory]
    [InlineData("[[a]", "[a", false)]
    [InlineData("[[a]", "[", true)]
    [InlineData("[[a]", "a", true)]
    [InlineData("[a[b]", "a[b]", false)]
    [InlineData("[a[b]", "[", true)]
    [InlineData("a[b[c", "a[b[c", true)]
    [InlineData("[a[b", "[a[b", true)]
    [InlineData("[]a[b", "[]a[b", true)]
    [InlineData("[a]b[c", "ab[c", true)]
    [InlineData("[a[:alpha:]", "[a:", true)]
    [InlineData("[a[:alpha:]", "a", false)]
    [InlineData("[[:alpha:]x", "[:x", true)]
    public void Posix_BracketsAroundUnterminatedOnes(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Posix).IsMatch(path));
    }

    // '\' is between 'Z' and 'a', and only Windows reads it as a separator of the paths
    [Fact]
    public void Standard_RangeHoldingABackslash_IsValidOnEveryOperatingSystem()
    {
        var glob = Glob.Parse("[A-z]*", GlobDialect.Standard);
        Assert.True(glob.IsMatch("Program.cs"));
        Assert.True(glob.IsMatch("program.cs"));
        Assert.False(glob.IsMatch("1.cs"));
        Assert.Equal(!OperatingSystem.IsWindows(), glob.IsMatch(@"\a"));

        Assert.False(Glob.TryParse("[+-A]*", GlobDialect.Standard, GlobOptions.None, out _));
        Assert.False(Glob.TryParse("[a/]*", GlobDialect.Standard, GlobOptions.None, out _));
    }
}
