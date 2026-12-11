using Meziantou.Framework.Yaml.Syntax;

namespace Meziantou.Framework.Yaml.Tests.Syntax;
public class YamlSyntaxTreeTests
{
    [Fact]
    public void Parse_UnpairedSurrogate_ReportsCharacterIndex()
    {
        var exception = Assert.Throws<SyntaxErrorException>(() => YamlSyntaxTree.Parse("a: b\nc: \uDCA8"));
        Assert.Equal("The input contains an invalid UTF-16 sequence at character index 8.", exception.Message);
    }

    [Fact]
    public void Parse_TreesParsedOneAfterTheOther_KeepTheirOwnTokens()
    {
        var options = new YamlSyntaxOptions { IncludeTrivia = true };
        var first = YamlSyntaxTree.Parse("a: 1 # first\nb: [x, y]\n", options);
        var firstTokens = FormatTokens(first);

        var second = YamlSyntaxTree.Parse("- item\n- other: value\n", options);
        Assert.Throws<SyntaxErrorException>(() => YamlSyntaxTree.Parse("a: b\nc: \uDCA8", options));
        var large = YamlSyntaxTree.Parse(string.Concat(Enumerable.Repeat("key: value # comment\n", 10_000)), options);
        var third = YamlSyntaxTree.Parse("c: 3\n", options);

        Assert.Equal(firstTokens, FormatTokens(first));
        Assert.Equal(["StreamStart 0:0 ", "BlockSequenceStart 0:0 ", "BlockEntry 0:1 -"], FormatTokens(second).Take(3));
        Assert.Equal(10_000 * 8 + 4, large.Tokens.Count);
        Assert.Equal(["StreamStart 0:0 ", "BlockMappingStart 0:0 ", "Key 0:0 ", "Scalar 0:1 c"], FormatTokens(third).Take(4));
        Assert.Equal("a: 1 # first\nb: [x, y]\n", first.ToFullString());
    }

    [Fact]
    public void Parse_SmallDocument_KeepsNoUnusedTokenCapacity()
    {
        var tree = YamlSyntaxTree.Parse("a: 1\nb: [x, y]\n", new YamlSyntaxOptions { IncludeTrivia = true });

        var tokens = Assert.IsType<List<YamlSyntaxToken>>(tree.Tokens);
        Assert.Equal(tokens.Count, tokens.Capacity);
    }

    [Fact]
    public void ReadmeExample_Parse()
    {
        #region YamlSyntaxTree_Parse
        var yaml = """
            # deployment settings
            replicas: 3 # keep in sync with the chart
            """;

        var tree = YamlSyntaxTree.Parse(yaml, new YamlSyntaxOptions { IncludeTrivia = true });

        var tokens = new List<string>();
        foreach (var token in tree.Tokens)
        {
            tokens.Add($"{token.Kind} {token.Span} {token.Text}");
        }

        Assert.Equal(
        [
            "StreamStart 0:0 ",
            "CommentTrivia 0:21 # deployment settings",
            "NewLineTrivia 21:22 \n",
            "BlockMappingStart 22:22 ",
            "Key 22:22 ",
            "Scalar 22:30 replicas",
            "Value 30:31 :",
            "WhitespaceTrivia 31:32  ",
            "Scalar 32:33 3",
            "WhitespaceTrivia 33:34  ",
            "CommentTrivia 34:63 # keep in sync with the chart",
            "BlockEnd 63:63 ",
            "StreamEnd 63:63 ",
        ], tokens);
        Assert.Equal(yaml, tree.ToFullString());
        #endregion
    }

    [Fact]
    public void Documentation_EditValue()
    {
        #region YamlSyntaxTree_EditValue
        var yaml = """
            # deployment settings
            replicas: 3 # keep in sync with the chart
            image: nginx
            """;

        // Without trivia, the tokens are the significant ones: Key, Scalar, Value, Scalar, ...
        var tokens = YamlSyntaxTree.Parse(yaml, new YamlSyntaxOptions { IncludeTrivia = false }).Tokens;
        var keyIndex = tokens.ToList().FindIndex(token => token.Kind is YamlSyntaxKind.Scalar && token.Text == "replicas");
        var value = tokens[keyIndex + 2];
        Assert.Equal(YamlSyntaxKind.Scalar, value.Kind);

        // Replace the text of the value only: the comments and the layout are kept
        var updated = string.Concat(yaml.AsSpan(0, value.Span.Start.Index), "5", yaml.AsSpan(value.Span.End.Index));
        Assert.Equal("""
            # deployment settings
            replicas: 5 # keep in sync with the chart
            image: nginx
            """, updated);
        #endregion
    }

    public static TheoryData<string> RoundTripCases { get; } =
    [
        "# comment\nroot:\n  key: value\n\nlist:\n  - a\n  - b\n",
        "flow: { a: 1, b: [2, 3] }\nquoted: \"line\\nvalue\"\n",
        "%TAG !e! tag:example.com,2026:\n---\nnode: &n1 !e!name value\nalias: *n1\n...\n",
        "a: 1\r\nb:\r\n  - 2\r\n  - 3\r\n",
    ];

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void ParseAndRoundTripPreservesOriginalText(string yaml)
    {
        var tree = YamlSyntaxTree.Parse(yaml);

        Assert.Equal(yaml, tree.ToFullString());

        using var writer = new StringWriter();
        tree.WriteTo(writer);
        Assert.Equal(yaml, writer.ToString());
    }

    [Fact]
    public void ParseExposesExpectedSpans()
    {
        const string Yaml = "key: value\n# comment\nlist:\n  - 1\n";
        var tree = YamlSyntaxTree.Parse(Yaml);
        var scalarTokens = tree.Tokens.Where(token => token.Kind is YamlSyntaxKind.Scalar).ToArray();
        var commentToken = tree.Tokens.First(token => token.Kind is YamlSyntaxKind.CommentTrivia);

        Assert.HasCountGreaterThanOrEqual(3, scalarTokens);
        Assert.Equal(0, scalarTokens[0].Span.Start.Index);
        Assert.Equal(0, scalarTokens[0].Span.Start.Line);
        Assert.Equal(0, scalarTokens[0].Span.Start.Column);

        Assert.Equal(5, scalarTokens[1].Span.Start.Index);
        Assert.Equal(0, scalarTokens[1].Span.Start.Line);
        Assert.Equal(5, scalarTokens[1].Span.Start.Column);

        Assert.Equal(11, commentToken.Span.Start.Index);
        Assert.Equal(1, commentToken.Span.Start.Line);
        Assert.Equal(0, commentToken.Span.Start.Column);
    }

    [Fact]
    public void ParseIncludesTriviaByDefault()
    {
        const string Yaml = "a: 1\n# c\n";
        var tree = YamlSyntaxTree.Parse(Yaml);

        Assert.Contains(tree.Tokens, token => token.Kind is YamlSyntaxKind.CommentTrivia);
        Assert.Contains(tree.Tokens, token => token.Kind is YamlSyntaxKind.NewLineTrivia);
    }

    [Fact]
    public void ParseCanExcludeTrivia()
    {
        const string Yaml = "a: 1\n# c\n";
        var tree = YamlSyntaxTree.Parse(Yaml, new YamlSyntaxOptions { IncludeTrivia = false });

        Assert.DoesNotContain(tree.Tokens, token => token.Kind is YamlSyntaxKind.CommentTrivia);
        Assert.DoesNotContain(tree.Tokens, token => token.Kind is YamlSyntaxKind.NewLineTrivia);
    }

    [Theory]
    [InlineData("---\na: 1\n? b\n&anchor c: 3\n")]
    [InlineData("&a a: b\nc: &d d\n")]
    public void ParseKeepsTheScannerOrderOfTokensAtTheSamePosition(string yaml)
    {
        static string Format(IEnumerable<YamlSyntaxToken> tokens) => string.Join('\n', tokens.Select(token => $"{token.Kind} {token.Span.Start.Index}..{token.Span.End.Index}"));

        var withTrivia = YamlSyntaxTree.Parse(yaml, new YamlSyntaxOptions { IncludeTrivia = true });
        var withoutTrivia = YamlSyntaxTree.Parse(yaml, new YamlSyntaxOptions { IncludeTrivia = false });

        var expected = Format(withoutTrivia.Tokens);
        Assert.Equal(expected, Format(withTrivia.Tokens.Where(token => token.Kind is not (YamlSyntaxKind.WhitespaceTrivia or YamlSyntaxKind.NewLineTrivia or YamlSyntaxKind.CommentTrivia))));
        Assert.True(withoutTrivia.Tokens.ToList().FindIndex(token => token.Kind is YamlSyntaxKind.BlockMappingStart) < withoutTrivia.Tokens.ToList().FindIndex(token => token.Kind is YamlSyntaxKind.Key));
        Assert.Equal(YamlSyntaxKind.StreamEnd, withoutTrivia.Tokens[^1].Kind);
    }

    [Fact]
    public void ParseInvalidYamlThrowsWithMarks()
    {
        const string Yaml = "a: [1, 2\n";
        YamlException ex;
        try
        {
            YamlSyntaxTree.Parse(Yaml);
            Assert.Fail("Expected a YAML exception.");
            return;
        }
        catch (YamlException yamlException)
        {
            ex = yamlException;
        }

        Assert.True(ex.Start.Index >= 0);
        Assert.True(ex.End.Index >= ex.Start.Index);
    }

    [Fact]
    public void ParseDoesNotTreatAHashInsideAQuotedScalarAsAComment()
    {
        const string Yaml = "value: \"a#b\" # real\n";
        var tree = YamlSyntaxTree.Parse(Yaml);

        var comment = Assert.Single(tree.Tokens, token => token.Kind is YamlSyntaxKind.CommentTrivia);
        Assert.Equal("# real", comment.Text);
        Assert.Equal(13, comment.Span.Start.Index);
        Assert.Equal(19, comment.Span.End.Index);

        var scalars = tree.Tokens.Where(token => token.Kind is YamlSyntaxKind.Scalar).ToArray();
        Assert.Equal("\"a#b\"", scalars[1].Text);
        Assert.Equal(7, scalars[1].Span.Start.Index);
        Assert.Equal(12, scalars[1].Span.End.Index);
    }

    [Fact]
    public void ParseDoesNotTreatAHashInsideAPlainScalarAsAComment()
    {
        const string Yaml = "value: a#b\n";
        var tree = YamlSyntaxTree.Parse(Yaml);

        Assert.DoesNotContain(tree.Tokens, token => token.Kind is YamlSyntaxKind.CommentTrivia);
    }

    [Fact]
    public void ParseDoesNotTreatABlockScalarBodyAsTrivia()
    {
        const string Yaml = "a: |\n  x#y\n  z\nb: 1 # c\n";
        var tree = YamlSyntaxTree.Parse(Yaml);

        var comment = Assert.Single(tree.Tokens, token => token.Kind is YamlSyntaxKind.CommentTrivia);
        Assert.Equal("# c", comment.Text);

        // The block scalar body is covered by its scalar token, so its indentation is not whitespace trivia either.
        Assert.DoesNotContain(tree.Tokens, token =>
            token.Kind is YamlSyntaxKind.WhitespaceTrivia &&
            token.Span.Start.Index >= 4 &&
            token.Span.Start.Index < 15);
    }

    [Fact]
    public void ParseKeepsTriviaSpansOutsideOfScannerTokens()
    {
        const string Yaml = "key: value # c\n";
        var tree = YamlSyntaxTree.Parse(Yaml);

        foreach (var trivia in tree.Tokens.Where(token => token.Kind is YamlSyntaxKind.WhitespaceTrivia or YamlSyntaxKind.NewLineTrivia or YamlSyntaxKind.CommentTrivia))
        {
            Assert.Equal(Yaml[trivia.Span.Start.Index..trivia.Span.End.Index], trivia.Text);
        }
    }

    [Fact]
    public void ParseComputesTriviaPositionsAcrossLineBreakKinds()
    {
        const string Yaml = "a: 1 # one\r\nb: 2 # two\rc: 3 # three\nd: 4 # four\n";
        var tree = YamlSyntaxTree.Parse(Yaml);

        var comments = tree.Tokens.Where(token => token.Kind is YamlSyntaxKind.CommentTrivia).ToArray();

        Assert.Equal(new[] { "# one", "# two", "# three", "# four" }, comments.Select(token => token.Text).ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3 }, comments.Select(token => token.Span.Start.Line).ToArray());
        Assert.Equal(new[] { 5, 5, 5, 5 }, comments.Select(token => token.Span.Start.Column).ToArray());
    }

    // The tokens of an indicator, a flow collection, a directive or a document marker have its text; the line break after
    // a block scalar is trivia; a key of a flow mapping is a Key when its ':' is on its line
    [Theory]
    [InlineData("[a, b, ]", "StreamStart 0..0|FlowSequenceStart 0..1 [|Scalar 1..2 a|FlowEntry 2..3 ,|Scalar 4..5 b|FlowEntry 5..6 ,|FlowSequenceEnd 7..8 ]|StreamEnd 8..8")]
    [InlineData("{a, b: c}", "StreamStart 0..0|FlowMappingStart 0..1 {|Scalar 1..2 a|FlowEntry 2..3 ,|Key 4..4|Scalar 4..5 b|Value 5..6 :|Scalar 7..8 c|FlowMappingEnd 8..9 }|StreamEnd 9..9")]
    [InlineData("{a\n: b}", "StreamStart 0..0|FlowMappingStart 0..1 {|Scalar 1..2 a|Value 3..4 :|Scalar 5..6 b|FlowMappingEnd 6..7 }|StreamEnd 7..7")]
    [InlineData("[a: b]", "StreamStart 0..0|FlowSequenceStart 0..1 [|Key 1..1|Scalar 1..2 a|Value 2..3 :|Scalar 4..5 b|FlowSequenceEnd 5..6 ]|StreamEnd 6..6")]
    [InlineData("%YAML 1.2\n--- a\n...\n", "StreamStart 0..0|VersionDirective 0..9 %YAML 1.2|DocumentStart 10..13 ---|Scalar 14..15 a|DocumentEnd 16..19 ...|StreamEnd 20..20")]
    [InlineData("%TAG !e! tag:e:\n--- a\n", "StreamStart 0..0|TagDirective 0..15 %TAG !e! tag:e:|DocumentStart 16..19 ---|Scalar 20..21 a|StreamEnd 22..22")]
    [InlineData("%FOO  bar#baz\tqux # c\n--- a\n", "StreamStart 0..0|ReservedDirective 0..17 %FOO  bar#baz\tqux|DocumentStart 22..25 ---|Scalar 26..27 a|StreamEnd 28..28")]
    [InlineData("a: |\n  x\nb: 1\n", "StreamStart 0..0|BlockMappingStart 0..0|Key 0..0|Scalar 0..1 a|Value 1..2 :|Scalar 3..8 |\\n  x|Key 9..9|Scalar 9..10 b|Value 10..11 :|Scalar 12..13 1|BlockEnd 14..14|StreamEnd 14..14")]
    [InlineData("a:\n- b\n- c\n", "StreamStart 0..0|BlockMappingStart 0..0|Key 0..0|Scalar 0..1 a|Value 1..2 :|BlockEntry 3..4 -|Scalar 5..6 b|BlockEntry 7..8 -|Scalar 9..10 c|BlockEnd 11..11|StreamEnd 11..11")]
    [InlineData("- &x a: *x\n- ? b\n  : c\n", "StreamStart 0..0|BlockSequenceStart 0..0|BlockEntry 0..1 -|BlockMappingStart 2..2|Key 2..2|Anchor 2..4 &x|Scalar 5..6 a|Value 6..7 :|AnchorAlias 8..10 *x|BlockEnd 11..11|BlockEntry 11..12 -|BlockMappingStart 13..13|Key 13..14 ?|Scalar 15..16 b|Value 19..20 :|Scalar 21..22 c|BlockEnd 23..23|BlockEnd 23..23|StreamEnd 23..23")]
    public void Parse_SignificantTokens(string yaml, string expected)
    {
        var tokens = YamlSyntaxTree.Parse(yaml, new YamlSyntaxOptions { IncludeTrivia = false }).Tokens;
        Assert.Equal(expected, string.Join('|', tokens.Select(token => $"{token.Kind} {token.Span.Start.Index}..{token.Span.End.Index}{(token.Text.Length > 0 ? " " + token.Text.Replace("\n", "\\n", StringComparison.Ordinal) : "")}")));
        Assert.Equal(YamlSyntaxKind.NewLineTrivia, YamlSyntaxTree.Parse("a: |\n  x\n").Tokens.Single(token => token.Span.Start.Index == 8).Kind);
    }

    public static TheoryData<string> AllYamlTestSuiteIds() => YamlTestSuite.Ids(_ => true);

    // The tree is valid when the parser reads the text. Its tokens are in source order, have the text of their span,
    // cover the text with the trivia, and have the line and column of their index. Sorting them, and reading the trivia
    // from the text they do not cover, gives the same tree.
    [Theory]
    [MemberData(nameof(AllYamlTestSuiteIds))]
    public void YamlTestSuite_TreeInvariants(string id)
    {
        var yaml = YamlTestSuite.Get(id).Yaml;

        // The mutations are the same from one run to the next: string.GetHashCode is randomized
        var random = new Random(id.Aggregate(17, (hash, c) => (hash * 31) + c));
        foreach (var variant in (string[])[yaml, yaml.Replace("\n", "\r\n", StringComparison.Ordinal), yaml.Replace("\n", " # c\n", StringComparison.Ordinal), yaml.Replace(" ", " é\U0001F600", StringComparison.Ordinal)])
        {
            AssertTreeInvariants(variant);
            for (var i = 0; i < 5; i++)
            {
                AssertTreeInvariants(Mutate(variant, random));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Utf8YamlReaderTests.CorpusDocuments), MemberType = typeof(Utf8YamlReaderTests))]
    public void Corpus_TreeInvariants(string name)
    {
        var assembly = typeof(YamlSyntaxTreeTests).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(resource => resource.EndsWith("corpus." + name + ".yaml", StringComparison.Ordinal)))!);
        AssertTreeInvariants(reader.ReadToEnd());
    }

    private static void AssertTreeInvariants(string yaml)
    {
        YamlSyntaxTree tree;
        try
        {
            tree = YamlSyntaxTree.Parse(yaml);
        }
        catch (YamlException)
        {
            Assert.ThrowsAny<YamlException>(() => ReadParserEvents(yaml));
            return;
        }

        ReadParserEvents(yaml);
        Assert.Equal(yaml, tree.ToFullString());

        var covered = new bool[yaml.Length];
        var previous = (Start: -1, End: -1);
        foreach (var token in tree.Tokens)
        {
            var (start, end) = (token.Span.Start.Index, token.Span.End.Index);
            Assert.True(start > previous.Start || (start == previous.Start && end >= previous.End), $"{token.Kind} {start}..{end} is before {previous.Start}..{previous.End}");
            previous = (start, end);
            Assert.Equal(yaml[start..end], token.Text);
            Assert.Equal(GetLineAndColumn(yaml, start), (token.Span.Start.Line, token.Span.Start.Column));
            Assert.Equal(GetLineAndColumn(yaml, end), (token.Span.End.Line, token.Span.End.Column));
            covered.AsSpan(start, end - start).Fill(value: true);
        }

        // The text that no token covers is the byte order marks
        for (var i = 0; i < yaml.Length; i++)
        {
            Assert.True(covered[i] || yaml[i] == '\uFEFF', $"The character {i} ({(int)yaml[i]:X4}) is not covered");
        }

        var noTrivia = new YamlSyntaxOptions { IncludeTrivia = false };
        var significant = Format(tree.Tokens.Where(token => token.Kind is not (YamlSyntaxKind.WhitespaceTrivia or YamlSyntaxKind.NewLineTrivia or YamlSyntaxKind.CommentTrivia)));
        Assert.Equal(significant, Format(YamlSyntaxTree.Parse(yaml, noTrivia).Tokens));
        Assert.Equal(Format(tree.Tokens), Format(YamlSyntaxTree.Parse(yaml, options: null, sortsTokens: true).Tokens));
        Assert.Equal(significant, Format(YamlSyntaxTree.Parse(yaml, noTrivia, sortsTokens: true).Tokens));

        static string Format(IEnumerable<YamlSyntaxToken> tokens) => string.Join('\n', tokens.Select(token => FormattableString.Invariant($"{token.Kind} {token.Span.Start.Index}:{token.Span.Start.Line}:{token.Span.Start.Column}..{token.Span.End.Index}:{token.Span.End.Line}:{token.Span.End.Column} {token.Text}")));
    }

    // A \r\n pair is one line break, and a lone \r or \n is one too
    private static (int Line, int Column) GetLineAndColumn(string yaml, int index)
    {
        var (line, column) = (0, 0);
        for (var i = 0; i < index; i++)
        {
            if (yaml[i] == '\r' || (yaml[i] == '\n' && (i == 0 || yaml[i - 1] != '\r')))
            {
                (line, column) = (line + 1, 0);
            }
            else if (yaml[i] != '\n')
            {
                column++;
            }
        }

        return (line, column);
    }

    private static void ReadParserEvents(string yaml)
    {
        var parser = Parser.CreateParser(new StringReader(yaml));
        while (parser.MoveNext())
        {
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static string Mutate(string yaml, Random random)
    {
        const string Alphabet = " \t\n\r:#-?&*!|>'\"%@`,[]{}abc19é";
        var builder = new StringBuilder(yaml);
        var count = random.Next(1, 4);
        for (var i = 0; i < count; i++)
        {
            var position = builder.Length == 0 ? 0 : random.Next(builder.Length);
            switch (random.Next(3))
            {
                case 0:
                    builder.Insert(position, Alphabet[random.Next(Alphabet.Length)]);
                    break;

                case 1 when builder.Length > 0:
                    builder.Remove(position, 1);
                    break;

                case 2 when builder.Length > 0:
                    builder[position] = Alphabet[random.Next(Alphabet.Length)];
                    break;
            }
        }

        return builder.ToString();
    }

    private static List<string> FormatTokens(YamlSyntaxTree tree) => [.. tree.Tokens.Select(token => $"{token.Kind} {token.Span} {token.Text}")];
}
