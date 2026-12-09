using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.Assertions;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CollectionContainsPredicateCodeFixProvider))]
public sealed class CollectionContainsPredicateCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
        [RuleIdentifiers.UseContainsWithExpectedValueDiagnosticId, RuleIdentifiers.UseDoesNotContainWithExpectedValueDiagnosticId];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
            return;

        var assertType = semanticModel.Compilation.GetTypeByMetadataName(AssertionsAnalyzerHelpers.AssertMetadataName);
        if (assertType is null)
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            var invocationExpression = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
                .FirstAncestorOrSelf<InvocationExpressionSyntax>();
            if (invocationExpression is null)
                continue;

            if (!AssertionCodeFixHelpers.TryGetInvocationOperation(semanticModel, invocationExpression, context.CancellationToken, out var invocationOperation))
                continue;

            if (!CollectionContainsPredicateAnalyzerCommon.TryGetAssertionMatch(invocationOperation, assertType, out var match))
                continue;

            if (!TryCreateFixedInvocation(semanticModel, invocationExpression, match, context.CancellationToken, out var fixedInvocation))
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: "Use Assert." + match.AssertionMethodName + " with the expected value",
                    createChangedDocument: _ => Task.FromResult(AssertionCodeFixHelpers.ReplaceNode(context.Document, root, invocationExpression, fixedInvocation)),
                    equivalenceKey: GetType().FullName),
                diagnostic);
        }
    }

    private static bool TryCreateFixedInvocation(
        SemanticModel semanticModel,
        InvocationExpressionSyntax invocationExpression,
        CollectionContainsPredicateAnalyzerCommon.ContainsPredicateMatch match,
        CancellationToken cancellationToken,
        out InvocationExpressionSyntax fixedInvocation)
    {
        // The overload takes an optional comparer, so the message cannot stay positional
        var additionalArguments = new List<ArgumentSyntax>(1);
        if (match.MessageArgument is not null)
        {
            if (!AssertionCodeFixHelpers.TryGetExpressionSyntax(match.MessageArgument.Value, out var messageExpression))
            {
                fixedInvocation = null!;
                return false;
            }

            additionalArguments.Add(SyntaxFactory.Argument(
                SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("message")),
                refKindKeyword: default,
                messageExpression.WithoutTrivia()));
        }

        return AssertionCodeFixHelpers.TryCreateInvocation(
            semanticModel,
            invocationExpression,
            invocationExpression.Expression,
            [match.ExpectedOperation, match.ActualOperation],
            additionalArguments,
            cancellationToken,
            out fixedInvocation);
    }
}
