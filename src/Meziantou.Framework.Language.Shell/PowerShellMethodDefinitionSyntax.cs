using System.Collections.Immutable;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a method or a constructor of a class.</summary>
/// <remarks>
/// <see cref="Modifiers"/> keeps in source order what precedes the name: the <see cref="PowerShellMemberModifierSyntax"/>
/// keywords, the attributes, and the return type.
/// </remarks>
public sealed partial class PowerShellMethodDefinitionSyntax
{
    /// <summary>The method name. A constructor has the name of its class.</summary>
    public string Name => NameToken.ValueText;

    /// <summary>Returns <see langword="true"/> for a <c>static</c> method.</summary>
    public bool IsStatic => PowerShellMemberModifierSyntax.Contains(Modifiers, "static");

    /// <summary>Returns <see langword="true"/> for a <c>hidden</c> method.</summary>
    public bool IsHidden => PowerShellMemberModifierSyntax.Contains(Modifiers, "hidden");

    /// <summary>The attributes of the method, without its return type.</summary>
    public ImmutableArray<PowerShellAttributeSyntax> Attributes => [.. Modifiers.OfType<PowerShellAttributeSyntax>()];

    /// <summary>The return type, as in <c>[int] GetCount()</c>, or <see langword="null"/> when the method has none.</summary>
    public PowerShellTypeLiteralSyntax? ReturnType => Modifiers.OfType<PowerShellTypeLiteralSyntax>().FirstOrDefault();
}
