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
