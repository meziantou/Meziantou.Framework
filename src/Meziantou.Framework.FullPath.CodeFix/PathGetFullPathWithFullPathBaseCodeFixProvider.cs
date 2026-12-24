using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.FullPath;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PathGetFullPathWithFullPathBaseCodeFixProvider))]
public sealed class PathGetFullPathWithFullPathBaseCodeFixProvider : FullPathCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [FullPathAnalyzerCommon.PathGetFullPathWithFullPathBaseDiagnosticId];

    protected override string Title => "Use FullPath base with '/'";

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
            FullPathAnalyzerCommon.GetArgumentValue(invocationOperation, 0) is not { } path ||
            GetFullPathExpression(FullPathAnalyzerCommon.GetArgumentValue(invocationOperation, 1), analyzerContext) is not { } basePathExpression)
        {
            return false;
        }

        // PathGetFullPathOnFullPathAnalyzer reports this case
        if (analyzerContext.IsFullPathType(path))
            return false;

        var pathOperation = analyzerContext.UnwrapToFullPath(path);
        if (!StringUsage.CanBeOperandOfDivision(pathOperation) || IsRelativeToDrive(pathOperation.ConstantValue.Value as string))
            return false;

        if (CanBeChangedBySwappingArguments(invocationOperation, analyzerContext))
            return false;

        if (!StringUsage.AcceptsFullPath(invocationOperation, analyzerContext, lastSegment: pathOperation))
            return false;

        replacementExpression = SyntaxFactory.BinaryExpression(
            SyntaxKind.DivideExpression,
            basePathExpression.WithoutTrivia().Parenthesize(),
            ((ExpressionSyntax)pathOperation.Syntax).WithoutTrivia().Parenthesize());
        return true;
    }

    // On Windows, Path.GetFullPath resolves "D:folder" and "\folder" against the base path, and '/' resolves them against the
    // current directory
    private static bool IsRelativeToDrive(string? path)
    {
        return path switch
        {
            ['/' or '\\', '/' or '\\', ..] => false,
            ['/' or '\\', ..] => true,
            [_, ':', '/' or '\\', ..] => false,
            [(>= 'a' and <= 'z') or (>= 'A' and <= 'Z'), ':', ..] => true,
            _ => false,
        };
    }
}
