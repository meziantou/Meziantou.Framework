using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.FullPath;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PathCombineWithFullPathCodeFixProvider))]
public sealed class PathCombineWithFullPathCodeFixProvider : FullPathCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [FullPathAnalyzerCommon.PathCombineWithFullPathDiagnosticId];

    protected override string Title => "Use FullPath '/' operations";

    private protected override bool TryGetReplacementExpression(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression)
    {
        replacementExpression = null!;

        var invocationOperation = GetPathInvocation(semanticModel, expressionSyntax, analyzerContext, "Combine", cancellationToken);
        if (invocationOperation is null)
            return false;

        var argumentValues = FullPathAnalyzerCommon.GetArgumentValues(invocationOperation).Select(analyzerContext.UnwrapToFullPath).ToArray();
        var fullPathIndex = Array.FindLastIndex(argumentValues, argumentValue => analyzerContext.IsFullPathType(argumentValue.Type));
        if (fullPathIndex < 0)
            return false;

        // Named arguments are evaluated in the order of the source, and the operands of '/' from left to right
        if (!FullPathAnalyzerCommon.AreArgumentsInParameterOrder(invocationOperation) && argumentValues.Count(argumentValue => !IsSideEffectFree(argumentValue)) > 1)
            return false;

        // Arguments before the FullPath are discarded by the rewrite, because Path.Combine already discards
        // everything before a rooted segment. Dropping them is only safe when evaluating them does nothing.
        if (!argumentValues.Take(fullPathIndex).All(IsSideEffectFree))
            return false;

        // The empty path is not rooted, so it does not discard the previous arguments
        if (analyzerContext.IsEmptyFullPath(argumentValues[fullPathIndex]))
            return false;

        var segments = argumentValues.Skip(fullPathIndex + 1).ToArray();
        if (argumentValues[fullPathIndex].Syntax is not ExpressionSyntax expression || !segments.All(StringUsage.CanBeOperandOfDivision))
            return false;

        if (!StringUsage.AcceptsFullPath(invocationOperation, analyzerContext, lastSegment: segments.LastOrDefault()))
            return false;

        replacementExpression = segments.Aggregate(
            expression.WithoutTrivia().Parenthesize(),
            (left, right) => SyntaxFactory.BinaryExpression(SyntaxKind.DivideExpression, left, ((ExpressionSyntax)right.Syntax).WithoutTrivia().Parenthesize()));
        return true;
    }
}
