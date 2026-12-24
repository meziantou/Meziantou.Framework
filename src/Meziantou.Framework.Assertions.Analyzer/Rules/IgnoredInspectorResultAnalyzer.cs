using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.Assertions;

/// <summary>
/// Reports a predicate passed as an inspector of <c>Assert.Collection</c>, such as <c>x =&gt; IsValid(x)</c>. The lambda
/// converts to <see cref="System.Action{T}"/>, so its result is ignored and the assertion checks nothing.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class IgnoredInspectorResultAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Descriptor = new(
        id: RuleIdentifiers.IgnoredInspectorResultDiagnosticId,
        title: "Do not pass a predicate to Assert.Collection",
        messageFormat: "Assert.Collection ignores the result of this lambda, so it checks nothing. Use an assertion such as Assert.True in the lambda.",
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

            context.RegisterOperationAction(context => Analyze(context, assertType), OperationKind.Argument);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol assertType)
    {
        var argument = (IArgumentOperation)context.Operation;
        if (argument.Parent is not IInvocationOperation { TargetMethod: { IsStatic: true, Name: "Collection" } targetMethod } ||
            !SymbolEqualityComparer.Default.Equals(targetMethod.ContainingType, assertType))
        {
            return;
        }

        foreach (var delegateCreation in AwaitableDelegateAnalyzerCommon.GetDelegateCreations(argument.Value))
        {
            if (delegateCreation is { Target: IAnonymousFunctionOperation { Symbol: { IsAsync: false, ReturnsVoid: true } } anonymousFunction } &&
                AwaitableDelegateAnalyzerCommon.GetResultOperations(anonymousFunction).Any(operation => IsIgnoredCondition(operation, assertType)))
            {
                context.ReportDiagnostic(Descriptor, delegateCreation);
            }
        }
    }

    private static bool IsIgnoredCondition(IOperation operation, INamedTypeSymbol assertType)
    {
        operation = operation.UnwrapImplicitConversions();
        if (operation.Type?.SpecialType is not SpecialType.System_Boolean)
            return false;

        return operation switch
        {
            // An assignment, including a discard, is a statement
            IAssignmentOperation => false,

            // Assert.Single(row) returns the item of the row
            IInvocationOperation invocation => !SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, assertType) && !IsCollectionUpdate(invocation.TargetMethod),
            _ => true,
        };
    }

    // The result of HashSet<T>.Add or List<T>.Remove is commonly ignored
    private static bool IsCollectionUpdate(IMethodSymbol method)
    {
        return method.Name is "Add" or "Remove" or "TryAdd" or "TryRemove" or "TryUpdate" &&
               method.ContainingType.AllInterfaces.Any(interfaceType => interfaceType.SpecialType is SpecialType.System_Collections_IEnumerable);
    }
}
