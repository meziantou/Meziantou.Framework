namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a value of an <c>enum</c>, <c>Red</c> or <c>Red = 1</c>.</summary>
public sealed partial class PowerShellEnumMemberSyntax
{
    /// <summary>The name of the value.</summary>
    public string Name => NameToken.ValueText;
}
