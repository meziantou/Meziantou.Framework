using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.Assertions;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(NullWithValueTypeCodeFixProvider))]
public sealed class NullWithValueTypeCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
        [RuleIdentifiers.NullWithValueTypeDiagnosticId, RuleIdentifiers.NotNullWithValueTypeDiagnosticId];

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

        var unionAttributeType = semanticModel.Compilation.GetTypeByMetadataName(AssertionsAnalyzerHelpers.CSharpUnionAttributeMetadataName);
        var unionInterfaceType = semanticModel.Compilation.GetTypeByMetadataName(AssertionsAnalyzerHelpers.CSharpUnionInterfaceMetadataName);

        foreach (var diagnostic in context.Diagnostics)
        {
            var invocationExpression = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
                .FirstAncestorOrSelf<InvocationExpressionSyntax>();
            if (invocationExpression is null)
                continue;

            if (!AssertionCodeFixHelpers.TryGetInvocationOperation(semanticModel, invocationExpression, context.CancellationToken, out var invocationOperation))
                continue;

            if (!AssertionMethodSelectionAnalyzerCommon.TryGetNullNotNullValueTypeMatch(invocationOperation, assertType, unionAttributeType, unionInterfaceType, out var match) || !AssertionCodeFixHelpers.TryGetMessageArguments(invocationOperation, invocationExpression, operandCount: 1, out _))
                continue;

            context.RegisterCodeFix(CodeAction.Create(title: "Use Assert." + match.AssertionMethodName, createChangedDocument: ct => ApplyFixAsync(context.Document, invocationExpression, assertType, unionAttributeType, unionInterfaceType, ct), equivalenceKey: GetType().FullName), diagnostic);
        }
    }

    private static async Task<Document> ApplyFixAsync(
        Document document,
        InvocationExpressionSyntax invocationExpression,
        INamedTypeSymbol assertType,
        INamedTypeSymbol? unionAttributeType,
        INamedTypeSymbol? unionInterfaceType,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;

        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
            return document;

        if (!AssertionCodeFixHelpers.TryGetInvocationOperation(semanticModel, invocationExpression, cancellationToken, out var invocationOperation))
            return document;

        if (!AssertionMethodSelectionAnalyzerCommon.TryGetNullNotNullValueTypeMatch(invocationOperation, assertType, unionAttributeType, unionInterfaceType, out var match) || !AssertionCodeFixHelpers.TryGetMessageArguments(invocationOperation, invocationExpression, operandCount: 1, out var messageArguments) || !AssertionCodeFixHelpers.TryGetExpressionSyntax(match.ActualOperation, out var actualValueExpression))
            return document;

        var typeName = match.ValueType.ToMinimalDisplayString(semanticModel, invocationExpression.SpanStart);
        var defaultExpression = SyntaxFactory.DefaultExpression(SyntaxFactory.ParseTypeName(typeName));
        var fixedInvocation = invocationExpression.WithExpression(AssertionCodeFixHelpers.ReplaceMethodName(invocationExpression.Expression, match.AssertionMethodName)).WithArgumentList(
            SyntaxFactory.ArgumentList(
            [
                SyntaxFactory.Argument(defaultExpression),
                SyntaxFactory.Argument(actualValueExpression.WithoutTrivia()),
                .. messageArguments,
            ]));

        return AssertionCodeFixHelpers.ReplaceInvocation(document, root, invocationExpression, fixedInvocation);
    }
}
