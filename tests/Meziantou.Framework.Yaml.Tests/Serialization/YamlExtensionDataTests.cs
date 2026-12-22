using System.Collections.Immutable;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlExtensionDataTests
{
    [Fact]
    public void ReadmeExample_ExtensionData()
    {
        #region YamlExtensionDataAttribute_Deserialize
        var product = YamlSerializer.Deserialize<Product>("Id: 1\nColor: red\n");

        Assert.Equal(1, product!.Id);
        Assert.Equal("red", product.Extra!["Color"]);
        Assert.Equal("Id: 1\nColor: red\n", YamlSerializer.Serialize(product)); // written back
        #endregion
    }

    #region YamlExtensionDataAttribute_Usage
    internal sealed class Product
    {
        public int Id { get; set; }

        [YamlExtensionData]
        public IReadOnlyDictionary<string, object?>? Extra { get; set; }
    }
    #endregion

    [Fact]
    public void Deserialize_CapturesUnknownKeysIntoDictionary()
    {
        var value = YamlSerializer.Deserialize<DictionaryExtensionDataModel>("A: 1\nB: 2\nC: test\n")!;

        Assert.Equal(1, value.A);
        Assert.Equal(2L, value.Extra["B"]);
        Assert.Equal("test", value.Extra["C"]);
    }

    // The key names a member: as extension data, it would be written a second time
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_ReadOnlyMemberIsNotExtensionData(bool useSourceGeneration)
    {
        const string Yaml = "Computed: 1\nOther: 2\nNull: null\n";

        var value = Read<ReadOnlyMemberExtensionDataModel>(Yaml, useSourceGeneration)!;
        Assert.Equal(["Other"], value.Extra.Keys);
        Assert.Equal(["Other"], Read<ReadOnlyMemberExtensionDataModel>("<<: {Computed: 1, Other: 2}\n", useSourceGeneration, new YamlSerializerOptions { Schema = YamlSchemaKind.Extended })!.Extra.Keys);

        var parameterized = Read<ReadOnlyMemberExtensionDataParameterModel>("Name: a\n" + Yaml, useSourceGeneration)!;
        Assert.Equal(["Other"], parameterized.Extra.Keys);
        Assert.Equal(["Other"], Read<ReadOnlyMemberExtensionDataParameterModel>("<<: {Name: a, Computed: 1, Other: 2}\n", useSourceGeneration, new YamlSerializerOptions { Schema = YamlSchemaKind.Extended })!.Extra.Keys);
    }

    // The entry of a key is found with the index of the mapping, instead of comparing the key with those of the other entries
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_ManyKeysIntoYamlMapping_KeepsTheLastValueOfAKey(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins };
        var yaml = string.Concat(Enumerable.Range(0, 2000).Select(i => $"key{i}: {i}\n")) + "key5: last\n";

        foreach (var extra in new[] { Read<MappingExtensionDataContextModel>(yaml, useSourceGeneration, options)!.Extra!, Read<MappingExtensionDataParameterModel>("Name: a\n" + yaml, useSourceGeneration, options)!.Extra! })
        {
            Assert.HasCount(2000, extra);
            Assert.Equal("last", ((YamlValue)extra["key5"]!).Value);
            Assert.Equal("key5", ((YamlValue)extra[5].Key).Value);
            Assert.Equal("1999", ((YamlValue)extra["key1999"]!).Value);
        }
    }

    private static T? Read<T>(string yaml, bool useSourceGeneration, YamlSerializerOptions? options = null)
    {
        options ??= new YamlSerializerOptions();
        return useSourceGeneration ? YamlSerializer.Deserialize<T>(yaml, new ExtensionDataMemberContext(options)) : YamlSerializer.Deserialize<T>(yaml, options);
    }

    [Fact]
    public void Serialize_EmitsExtensionDataDictionaryEntries()
    {
        var value = new DictionaryExtensionDataModel
        {
            A = 1,
            Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["B"] = 2, ["C"] = "test" },
        };

        var yaml = YamlSerializer.Serialize(value);

        Assert.Contains("A: 1", yaml);
        Assert.Contains("B: 2", yaml);
        Assert.Contains("C: test", yaml);
    }

    [Fact]
    public void Deserialize_CreatesNullableExtensionDataDictionaryOnDemand()
    {
        var value = YamlSerializer.Deserialize<NullableDictionaryExtensionDataModel>("Known: 1\nExtraA: 2\nExtraB: null\n")!;

        Assert.Equal(1, value.Known);
        Assert.NotNull(value.Extra);
        Assert.Equal(2L, value.Extra["ExtraA"]);
        Assert.Null(value.Extra["ExtraB"]);
    }

    [Fact]
    public void Deserialize_LeavesNullableExtensionDataDictionaryNullWhenNoExtraKeys()
    {
        var value = YamlSerializer.Deserialize<NullableDictionaryExtensionDataModel>("Known: 1\n")!;

        Assert.Equal(1, value.Known);
        Assert.Null(value.Extra);
    }

    [Fact]
    public void Serialize_DoesNotEmitNullableExtensionDataDictionaryWhenNull()
    {
        var value = new NullableDictionaryExtensionDataModel { Known = 1, Extra = null };
        var yaml = YamlSerializer.Serialize(value);

        Assert.Contains("Known: 1", yaml);
        Assert.DoesNotContain("Extra:", yaml);
    }

    [Fact]
    public void Deserialize_JsonExtensionDataAttribute_IsRecognized()
    {
        var value = YamlSerializer.Deserialize<JsonDictionaryExtensionDataModel>("A: 1\nB: 2\n")!;

        Assert.Equal(1, value.A);
        Assert.Equal(2L, value.Extra["B"]);
    }

    [Fact]
    public void Deserialize_CapturesUnknownKeysIntoYamlMapping()
    {
        var value = YamlSerializer.Deserialize<MappingExtensionDataModel>("A: 1\nB: 2\n")!;

        Assert.Equal(1, value.A);

        YamlNode? captured = null;
        foreach (var pair in value.Extra)
        {
            if (pair.Key is YamlValue keyValue && keyValue.Value == "B")
            {
                captured = pair.Value;
                break;
            }
        }

        Assert.NotNull(captured);
        Assert.IsType(typeof(YamlValue), captured);
        Assert.Equal("2", ((YamlValue)captured!).Value);
    }

    [Fact]
    public void Serialize_EmitsExtensionDataMappingEntries()
    {
        var value = new MappingExtensionDataModel
        {
            A = 1,
            Extra = new YamlMapping(),
        };

        value.Extra.Add(new YamlValue("B"), new YamlValue(2));

        var yaml = YamlSerializer.Serialize(value);

        Assert.Contains("A: 1", yaml);
        Assert.Contains("B:", yaml);
        Assert.Contains("2", yaml);
    }

    [Fact]
    public void Deserialize_CapturesUnknownKeysIntoReadOnlyDictionary()
    {
        var value = YamlSerializer.Deserialize<ReadOnlyDictionaryExtensionDataModel>("A: 1\nB: 2\nC: test\n")!;

        Assert.Equal(1, value.A);
        Assert.NotNull(value.Extra);
        Assert.Equal(2L, value.Extra["B"]);
        Assert.Equal("test", value.Extra["C"]);
    }

    [Fact]
    public void Deserialize_LeavesReadOnlyDictionaryUntouchedWhenNoExtraKeys()
    {
        var value = YamlSerializer.Deserialize<ReadOnlyDictionaryExtensionDataModel>("A: 1\n")!;

        Assert.Equal(1, value.A);
        Assert.Null(value.Extra);
    }

    [Fact]
    public void Deserialize_CopiesExistingEntriesIntoReadOnlyDictionary()
    {
        var value = YamlSerializer.Deserialize<PrePopulatedReadOnlyDictionaryExtensionDataModel>("A: 1\nB: 2\n")!;

        Assert.Equal(1, value.A);
        Assert.Equal("kept", value.Extra["Existing"]);
        Assert.Equal(2L, value.Extra["B"]);
    }

    [Fact]
    public void Serialize_EmitsReadOnlyDictionaryExtensionDataEntries()
    {
        var value = new ReadOnlyDictionaryExtensionDataModel
        {
            A = 1,
            Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["B"] = 2, ["C"] = "test" },
        };

        var yaml = YamlSerializer.Serialize(value);

        Assert.Contains("A: 1", yaml);
        Assert.Contains("B: 2", yaml);
        Assert.Contains("C: test", yaml);
    }

    [Fact]
    public void Serialize_EmitsReadOnlyDictionaryExtensionDataEntriesFromImmutableDictionary()
    {
        var value = new ReadOnlyDictionaryExtensionDataModel
        {
            A = 1,
            Extra = ImmutableDictionary<string, object?>.Empty.Add("B", 2),
        };

        var yaml = YamlSerializer.Serialize(value);

        Assert.Contains("A: 1", yaml);
        Assert.Contains("B: 2", yaml);
    }

    [Fact]
    public void Deserialize_CapturesUnknownKeysIntoReadOnlyDictionaryOfYamlNode()
    {
        var value = YamlSerializer.Deserialize<ReadOnlyNodeDictionaryExtensionDataModel>("A: 1\nB: 2\n")!;

        Assert.Equal(1, value.A);
        Assert.NotNull(value.Extra);
        Assert.Equal("2", Assert.IsType<YamlValue>(value.Extra["B"]).Value);
    }

    [Fact]
    public void Deserialize_SetsReadOnlyDictionaryOnInitOnlyMember()
    {
        var value = YamlSerializer.Deserialize<InitOnlyReadOnlyDictionaryExtensionDataModel>("A: 1\nB: 2\n")!;

        Assert.Equal(1, value.A);
        Assert.NotNull(value.Extra);
        Assert.Equal(2L, value.Extra["B"]);
    }

    [Fact]
    public void Deserialize_ThrowsWhenReadOnlyDictionaryMemberCannotBeAssigned()
    {
        var exception = Assert.ThrowsAny<Exception>(() => YamlSerializer.Deserialize<GetOnlyReadOnlyDictionaryExtensionDataModel>("A: 1\nB: 2\n"));

        var message = exception.Message + exception.InnerException?.Message;
        Assert.Contains("Extra", message);
    }

    private sealed class DictionaryExtensionDataModel
    {
        public int A { get; set; }

        [YamlExtensionData]
        public Dictionary<string, object?> Extra { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class NullableDictionaryExtensionDataModel
    {
        public int Known { get; set; }

        [YamlExtensionData]
        public Dictionary<string, object?>? Extra { get; set; }
    }

    private sealed class JsonDictionaryExtensionDataModel
    {
        public int A { get; set; }

        [YamlExtensionData]
        public Dictionary<string, object?> Extra { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class MappingExtensionDataModel
    {
        public int A { get; set; }

        [YamlExtensionData]
        public YamlMapping Extra { get; set; } = new();
    }

    private sealed class ReadOnlyDictionaryExtensionDataModel
    {
        public int A { get; set; }

        [YamlExtensionData]
        public IReadOnlyDictionary<string, object?>? Extra { get; set; }
    }

#pragma warning disable CA1859 // The declared type must stay 'IReadOnlyDictionary<,>' as this is what the test covers
    private sealed class PrePopulatedReadOnlyDictionaryExtensionDataModel
    {
        public int A { get; set; }

        [YamlExtensionData]
        public IReadOnlyDictionary<string, object?> Extra { get; set; } = ImmutableDictionary<string, object?>.Empty.Add("Existing", "kept");
    }
#pragma warning restore CA1859

    private sealed class ReadOnlyNodeDictionaryExtensionDataModel
    {
        public int A { get; set; }

        [YamlExtensionData]
        public IReadOnlyDictionary<string, YamlNode>? Extra { get; set; }
    }

    private sealed class InitOnlyReadOnlyDictionaryExtensionDataModel
    {
        public int A { get; init; }

        [YamlExtensionData]
        public IReadOnlyDictionary<string, object?>? Extra { get; init; }
    }

    private sealed class GetOnlyReadOnlyDictionaryExtensionDataModel
    {
        public int A { get; set; }

        [YamlExtensionData]
        public IReadOnlyDictionary<string, object?>? Extra { get; }
    }
}

#pragma warning disable MA0048 // File name must match type name
internal sealed class ReadOnlyMemberExtensionDataModel
{
    public int Computed { get; } = 42;

    public string? Null { get; }

    [YamlExtensionData]
    public Dictionary<string, object?> Extra { get; set; } = [];
}

internal sealed class ReadOnlyMemberExtensionDataParameterModel(string name)
{
    public string Name { get; } = name;

    public int Computed { get; } = 42;

    public string? Null { get; }

    [YamlExtensionData]
    public Dictionary<string, object?> Extra { get; set; } = [];
}

internal sealed class MappingExtensionDataContextModel
{
    [YamlExtensionData]
    public YamlMapping? Extra { get; set; }
}

internal sealed class MappingExtensionDataParameterModel(string name)
{
    public string Name { get; } = name;

    [YamlExtensionData]
    public YamlMapping? Extra { get; set; }
}

[YamlSerializable(typeof(ReadOnlyMemberExtensionDataModel))]
[YamlSerializable(typeof(ReadOnlyMemberExtensionDataParameterModel))]
[YamlSerializable(typeof(MappingExtensionDataContextModel))]
[YamlSerializable(typeof(MappingExtensionDataParameterModel))]
internal sealed partial class ExtensionDataMemberContext : YamlSerializerContext
{
    public ExtensionDataMemberContext()
    {
    }

    public ExtensionDataMemberContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
