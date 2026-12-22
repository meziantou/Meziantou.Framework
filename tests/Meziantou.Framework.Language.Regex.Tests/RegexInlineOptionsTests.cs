namespace Meziantou.Framework.Language.Regex.Tests;

/// <summary>
/// Extended mode decides whether a space is trivia or a literal, and inline options can switch it part-way through a
/// pattern, so the question is answered per position rather than per tree. Each test here is one of those rules.
/// </summary>
public sealed class RegexInlineOptionsTests
{
    private static RegexSyntaxTree ParseExtended(string pattern) =>
        RegexSyntaxAssert.TextIsFaithful(pattern, new RegexParseOptions(RegexDialect.Net) { PatternOptions = RegexPatternOptions.IgnorePatternWhitespace });

    [Fact]
    public void WhitespaceIsLiteralOutsideExtendedMode()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("a b", RegexDialect.Net);

        Assert.Equal(3, tree.GetRoot().Alternation.Branches[0].Terms.Count);
        Assert.Empty(tree.GetRoot().DescendantTrivia());
    }

    [Fact]
    public void WhitespaceIsTriviaInExtendedMode()
    {
        var tree = ParseExtended("a b");

        Assert.Equal(2, tree.GetRoot().Alternation.Branches[0].Terms.Count);
        Assert.Single(tree.GetRoot().DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.WhitespaceTrivia);
    }

    [Fact]
    public void InlineOptionsTurnExtendedModeOnPartWayThrough()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("a b(?x)c d", RegexDialect.Net);

        // "a b" is three terms; after "(?x)" the space between "c" and "d" is trivia, so those are two.
        var terms = tree.GetRoot().Alternation.Branches[0].Terms;
        Assert.Equal(6, terms.Count);
        Assert.Single(tree.GetRoot().DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.WhitespaceTrivia);
    }

    [Fact]
    public void ACommentEndsAtALineFeedAndNotAtACarriageReturn()
    {
        var tree = ParseExtended("a#one\rtwo\nb");

        var comment = Assert.Single(tree.GetRoot().DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.PatternCommentTrivia);
        Assert.Equal("#one\rtwo", comment.ToString());
    }

    [Fact]
    public void ACommentGroupIsTriviaEvenOutsideExtendedMode()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("a(?#note)b", RegexDialect.Net);

        var comment = Assert.Single(tree.GetRoot().DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.InlineCommentTrivia);
        Assert.Equal("(?#note)", comment.ToString());
        Assert.Equal(2, tree.GetRoot().Alternation.Branches[0].Terms.Count);
    }

    [Fact]
    public void WhitespaceInsideACharacterClassStaysLiteralInExtendedMode()
    {
        var tree = ParseExtended("[ a # b ]");

        var characterClass = Assert.Single(tree.GetRoot().DescendantNodes().OfType<RegexCharacterClassSyntax>());
        Assert.Equal("[ a # b ]", characterClass.ToFullString());
        Assert.Empty(tree.GetRoot().DescendantTrivia());
    }

    [Fact]
    public void ALazyModifierIsSeparatedFromItsQuantifierByTrivia()
    {
        var tree = ParseExtended("a{2,3} ?");

        var quantified = Assert.IsType<RegexQuantifiedSyntax>(tree.GetRoot().Alternation.Branches[0].Terms[0]);
        Assert.Equal(RegexQuantifierMode.Lazy, quantified.Mode);
    }

    [Fact]
    public void OptionsAreRestoredByTheEnclosingCloseParenthesis()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("(?:(?i)a)b", RegexDialect.Net);

        var literals = tree.GetRoot().DescendantNodes().OfType<RegexLiteralSyntax>().ToArray();
        Assert.Equal(RegexPatternOptions.IgnoreCase, literals[0].Options);
        Assert.Equal(RegexPatternOptions.None, literals[1].Options);
    }

    /// <summary>
    /// The .NET engine does not restore options at an alternation bar, so <c>(?:a(?i)b|c)</c> matches an upper-case
    /// <c>C</c>. That is a real difference from some other engines and it deserves to be pinned down.
    /// </summary>
    [Fact]
    public void OptionsAreNotRestoredByAnAlternationBar()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("(?:a(?i)b|c)", RegexDialect.Net);

        var literals = tree.GetRoot().DescendantNodes().OfType<RegexLiteralSyntax>().ToArray();
        Assert.Equal(RegexPatternOptions.None, literals[0].Options);
        Assert.Equal(RegexPatternOptions.IgnoreCase, literals[1].Options);
        Assert.Equal(RegexPatternOptions.IgnoreCase, literals[2].Options);
    }

    [Fact]
    public void AnOptionsGroupScopesItsOptionsToItsBody()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("(?i:a)b", RegexDialect.Net);

        var group = Assert.Single(tree.GetRoot().DescendantNodes().OfType<RegexOptionsGroupSyntax>());
        Assert.Equal("i", group.OptionsText);
        Assert.Equal(RegexPatternOptions.IgnoreCase, group.InnerOptions);

        var literals = tree.GetRoot().DescendantNodes().OfType<RegexLiteralSyntax>().ToArray();
        Assert.Equal(RegexPatternOptions.IgnoreCase, literals[0].Options);
        Assert.Equal(RegexPatternOptions.None, literals[1].Options);
    }

    /// <summary>An option changes what follows it, not the options of the nodes it is in, which start before it.</summary>
    [Theory]
    [InlineData("net", "a(?i)b")]
    [InlineData("pcre", "a(?i)b")]
    public void ANodeHasTheOptionsInEffectWhereItStarts(string dialectName, string pattern)
    {
        Assert.True(RegexDialect.TryParse(dialectName, out var dialect));
        var root = RegexSyntaxAssert.TextIsFaithful(pattern, dialect).GetRoot();
        var terms = root.Alternation.Branches[0].Terms;

        Assert.Equal(RegexPatternOptions.None, root.Alternation.Options);
        Assert.Equal(RegexPatternOptions.None, root.Alternation.Branches[0].Options);
        Assert.Equal(RegexPatternOptions.None, terms[0].Options);

        var inlineOptions = Assert.IsType<RegexInlineOptionsSyntax>(terms[1]);
        Assert.Equal(RegexPatternOptions.None, inlineOptions.Options);
        Assert.Equal(RegexPatternOptions.IgnoreCase, inlineOptions.AppliedOptions);
        Assert.Equal(RegexPatternOptions.IgnoreCase, terms[2].Options);
    }

    [Theory]
    [InlineData("net", "(?i:a(?m)b)", RegexPatternOptions.IgnoreCase)]
    [InlineData("net", "(a(?m)b)", RegexPatternOptions.None)]
    [InlineData("net", "(?:a(?m)b)", RegexPatternOptions.None)]
    [InlineData("net", "(?<n>a(?m)b)", RegexPatternOptions.None)]
    [InlineData("net", "(?<=a(?m)b)", RegexPatternOptions.None)]
    [InlineData("net", "(?>a(?m)b)", RegexPatternOptions.None)]
    [InlineData("net", "(?(?=a)a(?m)b)", RegexPatternOptions.None)]
    [InlineData("pcre", "(?|a(?m)b)", RegexPatternOptions.None)]
    [InlineData("pcre", "(*pla:a(?m)b)", RegexPatternOptions.None)]
    [InlineData("pcre", "(?i:a(?m)b)", RegexPatternOptions.IgnoreCase)]
    [InlineData("javascript", "(?i:ab)", RegexPatternOptions.IgnoreCase)]
    public void AGroupHasTheOptionsOfItsParenthesisAndOfTheStartOfItsBody(string dialectName, string pattern, RegexPatternOptions inner)
    {
        Assert.True(RegexDialect.TryParse(dialectName, out var dialect));
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern + "+", dialect);
        Assert.Empty(tree.GetDiagnostics());

        var quantified = Assert.IsType<RegexQuantifiedSyntax>(tree.GetRoot().Alternation.Branches[0].Terms[0]);
        var group = (RegexGroupSyntax)quantified.Term;

        Assert.Equal(RegexPatternOptions.None, quantified.Options);
        Assert.Equal(RegexPatternOptions.None, group.Options);
        Assert.Equal(inner, group.InnerOptions);
    }

    /// <summary>The conformance to the engines of <c>(?xx)</c> was checked with PCRE2 10.49.</summary>
    [Theory]
    [InlineData("(?xx)[a b]", 2)]
    [InlineData("(?xx)[\ta ]", 1)]
    [InlineData("(?xx)[a - z]", 1)]
    [InlineData("(?xx)[ ^ a]", 1)]
    [InlineData("(?xx)[ ] a]", 2)]
    [InlineData("(?xx)[a\\ b]", 3)]
    [InlineData("(?xx)[a\nb]", 3)]
    [InlineData("(?xx)[a#b]", 3)]
    [InlineData("(?xx)[\\Qa b\\E]", 1)]
    [InlineData("(?xx)[a -]", 2)]
    [InlineData("(?^xx)[a b]", 2)]
    [InlineData("(?xx:[a b])", 2)]
    [InlineData("(?x)[a b]", 3)]
    [InlineData("(?xx)(?x)[a b]", 3)]
    [InlineData("(?xix)[a b]", 3)]
    [InlineData("(?xx)(?-x)[a b]", 3)]
    [InlineData("(?xx)(?^)[a b]", 3)]
    [InlineData("(?:(?xx))[a b]", 3)]
    public void ADoubledXMakesSpacesAndTabsOfAClassInsignificantInPcre(string pattern, int members)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Empty(tree.GetDiagnostics());
        Assert.HasCount(members, Assert.Single(tree.GetRoot().DescendantNodes().OfType<RegexCharacterClassSyntax>()).Members);
    }

    [Theory]
    [InlineData("(?xx)[ ]", "REGEX0003")]
    [InlineData("(?xx)[\\d - z]", "REGEX0016")]
    [InlineData("(?xx)[a - \\d]", "REGEX0016")]
    [InlineData("(?xx)[a-\\ z]", "REGEX0009")]
    public void ASpaceIgnoredInAClassDoesNotHideAnError(string pattern, string id)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Equal([id], tree.GetDiagnostics().Select(diagnostic => diagnostic.Id));
    }

    [Fact]
    public void TheOptionOfADoubledXCanBeSetForTheWholePattern()
    {
        const string Pattern = "a b[a b]";
        var pcre = RegexSyntaxAssert.TextIsFaithful(Pattern, new RegexParseOptions(RegexDialect.PcrePerl) { PatternOptions = RegexPatternOptions.IgnoreClassWhitespace });
        var net = RegexSyntaxAssert.TextIsFaithful(Pattern, new RegexParseOptions(RegexDialect.Net) { PatternOptions = RegexPatternOptions.IgnoreClassWhitespace });

        Assert.Equal("a|b|[a b]", string.Join("|", pcre.GetRoot().Alternation.Branches[0].Terms));
        Assert.HasCount(2, Assert.Single(pcre.GetRoot().DescendantNodes().OfType<RegexCharacterClassSyntax>()).Members);
        Assert.Equal("a| |b|[a b]", string.Join("|", net.GetRoot().Alternation.Branches[0].Terms));
        Assert.HasCount(3, Assert.Single(net.GetRoot().DescendantNodes().OfType<RegexCharacterClassSyntax>()).Members);
    }

    /// <summary>PCRE ignores the characters of Unicode's Pattern_White_Space; .NET and the others only the ASCII ones.</summary>
    [Theory]
    [InlineData('\u0085', true)]
    [InlineData('\u200E', true)]
    [InlineData('\u200F', true)]
    [InlineData('\u2028', true)]
    [InlineData('\u2029', true)]
    [InlineData('\u00A0', false)]
    [InlineData('\u2000', false)]
    public void PcreIgnoresTheUnicodePatternWhitespaceInExtendedMode(char space, bool isIgnored)
    {
        var pattern = $"(?x)a{space}+";
        var pcre = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl).GetRoot();
        var net = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.Net).GetRoot();

        Assert.Equal(isIgnored ? "a" : space.ToString(), Assert.Single(pcre.DescendantNodes().OfType<RegexQuantifiedSyntax>()).Term.ToString());
        Assert.Equal(space.ToString(), Assert.Single(net.DescendantNodes().OfType<RegexQuantifiedSyntax>()).Term.ToString());
    }

    [Fact]
    public void ExplicitCaptureStopsUnnamedGroupsFromCapturing()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("(?n)(a)(?<x>b)", RegexDialect.Net);

        var capture = Assert.Single(tree.Captures);
        Assert.Equal("x", capture.Name);
        Assert.Equal(1, capture.Number);
    }

    [Fact]
    public void AnInlineOptionSetterCannotBeQuantified()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("(?i)*", RegexDialect.Net);

        Assert.Single(tree.GetDiagnostics(), diagnostic => diagnostic.Id == "REGEX0005");
    }
}
