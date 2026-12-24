using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.FullPath;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PathGetExtensionWithFullPathCodeFixProvider))]
public sealed class PathGetExtensionWithFullPathCodeFixProvider : FullPathCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [FullPathAnalyzerCommon.PathGetExtensionWithFullPathDiagnosticId];

    protected override string Title => "Use FullPath.Extension";

    private protected override bool TryGetReplacementExpression(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression)
    {
        replacementExpression = null!;

        var invocationOperation = GetPathInvocation(semanticModel, expressionSyntax, analyzerContext, "GetExtension", cancellationToken);
        if (invocationOperation is not { Arguments: [var argument] } || GetFullPathExpression(argument.Value, analyzerContext) is not { } fullPathExpression)
            return false;

        replacementExpression = CreateMemberAccess(fullPathExpression, "Extension");
        return true;
    }
}
