using System.Runtime.CompilerServices;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.FastEnumGenerator;

/// <summary>
/// The attributes that give the metadata name of an enum member, resolved once per compilation and compared with
/// <see cref="SymbolEqualityComparer.Default"/>. A type is null when the compilation does not define it, or defines it
/// more than once.
/// </summary>
internal sealed class KnownTypes
{
    // The enums of a compilation share its known types
    private static readonly ConditionalWeakTable<Compilation, KnownTypes> Cache = new();

    private KnownTypes(Compilation compilation)
    {
        DisplayAttribute = compilation.GetBestTypeByMetadataName("System.ComponentModel.DataAnnotations.DisplayAttribute");
        DisplayNameAttribute = compilation.GetBestTypeByMetadataName("System.ComponentModel.DisplayNameAttribute");
        EnumMemberAttribute = compilation.GetBestTypeByMetadataName("System.Runtime.Serialization.EnumMemberAttribute");
    }

    public INamedTypeSymbol? DisplayAttribute { get; }

    public INamedTypeSymbol? DisplayNameAttribute { get; }

    public INamedTypeSymbol? EnumMemberAttribute { get; }

    public static KnownTypes Get(Compilation compilation)
    {
        return Cache.GetValue(compilation, static compilation => new KnownTypes(compilation));
    }

    public static bool IsType(INamedTypeSymbol? type, INamedTypeSymbol? knownType)
    {
        return knownType is not null && SymbolEqualityComparer.Default.Equals(type, knownType);
    }
}
