using System.Globalization;

namespace Meziantou.Framework.Language.Regex.Tests;

/// <summary>The PCRE constructs the other dialects do not have.</summary>
public sealed class RegexPcreTests
{
    private static RegexSyntaxTree Parse(string pattern)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);
        Assert.Empty(tree.GetDiagnostics(), $"[{pattern}] reported {string.Join(",", tree.GetDiagnostics().Select(d => d.Id))}");

        return tree;
    }

    [Theory]
    [InlineData("(?R)")]
    [InlineData("(a)(?1)")]
    [InlineData("(?<n>a)(?&n)")]
    [InlineData("(?<n>a)(?P>n)")]
    [InlineData(@"(a)\g<1>")]
    [InlineData(@"(?<n>a)\g<n>")]
    [InlineData(@"(?<n>a)\g'n'")]
    public void EverySubroutineSpellingIsARecursionNode(string pattern)
    {
        Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexRecursionSyntax>());
    }

    [Theory]
    [InlineData(@"(a)\g{1}", "1")]
    [InlineData(@"(a)\g1", "1")]
    [InlineData(@"(a)\g{-1}", "-1")]
    [InlineData(@"(?<n>a)\g{n}", "n")]
    [InlineData(@"(?<n>a)(?P=n)", "n")]
    [InlineData(@"(?<n>a)\k{ n }", "n")]
    [InlineData("(?<n>a)\\k{\tn }", "n")]
    [InlineData(@"(?<n>a)\g{ n }", "n")]
    [InlineData(@"(a)\g{ 1 }", "1")]
    [InlineData(@"(a)\g{ -1 }", "-1")]
    public void EveryReferenceSpellingIsANamedBackreferenceNode(string pattern, string name)
    {
        var reference = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexNamedBackreferenceSyntax>());

        Assert.Equal(name, reference.Name);
    }

    [Theory]
    [InlineData("(?C)", "")]
    [InlineData("(?C1)", "1")]
    [InlineData("(?C255)", "255")]
    [InlineData(@"(?C""text"")", @"""text""")]
    public void ACalloutKeepsItsBody(string pattern, string value)
    {
        var callout = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexCalloutSyntax>());

        Assert.Equal(value, callout.Value);
    }

    [Theory]
    [InlineData(@"\h")]
    [InlineData(@"\H")]
    [InlineData(@"\v")]
    [InlineData(@"\V")]
    [InlineData(@"\R")]
    [InlineData(@"\X")]
    [InlineData(@"\N")]
    [InlineData(@"[\h\v]")]
    public void TheExtraShorthandClassesAreClassEscapes(string pattern)
    {
        Assert.NotEmpty(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexCharacterClassEscapeSyntax>());
    }

    /// <summary><c>\R</c> and <c>\X</c> are capitals without a lower-case counterpart, so they negate nothing.</summary>
    [Theory]
    [InlineData(@"\H", true)]
    [InlineData(@"\V", true)]
    [InlineData(@"\h", false)]
    [InlineData(@"\R", false)]
    [InlineData(@"\X", false)]
    public void OnlyTheLettersThatComeInPairsAreNegations(string pattern, bool negated)
    {
        var escape = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexCharacterClassEscapeSyntax>());

        Assert.Equal(negated, escape.IsNegated);
    }

    [Theory]
    [InlineData(@"\o{101}", "A")]
    [InlineData(@"\N{U+0041}", "A")]
    [InlineData(@"\N{U+1F600}", "\U0001F600")]
    public void ABracedNumericEscapeNamesItsCharacter(string pattern, string value)
    {
        var escape = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexCharacterEscapeSyntax>());

        Assert.Equal(value, escape.Value);
    }

    [Theory]
    [InlineData(@"\o{99}")]
    [InlineData(@"\o{}")]
    [InlineData(@"\N{X+41}")]
    [InlineData(@"\N{U+110000}")]
    [InlineData(@"\N{U+D800}")]
    public void AMalformedBracedNumericEscapeIsReported(string pattern)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Contains(tree.GetDiagnostics(), d => d.Id == "REGEX0012");
    }

    /// <summary><c>\N</c> alone is "any character except a newline"; <c>\N{…}</c> names a code point.</summary>
    [Fact]
    public void TheBraceDecidesWhichEscapeBackslashNIs()
    {
        Assert.NotEmpty(Parse(@"\Na").GetRoot().DescendantNodes().OfType<RegexCharacterClassEscapeSyntax>());
        Assert.NotEmpty(Parse(@"\N{U+0041}").GetRoot().DescendantNodes().OfType<RegexCharacterEscapeSyntax>());
    }

    [Theory]
    [InlineData(@"\p{^L}", "L", true)]
    [InlineData(@"\P{L}", "L", true)]
    [InlineData(@"\p{L}", "L", false)]
    public void APropertyMayBeNegatedEitherWay(string pattern, string name, bool negated)
    {
        var category = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexUnicodeCategorySyntax>());

        Assert.Equal(name, category.Name);
        Assert.Equal(negated, category.IsNegated);
    }

    [Theory]
    [InlineData("(?J)a")]
    [InlineData("(?U)a")]
    [InlineData("(?J:a)")]
    public void ThePcreOptionLettersAreAccepted(string pattern) => Parse(pattern);

    [Theory]
    [InlineData("(*SKIP)a", "SKIP")]
    [InlineData("(*MARK:name)a", "MARK:name")]
    [InlineData("(*PRUNE)a", "PRUNE")]
    public void ABacktrackingVerbKeepsItsName(string pattern, string name)
    {
        var verb = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexBacktrackingVerbSyntax>());

        Assert.Equal(name, verb.Name);
    }

    [Theory]
    [InlineData(@"(a)\g{9}", "REGEX0030")]
    [InlineData(@"(?<n>a)\g{other}", "REGEX0031")]
    [InlineData(@"\g", "REGEX0019")]
    [InlineData(@"\g0", "REGEX0030")]
    [InlineData(@"\g{0}", "REGEX0030")]
    [InlineData(@"\g{00}", "REGEX0030")]
    [InlineData(@"\g{}", "REGEX0019")]
    [InlineData(@"\g{ }", "REGEX0019")]
    [InlineData(@"\g<>", "REGEX0019")]
    [InlineData(@"\g''", "REGEX0019")]
    [InlineData(@"(?<n>a)(?&n )", "REGEX0002")]
    public void AReferenceToNothingIsReported(string pattern, string id)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Contains(tree.GetDiagnostics(), d => d.Id == id);
    }

    /// <summary>A name is made of characters, which may be outside the Basic Multilingual Plane, wherever it is written.</summary>
    [Theory]
    [InlineData(@"\k{*}")]
    [InlineData(@"\k<*>")]
    [InlineData(@"\k'*'")]
    [InlineData(@"\g{*}")]
    [InlineData(@"\g<*>")]
    [InlineData("(?&*)")]
    [InlineData("(?P>*)")]
    [InlineData("(?P=*)")]
    [InlineData("(?(*)a|b)")]
    [InlineData("(?(<*>)a|b)")]
    [InlineData("(?(R&*)a|b)")]
    [InlineData("(*scs:(<*>)a)")]
    public void ANameOutsideTheBasicMultilingualPlaneCanBeReferenced(string reference)
    {
        Parse("(?<\U0001D49C\u00E9>x)" + reference.Replace("*)", "\U0001D49C\u00E9)", StringComparison.Ordinal).Replace("*>", "\U0001D49C\u00E9>", StringComparison.Ordinal).Replace("*'", "\U0001D49C\u00E9'", StringComparison.Ordinal).Replace("*}", "\U0001D49C\u00E9}", StringComparison.Ordinal));
    }

    /// <summary>A name cannot start with a digit, whatever the script the digit is from.</summary>
    [Fact]
    public void ANameCannotStartWithADigitOutsideAscii()
    {
        var tree = RegexSyntaxAssert.TextIsFaithful("(?<\u0663a>x)", RegexDialect.PcrePerl);

        Assert.Contains(tree.GetDiagnostics(), d => d.Id == "REGEX0017");
    }

    /// <summary>The Python spelling only names a group: the look-behind is written without the P.</summary>
    [Theory]
    [InlineData("(?P<=a)")]
    [InlineData("(?P<!a)")]
    [InlineData("(?P<*a)")]
    public void ThePythonSpellingIsNotALookbehind(string pattern)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Contains(tree.GetDiagnostics(), d => d.Id == "REGEX0017");
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<RegexLookaroundSyntax>());
    }

    [Theory]
    [InlineData("(?*a)", RegexLookaroundKind.PositiveLookahead)]
    [InlineData("(*napla:a)", RegexLookaroundKind.PositiveLookahead)]
    [InlineData("(?<*a)", RegexLookaroundKind.PositiveLookbehind)]
    [InlineData("(*naplb:a)", RegexLookaroundKind.PositiveLookbehind)]
    public void ANonAtomicAssertionIsALookaround(string pattern, RegexLookaroundKind kind)
    {
        var lookaround = Assert.Single(Parse(pattern + "+").GetRoot().DescendantNodes().OfType<RegexLookaroundSyntax>());

        Assert.Equal(kind, lookaround.LookaroundKind);
        Assert.Equal(kind == RegexLookaroundKind.PositiveLookbehind, lookaround.IsLookbehind);
    }

    [Theory]
    [InlineData("(?<*a+)", "REGEX0092")]
    [InlineData(@"(?*a\K)", "REGEX0015")]
    [InlineData("(?(?*a)b|c)", "REGEX0093")]
    [InlineData("(?(?<*a)b|c)", "REGEX0093")]
    [InlineData("(?(*napla:a)b|c)", "REGEX0093")]
    [InlineData("(?(*non_atomic_positive_lookbehind:a)b|c)", "REGEX0093")]
    public void ANonAtomicAssertionHasTheRestrictionsOfALookaroundAndCannotBeACondition(string pattern, string id)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Equal([id], tree.GetDiagnostics().Select(d => d.Id));
    }

    [Fact]
    public void OnlyPcreHasNonAtomicAssertions()
    {
        Assert.NotEmpty(RegexSyntaxAssert.TextIsFaithful("(?*a)", RegexDialect.Net).GetDiagnostics());
        Assert.NotEmpty(RegexSyntaxAssert.TextIsFaithful("(?<*a)", RegexDialect.Net).GetDiagnostics());
        Assert.NotEmpty(RegexSyntaxAssert.TextIsFaithful("(?<*a)", RegexDialect.JavaScript).GetDiagnostics());
    }

    [Theory]
    [InlineData("[[:<:]]", RegexAnchorKind.StartOfWord)]
    [InlineData("[[:>:]]", RegexAnchorKind.EndOfWord)]
    public void TheWordBoundaryBracketsAreAnchorsThatCanBeRepeated(string pattern, RegexAnchorKind kind)
    {
        var anchor = Assert.Single(Parse($"a{pattern}+(?<={pattern})").GetRoot().DescendantNodes().OfType<RegexQuantifiedSyntax>()).Term;

        Assert.Equal(kind, Assert.IsType<RegexAnchorSyntax>(anchor).AnchorKind);
    }

    [Theory]
    [InlineData("[^[:<:]]")]
    [InlineData("[[:<:]a]")]
    [InlineData("[a[:<:]]")]
    public void TheWordBoundaryBracketsMustStandAlone(string pattern)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Equal(["REGEX0110"], tree.GetDiagnostics().Select(d => d.Id));
    }

    [Theory]
    [InlineData("(a)(*scs:(1)a)", "*scs:(1)")]
    [InlineData("(a)(*scan_substring:(1)a+)", "*scan_substring:(1)")]
    [InlineData("(a)(?<n>b)(*scs:(1,-1,<n>,'n')a)+", "*scs:(1,-1,<n>,'n')")]
    [InlineData("(a)(*scs:(+1)(b))", "*scs:(+1)")]
    [InlineData("(a)(?<=(*scs:(1)a+))", "*scs:(1)")]
    public void AScanOfASubstringIsAGroupThatKeepsItsListInItsHeader(string pattern, string header)
    {
        var group = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexNonCapturingGroupSyntax>());

        Assert.Equal(header, group.GroupKindToken.Text);
    }

    [Theory]
    [InlineData("(a)(*scs:a)", "REGEX0019")]
    [InlineData("(a)(*scs:()a)", "REGEX0019")]
    [InlineData("(a)(*scs:(1,)a)", "REGEX0019")]
    [InlineData("(a)(*scs:( 1)a)", "REGEX0019")]
    [InlineData("(?<n>a)(*scs:(n)a)", "REGEX0019")]
    [InlineData("(a)(*scs:(0)a)", "REGEX0030")]
    [InlineData("(a)(*scs:(+0)a)", "REGEX0030")]
    [InlineData("(a)(*scs:(2)a)", "REGEX0030")]
    [InlineData("(a)(*scs:(<n>)a)", "REGEX0031")]
    [InlineData(@"(a)(*scs:(1)\K)", "REGEX0015")]
    [InlineData("(a)(?(*scs:(1)a)b)", "REGEX0093")]
    [InlineData("(a)(*scs:(1", "REGEX0002,REGEX0019")]
    public void AMalformedScanOfASubstringIsReported(string pattern, string ids)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Equal(ids.Split(','), tree.GetDiagnostics().Select(d => d.Id));
    }

    /// <summary>An alpha assertion that is a condition is not a group, but the groups in it are, and shift the ones after it.</summary>
    [Theory]
    [InlineData(@"(?(*pla:(a))b|c)(d)\2")]
    [InlineData(@"(?(*positive_lookahead:(a))b|c)(d)\2")]
    [InlineData(@"(?(?C1)(*pla:(a))b|c)(d)\2")]
    [InlineData(@"(?(?=(a))b|c)(d)\2")]
    public void AGroupInAnAssertionConditionCaptures(string pattern) =>
        Assert.Equal([1, 2], Parse(pattern).Captures.Select(capture => capture.Number));

    /// <summary>PCRE reads three octal digits as a code point; .NET keeps the low byte, as old versions of Perl do.</summary>
    [Theory]
    [InlineData(@"\377", "\u00FF", "\u00FF")]
    [InlineData(@"\400", "\u0100", "\0")]
    [InlineData(@"\777", "\u01FF", "\u00FF")]
    public void AnOctalEscapeOverAByteIsNotTruncated(string pattern, string pcre, string net)
    {
        Assert.Equal(pcre, Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexCharacterEscapeSyntax>()).Value);
        Assert.Equal(net, Assert.Single(RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.Net).GetRoot().DescendantNodes().OfType<RegexCharacterEscapeSyntax>()).Value);
    }

    [Fact]
    public void AnOctalEscapeOverAByteOrdersARange()
    {
        Parse(@"[a-\400]");
        Assert.Equal(["REGEX0009"], RegexSyntaxAssert.TextIsFaithful(@"[\400-a]", RegexDialect.PcrePerl).GetDiagnostics().Select(d => d.Id));
    }

    // ---- \Q…\E ----

    /// <summary>What the pattern is once its quotes are replaced, so the terms show what each quantifier applies to.</summary>
    [Theory]
    [InlineData(@"\Qab\E{2}", @"\Qa|b\E{2}")]
    [InlineData(@"\Qab\E+?", @"\Qa|b\E+?")]
    [InlineData(@"\Qa\E*", @"\Qa\E*")]
    [InlineData(@"\Qab\E(?#c)*", @"\Qa|b\E(?#c)*")]
    [InlineData("\\Qa\U0001F600\\E*", "\\Qa|\U0001F600\\E*")]
    [InlineData(@"\Qab\Ec", @"\Qab\E|c")]
    [InlineData(@"a\E*", @"a\E*")]
    [InlineData(@"a\Q\E\E*", @"a\Q\E\E*")]
    [InlineData(@"a+\E+", @"a+\E+")]
    [InlineData(@"a\Eb*", @"a|\E|b*")]
    [InlineData(@"\Qab\E\E*", @"\Qa|b\E\E*")]
    public void AQuantifierAfterAQuoteRepeatsOneCharacter(string pattern, string terms) =>
        Assert.Equal(terms, string.Join("|", Parse(pattern).GetRoot().Alternation.Branches[0].Terms));

    [Fact]
    public void TheTwoPartsOfASplitQuoteKeepOneDelimiterEach()
    {
        var terms = Parse(@"\Qabc\E+").GetRoot().Alternation.Branches[0].Terms;
        var first = Assert.IsType<RegexQuotedLiteralSyntax>(terms[0]);
        var last = Assert.IsType<RegexQuotedLiteralSyntax>(Assert.IsType<RegexQuantifiedSyntax>(terms[1]).Term);

        Assert.Equal((@"\Q", "ab", ""), (first.StartToken.Text, first.Value, first.EndToken.Text));
        Assert.Equal(("", "c", @"\E"), (last.StartToken.Text, last.Value, last.EndToken.Text));
    }

    [Theory]
    [InlineData(@"\E*")]
    [InlineData(@"\Q\E*")]
    [InlineData(@"(?i)\E*")]
    [InlineData(@"(\E*)")]
    [InlineData(@"\b\E*")]
    public void AQuoteThatQuotesNothingCannotBeRepeated(string pattern) =>
        Assert.Equal(["REGEX0005"], RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl).GetDiagnostics().Select(d => d.Id));

    [Fact]
    public void AQuantifiedQuoteInALookbehindHasTheLengthOfWhatItMatches() => Parse(@"(?<=\Qab\E{2}c)");

    /// <summary>
    /// The verdicts of PCRE2 10.49, which reads the content of a quote as the characters of the class and ignores the quotes that
    /// quote nothing.
    /// </summary>
    [Theory]
    [InlineData(@"[\Qab\E]", @"\Qab\E")]
    [InlineData(@"[\Qa\E-z]", @"\Qa\E-z")]
    [InlineData(@"[\Qab\E-z]", @"\Qa|b\E-z")]
    [InlineData(@"[a-\Qz\E]", @"a-\Qz\E")]
    [InlineData(@"[a-\Qzb\E]", @"a-\Qz|b\E")]
    [InlineData(@"[a-\Qzb\E-d]", @"a-\Qz|b\E-d")]
    [InlineData(@"[\Qa-z\E]", @"\Qa-z\E")]
    [InlineData(@"[\Qa\E-\Qz\E]", @"\Qa\E-\Qz\E")]
    [InlineData(@"[a\E-z]", @"a\E-z")]
    [InlineData(@"[a-\Ez]", @"a-\Ez")]
    [InlineData(@"[a\Q\E-\Q\Ez]", @"a\Q\E-\Q\Ez")]
    [InlineData(@"[a-\E]", @"a|-|\E")]
    [InlineData(@"[a-\Q\E]", @"a|-|\Q\E")]
    [InlineData(@"[a\E]", @"a|\E")]
    [InlineData(@"[\d-\E]", @"\d|-|\E")]
    [InlineData(@"[\E]a]", @"\E|]|a")]
    [InlineData(@"[+\Q-\E.]", @"+|\Q-\E|.")]
    public void AQuoteInAClassIsTheCharactersInIt(string pattern, string members)
    {
        var characterClass = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexCharacterClassSyntax>());

        Assert.False(characterClass.IsNegated);
        Assert.Equal(members, string.Join("|", characterClass.Members));
    }

    [Theory]
    [InlineData(@"[\E^a]")]
    [InlineData(@"[\Q\E^a]")]
    public void ACaretAfterAQuoteThatQuotesNothingNegatesTheClass(string pattern)
    {
        var characterClass = Assert.Single(Parse(pattern).GetRoot().DescendantNodes().OfType<RegexCharacterClassSyntax>());

        Assert.True(characterClass.IsNegated);
        Assert.Equal(["a"], characterClass.Members.Select(member => member.ToString()));
    }

    [Theory]
    [InlineData(@"[z-\Qab\E]", "REGEX0009")]
    [InlineData(@"[\Qaz\E-b]", "REGEX0009")]
    [InlineData(@"[\d\E-z]", "REGEX0016")]
    [InlineData(@"[a-\E\d]", "REGEX0016")]
    [InlineData(@"[[:alpha:]\Q\E-z]", "REGEX0016")]
    [InlineData(@"[\E]", "REGEX0003")]
    [InlineData(@"[\Qa]", "REGEX0003")]
    public void AQuoteInAClassDoesNotHideAnError(string pattern, string id) =>
        Assert.Equal([id], RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl).GetDiagnostics().Select(d => d.Id));

    // ---- the cost of large patterns ----

    /// <summary>
    /// Checking one option looked at the ones before it, checking one relative reference looked at the groups before it, and each
    /// quote that quotes nothing may be in front of a quantifier: none of them may cost a time quadratic in the pattern.
    /// </summary>
    [Theory(Timeout = 60_000)]
    [InlineData("(*UTF)", "", 200_000)]
    [InlineData("(a)", @"(?<=\g{-1})", 200_000)]
    [InlineData(@"a\E", "", 200_000)]
    [InlineData("a", @"\E", 400_000)]
    [InlineData("a", @"+\E", 400_000)]
    [InlineData("[a", @"\Q\E-", 200_000)]
    public async Task ALargePatternIsParsedInLinearTime(string first, string second, int count)
    {
        var pattern = string.Concat(Enumerable.Repeat(first, first.StartsWith("[", StringComparison.Ordinal) || first == "a" ? 1 : count)) + string.Concat(Enumerable.Repeat(second, count));

        await Task.Run(() => Assert.Equal(pattern, RegexSyntaxTree.ParseText(pattern, RegexDialect.PcrePerl).GetRoot().ToFullString()), TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// The groups do not nest, so nothing limits how many of them reference the next one: measuring the chain must not take one
    /// stack frame for each.
    /// </summary>
    [Fact]
    public void ALookbehindOverALongChainOfReferencesDoesNotOverflowTheStack()
    {
        const int Groups = 50_000;
        string CreateChain(string last) => string.Concat(Enumerable.Range(2, Groups - 1).Select(number => $"((?{number.ToString(CultureInfo.InvariantCulture)}))")) + $"({last})";

        Assert.Empty(RegexSyntaxTree.ParseText("(?<=(?1))" + CreateChain("a"), RegexDialect.PcrePerl).GetDiagnostics());
        Assert.Equal(["REGEX0092"], RegexSyntaxTree.ParseText("(?<=(?1))" + CreateChain("a+"), RegexDialect.PcrePerl).GetDiagnostics().Select(d => d.Id));
        Assert.Equal(["REGEX0092"], RegexSyntaxTree.ParseText("(?<=(?1))" + CreateChain("(?1)"), RegexDialect.PcrePerl).GetDiagnostics().Select(d => d.Id));
    }

    [Fact]
    public void ALookbehindOverALongChainOfBackreferencesDoesNotOverflowTheStack()
    {
        const int Groups = 20_000;
        var groups = "(a)" + string.Concat(Enumerable.Range(1, Groups - 1).Select(number => string.Create(CultureInfo.InvariantCulture, $"(\\{number})")));

        Assert.Empty(RegexSyntaxTree.ParseText(string.Create(CultureInfo.InvariantCulture, $"{groups}(?<=(?{Groups}))"), RegexDialect.PcrePerl).GetDiagnostics());
    }

    [Fact]
    public void StackedQuantifiersInALookbehindDoNotOverflowTheStack()
    {
        var pattern = "(?<=a" + string.Concat(Enumerable.Repeat("{1}", 50_000)) + ")";
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.PcrePerl);

        Assert.Contains(tree.GetDiagnostics(), diagnostic => diagnostic.Id == "REGEX0200");
    }

    /// <summary>None of this belongs to .NET, so the .NET dialect must not quietly accept it.</summary>
    [Theory]
    [InlineData("(?&n)")]
    [InlineData("(?C1)")]
    [InlineData(@"\o{101}")]
    public void NetDoesNotAcceptThePcreConstructs(string pattern)
    {
        var tree = RegexSyntaxAssert.TextIsFaithful(pattern, RegexDialect.Net);

        Assert.NotEmpty(tree.GetDiagnostics());
    }
}
