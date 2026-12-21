namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// What the compiled code calls for a function of its module whose parameters and first result are numbers: the typed method
/// of the function (see <see cref="CompiledCode.Typed"/>) once it is compiled, and before a method that calls the machine.
/// The compiled code of a call is then the same for all the functions, without a test and without the code of the call by
/// the machine, that the JIT of .NET would compile for each call.
/// </summary>
internal abstract class JitCallee
{
    /// <summary>Calls the typed method instead of the machine.</summary>
    public abstract void Publish(Delegate typed);

    /// <summary>Returns the callee of a function whose parameters and first result are numbers, or null when it has too many parameters.</summary>
    public static JitCallee? Get(CompiledCode code, int parameters, bool hasResult, bool throwsExceptions)
    {
        if (Volatile.Read(ref code.Callee) is { } existing)
            return existing;

        var machine = new MachineCall(code.FunctionIndex, hasResult, throwsExceptions);
        JitCallee? callee = parameters switch
        {
            0 => new JitCallee<JitTyped0>(machine.Invoke0),
            1 => new JitCallee<JitTyped1>(machine.Invoke1),
            2 => new JitCallee<JitTyped2>(machine.Invoke2),
            3 => new JitCallee<JitTyped3>(machine.Invoke3),
            4 => new JitCallee<JitTyped4>(machine.Invoke4),
            5 => new JitCallee<JitTyped5>(machine.Invoke5),
            6 => new JitCallee<JitTyped6>(machine.Invoke6),
            7 => new JitCallee<JitTyped7>(machine.Invoke7),
            8 => new JitCallee<JitTyped8>(machine.Invoke8),
            _ => null,
        };
        if (callee is null)
            return null;

        // Another thread can create it, or publish the typed method (see Machine.PublishEntries), at the same time: each
        // thread writes its field, then reads the field of the other one
        if (Interlocked.CompareExchange(ref code.Callee, callee, comparand: null) is { } created)
            return created;

        if (Volatile.Read(ref code.Typed) is { } typed)
        {
            callee.Publish(typed);
        }

        return callee;
    }

    /// <summary>Calls the function of an index with the machine: the arguments go to its stack, and the result comes from it.</summary>
    private sealed class MachineCall(int functionIndex, bool hasResult, bool throwsExceptions)
    {
        private long Run(Machine machine, ManagedInstance instance, int fp, int parameters, int depth)
        {
            // The depth is the one of the callee
            if (throwsExceptions)
            {
                machine.JitCallWithExceptions(instance, instance.Functions[functionIndex], fp, fp + parameters, depth - 1);
            }
            else
            {
                machine.JitCall(instance, instance.Functions[functionIndex], fp, fp + parameters, depth - 1);
            }

            return hasResult ? machine.Stack[fp].A : 0;
        }

        public long Invoke0(Machine machine, ManagedInstance instance, int fp, int depth)
        {
            machine.JitStack(fp + 1);
            return Run(machine, instance, fp, 0, depth);
        }

        public long Invoke1(Machine machine, ManagedInstance instance, long p0, int fp, int depth)
        {
            var stack = machine.JitStack(fp + 1);
            stack[fp].A = p0;
            return Run(machine, instance, fp, 1, depth);
        }

        public long Invoke2(Machine machine, ManagedInstance instance, long p0, long p1, int fp, int depth)
        {
            var stack = machine.JitStack(fp + 2);
            stack[fp].A = p0;
            stack[fp + 1].A = p1;
            return Run(machine, instance, fp, 2, depth);
        }

        public long Invoke3(Machine machine, ManagedInstance instance, long p0, long p1, long p2, int fp, int depth)
        {
            var stack = machine.JitStack(fp + 3);
            stack[fp].A = p0;
            stack[fp + 1].A = p1;
            stack[fp + 2].A = p2;
            return Run(machine, instance, fp, 3, depth);
        }

        public long Invoke4(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, int fp, int depth)
        {
            var stack = machine.JitStack(fp + 4);
            stack[fp].A = p0;
            stack[fp + 1].A = p1;
            stack[fp + 2].A = p2;
            stack[fp + 3].A = p3;
            return Run(machine, instance, fp, 4, depth);
        }

        public long Invoke5(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, long p4, int fp, int depth)
        {
            var stack = machine.JitStack(fp + 5);
            stack[fp].A = p0;
            stack[fp + 1].A = p1;
            stack[fp + 2].A = p2;
            stack[fp + 3].A = p3;
            stack[fp + 4].A = p4;
            return Run(machine, instance, fp, 5, depth);
        }

        public long Invoke6(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, long p4, long p5, int fp, int depth)
        {
            var stack = machine.JitStack(fp + 6);
            stack[fp].A = p0;
            stack[fp + 1].A = p1;
            stack[fp + 2].A = p2;
            stack[fp + 3].A = p3;
            stack[fp + 4].A = p4;
            stack[fp + 5].A = p5;
            return Run(machine, instance, fp, 6, depth);
        }

        public long Invoke7(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, long p4, long p5, long p6, int fp, int depth)
        {
            var stack = machine.JitStack(fp + 7);
            stack[fp].A = p0;
            stack[fp + 1].A = p1;
            stack[fp + 2].A = p2;
            stack[fp + 3].A = p3;
            stack[fp + 4].A = p4;
            stack[fp + 5].A = p5;
            stack[fp + 6].A = p6;
            return Run(machine, instance, fp, 7, depth);
        }

        public long Invoke8(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, long p4, long p5, long p6, long p7, int fp, int depth)
        {
            var stack = machine.JitStack(fp + 8);
            stack[fp].A = p0;
            stack[fp + 1].A = p1;
            stack[fp + 2].A = p2;
            stack[fp + 3].A = p3;
            stack[fp + 4].A = p4;
            stack[fp + 5].A = p5;
            stack[fp + 6].A = p6;
            stack[fp + 7].A = p7;
            return Run(machine, instance, fp, 8, depth);
        }
    }
}

/// <summary>A callee whose methods have the type <typeparamref name="T"/>.</summary>
internal sealed class JitCallee<T>(T entry) : JitCallee
    where T : Delegate
{
    /// <summary>The method that the compiled code calls.</summary>
    public T Entry = entry;

    public override void Publish(Delegate typed) => Volatile.Write(ref Entry, (T)typed);
}
