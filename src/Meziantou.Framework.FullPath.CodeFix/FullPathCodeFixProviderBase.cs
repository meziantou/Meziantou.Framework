using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.FullPath;

/// <summary>
/// Replaces the expression a diagnostic was reported on with the expression returned by
/// <see cref="TryGetReplacementExpression"/>.
/// </summary>
public abstract class FullPathCodeFixProviderBase : CodeFixProvider
{
    protected abstract string Title { get; }

    public override FixAllProvider GetFixAllProvider()
    {
        return WellKnownFixAllProviders.BatchFixer;
    }

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
            return;

        var analyzerContext = new FullPathContext(semanticModel.Compilation);
        if (!analyzerContext.IsValid)
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            var expression = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true).FirstAncestorOrSelf<ExpressionSyntax>();
            if (expression is null)
                continue;

            if (!TryGetSafeReplacement(semanticModel, expression, analyzerContext, context.CancellationToken, out _))
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: Title,
                    createChangedDocument: cancellationToken => ApplyFixAsync(context.Document, expression, cancellationToken),
                    equivalenceKey: GetType().FullName),
                diagnostic);
        }
    }

    private async Task<Document> ApplyFixAsync(Document document, ExpressionSyntax expressionSyntax, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;

        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
            return document;

        var analyzerContext = new FullPathContext(semanticModel.Compilation);
        if (!analyzerContext.IsValid)
            return document;

        if (!TryGetSafeReplacement(semanticModel, expressionSyntax, analyzerContext, cancellationToken, out var replacementExpression))
            return document;

        var newRoot = root.ReplaceNode(expressionSyntax, replacementExpression.WithTriviaFrom(expressionSyntax).WithAdditionalAnnotations(Formatter.Annotation));
        return document.WithSyntaxRoot(newRoot);
    }

    private bool TryGetSafeReplacement(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression)
    {
        if (!TryGetReplacementExpression(semanticModel, expressionSyntax, analyzerContext, cancellationToken, out replacementExpression))
            return false;

        replacementExpression = replacementExpression.WithoutTrivia();

        // A property or a binary expression is not a valid statement
        if (replacementExpression is not InvocationExpressionSyntax && semanticModel.GetOperation(expressionSyntax, cancellationToken)?.Parent is IExpressionStatementOperation)
            return false;

        // The trivia around the expression is kept, but not the trivia between the arguments
        if (CountCommentsAndDirectives(replacementExpression) < CountCommentsAndDirectives(expressionSyntax.WithoutTrivia()))
            return false;

        // The replaced expression is a call, so the surrounding code can bind tighter than its replacement:
        // 'Path.Combine(root, "a").Trim()' must not become 'root / "a".Trim()'. The Simplifier removes the useless parentheses.
        if (replacementExpression is not (InvocationExpressionSyntax or MemberAccessExpressionSyntax or SimpleNameSyntax or ParenthesizedExpressionSyntax))
        {
            replacementExpression = replacementExpression.Parenthesize();
        }

        return true;
    }

    private static int CountCommentsAndDirectives(SyntaxNode node)
    {
        return node.DescendantTrivia().Count(trivia => !trivia.IsKind(SyntaxKind.WhitespaceTrivia) && !trivia.IsKind(SyntaxKind.EndOfLineTrivia));
    }

    private protected abstract bool TryGetReplacementExpression(
        SemanticModel semanticModel,
        ExpressionSyntax expressionSyntax,
        FullPathContext analyzerContext,
        CancellationToken cancellationToken,
        out ExpressionSyntax replacementExpression);

    /// <summary>Builds <c>expression.IsEmpty</c> or <c>!expression.IsEmpty</c>.</summary>
    private protected static ExpressionSyntax CreateIsEmptyExpression(ExpressionSyntax fullPathExpression, bool negate)
    {
        ExpressionSyntax result = SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            fullPathExpression.WithoutTrivia().Parenthesize(),
            SyntaxFactory.IdentifierName("IsEmpty"));

        if (negate)
        {
            result = SyntaxFactory.PrefixUnaryExpression(SyntaxKind.LogicalNotExpression, result);
        }

        return result;
    }

    /// <summary>Builds <c>expression.Name</c>.</summary>
    private protected static ExpressionSyntax CreateMemberAccess(ExpressionSyntax fullPathExpression, string name)
    {
        return SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            fullPathExpression.WithoutTrivia().Parenthesize(),
            SyntaxFactory.IdentifierName(name));
    }

    /// <summary>Returns the operation when the expression is a call to a method of <see cref="Path"/>.</summary>
    private protected static IInvocationOperation? GetPathInvocation(SemanticModel semanticModel, ExpressionSyntax expressionSyntax, FullPathContext analyzerContext, string methodName, CancellationToken cancellationToken)
    {
        return semanticModel.GetOperation(expressionSyntax, cancellationToken) is IInvocationOperation { TargetMethod.IsStatic: true } invocationOperation &&
            invocationOperation.TargetMethod.Name == methodName &&
            analyzerContext.PathType is not null &&
            SymbolEqualityComparer.Default.Equals(invocationOperation.TargetMethod.ContainingType, analyzerContext.PathType)
            ? invocationOperation
            : null;
    }

    /// <summary>Returns the syntax of the <c>FullPath</c> behind an expression, or <see langword="null"/> when it is not one.</summary>
    private protected static ExpressionSyntax? GetFullPathExpression(IOperation? operation, FullPathContext analyzerContext)
    {
        if (operation is null)
            return null;

        var fullPathOperation = analyzerContext.UnwrapToFullPath(operation);
        return analyzerContext.IsFullPathType(fullPathOperation.Type) ? fullPathOperation.Syntax as ExpressionSyntax : null;
    }

    /// <summary>Reports whether evaluating the operation can be skipped, or moved, without changing the program.</summary>
    private protected static bool IsSideEffectFree(IOperation operation)
    {
        return operation.UnwrapImplicitConversions() switch
        {
            ILiteralOperation or INameOfOperation or IDefaultValueOperation => true,
            ILocalReferenceOperation or IParameterReferenceOperation or IInstanceReferenceOperation => true,
            IFieldReferenceOperation { Instance: var instance } => instance is null || IsSideEffectFree(instance),
            _ => false,
        };
    }

    /// <summary>
    /// Reports whether evaluating the operation can change something else than its result. Unlike <see cref="IsSideEffectFree"/>, the
    /// properties and the members of <c>Path</c> and <c>FullPath</c> are considered harmless.
    /// </summary>
    private protected static bool CanHaveSideEffects(IOperation operation, FullPathContext analyzerContext)
    {
        return operation.DescendantsAndSelf().Any(descendant => descendant switch
        {
            IInvocationOperation { TargetMethod: var method } =>
                method.Name is "CreateTempFile" or "GetTempFileName" ||
                (!analyzerContext.IsFullPathType(method.ContainingType) && !SymbolEqualityComparer.Default.Equals(method.ContainingType, analyzerContext.PathType)),
            IObjectCreationOperation or IAssignmentOperation or IIncrementOrDecrementOperation or IAwaitOperation or IThrowOperation => true,
            _ => false,
        });
    }

    /// <summary>Reports whether evaluating the second argument of the method before the first one can change the program.</summary>
    private protected static bool CanBeChangedBySwappingArguments(IInvocationOperation invocationOperation, FullPathContext analyzerContext)
    {
        // Named arguments are evaluated in the order of the source
        return FullPathAnalyzerCommon.AreArgumentsInParameterOrder(invocationOperation) &&
            invocationOperation.Arguments.Count(argument => CanHaveSideEffects(argument.Value, analyzerContext)) > 1;
    }
}
