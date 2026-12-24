using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.Assertions;

/// <summary>
/// Reports a task passed as the value of an assertion that a task always satisfies, such as
/// <c>Assert.NotNull(GetValueAsync())</c>: the <c>await</c> is missing.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AwaitAssertedValueAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Descriptor = new(
        id: RuleIdentifiers.AwaitAssertedValueDiagnosticId,
        title: "Await the value passed to the assertion",
        messageFormat: "The assertion checks the returned {0} instead of its result, so it always succeeds",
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
            if (assertType is null || !AwaitAssertionAnalyzerCommon.TryCreateSymbols(context.Compilation, out var symbols))
                return;

            context.RegisterOperationAction(context => Analyze(context, assertType, symbols.Value), OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol assertType, AwaitAssertionAnalyzerCommon.Symbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod is not { IsStatic: true, Name: "NotNull" or "NotEqual" or "NotSame" or "IsNotType" } targetMethod ||
            !SymbolEqualityComparer.Default.Equals(targetMethod.ContainingType, assertType))
        {
            return;
        }

        var actual = GetArgument(invocation, "actual");
        if (actual is null)
            return;

        var expected = GetArgument(invocation, "expected");
        switch (targetMethod.Name)
        {
            // The method says that it may return null instead of a task
            case "NotNull" when actual is IInvocationOperation { TargetMethod.ReturnType.NullableAnnotation: NullableAnnotation.Annotated }:
                return;

            // The type of the task is the subject of the test
            case "IsNotType" when IsAboutTaskType(invocation, symbols):
                return;

            // The tasks themselves are compared
            case "NotEqual" or "NotSame" when IsStoredTask(expected, symbols) || IsStoredTask(actual, symbols):
                return;

            // The assertion fails when the two calls return the same task, such as a cached one. A ValueTask is boxed, so it is never the same object.
            case "NotSame" when IsTaskInstance(expected, symbols) && IsTaskInstance(actual, symbols):
                return;
        }

        ReportTask(context, expected, symbols);
        ReportTask(context, actual, symbols);
    }

    private static IOperation? GetArgument(IInvocationOperation invocation, string parameterName)
        => invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Name == parameterName)?.Value.UnwrapImplicitConversions();

    private static bool IsStoredTask(IOperation? operation, AwaitAssertionAnalyzerCommon.Symbols symbols)
        => operation is not IInvocationOperation && AwaitAssertionAnalyzerCommon.IsTaskLike(operation?.Type, symbols);

    private static bool IsTaskInstance(IOperation? operation, AwaitAssertionAnalyzerCommon.Symbols symbols)
    {
        for (var type = operation?.Type; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, symbols.TaskType))
                return true;
        }

        return false;
    }

    private static bool IsAboutTaskType(IInvocationOperation invocation, AwaitAssertionAnalyzerCommon.Symbols symbols)
    {
        var expectedType = invocation.TargetMethod.TypeArguments is [var typeArgument]
            ? typeArgument
            : (GetArgument(invocation, "expectedType") as ITypeOfOperation)?.TypeOperand;

        return AwaitAssertionAnalyzerCommon.IsTaskLike(expectedType, symbols);
    }

    private static void ReportTask(OperationAnalysisContext context, IOperation? operation, AwaitAssertionAnalyzerCommon.Symbols symbols)
    {
        // A task stored in a variable can be the subject of the test
        if (operation is IInvocationOperation { Type: { } type } && AwaitAssertionAnalyzerCommon.IsTaskLike(type, symbols))
        {
            context.ReportDiagnostic(Descriptor, operation, type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        }
    }
}
