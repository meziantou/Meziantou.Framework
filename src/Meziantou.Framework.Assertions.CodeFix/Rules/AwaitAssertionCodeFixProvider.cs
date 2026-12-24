using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;

namespace Meziantou.Framework.Analyzers.Assertions;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AwaitAssertionCodeFixProvider))]
public sealed class AwaitAssertionCodeFixProvider : AwaitExpressionCodeFixProviderBase
{
    public override ImmutableArray<string> FixableDiagnosticIds => [RuleIdentifiers.AwaitAssertionDiagnosticId];

    private protected override string Title => "Await the assertion";
}
