namespace Meziantou.Framework.Language.Css.Tests;

/// <summary>
/// Reparsing after an edit has to produce exactly what parsing the new text from scratch would.
/// </summary>
/// <remarks>
/// A parser that gets this wrong does not throw; it hands back a tree that quietly disagrees with its own text. So
/// the tests compare against a full parse rather than against expectations, over enough edits that the awkward cases
/// come up on their own.
/// </remarks>
public sealed class CssIncrementalParsingTests
{
    /// <summary>Style sheets to edit, including several that are already broken in the ways that matter.</summary>
    private static readonly string[] StyleSheets =
    [
        "",
        "  ",
        "/* only a comment */",
        "a{}",
        "a{} b{} c{}",
        "a { color: red }\n\nb { margin: 0 }\n\nc { top: 1px }\n",
        "a{}\r\nb{}\r\nc{}\r\n",
        "a{}/**/b{}/* x */ /* y */\n/* z */c{} /* end */",
        "@charset \"utf-8\";a{}b{}",
        "\uFEFF@charset \"utf-8\";\na{} b{}",
        "@import 'a';@import 'b';@namespace svg url(x);svg|a{} b{} svg|c{}",
        "@namespace a url(x);@namespace b url(y);a|x{} b|y{} a|z{}",
        "@layer a, b;@import 'x';@layer c;@import 'y';d{}",
        "a! {} @import 'x'; b{} @import 'y'; c{}",
        "@media print { a{} b{} } @supports (display: grid) { c{} } d{}",
        "@unknown x; @unknown { a: b } @unknown y; c{}",
        "<!-- a{} --> b{} <!-- --> c{}",
        "a{} } b{} } c{}",
        "a;b{} ;c{} d;",
        "a{(} b{} c{}) d{}",
        "a[{}] {} b(;) {} @x (;) ; c{}",
        "{} {} {}",
        "a{} {} @x",
        "a{} b{ color: red",
        "a{} b{} /* unterminated",
        "a{} b{ content: \"x\n } c{}",
        "a{b:c;d:e;&:hover{f:g}} h{unicode-range:U+26} i{j:u+a}",
        "a{x:url(y z)} b{x:url(y)} c{}",
        "a{}|b{} |c{}",
        "a{}b{}c{}d{}e{}f{}g{}h{}i{}j{}k{}l{}m{}",
    ];

    /// <summary>The fragments worth inserting: the ones that change how the text reads.</summary>
    private static readonly string[] Fragments =
    [
        "", " ", "\n", "\r", "\r\n", "/", "*", "/*", "*/", "\"", "'", "\\", "{", "}", "(", ")", "[", "]", ";", ":", ",", "|", "!",
        "<!--", "-->", "@", "@import 'z';", "@namespace a url(z);", "@namespace svg url(z);", "@layer z;", "@charset \"utf-8\";", "@media print {",
        "x", "x{}", "x{", "{}", "}{", "a!{}", "url(", "unicode-range:", "\uFEFF", "\uD83D", "1",
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ARandomEdit_ReparsesToTheSameTreeAsAFullParse(int seed)
    {
        var random = new DeterministicRandom(seed);
        foreach (var styleSheet in StyleSheets)
        {
            for (var iteration = 0; iteration < 200; iteration++)
            {
                AssertMatchesFullParse(styleSheet, RandomChange(random, styleSheet));
            }
        }
    }

    [Fact]
    public void InsertingEveryFragmentAtEveryPosition_ReparsesToTheSameTreeAsAFullParse()
    {
        foreach (var styleSheet in StyleSheets)
        {
            for (var position = 0; position <= styleSheet.Length; position++)
            {
                foreach (var fragment in Fragments)
                {
                    AssertMatchesFullParse(styleSheet, new TextChange(new TextSpan(position, 0), fragment));
                }
            }
        }
    }

    [Fact]
    public void RemovingEverySpan_ReparsesToTheSameTreeAsAFullParse()
    {
        foreach (var styleSheet in StyleSheets)
        {
            for (var start = 0; start < styleSheet.Length; start++)
            {
                for (var end = start + 1; end <= styleSheet.Length; end++)
                {
                    AssertMatchesFullParse(styleSheet, new TextChange(TextSpan.FromBounds(start, end), ""));
                }
            }
        }
    }

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void EditsAppliedOneAfterAnother_KeepMatchingAFullParse(int seed)
    {
        // Feeding a reparsed tree back in is the only way to notice a parser that corrupts the tree it produces.
        var random = new DeterministicRandom(seed);
        foreach (var styleSheet in StyleSheets)
        {
            for (var chain = 0; chain < 20; chain++)
            {
                var tree = CssSyntaxTree.ParseText(styleSheet);
                for (var step = 0; step < 8; step++)
                {
                    var change = RandomChange(random, tree.GetText().Text);
                    var expectedText = tree.GetText().WithChanges([change]);

                    tree = tree.WithChanges(change);

                    AssertSameAsFullParse(tree, expectedText.Text, $"seed {seed}, style sheet {Escape(styleSheet)}, step {step}");
                }
            }
        }
    }

    [Theory]
    [InlineData(0, 199)]
    [InlineData(100, 199)]
    // The last statement is always parsed again, as it may only end because the text does
    [InlineData(199, 199)]
    public void EditingOneRule_KeepsTheOthers(int index, int expectedReusedCount)
    {
        var tree = CssSyntaxTree.ParseText(CreateRules(200));
        var before = tree.GetRoot().Statements;
        var value = before[index].DescendantTokens().Single(token => token.Kind() == SyntaxKind.DimensionToken);

        var updated = tree.WithChanges(new TextChange(value.Span, "12345px"));
        var after = updated.GetRoot().Statements;

        Assert.HasCount(200, after);
        Assert.Equal(expectedReusedCount, updated.ReusedStatementCount);
        for (var i = 0; i < before.Count; i++)
        {
            Assert.Equal(i != index, before[i].IsIncrementallyIdenticalTo(after[i]), message: $"Statement {i}");
        }
    }

    [Fact]
    public void AddingAndRemovingRules_KeepsTheOthers()
    {
        var tree = CssSyntaxTree.ParseText(CreateRules(200));
        var position = tree.GetRoot().Statements[100].FullSpan.Start;

        var added = tree.WithChanges(new TextChange(new TextSpan(position, 0), ".x { }\n.y { }\n"));
        Assert.HasCount(202, added.GetRoot().Statements);

        // The edit starts after the "." that the added rules and the next one have in common, so it touches the rule before
        // it and the next one
        Assert.Equal(198, added.ReusedStatementCount);
        Assert.True(tree.GetRoot().Statements[199].IsIncrementallyIdenticalTo(added.GetRoot().Statements[201]));

        var removed = added.WithChanges(new TextChange(added.GetRoot().Statements[100].FullSpan, ""), new TextChange(added.GetRoot().Statements[101].FullSpan, ""));
        AssertSameAsFullParse(removed, tree.GetText().Text, "removing the rules");
        Assert.Equal(198, removed.ReusedStatementCount);
    }

    [Theory]
    [InlineData("/*")]
    [InlineData("{")]
    [InlineData("(")]
    [InlineData("url(")]
    public void AnEditThatChangesHowTheRestReads_KeepsOnlyWhatIsBefore(string fragment)
    {
        var tree = CssSyntaxTree.ParseText(CreateRules(200));
        var change = new TextChange(new TextSpan(tree.GetRoot().Statements[100].Span.Start, 0), fragment);

        var updated = tree.WithChanges(change);

        AssertSameAsFullParse(updated, tree.GetText().WithChanges([change]).Text, fragment);
        Assert.InRange(updated.ReusedStatementCount, 99, 100);
    }

    [Fact]
    public void AStatementThatDependsOnTheOnesBeforeIt_IsParsedAgain()
    {
        // The prefix is no longer declared, then declared again
        const string Text = "@namespace a url(x); b{} a|c{} d{}";
        var tree = CssSyntaxTree.ParseText(Text);
        Assert.Empty(tree.GetDiagnostics());

        var renamed = tree.WithChanges(new TextChange(new TextSpan(11, 1), "z"));
        AssertSameAsFullParse(renamed, "@namespace z url(x); b{} a|c{} d{}", "renaming the prefix");
        Assert.Single(renamed.GetDiagnostics());

        var restored = renamed.WithChanges(new TextChange(new TextSpan(11, 1), "a"));
        AssertSameAsFullParse(restored, Text, "restoring the prefix");
        Assert.Empty(restored.GetDiagnostics());

        // The first rule after which an import is misplaced is gone
        var misplaced = CssSyntaxTree.ParseText("a{} @import 'x';");
        Assert.Single(misplaced.GetDiagnostics());
        Assert.Empty(misplaced.WithChanges(new TextChange(new TextSpan(0, 3), "")).GetDiagnostics());
    }

    [Fact]
    public void ReparsingTheSameText_ReturnsTheSameTree()
    {
        var tree = CssSyntaxTree.ParseText("a{}");

        Assert.Same(tree, tree.WithChangedText(SourceText.From("a{}")));
    }

    [Fact]
    public void ReparsingATreeMadeFromARoot_ReadsTheWholeText()
    {
        // The two type selectors read back as a single one
        var root = CssSyntaxTree.ParseText("a{} b c{} d{}").GetRoot();
        var name = root.DescendantTokens().Single(token => token.Text is "b");
        var tree = CssSyntaxTree.Create(root.ReplaceToken(name, name.WithTrailingTrivia()));
        Assert.Equal("a{} bc{} d{}", tree.GetText().Text);

        AssertSameAsFullParse(tree.WithChangedText(tree.GetText()), "a{} bc{} d{}", "the same text");
        AssertSameAsFullParse(tree.WithChanges(new TextChange(new TextSpan(9, 1), "e")), "a{} bc{} e{}", "another rule");
    }

    [Fact]
    public void ADeclarationList_ReparsesToTheSameTreeAsAFullParse()
    {
        var options = new CssParseOptions { SourceKind = CssSourceKind.DeclarationList };
        var tree = CssSyntaxTree.ParseText("color: red; margin: 0; top: 1px", options);

        var updated = tree.WithChanges(new TextChange(new TextSpan(10, 1), ""));

        AssertSameAsFullParse(updated, "color: red margin: 0; top: 1px", "a declaration list");
    }

    private static string CreateRules(int count) => string.Concat(Enumerable.Range(0, count).Select(index => $".rule-{index} {{ width: {index}px; }}\n"));

    private static TextChange RandomChange(DeterministicRandom random, string text)
    {
        var start = random.Next(text.Length + 1);
        var kind = random.Next(10);

        if (kind < 4)
            return new TextChange(new TextSpan(start, 0), Fragments[random.Next(Fragments.Length)]);

        var length = Math.Min(random.Next(9), text.Length - start);
        if (kind < 7)
            return new TextChange(new TextSpan(start, length), "");

        return new TextChange(new TextSpan(start, length), Fragments[random.Next(Fragments.Length)]);
    }

    private static void AssertMatchesFullParse(string styleSheet, TextChange change)
    {
        var tree = CssSyntaxTree.ParseText(styleSheet);
        var newText = tree.GetText().WithChanges([change]);

        AssertSameAsFullParse(tree.WithChanges(change), newText.Text, $"style sheet {Escape(styleSheet)}, change [{change.Span.Start}..{change.Span.End}) -> {Escape(change.NewText)}");
    }

    private static void AssertSameAsFullParse(CssSyntaxTree incremental, string expectedText, string context)
    {
        var full = CssSyntaxTree.ParseText(expectedText, incremental.Options);

        Assert.Equal(expectedText, incremental.GetText().Text, message: context);
        Assert.Equal(expectedText, incremental.GetRoot().ToFullString(), message: context);

        var incrementalItems = incremental.GetRoot().DescendantNodesAndTokens().ToArray();
        var fullItems = full.GetRoot().DescendantNodesAndTokens().ToArray();

        Assert.HasCount(fullItems.Length, incrementalItems, message: $"{context}: the trees have different shapes.");
        for (var i = 0; i < fullItems.Length; i++)
        {
            var expected = fullItems[i];
            var actual = incrementalItems[i];
            if (expected.RawKind != actual.RawKind || expected.FullSpan != actual.FullSpan || expected.Span != actual.Span || expected.IsMissing != actual.IsMissing
                || expected.ContainsDiagnostics != actual.ContainsDiagnostics || expected.ContainsSkippedText != actual.ContainsSkippedText)
            {
                Assert.Fail($"{context}: item {i} is {actual.RawKind} at {actual.FullSpan}, not {expected.RawKind} at {expected.FullSpan}.");
            }
        }

        Assert.Equal(Describe(full.GetDiagnostics()), Describe(incremental.GetDiagnostics()), message: $"{context}: the diagnostics differ.");
    }

    private static string Describe(IReadOnlyList<Diagnostic> diagnostics)
        => string.Join("\n", diagnostics.Select(diagnostic => $"{diagnostic.Id} {diagnostic.Severity} {diagnostic.Location.SourceSpan} {diagnostic.Message}"));

    private static string Escape(string? text) => (text ?? "").Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    /// <summary>
    /// A small generator whose sequence does not change between runtimes, so a failure can be reproduced from its seed.
    /// </summary>
    private sealed class DeterministicRandom(int seed)
    {
        private uint _state = (uint)seed | 1;

        public int Next(int exclusiveMax)
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;

            return exclusiveMax <= 0 ? 0 : (int)(_state % (uint)exclusiveMax);
        }
    }
}
