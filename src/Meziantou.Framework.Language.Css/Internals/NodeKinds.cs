using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Css.Internals;

/// <summary>Computes the kind of the nodes whose class serves several kinds from the tokens that tell them apart.</summary>
/// <remarks>An edited node goes through here, so that replacing <c>&gt;</c> with <c>+</c> gives the node the parser would have built.</remarks>
internal static class NodeKinds
{
    /// <summary>Gets the kind of a node of kind <paramref name="kind"/> once its parts are <paramref name="slots"/>.</summary>
    /// <returns>The kind the tokens determine, or <paramref name="kind"/> when they do not determine it.</returns>
    public static SyntaxKind GetKind(SyntaxKind kind, params ReadOnlySpan<GreenNode?> slots) => kind switch
    {
        SyntaxKind.ParenthesizedBlock or SyntaxKind.BracketedBlock or SyntaxKind.BracedBlock
            => GetSimpleBlockKind(GetTokenKind(slots[0])) ?? kind,

        SyntaxKind.ChildCombinator or SyntaxKind.NextSiblingCombinator or SyntaxKind.SubsequentSiblingCombinator or SyntaxKind.ColumnCombinator
            => GetCombinatorKind(GetTokenKind(slots[0])) ?? kind,

        SyntaxKind.PseudoClassSelector or SyntaxKind.PseudoElementSelector
            => slots[1] is not null || SyntaxFacts.IsLegacyPseudoElement(GetName(slots[2])) ? SyntaxKind.PseudoElementSelector : SyntaxKind.PseudoClassSelector,

        SyntaxKind.FunctionalPseudoClassSelector or SyntaxKind.FunctionalPseudoElementSelector
            => slots[1] is not null ? SyntaxKind.FunctionalPseudoElementSelector : SyntaxKind.FunctionalPseudoClassSelector,

        SyntaxKind.LessThanComparison or SyntaxKind.LessThanOrEqualComparison or SyntaxKind.GreaterThanComparison or SyntaxKind.GreaterThanOrEqualComparison or SyntaxKind.EqualComparison
            => GetComparisonKind(GetTokenKind(slots[0]), hasEquals: slots[1] is not null) ?? kind,

        SyntaxKind.AndCondition or SyntaxKind.OrCondition
            => GetConditionChainKind(GetName(GreenNodeList.ElementAt(slots[0], 1))) ?? kind,

        SyntaxKind.SelectorFunction or SyntaxKind.FontTechFunction or SyntaxKind.FontFormatFunction or SyntaxKind.AtRuleFunction or SyntaxKind.StyleQuery or SyntaxKind.ScrollStateQuery
            => GetConditionFunctionKind(GetName(slots[0])) ?? kind,

        // A margin rule and a feature block are only rules inside the rule they belong to, so nothing but the rule being
        // edited tells that it is one.
        SyntaxKind.PageMarginRule when SyntaxFacts.IsPageMarginRuleName(GetName(slots[0])) => kind,
        SyntaxKind.FontFeatureValueBlockRule when SyntaxFacts.IsFontFeatureValueBlockName(GetName(slots[0])) => kind,
        _ when SyntaxFacts.IsAtRule(kind) => SyntaxFacts.GetAtRuleKind(GetName(slots[0])),

        // What a qualified rule is depends on the block it is in.
        _ => kind,
    };

    public static SyntaxKind? GetSimpleBlockKind(SyntaxKind open) => open switch
    {
        SyntaxKind.OpenParenToken => SyntaxKind.ParenthesizedBlock,
        SyntaxKind.OpenBracketToken => SyntaxKind.BracketedBlock,
        SyntaxKind.OpenBraceToken => SyntaxKind.BracedBlock,
        _ => null,
    };

    public static SyntaxKind? GetConditionFunctionKind(string name) => CssIdentifier.ToAsciiLowerCase(name) switch
    {
        "selector" => SyntaxKind.SelectorFunction,
        "font-tech" => SyntaxKind.FontTechFunction,
        "font-format" => SyntaxKind.FontFormatFunction,
        "at-rule" => SyntaxKind.AtRuleFunction,
        "style" => SyntaxKind.StyleQuery,
        "scroll-state" => SyntaxKind.ScrollStateQuery,
        _ => null,
    };

    public static SyntaxKind? GetComparisonKind(SyntaxKind operatorKind, bool hasEquals) => (operatorKind, hasEquals) switch
    {
        (SyntaxKind.LessThanToken, false) => SyntaxKind.LessThanComparison,
        (SyntaxKind.LessThanToken, true) => SyntaxKind.LessThanOrEqualComparison,
        (SyntaxKind.GreaterThanToken, false) => SyntaxKind.GreaterThanComparison,
        (SyntaxKind.GreaterThanToken, true) => SyntaxKind.GreaterThanOrEqualComparison,
        (SyntaxKind.EqualsToken, false) => SyntaxKind.EqualComparison,
        _ => null,
    };

    private static SyntaxKind? GetCombinatorKind(SyntaxKind token) => token switch
    {
        SyntaxKind.GreaterThanToken => SyntaxKind.ChildCombinator,
        SyntaxKind.PlusToken => SyntaxKind.NextSiblingCombinator,
        SyntaxKind.TildeToken => SyntaxKind.SubsequentSiblingCombinator,
        SyntaxKind.BarToken => SyntaxKind.ColumnCombinator,
        _ => null,
    };

    private static SyntaxKind? GetConditionChainKind(string keyword) => CssIdentifier.ToAsciiLowerCase(keyword) switch
    {
        "and" => SyntaxKind.AndCondition,
        "or" => SyntaxKind.OrCondition,
        _ => null,
    };

    private static SyntaxKind GetTokenKind(GreenNode? token) => (SyntaxKind)(token?.RawKind ?? 0);

    private static string GetName(GreenNode? token) => (token as GreenToken)?.ValueText ?? "";
}
