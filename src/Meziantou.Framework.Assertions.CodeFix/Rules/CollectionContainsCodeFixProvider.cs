using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace Meziantou.Framework.Analyzers.Assertions;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CollectionContainsCodeFixProvider))]
public sealed class CollectionContainsCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
        [RuleIdentifiers.UseCollectionContainsDiagnosticId, RuleIdentifiers.UseCollectionDoesNotContainDiagnosticId];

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
        if (assertType is null || !TrueFalseConditionMethodSelectionAnalyzerCommon.TryCreateSymbols(semanticModel.Compilation, out var symbols))
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            var innerNode = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var outerInvocation = AssertionCodeFixHelpers.TryFindOuterAssertInvocation(innerNode);
            if (outerInvocation is null)
                continue;

            if (!AssertionCodeFixHelpers.TryGetInvocationOperation(semanticModel, outerInvocation, context.CancellationToken, out var outerOp))
                continue;

            if (!TrueFalseConditionMethodSelectionAnalyzerCommon.TryGetAssertInnerInvocation(outerOp, assertType, out var innerInvocation, out var conditionExpectedToBeFalse))
                continue;

            if (!TrueFalseConditionMethodSelectionAnalyzerCommon.TryGetCollectionContainsMatch(innerInvocation, symbols.Value, conditionExpectedToBeFalse, out var match) &&
                !TrueFalseConditionMethodSelectionAnalyzerCommon.TryGetDictionaryContainsKeyMatch(innerInvocation, symbols.Value, conditionExpectedToBeFalse, out match))
            {
                continue;
            }

            if (!AssertionCodeFixHelpers.TryCreateTrueFalseConditionFix(semanticModel, outerInvocation, match, context.CancellationToken, out var fixedInvocation))
                continue;

            context.RegisterCodeFix(CodeAction.Create(title: "Use Assert." + match.AssertionMethodName, createChangedDocument: _ => Task.FromResult(AssertionCodeFixHelpers.ReplaceInvocation(context.Document, root, outerInvocation, fixedInvocation)), equivalenceKey: GetType().FullName), diagnostic);
        }
    }
}
