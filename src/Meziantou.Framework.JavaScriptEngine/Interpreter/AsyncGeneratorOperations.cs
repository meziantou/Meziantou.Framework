using System.Diagnostics;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>The abstract operations of the async generators (https://tc39.es/ecma262/#sec-asyncgenerator-abstract-operations).</summary>
internal static class AsyncGeneratorOperations
{
    /// <summary>next (kind 0), throw (kind 1) and return (kind 2) of %AsyncGeneratorPrototype%.</summary>
    public static JsValue Enqueue(JsRealm realm, JsValue thisValue, int kind, JsValue value)
    {
        var capability = PromiseCapability.CreateIntrinsic(realm);
        if (thisValue.Cell is not JsAsyncGenerator generator)
        {
            capability.Reject(realm.CreateError(ErrorType.TypeError, "AsyncGenerator method called on an incompatible receiver"));
            return capability.Promise;
        }

        var state = generator.State;
        if (kind == 1 && state == GeneratorState.SuspendedStart)
        {
            generator.State = GeneratorState.Completed;
            state = GeneratorState.Completed;
        }

        if (state == GeneratorState.Completed)
        {
            if (kind == 0)
            {
                capability.Resolve(IteratorOperations.CreateIteratorResultObject(realm, default, done: true));
                return capability.Promise;
            }

            if (kind == 1)
            {
                capability.Reject(value);
                return capability.Promise;
            }
        }

        generator.Queue.Enqueue(new AsyncGeneratorRequest(kind, value, capability));
        if (kind == 2 && state is GeneratorState.SuspendedStart or GeneratorState.Completed)
        {
            DrainQueue(generator);
        }
        else if (state is GeneratorState.SuspendedStart or GeneratorState.SuspendedYield)
        {
            Resume(generator, generator.Queue.Peek());
        }

        return capability.Promise;
    }

    /// <summary>How <see cref="Run"/> resumes the frame of a generator.</summary>
    private enum ResumeMode
    {
        /// <summary>The body starts.</summary>
        Start,

        /// <summary>A yield receives the completion of a request.</summary>
        Yield,

        /// <summary>An await receives the value of a promise.</summary>
        AwaitFulfilled,

        /// <summary>An await receives the exception of a promise.</summary>
        AwaitRejected,
    }

    /// <summary>AsyncGeneratorResume: runs the frame with the completion of a request.</summary>
    private static void Resume(JsAsyncGenerator generator, AsyncGeneratorRequest request)
    {
        var mode = generator.State == GeneratorState.SuspendedStart ? ResumeMode.Start : ResumeMode.Yield;
        generator.State = GeneratorState.Executing;
        Run(generator, mode, request.Value, request.Kind);
    }

    /// <summary>
    /// Runs the frame until an await registers its continuations, until a yield finds no other request, or until the body
    /// completes. The body resumes in this loop, not in nested calls, after an await whose operand throws and after a yield
    /// when there are other requests: a script can chain any number of them.
    /// </summary>
    private static void Run(JsAsyncGenerator generator, ResumeMode mode, JsValue value, int kind)
    {
        var frame = generator.Frame;
        while (true)
        {
            JsValue result;
            var isThrow = false;
            Exception? abort = null;
            try
            {
                switch (mode)
                {
                    case ResumeMode.Start:
                        frame.State = FrameState.Running;
                        result = JsInterpreter.RunGeneratorFrame(frame);
                        break;
                    case ResumeMode.Yield:
                        result = JsInterpreter.ResumeGenerator(frame, value, kind);
                        break;
                    default:
                        result = JsInterpreter.Resume(frame, value, isThrow: mode == ResumeMode.AwaitRejected);
                        break;
                }

                if (frame.State == FrameState.SuspendedAwait)
                {
                    if (JsInterpreter.TryAwait(frame, result, generator, static (state, v) => Run((JsAsyncGenerator)state!, ResumeMode.AwaitFulfilled, v, kind: 0), static (state, v) => Run((JsAsyncGenerator)state!, ResumeMode.AwaitRejected, v, kind: 0), out value))
                        return;

                    mode = ResumeMode.AwaitRejected;
                    continue;
                }
            }
            catch (JsException ex)
            {
                result = ex.Value;
                isThrow = true;
                abort = null;
            }
            catch (Exception ex) when (JsInterpreter.RecordAbort(ex, out abort))
            {
                throw new UnreachableException();
            }
            finally
            {
                if (abort is not null)
                {
                    Abort(generator, abort);
                }
            }

            if (isThrow || frame.State != FrameState.SuspendedYield)
            {
                Complete(generator, result, isThrow);
                return;
            }

            // AsyncGeneratorYield: resolves the current request; the next request resumes the generator
            CompleteStep(generator, result, isThrow: false, done: false, frame.Realm);
            if (generator.Queue.Count == 0)
            {
                generator.State = GeneratorState.SuspendedYield;
                return;
            }

            var request = generator.Queue.Peek();
            mode = ResumeMode.Yield;
            value = request.Value;
            kind = request.Kind;
        }
    }

    /// <summary>A termination or a .NET exception stopped the body: the generator is completed, the current request is rejected.</summary>
    private static void Abort(JsAsyncGenerator generator, Exception exception) => Complete(generator, JsInterpreter.CreateAbortError(generator.Frame.Realm, exception), isThrow: true);

    /// <summary>The body completed (return or throw): the current request settles, then the queue drains.</summary>
    private static void Complete(JsAsyncGenerator generator, JsValue value, bool isThrow)
    {
        generator.State = GeneratorState.Completed;
        if (generator.Queue.Count > 0)
        {
            CompleteStep(generator, value, isThrow, done: true, generator.Frame.Realm);
        }

        DrainQueue(generator);
    }

    /// <summary>AsyncGeneratorCompleteStep: settles the promise of the first request.</summary>
    private static void CompleteStep(JsAsyncGenerator generator, JsValue value, bool isThrow, bool done, JsRealm realm)
    {
        var request = generator.Queue.Dequeue();
        if (isThrow)
        {
            request.Capability.Reject(value);
        }
        else
        {
            request.Capability.Resolve(IteratorOperations.CreateIteratorResultObject(realm, value, done));
        }
    }

    /// <summary>AsyncGeneratorDrainQueue: the requests made to a completed generator.</summary>
    private static void DrainQueue(JsAsyncGenerator generator)
    {
        while (generator.Queue.Count > 0)
        {
            var request = generator.Queue.Peek();
            switch (request.Kind)
            {
                case 2:
                    generator.State = GeneratorState.AwaitingReturn;
                    if (TryAwaitReturn(generator, request.Value, out var error))
                        return;

                    generator.State = GeneratorState.Completed;
                    CompleteStep(generator, error, isThrow: true, done: true, generator.Frame.Realm);
                    break;
                case 1:
                    CompleteStep(generator, request.Value, isThrow: true, done: true, generator.Frame.Realm);
                    break;
                default:
                    CompleteStep(generator, default, isThrow: false, done: true, generator.Frame.Realm);
                    break;
            }
        }
    }

    /// <summary>
    /// AsyncGeneratorAwaitReturn: awaits the value of a return request. False when PromiseResolve throws: the caller rejects
    /// the request and continues with the next one (in a loop: a script can queue any number of such requests).
    /// </summary>
    private static bool TryAwaitReturn(JsAsyncGenerator generator, JsValue value, out JsValue error)
    {
        return JsInterpreter.TryAwait(
            generator.Frame,
            value,
            generator,
            static (state, v) =>
            {
                var g = (JsAsyncGenerator)state!;
                g.State = GeneratorState.Completed;
                CompleteStep(g, v, isThrow: false, done: true, g.Frame.Realm);
                DrainQueue(g);
            },
            static (state, reason) =>
            {
                var g = (JsAsyncGenerator)state!;
                g.State = GeneratorState.Completed;
                CompleteStep(g, reason, isThrow: true, done: true, g.Frame.Realm);
                DrainQueue(g);
            },
            out error);
    }
}
