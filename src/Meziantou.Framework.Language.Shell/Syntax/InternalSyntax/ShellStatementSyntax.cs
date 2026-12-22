using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>A construct that can stand in a statement list.</summary>
internal abstract class ShellStatementSyntax : ShellSyntaxNode
{
    protected ShellStatementSyntax(SyntaxKind kind, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(kind, diagnostics, annotations)
    {
    }

    internal override Func<GreenNode?, GreenNode>? GetSeparatorFactory(int index, IReadOnlyList<GreenNode?> items, SyntaxTree? tree)
    {
        // Statements also stand in a pipeline and in an and-or list, whose separators are operators: a list that is not part of
        // a node yet is a statement list only when it has separators of one
        if (index < 0 && items.Any(item => item is GreenToken { RawKind: (int)SyntaxKind.SemicolonToken or (int)SyntaxKind.AmpersandToken }))
            return ShellStatementListSyntax.GetStatementSeparatorFactory(items, tree);

        return base.GetSeparatorFactory(index, items, tree);
    }
}
