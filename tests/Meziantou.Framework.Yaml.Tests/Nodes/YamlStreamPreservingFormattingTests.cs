using Meziantou.Framework.Yaml.Nodes;

namespace Meziantou.Framework.Yaml.Tests.Nodes;

public sealed class YamlStreamPreservingFormattingTests
{
    [Fact]
    public void ChangedDocumentEnd_IsWritten()
    {
        var stream = YamlStream.Load(new StringReader("key: value\n"));
        stream[0].DocumentEnd = new Meziantou.Framework.Yaml.Events.DocumentEnd(isImplicit: false);
        Assert.Equal("key: value\n...\n", stream.ToStringPreservingFormatting().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void SequenceItemAfterATab_ReplacedByABlockMapping_IsSeparatedByASpace()
    {
        // A block mapping cannot follow a tab after the '-' of the item: the separation is replaced
        var stream = YamlStream.Load(new StringReader("- a # first\n- \t b\n"));
        var sequence = (YamlSequence)stream[0].Contents!;
        sequence[1] = new YamlMapping { { new YamlValue("k"), new YamlValue("v") }, { new YamlValue("l"), new YamlValue("w") } };
        var text = stream.ToStringPreservingFormatting().ReplaceLineEndings("\n");
        Assert.Equal("- a # first\n- k: v\n  l: w\n", text);
        var reloaded = (YamlSequence)YamlStream.Load(new StringReader(text))[0].Contents!;
        Assert.HasCount(2, Assert.IsType<YamlMapping>(reloaded[1]));
    }

    // The empty item starts right after the '-': the space written before the new value moves its lines one column right
    [Theory]
    [InlineData("- \n- x\n", "- k: v\n  l: w\n- x\n")]
    [InlineData("-\n- x\n", "- k: v\n  l: w\n- x\n")]
    [InlineData("- # c\n- x\n", "- k: v\n  l: w # c\n- x\n")]
    public void EmptySequenceItem_ReplacedByABlockMapping_IndentsItsEntriesAfterTheDash(string yaml, string expected)
    {
        var stream = Load(yaml);
        var sequence = (YamlSequence)stream[0].Contents!;
        sequence[0] = new YamlMapping { { new YamlValue("k"), new YamlValue("v") }, { new YamlValue("l"), new YamlValue("w") } };
        var text = stream.ToStringPreservingFormatting();
        Assert.Equal(expected, text);
        var reloaded = (YamlSequence)Load(text)[0].Contents!;
        Assert.HasCount(2, Assert.IsType<YamlMapping>(reloaded[0]));
    }

    // The items are replaced in place: the empty item becomes the compact mapping, whose added entry follows its first one
    [Fact]
    public void EmptySequenceItem_ReplacedByACompactMappingAfterARemovedItem_IndentsItsEntriesAfterTheDash()
    {
        var stream = Load("- |\n x\n- \n- one: t\n");
        var sequence = (YamlSequence)stream[0].Contents!;
        ((YamlMapping)sequence[2]).Add(new YamlValue("added"), new YamlValue("value"));
        sequence.RemoveAt(0);
        sequence.Add(new YamlValue("last"));

        var text = stream.ToStringPreservingFormatting();
        Assert.Equal("- null\n- one: t\n  added: value\n- last\n", text);
        var reloaded = (YamlSequence)Load(text)[0].Contents!;
        Assert.HasCount(2, Assert.IsType<YamlMapping>(reloaded[1]));
    }

    [Fact]
    public void ChangedTagDirectives_AreWritten()
    {
        const string Yaml = "---\nkey:   value # comment\n";
        var stream = YamlStream.Load(new StringReader(Yaml));
        var tags = stream[0].DocumentStart.Tags!;

        // The text is written, then kept until the next change
        Assert.Equal(Yaml, stream.ToStringPreservingFormatting());
        tags.Add(new Meziantou.Framework.Yaml.Tokens.TagDirective("!custom!", "tag:example.com,2026:"));
        Assert.Equal("%TAG !custom! tag:example.com,2026:\n---\nkey: value\n", stream.ToStringPreservingFormatting().ReplaceLineEndings("\n"));

        tags[tags.Count - 1] = new Meziantou.Framework.Yaml.Tokens.TagDirective("!custom!", "tag:example.com,2027:");
        Assert.Equal("%TAG !custom! tag:example.com,2027:\n---\nkey: value\n", stream.ToStringPreservingFormatting().ReplaceLineEndings("\n"));

        // The directives are the ones of the text again
        tags.Remove("!custom!");
        Assert.Equal(Yaml, stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void RemovedTagDirective_IsNotWritten()
    {
        var stream = YamlStream.Load(new StringReader("%TAG !custom! tag:example.com,2026:\n---\nkey: value\n"));
        stream[0].DocumentStart.Tags!.Remove("!custom!");
        Assert.Equal("---\nkey: value\n", stream.ToStringPreservingFormatting().ReplaceLineEndings("\n"));
    }

    private const string Source = """
        # Service definition
        name:   web    # the name
        image: "nginx:1.25"
        ports:
          - 80   # http
          - 443

        env:
          LEVEL: info
          # retries
          RETRIES: 3
        flow: {a: 1, b: [x, y]}
        script: |
          echo one
          echo two
        """;

    [Fact]
    public void ReadmeExample_PreservingFormatting()
    {
        #region YamlStream_PreservingFormatting
        var stream = YamlStream.Load(new StringReader("""
            # Deployment settings
            image: nginx:1.25   # pinned version
            replicas: 2
            env:
              LEVEL: info
            """));

        var root = (YamlMapping)stream[0].Contents!;
        root["image"] = new YamlValue("nginx:1.27");
        ((YamlMapping)root["env"]!).Add(new YamlValue("MODE"), new YamlValue("fast"));

        // The comments and the formatting of the nodes that did not change are kept
        Assert.Equal("""
            # Deployment settings
            image: nginx:1.27   # pinned version
            replicas: 2
            env:
              LEVEL: info
              MODE: fast
            """, stream.ToStringPreservingFormatting());
        #endregion
    }

    [Fact]
    public void Unchanged_IsTheSourceText()
    {
        var stream = Load(Source);
        Assert.Equal(Source, stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void ChangedScalar_ReplacesOnlyItsText()
    {
        var stream = Load(Source);
        var root = Root(stream);
        root["name"] = new YamlValue("api");
        Assert.Equal(Source.Replace("name:   web    # the name", "name:   api    # the name", StringComparison.Ordinal), stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void ChangedNestedScalar_ReplacesOnlyItsText()
    {
        var stream = Load(Source);
        var env = (YamlMapping)Root(stream)["env"]!;
        env["LEVEL"] = new YamlValue("debug");
        Assert.Equal(Source.Replace("LEVEL: info", "LEVEL: debug", StringComparison.Ordinal), stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void AddedEntry_IsWrittenAtTheEndOfTheMapping()
    {
        var stream = Load(Source);
        var env = (YamlMapping)Root(stream)["env"]!;
        env.Add(new YamlValue("MODE"), new YamlValue("fast"));
        Assert.Equal(Source.Replace("  RETRIES: 3\n", "  RETRIES: 3\n  MODE: fast\n", StringComparison.Ordinal), stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void RemovedEntry_RemovesItsLines()
    {
        var stream = Load(Source);
        var env = (YamlMapping)Root(stream)["env"]!;
        env.Remove("LEVEL");
        Assert.Equal(Source.Replace("  LEVEL: info\n", "", StringComparison.Ordinal), stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void AddedAndRemovedItems_KeepTheOtherItems()
    {
        var stream = Load(Source);
        var ports = (YamlSequence)Root(stream)["ports"]!;
        ports.RemoveAt(1);
        ports.Add(new YamlValue("8080"));
        Assert.Equal(Source.Replace("  - 443\n", "  - 8080\n", StringComparison.Ordinal), stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void ChangedFlowCollection_RewritesOnlyTheCollection()
    {
        var stream = Load(Source);
        var flow = (YamlMapping)Root(stream)["flow"]!;
        flow.Add(new YamlValue("c"), new YamlValue("3"));
        var result = stream.ToStringPreservingFormatting();
        Assert.Equal(Source.Replace("flow: {a: 1, b: [x, y]}", "flow: {a: 1, b: [x, y], c: 3}", StringComparison.Ordinal), result);
    }

    [Fact]
    public void ScalarReplacedByMapping_IsWrittenAsABlockMapping()
    {
        var stream = Load(Source);
        Root(stream)["name"] = new YamlMapping { { new YamlValue("first"), new YamlValue("a") }, { new YamlValue("last"), new YamlValue("b") } };
        var result = stream.ToStringPreservingFormatting();
        Assert.Equal(Source.Replace("name:   web    # the name", "name:   \n  first: a\n  last: b    # the name", StringComparison.Ordinal), result);
        AssertSameData(stream, result);
    }

    [Theory]
    [InlineData("? d\n: 23\nk: |+\n  x\n\n ")]
    [InlineData("? d\n: 23\nk: |+\n  x\n\n  \n")]
    [InlineData("? d\n: 23\nk: |+\n\n ")]
    [InlineData("? d\n: 23\nstrip: >-\n\nclip: >\n:keep: |+\n\n ")]
    [InlineData("? d\n: 23\nfoo: |\n   x\n   ")]
    [InlineData("? d\n: 23\nfoo: |\n   x\n   \n  \nb: 2\n")]
    [InlineData("? d\n: 23\nfoo: |+\n   x\n  \n ")]
    [InlineData("? d\n: 23\nfoo: |\n   x\n  # comment\n")]
    [InlineData("? d\n: 23\nkeep: |+\n   # Trail\n  # comments.\n")]
    [InlineData("? d\n: 23\nfoo: |\n   x\n  # comment\n\n   # other\nb: 2\n")]
    public void RewrittenMapping_KeepsTheValueOfABlockScalar(string yaml)
    {
        // The explicit key cannot be edited in place: the mapping is written again, with its block scalar at another
        // indentation. The lines of spaces after it are empty lines of the scalar, and the comments are not its content.
        var stream = Load(yaml);
        Root(stream)["d"] = new YamlValue("changed");
        var result = stream.ToStringPreservingFormatting();

        AssertSameData(stream, result);
    }

    [Theory]
    [InlineData("\uFEFFa:\nb:\n", "\uFEFFa: new\nb: null\n")]
    [InlineData("\uFEFF\uFEFFa:\nb:\n", "\uFEFF\uFEFFa: new\nb: null\n")]
    [InlineData("\uFEFF\uFEFF? x\n: 1\nb: 2\n", "\uFEFF\uFEFFx: new\nb: 2\n")]
    public void RewrittenMapping_AfterByteOrderMarks_IsNotIndented(string yaml, string expected)
    {
        // A byte order mark before the mapping is not indentation: the next entries stay at the start of their line
        var stream = Load(yaml);
        var root = Root(stream);
        root[root.First().Key] = new YamlValue("new");
        var result = stream.ToStringPreservingFormatting();

        Assert.Equal(expected, result);
        AssertSameData(stream, result);
    }

    // An entry whose key is on a line after its '?' starts at the '?', and the column of the entries is the one of the '?'
    [Theory]
    [InlineData("?\n\n ---c- d", "add", "?\n\n ---c- d\nnew: value")]
    [InlineData("?\n  a\n: 1\n", "add", "?\n  a\n: 1\nnew: value\n")]
    [InlineData("? # why ?\n  a\n: 1\n", "add", "? # why ?\n  a\n: 1\nnew: value\n")]
    [InlineData("- ?\n    a\n  : 1\n", "add", "- ?\n    a\n  : 1\n  new: value\n")]
    [InlineData("?\n- a\n: 1\nb: 2\n", "insert", "new: value\n?\n- a\n: 1\nb: 2\n")]
    [InlineData("?\n- a\n: 1\nb: 2\n", "remove", "b: 2\n")]
    [InlineData("?\n- a\n?\n- b\n: 2\n", "remove", "?\n- b\n: 2\n")]
    [InlineData("?\n- a\n: 1\n", "remove", "{}\n")]
    [InlineData("x: q ?\n# ?\ny: 2\n", "remove", "# ?\ny: 2\n")]
    [InlineData("?\n- |+\n  x\n\n?\n- b\n: 2\n", "remove", "?\n- b\n: 2\n")]
    public void ExplicitKeyOnTheNextLine_ChangesTheEntriesAtTheQuestionMark(string yaml, string edit, string expected)
    {
        var stream = Load(yaml);
        var mapping = (YamlMapping)(stream[0].Contents is YamlSequence sequence ? sequence[0] : stream[0].Contents!);
        EditFirstEntry(mapping, edit);
        var result = stream.ToStringPreservingFormatting();

        Assert.Equal(expected, result);
        AssertSameData(stream, result);
    }

    // The '?' of the first entry follows the '-' of the item on its line: the mapping is written again
    [Theory]
    [InlineData("- ?\n    - a\n  : 1\n- z\n", "insert")]
    [InlineData("- ?\n    a\n  : 1\n- z\n", "remove")]
    [InlineData("- ?\n  - a\n  : 1\n  b: 2\n- z\n", "insert")]
    [InlineData("- ?\n  - a\n  : 1\n  b: 2\n- z\n", "remove")]
    public void ExplicitKeyOnTheNextLine_InTheFirstEntryOfAnItem_ReadsAsTheModel(string yaml, string edit)
    {
        var stream = Load(yaml);
        EditFirstEntry((YamlMapping)((YamlSequence)stream[0].Contents!)[0], edit);

        AssertSameData(stream, stream.ToStringPreservingFormatting());
    }

    // The entries between an explicit key and an entry whose key is empty are removed: a '?' keeps the ':' of that entry
    // from being read as the value indicator of the explicit key
    [Theory]
    [InlineData("?\n-\nq: |\n:\n", "q", "?\n-\n?\n:\n")]
    [InlineData("?\n- a\nb: 1\n: v\n", "b", "?\n- a\n?\n: v\n")]
    [InlineData("?\n- a\nb: 1\nc: 2\n: v\n", "b,c", "?\n- a\n?\n: v\n")]
    [InlineData("- ?\n  - a\n  b: 1\n  : v\n", "b", "- ?\n  - a\n  ?\n  : v\n")]
    [InlineData("?\n- a\nb: 1\n:x: v\n", "b", "?\n- a\n:x: v\n")]
    public void ExplicitKey_RemovedEntriesBeforeAnEmptyKey_KeepsTheEmptyKey(string yaml, string removedKeys, string expected)
    {
        var stream = Load(yaml);
        var mapping = (YamlMapping)(stream[0].Contents is YamlSequence sequence ? sequence[0] : stream[0].Contents!);
        foreach (var removedKey in removedKeys.Split(','))
        {
            mapping.Remove(mapping.Keys.First(key => key is YamlValue { Value: var value } && value == removedKey));
        }

        var result = stream.ToStringPreservingFormatting();

        Assert.Equal(expected, result);
        AssertSameData(stream, result);
    }

    // The entry has no ':' after which the value can be written: the mapping is written again
    [Theory]
    [InlineData("? a\n", "a: changed\n")]
    [InlineData("?\n a\nb: 1\n", "a: changed\nb: 1\n")]
    [InlineData("{a, b: 1}\n", "{a: changed, b: 1}\n")]
    public void MissingValue_ChangedValue_WritesTheMappingAgain(string yaml, string expected)
    {
        var stream = Load(yaml);
        ((YamlValue)Root(stream)["a"]!).Value = "changed";
        var result = stream.ToStringPreservingFormatting();

        Assert.Equal(expected, result);
        AssertSameData(stream, result);
    }

    private static void EditFirstEntry(YamlMapping mapping, string edit)
    {
        switch (edit)
        {
            case "add":
                mapping.Add(new YamlValue("new"), new YamlValue("value"));
                break;
            case "insert":
                mapping.Insert(0, new KeyValuePair<YamlNode, YamlNode?>(new YamlValue("new"), new YamlValue("value")));
                break;
            case "remove":
                mapping.Remove(mapping.First().Key);
                break;
        }
    }

    [Fact]
    public void RewrittenNode_UsesTheTagDirectivesOfTheDocument()
    {
        var stream = Load("%TAG !e! tag.com,2000:app/\n---\na: !e!foo x  # first\nb: !e!bar [1, 2]\nc: 3\n");
        var root = Root(stream);
        ((YamlSequence)root["b"]!).Add(new YamlValue("3"));
        var result = stream.ToStringPreservingFormatting();

        Assert.Equal("%TAG !e! tag.com,2000:app/\n---\na: !e!foo x  # first\nb: !e!bar [1, 2, 3]\nc: 3\n", result);
        AssertSameData(stream, result);
    }

    [Fact]
    public void TagThatNeedsANewDirective_WritesTheStreamAgain()
    {
        // A tag that is not a URI is written with a directive, which the document does not declare
        var stream = Load("a: 1  # first\n");
        Root(stream)["a"] = new YamlValue("2") { Tag = "other.org,2000:baz" };
        var result = stream.ToStringPreservingFormatting().ReplaceLineEndings("\n");

        Assert.Equal("%TAG !t! other.org,2000:\n---\na: !t!baz 2\n", result);
        AssertSameData(stream, result);
    }

    [Fact]
    public void ChangedAliasCopy_ReplacesTheAlias()
    {
        var yaml = "base: &b {x: 1}\ncopy: *b\nother: *b\n";
        var stream = Load(yaml);
        var copy = (YamlMapping)Root(stream)["copy"]!;
        copy["x"] = new YamlValue("2");
        var result = stream.ToStringPreservingFormatting();
        Assert.Equal("base: &b {x: 1}\ncopy: {x: 2}\nother: *b\n", result);
    }

    [Fact]
    public void AddedAnchorBeforeAnAlias_ExpandsTheAlias()
    {
        var stream = Load("first: &x one\nalias: *x   # comment\nother: *x\nend:  1\n");
        Root(stream).Insert(1, new(new YamlValue("inserted"), new YamlValue("two") { Anchor = "x" }));
        AssertPreserved("first: &x one\ninserted: &x two\nalias: one   # comment\nother: one\nend:  1\n", stream);
    }

    [Fact]
    public void AddedAnchorAfterAnAlias_KeepsTheAlias()
    {
        var stream = Load("first: &x one\nalias:   *x\nend: 1\n");
        Root(stream).Insert(2, new(new YamlValue("inserted"), new YamlValue("two") { Anchor = "x" }));
        AssertPreserved("first: &x one\nalias:   *x\ninserted: &x two\nend: 1\n", stream);
    }

    [Fact]
    public void AddedAnchorInANestedCollection_ExpandsTheAlias()
    {
        var stream = Load("first: &x {a:  1}\nalias:   *x\n");
        Root(stream).Insert(1, new(new YamlValue("inserted"), new YamlSequence { new YamlMapping { { new YamlValue("k"), new YamlValue("two") { Anchor = "x" } } } }));
        AssertPreserved("first: &x {a:  1}\ninserted:\n  - k: &x two\nalias:   {a: 1}\n", stream);
    }

    [Fact]
    public void AddedAnchorInAKey_ExpandsTheAlias()
    {
        var stream = Load("first: &x one\nalias:   *x\n");
        Root(stream).Insert(1, new(new YamlValue("inserted") { Anchor = "x" }, new YamlValue("two")));
        AssertPreserved("first: &x one\n&x inserted: two\nalias:   one\n", stream);
    }

    [Fact]
    public void ChangedAnchorOfAnotherNode_ExpandsTheAlias()
    {
        var stream = Load("first: &x one\nsecond:   two\nalias:   *x\n");
        Root(stream)["second"]!.Anchor = "x";
        AssertPreserved("first: &x one\nsecond:   &x two\nalias:   one\n", stream);
    }

    [Fact]
    public void ReplacedValueWithTheSameAnchor_ExpandsTheAlias()
    {
        var stream = Load("first: &x one\nsecond:   two\nalias:   *x\n");
        Root(stream)["second"] = new YamlValue("new") { Anchor = "x" };
        AssertPreserved("first: &x one\nsecond:   &x new\nalias:   one\n", stream);
    }

    [Fact]
    public void RemovedRedefinition_ExpandsTheAliasOfTheRemovedNode()
    {
        var stream = Load("first: &x one\nsecond: &x two\nalias:   *x\n");
        Root(stream).Remove("second");
        AssertPreserved("first: &x one\nalias:   two\n", stream);
    }

    [Fact]
    public void MovedAnchoredNode_ExpandsTheAliasBeforeIt()
    {
        var stream = Load("first: &x one\nalias:   *x\nend: 1\n");
        var root = Root(stream);
        var first = root["first"];
        root.Remove("first");
        root.Add(new YamlValue("moved"), first);
        AssertPreserved("alias:   one\nend: 1\nmoved: &x one\n", stream);
    }

    [Fact]
    public void AnchoredNodeMovedBeforeItsAlias_KeepsTheAlias()
    {
        var stream = Load("a:   0\nfirst: &x one\nalias:   *x\n");
        var root = Root(stream);
        var first = root["first"];
        root.Remove("first");
        root.Insert(0, new(new YamlValue("moved"), first));
        AssertPreserved("moved: &x one\na:   0\nalias:   *x\n", stream);
    }

    [Fact]
    public void ExpandedAliasWithANestedAnchor_ExpandsTheAliasesOfThisAnchor()
    {
        var stream = Load("base: &b {k: &n 1}\ncopy: *b\nalias:   *n\n");
        ((YamlMapping)Root(stream)["copy"]!)["added"] = new YamlValue("2");
        AssertPreserved("base: &b {k: &n 1}\ncopy: {k: &n 1, added: 2}\nalias:   1\n", stream);
    }

    [Fact]
    public void AnchorOfAnotherDocument_DoesNotChangeTheAlias()
    {
        var stream = Load("first: &x one\n---\nfirst: &x two\nalias:   *x\n");
        Root(stream).Add(new YamlValue("added"), new YamlValue("three") { Anchor = "x" });
        AssertPreserved("first: &x one\nadded: &x three\n---\nfirst: &x two\nalias:   *x\n", stream);
    }

    [Fact]
    public void AddedAnchorInACollectionThatIsWrittenAgain_ExpandsTheAlias()
    {
        var stream = Load("flow: {a: &x one,   b: *x}\nalias:   *x\n");
        ((YamlMapping)Root(stream)["flow"]!).Add(new YamlValue("c"), new YamlValue("two") { Anchor = "x" });
        AssertPreserved("flow: {a: &x one, b: one, c: &x two}\nalias:   one\n", stream);
    }

    [Fact]
    public void RemovedEntryWhoseAliasIsOnTheNextLine_RemovesTheAlias()
    {
        var stream = Load("first: &x one\nremoved:\n  *x\nend:   1\n");
        Root(stream).Remove("removed");
        AssertPreserved("first: &x one\nend:   1\n", stream);
    }

    [Fact]
    public void DeepCommentAfterAReplacedEmptyValue_IsNotPartOfTheBlockScalar()
    {
        var stream = Load("key:    # Comment\n        # deep\n");
        Root(stream)["key"] = new YamlMapping { { new YamlValue("last"), new YamlValue("new\n\n") { Style = Meziantou.Framework.Yaml.ScalarStyle.Literal } } };
        AssertPreserved("key:    # Comment\n  last: |+\n    new\n\n# deep\n", stream);
    }

    [Fact]
    public void CommentAfterAnEntryRemovedAfterAnEmptyBlockScalar_IsNotPartOfTheBlockScalar()
    {
        var stream = Load("? \n- |\ny: |\n    By four\n   # comment\n");
        Root(stream).Remove("y");
        AssertPreserved("? \n- |\n# comment\n", stream);
    }

    private static void AssertPreserved(string expected, YamlStream stream)
    {
        var text = stream.ToStringPreservingFormatting().ReplaceLineEndings("\n");
        Assert.Equal(expected, text);

        // WriteTo writes the copies of the aliases, so the aliases of the text are compared by their values
        AssertSameData(stream, ToYaml(Load(text)));
    }

    [Theory]
    [MemberData(nameof(Utf8YamlReaderTests.ValidYamlTestSuiteCases), MemberType = typeof(Utf8YamlReaderTests))]
    public void YamlTestSuite_Unchanged_IsTheSourceText(string id)
    {
        var yaml = YamlTestSuite.Get(id).Yaml;
        var stream = Load(yaml);
        Assert.Equal(yaml, stream.ToStringPreservingFormatting());
    }

    [Theory]
    [MemberData(nameof(Utf8YamlReaderTests.ValidYamlTestSuiteCases), MemberType = typeof(Utf8YamlReaderTests))]
    public void YamlTestSuite_ChangedScalars_KeepTheOtherNodes(string id)
    {
        var yaml = YamlTestSuite.Get(id).Yaml;
        var stream = Load(yaml);
        var changed = false;
        foreach (var document in stream)
        {
            changed |= ChangeEveryOtherScalar(document.Contents, document, null);
        }

        if (!changed)
            return;

        AssertSameData(stream, stream.ToStringPreservingFormatting());
    }

    private static bool ChangeEveryOtherScalar(YamlNode? node, object parent, object? key)
    {
        switch (node)
        {
            case YamlValue value when value.Scalar.Value.Length > 0 && value.Tag is null:
                var replacement = new YamlValue("changed " + value.Scalar.Value);
                switch (parent)
                {
                    case YamlMapping mapping:
                        mapping[(YamlNode)key!] = replacement;
                        break;
                    case YamlSequence sequence:
                        sequence[(int)key!] = replacement;
                        break;
                    case YamlStreamDocument document:
                        document.Contents = replacement;
                        break;
                }

                return true;

            case YamlMapping mapping:
                var changed = false;
                foreach (var entry in mapping.ToList())
                {
                    changed |= ChangeEveryOtherScalar(entry.Value, mapping, entry.Key);
                }

                return changed;

            case YamlSequence sequence:
                var changedItem = false;
                for (var i = 0; i < sequence.Count; i += 2)
                {
                    changedItem |= ChangeEveryOtherScalar(sequence[i], sequence, i);
                }

                return changedItem;

            default:
                return false;
        }
    }

    // The written text loads to the same data as the changed stream
    private static void AssertSameData(YamlStream stream, string written)
    {
        var expected = YamlTestSuite.ReadRepresentation(ToYaml(stream));
        string actual;
        try
        {
            actual = YamlTestSuite.ReadRepresentation(written);
        }
        catch (YamlException ex)
        {
            throw new InvalidOperationException("The written YAML is invalid: " + ex.Message + "\n" + written, ex);
        }

        if (expected != actual)
        {
            Assert.Fail("The written YAML has different data:\n" + written + "\n--- expected\n" + expected + "\n--- actual\n" + actual);
        }
    }

    private static string ToYaml(YamlStream stream)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        stream.WriteTo(writer);
        return writer.ToString();
    }

    public static TheoryData<string, string, string> AdjacentEdits()
    {
        var result = new TheoryData<string, string, string>();
        foreach (var nested in (string[])["mapping", "sequence"])
        {
            foreach (var nestedEdit in (string[])["none", "add", "remove", "replace"])
            {
                foreach (var parentEdit in (string[])["none", "add", "remove next", "replace next", "add before next", "remove nested"])
                {
                    result.Add(nested, nestedEdit, parentEdit);
                }
            }
        }

        return result;
    }

    // The edits of a nested collection and the ones of its parent can start at the same position, such as an entry added
    // at the end of a nested mapping and the removal of the next entry of the parent: they are applied in the order of
    // the text, and the result reads as the model
    [Theory]
    [MemberData(nameof(AdjacentEdits))]
    public void ToStringPreservingFormatting_NestedAndParentEdits_ReadAsTheModel(string nested, string nestedEdit, string parentEdit)
    {
        var stream = Load("""
            # header
            name: web
            env:
              LEVEL: info
              # retries
              RETRIES: 3
            ports:
              - 80
              - 443
            flow: {a: 1, b: [x, y]}
            last: end
            """);
        var root = Root(stream);
        var nestedKey = nested is "mapping" ? "env" : "ports";
        var nextKey = nested is "mapping" ? "ports" : "flow";
        switch ((nested, nestedEdit))
        {
            case ("mapping", "add"):
                ((YamlMapping)root["env"]!).Add(new YamlValue("MODE"), new YamlValue("fast"));
                break;
            case ("mapping", "remove"):
                ((YamlMapping)root["env"]!).Remove("RETRIES");
                break;
            case ("mapping", "replace"):
                ((YamlMapping)root["env"]!)["RETRIES"] = new YamlValue("5");
                break;
            case ("sequence", "add"):
                ((YamlSequence)root["ports"]!).Add(new YamlValue("8080"));
                break;
            case ("sequence", "remove"):
                ((YamlSequence)root["ports"]!).RemoveAt(1);
                break;
            case ("sequence", "replace"):
                ((YamlSequence)root["ports"]!)[1] = new YamlValue("8443");
                break;
        }

        switch (parentEdit)
        {
            case "add":
                root.Add(new YamlValue("added"), new YamlValue("value"));
                break;
            case "remove next":
                root.Remove(nextKey);
                break;
            case "replace next":
                root[nextKey] = new YamlValue("replaced");
                break;
            case "add before next":
                var entries = root.ToList();
                var index = entries.FindIndex(entry => entry.Key is YamlValue { Value: var key } && key == nextKey);
                root.Insert(index, new KeyValuePair<YamlNode, YamlNode?>(new YamlValue("inserted"), new YamlValue("value")));
                break;
            case "remove nested":
                root.Remove(nestedKey);
                break;
        }

        var text = stream.ToStringPreservingFormatting();
        Assert.StartsWith("# header\n", text, StringComparison.Ordinal);
        Assert.Equal(stream.ToString(), Load(text).ToString());
    }

    public static TheoryData<string> ValidYamlTestSuiteIds() => YamlTestSuite.Ids(testCase => !testCase.Error);

    // A stream that did not change is its text, which it returns without writing it again
    [Theory]
    [MemberData(nameof(ValidYamlTestSuiteIds))]
    public void YamlTestSuite_UnchangedStream_IsItsText(string id)
    {
        var yaml = YamlTestSuite.Get(id).Yaml;
        foreach (var variant in (string[])[yaml, yaml.Replace("\n", "\r\n", StringComparison.Ordinal)])
        {
            YamlStream stream;
            try
            {
                stream = Load(variant);
            }
            catch (YamlException)
            {
                // A case the model does not load, such as one with an alias to an anchor that it does not support
                continue;
            }

            Assert.Equal(variant, stream.ToStringPreservingFormatting());
            Assert.Equal(variant, YamlSourceEditor.Render(stream));
        }
    }

    // A block scalar that keeps its last line breaks ends at the start of the next line
    [Theory]
    [InlineData("- |+\n...", "- |+\n- new\n...")]
    [InlineData("- |+\n  a\n\n...\n", "- |+\n  a\n\n- new\n...\n")]
    [InlineData("- |+\r\n...\r\n", "- |+\r\n- new\r\n...\r\n")]
    [InlineData("- |+\n---\nb\n", "- |+\n- new\n---\nb\n")]
    [InlineData("- |+\n  a\n", "- |+\n  a\n- new\n")]
    [InlineData("- |+\n  a", "- |+\n  a\n- new")]
    [InlineData("- - |+\n    a\n...\n", "- - |+\n    a\n- new\n...\n")]
    public void ToStringPreservingFormatting_ItemAddedAfterKeptBlockScalar(string yaml, string expected)
    {
        var stream = Load(yaml);
        ((YamlSequence)stream[0].Contents!).Add(new YamlValue("new"));

        Assert.Equal(expected, stream.ToStringPreservingFormatting());
    }

    [Theory]
    [InlineData("k: |+\n...", "k: |+\nnew: value\n...")]
    [InlineData("k: |+\n  a\n\n...\n", "k: |+\n  a\n\nnew: value\n...\n")]
    [InlineData("k: |+\n---\nb\n", "k: |+\nnew: value\n---\nb\n")]
    public void ToStringPreservingFormatting_EntryAddedAfterKeptBlockScalar(string yaml, string expected)
    {
        var stream = Load(yaml);
        Root(stream).Add(new YamlValue("new"), new YamlValue("value"));

        Assert.Equal(expected, stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void ToStringPreservingFormatting_NestedItemAddedAfterKeptBlockScalar()
    {
        var stream = Load("k:\n- |+\n  a\n\nz: 1\n");
        ((YamlSequence)Root(stream)["k"]!).Add(new YamlValue("new"));

        Assert.Equal("k:\n- |+\n  a\n\n- new\nz: 1\n", stream.ToStringPreservingFormatting());
    }

    [Theory]
    [InlineData("- |+\n  a\n\n- b\n- c\n", 0, "- b\n- c\n")]
    [InlineData("- b\n- |+\n  a\n\n...\n", 1, "- b\n...\n")]
    [InlineData("- b\n- |+\n---\nc\n", 1, "- b\n---\nc\n")]
    public void ToStringPreservingFormatting_KeptBlockScalarItemRemoved(string yaml, int index, string expected)
    {
        var stream = Load(yaml);
        ((YamlSequence)stream[0].Contents!).RemoveAt(index);

        Assert.Equal(expected, stream.ToStringPreservingFormatting());
    }

    [Theory]
    [InlineData("k: |+\n  a\n\nb: 1\nc: 2\n", "b: 1\nc: 2\n")]
    [InlineData("b: 1\nk: |+\n  a\n\n...\n", "b: 1\n...\n")]
    public void ToStringPreservingFormatting_KeptBlockScalarEntryRemoved(string yaml, string expected)
    {
        var stream = Load(yaml);
        Root(stream).Remove("k");

        Assert.Equal(expected, stream.ToStringPreservingFormatting());
    }

    [Theory]
    [InlineData("- |\n  a\n- x\n  # c\n", "- |\n  a\n# c\n")]
    [InlineData("- |\n  a\n- x\n\n- z\n", "- |\n  a\n\n- z\n")]
    [InlineData("- |+\n  a\n- x\n\n- z\n", "- |+\n  a\n- z\n")]
    [InlineData("- |+\n  a\n- x\n\n  # c\n\n- z\n", "- |+\n  a\n# c\n\n- z\n")]
    [InlineData("- |+\r\n  a\r\n- x\r\n\r\n- z\r\n", "- |+\r\n  a\r\n- z\r\n")]
    [InlineData("- |+\r  a\r- x\r\r- z\r", "- |+\r  a\r- z\r")]
    [InlineData("- a\n- x\n\n- z\n", "- a\n\n- z\n")]
    public void ToStringPreservingFormatting_ItemRemovedAfterBlockScalar(string yaml, string expected)
    {
        var stream = Load(yaml);
        ((YamlSequence)stream[0].Contents!).RemoveAt(1);

        Assert.Equal(expected, stream.ToStringPreservingFormatting());
    }

    [Theory]
    [InlineData("k: |\n  a\nx: 1\n  # c\n", "k: |\n  a\n# c\n")]
    [InlineData("k: |+\n  a\nx: 1\n\nz: 1\n", "k: |+\n  a\nz: 1\n")]
    [InlineData("k:\n  - |+\n    a\nx: 1\n\nz: 1\n", "k:\n  - |+\n    a\nz: 1\n")]
    [InlineData("k: |+\r\n  a\r\nx: 1\r\n\r\nz: 1\r\n", "k: |+\r\n  a\r\nz: 1\r\n")]
    [InlineData("k: |+\r  a\rx: 1\r\rz: 1\r", "k: |+\r  a\rz: 1\r")]
    public void ToStringPreservingFormatting_EntryRemovedAfterBlockScalar(string yaml, string expected)
    {
        var stream = Load(yaml);
        Root(stream).Remove("x");

        Assert.Equal(expected, stream.ToStringPreservingFormatting());
    }

    [Theory]
    [InlineData("- |+\n- x", "- |+\n- new\n- n2")]
    [InlineData("- |+\r\n- x", "- |+\r\n- new\r\n- n2")]
    public void ToStringPreservingFormatting_LastItemReplacedByTwoItemsWithoutLastLineBreak(string yaml, string expected)
    {
        var stream = Load(yaml);
        var sequence = (YamlSequence)stream[0].Contents!;
        sequence.RemoveAt(1);
        sequence.Add(new YamlValue("new"));
        sequence.Add(new YamlValue("n2"));

        Assert.Equal(expected, stream.ToStringPreservingFormatting());
    }

    [Fact]
    public void ToStringPreservingFormatting_LastEntryReplacedByTwoEntriesWithoutLastLineBreak()
    {
        var stream = Load("k: |+\nx: 1");
        var root = Root(stream);
        root.Remove("x");
        root.Add(new YamlValue("y"), new YamlValue("2"));
        root.Add(new YamlValue("z"), new YamlValue("3"));

        Assert.Equal("k: |+\ny: 2\nz: 3", stream.ToStringPreservingFormatting());
    }

    [Theory]
    [InlineData("\n# c\n")]
    [InlineData("  a\nb\n")]
    [InlineData("a\n\n")]
    public void ToStringPreservingFormatting_BlockScalarReplacingAnItem_KeepsItsValue(string text)
    {
        foreach (var yaml in new[] { "- x", "- x\n", "- x\n\n- z\n", "- x\r\n\r\n- z\r\n" })
        {
            var stream = Load(yaml);
            ((YamlSequence)stream[0].Contents!)[0] = new YamlValue(text) { Style = ScalarStyle.Literal };

            var reloaded = (YamlSequence)Load(stream.ToStringPreservingFormatting())[0].Contents!;
            Assert.Equal(text, ((YamlValue)reloaded[0]).Value);
        }
    }

    [Fact]
    public void ToStringPreservingFormatting_KeptBlockScalarAddedWithoutLastLineBreak_KeepsItsValue()
    {
        var stream = Load("- x");
        ((YamlSequence)stream[0].Contents!).Add(new YamlValue("a\n\n") { Style = ScalarStyle.Literal });

        Assert.Equal("- x\n- |+\n    a\n\n", stream.ToStringPreservingFormatting());
    }

    [Theory]
    [InlineData("k: x # c\nz: 1\n", "a\nb\n", "k: | # c\n     a\n     b\nz: 1\n")]
    [InlineData("k: x # c", "a\n", "k: | # c\n     a")]
    [InlineData("k: x # c", "a\n\n", "k: |+ # c\n     a\n\n")]
    [InlineData("k: x # c\n\nz: 1\n", "a\n\n", "k: |+ # c\n     a\n\nz: 1\n")]
    [InlineData("k: # c\nz: 1\n", "a\n", "k: | # c\n    a\nz: 1\n")]
    [InlineData("k: x # c\r\nz: 1\r\n", "a\n", "k: | # c\r\n     a\r\nz: 1\r\n")]
    public void ToStringPreservingFormatting_BlockScalarReplacesAValueBeforeAComment(string yaml, string text, string expected)
    {
        var stream = Load(yaml);
        Root(stream)["k"] = new YamlValue(text) { Style = ScalarStyle.Literal };

        var written = stream.ToStringPreservingFormatting();
        Assert.Equal(text, ((YamlValue)Root(Load(written))["k"]!).Value);
        Assert.Equal(expected, written);
    }

    // A tab cannot indent the first comment after a block scalar
    [Theory]
    [InlineData("k: x\n\t# c\n", "k: |\n     a\n     b\n# c\n")]
    [InlineData("k:\n x\r\t# c\n", "k:\n |\n   a\n   b\r# c\n")]
    [InlineData("k: x\n \t # c\nz: 1\n", "k: |\n     a\n     b\n# c\nz: 1\n")]
    [InlineData("k:\n  x\n  \t# c\n", "k:\n  |\n    a\n    b\n  # c\n")]
    public void ToStringPreservingFormatting_BlockScalarReplacesAValueBeforeACommentIndentedWithATab(string yaml, string expected)
    {
        var stream = Load(yaml);
        Root(stream)["k"] = new YamlValue("a\nb\n") { Style = ScalarStyle.Literal };

        var written = stream.ToStringPreservingFormatting();
        Assert.Equal("a\nb\n", ((YamlValue)Root(Load(written))["k"]!).Value);
        Assert.Equal(expected, written);
    }

    [Theory]
    [InlineData("k: x # c\nz: 1\n", false)]
    [InlineData("k: x # c", false)]
    [InlineData("- x # c\n", true)]
    [InlineData("- x # c\n\n- z\n", true)]
    public void ToStringPreservingFormatting_CollectionEndingWithABlockScalarReplacesAValueBeforeAComment(string yaml, bool isSequence)
    {
        foreach (var text in new[] { "a\n", "a\n\n", "a" })
        {
            var stream = Load(yaml);
            var value = new YamlMapping
            {
                { new YamlValue("first"), new YamlValue("1") },
                { new YamlValue("last"), new YamlValue(text) { Style = ScalarStyle.Literal } },
            };
            if (isSequence)
            {
                ((YamlSequence)stream[0].Contents!)[0] = value;
            }
            else
            {
                Root(stream)["k"] = value;
            }

            var written = stream.ToStringPreservingFormatting();
            var contents = Load(written)[0].Contents!;
            var reloaded = (YamlMapping)(isSequence ? ((YamlSequence)contents)[0] : ((YamlMapping)contents)["k"]!);
            Assert.Equal(text, ((YamlValue)reloaded["last"]!).Value);
            Assert.Contains("# c", written);
        }
    }

    // The copy of an anchored node is written as a block when its parent is written again, instead of the alias of the text
    [Theory]
    [InlineData("a: &x\n  b: c\nd: *x")]
    [InlineData("a: &x\n  b: c\nd: *x\n")]
    public void ToStringPreservingFormatting_AliasCopyThatEndsWithAKeptBlockScalar_KeepsItsLastLineBreaks(string source)
    {
        var stream = Load(source);
        var root = Root(stream);
        ((YamlMapping)root["d"]!)["b"] = new YamlValue("new\nvalue\n\n") { Style = ScalarStyle.Folded };
        root.Anchor = "root";

        var written = stream.ToStringPreservingFormatting();
        var copy = (YamlMapping)Root(Load(written))["d"]!;
        Assert.Equal("new\nvalue\n\n", ((YamlValue)copy["b"]!).Value);
    }

    // The text written again is reused until a node of a model changes, in any thread: every change gives the text of the change
    [Fact]
    public void ToStringPreservingFormatting_AfterEachChange_WritesTheChange()
    {
        var stream = Load(Source);
        Assert.Equal(Source, stream.ToStringPreservingFormatting());

        var root = Root(stream);
        var added = new YamlValue("first");
        var changes = new (string Name, Action Change)[]
        {
            ("value", () => ((YamlValue)root["name"]!).Value = "api"),
            ("anchor", () => ((YamlValue)root["image"]!).Anchor = "img"),
            ("style", () => ((YamlValue)root["image"]!).Style = ScalarStyle.SingleQuoted),
            ("indexer", () => root["name"] = new YamlValue("worker")),
            ("added entry", () => ((YamlMapping)root["env"]!).Add(new YamlValue("MODE"), added)),
            ("node that was not loaded", () => added.Value = "second"),
            ("removed entry", () => root.Remove("flow")),
            ("sequence", () => ((YamlSequence)root["ports"]!).Add(new YamlValue("8080"))),
            ("container style", () => ((YamlMapping)root["env"]!).Style = YamlStyle.Flow),
            ("document", () => stream.Add(new YamlStreamDocument { Contents = new YamlValue("next") })),
        };

        foreach (var (name, change) in changes)
        {
            var before = stream.ToStringPreservingFormatting();
            change();
            var after = stream.ToStringPreservingFormatting();
            Assert.NotEqual(before, after);
            Assert.Equal(YamlSourceEditor.Render(stream), after);
            Assert.Equal(after, stream.ToStringPreservingFormatting(), $"The text after the change of the {name} changed");
        }
    }

    private static YamlStream Load(string yaml) => YamlStream.Load(new StringReader(yaml), new YamlSerializerOptions { MaxAliasExpansionNodeCount = 100_000 });

    private static YamlMapping Root(YamlStream stream) => (YamlMapping)stream[0].Contents!;
}
