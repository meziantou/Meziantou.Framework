using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

/// <summary>Provides a unified way to invoke synchronous and asynchronous methods via reflection.</summary>
/// <remarks>
/// <para>
/// This class creates optimized delegates for method invocation, avoiding repeated reflection overhead.
/// It supports both synchronous and asynchronous methods, including those returning Task, ValueTask,
/// or any custom awaitable type that implements the awaitable pattern.
/// </para>
/// </remarks>
/// <example>
/// Basic usage with synchronous and asynchronous methods:
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.ObjectMethodExecutor.Tests/ObjectMethodExecutorTests.cs" ref:region="ObjectMethodExecutor_Example" ref:dedent="true">
/// // Synchronous method
/// var replaceMethod = typeof(string).GetMethod(nameof(string.Replace), [typeof(string), typeof(string)])!;
/// var replaceExecutor = ObjectMethodExecutor.Create(replaceMethod);
/// Assert.Equal("Hello Universe", await InvokeAsync(replaceExecutor, "Hello World", ["World", "Universe"]));
///
/// // Asynchronous method
/// var readToEndMethod = typeof(StringReader).GetMethod(nameof(StringReader.ReadToEndAsync), Type.EmptyTypes)!;
/// var readToEndExecutor = ObjectMethodExecutor.Create(readToEndMethod);
/// using var reader = new StringReader("Hello");
/// Assert.Equal("Hello", await InvokeAsync(readToEndExecutor, reader, []));
///
/// static async Task&lt;object?&gt; InvokeAsync(ObjectMethodExecutor executor, object instance, object?[] parameters)
/// {
///     if (executor.IsMethodAsync)
///     {
///         return await executor.ExecuteAsync(instance, parameters);
///     }
///     else
///     {
///         return executor.Execute(instance, parameters);
///     }
/// }
/// </code>
/// </example>
public sealed class ObjectMethodExecutor
{
    private const string RequiresUnreferencedCodeMessage = "ObjectMethodExecutor performs reflection on arbitrary types.";
    private const string RequiresDynamicCodeMessage = "ObjectMethodExecutor compiles expression trees and may construct generic types at runtime.";

    private readonly object?[]? _parameterDefaultValues;
    private readonly string _methodName;
    private readonly MethodExecutorAsync? _executorAsync;
    private readonly MethodExecutor? _executor;

    private static readonly ConstructorInfo ObjectMethodExecutorAwaitableConstructor =
        typeof(ObjectMethodExecutorAwaitable).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [
            typeof(object),                 // customAwaitable
            typeof(Func<object, object>),   // getAwaiterMethod
            typeof(Func<object, bool>),     // isCompletedMethod
            typeof(Func<object, object>),   // getResultMethod
            typeof(Action<object, Action>), // onCompletedMethod
            typeof(Action<object, Action>), // unsafeOnCompletedMethod
        ])!;

    private ObjectMethodExecutor(MethodInfo methodInfo)
    {
        ArgumentNullException.ThrowIfNull(methodInfo);

        MethodParameters = methodInfo.GetParameters();
        _methodName = $"{methodInfo.DeclaringType?.FullName}.{methodInfo.Name}";
        MethodReturnType = methodInfo.ReturnType;
    }

    [RequiresUnreferencedCode(RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(RequiresDynamicCodeMessage)]
    private ObjectMethodExecutor(MethodInfo methodInfo, TypeInfo targetTypeInfo, object?[]? parameterDefaultValues)
        : this(methodInfo)
    {
        ThrowIfSignatureIsNotSupported(methodInfo);

        var isAwaitable = CoercedAwaitableInfo.IsTypeAwaitable(MethodReturnType, out var coercedAwaitableInfo);

        IsMethodAsync = isAwaitable;

        // Upstream code may prefer to use the sync-executor even for async methods, because if it knows
        // that the result is a specific Task<T> where T is known, then it can directly cast to that type
        // and await it without the extra heap allocations involved in the _executorAsync code path.
        _executor = GetExecutor(methodInfo, targetTypeInfo);

        if (IsMethodAsync)
        {
            _executorAsync = GetExecutorAsync(methodInfo, targetTypeInfo, coercedAwaitableInfo);
        }
        else if (IsAsyncVoidMethod(methodInfo))
        {
            _executorAsync = GetAsyncVoidExecutorAsync(methodInfo);
        }
        else
        {
            _executorAsync = GetExecutorAsyncFromSync(_executor);
        }

        if (parameterDefaultValues is not null && parameterDefaultValues.Length != MethodParameters.Length)
            throw new ArgumentException($"Expected {MethodParameters.Length} default value(s) for '{methodInfo.Name}', but got {parameterDefaultValues.Length}", nameof(parameterDefaultValues));

        _parameterDefaultValues = parameterDefaultValues;
    }

    private ObjectMethodExecutor(MethodInfo methodInfo, bool isTrimAotCompatible)
        : this(methodInfo)
    {
        Debug.Assert(isTrimAotCompatible, "isTrimAotCompatible should always be true.");

        // The method is called through reflection, which does not wrap the exceptions it throws, as the compiled delegates do
        _executor = (target, parameters) => methodInfo.Invoke(target, BindingFlags.DoNotWrapExceptions, binder: null, parameters, culture: null);

        IsMethodAsync = IsTaskType(MethodReturnType, out var resultType);
        if (IsMethodAsync)
        {
            _executorAsync = GetExecutorAsyncTrimAotCompatible(_executor, MethodReturnType, resultType!);
        }
        else if (IsAsyncVoidMethod(methodInfo))
        {
            _executorAsync = GetAsyncVoidExecutorAsync(methodInfo);
        }
        else
        {
            _executorAsync = GetExecutorAsyncFromSync(_executor);
        }
    }

    private delegate ObjectMethodExecutorAwaitable MethodExecutorAsync(object? target, object?[]? parameters);

    private delegate object? MethodExecutor(object? target, object?[]? parameters);

    private delegate void VoidMethodExecutor(object? target, object?[]? parameters);

    private ParameterInfo[] MethodParameters { get; }

    private Type MethodReturnType { get; set; }

    /// <summary>Gets a value indicating whether the method returns an awaitable type.</summary>
    public bool IsMethodAsync { get; }

    /// <summary>Creates an executor for the specified method.</summary>
    /// <param name="methodInfo">The method to be invoked.</param>
    /// <returns>An <see cref="ObjectMethodExecutor"/> that can invoke the specified method.</returns>
    /// <exception cref="ArgumentException">The method has unspecified generic parameters, is an instance method of a ref struct, has a parameter whose type is a pointer or a ref struct, or returns a reference, a pointer or a ref struct.</exception>
    [RequiresUnreferencedCode(RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(RequiresDynamicCodeMessage)]
    public static ObjectMethodExecutor Create(MethodInfo methodInfo)
    {
        ArgumentNullException.ThrowIfNull(methodInfo);

        return Create(methodInfo, parameterDefaultValues: null);
    }

    /// <summary>Creates an executor for the specified method with parameter default values.</summary>
    /// <param name="methodInfo">The method to be invoked.</param>
    /// <param name="parameterDefaultValues">The default values for the method parameters, readable afterwards through <see cref="GetDefaultValueForParameter"/>. Must contain exactly one entry per parameter.</param>
    /// <returns>An <see cref="ObjectMethodExecutor"/> that can invoke the specified method.</returns>
    /// <exception cref="ArgumentException">The signature of the method is not supported, as described in <see cref="Create(MethodInfo)"/>, or <paramref name="parameterDefaultValues"/> does not contain one entry per method parameter.</exception>
    [RequiresUnreferencedCode(RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(RequiresDynamicCodeMessage)]
    public static ObjectMethodExecutor Create(MethodInfo methodInfo, object?[]? parameterDefaultValues)
    {
        ArgumentNullException.ThrowIfNull(methodInfo);

        if (methodInfo.DeclaringType == null)
            throw new ArgumentException("methodInfo.DeclaringType is null", nameof(methodInfo));

        return new ObjectMethodExecutor(methodInfo, methodInfo.DeclaringType.GetTypeInfo(), parameterDefaultValues);
    }

    /// <summary>Creates an executor for the specified method that is compatible with trimming and Native AOT.</summary>
    /// <remarks>
    /// <para>
    /// Unlike <see cref="Create(MethodInfo)"/>, the executor calls the method through reflection instead of compiling an
    /// expression tree, and <see cref="ExecuteAsync"/> awaits only <see cref="Task"/>, <see cref="Task{TResult}"/>,
    /// <see cref="ValueTask"/> and <see cref="ValueTask{TResult}"/>: a method that returns any other awaitable type, such
    /// as an F# <c>Async&lt;T&gt;</c>, is not asynchronous for this executor, and <see cref="ExecuteAsync"/> completes with the
    /// awaitable itself.
    /// </para>
    /// <para>
    /// The arguments follow the rules of <see cref="MethodBase.Invoke(object, object[])"/>, which are not the ones of
    /// <see cref="Create(MethodInfo)"/>: for instance, only this executor accepts an <see cref="int"/> for a <see cref="long"/>
    /// parameter. Pass values of the exact types of the parameters to get the same behavior with the two executors.
    /// </para>
    /// </remarks>
    /// <param name="methodInfo">The method to be invoked.</param>
    /// <returns>An <see cref="ObjectMethodExecutor"/> that can invoke the specified method.</returns>
    public static ObjectMethodExecutor CreateTrimAotCompatible(MethodInfo methodInfo)
    {
        ArgumentNullException.ThrowIfNull(methodInfo);

        return new ObjectMethodExecutor(methodInfo, isTrimAotCompatible: true);
    }

    /// <summary>
    /// Executes the configured method on <paramref name="target"/>. This can be used whether or not
    /// the configured method is asynchronous.
    /// </summary>
    /// <remarks>
    /// Even if the target method is asynchronous, it's desirable to invoke it using Execute rather than
    /// ExecuteAsync if you know at compile time what the return type is, because then you can directly
    /// "await" that value (via a cast), and then the generated code will be able to reference the
    /// resulting awaitable as a value-typed variable. If you use ExecuteAsync instead, the generated
    /// code will have to treat the resulting awaitable as a boxed object, because it doesn't know at
    /// compile time what type it would be.
    /// </remarks>
    /// <param name="target">The object whose method is to be executed.</param>
    /// <param name="parameters">
    /// Parameters to pass to the method. <see langword="null"/> gives the default value of a parameter of a value type. When
    /// the method returns, the entries of the by-reference parameters contain the new values.
    /// </param>
    /// <returns>The method return value.</returns>
    /// <exception cref="ArgumentException"><paramref name="parameters"/> does not contain one entry per method parameter.</exception>
    public object? Execute(object? target, object?[]? parameters)
    {
        ValidateParameters(parameters);

        Debug.Assert(_executor is not null, "Sync execution is not supported.");
        return _executor(target, parameters);
    }

    /// <summary>
    /// Executes the configured method on <paramref name="target"/>.
    /// </summary>
    /// <remarks>
    /// If you don't know at compile time the type of the method's returned awaitable, you can use ExecuteAsync,
    /// which supplies an awaitable-of-object. This always works, but can incur several extra heap allocations
    /// as compared with using Execute and then using "await" on the result value typecasted to the known
    /// awaitable type. The possible extra heap allocations are for:
    ///
    /// 1. The custom awaitable (though usually there's a heap allocation for this anyway, since normally
    ///    it's a reference type, and you normally create a new instance per call).
    /// 2. The custom awaiter (whether or not it's a value type, since if it's not, you need a new instance
    ///    of it, and if it is, it will have to be boxed so the calling code can reference it as an object).
    /// 3. The async result value, if it's a value type (it has to be boxed as an object, since the calling
    ///    code doesn't know what type it's going to be).
    /// </remarks>
    /// <param name="target">The object whose method is to be executed.</param>
    /// <param name="parameters">
    /// Parameters to pass to the method. <see langword="null"/> gives the default value of a parameter of a value type. When
    /// the method returns, the entries of the by-reference parameters contain the new values.
    /// </param>
    /// <returns>An object that you can "await" to get the method return value.</returns>
    /// <exception cref="ArgumentException"><paramref name="parameters"/> does not contain one entry per method parameter.</exception>
    /// <exception cref="InvalidOperationException">The configured method is an <c>async void</c> method, which cannot be awaited. Use <see cref="Execute"/> instead.</exception>
    public ObjectMethodExecutorAwaitable ExecuteAsync(object? target, object?[]? parameters)
    {
        ValidateParameters(parameters);

        Debug.Assert(_executorAsync is not null, "Async execution is not supported.");
        return _executorAsync(target, parameters);
    }

    /// <summary>Gets the default value supplied for the parameter at <paramref name="index"/>.</summary>
    /// <remarks>
    /// Callers use this to build the <c>parameters</c> array passed to <see cref="Execute"/> or
    /// <see cref="ExecuteAsync"/> when they have no value of their own for a parameter. The executor
    /// itself never consults these values.
    /// </remarks>
    /// <param name="index">The zero-based index of the parameter.</param>
    /// <returns>The default value supplied for that parameter when the executor was created.</returns>
    /// <exception cref="InvalidOperationException">No parameter default values were supplied to <see cref="Create(MethodInfo, object[])"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not less than the number of parameters.</exception>
    public object? GetDefaultValueForParameter(int index)
    {
        if (_parameterDefaultValues is null)
            throw new InvalidOperationException($"Cannot call {nameof(GetDefaultValueForParameter)}, because no parameter default values were supplied.");

        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, MethodParameters.Length);

        return _parameterDefaultValues[index];
    }

    [RequiresUnreferencedCode(RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(RequiresDynamicCodeMessage)]
    private static MethodExecutor GetExecutor(MethodInfo methodInfo, TypeInfo targetTypeInfo)
    {
        // Parameters to executor
        var targetParameter = Expression.Parameter(typeof(object), "target");
        var parametersParameter = Expression.Parameter(typeof(object?[]), "parameters");

        // methodCall is "((Ttarget) target) method((T0) parameters[0], (T1) parameters[1], ...)"
        var methodCall = GetMethodCallExpression(methodInfo, targetTypeInfo, targetParameter, parametersParameter);

        // Create function
        if (methodCall.Type == typeof(void))
        {
            var lambda = Expression.Lambda<VoidMethodExecutor>(methodCall, targetParameter, parametersParameter);
            var voidExecutor = lambda.Compile();
            return WrapVoidMethod(voidExecutor);
        }
        else
        {
            // must coerce methodCall to match ActionExecutor signature
            var castMethodCall = Expression.Convert(methodCall, typeof(object));
            var lambda = Expression.Lambda<MethodExecutor>(castMethodCall, targetParameter, parametersParameter);
            return lambda.Compile();
        }
    }

    private static Expression GetMethodCallExpression(MethodInfo methodInfo, TypeInfo targetTypeInfo, ParameterExpression targetParameter, ParameterExpression parametersParameter)
    {
        var paramInfos = methodInfo.GetParameters();
        var arguments = new List<Expression>(paramInfos.Length);
        var variables = new List<ParameterExpression>();
        var assignments = new List<Expression>();
        var copyBacks = new List<Expression>();
        for (var i = 0; i < paramInfos.Length; i++)
        {
            var parameterType = paramInfos[i].ParameterType;
            var index = Expression.Constant(i);
            if (!parameterType.IsByRef)
            {
                arguments.Add(GetArgumentExpression(parametersParameter, index, parameterType));
                continue;
            }

            // The method gets a reference to a local variable. The value of the variable is copied to the array once the
            // method returns, for "in" parameters too. This matches what MethodInfo.Invoke does.
            var elementType = parameterType.GetElementType()!;
            var variable = Expression.Variable(elementType);
            variables.Add(variable);
            assignments.Add(Expression.Assign(variable, GetArgumentExpression(parametersParameter, index, elementType)));
            copyBacks.Add(Expression.Assign(Expression.ArrayAccess(parametersParameter, index), Expression.Convert(variable, typeof(object))));
            arguments.Add(variable);
        }

        var methodCall = methodInfo.IsStatic
            ? Expression.Call(methodInfo, arguments)
            : Expression.Call(GetTargetExpression(targetParameter, targetTypeInfo), methodInfo, arguments);

        if (variables.Count == 0)
            return methodCall;

        if (methodCall.Type == typeof(void))
            return Expression.Block(typeof(void), variables, [.. assignments, methodCall, .. copyBacks]);

        var result = Expression.Variable(methodCall.Type);
        return Expression.Block([.. variables, result], [.. assignments, Expression.Assign(result, methodCall), .. copyBacks, result]);
    }

    private static Expression GetArgumentExpression(ParameterExpression parametersParameter, ConstantExpression index, Type type)
    {
        var value = Expression.ArrayIndex(parametersParameter, index);
        var convertedValue = Expression.Convert(value, type);
        if (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null)
            return convertedValue;

        // Unboxing null throws a NullReferenceException that looks like a bug of the called method. As MethodInfo.Invoke
        // does, null gives the default value of the type.
        return Expression.Condition(Expression.ReferenceEqual(value, Expression.Constant(null)), Expression.Default(type), convertedValue);
    }

    private static void ThrowIfSignatureIsNotSupported(MethodInfo methodInfo)
    {
        var methodName = $"{methodInfo.DeclaringType?.FullName}.{methodInfo.Name}";
        if (methodInfo.ContainsGenericParameters)
            throw new ArgumentException($"'{methodName}' is not supported because it has generic parameters that are not specified", nameof(methodInfo));

        if (!methodInfo.IsStatic && methodInfo.DeclaringType is { IsByRefLike: true })
            throw new ArgumentException($"'{methodName}' is not supported because it is an instance method of a ref struct", nameof(methodInfo));

        foreach (var parameter in methodInfo.GetParameters())
        {
            var parameterType = parameter.ParameterType;
            if (!CanBeConvertedToObject(parameterType.IsByRef ? parameterType.GetElementType()! : parameterType))
                throw new ArgumentException($"'{methodName}' is not supported because the type of the parameter '{parameter.Name}' (position {parameter.Position}), '{parameterType}', is a pointer or a ref struct", nameof(methodInfo));
        }

        if (methodInfo.ReturnType.IsByRef || !CanBeConvertedToObject(methodInfo.ReturnType))
            throw new ArgumentException($"'{methodName}' is not supported because its return type, '{methodInfo.ReturnType}', is a reference, a pointer or a ref struct", nameof(methodInfo));

        static bool CanBeConvertedToObject(Type type) => !type.IsPointer && !type.IsFunctionPointer && !type.IsByRefLike;
    }

    private static MethodExecutor WrapVoidMethod(VoidMethodExecutor executor)
    {
        return delegate (object? target, object?[]? parameters)
        {
            executor(target, parameters);
            return null;
        };
    }

    private static UnaryExpression GetTargetExpression(ParameterExpression targetParameter, TypeInfo targetTypeInfo)
    {
        var targetType = targetTypeInfo.AsType();

        // For a value type, Expression.Convert emits "unbox.any", which copies the struct out of the box.
        // A method that mutates the receiver would then mutate that copy and the caller would observe
        // nothing. Expression.Unbox emits "unbox", which yields a managed pointer into the boxed data, so
        // mutations are applied in place. This matches what MethodInfo.Invoke does.
        return targetType.IsValueType
            ? Expression.Unbox(targetParameter, targetType)
            : Expression.Convert(targetParameter, targetType);
    }

    [RequiresUnreferencedCode(RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(RequiresDynamicCodeMessage)]
    private static MethodExecutorAsync GetExecutorAsync(
        MethodInfo methodInfo,
        TypeInfo targetTypeInfo,
        CoercedAwaitableInfo coercedAwaitableInfo)
    {
        // Parameters to executor
        var targetParameter = Expression.Parameter(typeof(object), "target");
        var parametersParameter = Expression.Parameter(typeof(object[]), "parameters");

        // methodCall is "((Ttarget) target) method((T0) parameters[0], (T1) parameters[1], ...)"
        var methodCall = GetMethodCallExpression(methodInfo, targetTypeInfo, targetParameter, parametersParameter);

        // Using the method return value, construct an ObjectMethodExecutorAwaitable based on
        // the info we have about its implementation of the awaitable pattern. Note that all
        // the funcs/actions we construct here are precompiled, so that only one instance of
        // each is preserved throughout the lifetime of the ObjectMethodExecutor.

        // var getAwaiterFunc = (object awaitable) =>
        //     (object)((CustomAwaitableType)awaitable).GetAwaiter();
        var customAwaitableParam = Expression.Parameter(typeof(object), "awaitable");
        var awaitableInfo = coercedAwaitableInfo.AwaitableInfo;
        var postCoercionMethodReturnType = coercedAwaitableInfo.CoercerResultType ?? methodInfo.ReturnType;
        var getAwaiterFunc = Expression.Lambda<Func<object, object>>(
            Expression.Convert(
                Expression.Call(
                    Expression.Convert(customAwaitableParam, postCoercionMethodReturnType),
                    awaitableInfo.GetAwaiterMethod),
                typeof(object)),
            customAwaitableParam).Compile();

        // var isCompletedFunc = (object awaiter) =>
        //     ((CustomAwaiterType)awaiter).IsCompleted;
        var isCompletedParam = Expression.Parameter(typeof(object), "awaiter");
        var isCompletedFunc = Expression.Lambda<Func<object, bool>>(
            Expression.MakeMemberAccess(
                Expression.Convert(isCompletedParam, awaitableInfo.AwaiterType),
                awaitableInfo.AwaiterIsCompletedProperty),
            isCompletedParam).Compile();

        var getResultParam = Expression.Parameter(typeof(object), "awaiter");
        Func<object, object> getResultFunc;
        if (awaitableInfo.ResultType == typeof(void))
        {
            // var getResultFunc = (object awaiter) =>
            // {
            //     ((CustomAwaiterType)awaiter).GetResult(); // We need to invoke this to surface any exceptions
            //     return (object)null;
            // };
            getResultFunc = Expression.Lambda<Func<object, object>>(
                Expression.Block(
                    Expression.Call(
                        Expression.Convert(getResultParam, awaitableInfo.AwaiterType),
                        awaitableInfo.AwaiterGetResultMethod),
                    Expression.Constant(null)
                ),
                getResultParam).Compile();
        }
        else
        {
            // var getResultFunc = (object awaiter) =>
            //     (object)((CustomAwaiterType)awaiter).GetResult();
            getResultFunc = Expression.Lambda<Func<object, object>>(
                Expression.Convert(
                    Expression.Call(
                        Expression.Convert(getResultParam, awaitableInfo.AwaiterType),
                        awaitableInfo.AwaiterGetResultMethod),
                    typeof(object)),
                getResultParam).Compile();
        }

        // var onCompletedFunc = (object awaiter, Action continuation) => {
        //     ((CustomAwaiterType)awaiter).OnCompleted(continuation);
        // };
        var onCompletedParam1 = Expression.Parameter(typeof(object), "awaiter");
        var onCompletedParam2 = Expression.Parameter(typeof(Action), "continuation");
        var onCompletedFunc = Expression.Lambda<Action<object, Action>>(
            Expression.Call(
                Expression.Convert(onCompletedParam1, awaitableInfo.AwaiterType),
                awaitableInfo.AwaiterOnCompletedMethod,
                onCompletedParam2),
            onCompletedParam1,
            onCompletedParam2).Compile();

        Action<object, Action>? unsafeOnCompletedFunc = null;
        if (awaitableInfo.AwaiterUnsafeOnCompletedMethod != null)
        {
            // var unsafeOnCompletedFunc = (object awaiter, Action continuation) => {
            //     ((CustomAwaiterType)awaiter).UnsafeOnCompleted(continuation);
            // };
            var unsafeOnCompletedParam1 = Expression.Parameter(typeof(object), "awaiter");
            var unsafeOnCompletedParam2 = Expression.Parameter(typeof(Action), "continuation");
            unsafeOnCompletedFunc = Expression.Lambda<Action<object, Action>>(
                Expression.Call(
                    Expression.Convert(unsafeOnCompletedParam1, awaitableInfo.AwaiterType),
                    awaitableInfo.AwaiterUnsafeOnCompletedMethod,
                    unsafeOnCompletedParam2),
                unsafeOnCompletedParam1,
                unsafeOnCompletedParam2).Compile();
        }

        // If we need to pass the method call result through a coercer function to get an
        // awaitable, then do so.
        var coercedMethodCall = coercedAwaitableInfo.RequiresCoercion
            ? Expression.Invoke(coercedAwaitableInfo.CoercerExpression!, methodCall)
            : methodCall;

        // return new ObjectMethodExecutorAwaitable(
        //     (object)coercedMethodCall,
        //     getAwaiterFunc,
        //     isCompletedFunc,
        //     getResultFunc,
        //     onCompletedFunc,
        //     unsafeOnCompletedFunc);
        var returnValueExpression = Expression.New(
            ObjectMethodExecutorAwaitableConstructor,
            Expression.Convert(coercedMethodCall, typeof(object)),
            Expression.Constant(getAwaiterFunc),
            Expression.Constant(isCompletedFunc),
            Expression.Constant(getResultFunc),
            Expression.Constant(onCompletedFunc),
            Expression.Constant(unsafeOnCompletedFunc, typeof(Action<object, Action>)));

        var lambda = Expression.Lambda<MethodExecutorAsync>(returnValueExpression, targetParameter, parametersParameter);
        return lambda.Compile();
    }

    private static bool IsAsyncVoidMethod(MethodInfo methodInfo)
    {
        return methodInfo.ReturnType == typeof(void) && methodInfo.GetCustomAttribute<AsyncStateMachineAttribute>() is not null;
    }

    private static MethodExecutorAsync GetAsyncVoidExecutorAsync(MethodInfo methodInfo)
    {
        var methodName = $"{methodInfo.DeclaringType?.FullName}.{methodInfo.Name}";
        return delegate
        {
            throw new InvalidOperationException($"'{methodName}' is an async void method, so there is no awaitable to observe. Awaiting the result of {nameof(ExecuteAsync)} would return before the method completed, and any exception it throws would be raised on the synchronization context instead of surfacing here. Use {nameof(Execute)} to start it, or change the method to return Task.");
        };
    }

    private static MethodExecutorAsync GetExecutorAsyncFromSync(MethodExecutor executor)
    {
        return delegate (object? target, object?[]? parameters)
        {
            var task = Task.FromResult(executor(target, parameters));
            return new ObjectMethodExecutorAwaitable(
                task,
                task => ((Task<object?>)task).GetAwaiter(),
                taskAwaiter => ((TaskAwaiter<object?>)taskAwaiter).IsCompleted,
                taskAwaiter => ((TaskAwaiter<object?>)taskAwaiter).GetResult(),
                (taskAwaiter, action) => ((TaskAwaiter<object?>)taskAwaiter).OnCompleted(action),
                (taskAwaiter, action) => ((TaskAwaiter<object?>)taskAwaiter).UnsafeOnCompleted(action));
        };
    }

    private static readonly MethodInfo TaskGetAwaiterMethodInfo = typeof(Task<>).GetMethod(nameof(Task<>.GetAwaiter))!;
    private static readonly MethodInfo TaskAwaiterGetIsCompletedMethodInfo = typeof(TaskAwaiter<>).GetProperty(nameof(TaskAwaiter<>.IsCompleted))!.GetMethod!;
    private static readonly MethodInfo TaskAwaiterGetResultMethodInfo = typeof(TaskAwaiter<>).GetMethod(nameof(TaskAwaiter<>.GetResult))!;
    private static readonly MethodInfo TaskAwaiterOnCompletedMethodInfo = typeof(TaskAwaiter<>).GetMethod(nameof(TaskAwaiter<>.OnCompleted))!;
    private static readonly MethodInfo TaskAwaiterUnsafeOnCompletedMethodInfo = typeof(TaskAwaiter<>).GetMethod(nameof(TaskAwaiter<>.UnsafeOnCompleted))!;

    private static readonly MethodInfo ValueTaskGetAwaiterMethodInfo = typeof(ValueTask<>).GetMethod(nameof(ValueTask<>.GetAwaiter))!;
    private static readonly MethodInfo ValueTaskAwaiterGetIsCompletedMethodInfo = typeof(ValueTaskAwaiter<>).GetProperty(nameof(ValueTaskAwaiter<>.IsCompleted))!.GetMethod!;
    private static readonly MethodInfo ValueTaskAwaiterGetResultMethodInfo = typeof(ValueTaskAwaiter<>).GetMethod(nameof(ValueTaskAwaiter<>.GetResult))!;
    private static readonly MethodInfo ValueTaskAwaiterOnCompletedMethodInfo = typeof(ValueTaskAwaiter<>).GetMethod(nameof(ValueTaskAwaiter<>.OnCompleted))!;
    private static readonly MethodInfo ValueTaskAwaiterUnsafeOnCompletedMethodInfo = typeof(ValueTaskAwaiter<>).GetMethod(nameof(ValueTaskAwaiter<>.UnsafeOnCompleted))!;

    // Task, ValueTask, ValueTask<T>, and Task<T> or a type that derives from them; the result type of Task and ValueTask is void
    private static bool IsTaskType(Type methodReturnType, [NotNullWhen(true)] out Type? resultType)
    {
        if (methodReturnType == typeof(Task) || methodReturnType == typeof(ValueTask))
        {
            resultType = typeof(void);
            return true;
        }

        if (methodReturnType.IsGenericType && methodReturnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            resultType = methodReturnType.GetGenericArguments()[0];
            return true;
        }

        var currentType = methodReturnType;
        while (currentType is not null)
        {
            if (currentType == typeof(Task))
            {
                resultType = typeof(void);
                return true;
            }

            if (currentType.IsGenericType && currentType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var taskGetAwaiterMethodInfo = (MethodInfo)currentType.GetMemberWithSameMetadataDefinitionAs(TaskGetAwaiterMethodInfo);
                var taskAwaiterGetResultMethodInfo = (MethodInfo)taskGetAwaiterMethodInfo.ReturnType.GetMemberWithSameMetadataDefinitionAs(TaskAwaiterGetResultMethodInfo);
                resultType = taskAwaiterGetResultMethodInfo.ReturnType;
                return true;
            }

            currentType = currentType.BaseType;
        }

        resultType = null;
        return false;
    }

    private static MethodExecutorAsync GetExecutorAsyncTrimAotCompatible(MethodExecutor executor, Type methodReturnType, Type asyncResultType)
    {
        if (asyncResultType == typeof(void))
        {
            if (methodReturnType == typeof(ValueTask))
            {
                return (target, parameters) => new ObjectMethodExecutorAwaitable(
                    executor(target, parameters)!,
                    awaitable => ((ValueTask)awaitable).GetAwaiter(),
                    awaiter => ((ValueTaskAwaiter)awaiter).IsCompleted,
                    awaiter =>
                    {
                        ((ValueTaskAwaiter)awaiter).GetResult();
                        return null;
                    },
                    (awaiter, continuation) => ((ValueTaskAwaiter)awaiter).OnCompleted(continuation),
                    (awaiter, continuation) => ((ValueTaskAwaiter)awaiter).UnsafeOnCompleted(continuation));
            }

            // The method returns Task, or a type that derives from Task and not from Task<T>
            return (target, parameters) => new ObjectMethodExecutorAwaitable(
                executor(target, parameters)!,
                awaitable => ((Task)awaitable).GetAwaiter(),
                awaiter => ((TaskAwaiter)awaiter).IsCompleted,
                awaiter =>
                {
                    ((TaskAwaiter)awaiter).GetResult();
                    return null;
                },
                (awaiter, continuation) => ((TaskAwaiter)awaiter).OnCompleted(continuation),
                (awaiter, continuation) => ((TaskAwaiter)awaiter).UnsafeOnCompleted(continuation));
        }

        // The members of ValueTask<T>, Task<T> and their awaiters are found from the generic definitions, which does not
        // construct a generic type at run time
        if (methodReturnType.IsGenericType && methodReturnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            return (target, parameters) => new ObjectMethodExecutorAwaitable(
                executor(target, parameters)!,
                awaitable => InvokeMember(awaitable, ValueTaskGetAwaiterMethodInfo)!,
                awaiter => (bool)InvokeMember(awaiter, ValueTaskAwaiterGetIsCompletedMethodInfo)!,
                awaiter => InvokeMember(awaiter, ValueTaskAwaiterGetResultMethodInfo),
                (awaiter, continuation) => InvokeMember(awaiter, ValueTaskAwaiterOnCompletedMethodInfo, continuation),
                (awaiter, continuation) => InvokeMember(awaiter, ValueTaskAwaiterUnsafeOnCompletedMethodInfo, continuation));
        }

        // The method returns Task<T> or a type that derives from it
        return (target, parameters) => new ObjectMethodExecutorAwaitable(
            executor(target, parameters)!,
            awaitable => InvokeMember(awaitable, TaskGetAwaiterMethodInfo)!,
            awaiter => (bool)InvokeMember(awaiter, TaskAwaiterGetIsCompletedMethodInfo)!,
            awaiter => InvokeMember(awaiter, TaskAwaiterGetResultMethodInfo),
            (awaiter, continuation) => InvokeMember(awaiter, TaskAwaiterOnCompletedMethodInfo, continuation),
            (awaiter, continuation) => InvokeMember(awaiter, TaskAwaiterUnsafeOnCompletedMethodInfo, continuation));

        // The awaitable can be of a type that derives from Task<T>: its members are the ones of the Task<T> it derives from
        static object? InvokeMember(object instance, MethodInfo genericDefinitionMember, params object?[] arguments)
        {
            var type = instance.GetType();
            while (!type.IsGenericType || type.GetGenericTypeDefinition() != genericDefinitionMember.DeclaringType)
            {
                type = type.BaseType!;
            }

            var member = (MethodInfo)type.GetMemberWithSameMetadataDefinitionAs(genericDefinitionMember);
            return member.Invoke(instance, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null);
        }
    }

    private void ValidateParameters(object?[]? parameters)
    {
        // The compiled delegate indexes and unboxes the array with no guard, so a wrong-sized array
        // surfaces as IndexOutOfRangeException or NullReferenceException from generated code with no
        // useful frame. Check the count here so the caller learns which method it got wrong.
        var actual = parameters?.Length ?? 0;
        if (actual != MethodParameters.Length)
            throw new ArgumentException($"'{_methodName}' takes {MethodParameters.Length} parameter(s), but {actual} were supplied", nameof(parameters));
    }
}