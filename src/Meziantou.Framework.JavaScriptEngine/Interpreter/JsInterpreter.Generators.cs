using System.Runtime.CompilerServices;
using System.Diagnostics;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

internal static partial class JsInterpreter
{
    /// <summary>The call of a generator, an async function or an async generator: the frame runs separately from the caller.</summary>
    private static JsValue StartGeneratorOrAsyncFunction(JsClosure closure, JsValue thisArgument, ReadOnlySpan<JsValue> arguments)
    {
        var template = closure.Template;
        var engine = closure.Realm.Engine;
        var frame = CreateCallFrame(closure, thisArgument, arguments, newTarget: null, pooled: false);
        if (template.IsGenerator && !template.IsAsync)
        {
            // The prologue (parameters) runs now; GeneratorStart suspends the frame
            RunWithDepth(engine, frame);
            var prototype = ObjectOperations.GetPrototypeFromConstructor(closure, static intrinsics => intrinsics.GeneratorPrototype);
            var generator = new JsGenerator(prototype, frame);
            frame.Owner = generator;
            return generator;
        }

        if (template.IsGenerator)
        {
            // An async generator: an exception of the prologue is thrown by the call
            RunWithDepth(engine, frame);
            var prototype = ObjectOperations.GetPrototypeFromConstructor(closure, static intrinsics => intrinsics.AsyncGeneratorPrototype);
            var generator = new JsAsyncGenerator(prototype, frame);
            frame.Owner = generator;
            return generator;
        }

        // An async function: the result is a promise, rejected when the body (or the prologue) throws
        var capability = PromiseCapability.CreateIntrinsic(closure.Realm);
        var driver = new AsyncFunctionDriver(frame, capability);
        frame.Owner = driver;
        AsyncFunctionStep(driver, default, isThrow: false, isStart: true);
        return capability.Promise;
    }

    internal static JsValue RunWithDepth(JsEngine engine, Frame frame)
    {
        engine.CheckCallDepth();
        engine.CallDepth++;
        try
        {
            return Run(frame);
        }
        finally
        {
            engine.CallDepth--;
        }
    }

    /// <summary>Resumes a suspended frame: with a value (next), or by throwing an exception at the suspension point.</summary>
    internal static JsValue Resume(Frame frame, JsValue value, bool isThrow)
    {
        frame.State = FrameState.Running;
        if (isThrow)
        {
            frame.PendingThrow = true;
            frame.ResumeValue = value;
        }
        else
        {
            frame.Values[frame.Sp++] = value;
        }

        return RunWithDepth(frame.Realm.Engine, frame);
    }

    /// <summary>Resumes a frame suspended by a yield: the received value and the kind of the resumption (0 next, 1 throw, 2 return) are pushed.</summary>
    internal static JsValue ResumeGenerator(Frame frame, JsValue value, int kind)
    {
        frame.State = FrameState.Running;
        frame.Values[frame.Sp++] = value;
        frame.Values[frame.Sp++] = kind;
        return RunWithDepth(frame.Realm.Engine, frame);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Async functions
    // ------------------------------------------------------------------------------------------------------------------

    internal sealed class AsyncFunctionDriver(Frame frame, PromiseCapability capability)
    {
        public Frame Frame { get; } = frame;

        public PromiseCapability Capability { get; } = capability;

        /// <summary>Gets the module whose body runs, for a module with a top-level await.</summary>
        public JsSourceTextModule? Module { get; init; }
    }

    /// <summary>AsyncBlockStart: runs a frame as the body of an async function (the body of a module with a top-level await).</summary>
    internal static void StartAsyncBlock(Frame frame, PromiseCapability capability, JsSourceTextModule? module = null)
    {
        var driver = new AsyncFunctionDriver(frame, capability) { Module = module };
        frame.Owner = driver;
        AsyncFunctionStep(driver, default, isThrow: false, isStart: true);
    }

    /// <summary>Runs the frame of an async function until an await registers its continuations, or until the function completes.</summary>
    private static void AsyncFunctionStep(AsyncFunctionDriver driver, JsValue value, bool isThrow, bool isStart = false)
    {
        var frame = driver.Frame;
        while (true)
        {
            JsValue result;
            var isRejected = false;
            Exception? abort = null;
            try
            {
                result = isStart ? RunWithDepth(frame.Realm.Engine, frame) : Resume(frame, value, isThrow);
                if (frame.State == FrameState.SuspendedAwait)
                {
                    if (TryAwait(frame, result, driver, static (state, v) => AsyncFunctionStep((AsyncFunctionDriver)state!, v, isThrow: false), static (state, v) => AsyncFunctionStep((AsyncFunctionDriver)state!, v, isThrow: true), out value))
                        return;

                    // The exception is thrown at the await: the function resumes in this loop, not in a nested call, as it
                    // can reach any number of such awaits
                    isStart = false;
                    isThrow = true;
                    continue;
                }
            }
            catch (JsException ex)
            {
                result = ex.Value;
                isRejected = true;
                abort = null;
            }
            catch (Exception ex) when (RecordAbort(ex, out abort))
            {
                throw new UnreachableException();
            }
            finally
            {
                if (abort is not null)
                {
                    AbortAsyncFunction(driver, abort);
                }
            }

            if (isRejected)
            {
                driver.Capability.Reject(result);
            }
            else
            {
                driver.Capability.Resolve(result);
            }

            return;
        }
    }

    /// <summary>A termination or a .NET exception stopped the function: it cannot complete, its promise is rejected.</summary>
    private static void AbortAsyncFunction(AsyncFunctionDriver driver, Exception exception)
    {
        var error = CreateAbortError(driver.Frame.Realm, exception);
        if (driver.Module is { } module)
        {
            Modules.ModuleOperations.AsyncModuleExecutionRejected(module, error);
        }

        driver.Capability.Reject(error);
    }

    /// <summary>
    /// An exception filter that records a termination or a .NET exception that stops an async function, an async generator or
    /// a module, and does not catch it: the finally block of the same try statement settles the promises. A catch block
    /// that rethrows nests the exception dispatch in each .NET level of the nested calls of async functions, which overflows
    /// the stack. The promises are not settled by the filter itself: it runs before the finally blocks of the nested calls,
    /// so the current realm and the frames are still the ones of the code that threw the exception.
    /// </summary>
    internal static bool RecordAbort(Exception exception, out Exception? abort)
    {
        abort = exception;
        return false;
    }

    /// <summary>
    /// The error that settles the promise of an async function, an async generator or a module whose code is stopped by an
    /// exception that is not a JavaScript exception (a <see cref="JsTerminationException"/> or a .NET exception): the
    /// exception goes to the host, the code that waits for the promise sees this error. The details of a .NET exception are
    /// not disclosed to the scripts by default (<see cref="JsEngineOptions.ExposeExceptionDetails"/>).
    /// </summary>
    internal static JsValue CreateAbortError(JsRealm realm, Exception exception)
    {
        var message = exception switch
        {
            JsTerminationException => "The execution was terminated: " + exception.Message,
            _ when realm.Engine.Options.ExposeExceptionDetails => "The execution was stopped by a .NET exception: " + exception.GetType().FullName + ": " + exception.Message,
            _ => "The execution was stopped by a .NET exception",
        };
        var error = realm.CreateError(ErrorType.Error, message);
        if (exception is JsTerminationException termination)
        {
            TerminationErrors.Add(error, termination);
        }

        return error;
    }

    /// <summary>The errors of <see cref="CreateAbortError"/> for a termination (they are rare: the error objects have no field for it).</summary>
    internal static ConditionalWeakTable<JsObject, JsTerminationException> TerminationErrors { get; } = [];

    /// <summary>
    /// Await(value): the continuations run in a promise job when the promise settles. False when PromiseResolve throws (e.g.
    /// a getter of constructor): nothing is awaited, the caller throws <paramref name="error"/> at the await.
    /// </summary>
    internal static bool TryAwait(Frame frame, JsValue value, object state, PromiseContinuation onFulfilled, PromiseContinuation onRejected, out JsValue error)
    {
        JsPromise promise;
        try
        {
            promise = JsPromise.PromiseResolve(frame.Realm, value);
        }
        catch (JsException ex)
        {
            error = ex.Value;
            return false;
        }

        // The continuations are the closures of Await, created in the realm of the frame: the job runs in this realm (e.g.
        // the HostPromiseRejectionTracker of the promise of the async function uses it), not in the one that settles the promise
        JsPromise.PerformPromiseThen(promise, onFulfilled, onRejected, state, frame.Realm);
        error = default;
        return true;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // yield*
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>One step of yield*: calls next, throw or return of the inner iterator; a hole when a return finds no return method.</summary>
    private static JsValue DelegateStep(IteratorRecord record, JsValue received, int kind, bool isAsync)
    {
        var iterator = record.Iterator;
        JsValue result;
        switch (kind)
        {
            case 0:
                result = JsOperations.Call(record.NextMethod, iterator, [received]);
                break;
            case 1:
                {
                    var throwMethod = JsOperations.GetMethod(iterator, new PropertyKey("throw"));
                    if (throwMethod is null)
                    {
                        // The iterator does not handle exceptions: close it, then throw a TypeError
                        if (isAsync)
                        {
                            var returnMethod = JsOperations.GetMethod(iterator, new PropertyKey("return"));
                            returnMethod?.Call(iterator, []);
                        }
                        else
                        {
                            IteratorOperations.IteratorClose(record);
                        }

                        return ThrowHelper.ThrowTypeError<JsValue>("The iterator does not provide a 'throw' method");
                    }

                    result = throwMethod.Call(iterator, [received]);
                    break;
                }

            default:
                {
                    var returnMethod = JsOperations.GetMethod(iterator, new PropertyKey("return"));
                    if (returnMethod is null)
                        return JsValue.Hole;

                    result = returnMethod.Call(iterator, [received]);
                    break;
                }
        }

        if (!isAsync && !result.IsObject)
            return ThrowHelper.ThrowTypeError<JsValue>("Iterator result " + JsOperations.DescribeForError(result) + " is not an object");

        return result;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Async iteration
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>GetIterator(obj, async): the @@asyncIterator method, or an async-from-sync iterator around the @@iterator method.</summary>
    private static IteratorRecord GetAsyncIterator(JsRealm realm, JsValue value)
    {
        var method = JsOperations.GetMethod(value, new PropertyKey(WellKnownSymbols.AsyncIterator));
        if (method is null)
        {
            var syncMethod = JsOperations.GetMethod(value, new PropertyKey(WellKnownSymbols.Iterator));
            if (syncMethod is null)
                return ThrowHelper.ThrowTypeError<IteratorRecord>($"{JsOperations.DescribeForError(value)} is not async iterable");

            var syncRecord = IteratorOperations.GetIteratorFromMethod(value, syncMethod);
            return AsyncFromSyncIterator.Create(realm, syncRecord);
        }

        return IteratorOperations.GetIteratorFromMethod(value, method);
    }
}
