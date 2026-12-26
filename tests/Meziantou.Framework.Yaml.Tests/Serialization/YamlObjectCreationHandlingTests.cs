using System.Runtime.InteropServices;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlObjectCreationHandlingTests
{
    [Fact]
    public void ReadmeExample_Populate()
    {
        #region YamlObjectCreationHandling_Deserialize
        var settings = YamlSerializer.Deserialize<Settings>("Tags:\n  - extra\n");
        Assert.Equal(["default", "extra"], settings!.Tags);
        #endregion
    }

    [Fact]
    public void ReadmeExample_PopulateWithAMergeKey()
    {
        #region YamlObjectCreationHandling_MergeKey
        var settings = YamlSerializer.Deserialize<Settings>("""
            <<: { Tags: [merged] }
            Tags: [extra]
            """);

        Assert.Equal(["default", "extra"], settings!.Tags);
        #endregion
    }

    #region YamlObjectCreationHandling_Settings
    internal sealed class Settings
    {
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public List<string> Tags { get; set; } = ["default"];
    }
    #endregion

    private sealed class ChildModel
    {
        public int Existing { get; set; }

        public int Added { get; set; }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct StructChildModel
    {
        public int Existing { get; set; }

        public int Added { get; set; }
    }

    private sealed class ReplaceByDefaultModel
    {
        public ChildModel Child { get; } = new() { Existing = 1 };

        public List<int> Numbers { get; } = [1, 2];
    }

    private sealed class PopulateViaOptionsModel
    {
        public ChildModel Child { get; } = new() { Existing = 1 };

        public List<int> Numbers { get; } = [1, 2];
    }

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    private sealed class PopulateViaTypeAttributeModel
    {
        public ChildModel Child { get; } = new() { Existing = 1 };

        [YamlObjectCreationHandling(YamlObjectCreationHandling.Replace)]
        public List<int> Numbers { get; } = [1, 2];
    }

    private sealed class PopulateStructModel
    {
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public StructChildModel Child { get; set; } = new() { Existing = 1 };
    }

    private sealed class ReadOnlyPopulateStructModel
    {
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public StructChildModel Child { get; } = new() { Existing = 1 };
    }

    [Fact]
    public void ReadOnlyMembers_ReplaceByDefault()
    {
        var yaml = """
            Child:
              Added: 2
            Numbers:
              - 3
              - 4
            """;

        var model = YamlSerializer.Deserialize<ReplaceByDefaultModel>(yaml);

        Assert.NotNull(model);
        Assert.Equal(1, model.Child.Existing);
        Assert.Equal(0, model.Child.Added);
        Assert.Equal(new[] { 1, 2 }, model.Numbers);
    }

    [Fact]
    public void PreferredObjectCreationHandlingPopulate_PopulatesReadOnlyMembers()
    {
        var yaml = """
            Child:
              Added: 2
            Numbers:
              - 3
              - 4
            """;

        var model = YamlSerializer.Deserialize<PopulateViaOptionsModel>(
            yaml,
            new YamlSerializerOptions
            {
                PreferredObjectCreationHandling = YamlObjectCreationHandling.Populate,
            });

        Assert.NotNull(model);
        Assert.Equal(1, model.Child.Existing);
        Assert.Equal(2, model.Child.Added);
        Assert.Equal(new[] { 1, 2, 3, 4 }, model.Numbers);
    }

    // The current value of a member needs the instance, which a parameterized constructor creates once its keys are read
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_WithAParameterizedConstructor(bool useSourceGeneration)
    {
        const string Yaml = "Numbers: [3]\nReadOnly: [4]\nReplaced: [5]\nName: a\nother: 1\n";

        var value = Read<PopulateWithConstructorModel>(Yaml, useSourceGeneration)!;
        Assert.Equal("a", value.Name);
        Assert.Equal([1, 2, 3], value.Numbers);
        Assert.Equal([1, 4], value.ReadOnly);
        Assert.Equal([5], value.Replaced);
        Assert.Equal(["other"], value.Extra.Keys);

        value = Read<PopulateWithConstructorModel>(Yaml, useSourceGeneration, new YamlSerializerOptions { PreferredObjectCreationHandling = YamlObjectCreationHandling.Populate })!;
        Assert.Equal([1, 5], value.Replaced);

        value = Read<PopulateWithConstructorModel>("<<: {Numbers: [3], Name: a}\n", useSourceGeneration, new YamlSerializerOptions { Schema = YamlSchemaKind.Extended })!;
        Assert.Equal([1, 2, 3], value.Numbers);
    }

    [Theory]
    [InlineData(false, YamlDuplicateKeyHandling.LastWins, new[] { 1, 2, 4 })]
    [InlineData(true, YamlDuplicateKeyHandling.LastWins, new[] { 1, 2, 4 })]
    [InlineData(false, YamlDuplicateKeyHandling.FirstWins, new[] { 1, 2, 3 })]
    [InlineData(true, YamlDuplicateKeyHandling.FirstWins, new[] { 1, 2, 3 })]
    public void Populate_WithAParameterizedConstructorAndADuplicatedKey(bool useSourceGeneration, YamlDuplicateKeyHandling duplicateKeyHandling, int[] expected)
    {
        var options = new YamlSerializerOptions { DuplicateKeyHandling = duplicateKeyHandling };
        var value = Read<PopulateWithConstructorModel>("Numbers: [3]\nNumbers: [4]\nName: a\n", useSourceGeneration, options)!;

        Assert.Equal(expected, value.Numbers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_WithAParameterizedConstructor_ReportsTheErrorAtItsPosition(bool useSourceGeneration)
    {
        var exception = Assert.Throws<YamlException>(() => Read<PopulateWithConstructorModel>("Name: a\nNumbers: [x]\nother: 1\n", useSourceGeneration));

        Assert.Equal(1, exception.Start.Line);
        Assert.Equal(10, exception.Start.Column);
    }

    // The init-only members are set once the instance exists, so their current value can be populated too
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_InitOnlyMemberWithAParameterizedConstructor(bool useSourceGeneration)
    {
        var value = Read<PopulateInitOnlyModel>("Numbers: [3]\nRequired: [4]\nName: a\nother: 1\n", useSourceGeneration)!;

        Assert.Equal("a", value.Name);
        Assert.Equal([1, 2, 3], value.Numbers);
        Assert.Equal([1, 4], value.Required);
        Assert.Equal(["other"], value.Extra.Keys);
    }

    // The key of the mapping wins over the merged one, wherever the merge key is
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Populate_WithAParameterizedConstructor_ExplicitKeyReplacesTheMergedOne(bool useSourceGeneration, bool mergeFirst)
    {
        var options = new YamlSerializerOptions { Schema = YamlSchemaKind.Extended };
        var yaml = (mergeFirst ? "<<: {Numbers: [3]}\nNumbers: [4]\n" : "Numbers: [4]\n<<: {Numbers: [3]}\n") + "Name: a\n";

        Assert.Equal([1, 2, 4], Read<PopulateWithConstructorModel>(yaml, useSourceGeneration, options)!.Numbers);
    }

    // The merged mapping also gives the value of a parameter
    [Theory]
    [InlineData("<<: {Items: [[1]], Values: [2]}\nItems: [[3]]\n", 2)]
    [InlineData("Items: [[3]]\n<<: {Items: [[1]], Values: [2]}\n", 2)]
    [InlineData("<<: {Items: [[1]], Values: [2]}\nItems: [[3]]\nValues: [4]\n", 4)]
    [InlineData("<<: {<<: {Items: [], Values: [2]}}\nItems: [[3]]\n", 2)]
    public void Populate_WithAParameterizedConstructor_MergedParameter(string yaml, int expectedValue)
    {
        foreach (var useSourceGeneration in new[] { false, true })
        {
            var value = Read<PopulateNestedWithConstructorModel>(yaml, useSourceGeneration)!;
            Assert.Equal([3], Assert.Single(value.Items));
            Assert.Equal([expectedValue], value.Values);

            // A parameter rejects a value of another type, merged or not
            var exception = Assert.Throws<YamlException>(() => Read<PopulateNestedWithConstructorModel>(yaml.Replace("Values: [", "Name: [", StringComparison.Ordinal), useSourceGeneration));
            Assert.Contains("Expected a Scalar token", exception.Message, StringComparison.Ordinal);
        }
    }

    // The alias is read after the node of its anchor
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_WithAParameterizedConstructor_KeepsTheReferences(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
        var value = Read<PopulateWithConstructorModel>("Name: a\nNumbers: &n [3]\nReplaced: *n\n", useSourceGeneration, options)!;

        Assert.Equal([1, 2, 3], value.Numbers);
        Assert.Same(value.Numbers, value.Replaced);
    }

    // The items added to the current value cannot be removed, so the value of a key that another one replaces is not read into it
    [Theory]
    [InlineData("<<: {Numbers: [3]}\nNumbers: [4]\n", new[] { 1, 2, 4 })]
    [InlineData("Numbers: [4]\n<<: {Numbers: [3]}\n", new[] { 1, 2, 4 })]
    [InlineData("<<: {Numbers: [3]}\n", new[] { 1, 2, 3 })]
    [InlineData("<<: [{Numbers: [3]}, {Numbers: [5]}]\n", new[] { 1, 2, 3 })]
    [InlineData("<<: [{Numbers: [3]}, {Numbers: [5]}]\nNumbers: [4]\n", new[] { 1, 2, 4 })]
    [InlineData("<<: {<<: {Numbers: [3]}, Numbers: [5]}\n", new[] { 1, 2, 5 })]
    [InlineData("<<: {Numbers: [5], <<: {Numbers: [3]}}\n", new[] { 1, 2, 5 })]
    [InlineData("<<: {<<: {Numbers: [3]}, Numbers: [5]}\nNumbers: [4]\n", new[] { 1, 2, 4 })]
    [InlineData("<<: {Numbers: ~}\nNumbers: [4]\n", new[] { 1, 2, 4 })]
    [InlineData("<<: {Numbers: [x]}\nNumbers: [4]\n", new[] { 1, 2, 4 })]
    public void Populate_ExplicitKeyReplacesTheMergedOne(string yaml, int[] expected)
    {
        foreach (var useSourceGeneration in new[] { false, true })
        {
            var options = new YamlSerializerOptions { Schema = YamlSchemaKind.Extended };
            Assert.Equal(expected, Read<PopulateModel>(yaml, useSourceGeneration, options)!.Numbers);
            Assert.Equal(expected, Read<PopulateWithConstructorModel>(yaml + "Name: a\n", useSourceGeneration, options)!.Numbers);

            // The nested object is populated instead of created
            var nested = Read<PopulateModel>("Child: {" + yaml.TrimEnd('\n').Replace("\n", ", ", StringComparison.Ordinal) + "}\n", useSourceGeneration, options)!;
            Assert.Equal(expected, nested.Child.Numbers);
            Assert.Equal(1, nested.Child.Value);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_ExplicitKeyReplacesTheMergedOne_MemberKinds(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { Schema = YamlSchemaKind.Extended };
        var value = Read<PopulateModel>("<<: {ReadOnly: [2], Map: {b: 2}, Child: {Value: 5}, Replaced: [2]}\nReadOnly: [3]\nMap: {c: 3}\nChild: {Numbers: [3]}\nReplaced: [3]\n", useSourceGeneration, options)!;

        Assert.Equal([1, 3], value.ReadOnly);
        Assert.Equal(["a", "c"], value.Map.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(1, value.Child.Value);
        Assert.Equal([1, 2, 3], value.Child.Numbers);
        Assert.Equal([3], value.Replaced);

        options = options with { PreferredObjectCreationHandling = YamlObjectCreationHandling.Populate };
        value = Read<PopulateModel>("<<: {Replaced: [2]}\nReplaced: [3]\n", useSourceGeneration, options)!;
        Assert.Equal([1, 3], value.Replaced);
    }

    [Theory]
    [InlineData(false, YamlDuplicateKeyHandling.LastWins, new[] { 1, 2, 4 })]
    [InlineData(true, YamlDuplicateKeyHandling.LastWins, new[] { 1, 2, 4 })]
    [InlineData(false, YamlDuplicateKeyHandling.FirstWins, new[] { 1, 2, 3 })]
    [InlineData(true, YamlDuplicateKeyHandling.FirstWins, new[] { 1, 2, 3 })]
    public void Populate_WithADuplicatedKey(bool useSourceGeneration, YamlDuplicateKeyHandling duplicateKeyHandling, int[] expected)
    {
        var options = new YamlSerializerOptions { DuplicateKeyHandling = duplicateKeyHandling, Schema = YamlSchemaKind.Extended };

        Assert.Equal(expected, Read<PopulateModel>("Numbers: [3]\nNumbers: [4]\n", useSourceGeneration, options)!.Numbers);
        Assert.Equal(expected, Read<PopulateModel>("Child: {Numbers: [3], Numbers: [4]}\n", useSourceGeneration, options)!.Child.Numbers);
        Assert.Equal(expected, Read<PopulateModel>("<<: {Numbers: [3], Numbers: [4]}\n", useSourceGeneration, options)!.Numbers);
    }

    // The members and the extension data that follow a merged value can refer to its anchors
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_MergedValue_KeepsTheReferences(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, Schema = YamlSchemaKind.Extended };
        var value = Read<PopulateModel>("<<: {Numbers: &n [3]}\nReplaced: *n\nother: *n\n", useSourceGeneration, options)!;
        Assert.Equal([1, 2, 3], value.Numbers);
        Assert.Same(value.Numbers, value.Replaced);
        Assert.Same(value.Numbers, value.Extra["other"]);

        value = Read<PopulateModel>("Extra: &b {Numbers: [3], Replaced: [5]}\n<<: *b\nNumbers: [4]\n", useSourceGeneration, options)!;
        Assert.Equal([1, 2, 4], value.Numbers);
        Assert.Equal([5], value.Replaced);
    }

    // The nodes that follow a value read later can use its anchors again
    [Theory]
    [InlineData("First: &a [1]\nItems: [*a]\nignored: &a 2\n")]
    [InlineData("First: &a [1]\nItems: [*a]\nignored: &a [2]\n")]
    [InlineData("First: &a [1]\nItems: [*a]\nname: &a b\n")]
    [InlineData("First: &a [1]\nItems: [*a]\nValues: &a [2]\n")]
    [InlineData("First: &a [1]\nItems: [[3]]\nItems: [*a]\nValues: &a [2]\n")]
    public void Populate_AliasReadLater_RefersToTheNodeBeforeIt(string yaml)
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins };
        foreach (var useSourceGeneration in new[] { false, true })
        {
            var value = Read<PopulateNestedModel>(yaml, useSourceGeneration, options)!;
            Assert.Equal([1], Assert.Single(value.Items));
            Assert.Same(value.First, value.Items[0]);

            var constructed = Read<PopulateNestedWithConstructorModel>(yaml, useSourceGeneration, options)!;
            Assert.Equal([1], Assert.Single(constructed.Items));
            Assert.Same(constructed.First, constructed.Items[0]);
        }
    }

    [Theory]
    [InlineData("Items: [*a]\nValues: &a [2]\n")]
    [InlineData("Items: [*a]\nname: &a b\n")]
    public void Populate_AliasReadLater_DoesNotReferToTheNodeAfterIt(string yaml)
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
        foreach (var useSourceGeneration in new[] { false, true })
        {
            Assert.Throws<YamlException>(() => Read<PopulateNestedModel>(yaml, useSourceGeneration, options));
            Assert.Throws<YamlException>(() => Read<PopulateNestedWithConstructorModel>(yaml, useSourceGeneration, options));
        }
    }

    // An alias to an anchor of the same value, whose name is used again by a value that is read before
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_AliasReadLater_RefersToTheNodeOfTheSameValue(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
        var value = Read<PopulateNestedWithConstructorModel>("Items: [&a [1], *a]\nValues: &a [2]\n", useSourceGeneration, options)!;

        Assert.HasCount(2, value.Items);
        Assert.Equal([1], value.Items[0]);
        Assert.Same(value.Items[0], value.Items[1]);
        Assert.Equal([2], value.Values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_ReplacedMergedValue_CanBeReferenced(bool useSourceGeneration)
    {
        const string Yaml = "<<: {Numbers: &n [3]}\nNumbers: [4]\nReplaced: *n\n";
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, Schema = YamlSchemaKind.Extended };

        var value = Read<PopulateModel>(Yaml, useSourceGeneration, options)!;
        Assert.Equal([1, 2, 4], value.Numbers);
        Assert.Equal([3], value.Replaced);

        var constructed = Read<PopulateWithConstructorModel>(Yaml + "Name: a\n", useSourceGeneration, options)!;
        Assert.Equal([1, 2, 4], constructed.Numbers);
        Assert.Equal([3], constructed.Replaced);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Populate_MergedValue_ReportsTheErrorAtItsPosition(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { Schema = YamlSchemaKind.Extended };
        var exception = Assert.Throws<YamlException>(() => Read<PopulateModel>("<<: {Numbers: [x]}\nother: 1\n", useSourceGeneration, options));

        Assert.Equal(0, exception.Start.Line);
        Assert.Equal(15, exception.Start.Column);
    }

    private static T? Read<T>(string yaml, bool useSourceGeneration, YamlSerializerOptions? options = null)
    {
        options ??= new YamlSerializerOptions();
        return useSourceGeneration ? YamlSerializer.Deserialize<T>(yaml, new PopulateWithConstructorContext(options)) : YamlSerializer.Deserialize<T>(yaml, options);
    }

    [Fact]
    public void YamlObjectCreationHandlingAttribute_OnTypeCanPopulate_AndPropertyCanOverrideToReplace()
    {
        var yaml = """
            Child:
              Added: 2
            Numbers:
              - 3
              - 4
            """;

        var model = YamlSerializer.Deserialize<PopulateViaTypeAttributeModel>(yaml);

        Assert.NotNull(model);
        Assert.Equal(1, model.Child.Existing);
        Assert.Equal(2, model.Child.Added);
        Assert.Equal(new[] { 1, 2 }, model.Numbers);
    }

    [Fact]
    public void Populate_OnStructPropertyWithSetter_ModifiesCopyAndAssignsBack()
    {
        var yaml = """
            Child:
              Added: 2
            """;

        var model = YamlSerializer.Deserialize<PopulateStructModel>(yaml);

        Assert.NotNull(model);
        Assert.Equal(1, model.Child.Existing);
        Assert.Equal(2, model.Child.Added);
    }

    [Fact]
    public void Populate_OnReadOnlyStructProperty_Throws()
    {
        var yaml = """
            Child:
              Added: 2
            """;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<ReadOnlyPopulateStructModel>(yaml));
        Assert.IsType<InvalidOperationException>(exception.InnerException);

        Assert.Contains("value type", exception.Message);
        Assert.Contains("doesn't have a setter", exception.Message);
    }
}

#pragma warning disable MA0048 // File name must match type name
internal sealed class PopulateWithConstructorModel(string name)
{
    public string Name { get; } = name;

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<int> Numbers { get; set; } = [1, 2];

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<int> ReadOnly { get; } = [1];

    public List<int> Replaced { get; set; } = [1];

    [YamlExtensionData]
    public Dictionary<string, object?> Extra { get; set; } = [];
}

internal sealed class PopulateModel
{
    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<int> Numbers { get; set; } = [1, 2];

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<int> ReadOnly { get; } = [1];

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public Dictionary<string, int> Map { get; set; } = new(StringComparer.Ordinal) { ["a"] = 1 };

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public PopulateChildModel Child { get; set; } = new() { Value = 1 };

    public List<int> Replaced { get; set; } = [1];

    [YamlExtensionData]
    public Dictionary<string, object?> Extra { get; set; } = [];
}

internal sealed class PopulateNestedModel
{
    public List<int>? First { get; set; }

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<List<int>> Items { get; set; } = [];

    public List<int>? Values { get; set; }
}

internal sealed class PopulateNestedWithConstructorModel(string? name = null, List<int>? values = null)
{
    public string? Name { get; } = name;

    public List<int>? Values { get; } = values;

    public List<int>? First { get; set; }

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<List<int>> Items { get; set; } = [];
}

internal sealed class PopulateChildModel
{
    public int Value { get; set; }

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<int> Numbers { get; set; } = [1, 2];
}

internal sealed class PopulateInitOnlyModel(string name)
{
    public string Name { get; } = name;

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<int> Numbers { get; init; } = [1, 2];

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public required List<int> Required { get; init; } = [1];

    [YamlExtensionData]
    public Dictionary<string, object?> Extra { get; init; } = [];
}

[YamlSerializable(typeof(PopulateModel))]
[YamlSerializable(typeof(PopulateNestedModel))]
[YamlSerializable(typeof(PopulateNestedWithConstructorModel))]
[YamlSerializable(typeof(PopulateInitOnlyModel))]
[YamlSerializable(typeof(PopulateWithConstructorModel))]
internal sealed partial class PopulateWithConstructorContext : YamlSerializerContext
{
    public PopulateWithConstructorContext()
    {
    }

    public PopulateWithConstructorContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
