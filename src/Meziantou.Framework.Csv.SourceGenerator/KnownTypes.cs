using System;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.Csv.SourceGeneration;

/// <summary>
/// The types the generator recognizes, resolved once per compilation and compared with <see cref="SymbolEqualityComparer.Default"/>.
/// An attribute is null when the compilation does not define it, or defines it more than once.
/// </summary>
/// <remarks>
/// The attributes that the compiler recognizes by name, and that projects often declare themselves on older frameworks
/// (<c>SetsRequiredMembersAttribute</c>, <c>ExperimentalAttribute</c>, <c>ObsoleteAttribute</c>), are not listed here:
/// the generator matches them by name, as each assembly can have its own copy.
/// </remarks>
internal sealed class KnownTypes
{
    private const string SerializationNamespace = "Meziantou.Framework.Csv.Serialization";

    // The contexts of a compilation share its known types
    private static readonly ConditionalWeakTable<Compilation, KnownTypes> Cache = new();

    private KnownTypes(Compilation compilation)
    {
        // These types were resolved with GetTypeByMetadataName before the attributes moved here: keep it, so that the generator keeps recognizing the same types
        CsvSerializerContext = compilation.GetTypeByMetadataName(SerializationNamespace + ".CsvSerializerContext");
        CsvConverter = compilation.GetTypeByMetadataName(SerializationNamespace + ".CsvConverter");
        CsvConverterOfT = compilation.GetTypeByMetadataName(SerializationNamespace + ".CsvConverter`1");
        CsvConverterFactory = compilation.GetTypeByMetadataName(SerializationNamespace + ".CsvConverterFactory");
        ISpanParsableOfT = compilation.GetTypeByMetadataName("System.ISpanParsable`1");
        ISpanFormattable = compilation.GetTypeByMetadataName("System.ISpanFormattable");
        IUtf8SpanParsableOfT = compilation.GetTypeByMetadataName("System.IUtf8SpanParsable`1");
        IUtf8SpanFormattable = compilation.GetTypeByMetadataName("System.IUtf8SpanFormattable");

        CsvColumnIndexAttribute = GetAttribute(compilation, "CsvColumnIndexAttribute");
        CsvConstructorAttribute = GetAttribute(compilation, "CsvConstructorAttribute");
        CsvConverterAttribute = GetAttribute(compilation, "CsvConverterAttribute");
        CsvFormatAttribute = GetAttribute(compilation, "CsvFormatAttribute");
        CsvIgnoreAttribute = GetAttribute(compilation, "CsvIgnoreAttribute");
        CsvIncludeAttribute = GetAttribute(compilation, "CsvIncludeAttribute");
        CsvPropertyNameAttribute = GetAttribute(compilation, "CsvPropertyNameAttribute");
        CsvPropertyOrderAttribute = GetAttribute(compilation, "CsvPropertyOrderAttribute");
        CsvRequiredAttribute = GetAttribute(compilation, "CsvRequiredAttribute");
        CsvSerializableAttribute = GetAttribute(compilation, "CsvSerializableAttribute");
        CsvSourceGenerationOptionsAttribute = GetAttribute(compilation, "CsvSourceGenerationOptionsAttribute");
    }

    public static KnownTypes Get(Compilation compilation) => Cache.GetValue(compilation, static compilation => new KnownTypes(compilation));

    public INamedTypeSymbol? CsvSerializerContext { get; }
    public INamedTypeSymbol? CsvConverter { get; }
    public INamedTypeSymbol? CsvConverterOfT { get; }
    public INamedTypeSymbol? CsvConverterFactory { get; }
    public INamedTypeSymbol? ISpanParsableOfT { get; }
    public INamedTypeSymbol? ISpanFormattable { get; }
    public INamedTypeSymbol? IUtf8SpanParsableOfT { get; }
    public INamedTypeSymbol? IUtf8SpanFormattable { get; }

    public INamedTypeSymbol? CsvColumnIndexAttribute { get; }
    public INamedTypeSymbol? CsvConstructorAttribute { get; }
    public INamedTypeSymbol? CsvConverterAttribute { get; }
    public INamedTypeSymbol? CsvFormatAttribute { get; }
    public INamedTypeSymbol? CsvIgnoreAttribute { get; }
    public INamedTypeSymbol? CsvIncludeAttribute { get; }
    public INamedTypeSymbol? CsvPropertyNameAttribute { get; }
    public INamedTypeSymbol? CsvPropertyOrderAttribute { get; }
    public INamedTypeSymbol? CsvRequiredAttribute { get; }
    public INamedTypeSymbol? CsvSerializableAttribute { get; }
    public INamedTypeSymbol? CsvSourceGenerationOptionsAttribute { get; }

    public static bool IsType(ITypeSymbol? type, INamedTypeSymbol? knownType)
        => knownType is not null && SymbolEqualityComparer.Default.Equals(type, knownType);

    /// <summary>
    /// The type is the non-generic top-level type <paramref name="namespaceName"/>.<paramref name="name"/>, of any assembly.
    /// Compares the names without building the display string of the type.
    /// </summary>
    public static bool IsTopLevelType(INamedTypeSymbol? type, string namespaceName, string name)
    {
        if (type is null || type.ContainingType is not null || type.Arity != 0 || !string.Equals(type.Name, name, StringComparison.Ordinal))
            return false;

        // Match the namespaces from the innermost one: end is the length of the part of namespaceName that is not matched yet
        var end = namespaceName.Length;
        var current = type.ContainingNamespace;
        for (; current is { IsGlobalNamespace: false }; current = current.ContainingNamespace)
        {
            var part = current.Name;
            var start = end - part.Length;
            if (start < 0 || string.CompareOrdinal(namespaceName, start, part, 0, part.Length) != 0)
                return false;

            if (start > 0 && namespaceName[start - 1] != '.')
                return false;

            end = start - 1;
        }

        return current is not null && end == -1;
    }

    private static INamedTypeSymbol? GetAttribute(Compilation compilation, string name)
        => compilation.GetBestTypeByMetadataName(SerializationNamespace + "." + name);
}
