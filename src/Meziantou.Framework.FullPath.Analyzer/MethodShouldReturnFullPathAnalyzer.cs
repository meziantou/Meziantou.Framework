using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Meziantou.Framework.Roslyn;

namespace Meziantou.Framework.Analyzers.FullPath;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MethodShouldReturnFullPathAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Descriptor = new(
        id: FullPathAnalyzerCommon.MethodShouldReturnFullPathDiagnosticId,
        title: "Return FullPath instead of string",
        messageFormat: "Method '{0}' returns FullPath values and should return FullPath instead of string",
        category: "FullPath",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];

    public override void Initialize(AnalysisContext context)
    {
        // Generated code can use a method as a delegate. Nothing is reported on the generated code itself.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(context =>
        {
            var analyzerContext = new FullPathContext(context.Compilation);
            if (!analyzerContext.IsValid)
                return;

            var candidates = new ConcurrentQueue<IMethodSymbol>();
            var methodsUsedAsDelegate = new ConcurrentQueue<IMethodSymbol>();

            context.RegisterOperationBlockAction(context => AnalyzeOperationBlock(context, analyzerContext, candidates));
            context.RegisterOperationAction(context => AnalyzeLocalFunction(context, analyzerContext, candidates), OperationKind.LocalFunction);
            context.RegisterOperationAction(context => methodsUsedAsDelegate.Enqueue(GetDefinition(((IMethodReferenceOperation)context.Operation).Method)), OperationKind.MethodReference);
            context.RegisterCompilationEndAction(context =>
            {
                // A method that returns a FullPath cannot be converted to Func<string>
                var excludedMethods = new HashSet<ISymbol>(methodsUsedAsDelegate, SymbolEqualityComparer.Default);
                foreach (var candidate in candidates)
                {
                    if (!excludedMethods.Contains(GetDefinition(candidate)))
                    {
                        ReportDiagnostic(context, candidate);
                    }
                }
            });
        });
    }

    /// <summary>Returns the symbol shared by the usages and by the body of a method, which can be generic or partial.</summary>
    private static IMethodSymbol GetDefinition(IMethodSymbol methodSymbol)
    {
        var definition = methodSymbol.OriginalDefinition;
        return definition.PartialDefinitionPart ?? definition;
    }

    private static void AnalyzeOperationBlock(OperationBlockAnalysisContext context, FullPathContext analyzerContext, ConcurrentQueue<IMethodSymbol> candidates)
    {
        if (context.OwningSymbol is not IMethodSymbol methodSymbol)
            return;

        // The return type of a conversion operator is its purpose
        if (methodSymbol.MethodKind is MethodKind.LocalFunction or MethodKind.Conversion)
            return;

        // Accessors are reported by PropertyShouldReturnFullPathAnalyzer, which points at the property itself
        if (methodSymbol.AssociatedSymbol is not null)
            return;

        if (methodSymbol.ReturnType.SpecialType != SpecialType.System_String)
            return;

        if (!methodSymbol.CanChangeDeclaredType())
            return;

        var hasReturnValue = false;
        var allReturnsAreFullPath = true;
        foreach (var operationBlock in context.OperationBlocks)
        {
            analyzerContext.AnalyzeReturnOperations(operationBlock, ref hasReturnValue, ref allReturnsAreFullPath);
        }

        if (!hasReturnValue && context.OperationBlocks.Length == 1 && context.OperationBlocks[0] is not IBlockOperation)
        {
            hasReturnValue = true;
            allReturnsAreFullPath &= analyzerContext.IsFullPathType(context.OperationBlocks[0]);
        }

        if (!hasReturnValue || !allReturnsAreFullPath)
            return;

        candidates.Enqueue(methodSymbol);
    }

    private static void AnalyzeLocalFunction(OperationAnalysisContext context, FullPathContext analyzerContext, ConcurrentQueue<IMethodSymbol> candidates)
    {
        var localFunctionOperation = (ILocalFunctionOperation)context.Operation;
        if (localFunctionOperation.Symbol.ReturnType.SpecialType != SpecialType.System_String)
            return;

        var hasReturnValue = false;
        var allReturnsAreFullPath = true;
        if (localFunctionOperation.Body is not null)
        {
            analyzerContext.AnalyzeReturnOperations(localFunctionOperation.Body, ref hasReturnValue, ref allReturnsAreFullPath);
        }

        if (!hasReturnValue || !allReturnsAreFullPath)
            return;

        candidates.Enqueue(localFunctionOperation.Symbol);
    }

    private static void ReportDiagnostic(DiagnosticReporter reporter, IMethodSymbol methodSymbol)
    {
        var location = methodSymbol.GetFirstSourceLocation();
        if (location is null)
            return;

        reporter.ReportDiagnostic(Descriptor, location, [methodSymbol.Name]);
    }
}
