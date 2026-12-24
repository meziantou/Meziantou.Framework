namespace Meziantou.Framework.Language.Css.Syntax.InternalSyntax;

/// <summary>What parsing a text gave: its style sheet, and what is needed to parse the text again after an edit.</summary>
/// <param name="StyleSheet">The style sheet.</param>
/// <param name="TopLevelChanges">What the statements of the top level change for the ones after them, in source order.</param>
/// <param name="HasReachedStackLimit">
/// Whether the stack was too small for a construct, which is then kept as skipped text. Another parse may have more of it, so
/// the statements of such a style sheet are not the ones the text always gives.
/// </param>
/// <param name="ReusedStatementCount">How many statements of the top level were taken from the previous style sheet rather than parsed again.</param>
internal sealed record ParsedStyleSheet(CssStyleSheetSyntax StyleSheet, IReadOnlyList<TopLevelChange> TopLevelChanges, bool HasReachedStackLimit, int ReusedStatementCount = 0);
