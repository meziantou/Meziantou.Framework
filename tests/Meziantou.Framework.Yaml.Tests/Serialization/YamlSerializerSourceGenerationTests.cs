#pragma warning disable MA0048 // File name must match type name
#if NET11_0_OR_GREATER
using System.Numerics;
#endif
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;

internal sealed class GeneratedPerson
{
    [YamlPropertyName("first_name")]
    public string FirstName { get; set; } = string.Empty;

    public int Age { get; set; }
}

internal sealed class GeneratedContainer
{
    public GeneratedPerson? Person { get; set; }
}

internal static partial class GeneratedCompilationModels
{
    public sealed record ConstructorOnly(int X);

    public sealed class TypedDefaultValues(
        int id,
        [Optional, DateTimeConstant(42)] DateTime date,
        [Optional, DateTimeConstant(42)] DateTime? nullableDate,
        [Optional, DateTimeConstant(42)] object objectDate,
        [Optional, DefaultParameterValue(-1L)] object int64,
        [Optional, DefaultParameterValue(long.MinValue)] object minInt64,
        [Optional, DefaultParameterValue(1UL)] object uint64,
        [Optional, DefaultParameterValue(1U)] object uint32,
        [Optional, DefaultParameterValue(1)] object int32,
        [Optional, DefaultParameterValue((short)-1)] object int16,
        [Optional, DefaultParameterValue((ushort)1)] object uint16,
        [Optional, DefaultParameterValue((byte)1)] object uint8,
        [Optional, DefaultParameterValue((sbyte)-1)] object int8)
    {
        public int Id { get; } = id;

        public object?[] GetValues() => [date, nullableDate, objectDate, int64, minInt64, uint64, uint32, int32, int16, uint16, uint8, int8];
    }

    public struct RequiredStruct
    {
        public required string Name { get; init; }
        public int Value { get; set; }
    }

    public struct RequiredStructWithConstructor
    {
        public RequiredStructWithConstructor() => Value = 5;

        public required string Name { get; init; }
        public int Value { get; set; }
    }

    public sealed class RequiredSetByConstructor(string name)
    {
        public required string Name { get; set; } = name;
        public required int Id { get; init; }
        public int Other { get; init; } = 3;
    }

    public sealed class InParameter(in int x)
    {
        public required int X { get; set; } = x;
    }

#pragma warning disable CA1069 // The members with the same value are what is tested
    public enum Alias
    {
        [YamlEnumMemberName("a")]
        A = 1,

        [YamlEnumMemberName("b")]
        B = 1,

        [YamlEnumMemberName("c")]
        @class = 2,
    }
#pragma warning restore CA1069

    public sealed class WithEnum
    {
        public Alias Value { get; set; }
        public Alias? Nullable { get; set; }
        public Dictionary<Alias, Alias>? Map { get; set; }
    }

    public sealed class UnusualMembers
    {
        public int X { get; set; }

#pragma warning disable CA1822 // The generator only reads instance members
        public Span<int> Span => default;
#pragma warning restore CA1822

        [Obsolete("Do not use", error: true)]
        public int Y { get; set; }
    }

    [YamlPolymorphic]
    [YamlDerivedType(typeof(ConvertedDerived), "converted", Tag = "!converted")]
    [YamlDerivedType(typeof(ListDerived), "list", Tag = "!list")]
    [YamlDerivedType(typeof(ObjectDerived), "object", Tag = "!object")]
    public abstract class ConvertedBase;

    [YamlConverter(typeof(ConvertedDerivedConverter))]
    public sealed class ConvertedDerived : ConvertedBase
    {
        public string? Name { get; set; }
    }

    public sealed class ListDerived : ConvertedBase, ICollection<int>
    {
        private readonly List<int> _items = [];

        public int Count => _items.Count;
        public bool IsReadOnly => false;
        public void Add(int item) => _items.Add(item);
        public void Clear() => _items.Clear();
        public bool Contains(int item) => _items.Contains(item);
        public void CopyTo(int[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);
        public bool Remove(int item) => _items.Remove(item);
        public IEnumerator<int> GetEnumerator() => _items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class ObjectDerived : ConvertedBase
    {
        public int Value { get; set; }
    }

    public sealed class ConvertedDerivedConverter : YamlConverter<ConvertedDerived>
    {
        public override ConvertedDerived? Read(YamlReader reader)
        {
            reader.Read();
            reader.Read();
            var name = reader.GetScalarValue();
            reader.Read();
            reader.Read();
            return new ConvertedDerived { Name = name };
        }

        public override void Write(YamlWriter writer, ConvertedDerived value)
        {
            writer.WriteStartMapping();
            writer.WritePropertyName("name");
            writer.WriteString(value.Name);
            writer.WriteEndMapping();
        }
    }

    public sealed class ObjectDerivedConverter : YamlConverter<ObjectDerived>
    {
        public override ObjectDerived? Read(YamlReader reader) => throw new NotSupportedException();

        public override void Write(YamlWriter writer, ObjectDerived value) => writer.WriteScalar(value.Value);
    }

    [YamlSerializable(typeof(ConstructorOnly))]
    [YamlSourceGenerationOptions(
        PropertyNameCaseInsensitive = true,
        Schema = YamlSchemaKind.Core,
        DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins,
        UnmappedMemberHandling = YamlUnmappedMemberHandling.Skip,
        PreferredObjectCreationHandling = YamlObjectCreationHandling.Replace)]
    internal sealed partial class AllReadingOptionsContext : YamlSerializerContext;

    [YamlSerializable(typeof(RequiredStruct))]
    [YamlSerializable(typeof(RequiredStructWithConstructor))]
    [YamlSerializable(typeof(RequiredSetByConstructor))]
    [YamlSerializable(typeof(TypedDefaultValues))]
    [YamlSerializable(typeof(InParameter))]
    [YamlSerializable(typeof(WithEnum))]
    [YamlSerializable(typeof(Alias))]
    [YamlSerializable(typeof(UnusualMembers))]
    [YamlSerializable(typeof(ConvertedBase))]
    [YamlSerializable(typeof(List<ConvertedBase>))]
    internal sealed partial class Context : YamlSerializerContext;
}

internal sealed class GeneratedTransitiveConfig
{
    public GeneratedTransitiveBar? Foo { get; set; }

    public IReadOnlyList<GeneratedTransitiveBar> Bars { get; set; } = [];

    public List<List<GeneratedTransitiveBaz>> Matrix { get; set; } = new();

    public object? Dynamic { get; set; }

    public List<object?> DynamicList { get; set; } = new();

    public Dictionary<string, object?> DynamicMap { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class GeneratedTransitiveBar
{
    public GeneratedTransitiveBaz? Baz { get; set; }
}

internal sealed class GeneratedTransitiveBaz
{
    public string Value { get; set; } = string.Empty;
}

internal sealed class GeneratedWithDefaultOptions
{
    public string DisplayName { get; set; } = string.Empty;

    public string? Optional { get; set; }
}

#pragma warning disable IDE1006 // Naming Styles - the members must start with a lowercase character for the PascalCase policy to have an effect
internal sealed class GeneratedWithPascalCaseOptions
{
    public string displayName { get; set; } = string.Empty;

    public Dictionary<string, int>? values { get; set; }
}
#pragma warning restore IDE1006 // Naming Styles

internal sealed class GeneratedOptionsPayload
{
    public int Value;
    public string? Optional;
    public readonly int ReadOnlyValue = 5;

    public int Property { get; set; }
}

internal sealed class GeneratedReadOnlyPropertyPayload
{
    public int Mutable { get; set; } = 1;

    public int ReadOnly { get; } = 2;
}

internal sealed class GeneratedConstructorParametersPayload
{
    public GeneratedConstructorParametersPayload(string name, int age)
    {
        Name = name;
        Age = age;
    }

    public string? Name { get; }

    public int Age { get; }
}

internal sealed class GeneratedNullableAnnotationsPayload
{
    public string Name { get; set; } = string.Empty;

    public string? Optional { get; set; }
}

internal sealed class GeneratedLiteralStrings
{
    public string? Text { get; set; }
}

internal sealed class GeneratedScriptStrings
{
    [YamlStringStyle(ScalarStyle.Literal)]
    public string? Script { get; set; }

    public string? Description { get; set; }
}

internal sealed class GeneratedNamingPolicyPayload
{
    public string URLValue { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;
}

[YamlUnmappedMemberHandling(YamlUnmappedMemberHandling.Disallow)]
internal sealed class GeneratedAttributedUnmappedPayload
{
    public string DisplayName { get; set; } = string.Empty;
}

[YamlUnmappedMemberHandling(YamlUnmappedMemberHandling.Disallow)]
internal sealed class GeneratedAttributedExtensionDataPayload
{
    public string DisplayName { get; set; } = string.Empty;

    [YamlExtensionData]
    public Dictionary<string, object?> Extra { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class GeneratedSchemaAwareScalars
{
    public string? NullableText { get; set; }

    public string? QuotedText { get; set; }

    public bool PlainFlag { get; set; }

    public string? QuotedFlag { get; set; }
}

internal enum GeneratedColor
{
    Red = 1,
    Green = 2,
    Blue = 3,
}

internal sealed class GeneratedPrimitives
{
    public bool BoolValue { get; set; }
    public byte ByteValue { get; set; }
    public sbyte SByteValue { get; set; }
    public short Int16Value { get; set; }
    public ushort UInt16Value { get; set; }
    public int Int32Value { get; set; }
    public uint UInt32Value { get; set; }
    public long Int64Value { get; set; }
    public ulong UInt64Value { get; set; }
    public nint NIntValue { get; set; }
    public nuint NUIntValue { get; set; }
    public float SingleValue { get; set; }
    public double DoubleValue { get; set; }
    public decimal DecimalValue { get; set; }
    public char CharValue { get; set; }
    public GeneratedColor Color { get; set; }
    public int? NullableInt { get; set; }
    public GeneratedColor? NullableColor { get; set; }
}

internal sealed class GeneratedWellKnownScalars
{
    public DateTime WhenUtc { get; set; }
    public DateTimeOffset WhenOffset { get; set; }
    public Guid Id { get; set; }
    public TimeSpan Duration { get; set; }
}

internal sealed class GeneratedUriAndCultureScalars
{
    public Uri? Absolute { get; set; }
    public Uri? Relative { get; set; }
    public CultureInfo? Culture { get; set; }
    public Dictionary<Uri, string>? ByUri { get; set; }
}

internal sealed class GeneratedNullableScalars
{
    public DateTimeOffset? PublishDate { get; set; }
    public bool? AllowPostingOnSocialMedia { get; set; }
}

internal sealed class GeneratedModernScalars
{
    public DateOnly Date { get; set; }
    public TimeOnly Time { get; set; }
    public Half Ratio { get; set; }
    public Int128 Big { get; set; }
    public UInt128 UBig { get; set; }
#if NET11_0_OR_GREATER
    public System.Numerics.BFloat16 Brain { get; set; }
    public System.Numerics.Decimal32 Small { get; set; }
    public System.Numerics.Decimal64 Medium { get; set; }
    public System.Numerics.Decimal128 Large { get; set; }
    public System.Numerics.Decimal64? OptionalMedium { get; set; }
#endif
}

internal sealed class GeneratedCollections
{
    public int[] Numbers { get; set; } = Array.Empty<int>();

    public List<string> Names { get; set; } = new();

    public Dictionary<string, int> Map { get; set; } = new(StringComparer.Ordinal);

    public List<GeneratedPerson> People { get; set; } = new();

    public Dictionary<string, GeneratedPerson> PeopleByName { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class GeneratedMoreCollections
{
    public IReadOnlyList<int>? ReadOnlyNumbers { get; set; }

    public ISet<string>? Tags { get; set; }

    public IReadOnlySet<string>? ReadOnlyTags { get; set; }

    public Dictionary<int, string> IntKeyMap { get; set; } = new();

    public IReadOnlyDictionary<GeneratedColor, int>? EnumKeyMap { get; set; }

    public ImmutableArray<int> ImmutableNumbers { get; set; }

    public ImmutableList<string>? ImmutableNames { get; set; }
}

internal sealed class GeneratedObservableCollectionHolder
{
    public ObservableCollection<string> Values { get; set; } = new();
}

internal sealed class GeneratedReferenceNode
{
    public string Name { get; set; } = string.Empty;

    public GeneratedReferenceNode? Next { get; set; }
}

internal sealed class GeneratedReferenceContainer
{
    public GeneratedReferenceNode? First { get; set; }

    public GeneratedReferenceNode? Second { get; set; }
}

[YamlPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[YamlDerivedType(typeof(GeneratedDog), "dog")]
[YamlDerivedType(typeof(GeneratedCat), "cat")]
internal abstract class GeneratedAnimal
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedDog : GeneratedAnimal
{
    public int BarkVolume { get; set; }
}

internal sealed class GeneratedCat : GeneratedAnimal
{
    public bool LikesCream { get; set; }
}

internal sealed class GeneratedZoo
{
    public GeneratedAnimal? Animal { get; set; }
}

[YamlPolymorphic(DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag)]
[YamlDerivedType(typeof(GeneratedTaggedDog), "dog", Tag = "!dog")]
internal abstract class GeneratedTaggedAnimal
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedTaggedDog : GeneratedTaggedAnimal
{
    public int BarkVolume { get; set; }
}

internal sealed class GeneratedTaggedZoo
{
    public GeneratedTaggedAnimal? Animal { get; set; }
}

[YamlPolymorphic(TypeDiscriminatorPropertyName = "type")]
[YamlDerivedType(typeof(GeneratedDefaultCat), "cat")]
[YamlDerivedType(typeof(GeneratedDefaultOther))]
internal abstract class GeneratedDefaultAnimal
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedDefaultCat : GeneratedDefaultAnimal
{
    public int Lives { get; set; }
}

internal sealed class GeneratedDefaultOther : GeneratedDefaultAnimal
{
}

internal sealed class GeneratedDefaultZoo
{
    public GeneratedDefaultAnimal? Animal { get; set; }
}

[YamlPolymorphic]
[YamlDerivedType(typeof(GeneratedYamlDefaultCat), "cat")]
[YamlDerivedType(typeof(GeneratedYamlDefaultOther))]
internal abstract class GeneratedYamlDefaultAnimal
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedYamlDefaultCat : GeneratedYamlDefaultAnimal
{
    public int Lives { get; set; }
}

internal sealed class GeneratedYamlDefaultOther : GeneratedYamlDefaultAnimal
{
}

internal sealed class GeneratedYamlDefaultZoo
{
    public GeneratedYamlDefaultAnimal? Animal { get; set; }
}

[YamlPolymorphic(UnknownDerivedTypeHandling = YamlUnknownDerivedTypeHandling.FallBackToBase)]
[YamlDerivedType(typeof(GeneratedFallbackCircle), "circle")]
internal class GeneratedFallbackShape
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedFallbackCircle : GeneratedFallbackShape
{
    public double Radius { get; set; }
}

internal sealed class GeneratedFallbackZoo
{
    public GeneratedFallbackShape? Shape { get; set; }
}

[YamlPolymorphic]
internal interface IGeneratedNode
{
    string Name { get; }

    int Level { get; }
}

internal sealed class GeneratedConcreteNode : IGeneratedNode
{
    public string Name { get; init; } = string.Empty;

    public int Level { get; init; }
}

internal sealed class GeneratedInterfaceHolder
{
    public IGeneratedNode? Value { get; init; }
}

[YamlPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[YamlDerivedType(typeof(GeneratedJsonIntDog), 1)]
[YamlDerivedType(typeof(GeneratedJsonIntCat), 2)]
internal abstract class GeneratedJsonIntAnimal
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedJsonIntDog : GeneratedJsonIntAnimal
{
    public int BarkVolume { get; set; }
}

internal sealed class GeneratedJsonIntCat : GeneratedJsonIntAnimal
{
    public int Lives { get; set; }
}

internal sealed class GeneratedJsonIntZoo
{
    public GeneratedJsonIntAnimal? Animal { get; set; }
}

[YamlPolymorphic]
[YamlDerivedType(typeof(GeneratedYamlIntDog), 1)]
[YamlDerivedType(typeof(GeneratedYamlIntCat), 2)]
internal abstract class GeneratedYamlIntAnimal
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedYamlIntDog : GeneratedYamlIntAnimal
{
    public int BarkVolume { get; set; }
}

internal sealed class GeneratedYamlIntCat : GeneratedYamlIntAnimal
{
    public int Lives { get; set; }
}

internal sealed class GeneratedYamlIntZoo
{
    public GeneratedYamlIntAnimal? Animal { get; set; }
}

[YamlPolymorphic(TypeDiscriminatorPropertyName = "$type", UnknownDerivedTypeHandling = YamlUnknownDerivedTypeHandling.FallBackToBase)]
[YamlDerivedType(typeof(GeneratedJsonFallbackCircle), "circle")]
internal class GeneratedJsonFallbackShape
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedJsonFallbackCircle : GeneratedJsonFallbackShape
{
    public double Radius { get; set; }
}

internal sealed class GeneratedJsonFallbackZoo
{
    public GeneratedJsonFallbackShape? Shape { get; set; }
}

internal sealed class ConstantIntConverter : YamlConverter<int>
{
    public override int Read(YamlReader reader)
    {
        reader.Skip();
        return 123;
    }

    public override void Write(YamlWriter writer, int value)
        => writer.WriteScalar("123");
}

internal sealed class GeneratedLifecycleCallbacks : IYamlOnDeserializing, IYamlOnDeserialized, IYamlOnSerializing, IYamlOnSerialized
{
    public int Value { get; set; }

    [YamlIgnore]
    public int OnDeserializingCount { get; private set; }

    [YamlIgnore]
    public int OnDeserializedCount { get; private set; }

    [YamlIgnore]
    public int OnSerializingCount { get; private set; }

    [YamlIgnore]
    public int OnSerializedCount { get; private set; }

    public void OnDeserializing() => OnDeserializingCount++;

    public void OnDeserialized() => OnDeserializedCount++;

    public void OnSerializing() => OnSerializingCount++;

    public void OnSerialized() => OnSerializedCount++;
}

internal sealed class GeneratedRequiredPayload
{
    [YamlRequired]
    public int RequiredValue { get; set; }
}

internal sealed class GeneratedYamlRequiredInitOnlyPayload
{
    [YamlRequired]
    public string Name { get; init; } = string.Empty;

    public int Age { get; init; }
}

internal sealed class GeneratedJsonRequiredInitOnlyPayload
{
    [YamlRequired]
    public string Name { get; init; } = string.Empty;

    public int Age { get; init; }
}

internal sealed class GeneratedOptionalInitOnlyPayload
{
    public string Name { get; init; } = "fallback";

    public int Age { get; init; } = 7;
}

internal sealed class GeneratedNullableInitOnlyPayload
{
    public string? NullableName { get; init; }

    public string NonNullableName { get; init; } = "fallback";
}

internal sealed class GeneratedExtensionDataDictionaryPayload
{
    public int Known { get; set; }

    [YamlExtensionData]
    public Dictionary<string, object?>? Extra { get; set; }
}

internal sealed class GeneratedExtensionDataMappingPayload
{
    [YamlExtensionData]
    public YamlMapping? Extra { get; set; }
}

internal sealed class GeneratedInterfaceExtensionDataDictionaryPayload
{
    public int Known { get; set; }

    [YamlExtensionData]
    public IDictionary<string, object?>? Extra { get; set; }
}

internal sealed class GeneratedReadOnlyExtensionDataDictionaryPayload
{
    public int Known { get; set; }

    [YamlExtensionData]
    public IReadOnlyDictionary<string, object?>? Extra { get; set; }
}

internal sealed class GeneratedPrePopulatedReadOnlyExtensionDataDictionaryPayload
{
    public int Known { get; set; }

    [YamlExtensionData]
    public IReadOnlyDictionary<string, object?> Extra { get; set; } = ImmutableDictionary<string, object?>.Empty.Add("existing", "kept");
}

internal sealed class GeneratedConstructorReadOnlyExtensionDataDictionaryPayload
{
    public GeneratedConstructorReadOnlyExtensionDataDictionaryPayload(int known)
    {
        Known = known;
    }

    public int Known { get; }

    [YamlExtensionData]
    public IReadOnlyDictionary<string, object?>? Extra { get; set; }
}

internal sealed class GeneratedInitOnlyReadOnlyExtensionDataDictionaryPayload
{
    public int Known { get; set; }

    [YamlExtensionData]
    public IReadOnlyDictionary<string, object?> Extra { get; init; } = ImmutableDictionary<string, object?>.Empty.Add("existing", "kept");
}

internal sealed class GeneratedInitOnlyExtensionDataDictionaryPayload
{
    public int Known { get; set; }

    [YamlExtensionData]
    public Dictionary<string, object?> Extra { get; init; } = new(StringComparer.Ordinal);
}

internal sealed class GeneratedInitOnlyExtensionDataMappingPayload
{
    public int Known { get; set; }

    [YamlExtensionData]
    public YamlMapping Extra { get; init; } = new();
}

internal sealed class GeneratedMemberConverterPayload
{
    [YamlConverter(typeof(ConstantIntConverter))]
    public int Value { get; set; }
}

[YamlConverter(typeof(GeneratedTypeConverter))]
internal sealed class GeneratedTypeWithConverter
{
    public int Value { get; set; }
}

internal sealed class GeneratedTypeConverter : YamlConverter<GeneratedTypeWithConverter>
{
    public override GeneratedTypeWithConverter? Read(YamlReader reader)
    {
        if (reader.TokenType is YamlTokenType.Scalar && YamlScalar.IsNull(reader.ScalarValue.AsSpan()))
        {
            reader.Read();
            return null;
        }

        if (reader.TokenType != YamlTokenType.Scalar)
        {
            throw YamlThrowHelper.ThrowExpectedScalar(reader);
        }

        if (!YamlScalar.TryParseInt64(reader.ScalarValue.AsSpan(), out var parsed))
        {
            throw YamlThrowHelper.ThrowInvalidIntegerScalar(reader);
        }

        reader.Read();
        return new GeneratedTypeWithConverter { Value = (int)parsed };
    }

    public override void Write(YamlWriter writer, GeneratedTypeWithConverter value)
        => writer.WriteScalar(value.Value);
}

[YamlConverter(typeof(GeneratedOpenGenericBoxConverter<>))]
internal sealed class GeneratedOpenGenericBox<T>
{
    public GeneratedOpenGenericBox(T? value) => Value = value;

    public T? Value { get; }
}

internal sealed class GeneratedOpenGenericBoxConverter<T> : YamlConverter<GeneratedOpenGenericBox<T>?>
{
    public override GeneratedOpenGenericBox<T>? Read(YamlReader reader)
    {
        if (reader.TokenType is YamlTokenType.Scalar && YamlScalar.IsNull(reader.ScalarValue.AsSpan()))
        {
            reader.Read();
            return null;
        }

        var scalar = reader.GetScalarValue();
        reader.Read();
        return new GeneratedOpenGenericBox<T>((T)Convert.ChangeType(scalar, typeof(T), CultureInfo.InvariantCulture));
    }

    public override void Write(YamlWriter writer, GeneratedOpenGenericBox<T>? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteScalar(Convert.ToString(value.Value, CultureInfo.InvariantCulture));
    }
}

internal sealed class GeneratedOpenGenericCell<T>
{
    public T? Value { get; set; }
}

internal sealed class GeneratedOpenGenericCellConverter<T> : YamlConverter<GeneratedOpenGenericCell<T>?>
{
    public override GeneratedOpenGenericCell<T>? Read(YamlReader reader)
    {
        if (reader.TokenType is YamlTokenType.Scalar && YamlScalar.IsNull(reader.ScalarValue.AsSpan()))
        {
            reader.Read();
            return null;
        }

        var scalar = reader.GetScalarValue();
        reader.Read();
        return new GeneratedOpenGenericCell<T> { Value = (T)Convert.ChangeType(scalar, typeof(T), CultureInfo.InvariantCulture) };
    }

    public override void Write(YamlWriter writer, GeneratedOpenGenericCell<T>? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteScalar(Convert.ToString(value.Value, CultureInfo.InvariantCulture));
    }
}

internal sealed class GeneratedOpenGenericConverterHolder
{
    public GeneratedOpenGenericBox<int>? Number { get; set; }

    [YamlConverter(typeof(GeneratedOpenGenericCellConverter<>))]
    public GeneratedOpenGenericCell<string>? Text { get; set; }
}

[YamlPolymorphic]
[YamlDerivedType(typeof(GeneratedGenericDog<>), "dog")]
internal abstract class GeneratedGenericAnimal<T>
{
    public T? Name { get; set; }
}

internal sealed class GeneratedGenericDog<T> : GeneratedGenericAnimal<T>
{
    public int BarkVolume { get; set; }
}

[YamlPolymorphic]
[YamlDerivedType(typeof(GeneratedWrappedLeaf<>), "leaf")]
internal abstract class GeneratedWrapperNode<T>
{
    public int Depth { get; set; }
}

internal sealed class GeneratedWrappedLeaf<T> : GeneratedWrapperNode<List<T>>
{
    public string Label { get; set; } = string.Empty;
}

internal sealed class GeneratedConvertedScalar
{
    public GeneratedConvertedScalar(int value) => Value = value;
    public int Value { get; }
}

internal sealed class GeneratedConvertedScalarHolder
{
    public GeneratedConvertedScalar? Scalar { get; set; }
}

internal sealed class GeneratedConvertedScalarConverter : YamlConverter<GeneratedConvertedScalar>
{
    public override GeneratedConvertedScalar? Read(YamlReader reader)
    {
        if (reader.TokenType != YamlTokenType.Scalar)
        {
            throw new InvalidOperationException();
        }

        var value = reader.ScalarValue;
        reader.Read();
        return new GeneratedConvertedScalar(value is null ? -1 : int.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
    }

    public override void Write(YamlWriter writer, GeneratedConvertedScalar value)
        => writer.WriteScalar(value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

internal sealed class RuntimeIntConverter(int replacementValue) : YamlConverter<int>
{
    public override int Read(YamlReader reader)
    {
        reader.Skip();
        return replacementValue;
    }

    public override void Write(YamlWriter writer, int value)
        => writer.WriteScalar(replacementValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

internal sealed class RuntimeGuidConverter(string marker, Guid replacementValue) : YamlConverter<Guid>
{
    public override Guid Read(YamlReader reader)
    {
        var scalar = reader.ScalarValue ?? string.Empty;
        reader.Read();
        return string.Equals(scalar, marker, StringComparison.Ordinal) ? replacementValue : Guid.Parse(scalar);
    }

    public override void Write(YamlWriter writer, Guid value)
        => writer.WriteScalar(value == replacementValue ? marker : value.ToString("D"));
}

internal sealed class RuntimeNullableGuidConverter(string marker, Guid replacementValue) : YamlConverter<Guid?>
{
    public override Guid? Read(YamlReader reader)
    {
        if (YamlScalar.IsNull(reader))
        {
            reader.Read();
            return null;
        }

        var scalar = reader.ScalarValue ?? string.Empty;
        reader.Read();
        return string.Equals(scalar, marker, StringComparison.Ordinal) ? replacementValue : Guid.Parse(scalar);
    }

    public override void Write(YamlWriter writer, Guid? value)
        => writer.WriteScalar(value == replacementValue ? marker : value.GetValueOrDefault().ToString("D"));
}

internal sealed class GeneratedRuntimeConverterHolder
{
    public Guid Id { get; set; }

    public Guid? OptionalId { get; set; }
}

internal sealed class CountingRuntimeGuidConverterFactory(string marker, Guid replacementValue) : YamlConverterFactory
{
    public int CanConvertCount { get; private set; }

    public int CreateConverterCount { get; private set; }

    public override bool CanConvert(Type typeToConvert)
    {
        CanConvertCount++;
        return typeToConvert == typeof(Guid);
    }

    public override YamlConverter CreateConverter(Type typeToConvert, YamlSerializerOptions options)
    {
        CreateConverterCount++;
        return new RuntimeGuidConverter(marker, replacementValue);
    }
}

internal sealed class ThrowingGeneratedConverterFactory : YamlConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(GeneratedConvertedScalar);

    public override YamlConverter CreateConverter(Type typeToConvert, YamlSerializerOptions options)
        => throw new InvalidOperationException("Factory should not be called: a converter that precedes it handles the type.");
}

internal sealed class ParityNegateFactory : YamlConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(int);

    public override YamlConverter CreateConverter(Type typeToConvert, YamlSerializerOptions options) => new ParityNegateConverter();
}

internal sealed class ParityNegateConverter : YamlConverter<int>
{
    public override int Read(YamlReader reader)
    {
        var value = -int.Parse(reader.GetScalarValue(), CultureInfo.InvariantCulture);
        reader.Read();
        return value;
    }

    public override void Write(YamlWriter writer, int value) => writer.WriteScalar(-value);
}

internal sealed class ParityUntypedStringConverter : YamlConverter
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(string);

    public override object? Read(YamlReader reader, Type typeToConvert)
    {
        var value = "read " + reader.GetScalarValue();
        reader.Read();
        return value;
    }

    public override void Write(YamlWriter writer, object? value) => writer.WriteScalar(value is null ? "none" : "written " + value);
}

internal sealed class ParityConvertedMembers
{
    public int Value { get; set; }

    public int? Optional { get; set; }

    public string? Text { get; set; }

    public List<int>? Items { get; set; }
}

[YamlSourceGenerationOptions(Converters = [typeof(ParityNegateFactory), typeof(ConstantIntConverter), typeof(ParityUntypedStringConverter)])]
[YamlSerializable(typeof(ParityConvertedMembers))]
internal sealed partial class ParityFactoryFirstContext : YamlSerializerContext;

[YamlSourceGenerationOptions(Converters = [typeof(ConstantIntConverter), typeof(ParityNegateFactory)])]
[YamlSerializable(typeof(ParityConvertedMembers))]
internal sealed partial class ParityConverterFirstContext : YamlSerializerContext;

internal sealed class ParityInitConstructed
{
    [ThreadStatic]
    public static int CreatedCount;

    private readonly string _name = "";

    public ParityInitConstructed(int id)
    {
        CreatedCount++;
        Id = id;
    }

    public int Id { get; }

    public required string Name { get => _name; init => _name = value ?? throw new ArgumentNullException(nameof(value)); }

    public required int Mutable { get; set; }

    public int WithDefault { get; init; } = 5;

    [YamlExtensionData]
    public Dictionary<string, object?> Extra { get; init; } = new(StringComparer.Ordinal) { ["initial"] = 1L };
}

internal sealed class ParityInitGeneric<T>(T id)
{
    public T Id { get; } = id;

    public required T Name { get; init; }

    public T? Other { get; init; } = id;
}

internal sealed class ParityInParameter(in int id)
{
    public int Id { get; } = id;

    public required string Name { get; init; }
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct ParityInitStruct
{
    [YamlConstructor]
    public ParityInitStruct(int id)
    {
        Id = id;
        WithDefault = 5;
    }

    public int Id { get; }

    public int WithDefault { get; init; }
}

internal sealed class ParityFieldConstructed(int a, int b)
{
    public readonly int A = a;

    [YamlPropertyName("renamed")]
    [YamlConverter(typeof(ParityNegateConverter))]
    public readonly int B = b;
}

internal sealed class ParityDuplicatedField
{
    [YamlPropertyName("x")]
    public string? Field;

    [YamlPropertyName("x")]
    public string? Property { get; set; }
}

internal sealed class ParityNullability
{
    [AllowNull]
    public string AllowNull { get; set; } = "x";

    [DisallowNull]
    public string? DisallowNull { get; set; } = "x";

    [MaybeNull]
    public string MaybeNull { get; set; } = "x";

    [NotNull]
    public string? NotNull { get; set; } = "x";

    public string NonNullable { get; set; } = "x";

    public string? Nullable { get; set; } = "x";
}

internal class ParityBox<T>
{
    public T Value { get; set; } = default!;
}

internal sealed class ParityDerivedBox : ParityBox<string>;

internal sealed class ParityNotNullBox<T>
    where T : notnull
{
    public T Value { get; set; } = default!;

    public T? Optional { get; set; }
}

internal sealed class ParityClassBox<T>
    where T : class
{
    public T Value { get; set; } = default!;
}

internal sealed class ParityConstructedNullability<T>([AllowNull] string allowNull, [DisallowNull] string? disallowNull, T generic)
{
    public string AllowNull { get; } = allowNull ?? "";

    public string? DisallowNull { get; } = disallowNull;

    public T Generic { get; } = generic;
}

[YamlConverter(typeof(ParityNullWritingConverter))]
internal sealed class ParityNullWriting;

internal sealed class ParityNullWritingConverter : YamlConverter<ParityNullWriting?>
{
    public override ParityNullWriting? Read(YamlReader reader)
    {
        reader.Skip();
        return new ParityNullWriting();
    }

    public override void Write(YamlWriter writer, ParityNullWriting? value) => writer.WriteScalar(value is null ? "none" : "item");
}

internal sealed class ParityNullWritingHolder
{
    public ParityNullWriting? Value { get; set; }

    public List<ParityNullWriting?> Items { get; set; } = [null, new()];

    public Dictionary<string, ParityNullWriting?> Map { get; set; } = new(StringComparer.Ordinal) { ["a"] = null };
}

[YamlPolymorphic(TypeDiscriminatorPropertyName = " ")]
[YamlDerivedType(typeof(ParityBlankDiscriminatorDerived), "d")]
internal class ParityBlankDiscriminatorBase
{
    public int X { get; set; }
}

internal sealed class ParityBlankDiscriminatorDerived : ParityBlankDiscriminatorBase;

internal sealed class ParityExtensionData
{
    public int Id { get; set; }

    [YamlExtensionData]
    public Dictionary<string, object?>? Extra { get; set; }
}

[YamlSerializable(typeof(ParityInitConstructed))]
[YamlSerializable(typeof(ParityInitGeneric<string>))]
[YamlSerializable(typeof(ParityInitGeneric<int>), TypeInfoPropertyName = "ParityInitGenericOfInt32")]
[YamlSerializable(typeof(ParityInParameter))]
[YamlSerializable(typeof(ParityInitStruct))]
[YamlSerializable(typeof(ParityFieldConstructed))]
[YamlSerializable(typeof(ParityDuplicatedField))]
[YamlSerializable(typeof(ParityNullability))]
[YamlSerializable(typeof(ParityBox<string>))]
[YamlSerializable(typeof(ParityDerivedBox))]
[YamlSerializable(typeof(ParityNotNullBox<string>))]
[YamlSerializable(typeof(ParityClassBox<string>))]
[YamlSerializable(typeof(ParityConstructedNullability<string>))]
[YamlSerializable(typeof(ParityNullWritingHolder))]
[YamlSerializable(typeof(ParityBlankDiscriminatorBase))]
[YamlSerializable(typeof(ParityExtensionData))]
[YamlSerializable(typeof(Dictionary<int, int>))]
[YamlSerializable(typeof(Dictionary<bool, int>))]
[YamlSerializable(typeof(Dictionary<decimal, int>))]
[YamlSerializable(typeof(Dictionary<DateOnly, int>))]
[YamlSerializable(typeof(Dictionary<Guid, int>))]
[YamlSerializable(typeof(Dictionary<TimeSpan, int>))]
[YamlSerializable(typeof(Dictionary<Uri, int>))]
internal sealed partial class ParityYamlSerializerContext : YamlSerializerContext;

[YamlSourceGenerationOptions(IncludeFields = true)]
[YamlSerializable(typeof(ParityFieldConstructed))]
[YamlSerializable(typeof(ParityDuplicatedField))]
internal sealed partial class ParityIncludeFieldsContext : YamlSerializerContext;

[YamlSourceGenerationOptions(IncludeFields = false)]
[YamlSerializable(typeof(ParityFieldConstructed))]
[YamlSerializable(typeof(ParityDuplicatedField))]
internal sealed partial class ParityExcludeFieldsContext : YamlSerializerContext;

internal sealed class GeneratedYamlCtorModel
{
#pragma warning disable IDE0060 // Remove unused parameter
    [YamlConstructor]
    public GeneratedYamlCtorModel(string name, int age, bool ignored = false)
#pragma warning restore IDE0060 // Remove unused parameter
    {
        Name = name;
        Age = age;
    }

    public string Name { get; }

    public int Age { get; }
}

internal sealed class GeneratedJsonCtorModel
{
    [YamlConstructor]
    public GeneratedJsonCtorModel(string name, int age)
    {
        Name = name;
        Age = age;
    }

    public string Name { get; }

    public int Age { get; }
}

internal sealed class GeneratedInternalYamlCtorModel
{
    [YamlConstructor]
    internal GeneratedInternalYamlCtorModel(string name, int age)
    {
        Name = name;
        Age = age;
    }

    public string Name { get; }

    public int Age { get; }
}

internal sealed class GeneratedInternalJsonCtorModel
{
    [YamlConstructor]
    internal GeneratedInternalJsonCtorModel(string name, int age)
    {
        Name = name;
        Age = age;
    }

    public string Name { get; }

    public int Age { get; }
}

internal sealed class GeneratedPrivateMemberModel
{
    [YamlInclude]
    private string _name = string.Empty;

    [YamlInclude]
    private int Age { get; set; }

    public string GetName() => _name;

    public int GetAge() => Age;

    public void Initialize(string name, int age)
    {
        _name = name;
        Age = age;
    }
}

internal sealed class GeneratedPrivateSetterModel
{
    [YamlInclude]
    public string Name { get; private set; } = string.Empty;
}

internal sealed class GeneratedPrivateInitOnlyModel
{
    [YamlInclude]
    private string Secret { get; init; } = string.Empty;

    public string GetSecret() => Secret;
}

internal struct GeneratedPrivateStructModel
{
#pragma warning disable IDE0044 // Add readonly modifier
    [YamlInclude]
    private int _value;
#pragma warning restore IDE0044

    [YamlInclude]
    private string? Text { get; set; }

    public readonly int GetValue() => _value;

    public readonly string? GetText() => Text;
}

internal class GeneratedProtectedMemberBase
{
    [YamlInclude]
    protected string Inherited { get; set; } = string.Empty;

    public string GetInherited() => Inherited;
}

internal sealed class GeneratedProtectedMemberModel : GeneratedProtectedMemberBase
{
}

internal sealed class GeneratedPrivateCtorModel
{
#pragma warning disable IDE0051 // Remove unused private member
    [YamlConstructor]
    private GeneratedPrivateCtorModel(string name, int age)
    {
        Name = name;
        Age = age;
    }
#pragma warning restore IDE0051

    public string Name { get; }

    public int Age { get; }
}

internal sealed class GeneratedPrivateParameterlessCtorModel
{
    [YamlConstructor]
    private GeneratedPrivateParameterlessCtorModel()
    {
    }

    public string Name { get; set; } = string.Empty;
}

internal sealed class GeneratedPrivateCtorWithInitOnlyModel
{
#pragma warning disable IDE0051 // Remove unused private member
    [YamlConstructor]
    private GeneratedPrivateCtorWithInitOnlyModel(string name) => Name = name;
#pragma warning restore IDE0051

    public string Name { get; }

    public int Age { get; init; }

    public required string Tag { get; init; }
}

internal sealed class GeneratedPrivateExtensionDataModel
{
    public string Name { get; set; } = string.Empty;

    [YamlExtensionData]
    private Dictionary<string, object?> Extra { get; set; } = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, object?> GetExtra() => Extra;
}

internal abstract class GeneratedGenericPayloadBase
{
    public int Id { get; set; }
}

internal sealed class GeneratedGenericPayload : GeneratedGenericPayloadBase
{
}

internal sealed class GeneratedOtherGenericPayload : GeneratedGenericPayloadBase
{
}

internal sealed class GeneratedConstrainedEnvelope<T>
    where T : notnull, GeneratedGenericPayloadBase
{
#pragma warning disable IDE0051 // Remove unused private member
    [YamlConstructor]
    private GeneratedConstrainedEnvelope(T body) => Body = body;
#pragma warning restore IDE0051

#pragma warning disable IDE0044 // Add readonly modifier
    [YamlInclude]
    private string _tag = string.Empty;
#pragma warning restore IDE0044

    [YamlInclude]
    private int Version { get; set; }

    public T Body { get; }

    public string GetTag() => _tag;

    public int GetVersion() => Version;
}

/// <summary>
/// Mirrors the System.Text.Json repro from https://github.com/dotnet/runtime/issues/133369: an unconstrained
/// generic type whose only constructor is private. The accessor must not name the closed type <c>Wrapper&lt;int&gt;</c>.
/// </summary>
internal sealed class GeneratedPrivateCtorGenericWrapper<T>
{
#pragma warning disable IDE0051 // Remove unused private member
    [YamlConstructor]
    private GeneratedPrivateCtorGenericWrapper(T value) => Value = value;
#pragma warning restore IDE0051

    public T Value { get; }
}

internal struct GeneratedUnmanagedHolder<T>
    where T : unmanaged
{
#pragma warning disable IDE0044 // Add readonly modifier
    [YamlInclude]
    private T _value;
#pragma warning restore IDE0044

    public readonly T GetValue() => _value;
}

internal static class GeneratedGenericOuter<TOuter>
    where TOuter : class
{
    internal sealed class Inner<TInner>
        where TInner : struct
    {
#pragma warning disable IDE0044 // Add readonly modifier
#pragma warning disable CS0649 // Field is never assigned to
        [YamlInclude]
        private TInner _inner;
#pragma warning restore CS0649
#pragma warning restore IDE0044

        public TInner GetInner() => _inner;
    }
}

internal sealed record GeneratedFunctionDto(string Name, string? Description, string Abbreviation);

internal sealed class GeneratedPopulateChild
{
    public int Existing { get; set; }

    public int Added { get; set; }
}

internal sealed class GeneratedPopulateContainer
{
    public GeneratedPopulateChild Child { get; } = new() { Existing = 1 };

    public List<int> Numbers { get; } = [1, 2];
}

internal sealed class GeneratedYamlNodePayload
{
    public string Name { get; set; } = string.Empty;

    public YamlNode? Content { get; set; }
}

[YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
internal sealed class GeneratedPopulateViaTypeAttributeContainer
{
    public GeneratedPopulateChild Child { get; } = new() { Existing = 1 };

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Replace)]
    public List<int> Numbers { get; } = [1, 2];
}

[StructLayout(LayoutKind.Auto)]
internal struct GeneratedPopulateStructChild
{
    public int Existing { get; set; }

    public int Added { get; set; }
}

internal sealed class GeneratedPopulateStructContainer
{
    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public GeneratedPopulateStructChild Child { get; set; } = new() { Existing = 1 };
}

internal sealed class GeneratedReadOnlyPopulateStructContainer
{
    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public GeneratedPopulateStructChild Child { get; } = new() { Existing = 1 };
}

internal sealed class GeneratedYamlIgnoreConditions
{
    public int Keep { get; set; }

    [YamlIgnore]
    public int Always { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.Never)]
    public int Never { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingDefault)]
    public int Default { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
    public string? Null { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWriting)]
    public int WriteOnly { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenReading)]
    public int ReadOnly { get; set; }
}

[YamlSerializable(typeof(GeneratedPerson))]
[YamlSerializable(typeof(GeneratedContainer))]
[YamlSerializable(typeof(GeneratedPrimitives))]
[YamlSerializable(typeof(GeneratedWellKnownScalars))]
[YamlSerializable(typeof(GeneratedUriAndCultureScalars))]
[YamlSerializable(typeof(GeneratedNullableScalars))]
[YamlSerializable(typeof(GeneratedModernScalars))]
[YamlSerializable(typeof(GeneratedColor))]
[YamlSerializable(typeof(bool))]
[YamlSerializable(typeof(int))]
[YamlSerializable(typeof(int?))]
[YamlSerializable(typeof(GeneratedCollections))]
[YamlSerializable(typeof(GeneratedMoreCollections))]
[YamlSerializable(typeof(GeneratedObservableCollectionHolder))]
[YamlSerializable(typeof(List<int>))]
[YamlSerializable(typeof(ObservableCollection<string>))]
[YamlSerializable(typeof(Dictionary<string, int>))]
[YamlSerializable(typeof(Dictionary<int, int>))]
[YamlSerializable(typeof(Dictionary<int, string>))]
[YamlSerializable(typeof(IReadOnlyList<int>))]
[YamlSerializable(typeof(ISet<string>))]
[YamlSerializable(typeof(IReadOnlySet<string>))]
[YamlSerializable(typeof(HashSet<int>))]
[YamlSerializable(typeof(IReadOnlyDictionary<GeneratedColor, int>))]
[YamlSerializable(typeof(ImmutableArray<int>))]
[YamlSerializable(typeof(ImmutableList<string>))]
[YamlSerializable(typeof(int[]))]
[YamlSerializable(typeof(GeneratedReferenceNode))]
[YamlSerializable(typeof(GeneratedReferenceContainer))]
[YamlSerializable(typeof(GeneratedAnimal))]
[YamlSerializable(typeof(GeneratedZoo))]
[YamlSerializable(typeof(GeneratedTaggedAnimal))]
[YamlSerializable(typeof(GeneratedTaggedZoo))]
[YamlSerializable(typeof(GeneratedDefaultAnimal))]
[YamlSerializable(typeof(GeneratedDefaultZoo))]
[YamlSerializable(typeof(GeneratedYamlDefaultAnimal))]
[YamlSerializable(typeof(GeneratedYamlDefaultZoo))]
[YamlSerializable(typeof(GeneratedFallbackShape))]
[YamlSerializable(typeof(GeneratedFallbackZoo))]
[YamlSerializable(typeof(GeneratedInterfaceHolder))]
[YamlSerializable(typeof(GeneratedConcreteNode))]
[YamlDerivedTypeMapping(typeof(IGeneratedNode), typeof(GeneratedConcreteNode), "concrete")]
[YamlSerializable(typeof(GeneratedJsonIntAnimal))]
[YamlSerializable(typeof(GeneratedJsonIntZoo))]
[YamlSerializable(typeof(GeneratedYamlIntAnimal))]
[YamlSerializable(typeof(GeneratedYamlIntZoo))]
[YamlSerializable(typeof(GeneratedJsonFallbackShape))]
[YamlSerializable(typeof(GeneratedJsonFallbackZoo))]
[YamlSerializable(typeof(GeneratedLifecycleCallbacks))]
[YamlSerializable(typeof(GeneratedRequiredPayload))]
[YamlSerializable(typeof(GeneratedOptionsPayload))]
[YamlSerializable(typeof(GeneratedReadOnlyPropertyPayload))]
[YamlSerializable(typeof(GeneratedConstructorParametersPayload))]
[YamlSerializable(typeof(GeneratedNullableAnnotationsPayload))]
[YamlSerializable(typeof(GeneratedYamlRequiredInitOnlyPayload))]
[YamlSerializable(typeof(GeneratedJsonRequiredInitOnlyPayload))]
[YamlSerializable(typeof(GeneratedOptionalInitOnlyPayload))]
[YamlSerializable(typeof(GeneratedNullableInitOnlyPayload))]
[YamlSerializable(typeof(GeneratedExtensionDataDictionaryPayload))]
[YamlSerializable(typeof(GeneratedExtensionDataMappingPayload))]
[YamlSerializable(typeof(GeneratedInterfaceExtensionDataDictionaryPayload))]
[YamlSerializable(typeof(GeneratedReadOnlyExtensionDataDictionaryPayload))]
[YamlSerializable(typeof(GeneratedPrePopulatedReadOnlyExtensionDataDictionaryPayload))]
[YamlSerializable(typeof(GeneratedConstructorReadOnlyExtensionDataDictionaryPayload))]
[YamlSerializable(typeof(GeneratedInitOnlyReadOnlyExtensionDataDictionaryPayload))]
[YamlSerializable(typeof(GeneratedInitOnlyExtensionDataDictionaryPayload))]
[YamlSerializable(typeof(GeneratedInitOnlyExtensionDataMappingPayload))]
[YamlSerializable(typeof(GeneratedAttributedUnmappedPayload))]
[YamlSerializable(typeof(GeneratedAttributedExtensionDataPayload))]
[YamlSerializable(typeof(GeneratedMemberConverterPayload))]
[YamlSerializable(typeof(GeneratedTypeWithConverter))]
[YamlSerializable(typeof(GeneratedOpenGenericBox<int>))]
[YamlSerializable(typeof(GeneratedOpenGenericConverterHolder))]
[YamlSerializable(typeof(GeneratedGenericAnimal<string>))]
[YamlSerializable(typeof(GeneratedWrapperNode<List<int>>))]
[YamlSerializable(typeof(GeneratedRuntimeConverterHolder))]
[YamlSerializable(typeof(GeneratedYamlCtorModel))]
[YamlSerializable(typeof(GeneratedJsonCtorModel))]
[YamlSerializable(typeof(GeneratedInternalYamlCtorModel))]
[YamlSerializable(typeof(GeneratedInternalJsonCtorModel))]
[YamlSerializable(typeof(GeneratedPrivateMemberModel))]
[YamlSerializable(typeof(GeneratedPrivateSetterModel))]
[YamlSerializable(typeof(GeneratedPrivateInitOnlyModel))]
[YamlSerializable(typeof(GeneratedPrivateStructModel))]
[YamlSerializable(typeof(GeneratedProtectedMemberModel))]
[YamlSerializable(typeof(GeneratedPrivateCtorModel))]
[YamlSerializable(typeof(GeneratedPrivateParameterlessCtorModel))]
[YamlSerializable(typeof(GeneratedPrivateCtorWithInitOnlyModel))]
[YamlSerializable(typeof(GeneratedPrivateExtensionDataModel))]
[YamlSerializable(typeof(GeneratedGenericPayload))]
[YamlSerializable(typeof(GeneratedOtherGenericPayload))]
[YamlSerializable(typeof(GeneratedConstrainedEnvelope<GeneratedGenericPayload>))]
[YamlSerializable(typeof(GeneratedConstrainedEnvelope<GeneratedOtherGenericPayload>))]
[YamlSerializable(typeof(GeneratedPrivateCtorGenericWrapper<int>))]
[YamlSerializable(typeof(GeneratedPrivateCtorGenericWrapper<string>))]
[YamlSerializable(typeof(GeneratedUnmanagedHolder<double>))]
[YamlSerializable(typeof(GeneratedGenericOuter<object>.Inner<int>))]
[YamlSerializable(typeof(GeneratedPopulateChild))]
[YamlSerializable(typeof(GeneratedPopulateContainer))]
[YamlSerializable(typeof(GeneratedPopulateViaTypeAttributeContainer))]
[YamlSerializable(typeof(GeneratedPopulateStructChild))]
[YamlSerializable(typeof(GeneratedPopulateStructContainer))]
[YamlSerializable(typeof(GeneratedReadOnlyPopulateStructContainer))]
[YamlSerializable(typeof(YamlValue))]
[YamlSerializable(typeof(YamlNode))]
[YamlSerializable(typeof(GeneratedYamlNodePayload))]
[YamlSerializable(typeof(GeneratedYamlIgnoreConditions))]
internal sealed partial class TestYamlSerializerContext : YamlSerializerContext
{
    public TestYamlSerializerContext()
    {
    }

    public TestYamlSerializerContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}

[YamlSourceGenerationOptions(
    WriteIndented = false,
    IndentBlockSequences = false,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingNull,
    BlockSequenceMappingStyle = YamlSequenceItemStyle.Expanded,
    BlockSequenceSequenceStyle = YamlSequenceItemStyle.Compact,
    PropertyNamingPolicy = YamlKnownNamingPolicy.CamelCase,
    DictionaryKeyPolicy = YamlKnownNamingPolicy.CamelCase)]
[YamlSerializable(typeof(GeneratedWithDefaultOptions))]
[YamlSerializable(typeof(GeneratedFunctionDto))]
internal sealed partial class TestYamlSerializerContextWithOptions : YamlSerializerContext
{
    public TestYamlSerializerContextWithOptions()
    {
    }

    public TestYamlSerializerContextWithOptions(YamlSerializerOptions options)
        : base(options)
    {
    }
}

[YamlSourceGenerationOptions(StringStyle = ScalarStyle.Literal)]
[YamlSerializable(typeof(GeneratedLiteralStrings))]
internal sealed partial class TestYamlSerializerContextWithLiteralStrings : YamlSerializerContext
{
}

[YamlSerializable(typeof(GeneratedScriptStrings))]
internal sealed partial class TestYamlSerializerContextWithStringStyleAttribute : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(PropertyNamingPolicy = YamlKnownNamingPolicy.SnakeCaseLower)]
[YamlSerializable(typeof(GeneratedNamingPolicyPayload))]
internal sealed partial class TestYamlSerializerContextWithSnakeCaseNamingPolicy : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(
    Converters = new[] { typeof(ConstantIntConverter) })]
[YamlSerializable(typeof(int))]
internal sealed partial class TestYamlSerializerContextWithConverters : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(
    Converters = new[] { typeof(GeneratedConvertedScalarConverter), typeof(ThrowingGeneratedConverterFactory) })]
[YamlSerializable(typeof(GeneratedConvertedScalar))]
[YamlSerializable(typeof(GeneratedConvertedScalarHolder))]
internal sealed partial class TestYamlSerializerContextWithNestedConverter : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(
    Schema = YamlSchemaKind.Extended,
    UseSchema = true)]
[YamlSerializable(typeof(GeneratedSchemaAwareScalars))]
internal sealed partial class TestYamlSerializerContextWithSchema : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(
    PropertyNamingPolicy = YamlKnownNamingPolicy.PascalCase,
    DictionaryKeyPolicy = YamlKnownNamingPolicy.PascalCase)]
[YamlSerializable(typeof(GeneratedWithPascalCaseOptions))]
internal sealed partial class TestYamlSerializerContextWithPascalCase : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(
    UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow)]
[YamlSerializable(typeof(GeneratedWithDefaultOptions))]
internal sealed partial class TestYamlSerializerContextWithStrictUnmappedMembers : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(
    PreferredObjectCreationHandling = YamlObjectCreationHandling.Populate)]
[YamlSerializable(typeof(GeneratedPopulateChild))]
[YamlSerializable(typeof(GeneratedPopulateContainer))]
internal sealed partial class TestYamlSerializerContextWithPopulate : YamlSerializerContext
{
}

internal abstract class RuntimeConverterBaseYamlSerializerContext(YamlSerializerOptions options)
    : YamlSerializerContext(options with
    {
        Converters =
        [
            new RuntimeGuidConverter("base:id", Guid.Parse("77777777-7777-7777-7777-777777777777")),
            .. options.Converters,
        ],
    })
{
    protected RuntimeConverterBaseYamlSerializerContext()
        : this(new YamlSerializerOptions())
    {
    }
}

[YamlSerializable(typeof(GeneratedRuntimeConverterHolder))]
internal sealed partial class RuntimeConverterBaseYamlSerializerContextImpl : RuntimeConverterBaseYamlSerializerContext
{
}

/// <summary>
/// A factory that asks the resolver for type metadata, which for <c>Default</c> is the context it initializes: of a type
/// that the context does not generate, and of a type that it generates.
/// </summary>
internal sealed class ResolvingGuidConverterFactory : YamlConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(Guid);

    public override YamlConverter CreateConverter(Type typeToConvert, YamlSerializerOptions options)
    {
        _ = options.TypeInfoResolver?.GetTypeInfo(typeof(Uri), options);
        _ = options.TypeInfoResolver?.GetTypeInfo(typeof(GeneratedRuntimeConverterHolder), options);
        return new RuntimeGuidConverter("factory:id", Guid.Parse("88888888-8888-8888-8888-888888888888"));
    }
}

internal abstract class ResolvingFactoryBaseYamlSerializerContext(YamlSerializerOptions options)
    : YamlSerializerContext(options with { Converters = [new ResolvingGuidConverterFactory(), .. options.Converters] })
{
    protected ResolvingFactoryBaseYamlSerializerContext()
        : this(new YamlSerializerOptions())
    {
    }
}

[YamlSerializable(typeof(GeneratedRuntimeConverterHolder))]
internal sealed partial class ResolvingFactoryBaseYamlSerializerContextImpl : ResolvingFactoryBaseYamlSerializerContext
{
}

[YamlSerializable(typeof(GeneratedTransitiveConfig))]
internal sealed partial class TransitiveYamlSerializerContext : YamlSerializerContext
{
}

[YamlSerializable(typeof(GeneratedPerson), TypeInfoPropertyName = "GeneratedPersonTypeInfo")]
[YamlSerializable(typeof(Dictionary<string, int>), TypeInfoPropertyName = "IntMapTypeInfo")]
internal sealed partial class TestYamlSerializerContextWithCustomPropertyNames : YamlSerializerContext
{
}

internal sealed class GeneratedGetOnlyPropertyPayload
{
    public int A { get; } = 1;
}

internal sealed class GeneratedPublicFieldPayload
{
    public int F;
}

internal sealed class GeneratedLongTuplePayload
{
    public (int A, int B, int C, int D, int E, int F, int G, string H, int I) Long { get; set; }

    public ValueTuple<int> Single { get; set; }

    public List<(int, int)>? List { get; set; }

    public (int, int)? Nullable { get; set; }
}

internal sealed class GeneratedValueTuplePayload
{
    public (int A, string B) Value { get; set; }
}

[YamlSourceGenerationOptions(DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingNull)]
[YamlSerializable(typeof(GeneratedGetOnlyPropertyPayload))]
[YamlSerializable(typeof(GeneratedPublicFieldPayload))]
internal sealed partial class TestYamlSerializerContextWithBuildTimeIgnoreCondition : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    Schema = YamlSchemaKind.Core,
    DuplicateKeyHandling = YamlDuplicateKeyHandling.Error,
    PreferredObjectCreationHandling = YamlObjectCreationHandling.Replace,
    UnmappedMemberHandling = YamlUnmappedMemberHandling.Skip)]
[YamlSerializable(typeof(GeneratedPublicFieldPayload))]
internal sealed partial class TestYamlSerializerContextWithBuildTimeReadOptions : YamlSerializerContext
{
}

[YamlSerializable(typeof(GeneratedValueTuplePayload))]
[YamlSerializable(typeof(GeneratedLongTuplePayload))]
[YamlSerializable(typeof((int, int)))]
internal sealed partial class TestYamlSerializerContextWithValueTuple : YamlSerializerContext
{
}

internal sealed class GeneratedMemberInclusionPayload
{
    public int Property { get; set; } = 1;

    public int GetOnly { get; } = 2;

    public int Field = 3;

    public readonly int ReadOnlyField = 4;
}

[YamlSourceGenerationOptions(IncludeFields = true, IgnoreReadOnlyFields = true, IgnoreReadOnlyProperties = true)]
[YamlSerializable(typeof(GeneratedMemberInclusionPayload))]
internal sealed partial class TestYamlSerializerContextWithBuildTimeMemberInclusion : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(IncludeFields = false, IgnoreReadOnlyProperties = false)]
[YamlSerializable(typeof(GeneratedMemberInclusionPayload))]
internal sealed partial class TestYamlSerializerContextWithBuildTimeMemberExclusion : YamlSerializerContext
{
}
public class YamlSerializerSourceGenerationTests
{
    [Fact]
    public void ReadmeExample_TypeInfo()
    {
        #region YamlSerializerContext_TypeInfo
        var product = new Product { Id = 1, DisplayName = "Sample product", Tags = ["new"] };

        var yaml = YamlSerializer.Serialize(product, AppYamlContext.Default.Product);
        Assert.Equal("id: 1\nname: Sample product\ntags:\n  - new\n", yaml);

        var copy = YamlSerializer.Deserialize(yaml, AppYamlContext.Default.Product);
        Assert.Equal("Sample product", copy!.DisplayName);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Context()
    {
        #region YamlSerializerContext_Context
        var product = new Product { Id = 1, DisplayName = "Sample product" };

        var yaml = YamlSerializer.Serialize(product, AppYamlContext.Default);
        var copy = YamlSerializer.Deserialize<Product>(yaml, AppYamlContext.Default);
        Assert.Equal("Sample product", copy!.DisplayName);
        #endregion
    }

    [Fact]
    public void ReadmeExample_CreateOptions()
    {
        #region YamlSerializerContext_CreateOptions
        var options = AppYamlContext.Default.CreateOptions(o => o with { SourceName = "config.yaml" });
        #endregion

        Assert.Equal("config.yaml", options.SourceName);
        Assert.Same(AppYamlContext.Default, options.TypeInfoResolver);
    }

    [Fact]
    public void GeneratedContext_YamlNodeRoot_UsesModelConverter()
    {
        var node = new YamlValue("abc");

        var generated = YamlSerializer.Serialize(node, TestYamlSerializerContext.Default.YamlValue);
        var reflection = YamlSerializer.Serialize(node);

        Assert.Equal(reflection, generated);
    }

    [Fact]
    public void GeneratedContextTransitivelyGeneratesMemberTypes()
    {
        var context = TransitiveYamlSerializerContext.Default;
        var value = new GeneratedTransitiveConfig
        {
            Foo = new GeneratedTransitiveBar
            {
                Baz = new GeneratedTransitiveBaz { Value = "nested" },
            },
            Bars =
            [
                new GeneratedTransitiveBar
                {
                    Baz = new GeneratedTransitiveBaz { Value = "collection" },
                },
            ],
            Matrix =
            [
                [new GeneratedTransitiveBaz { Value = "a" }],
                [new GeneratedTransitiveBaz { Value = "b" }],
            ],
            Dynamic = new YamlSequence
            {
                new YamlValue("node"),
            },
            DynamicList =
            [
                1,
                "two",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["three"] = 3 },
            ],
            DynamicMap = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["items"] = new List<object?> { "x", 4 },
                ["mapping"] = new YamlMapping { ["key"] = new YamlValue("value") },
            },
        };

        var yaml = YamlSerializer.Serialize(value, context.GeneratedTransitiveConfig);
        var roundtripped = YamlSerializer.Deserialize(yaml, context.GeneratedTransitiveConfig);

        Assert.NotNull(context.GetTypeInfo(typeof(GeneratedTransitiveBar), context.Options));
        Assert.NotNull(context.GetTypeInfo(typeof(GeneratedTransitiveBaz), context.Options));
        Assert.NotNull(roundtripped);
        Assert.NotNull(roundtripped.Foo?.Baz);
        Assert.Equal("nested", roundtripped.Foo.Baz.Value);
        Assert.Equal("collection", roundtripped.Bars[0].Baz?.Value);
        Assert.Equal("b", roundtripped.Matrix[1][0].Value);
        Assert.Equal(new object?[] { "node" }, (List<object?>)roundtripped.Dynamic!);
        Assert.Equal(3L, ((Dictionary<object, object?>)roundtripped.DynamicList[2]!)["three"]);
        Assert.Equal(new object?[] { "x", 4L }, (List<object?>)roundtripped.DynamicMap["items"]!);
        Assert.Equal("value", ((Dictionary<object, object?>)roundtripped.DynamicMap["mapping"]!)["key"]);
    }

    [Fact]
    public void GeneratedContext_YamlNodeRoot_DeserializesDynamicContent()
    {
        var yaml = "items:\n- one\n- two\n";

        var node = YamlSerializer.Deserialize(yaml, TestYamlSerializerContext.Default.YamlNode);

        Assert.IsType(typeof(YamlMapping), node);
        var mapping = (YamlMapping)node!;
        Assert.IsType(typeof(YamlSequence), mapping["items"]);
    }

    [Fact]
    public void GeneratedContext_YamlNodeRoot_PreservesOriginalNodeLocations()
    {
        var yaml = "foo: bar\n\nbaz:\n  bla: bloo\n";

        var node = YamlSerializer.Deserialize(yaml, TestYamlSerializerContext.Default.YamlNode);

        var root = (YamlMapping)node!;
        var baz = (YamlMapping)root["baz"]!;
        Assert.Equal(3, baz.MappingStart.Start.Line);
    }

    [Fact]
    public void GeneratedContext_YamlNodeMember_RoundTripsDynamicContent()
    {
        var yaml = """
            Name: dynamic
            Content:
              script: |
                echo hello
              values:
              - 1
              - true
            """;

        var payload = YamlSerializer.Deserialize(yaml, TestYamlSerializerContext.Default.GeneratedYamlNodePayload);

        Assert.NotNull(payload);
        Assert.Equal("dynamic", payload.Name);
        Assert.IsType(typeof(YamlMapping), payload.Content);

        var serialized = YamlSerializer.Serialize(payload, TestYamlSerializerContext.Default.GeneratedYamlNodePayload);

        Assert.Contains("Content:", serialized);
        Assert.Contains("script:", serialized);
        Assert.Contains("values:", serialized);
    }

    [Fact]
    public void GeneratedContext_YamlNodeMember_PreservesOriginalNodeLocations()
    {
        var yaml = """
            Name: dynamic
            Content:
              foo: bar

              baz:
                bla: bloo
            """;

        var payload = (GeneratedYamlNodePayload)YamlSerializer.Deserialize(yaml, TestYamlSerializerContext.Default.GeneratedYamlNodePayload)!;

        var content = (YamlMapping)payload.Content!;
        var baz = (YamlMapping)content["baz"]!;
        Assert.Equal(5, baz.MappingStart.Start.Line);
    }

    [Fact]
    public void GeneratedContext_MergeKey_AppliesToDictionaryStringKey()
    {
        var context = TestYamlSerializerContext.Default;
        var yaml = """
            <<:
              a: 1
              b: 2
            b: 3
            """;

        var dictionary = YamlSerializer.Deserialize(yaml, context.DictionaryStringInt32);

        Assert.NotNull(dictionary);
        Assert.Equal(1, dictionary["a"]);
        Assert.Equal(3, dictionary["b"]);
    }

    [Fact]
    public void GeneratedContext_MergeKey_AppliesToObject()
    {
        var context = TestYamlSerializerContext.Default;
        var yaml = """
            <<:
              first_name: Ada
              Age: 37
            Age: 38
            """;

        var person = YamlSerializer.Deserialize(yaml, context.GeneratedPerson);

        Assert.NotNull(person);
        Assert.Equal("Ada", person.FirstName);
        Assert.Equal(38, person.Age);
    }

    [Fact]
    public void GeneratedContext_MergeKey_AppliesToParameterizedConstructor()
    {
        var context = TestYamlSerializerContext.Default;
        var yaml = """
            <<:
              Name: Ada
              Age: 37
            Age: 38
            """;

        var model = YamlSerializer.Deserialize(yaml, context.GeneratedYamlCtorModel);

        Assert.NotNull(model);
        Assert.Equal("Ada", model.Name);
        Assert.Equal(38, model.Age);
    }

    [Fact]
    public void GeneratedContext_MergeKey_ExplicitKeyBeforeMergeWins()
    {
        var context = TestYamlSerializerContext.Default;
        var yaml = """
            Age: 38
            <<:
              Name: Ada
              Age: 37
            """;

        var model = YamlSerializer.Deserialize(yaml, context.GeneratedYamlCtorModel);

        Assert.NotNull(model);
        Assert.Equal("Ada", model.Name);
        Assert.Equal(38, model.Age);
    }

    [Fact]
    public void GeneratedContext_ParameterizedConstructorStringParameterReadsYamlNullAsNull()
    {
        var context = TestYamlSerializerContextWithOptions.Default;
        var yaml = """
            name: My Function
            description: null
            abbreviation: MF
            """;

        var model = YamlSerializer.Deserialize(yaml, context.GeneratedFunctionDto);

        Assert.NotNull(model);
        Assert.Equal("My Function", model.Name);
        Assert.Null(model.Description);
        Assert.Equal("MF", model.Abbreviation);
    }

    [Fact]
    public void GeneratedContextProvidesTypedMetadata()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPerson;
        var yaml = YamlSerializer.Serialize(
            new GeneratedPerson
            {
                FirstName = "Ada",
                Age = 37,
            },
            typeInfo);
        var person = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.Contains("first_name", yaml);
        Assert.NotNull(person);
        Assert.Equal("Ada", person.FirstName);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void GeneratedContext_ReplaceIsDefault_ForReadOnlyMembers()
    {
        var context = TestYamlSerializerContext.Default;
        var yaml = """
            Child:
              Added: 2
            Numbers:
              - 3
              - 4
            """;

        var value = YamlSerializer.Deserialize(yaml, context.GeneratedPopulateContainer);

        Assert.NotNull(value);
        Assert.Equal(1, value.Child.Existing);
        Assert.Equal(0, value.Child.Added);
        Assert.Equal(new[] { 1, 2 }, value.Numbers);
    }

    [Fact]
    public void GeneratedContext_PopulatesReadOnlyMembers_WhenPreferredObjectCreationHandlingIsPopulate()
    {
        var context = TestYamlSerializerContextWithPopulate.Default;
        var yaml = """
            Child:
              Added: 2
            Numbers:
              - 3
              - 4
            """;

        var value = YamlSerializer.Deserialize(yaml, context.GeneratedPopulateContainer);

        Assert.NotNull(value);
        Assert.Equal(1, value.Child.Existing);
        Assert.Equal(2, value.Child.Added);
        Assert.Equal(new[] { 1, 2, 3, 4 }, value.Numbers);
    }

    [Fact]
    public void GeneratedContext_HonorsJsonObjectCreationHandlingAttribute_OnTypeAndProperty()
    {
        var context = TestYamlSerializerContext.Default;
        var yaml = """
            Child:
              Added: 2
            Numbers:
              - 3
              - 4
            """;

        var value = YamlSerializer.Deserialize(yaml, context.GeneratedPopulateViaTypeAttributeContainer);

        Assert.NotNull(value);
        Assert.Equal(1, value.Child.Existing);
        Assert.Equal(2, value.Child.Added);
        Assert.Equal(new[] { 1, 2 }, value.Numbers);
    }

    [Fact]
    public void GeneratedContext_PopulateOnStructPropertyWithSetter_AssignsBackModifiedCopy()
    {
        var context = TestYamlSerializerContext.Default;
        var yaml = """
            Child:
              Added: 2
            """;

        var value = YamlSerializer.Deserialize(yaml, context.GeneratedPopulateStructContainer);

        Assert.NotNull(value);
        Assert.Equal(1, value.Child.Existing);
        Assert.Equal(2, value.Child.Added);
    }

    [Fact]
    public void GeneratedContext_PopulateOnReadOnlyStructProperty_Throws()
    {
        var context = TestYamlSerializerContext.Default;
        var yaml = """
            Child:
              Added: 2
            """;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize(yaml, context.GeneratedReadOnlyPopulateStructContainer));
        Assert.IsType<InvalidOperationException>(exception.InnerException);

        Assert.Contains("value type", exception.Message);
        Assert.Contains("doesn't have a setter", exception.Message);
    }

    [Fact]
    public void GeneratedContext_WellKnownScalarTypes_RoundTrip()
    {
        var payload = new GeneratedWellKnownScalars
        {
            WhenUtc = new DateTime(2026, 03, 01, 12, 34, 56, DateTimeKind.Utc),
            WhenOffset = new DateTimeOffset(2026, 03, 01, 12, 34, 56, TimeSpan.FromHours(2)),
            Id = Guid.Parse("6d0c86e2-1e37-4c33-9c2f-5304a33f2c5e"),
            Duration = TimeSpan.FromMilliseconds(1234),
        };

        var context = TestYamlSerializerContext.Default;
        var typeInfo = context.GeneratedWellKnownScalars;

        var yaml = YamlSerializer.Serialize(payload, typeInfo);
        var roundTrip = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(roundTrip);
        Assert.Equal(payload.WhenUtc, roundTrip.WhenUtc);
        Assert.Equal(payload.WhenOffset, roundTrip.WhenOffset);
        Assert.Equal(payload.Id, roundTrip.Id);
        Assert.Equal(payload.Duration, roundTrip.Duration);
    }

    [Fact]
    public void GeneratedContext_NullableDateTimeOffsetAndBoolean_AreEmittedPlain()
    {
        var context = TestYamlSerializerContext.Default;
        var typeInfo = context.GeneratedNullableScalars;
        var payload = new GeneratedNullableScalars
        {
            PublishDate = new DateTimeOffset(2019, 06, 17, 0, 0, 0, TimeSpan.Zero),
            AllowPostingOnSocialMedia = false,
        };

        var yaml = YamlSerializer.Serialize(payload, typeInfo);

        Assert.Equal("""
            PublishDate: 2019-06-17T00:00:00.0000000Z
            AllowPostingOnSocialMedia: false

            """, yaml, ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void GeneratedContext_DateTimeAndDateTimeOffset_UseZSuffixForUtc()
    {
        var payload = new GeneratedWellKnownScalars
        {
            WhenUtc = new DateTime(2027, 04, 19, 12, 00, 00, DateTimeKind.Utc),
            WhenOffset = new DateTimeOffset(2027, 04, 19, 12, 00, 00, TimeSpan.Zero),
            Id = Guid.Empty,
            Duration = TimeSpan.Zero,
        };

        var context = TestYamlSerializerContext.Default;
        var yaml = YamlSerializer.Serialize(payload, context.GeneratedWellKnownScalars);

        Assert.Contains("WhenUtc: 2027-04-19T12:00:00.0000000Z", yaml);
        Assert.Contains("WhenOffset: 2027-04-19T12:00:00.0000000Z", yaml);
    }

    [Fact]
    public void GeneratedContext_ModernScalarTypes_RoundTrip()
    {
        var payload = new GeneratedModernScalars
        {
            Date = new DateOnly(2026, 03, 01),
            Time = new TimeOnly(12, 34, 56),
            Ratio = (Half)1.5f,
            Big = Int128.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture),
            UBig = UInt128.Parse("123456789012345678901234567891", CultureInfo.InvariantCulture),
        };

        var context = TestYamlSerializerContext.Default;
        var typeInfo = context.GeneratedModernScalars;

        var yaml = YamlSerializer.Serialize(payload, typeInfo);
        var roundTrip = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(roundTrip);
        Assert.Equal(payload.Date, roundTrip.Date);
        Assert.Equal(payload.Time, roundTrip.Time);
        Assert.Equal(payload.Ratio, roundTrip.Ratio);
        Assert.Equal(payload.Big, roundTrip.Big);
        Assert.Equal(payload.UBig, roundTrip.UBig);
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void GeneratedContext_Ieee754ScalarTypes_RoundTrip()
    {
        var payload = new GeneratedModernScalars
        {
            Date = new DateOnly(2026, 03, 01),
            Time = new TimeOnly(12, 34, 56),
            Ratio = (Half)1.5f,
            Big = Int128.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture),
            UBig = UInt128.Parse("123456789012345678901234567891", CultureInfo.InvariantCulture),
            Brain = (BFloat16)1.5f,
            Small = Decimal32.Parse("-5.30", CultureInfo.InvariantCulture),
            Medium = Decimal64.NaN,
            Large = Decimal128.Pi,
            OptionalMedium = Decimal64.PositiveInfinity,
        };

        var context = TestYamlSerializerContext.Default;
        var typeInfo = context.GeneratedModernScalars;

        var yaml = YamlSerializer.Serialize(payload, typeInfo);
        var roundTrip = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.Contains("Brain: 1.5", yaml);
        Assert.Contains("Small: -5.30", yaml);
        Assert.Contains("Medium: .nan", yaml);
        Assert.Contains("Large: 3.141592653589793238462643383279503", yaml);
        Assert.Contains("OptionalMedium: .inf", yaml);

        Assert.NotNull(roundTrip);
        Assert.Equal(payload.Brain, roundTrip.Brain);
        Assert.Equal(payload.Small, roundTrip.Small);
        Assert.True(Decimal64.IsNaN(roundTrip.Medium));
        Assert.Equal(payload.Large, roundTrip.Large);
        Assert.Equal(payload.OptionalMedium, roundTrip.OptionalMedium);
    }
#endif

    [Fact]
    public void GeneratedContext_UriAndCultureInfo_RoundTrip()
    {
        var payload = new GeneratedUriAndCultureScalars
        {
            Absolute = new Uri("https://example.com/path?query=1#fragment", UriKind.Absolute),
            Relative = new Uri("path/to/resource", UriKind.Relative),
            Culture = CultureInfo.InvariantCulture,
            ByUri = new Dictionary<Uri, string> { [new Uri("https://example.com/", UriKind.Absolute)] = "root" },
        };

        var context = TestYamlSerializerContext.Default;
        var typeInfo = context.GeneratedUriAndCultureScalars;

        var yaml = YamlSerializer.Serialize(payload, typeInfo);
        var roundTrip = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(roundTrip);
        Assert.Equal(payload.Absolute, roundTrip.Absolute);
        Assert.Equal(payload.Relative, roundTrip.Relative);
        Assert.Equal(CultureInfo.InvariantCulture, roundTrip.Culture);
        Assert.Equal(payload.ByUri, roundTrip.ByUri);
    }

    [Fact]
    public void GeneratedContext_NullUriAndCultureInfo_RoundTrip()
    {
        var context = TestYamlSerializerContext.Default;
        var typeInfo = context.GeneratedUriAndCultureScalars;

        var yaml = YamlSerializer.Serialize(new GeneratedUriAndCultureScalars(), typeInfo);
        var roundTrip = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(roundTrip);
        Assert.Null(roundTrip.Absolute);
        Assert.Null(roundTrip.Relative);
        Assert.Null(roundTrip.Culture);
        Assert.Null(roundTrip.ByUri);
    }

    [Fact]
    public void GeneratedContext_InvalidUri_ShouldThrowYamlException()
    {
        var context = TestYamlSerializerContext.Default;
        var typeInfo = context.GeneratedUriAndCultureScalars;

        var ex = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize("Absolute: \"http://\"", typeInfo));
        Assert.Contains("Uri", ex.Message);
    }

    [Fact]
    public void GeneratedContext_InvalidCultureInfo_ShouldThrowYamlException()
    {
        var context = TestYamlSerializerContext.Default;
        var typeInfo = context.GeneratedUriAndCultureScalars;

        var ex = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize("Culture: not a culture!", typeInfo));
        Assert.Contains("CultureInfo", ex.Message);
    }

    [Fact]
    public void GeneratedContextExposesDefaultTypeInfoPropertyNames()
    {
        var context = TestYamlSerializerContext.Default;

        Assert.NotNull(context.GeneratedPerson);
        Assert.NotNull(context.GeneratedModernScalars);
        Assert.NotNull(context.Boolean);
        Assert.NotNull(context.Int32);
        Assert.NotNull(context.NullableInt32);
        Assert.NotNull(context.ListInt32);
        Assert.NotNull(context.DictionaryStringInt32);
        Assert.NotNull(context.Int32Array);

        var yaml = YamlSerializer.Serialize(
            new GeneratedPerson
            {
                FirstName = "Ada",
                Age = 37,
            },
            context.GeneratedPerson);
        var person = YamlSerializer.Deserialize(yaml, context.GeneratedPerson);

        Assert.Contains("first_name: Ada", yaml);
        Assert.NotNull(person);
        Assert.Equal("Ada", person.FirstName);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void GeneratedContextSupportsCustomTypeInfoPropertyNames()
    {
        var context = TestYamlSerializerContextWithCustomPropertyNames.Default;

        Assert.NotNull(context.GeneratedPersonTypeInfo);
        Assert.NotNull(context.IntMapTypeInfo);

        var yaml = YamlSerializer.Serialize(
            new GeneratedPerson
            {
                FirstName = "Ada",
                Age = 37,
            },
            context.GeneratedPersonTypeInfo);
        var person = YamlSerializer.Deserialize(yaml, context.GeneratedPersonTypeInfo);
        var resolved = context.GetTypeInfo(typeof(GeneratedPerson), context.GeneratedPersonTypeInfo.Options);

        Assert.Contains("first_name: Ada", yaml);
        Assert.NotNull(person);
        Assert.Equal("Ada", person.FirstName);
        Assert.Equal(37, person.Age);
        Assert.Same(context.GeneratedPersonTypeInfo, resolved);
    }

    [Fact]
    public void GeneratedContextWorksAsResolver()
    {
        var context = new TestYamlSerializerContext();
        var yaml = YamlSerializer.Serialize(
            new GeneratedContainer
            {
                Person = new GeneratedPerson
                {
                    FirstName = "Ada",
                    Age = 37,
                },
            },
            typeof(GeneratedContainer),
            context);
        var container = (GeneratedContainer?)YamlSerializer.Deserialize(yaml, typeof(GeneratedContainer), context);

        Assert.NotNull(container);
        Assert.NotNull(container.Person);
        Assert.Equal("Ada", container.Person.FirstName);
        Assert.Equal(37, container.Person.Age);
    }

    [Fact]
    public void GeneratedContextCanBeUsedDirectlyWithSerializerOverloads()
    {
        var context = TestYamlSerializerContext.Default;
        var value = new GeneratedPerson
        {
            FirstName = "Ada",
            Age = 37,
        };

        var yaml = YamlSerializer.Serialize(value, typeof(GeneratedPerson), context);
        var person = (GeneratedPerson?)YamlSerializer.Deserialize(yaml, typeof(GeneratedPerson), context);

        Assert.Contains("first_name: Ada", yaml);
        Assert.NotNull(person);
        Assert.Equal("Ada", person.FirstName);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void GenericSerializerUsesTypeInfoResolverFromContextOptions()
    {
        var context = TestYamlSerializerContext.Default;
        var options = context.GeneratedPerson.Options;

        var value = new GeneratedPerson
        {
            FirstName = "Ada",
            Age = 37,
        };

        var yaml = YamlSerializer.Serialize(value, options);
        var person = YamlSerializer.Deserialize<GeneratedPerson>(yaml, options);

        Assert.Contains("first_name: Ada", yaml);
        Assert.NotNull(person);
        Assert.Equal("Ada", person.FirstName);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void GeneratedContextDefaultAppliesYamlSourceGenerationOptions()
    {
        var context = TestYamlSerializerContextWithOptions.Default;
        var options = context.GeneratedWithDefaultOptions.Options;

        Assert.False(options.WriteIndented);
        Assert.False(options.IndentBlockSequences);
        Assert.True(options.PropertyNameCaseInsensitive);
        Assert.Equal(YamlIgnoreCondition.WhenWritingNull, options.DefaultIgnoreCondition);
        Assert.Equal(YamlSequenceItemStyle.Expanded, options.BlockSequenceMappingStyle);
        Assert.Equal(YamlSequenceItemStyle.Compact, options.BlockSequenceSequenceStyle);
        Assert.Same(YamlNamingPolicy.CamelCase, options.PropertyNamingPolicy);
        Assert.Same(YamlNamingPolicy.CamelCase, options.DictionaryKeyPolicy);
        Assert.Equal(YamlUnmappedMemberHandling.Skip, options.UnmappedMemberHandling);
        Assert.False(options.IncludeFields);
        Assert.False(options.IgnoreReadOnlyFields);
        Assert.False(options.IgnoreReadOnlyProperties);
        Assert.True(options.RespectRequiredConstructorParameters);
        Assert.True(options.RespectNullableAnnotations);
        Assert.Same(context, options.TypeInfoResolver);

        var yaml = YamlSerializer.Serialize(
            new GeneratedWithDefaultOptions
            {
                DisplayName = "Ada",
                Optional = null,
            },
            typeof(GeneratedWithDefaultOptions),
            options);

        Assert.Contains("displayName: Ada", yaml);
        Assert.DoesNotContain("optional:", yaml);
    }

    [Fact]
    public void GeneratedContextQuotesAStringThatWouldResolveToAnotherType()
    {
        var typeInfo = TestYamlSerializerContextWithStringStyleAttribute.Default.GeneratedScriptStrings;
        var yaml = YamlSerializer.Serialize(new GeneratedScriptStrings { Description = "true" }, typeInfo);

        Assert.Equal("Script: null\nDescription: \"true\"\n", yaml);
        Assert.Equal("true", YamlSerializer.Deserialize(yaml, typeInfo)?.Description);
    }

    [Fact]
    public void GeneratedContextAppliesTheStringStyleOption()
    {
        var typeInfo = TestYamlSerializerContextWithLiteralStrings.Default.GeneratedLiteralStrings;
        Assert.Equal(ScalarStyle.Literal, typeInfo.Options.ScalarStylePreferences.StringStyle);

        var yaml = YamlSerializer.Serialize(new GeneratedLiteralStrings { Text = "a\nb" }, typeInfo);
        Assert.Equal("Text: |-\n  a\n  b\n", yaml);
        Assert.Equal("a\nb", YamlSerializer.Deserialize(yaml, typeInfo)?.Text);
    }

    [Fact]
    public void GeneratedContextAppliesTheStringStyleAttribute()
    {
        var typeInfo = TestYamlSerializerContextWithStringStyleAttribute.Default.GeneratedScriptStrings;
        var yaml = YamlSerializer.Serialize(new GeneratedScriptStrings { Script = "a\nb", Description = "c\nd" }, typeInfo);

        Assert.Equal("Script: |-\n  a\n  b\nDescription: \"c\\nd\"\n", yaml);

        var roundTrip = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.Equal("a\nb", roundTrip?.Script);
        Assert.Equal("c\nd", roundTrip?.Description);
    }

    [Fact]
    public void GeneratedContextAppliesPascalCaseNamingPolicies()
    {
        var context = TestYamlSerializerContextWithPascalCase.Default;
        var options = context.GeneratedWithPascalCaseOptions.Options;

        Assert.Same(YamlNamingPolicy.PascalCase, options.DictionaryKeyPolicy);

        var yaml = YamlSerializer.Serialize(
            new GeneratedWithPascalCaseOptions
            {
                displayName = "Ada",
                values = new Dictionary<string, int>(StringComparer.Ordinal) { ["firstKey"] = 1 },
            },
            context.GeneratedWithPascalCaseOptions);

        Assert.Contains("DisplayName: Ada", yaml);
        Assert.Contains("FirstKey: 1", yaml);

        var roundTrip = YamlSerializer.Deserialize(yaml, context.GeneratedWithPascalCaseOptions)!;
        Assert.Equal("Ada", roundTrip.displayName);
    }

    [Fact]
    public void GeneratedContext_IncludeFields_IncludesPublicFieldsForReadAndWrite()
    {
        var context = new TestYamlSerializerContext(new YamlSerializerOptions { IncludeFields = true });

        var yaml = YamlSerializer.Serialize(
            new GeneratedOptionsPayload { Property = 1, Value = 2, Optional = "field" },
            context.GeneratedOptionsPayload);

        Assert.Contains("Property: 1", yaml);
        Assert.Contains("Value: 2", yaml);
        Assert.Contains("Optional: field", yaml);
        Assert.Contains("ReadOnlyValue: 5", yaml);

        var result = YamlSerializer.Deserialize("Property: 3\nValue: 4\nOptional: test\n", context.GeneratedOptionsPayload);

        Assert.NotNull(result);
        Assert.Equal(3, result.Property);
        Assert.Equal(4, result.Value);
        Assert.Equal("test", result.Optional);
    }

    [Fact]
    public void GeneratedContext_IncludeFields_DoesNotIncludePublicFieldsByDefault()
    {
        var context = TestYamlSerializerContext.Default;

        var yaml = YamlSerializer.Serialize(
            new GeneratedOptionsPayload { Property = 1, Value = 2, Optional = "field" },
            context.GeneratedOptionsPayload);

        Assert.Contains("Property: 1", yaml);
        Assert.DoesNotContain("Value:", yaml);
        Assert.DoesNotContain("Optional:", yaml);

        var result = YamlSerializer.Deserialize("Property: 3\nValue: 4\nOptional: test\n", context.GeneratedOptionsPayload);

        Assert.NotNull(result);
        Assert.Equal(3, result.Property);
        Assert.Equal(0, result.Value);
        Assert.Null(result.Optional);
    }

    [Fact]
    public void GeneratedContext_IgnoreReadOnlyMembers_SkipsReadOnlyMembersDuringSerialization()
    {
        var context = new TestYamlSerializerContext(
            new YamlSerializerOptions
            {
                IncludeFields = true,
                IgnoreReadOnlyFields = true,
                IgnoreReadOnlyProperties = true,
            });

        var yaml = YamlSerializer.Serialize(
            new GeneratedOptionsPayload { Property = 1, Value = 2 },
            context.GeneratedOptionsPayload);

        Assert.Contains("Property: 1", yaml);
        Assert.Contains("Value: 2", yaml);
        Assert.DoesNotContain("ReadOnlyValue:", yaml);

        var propertyYaml = YamlSerializer.Serialize(
            new GeneratedReadOnlyPropertyPayload { Mutable = 3 },
            context.GeneratedReadOnlyPropertyPayload);

        Assert.Contains("Mutable: 3", propertyYaml);
        Assert.DoesNotContain("ReadOnly:", propertyYaml);
    }

    [Fact]
    public void GeneratedContextAppliesYamlKnownNamingPolicyWithoutJsonNamingPolicy()
    {
        var context = TestYamlSerializerContextWithSnakeCaseNamingPolicy.Default;
        var typeInfo = context.GeneratedNamingPolicyPayload;

        var yaml = YamlSerializer.Serialize(
            new GeneratedNamingPolicyPayload
            {
                URLValue = "https://example.com",
                DisplayName = "Ada",
            },
            typeInfo);

        Assert.Contains("url_value: https://example.com", yaml);
        Assert.Contains("display_name: Ada", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal("https://example.com", roundtripped.URLValue);
        Assert.Equal("Ada", roundtripped.DisplayName);
    }

    [Fact]
    public void GeneratedContextAllowsOptionsWithSameResolverButDifferentInstance()
    {
        var context = TestYamlSerializerContext.Default;
        var options = new YamlSerializerOptions
        {
            TypeInfoResolver = context,
            SourceName = "override.yaml",
        };

        // Options that reference a context as TypeInfoResolver but are a separate instance
        // now work correctly — the context resolves type info and the caller's options
        // are used for runtime behavior (e.g. SourceName).
        var yaml = YamlSerializer.Serialize(new GeneratedPerson { FirstName = "Alice", Age = 30 }, options);
        Assert.Contains("Alice", yaml);
    }

    [Fact]
    public void GeneratedContext_CanUseSchemaAwareScalarResolution()
    {
        var context = TestYamlSerializerContextWithSchema.Default;
        var options = context.GeneratedSchemaAwareScalars.Options;

        Assert.True(options.UseSchema);
        Assert.Equal(YamlSchemaKind.Extended, options.Schema);

        var yaml = """
            NullableText: null
            QuotedText: "null"
            PlainFlag: yes
            QuotedFlag: "yes"
            """;
        var value = YamlSerializer.Deserialize(yaml, context.GeneratedSchemaAwareScalars);

        Assert.NotNull(value);
        Assert.Null(value.NullableText);
        Assert.Equal("null", value.QuotedText);
        Assert.Equal(true, value.PlainFlag);
        Assert.Equal("yes", value.QuotedFlag);
    }

    [Fact]
    public void GeneratedContext_SkipsUnmappedMembersByDefault()
    {
        var context = TestYamlSerializerContext.Default;
        var value = YamlSerializer.Deserialize(
            "first_name: Ada\nAge: 37\nUnknown: test\n",
            context.GeneratedPerson);

        Assert.NotNull(value);
        Assert.Equal("Ada", value.FirstName);
        Assert.Equal(37, value.Age);
    }

    [Fact]
    public void GeneratedContext_CanDisallowUnmappedMembersViaOptions()
    {
        var context = TestYamlSerializerContextWithStrictUnmappedMembers.Default;
        var options = context.GeneratedWithDefaultOptions.Options;

        Assert.Equal(YamlUnmappedMemberHandling.Disallow, options.UnmappedMemberHandling);

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize(
            "DisplayName: Ada\nUnknown: test\n",
            context.GeneratedWithDefaultOptions));

        Assert.Contains("Unknown", exception.Message);
        Assert.Contains(typeof(GeneratedWithDefaultOptions).ToString(), exception.Message);
    }

    [Fact]
    public void GeneratedContext_HonorsJsonUnmappedMemberHandlingAttribute()
    {
        var context = TestYamlSerializerContext.Default;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize(
            "DisplayName: Ada\nUnknown: test\n",
            context.GeneratedAttributedUnmappedPayload));

        Assert.Contains("Unknown", exception.Message);
        Assert.Contains(typeof(GeneratedAttributedUnmappedPayload).ToString(), exception.Message);
    }

    [Fact]
    public void GeneratedContext_UnmappedMemberHandlingDoesNotConflictWithExtensionData()
    {
        var context = TestYamlSerializerContext.Default;
        var value = YamlSerializer.Deserialize(
            "DisplayName: Ada\nUnknown: test\n",
            context.GeneratedAttributedExtensionDataPayload);

        Assert.NotNull(value);
        Assert.Equal("Ada", value.DisplayName);
        Assert.Equal("test", value.Extra["Unknown"]);
    }

    [Fact]
    public void GeneratedContext_RuntimeUnmappedMemberHandling_DisallowsUnknownMembers()
    {
        var context = new TestYamlSerializerContextWithOptions(new YamlSerializerOptions { UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow });

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize(
            "displayName: Ada\nUnknown: test\n",
            context.GeneratedWithDefaultOptions));

        Assert.Contains("Unknown", exception.Message);
    }

    [Fact]
    public void GeneratedContext_RuntimeUnmappedMemberHandling_DoesNotConflictWithExtensionData()
    {
        var context = new TestYamlSerializerContext(new YamlSerializerOptions { UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow });

        var value = YamlSerializer.Deserialize(
            "DisplayName: Ada\nUnknown: test\n",
            context.GeneratedAttributedExtensionDataPayload);

        Assert.NotNull(value);
        Assert.Equal("Ada", value.DisplayName);
        Assert.Equal("test", value.Extra["Unknown"]);
    }

    [Fact]
    public void GeneratedContext_RespectRequiredConstructorParameters_RequiresNonOptionalParametersByDefault()
    {
        var context = TestYamlSerializerContext.Default;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize(
            "Age: 42\n",
            context.GeneratedConstructorParametersPayload));

        Assert.Contains("name", exception.Message);
    }

    [Fact]
    public void GeneratedContext_RespectRequiredConstructorParameters_CanBeDisabled()
    {
        var context = new TestYamlSerializerContext(new YamlSerializerOptions { RespectRequiredConstructorParameters = false });

        var result = YamlSerializer.Deserialize(
            "Age: 42\n",
            context.GeneratedConstructorParametersPayload);

        Assert.NotNull(result);
        Assert.Null(result.Name);
        Assert.Equal(42, result.Age);

        var missingValueType = YamlSerializer.Deserialize(
            "Name: Ada\n",
            context.GeneratedConstructorParametersPayload);

        Assert.NotNull(missingValueType);
        Assert.Equal("Ada", missingValueType.Name);
        Assert.Equal(0, missingValueType.Age);
    }

    [Fact]
    public void GeneratedContext_RespectNullableAnnotations_RejectsNullDuringDeserializationByDefault()
    {
        var context = TestYamlSerializerContext.Default;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize(
            "Name: null\nOptional: null\n",
            context.GeneratedNullableAnnotationsPayload));

        Assert.Contains("Name", exception.Message);
    }

    [Fact]
    public void GeneratedContext_RespectNullableAnnotations_CanBeDisabledForDeserialization()
    {
        var context = new TestYamlSerializerContext(new YamlSerializerOptions { RespectNullableAnnotations = false });

        var result = YamlSerializer.Deserialize(
            "Name: null\nOptional: null\n",
            context.GeneratedNullableAnnotationsPayload);

        Assert.NotNull(result);
        Assert.Null(result.Name);
        Assert.Null(result.Optional);
    }

    [Fact]
    public void GeneratedContext_RespectNullableAnnotations_RejectsNullDuringSerializationByDefault()
    {
        var context = TestYamlSerializerContext.Default;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Serialize(
            new GeneratedNullableAnnotationsPayload { Name = null! },
            context.GeneratedNullableAnnotationsPayload));

        Assert.Contains("Name", exception.Message);
    }

    [Fact]
    public void GeneratedContext_RespectNullableAnnotations_CanBeDisabledForSerialization()
    {
        var context = new TestYamlSerializerContext(new YamlSerializerOptions { RespectNullableAnnotations = false });

        var yaml = YamlSerializer.Serialize(
            new GeneratedNullableAnnotationsPayload { Name = null! },
            context.GeneratedNullableAnnotationsPayload);

        Assert.Contains("Name: null", yaml);
    }

    [Fact]
    public void GeneratedContext_AllReadingOptionsSetAtBuildTime_ReadsRequiredConstructorParameters()
    {
        var context = GeneratedCompilationModels.AllReadingOptionsContext.Default;

        Assert.Equal(3, YamlSerializer.Deserialize("x: 3", context.GeneratedCompilationModelsConstructorOnly)!.X);
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize("{}", context.GeneratedCompilationModelsConstructorOnly));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructorDefaultValuesHaveTheirDeclaredType(bool sourceGenerated)
    {
        var options = sourceGenerated ? GeneratedCompilationModels.Context.Default.Options : new YamlSerializerOptions();
        object[] expected = [new DateTime(42), new DateTime(42), new DateTime(42), -1L, long.MinValue, 1UL, 1U, 1, (short)-1, (ushort)1, (byte)1, (sbyte)-1];

        var result = YamlSerializer.Deserialize<GeneratedCompilationModels.TypedDefaultValues>("Id: 1", options)!;

        // Assert.Equal considers that numbers of different types are equal
        Assert.Equal(expected, result.GetValues());
        Assert.Equal(expected.Select(value => value.GetType()), result.GetValues().Select(value => value?.GetType()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RequiredMembersOfStructOrSetByConstructor(bool sourceGenerated)
    {
        var options = sourceGenerated ? GeneratedCompilationModels.Context.Default.Options : new YamlSerializerOptions();

        var value = YamlSerializer.Deserialize<GeneratedCompilationModels.RequiredStruct>("Name: a\nValue: 2", options);
        Assert.Equal("a", value.Name);
        Assert.Equal(2, value.Value);
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<GeneratedCompilationModels.RequiredStruct>("Value: 2", options));

        var withConstructor = YamlSerializer.Deserialize<GeneratedCompilationModels.RequiredStructWithConstructor>("Name: a", options);
        Assert.Equal("a", withConstructor.Name);
        Assert.Equal(5, withConstructor.Value);

        var item = YamlSerializer.Deserialize<GeneratedCompilationModels.RequiredSetByConstructor>("Name: a\nId: 1", options)!;
        Assert.Equal("a", item.Name);
        Assert.Equal(1, item.Id);
        Assert.Equal(3, item.Other);
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<GeneratedCompilationModels.RequiredSetByConstructor>("Name: a", options));
    }

    [Fact]
    public void GeneratedContext_RequiredMemberSetByConstructorWithInParameter()
        => Assert.Equal(4, YamlSerializer.Deserialize("X: 4", GeneratedCompilationModels.Context.Default.GeneratedCompilationModelsInParameter)!.X);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnumWithAliasesAndKeywordNames(bool sourceGenerated)
    {
        var options = sourceGenerated ? GeneratedCompilationModels.Context.Default.Options : new YamlSerializerOptions();
        var value = new GeneratedCompilationModels.WithEnum
        {
            Value = GeneratedCompilationModels.Alias.B,
            Nullable = GeneratedCompilationModels.Alias.@class,
            Map = new() { [GeneratedCompilationModels.Alias.@class] = GeneratedCompilationModels.Alias.A },
        };

        var yaml = YamlSerializer.Serialize(value, options);
        Assert.Equal("Value: b\nNullable: c\nMap:\n  c: b\n", yaml);

        var result = YamlSerializer.Deserialize<GeneratedCompilationModels.WithEnum>("Value: b\nNullable: c\nMap: {c: b}", options)!;
        Assert.Equal(GeneratedCompilationModels.Alias.A, result.Value);
        Assert.Equal(GeneratedCompilationModels.Alias.@class, result.Nullable);
        Assert.Equal(GeneratedCompilationModels.Alias.A, result.Map![GeneratedCompilationModels.Alias.@class]);
        Assert.Equal(GeneratedCompilationModels.Alias.B, YamlSerializer.Deserialize<GeneratedCompilationModels.Alias>("b", options));
    }

    [Fact]
    public void GeneratedContext_SkipsReadOnlySpanAndSerializesObsoleteMember()
    {
        var typeInfo = GeneratedCompilationModels.Context.Default.GeneratedCompilationModelsUnusualMembers;
        const string Yaml = "X: 1\nY: 2\n";

        Assert.Equal(Yaml, YamlSerializer.Serialize(YamlSerializer.Deserialize(Yaml, typeInfo)!, typeInfo));
    }

    [Fact]
    public void GeneratedContext_DerivedTypeNotWrittenAsObject_UsesItsConverterWithTagDiscriminator()
    {
        var context = GeneratedCompilationModels.Context.Default;
        var options = context.CreateOptions(static options => options with { PolymorphismOptions = new() { DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag } });
        var values = new List<GeneratedCompilationModels.ConvertedBase>
        {
            new GeneratedCompilationModels.ConvertedDerived { Name = "a" },
            new GeneratedCompilationModels.ListDerived { 1, 2 },
            new GeneratedCompilationModels.ObjectDerived { Value = 3 },
        };

        var yaml = YamlSerializer.Serialize(values, options);

        Assert.Equal("- !converted\n  name: a\n- !list\n  - 1\n  - 2\n- !object\n  Value: 3\n", yaml);
        var result = YamlSerializer.Deserialize<List<GeneratedCompilationModels.ConvertedBase>>(YamlSerializer.Serialize(new List<GeneratedCompilationModels.ConvertedBase> { values[0], values[2] }, options), options)!;
        Assert.Equal("a", Assert.IsType<GeneratedCompilationModels.ConvertedDerived>(result[0]).Name);

        // The writer of the collection tracks the references: the alias has no tag, and the next node does not get it
        var list = values[1];
        var preserveOptions = options with { ReferenceHandling = YamlReferenceHandling.Preserve };
        yaml = YamlSerializer.Serialize(new List<GeneratedCompilationModels.ConvertedBase> { list, list, values[0] }, preserveOptions);
        Assert.Equal(1, yaml.Split("!list").Length - 1);
        Assert.Equal(1, yaml.Split('*').Length - 1);
        Assert.EndsWith("- !converted\n  name: a\n", yaml);
    }

    [Fact]
    public void GeneratedContext_DerivedTypeNotWrittenAsObject_ThrowsWithPropertyDiscriminator()
    {
        var options = GeneratedCompilationModels.Context.Default.Options;

        foreach (var value in new GeneratedCompilationModels.ConvertedBase[] { new GeneratedCompilationModels.ConvertedDerived { Name = "a" }, new GeneratedCompilationModels.ListDerived { 1 } })
        {
            var exception = Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(value, options));
            Assert.Contains("'$type' cannot be added", exception.Message);
        }

        GeneratedCompilationModels.ConvertedBase objectValue = new GeneratedCompilationModels.ObjectDerived { Value = 3 };
        Assert.Equal("$type: object\nValue: 3\n", YamlSerializer.Serialize(objectValue, options));

        var runtimeConverterOptions = GeneratedCompilationModels.Context.Default.CreateOptions(static options => options with { Converters = [new GeneratedCompilationModels.ObjectDerivedConverter()] });
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(objectValue, runtimeConverterOptions));

        runtimeConverterOptions = runtimeConverterOptions with { PolymorphismOptions = new() { DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag } };
        Assert.Equal("!object 3\n", YamlSerializer.Serialize(objectValue, runtimeConverterOptions));
    }

    [Fact]
    public void GeneratedContextOptionsCanRegisterConvertersAtBuildTime()
    {
        var context = TestYamlSerializerContextWithConverters.Default;
        var options = context.Int32.Options;
        Assert.Single(options.Converters);
        Assert.IsType(typeof(ConstantIntConverter), options.Converters[0]);

        var yaml = YamlSerializer.Serialize(42, typeof(int), context);
        Assert.Equal("123\n", yaml);

        var roundTrip = YamlSerializer.Deserialize(yaml, typeof(int), context);
        Assert.Equal(123, roundTrip);
    }

    [Fact]
    public void GeneratedContextRoundTripsPrimitiveMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrimitives;

        var value = new GeneratedPrimitives
        {
            BoolValue = true,
            ByteValue = 255,
            SByteValue = -12,
            Int16Value = short.MinValue,
            UInt16Value = ushort.MaxValue,
            Int32Value = int.MinValue,
            UInt32Value = uint.MaxValue,
            Int64Value = long.MinValue,
            UInt64Value = ulong.MaxValue,
            NIntValue = (nint)1234,
            NUIntValue = (nuint)5678,
            SingleValue = float.PositiveInfinity,
            DoubleValue = double.NaN,
            DecimalValue = 79228162514264337593543950335m,
            CharValue = 'Z',
            Color = GeneratedColor.Green,
            NullableInt = 42,
            NullableColor = GeneratedColor.Blue,
        };

        var yaml = YamlSerializer.Serialize(value, typeInfo);
        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(roundtripped);
        Assert.Equal(value.BoolValue, roundtripped.BoolValue);
        Assert.Equal(value.ByteValue, roundtripped.ByteValue);
        Assert.Equal(value.SByteValue, roundtripped.SByteValue);
        Assert.Equal(value.Int16Value, roundtripped.Int16Value);
        Assert.Equal(value.UInt16Value, roundtripped.UInt16Value);
        Assert.Equal(value.Int32Value, roundtripped.Int32Value);
        Assert.Equal(value.UInt32Value, roundtripped.UInt32Value);
        Assert.Equal(value.Int64Value, roundtripped.Int64Value);
        Assert.Equal(value.UInt64Value, roundtripped.UInt64Value);
        Assert.Equal(value.NIntValue, roundtripped.NIntValue);
        Assert.Equal(value.NUIntValue, roundtripped.NUIntValue);
        Assert.True(float.IsPositiveInfinity(roundtripped.SingleValue));
        Assert.True(double.IsNaN(roundtripped.DoubleValue));
        Assert.Equal(value.DecimalValue, roundtripped.DecimalValue);
        Assert.Equal(value.CharValue, roundtripped.CharValue);
        Assert.Equal(value.Color, roundtripped.Color);
        Assert.Equal(value.NullableInt, roundtripped.NullableInt);
        Assert.Equal(value.NullableColor, roundtripped.NullableColor);

        Assert.Contains("ByteValue: 255", yaml);
        Assert.Contains("SingleValue: .inf", yaml);
        Assert.Contains("Color: Green", yaml);
    }

    [Fact]
    public void GeneratedContextSupportsRootEnumAndNullable()
    {
        var context = new TestYamlSerializerContext();

        var enumTypeInfo = context.GeneratedColor;
        var yamlEnum = YamlSerializer.Serialize(GeneratedColor.Red, enumTypeInfo);
        Assert.Equal("Red\n", yamlEnum);
        Assert.Equal(GeneratedColor.Red, YamlSerializer.Deserialize(yamlEnum, enumTypeInfo));

        var nullableTypeInfo = context.NullableInt32;
        var yamlValue = YamlSerializer.Serialize((int?)123, nullableTypeInfo);
        Assert.Equal("123\n", yamlValue);
        Assert.Equal(123, YamlSerializer.Deserialize(yamlValue, nullableTypeInfo));

        var yamlNull = YamlSerializer.Serialize((int?)null, nullableTypeInfo);
        Assert.Equal("null\n", yamlNull);
        Assert.Null(YamlSerializer.Deserialize(yamlNull, nullableTypeInfo));
    }

    [Fact]
    public void GeneratedContextRoundTripsCollectionMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedCollections;

        var value = new GeneratedCollections
        {
            Numbers = new[] { 1, 2, 3 },
            Names = new List<string> { "Ada", "Bob" },
            Map = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["one"] = 1,
                ["two"] = 2,
            },
            People = new List<GeneratedPerson>
            {
                new GeneratedPerson { FirstName = "Ada", Age = 37 },
                new GeneratedPerson { FirstName = "Bob", Age = 28 },
            },
            PeopleByName = new Dictionary<string, GeneratedPerson>(StringComparer.Ordinal)
            {
                ["ada"] = new GeneratedPerson { FirstName = "Ada", Age = 37 },
            },
        };

        var yaml = YamlSerializer.Serialize(value, typeInfo);
        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(roundtripped);
        Assert.Equal(value.Numbers, roundtripped.Numbers);
        Assert.Equal(value.Names, roundtripped.Names);
        Assert.HasCount(2, roundtripped.Map);
        Assert.Equal(1, roundtripped.Map["one"]);
        Assert.Equal(2, roundtripped.Map["two"]);
        Assert.HasCount(2, roundtripped.People);
        Assert.Equal("Ada", roundtripped.People[0].FirstName);
        Assert.Equal(37, roundtripped.People[0].Age);
        Assert.Equal("Bob", roundtripped.People[1].FirstName);
        Assert.Equal(28, roundtripped.People[1].Age);
        Assert.Equal("Ada", roundtripped.PeopleByName["ada"].FirstName);

        Assert.Contains("Numbers:", yaml);
        Assert.Contains("- 1", yaml);
        Assert.Contains("Map:", yaml);
        Assert.Contains("People:", yaml);
    }

    [Fact]
    public void GeneratedContextSupportsRootCollections()
    {
        var context = new TestYamlSerializerContext();

        var listTypeInfo = context.ListInt32;
        var yamlList = YamlSerializer.Serialize(new List<int> { 1, 2, 3 }, listTypeInfo);
        var list = YamlSerializer.Deserialize(yamlList, listTypeInfo);
        Assert.NotNull(list);
        Assert.Equal(new[] { 1, 2, 3 }, list);

        var arrayTypeInfo = context.Int32Array;
        var yamlArray = YamlSerializer.Serialize(new[] { 4, 5 }, arrayTypeInfo);
        Assert.Equal(new[] { 4, 5 }, YamlSerializer.Deserialize(yamlArray, arrayTypeInfo));

        var dictTypeInfo = context.DictionaryStringInt32;
        var yamlDict = YamlSerializer.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 }, dictTypeInfo);
        var dict = YamlSerializer.Deserialize(yamlDict, dictTypeInfo);
        Assert.NotNull(dict);
        Assert.Equal(1, dict["a"]);
        Assert.Equal(2, dict["b"]);

        var observableTypeInfo = context.ObservableCollectionString;
        var yamlObservable = YamlSerializer.Serialize(new ObservableCollection<string> { "Hello", "World" }, observableTypeInfo);
        var observable = YamlSerializer.Deserialize(yamlObservable, observableTypeInfo);
        Assert.NotNull(observable);
        Assert.IsType<ObservableCollection<string>>(observable);
        Assert.Equal(new[] { "Hello", "World" }, observable);
    }

    [Fact]
    public void GeneratedContextRoundTripsObservableCollectionMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedObservableCollectionHolder;
        var value = new GeneratedObservableCollectionHolder
        {
            Values = new ObservableCollection<string> { "Hello", "World" },
        };

        var yaml = YamlSerializer.Serialize(value, typeInfo);
        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(roundtripped);
        Assert.IsType<ObservableCollection<string>>(roundtripped.Values);
        Assert.Equal(new[] { "Hello", "World" }, roundtripped.Values);
    }

    [Fact]
    public void GeneratedContextSupportsAdditionalRootCollections()
    {
        var context = new TestYamlSerializerContext();

        var readOnlyListTypeInfo = context.IReadOnlyListInt32;
        var yamlReadOnly = YamlSerializer.Serialize((IReadOnlyList<int>)new List<int> { 1, 2 }, readOnlyListTypeInfo);
        var roundReadOnly = YamlSerializer.Deserialize(yamlReadOnly, readOnlyListTypeInfo);
        Assert.NotNull(roundReadOnly);
        Assert.HasCount(2, roundReadOnly);
        Assert.Equal(1, roundReadOnly[0]);

        var setTypeInfo = context.HashSetInt32;
        var yamlSet = YamlSerializer.Serialize(new HashSet<int> { 1, 2, 1 }, setTypeInfo);
        var roundSet = YamlSerializer.Deserialize(yamlSet, setTypeInfo);
        Assert.NotNull(roundSet);
        Assert.HasCount(2, roundSet);

        var readOnlySetTypeInfo = context.IReadOnlySetString;
        var yamlReadOnlySet = YamlSerializer.Serialize((IReadOnlySet<string>)new HashSet<string>(StringComparer.Ordinal) { "a", "b", "a" }, readOnlySetTypeInfo);
        var roundReadOnlySet = YamlSerializer.Deserialize(yamlReadOnlySet, readOnlySetTypeInfo);
        Assert.NotNull(roundReadOnlySet);
        Assert.HasCount(2, roundReadOnlySet);
        Assert.Contains("a", roundReadOnlySet);

        var dictTypeInfo = context.DictionaryInt32Int32;
        var yamlDict = YamlSerializer.Serialize(new Dictionary<int, int> { [1] = 2 }, dictTypeInfo);
        Assert.Contains("1:", yamlDict);
        var roundDict = YamlSerializer.Deserialize(yamlDict, dictTypeInfo);
        Assert.NotNull(roundDict);
        Assert.Equal(2, roundDict[1]);

        var enumDictTypeInfo = context.IReadOnlyDictionaryGeneratedColorInt32;
        var yamlEnumDict = YamlSerializer.Serialize((IReadOnlyDictionary<GeneratedColor, int>)new Dictionary<GeneratedColor, int> { [GeneratedColor.Red] = 1 }, enumDictTypeInfo);
        Assert.Contains("Red:", yamlEnumDict);
        var roundEnumDict = YamlSerializer.Deserialize(yamlEnumDict, enumDictTypeInfo);
        Assert.NotNull(roundEnumDict);
        Assert.Equal(1, roundEnumDict[GeneratedColor.Red]);

        var immutableArrayTypeInfo = context.ImmutableArrayInt32;
        var yamlImmutable = YamlSerializer.Serialize(ImmutableArray.Create(3, 4), immutableArrayTypeInfo);
        var roundImmutable = YamlSerializer.Deserialize(yamlImmutable, immutableArrayTypeInfo);
        Assert.HasCount(2, roundImmutable);
        Assert.Equal(3, roundImmutable[0]);
        Assert.Equal(4, roundImmutable[1]);
    }

    [Fact]
    public void GeneratedContextRoundTripsAdditionalCollectionMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedMoreCollections;

        var value = new GeneratedMoreCollections
        {
            ReadOnlyNumbers = new List<int> { 1, 2 },
            Tags = new HashSet<string>(StringComparer.Ordinal) { "a", "b", "a" },
            ReadOnlyTags = new HashSet<string>(StringComparer.Ordinal) { "c", "d" },
            IntKeyMap = new Dictionary<int, string> { [1] = "one", [2] = "two" },
            EnumKeyMap = new Dictionary<GeneratedColor, int> { [GeneratedColor.Green] = 2 },
            ImmutableNumbers = ImmutableArray.Create(10, 20),
            ImmutableNames = ImmutableList.Create("Ada", "Bob"),
        };

        var yaml = YamlSerializer.Serialize(value, typeInfo);
        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(roundtripped);
        Assert.NotNull(roundtripped.ReadOnlyNumbers);
        Assert.HasCount(2, roundtripped.ReadOnlyNumbers);
        Assert.Equal(2, roundtripped.ReadOnlyNumbers[1]);

        Assert.NotNull(roundtripped.Tags);
        Assert.HasCount(2, roundtripped.Tags);
        Assert.Contains("a", roundtripped.Tags);

        Assert.NotNull(roundtripped.ReadOnlyTags);
        Assert.HasCount(2, roundtripped.ReadOnlyTags);
        Assert.Contains("c", roundtripped.ReadOnlyTags);
        Assert.Contains("d", roundtripped.ReadOnlyTags);

        Assert.Equal("one", roundtripped.IntKeyMap[1]);
        Assert.NotNull(roundtripped.EnumKeyMap);
        Assert.Equal(2, roundtripped.EnumKeyMap[GeneratedColor.Green]);

        Assert.HasCount(2, roundtripped.ImmutableNumbers);
        Assert.Equal(10, roundtripped.ImmutableNumbers[0]);

        Assert.NotNull(roundtripped.ImmutableNames);
        Assert.HasCount(2, roundtripped.ImmutableNames);
        Assert.Equal("Ada", roundtripped.ImmutableNames[0]);

        Assert.Contains("IntKeyMap:", yaml);
        Assert.Contains("1:", yaml);
        Assert.Contains("EnumKeyMap:", yaml);
        Assert.Contains("Green:", yaml);
    }

    [Fact]
    public void GeneratedContextUsesRuntimeCustomConvertersForKnownScalars()
    {
        var context = new TestYamlSerializerContext(
            new YamlSerializerOptions
            {
                Converters =
                [
                    new ConstantIntConverter(),
                ],
            });

        var primitivesTypeInfo = context.GeneratedPrimitives;
        var yaml = YamlSerializer.Serialize(new GeneratedPrimitives { Int32Value = 5 }, primitivesTypeInfo);
        Assert.Contains("Int32Value: 123", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, primitivesTypeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(123, roundtripped.Int32Value);

        var listTypeInfo = context.ListInt32;
        var yamlList = YamlSerializer.Serialize(new List<int> { 1, 2 }, listTypeInfo);
        Assert.Contains("- 123", yamlList);
        var list = YamlSerializer.Deserialize(yamlList, listTypeInfo);
        Assert.NotNull(list);
        Assert.Equal(new[] { 123, 123 }, list);
    }

    [Fact]
    public void GeneratedContextUsesSourceGenerationOptionsConvertersForNestedTypes()
    {
        // Both converters handle the type: the first one is used, and the factory is never called.
        var context = TestYamlSerializerContextWithNestedConverter.Default;

        var holder = new GeneratedConvertedScalarHolder { Scalar = new GeneratedConvertedScalar(42) };
        var typeInfo = context.GeneratedConvertedScalarHolder;

        var yaml = YamlSerializer.Serialize(holder, typeInfo);
        Assert.Contains("Scalar: 42", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.NotNull(roundtripped.Scalar);
        Assert.Equal(42, roundtripped.Scalar.Value);
    }

    [Fact]
    public void ConverterFactoriesAndUntypedConvertersOfTheContextOptionsAreUsed()
    {
        var context = ParityFactoryFirstContext.Default;
        var reflection = context.Options with { TypeInfoResolver = null };
        var value = new ParityConvertedMembers { Value = 3, Optional = 4, Text = "a", Items = [1, 2] };

        const string Expected = """
            Value: -3
            Optional: -4
            Text: written a
            Items:
              - -1
              - -2
            """;
        Assert.Equal(Expected, YamlSerializer.Serialize(value, reflection).TrimEnd().ReplaceLineEndings("\n"));
        Assert.Equal(Expected, YamlSerializer.Serialize(value, context).TrimEnd().ReplaceLineEndings("\n"));
        Assert.Equal(YamlSerializer.Serialize(new ParityConvertedMembers(), reflection), YamlSerializer.Serialize(new ParityConvertedMembers(), context));

        var read = YamlSerializer.Deserialize<ParityConvertedMembers>("Value: 3\nOptional: ~\nText: a\nItems: [1]\n", context)!;
        Assert.Equal(-3, read.Value);
        Assert.Null(read.Optional);
        Assert.Equal("read a", read.Text);
        Assert.Equal([-1], read.Items);
    }

    [Fact]
    public void TheFirstConverterOfTheContextOptionsIsUsed()
    {
        var context = ParityConverterFirstContext.Default;
        var reflection = context.Options with { TypeInfoResolver = null };
        var value = new ParityConvertedMembers { Value = 3, Optional = 4, Items = [1] };

        var yaml = YamlSerializer.Serialize(value, context);

        Assert.Contains("Value: 123", yaml);
        Assert.Equal(YamlSerializer.Serialize(value, reflection), yaml);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectWithConstructorAndInitMembersIsCreatedOnce(bool useSourceGeneration)
    {
        var options = GetParityOptions(useSourceGeneration);
        ParityInitConstructed.CreatedCount = 0;

        var value = YamlSerializer.Deserialize<ParityInitConstructed>("Name: a\nId: 1\nMutable: 2\nother: 3\n", options)!;

        Assert.Equal(1, ParityInitConstructed.CreatedCount);
        Assert.Equal(1, value.Id);
        Assert.Equal("a", value.Name);
        Assert.Equal(2, value.Mutable);
        Assert.Equal(5, value.WithDefault);
        Assert.HasCount(2, value.Extra);
        Assert.Equal(6, YamlSerializer.Deserialize<ParityInitConstructed>("Name: a\nId: 1\nMutable: 2\nWithDefault: 6\n", options)!.WithDefault);

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<ParityInitConstructed>("Id: 1\nMutable: 2\n", options));
        Assert.Contains("Name", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GenericTypeAndStructWithConstructorAndInitMembersAreRead(bool useSourceGeneration)
    {
        var options = GetParityOptions(useSourceGeneration);

        var text = YamlSerializer.Deserialize<ParityInitGeneric<string>>("Id: a\nName: b\n", options)!;
        Assert.Equal(("a", "b", "a"), (text.Id, text.Name, text.Other));

        var number = YamlSerializer.Deserialize<ParityInitGeneric<int>>("Id: 1\nName: 2\nOther: 3\n", options)!;
        Assert.Equal((1, 2, 3), (number.Id, number.Name, number.Other));

        var value = YamlSerializer.Deserialize<ParityInitStruct>("Id: 1\n", options);
        Assert.Equal((1, 5), (value.Id, value.WithDefault));
        value = YamlSerializer.Deserialize<ParityInitStruct>("Id: 1\nWithDefault: 6\n", options);
        Assert.Equal((1, 6), (value.Id, value.WithDefault));
    }

    [Fact]
    public void ConstructorWithInParameterAndRequiredMemberIsCalled()
    {
        var value = YamlSerializer.Deserialize<ParityInParameter>("Id: 1\nName: a\n", GetParityOptions(useSourceGeneration: true))!;

        Assert.Equal((1, "a"), (value.Id, value.Name));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructorParameterDoesNotBindToExcludedField(bool useSourceGeneration)
    {
        var excluded = GetParityOptions(useSourceGeneration);
        AssertExcluded(excluded);
        AssertExcluded(useSourceGeneration ? ParityExcludeFieldsContext.Default.Options : excluded);

        var included = excluded with { IncludeFields = true };
        AssertIncluded(included);
        AssertIncluded(useSourceGeneration ? ParityIncludeFieldsContext.Default.Options : included);

        static void AssertExcluded(YamlSerializerOptions options)
        {
            var value = YamlSerializer.Deserialize<ParityFieldConstructed>("a: 1\nb: 2\n", options)!;
            Assert.Equal((1, 2), (value.A, value.B));
            value = YamlSerializer.Deserialize<ParityFieldConstructed>("<<: {a: 1, b: 2}\n", options)!;
            Assert.Equal((1, 2), (value.A, value.B));
            Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<ParityFieldConstructed>("A: 1\nrenamed: 2\n", options));
        }

        static void AssertIncluded(YamlSerializerOptions options)
        {
            var value = YamlSerializer.Deserialize<ParityFieldConstructed>("A: 1\nrenamed: 2\n", options)!;
            Assert.Equal((1, -2), (value.A, value.B));
            value = YamlSerializer.Deserialize<ParityFieldConstructed>("<<: {A: 1, renamed: 2}\n", options)!;
            Assert.Equal((1, -2), (value.A, value.B));
            Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<ParityFieldConstructed>("a: 1\nb: 2\n", options));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExcludedFieldDoesNotDuplicateTheNameOfAProperty(bool useSourceGeneration)
    {
        var excluded = GetParityOptions(useSourceGeneration);
        AssertExcluded(excluded);
        AssertExcluded(useSourceGeneration ? ParityExcludeFieldsContext.Default.Options : excluded);

        var included = excluded with { IncludeFields = true };
        AssertIncluded(included);
        AssertIncluded(useSourceGeneration ? ParityIncludeFieldsContext.Default.Options : included);

        static void AssertExcluded(YamlSerializerOptions options)
        {
            var value = YamlSerializer.Deserialize<ParityDuplicatedField>("x: a\n", options)!;
            Assert.Equal("a", value.Property);
            Assert.Null(value.Field);
            Assert.Equal("x: a\n", YamlSerializer.Serialize(value, options).ReplaceLineEndings("\n").TrimEnd('\n') + "\n");
        }

        static void AssertIncluded(YamlSerializerOptions options)
        {
            var readException = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<ParityDuplicatedField>("x: a\n", options));
            Assert.Contains("both map to the YAML member name 'x'", readException.Message);
            var writeException = Assert.ThrowsAny<Exception>(() => YamlSerializer.Serialize(new ParityDuplicatedField(), options));
            Assert.Contains("both map to the YAML member name 'x'", writeException.ToString());
        }
    }

    [Theory]
    [InlineData("!unknown", false)]
    [InlineData("!unknown", true)]
    [InlineData("!unknown null", false)]
    [InlineData("!unknown null", true)]
    [InlineData("null", false)]
    [InlineData("null", true)]
    public void NullValueOfATypeWithDuplicatedMemberNames_IsNull(string yaml, bool useSourceGeneration)
    {
        var options = GetParityOptions(useSourceGeneration) with { IncludeFields = true };

        Assert.Null(YamlSerializer.Deserialize<ParityDuplicatedField>(yaml, options));
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<ParityDuplicatedField>("!unknown {}", options));
    }

    [Theory]
    [InlineData(nameof(ParityNullability.AllowNull), true, false)]
    [InlineData(nameof(ParityNullability.DisallowNull), false, true)]
    [InlineData(nameof(ParityNullability.MaybeNull), false, true)]
    [InlineData(nameof(ParityNullability.NotNull), true, false)]
    [InlineData(nameof(ParityNullability.NonNullable), false, false)]
    [InlineData(nameof(ParityNullability.Nullable), true, true)]
    public void NullabilityAttributesOfMembersAreRespected(string memberName, bool canReadNull, bool canWriteNull)
    {
        AssertAcceptsNull<ParityNullability>(memberName + ": null", canReadNull);

        var value = new ParityNullability();
        typeof(ParityNullability).GetProperty(memberName)!.SetValue(value, null);
        foreach (var useSourceGeneration in new[] { false, true })
        {
            var exception = Record.Exception(() => YamlSerializer.Serialize(value, GetParityOptions(useSourceGeneration)));
            Assert.Equal(canWriteNull, exception is null);
        }
    }

    [Fact]
    public void NullabilityOfGenericMembersDependsOnTheConstraints()
    {
        AssertAcceptsNull<ParityBox<string>>("Value: null", expected: true);
        AssertAcceptsNull<ParityDerivedBox>("Value: null", expected: true);
        AssertAcceptsNull<ParityNotNullBox<string>>("Value: null", expected: false);
        AssertAcceptsNull<ParityNotNullBox<string>>("Optional: null", expected: true);
        AssertAcceptsNull<ParityClassBox<string>>("Value: null", expected: false);
        AssertAcceptsNull<ParityConstructedNullability<string>>("{AllowNull: null, DisallowNull: a, Generic: null}", expected: true);
        AssertAcceptsNull<ParityConstructedNullability<string>>("{AllowNull: null, DisallowNull: null, Generic: null}", expected: false);
    }

    [Fact]
    public void ConverterOfTheTypeWritesNullValues()
    {
        var value = new ParityNullWritingHolder();

        var yaml = YamlSerializer.Serialize(value, GetParityOptions(useSourceGeneration: true));

        Assert.Contains("Value: none", yaml);
        Assert.Contains("- none", yaml);
        Assert.Equal(YamlSerializer.Serialize(value, GetParityOptions(useSourceGeneration: false)), yaml);
        Assert.Equal(YamlSerializer.Serialize<ParityNullWriting?>(null, GetParityOptions(useSourceGeneration: false)), YamlSerializer.Serialize<ParityNullWriting?>(null, GetParityOptions(useSourceGeneration: true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BlankDiscriminatorNameFallsBackToTheOptions(bool useSourceGeneration)
    {
        var options = GetParityOptions(useSourceGeneration);

        var yaml = YamlSerializer.Serialize<ParityBlankDiscriminatorBase>(new ParityBlankDiscriminatorDerived { X = 1 }, options);

        Assert.StartsWith("$type: d", yaml);
        Assert.IsType<ParityBlankDiscriminatorDerived>(YamlSerializer.Deserialize<ParityBlankDiscriminatorBase>(yaml, options));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExtensionDataKeepsTheKeysThatDifferByCase(bool useSourceGeneration)
    {
        var options = GetParityOptions(useSourceGeneration) with { PropertyNameCaseInsensitive = true, DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins };

        var value = YamlSerializer.Deserialize<ParityExtensionData>("ID: 3\nx: 1\nX: 2\n", options)!;

        Assert.Equal(3, value.Id);
        Assert.Equal(["x", "X"], value.Extra!.Keys);
    }

    [Fact]
    public void DictionaryKeysHaveTheSameStyleAsWithReflection()
    {
        AssertKeys(new Dictionary<int, int> { [1] = 1, [-2] = 2 }, "1: 1");
        AssertKeys(new Dictionary<bool, int> { [true] = 1 }, "true: 1");
        AssertKeys(new Dictionary<decimal, int> { [1.5m] = 1 }, "1.5: 1");
        AssertKeys(new Dictionary<DateOnly, int> { [new DateOnly(2024, 1, 2)] = 1 }, "2024-01-02");
        AssertKeys(new Dictionary<Guid, int> { [Guid.Empty] = 1 }, "00000000-0000-0000-0000-000000000000");
        AssertKeys(new Dictionary<TimeSpan, int> { [TimeSpan.FromSeconds(1)] = 1 }, "00:00:01");
        AssertKeys(new Dictionary<Uri, int> { [new Uri("https://example.com/a")] = 1 }, "https://example.com/a");

        static void AssertKeys<T>(T value, string expected)
        {
            foreach (var preferPlainStyle in new[] { false, true })
            {
                foreach (var schema in new[] { YamlSchemaKind.Core, YamlSchemaKind.Extended, YamlSchemaKind.Json, YamlSchemaKind.Failsafe })
                {
                    var generated = GetParityOptions(useSourceGeneration: true) with { Schema = schema, ScalarStylePreferences = new() { PreferPlainStyle = preferPlainStyle } };
                    var yaml = YamlSerializer.Serialize(value, generated);
                    Assert.Equal(YamlSerializer.Serialize(value, generated with { TypeInfoResolver = null }), yaml);
                    Assert.Contains(expected, yaml);
                }
            }
        }
    }

    private static YamlSerializerOptions GetParityOptions(bool useSourceGeneration)
        => useSourceGeneration ? ParityYamlSerializerContext.Default.Options : new YamlSerializerOptions();

    private static void AssertAcceptsNull<T>(string yaml, bool expected)
    {
        foreach (var useSourceGeneration in new[] { false, true })
        {
            var exception = Record.Exception(() => YamlSerializer.Deserialize<T>(yaml, GetParityOptions(useSourceGeneration)));
            Assert.True(exception is null or YamlException, exception?.ToString() ?? "");
            Assert.Equal(expected, exception is null, $"{typeof(T)}, source generation: {useSourceGeneration}, {exception?.Message}");
        }
    }

    [Fact]
    public void GeneratedContextPreservesSharedReferences()
    {
        var context = new TestYamlSerializerContext(
            new YamlSerializerOptions
            {
                ReferenceHandling = YamlReferenceHandling.Preserve,
            });

        var shared = new GeneratedReferenceNode { Name = "shared" };
        var container = new GeneratedReferenceContainer { First = shared, Second = shared };

        var typeInfo = context.GeneratedReferenceContainer;
        var yaml = YamlSerializer.Serialize(container, typeInfo);
        Assert.Contains("&id002", yaml);
        Assert.Contains("*id002", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.NotNull(roundtripped.First);
        Assert.NotNull(roundtripped.Second);
        Assert.Same(roundtripped.First, roundtripped.Second);
        Assert.Equal("shared", roundtripped.First.Name);
    }

    [Fact]
    public void GeneratedContextPreservesCycles()
    {
        var context = new TestYamlSerializerContext(
            new YamlSerializerOptions
            {
                ReferenceHandling = YamlReferenceHandling.Preserve,
            });

        var node = new GeneratedReferenceNode { Name = "self" };
        node.Next = node;

        var typeInfo = context.GeneratedReferenceNode;
        var yaml = YamlSerializer.Serialize(node, typeInfo);
        Assert.Contains("&id001", yaml);
        Assert.Contains("*id001", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.NotNull(roundtripped.Next);
        Assert.Same(roundtripped, roundtripped.Next);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_PropertyDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedZoo;
        var yaml = YamlSerializer.Serialize(
            new GeneratedZoo
            {
                Animal = new GeneratedDog { Name = "Rex", BarkVolume = 7 },
            },
            typeInfo);

        Assert.Contains("$type: dog", yaml);
        Assert.Contains("BarkVolume: 7", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.IsType(typeof(GeneratedDog), roundtripped.Animal);
        var dog = (GeneratedDog)roundtripped.Animal!;
        Assert.Equal("Rex", dog.Name);
        Assert.Equal(7, dog.BarkVolume);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_TagDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedTaggedZoo;
        var yaml = YamlSerializer.Serialize(
            new GeneratedTaggedZoo
            {
                Animal = new GeneratedTaggedDog { Name = "Rex", BarkVolume = 7 },
            },
            typeInfo);

        Assert.Contains("!dog", yaml);
        Assert.DoesNotContain("$type", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.IsType(typeof(GeneratedTaggedDog), roundtripped.Animal);
        var dog = (GeneratedTaggedDog)roundtripped.Animal!;
        Assert.Equal("Rex", dog.Name);
        Assert.Equal(7, dog.BarkVolume);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_DefaultDerivedType_MissingDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedDefaultZoo;
        var yaml = "Animal:\n  Name: Cupcake\n";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.IsType(typeof(GeneratedDefaultOther), roundtripped.Animal);
        Assert.Equal("Cupcake", roundtripped.Animal!.Name);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_DefaultDerivedType_MatchedDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedDefaultZoo;
        var yaml = "Animal:\n  type: cat\n  Name: Biscuit\n  Lives: 7\n";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.IsType(typeof(GeneratedDefaultCat), roundtripped.Animal);
        var cat = (GeneratedDefaultCat)roundtripped.Animal!;
        Assert.Equal("Biscuit", cat.Name);
        Assert.Equal(7, cat.Lives);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_DefaultDerivedType_UnknownDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedDefaultZoo;
        var yaml = "Animal:\n  type: lizard\n  Name: Gex\n";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.IsType(typeof(GeneratedDefaultOther), roundtripped.Animal);
        Assert.Equal("Gex", roundtripped.Animal!.Name);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_DefaultDerivedType_Serialization()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedDefaultZoo;
        var yaml = YamlSerializer.Serialize(
            new GeneratedDefaultZoo
            {
                Animal = new GeneratedDefaultOther { Name = "Cupcake" },
            },
            typeInfo);

        Assert.DoesNotContain("type:", yaml);
        Assert.Contains("Name: Cupcake", yaml);

        // Cat should still get a discriminator
        var yamlCat = YamlSerializer.Serialize(
            new GeneratedDefaultZoo
            {
                Animal = new GeneratedDefaultCat { Name = "Biscuit", Lives = 7 },
            },
            typeInfo);

        Assert.Contains("type: cat", yamlCat);
        Assert.Contains("Name: Biscuit", yamlCat);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_YamlDefaultDerivedType_MissingDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedYamlDefaultZoo;
        var yaml = "Animal:\n  Name: Cupcake\n";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped?.Animal);
        Assert.IsType(typeof(GeneratedYamlDefaultOther), roundtripped.Animal);
        Assert.Equal("Cupcake", roundtripped.Animal!.Name);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_YamlDefaultDerivedType_MatchedDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedYamlDefaultZoo;
        var yaml = "Animal:\n  $type: cat\n  Name: Biscuit\n  Lives: 7\n";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped?.Animal);
        Assert.IsType(typeof(GeneratedYamlDefaultCat), roundtripped.Animal);
        var cat = (GeneratedYamlDefaultCat)roundtripped.Animal!;
        Assert.Equal("Biscuit", cat.Name);
        Assert.Equal(7, cat.Lives);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_YamlDefaultDerivedType_Serialization()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedYamlDefaultZoo;
        var yaml = YamlSerializer.Serialize(
            new GeneratedYamlDefaultZoo
            {
                Animal = new GeneratedYamlDefaultOther { Name = "Cupcake" },
            },
            typeInfo);

        Assert.DoesNotContain("$type:", yaml);
        Assert.Contains("Name: Cupcake", yaml);

        // Cat should still get a discriminator
        var yamlCat = YamlSerializer.Serialize(
            new GeneratedYamlDefaultZoo
            {
                Animal = new GeneratedYamlDefaultCat { Name = "Biscuit", Lives = 7 },
            },
            typeInfo);

        Assert.Contains("$type: cat", yamlCat);
        Assert.Contains("Name: Biscuit", yamlCat);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_YamlUnknownHandlingFallBackToBase()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedFallbackZoo;
        var yaml = "Shape:\n  $type: unknown\n  Name: Base\n";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.IsType(typeof(GeneratedFallbackShape), roundtripped.Shape);
        Assert.Equal("Base", roundtripped.Shape!.Name);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_JsonIntDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var zoo = new GeneratedJsonIntZoo { Animal = new GeneratedJsonIntDog { Name = "Rex", BarkVolume = 3 } };
        var yaml = YamlSerializer.Serialize(zoo, context.GeneratedJsonIntZoo);
        Assert.Contains("$type: 1", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, context.GeneratedJsonIntZoo);
        Assert.NotNull(roundtripped?.Animal);
        Assert.IsType(typeof(GeneratedJsonIntDog), roundtripped.Animal);
        Assert.Equal("Rex", roundtripped.Animal!.Name);
        Assert.Equal(3, ((GeneratedJsonIntDog)roundtripped.Animal).BarkVolume);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_YamlIntDiscriminator()
    {
        var context = new TestYamlSerializerContext();

        var zoo = new GeneratedYamlIntZoo { Animal = new GeneratedYamlIntCat { Name = "Mittens", Lives = 9 } };
        var yaml = YamlSerializer.Serialize(zoo, context.GeneratedYamlIntZoo);
        Assert.Contains("$type: 2", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, context.GeneratedYamlIntZoo);
        Assert.NotNull(roundtripped?.Animal);
        Assert.IsType(typeof(GeneratedYamlIntCat), roundtripped.Animal);
        Assert.Equal("Mittens", roundtripped.Animal!.Name);
        Assert.Equal(9, ((GeneratedYamlIntCat)roundtripped.Animal).Lives);
    }

    [Fact]
    public void GeneratedContextSupportsPolymorphism_JsonUnknownHandlingFallBackToBase()
    {
        var context = new TestYamlSerializerContext();

        var typeInfo = context.GeneratedJsonFallbackZoo;
        var yaml = "Shape:\n  $type: unknown\n  Name: Base\n";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.IsType(typeof(GeneratedJsonFallbackShape), roundtripped.Shape);
        Assert.Equal("Base", roundtripped.Shape!.Name);
    }

    [Fact]
    public void GeneratedContextErrorsIncludeSourceNameAndLocation()
    {
        var context = new TestYamlSerializerContext(
            new YamlSerializerOptions
            {
                SourceName = "generated.yaml",
            });

        var typeInfo = context.GeneratedPerson;
        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize("123", typeInfo));
        Assert.Equal("generated.yaml", exception.SourceName);
        Assert.Contains("Lin:", exception.Message);
        Assert.Contains("Col:", exception.Message);
    }

    [Fact]
    public void GeneratedContextInvokesLifecycleCallbacks()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedLifecycleCallbacks;

        var value = new GeneratedLifecycleCallbacks { Value = 7 };
        var yaml = YamlSerializer.Serialize(value, typeInfo);

        Assert.Equal(1, value.OnSerializingCount);
        Assert.Equal(1, value.OnSerializedCount);
        Assert.Contains("Value: 7", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(1, roundtripped.OnDeserializingCount);
        Assert.Equal(1, roundtripped.OnDeserializedCount);
        Assert.Equal(7, roundtripped.Value);
    }

    [Fact]
    public void GeneratedContextHonorsYamlRequiredAttribute()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedRequiredPayload;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize("Other: 1", typeInfo));
        Assert.Contains("RequiredValue", exception.Message);
    }

    [Fact]
    public void GeneratedContextSupportsInitOnlyMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedOptionalInitOnlyPayload;

        var value = YamlSerializer.Deserialize("Name: Ada\nAge: 37\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Ada", value.Name);
        Assert.Equal(37, value.Age);
    }

    [Fact]
    public void GeneratedContextPreservesDefaultsForMissingInitOnlyMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedOptionalInitOnlyPayload;

        var value = YamlSerializer.Deserialize("Name: Ada\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Ada", value.Name);
        Assert.Equal(7, value.Age);
    }

    [Fact]
    public void GeneratedContextPreservesNullableDefaultsForMissingInitOnlyMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedNullableInitOnlyPayload;

        var value = YamlSerializer.Deserialize("NonNullableName: Ada\n", typeInfo);

        Assert.NotNull(value);
        Assert.Null(value.NullableName);
        Assert.Equal("Ada", value.NonNullableName);
    }

    [Fact]
    public void GeneratedContextCanDeserializeNullableInitOnlyMembersViaResolverOverload()
    {
        var context = new TestYamlSerializerContext();

        var value = (GeneratedNullableInitOnlyPayload?)YamlSerializer.Deserialize(
            "{}\n",
            typeof(GeneratedNullableInitOnlyPayload),
            context);

        Assert.NotNull(value);
        Assert.Null(value.NullableName);
        Assert.Equal("fallback", value.NonNullableName);
    }

    [Fact]
    public void GeneratedContextHonorsYamlRequiredAttributeOnInitOnlyMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedYamlRequiredInitOnlyPayload;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize("Age: 37\n", typeInfo));
        Assert.Contains("Name", exception.Message);

        var value = YamlSerializer.Deserialize("Name: Ada\nAge: 37\n", typeInfo);
        Assert.NotNull(value);
        Assert.Equal("Ada", value.Name);
        Assert.Equal(37, value.Age);
    }

    [Fact]
    public void GeneratedContextHonorsJsonRequiredAttributeOnInitOnlyMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedJsonRequiredInitOnlyPayload;

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize("Age: 37\n", typeInfo));
        Assert.Contains("Name", exception.Message);

        var value = YamlSerializer.Deserialize("Name: Ada\nAge: 37\n", typeInfo);
        Assert.NotNull(value);
        Assert.Equal("Ada", value.Name);
        Assert.Equal(37, value.Age);
    }

    [Fact]
    public void GeneratedContextSupportsYamlExtensionDataDictionary()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedExtensionDataDictionaryPayload;

        var yaml = """
Known: 2
extra_int: 1
extra_list:
  - a
  - b
""";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(2, roundtripped.Known);
        Assert.NotNull(roundtripped.Extra);
        Assert.Contains("extra_int", roundtripped.Extra);
        Assert.Contains("extra_list", roundtripped.Extra);

        var serialized = YamlSerializer.Serialize(
            new GeneratedExtensionDataDictionaryPayload
            {
                Known = 3,
                Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = 5 },
            },
            typeInfo);
        Assert.Contains("Known: 3", serialized);
        Assert.Contains("x: 5", serialized);
    }

    [Fact]
    public void GeneratedContextSupportsYamlExtensionDataInterfaceDictionary()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedInterfaceExtensionDataDictionaryPayload;

        var roundtripped = YamlSerializer.Deserialize("Known: 2\nextra_int: 1\n", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(2, roundtripped.Known);
        Assert.NotNull(roundtripped.Extra);
        Assert.Equal(1L, roundtripped.Extra["extra_int"]);

        var serialized = YamlSerializer.Serialize(
            new GeneratedInterfaceExtensionDataDictionaryPayload
            {
                Known = 3,
                Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = 5 },
            },
            typeInfo);
        Assert.Contains("Known: 3", serialized);
        Assert.Contains("x: 5", serialized);
    }

    [Fact]
    public void GeneratedContextSupportsYamlExtensionDataReadOnlyDictionary()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedReadOnlyExtensionDataDictionaryPayload;

        var roundtripped = YamlSerializer.Deserialize("Known: 2\nextra_int: 1\nextra_text: a\n", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(2, roundtripped.Known);
        Assert.NotNull(roundtripped.Extra);
        Assert.Equal(1L, roundtripped.Extra["extra_int"]);
        Assert.Equal("a", roundtripped.Extra["extra_text"]);

        var withoutExtras = YamlSerializer.Deserialize("Known: 3\n", typeInfo);
        Assert.NotNull(withoutExtras);
        Assert.Null(withoutExtras.Extra);

        var serialized = YamlSerializer.Serialize(
            new GeneratedReadOnlyExtensionDataDictionaryPayload
            {
                Known = 3,
                Extra = ImmutableDictionary<string, object?>.Empty.Add("x", 5),
            },
            typeInfo);
        Assert.Contains("Known: 3", serialized);
        Assert.Contains("x: 5", serialized);
    }

    [Fact]
    public void GeneratedContextCopiesExistingEntriesIntoYamlExtensionDataReadOnlyDictionary()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrePopulatedReadOnlyExtensionDataDictionaryPayload;

        var roundtripped = YamlSerializer.Deserialize("Known: 2\nextra_int: 1\n", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal("kept", roundtripped.Extra["existing"]);
        Assert.Equal(1L, roundtripped.Extra["extra_int"]);
    }

    [Fact]
    public void GeneratedContextSupportsConstructorYamlExtensionDataReadOnlyDictionary()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedConstructorReadOnlyExtensionDataDictionaryPayload;

        var roundtripped = YamlSerializer.Deserialize("Known: 2\nextra_int: 1\nextra_text: a\n", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(2, roundtripped.Known);
        Assert.NotNull(roundtripped.Extra);
        Assert.Equal(1L, roundtripped.Extra["extra_int"]);
        Assert.Equal("a", roundtripped.Extra["extra_text"]);
    }

    [Fact]
    public void GeneratedContextSupportsInitOnlyYamlExtensionDataReadOnlyDictionary()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedInitOnlyReadOnlyExtensionDataDictionaryPayload;

        var roundtripped = YamlSerializer.Deserialize("Known: 2\nextra_int: 1\n", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(2, roundtripped.Known);
        Assert.Equal("kept", roundtripped.Extra["existing"]);
        Assert.Equal(1L, roundtripped.Extra["extra_int"]);

        var withoutExtras = YamlSerializer.Deserialize("Known: 3\n", typeInfo);
        Assert.NotNull(withoutExtras);
        Assert.Equal("kept", withoutExtras.Extra["existing"]);
    }

    [Fact]
    public void GeneratedContextSupportsYamlExtensionDataMapping()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedExtensionDataMappingPayload;

        var roundtripped = YamlSerializer.Deserialize("a: 1", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.NotNull(roundtripped.Extra);
        Assert.Single(roundtripped.Extra);

        var serialized = YamlSerializer.Serialize(
            new GeneratedExtensionDataMappingPayload
            {
                Extra = new YamlMapping
                {
                    { new YamlValue("x"), new YamlValue("y") },
                },
            },
            typeInfo);
        Assert.Contains("x:", serialized);
        Assert.Contains("y", serialized);
    }

    [Fact]
    public void GeneratedContextSupportsInitOnlyYamlExtensionDataDictionary()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedInitOnlyExtensionDataDictionaryPayload;

        var yaml = """
Known: 2
extra_int: 1
extra_list:
  - a
  - b
""";

        var roundtripped = YamlSerializer.Deserialize(yaml, typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(2, roundtripped.Known);
        Assert.NotNull(roundtripped.Extra);
        Assert.Contains("extra_int", roundtripped.Extra);
        Assert.Contains("extra_list", roundtripped.Extra);

        var withoutExtras = YamlSerializer.Deserialize("Known: 3\n", typeInfo);
        Assert.NotNull(withoutExtras);
        Assert.NotNull(withoutExtras.Extra);
        Assert.Empty(withoutExtras.Extra);

        var serialized = YamlSerializer.Serialize(
            new GeneratedInitOnlyExtensionDataDictionaryPayload
            {
                Known = 4,
                Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = 5 },
            },
            typeInfo);
        Assert.Contains("Known: 4", serialized);
        Assert.Contains("x: 5", serialized);
    }

    [Fact]
    public void GeneratedContextSupportsInitOnlyYamlExtensionDataMapping()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedInitOnlyExtensionDataMappingPayload;

        var roundtripped = YamlSerializer.Deserialize("Known: 2\na: 1\n", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(2, roundtripped.Known);
        Assert.NotNull(roundtripped.Extra);
        Assert.Single(roundtripped.Extra);

        var withoutExtras = YamlSerializer.Deserialize("Known: 3\n", typeInfo);
        Assert.NotNull(withoutExtras);
        Assert.NotNull(withoutExtras.Extra);
        Assert.Empty(withoutExtras.Extra);

        var serialized = YamlSerializer.Serialize(
            new GeneratedInitOnlyExtensionDataMappingPayload
            {
                Known = 4,
                Extra = new YamlMapping
                {
                    { new YamlValue("x"), new YamlValue("y") },
                },
            },
            typeInfo);
        Assert.Contains("Known: 4", serialized);
        Assert.Contains("x:", serialized);
        Assert.Contains("y", serialized);
    }

    [Fact]
    public void GeneratedContextHonorsYamlConverterAttributeOnMember()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedMemberConverterPayload;

        var yaml = YamlSerializer.Serialize(new GeneratedMemberConverterPayload { Value = 5 }, typeInfo);
        Assert.Contains("Value: 123", yaml);

        var roundtripped = YamlSerializer.Deserialize("Value: 999", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(123, roundtripped.Value);
    }

    [Fact]
    public void GeneratedContextHonorsYamlConverterAttributeOnType()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedTypeWithConverter;

        var yaml = YamlSerializer.Serialize(new GeneratedTypeWithConverter { Value = 5 }, typeInfo);
        Assert.DoesNotContain("Value:", yaml);
        Assert.Contains("5", yaml);

        var roundtripped = YamlSerializer.Deserialize("42", typeInfo);
        Assert.NotNull(roundtripped);
        Assert.Equal(42, roundtripped.Value);
    }

    [Fact]
    public void GeneratedContextUsesYamlConstructor()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedYamlCtorModel;

        var value = YamlSerializer.Deserialize("Name: Bob\nAge: 42\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
        Assert.Equal(42, value.Age);
    }

    [Fact]
    public void GeneratedContextUsesJsonConstructor()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedJsonCtorModel;

        var value = YamlSerializer.Deserialize("Name: Bob\nAge: 42\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
        Assert.Equal(42, value.Age);
    }

    [Fact]
    public void GeneratedContextUsesInternalYamlConstructor()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedInternalYamlCtorModel;

        var value = YamlSerializer.Deserialize("Name: Bob\nAge: 42\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
        Assert.Equal(42, value.Age);
    }

    [Fact]
    public void GeneratedContextUsesInternalJsonConstructor()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedInternalJsonCtorModel;

        var value = YamlSerializer.Deserialize("Name: Bob\nAge: 42\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
        Assert.Equal(42, value.Age);
    }

    [Fact]
    public void GeneratedContextReadsAndWritesPrivateMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrivateMemberModel;

        var value = YamlSerializer.Deserialize("_name: Bob\nAge: 42\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.GetName());
        Assert.Equal(42, value.GetAge());

        var roundtripped = new GeneratedPrivateMemberModel();
        roundtripped.Initialize("Alice", 7);
        var yaml = YamlSerializer.Serialize(roundtripped, typeInfo);

        Assert.Contains("_name: Alice", yaml);
        Assert.Contains("Age: 7", yaml);
    }

    [Fact]
    public void GeneratedContextWritesPropertyWithPrivateSetter()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrivateSetterModel;

        var value = YamlSerializer.Deserialize("Name: Bob\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
    }

    [Fact]
    public void GeneratedContextWritesPrivateInitOnlyProperty()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrivateInitOnlyModel;

        var value = YamlSerializer.Deserialize("Secret: hidden\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("hidden", value.GetSecret());
    }

    [Fact]
    public void GeneratedContextReadsAndWritesPrivateStructMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrivateStructModel;

        var value = YamlSerializer.Deserialize("_value: 3\nText: hi\n", typeInfo);

        Assert.Equal(3, value.GetValue());
        Assert.Equal("hi", value.GetText());

        var yaml = YamlSerializer.Serialize(value, typeInfo);

        Assert.Contains("_value: 3", yaml);
        Assert.Contains("Text: hi", yaml);
    }

    [Fact]
    public void GeneratedContextReadsProtectedMemberDeclaredOnBaseType()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedProtectedMemberModel;

        var value = YamlSerializer.Deserialize("Inherited: base\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("base", value.GetInherited());
    }

    [Fact]
    public void GeneratedContextUsesPrivateYamlConstructor()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrivateCtorModel;

        var value = YamlSerializer.Deserialize("Name: Bob\nAge: 42\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
        Assert.Equal(42, value.Age);
    }

    [Fact]
    public void GeneratedContextUsesPrivateParameterlessYamlConstructor()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrivateParameterlessCtorModel;

        var value = YamlSerializer.Deserialize("Name: Bob\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
    }

    [Fact]
    public void GeneratedContextUsesPrivateYamlConstructorWithInitOnlyMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrivateCtorWithInitOnlyModel;

        var value = YamlSerializer.Deserialize("Name: Bob\nAge: 42\nTag: tag\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
        Assert.Equal(42, value.Age);
        Assert.Equal("tag", value.Tag);
    }

    [Fact]
    public void GeneratedContextUsesPrivateExtensionDataMember()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedPrivateExtensionDataModel;

        var value = YamlSerializer.Deserialize("Name: Bob\nUnknown: 42\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Bob", value.Name);
        var extra = value.GetExtra();
        Assert.True(extra.TryGetValue("Unknown", out var unknown));
        Assert.Equal("42", unknown?.ToString());
    }

    [Fact]
    public void GeneratedContextUsesPrivateConstructorOfUnconstrainedGenericTypeWithValueTypeArgument()
    {
        var context = new TestYamlSerializerContext();

        var value = YamlSerializer.Deserialize("Value: 42\n", context.GeneratedPrivateCtorGenericWrapperInt32);

        Assert.NotNull(value);
        Assert.Equal(42, value.Value);
    }

    [Fact]
    public void GeneratedContextUsesPrivateConstructorOfUnconstrainedGenericTypeWithReferenceTypeArgument()
    {
        var context = new TestYamlSerializerContext();

        var value = YamlSerializer.Deserialize("Value: hello\n", context.GeneratedPrivateCtorGenericWrapperString);

        Assert.NotNull(value);
        Assert.Equal("hello", value.Value);
    }

    [Fact]
    public void GeneratedContextUsesPrivateMembersAndConstructorOfConstrainedGenericType()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedConstrainedEnvelopeGeneratedGenericPayload;

        var value = YamlSerializer.Deserialize("_tag: envelope\nVersion: 3\nBody:\n  Id: 9\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal("envelope", value.GetTag());
        Assert.Equal(3, value.GetVersion());
        Assert.Equal(9, value.Body.Id);

        var yaml = YamlSerializer.Serialize(value, typeInfo);

        Assert.Contains("_tag: envelope", yaml);
        Assert.Contains("Version: 3", yaml);
    }

    [Fact]
    public void GeneratedContextSupportsSeveralInstantiationsOfTheSameGenericType()
    {
        var context = new TestYamlSerializerContext();

        var first = YamlSerializer.Deserialize("_tag: first\nBody:\n  Id: 1\n", context.GeneratedConstrainedEnvelopeGeneratedGenericPayload);
        var second = YamlSerializer.Deserialize("_tag: second\nBody:\n  Id: 2\n", context.GeneratedConstrainedEnvelopeGeneratedOtherGenericPayload);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal("first", first.GetTag());
        Assert.Equal("second", second.GetTag());
    }

    [Fact]
    public void GeneratedContextReadsPrivateMemberOfUnmanagedConstrainedGenericStruct()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedUnmanagedHolderDouble;

        var value = YamlSerializer.Deserialize("_value: 1.5\n", typeInfo);

        Assert.Equal(1.5, value.GetValue());
        Assert.Contains("_value: 1.5", YamlSerializer.Serialize(value, typeInfo));
    }

    [Fact]
    public void GeneratedContextResolvesOpenGenericDerivedType()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedGenericAnimalString;
        GeneratedGenericAnimal<string> animal = new GeneratedGenericDog<string> { Name = "Rex", BarkVolume = 3 };

        var yaml = YamlSerializer.Serialize(animal, typeInfo);

        Assert.Contains("$type: dog", yaml);
        Assert.Contains("BarkVolume: 3", yaml);

        var value = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(value);
        Assert.IsType<GeneratedGenericDog<string>>(value);
        Assert.Equal("Rex", value.Name);
    }

    [Fact]
    public void GeneratedContextResolvesOpenGenericDerivedTypeWithWrappedTypeArgument()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedWrapperNodeListInt32;
        GeneratedWrapperNode<List<int>> node = new GeneratedWrappedLeaf<int> { Depth = 2, Label = "leaf" };

        var yaml = YamlSerializer.Serialize(node, typeInfo);

        Assert.Contains("$type: leaf", yaml);
        Assert.Contains("Label: leaf", yaml);

        var value = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(value);
        Assert.IsType<GeneratedWrappedLeaf<int>>(value);
        Assert.Equal(2, value.Depth);
    }

    [Fact]
    public void GeneratedContextUsesOpenGenericConverterDeclaredOnGenericType()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedOpenGenericBoxInt32;

        var yaml = YamlSerializer.Serialize(new GeneratedOpenGenericBox<int>(7), typeInfo);

        Assert.Equal("7\n", yaml);
        Assert.Equal(7, YamlSerializer.Deserialize(yaml, typeInfo)!.Value);
    }

    [Fact]
    public void GeneratedContextUsesOpenGenericConvertersOnMembers()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedOpenGenericConverterHolder;
        var value = new GeneratedOpenGenericConverterHolder
        {
            Number = new GeneratedOpenGenericBox<int>(42),
            Text = new GeneratedOpenGenericCell<string> { Value = "hello" },
        };

        var yaml = YamlSerializer.Serialize(value, typeInfo);

        Assert.Contains("Number: 42", yaml);
        Assert.Contains("Text: hello", yaml);

        var deserialized = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(deserialized);
        Assert.Equal(42, deserialized.Number!.Value);
        Assert.Equal("hello", deserialized.Text!.Value);
    }

    [Fact]
    public void GeneratedContextReadsPrivateMemberOfGenericTypeNestedInGenericType()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedGenericOuterInnerInt32;

        var value = YamlSerializer.Deserialize("_inner: 4\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal(4, value.GetInner());
    }

    [Fact]
    public void GeneratedContextThrowsWhenConstructorParameterMissing()
    {
        var context = new TestYamlSerializerContext();
        var typeInfo = context.GeneratedYamlCtorModel;

        var ex = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize("Name: Bob\n", typeInfo));
        Assert.Contains("age", ex.Message);
    }

    [Fact]
    public void GeneratedContextHonorsYamlIgnoreCondition()
    {
        var context = new TestYamlSerializerContext(new YamlSerializerOptions { DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingDefault });
        var typeInfo = context.GeneratedYamlIgnoreConditions;

        var yaml = YamlSerializer.Serialize(
            new GeneratedYamlIgnoreConditions { Keep = 1, Always = 2, Never = 0, Default = 0, Null = null, WriteOnly = 3, ReadOnly = 4 },
            typeInfo);

        Assert.Contains("Keep: 1", yaml);
        Assert.Contains("Never: 0", yaml);
        Assert.Contains("ReadOnly: 4", yaml);
        Assert.DoesNotContain("Always:", yaml);
        Assert.DoesNotContain("Default:", yaml);
        Assert.DoesNotContain("Null:", yaml);
        Assert.DoesNotContain("WriteOnly:", yaml);

        var deserialized = YamlSerializer.Deserialize("Keep: 10\nAlways: 20\nNever: 60\nDefault: 30\nNull: hi\nWriteOnly: 40\nReadOnly: 50\n", typeInfo);
        Assert.NotNull(deserialized);
        Assert.Equal(10, deserialized.Keep);
        Assert.Equal(0, deserialized.Always);
        Assert.Equal(60, deserialized.Never);
        Assert.Equal(30, deserialized.Default);
        Assert.Equal("hi", deserialized.Null);
        Assert.Equal(40, deserialized.WriteOnly);
        Assert.Equal(0, deserialized.ReadOnly);
    }

    [Fact]
    public void GeneratedContextAllowsRuntimeConverterReplacementForBuildTimeConverter()
    {
        var context = TestYamlSerializerContextWithConverters.Default;
        var options = new YamlSerializerOptions
        {
            TypeInfoResolver = context,
            Converters = [new RuntimeIntConverter(456)],
        };

        var yaml = YamlSerializer.Serialize(42, typeof(int), options);
        var roundTrip = YamlSerializer.Deserialize(yaml, typeof(int), options);

        Assert.Equal("456\n", yaml);
        Assert.Equal(456, roundTrip);
    }

    [Fact]
    public void GeneratedContextAllowsRuntimeConverterReplacementForGeneratedScalarMembers()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var optionalId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var context = TestYamlSerializerContext.Default;
        var options = new YamlSerializerOptions
        {
            TypeInfoResolver = context,
            Converters =
            [
                new RuntimeGuidConverter("ref:id", id),
                new RuntimeNullableGuidConverter("ref:optional-id", optionalId),
            ],
        };

        var value = YamlSerializer.Deserialize<GeneratedRuntimeConverterHolder>(
            "Id: ref:id\nOptionalId: ref:optional-id\n",
            options);
        var yaml = YamlSerializer.Serialize(new GeneratedRuntimeConverterHolder { Id = id, OptionalId = optionalId }, options);

        Assert.NotNull(value);
        Assert.Equal(id, value.Id);
        Assert.Equal(optionalId, value.OptionalId);
        Assert.Contains("Id: ref:id", yaml);
        Assert.Contains("OptionalId: ref:optional-id", yaml);
    }

    [Fact]
    public void GeneratedContextDefaultUsesRuntimeConvertersAddedByBaseConstructor()
    {
        var id = Guid.Parse("77777777-7777-7777-7777-777777777777");
        var context = RuntimeConverterBaseYamlSerializerContextImpl.Default;

        var value = YamlSerializer.Deserialize<GeneratedRuntimeConverterHolder>("Id: base:id\n", context);
        var yaml = YamlSerializer.Serialize(new GeneratedRuntimeConverterHolder { Id = id }, context);

        Assert.NotNull(value);
        Assert.Equal(id, value.Id);
        Assert.Contains("Id: base:id", yaml);
    }

    [Fact]
    public void GeneratedContextDefaultLetsABaseConverterFactoryResolveTypeInfo()
    {
        var context = ResolvingFactoryBaseYamlSerializerContextImpl.Default;

        var value = YamlSerializer.Deserialize<GeneratedRuntimeConverterHolder>("Id: factory:id\n", context);

        Assert.NotNull(value);
        Assert.Equal(Guid.Parse("88888888-8888-8888-8888-888888888888"), value.Id);
    }

    [Fact]
    public void GeneratedContextLetsAConverterFactoryResolveTypeInfo()
    {
        var context = new ResolvingFactoryBaseYamlSerializerContextImpl();

        var value = YamlSerializer.Deserialize<GeneratedRuntimeConverterHolder>("Id: factory:id\n", context);

        Assert.NotNull(value);
        Assert.Equal(Guid.Parse("88888888-8888-8888-8888-888888888888"), value.Id);
    }

    [Fact]
    public void GeneratedContextLetsAConverterFactoryOfOtherOptionsResolveTypeInfo()
    {
        var context = TestYamlSerializerContext.Default;
        var options = new YamlSerializerOptions
        {
            TypeInfoResolver = context,
            Converters = [new ResolvingGuidConverterFactory()],
        };

        var typeInfo = (YamlTypeInfo<GeneratedRuntimeConverterHolder>)context.GetTypeInfo(typeof(GeneratedRuntimeConverterHolder), options)!;
        var value = YamlSerializer.Deserialize("Id: factory:id\n", typeInfo);

        Assert.NotNull(value);
        Assert.Equal(Guid.Parse("88888888-8888-8888-8888-888888888888"), value.Id);
    }

    [Fact]
    public void GeneratedContextResolvesRuntimeConvertersWhenTypeInfoIsInitialized()
    {
        var id = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var factory = new CountingRuntimeGuidConverterFactory("ref:id", id);
        var context = TestYamlSerializerContext.Default;
        var options = new YamlSerializerOptions
        {
            TypeInfoResolver = context,
            Converters = [factory],
        };

        var typeInfo = (YamlTypeInfo<GeneratedRuntimeConverterHolder>)context.GetTypeInfo(typeof(GeneratedRuntimeConverterHolder), options)!;
        var canConvertCount = factory.CanConvertCount;
        var createConverterCount = factory.CreateConverterCount;

        var yaml = YamlSerializer.Serialize(new GeneratedRuntimeConverterHolder { Id = id }, typeInfo);
        var value = YamlSerializer.Deserialize("Id: ref:id\n", typeInfo);

        Assert.True(canConvertCount > 0);
        Assert.Equal(1, createConverterCount);
        Assert.Equal(canConvertCount, factory.CanConvertCount);
        Assert.Equal(createConverterCount, factory.CreateConverterCount);
        Assert.Contains("Id: ref:id", yaml);
        Assert.NotNull(value);
        Assert.Equal(id, value.Id);
    }

    [Fact]
    public void GeneratedContextSupportsInterfacePolymorphismWithDerivedTypeMapping()
    {
        var context = new TestYamlSerializerContext();

        var yaml = YamlSerializer.Serialize(
            new GeneratedInterfaceHolder
            {
                Value = new GeneratedConcreteNode { Name = "Root", Level = 3 },
            },
            context.GeneratedInterfaceHolder);

        Assert.Contains("$type: concrete", yaml);
        Assert.Contains("Name: Root", yaml);
        Assert.Contains("Level: 3", yaml);

        var roundtripped = YamlSerializer.Deserialize(yaml, context.GeneratedInterfaceHolder);
        Assert.NotNull(roundtripped?.Value);
        Assert.IsType<GeneratedConcreteNode>(roundtripped.Value);
        var node = (GeneratedConcreteNode)roundtripped.Value;
        Assert.Equal("Root", node.Name);
        Assert.Equal(3, node.Level);
    }

    [Fact]
    public void GeneratedContextSupportsInterfacePolymorphismAsRootType()
    {
        var context = new TestYamlSerializerContext();

        Assert.NotNull(context.GetTypeInfo(typeof(IGeneratedNode), context.Options));

        var yaml = YamlSerializer.Serialize(
            new GeneratedConcreteNode { Name = "Root", Level = 4 },
            typeof(IGeneratedNode),
            context);

        Assert.Contains("$type: concrete", yaml);
        Assert.Contains("Name: Root", yaml);
        Assert.Contains("Level: 4", yaml);

        var roundtripped = (IGeneratedNode?)YamlSerializer.Deserialize(yaml, typeof(IGeneratedNode), context);
        Assert.NotNull(roundtripped);
        Assert.IsType<GeneratedConcreteNode>(roundtripped);
        Assert.Equal("Root", roundtripped.Name);
        Assert.Equal(4, roundtripped.Level);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildTimeDefaultIgnoreCondition_HonorsRuntimeReadOnlyAndFieldOptions(bool useSourceGeneration)
    {
        YamlSerializerOptions CreateOptions(Func<YamlSerializerOptions, YamlSerializerOptions> configure)
            => useSourceGeneration
                ? TestYamlSerializerContextWithBuildTimeIgnoreCondition.Default.CreateOptions(configure)
                : configure(new YamlSerializerOptions { DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingNull });

        var defaults = CreateOptions(static options => options);
        var ignoreReadOnly = CreateOptions(static options => options with { IgnoreReadOnlyProperties = true });
        var includeFields = CreateOptions(static options => options with { IncludeFields = true });

        Assert.Equal("A: 1\n", YamlSerializer.Serialize(new GeneratedGetOnlyPropertyPayload(), defaults));
        Assert.Equal("{}\n", YamlSerializer.Serialize(new GeneratedGetOnlyPropertyPayload(), ignoreReadOnly));
        Assert.Equal("{}\n", YamlSerializer.Serialize(new GeneratedPublicFieldPayload { F = 2 }, defaults));
        Assert.Equal("F: 2\n", YamlSerializer.Serialize(new GeneratedPublicFieldPayload { F = 2 }, includeFields));
        Assert.Equal(3, YamlSerializer.Deserialize<GeneratedPublicFieldPayload>("F: 3\n", includeFields)!.F);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildTimeReadOptions_HonorRuntimeIncludeFields(bool useSourceGeneration)
    {
        YamlSerializerOptions CreateOptions(bool includeFields)
            => useSourceGeneration
                ? TestYamlSerializerContextWithBuildTimeReadOptions.Default.CreateOptions(options => options with { IncludeFields = includeFields })
                : new YamlSerializerOptions { Schema = YamlSchemaKind.Core, IncludeFields = includeFields };

        Assert.Equal(0, YamlSerializer.Deserialize<GeneratedPublicFieldPayload>("F: 3\n", CreateOptions(includeFields: false))!.F);
        Assert.Equal(3, YamlSerializer.Deserialize<GeneratedPublicFieldPayload>("F: 3\n", CreateOptions(includeFields: true))!.F);
        Assert.Equal("F: 4\n", YamlSerializer.Serialize(new GeneratedPublicFieldPayload { F = 4 }, CreateOptions(includeFields: true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildTimeMemberInclusionOptions_AreHonored(bool useSourceGeneration)
    {
        var includeOptions = useSourceGeneration
            ? TestYamlSerializerContextWithBuildTimeMemberInclusion.Default.Options
            : new YamlSerializerOptions { IncludeFields = true, IgnoreReadOnlyFields = true, IgnoreReadOnlyProperties = true };
        var excludeOptions = useSourceGeneration
            ? TestYamlSerializerContextWithBuildTimeMemberExclusion.Default.Options
            : new YamlSerializerOptions { IncludeFields = false, IgnoreReadOnlyProperties = false };

        Assert.Equal("Property: 1\nField: 3\n", YamlSerializer.Serialize(new GeneratedMemberInclusionPayload(), includeOptions));
        Assert.Equal(7, YamlSerializer.Deserialize<GeneratedMemberInclusionPayload>("Field: 7\n", includeOptions)!.Field);
        Assert.Equal("Property: 1\nGetOnly: 2\n", YamlSerializer.Serialize(new GeneratedMemberInclusionPayload(), excludeOptions));
        Assert.Equal(3, YamlSerializer.Deserialize<GeneratedMemberInclusionPayload>("Field: 7\n", excludeOptions)!.Field);
    }

    [Fact]
    public void BuildTimeMemberInclusionOptions_IgnoreRuntimeOptions()
    {
        var includeOptions = TestYamlSerializerContextWithBuildTimeMemberInclusion.Default.CreateOptions(
            static options => options with { IncludeFields = false, IgnoreReadOnlyFields = false, IgnoreReadOnlyProperties = false });
        var excludeOptions = TestYamlSerializerContextWithBuildTimeMemberExclusion.Default.CreateOptions(
            static options => options with { IncludeFields = true, IgnoreReadOnlyProperties = true });

        Assert.Equal("Property: 1\nField: 3\n", YamlSerializer.Serialize(new GeneratedMemberInclusionPayload(), includeOptions));
        Assert.Equal(7, YamlSerializer.Deserialize<GeneratedMemberInclusionPayload>("Field: 7\n", includeOptions)!.Field);
        Assert.Equal("Property: 1\nGetOnly: 2\n", YamlSerializer.Serialize(new GeneratedMemberInclusionPayload(), excludeOptions));
        Assert.Equal(3, YamlSerializer.Deserialize<GeneratedMemberInclusionPayload>("Field: 7\n", excludeOptions)!.Field);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValueTupleMember_IsSerializedLikeReflection(bool useSourceGeneration)
    {
        YamlSerializerOptions CreateOptions(bool includeFields)
            => useSourceGeneration
                ? TestYamlSerializerContextWithValueTuple.Default.CreateOptions(options => options with { IncludeFields = includeFields })
                : new YamlSerializerOptions { IncludeFields = includeFields };

        var payload = new GeneratedValueTuplePayload { Value = (1, "x") };

        Assert.Equal("Value:\n  Item1: 1\n  Item2: x\n", YamlSerializer.Serialize(payload, CreateOptions(includeFields: false)));
        Assert.Equal("Value:\n  Item1: 1\n  Item2: x\n", YamlSerializer.Serialize(payload, CreateOptions(includeFields: true)));
        Assert.Equal((2, "y"), YamlSerializer.Deserialize<GeneratedValueTuplePayload>("Value:\n  Item1: 2\n  Item2: y\n", CreateOptions(includeFields: false))!.Value);
        Assert.Equal((2, "y"), YamlSerializer.Deserialize<GeneratedValueTuplePayload>("Value:\n  Item1: 2\n  Item2: y\n", CreateOptions(includeFields: true))!.Value);

        // The elements after the seventh one are in the tuple of the field 'Rest'
        const string LongYaml = "Long:\n  Item1: 1\n  Item2: 2\n  Item3: 3\n  Item4: 4\n  Item5: 5\n  Item6: 6\n  Item7: 7\n  Rest:\n    Item1: eight\n    Item2: 9\nSingle:\n  Item1: 1\nList:\n  - Item1: 1\n    Item2: 2\nNullable:\n  Item1: 3\n  Item2: 4\n";
        var longPayload = new GeneratedLongTuplePayload { Long = (1, 2, 3, 4, 5, 6, 7, "eight", 9), Single = new(1), List = [(1, 2)], Nullable = (3, 4) };
        var roundTrip = YamlSerializer.Deserialize<GeneratedLongTuplePayload>(LongYaml, CreateOptions(includeFields: false))!;
        Assert.Equal(LongYaml, YamlSerializer.Serialize(longPayload, CreateOptions(includeFields: false)));
        Assert.Equal(longPayload.Long, roundTrip.Long);
        Assert.Equal(longPayload.Single, roundTrip.Single);
        Assert.Equal(longPayload.List, roundTrip.List!);
        Assert.Equal(longPayload.Nullable, roundTrip.Nullable);
        Assert.Equal("Item1: 1\nItem2: 2\n", YamlSerializer.Serialize((1, 2), CreateOptions(includeFields: false)));
    }
}

#pragma warning disable CA1819 // Properties should not return arrays: the readme example uses an array
#region YamlSerializer_Product
public sealed class Product
{
    public int Id { get; set; }

    [YamlPropertyName("name")]
    public string DisplayName { get; set; } = "";

    public string[] Tags { get; set; } = [];
}
#endregion
#pragma warning restore CA1819

#region YamlSerializerContext_Declare
[YamlSerializable(typeof(Product))]
[YamlSourceGenerationOptions(
    PropertyNamingPolicy = YamlKnownNamingPolicy.KebabCaseLower,
    WriteIndented = true)]
public sealed partial class AppYamlContext : YamlSerializerContext
{
}
#endregion
