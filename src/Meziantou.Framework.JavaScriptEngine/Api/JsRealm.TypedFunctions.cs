namespace Meziantou.Framework.JavaScriptEngine;

// The functions of the scripts that call a typed .NET delegate
public sealed partial class JsRealm
{
    /// <summary>
    /// Creates a function that calls <paramref name="function"/>: the arguments are converted with
    /// <see cref="JsEngine.ToDotNet{T}(JsValue)"/>, and the result with <see cref="FromDotNet{T}(T)"/>. An argument that
    /// cannot be converted throws a TypeError (or a RangeError) to the script; the other exceptions of the function are not
    /// JavaScript errors (throw a <see cref="JsException"/> to throw a JavaScript error).
    /// </summary>
    /// <exception cref="NotSupportedException">A type of the delegate is not supported by the conversions.</exception>
    public JsFunction CreateFunction<TResult>(string name, Func<TResult> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 0, (_, _) => FromDotNet(function()));
    }

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult})"/>
    public JsFunction CreateFunction<T1, TResult>(string name, Func<T1, TResult> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 1, (_, arguments) => FromDotNet(function(Engine.ConvertArgument<T1>(arguments, 0))));
    }

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult})"/>
    public JsFunction CreateFunction<T1, T2, TResult>(string name, Func<T1, T2, TResult> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 2, (_, arguments) => FromDotNet(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1))));
    }

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult})"/>
    public JsFunction CreateFunction<T1, T2, T3, TResult>(string name, Func<T1, T2, T3, TResult> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureSupported<T3>();
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 3, (_, arguments) => FromDotNet(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1), Engine.ConvertArgument<T3>(arguments, 2))));
    }

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult})"/>
    public JsFunction CreateFunction<T1, T2, T3, T4, TResult>(string name, Func<T1, T2, T3, T4, TResult> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureSupported<T3>();
        DotNetConversions.EnsureSupported<T4>();
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 4, (_, arguments) => FromDotNet(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1), Engine.ConvertArgument<T3>(arguments, 2), Engine.ConvertArgument<T4>(arguments, 3))));
    }

    /// <summary>Creates a function that calls <paramref name="action"/> and returns undefined (see <see cref="CreateFunction{TResult}(string, Func{TResult})"/>).</summary>
    /// <exception cref="NotSupportedException">A type of the delegate is not supported by the conversions.</exception>
    public JsFunction CreateFunction(string name, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return CreateFunction(name, 0, (_, _) =>
        {
            action();
            return JsValue.Undefined;
        });
    }

    /// <inheritdoc cref="CreateFunction(string, Action)"/>
    public JsFunction CreateFunction<T1>(string name, Action<T1> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        DotNetConversions.EnsureSupported<T1>();
        return CreateFunction(name, 1, (_, arguments) =>
        {
            action(Engine.ConvertArgument<T1>(arguments, 0));
            return JsValue.Undefined;
        });
    }

    /// <inheritdoc cref="CreateFunction(string, Action)"/>
    public JsFunction CreateFunction<T1, T2>(string name, Action<T1, T2> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        return CreateFunction(name, 2, (_, arguments) =>
        {
            action(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1));
            return JsValue.Undefined;
        });
    }

    /// <inheritdoc cref="CreateFunction(string, Action)"/>
    public JsFunction CreateFunction<T1, T2, T3>(string name, Action<T1, T2, T3> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureSupported<T3>();
        return CreateFunction(name, 3, (_, arguments) =>
        {
            action(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1), Engine.ConvertArgument<T3>(arguments, 2));
            return JsValue.Undefined;
        });
    }

    /// <inheritdoc cref="CreateFunction(string, Action)"/>
    public JsFunction CreateFunction<T1, T2, T3, T4>(string name, Action<T1, T2, T3, T4> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureSupported<T3>();
        DotNetConversions.EnsureSupported<T4>();
        return CreateFunction(name, 4, (_, arguments) =>
        {
            action(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1), Engine.ConvertArgument<T3>(arguments, 2), Engine.ConvertArgument<T4>(arguments, 3));
            return JsValue.Undefined;
        });
    }

    /// <summary>
    /// Creates a function that calls <paramref name="function"/> and returns a promise of its task, fulfilled with undefined
    /// (see <see cref="CreatePromise(Task)"/>). The arguments are converted as
    /// <see cref="CreateFunction{TResult}(string, Func{TResult})"/> does. The part of the function that runs after its first
    /// <see langword="await"/> can run on another thread: it must not use the engine.
    /// </summary>
    /// <exception cref="NotSupportedException">A type of the delegate is not supported by the conversions.</exception>
    public JsFunction CreateFunction(string name, Func<Task> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return CreateFunction(name, 0, (_, _) => CreatePromise(function()));
    }

    /// <inheritdoc cref="CreateFunction(string, Func{Task})"/>
    public JsFunction CreateFunction<T1>(string name, Func<T1, Task> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        return CreateFunction(name, 1, (_, arguments) => CreatePromise(function(Engine.ConvertArgument<T1>(arguments, 0))));
    }

    /// <inheritdoc cref="CreateFunction(string, Func{Task})"/>
    public JsFunction CreateFunction<T1, T2>(string name, Func<T1, T2, Task> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        return CreateFunction(name, 2, (_, arguments) => CreatePromise(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1))));
    }

    /// <inheritdoc cref="CreateFunction(string, Func{Task})"/>
    public JsFunction CreateFunction<T1, T2, T3>(string name, Func<T1, T2, T3, Task> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureSupported<T3>();
        return CreateFunction(name, 3, (_, arguments) => CreatePromise(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1), Engine.ConvertArgument<T3>(arguments, 2))));
    }

    /// <inheritdoc cref="CreateFunction(string, Func{Task})"/>
    public JsFunction CreateFunction<T1, T2, T3, T4>(string name, Func<T1, T2, T3, T4, Task> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureSupported<T3>();
        DotNetConversions.EnsureSupported<T4>();
        return CreateFunction(name, 4, (_, arguments) => CreatePromise(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1), Engine.ConvertArgument<T3>(arguments, 2), Engine.ConvertArgument<T4>(arguments, 3))));
    }

    /// <summary>
    /// Creates a function that calls <paramref name="function"/> and returns a promise of its task, fulfilled with the result
    /// converted by <see cref="FromDotNet{T}(T)"/> (see <see cref="CreatePromise{T}(Task{T}, Func{T, JsValue})"/>). The
    /// arguments are converted as <see cref="CreateFunction{TResult}(string, Func{TResult})"/> does. The part of the function
    /// that runs after its first <see langword="await"/> can run on another thread: it must not use the engine.
    /// </summary>
    /// <exception cref="NotSupportedException">A type of the delegate is not supported by the conversions.</exception>
    public JsFunction CreateFunction<TResult>(string name, Func<Task<TResult>> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 0, (_, _) => CreatePromise(function(), FromDotNet<TResult>));
    }

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{Task{TResult}})"/>
    public JsFunction CreateFunction<T1, TResult>(string name, Func<T1, Task<TResult>> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 1, (_, arguments) => CreatePromise(function(Engine.ConvertArgument<T1>(arguments, 0)), FromDotNet<TResult>));
    }

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{Task{TResult}})"/>
    public JsFunction CreateFunction<T1, T2, TResult>(string name, Func<T1, T2, Task<TResult>> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 2, (_, arguments) => CreatePromise(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1)), FromDotNet<TResult>));
    }

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{Task{TResult}})"/>
    public JsFunction CreateFunction<T1, T2, T3, TResult>(string name, Func<T1, T2, T3, Task<TResult>> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureSupported<T3>();
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 3, (_, arguments) => CreatePromise(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1), Engine.ConvertArgument<T3>(arguments, 2)), FromDotNet<TResult>));
    }

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{Task{TResult}})"/>
    public JsFunction CreateFunction<T1, T2, T3, T4, TResult>(string name, Func<T1, T2, T3, T4, Task<TResult>> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        DotNetConversions.EnsureSupported<T1>();
        DotNetConversions.EnsureSupported<T2>();
        DotNetConversions.EnsureSupported<T3>();
        DotNetConversions.EnsureSupported<T4>();
        DotNetConversions.EnsureResultSupported<TResult>();
        return CreateFunction(name, 4, (_, arguments) => CreatePromise(function(Engine.ConvertArgument<T1>(arguments, 0), Engine.ConvertArgument<T2>(arguments, 1), Engine.ConvertArgument<T3>(arguments, 2), Engine.ConvertArgument<T4>(arguments, 3)), FromDotNet<TResult>));
    }
}
