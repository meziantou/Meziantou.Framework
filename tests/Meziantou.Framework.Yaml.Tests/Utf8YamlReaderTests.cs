namespace Meziantou.Framework.Yaml.Tests;

public sealed class Utf8YamlReaderTests
{
    public static TheoryData<string> CorpusDocuments() => new(["k8s-s", "workflow-m", "compose-m", "k8s-m", "openapi-m", "records-m"]);

    public static TheoryData<string> ValidYamlTestSuiteCases() => YamlTestSuite.Ids(testCase => !testCase.Error);

    public static TheoryData<string> InvalidYamlTestSuiteCases() => YamlTestSuite.Ids(testCase => testCase.Error);

    public static TheoryData<string> TestFiles()
    {
        var prefix = "Meziantou.Framework.Yaml.Tests.files.";
        return new TheoryData<string>(typeof(Utf8YamlReaderTests).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".yaml", StringComparison.Ordinal))
            .Select(name => name[prefix.Length..])
            .Where(name => !name.StartsWith("fail-", StringComparison.Ordinal) && !name.StartsWith("invalid-", StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(CorpusDocuments))]
    public void Corpus_EventsMatchParser(string name)
    {
        var yaml = ReadCorpus(name);
        var expected = YamlTestSuite.ReadEvents(Parser.CreateParser(new StringReader(yaml)));
        Assert.Equal(expected, ReadEvents(Encoding.UTF8.GetBytes(yaml)));
    }

    [Theory]
    [MemberData(nameof(CorpusDocuments))]
    public void Corpus_TokensAndTriviaReproduceInput(string name)
    {
        Assert.Null(CheckTokenCoverage(Encoding.UTF8.GetBytes(ReadCorpus(name))));
    }

    [Theory]
    [MemberData(nameof(CorpusDocuments))]
    public void Corpus_ValueEqualsMatchesGetString(string name)
    {
        var reader = new Utf8YamlReader(Encoding.UTF8.GetBytes(ReadCorpus(name)));
        var count = 0;
        while (reader.Read())
        {
            if (reader.TokenKind is Utf8YamlTokenKind.Scalar)
            {
                var value = reader.GetString();
                Assert.True(reader.ValueEquals(Encoding.UTF8.GetBytes(value)));
                Assert.True(reader.ValueEquals(value));
                Assert.False(reader.ValueEquals((value + "x").AsSpan()));
                Assert.False(reader.ValueEquals(Encoding.UTF8.GetBytes(value + "x")));
                count++;
            }
        }

        Assert.True(count > 10);
    }

    [Theory]
    [MemberData(nameof(TestFiles))]
    public void TestFiles_EventsMatchParser(string name)
    {
        string yaml;
        using (var reader = new StreamReader(typeof(Utf8YamlReaderTests).Assembly.GetManifestResourceStream("Meziantou.Framework.Yaml.Tests.files." + name)!))
        {
            yaml = reader.ReadToEnd();
        }

        string expected;
        try
        {
            expected = YamlTestSuite.ReadEvents(Parser.CreateParser(new StringReader(yaml)));
        }
        catch (YamlException)
        {
            Assert.ThrowsAny<Exception>(() => ReadEvents(Encoding.UTF8.GetBytes(yaml)));
            return;
        }

        var utf8 = Encoding.UTF8.GetBytes(yaml);
        Assert.Equal(expected, ReadEvents(utf8));
        Assert.Null(CheckTokenCoverage(utf8));
    }

    [Theory]
    [MemberData(nameof(ValidYamlTestSuiteCases))]
    public void YamlTestSuite_ValidCase_EventsMatch(string id)
    {
        var testCase = YamlTestSuite.Get(id);
        var utf8 = Encoding.UTF8.GetBytes(testCase.Yaml);
        Assert.Equal(testCase.Events, ReadEvents(utf8));
        Assert.Null(CheckTokenCoverage(utf8));
    }

    [Theory]
    [MemberData(nameof(CorpusDocuments))]
    public void Corpus_PartialBuffers_ReadTheSameTokens(string name)
    {
        var utf8 = Encoding.UTF8.GetBytes(ReadCorpus(name));
        var expected = ReadEventsAndPositions(utf8, chunkSize: 0);
        foreach (var chunkSize in (int[])[1, 7, 64, 1000])
        {
            Assert.Equal(expected, ReadEventsAndPositions(utf8, chunkSize));
        }
    }

    [Theory]
    [MemberData(nameof(ValidYamlTestSuiteCases))]
    public void YamlTestSuite_ValidCase_PartialBuffers_ReadTheSameTokens(string id)
    {
        var utf8 = Encoding.UTF8.GetBytes(YamlTestSuite.Get(id).Yaml);
        var expected = ReadEventsAndPositions(utf8, chunkSize: 0);
        foreach (var chunkSize in (int[])[1, 2, 7])
        {
            Assert.Equal(expected, ReadEventsAndPositions(utf8, chunkSize));
        }
    }

    [Theory]
    [MemberData(nameof(InvalidYamlTestSuiteCases))]
    public void YamlTestSuite_InvalidCase_PartialBuffers_IsRejected(string id)
    {
        var utf8 = Encoding.UTF8.GetBytes(YamlTestSuite.Get(id).Yaml);
        Assert.ThrowsAny<YamlException>(() => ReadEventsAndPositions(utf8, chunkSize: 3));
    }

    [Theory]
    [MemberData(nameof(InvalidYamlTestSuiteCases))]
    public void YamlTestSuite_InvalidCase_IsRejected(string id)
    {
        var testCase = YamlTestSuite.Get(id);
        Assert.ThrowsAny<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes(testCase.Yaml)));
    }

    // The spaces of the indentation are counted 8 at a time, and one by one at the end of the input
    [Theory]
    [InlineData("a:\n         b:\n                 c: d\n                 e: f\n         g: h\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL :b\n+MAP\n=VAL :c\n=VAL :d\n=VAL :e\n=VAL :f\n-MAP\n=VAL :g\n=VAL :h\n-MAP\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n                b: c\n                d:\n                        e\n                        f\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL :b\n=VAL :c\n=VAL :d\n=VAL :e f\n-MAP\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n        b: c   \t\n        d: e\t # comment\n\n          \n        f: g", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL :b\n=VAL :c\n=VAL :d\n=VAL :e\n=VAL :f\n=VAL :g\n-MAP\n-MAP\n-DOC\n-STR")]
    [InlineData("- a:\n           - b\n           - c\n  d: e\n", "+STR\n+DOC\n+SEQ\n+MAP\n=VAL :a\n+SEQ\n=VAL :b\n=VAL :c\n-SEQ\n=VAL :d\n=VAL :e\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("a:\n         b:\n\t         c: d\n", null)]
    public void Read_DeepIndentation_ReadsTheExpectedEvents(string yaml, string? expectedEvents)
    {
        AssertEvents(yaml, expectedEvents);
    }

    // A plain key, and a plain value after "key:" or "-", that end on their line are read by a shorter path, which leaves
    // the other scalars to the general one
    [Theory]
    [InlineData("a: b\nc: d\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n=VAL :c\n=VAL :d\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\r\nc: d\r\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n=VAL :c\n=VAL :d\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b  \t\nc:   d\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n=VAL :c\n=VAL :d\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b # comment\nc: d#e\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n=VAL :c\n=VAL :d#e\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\n# comment\nc: d\n  # indented comment\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n=VAL :c\n=VAL :d\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\n  c\n  d\ne: f\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b c d\n=VAL :e\n=VAL :f\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\n\n  c\ne: f\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\\nc\n=VAL :e\n=VAL :f\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\n\t\nc: d\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n=VAL :c\n=VAL :d\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\n  \tc\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b c\n-MAP\n-DOC\n-STR")]
    [InlineData("a: http://example.com:80/x\nb:c: d\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :http://example.com:80/x\n=VAL :b:c\n=VAL :d\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b: c\n", null)]
    [InlineData("a: b:\n", null)]
    [InlineData("a: café\nb: x\u00a0y\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :caf\u00E9\n=VAL :b\n=VAL :x\u00A0y\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\n---\nc: d\n...\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n-MAP\n-DOC\n+DOC ---\n+MAP\n=VAL :c\n=VAL :d\n-MAP\n-DOC ...\n-STR")]
    [InlineData("a:\tb\nc: \td\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n=VAL :c\n=VAL :d\n-MAP\n-DOC\n-STR")]
    [InlineData("- a\n- b c\n-  d\n- e: f\n  g: h\n- - i\n", "+STR\n+DOC\n+SEQ\n=VAL :a\n=VAL :b c\n=VAL :d\n+MAP\n=VAL :e\n=VAL :f\n=VAL :g\n=VAL :h\n-MAP\n+SEQ\n=VAL :i\n-SEQ\n-SEQ\n-DOC\n-STR")]
    [InlineData("- a\n  b\n- c\n", "+STR\n+DOC\n+SEQ\n=VAL :a b\n=VAL :c\n-SEQ\n-DOC\n-STR")]
    [InlineData("a:\n- b\n- c\nd: e\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+SEQ\n=VAL :b\n=VAL :c\n-SEQ\n=VAL :d\n=VAL :e\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\n  : c\n", null)]
    [InlineData("a b: c\n1: 2\nk:\n", "+STR\n+DOC\n+MAP\n=VAL :a b\n=VAL :c\n=VAL :1\n=VAL :2\n=VAL :k\n=VAL :\n-MAP\n-DOC\n-STR")]
    [InlineData("&x a: b\n!t c: d\ne: &y f\ng: !t h\n", "+STR\n+DOC\n+MAP\n=VAL &x :a\n=VAL :b\n=VAL <!t> :c\n=VAL :d\n=VAL :e\n=VAL &y :f\n=VAL :g\n=VAL <!t> :h\n-MAP\n-DOC\n-STR")]
    [InlineData("? a\n: b\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n-MAP\n-DOC\n-STR")]
    [InlineData("a: b\n c: d\n", null)]
    [InlineData("a: \"b\"\nc: \"d \\\" e\"  # comment\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL \"b\n=VAL :c\n=VAL \"d \" e\n-MAP\n-DOC\n-STR")]
    [InlineData("a: \"b\n  c\"\nd: \"e\\\n  f\"\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL \"b c\n=VAL :d\n=VAL \"ef\n-MAP\n-DOC\n-STR")]
    [InlineData("a: \"b\": c\n", null)]
    [InlineData("a: \"b\"c\n", null)]
    [InlineData("a: \"b\n", null)]
    [InlineData("a: \"b\nc\"\n", null)]
    [InlineData("- \"a\"\n- \"b\": c\n- \"d\"\n", "+STR\n+DOC\n+SEQ\n=VAL \"a\n+MAP\n=VAL \"b\n=VAL :c\n-MAP\n=VAL \"d\n-SEQ\n-DOC\n-STR")]
    [InlineData("- a: b\n  c: d\n- e:\n- f :g\n- h: i: j\n", null)]
    [InlineData("- a:b\n- a : b\n- 1: 2\n-   c: d\n    e: f\n", "+STR\n+DOC\n+SEQ\n=VAL :a:b\n+MAP\n=VAL :a\n=VAL :b\n-MAP\n+MAP\n=VAL :1\n=VAL :2\n-MAP\n+MAP\n=VAL :c\n=VAL :d\n=VAL :e\n=VAL :f\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("- a: b\n   c: d\n", null)]
    [InlineData("- a: b\n c: d\n", null)]
    [InlineData("a: 'b'\nc: 'd''e' # f\ng: 'h\n  i'\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL 'b\n=VAL :c\n=VAL 'd'e\n=VAL :g\n=VAL 'h i\n-MAP\n-DOC\n-STR")]
    [InlineData("a: 'b': c\n", null)]
    [InlineData("- 'a'\n- 'b': c\n", "+STR\n+DOC\n+SEQ\n=VAL 'a\n+MAP\n=VAL 'b\n=VAL :c\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("a: [b, c]\nd: {}\ne: []\nf: {g: h}\n- [i]\n- {j: k}\n", null)]
    [InlineData("a: [b]: c\n", null)]
    [InlineData("- [a]: b\n- {c: d}: e\n", "+STR\n+DOC\n+SEQ\n+MAP\n+SEQ []\n=VAL :a\n-SEQ\n=VAL :b\n-MAP\n+MAP\n+MAP {}\n=VAL :c\n=VAL :d\n-MAP\n=VAL :e\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("a: [b,\n  c]\nd: e\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+SEQ []\n=VAL :b\n=VAL :c\n-SEQ\n=VAL :d\n=VAL :e\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n  b: c\n  d:\n    e: f\ng:\n- h\n- i\nj:\n  - k\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL :b\n=VAL :c\n=VAL :d\n+MAP\n=VAL :e\n=VAL :f\n-MAP\n-MAP\n=VAL :g\n+SEQ\n=VAL :h\n=VAL :i\n-SEQ\n=VAL :j\n+SEQ\n=VAL :k\n-SEQ\n-MAP\n-DOC\n-STR")]
    [InlineData("a:   \n  b: c\nd: # comment\n  e: f\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL :b\n=VAL :c\n-MAP\n=VAL :d\n+MAP\n=VAL :e\n=VAL :f\n-MAP\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n\n  b: c\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL :b\n=VAL :c\n-MAP\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n  b\nc:\nd: e\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n=VAL :c\n=VAL :\n=VAL :d\n=VAL :e\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n  \tb: c\n", null)]
    [InlineData("a:\n\t- b\n", null)]
    [InlineData("a:\n  b:c\n  d: e\n", null)]
    [InlineData("a:\r\n  b: c\r\n  d:\r\n  - e\r\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL :b\n=VAL :c\n=VAL :d\n+SEQ\n=VAL :e\n-SEQ\n-MAP\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\r  b: c\r", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL :b\n=VAL :c\n-MAP\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n  -b\n  - c\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :-b - c\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n---\nb:\n...\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :\n-MAP\n-DOC\n+DOC ---\n+MAP\n=VAL :b\n=VAL :\n-MAP\n-DOC ...\n-STR")]
    [InlineData("a:\n-\n- b\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+SEQ\n=VAL :\n=VAL :b\n-SEQ\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n  b: c\n d: e\n", null)]
    [InlineData("a:\n  'b': c\n  \"d\": e\n  [f]: g\n", "+STR\n+DOC\n+MAP\n=VAL :a\n+MAP\n=VAL 'b\n=VAL :c\n=VAL \"d\n=VAL :e\n+SEQ []\n=VAL :f\n-SEQ\n=VAL :g\n-MAP\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n  b", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n-MAP\n-DOC\n-STR")]
    [InlineData("a:\n  -", "+STR\n+DOC\n+MAP\n=VAL :a\n+SEQ\n=VAL :\n-SEQ\n-MAP\n-DOC\n-STR")]
    public void Read_SingleLinePlainScalars_ReadsTheExpectedEvents(string yaml, string? expectedEvents)
    {
        AssertEvents(yaml, expectedEvents);
    }

    [Fact]
    public void Read_LongImplicitKey_IsRejected()
    {
        var yaml = new string('k', 1025) + ": v\n";
        Assert.ThrowsAny<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes(yaml)));
        Assert.Equal(1024, ReadEvents(Encoding.UTF8.GetBytes(new string('k', 1024) + ": v\n")).Split('\n').Single(line => line.StartsWith("=VAL :k", StringComparison.Ordinal)).Length - "=VAL :".Length);
    }

    // The limit applies to the implicit keys that are flow collections too (YAML 1.2.2 §7.4), without their properties
    [Theory]
    [InlineData("", "\n")]
    [InlineData("- ", "\n")]
    [InlineData("&a !!seq ", "\n")]
    [InlineData("[", "]\n")]
    [InlineData("[&a ", "]\n")]
    public void Read_LongFlowCollectionImplicitKey_IsRejected(string prefix, string suffix)
    {
        var accepted = Encoding.UTF8.GetBytes(prefix + "[" + new string('é', 1022) + "]: v" + suffix);
        var rejected = Encoding.UTF8.GetBytes(prefix + "[" + new string('é', 1023) + "]: v" + suffix);
        Assert.Contains("=VAL :v", ReadEvents(accepted), StringComparison.Ordinal);
        var exception = Assert.ThrowsAny<YamlException>(() => ReadEvents(rejected));
        Assert.Contains("1024", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("? [", "]\n: v\n")]
    [InlineData("{[", "]: v}\n")]
    [InlineData("[? [", "] : v]\n")]
    [InlineData("[[", "], v]\n")]
    public void Read_LongFlowCollectionThatIsNotAnImplicitKey_IsAccepted(string prefix, string suffix)
    {
        Assert.Contains("=VAL :v", ReadEvents(Encoding.UTF8.GetBytes(prefix + new string('k', 2000) + suffix)), StringComparison.Ordinal);
    }

    // The start of the line was searched again for each pair, which made a long line quadratic
    [Fact]
    public void Read_ManyFlowCollectionKeysOnOneLine_KeepsThePositions()
    {
        const int Count = 200_000;
        var yaml = "[" + string.Concat(Enumerable.Repeat("[a]: b, ", Count)) + "]";
        var reader = new Utf8YamlReader(Encoding.UTF8.GetBytes(yaml));
        var pairs = 0;
        while (reader.Read())
        {
            if (reader.TokenKind is Utf8YamlTokenKind.MappingStart)
            {
                Assert.Equal(1 + (pairs * 8), reader.TokenStart);
                pairs++;
            }
        }

        Assert.Equal(Count, pairs);
    }

    // Each directive copied the previous ones
    [Fact]
    public void Read_ManyTagDirectives_AllocatesInProportionToTheirNumber()
    {
        const int Count = 20_000;
        var yaml = new StringBuilder();
        for (var i = 0; i < Count; i++)
        {
            yaml.Append(CultureInfo.InvariantCulture, $"%TAG !h{i}! tag:example.com,{i}:\n");
        }

        yaml.Append(CultureInfo.InvariantCulture, $"---\n- !h0!a x\n- !h{Count - 1}!b y\n");
        var utf8 = Encoding.UTF8.GetBytes(yaml.ToString());
        var before = GC.GetAllocatedBytesForCurrentThread();
        var reader = new Utf8YamlReader(utf8);
        var tags = new List<string>();
        while (reader.Read())
        {
            if (reader.GetTag() is { } tag)
            {
                tags.Add(tag);
            }
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(["tag:example.com,0:a", "tag:example.com,19999:b"], tags);
        Assert.True(allocated < 200_000_000, $"Allocated {allocated} bytes");
    }

    [Theory]
    [InlineData("%TAG !a! tag:a\n%TAG !b! tag:b\n%TAG !a! tag:c\n--- x\n")]
    [InlineData("%TAG ! tag:a\n%TAG ! tag:b\n--- x\n")]
    public void Read_DuplicateTagDirective_IsRejected(string yaml)
    {
        Assert.Contains("declared twice", Assert.ThrowsAny<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes(yaml))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("!<tag:aaaaa> x", 9)]
    [InlineData("!aaaaa x", 6)]
    [InlineData("!!aa x", 20)]
    [InlineData("%TAG !e! tag:example,2000:\n--- !e!abc x", 20)]
    [InlineData("%TAG ! tag:example,2000:\n--- !abc x", 20)]
    [InlineData("!%21%2Caaa x", 6)]
    [InlineData("!<!%21%2Caaa> x", 6)]
    [InlineData("!!%C3%A9 x", 20)]
    [InlineData("%TAG !e! tag:%65xample,2000:\n--- !e!%61bc x", 20)]
    [InlineData("%TAG !e! tag:%65xample,2000:\n--- x", 17)]
    public void Read_MaxTagLength(string yaml, int length)
    {
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        Read(utf8, length);
        var exception = Assert.Throws<YamlException>(() => Read(utf8, length - 1));
        Assert.Contains("tag is longer", exception.Message, StringComparison.Ordinal);

        static void Read(byte[] utf8, int maxTagLength)
        {
            var reader = new Utf8YamlReader(utf8, new Utf8YamlReaderOptions { MaxTagLength = maxTagLength });
            while (reader.Read())
            {
            }
        }
    }

    // An escape can be cut at the end of a block: the limit does not depend on it
    [Fact]
    public void Read_MaxTagLength_CountsTheEscapesCutBetweenBlocks()
    {
        var utf8 = "!%21%2C%C3%A9 x\n"u8.ToArray();
        for (var blockLength = 1; blockLength < utf8.Length; blockLength++)
        {
            Assert.True(Read(utf8, blockLength, maxTagLength: 5));
            Assert.False(Read(utf8, blockLength, maxTagLength: 4));
        }

        static bool Read(byte[] utf8, int blockLength, int maxTagLength)
        {
            var reader = new Utf8YamlReader(utf8.AsSpan(0, blockLength), isFinalBlock: false, new Utf8YamlReaderState(new Utf8YamlReaderOptions { MaxTagLength = maxTagLength }));
            try
            {
                while (reader.Read())
                {
                }

                var last = new Utf8YamlReader(utf8.AsSpan((int)reader.BytesConsumed), isFinalBlock: true, reader.CurrentState);
                while (last.Read())
                {
                }

                return true;
            }
            catch (YamlException ex)
            {
                Assert.Contains("tag is longer", ex.Message, StringComparison.Ordinal);
                return false;
            }
        }
    }

    // A tag made of invalid escapes only is too long as soon as a third of its bytes is
    [Fact]
    public void Read_MaxTagLength_InvalidEscapes()
    {
        var exception = Assert.Throws<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes("!" + new string('%', 4000) + " x\n")));
        Assert.Contains("tag is longer", exception.Message, StringComparison.Ordinal);

        exception = Assert.ThrowsAny<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes("!" + new string('%', 2000) + " x\n")));
        Assert.Contains("Invalid URI escape", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_TagPrefixLongerThanTheDefaultLimit_IsRejected()
    {
        Assert.Throws<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes("%TAG !e! tag:" + new string('a', 1021) + "\n--- x\n")));
        Assert.Contains("=VAL :x", ReadEvents(Encoding.UTF8.GetBytes("%TAG !e! tag:" + new string('a', 1020) + "\n--- x\n")), StringComparison.Ordinal);
    }

    // The limits are absolute: they do not depend on how the input is cut in buffers
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(1000)]
    public void Read_MaxNodeCount_CountsTheNodesOfTheWholeInput(int chunkSize)
    {
        // The sequence, two scalars, the alias, the mapping, its key and its value, then the scalar of the second document
        var utf8 = "- &a x\n- y\n- *a\n- k: v\n--- z\n"u8.ToArray();
        Assert.Equal(8, CountNodes(utf8, chunkSize, maxNodeCount: 8));
        var exception = Assert.Throws<YamlException>(() => CountNodes(utf8, chunkSize, maxNodeCount: 7));
        Assert.Equal((4, 4), (exception.Start.Line, exception.Start.Column));

        static int CountNodes(byte[] utf8, int chunkSize, int maxNodeCount)
        {
            var state = new Utf8YamlReaderState(new Utf8YamlReaderOptions { MaxNodeCount = maxNodeCount });
            var start = 0;
            var end = 0;
            var count = 0;
            while (true)
            {
                var reader = new Utf8YamlReader(utf8.AsSpan(start, end - start), isFinalBlock: end == utf8.Length, state);
                while (reader.Read())
                {
                    if (reader.TokenKind is Utf8YamlTokenKind.Scalar or Utf8YamlTokenKind.Alias or Utf8YamlTokenKind.MappingStart or Utf8YamlTokenKind.SequenceStart)
                    {
                        count++;
                    }
                }

                if (end == utf8.Length)
                    return count;

                start += (int)reader.BytesConsumed;
                state = reader.CurrentState;
                end = Math.Min(utf8.Length, end + chunkSize);
            }
        }
    }

    // The empty value is just after the key, which was read from a previous block
    [Theory]
    [InlineData("? explicit key\r# comment\r\n")]
    [InlineData("---\n?\n- a\n- b\n# comment\n")]
    [InlineData("{\n ? foo\n  : bar,23\n# comment\n}")]
    public void Read_LimitExceededByAnyNodeOfAStream_ThrowsAYamlException(string yaml)
    {
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        var nodeCount = 0;
        while (nodeCount < 10 && !IsAccepted(nodeCount + 1))
        {
            nodeCount++;
        }

        Assert.InRange(nodeCount, 2, 9);

        bool IsAccepted(int maxNodeCount)
        {
            try
            {
                using var stream = new ParserTests.TrickleStream(utf8);
                return YamlSerializer.Deserialize<Yaml.Nodes.YamlNode>(stream, new YamlSerializerOptions { MaxNodeCount = maxNodeCount }) is not null;
            }
            catch (YamlException)
            {
                return false;
            }
        }
    }

    [Fact]
    public void Read_LimitExceededInABlockThatIsNotFinal_ThrowsAtOnce()
    {
        var state = new Utf8YamlReaderState(new Utf8YamlReaderOptions { MaxNodeCount = 2 });
        Assert.Throws<YamlException>(() =>
        {
            var reader = new Utf8YamlReader("- a\n- b\n- c\n"u8, isFinalBlock: false, state);
            while (reader.Read())
            {
            }
        });
    }

    [Fact]
    public void MaxInputLength_AppliesToTheTotalLengthOfTheBuffers()
    {
        var options = new Utf8YamlReaderOptions { MaxInputLength = 6 };
        _ = new Utf8YamlReader("a: bcd"u8, options);
        Assert.Throws<YamlException>(() => { _ = new Utf8YamlReader("a: bcde"u8, options); });

        var reader = new Utf8YamlReader("- a\n"u8, isFinalBlock: false, new Utf8YamlReaderState(options));
        while (reader.Read())
        {
        }

        var consumed = (int)reader.BytesConsumed;
        var state = reader.CurrentState;
        _ = new Utf8YamlReader("- a\n- "u8[consumed..], isFinalBlock: false, state);
        Assert.Throws<YamlException>(() => { _ = new Utf8YamlReader("- a\n- b"u8[consumed..], isFinalBlock: false, state); });
    }

    [Fact]
    public void Options_NegativeLimits_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8YamlReaderOptions { MaxInputLength = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8YamlReaderOptions { MaxNodeCount = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8YamlReaderOptions { MaxTagLength = -1 });
    }

    public static TheoryData<string> AllYamlTestSuiteCases() => YamlTestSuite.Ids(_ => true);

    // The fast paths of the common nodes read the same tokens as the general path, and report the same errors, also with
    // other line breaks, another indentation, and a few bytes of the grammar inserted, removed or replaced
    [Theory]
    [MemberData(nameof(AllYamlTestSuiteCases))]
    public void YamlTestSuite_FastPaths_ReadTheSameTokensAsTheGeneralPath(string id)
    {
        var yaml = YamlTestSuite.Get(id).Yaml;
        // The mutations are the same from one run to the next: string.GetHashCode is randomized
        var random = new Random(id.Aggregate(17, (hash, c) => (hash * 31) + c));
        foreach (var variant in GetVariants(yaml))
        {
            AssertFastPathsReadTheSameTokens(variant, [0, 1, 7]);
            for (var i = 0; i < 20; i++)
            {
                AssertFastPathsReadTheSameTokens(Mutate(variant, random), [0, 7]);
            }
        }
    }

    // A printable ASCII character that is not an indicator, or a '-', a '?' or a ':' followed by one, starts a plain scalar,
    // which the fast paths read
    [Theory]
    [InlineData("$ref: '#/a'\n/v1/b: c\n_id: ~\n~: d\n.e: ./data:/data\n(f): <g>\n=h: ;i\n\\j: ^k\n+l: $m\n")]
    [InlineData("- $ref\n- /var/log\n- ./data:/data\n- ~\n- _\n- ?x\n- :x\n- ?x: y\n- :x: y\n- -x: y\n- ? x\n- : x\n")]
    [InlineData("?x: a\n:x: b\n-x: c\n? y\n: z\n")]
    [InlineData("a: ?x\nb: :x\nc: ?\nd: :\ne: ?:\nf: :?\ng: ~x # c\nh: $x#y\n")]
    [InlineData("--- \n...x: a\n---x: b\n")]
    [InlineData("- -1\n- +2\n- .5\n- -a\n- -.5\n- --1\n- - b\n- ---\n- ...\n- -\n- +\n- .\n")]
    [InlineData("a: -1\nb: +2.5\nc: .5\nd: -x: y\ne: -1 # comment\nf: -1#2\ng: - h\ni: -\nj: .inf\nk: -.inf\n")]
    [InlineData("a:\n  - -1\n  - -2\n    -3\n  - -4: b\nc: -5\n  -6\nd: -7\n")]
    [InlineData("- -1\n-2\n")]
    [InlineData("- -1\t\n- -2 \n- -3")]
    public void Read_SignedPlainScalars_FastPathsReadTheSameTokensAsTheGeneralPath(string yaml)
    {
        var random = new Random(42);
        foreach (var variant in GetVariants(yaml))
        {
            AssertFastPathsReadTheSameTokens(variant, [0, 1, 7]);
            for (var i = 0; i < 200; i++)
            {
                AssertFastPathsReadTheSameTokens(Mutate(variant, random), [0, 7]);
            }
        }
    }

    [Theory]
    [MemberData(nameof(CorpusDocuments))]
    public void Corpus_FastPaths_ReadTheSameTokensAsTheGeneralPath(string name)
    {
        foreach (var variant in GetVariants(ReadCorpus(name)))
        {
            AssertFastPathsReadTheSameTokens(variant, [0, 7]);
        }
    }

    [Theory]
    [MemberData(nameof(TestFiles))]
    public void TestFiles_FastPaths_ReadTheSameTokensAsTheGeneralPath(string name)
    {
        using var reader = new StreamReader(typeof(Utf8YamlReaderTests).Assembly.GetManifestResourceStream("Meziantou.Framework.Yaml.Tests.files." + name)!);
        foreach (var variant in GetVariants(reader.ReadToEnd()))
        {
            AssertFastPathsReadTheSameTokens(variant, [0, 1, 7]);
        }
    }

    public static TheoryData<string, string> NonAsciiContexts() => new()
    {
        { "a: \"", "\"\n" },
        { "a: '", "'\n" },
        { "a: ", "\n" },
        { "[", "]\n" },
        { "a: |\n  ", "\n" },
        { "# ", "\na: b\n" },
        { "- &", " a\n" },
    };

    // The invalid sequences and the characters that are not printable, after a text long enough to be validated at once
    [Theory]
    [MemberData(nameof(NonAsciiContexts))]
    public void Read_NonAsciiText_IsValidatedLikeSingleCharacters(string prefix, string suffix)
    {
        byte[][] characters =
        [
            [0x80], [0xBF], [0xC0, 0x80], [0xC3], [0xE2, 0x82], [0xED, 0xA0, 0x80], [0xF0, 0x9F, 0x98], [0xF4, 0x90, 0x80, 0x80], [0xFF],
            [0x01], [0x7F], [.. "\u0080"u8], [.. "\u0084"u8], [.. "\u0085"u8], [.. "\u0086"u8], [.. "\u009F"u8], [.. "\u00A0"u8],
            [.. "\uFEFF"u8], [.. "\uFEFE"u8], [.. "\uFFFD"u8], [.. "\uFFFE"u8], [.. "\uFFFF"u8], [.. "\uFF21"u8], [.. "\u2028"u8], [.. "\U0001FFFE"u8],
            [(byte)'"'], [(byte)'\''], [(byte)'\\', (byte)'x'], [(byte)':'], [(byte)','], [(byte)'#'], [(byte)'\n'],
        ];

        foreach (var text in (string[])["\u65E5", "\u00E9", "abcdefgh\u00E9", "\U0001F680 ", "\u00A0\uFF0C"])
        {
            foreach (var count in (int[])[0, 1, 3, 4, 5, 6, 40])
            {
                var start = Encoding.UTF8.GetBytes(prefix + string.Concat(Enumerable.Repeat(text, count)));
                var end = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(text, 8)) + suffix);
                foreach (var character in characters)
                {
                    AssertFastPathsReadTheSameTokens([.. start, .. character, .. end], [0, 7]);

                    // The first error is the one that is reported
                    AssertFastPathsReadTheSameTokens([.. start, .. character, .. end, 0xFF, 0x01], [0]);
                    AssertFastPathsReadTheSameTokens([.. start, .. character], [0]);
                }
            }
        }
    }

    [Theory]
    [InlineData("a: \"", "\"")]
    [InlineData("a: '", "'")]
    [InlineData("a: ", "\n")]
    [InlineData("# ", "\n")]
    public void Read_InvalidUtf8AfterNonAsciiText_ReportsItsPosition(string prefix, string suffix)
    {
        var start = prefix + new string('\u65E5', 100);
        byte[] utf8 = [.. Encoding.UTF8.GetBytes(start), 0xE2, 0x82, .. Encoding.UTF8.GetBytes(new string('\u65E5', 10)), 0xFF, 0x01, .. Encoding.UTF8.GetBytes(suffix)];
        var exception = Assert.Throws<SyntaxErrorException>(() => ReadEvents(utf8));
        Assert.Contains("Invalid UTF-8 sequence", exception.Message);
        Assert.Equal(start.Length, exception.Start.Column);
    }

    private static string[] GetVariants(string yaml) =>
    [
        yaml,
        yaml.Replace("\n", "\r\n", StringComparison.Ordinal),
        yaml.Replace("\n ", "\n         ", StringComparison.Ordinal),
    ];

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static byte[] Mutate(string yaml, Random random)
    {
        ReadOnlySpan<byte> alphabet = " \t\n\r:#-?&*!|>'\"%@`,[]{}abc19."u8;
        var bytes = new List<byte>(Encoding.UTF8.GetBytes(yaml));
        var count = random.Next(1, 4);
        for (var i = 0; i < count; i++)
        {
            var position = bytes.Count == 0 ? 0 : random.Next(bytes.Count);
            switch (random.Next(3))
            {
                case 0:
                    bytes.Insert(position, alphabet[random.Next(alphabet.Length)]);
                    break;

                case 1 when bytes.Count > 0:
                    bytes.RemoveAt(position);
                    break;

                case 2 when bytes.Count > 0:
                    bytes[position] = alphabet[random.Next(alphabet.Length)];
                    break;
            }
        }

        return [.. bytes];
    }

    private static void AssertFastPathsReadTheSameTokens(string yaml, int[] chunkSizes) => AssertFastPathsReadTheSameTokens(Encoding.UTF8.GetBytes(yaml), chunkSizes);

    private static void AssertFastPathsReadTheSameTokens(byte[] utf8, int[] chunkSizes)
    {
        foreach (var chunkSize in chunkSizes)
        {
            Assert.Equal(ReadAllTokens(utf8, chunkSize, generalPathOnly: true), ReadAllTokens(utf8, chunkSize, generalPathOnly: false));
        }
    }

    // Every field of every token, read in one buffer (chunkSize 0) or in parts like a stream, and the error that ends the input
    private static string ReadAllTokens(byte[] utf8, int chunkSize, bool generalPathOnly)
    {
        var tokens = new StringBuilder();
        try
        {
            var state = default(Utf8YamlReaderState);
            var start = 0;
            var available = chunkSize == 0 ? utf8.Length : Math.Min(chunkSize, utf8.Length);
            while (true)
            {
                var isFinalBlock = start + available == utf8.Length;
                var reader = new Utf8YamlReader(utf8.AsSpan(start, available), isFinalBlock, state) { GeneralPathOnly = generalPathOnly };
                while (reader.Read())
                {
                    tokens.Append(FormattableString.Invariant($"{reader.TokenKind} {reader.TokenFlags} {reader.BufferOffset + reader.TokenStart}+{reader.TokenLength} i={reader.IndicatorOffset} k={reader.ExplicitKeyIndicatorOffset} a={reader.AnchorStart}+{reader.AnchorLength} t={reader.TagStart}+{reader.TagLength} d={reader.CurrentDepth}"));
                    if (reader.TokenKind is Utf8YamlTokenKind.Scalar)
                    {
                        tokens.Append(" raw=").Append(reader.ValueIsRaw).Append(" v=").Append(reader.GetString());
                    }

                    tokens.Append('\n');
                }

                if (isFinalBlock)
                    return tokens.ToString();

                var consumed = reader.BytesConsumed;
                state = reader.CurrentState;
                start += consumed;
                available = Math.Min(available - consumed + chunkSize, utf8.Length - start);
            }
        }
        catch (YamlException ex)
        {
            return tokens.Append("error: ").Append(ex.Message).ToString();
        }
    }

    // A null expectedEvents means that the input is rejected
    private static void AssertEvents(string yaml, string? expectedEvents)
    {
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        if (expectedEvents is null)
        {
            Assert.ThrowsAny<YamlException>(() => ReadEvents(utf8));
            Assert.ThrowsAny<YamlException>(() => ReadEventsAndPositions(utf8, chunkSize: 3));
            return;
        }

        Assert.Equal(expectedEvents, ReadEvents(utf8));
        Assert.Null(CheckTokenCoverage(utf8));
        foreach (var chunkSize in (int[])[1, 5, 9])
        {
            Assert.Equal(ReadEventsAndPositions(utf8, chunkSize: 0), ReadEventsAndPositions(utf8, chunkSize));
        }
    }

    [Theory]
    [InlineData("key: value", "value")]
    [InlineData("key: 'it''s'", "it's")]
    [InlineData("key: \"a\\tb\\u00e9\\x41\"", "a\tbéA")]
    [InlineData("key: \"a\n  b\n\n  c\"", "a b\nc")]
    [InlineData("key: plain\n  multi\n  line", "plain multi line")]
    [InlineData("key: |\n  a\n  b\n", "a\nb\n")]
    [InlineData("key: >-\n  a\n  b\n\n  c\n", "a b\nc")]
    [InlineData("key: |+\n  a\n\n", "a\n\n")]
    public void GetString_DecodesValue(string yaml, string expected)
    {
        var reader = new Utf8YamlReader(Encoding.UTF8.GetBytes(yaml));
        while (reader.Read())
        {
            if (reader.TokenKind is Utf8YamlTokenKind.Scalar && reader.IndicatorOffset >= 0)
            {
                Assert.Equal(expected, reader.GetString());
                Assert.True(reader.ValueEquals(Encoding.UTF8.GetBytes(expected)));
                return;
            }
        }

        Assert.Fail("No value found");
    }

    [Fact]
    public void Read_RecordsTokenPositions()
    {
        var utf8 = "a: &x !t [b, c] # comment\n"u8.ToArray();
        var reader = new Utf8YamlReader(utf8);
        var tokens = new List<string>();
        while (reader.Read())
        {
            tokens.Add(FormattableString.Invariant($"{reader.TokenKind}@{reader.TokenStart}+{reader.TokenLength} i={reader.IndicatorOffset} a={reader.AnchorStart} t={reader.TagStart}"));
        }

        Assert.Equal(
            [
                "DocumentStart@0+0 i=-1 a=-1 t=-1",
                "MappingStart@0+0 i=-1 a=-1 t=-1",
                "Scalar@0+1 i=-1 a=-1 t=-1",
                "SequenceStart@9+1 i=1 a=3 t=6",
                "Scalar@10+1 i=-1 a=-1 t=-1",
                "Scalar@13+1 i=11 a=-1 t=-1",
                "SequenceEnd@14+1 i=-1 a=-1 t=-1",
                "MappingEnd@15+0 i=-1 a=-1 t=-1",
                "DocumentEnd@15+0 i=-1 a=-1 t=-1",
            ],
            tokens);
    }

    [Fact]
    public void ReadmeExample_ReadTokens()
    {
        #region Utf8YamlReader_ReadTokens
        var utf8 = "name: web\nports: [80, 443]\n"u8;
        var reader = new Utf8YamlReader(utf8);
        var keys = new List<string>();
        var ports = new List<long>();
        while (reader.Read())
        {
            if (reader.TokenKind is Utf8YamlTokenKind.Scalar && reader.CurrentDepth == 1 && reader.IndicatorOffset < 0)
            {
                // A key of the root mapping: a scalar that no ':' precedes
                keys.Add(reader.GetString());
            }
            else if (reader.TokenKind is Utf8YamlTokenKind.Scalar && reader.CurrentDepth == 2)
            {
                ports.Add(long.Parse(reader.GetString(), CultureInfo.InvariantCulture));
            }
        }

        Assert.Equal(["name", "ports"], keys);
        Assert.Equal([80L, 443L], ports);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Positions()
    {
        #region Utf8YamlReader_Positions
        var utf8 = "image: 'nginx' # web server\n"u8;
        var reader = new Utf8YamlReader(utf8);
        while (reader.Read() && !(reader.TokenKind is Utf8YamlTokenKind.Scalar && reader.ValueEquals("nginx"u8)))
        {
        }

        // The token spans the quotes; the value is decoded on demand
        Assert.Equal("'nginx'", Encoding.UTF8.GetString(reader.TokenSpan));
        Assert.Equal(7, reader.TokenStart);
        Assert.Equal(5, reader.IndicatorOffset);
        Assert.Equal(ScalarStyle.SingleQuoted, reader.ScalarStyle);
        Assert.Equal("nginx", reader.GetString());
        #endregion
    }

    [Fact]
    public void Read_EmptyBlockThatIsNotTheFinalOne_ReadsNoToken()
    {
        var reader = new Utf8YamlReader([], isFinalBlock: false, new Utf8YamlReaderState(new Utf8YamlReaderOptions()));

        Assert.False(reader.Read());
    }

    [Fact]
    public void Load_TextWithALoneHighSurrogate_ReportsAnInvalidSequence()
    {
        // The encoder keeps the high surrogate for the next block, so the first block has no byte
        Assert.Throws<SyntaxErrorException>(() => Meziantou.Framework.Yaml.Nodes.YamlStream.Load(new StringReader("\uDAEB")));
    }

    [Fact]
    public void ReadmeExample_PartialBuffers()
    {
        #region Utf8YamlReader_PartialBuffers
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("items:\n- first\n- second\n- third\n"));
        var buffer = new byte[16];
        var length = 0;
        var isFinalBlock = false;
        var state = new Utf8YamlReaderState(new Utf8YamlReaderOptions { MaxDepth = 32 });
        var values = new List<string>();
        while (true)
        {
            if (!isFinalBlock)
            {
                // Grow the buffer when the bytes that are left fill it: a token can be longer than the buffer
                if (length == buffer.Length)
                {
                    Array.Resize(ref buffer, buffer.Length * 2);
                }

                var read = stream.Read(buffer, length, buffer.Length - length);
                length += read;
                isFinalBlock = read == 0;
            }

            var reader = new Utf8YamlReader(buffer.AsSpan(0, length), isFinalBlock, state);
            while (reader.Read())
            {
                if (reader.TokenKind is Utf8YamlTokenKind.Scalar)
                {
                    values.Add(reader.GetString());
                }
            }

            if (isFinalBlock)
                break;

            // Keep the bytes that the next reader needs, and its state
            var consumed = reader.BytesConsumed;
            state = reader.CurrentState;
            buffer.AsSpan(consumed, length - consumed).CopyTo(buffer);
            length -= consumed;
        }

        Assert.Equal(["items", "first", "second", "third"], values);
        #endregion
    }

    [Fact]
    public void Read_DeepDocument_GrowsTheStack()
    {
        var yaml = new string('[', 100) + new string(']', 100);
        var reader = new Utf8YamlReader(Encoding.UTF8.GetBytes(yaml), new Utf8YamlReaderOptions { MaxDepth = 100 });
        var maxDepth = 0;
        while (reader.Read())
        {
            maxDepth = Math.Max(maxDepth, reader.CurrentDepth);
        }

        Assert.Equal(100, maxDepth);
    }

    // Found by fuzzing
    [Theory]
    [InlineData("- [ !!float : separate ]\n- [ \"JSON like\":adjacent ]\n- [ {JSON: like}:adjacent ]\n", "+STR\n+DOC\n+SEQ\n+SEQ []\n+MAP {}\n=VAL <tag:yaml.org,2002:float> :\n=VAL :separate\n-MAP\n-SEQ\n+SEQ []\n+MAP {}\n=VAL \"JSON like\n=VAL :adjacent\n-MAP\n-SEQ\n+SEQ []\n+MAP {}\n+MAP {}\n=VAL :JSON\n=VAL :like\n-MAP\n=VAL :adjacent\n-MAP\n-SEQ\n-SEQ\n-DOC\n-STR")]
    [InlineData("&flowseq [\n a: b,\n &c : d,\n { &e e: f },\n &g { g: h }\n]\n", "+STR\n+DOC\n+SEQ [] &flowseq\n+MAP {}\n=VAL :a\n=VAL :b\n-MAP\n+MAP {}\n=VAL &c :\n=VAL :d\n-MAP\n+MAP {}\n=VAL &e :e\n=VAL :f\n-MAP\n+MAP {} &g\n=VAL :g\n=VAL :h\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("- [ {JSON:\" like}:adjacent ]\n", "+STR\n+DOC\n+SEQ\n+SEQ []\n+MAP {}\n+MAP {}\n=VAL :JSON:\" like\n=VAL :\n-MAP\n=VAL :adjacent\n-MAP\n-SEQ\n-SEQ\n-DOC\n-STR")]
    [InlineData("%TAG !m! #!my-\n--- !m!light green\n", "+STR\n+DOC ---\n=VAL <#!my-light> :green\n-DOC\n-STR")]
    [InlineData("---\n&mapping\n&key [ item a, b, c\" ]: value\n", "+STR\n+DOC ---\n+MAP &mapping\n+SEQ [] &key\n=VAL :item a\n=VAL :b\n=VAL :c\"\n-SEQ\n=VAL :value\n-MAP\n-DOC\n-STR")]
    [InlineData("---\n[\n [ a, [!<tag:yaml[.org,2002:str> [[b,c]]: d, e]]: 23\n]\n", "+STR\n+DOC ---\n+SEQ []\n+MAP {}\n+SEQ []\n=VAL :a\n+SEQ []\n+MAP {}\n+SEQ [] <tag:yaml[.org,2002:str>\n+SEQ []\n=VAL :b\n=VAL :c\n-SEQ\n-SEQ\n=VAL :d\n-MAP\n=VAL :e\n-SEQ\n-SEQ\n=VAL :23\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("{? \"a ]: b\" : value}\n", "+STR\n+DOC\n+MAP {}\n=VAL \"a ]: b\n=VAL :value\n-MAP\n-DOC\n-STR")]
    [InlineData("{? \"foo  }  :bar }\\n\" : bar}\n", "+STR\n+DOC\n+MAP {}\n=VAL \"foo  }  :bar }\\n\n=VAL :bar\n-MAP\n-DOC\n-STR")]
    [InlineData("[? \"a ]: b\" : value]\n", "+STR\n+DOC\n+SEQ []\n+MAP {}\n=VAL \"a ]: b\n=VAL :value\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("!<%6Aag:yaml.org,2002:str> foo\n", "+STR\n+DOC\n=VAL <jag:yaml.org,2002:str> :foo\n-DOC\n-STR")]
    public void Read_FuzzFindings_ReadTheExpectedEvents(string yaml, string expectedEvents)
    {
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        Assert.Equal(expectedEvents, ReadEvents(utf8));
        Assert.Null(CheckTokenCoverage(utf8));
    }

    // Found by fuzzing: the escapes of a tag longer than 256 bytes were decoded into a buffer of 256 bytes
    [Fact]
    public void Read_TagWithEscapesLongerThan256Bytes_DecodesTheTag()
    {
        var yaml = "{ !<!" + string.Concat(Enumerable.Repeat("%5D", 100)) + "> a : b }\n";
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        var events = ReadEvents(utf8);
        Assert.Contains("=VAL <!" + new string(']', 100) + "> :a", events, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\uFEFF--- |1+")]
    [InlineData("\uFEFF--- |1-")]
    [InlineData("\uFEFFa: b\nc: d\n")]
    public void Read_ByteOrderMark_PartialBuffers_ReadTheSameTokens(string yaml)
    {
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        var expected = ReadEventsAndPositions(utf8, chunkSize: 0);
        for (var chunkSize = 1; chunkSize < 8; chunkSize++)
        {
            Assert.Equal(expected, ReadEventsAndPositions(utf8, chunkSize));
        }
    }

    [Theory]
    [InlineData("%TAG !a#b! tag:example.com,2000:\n--- !a#b!c x\n")]
    public void Read_InvalidInput_ThrowsYamlException(string yaml)
    {
        Assert.ThrowsAny<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes(yaml)));
    }

    // A flow collection is a JSON-like key, in a flow sequence too (YAML 1.2 §7.4.2)
    [Theory]
    [InlineData("---\n[\n  !!set [ a, [ [[b,c]]: d, e]]: 23\n]\n")]
    public void Read_FlowCollectionKeys_GiveTheSameTokensInEveryMode(string yaml)
    {
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        Assert.Equal("+STR\n+DOC ---\n+SEQ []\n+MAP {}\n+SEQ [] <tag:yaml.org,2002:set>\n=VAL :a\n+SEQ []\n+MAP {}\n+SEQ []\n+SEQ []\n=VAL :b\n=VAL :c\n-SEQ\n-SEQ\n=VAL :d\n-MAP\n=VAL :e\n-SEQ\n-SEQ\n=VAL :23\n-MAP\n-SEQ\n-DOC\n-STR", ReadEvents(utf8));
        var positions = ReadEventsAndPositions(utf8, chunkSize: 0);
        for (var chunkSize = 1; chunkSize < 14; chunkSize++)
        {
            Assert.Equal(positions, ReadEventsAndPositions(utf8, chunkSize));
        }

        using var document = YamlDocument.Parse(utf8);
        Assert.Equal(YamlElementKind.Sequence, document.Root.Kind);
        Assert.Null(CheckTokenCoverage(utf8));
    }

    // YAML requires the closing bracket to be indented more than the parent block collection, but other parsers do not
    [Theory]
    [InlineData("a: [\n  1\n]\n", "a: [\n  1\n  ]\n")]
    [InlineData("a: [\n  1,\n]\nb: 2\n", "a: [\n  1,\n  ]\nb: 2\n")]
    [InlineData("a: {\n  b: 1\n}\nc: 2\n", "a: {\n  b: 1\n  }\nc: 2\n")]
    [InlineData("a: {\n  b:\n}\n", "a: {\n  b:\n  }\n")]
    [InlineData("a: [\n]\n", "a: [\n  ]\n")]
    [InlineData("a: [\n  'b'  # c\n\n  # d\n]  # e\nf: g\n", "a: [\n  'b'  # c\n\n  # d\n  ]  # e\nf: g\n")]
    [InlineData("a: [\r\n  \"b\"\r\n]\r\n", "a: [\r\n  \"b\"\r\n  ]\r\n")]
    [InlineData("a: [\n  {\n    b: 1\n}, [\n    c: d\n]\n]\n", "a: [\n  {\n    b: 1\n  }, [\n    c: d\n  ]\n  ]\n")]
    [InlineData("a: [\n  ? b\n]\n", "a: [\n  ? b\n  ]\n")]
    [InlineData("- [\n  1\n]\n- 2\n", "- [\n  1\n  ]\n- 2\n")]
    [InlineData("a:\n- {\n  b: 1\n}\n- 2\n", "a:\n- {\n  b: 1\n  }\n- 2\n")]
    [InlineData("a:\n  b: [\n    1\n  ]\n  c: 2\n", "a:\n  b: [\n    1\n    ]\n  c: 2\n")]
    [InlineData("- a: [\n    1\n  ]\n  b: 2\n", "- a: [\n    1\n    ]\n  b: 2\n")]
    [InlineData("? [\n  a\n]\n: b\n", "? [\n  a\n  ]\n: b\n")]
    public void Read_ClosingBracketAtTheIndentationOfTheParent_IsAccepted(string yaml, string indentedYaml)
    {
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        Assert.Equal(ReadEvents(Encoding.UTF8.GetBytes(indentedYaml)), ReadEvents(utf8));
        var positions = ReadEventsAndPositions(utf8, chunkSize: 0);
        for (var chunkSize = 1; chunkSize < 14; chunkSize++)
        {
            Assert.Equal(positions, ReadEventsAndPositions(utf8, chunkSize));
        }

        Assert.Null(CheckTokenCoverage(utf8));
    }

    [Theory]
    [InlineData("a: [\n1\n]\n")]
    [InlineData("a: [\n1]\n")]
    [InlineData("a: [\n  1\n, 2]\n")]
    [InlineData("a: [\n  1,\n[2]\n]\n")]
    [InlineData("a: {\nb: 1\n}\n")]
    [InlineData("a: {\n  b\n: 1\n}\n")]
    [InlineData("a: [\n  1\n\t]\n")]
    [InlineData("a:\n  b: [\n    1\n]\n")]
    [InlineData("- a: [\n    1\n]\n")]
    [InlineData("a: [\n  1\n] b\n")]
    [InlineData("a: 1\n[\n  2\n]: 3\n")]
    public void Read_FlowCollectionContentThatIsNotIndented_Throws(string yaml)
    {
        Assert.ThrowsAny<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes(yaml)));
    }

    [Theory]
    [InlineData("# comment \uFEFF\na: b\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :b\n-MAP\n-DOC\n-STR")]
    [InlineData("%FOO \uFEFF\n--- a\n", "+STR\n+DOC ---\n=VAL :a\n-DOC\n-STR")]
    public void Read_ByteOrderMarkInCommentOrDirective_IsAccepted(string yaml, string expectedEvents)
    {
        Assert.Equal(expectedEvents, ReadEvents(Encoding.UTF8.GetBytes(yaml)));
    }

    [Theory]
    [InlineData("% TAG !e! tag:example.com,2000:\n--- !e!a b\n")]
    [InlineData("%\t YAML 1.2\n--- a\n")]
    [InlineData("%\n--- a\n")]
    public void Read_DirectiveWithoutName_Throws(string yaml)
    {
        // The name follows the '%': "% TAG" does not declare the handle
        var exception = Assert.Throws<SyntaxErrorException>(() => ReadEvents(Encoding.UTF8.GetBytes(yaml)));
        Assert.Contains("Expected a directive name", exception.Message, StringComparison.Ordinal);
    }

    // A '?' or ':' indicator that a character of a plain scalar follows, an implicit key on several lines in a flow
    // sequence or a block mapping, a tab as indentation, a byte order mark after a directive
    [Theory]
    [InlineData("[?]\n")]
    [InlineData("{*a :x}\n")]
    [InlineData("[ *a :v ]\n")]
    [InlineData("[\n? foo\n# bar\n:baz\n]\n")]
    [InlineData("[ !!str\n : value ]\n")]
    [InlineData("[ &a\n [x]: y ]\n")]
    [InlineData("[\nf\noo: b]\n")]
    [InlineData("?\n\t! a\n")]
    [InlineData("- ? a\n\t : x\n")]
    [InlineData("key: [a\n\t\n  b]\n")]
    [InlineData("a: 1\n[23\n ]: 42\n")]
    [InlineData("%YAML 1.2\n\uFEFF\n---\n")]
    [InlineData("%YAML 1.2\n\uFEFF---\n%YAML 1.2\n---\n")]
    public void Read_InputThatTheGrammarRejects_Throws(string yaml)
    {
        Assert.ThrowsAny<YamlException>(() => ReadEvents(Encoding.UTF8.GetBytes(yaml)));
    }

    [Theory]
    [InlineData("[? a]\n", "+STR\n+DOC\n+SEQ []\n+MAP {}\n=VAL :a\n=VAL :\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("{\"a\":x}\n", "+STR\n+DOC\n+MAP {}\n=VAL \"a\n=VAL :x\n-MAP\n-DOC\n-STR")]
    [InlineData("{ *a : x }\n", "+STR\n+DOC\n+MAP {}\n=ALI *a\n=VAL :x\n-MAP\n-DOC\n-STR")]
    [InlineData("[ [a]:v ]\n", "+STR\n+DOC\n+SEQ []\n+MAP {}\n+SEQ []\n=VAL :a\n-SEQ\n=VAL :v\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("[ !!str : value ]\n", "+STR\n+DOC\n+SEQ []\n+MAP {}\n=VAL <tag:yaml.org,2002:str> :\n=VAL :value\n-MAP\n-SEQ\n-DOC\n-STR")]
    [InlineData("{ !!str\n : value }\n", "+STR\n+DOC\n+MAP {}\n=VAL <tag:yaml.org,2002:str> :\n=VAL :value\n-MAP\n-DOC\n-STR")]
    [InlineData("{ a\n b: c }\n", "+STR\n+DOC\n+MAP {}\n=VAL :a b\n=VAL :c\n-MAP\n-DOC\n-STR")]
    [InlineData("- [\n\t\n foo\n ]\n", "+STR\n+DOC\n+SEQ\n+SEQ []\n=VAL :foo\n-SEQ\n-SEQ\n-DOC\n-STR")]
    [InlineData("-  [f\n\n\t\n  ]\n", "+STR\n+DOC\n+SEQ\n+SEQ []\n=VAL :f\n-SEQ\n-SEQ\n-DOC\n-STR")]
    [InlineData("a: 1\n[b, c]: 2\n", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL :1\n+SEQ []\n=VAL :b\n=VAL :c\n-SEQ\n=VAL :2\n-MAP\n-DOC\n-STR")]
    [InlineData("\uFEFF%YAML 1.2\n---\n", "+STR\n+DOC ---\n=VAL :\n-DOC\n-STR")]
    [InlineData("%YAML 1.2\n\uFEFF--- a\n", "+STR\n+DOC ---\n=VAL :a\n-DOC\n-STR")]
    [InlineData("%TAG !m! !my-\n--- !m!a b\n...\n%TAG !m! !my-\n\uFEFF--- !m!c d\n", "+STR\n+DOC ---\n=VAL <!my-a> :b\n-DOC ...\n+DOC ---\n=VAL <!my-c> :d\n-DOC\n-STR")]
    public void Read_InputThatTheGrammarAccepts_ReadsTheExpectedEvents(string yaml, string expectedEvents)
    {
        Assert.Equal(expectedEvents, ReadEvents(Encoding.UTF8.GetBytes(yaml)));
    }

    [Fact]
    public void Read_DeeperThanMaxDepth_Throws()
    {
        var utf8 = Encoding.UTF8.GetBytes(new string('[', 65) + new string(']', 65));
        Assert.Throws<YamlException>(() =>
        {
            var reader = new Utf8YamlReader(utf8);
            while (reader.Read())
            {
            }
        });
    }

    private static string ReadCorpus(string name)
    {
        var assembly = typeof(Utf8YamlReaderTests).Assembly;
        var resourceName = assembly.GetManifestResourceNames().Single(resource => resource.EndsWith("corpus." + name + ".yaml", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resourceName)!);
        return reader.ReadToEnd();
    }

    /// <summary>Formats the tokens like the test.event files of the yaml-test-suite, see <see cref="YamlTestSuite.ReadEvents"/>.</summary>
    internal static string ReadEvents(byte[] utf8) => ReadEventsAndPositions(utf8, chunkSize: 0).Events;

    /// <summary>
    /// Reads the input in one buffer (<paramref name="chunkSize"/> 0), or in buffers that receive <paramref name="chunkSize"/>
    /// more bytes each time the reader needs more data, like a stream. Returns the events and the absolute position of every token.
    /// </summary>
    internal static (string Events, string Positions) ReadEventsAndPositions(byte[] utf8, int chunkSize)
    {
        var events = new List<string> { "+STR" };
        var positions = new List<string>();
        if (chunkSize == 0)
        {
            var reader = new Utf8YamlReader(utf8);
            while (reader.Read())
            {
                AddToken(ref reader, events, positions);
            }
        }
        else
        {
            var state = default(Utf8YamlReaderState);
            var start = 0;
            var available = Math.Min(chunkSize, utf8.Length);
            while (true)
            {
                var isFinalBlock = start + available == utf8.Length;
                var reader = new Utf8YamlReader(utf8.AsSpan(start, available), isFinalBlock, state);
                while (reader.Read())
                {
                    AddToken(ref reader, events, positions);
                }

                if (isFinalBlock)
                    break;

                var consumed = reader.BytesConsumed;
                state = reader.CurrentState;
                start += consumed;
                available = Math.Min(available - consumed + chunkSize, utf8.Length - start);
            }
        }

        events.Add("-STR");
        return (string.Join('\n', events), string.Join('\n', positions));

        static void AddToken(ref Utf8YamlReader reader, List<string> events, List<string> positions)
        {
            positions.Add(FormattableString.Invariant($"{reader.TokenKind} {reader.BufferOffset + reader.TokenStart}+{reader.TokenLength} i={Absolute(ref reader, reader.IndicatorOffset)} k={Absolute(ref reader, reader.ExplicitKeyIndicatorOffset)} a={Absolute(ref reader, reader.AnchorStart)} t={Absolute(ref reader, reader.TagStart)}"));
            switch (reader.TokenKind)
            {
                case Utf8YamlTokenKind.DocumentStart:
                    events.Add(reader.TokenLength > 0 ? "+DOC ---" : "+DOC");
                    break;

                case Utf8YamlTokenKind.DocumentEnd:
                    events.Add(reader.TokenLength > 0 ? "-DOC ..." : "-DOC");
                    break;

                case Utf8YamlTokenKind.MappingStart:
                    events.Add("+MAP" + (reader.IsFlow ? " {}" : "") + FormatProperties(ref reader));
                    break;

                case Utf8YamlTokenKind.MappingEnd:
                    events.Add("-MAP");
                    break;

                case Utf8YamlTokenKind.SequenceStart:
                    events.Add("+SEQ" + (reader.IsFlow ? " []" : "") + FormatProperties(ref reader));
                    break;

                case Utf8YamlTokenKind.SequenceEnd:
                    events.Add("-SEQ");
                    break;

                case Utf8YamlTokenKind.Alias:
                    events.Add("=ALI *" + Encoding.UTF8.GetString(reader.AnchorName));
                    break;

                case Utf8YamlTokenKind.Scalar:
                    events.Add("=VAL" + FormatProperties(ref reader) + " " + YamlTestSuite.ScalarIndicator(reader.ScalarStyle) + YamlTestSuite.EscapeEventValue(reader.GetString()));
                    break;
            }
        }

        static long Absolute(ref Utf8YamlReader reader, int position) => position < 0 ? -1 : reader.BufferOffset + position;

        static string FormatProperties(ref Utf8YamlReader reader)
        {
            var result = "";
            if (reader.AnchorStart >= 0)
            {
                result += " &" + Encoding.UTF8.GetString(reader.AnchorName);
            }

            if (reader.TagStart >= 0)
            {
                result += " <" + reader.GetTag() + ">";
            }

            return result;
        }
    }

    /// <summary>
    /// Checks that the tokens, indicators and properties do not overlap, that the gaps between them hold only whitespace,
    /// line breaks and comments, and that concatenating them reproduces the input.
    /// </summary>
    /// <returns><see langword="null"/> when the check passes, else the reason.</returns>
    internal static string? CheckTokenCoverage(byte[] utf8)
    {
        var spans = new List<(int Start, int Length, string Kind)>();
        var reader = new Utf8YamlReader(utf8);
        while (reader.Read())
        {
            if (reader.TokenLength > 0)
            {
                spans.Add((reader.TokenStart, reader.TokenLength, reader.TokenKind.ToString()));
            }

            if (reader.IndicatorOffset >= 0)
            {
                if (utf8[reader.IndicatorOffset] is not ((byte)'-' or (byte)'?' or (byte)':' or (byte)','))
                    return FormattableString.Invariant($"The indicator at {reader.IndicatorOffset} is '{(char)utf8[reader.IndicatorOffset]}'");

                spans.Add((reader.IndicatorOffset, 1, "Indicator"));
            }

            if (reader.ExplicitKeyIndicatorOffset >= 0)
            {
                if (utf8[reader.ExplicitKeyIndicatorOffset] != '?')
                    return FormattableString.Invariant($"The explicit key indicator at {reader.ExplicitKeyIndicatorOffset} is '{(char)utf8[reader.ExplicitKeyIndicatorOffset]}'");

                spans.Add((reader.ExplicitKeyIndicatorOffset, 1, "ExplicitKeyIndicator"));
            }

            if (reader.AnchorStart >= 0)
            {
                spans.Add((reader.AnchorStart, reader.AnchorLength, "Anchor"));
            }

            if (reader.TagStart >= 0)
            {
                spans.Add((reader.TagStart, reader.TagLength, "Tag"));
            }
        }

        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        var output = new List<byte>(utf8.Length);
        var position = 0;
        foreach (var (start, length, kind) in spans)
        {
            if (start < position)
                return FormattableString.Invariant($"The {kind} at {start} overlaps the previous token, which ends at {position}");

            var error = CheckTrivia(utf8, position, start);
            if (error is not null)
                return error;

            output.AddRange(utf8.AsSpan(position, start - position));
            output.AddRange(utf8.AsSpan(start, length));
            position = start + length;
        }

        var tailError = CheckTrivia(utf8, position, utf8.Length);
        if (tailError is not null)
            return tailError;

        output.AddRange(utf8.AsSpan(position));
        return output.SequenceEqual(utf8) ? null : "The concatenation differs from the input";

        static string? CheckTrivia(byte[] utf8, int start, int end)
        {
            for (var i = start; i < end; i++)
            {
                switch (utf8[i])
                {
                    case (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n':
                        break;

                    case (byte)'#':
                        while (i + 1 < end && utf8[i + 1] is not ((byte)'\r' or (byte)'\n'))
                        {
                            i++;
                        }

                        break;

                    default:
                        return FormattableString.Invariant($"The gap {start}..{end} contains '{(char)utf8[i]}' at {i}: {Encoding.UTF8.GetString(utf8.AsSpan(start, end - start))}");
                }
            }

            return null;
        }
    }
}
