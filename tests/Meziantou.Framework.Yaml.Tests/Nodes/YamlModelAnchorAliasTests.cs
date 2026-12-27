using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests;
public sealed class YamlModelAnchorAliasTests
{
    [Fact]
    public void Load_AliasToAnAnchorOfAnotherDocument_Throws()
    {
        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader("&a first\n---\n*a\n")));
        Assert.Contains("unknown anchor", exception.Message);

        var stream = YamlStream.Load(new StringReader("- &a first\n- *a\n---\n- &a second\n- *a\n"));
        Assert.Equal("first", ((YamlValue)((YamlSequence)stream[0].Contents!)[1]).Value);
        Assert.Equal("second", ((YamlValue)((YamlSequence)stream[1].Contents!)[1]).Value);
    }

    [Fact]
    public void Load_AliasExpansionBudget_SpansTheDocuments()
    {
        const string Document = "- &a [1, 2, 3]\n- *a\n";
        var options = new YamlSerializerOptions { MaxAliasExpansionNodeCount = 6 };

        Assert.Single(YamlStream.Load(new StringReader(Document), options));
        Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(Document + "---\n" + Document), options));
    }

    [Theory]
    [InlineData("outer: &x [ &x inner ]\nafter: *x\n", "inner")]
    [InlineData("outer: &x { key: &x inner }\nafter: *x\n", "inner")]
    [InlineData("outer: &x { &x key: value }\nafter: *x\n", "key")]
    [InlineData("outer: &x [ [ &x inner ], *x ]\nafter: *x\n", "inner")]
    [InlineData("outer: &x [ inner ]\nafter: &x second\nlast: *x\n", "second")]
    public void NestedAnchorRedefinition_ReplacesTheEnclosingAnchor(string yaml, string expected)
    {
        var root = (YamlMapping)YamlStream.Load(new StringReader(yaml))[0].Contents!;
        Assert.Equal(expected, ((YamlValue)root.Last().Value!).Value);

        var node = (YamlMapping)YamlSerializer.Deserialize<YamlNode>(yaml)!;
        Assert.Equal(expected, ((YamlValue)node.Last().Value!).Value);

        using var document = YamlDocument.Parse(yaml);
        Assert.Equal(expected, document.Root.EnumerateMapping().Last().Value.ResolveAlias().GetString());
    }

    [Theory]
    [InlineData("&a [*a]")]
    [InlineData("&a { key: *a }")]
    [InlineData("&a { key: [ *a ] }")]
    [InlineData("- &a first\n- &a [*a]\n")]
    public void RecursiveAlias_IsReported(string yaml)
    {
        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(yaml)));
        Assert.Contains("refers to a node that contains it", exception.Message);

        exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<YamlNode>(yaml));
        Assert.Contains("refers to a node that contains it", exception.Message);
    }

    [Fact]
    public void Load_ShouldResolveAnchorAlias_ByMaterializingACopy()
    {
        var yaml = """
field1: &data ABCD
field2: *data
""";

        var stream = YamlStream.Load(new StringReader(yaml));
        Assert.Single(stream);

        var mapping = (YamlMapping)stream[0].Contents!;

        var field1 = (YamlValue)mapping["field1"]!;
        var field2 = (YamlValue)mapping["field2"]!;

        Assert.Equal("data", field1.Anchor);
        Assert.Equal("ABCD", field1.Value);

        // The model API doesn't preserve aliases as a distinct node type: we materialize a copy.
        Assert.Null(field2.Anchor);
        Assert.Equal("ABCD", field2.Value);
    }

    /// <summary>
    /// Nesting anchors so that each level references the previous one several times makes the node count grow as
    /// fan^levels while the document grows linearly. Before the expansion budget, the 397-byte payload below
    /// allocated about 3.9 GB and the 492-byte one exhausted memory.
    /// </summary>
    private static string CreateAliasBomb(int levels, int fan = 9)
    {
        var builder = new StringBuilder();
        builder.Append("a0: &a0 \"xxxxxxxx\"\n");
        for (var i = 1; i <= levels; i++)
        {
            builder.Append(FormattableString.Invariant($"a{i}: &a{i} ["));
            for (var j = 0; j < fan; j++)
            {
                if (j > 0)
                {
                    builder.Append(',');
                }

                builder.Append(FormattableString.Invariant($"*a{i - 1}"));
            }

            builder.Append("]\n");
        }

        builder.Append(FormattableString.Invariant($"root: *a{levels}\n"));
        return builder.ToString();
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    public void Load_AliasBomb_IsRejectedInsteadOfExhaustingMemory(int levels)
    {
        var yaml = CreateAliasBomb(levels);

        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(yaml)));

        Assert.Contains("alias expansion", exception.Message);
    }

    [Fact]
    public void Deserialize_YamlElement_AliasBomb_IsRejectedInsteadOfExhaustingMemory()
    {
        // The converter path builds the same model and had the same defect.
        var yaml = CreateAliasBomb(10);

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<YamlNode>(yaml));

        Assert.Contains("alias expansion", exception.Message);
    }

    [Fact]
    public void Deserialize_AliasExpansionBudget_SpansTheNodesOfTheDocument()
    {
        // Each alias creates 4 nodes
        const string Yaml = "k0: [&a [1, 2, 3], *a]\nk1: [&a [1, 2, 3], *a]\nk2: [&a [1, 2, 3], *a]\n";

        var value = YamlSerializer.Deserialize<Dictionary<string, YamlNode>>(Yaml, new YamlSerializerOptions { MaxAliasExpansionNodeCount = 12 });
        Assert.HasCount(3, value!);

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Dictionary<string, YamlNode>>(Yaml, new YamlSerializerOptions { MaxAliasExpansionNodeCount = 11 }));
        Assert.Contains("alias expansion", exception.Message);
    }

    [Fact]
    public void Deserialize_AliasExpansionBudget_SpansTheBufferedNodes()
    {
        const string Yaml = "- { Value: [&a [1, 2, 3], *a], $type: item }\n- { Value: [&a [1, 2, 3], *a], $type: item }\n";

        var value = YamlSerializer.Deserialize<List<NodeHolder>>(Yaml, new YamlSerializerOptions { MaxAliasExpansionNodeCount = 8 });
        Assert.HasCount(2, value!);
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<List<NodeHolder>>(Yaml, new YamlSerializerOptions { MaxAliasExpansionNodeCount = 7 }));
    }

    [YamlPolymorphic]
    [YamlDerivedType(typeof(NodeHolderItem), "item")]
    private abstract class NodeHolder
    {
        public YamlNode? Value { get; set; }
    }

    private sealed class NodeHolderItem : NodeHolder;

    // The collections that contain the value read as a node count too
    [Theory]
    [InlineData(YamlReferenceHandling.None)]
    [InlineData(YamlReferenceHandling.Preserve)]
    public void Deserialize_NestedNode_AliasExpansionIsLimitedByMaxDepth(YamlReferenceHandling referenceHandling)
    {
        const string Yaml = "first: [[x]]\nroot: [&a [x], [*a]]\n";
        const string YamlInList = "- first: [[x]]\n  root: [&a [x], [*a]]\n";
        var options = new YamlSerializerOptions { MaxDepth = 4, ReferenceHandling = referenceHandling };
        Assert.HasCount(2, YamlSerializer.Deserialize<Dictionary<string, YamlNode>>(Yaml, options)!);
        Assert.Single(YamlSerializer.Deserialize<List<Dictionary<string, YamlNode>>>(YamlInList, options with { MaxDepth = 5 })!);
        Assert.Contains("maximum nesting depth", Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<List<Dictionary<string, YamlNode>>>(YamlInList, options)).Message);

        options = options with { MaxDepth = 3 };
        Assert.Contains("maximum nesting depth", Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Dictionary<string, YamlNode>>(Yaml, options)).Message);
    }

    [Theory]
    [InlineData("- &a [[x]]\n- [*a]\n", 4)]
    [InlineData("- &a {k: [x]}\n- {k: *a}\n", 4)]
    [InlineData("- &a [x]\n- &b [*a]\n- &c [*b]\n- *c\n", 4)]
    [InlineData("- &a [&b [x]]\n- [*b]\n- *a\n", 3)]
    [InlineData("- &a x\n- [[*a]]\n", 3)]
    [InlineData("- &a []\n- [*a]\n", 3)]
    public void Load_AliasExpansion_IsLimitedByMaxDepth(string yaml, int depth)
    {
        var allowed = new YamlSerializerOptions { MaxDepth = depth };
        Assert.Equal(depth, GetDepth(YamlStream.Load(new StringReader(yaml), allowed)[0].Contents!));
        Assert.Equal(depth, GetDepth(YamlSerializer.Deserialize<YamlNode>(yaml, allowed)!));

        var rejected = new YamlSerializerOptions { MaxDepth = depth - 1 };
        Assert.Contains("maximum nesting depth", Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(yaml), rejected)).Message);
        Assert.Contains("maximum nesting depth", Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<YamlNode>(yaml, rejected)).Message);

        static int GetDepth(YamlNode node) => node switch
        {
            YamlSequence sequence => 1 + sequence.Select(GetDepth).DefaultIfEmpty().Max(),
            YamlMapping mapping => 1 + mapping.Select(entry => Math.Max(GetDepth(entry.Key), GetDepth(entry.Value!))).DefaultIfEmpty().Max(),
            _ => 0,
        };
    }

    [Fact]
    public void Load_ChainOfDeepAliases_IsRejected()
    {
        var yaml = "- &a0 x\n" + string.Concat(Enumerable.Range(1, 50).Select(i => $"- &a{i} {new string('[', 61)}*a{i - 1}{new string(']', 61)}\n"));

        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(yaml)));
        Assert.Contains("maximum nesting depth of 64", exception.Message);
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<YamlNode>(yaml));
    }

    [Fact]
    public void Load_WithAllowAliasesFalse_RejectsAliases()
    {
        // Previously unreachable: YamlStream.Load had no overload accepting options.
        var options = new YamlSerializerOptions { AllowAliases = false };

        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader("a: &x 1\nb: *x"), options));

        Assert.Contains("aliases are not allowed", exception.Message);
    }

    [Fact]
    public void Load_WithAllowAnchorsFalse_RejectsAnchors()
    {
        var options = new YamlSerializerOptions { AllowAnchors = false };

        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader("a: &x 1\nb: *x"), options));

        Assert.Contains("anchors are not allowed", exception.Message);
    }

    [Fact]
    public void Load_WithCustomAliasExpansionBudget_IsEnforced()
    {
        var options = new YamlSerializerOptions { MaxAliasExpansionNodeCount = 4 };

        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(CreateAliasBomb(4)), options));

        Assert.Contains("alias expansion", exception.Message);
    }

    [Fact]
    public void Load_WithLargeAliasExpansionBudget_AllowsHeavyButBoundedExpansion()
    {
        var yaml = CreateAliasBomb(4);
        var options = new YamlSerializerOptions { MaxAliasExpansionNodeCount = int.MaxValue };

        var stream = YamlStream.Load(new StringReader(yaml), options);

        Assert.Single(stream);
    }

    [Fact]
    public void Load_SharedAnchorReferencedSeveralTimes_StillWorks()
    {
        // The budget must not break ordinary anchor reuse, which is the common real-world case.
        var yaml = """
                   base: &b {name: app, port: 80}
                   a: *b
                   b: *b
                   c: *b
                   """;

        var stream = YamlStream.Load(new StringReader(yaml));

        var mapping = (YamlMapping)stream[0].Contents!;
        Assert.HasCount(4, mapping.Keys);
        Assert.Equal("app", ((YamlValue)((YamlMapping)mapping["a"]!)["name"]!).Value);
    }

    [Fact]
    public void Load_MergeKeys_StillWork()
    {
        var yaml = """
                   defaults: &d {a: 1, b: 2}
                   item:
                     <<: *d
                     c: 3
                   """;

        var stream = YamlStream.Load(new StringReader(yaml));

        Assert.Single(stream);
    }

    [Fact]
    public void Load_LargeDocumentWithoutAliases_IsNotAffectedByTheBudget()
    {
        // Only nodes produced by alias expansion are charged, so an alias-free document of any size is unaffected.
        var builder = new StringBuilder();
        for (var i = 0; i < 50_000; i++)
        {
            builder.Append(FormattableString.Invariant($"k{i}: v{i}\n"));
        }

        var stream = YamlStream.Load(new StringReader(builder.ToString()));

        Assert.HasCount(50_000, ((YamlMapping)stream[0].Contents!).Keys);
    }

    [Fact]
    public void MaxAliasExpansionNodeCount_Negative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new YamlSerializerOptions { MaxAliasExpansionNodeCount = -1 });
    }

    [Theory]
    [InlineData(255, 1)]
    [InlineData(256, 2)]
    [InlineData(1024, 5)]
    public void Load_AliasToALongText_CountsForSeveralNodes(int length, int nodeCount)
    {
        const int AliasCount = 10;
        var text = new string('x', length);
        var yaml = $"- &a {text}\n" + string.Concat(Enumerable.Repeat("- *a\n", AliasCount));

        var stream = YamlStream.Load(new StringReader(yaml), new YamlSerializerOptions { MaxAliasExpansionNodeCount = AliasCount * nodeCount });
        Assert.All((YamlSequence)stream[0].Contents!, node => Assert.Equal(text, ((YamlValue)node!).Value));
        Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(yaml), new YamlSerializerOptions { MaxAliasExpansionNodeCount = (AliasCount * nodeCount) - 1 }));

        var nodes = (YamlSequence?)YamlSerializer.Deserialize<YamlNode>(yaml, new YamlSerializerOptions { MaxAliasExpansionNodeCount = AliasCount * nodeCount });
        Assert.HasCount(AliasCount + 1, (IEnumerable<YamlNode?>)nodes!);
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<YamlNode>(yaml, new YamlSerializerOptions { MaxAliasExpansionNodeCount = (AliasCount * nodeCount) - 1 }));
    }

    [Fact]
    public void Load_AliasToACollectionWithLongTexts_CountsForSeveralNodes()
    {
        // 3 nodes, and 2 more for the text of the value and for the tag
        var yaml = $"- &a !{new string('t', 256)} {{k: {new string('x', 256)}}}\n- *a\n";

        Assert.Single(YamlStream.Load(new StringReader(yaml), new YamlSerializerOptions { MaxAliasExpansionNodeCount = 5 }));
        Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(yaml), new YamlSerializerOptions { MaxAliasExpansionNodeCount = 4 }));
    }

    [Fact]
    public void Load_ManyAliasesToALongText_ExceedsTheDefaultLimit()
    {
        var yaml = "- &a " + new string('x', 80_000) + "\n" + string.Concat(Enumerable.Repeat("- *a\n", 4_000));

        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(yaml)));
        Assert.Contains(nameof(YamlSerializerOptions.MaxAliasExpansionNodeCount), exception.Message, StringComparison.Ordinal);
    }
}
