using System.Collections.Concurrent;
using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.FullPath;

/// <summary>
/// Reports parameters that are declared as <see cref="string"/> but only ever receive <c>FullPath</c> arguments.
/// </summary>
/// <remarks>
/// Only methods that are not visible outside of the assembly are considered, because every call site must be visible
/// in the compilation for the conclusion to hold.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ParameterShouldBeFullPathAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Descriptor = new(
        id: FullPathAnalyzerCommon.ParameterShouldBeFullPathDiagnosticId,
        title: "Declare the parameter as FullPath instead of string",
        messageFormat: "Parameter '{0}' only receives FullPath values and should be declared as FullPath instead of string",
        category: "FullPath",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];

    public override void Initialize(AnalysisContext context)
    {
        // Generated code can call the method with a string. Nothing is reported on the generated code itself.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(context =>
        {
            var analyzerContext = new FullPathContext(context.Compilation);
            if (!analyzerContext.IsValid)
                return;

            var internalsVisibleToAttribute = context.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.InternalsVisibleToAttribute");
            var hasFriendAssemblies = context.Compilation.Assembly.HasAttribute(internalsVisibleToAttribute, inherits: false);

            var candidateCache = new ConcurrentDictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
            // Operation actions only produce; the compilation end action is the single consumer. A queue avoids the
            // per-item node allocation of a bag and the lock-every-thread-local-list walk its enumeration does.
            var arguments = new ConcurrentQueue<ArgumentUsage>();
            var excludedMethods = new ConcurrentQueue<IMethodSymbol>();

            context.RegisterOperationAction(context => AnalyzeInvocation(context, analyzerContext, hasFriendAssemblies, candidateCache, arguments), OperationKind.Invocation);
            context.RegisterOperationAction(context => excludedMethods.Enqueue(((IMethodReferenceOperation)context.Operation).Method.OriginalDefinition), OperationKind.MethodReference);
            context.RegisterCompilationEndAction(context => Report(context, arguments, excludedMethods));
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        FullPathContext analyzerContext,
        bool hasFriendAssemblies,
        ConcurrentDictionary<ISymbol, bool> candidateCache,
        ConcurrentQueue<ArgumentUsage> arguments)
    {
        var invocationOperation = (IInvocationOperation)context.Operation;
        var targetMethod = invocationOperation.TargetMethod.OriginalDefinition;
        if (!candidateCache.GetOrAdd(targetMethod, static (_, arg) => IsCandidate(arg.targetMethod, arg.hasFriendAssemblies), (targetMethod, hasFriendAssemblies)))
            return;

        foreach (var argument in invocationOperation.Arguments)
        {
            if (argument.Parameter is not { } parameter || !IsCandidate(parameter))
                continue;

            arguments.Enqueue(new ArgumentUsage(targetMethod, parameter.Ordinal, analyzerContext.IsFullPathType(argument.Value)));
        }
    }

    private static void Report(CompilationAnalysisContext context, ConcurrentQueue<ArgumentUsage> arguments, ConcurrentQueue<IMethodSymbol> excludedMethods)
    {
        var excluded = new HashSet<ISymbol>(excludedMethods, SymbolEqualityComparer.Default);

        // For each parameter: null when never seen, true while every argument was a FullPath, false otherwise
        var states = new Dictionary<ISymbol, bool?[]>(SymbolEqualityComparer.Default);
        foreach (var argument in arguments)
        {
            if (excluded.Contains(argument.Method))
                continue;

            if (!states.TryGetValue(argument.Method, out var parameterStates))
            {
                parameterStates = new bool?[argument.Method.Parameters.Length];
                states.Add(argument.Method, parameterStates);
            }

            parameterStates[argument.Ordinal] = argument.IsFullPath && parameterStates[argument.Ordinal] is not false;
        }

        foreach (var state in states)
        {
            var method = (IMethodSymbol)state.Key;
            var parameterStates = state.Value;
            for (var i = 0; i < parameterStates.Length; i++)
            {
                if (parameterStates[i] is not true)
                    continue;

                var parameter = method.Parameters[i];
                var location = parameter.GetFirstSourceLocation();
                if (location is null)
                    continue;

                context.ReportDiagnostic(Descriptor, location, parameter.Name);
            }
        }
    }

    private static bool IsCandidate(IMethodSymbol methodSymbol, bool hasFriendAssemblies)
    {
        if (methodSymbol.MethodKind is not (MethodKind.Ordinary or MethodKind.LocalFunction))
            return false;

        // Every call site must be visible in the compilation
        if (methodSymbol.IsVisibleOutsideOfAssembly())
            return false;

        // The assemblies of the InternalsVisibleTo attributes can call the internal methods
        if (hasFriendAssemblies && !IsPrivate(methodSymbol))
            return false;

        if (!methodSymbol.ExplicitInterfaceImplementations.IsEmpty)
            return false;

        if (!methodSymbol.CanChangeDeclaredType())
            return false;

        return methodSymbol.GetFirstSourceLocation() is not null;
    }

    private static bool IsPrivate(IMethodSymbol methodSymbol)
    {
        if (methodSymbol.MethodKind is MethodKind.LocalFunction)
            return true;

        for (ISymbol? symbol = methodSymbol; symbol is IMethodSymbol or INamedTypeSymbol; symbol = symbol.ContainingType)
        {
            if (symbol.DeclaredAccessibility is Accessibility.Private || symbol is INamedTypeSymbol { IsFileLocal: true })
                return true;
        }

        return false;
    }

    private static bool IsCandidate(IParameterSymbol parameterSymbol)
    {
        if (parameterSymbol.Type.SpecialType != SpecialType.System_String)
            return false;

        if (parameterSymbol.RefKind is not RefKind.None)
            return false;

        // FullPath is a struct and cannot represent null
        if (parameterSymbol.NullableAnnotation is NullableAnnotation.Annotated)
            return false;

        // A params array is bound positionally and an optional parameter has a string default value
        return !parameterSymbol.IsParams && !parameterSymbol.IsOptional;
    }

    private readonly record struct ArgumentUsage(IMethodSymbol Method, int Ordinal, bool IsFullPath);
}
