using System.Collections.Generic;
using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

#pragma warning disable CA1002 // Test models use List<T> on purpose
#pragma warning disable MA0048 // File name must match type name

public sealed class NewApiObjectCreationHandlingTests
{
    private const string NestedToml = """
        Numbers = [4, 5]
        [Child]
        Value = 42
        """;

    private sealed class ReflectionChild
    {
        public int Value { get; set; } = 7;
    }

    private sealed class ReflectionReplaceRoot
    {
        public ReflectionChild Child { get; } = new();

        public List<int> Numbers { get; } = [1, 2, 3];
    }

    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    private sealed class ReflectionPopulateRoot
    {
        public ReflectionChild Child { get; } = new();

        public List<int> Numbers { get; } = [1, 2, 3];
    }

    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    private sealed class ReflectionPopulateOverrideRoot
    {
        public ReflectionChild Child { get; } = new();

        [TomlObjectCreationHandling(TomlObjectCreationHandling.Replace)]
        public List<int> Numbers { get; } = [1, 2, 3];
    }

    private sealed class ReflectionPopulateNullRoot
    {
        [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
        public ReflectionChild? Child { get; }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct ReflectionStructPayload
    {
        public int Value1 { get; set; }
        public int Value2 { get; set; }
    }

    private sealed class ReflectionPopulateStructRoot
    {
        [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
        public ReflectionStructPayload Payload { get; } = new() { Value1 = 7 };
    }

    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    private sealed class ReflectionTypePopulateStructRoot
    {
        public ReflectionStructPayload Payload { get; } = new() { Value1 = 7 };
    }

    private sealed class ReflectionPopulateSettableStructRoot
    {
        [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
        public ReflectionStructPayload Payload { get; set; } = new() { Value1 = 7 };
    }

    private sealed class ReflectionPopulateNullableStructRoot
    {
        [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
        public ReflectionStructPayload? Payload { get; set; } = new() { Value1 = 7 };
    }

    private sealed class ReflectionPopulateImmutableRoot
    {
        [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
        public string Name { get; } = "before";
    }

    private sealed class ReflectionConstructorChild
    {
        public ReflectionConstructorChild(int value1)
        {
            Value1 = value1;
        }

        public int Value1 { get; }

        public int Value2 { get; set; }
    }

    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    private sealed class ReflectionConstructorPopulateRoot
    {
        public ReflectionConstructorChild Child { get; } = new(7);
    }

    [Fact]
    public void Reflection_DefaultReplace_DoesNotPopulateReadOnlyMembers()
    {
        var result = TomlSerializer.Deserialize<ReflectionReplaceRoot>(NestedToml);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Child.Value);
        Assert.Equal(new[] { 1, 2, 3 }, result.Numbers);
    }

    [Fact]
    public void Reflection_TypeLevelPopulate_PopulatesReadOnlyMembers()
    {
        var result = TomlSerializer.Deserialize<ReflectionPopulateRoot>(NestedToml);

        Assert.NotNull(result);
        Assert.Equal(42, result!.Child.Value);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, result.Numbers);
    }

    [Fact]
    public void Reflection_GlobalPopulateOption_PopulatesReadOnlyMembers()
    {
        var options = TomlSerializerOptions.Default with
        {
            PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate,
        };

        var result = TomlSerializer.Deserialize<ReflectionReplaceRoot>(NestedToml, options);

        Assert.NotNull(result);
        Assert.Equal(42, result!.Child.Value);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, result.Numbers);
    }

    // A read-only collection cannot be populated: like a type that does not support populating, it is replaced when the
    // member has a setter, left unchanged when the preference cannot be honored, and a configuration error when it is explicit
    [Fact]
    public void Reflection_PopulateReadOnlyCollections_ReplacesOrKeepsThemOrReportsAConfigurationError()
    {
        var options = TomlSerializerOptions.Default with
        {
            PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate,
        };

        var result = TomlSerializer.Deserialize<GeneratedReadOnlyCollectionsRoot>(GeneratedReadOnlyCollectionsRoot.Toml, options)!;
        var getOnly = TomlSerializer.Deserialize<GeneratedReadOnlyCollectionPreferredGetOnlyRoot>("Values = [2]", options)!;
        var exception = Assert.Throws<TomlException>(() => TomlSerializer.TryDeserialize<GeneratedReadOnlyCollectionExplicitGetOnlyRoot>("Values = [2]", out _));

        GeneratedReadOnlyCollectionsRoot.AssertReplaced(result);
        Assert.Equal([1], getOnly.Values);
        Assert.Contains("doesn't support populating", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reflection_PropertyLevelReplace_OverridesTypeLevelPopulate()
    {
        var result = TomlSerializer.Deserialize<ReflectionPopulateOverrideRoot>(NestedToml);

        Assert.NotNull(result);
        Assert.Equal(42, result!.Child.Value);
        Assert.Equal(new[] { 1, 2, 3 }, result.Numbers);
    }

    [Fact]
    public void Reflection_PropertyLevelPopulate_ReadOnlyNullReference_IsIgnored()
    {
        var result = TomlSerializer.Deserialize<ReflectionPopulateNullRoot>(
            """
            [Child]
            Value = 42
            """);

        Assert.NotNull(result);
        Assert.Null(result!.Child);
    }

    [Fact]
    public void Reflection_PropertyLevelPopulate_ReadOnlyStruct_Throws()
    {
        var ex = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<ReflectionPopulateStructRoot>(
            """
            [Payload]
            Value2 = 42
            """));

        Assert.Contains("requires a setter", ex!.Message);
    }

    [Fact]
    public void Reflection_TypeLevelPopulate_ReadOnlyStruct_IsIgnored()
    {
        var result = TomlSerializer.Deserialize<ReflectionTypePopulateStructRoot>(
            """
            [Payload]
            Value2 = 42
            """);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Payload.Value1);
        Assert.Equal(0, result.Payload.Value2);
    }

    [Fact]
    public void Reflection_PropertyLevelPopulate_StructWithSetter_PopulatesExistingValues()
    {
        var result = TomlSerializer.Deserialize<ReflectionPopulateSettableStructRoot>(
            """
            [Payload]
            Value2 = 42
            """);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Payload.Value1);
        Assert.Equal(42, result.Payload.Value2);
    }

    [Fact]
    public void Reflection_PropertyLevelPopulate_NullableStructWithSetter_PopulatesExistingValues()
    {
        var result = TomlSerializer.Deserialize<ReflectionPopulateNullableStructRoot>(
            """
            [Payload]
            Value2 = 42
            """);

        Assert.NotNull(result);
        var payload = result!.Payload;
        Assert.NotNull(payload);
        Assert.Equal(7, payload.GetValueOrDefault().Value1);
        Assert.Equal(42, payload.GetValueOrDefault().Value2);
    }

    [Fact]
    public void Reflection_PropertyLevelPopulate_ReadOnlyImmutableReference_Throws()
    {
        var ex = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<ReflectionPopulateImmutableRoot>(
            """
            Name = "after"
            """));

        Assert.Contains("doesn't support populating", ex!.Message);
    }

    [Fact]
    public void Reflection_TypeLevelPopulate_ReadOnlyConstructorBoundReference_PopulatesExistingInstance()
    {
        var result = TomlSerializer.Deserialize<ReflectionConstructorPopulateRoot>(
            """
            [Child]
            Value2 = 42
            """);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Child.Value1);
        Assert.Equal(42, result.Child.Value2);
    }
}

public sealed class GeneratedObjectCreationChild
{
    public int Value { get; set; } = 7;
}

[StructLayout(LayoutKind.Auto)]
public struct GeneratedStructPayload
{
    public int Value1 { get; set; }

    public int Value2 { get; set; }
}

public sealed class GeneratedReplaceObjectCreationRoot
{
    public GeneratedObjectCreationChild Child { get; } = new();

    public List<int> Numbers { get; } = [1, 2, 3];
}

[TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
public sealed class GeneratedPopulateObjectCreationRoot
{
    public GeneratedObjectCreationChild Child { get; } = new();

    public List<int> Numbers { get; } = [1, 2, 3];
}

[TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
public sealed class GeneratedPopulateOverrideObjectCreationRoot
{
    public GeneratedObjectCreationChild Child { get; } = new();

    [TomlObjectCreationHandling(TomlObjectCreationHandling.Replace)]
    public List<int> Numbers { get; } = [1, 2, 3];
}

public sealed class GeneratedOptionsPopulateObjectCreationRoot
{
    public GeneratedObjectCreationChild Child { get; } = new();

    public List<int> Numbers { get; } = [1, 2, 3];
}

[TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
public sealed class GeneratedTypePopulateStructRoot
{
    public GeneratedStructPayload Payload { get; } = new() { Value1 = 7 };
}

public sealed class GeneratedPropertyPopulateStructRoot
{
    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    public GeneratedStructPayload Payload { get; } = new() { Value1 = 7 };
}

public sealed class GeneratedPropertyPopulateSettableStructRoot
{
    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    public GeneratedStructPayload Payload { get; set; } = new() { Value1 = 7 };
}

public sealed class GeneratedPropertyPopulateNullableStructRoot
{
    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    public GeneratedStructPayload? Payload { get; set; } = new() { Value1 = 7 };
}

public sealed class GeneratedPropertyPopulateNullReferenceRoot
{
    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    public GeneratedObjectCreationChild? Child { get; }
}

public sealed class GeneratedConstructorObjectCreationChild
{
    public GeneratedConstructorObjectCreationChild(int value1)
    {
        Value1 = value1;
    }

    public int Value1 { get; }

    public int Value2 { get; set; }
}

[TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
public sealed class GeneratedConstructorPopulateRoot
{
    public GeneratedConstructorObjectCreationChild Child { get; } = new(7);
}

// Generated code creates these types with an accessor, as they have required members
public sealed class GeneratedRequiredGenericPopulateRoot<T>
{
    public required T? A { get; init; }

    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    public GeneratedObjectCreationChild Child { get; } = new();
}

[System.Runtime.InteropServices.StructLayout(LayoutKind.Auto)]
public struct GeneratedRequiredStructPopulateRoot
{
    public GeneratedRequiredStructPopulateRoot()
    {
    }

    public required int A { get; init; }

    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    public GeneratedObjectCreationChild Child { get; } = new();
}

public sealed class GeneratedRequiredGenericPreferredPopulateRoot<T>
{
    public required T? A { get; init; }

    public GeneratedObjectCreationChild Child { get; } = new();
}

public sealed class GeneratedRequiredGenericValuePopulateRoot<T>
{
    public required T? A { get; init; }

    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    public GeneratedStructPayload Payload { get; }
}

[TomlSerializable(typeof(GeneratedRequiredGenericPopulateRoot<int>))]
[TomlSerializable(typeof(GeneratedRequiredStructPopulateRoot))]
[TomlSerializable(typeof(GeneratedRequiredGenericValuePopulateRoot<int>))]
internal sealed partial class TestTomlSerializerContextObjectCreationRequiredPopulate : TomlSerializerContext
{
}

[TomlSourceGenerationOptions(PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate)]
[TomlSerializable(typeof(GeneratedRequiredGenericPreferredPopulateRoot<int>))]
internal sealed partial class TestTomlSerializerContextObjectCreationRequiredPreferredPopulate : TomlSerializerContext
{
}

public sealed class GeneratedReadOnlyCollectionsRoot
{
    public const string Toml = """
        Tags = ['a']
        Fixed = ['b']
        [Map]
        c = 1
        """;

    public IReadOnlyList<string> Tags { get; set; } = [];

    public ICollection<string> Fixed { get; set; } = new[] { "x" };

    public IDictionary<string, int> Map { get; set; } = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal));

    public static void AssertReplaced(GeneratedReadOnlyCollectionsRoot value)
    {
        Assert.Equal(["a"], value.Tags);
        Assert.Equal(["b"], value.Fixed);
        Assert.Equal(1, Assert.Single(value.Map).Value);
    }
}

public sealed class GeneratedReadOnlyCollectionPreferredGetOnlyRoot
{
    public IList<int> Values { get; } = new[] { 1 };
}

public sealed class GeneratedReadOnlyCollectionExplicitGetOnlyRoot
{
    [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
    public IList<int> Values { get; } = new[] { 1 };
}

[TomlSourceGenerationOptions(PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate)]
[TomlSerializable(typeof(GeneratedReadOnlyCollectionsRoot))]
[TomlSerializable(typeof(GeneratedReadOnlyCollectionPreferredGetOnlyRoot))]
internal sealed partial class TestTomlSerializerContextObjectCreationReadOnlyCollections : TomlSerializerContext
{
}

[TomlSerializable(typeof(GeneratedReadOnlyCollectionExplicitGetOnlyRoot))]
internal sealed partial class TestTomlSerializerContextObjectCreationReadOnlyCollectionExplicit : TomlSerializerContext
{
}

[TomlSerializable(typeof(GeneratedReplaceObjectCreationRoot))]
internal sealed partial class TestTomlSerializerContextObjectCreationReplace : TomlSerializerContext
{
}

[TomlSerializable(typeof(GeneratedPopulateObjectCreationRoot))]
internal sealed partial class TestTomlSerializerContextObjectCreationPopulate : TomlSerializerContext
{
}

[TomlSerializable(typeof(GeneratedPopulateOverrideObjectCreationRoot))]
internal sealed partial class TestTomlSerializerContextObjectCreationOverride : TomlSerializerContext
{
}

[TomlSourceGenerationOptions(PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate)]
[TomlSerializable(typeof(GeneratedOptionsPopulateObjectCreationRoot))]
internal sealed partial class TestTomlSerializerContextObjectCreationPopulateOptions : TomlSerializerContext
{
}

[TomlSerializable(typeof(GeneratedTypePopulateStructRoot))]
[TomlSerializable(typeof(GeneratedPropertyPopulateStructRoot))]
[TomlSerializable(typeof(GeneratedPropertyPopulateSettableStructRoot))]
[TomlSerializable(typeof(GeneratedPropertyPopulateNullableStructRoot))]
[TomlSerializable(typeof(GeneratedPropertyPopulateNullReferenceRoot))]
[TomlSerializable(typeof(GeneratedConstructorPopulateRoot))]
internal sealed partial class TestTomlSerializerContextObjectCreationPopulateAdvanced : TomlSerializerContext
{
}

public sealed class GeneratedPopulateParityChild
{
    public int X { get; set; }

    public int Y { get; set; }
}

public sealed class GeneratedPopulateParityGeneric<T>
{
    public T? Value { get; init; }

    public List<int> GetOnlyItems { get; } = [1];

    public List<int> SetItems { get; set; } = [1];

    public List<int> InitItems { get; init; } = [1];

    public Dictionary<string, int> GetOnlyMap { get; } = new() { ["a"] = 1 };

    public Dictionary<string, int> SetMap { get; set; } = new() { ["a"] = 1 };

    public Dictionary<string, int> InitMap { get; init; } = new() { ["a"] = 1 };

    public GeneratedPopulateParityChild GetOnlyChild { get; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild SetChild { get; set; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild InitChild { get; init; } = new() { X = 1, Y = 1 };

    [TomlSingleOrArray]
    public List<int> GetOnlySingle { get; } = [1];

    [TomlSingleOrArray]
    public List<int> SetSingle { get; set; } = [1];

    [TomlSingleOrArray]
    public List<int> InitSingle { get; init; } = [1];
}

[System.Runtime.InteropServices.StructLayout(LayoutKind.Auto)]
public struct GeneratedPopulateParityStruct
{
    public GeneratedPopulateParityStruct()
    {
    }

    public int Value { get; init; }

    public List<int> GetOnlyItems { get; } = [1];

    public List<int> SetItems { get; set; } = [1];

    public List<int> InitItems { get; init; } = [1];

    public Dictionary<string, int> GetOnlyMap { get; } = new() { ["a"] = 1 };

    public Dictionary<string, int> SetMap { get; set; } = new() { ["a"] = 1 };

    public Dictionary<string, int> InitMap { get; init; } = new() { ["a"] = 1 };

    public GeneratedPopulateParityChild GetOnlyChild { get; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild SetChild { get; set; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild InitChild { get; init; } = new() { X = 1, Y = 1 };

    [TomlSingleOrArray]
    public List<int> GetOnlySingle { get; } = [1];

    [TomlSingleOrArray]
    public List<int> SetSingle { get; set; } = [1];

    [TomlSingleOrArray]
    public List<int> InitSingle { get; init; } = [1];
}

public sealed class GeneratedPopulateParityRequired
{
    public required int Value { get; init; }

    public List<int> GetOnlyItems { get; } = [1];

    public List<int> SetItems { get; set; } = [1];

    public List<int> InitItems { get; init; } = [1];

    public Dictionary<string, int> GetOnlyMap { get; } = new() { ["a"] = 1 };

    public Dictionary<string, int> SetMap { get; set; } = new() { ["a"] = 1 };

    public Dictionary<string, int> InitMap { get; init; } = new() { ["a"] = 1 };

    public GeneratedPopulateParityChild GetOnlyChild { get; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild SetChild { get; set; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild InitChild { get; init; } = new() { X = 1, Y = 1 };

    [TomlSingleOrArray]
    public List<int> GetOnlySingle { get; } = [1];

    [TomlSingleOrArray]
    public List<int> SetSingle { get; set; } = [1];

    [TomlSingleOrArray]
    public List<int> InitSingle { get; init; } = [1];
}

public sealed class GeneratedPopulateParityConstructor(int value)
{
    public int Value { get; } = value;

    public List<int> GetOnlyItems { get; } = [1];

    public List<int> SetItems { get; set; } = [1];

    public List<int> InitItems { get; init; } = [1];

    public Dictionary<string, int> GetOnlyMap { get; } = new() { ["a"] = 1 };

    public Dictionary<string, int> SetMap { get; set; } = new() { ["a"] = 1 };

    public Dictionary<string, int> InitMap { get; init; } = new() { ["a"] = 1 };

    public GeneratedPopulateParityChild GetOnlyChild { get; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild SetChild { get; set; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild InitChild { get; init; } = new() { X = 1, Y = 1 };

    [TomlSingleOrArray]
    public List<int> GetOnlySingle { get; } = [1];

    [TomlSingleOrArray]
    public List<int> SetSingle { get; set; } = [1];

    [TomlSingleOrArray]
    public List<int> InitSingle { get; init; } = [1];
}

public sealed class GeneratedPopulateParityGenericConstructor<T>(T value)
{
    public T Value { get; } = value;

    public List<int> GetOnlyItems { get; } = [1];

    public List<int> SetItems { get; set; } = [1];

    public List<int> InitItems { get; init; } = [1];

    public Dictionary<string, int> GetOnlyMap { get; } = new() { ["a"] = 1 };

    public Dictionary<string, int> SetMap { get; set; } = new() { ["a"] = 1 };

    public Dictionary<string, int> InitMap { get; init; } = new() { ["a"] = 1 };

    public GeneratedPopulateParityChild GetOnlyChild { get; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild SetChild { get; set; } = new() { X = 1, Y = 1 };

    public GeneratedPopulateParityChild InitChild { get; init; } = new() { X = 1, Y = 1 };

    [TomlSingleOrArray]
    public List<int> GetOnlySingle { get; } = [1];

    [TomlSingleOrArray]
    public List<int> SetSingle { get; set; } = [1];

    [TomlSingleOrArray]
    public List<int> InitSingle { get; init; } = [1];
}

[TomlSerializable(typeof(GeneratedPopulateParityGeneric<int>))]
[TomlSerializable(typeof(GeneratedPopulateParityStruct))]
[TomlSerializable(typeof(GeneratedPopulateParityRequired))]
[TomlSerializable(typeof(GeneratedPopulateParityConstructor))]
[TomlSerializable(typeof(GeneratedPopulateParityGenericConstructor<int>))]
internal sealed partial class TestTomlSerializerContextPopulateParityReplace : TomlSerializerContext
{
}

[TomlSourceGenerationOptions(PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate)]
[TomlSerializable(typeof(GeneratedPopulateParityGeneric<int>))]
[TomlSerializable(typeof(GeneratedPopulateParityStruct))]
[TomlSerializable(typeof(GeneratedPopulateParityRequired))]
[TomlSerializable(typeof(GeneratedPopulateParityConstructor))]
[TomlSerializable(typeof(GeneratedPopulateParityGenericConstructor<int>))]
internal sealed partial class TestTomlSerializerContextPopulateParityPopulate : TomlSerializerContext
{
}

public sealed class NewApiSourceGenerationObjectCreationHandlingTests
{
    private const string NestedToml = """
        Numbers = [4, 5]
        [Child]
        Value = 42
        """;

    [Fact]
    public void GeneratedContext_PopulateReadOnlyCollections_ReplacesOrKeepsThemOrReportsAConfigurationError()
    {
        var context = TestTomlSerializerContextObjectCreationReadOnlyCollections.Default;

        var result = TomlSerializer.Deserialize(GeneratedReadOnlyCollectionsRoot.Toml, context.GeneratedReadOnlyCollectionsRoot)!;
        var getOnly = TomlSerializer.Deserialize("Values = [2]", context.GeneratedReadOnlyCollectionPreferredGetOnlyRoot)!;
        var exception = Assert.Throws<TomlException>(() => TomlSerializer.TryDeserialize<GeneratedReadOnlyCollectionExplicitGetOnlyRoot>("Values = [2]", TestTomlSerializerContextObjectCreationReadOnlyCollectionExplicit.Default, out _));

        GeneratedReadOnlyCollectionsRoot.AssertReplaced(result);
        Assert.Equal([1], getOnly.Values);
        Assert.Contains("doesn't support populating", exception.Message, StringComparison.Ordinal);
    }

    // A type with required members still populates its get-only members, like the reflection resolver
    [Fact]
    public void GeneratedContext_GetOnlyMemberOfATypeWithRequiredMembers_IsPopulated()
    {
        const string Toml = "A = 1\n[Child]\nValue = 42\n";
        var context = TestTomlSerializerContextObjectCreationRequiredPopulate.Default;
        var preferredOptions = TomlSerializerOptions.Default with { PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate };

        Assert.Equal(42, TomlSerializer.Deserialize(Toml, context.GeneratedRequiredGenericPopulateRootInt32)!.Child.Value);
        Assert.Equal(42, TomlSerializer.Deserialize<GeneratedRequiredGenericPopulateRoot<int>>(Toml)!.Child.Value);
        Assert.Equal(42, TomlSerializer.Deserialize(Toml, context.GeneratedRequiredStructPopulateRoot).Child.Value);
        Assert.Equal(42, TomlSerializer.Deserialize<GeneratedRequiredStructPopulateRoot>(Toml).Child.Value);
        Assert.Equal(42, TomlSerializer.Deserialize(Toml, TestTomlSerializerContextObjectCreationRequiredPreferredPopulate.Default.GeneratedRequiredGenericPreferredPopulateRootInt32)!.Child.Value);
        Assert.Equal(42, TomlSerializer.Deserialize<GeneratedRequiredGenericPreferredPopulateRoot<int>>(Toml, preferredOptions)!.Child.Value);

        const string InvalidToml = "A = 1\n[Child]\nValue = 'bad'\n";
        var error = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize(InvalidToml, context.GeneratedRequiredGenericPopulateRootInt32));
        Assert.Equal((3, 9), (error.Line, error.Column));
        Assert.False(TomlSerializer.TryDeserialize(InvalidToml, context.GeneratedRequiredGenericPopulateRootInt32, out _));

        const string ValueToml = "A = 1\n[Payload]\nValue1 = 42\n";
        var generated = Assert.Throws<TomlException>(() => TomlSerializer.TryDeserialize(ValueToml, context.GeneratedRequiredGenericValuePopulateRootInt32, out _));
        var reflection = Assert.Throws<TomlException>(() => TomlSerializer.TryDeserialize<GeneratedRequiredGenericValuePopulateRoot<int>>(ValueToml, out _));
        Assert.Equal(reflection.Message, generated.Message);
    }

    public static TheoryData<Type, bool> GetPopulateParityTypes()
    {
        var data = new TheoryData<Type, bool>();
        foreach (var type in new[] { typeof(GeneratedPopulateParityGeneric<int>), typeof(GeneratedPopulateParityStruct), typeof(GeneratedPopulateParityRequired), typeof(GeneratedPopulateParityConstructor), typeof(GeneratedPopulateParityGenericConstructor<int>) })
        {
            data.Add(type, false);
            data.Add(type, true);
        }

        return data;
    }

    // The members are a collection, a dictionary, an object and a [TomlSingleOrArray] collection, each get-only, with a
    // setter and init-only
    [Theory]
    [MemberData(nameof(GetPopulateParityTypes))]
    public void GeneratedContext_ObjectCreationHandling_MatchesReflection(Type type, bool populate)
    {
        TomlSerializerContext context = populate ? TestTomlSerializerContextPopulateParityPopulate.Default : TestTomlSerializerContextPopulateParityReplace.Default;
        var reflectionOptions = context.Options with { TypeInfoResolver = null };
        string[] prefixes = ["GetOnly", "Set", "Init"];
        string[] values = ["Items = [2, 3]", "Map = { b = 2 }", "Child = { X = 2 }", "Single = 2", "Single = [2, 3]"];
        var all = string.Concat(prefixes.SelectMany(prefix => values.Take(4).Select(value => prefix + value + "\n")));

        foreach (var toml in prefixes.SelectMany(prefix => values.Select(value => "Value = 1\n" + prefix + value + "\n")).Append("Value = 1\n").Append("Value = 1\n" + all).Append(all + "Value = 1\n"))
        {
            var reflection = TomlSerializer.Deserialize(toml, type, reflectionOptions);
            var generated = TomlSerializer.Deserialize(toml, type, context);

            Assert.Equal(TomlSerializer.Serialize(reflection, type, reflectionOptions), TomlSerializer.Serialize(generated, type, context));
        }

        foreach (var toml in prefixes.SelectMany(prefix => new[] { "Items = [2, 'x']", "Map = { b = 'x' }", "Child = { X = 'x' }", "Single = 'x'", "Items = 1" }.Select(value => "Value = 1\n" + prefix + value + "\n")))
        {
            Assert.Equal(GetError(() => TomlSerializer.Deserialize(toml, type, reflectionOptions)), GetError(() => TomlSerializer.Deserialize(toml, type, context)));
        }

        static (string Message, int? Line, int? Column)? GetError(Func<object?> read)
        {
            var exception = Record.Exception(() => { _ = read(); });
            return exception is null ? null : (exception.Message, (exception as TomlException)?.Line, (exception as TomlException)?.Column);
        }
    }

    [Fact]
    public void GeneratedContext_Populate_KeepsTheValuesOfGenericTypesAndStructs()
    {
        const string Toml = "SetItems = [2]\nInitItems = [2]\nGetOnlySingle = 2\nInitChild = { X = 2 }\n";
        var context = TestTomlSerializerContextPopulateParityPopulate.Default;

        var generic = TomlSerializer.Deserialize(Toml, context.GeneratedPopulateParityGenericInt32)!;
        var structValue = TomlSerializer.Deserialize(Toml, context.GeneratedPopulateParityStruct);

        Assert.Equal([1, 2], generic.SetItems);
        Assert.Equal([1, 2], generic.InitItems);
        Assert.Equal([1, 2], generic.GetOnlySingle);
        Assert.Equal((2, 1), (generic.InitChild.X, generic.InitChild.Y));
        Assert.Equal([1, 2], structValue.SetItems);
        Assert.Equal([1, 2], structValue.InitItems);
        Assert.Equal([1, 2], structValue.GetOnlySingle);
        Assert.Equal((2, 1), (structValue.InitChild.X, structValue.InitChild.Y));
    }

    [Fact]
    public void GeneratedContext_DefaultReplace_DoesNotPopulateReadOnlyMembers()
    {
        var context = TestTomlSerializerContextObjectCreationReplace.Default;

        var result = TomlSerializer.Deserialize(NestedToml, context.GeneratedReplaceObjectCreationRoot);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Child.Value);
        Assert.Equal(new[] { 1, 2, 3 }, result.Numbers);
    }

    [Fact]
    public void GeneratedContext_TypeLevelPopulate_PopulatesReadOnlyMembers()
    {
        var context = TestTomlSerializerContextObjectCreationPopulate.Default;

        var result = TomlSerializer.Deserialize(NestedToml, context.GeneratedPopulateObjectCreationRoot);

        Assert.NotNull(result);
        Assert.Equal(42, result!.Child.Value);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, result.Numbers);
    }

    [Fact]
    public void GeneratedContext_PropertyLevelReplace_OverridesTypeLevelPopulate()
    {
        var context = TestTomlSerializerContextObjectCreationOverride.Default;

        var result = TomlSerializer.Deserialize(NestedToml, context.GeneratedPopulateOverrideObjectCreationRoot);

        Assert.NotNull(result);
        Assert.Equal(42, result!.Child.Value);
        Assert.Equal(new[] { 1, 2, 3 }, result.Numbers);
    }

    [Fact]
    public void GeneratedContext_TomlSourceGenerationOptions_PopulateReadOnlyMembers()
    {
        var context = TestTomlSerializerContextObjectCreationPopulateOptions.Default;

        var result = TomlSerializer.Deserialize(NestedToml, context.GeneratedOptionsPopulateObjectCreationRoot);

        Assert.NotNull(result);
        Assert.Equal(42, result!.Child.Value);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, result.Numbers);
        Assert.Equal(TomlObjectCreationHandling.Populate, context.Options.PreferredObjectCreationHandling);
    }

    [Fact]
    public void GeneratedContext_TypeLevelPopulate_ReadOnlyStruct_IsIgnored()
    {
        var context = TestTomlSerializerContextObjectCreationPopulateAdvanced.Default;

        var result = TomlSerializer.Deserialize(
            """
            [Payload]
            Value2 = 42
            """,
            context.GeneratedTypePopulateStructRoot);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Payload.Value1);
        Assert.Equal(0, result.Payload.Value2);
    }

    [Fact]
    public void GeneratedContext_PropertyLevelPopulate_ReadOnlyStruct_Throws()
    {
        var context = TestTomlSerializerContextObjectCreationPopulateAdvanced.Default;

        var ex = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize(
            """
            [Payload]
            Value2 = 42
            """,
            context.GeneratedPropertyPopulateStructRoot));

        Assert.Contains("requires a setter", ex!.Message);
    }

    [Fact]
    public void GeneratedContext_PropertyLevelPopulate_StructWithSetter_PopulatesExistingValues()
    {
        var context = TestTomlSerializerContextObjectCreationPopulateAdvanced.Default;

        var result = TomlSerializer.Deserialize(
            """
            [Payload]
            Value2 = 42
            """,
            context.GeneratedPropertyPopulateSettableStructRoot);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Payload.Value1);
        Assert.Equal(42, result.Payload.Value2);
    }

    [Fact]
    public void GeneratedContext_PropertyLevelPopulate_NullableStructWithSetter_PopulatesExistingValues()
    {
        var context = TestTomlSerializerContextObjectCreationPopulateAdvanced.Default;

        var result = TomlSerializer.Deserialize(
            """
            [Payload]
            Value2 = 42
            """,
            context.GeneratedPropertyPopulateNullableStructRoot);

        Assert.NotNull(result);
        var payload = result!.Payload;
        Assert.NotNull(payload);
        Assert.Equal(7, payload.GetValueOrDefault().Value1);
        Assert.Equal(42, payload.GetValueOrDefault().Value2);
    }

    [Fact]
    public void GeneratedContext_PropertyLevelPopulate_ReadOnlyNullReference_IsIgnored()
    {
        var context = TestTomlSerializerContextObjectCreationPopulateAdvanced.Default;

        var result = TomlSerializer.Deserialize(
            """
            [Child]
            Value = 42
            """,
            context.GeneratedPropertyPopulateNullReferenceRoot);

        Assert.NotNull(result);
        Assert.Null(result!.Child);
    }

    [Fact]
    public void GeneratedContext_TypeLevelPopulate_ReadOnlyConstructorBoundReference_PopulatesExistingInstance()
    {
        var context = TestTomlSerializerContextObjectCreationPopulateAdvanced.Default;

        var result = TomlSerializer.Deserialize(
            """
            [Child]
            Value2 = 42
            """,
            context.GeneratedConstructorPopulateRoot);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Child.Value1);
        Assert.Equal(42, result.Child.Value2);
    }
}
