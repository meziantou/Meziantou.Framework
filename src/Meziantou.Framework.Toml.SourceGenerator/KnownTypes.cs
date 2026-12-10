using System.Runtime.CompilerServices;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.Toml.SourceGeneration;

/// <summary>
/// The types the generator recognizes, resolved once per compilation and compared with <see cref="SymbolEqualityComparer.Default"/>.
/// A type is null when the compilation does not define it, or defines it more than once.
/// </summary>
/// <remarks>
/// The attributes that the compiler recognizes by name, and that projects often declare themselves on older frameworks
/// (<c>SetsRequiredMembersAttribute</c>, <c>ExperimentalAttribute</c>, the nullable analysis attributes), are not listed
/// here: the generator matches them by name too, as each assembly can have its own copy.
/// </remarks>
internal sealed class KnownTypes
{
    // The contexts of a compilation share its known types
    private static readonly ConditionalWeakTable<Compilation, KnownTypes> Cache = new();

    private readonly HashSet<ITypeSymbol> _builtInTypes;

    private KnownTypes(Compilation compilation)
    {
        ListOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.List`1");
        HashSetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.HashSet`1");
        ISetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.ISet`1");
        IReadOnlySetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Generic.IReadOnlySet`1");
        DictionaryOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Generic.Dictionary`2");
        IDictionaryOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Generic.IDictionary`2");
        IReadOnlyDictionaryOfTKeyTValue = compilation.GetBestTypeByMetadataName("System.Collections.Generic.IReadOnlyDictionary`2");
        ImmutableArrayOfT = compilation.GetBestTypeByMetadataName("System.Collections.Immutable.ImmutableArray`1");
        ImmutableListOfT = compilation.GetBestTypeByMetadataName("System.Collections.Immutable.ImmutableList`1");
        ImmutableHashSetOfT = compilation.GetBestTypeByMetadataName("System.Collections.Immutable.ImmutableHashSet`1");
        Complex = compilation.GetBestTypeByMetadataName("System.Numerics.Complex");
        ComplexOfT = compilation.GetBestTypeByMetadataName("System.Numerics.Complex`1");

        TomlTable = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Nodes.TomlTable");
        TomlSerializerContext = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.TomlSerializerContext");
        TomlConverter = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.TomlConverter");
        TomlConverterOfT = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.TomlConverter`1");
        TomlConverterFactory = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.TomlConverterFactory");
        TomlStringEnumConverter = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.TomlStringEnumConverter");
        ITomlOnSerializing = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.ITomlOnSerializing");
        ITomlOnSerialized = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.ITomlOnSerialized");
        ITomlOnDeserializing = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.ITomlOnDeserializing");
        ITomlOnDeserialized = compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization.ITomlOnDeserialized");

        TomlConstructorAttribute = GetAttribute(compilation, "TomlConstructorAttribute");
        TomlConverterAttribute = GetAttribute(compilation, "TomlConverterAttribute");
        TomlDerivedTypeAttribute = GetAttribute(compilation, "TomlDerivedTypeAttribute");
        TomlDerivedTypeMappingAttribute = GetAttribute(compilation, "TomlDerivedTypeMappingAttribute");
        TomlDottedKeyHandlingAttribute = GetAttribute(compilation, "TomlDottedKeyHandlingAttribute");
        TomlExtensionDataAttribute = GetAttribute(compilation, "TomlExtensionDataAttribute");
        TomlIgnoreAttribute = GetAttribute(compilation, "TomlIgnoreAttribute");
        TomlIncludeAttribute = GetAttribute(compilation, "TomlIncludeAttribute");
        TomlInlineTableAttribute = GetAttribute(compilation, "TomlInlineTableAttribute");
        TomlMappingOrderAttribute = GetAttribute(compilation, "TomlMappingOrderAttribute");
        TomlObjectCreationHandlingAttribute = GetAttribute(compilation, "TomlObjectCreationHandlingAttribute");
        TomlPolymorphicAttribute = GetAttribute(compilation, "TomlPolymorphicAttribute");
        TomlPropertyNameAttribute = GetAttribute(compilation, "TomlPropertyNameAttribute");
        TomlPropertyOrderAttribute = GetAttribute(compilation, "TomlPropertyOrderAttribute");
        TomlRequiredAttribute = GetAttribute(compilation, "TomlRequiredAttribute");
        TomlSerializableAttribute = GetAttribute(compilation, "TomlSerializableAttribute");
        TomlSingleOrArrayAttribute = GetAttribute(compilation, "TomlSingleOrArrayAttribute");
        TomlSourceGenerationOptionsAttribute = GetAttribute(compilation, "TomlSourceGenerationOptionsAttribute");
        TomlStringStyleAttribute = GetAttribute(compilation, "TomlStringStyleAttribute");
        TomlTableArrayStyleAttribute = GetAttribute(compilation, "TomlTableArrayStyleAttribute");
        TomlUnmappedMemberHandlingAttribute = GetAttribute(compilation, "TomlUnmappedMemberHandlingAttribute");

        // The types with a built-in converter, besides the enums and the special types
        _builtInTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var metadataName in new[]
        {
            "System.DateTimeOffset",
            "System.Guid",
            "System.TimeSpan",
            "System.Uri",
            "System.Version",
            "System.Half",
            "System.Numerics.BFloat16",
            "System.Numerics.Decimal32",
            "System.Numerics.Decimal64",
            "System.Numerics.Decimal128",
            "System.Int128",
            "System.UInt128",
            "System.DateOnly",
            "System.TimeOnly",
            "Meziantou.Framework.Toml.TomlDateTime",
            "Meziantou.Framework.Toml.TomlElement",
            "Meziantou.Framework.Toml.Nodes.TomlNode",
            "Meziantou.Framework.Toml.Nodes.TomlValue",
            "Meziantou.Framework.Toml.Nodes.TomlTable",
            "Meziantou.Framework.Toml.Nodes.TomlArray",
            "Meziantou.Framework.Toml.Nodes.TomlTableArray",
        })
        {
            if (compilation.GetBestTypeByMetadataName(metadataName) is { } type)
            {
                _builtInTypes.Add(type);
            }
        }
    }

    public static KnownTypes Get(Compilation compilation) => Cache.GetValue(compilation, static compilation => new KnownTypes(compilation));

    public INamedTypeSymbol? ListOfT { get; }
    public INamedTypeSymbol? HashSetOfT { get; }
    public INamedTypeSymbol? ISetOfT { get; }
    public INamedTypeSymbol? IReadOnlySetOfT { get; }
    public INamedTypeSymbol? DictionaryOfTKeyTValue { get; }
    public INamedTypeSymbol? IDictionaryOfTKeyTValue { get; }
    public INamedTypeSymbol? IReadOnlyDictionaryOfTKeyTValue { get; }
    public INamedTypeSymbol? ImmutableArrayOfT { get; }
    public INamedTypeSymbol? ImmutableListOfT { get; }
    public INamedTypeSymbol? ImmutableHashSetOfT { get; }
    public INamedTypeSymbol? Complex { get; }
    public INamedTypeSymbol? ComplexOfT { get; }

    public INamedTypeSymbol? TomlTable { get; }
    public INamedTypeSymbol? TomlSerializerContext { get; }
    public INamedTypeSymbol? TomlConverter { get; }
    public INamedTypeSymbol? TomlConverterOfT { get; }
    public INamedTypeSymbol? TomlConverterFactory { get; }
    public INamedTypeSymbol? TomlStringEnumConverter { get; }
    public INamedTypeSymbol? ITomlOnSerializing { get; }
    public INamedTypeSymbol? ITomlOnSerialized { get; }
    public INamedTypeSymbol? ITomlOnDeserializing { get; }
    public INamedTypeSymbol? ITomlOnDeserialized { get; }

    public INamedTypeSymbol? TomlConstructorAttribute { get; }
    public INamedTypeSymbol? TomlConverterAttribute { get; }
    public INamedTypeSymbol? TomlDerivedTypeAttribute { get; }
    public INamedTypeSymbol? TomlDerivedTypeMappingAttribute { get; }
    public INamedTypeSymbol? TomlDottedKeyHandlingAttribute { get; }
    public INamedTypeSymbol? TomlExtensionDataAttribute { get; }
    public INamedTypeSymbol? TomlIgnoreAttribute { get; }
    public INamedTypeSymbol? TomlIncludeAttribute { get; }
    public INamedTypeSymbol? TomlInlineTableAttribute { get; }
    public INamedTypeSymbol? TomlMappingOrderAttribute { get; }
    public INamedTypeSymbol? TomlObjectCreationHandlingAttribute { get; }
    public INamedTypeSymbol? TomlPolymorphicAttribute { get; }
    public INamedTypeSymbol? TomlPropertyNameAttribute { get; }
    public INamedTypeSymbol? TomlPropertyOrderAttribute { get; }
    public INamedTypeSymbol? TomlRequiredAttribute { get; }
    public INamedTypeSymbol? TomlSerializableAttribute { get; }
    public INamedTypeSymbol? TomlSingleOrArrayAttribute { get; }
    public INamedTypeSymbol? TomlSourceGenerationOptionsAttribute { get; }
    public INamedTypeSymbol? TomlStringStyleAttribute { get; }
    public INamedTypeSymbol? TomlTableArrayStyleAttribute { get; }
    public INamedTypeSymbol? TomlUnmappedMemberHandlingAttribute { get; }

    /// <summary>The type is a constructed (or the definition of the) generic type <paramref name="definition"/>.</summary>
    public static bool IsConstructedFrom(INamedTypeSymbol type, INamedTypeSymbol? definition)
        => definition is not null && type.IsGenericType && SymbolEqualityComparer.Default.Equals(type.ConstructedFrom, definition);

    /// <summary>The type is a constructed (or the definition of the) generic type whose definition is <paramref name="specialType"/>.</summary>
    public static bool IsConstructedFrom(INamedTypeSymbol type, SpecialType specialType)
        => type.IsGenericType && type.ConstructedFrom.SpecialType == specialType;

    public static bool IsType(ITypeSymbol? type, INamedTypeSymbol? knownType)
        => knownType is not null && SymbolEqualityComparer.Default.Equals(type, knownType);

    public bool IsBuiltInType(ITypeSymbol type) => _builtInTypes.Contains(type);

    private static INamedTypeSymbol? GetAttribute(Compilation compilation, string name)
        => compilation.GetBestTypeByMetadataName("Meziantou.Framework.Toml.Serialization." + name);
}
