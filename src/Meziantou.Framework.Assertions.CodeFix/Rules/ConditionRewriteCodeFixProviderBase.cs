using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.Assertions;

/// <summary>
/// Base class for the fixes that rewrite <c>Assert.True(condition)</c> / <c>Assert.False(condition)</c> into a
/// dedicated assertion. Derived types only provide the detection method matching their analyzer.
/// </summary>
public abstract class ConditionRewriteCodeFixProviderBase : CodeFixProvider
{
    private protected delegate bool TryGetMatch(
        IInvocationOperation assertInvocation,
        INamedTypeSymbol assertType,
        ConditionRewriteAnalyzerCommon.Symbols symbols,
        out ConditionRewriteAnalyzerCommon.ConditionRewriteMatch match);

    private protected abstract TryGetMatch Matcher { get; }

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
        if (assertType is null || !ConditionRewriteAnalyzerCommon.TryCreateSymbols(semanticModel.Compilation, out var symbols))
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            var diagnosticNode = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            if (!AssertionCodeFixHelpers.TryFindEnclosingAssertTrueFalseInvocation(semanticModel, diagnosticNode, assertType, context.CancellationToken, out var assertInvocation))
                continue;

            if (!AssertionCodeFixHelpers.TryGetInvocationOperation(semanticModel, assertInvocation, context.CancellationToken, out var assertOperation))
                continue;

            if (!Matcher(assertOperation, assertType, symbols.Value, out var match))
                continue;

            if (!AssertionCodeFixHelpers.TryCreateConditionRewriteFix(semanticModel, assertInvocation, match, context.CancellationToken, out var fixedInvocation))
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: "Use Assert." + match.AssertionMethodName,
                    createChangedDocument: _ => Task.FromResult(AssertionCodeFixHelpers.ReplaceInvocation(context.Document, root, assertInvocation, fixedInvocation)),
                    equivalenceKey: GetType().FullName),
                diagnostic);
        }
    }
}
