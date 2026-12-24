using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Analyzers.Assertions;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AwaitableDelegateCodeFixProvider))]
public sealed class AwaitableDelegateCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => [RuleIdentifiers.AwaitableDelegateDiagnosticId];

    // Awaiting the assertion can change the signature of its method. The batch fixer would only keep the first change of
    // each method, so all the delegates of a document are fixed at once.
    public override FixAllProvider GetFixAllProvider()
        => FixAllProvider.Create(async (context, document, diagnostics) =>
            await ApplyFixAsync(document, [.. diagnostics.Select(diagnostic => diagnostic.Location.SourceSpan)], context.CancellationToken).ConfigureAwait(false));

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null || !AwaitableDelegateAnalyzerCommon.TryCreateSymbols(semanticModel.Compilation, out var symbols))
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!TryCreateAsyncLambda(root, semanticModel, diagnostic.Location.SourceSpan, symbols.Value, context.CancellationToken, out _, out _))
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: "Await the delegate in an async lambda",
                    createChangedDocument: ct => ApplyFixAsync(context.Document, [diagnostic.Location.SourceSpan], ct),
                    equivalenceKey: GetType().FullName),
                diagnostic);
        }
    }

    private static async Task<Document> ApplyFixAsync(Document document, ImmutableArray<TextSpan> spans, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;

        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (semanticModel is null || !AwaitableDelegateAnalyzerCommon.TryCreateSymbols(semanticModel.Compilation, out var symbols))
            return document;

        var asyncLambdas = new Dictionary<ExpressionSyntax, LambdaExpressionSyntax>();
        foreach (var span in spans)
        {
            // A delegate inside another one is part of the lambda that replaces it
            if (TryCreateAsyncLambda(root, semanticModel, span, symbols.Value, cancellationToken, out var delegateExpression, out var asyncLambda) &&
                !asyncLambdas.Keys.Any(expression => expression.Span.Contains(delegateExpression.Span) || delegateExpression.Span.Contains(expression.Span)))
            {
                asyncLambdas.Add(delegateExpression, asyncLambda);
            }
        }

        var annotation = new SyntaxAnnotation();
        document = document.WithSyntaxRoot(root.ReplaceNodes(
            asyncLambdas.Keys,
            (original, _) => asyncLambdas[original].WithTriviaFrom(original).WithAdditionalAnnotations(annotation, Formatter.Annotation)));

        root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
            return document;

        // The assertion now returns a task: await it when its value is consumed in a way that awaiting preserves
        var invocations = root.GetAnnotatedNodes(annotation)
            .Select(node => node.Parent?.Parent?.Parent)
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Parent is ExpressionStatementSyntax or EqualsValueClauseSyntax or ArgumentSyntax && AssertionCodeFixHelpers.CanCreateAwaitFix(semanticModel, invocation, cancellationToken))
            .Distinct()
            .ToArray();

        return document.WithSyntaxRoot(AssertionCodeFixHelpers.CreateAwaitFix(root, semanticModel, invocations));
    }

    // Wraps the delegate as "async () => await expression", or adds the keywords to the lambda, provided the assertion then binds to an overload that awaits it
    private static bool TryCreateAsyncLambda(SyntaxNode root, SemanticModel semanticModel, TextSpan span, AwaitableDelegateAnalyzerCommon.Symbols symbols, CancellationToken cancellationToken, out ExpressionSyntax delegateExpression, out LambdaExpressionSyntax asyncLambda)
    {
        delegateExpression = null!;
        asyncLambda = null!;
        if (root.FindNode(span, getInnermostNodeForTie: true) is not ExpressionSyntax expression)
            return false;

        if (expression.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } argumentList } argument)
            return false;

        // The assertion would return a task that its method cannot await
        if (AssertionCodeFixHelpers.IsInVoidMethodWithFixedSignature(semanticModel, invocation, cancellationToken))
            return false;

        ExpressionSyntax awaitedExpression;
        LambdaExpressionSyntax newLambda = SyntaxFactory.ParenthesizedLambdaExpression();
        switch (expression)
        {
            // An async lambda converted to Action, or a block body, cannot be rewritten without changing its statements
            case AnonymousFunctionExpressionSyntax { AsyncKeyword.RawKind: (int)SyntaxKind.AsyncKeyword }:
                return false;

            case LambdaExpressionSyntax { ExpressionBody: { } body } lambda:
                awaitedExpression = body.WithoutTrivia();
                newLambda = lambda.WithoutTrivia();
                break;

            case AnonymousFunctionExpressionSyntax:
                return false;

            default:
                awaitedExpression = SyntaxFactory.InvocationExpression(expression.WithoutTrivia());
                break;
        }

        if (!IsPrimaryExpression(awaitedExpression))
        {
            awaitedExpression = SyntaxFactory.ParenthesizedExpression(awaitedExpression);
        }

        newLambda = newLambda
            .WithAsyncKeyword(SyntaxFactory.Token(SyntaxKind.AsyncKeyword).WithTrailingTrivia(SyntaxFactory.Space))
            .WithExpressionBody(SyntaxFactory.AwaitExpression(awaitedExpression));

        var argumentIndex = argumentList.Arguments.IndexOf(argument);
        var newInvocation = invocation.ReplaceNode(expression, newLambda);
        if (semanticModel.GetSpeculativeSymbolInfo(invocation.SpanStart, newInvocation, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol method)
            return false;

        var parameter = argument.NameColon is { } nameColon
            ? method.Parameters.FirstOrDefault(parameter => parameter.Name == nameColon.Name.Identifier.ValueText)
            : argumentIndex < method.Parameters.Length ? method.Parameters[argumentIndex] : null;
        if (parameter is null || AwaitableDelegateAnalyzerCommon.IsNonAwaitingDelegateType(parameter.Type, symbols))
            return false;

        delegateExpression = expression;
        asyncLambda = newLambda;
        return true;
    }

    private static bool IsPrimaryExpression(ExpressionSyntax expression)
    {
        return expression is InvocationExpressionSyntax
            or MemberAccessExpressionSyntax
            or ConditionalAccessExpressionSyntax
            or ElementAccessExpressionSyntax
            or SimpleNameSyntax
            or ParenthesizedExpressionSyntax
            or BaseObjectCreationExpressionSyntax
            or LiteralExpressionSyntax
            or ThisExpressionSyntax;
    }
}
