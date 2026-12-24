using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.FullPath;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(FullPathDivisionWithFullPathRightCodeFixProvider))]
public sealed class FullPathDivisionWithFullPathRightCodeFixProvider : FullPathCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [FullPathAnalyzerCommon.DivisionWithFullPathRightDiagnosticId];

    protected override string Title => "Use right FullPath value";

    private protected override bool TryGetReplacementExpression(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression)
    {
        replacementExpression = null!;

        if (semanticModel.GetOperation(expressionSyntax, cancellationToken) is not IBinaryOperation { OperatorKind: BinaryOperatorKind.Divide } binaryOperation ||
            !analyzerContext.IsFullPathType(binaryOperation.OperatorMethod?.ContainingType) ||
            GetFullPathExpression(binaryOperation.RightOperand, analyzerContext) is not { } rightExpression)
        {
            return false;
        }

        // The empty path is not rooted: 'left / FullPath.Empty' is 'left'
        if (analyzerContext.IsEmptyFullPath(analyzerContext.UnwrapToFullPath(binaryOperation.RightOperand)))
            return false;

        // The left operand is dropped
        if (CanHaveSideEffects(binaryOperation.LeftOperand, analyzerContext))
            return false;

        replacementExpression = rightExpression;
        return true;
    }
}
