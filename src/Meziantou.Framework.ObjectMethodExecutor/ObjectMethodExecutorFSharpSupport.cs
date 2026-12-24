using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

/// <summary>
/// Helper for converting F# async values to their BCL analogues.
/// </summary>
/// <remarks>
/// The main design goal here is to avoid taking a compile-time dependency on
/// FSharp.Core.dll, because non-F# applications wouldn't use it. So all the references
/// to FSharp types have to be constructed dynamically at runtime.
/// </remarks>
internal static class ObjectMethodExecutorFSharpSupport
{
    private const string FSharpAsyncGenericTypeName = "Microsoft.FSharp.Control.FSharpAsync`1";
    private const string FSharpAsyncTypeName = "Microsoft.FSharp.Control.FSharpAsync";
    private const string FSharpUnitTypeName = "Microsoft.FSharp.Core.Unit";
    private const string FSharpOptionTypeName = "Microsoft.FSharp.Core.FSharpOption`1";

    // A process can load several copies of FSharp.Core, for instance one per AssemblyLoadContext. The table does not keep the
    // assemblies alive, so it does not prevent a collectible AssemblyLoadContext from being unloaded.
    private static readonly ConditionalWeakTable<Assembly, FSharpCoreMembers> FSharpCoreMembersCache = [];

    /// <summary>
    /// Builds a <see cref="LambdaExpression"/> converting a value of a closed <c>FSharpAsync&lt;T&gt;</c> type to a
    /// <see cref="Task{TResult}"/>, or to a <see cref="Task"/> when <c>T</c> is <c>FSharp.Core.Unit</c>.
    /// </summary>
    /// <param name="possibleFSharpAsyncType">The type that may be a closed <c>FSharpAsync&lt;T&gt;</c> type.</param>
    /// <param name="coerceToAwaitableExpression">The conversion, when <paramref name="possibleFSharpAsyncType"/> is a closed <c>FSharpAsync&lt;T&gt;</c> type.</param>
    /// <param name="awaitableType">The type of the value the conversion returns.</param>
    /// <returns><see langword="true"/> if <paramref name="possibleFSharpAsyncType"/> is a closed <c>FSharpAsync&lt;T&gt;</c> type.</returns>
    [UnconditionalSuppressMessage("Trimmer", "IL2060", Justification = "Reflecting over the async FSharpAsync<> contract.")]
    [RequiresDynamicCode("Coercing FSharpAsync<T> to Task<T> constructs generic types and methods at runtime.")]
    public static bool TryBuildCoercerFromFSharpAsyncToAwaitable(
        Type possibleFSharpAsyncType,
        [NotNullWhen(true)] out Expression? coerceToAwaitableExpression,
        [NotNullWhen(true)] out Type? awaitableType)
    {
        var methodReturnGenericType = possibleFSharpAsyncType.IsGenericType
            ? possibleFSharpAsyncType.GetGenericTypeDefinition()
            : null;

        if (!TryGetFSharpCoreMembers(methodReturnGenericType, FSharpAsyncGenericTypeName, out var fsharpCoreMembers))
        {
            coerceToAwaitableExpression = null;
            awaitableType = null;
            return false;
        }

        var awaiterResultType = possibleFSharpAsyncType.GetGenericArguments().Single();
        awaitableType = typeof(Task<>).MakeGenericType(awaiterResultType);

        // coerceToAwaitableExpression = (FSharpAsync<TResult> fsharpAsync) =>
        // {
        //     return FSharpAsync.StartAsTask<TResult>(
        //         fsharpAsync,
        //         FSharpOption<TaskCreationOptions>.None,
        //         FSharpOption<CancellationToken>.None);
        // };
        var startAsTaskClosedMethod = fsharpCoreMembers.AsyncStartAsTaskGenericMethod
            .MakeGenericMethod(awaiterResultType);
        var coerceToAwaitableParam = Expression.Parameter(possibleFSharpAsyncType);
        var startAsTaskCall = Expression.Call(
            startAsTaskClosedMethod,
            coerceToAwaitableParam,
            Expression.MakeMemberAccess(expression: null, fsharpCoreMembers.OptionOfTaskCreationOptionsNoneProperty),
            Expression.MakeMemberAccess(expression: null, fsharpCoreMembers.OptionOfCancellationTokenNoneProperty));

        // An Async<unit> becomes a Task, not a Task<unit>
        Expression body = TryBuildCoercerFromUnitAwaitableToVoidAwaitable(awaitableType, out var coercerExpression, out var nonGenericAwaitableType)
            ? Expression.Invoke(coercerExpression, startAsTaskCall)
            : startAsTaskCall;

        coerceToAwaitableExpression = Expression.Lambda(body, coerceToAwaitableParam);
        if (nonGenericAwaitableType is not null)
        {
            awaitableType = nonGenericAwaitableType;
        }

        return true;
    }

    /// <summary>
    /// Builds a <see cref="LambdaExpression"/> converting a <c>Task&lt;unit&gt;</c> or a <c>ValueTask&lt;unit&gt;</c> to a
    /// <see cref="Task"/> or a <see cref="ValueTask"/>, which have no result.
    /// </summary>
    /// <param name="genericAwaitableType">The generic awaitable type to convert.</param>
    /// <param name="coercerExpression">The conversion, when <paramref name="genericAwaitableType"/> is <c>Task&lt;unit&gt;</c> or <c>ValueTask&lt;unit&gt;</c>.</param>
    /// <param name="nonGenericAwaitableType">The <see cref="Task"/> or <see cref="ValueTask"/> type the conversion returns.</param>
    /// <returns><see langword="true"/> if <paramref name="genericAwaitableType"/> is <c>Task&lt;unit&gt;</c> or <c>ValueTask&lt;unit&gt;</c>.</returns>
    [UnconditionalSuppressMessage("Trimmer", "IL2060", Justification = "Reflecting over FSharp.Core.Unit.")]
    [RequiresDynamicCode("Coercing ValueTask<unit> to ValueTask constructs generic methods at runtime.")]
    public static bool TryBuildCoercerFromUnitAwaitableToVoidAwaitable(
        Type genericAwaitableType,
        [NotNullWhen(true)] out Expression? coercerExpression,
        [NotNullWhen(true)] out Type? nonGenericAwaitableType)
    {
        if (genericAwaitableType.IsGenericType && TryGetFSharpCoreMembers(genericAwaitableType.GetGenericArguments()[0], FSharpUnitTypeName, out _))
        {
            var typeDefinition = genericAwaitableType.GetGenericTypeDefinition();
            if (typeDefinition == typeof(Task<>))
            {
                // (Task<unit> task) => (Task)task
                var taskParameter = Expression.Parameter(genericAwaitableType);
                coercerExpression = Expression.Lambda(Expression.Convert(taskParameter, typeof(Task)), taskParameter);
                nonGenericAwaitableType = typeof(Task);
                return true;
            }

            if (typeDefinition == typeof(ValueTask<>))
            {
                // (ValueTask<unit> valueTask) => ConvertValueTaskOfTToValueTask(valueTask)
                var valueTaskParameter = Expression.Parameter(genericAwaitableType);
                var conversionMethod = typeof(ObjectMethodExecutorFSharpSupport)
                    .GetMethod(nameof(ConvertValueTaskOfTToValueTask), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(genericAwaitableType.GetGenericArguments());
                coercerExpression = Expression.Lambda(Expression.Call(conversionMethod, valueTaskParameter), valueTaskParameter);
                nonGenericAwaitableType = typeof(ValueTask);
                return true;
            }
        }

        coercerExpression = null;
        nonGenericAwaitableType = null;
        return false;
    }

    /// <summary>Gets the members of the FSharp.Core assembly that defines a type, when the type has the expected name.</summary>
    [RequiresDynamicCode("Coercing FSharpAsync<T> to Task<T> constructs generic types and methods at runtime.")]
    private static bool TryGetFSharpCoreMembers(Type? possibleFSharpType, string fsharpTypeName, [NotNullWhen(true)] out FSharpCoreMembers? members)
    {
        members = null;
        if (possibleFSharpType is null || !string.Equals(possibleFSharpType.FullName, fsharpTypeName, StringComparison.Ordinal))
            return false;

        var assembly = possibleFSharpType.Assembly;
        if (FSharpCoreMembersCache.TryGetValue(assembly, out members))
            return true;

        members = FindFSharpCoreMembers(assembly);
        if (members is null)
            return false;

        // Another thread can have added the same members
        FSharpCoreMembersCache.AddOrUpdate(assembly, members);
        return true;
    }

    [UnconditionalSuppressMessage("Trimmer", "IL2026", Justification = "Reflecting over the async FSharpAsync<> contract")]
    [UnconditionalSuppressMessage("Trimmer", "IL2055", Justification = "Reflecting over the async FSharpAsync<> contract")]
    [UnconditionalSuppressMessage("Trimmer", "IL2072", Justification = "Reflecting over the async FSharpAsync<> contract")]
    [RequiresDynamicCode("Coercing FSharpAsync<T> to Task<T> constructs generic types and methods at runtime.")]
    private static FSharpCoreMembers? FindFSharpCoreMembers(Assembly assembly)
    {
        var fsharpOptionType = assembly.GetType(FSharpOptionTypeName);
        var fsharpAsyncType = assembly.GetType(FSharpAsyncTypeName);
        var fsharpAsyncGenericType = assembly.GetType(FSharpAsyncGenericTypeName);

        if (fsharpOptionType is null || fsharpAsyncType is null || fsharpAsyncGenericType is null)
            return null;

        // Get a reference to FSharpOption<TaskCreationOptions>.None
        var fsharpOptionOfTaskCreationOptionsType = fsharpOptionType.MakeGenericType(typeof(TaskCreationOptions));
        var optionOfTaskCreationOptionsNoneProperty = fsharpOptionOfTaskCreationOptionsType.GetRuntimeProperty("None");

        // Get a reference to FSharpOption<CancellationToken>.None
        var fsharpOptionOfCancellationTokenType = fsharpOptionType.MakeGenericType(typeof(CancellationToken));
        var optionOfCancellationTokenNoneProperty = fsharpOptionOfCancellationTokenType.GetRuntimeProperty("None");

        if (optionOfTaskCreationOptionsNoneProperty is null || optionOfCancellationTokenNoneProperty is null)
            return null;

        // Get a reference to FSharpAsync.StartAsTask<>
        var fsharpAsyncMethods = fsharpAsyncType.GetRuntimeMethods().Where(m => m.Name == "StartAsTask");
        foreach (var candidateMethodInfo in fsharpAsyncMethods)
        {
            var parameters = candidateMethodInfo.GetParameters();
            if (parameters.Length == 3
                && TypesHaveSameIdentity(parameters[0].ParameterType, fsharpAsyncGenericType)
                && parameters[1].ParameterType == fsharpOptionOfTaskCreationOptionsType
                && parameters[2].ParameterType == fsharpOptionOfCancellationTokenType)
            {
                // This really does look like the correct method (and hence assembly).
                return new FSharpCoreMembers(candidateMethodInfo, optionOfTaskCreationOptionsNoneProperty, optionOfCancellationTokenNoneProperty);
            }
        }

        return null;
    }

    private static bool TypesHaveSameIdentity(Type type1, Type type2)
    {
        return type1.Assembly == type2.Assembly
            && string.Equals(type1.Namespace, type2.Namespace, StringComparison.Ordinal)
            && string.Equals(type1.Name, type2.Name, StringComparison.Ordinal);
    }

    private static async ValueTask ConvertValueTaskOfTToValueTask<T>(ValueTask<T> valueTask) => await valueTask.ConfigureAwait(false);

    private sealed record FSharpCoreMembers(MethodInfo AsyncStartAsTaskGenericMethod, PropertyInfo OptionOfTaskCreationOptionsNoneProperty, PropertyInfo OptionOfCancellationTokenNoneProperty);
}
