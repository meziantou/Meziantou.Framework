using System.Runtime.CompilerServices;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.Yaml.SourceGeneration;

/// <summary>
/// The types the generator recognizes, resolved once per compilation and compared with <see cref="SymbolEqualityComparer.Default"/>.
/// A type is null when the compilation does not define it, or defines it more than once.
/// </summary>
/// <remarks>
/// The types that the compiler recognizes by name, and that projects often declare themselves on older frameworks
/// (<c>SetsRequiredMembersAttribute</c>, <c>IsExternalInit</c>, <c>UnionAttribute</c>), are not listed here: the generator
/// matches them by name too, with <see cref="HasFullName"/>, as each assembly can have its own copy.
/// </remarks>
internal sealed class KnownTypes
{
    // The contexts of a compilation share its known types
    private static readonly ConditionalWeakTable<Compilation, KnownTypes> Cache = new();

    private readonly HashSet<ITypeSymbol> _knownScalarTypes;

    private KnownTypes(Compilation compilation)
    {
        ListOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.List`1");
        HashSetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.HashSet`1");
        ISetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.ISet`1");
        IReadOnlySetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.IReadOnlySet`1");
        QueueOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.Queue`1");
        StackOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.Stack`1");
        ConcurrentQueueOfT = compilation.GetBestTypeByMetadataName("System.Collections.Concurrent.ConcurrentQueue`1");
        ConcurrentStackOfT = compilation.GetBestTypeByMetadataName("System.Collections.Concurrent.ConcurrentStack`1");
        ConcurrentBagOfT = compilation.GetBestTypeByMetadataName("System.Collections.Concurrent.ConcurrentBag`1");
        FrozenSetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Frozen.FrozenSet`1");
        ArraySegmentOfT = compilation.GetBestTypeByMetadataName("System.ArraySegment`1");
        ImmutableArrayOfT = compilation.GetBestTypeByMetadataName("System.Collections.Immutable.ImmutableArray`1");
        ImmutableListOfT = compilation.GetBestTypeByMetadataName("System.Collections.Immutable.ImmutableList`1");
        ImmutableHashSetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Immutable.ImmutableHashSet`1");
        CollectionOfT = compilation.GetBestTypeByMetadataName("System.Collections.ObjectModel.Collection`1");
        IAsyncEnumerableOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.IAsyncEnumerable`1");
        IDictionary = compilation.GetBestTypeByMetadataName("System.Collections.IDictionary");
        DictionaryOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Generic.Dictionary`2");
        IDictionaryOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Generic.IDictionary`2");
        IReadOnlyDictionaryOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Generic.IReadOnlyDictionary`2");
        OrderedDictionaryOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Generic.OrderedDictionary`2");
        FrozenDictionaryOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Frozen.FrozenDictionary`2");
        KeyValuePairOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Generic.KeyValuePair`2");

        MemberInfo = compilation.GetBestTypeByMetadataName("System.Reflection.MemberInfo");
        AttributeUsageAttribute = compilation.GetBestTypeByMetadataName("System.AttributeUsageAttribute");

        DateTimeOffset = compilation.GetBestTypeByMetadataName("System.DateTimeOffset");
        Guid = compilation.GetBestTypeByMetadataName("System.Guid");
        TimeSpan = compilation.GetBestTypeByMetadataName("System.TimeSpan");
        DateOnly = compilation.GetBestTypeByMetadataName("System.DateOnly");
        TimeOnly = compilation.GetBestTypeByMetadataName("System.TimeOnly");
        Half = compilation.GetBestTypeByMetadataName("System.Half");
        Int128 = compilation.GetBestTypeByMetadataName("System.Int128");
        UInt128 = compilation.GetBestTypeByMetadataName("System.UInt128");
        Uri = compilation.GetBestTypeByMetadataName("System.Uri");
        Version = compilation.GetBestTypeByMetadataName("System.Version");
        CultureInfo = compilation.GetBestTypeByMetadataName("System.Globalization.CultureInfo");
        Rune = compilation.GetBestTypeByMetadataName("System.Text.Rune");
        BigInteger = compilation.GetBestTypeByMetadataName("System.Numerics.BigInteger");
        BFloat16 = compilation.GetBestTypeByMetadataName("System.Numerics.BFloat16");
        Decimal32 = compilation.GetBestTypeByMetadataName("System.Numerics.Decimal32");
        Decimal64 = compilation.GetBestTypeByMetadataName("System.Numerics.Decimal64");
        Decimal128 = compilation.GetBestTypeByMetadataName("System.Numerics.Decimal128");
        Complex = compilation.GetBestTypeByMetadataName("System.Numerics.Complex");
        ComplexOfT = compilation.GetBestTypeByMetadataName("System.Numerics.Complex`1");

        YamlNode = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Yaml.Nodes.YamlNode");
        YamlContainer = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Yaml.Nodes.YamlContainer");
        YamlMapping = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Yaml.Nodes.YamlMapping");
        YamlSequence = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Yaml.Nodes.YamlSequence");
        YamlValue = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Yaml.Nodes.YamlValue");

        YamlSerializerContext = GetSerializationType(compilation, "YamlSerializerContext");
        YamlConverter = GetSerializationType(compilation, "YamlConverter");
        YamlConverterOfT = GetSerializationType(compilation, "YamlConverter`1");
        IYamlOnSerializing = GetSerializationType(compilation, "IYamlOnSerializing");
        IYamlOnSerialized = GetSerializationType(compilation, "IYamlOnSerialized");
        IYamlOnDeserializing = GetSerializationType(compilation, "IYamlOnDeserializing");
        IYamlOnDeserialized = GetSerializationType(compilation, "IYamlOnDeserialized");

        YamlBlockSequenceItemStyleAttribute = GetSerializationType(compilation, "YamlBlockSequenceItemStyleAttribute");
        YamlConstructorAttribute = GetSerializationType(compilation, "YamlConstructorAttribute");
        YamlConverterAttribute = GetSerializationType(compilation, "YamlConverterAttribute");
        YamlDerivedTypeAttribute = GetSerializationType(compilation, "YamlDerivedTypeAttribute");
        YamlDerivedTypeMappingAttribute = GetSerializationType(compilation, "YamlDerivedTypeMappingAttribute");
        Range = compilation.GetBestTypeByMetadataName("System.Range");
        Index = compilation.GetBestTypeByMetadataName("System.Index");
        YamlEnumMemberNameAttribute = GetSerializationType(compilation, "YamlEnumMemberNameAttribute");
        YamlExtensionDataAttribute = GetSerializationType(compilation, "YamlExtensionDataAttribute");
        YamlIgnoreAttribute = GetSerializationType(compilation, "YamlIgnoreAttribute");
        YamlIncludeAttribute = GetSerializationType(compilation, "YamlIncludeAttribute");
        YamlNamingPolicyAttribute = GetSerializationType(compilation, "YamlNamingPolicyAttribute");
        YamlNumberHandlingAttribute = GetSerializationType(compilation, "YamlNumberHandlingAttribute");
        YamlObjectCreationHandlingAttribute = GetSerializationType(compilation, "YamlObjectCreationHandlingAttribute");
        YamlPolymorphicAttribute = GetSerializationType(compilation, "YamlPolymorphicAttribute");
        YamlPropertyNameAttribute = GetSerializationType(compilation, "YamlPropertyNameAttribute");
        YamlPropertyOrderAttribute = GetSerializationType(compilation, "YamlPropertyOrderAttribute");
        YamlRequiredAttribute = GetSerializationType(compilation, "YamlRequiredAttribute");
        YamlSerializableAttribute = GetSerializationType(compilation, "YamlSerializableAttribute");
        YamlSourceGenerationOptionsAttribute = GetSerializationType(compilation, "YamlSourceGenerationOptionsAttribute");
        YamlStringStyleAttribute = GetSerializationType(compilation, "YamlStringStyleAttribute");
        YamlUnmappedMemberHandlingAttribute = GetSerializationType(compilation, "YamlUnmappedMemberHandlingAttribute");

        // The scalars with a built-in converter that have no special type, besides the enums
        _knownScalarTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var type in new[] { DateTimeOffset, Guid, TimeSpan, DateOnly, TimeOnly, Half, Int128, UInt128, Uri, Version, CultureInfo, Rune, BigInteger, BFloat16, Decimal32, Decimal64, Decimal128 })
        {
            if (type is not null)
            {
                _knownScalarTypes.Add(type);
            }
        }
    }

    public static KnownTypes Get(Compilation compilation) => Cache.GetValue(compilation, static compilation => new KnownTypes(compilation));

    public INamedTypeSymbol? ListOfT { get; }
    public INamedTypeSymbol? HashSetOfT { get; }
    public INamedTypeSymbol? ISetOfT { get; }
    public INamedTypeSymbol? IReadOnlySetOfT { get; }
    public INamedTypeSymbol? QueueOfT { get; }
    public INamedTypeSymbol? StackOfT { get; }
    public INamedTypeSymbol? ConcurrentQueueOfT { get; }
    public INamedTypeSymbol? ConcurrentStackOfT { get; }
    public INamedTypeSymbol? ConcurrentBagOfT { get; }
    public INamedTypeSymbol? FrozenSetOfT { get; }
    public INamedTypeSymbol? ArraySegmentOfT { get; }
    public INamedTypeSymbol? ImmutableArrayOfT { get; }
    public INamedTypeSymbol? ImmutableListOfT { get; }
    public INamedTypeSymbol? ImmutableHashSetOfT { get; }
    public INamedTypeSymbol? CollectionOfT { get; }
    public INamedTypeSymbol? IAsyncEnumerableOfT { get; }
    public INamedTypeSymbol? IDictionary { get; }
    public INamedTypeSymbol? DictionaryOfTKeyTValue { get; }
    public INamedTypeSymbol? IDictionaryOfTKeyTValue { get; }
    public INamedTypeSymbol? IReadOnlyDictionaryOfTKeyTValue { get; }
    public INamedTypeSymbol? OrderedDictionaryOfTKeyTValue { get; }
    public INamedTypeSymbol? FrozenDictionaryOfTKeyTValue { get; }
    public INamedTypeSymbol? KeyValuePairOfTKeyTValue { get; }

    public INamedTypeSymbol? MemberInfo { get; }
    public INamedTypeSymbol? AttributeUsageAttribute { get; }

    public INamedTypeSymbol? DateTimeOffset { get; }
    public INamedTypeSymbol? Guid { get; }
    public INamedTypeSymbol? TimeSpan { get; }
    public INamedTypeSymbol? DateOnly { get; }
    public INamedTypeSymbol? TimeOnly { get; }
    public INamedTypeSymbol? Half { get; }
    public INamedTypeSymbol? Int128 { get; }
    public INamedTypeSymbol? UInt128 { get; }
    public INamedTypeSymbol? Uri { get; }
    public INamedTypeSymbol? Version { get; }
    public INamedTypeSymbol? CultureInfo { get; }
    public INamedTypeSymbol? Rune { get; }
    public INamedTypeSymbol? BigInteger { get; }
    public INamedTypeSymbol? BFloat16 { get; }
    public INamedTypeSymbol? Decimal32 { get; }
    public INamedTypeSymbol? Decimal64 { get; }
    public INamedTypeSymbol? Decimal128 { get; }
    public INamedTypeSymbol? Complex { get; }
    public INamedTypeSymbol? ComplexOfT { get; }

    public INamedTypeSymbol? YamlNode { get; }
    public INamedTypeSymbol? YamlContainer { get; }
    public INamedTypeSymbol? YamlMapping { get; }
    public INamedTypeSymbol? YamlSequence { get; }
    public INamedTypeSymbol? YamlValue { get; }

    public INamedTypeSymbol? YamlSerializerContext { get; }
    public INamedTypeSymbol? YamlConverter { get; }
    public INamedTypeSymbol? YamlConverterOfT { get; }
    public INamedTypeSymbol? IYamlOnSerializing { get; }
    public INamedTypeSymbol? IYamlOnSerialized { get; }
    public INamedTypeSymbol? IYamlOnDeserializing { get; }
    public INamedTypeSymbol? IYamlOnDeserialized { get; }

    public INamedTypeSymbol? YamlBlockSequenceItemStyleAttribute { get; }
    public INamedTypeSymbol? YamlConstructorAttribute { get; }
    public INamedTypeSymbol? YamlConverterAttribute { get; }
    public INamedTypeSymbol? YamlDerivedTypeAttribute { get; }
    public INamedTypeSymbol? YamlDerivedTypeMappingAttribute { get; }
    public INamedTypeSymbol? Range { get; }

    public INamedTypeSymbol? Index { get; }

    public INamedTypeSymbol? YamlEnumMemberNameAttribute { get; }
    public INamedTypeSymbol? YamlExtensionDataAttribute { get; }
    public INamedTypeSymbol? YamlIgnoreAttribute { get; }
    public INamedTypeSymbol? YamlIncludeAttribute { get; }
    public INamedTypeSymbol? YamlNamingPolicyAttribute { get; }
    public INamedTypeSymbol? YamlNumberHandlingAttribute { get; }
    public INamedTypeSymbol? YamlObjectCreationHandlingAttribute { get; }
    public INamedTypeSymbol? YamlPolymorphicAttribute { get; }
    public INamedTypeSymbol? YamlPropertyNameAttribute { get; }
    public INamedTypeSymbol? YamlPropertyOrderAttribute { get; }
    public INamedTypeSymbol? YamlRequiredAttribute { get; }
    public INamedTypeSymbol? YamlSerializableAttribute { get; }
    public INamedTypeSymbol? YamlSourceGenerationOptionsAttribute { get; }
    public INamedTypeSymbol? YamlStringStyleAttribute { get; }
    public INamedTypeSymbol? YamlUnmappedMemberHandlingAttribute { get; }

    /// <summary>
    /// The type is one of the scalars with a built-in converter that have no <see cref="SpecialType"/>, such as
    /// <c>Guid</c>, <c>Uri</c> or <c>BigInteger</c>.
    /// </summary>
    public bool IsKnownScalarType(ITypeSymbol type) => _knownScalarTypes.Contains(type);

    /// <summary>The type is a constructed (or the definition of the) generic type <paramref name="definition"/>.</summary>
    public static bool IsConstructedFrom(INamedTypeSymbol type, INamedTypeSymbol? definition)
        => definition is not null && type.IsGenericType && SymbolEqualityComparer.Default.Equals(type.ConstructedFrom, definition);

    /// <summary>The type is a constructed (or the definition of the) generic type whose definition is <paramref name="specialType"/>.</summary>
    public static bool IsConstructedFrom(INamedTypeSymbol type, SpecialType specialType)
        => type.IsGenericType && type.ConstructedFrom.SpecialType == specialType;

    public static bool IsType(ITypeSymbol? type, INamedTypeSymbol? knownType)
        => knownType is not null && SymbolEqualityComparer.Default.Equals(type, knownType);

    /// <summary>The attribute class of <paramref name="attribute"/> is <paramref name="attributeType"/>.</summary>
    public static bool IsAttribute(AttributeData attribute, INamedTypeSymbol? attributeType)
        => attributeType is not null && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType);

    /// <summary>
    /// The type is the non-nested type <c><paramref name="namespaceName"/>.<paramref name="name"/></c>, whatever assembly declares it.
    /// This compares the names without creating a string.
    /// </summary>
    public static bool HasFullName(ITypeSymbol? type, string namespaceName, string name)
    {
        if (type is not INamedTypeSymbol { ContainingType: null } namedType || !string.Equals(namedType.MetadataName, name, StringComparison.Ordinal))
            return false;

        // Compare the segments of the namespace from the last one
        var end = namespaceName.Length;
        for (var current = namedType.ContainingNamespace; current is not null && !current.IsGlobalNamespace; current = current.ContainingNamespace)
        {
            var segment = current.Name;
            var start = end - segment.Length;
            if (start < 0 || string.CompareOrdinal(namespaceName, start, segment, 0, segment.Length) != 0)
                return false;

            if (start == 0)
                return current.ContainingNamespace is null || current.ContainingNamespace.IsGlobalNamespace;

            if (namespaceName[start - 1] != '.')
                return false;

            end = start - 1;
        }

        return false;
    }

    private static INamedTypeSymbol? GetSerializationType(Compilation compilation, string name)
        => compilation.GetBestTypeByMetadataName("Meziantou.Framework.Yaml.Serialization." + name);
}
