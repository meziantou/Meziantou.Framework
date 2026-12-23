using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.Assertions;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class IsTypeAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Descriptor = new(
        id: RuleIdentifiers.IsTypeInvalidTypeDiagnosticId,
        title: "Do not use Assert.IsType or Assert.IsNotType with static or abstract types",
        messageFormat: "{0}",
        category: "Assertions",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(context =>
        {
            var assertType = context.Compilation.GetTypeByMetadataName(AssertionsAnalyzerHelpers.AssertMetadataName);
            if (assertType is null)
                return;

            context.RegisterOperationAction(context => Analyze(context, assertType), OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol assertType)
    {
        var invocationOperation = (IInvocationOperation)context.Operation;
        if (!IsTypeAnalyzerCommon.TryGetMatch(invocationOperation, assertType, out var match))
            return;

        var methodName = invocationOperation.TargetMethod.Name;
        var message = match.IsStatic
            ? $"Type '{match.ExpectedType.ToDisplayString()}' is static and cannot be used with Assert.{methodName}"
            : $"Type '{match.ExpectedType.ToDisplayString()}' is abstract and cannot be used with Assert.{methodName}. Use Assert.{match.AssertionMethodName} instead";
        context.ReportDiagnostic(Descriptor, invocationOperation, message);
    }
}
