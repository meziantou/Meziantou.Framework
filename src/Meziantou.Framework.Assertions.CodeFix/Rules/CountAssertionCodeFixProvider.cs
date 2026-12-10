using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.Assertions;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CountAssertionCodeFixProvider))]
public sealed class CountAssertionCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => [RuleIdentifiers.UseEmptyAssertionDiagnosticId, RuleIdentifiers.UseHasCountAssertionDiagnosticId];

    public override FixAllProvider GetFixAllProvider()
    {
        return WellKnownFixAllProviders.BatchFixer;
    }

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
            return;

        var assertType = semanticModel.Compilation.GetTypeByMetadataName(AssertionsAnalyzerHelpers.AssertMetadataName);
        if (assertType is null || !CountAssertionAnalyzerCommon.TryCreateSymbols(semanticModel.Compilation, out var symbols))
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            if (!TryFindFixableInvocation(semanticModel, node, assertType, symbols, context.CancellationToken, out var invocationExpression, out var match))
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: "Use Assert." + match.AssertionMethodName,
                    createChangedDocument: cancellationToken => ApplyFixAsync(context.Document, invocationExpression, assertType, symbols, cancellationToken),
                    equivalenceKey: GetType().FullName),
                diagnostic);
        }
    }

    private static async Task<Document> ApplyFixAsync(Document document, InvocationExpressionSyntax invocationExpression, INamedTypeSymbol assertType, CountAssertionAnalyzerCommon.Symbols symbols, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;

        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
            return document;

        if (!TryGetAssertionMatch(semanticModel, invocationExpression, assertType, symbols, cancellationToken, out var match))
            return document;

        if (!TryGetCollectionExpression(match.CollectionOperation, out var collectionExpression))
            return document;

        if (!TryGetExpressionSyntax(match.ExpectedOperation, out var expectedExpression))
            return document;

        var newInvocationExpression = invocationExpression
            .WithExpression(ReplaceMethodName(invocationExpression.Expression, match.AssertionMethodName))
            .WithArgumentList(CreateArgumentList(invocationExpression, match, expectedExpression, collectionExpression))
            .WithAdditionalAnnotations(Formatter.Annotation);
        var newRoot = root.ReplaceNode(invocationExpression, newInvocationExpression);
        return document.WithSyntaxRoot(newRoot);
    }

    private static bool TryGetAssertionMatch(
        SemanticModel semanticModel,
        InvocationExpressionSyntax invocationExpression,
        INamedTypeSymbol assertType,
        CountAssertionAnalyzerCommon.Symbols symbols,
        CancellationToken cancellationToken,
        out CountAssertionAnalyzerCommon.AssertionMatch match)
    {
        if (semanticModel.GetOperation(invocationExpression, cancellationToken) is IInvocationOperation invocationOperation &&
            CountAssertionAnalyzerCommon.TryGetAssertionMatch(invocationOperation, assertType, symbols, out match))
        {
            return true;
        }

        match = default;
        return false;
    }

    private static bool TryFindFixableInvocation(
        SemanticModel semanticModel,
        SyntaxNode diagnosticNode,
        INamedTypeSymbol assertType,
        CountAssertionAnalyzerCommon.Symbols symbols,
        CancellationToken cancellationToken,
        out InvocationExpressionSyntax invocationExpression,
        out CountAssertionAnalyzerCommon.AssertionMatch match)
    {
        foreach (var candidate in diagnosticNode.AncestorsAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (TryGetAssertionMatch(semanticModel, candidate, assertType, symbols, cancellationToken, out match))
            {
                invocationExpression = candidate;
                return true;
            }
        }

        invocationExpression = null!;
        match = default;
        return false;
    }

    private static bool TryGetCollectionExpression(IOperation operation, out ExpressionSyntax collectionExpression)
    {
        return TryGetExpressionSyntax(operation, out collectionExpression);
    }

    private static bool TryGetExpressionSyntax(IOperation operation, out ExpressionSyntax expression)
    {
        var syntax = operation.Syntax;
        if (syntax is ArgumentSyntax argumentSyntax)
        {
            expression = argumentSyntax.Expression;
            return true;
        }

        if (syntax is ExpressionSyntax expressionSyntax)
        {
            expression = expressionSyntax;
            return true;
        }

        expression = null!;
        return false;
    }

    private static ExpressionSyntax ReplaceMethodName(ExpressionSyntax expression, string methodName)
    {
        if (expression is MemberAccessExpressionSyntax memberAccessExpression)
        {
            return memberAccessExpression.WithName(SyntaxFactory.IdentifierName(CreateIdentifier(memberAccessExpression.Name.Identifier, methodName)));
        }

        if (expression is IdentifierNameSyntax identifierName)
            return identifierName.WithIdentifier(CreateIdentifier(identifierName.Identifier, methodName));

        return expression;
    }

    private static SyntaxToken CreateIdentifier(SyntaxToken identifier, string text)
    {
        return SyntaxFactory.Identifier(identifier.LeadingTrivia, text, identifier.TrailingTrivia);
    }

    private static ArgumentListSyntax CreateArgumentList(InvocationExpressionSyntax invocationExpression, CountAssertionAnalyzerCommon.AssertionMatch match, ExpressionSyntax expectedExpression, ExpressionSyntax collectionExpression)
    {
        // In the order of the parameters of the count assertions, which take the message right after the collection
        var arguments = new List<NewArgument>(capacity: 3);
        if (!match.UseEmptyAssertion)
        {
            arguments.Add(new NewArgument("expectedCount", SyntaxFactory.Argument(expectedExpression.WithoutTrivia()), GetArgumentIndex(invocationExpression, expectedExpression)));
        }

        arguments.Add(new NewArgument("actual", SyntaxFactory.Argument(collectionExpression.WithoutTrivia()), GetArgumentIndex(invocationExpression, collectionExpression)));

        if (match.MessageArgument?.Syntax is ArgumentSyntax messageArgument)
        {
            arguments.Add(new NewArgument("message", messageArgument.WithoutTrivia(), GetArgumentIndex(invocationExpression, messageArgument.Expression)));
        }

        // Arguments are evaluated in the order they are written, and one of them can declare a variable that a later
        // one uses (out var). When the original call wrote them in another order, keep that order and name them all.
        var sourceOrder = arguments.OrderBy(argument => argument.SourceIndex).ToList();
        if (sourceOrder.SequenceEqual(arguments))
        {
            return SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(arguments.Select(argument => argument.Syntax)));
        }

        return SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(sourceOrder.Select(argument => SyntaxFactory.Argument(
            SyntaxFactory.NameColon(argument.ParameterName),
            refKindKeyword: default,
            argument.Syntax.Expression))));
    }

    private static int GetArgumentIndex(InvocationExpressionSyntax invocationExpression, ExpressionSyntax expression)
    {
        var arguments = invocationExpression.ArgumentList.Arguments;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i].Span.Contains(expression.Span))
                return i;
        }

        return -1;
    }

    private readonly record struct NewArgument(string ParameterName, ArgumentSyntax Syntax, int SourceIndex);
}
