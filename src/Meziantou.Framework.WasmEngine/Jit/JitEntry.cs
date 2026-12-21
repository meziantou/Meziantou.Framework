using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The entries (<see cref="JitFunction"/>) of the compiled functions whose parameters and first result are numbers: they
/// call the typed method (<see cref="CompiledCode.Typed"/>) with the parameters of the stack of the machine, and write its
/// result to the stack. They are methods of this class instead of a method for each function, which the JIT of .NET would
/// have to compile.
/// </summary>
internal sealed class JitEntry
{
    private readonly Delegate _typed;
    private readonly bool _hasResult;

    private JitEntry(Delegate typed, bool hasResult)
    {
        _typed = typed;
        _hasResult = hasResult;
    }

    /// <summary>Returns the entry of a typed method whose parameters and first result are numbers, or null when it has too many parameters.</summary>
    public static JitFunction? Create(Delegate typed, bool hasResult)
    {
        var entry = new JitEntry(typed, hasResult);
        return typed switch
        {
            JitTyped0 => entry.Invoke0,
            JitTyped1 => entry.Invoke1,
            JitTyped2 => entry.Invoke2,
            JitTyped3 => entry.Invoke3,
            JitTyped4 => entry.Invoke4,
            JitTyped5 => entry.Invoke5,
            JitTyped6 => entry.Invoke6,
            JitTyped7 => entry.Invoke7,
            JitTyped8 => entry.Invoke8,
            _ => null,
        };
    }

    private void SetResult(Machine machine, int fp, long result)
    {
        if (_hasResult)
        {
            // The stack can be larger than when the method started
            machine.JitStack(fp + 1)[fp].A = result;
        }
    }

    private void Invoke0(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        SetResult(machine, fp, Unsafe.As<JitTyped0>(_typed)(machine, instance, fp, depth));
    }

    private void Invoke1(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        var stack = machine.Stack;
        SetResult(machine, fp, Unsafe.As<JitTyped1>(_typed)(machine, instance, stack[fp].A, fp, depth));
    }

    private void Invoke2(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        var stack = machine.Stack;
        SetResult(machine, fp, Unsafe.As<JitTyped2>(_typed)(machine, instance, stack[fp].A, stack[fp + 1].A, fp, depth));
    }

    private void Invoke3(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        var stack = machine.Stack;
        SetResult(machine, fp, Unsafe.As<JitTyped3>(_typed)(machine, instance, stack[fp].A, stack[fp + 1].A, stack[fp + 2].A, fp, depth));
    }

    private void Invoke4(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        var stack = machine.Stack;
        SetResult(machine, fp, Unsafe.As<JitTyped4>(_typed)(machine, instance, stack[fp].A, stack[fp + 1].A, stack[fp + 2].A, stack[fp + 3].A, fp, depth));
    }

    private void Invoke5(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        var stack = machine.Stack;
        SetResult(machine, fp, Unsafe.As<JitTyped5>(_typed)(machine, instance, stack[fp].A, stack[fp + 1].A, stack[fp + 2].A, stack[fp + 3].A, stack[fp + 4].A, fp, depth));
    }

    private void Invoke6(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        var stack = machine.Stack;
        SetResult(machine, fp, Unsafe.As<JitTyped6>(_typed)(machine, instance, stack[fp].A, stack[fp + 1].A, stack[fp + 2].A, stack[fp + 3].A, stack[fp + 4].A, stack[fp + 5].A, fp, depth));
    }

    private void Invoke7(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        var stack = machine.Stack;
        SetResult(machine, fp, Unsafe.As<JitTyped7>(_typed)(machine, instance, stack[fp].A, stack[fp + 1].A, stack[fp + 2].A, stack[fp + 3].A, stack[fp + 4].A, stack[fp + 5].A, stack[fp + 6].A, fp, depth));
    }

    private void Invoke8(Machine machine, ManagedInstance instance, int fp, int depth)
    {
        var stack = machine.Stack;
        SetResult(machine, fp, Unsafe.As<JitTyped8>(_typed)(machine, instance, stack[fp].A, stack[fp + 1].A, stack[fp + 2].A, stack[fp + 3].A, stack[fp + 4].A, stack[fp + 5].A, stack[fp + 6].A, stack[fp + 7].A, fp, depth));
    }
}
