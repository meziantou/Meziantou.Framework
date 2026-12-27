#pragma warning disable MA0048 // File name must match type name
using System.Collections;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;

internal sealed class ReferenceCycleNode
{
    public ReferenceCycleNode[]? Siblings { get; set; }
}

internal sealed class ReferenceCycleCollections
{
    public object?[]? Array { get; set; }

    public ReferenceCycleNode[]? Nodes { get; set; }

    public Queue<object>? Queue { get; set; }

    public Stack<object>? Stack { get; set; }

    public System.Collections.Concurrent.ConcurrentQueue<object>? ConcurrentQueue { get; set; }

    public System.Collections.Concurrent.ConcurrentStack<object>? ConcurrentStack { get; set; }

    public System.Collections.Concurrent.ConcurrentBag<object>? ConcurrentBag { get; set; }
}

internal sealed class ReferenceCallbackNode : IYamlOnSerializing, IYamlOnSerialized
{
    [YamlIgnore]
    public List<string>? Log { get; set; }

    public string Name { get; set; } = string.Empty;

    public ReferenceCallbackNode? First { get; set; }

    public ReferenceCallbackNode? Second { get; set; }

    [YamlIgnore]
    public bool ShareFirstWhenSerializing { get; set; }

    public void OnSerializing()
    {
        Log?.Add("ing:" + Name);
        if (ShareFirstWhenSerializing)
        {
            Second = First;
        }
    }

    public void OnSerialized() => Log?.Add("ed:" + Name);
}

internal struct ReferenceCallbackStruct : IYamlOnSerializing
{
    public int X { get; set; }

    public string? Log { get; set; }

    public void OnSerializing() => Log += "serializing;";
}

internal sealed class ReferenceCallbackStructHolder
{
    public ReferenceCallbackStruct Value { get; set; }
}

internal sealed class ReferenceCountingInt32Converter : YamlConverter<int>
{
    public List<bool> CollectingReferences { get; } = [];

    public override int Read(YamlReader reader)
    {
        var value = int.Parse(reader.GetScalarValue(), CultureInfo.InvariantCulture);
        reader.Read();
        return value;
    }

    public override void Write(YamlWriter writer, int value)
    {
        CollectingReferences.Add(writer.IsCollectingReferences);
        writer.WriteScalar(value);
    }
}

internal sealed class ReferenceCountedValue
{
    public int Value { get; set; }
}

internal sealed class ReferenceImmutableSets
{
    public ImmutableHashSet<int>? First { get; set; }

    public ImmutableHashSet<int>? Second { get; set; }
}

internal record struct ReferenceRecordStruct(int X, string Y);

[StructLayout(LayoutKind.Auto)]
internal struct ReferencePointStruct
{
    public int X { get; set; }

    public int Y { get; set; }
}

internal sealed class ReferenceStructAliases
{
    public ReferenceRecordStruct A { get; set; }

    public ReferenceRecordStruct B { get; set; }

    public ReferenceRecordStruct? Nullable { get; set; }

    public List<ReferenceRecordStruct>? List { get; set; }

    public object? Boxed { get; set; }

    public ReferencePointStruct Point { get; set; }

    public ReferencePointStruct OtherPoint { get; set; }
}

internal sealed class ReferenceSequenceInterfaces
{
    public int[]? Array { get; set; }

    public HashSet<int>? Set { get; set; }

    public IEnumerable<int>? Enumerable { get; set; }

    public IList<int>? List { get; set; }

    public ICollection<int>? Collection { get; set; }

    public IReadOnlyList<int>? ReadOnlyList { get; set; }

    public IReadOnlyCollection<int>? ReadOnlyCollection { get; set; }
}

internal sealed class ReferenceSection
{
    public int Timeout { get; set; }

    public List<string>? Tags { get; set; }

    public ReferenceSection? Next { get; set; }
}

internal sealed class ReferenceUnmappedAnchors
{
    public ReferenceSection? First { get; set; }

    public ReferenceSection? Second { get; set; }

    public List<string>? Tags { get; set; }

    public int[]? Array { get; set; }

    public ReferencePointStruct Point { get; set; }

    public Dictionary<string, int>? Map { get; set; }

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<int> ReadOnly { get; } = [9];

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public ReferenceSection ReadOnlySection { get; } = new() { Tags = ["initial"] };

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public Dictionary<string, int> ReadOnlyMap { get; } = new(StringComparer.Ordinal) { ["a"] = 1 };
}

[YamlSerializable(typeof(ReferenceUnmappedAnchors))]
[YamlSerializable(typeof(ReferenceCallbackNode))]
[YamlSerializable(typeof(ReferenceCallbackStructHolder))]
[YamlSerializable(typeof(ReferenceCountedValue))]
[YamlSerializable(typeof(ReferenceImmutableSets))]
[YamlSerializable(typeof(ReferenceSequenceInterfaces))]
[YamlSerializable(typeof(ReferenceStructAliases))]
[YamlSerializable(typeof(List<ReferencePointStruct?>))]
[YamlSerializable(typeof(ReferenceCycleCollections))]
[YamlSerializable(typeof(object[]))]
[YamlSerializable(typeof(Queue<object>))]
internal sealed partial class ReferenceHandlingYamlContext : YamlSerializerContext
{
    public ReferenceHandlingYamlContext()
    {
    }

    public ReferenceHandlingYamlContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}

public class YamlReferenceHandlingTests
{
    [Fact]
    public void ReadmeExample_Aliases()
    {
        #region YamlReferenceHandling_Aliases
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };

        var config = YamlSerializer.Deserialize<Config>("""
            First: &shared
              Timeout: 30
            Second: *shared
            """, options);

        Assert.Same(config!.First, config.Second);
        #endregion
    }

    [Fact]
    public void ReadmeExample_PreserveMinimal()
    {
        #region YamlReferenceHandling_PreserveMinimal
        var shared = new Section { Timeout = 1 };
        var yaml = YamlSerializer.Serialize(new Config { First = shared, Second = shared },
            new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal });
        #endregion

        Assert.Equal("First: &id001\n  Timeout: 1\n  Retries: 0\nSecond: *id001\n", yaml);
    }

    [Fact]
    public void Documentation_PreserveMinimal()
    {
        #region YamlReferenceHandling_PreserveMinimalOutput
        var shared = new Section { Timeout = 1 };
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal };

        var yaml = YamlSerializer.Serialize(new Config { First = shared, Second = shared }, options);
        Assert.Equal("""
            First: &id001
              Timeout: 1
              Retries: 0
            Second: *id001

            """, yaml);

        var config = YamlSerializer.Deserialize<Config>(yaml, options);
        Assert.Same(config!.First, config.Second);
        #endregion
    }

    [Fact]
    public void ReadmeExample_MergeKeys()
    {
        #region YamlReferenceHandling_MergeKeys
        var section = YamlSerializer.Deserialize<Section>("""
            <<: { Timeout: 30, Retries: 2 }
            Timeout: 60
            """);

        Assert.Equal(60, section!.Timeout);
        Assert.Equal(2, section.Retries);
        #endregion
    }

    #region YamlReferenceHandling_Model
    internal sealed class Config
    {
        public Section? First { get; set; }

        public Section? Second { get; set; }
    }

    internal sealed class Section
    {
        public int Timeout { get; set; }

        public int Retries { get; set; }
    }
    #endregion

    private sealed class Node
    {
        public string Name { get; set; } = string.Empty;

        public Node? Next { get; set; }
    }

    private sealed class Container
    {
        public Node? A { get; set; }

        public Node? B { get; set; }
    }

    [Fact]
    public void SerializePreservesSelfReferenceForObjects()
    {
        var node = new Node { Name = "root" };
        node.Next = node;

        var yaml = YamlSerializer.Serialize(
            node,
            new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve });

        Assert.Contains("&id001", yaml);
        Assert.Contains("Next: *id001", yaml);
    }

    [Fact]
    public void DeserializePreservesSelfReferenceForObjects()
    {
        var yaml = "&id001\nName: root\nNext: *id001\n";

        var node = YamlSerializer.Deserialize<Node>(
            yaml,
            new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve });

        Assert.NotNull(node);
        Assert.Same(node, node.Next);
        Assert.Equal("root", node.Name);
    }

    [Fact]
    public void SerializePreservesSharedReferences()
    {
        var node = new Node { Name = "shared" };
        var container = new Container { A = node, B = node };

        var yaml = YamlSerializer.Serialize(
            container,
            new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve });

        var anchorStart = yaml.IndexOf("A: &", StringComparison.Ordinal);
        Assert.True(anchorStart >= 0, "Expected 'A' to be anchored.");
        anchorStart += "A: &".Length;

        var anchorEnd = yaml.IndexOf('\n', anchorStart, StringComparison.Ordinal);
        Assert.True(anchorEnd > anchorStart, "Expected an anchor name after 'A: &'.");

        var anchor = yaml.Substring(anchorStart, anchorEnd - anchorStart).Trim();
        Assert.NotEmpty(anchor);

        Assert.Contains($"B: *{anchor}", yaml);
    }

    [Fact]
    public void DeserializePreservesSharedReferences()
    {
        var yaml = "A: &id001\n  Name: shared\nB: *id001\n";

        var container = YamlSerializer.Deserialize<Container>(
            yaml,
            new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve });

        Assert.NotNull(container);
        Assert.NotNull(container.A);
        Assert.NotNull(container.B);
        Assert.Same(container.A, container.B);
        Assert.Equal("shared", container.A.Name);
    }

    [Fact]
    public void DeserializeAndSerializePreservesSelfReferenceForListsOfObject()
    {
        var yaml = "&id001\n- *id001\n";
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };

        var list = YamlSerializer.Deserialize<List<object?>>(yaml, options);

        Assert.NotNull(list);
        Assert.Single(list);
        Assert.Same(list, list[0]);

        var roundTrip = YamlSerializer.Serialize(list, options);
        Assert.Contains("&id001", roundTrip);
        Assert.Contains("*id001", roundTrip);
    }

    [Fact]
    public void DeserializeAndSerializePreservesSelfReferenceForDictionariesOfObject()
    {
        var yaml = "&id001\nself: *id001\n";
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };

        var dict = YamlSerializer.Deserialize<Dictionary<string, object?>>(yaml, options);

        Assert.NotNull(dict);
        Assert.True(dict.TryGetValue("self", out var self));
        Assert.Same(dict, self);

        var roundTrip = YamlSerializer.Serialize(dict, options);
        Assert.Contains("&id001", roundTrip);
        Assert.Contains("self: *id001", roundTrip);
    }

    [Fact]
    public void PreserveMinimalOnlyAnchorsSharedReferences()
    {
        var node = new Node { Name = "shared" };
        var container = new Container { A = node, B = node };
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal };

        var yaml = YamlSerializer.Serialize(container, options);

        Assert.DoesNotStartWith("&", yaml);
        Assert.Contains("A: &id001", yaml);
        Assert.Contains("B: *id001", yaml);

        var roundTrip = YamlSerializer.Deserialize<Container>(yaml, options);
        Assert.NotNull(roundTrip);
        Assert.Same(roundTrip.A, roundTrip.B);
    }

    [Fact]
    public void PreserveMinimalPreservesCycles()
    {
        var node = new Node { Name = "root" };
        node.Next = node;
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal };

        var yaml = YamlSerializer.Serialize(node, options);

        Assert.Contains("&id001", yaml);
        Assert.Contains("Next: *id001", yaml);

        var roundTrip = YamlSerializer.Deserialize<Node>(yaml, options);
        Assert.NotNull(roundTrip);
        Assert.Same(roundTrip, roundTrip.Next);
    }

    [Fact]
    public void DeserializeResolvesStringScalarAliases()
    {
        var result = YamlSerializer.Deserialize<List<string>>("[&a hello, *a]", PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal(["hello", "hello"], result);
    }

    [Fact]
    public void DeserializeResolvesNumericScalarAliases()
    {
        var result = YamlSerializer.Deserialize<List<int>>("[&a 42, *a]", PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal([42, 42], result);
    }

    [Fact]
    public void DeserializeResolvesNullScalarAliases()
    {
        var result = YamlSerializer.Deserialize<List<string?>>("[&a null, *a]", PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal([null, null], result);
    }

    [Fact]
    public void DeserializeResolvesScalarAliasesIntoObject()
    {
        var result = YamlSerializer.Deserialize<List<object?>>("[&a hello, *a, &b 42, *b]", PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal(["hello", "hello", 42L, 42L], result);
    }

    [Fact]
    public void DeserializeResolvesScalarAliasesInMappingValues()
    {
        var yaml =
            "a: &v hello\n" +
            "b: *v\n";

        var result = YamlSerializer.Deserialize<Dictionary<string, string>>(yaml, PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal("hello", result["a"]);
        Assert.Equal("hello", result["b"]);
    }

    [Fact]
    public void DeserializeKeepsTheScalarStyleOfAnAliasedScalar()
    {
        // The anchored scalar is quoted, so the alias must not be resolved as a boolean either.
        var result = YamlSerializer.Deserialize<List<object?>>("[&a \"true\", *a]", PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal(["true", "true"], result);
    }

    [Fact]
    public void DeserializeUsesTheLastDefinitionOfAReusedAnchorName()
    {
        var yaml =
            "- &a hello\n" +
            "- *a\n" +
            "- &a world\n" +
            "- *a\n";

        var result = YamlSerializer.Deserialize<List<string>>(yaml, PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal(["hello", "hello", "world", "world"], result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeserializeResolvesAliasesToTheNodesOfUnmappedKeys(bool useSourceGeneration)
    {
        var yaml = """
            x-defaults: &section
              Timeout: 30
              Tags: &tags [a, b]
            x-point: &point { X: 1, Y: 2 }
            x-numbers: &numbers [1, 2]
            First: *section
            Second: *section
            Tags: *tags
            Array: *numbers
            ReadOnly: *numbers
            Point: *point
            """;

        var value = Deserialize<ReferenceUnmappedAnchors>(yaml, useSourceGeneration, PreserveOptions)!;
        Assert.Equal(30, value.First!.Timeout);
        Assert.Equal(["a", "b"], value.First.Tags!);

        // The aliases to a node share its value, as if the first one was the node
        Assert.Same(value.First, value.Second);
        Assert.Same(value.First.Tags, value.Tags);
        Assert.Equal([1, 2], value.Array!);
        Assert.Equal([9, 1, 2], value.ReadOnly);
        Assert.Equal(1, value.Point.X);
        Assert.Equal(2, value.Point.Y);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeserializeUsesTheLastDefinitionOfAnAnchorOfAnUnmappedKey(bool useSourceGeneration)
    {
        var value = Deserialize<ReferenceUnmappedAnchors>("First: &a {Timeout: 1}\nx: &a {Timeout: 2}\nSecond: *a\n", useSourceGeneration, PreserveOptions)!;
        Assert.Equal(1, value.First!.Timeout);
        Assert.Equal(2, value.Second!.Timeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeserializeAliasToACyclicNodeOfAnUnmappedKey(bool useSourceGeneration)
    {
        var value = Deserialize<ReferenceUnmappedAnchors>("x: &a {Timeout: 1, Next: {Next: *a}}\nFirst: *a\n", useSourceGeneration, PreserveOptions)!;
        Assert.Same(value.First, value.First!.Next!.Next);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeserializeAliasToANodeOfAnUnmappedKeyIsLimited(bool useSourceGeneration)
    {
        var chain = "x0: &a0 {Timeout: 1}\n"
            + string.Concat(Enumerable.Range(1, 5_000).Select(i => FormattableString.Invariant($"x{i}: &a{i} {{Next: *a{i - 1}}}\n")))
            + "First: *a5000\n";
        var exception = Assert.Throws<YamlException>(() => Deserialize<ReferenceUnmappedAnchors>(chain, useSourceGeneration, PreserveOptions));
        Assert.Contains("maximum nesting depth of 64", exception.Message, StringComparison.Ordinal);

        var wide = "x: &a {Tags: [a, b, c, d]}\nFirst: *a\n";
        exception = Assert.Throws<YamlException>(() => Deserialize<ReferenceUnmappedAnchors>(wide, useSourceGeneration, PreserveOptions with { MaxAliasExpansionNodeCount = 5 }));
        Assert.Contains("alias expansion", exception.Message, StringComparison.Ordinal);

        Assert.Throws<YamlException>(() => Deserialize<ReferenceUnmappedAnchors>("First: *unknown\n", useSourceGeneration, PreserveOptions));
        Assert.Throws<YamlException>(() => Deserialize<ReferenceUnmappedAnchors>("x: &a {Timeout: 1}\nFirst: *a\n", useSourceGeneration, new YamlSerializerOptions()));
    }

    [Fact]
    public void DeserializeAliasesToALongScalarIsLimited()
    {
        // An alias to a scalar converts its text again: 1 for each 256 characters
        var digits = new string('1', 1024);
        var yaml = $"- &a {digits}\n" + string.Concat(Enumerable.Repeat("- *a\n", 10));
        var expected = System.Numerics.BigInteger.Parse(digits, CultureInfo.InvariantCulture);

        Assert.Equal(Enumerable.Repeat((object)expected, 11), YamlSerializer.Deserialize<List<object>>(yaml, PreserveOptions with { MaxAliasExpansionNodeCount = 40 })!);
        Assert.HasCount(11, YamlSerializer.Deserialize<List<double>>(yaml, PreserveOptions with { MaxAliasExpansionNodeCount = 40 })!);
        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<List<object>>(yaml, PreserveOptions with { MaxAliasExpansionNodeCount = 39 }));
        Assert.Contains(nameof(YamlSerializerOptions.MaxAliasExpansionNodeCount), exception.Message, StringComparison.Ordinal);

        // 306 million characters to convert
        yaml = $"- &a {new string('1', 35_000)}\n- [{string.Concat(Enumerable.Repeat("*a,", 8_750))}]\n";
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<object>(yaml, PreserveOptions));
    }

    [Fact]
    public void DeserializeAliasesToAShortScalarIsNotLimited()
    {
        var yaml = $"- &a {new string('1', 255)}\n" + string.Concat(Enumerable.Repeat("- *a\n", 100));

        Assert.HasCount(101, YamlSerializer.Deserialize<List<object>>(yaml, PreserveOptions with { MaxAliasExpansionNodeCount = 1 })!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeserializeAliasIntoAReadOnlyPopulatedMember(bool useSourceGeneration)
    {
        var yaml = "Array: &list [1]\nReadOnly: *list\nFirst: &section {Timeout: 5}\nReadOnlySection: *section\nMap: &map {b: 2}\nReadOnlyMap: *map\n";
        var value = Deserialize<ReferenceUnmappedAnchors>(yaml, useSourceGeneration, PreserveOptions)!;
        Assert.Equal([1], value.Array!);
        Assert.Equal([9, 1], value.ReadOnly);
        Assert.Equal(5, value.ReadOnlySection.Timeout);
        Assert.Equal(["initial"], value.ReadOnlySection.Tags!);
        Assert.Equal(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 }, value.ReadOnlyMap);

        Assert.Throws<YamlException>(() => Deserialize<ReferenceUnmappedAnchors>("ReadOnly: *unknown\n", useSourceGeneration, PreserveOptions));
        Assert.Throws<YamlException>(() => Deserialize<ReferenceUnmappedAnchors>("Array: &list [1]\nReadOnly: *list\n", useSourceGeneration, new YamlSerializerOptions()));
    }

    [Fact]
    public void DeserializeUsesTheLastDefinitionWhenAnAnchorNameChangesFromScalarToMapping()
    {
        var yaml =
            "first: &a hello\n" +
            "second: *a\n" +
            "third: &a { Name: n }\n" +
            "fourth: *a\n";

        var result = YamlSerializer.Deserialize<Dictionary<string, object?>>(yaml, PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal("hello", result["first"]);
        Assert.Equal("hello", result["second"]);
        Assert.IsType<Dictionary<object, object?>>(result["third"]);
        Assert.Same(result["third"], result["fourth"]);
    }

    [Fact]
    public void DeserializeSupportsAnchorNamesBeyondAsciiLettersAndDigits()
    {
        foreach (var anchor in new[] { "a.b", "a/b", "a:b", "héllo", "a+b" })
        {
            var yaml = $"[&{anchor} hello, *{anchor}]";
            var result = YamlSerializer.Deserialize<List<string>>(yaml, PreserveOptions);

            Assert.NotNull(result);
            Assert.Equal(["hello", "hello"], result, anchor);
        }
    }

    [Fact]
    public void DeserializeRejectsAnchorNamesContainingAFlowIndicator()
    {
        _ = Assert.Throws<SyntaxErrorException>(() => YamlSerializer.Deserialize<List<string>>("[& hello]", PreserveOptions));
        _ = Assert.Throws<SyntaxErrorException>(() => YamlSerializer.Deserialize<List<string>>("[&, hello]", PreserveOptions));
    }

    [Theory]
    [InlineData(false, YamlReferenceHandling.None)]
    [InlineData(true, YamlReferenceHandling.None)]
    [InlineData(false, YamlReferenceHandling.PreserveMinimal)]
    [InlineData(true, YamlReferenceHandling.PreserveMinimal)]
    public void SerializationCallbacksAreInvokedOncePerObject(bool useSourceGeneration, YamlReferenceHandling referenceHandling)
    {
        var log = new List<string>();
        var child = new ReferenceCallbackNode { Name = "child", Log = log };
        var root = new ReferenceCallbackNode { Name = "root", Log = log, First = child };

        _ = Serialize(root, useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = referenceHandling });

        Assert.Equal(["ing:root", "ing:child", "ed:child", "ed:root"], log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreserveMinimalAnchorsAReferenceSharedBySerializingCallback(bool useSourceGeneration)
    {
        var root = new ReferenceCallbackNode { Name = "root", First = new ReferenceCallbackNode { Name = "shared" }, ShareFirstWhenSerializing = true };

        var yaml = Serialize(root, useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal });

        Assert.Equal("Name: root\nFirst: &id001\n  Name: shared\n  First: null\n  Second: null\nSecond: *id001\n", yaml);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreserveMinimalWritesTheMutationsOfAStructSerializingCallback(bool useSourceGeneration)
    {
        var holder = new ReferenceCallbackStructHolder { Value = new ReferenceCallbackStruct { X = 1 } };

        var yaml = Serialize(holder, useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal });

        Assert.Equal("Value:\n  X: 1\n  Log: serializing;\n", yaml);
    }

    [Theory]
    [InlineData(false, YamlReferenceHandling.Preserve, new[] { false })]
    [InlineData(true, YamlReferenceHandling.Preserve, new[] { false })]
    [InlineData(false, YamlReferenceHandling.PreserveMinimal, new[] { true, false })]
    [InlineData(true, YamlReferenceHandling.PreserveMinimal, new[] { true, false })]
    public void ConvertersCanTellTheReferenceCollectionPassApart(bool useSourceGeneration, YamlReferenceHandling referenceHandling, bool[] expected)
    {
        var converter = new ReferenceCountingInt32Converter();
        var options = new YamlSerializerOptions { ReferenceHandling = referenceHandling, Converters = [converter] };

        _ = Serialize(new ReferenceCountedValue { Value = 1 }, useSourceGeneration, options);

        Assert.Equal(expected, converter.CollectingReferences);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedImmutableHashSetsAreAliased(bool useSourceGeneration)
    {
        var set = ImmutableHashSet.Create(1);
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal };

        var yaml = Serialize(new ReferenceImmutableSets { First = set, Second = set }, useSourceGeneration, options);
        var roundTripped = useSourceGeneration
            ? YamlSerializer.Deserialize<ReferenceImmutableSets>(yaml, new ReferenceHandlingYamlContext(options))
            : YamlSerializer.Deserialize<ReferenceImmutableSets>(yaml, options);

        Assert.Equal("First: &id001\n  - 1\nSecond: *id001\n", yaml);
        Assert.NotNull(roundTripped);
        Assert.Same(roundTripped.First, roundTripped.Second);
    }

    [Theory]
    [InlineData(false, YamlReferenceHandling.Preserve)]
    [InlineData(true, YamlReferenceHandling.Preserve)]
    [InlineData(false, YamlReferenceHandling.PreserveMinimal)]
    [InlineData(true, YamlReferenceHandling.PreserveMinimal)]
    public void DeserializeResolvesAliasesToStructs(bool useSourceGeneration, YamlReferenceHandling referenceHandling)
    {
        var yaml = "A: &s {X: 1, Y: a}\nB: *s\nNullable: *s\nList: [*s, &t {X: 2, Y: b}, *t]\nBoxed: *s\nPoint: &p {X: 3, Y: 4}\nOtherPoint: *p\n";

        var result = Deserialize<ReferenceStructAliases>(yaml, useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = referenceHandling });

        Assert.NotNull(result);
        var expected = new ReferenceRecordStruct(1, "a");
        Assert.Equal(expected, result.A);
        Assert.Equal(expected, result.B);
        Assert.Equal(expected, result.Nullable);
        Assert.Equal([expected, new ReferenceRecordStruct(2, "b"), new ReferenceRecordStruct(2, "b")], result.List);
        Assert.Equal(expected, result.Boxed);
        Assert.Equal(3, result.OtherPoint.X);
        Assert.Equal(4, result.OtherPoint.Y);
    }

    [Theory]
    [InlineData(false, YamlReferenceHandling.Preserve)]
    [InlineData(true, YamlReferenceHandling.Preserve)]
    [InlineData(false, YamlReferenceHandling.PreserveMinimal)]
    [InlineData(true, YamlReferenceHandling.PreserveMinimal)]
    public void DeserializeResolvesAliasesToNullableStructSequenceItems(bool useSourceGeneration, YamlReferenceHandling referenceHandling)
    {
        var result = Deserialize<List<ReferencePointStruct?>>("[&s {X: 1}, *s]", useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = referenceHandling });

        Assert.NotNull(result);
        Assert.HasCount(2, result);
        Assert.Equal(1, result[0]!.Value.X);
        Assert.Equal(1, result[1]!.Value.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AliasesToAnArrayAreAssignedToSequenceInterfaceMembers(bool useSourceGeneration)
    {
        const string Yaml = "Array: &a\n  - 1\nEnumerable: *a\nList: *a\nCollection: *a\nReadOnlyList: *a\nReadOnlyCollection: *a\n";

        var value = useSourceGeneration
            ? YamlSerializer.Deserialize<ReferenceSequenceInterfaces>(Yaml, new ReferenceHandlingYamlContext(PreserveOptions))
            : YamlSerializer.Deserialize<ReferenceSequenceInterfaces>(Yaml, PreserveOptions);

        Assert.NotNull(value);
        Assert.Equal([1], value.Array);
        Assert.Same(value.Array, value.Enumerable);
        Assert.Same(value.Array, value.List);
        Assert.Same(value.Array, value.Collection);
        Assert.Same(value.Array, value.ReadOnlyList);
        Assert.Same(value.Array, value.ReadOnlyCollection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedEmptyArraysRoundTripThroughSequenceInterfaceMembers(bool useSourceGeneration)
    {
        var value = new ReferenceSequenceInterfaces { Array = [], Enumerable = [], ReadOnlyList = [], ReadOnlyCollection = [] };

        var yaml = Serialize(value, useSourceGeneration, PreserveOptions);
        var roundTripped = useSourceGeneration
            ? YamlSerializer.Deserialize<ReferenceSequenceInterfaces>(yaml, new ReferenceHandlingYamlContext(PreserveOptions))
            : YamlSerializer.Deserialize<ReferenceSequenceInterfaces>(yaml, PreserveOptions);

        Assert.Contains("ReadOnlyList: *", yaml);
        Assert.NotNull(roundTripped);
        Assert.Empty(roundTripped.Array!);
        Assert.Same(roundTripped.Array, roundTripped.Enumerable);
        Assert.Same(roundTripped.Array, roundTripped.ReadOnlyList);
        Assert.Same(roundTripped.Array, roundTripped.ReadOnlyCollection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AliasToASequenceOfAnotherTypeThrowsYamlException(bool useSourceGeneration)
    {
        const string Yaml = "Set: &a\n  - 1\nReadOnlyList: *a\n";

        Assert.Throws<YamlException>(() => useSourceGeneration
            ? YamlSerializer.Deserialize<ReferenceSequenceInterfaces>(Yaml, new ReferenceHandlingYamlContext(PreserveOptions))
            : YamlSerializer.Deserialize<ReferenceSequenceInterfaces>(Yaml, PreserveOptions));
    }

    private struct BoxedSequence : IEnumerable<int>
    {
        public readonly IEnumerator<int> GetEnumerator()
        {
            yield return 1;
        }

        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private struct BoxedDictionary : IReadOnlyDictionary<string, int>
    {
        private static readonly Dictionary<string, int> Entries = new(StringComparer.Ordinal) { ["a"] = 1 };

        public readonly int this[string key] => Entries[key];

        public readonly IEnumerable<string> Keys => Entries.Keys;

        public readonly IEnumerable<int> Values => Entries.Values;

        public readonly int Count => Entries.Count;

        public readonly bool ContainsKey(string key) => Entries.ContainsKey(key);

        public readonly bool TryGetValue(string key, out int value) => Entries.TryGetValue(key, out value);

        public readonly IEnumerator<KeyValuePair<string, int>> GetEnumerator() => Entries.GetEnumerator();

        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void BoxedStructCollectionsAreNotAnchored()
    {
        IEnumerable<int> sequence = new BoxedSequence();
        IReadOnlyDictionary<string, int> dictionary = new BoxedDictionary();
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal };

        Assert.Equal("- - 1\n- - 1\n", YamlSerializer.Serialize(new List<IEnumerable<int>> { sequence, sequence }, options with { BlockSequenceSequenceStyle = YamlSequenceItemStyle.Compact }));
        Assert.Equal("- a: 1\n- a: 1\n", YamlSerializer.Serialize(new List<IReadOnlyDictionary<string, int>> { dictionary, dictionary }, options));
    }

    [Theory]
    [InlineData("&x [&x inner, *x]")]
    [InlineData("- &x [a, &x inner]\n- *x\n")]
    [InlineData("- &x {a: &x inner}\n- *x\n")]
    [InlineData("- &x [[&x inner]]\n- *x\n")]
    public void NestedAnchorRedefinition_ReplacesTheEnclosingAnchor(string yaml)
    {
        Assert.Equal("inner", YamlSerializer.Deserialize<List<object?>>(yaml, PreserveOptions)![1]);
        Assert.Equal("inner", YamlSerializer.Deserialize<object?[]>(yaml, PreserveOptions)![1]);
        Assert.Equal("inner", YamlSerializer.Deserialize<ImmutableList<object?>>(yaml, PreserveOptions)![1]);
        Assert.Equal("inner", YamlSerializer.Deserialize<Queue<object?>>(yaml, PreserveOptions)!.Last());
        Assert.Equal("inner", ((List<object?>)YamlSerializer.Deserialize<object>(yaml, PreserveOptions)!)[1]);
    }

    [Fact]
    public void NestedAnchorRedefinition_RegisteredOnceRead()
    {
        // The immutable list is registered after its items
        var value = YamlSerializer.Deserialize<List<ImmutableList<ImmutableList<int>>>>("- &x [&x [1]]\n- [*x]\n", PreserveOptions)!;
        Assert.Same(value[0][0], value[1][0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cycle_Array(bool useSourceGeneration)
    {
        var array = new object?[3];
        array[0] = array;
        array[1] = new List<object?> { array, 1L };
        array[2] = "text";
        foreach (var options in new[] { PreserveOptions, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.PreserveMinimal } })
        {
            var yaml = Serialize(new ReferenceCycleCollections { Array = array }, useSourceGeneration, options);
            var copy = Deserialize<ReferenceCycleCollections>(yaml, useSourceGeneration, options)!.Array!;
            Assert.HasCount(3, copy);
            Assert.Same(copy, copy[0]);
            Assert.Same(copy, ((List<object?>)copy[1]!)[0]);
            Assert.Equal("text", copy[2]);

            var root = Deserialize<object?[]>(Serialize(array, useSourceGeneration, options), useSourceGeneration, options)!;
            Assert.Same(root, root[0]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cycle_JaggedArrayAndCollections(bool useSourceGeneration)
    {
        var value = new ReferenceCycleCollections
        {
            Nodes = new ReferenceCycleNode[2],
            Queue = new(),
            Stack = new(),
            ConcurrentQueue = new(),
            ConcurrentStack = new(),
            ConcurrentBag = new(),
        };

        value.Nodes[0] = new ReferenceCycleNode { Siblings = value.Nodes };
        value.Nodes[1] = new ReferenceCycleNode { Siblings = [value.Nodes[0]] };
        value.Queue.Enqueue(value.Queue);
        value.Queue.Enqueue("last");
        value.Stack.Push("bottom");
        value.Stack.Push(value.Stack);
        value.ConcurrentQueue.Enqueue(value.ConcurrentQueue);
        value.ConcurrentStack.Push("bottom");
        value.ConcurrentStack.Push(value.ConcurrentStack);
        value.ConcurrentBag.Add(value.ConcurrentBag);

        var yaml = Serialize(value, useSourceGeneration, PreserveOptions);
        var copy = Deserialize<ReferenceCycleCollections>(yaml, useSourceGeneration, PreserveOptions)!;
        Assert.Same(copy.Nodes, copy.Nodes![0].Siblings);
        Assert.Same(copy.Nodes[0], Assert.Single(copy.Nodes[1].Siblings!));
        Assert.Equal([copy.Queue, "last"], copy.Queue!);
        Assert.Equal([copy.Stack, "bottom"], copy.Stack!);
        Assert.Same(copy.ConcurrentQueue, Assert.Single(copy.ConcurrentQueue!));
        Assert.Equal([copy.ConcurrentStack, "bottom"], copy.ConcurrentStack!);
        Assert.Same(copy.ConcurrentBag, Assert.Single(copy.ConcurrentBag!));
    }

    [Fact]
    public void Cycle_RootCollections()
    {
        var queue = YamlSerializer.Deserialize<Queue<object>>("&a [*a, 1]", PreserveOptions)!;
        Assert.Same(queue, queue.Peek());

        var generated = YamlSerializer.Deserialize<Queue<object>>("&a [*a, 1]", new ReferenceHandlingYamlContext(PreserveOptions))!;
        Assert.Same(generated, generated.Peek());
    }

    [Fact]
    public void AnchoredArrays_AreReadAheadOnce()
    {
        var yaml = "&a [1, {k: &b [2, 3, &c []]}, *b, &d {<<: &e {x: 1}, l: [*a]}, *c]";
        var array = YamlSerializer.Deserialize<object?[]>(yaml, PreserveOptions)!;
        Assert.HasCount(5, array);
        var nested = ((Dictionary<object, object?>)array[1]!)["k"];
        Assert.Same(nested, array[2]);
        Assert.Same(((List<object?>)nested!)[2], array[4]);
        Assert.Same(array, ((List<object?>)((Dictionary<object, object?>)array[3]!)["l"]!)[0]);

        var jagged = YamlSerializer.Deserialize<int[][]>("&a [&b [1, 2], [3], &c [], *b]\n", PreserveOptions)!;
        Assert.Equal([1, 2], jagged[0]);
        Assert.Same(jagged[0], jagged[3]);
        Assert.Empty(jagged[2]);

        Assert.ThrowsAny<YamlException>(() => YamlSerializer.Deserialize<object?[]>("&a [1, 2", PreserveOptions));
    }

    private static string Serialize<T>(T value, bool useSourceGeneration, YamlSerializerOptions options)
        => useSourceGeneration
            ? YamlSerializer.Serialize(value, typeof(T), new ReferenceHandlingYamlContext(options))
            : YamlSerializer.Serialize(value, typeof(T), options);

    private static T? Deserialize<T>(string yaml, bool useSourceGeneration, YamlSerializerOptions options)
        => useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, new ReferenceHandlingYamlContext(options))
            : YamlSerializer.Deserialize<T>(yaml, options);

    private static YamlSerializerOptions PreserveOptions { get; } = new() { ReferenceHandling = YamlReferenceHandling.Preserve };
}
