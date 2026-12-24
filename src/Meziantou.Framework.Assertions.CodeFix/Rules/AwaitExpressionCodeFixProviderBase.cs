using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Analyzers.Assertions;

/// <summary>
/// Base class for the fixes that await the expression the diagnostic is reported on.
/// </summary>
public abstract class AwaitExpressionCodeFixProviderBase : CodeFixProvider
{
    private protected abstract string Title { get; }

    // Awaiting an expression can change the signature of its method. The batch fixer would only keep the first change of
    // each method, so all the expressions of a document are awaited at once.
    public override FixAllProvider GetFixAllProvider()
        => FixAllProvider.Create(async (context, document, diagnostics) =>
            await ApplyFixAsync(document, [.. diagnostics.Select(diagnostic => diagnostic.Location.SourceSpan)], context.CancellationToken).ConfigureAwait(false));

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!TryGetExpression(root, semanticModel, diagnostic.Location.SourceSpan, context.CancellationToken, out _))
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: Title,
                    createChangedDocument: ct => ApplyFixAsync(context.Document, [diagnostic.Location.SourceSpan], ct),
                    equivalenceKey: GetType().FullName),
                diagnostic);
        }
    }

    /// <summary>
    /// Whether the code compiles once <paramref name="expression"/> is awaited, provided await is allowed there.
    /// </summary>
    private protected virtual bool CanAwait(SemanticModel semanticModel, ExpressionSyntax expression, CancellationToken cancellationToken)
        => true;

    private async Task<Document> ApplyFixAsync(Document document, ImmutableArray<TextSpan> spans, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
            return document;

        var expressions = new HashSet<ExpressionSyntax>();
        foreach (var span in spans)
        {
            if (TryGetExpression(root, semanticModel, span, cancellationToken, out var expression))
            {
                expressions.Add(expression);
            }
        }

        return document.WithSyntaxRoot(AssertionCodeFixHelpers.CreateAwaitFix(root, semanticModel, expressions));
    }

    private bool TryGetExpression(SyntaxNode root, SemanticModel semanticModel, TextSpan span, CancellationToken cancellationToken, [NotNullWhen(true)] out ExpressionSyntax? expression)
    {
        expression = root.FindNode(span, getInnermostNodeForTie: true) as ExpressionSyntax;
        return expression is not null &&
               AssertionCodeFixHelpers.CanCreateAwaitFix(semanticModel, expression, cancellationToken) &&
               CanAwait(semanticModel, expression, cancellationToken);
    }
}
