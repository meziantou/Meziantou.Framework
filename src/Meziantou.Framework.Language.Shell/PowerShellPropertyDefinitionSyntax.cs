using System.Collections.Immutable;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a property of a class, <c>[string]$Name = 'default'</c>.</summary>
/// <remarks>
/// <see cref="Modifiers"/> keeps in source order what precedes the name: the <see cref="PowerShellMemberModifierSyntax"/>
/// keywords, the attributes, and the type.
/// </remarks>
public sealed partial class PowerShellPropertyDefinitionSyntax
{
    /// <summary>The property name, without its <c>$</c>.</summary>
    public string Name => (Variable as PowerShellVariableExpressionSyntax)?.Name ?? "";

    /// <summary>Returns <see langword="true"/> for a <c>static</c> property.</summary>
    public bool IsStatic => PowerShellMemberModifierSyntax.Contains(Modifiers, "static");

    /// <summary>Returns <see langword="true"/> for a <c>hidden</c> property.</summary>
    public bool IsHidden => PowerShellMemberModifierSyntax.Contains(Modifiers, "hidden");

    /// <summary>The attributes of the property, without its type.</summary>
    public ImmutableArray<PowerShellAttributeSyntax> Attributes => [.. Modifiers.OfType<PowerShellAttributeSyntax>()];

    /// <summary>The type of the property, or <see langword="null"/> when it has none.</summary>
    public PowerShellTypeLiteralSyntax? Type => Modifiers.OfType<PowerShellTypeLiteralSyntax>().FirstOrDefault();
}
