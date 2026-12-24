using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.FullPath;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PathChangeExtensionWithFullPathCodeFixProvider))]
public sealed class PathChangeExtensionWithFullPathCodeFixProvider : FullPathCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [FullPathAnalyzerCommon.PathChangeExtensionWithFullPathDiagnosticId];

    protected override string Title => "Use FullPath.WithExtension";

    private protected override bool TryGetReplacementExpression(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression)
    {
        replacementExpression = null!;

        var invocationOperation = GetPathInvocation(semanticModel, expressionSyntax, analyzerContext, "ChangeExtension", cancellationToken);
        if (invocationOperation is null ||
            GetFullPathExpression(FullPathAnalyzerCommon.GetArgumentValue(invocationOperation, 0), analyzerContext) is not { } fullPathExpression ||
            FullPathAnalyzerCommon.GetArgumentValue(invocationOperation, 1) is not { Syntax: ExpressionSyntax extensionExpression } extension)
        {
            return false;
        }

        if (!StringUsage.AcceptsFullPath(invocationOperation, analyzerContext, lastSegment: extension))
            return false;

        replacementExpression = SyntaxFactory.InvocationExpression(
            CreateMemberAccess(fullPathExpression, "WithExtension"),
            SyntaxFactory.ArgumentList([SyntaxFactory.Argument(extensionExpression.WithoutTrivia())]));
        return true;
    }
}
