using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.FullPath;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PathGetFullPathOnFullPathCodeFixProvider))]
public sealed class PathGetFullPathOnFullPathCodeFixProvider : FullPathCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [FullPathAnalyzerCommon.PathGetFullPathDiagnosticId];

    protected override string Title => "Use FullPath value";

    private protected override bool TryGetReplacementExpression(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression)
    {
        replacementExpression = null!;

        var invocationOperation = GetPathInvocation(semanticModel, expressionSyntax, analyzerContext, "GetFullPath", cancellationToken);
        if (invocationOperation is null ||
            FullPathAnalyzerCommon.GetArgumentValue(invocationOperation, 0) is not { Syntax: ExpressionSyntax fullPathExpression } argument ||
            !analyzerContext.IsFullPathType(argument))
        {
            return false;
        }

        // The base path is dropped
        if (FullPathAnalyzerCommon.GetArgumentValue(invocationOperation, 1) is { } basePath && !IsSideEffectFree(analyzerContext.UnwrapToFullPath(basePath)))
            return false;

        // The argument is kept as written, so 'fullPath.Value' is still a string
        if (analyzerContext.IsFullPathType(argument.UnwrapImplicitConversions().Type) && !StringUsage.AcceptsFullPath(invocationOperation, analyzerContext))
            return false;

        replacementExpression = fullPathExpression;
        return true;
    }
}
