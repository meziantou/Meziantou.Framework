#pragma warning disable MA0048 // File name must match type name
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.AotTests;

public sealed class YamlSerializerAotTests
{
    [Fact]
    public void RoundTrip()
    {
        var typeInfo = SmokeYamlContext.Default.SmokeConfig;
        var yaml = YamlSerializer.Serialize(new SmokeConfig { Name = "aot", Enabled = true }, typeInfo);

        var model = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(model);
        Assert.Equal("aot", model.Name);
        Assert.True(model.Enabled);
    }

    // Non-public members and constructors are reached through [UnsafeAccessor] stubs, which NativeAOT supports.
    [Fact]
    public void NonPublicMembersAndConstructor()
    {
        var typeInfo = SmokeYamlContext.Default.SmokeRestrictedConfig;
        var restricted = YamlSerializer.Deserialize("name: aot\nretries: 3\n", typeInfo);
        Assert.NotNull(restricted);
        Assert.Equal("aot", restricted.GetName());
        Assert.Equal(3, restricted.Retries);

        var yaml = YamlSerializer.Serialize(restricted, typeInfo);
        Assert.Contains("name: aot", yaml, StringComparison.Ordinal);
        Assert.Contains("retries: 3", yaml, StringComparison.Ordinal);
    }

    // Members of a generic type are reached through a generic accessor class mirroring the type constraints.
    [Fact]
    public void NonPublicMembersOfGenericType()
    {
        var typeInfo = SmokeYamlContext.Default.SmokeGenericConfigSmokeConfig;
        var generic = YamlSerializer.Deserialize("name: generic\n", typeInfo);
        Assert.NotNull(generic);
        Assert.Equal("generic", generic.GetName());

        var yaml = YamlSerializer.Serialize(generic, typeInfo);
        Assert.Contains("name: generic", yaml, StringComparison.Ordinal);
    }

    // The init-only members are set through [UnsafeAccessor] stubs once the constructor is called
    [Fact]
    public void ConstructorAndInitMembers()
    {
        var typeInfo = SmokeYamlContext.Default.SmokeInitConfig;
        var model = YamlSerializer.Deserialize("Id: 1\nName: aot\n", typeInfo);
        Assert.NotNull(model);
        Assert.Equal(1, model.Id);
        Assert.Equal("aot", model.Name);
        Assert.Equal(5, model.Retries);

        var generic = YamlSerializer.Deserialize("Id: 1\nValue:\n  Name: aot\n", SmokeYamlContext.Default.SmokeGenericInitConfigSmokeConfig);
        Assert.NotNull(generic);
        Assert.Equal(1, generic.Id);
        Assert.Equal("aot", generic.Value.Name);

        var structure = YamlSerializer.Deserialize("Id: 1\nRetries: 3\n", SmokeYamlContext.Default.SmokeInitStruct);
        Assert.Equal(1, structure.Id);
        Assert.Equal(3, structure.Retries);
    }

    // The elements of collections, the values of dictionaries, and populated members are objects of
    // generated types: they must not need the reflection-based converters
    [Fact]
    public void NestedObjects()
    {
        var typeInfo = SmokeYamlContext.Default.SmokeContainer;
        const string Yaml = """
            Items:
            - Name: a
              Enabled: true
            Array:
            - Name: b
            ByName:
              c:
                Name: c
            Populated:
              Enabled: true
            """;

        var model = YamlSerializer.Deserialize(Yaml, typeInfo);
        Assert.NotNull(model);
        Assert.Equal("a", Assert.Single(model.Items).Name);
        Assert.True(model.Items[0].Enabled, "Items");
        Assert.Equal("b", Assert.Single(model.Array).Name);
        Assert.Equal("c", model.ByName["c"].Name);
        Assert.Equal("default", model.Populated.Name);
        Assert.True(model.Populated.Enabled, "Populated");

        var roundTripped = YamlSerializer.Deserialize(YamlSerializer.Serialize(model, typeInfo), typeInfo);
        Assert.NotNull(roundTripped);
        Assert.Equal("a", roundTripped.Items[0].Name);
        Assert.Equal("b", roundTripped.Array[0].Name);
        Assert.Equal("c", roundTripped.ByName["c"].Name);
        Assert.True(roundTripped.Populated.Enabled, "Populated round trip");
    }

    // The entries of a merged mapping are read once and shared through generic methods of the reader
    [Fact]
    public void MergeKeys()
    {
        const string Yaml = """
            Base: &base { Name: 1, Retries: 2 }
            Middle: &middle { <<: *base, Retries: 3 }
            First: { <<: *middle, Enabled: 4 }
            Second: { <<: [*middle, *base], Name: 5 }
            """;
        var numbers = YamlSerializer.Deserialize(Yaml, SmokeMergeYamlContext.Default.DictionaryStringDictionaryStringInt32);
        Assert.NotNull(numbers);
        Assert.Equal(1, numbers["First"]["Name"]);
        Assert.Equal(3, numbers["First"]["Retries"]);
        Assert.Equal(4, numbers["First"]["Enabled"]);
        Assert.Equal(5, numbers["Second"]["Name"]);
        Assert.Equal(3, numbers["Second"]["Retries"]);

        var objects = YamlSerializer.Deserialize("""
            a: &a { Name: first, Enabled: true }
            b: &b { <<: *a, Name: second }
            c: { <<: *b }
            d: { <<: *b, Enabled: false }
            """, SmokeMergeYamlContext.Default.DictionaryStringSmokeConfig);
        Assert.NotNull(objects);
        Assert.Equal("second", objects["c"].Name);
        Assert.True(objects["c"].Enabled);
        Assert.Equal("second", objects["d"].Name);
        Assert.False(objects["d"].Enabled);
    }

    // The AOT compiler ignores #pragma: only these attributes suppress its warnings
    [Fact]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The test checks that the reflection-based API fails")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The test checks that the reflection-based API fails")]
    public void ReflectionIsDisabled()
    {
        Assert.False(YamlSerializer.IsReflectionEnabledByDefault);
        Assert.Throws<InvalidOperationException>(() => YamlSerializer.Deserialize<SmokeConfig>("name: aot\n"));
    }
}

internal sealed class SmokeConfig
{
    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; }
}

internal sealed class SmokeRestrictedConfig
{
#pragma warning disable IDE0051 // Remove unused private member
    [YamlConstructor]
    private SmokeRestrictedConfig(int retries) => Retries = retries;
#pragma warning restore IDE0051

#pragma warning disable IDE0044 // Add readonly modifier
    [YamlInclude]
    [YamlPropertyName("name")]
    private string _name = string.Empty;
#pragma warning restore IDE0044

    [YamlPropertyName("retries")]
    public int Retries { get; }

    public string GetName() => _name;
}

internal sealed class SmokeGenericConfig<T>
    where T : notnull, new()
{
#pragma warning disable IDE0044 // Add readonly modifier
    [YamlInclude]
    [YamlPropertyName("name")]
    private string _name = string.Empty;
#pragma warning restore IDE0044

    public string GetName() => _name;
}

internal sealed class SmokeInitConfig(int id)
{
    public int Id { get; } = id;

    public required string Name { get; init; }

    public int Retries { get; init; } = 5;
}

internal sealed class SmokeGenericInitConfig<T>(int id)
    where T : notnull, new()
{
    public int Id { get; } = id;

    public required T Value { get; init; }
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly struct SmokeInitStruct
{
    [YamlConstructor]
    public SmokeInitStruct(int id) => Id = id;

    public int Id { get; }

    public int Retries { get; init; }
}

internal sealed class SmokeContainer
{
    public List<SmokeConfig> Items { get; set; } = [];

    public SmokeConfig[] Array { get; set; } = [];

    public Dictionary<string, SmokeConfig> ByName { get; set; } = [];

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public SmokeConfig Populated { get; } = new() { Name = "default" };
}

[YamlSerializable(typeof(SmokeConfig))]
[YamlSerializable(typeof(SmokeContainer))]
[YamlSerializable(typeof(SmokeRestrictedConfig))]
[YamlSerializable(typeof(SmokeGenericConfig<SmokeConfig>))]
[YamlSerializable(typeof(SmokeInitConfig))]
[YamlSerializable(typeof(SmokeGenericInitConfig<SmokeConfig>))]
[YamlSerializable(typeof(SmokeInitStruct))]
internal sealed partial class SmokeYamlContext : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(ReferenceHandling = YamlReferenceHandling.Preserve)]
[YamlSerializable(typeof(Dictionary<string, SmokeConfig>))]
[YamlSerializable(typeof(Dictionary<string, Dictionary<string, int>>))]
internal sealed partial class SmokeMergeYamlContext : YamlSerializerContext
{
}
