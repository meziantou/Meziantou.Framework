using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The interruptions of the loops. A call in a loop, even one that rarely runs, makes the JIT of .NET keep the variables of
/// the loop in the registers that the calls preserve, or in memory. So the loop does not call the machine: the method writes
/// the locals and the operands of the loop to its frame, and returns. The machine calls the action of the store, and
/// continues the function in its OSR method, which can start at any loop (see <see cref="CompileOsr"/>).
/// </summary>
internal sealed partial class IlCompiler
{
    /// <summary>The maximum number of values that the exits of the loops write, unless the function has more instructions than <see cref="InstructionsPerExitValue"/> times this number.</summary>
    private const int MinExitValues = 256;

    private const int InstructionsPerExitValue = 4;

    /// <summary>The maximum size of the sets of <see cref="ComputeLiveLocals"/>, in 64-bit integers.</summary>
    private const int MaxLivenessSize = 1024 * 1024;

    private static readonly MethodInfo MachineContinueInterruptedLoop = GetMethod(typeof(Machine), nameof(Machine.JitContinueInterruptedLoop));

    // The code that leaves the method when the machine interrupts a loop: by the first instruction of the loop
    private readonly Dictionary<int, Label> _loopExits = [];

    // Whether the loops can leave the method (see Compile): false when the OSR method that would continue them is too large
    private readonly bool _canLeaveLoops;
    private bool _isOsrMethodTooLarge;

    // The locals that each loop reads before it writes them, or null when the loops call the machine
    private Dictionary<int, ulong[]>? _liveLocals;

    /// <summary>
    /// Finds whether the loops can leave the method. The loops of a function that has handlers are in a try block, whose
    /// variables are in memory in any case; the functions that make tail calls have no OSR method.
    /// </summary>
    private void PrepareLoopExits()
    {
        if (!_canLeaveLoops || !_hasLoops || _isInline || _code.Handlers.Length > 0 || (!_typed && !_osr && HasTailCalls()))
            return;

        var liveLocals = ComputeLiveLocals();
        if (liveLocals is null)
            return;

        var count = 0;
        foreach (var (loop, locals) in liveLocals)
        {
            count += _heights[loop];
            foreach (var bits in locals)
            {
                count += BitOperations.PopCount(bits);
            }
        }

        if (count <= Math.Max(MinExitValues, _instrs.Length / InstructionsPerExitValue))
        {
            _liveLocals = liveLocals;
        }
    }

    /// <summary>
    /// The maximum size of the code that the OSR method of the function has and that this method does not: it reads all the locals and
    /// the operands of each loop from the frame, and writes the results to the frame where a typed method returns its result.
    /// </summary>
    private long GetMaxOsrCodeSize()
    {
        // The largest access to a slot, of a vector, has less than 64 bytes of IL
        const int SlotAccessSize = 64;
        long slots = _code.Locals.Length + 1;
        foreach (var loop in _loops)
        {
            slots += _heights[loop] + 1;
        }

        for (var pc = 0; pc < _instrs.Length; pc++)
        {
            if (_reachable[pc] && _instrs[pc].Op is Op.Return or Op.End)
            {
                slots += _code.Results.Length;
            }
        }

        return slots * SlotAccessSize;
    }

    private bool HasTailCalls()
    {
        for (var pc = 0; pc < _instrs.Length; pc++)
        {
            ref readonly var ins = ref _instrs[pc];
            if (_reachable[pc] && ins.Op is Op.ReturnCall or Op.ReturnCallIndirect or Op.ReturnCallRef && !(ins.Op == Op.ReturnCall && IsSelfTailCall(in ins)))
                return true;
        }

        return false;
    }

    /// <summary>Jumps to the start of a loop, after checking whether the machine asks to interrupt the code.</summary>
    private void EmitLoop(int loop)
    {
        if (_liveLocals is null)
        {
            EmitCheckInterrupt();
        }
        else
        {
            if (!_loopExits.TryGetValue(loop, out var exit))
            {
                exit = _il.DefineLabel();
                _loopExits.Add(loop, exit);
            }

            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Volatile);
            _il.Emit(OpCodes.Ldfld, MachineInterruptRequested);
            _il.Emit(OpCodes.Brtrue, exit);
        }

        _il.Emit(OpCodes.Br, _labels[loop]);
    }

    /// <summary>Emits the exits of the loops: the frame of the function is the one of the interpreter.</summary>
    private void EmitLoopExits()
    {
        if (_loopExits.Count == 0)
            return;

        var interruptedLoop = _il.DeclareLocal(typeof(int));
        var leave = _il.DefineLabel();
        foreach (var (loop, exit) in _loopExits)
        {
            _il.MarkLabel(exit);

            // The stack has the slots of the frame (see EmitEntryChecks): a call here would be in the loop for the JIT
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Call, MachineStack);
            _il.Emit(OpCodes.Stloc, _slots);
            var live = _liveLocals![loop];
            for (var i = 0; i < _locals.Length; i++)
            {
                if ((live[i / 64] >> (i % 64) & 1) != 0)
                {
                    EmitSlotAddress(_slots, baseLocal: null, i);
                    EmitStoreLocalToSlot(i);
                }
            }

            for (var h = 0; h < _heights[loop]; h++)
            {
                EmitSlotAddress(_slots, baseLocal: null, _code.Locals.Length + h);
                EmitStoreSlot(StackA(h), StackB(h), StackR(h));
            }

            EmitInt(loop);
            _il.Emit(OpCodes.Stloc, interruptedLoop);
            _il.Emit(OpCodes.Br, leave);
        }

        _il.MarkLabel(leave);
        _il.Emit(OpCodes.Ldarg_1);
        if (_osr)
        {
            // The caller of the OSR method calls it again
            _il.Emit(OpCodes.Ldloc, interruptedLoop);
            _il.Emit(OpCodes.Stfld, MachineInterruptedLoop);
            _il.Emit(OpCodes.Ret);
            return;
        }

        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldfld, ClosureCode);
        _il.Emit(OpCodes.Ldarg_2);
        EmitLoadArgument(FpArgument);
        EmitLoadArgument(DepthArgument);
        _il.Emit(OpCodes.Ldloc, interruptedLoop);
        _il.Emit(OpCodes.Call, MachineContinueInterruptedLoop);
        if (_typed)
        {
            // The results are in the frame: the first one is the result of the method
            EmitLoadFrameResult();
        }

        _il.Emit(OpCodes.Ret);
    }

    /// <summary>Stores a local of the function into the slot whose address is on the stack.</summary>
    private void EmitStoreLocalToSlot(int index)
    {
        var local = _locals[index];
        switch (_localKinds[index])
        {
            case ValueKind.Reference:
                _il.Emit(OpCodes.Ldloc, local);
                _il.Emit(OpCodes.Stfld, SlotR);
                return;

            case ValueKind.V128:
                _il.Emit(OpCodes.Dup);
                _il.Emit(OpCodes.Ldloc, local);
                _il.Emit(OpCodes.Call, VectorHighBits);
                _il.Emit(OpCodes.Stfld, SlotB);
                _il.Emit(OpCodes.Ldloc, local);
                _il.Emit(OpCodes.Call, VectorLowBits);
                break;

            default:
                _il.Emit(OpCodes.Ldloc, local);
                EmitConvert(_localKinds[index], ValueKind.Bits);
                break;
        }

        _il.Emit(OpCodes.Stfld, SlotA);
    }

    /// <summary>Pushes the result of a typed method, which is in the first slot of the frame.</summary>
    private void EmitLoadFrameResult()
    {
        if (_code.Results.Length == 0)
        {
            _il.Emit(OpCodes.Ldc_I8, 0L);
            return;
        }

        // The machine can have a new stack
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Call, MachineStack);
        _il.Emit(OpCodes.Stloc, _slots);
        EmitSlotAddress(_slots, baseLocal: null, 0);
        var kind = GetKind(_code.Results[0]);
        _il.Emit(OpCodes.Ldfld, kind == ValueKind.Reference ? SlotR : SlotA);
        if (kind == ValueKind.V128)
        {
            EmitSlotAddress(_slots, baseLocal: null, 0);
            _il.Emit(OpCodes.Ldfld, SlotB);
            _il.Emit(OpCodes.Call, BitsToVector);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Liveness
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Finds the locals whose value each loop can read: an exit that writes the other ones would keep them in the registers
    /// of the loop. Returns null when the function is too large. The function has no handlers.
    /// </summary>
    private Dictionary<int, ulong[]>? ComputeLiveLocals()
    {
        var words = (_code.Locals.Length + 63) / 64;
        var blocks = new List<int>();
        for (var pc = 0; pc < _instrs.Length; pc++)
        {
            if (_reachable[pc] && (pc == 0 || _isTarget[pc]))
            {
                blocks.Add(pc);
            }
        }

        if ((long)blocks.Count * words > MaxLivenessSize)
            return null;

        // The locals that are read after the start of each block before they are written
        var liveAtStart = new Dictionary<int, ulong[]>(blocks.Count);
        foreach (var block in blocks)
        {
            liveAtStart.Add(block, new ulong[words]);
        }

        var live = new ulong[words];
        bool changed;
        do
        {
            changed = false;
            for (var i = blocks.Count - 1; i >= 0; i--)
            {
                var start = blocks[i];
                var end = i + 1 < blocks.Count ? blocks[i + 1] : _instrs.Length;

                // The instructions between two blocks can be unreachable: the next block is then not a successor, but its
                // locals are only more values to write
                live.AsSpan().Clear();
                if (i + 1 < blocks.Count)
                {
                    AddSuccessor(end);
                }

                for (var pc = end - 1; pc >= start; pc--)
                {
                    if (_reachable[pc])
                    {
                        AddInstruction(pc);
                    }
                }

                var previous = liveAtStart[start];
                if (!live.AsSpan().SequenceEqual(previous))
                {
                    live.CopyTo(previous);
                    changed = true;
                }
            }
        }
        while (changed);

        var result = new Dictionary<int, ulong[]>(_loops.Count);
        foreach (var loop in _loops)
        {
            result.Add(loop, liveAtStart[loop]);
        }

        return result;

        void AddSuccessor(int pc)
        {
            var successor = liveAtStart[pc];
            for (var i = 0; i < live.Length; i++)
            {
                live[i] |= successor[i];
            }
        }

        void AddInstruction(int pc)
        {
            ref readonly var ins = ref _instrs[pc];
            switch (ins.Op)
            {
                case Op.LocalGet:
                    live[ins.I0 / 64] |= 1UL << (ins.I0 % 64);
                    break;

                case Op.LocalSet or Op.LocalTee:
                    live[ins.I0 / 64] &= ~(1UL << (ins.I0 % 64));
                    break;

                // The call writes all the locals
                case Op.ReturnCall when IsSelfTailCall(in ins):
                    live.AsSpan().Clear();
                    break;

                case Op.Return or Op.End or Op.Unreachable or Op.Throw or Op.ThrowRef or Op.ReturnCall or Op.ReturnCallIndirect or Op.ReturnCallRef:
                    live.AsSpan().Clear();
                    break;

                case Op.Jump or Op.BrCopy:
                    live.AsSpan().Clear();
                    AddSuccessor(ins.I0);
                    break;

                case Op.JumpIfZero or Op.BrIf or Op.BrOnNull or Op.BrOnNonNull or Op.BrOnCast or Op.BrOnCastFail:
                    AddSuccessor(ins.I0);
                    break;

                case Op.BrTable:
                    live.AsSpan().Clear();
                    for (var i = 0; i < ins.I1; i++)
                    {
                        AddSuccessor(_code.BranchTables[ins.I0 + i].Pc);
                    }

                    break;
            }
        }
    }
}
