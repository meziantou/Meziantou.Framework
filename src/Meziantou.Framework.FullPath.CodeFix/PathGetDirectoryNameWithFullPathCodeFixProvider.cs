using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.FullPath;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PathGetDirectoryNameWithFullPathCodeFixProvider))]
public sealed class PathGetDirectoryNameWithFullPathCodeFixProvider : FullPathCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [FullPathAnalyzerCommon.PathGetDirectoryNameWithFullPathDiagnosticId];

    protected override string Title => "Use FullPath.Parent";

    private protected override bool TryGetReplacementExpression(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression)
    {
        replacementExpression = null!;

        var invocationOperation = GetPathInvocation(semanticModel, expressionSyntax, analyzerContext, "GetDirectoryName", cancellationToken);
        if (invocationOperation is not { Arguments: [var argument] } || GetFullPathExpression(argument.Value, analyzerContext) is not { } fullPathExpression)
            return false;

        if (!StringUsage.AcceptsFullPath(invocationOperation, analyzerContext))
            return false;

        replacementExpression = CreateMemberAccess(fullPathExpression, "Parent");
        return true;
    }
}
