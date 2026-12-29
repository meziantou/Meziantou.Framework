namespace Meziantou.Framework.Yaml.Tests;

public sealed class YamlDocumentTests
{
    [Theory]
    [InlineData("x")]
    [InlineData("é")]
    [InlineData("€")]
    [InlineData("😀")]
    [InlineData("aé€😀")]
    public void Positions_OnLongLines(string item)
    {
        foreach (var prefix in new[] { "", "\uFEFF", "# é€😀\n", "a: b\n---\n" })
        {
            var yaml = prefix + "[" + string.Join(',', Enumerable.Repeat(item, 2000)) + "]";
            using var document = YamlDocument.Parse(yaml);
            var root = document.GetDocumentRoot(document.DocumentCount - 1);
            var index = yaml.IndexOf('[', StringComparison.Ordinal) + 1;
            var lineStart = prefix is [.., '\n'] ? prefix.Length : 0;
            var byteOrderMark = prefix is "\uFEFF" ? 1 : 0;
            foreach (var node in root.EnumerateSequence())
            {
                var expected = new Mark(index, prefix.Count(c => c is '\n'), index - lineStart - byteOrderMark);
                Assert.Equal(expected, node.Start);
                index += item.Length + 1;
            }

            Assert.Equal(root[1999].Start, root[1999].Clone().Start);
        }
    }

    [Fact]
    public void Parse_ReadsMappingsSequencesAndScalars()
    {
        using var document = YamlDocument.Parse("""
            name: demo # comment
            replicas: 3
            enabled: true
            ratio: .inf
            empty:
            tags: [a, "b c"]
            nested:
              key: |
                line 1
                line 2
            """);

        var root = document.Root;
        Assert.Equal(YamlElementKind.Mapping, root.Kind);
        Assert.Equal(7, root.GetLength());
        Assert.Equal("demo", root["name"].GetString());
        Assert.True(root["replicas"].TryGetInt64(out var replicas));
        Assert.Equal(3, replicas);
        Assert.True(root["enabled"].TryGetBoolean(out var enabled));
        Assert.True(enabled);
        Assert.True(root["ratio"].TryGetDouble(out var ratio));
        Assert.Equal(double.PositiveInfinity, ratio);
        Assert.True(root["empty"].IsNull);
        Assert.Equal(["a", "b c"], root["tags"].EnumerateSequence().Select(node => node.GetString()));
        Assert.True(root["tags"].IsFlow);
        Assert.Equal("b c", root["tags"][1].GetString());
        Assert.Equal(ScalarStyle.DoubleQuoted, root["tags"][1].ScalarStyle);
        Assert.Equal("line 1\nline 2\n", root["nested"]["key"].GetString());
        Assert.True(root.TryGetProperty("replicas"u8, out var node));
        Assert.True(node.ValueEquals("3"u8));
        Assert.False(root.TryGetProperty("missing"u8, out _));
    }

    [Fact]
    public void Documentation_Clone()
    {
        #region YamlDocument_Clone
        YamlElement settings;
        using (var document = YamlDocument.Parse("""
            defaults: &defaults
              timeout: 30
            settings:
              retries: 3
              base: *defaults
            """))
        {
            // The copy owns its memory: it stays valid after the document is disposed
            settings = document.Root["settings"].Clone();
        }

        Assert.True(settings["retries"].TryGetInt64(out var retries));
        Assert.Equal(3, retries);

        // The anchor of an alias is copied with the node, and the positions are the ones of the input
        Assert.True(settings["base"].ResolveAlias()["timeout"].TryGetInt64(out var timeout));
        Assert.Equal(30, timeout);
        Assert.Equal(3, settings.Start.Line);
        #endregion
    }

    [Theory]
    [InlineData("a: 1\nb:\n  c: [x, y]\n  d: \"q\"\n")]
    [InlineData("a: 1\r\nb:\r\n  - café\r\n  - 😀 # c\r\n  - x\r    y\r\n")]
    [InlineData("\uFEFFa: |\n  text\n  more\nb: >-\n  folded\n  line\n")]
    [InlineData("k: |\n  last")]
    [InlineData("k: |\n  last\n")]
    [InlineData("list: [a, {b: c}, [d, 'e f']] # comment\nother: !!str 2\n")]
    [InlineData("x: &a [1, 2]\ny: &b {k: *a}\nz:\n  - *b\n  - *a\n  - &c v\n  - *c\n")]
    [InlineData("&r [*r]\n")]
    [InlineData("a: &x 1\n---\nb: *x\nc: &x 2\nd: *x\n")]
    [InlineData("? complex key\n: value\nk: plain multi\n  line\n")]
    public void Clone_KeepsEveryNode(string yaml)
    {
        using var document = YamlDocument.Parse(yaml);
        for (var i = 0; i < document.DocumentCount; i++)
        {
            foreach (var node in Descendants(document.GetDocumentRoot(i)))
            {
                var clone = node.Clone();
                AssertSameNode(node, clone);
                Assert.Equal(Write(node), Write(clone));
                Assert.Equal(clone, clone.Clone());
            }
        }

        static IEnumerable<YamlElement> Descendants(YamlElement node)
        {
            yield return node;
            IEnumerable<YamlElement> children = node.Kind switch
            {
                YamlElementKind.Sequence => node.EnumerateSequence(),
                YamlElementKind.Mapping => node.EnumerateMapping().SelectMany(entry => new[] { entry.Key, entry.Value }),
                _ => [],
            };

            foreach (var child in children.ToList())
            {
                foreach (var descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }

        static void AssertSameNode(YamlElement expected, YamlElement actual)
        {
            Assert.Equal(expected.Kind, actual.Kind);
            Assert.Equal(expected.Anchor, actual.Anchor);
            Assert.Equal(expected.Tag, actual.Tag);
            Assert.Equal(expected.ScalarStyle, actual.ScalarStyle);
            Assert.Equal(expected.IsFlow, actual.IsFlow);
            Assert.Equal(expected.GetRawText(), actual.GetRawText());
            Assert.Equal(expected.Start, actual.Start);
            Assert.Equal(expected.End, actual.End);
            Assert.Equal(expected.Utf8Offset, actual.Utf8Offset);
            Assert.Equal(expected.Utf8Length, actual.Utf8Length);
            switch (expected.Kind)
            {
                case YamlElementKind.Scalar:
                    Assert.Equal(expected.GetString(), actual.GetString());
                    break;

                case YamlElementKind.Alias:
                    var target = Record.Exception(() => expected.ResolveAlias());
                    if (target is null)
                    {
                        Assert.Equal(expected.ResolveAlias().Start, actual.ResolveAlias().Start);
                    }
                    else
                    {
                        Assert.Throws<InvalidOperationException>(() => actual.ResolveAlias());
                    }

                    break;

                default:
                    Assert.Equal(expected.GetLength(), actual.GetLength());
                    var expectedChildren = expected.Kind is YamlElementKind.Sequence ? expected.EnumerateSequence().ToList() : expected.EnumerateMapping().SelectMany(entry => new[] { entry.Key, entry.Value }).ToList();
                    var actualChildren = actual.Kind is YamlElementKind.Sequence ? actual.EnumerateSequence().ToList() : actual.EnumerateMapping().SelectMany(entry => new[] { entry.Key, entry.Value }).ToList();
                    Assert.HasCount(expectedChildren.Count, actualChildren);
                    for (var i = 0; i < expectedChildren.Count; i++)
                    {
                        AssertSameNode(expectedChildren[i], actualChildren[i]);
                    }

                    break;
            }
        }

        static string Write(YamlElement node)
        {
            var buffer = new System.Buffers.ArrayBufferWriter<byte>();
            using (var writer = new Utf8YamlWriter(buffer))
            {
                node.WriteTo(writer);
            }

            return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
    }

    // The ranges of the anchored nodes were compared with each other, and the start of the line was searched for each one
    [Fact]
    public void Clone_ManyAnchorsOnOneLine_KeepsEveryNode()
    {
        const int Count = 50_000;
        var yaml = "[[" + string.Join(", ", Enumerable.Range(0, Count).Select(i => $"&a{i} v{i}")) + "], [" + string.Join(", ", Enumerable.Range(0, Count).Select(i => $"*a{i}")) + "]]";
        using var document = YamlDocument.Parse(yaml);

        var clone = document.Root[1].Clone();

        Assert.Equal(Count, clone.GetLength());
        var index = 0;
        foreach (var item in clone.EnumerateSequence())
        {
            Assert.True(item.ResolveAlias().ValueEquals($"v{index}"));
            index++;
        }
    }

    // The anchored nodes are nested in each other, contain the cloned node, and refer to it and to each other
    [Theory]
    [InlineData("- &a [x, &b {k: &c [y]}]\n- [*c, *b, *a, *c]\n")]
    [InlineData("- &a [x, &b {k: &c [y, *a]}, *b]\n- [*c]\n- [*b, *c]\n")]
    [InlineData("&r [&a [*r], [*a, [*r, *a]], &b z, [*b]]\n")]
    public void Clone_NestedAnchors_ResolvesTheAliases(string yaml)
    {
        using var document = YamlDocument.Parse(yaml);
        foreach (var node in document.Root.EnumerateSequence())
        {
            var clone = node.Clone();
            Assert.Equal(node.GetRawText(), clone.GetRawText());
            if (node.Kind is not YamlElementKind.Sequence)
                continue;

            foreach (var (expected, actual) in node.EnumerateSequence().ToList().Zip(clone.EnumerateSequence().ToList()))
            {
                if (expected.Kind is YamlElementKind.Alias)
                {
                    Assert.Equal(expected.ResolveAlias().Start, actual.ResolveAlias().Start);
                    Assert.Equal(expected.ResolveAlias().GetRawText(), actual.ResolveAlias().GetRawText());
                }
            }
        }
    }

    [Fact]
    public void Parse_NodesWithTheSameTag_ShareItsString()
    {
        using var document = YamlDocument.Parse("%TAG !e! tag:example.com,2000:\n---\n- !e!a x\n- !e!a y\n- !<tag:example.com,2000:a> z\n");

        Assert.Equal("tag:example.com,2000:a", document.Root[0].Tag);
        Assert.Same(document.Root[0].Tag, document.Root[1].Tag);
        Assert.Same(document.Root[0].Tag, document.Root[2].Tag);
    }

    [Fact]
    public void Parse_RepeatedTags_AreResolvedWithTheirDirectiveAndTheirEscapes()
    {
        var prefix = "tag:example.com,2000:" + new string('x', 500);
        var document = "- !e!a x\n- !e!a x\n- !a x\n- !a x\n- !!a x\n- !!a x\n- !e!%41 x\n- !e!A x\n- !e!A x\n- !e!%2541 x\n- !e!%2541 x\n- !e!%41 x\n- !e!%C3%A9 x\n- !e!%C3%A9 x\n";
        string[] suffixes = ["a", "a", "!a", "!a", "tag:yaml.org,2002:a", "tag:yaml.org,2002:a", "A", "A", "A", "%41", "%41", "A", "é", "é"];

        // The second document declares another prefix, with the same length, for the same handle
        using var parsed = YamlDocument.Parse("%TAG !e! " + prefix + "\n---\n" + document + "...\n%TAG !e! " + prefix.Replace('x', 'y') + "\n---\n" + document);
        for (var i = 0; i < 2; i++)
        {
            var root = parsed.GetDocumentRoot(i);
            var expectedPrefix = i == 0 ? prefix : prefix.Replace('x', 'y');
            for (var j = 0; j < suffixes.Length; j++)
            {
                Assert.Equal(j is >= 2 and < 6 ? suffixes[j] : expectedPrefix + suffixes[j], root[j].Tag);
            }

            Assert.Same(root[0].Tag, root[1].Tag);
            Assert.Same(root[6].Tag, root[8].Tag);
            Assert.Same(root[6].Tag, root[11].Tag);
        }
    }

    [Fact]
    public void Parse_Limits()
    {
        const string Yaml = "a: é\nb: !tag c\n";
        var length = Encoding.UTF8.GetByteCount(Yaml);
        Check(new Utf8YamlReaderOptions { MaxInputLength = length }, new Utf8YamlReaderOptions { MaxInputLength = length - 1 });
        Check(new Utf8YamlReaderOptions { MaxNodeCount = 5 }, new Utf8YamlReaderOptions { MaxNodeCount = 4 });
        Check(new Utf8YamlReaderOptions { MaxTagLength = 4 }, new Utf8YamlReaderOptions { MaxTagLength = 3 });

        static void Check(Utf8YamlReaderOptions accepted, Utf8YamlReaderOptions rejected)
        {
            var utf8 = Encoding.UTF8.GetBytes(Yaml);
            YamlDocument.Parse(Yaml, accepted).Dispose();
            YamlDocument.Parse(utf8, accepted).Dispose();
            YamlDocument.Parse(new MemoryStream(utf8), accepted).Dispose();
            using var trickleStream = new ParserTests.TrickleStream(utf8);
            YamlDocument.Parse(trickleStream, accepted).Dispose();
            Assert.Throws<YamlException>(() => YamlDocument.Parse(Yaml, rejected));
            Assert.Throws<YamlException>(() => YamlDocument.Parse(utf8, rejected));
            Assert.Throws<YamlException>(() => YamlDocument.Parse(new MemoryStream(utf8), rejected));
            Assert.Throws<YamlException>(() => YamlDocument.Parse(new ParserTests.TrickleStream(utf8), rejected));
        }
    }

    [Fact]
    public void Clone_OfADisposedDocument_Throws()
    {
        var document = YamlDocument.Parse("a: 1\n");
        var root = document.Root;
        document.Dispose();

        Assert.Throws<ObjectDisposedException>(() => root.Clone());
    }

    [Fact]
    public void ReadmeExample_Read()
    {
        #region YamlDocument_Read
        using var document = YamlDocument.Parse("""
            services:
              web:
                image: nginx
                replicas: 3
                ports: [80, 443]
            """);

        var web = document.Root["services"]["web"];
        Assert.Equal("nginx", web["image"].GetString());
        Assert.True(web["replicas"].TryGetInt64(out var replicas));
        Assert.Equal(3, replicas);

        var ports = new List<long>();
        foreach (var port in web["ports"].EnumerateSequence())
        {
            Assert.True(port.TryGetInt64(out var value));
            ports.Add(value);
        }

        Assert.Equal([80L, 443L], ports);

        // A key can be matched against UTF-8 bytes without allocating a string
        Assert.True(web.TryGetProperty("image"u8, out var image));
        Assert.Equal("nginx", image.GetRawText());
        #endregion
    }

    [Fact]
    public void Node_GetRawText_ReturnsTheSourceBytes()
    {
        var yaml = "a: &x !!str value\nb:\n  - 1\n  - [2, 3] # c\nc: *x\n";
        using var document = YamlDocument.Parse(yaml);
        var root = document.Root;
        Assert.Equal("&x !!str value", root["a"].GetRawText());
        Assert.Equal("- 1\n  - [2, 3]", root["b"].GetRawText());
        Assert.Equal("x", root["a"].Anchor);
        Assert.Equal("tag:yaml.org,2002:str", root["a"].Tag);
        Assert.Equal(YamlElementKind.Alias, root["c"].Kind);
        Assert.Equal("value", root["c"].ResolveAlias().GetString());
    }

    [Fact]
    public void ResolveAlias_DoesNotFindAnAnchorOfAnotherDocument()
    {
        using var document = YamlDocument.Parse("&a first\n---\n*a\n");

        Assert.Throws<InvalidOperationException>(() => document.GetDocumentRoot(1).ResolveAlias());
    }

    // An alias resolves to the last node before it with its anchor, in its document, however many aliases are resolved
    [Fact]
    public void ResolveAlias_ResolvesEveryAliasToTheLastPrecedingAnchor()
    {
        var yaml = new StringBuilder("base: &x 1\nlist:\n");
        for (var i = 0; i < 20_000; i++)
        {
            yaml.Append("  - *x\n");
        }

        yaml.Append("other: &x 2\nlast: *x\nrecursive: &r [*r]\n---\n&x 3\n---\n[*x, &x 4, *x]\n");
        using var document = YamlDocument.Parse(yaml.ToString());

        var root = document.Root;
        foreach (var alias in root["list"].EnumerateSequence())
        {
            Assert.Equal("1", alias.ResolveAlias().GetString());
        }

        Assert.Equal("2", root["last"].ResolveAlias().GetString());
        Assert.Equal(root["recursive"].Start, root["recursive"][0].ResolveAlias().Start);
        Assert.Equal(YamlElementKind.Sequence, root["recursive"].Clone()[0].ResolveAlias().Kind);
        Assert.Throws<InvalidOperationException>(() => document.GetDocumentRoot(2)[0].ResolveAlias());
        Assert.Equal("4", document.GetDocumentRoot(2)[2].ResolveAlias().GetString());
    }

    // The rows are not sized from the length of the input: a long scalar has a single node
    [Fact]
    public void Parse_LongScalar_DoesNotAllocateRowsForEveryByte()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('a', 8_000_000));
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var document = YamlDocument.Parse(bytes);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(new string('a', 8_000_000), document.Root.GetString());
        Assert.True(allocated < 4_000_000, $"Allocated {allocated} bytes");
    }

    [Fact]
    public void Parse_StringWithALoneSurrogate_Throws()
    {
        var exception = Assert.Throws<SyntaxErrorException>(() => YamlDocument.Parse("a: b\nc: x\uD800y\n"));

        Assert.Equal((1, 4), (exception.Start.Line, exception.Start.Column));
    }

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("-12", -12L)]
    [InlineData("+012", 12L)]
    [InlineData("0x1F", 31L)]
    [InlineData("0xff", 255L)]
    [InlineData("0o17", 15L)]
    [InlineData("0x0000000000000000001", 1L)]
    [InlineData("0x7FFFFFFFFFFFFFFF", long.MaxValue)]
    [InlineData("0o777777777777777777777", long.MaxValue)]
    [InlineData("-9223372036854775808", long.MinValue)]
    [InlineData("!!int 0x10", 16L)]
    [InlineData("0x8000000000000000", null)]
    [InlineData("0o1000000000000000000000", null)]
    [InlineData("9223372036854775808", null)]
    [InlineData("-0x1", null)]
    [InlineData("+0o1", null)]
    [InlineData("0X1", null)]
    [InlineData("0x", null)]
    [InlineData("0o8", null)]
    [InlineData("0b1", null)]
    [InlineData("1_000", null)]
    [InlineData("1.0", null)]
    [InlineData("'1'", null)]
    [InlineData("!!str 1", null)]
    [InlineData("! 1", null)]
    [InlineData("!!float 1", null)]
    [InlineData("!custom 1", null)]
    public void TryGetInt64_CoreSchema(string yaml, long? expected)
    {
        using var document = YamlDocument.Parse(yaml);

        Assert.Equal(expected is not null, document.Root.TryGetInt64(out var value));
        Assert.Equal(expected ?? 0, value);
    }

    [Theory]
    [InlineData("1", 1d)]
    [InlineData("-1.5e3", -1500d)]
    [InlineData("1.", 1d)]
    [InlineData("+.5E-1", 0.05d)]
    [InlineData("0x1F", 31d)]
    [InlineData("0o17", 15d)]
    [InlineData("0x20000000000001000000000", 9007199254740993d * 68719476736d)]
    [InlineData("-.INF", double.NegativeInfinity)]
    [InlineData(".NaN", double.NaN)]
    [InlineData("!!float 1", 1d)]
    [InlineData("!!float .inf", double.PositiveInfinity)]
    [InlineData("!!int 1", 1d)]
    [InlineData("!!int 1.5", null)]
    [InlineData("!!int .inf", null)]
    [InlineData("NaN", null)]
    [InlineData("Infinity", null)]
    [InlineData("-Infinity", null)]
    [InlineData("inf", null)]
    [InlineData("+.nan", null)]
    [InlineData(".", null)]
    [InlineData("1e", null)]
    [InlineData("1,000", null)]
    [InlineData("-0x1", null)]
    [InlineData("'1.5'", null)]
    [InlineData("!!str 1.5", null)]
    [InlineData("! 1.5", null)]
    public void TryGetDouble_CoreSchema(string yaml, double? expected)
    {
        using var document = YamlDocument.Parse(yaml);

        Assert.Equal(expected is not null, document.Root.TryGetDouble(out var value));
        Assert.Equal(expected ?? 0, value);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("False", false)]
    [InlineData("!!bool TRUE", true)]
    [InlineData("!!str true", null)]
    [InlineData("! true", null)]
    [InlineData("yes", null)]
    public void TryGetBoolean_CoreSchema(string yaml, bool? expected)
    {
        using var document = YamlDocument.Parse(yaml);

        Assert.Equal(expected is not null, document.Root.TryGetBoolean(out var value));
        Assert.Equal(expected ?? false, value);
    }

    [Theory]
    [InlineData(".inf")]
    [InlineData("+.inf")]
    [InlineData(".Inf")]
    [InlineData("+.Inf")]
    [InlineData(".INF")]
    [InlineData("+.INF")]
    public void TryGetDouble_PositiveInfinity(string text)
    {
        using var document = YamlDocument.Parse(text);

        Assert.True(document.Root.TryGetDouble(out var value));
        Assert.Equal(double.PositiveInfinity, value);
    }

    [Fact]
    public void Node_Positions()
    {
        #region YamlDocument_Positions
        var yaml = "name: café\r\nemoji: 😀 # comment\r\nlist: [a, b]\r\n";
        using var document = YamlDocument.Parse(yaml);
        var list = document.Root["list"];

        // Start and End are UTF-16 positions: they slice the string the document was parsed from
        Assert.Equal("[a, b]", yaml[list.Start.Index..list.End.Index]);
        Assert.Equal(2, list.Start.Line);
        Assert.Equal(6, list.Start.Column);

        // Utf8Offset and Utf8Length are positions in the UTF-8 bytes: "é" and "😀" are more bytes than characters
        Assert.Equal(list.Start.Index + 3, list.Utf8Offset);
        Assert.Equal("[a, b]"u8, list.GetRawUtf8Text());
        #endregion
    }

    [Theory]
    [InlineData("a: x\nb: [é, 😀]\n")]
    [InlineData("\uFEFFa: x\r\nb: [é, 😀]\r")]
    [InlineData("a: x\rb: [é, 😀]")]
    [InlineData("# é\n---\nb: [é, 😀]\n")]
    public void Node_Positions_MatchTheParser(string yaml)
    {
        var expected = new List<string>();
        var parser = Parser.CreateParser(new StringReader(yaml));
        while (parser.MoveNext())
        {
            if (parser.Current is Events.Scalar or Events.SequenceStart or Events.MappingStart)
            {
                expected.Add($"{parser.Current.Start.Index}:{parser.Current.Start.Line}:{parser.Current.Start.Column}");
            }
        }

        using var document = YamlDocument.Parse(yaml);
        var actual = new List<string>();
        AddStarts(document.Root, actual);
        Assert.Equal(expected, actual);

        static void AddStarts(YamlElement node, List<string> starts)
        {
            starts.Add($"{node.Start.Index}:{node.Start.Line}:{node.Start.Column}");
            switch (node.Kind)
            {
                case YamlElementKind.Mapping:
                    foreach (var entry in node.EnumerateMapping())
                    {
                        AddStarts(entry.Key, starts);
                        AddStarts(entry.Value, starts);
                    }

                    break;

                case YamlElementKind.Sequence:
                    foreach (var item in node.EnumerateSequence())
                    {
                        AddStarts(item, starts);
                    }

                    break;
            }
        }
    }

    [Fact]
    public void Node_ValueEquals_ComparesWithUtf16Text()
    {
        using var document = YamlDocument.Parse("café: \"a\\tb\"\nkey: 😀\n");
        var root = document.Root;
        Assert.True(root.TryGetProperty("café".AsSpan(), out var value));
        Assert.True(value.ValueEquals("a\tb".AsSpan()));
        Assert.True(value.ValueEquals("a\tb"));
        Assert.False(value.ValueEquals("a\tbc"));
        Assert.True(root["key"].ValueEquals("😀"));
        Assert.False(root["key"].ValueEquals("\uD83D"));
        Assert.False(root.ValueEquals("key"));
    }

    [Fact]
    public void Parse_MultipleDocuments()
    {
        using var document = YamlDocument.Parse("a\n---\nb\n...\n--- [c]\n");
        Assert.Equal(3, document.DocumentCount);
        Assert.Equal("a", document.GetDocumentRoot(0).GetString());
        Assert.Equal("b", document.GetDocumentRoot(1).GetString());
        Assert.Equal("c", document.GetDocumentRoot(2)[0].GetString());
    }

    [Fact]
    public void Dispose_ThenAccess_Throws()
    {
        var document = YamlDocument.Parse("a: b");
        var root = document.Root;
        document.Dispose();
        Assert.Throws<ObjectDisposedException>(() => root.GetLength());
    }

    [Theory]
    [MemberData(nameof(Utf8YamlReaderTests.ValidYamlTestSuiteCases), MemberType = typeof(Utf8YamlReaderTests))]
    public void YamlTestSuite_ValidCase_MatchesTheReader(string id)
    {
        var utf8 = Encoding.UTF8.GetBytes(YamlTestSuite.Get(id).Yaml);
        var expected = Utf8YamlReaderTests.ReadEvents(utf8).Split('\n').Where(line => !line.StartsWith("+STR", StringComparison.Ordinal) && !line.StartsWith("-STR", StringComparison.Ordinal) && !line.StartsWith("+DOC", StringComparison.Ordinal) && !line.StartsWith("-DOC", StringComparison.Ordinal));
        using var document = YamlDocument.Parse(utf8);
        var actual = new List<string>();
        for (var i = 0; i < document.DocumentCount; i++)
        {
            AddEvents(document.GetDocumentRoot(i), actual);
        }

        Assert.Equal(expected, actual);
    }

    // With normalizeScalarStyles, a scalar is only distinguished by the type its style gives it: an untagged plain scalar
    // may be a null, a boolean or a number, while another scalar is a string, like a plain one that is not a null, a
    // boolean or a number
    private static bool IsTypedPlain(YamlElement node)
        => node.ScalarStyle is ScalarStyle.Plain && node.Tag is null && Meziantou.Framework.Yaml.Serialization.YamlScalar.ResolvesToNonString(node.GetString(), YamlSchemaKind.Core);

    internal static void AddEvents(YamlElement node, List<string> events, bool normalizeScalarStyles = false)
    {
        var properties = (node.Kind is YamlElementKind.Alias || node.Anchor is null ? "" : " &" + node.Anchor) + (node.Tag is null ? "" : " <" + node.Tag + ">");
        switch (node.Kind)
        {
            case YamlElementKind.Alias:
                events.Add("=ALI *" + node.Anchor);
                break;

            case YamlElementKind.Scalar:
                events.Add("=VAL" + properties + " " + (normalizeScalarStyles ? (IsTypedPlain(node) ? ':' : '"') : YamlTestSuite.ScalarIndicator(node.ScalarStyle)) + YamlTestSuite.EscapeEventValue(node.GetString()));
                break;

            case YamlElementKind.Sequence:
                events.Add("+SEQ" + (node.IsFlow ? " []" : "") + properties);
                foreach (var item in node.EnumerateSequence())
                {
                    AddEvents(item, events, normalizeScalarStyles);
                }

                events.Add("-SEQ");
                break;

            default:
                events.Add("+MAP" + (node.IsFlow ? " {}" : "") + properties);
                foreach (var entry in node.EnumerateMapping())
                {
                    AddEvents(entry.Key, events, normalizeScalarStyles);
                    AddEvents(entry.Value, events, normalizeScalarStyles);
                }

                events.Add("-MAP");
                break;
        }
    }
}
