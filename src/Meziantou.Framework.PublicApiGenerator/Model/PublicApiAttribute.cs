using System.Collections.Immutable;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>A custom attribute applied to an assembly, a symbol, a parameter, a return value or a generic parameter.</summary>
/// <remarks>
/// All the custom attributes found in metadata are exposed, including the ones that the C# formatter does not display
/// (e.g. <c>NullableAttribute</c>, <c>EditorBrowsableAttribute</c> or <c>CompilerGeneratedAttribute</c>).
/// Pseudo-attributes, such as <c>SerializableAttribute</c> or <c>InAttribute</c>, are stored as metadata flags and are not exposed.
/// The members named by <c>MemberNotNullAttribute</c> and <c>MemberNotNullWhenAttribute</c> that are not visible from outside the assembly are removed,
/// and the attribute is not exposed when it names only such members.
/// </remarks>
public sealed class PublicApiAttribute
{
    internal PublicApiAttribute(
        PublicApiNamedTypeReference attributeType,
        ImmutableArray<PublicApiAttributeArgument> constructorArguments,
        ImmutableArray<PublicApiAttributeNamedArgument> namedArguments,
        bool areArgumentsDecoded)
    {
        AttributeType = attributeType;
        ConstructorArguments = constructorArguments;
        NamedArguments = namedArguments;
        AreArgumentsDecoded = areArgumentsDecoded;
    }

    public PublicApiNamedTypeReference AttributeType { get; }

    public ImmutableArray<PublicApiAttributeArgument> ConstructorArguments { get; }

    public ImmutableArray<PublicApiAttributeNamedArgument> NamedArguments { get; }

    /// <summary>
    /// Gets a value indicating whether the arguments could be decoded. Decoding requires the underlying type of the enums used as argument.
    /// The assemblies that declare them are looked up next to the assembly, then in the assemblies of the runtime. When an enum cannot be found, the underlying type is the one that matches the size of the arguments.
    /// When decoding fails, <see cref="ConstructorArguments"/> and <see cref="NamedArguments"/> are empty.
    /// </summary>
    public bool AreArgumentsDecoded { get; }

    public override string ToString() => AttributeType.FullName;
}
