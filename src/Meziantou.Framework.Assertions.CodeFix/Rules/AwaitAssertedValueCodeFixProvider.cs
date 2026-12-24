using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Analyzers.Assertions;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AwaitAssertedValueCodeFixProvider))]
public sealed class AwaitAssertedValueCodeFixProvider : AwaitExpressionCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [RuleIdentifiers.AwaitAssertedValueDiagnosticId];

    private protected override string Title => "Await the value";

    // Awaiting a task without a result gives no value to assert
    private protected override bool CanAwait(SemanticModel semanticModel, ExpressionSyntax expression, CancellationToken cancellationToken)
        => semanticModel.GetTypeInfo(expression, cancellationToken).Type is INamedTypeSymbol { IsGenericType: true };
}
