namespace Meziantou.Framework.Language.Css;

/// <summary>Represents a feature compared to one or two values, such as <c>(width &gt;= 600px)</c> or <c>(400px &lt;= width &lt; 800px)</c>.</summary>
/// <remarks>
/// <see cref="Left"/> and <see cref="Middle"/> are the two sides of the first comparison, whichever of them is the
/// name. With a second comparison, <see cref="Middle"/> is the name and <see cref="Right"/> is the other value. In a
/// <c>style()</c> query, such as <c>style(--gap &gt; 10px)</c>, every side can be any value or the name of a custom property,
/// and the parentheses are missing when the range is the whole argument.
/// </remarks>
public sealed partial class CssRangeFeatureSyntax
{
    /// <summary>Gets the name of the feature, with its escapes resolved.</summary>
    /// <remarks>In a <c>style()</c> query, this is the first custom property the range names.</remarks>
    public string Name
    {
        get
        {
            var left = GetIdentifier(Left);
            var middle = GetIdentifier(Middle);
            return GetCustomProperty(left) ?? GetCustomProperty(middle) ?? GetCustomProperty(GetIdentifier(Right)) ?? (RightComparison is null ? left : null) ?? middle ?? "";

            static string? GetIdentifier(CssFeatureValueSyntax? side) => side?.Values is [CssTokenValueSyntax { Token: var token }] && token.IsKind(SyntaxKind.IdentToken) ? token.ValueText : null;
            static string? GetCustomProperty(string? name) => name is not null && SyntaxFacts.IsCustomPropertyName(name) ? name : null;
        }
    }
}
