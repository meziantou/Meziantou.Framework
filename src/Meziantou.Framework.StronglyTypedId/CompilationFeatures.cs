using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.StronglyTypedId;

/// <summary>
/// The features of the language, of the target framework and of the referenced libraries that change the generated code.
/// They are the same for all the IDs of a compilation. The incremental pipeline caches this value, so it must not reference the compilation.
/// </summary>
internal sealed record CompilationFeatures
{
    public static CompilationFeatures None { get; } = new();

    /// <summary>Gets a value indicating whether the project uses C# 8 or later, which the generated code needs for its nullable annotations.</summary>
    public bool SupportNullableReferenceTypes { get; private init; }
    public bool SupportStaticInterfaces { get; private init; }
    public bool SupportGuidCreateVersion7 { get; private init; }
    public bool SupportReadOnlySpanChar { get; private init; }
    public bool SupportIStronglyTypedId { get; private init; }
    public bool SupportIStronglyTypedId_UnderlyingType { get; private init; }
    public bool SupportIStronglyTypedIdOfT { get; private init; }
    public bool SupportIParsable { get; private init; }
    public bool SupportISpanParsable { get; private init; }
    public bool SupportIUtf8SpanParsable { get; private init; }
    public bool SupportIFormattable { get; private init; }
    public bool SupportISpanFormattable { get; private init; }
    public bool SupportIUtf8SpanFormattable { get; private init; }
    public bool SupportTypeConverter { get; private init; }
    public bool SupportSystemTextJsonConverter { get; private init; }
    public bool SupportNewtonsoftJsonConverter { get; private init; }
    public bool SupportMongoDbConverter { get; private init; }
    public bool SupportYamlConverter { get; private init; }
    public bool SupportTomlConverter { get; private init; }

    /// <summary>Gets a value indicating whether <c>TomlWriter.WriteDecimalValue(decimal)</c> is public. Older versions of Meziantou.Framework.Toml do not expose it.</summary>
    public bool SupportTomlWriteDecimalValue { get; private init; }
    public bool SupportNotNullWhenAttribute { get; private init; }
    public bool SupportDisallowNullAttribute { get; private init; }

    public static CompilationFeatures Create(Compilation compilation)
    {
        var stronglyTypedIdSymbol = compilation.GetTypeByMetadataName("Meziantou.Framework.IStronglyTypedId");
        var tomlWriterSymbol = compilation.GetTypeByMetadataName("Meziantou.Framework.Toml.Serialization.TomlWriter");
        var supportUtf8 = compilation.GetBestTypeByMetadataName("System.Text.Unicode.Utf8") is not null;
        return new CompilationFeatures
        {
            SupportNullableReferenceTypes = SupportsNullableReferenceTypes(compilation),
            SupportStaticInterfaces = compilation is CSharpCompilation { LanguageVersion: >= LanguageVersion.CSharp11 },
            SupportGuidCreateVersion7 = compilation.SupportGuidCreateVersion7(),
            SupportReadOnlySpanChar = compilation.GetTypeByMetadataName("System.ReadOnlySpan`1") is not null,
            SupportIStronglyTypedId = stronglyTypedIdSymbol is not null,
            SupportIStronglyTypedId_UnderlyingType = stronglyTypedIdSymbol is not null && !stronglyTypedIdSymbol.GetMembers("UnderlyingType").IsEmpty,
            SupportIStronglyTypedIdOfT = compilation.GetTypeByMetadataName("Meziantou.Framework.IStronglyTypedId`1") is not null,
            SupportIParsable = compilation.GetTypeByMetadataName("System.IParsable`1") is not null,
            SupportISpanParsable = compilation.GetTypeByMetadataName("System.ISpanParsable`1") is not null,
            SupportIUtf8SpanParsable = supportUtf8 && compilation.GetBestTypeByMetadataName("System.IUtf8SpanParsable`1") is not null,
            SupportIFormattable = compilation.GetBestTypeByMetadataName("System.IFormattable") is not null,
            SupportISpanFormattable = compilation.GetBestTypeByMetadataName("System.ISpanFormattable") is not null,
            SupportIUtf8SpanFormattable = supportUtf8 && compilation.GetBestTypeByMetadataName("System.IUtf8SpanFormattable") is not null,
            SupportTypeConverter = compilation.GetTypeByMetadataName("System.ComponentModel.TypeConverter") is not null,
            SupportSystemTextJsonConverter = compilation.GetTypeByMetadataName("System.Text.Json.Serialization.JsonConverter`1") is not null,
            SupportNewtonsoftJsonConverter = compilation.GetTypeByMetadataName("Newtonsoft.Json.JsonConverter") is not null,
            SupportMongoDbConverter = compilation.GetTypeByMetadataName("MongoDB.Bson.Serialization.Serializers.SerializerBase`1") is not null,
            SupportYamlConverter = compilation.GetTypeByMetadataName("Meziantou.Framework.Yaml.Serialization.YamlConverter`1") is not null,
            SupportTomlConverter = tomlWriterSymbol is not null && compilation.GetTypeByMetadataName("Meziantou.Framework.Toml.Serialization.TomlConverter`1") is not null,
            SupportTomlWriteDecimalValue = tomlWriterSymbol is not null && tomlWriterSymbol.GetMembers("WriteDecimalValue").Any(static member => member is IMethodSymbol { IsStatic: false, DeclaredAccessibility: Accessibility.Public, Parameters: [{ Type.SpecialType: SpecialType.System_Decimal }] }),
            SupportNotNullWhenAttribute = compilation.GetTypeByMetadataName("System.Diagnostics.CodeAnalysis.NotNullWhenAttribute") is { } type && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly),
            SupportDisallowNullAttribute = compilation.GetBestTypeByMetadataName("System.Diagnostics.CodeAnalysis.DisallowNullAttribute") is not null,
        };
    }

    public static bool SupportsNullableReferenceTypes(Compilation compilation) => compilation is CSharpCompilation { LanguageVersion: >= LanguageVersion.CSharp8 };
}
