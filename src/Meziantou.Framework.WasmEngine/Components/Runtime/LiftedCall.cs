using System.Runtime.InteropServices;
using static Meziantou.Framework.WasmEngine.Components.Runtime.CanonicalAbi;

namespace Meziantou.Framework.WasmEngine.Components.Runtime;

/// <summary>
/// The code of the implicit thread of a call of a lifted function that can wait (canonical ABI "canon lift"): it waits to
/// enter its instance, and a function with a callback waits between the calls of its callback. It does not have a stack while
/// it waits: each call of <see cref="Run"/> continues it until it waits again.
/// </summary>
internal sealed class LiftedCall(ComponentTask task, WasmFunction callee) : IComponentThreadBody
{
    private Step _step;
    private WaitableSet? _set;

    private enum Step
    {
        Start,
        Enter,
        Yield,
        Wait,
    }

    private enum CallbackCode
    {
        Exit = 0,
        Yield = 1,
        Wait = 2,
    }

    public void Run(ComponentThread thread)
    {
        switch (_step)
        {
            case Step.Start:
                if (!task.TryEnterImplicitThread(thread))
                {
                    _step = Step.Enter;
                    thread.WaitForNextStep(WaitCondition.CanEnter);
                    return;
                }

                CallFunction(thread);
                break;

            case Step.Enter:
                if (task.EnterAfterWait(thread))
                {
                    CallFunction(thread);
                }

                break;

            case Step.Yield:
                RunCallback(thread, task.DeliverPendingCancel() ? (EventCode.TaskCancelled, 0u, 0u) : (EventCode.None, 0u, 0u));
                break;

            case Step.Wait:
                var set = _set!;
                _set = null;
                set.WaitingCount--;
                RunCallback(thread, task.DeliverPendingCancel() ? (EventCode.TaskCancelled, 0u, 0u) : set.GetPendingEvent());
                break;
        }
    }

    private void CallFunction(ComponentThread thread)
    {
        if (!task.Options.Async)
        {
            Canon.CallSynchronousFunction(task, callee);
            return;
        }

        var cx = new LiftLowerContext(LiftLowerDirection.Lower, task.Options, task.Instance, task);
        var arguments = LowerFlatValues(cx, MaxFlatParams, task.Start(), task.Type, results: false);
        var results = Canon.CallAndTrapOnThrow(callee, CollectionsMarshal.AsSpan(arguments));
        if (task.Options.Callback is null)
        {
            task.ExitImplicitThread();
            return;
        }

        Continue(thread, (uint)results[0].I32);
    }

    /// <summary>The wait of the callback ended: the thread runs exclusively in its instance again.</summary>
    private void RunCallback(ComponentThread thread, (EventCode Code, uint Index, uint Payload) @event)
    {
        thread.Cancellable = false;
        task.Instance.ExclusiveThread = thread;
        Continue(thread, CallCallback(@event));
    }

    private uint CallCallback((EventCode Code, uint Index, uint Payload) @event)
    {
        ReadOnlySpan<WasmValue> arguments = [WasmValue.FromI32((int)@event.Code), WasmValue.FromI32((int)@event.Index), WasmValue.FromI32((int)@event.Payload)];
        return (uint)Canon.CallAndTrapOnThrow(task.Options.Callback!, arguments)[0].I32;
    }

    /// <summary>Does what the function or its callback asks for: the end of the thread, or a wait.</summary>
    private void Continue(ComponentThread thread, uint packed)
    {
        var instance = task.Instance;
        while (true)
        {
            var code = (CallbackCode)(packed & 0xf);
            if (code > CallbackCode.Wait)
                throw ComponentTrap.Create("unsupported callback code: " + ((int)code).ToString(System.Globalization.CultureInfo.InvariantCulture));

            if (code == CallbackCode.Exit)
            {
                task.ExitImplicitThread();
                return;
            }

            if (task.DeliverPendingCancel())
            {
                packed = CallCallback((EventCode.TaskCancelled, 0, 0));
                continue;
            }

            var condition = WaitCondition.NoExclusiveThread;
            if (code == CallbackCode.Wait)
            {
                _set = instance.Handles.Get(packed >> 4) as WaitableSet ?? throw ComponentTrap.Create("handle is not a waitable set");
                _set.WaitingCount++;
                condition = _set.ForCallback;
            }

            _step = code == CallbackCode.Wait ? Step.Wait : Step.Yield;
            instance.ExclusiveThread = null;
            thread.Cancellable = true;
            thread.WaitForNextStep(condition);
            return;
        }
    }
}
