using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.FullPath;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PathGetRelativePathWithFullPathCodeFixProvider))]
public sealed class PathGetRelativePathWithFullPathCodeFixProvider : FullPathCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [FullPathAnalyzerCommon.PathGetRelativePathWithFullPathDiagnosticId];

    protected override string Title => "Use FullPath.MakePathRelativeTo";

    private protected override bool TryGetReplacementExpression(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression)
    {
        replacementExpression = null!;

        var invocationOperation = GetPathInvocation(semanticModel, expressionSyntax, analyzerContext, "GetRelativePath", cancellationToken);
        if (invocationOperation is null ||
            GetFullPathExpression(FullPathAnalyzerCommon.GetArgumentValue(invocationOperation, 0), analyzerContext) is not { } rootExpression ||
            GetFullPathExpression(FullPathAnalyzerCommon.GetArgumentValue(invocationOperation, 1), analyzerContext) is not { } pathExpression)
        {
            return false;
        }

        if (CanBeChangedBySwappingArguments(invocationOperation, analyzerContext))
            return false;

        replacementExpression = SyntaxFactory.InvocationExpression(
            CreateMemberAccess(pathExpression, "MakePathRelativeTo"),
            SyntaxFactory.ArgumentList([SyntaxFactory.Argument(rootExpression.WithoutTrivia())]));
        return true;
    }
}
