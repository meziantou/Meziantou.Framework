namespace Meziantou.Framework.Language.Regex.Tests;

public sealed class RegexSyntaxFactoryTests
{
    [Theory]
    [InlineData('a', "a")]
    [InlineData('0', "0")]
    [InlineData('.', @"\.")]
    [InlineData('*', @"\*")]
    [InlineData('(', @"\(")]
    [InlineData('[', @"\[")]
    [InlineData(']', @"\]")]
    [InlineData('\\', @"\\")]
    [InlineData('|', @"\|")]
    [InlineData('^', @"\^")]
    [InlineData('$', @"\$")]
    [InlineData('-', @"\-")]
    [InlineData('#', @"\#")]
    [InlineData(' ', @"\ ")]
    public void Literal_EscapesWhatHasToBeEscaped(char value, string expected)
    {
        Assert.Equal(expected, SyntaxFactory.Literal(value, RegexDialect.Net).ToFullString());
    }

    /// <summary>What the factory builds has to parse back to what it says it is.</summary>
    [Fact]
    public void LiteralText_ProducesAPatternThatMatchesTheTextItself()
    {
        const string Text = @"a.b*c(d)[e]{f}|g^h$i\j#k l-m";

        var built = SyntaxFactory.LiteralText(Text, RegexDialect.Net).ToFullString();
        var tree = RegexSyntaxAssert.TextIsFaithful(built, RegexDialect.Net);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<RegexQuantifiedSyntax>());
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<RegexGroupSyntax>());
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<RegexCharacterClassSyntax>());
    }

    [Fact]
    public void Group_WrapsItsBody()
    {
        var group = SyntaxFactory.Group(SyntaxFactory.Alternation(SyntaxFactory.LiteralText("ab", RegexDialect.Net)));

        Assert.Equal("(ab)", group.ToFullString());
    }

    [Fact]
    public void Alternation_InsertsOneBarBetweenBranches()
    {
        var alternation = SyntaxFactory.Alternation(
            SyntaxFactory.LiteralText("a", RegexDialect.Net),
            SyntaxFactory.LiteralText("b", RegexDialect.Net),
            SyntaxFactory.LiteralText("c", RegexDialect.Net));

        Assert.Equal("a|b|c", alternation.ToFullString());
    }

    [Theory]
    [InlineData('*', RegexQuantifierMode.Greedy, "a*")]
    [InlineData('+', RegexQuantifierMode.Lazy, "a+?")]
    [InlineData('?', RegexQuantifierMode.Possessive, "a?+")]
    public void Quantified_WritesTheOperatorAndItsModifier(char quantifier, RegexQuantifierMode mode, string expected)
    {
        var atom = (RegexAtomSyntax)SyntaxFactory.Literal('a', RegexDialect.Net);

        Assert.Equal(expected, SyntaxFactory.Quantified(atom, quantifier, mode).ToFullString());
    }

    [Theory]
    [InlineData(2, 2, "a{2}")]
    [InlineData(2, null, "a{2,}")]
    [InlineData(2, 5, "a{2,5}")]
    public void Quantified_WritesBounds(int min, int? max, string expected)
    {
        var atom = (RegexAtomSyntax)SyntaxFactory.Literal('a', RegexDialect.Net);

        var built = SyntaxFactory.Quantified(atom, min, max).ToFullString();
        Assert.Equal(expected, built);

        var tree = RegexSyntaxAssert.TextIsFaithful(built, RegexDialect.Net);
        var quantified = Assert.IsType<RegexQuantifiedSyntax>(tree.GetRoot().Alternation.Branches[0].Terms[0]);
        Assert.Equal(min, quantified.Quantifier.MinCount);
        Assert.Equal(max, quantified.Quantifier.MaxCount);
    }

    [Fact]
    public void CharacterClass_WritesItsMembers()
    {
        var characterClass = SyntaxFactory.CharacterClass(
            negated: true,
            SyntaxFactory.CharacterRange('a', 'z', RegexDialect.Net),
            SyntaxFactory.ClassEscape('d'));

        var built = characterClass.ToFullString();
        Assert.Equal(@"[^a-z\d]", built);

        var tree = RegexSyntaxAssert.TextIsFaithful(built, RegexDialect.Net);
        Assert.Empty(tree.GetDiagnostics());
    }

    [Fact]
    public void Anchor_WritesEveryKind()
    {
        foreach (var kind in Enum.GetValues<RegexAnchorKind>())
        {
            var built = SyntaxFactory.Anchor(kind).ToFullString();

            // The word anchors are the GNU ones, which only the POSIX dialects have.
            var dialect = kind is RegexAnchorKind.StartOfWord or RegexAnchorKind.EndOfWord ? RegexDialect.PosixExtended : RegexDialect.PcrePerl;
            var tree = RegexSyntaxAssert.TextIsFaithful(built, dialect);

            var anchor = Assert.Single(tree.GetRoot().DescendantNodes().OfType<RegexAnchorSyntax>());
            Assert.Equal(kind, anchor.AnchorKind);
        }
    }

    /// <summary>
    /// In a basic expression the escaped form is the construct, so escaping a parenthesis there would open a group
    /// rather than match one. The literal is the bare character.
    /// </summary>
    [Theory]
    [InlineData('(', "(")]
    [InlineData(')', ")")]
    [InlineData('{', "{")]
    [InlineData('}', "}")]
    [InlineData('+', "+")]
    [InlineData('?', "?")]
    [InlineData('|', "|")]
    [InlineData('.', @"\.")]
    [InlineData('*', @"\*")]
    [InlineData('[', @"\[")]
    public void PosixBasicLeavesTheEscapedDelimitersBare(char value, string expected)
    {
        Assert.Equal(expected, SyntaxFactory.Literal(value, RegexDialect.PosixBasic).ToFullString());
    }

    [Theory]
    [InlineData('(', @"\(")]
    [InlineData('{', @"\{")]
    [InlineData('+', @"\+")]
    [InlineData('|', @"\|")]
    public void PosixExtendedEscapesTheCharactersThatAreConstructsThere(char value, string expected)
    {
        Assert.Equal(expected, SyntaxFactory.Literal(value, RegexDialect.PosixExtended).ToFullString());
    }

    /// <summary>Whatever the factory escapes has to parse back as a literal, in the dialect it was built for.</summary>
    [Theory]
    [InlineData("net")]
    [InlineData("javascript")]
    [InlineData("pcre")]
    [InlineData("ere")]
    [InlineData("bre")]
    public void AnEscapedLiteralParsesBackAsOneAtomInItsOwnDialect(string dialectName)
    {
        Assert.True(RegexDialect.TryParse(dialectName, out var dialect));

        foreach (var value in Characters)
        {
            var built = SyntaxFactory.Literal(value, dialect).ToFullString();
            foreach (var options in PatternOptions(dialect))
            {
                var tree = RegexSyntaxAssert.TextIsFaithful(built, options);

                Assert.Empty(tree.GetDiagnostics(), $"[{built}] built for {value} in {dialectName} with {options.PatternOptions}");
                Assert.Equal(value.ToString(), GetValue(Assert.Single(tree.GetRoot().Alternation.Branches[0].Terms)));
            }
        }
    }

    private const string Characters = "aZ_1 .*+?[]{}()|^$\\-#/<>=!:;,&%@~`'\"\t\n\r\f\v\u0085\u00E9\u200E\u200F\u2028\u2029";

    /// <summary>The options a literal does not know about, but has to be valid with.</summary>
    private static RegexParseOptions[] PatternOptions(RegexDialect dialect) => dialect.Family switch
    {
        RegexDialectFamily.JavaScript => [new(dialect), new(dialect) { PatternOptions = RegexPatternOptions.Unicode }, new(dialect) { PatternOptions = RegexPatternOptions.UnicodeSets }],
        RegexDialectFamily.Dotnet or RegexDialectFamily.Pcre => [new(dialect), new(dialect) { PatternOptions = RegexPatternOptions.IgnorePatternWhitespace }],
        _ => [new(dialect)],
    };

    private static string? GetValue(SyntaxNode? node) => node switch
    {
        RegexLiteralSyntax literal => literal.LiteralToken.ValueText,
        RegexCharacterEscapeSyntax escape => escape.Value,
        RegexCollatingElementSyntax collatingElement => collatingElement.TextToken.Text,
        _ => null,
    };

    /// <summary>
    /// A member may stand anywhere in a class: alone, first, last, next to itself, or at either end of a range. The same
    /// patterns were run by .NET, V8, PCRE2 and GNU grep, which match the characters the tree says.
    /// </summary>
    [Theory]
    [InlineData("net")]
    [InlineData("javascript")]
    [InlineData("pcre")]
    [InlineData("ere")]
    [InlineData("bre")]
    public void AClassLiteralParsesBackAsOneMemberInItsOwnDialect(string dialectName)
    {
        Assert.True(RegexDialect.TryParse(dialectName, out var dialect));

        foreach (var value in Characters)
        {
            var member = SyntaxFactory.ClassLiteral(value, dialect);
            var low = value < '!' ? value : '!';
            var high = value > '~' ? value : '~';
            var characterClass = SyntaxFactory.CharacterClass(
                negated: false,
                member,
                member,
                SyntaxFactory.CharacterRange(low, value, dialect),
                SyntaxFactory.CharacterRange(value, high, dialect),
                member).ToFullString();

            foreach (var options in PatternOptions(dialect))
            {
                var tree = RegexSyntaxAssert.TextIsFaithful(characterClass, options);
                Assert.Empty(tree.GetDiagnostics(), $"[{characterClass}] built for {value} in {dialectName} with {options.PatternOptions}");

                var parsed = Assert.IsType<RegexCharacterClassSyntax>(Assert.Single(tree.GetRoot().Alternation.Branches[0].Terms));
                Assert.False(parsed.IsNegated);
                Assert.HasCount(5, parsed.Members);

                var text = value.ToString();
                var first = Assert.IsType<RegexCharacterRangeSyntax>(parsed.Members[2]);
                var second = Assert.IsType<RegexCharacterRangeSyntax>(parsed.Members[3]);
                Assert.Equal([text, text, text], new[] { parsed.Members[0], parsed.Members[1], parsed.Members[4] }.Select(GetValue));
                Assert.Equal([low.ToString(), text, text, high.ToString()], new SyntaxNode?[] { first.Start, first.End, second.Start, second.End }.Select(GetValue));
            }
        }
    }

    [Theory]
    [InlineData('-', @"\x2D")]
    [InlineData('#', "#")]
    [InlineData(' ', " ")]
    [InlineData('\t', "\t")]
    [InlineData('\n', @"\n")]
    [InlineData('\r', @"\r")]
    [InlineData('\u2028', @"\u2028")]
    [InlineData('/', @"\/")]
    [InlineData('.', @"\.")]
    [InlineData('}', @"\}")]
    public void JavaScriptOnlyHasABackslashBeforeTheSyntaxCharacters(char value, string expected) =>
        Assert.Equal(expected, SyntaxFactory.Literal(value, RegexDialect.JavaScript).ToFullString());

    [Theory]
    [InlineData("ere", '[', ']', "[[.[.]-[.].]]")]
    [InlineData("ere", '\\', 'a', @"[\-a]")]
    [InlineData("ere", 'a', 'z', "[a-z]")]
    [InlineData("bre", '^', '~', "[[.^.]-~]")]
    [InlineData("net", '[', ']', @"[\[-\]]")]
    [InlineData("javascript", '!', '-', @"[\x21-\x2D]")]
    [InlineData("pcre", ':', '=', @"[\:-\=]")]
    public void CharacterRange_WritesItsEndsForAClass(string dialectName, char first, char last, string expected)
    {
        Assert.True(RegexDialect.TryParse(dialectName, out var dialect));

        Assert.Equal(expected, SyntaxFactory.CharacterClass(negated: false, SyntaxFactory.CharacterRange(first, last, dialect)).ToFullString());
    }

    [Theory]
    [InlineData("bre", @"\(a\{1,3\}\|b*c\+d\?\)")]
    [InlineData("ere", "(a{1,3}|b*c+d?)")]
    [InlineData("net", "(a{1,3}|b*c+d?)")]
    [InlineData("javascript", "(a{1,3}|b*c+d?)")]
    [InlineData("pcre", "(a{1,3}|b*c+d?)")]
    public void AConstructIsSpelledTheWayTheDialectDoes(string dialectName, string expected)
    {
        Assert.True(RegexDialect.TryParse(dialectName, out var dialect));

        var group = SyntaxFactory.Group(
            SyntaxFactory.Alternation(
                dialect,
                SyntaxFactory.Sequence(SyntaxFactory.Quantified(SyntaxFactory.Literal('a', dialect), 1, 3, dialect)),
                SyntaxFactory.Sequence(
                    SyntaxFactory.Quantified(SyntaxFactory.Literal('b', dialect), '*', dialect),
                    SyntaxFactory.Quantified(SyntaxFactory.Literal('c', dialect), '+', dialect),
                    SyntaxFactory.Quantified(SyntaxFactory.Literal('d', dialect), '?', dialect))),
            dialect,
            number: 1);

        var built = group.ToFullString();
        Assert.Equal(expected, built);

        var tree = RegexSyntaxAssert.TextIsFaithful(built, dialect);
        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal([1], tree.Captures.Select(capture => capture.Number));
        Assert.HasCount(4, tree.GetRoot().DescendantNodes().OfType<RegexQuantifiedSyntax>());
        Assert.HasCount(2, Assert.Single(tree.GetRoot().DescendantNodes().OfType<RegexCapturingGroupSyntax>()).Alternation.Branches);
    }

    [Theory]
    [InlineData("net", RegexQuantifierMode.Lazy, true)]
    [InlineData("net", RegexQuantifierMode.Possessive, false)]
    [InlineData("javascript", RegexQuantifierMode.Possessive, false)]
    [InlineData("pcre", RegexQuantifierMode.Possessive, true)]
    [InlineData("ere", RegexQuantifierMode.Lazy, false)]
    [InlineData("bre", RegexQuantifierMode.Greedy, true)]
    public void Quantified_RejectsAModeTheDialectDoesNotHave(string dialectName, RegexQuantifierMode mode, bool isSupported)
    {
        Assert.True(RegexDialect.TryParse(dialectName, out var dialect));
        var literal = SyntaxFactory.Literal('a', dialect);

        if (isSupported)
        {
            Assert.Empty(RegexSyntaxAssert.TextIsFaithful(SyntaxFactory.Quantified(literal, '*', dialect, mode).ToFullString(), dialect).GetDiagnostics());
            Assert.Empty(RegexSyntaxAssert.TextIsFaithful(SyntaxFactory.Quantified(literal, 1, 2, dialect, mode).ToFullString(), dialect).GetDiagnostics());
        }
        else
        {
            Assert.Throws<ArgumentException>(() => SyntaxFactory.Quantified(literal, '*', dialect, mode));
            Assert.Throws<ArgumentException>(() => SyntaxFactory.Quantified(literal, 1, 2, dialect, mode));
        }
    }

    [Fact]
    public void Quantified_RejectsAnOperatorThatIsNotOne()
    {
        var literal = (RegexAtomSyntax)SyntaxFactory.Literal('a', RegexDialect.Net);

        Assert.Throws<ArgumentOutOfRangeException>(() => SyntaxFactory.Quantified(literal, 'x'));
    }
}
