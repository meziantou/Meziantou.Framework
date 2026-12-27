using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WasmEngine;

internal sealed unsafe partial class Machine
{
#pragma warning disable MA0051 // Method is too long: the loop of the interpreter
    // The temporaries of the instructions make a large frame: zeroing it at each call of the interpreter (from .NET, from a
    // host function or from compiled code) cost more than running a short function
    [SkipLocalsInit]
    private void Execute(CodeFunction function, int framePointer)
    {
        // The code of the function is read from the function when needed: a local would take a register from the loop
        var instrs = function.Code.Interpreted;
        var instance = function.Instance;

        // The JIT of .NET 10 spent two thirds of the compilation of this method in trying to prove that the indexes of the
        // stack are in the bounds, by following fp and sp through all the instructions. It does not follow the conversion of
        // a nint to an int: the checks of the bounds are the same, without the search.
        nint fp = framePointer;
        nint sp = EnterFrame(function.Code, framePointer);
        var stack = _stack;
        var pc = 0;
        var arity = 0;
        var unwindCurrentFrame = false;
        ManagedFunction? callee = null;
        ManagedException? exception = null;
        if (Volatile.Read(ref _interruptRequested))
        {
            // The action can call functions, which can replace the stack
            CheckInterruptSlow();
            stack = _stack;
        }

        while (true)
        {
            ref readonly var ins = ref instrs[pc++];
            switch (ins.Op)
            {
                // ------------------------------------------------------------------------------------------------
                // Control
                // ------------------------------------------------------------------------------------------------
                case Op.Unreachable:
                    Traps.Throw(Traps.Unreachable());
                    break;

                case Op.Nop:
                    break;

                case Op.Jump:
                    if (ins.I0 < pc)
                    {
                        pc = ins.I0;
                        goto BackEdge;
                    }

                    pc = ins.I0;
                    break;

                case Op.JumpIfZero:
                    sp--;
                    if ((int)stack[(int)sp].A == 0)
                    {
                        pc = ins.I0;
                    }

                    break;

                case Op.BrCopy:
                    sp = KeepValues(stack, (int)sp, OperandBase(function, (int)fp) + ins.I2, ins.I1);
                    if (ins.I0 < pc)
                    {
                        pc = ins.I0;
                        goto BackEdge;
                    }

                    pc = ins.I0;
                    break;

                case Op.BrIf:
                    sp--;
                    if ((int)stack[(int)sp].A != 0)
                    {
                        if (ins.Flags != 0)
                        {
                            sp = KeepValues(stack, (int)sp, OperandBase(function, (int)fp) + ins.I2, ins.I1);
                        }

                        if (ins.I0 < pc)
                        {
                            pc = ins.I0;
                            goto BackEdge;
                        }

                        pc = ins.I0;
                    }

                    break;

                case Op.BrTable:
                {
                    sp--;
                    var index = (uint)stack[(int)sp].A;
                    var count = ins.I1;
                    var target = function.Code.BranchTables[ins.I0 + (int)Math.Min(index, (uint)(count - 1))];
                    sp = KeepValues(stack, (int)sp, OperandBase(function, (int)fp) + target.Height, target.Arity);
                    if (target.Pc < pc)
                    {
                        pc = target.Pc;
                        goto BackEdge;
                    }

                    pc = target.Pc;
                    break;
                }

                case Op.Return:
                case Op.End:
                    arity = ins.I1;
                    goto DoReturn;

                case Op.Call:
                    callee = instance.Functions[ins.I0];
                    goto DoCall;

                case Op.CallIndirect:
                    sp--;
                    callee = GetIndirectFunction(instance.Tables[ins.I0], stack[(int)sp].A, instance.Types[ins.I1]);
                    goto DoCall;

                case Op.CallRef:
                    sp--;
                    callee = (ManagedFunction?)stack[(int)sp].R;
                    if (callee is null)
                        Traps.Throw(Traps.NullFunctionReference());

                    goto DoCall;

                case Op.ReturnCall:
                    callee = instance.Functions[ins.I0];
                    goto DoTailCall;

                case Op.ReturnCallIndirect:
                    sp--;
                    callee = GetIndirectFunction(instance.Tables[ins.I0], stack[(int)sp].A, instance.Types[ins.I1]);
                    goto DoTailCall;

                case Op.ReturnCallRef:
                    sp--;
                    callee = (ManagedFunction?)stack[(int)sp].R;
                    if (callee is null)
                        Traps.Throw(Traps.NullFunctionReference());

                    goto DoTailCall;

                case Op.Throw:
                {
                    var tag = instance.Tags[ins.I0];
                    var count = tag.FunctionType.Parameters.Length;
                    var payload = count == 0 ? [] : new Slot[count];
                    Array.Copy(stack, (int)sp - count, payload, 0, count);
                    sp -= count;
                    exception = CreateException(tag, payload);
                    goto HandleException;
                }

                case Op.ThrowRef:
                    sp--;
                    exception = (ManagedException?)stack[(int)sp].R;
                    if (exception is null)
                        Traps.Throw(Traps.NullExceptionReference());

                    goto HandleException;

                case Op.Drop:
                    sp--;
                    break;

                case Op.Select:
                    sp -= 2;
                    if ((int)stack[(int)(sp + 1)].A == 0)
                    {
                        stack[(int)(sp - 1)] = stack[(int)sp];
                    }

                    break;

                // ------------------------------------------------------------------------------------------------
                // Variables and tables
                // ------------------------------------------------------------------------------------------------
                case Op.LocalGet:
                    CopySlot(ref stack[(int)(fp + ins.I0)], ref stack[(int)(sp++)]);
                    break;

                case Op.LocalSet:
                    CopySlot(ref stack[(int)(--sp)], ref stack[(int)(fp + ins.I0)]);
                    break;

                case Op.LocalTee:
                    CopySlot(ref stack[(int)(sp - 1)], ref stack[(int)(fp + ins.I0)]);
                    break;

                case Op.GlobalGet:
                    CopySlot(ref instance.Globals[ins.I0].Value, ref stack[(int)(sp++)]);
                    break;

                case Op.GlobalSet:
                    instance.Globals[ins.I0].Value = stack[(int)(--sp)];
                    break;

                // ------------------------------------------------------------------------------------------------
                // Memory
                // ------------------------------------------------------------------------------------------------
                case Op.I32Load:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Unsafe.ReadUnaligned<int>(memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 4));
                    break;
                }

                case Op.I64Load:
                case Op.F64Load:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Unsafe.ReadUnaligned<long>(memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 8));
                    break;
                }

                case Op.F32Load:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Unsafe.ReadUnaligned<int>(memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 4));
                    break;
                }

                case Op.I32Load8S:
                case Op.I64Load8S:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = *(sbyte*)memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 1);
                    break;
                }

                case Op.I32Load8U:
                case Op.I64Load8U:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = *memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 1);
                    break;
                }

                case Op.I32Load16S:
                case Op.I64Load16S:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Unsafe.ReadUnaligned<short>(memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 2));
                    break;
                }

                case Op.I32Load16U:
                case Op.I64Load16U:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Unsafe.ReadUnaligned<ushort>(memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 2));
                    break;
                }

                case Op.I64Load32S:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Unsafe.ReadUnaligned<int>(memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 4));
                    break;
                }

                case Op.I64Load32U:
                {
                    var memory = instance.Memories[ins.I0];
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Unsafe.ReadUnaligned<uint>(memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, 4));
                    break;
                }

                case Op.I32Store:
                case Op.F32Store:
                case Op.I64Store32:
                {
                    sp -= 2;
                    var memory = instance.Memories[ins.I0];
                    Unsafe.WriteUnaligned(memory.GetAddress(Address(memory, stack[(int)sp].A), (ulong)ins.L0, 4), (int)stack[(int)(sp + 1)].A);
                    break;
                }

                case Op.I64Store:
                case Op.F64Store:
                {
                    sp -= 2;
                    var memory = instance.Memories[ins.I0];
                    Unsafe.WriteUnaligned(memory.GetAddress(Address(memory, stack[(int)sp].A), (ulong)ins.L0, 8), stack[(int)(sp + 1)].A);
                    break;
                }

                case Op.I32Store8:
                case Op.I64Store8:
                {
                    sp -= 2;
                    var memory = instance.Memories[ins.I0];
                    *memory.GetAddress(Address(memory, stack[(int)sp].A), (ulong)ins.L0, 1) = (byte)stack[(int)(sp + 1)].A;
                    break;
                }

                case Op.I32Store16:
                case Op.I64Store16:
                {
                    sp -= 2;
                    var memory = instance.Memories[ins.I0];
                    Unsafe.WriteUnaligned(memory.GetAddress(Address(memory, stack[(int)sp].A), (ulong)ins.L0, 2), (short)stack[(int)(sp + 1)].A);
                    break;
                }

                // ------------------------------------------------------------------------------------------------
                // Constants and numbers
                // ------------------------------------------------------------------------------------------------
                case Op.I32Const:
                case Op.I64Const:
                case Op.F32Const:
                case Op.F64Const:
                    SetNumber(ref stack[(int)(sp++)], ins.L0);
                    break;

                case Op.I32Eqz: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A == 0 ? 1 : 0; break; }
                case Op.I32Eq: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A == (int)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32Ne: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A != (int)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32LtS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A < (int)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32LtU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (uint)slot.A < (uint)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32GtS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A > (int)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32GtU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (uint)slot.A > (uint)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32LeS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A <= (int)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32LeU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (uint)slot.A <= (uint)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32GeS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A >= (int)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I32GeU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (uint)slot.A >= (uint)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64Eqz: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = slot.A == 0 ? 1 : 0; break; }
                case Op.I64Eq: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = slot.A == stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64Ne: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = slot.A != stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64LtS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = slot.A < stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64LtU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (ulong)slot.A < (ulong)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64GtS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = slot.A > stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64GtU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (ulong)slot.A > (ulong)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64LeS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = slot.A <= stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64LeU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (ulong)slot.A <= (ulong)stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64GeS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = slot.A >= stack[(int)sp].A ? 1 : 0; break; }
                case Op.I64GeU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (ulong)slot.A >= (ulong)stack[(int)sp].A ? 1 : 0; break; }
                case Op.F32Eq: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F32(slot.A) == Numerics.F32(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F32Ne: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F32(slot.A) != Numerics.F32(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F32Lt: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F32(slot.A) < Numerics.F32(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F32Gt: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F32(slot.A) > Numerics.F32(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F32Le: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F32(slot.A) <= Numerics.F32(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F32Ge: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F32(slot.A) >= Numerics.F32(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F64Eq: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F64(slot.A) == Numerics.F64(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F64Ne: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F64(slot.A) != Numerics.F64(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F64Lt: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F64(slot.A) < Numerics.F64(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F64Gt: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F64(slot.A) > Numerics.F64(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F64Le: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F64(slot.A) <= Numerics.F64(stack[(int)sp].A) ? 1 : 0; break; }
                case Op.F64Ge: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.F64(slot.A) >= Numerics.F64(stack[(int)sp].A) ? 1 : 0; break; }

                case Op.I32Clz: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = BitOperations.LeadingZeroCount((uint)slot.A); break; }
                case Op.I32Ctz: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (uint)slot.A == 0 ? 32 : BitOperations.TrailingZeroCount((uint)slot.A); break; }
                case Op.I32Popcnt: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = BitOperations.PopCount((uint)slot.A); break; }
                case Op.I32Add: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A + (int)stack[(int)sp].A; break; }
                case Op.I32Sub: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A - (int)stack[(int)sp].A; break; }
                case Op.I32Mul: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A * (int)stack[(int)sp].A; break; }
                case Op.I32DivS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.DivS((int)slot.A, (int)stack[(int)sp].A); break; }
                case Op.I32DivU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)Numerics.DivU((uint)slot.A, (uint)stack[(int)sp].A); break; }
                case Op.I32RemS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.RemS((int)slot.A, (int)stack[(int)sp].A); break; }
                case Op.I32RemU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)Numerics.RemU((uint)slot.A, (uint)stack[(int)sp].A); break; }
                case Op.I32And: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A & (int)stack[(int)sp].A; break; }
                case Op.I32Or: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A | (int)stack[(int)sp].A; break; }
                case Op.I32Xor: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A ^ (int)stack[(int)sp].A; break; }
                case Op.I32Shl: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A << ((int)stack[(int)sp].A & 31); break; }
                case Op.I32ShrS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A >> ((int)stack[(int)sp].A & 31); break; }
                case Op.I32ShrU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)((uint)slot.A >> ((int)stack[(int)sp].A & 31)); break; }
                case Op.I32Rotl: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Rotl((int)slot.A, (int)stack[(int)sp].A); break; }
                case Op.I32Rotr: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Rotr((int)slot.A, (int)stack[(int)sp].A); break; }
                case Op.I64Clz: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = BitOperations.LeadingZeroCount((ulong)slot.A); break; }
                case Op.I64Ctz: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = slot.A == 0 ? 64 : BitOperations.TrailingZeroCount(slot.A); break; }
                case Op.I64Popcnt: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = BitOperations.PopCount((ulong)slot.A); break; }
                case Op.I64Add: sp--; stack[(int)(sp - 1)].A += stack[(int)sp].A; break;
                case Op.I64Sub: sp--; stack[(int)(sp - 1)].A -= stack[(int)sp].A; break;
                case Op.I64Mul: sp--; stack[(int)(sp - 1)].A *= stack[(int)sp].A; break;
                case Op.I64DivS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.DivS(slot.A, stack[(int)sp].A); break; }
                case Op.I64DivU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (long)Numerics.DivU((ulong)slot.A, (ulong)stack[(int)sp].A); break; }
                case Op.I64RemS: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.RemS(slot.A, stack[(int)sp].A); break; }
                case Op.I64RemU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (long)Numerics.RemU((ulong)slot.A, (ulong)stack[(int)sp].A); break; }
                case Op.I64And: sp--; stack[(int)(sp - 1)].A &= stack[(int)sp].A; break;
                case Op.I64Or: sp--; stack[(int)(sp - 1)].A |= stack[(int)sp].A; break;
                case Op.I64Xor: sp--; stack[(int)(sp - 1)].A ^= stack[(int)sp].A; break;
                case Op.I64Shl: sp--; stack[(int)(sp - 1)].A <<= (int)(stack[(int)sp].A & 63); break;
                case Op.I64ShrS: sp--; stack[(int)(sp - 1)].A >>= (int)(stack[(int)sp].A & 63); break;
                case Op.I64ShrU: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (long)((ulong)slot.A >> (int)(stack[(int)sp].A & 63)); break; }
                case Op.I64Rotl: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Rotl(slot.A, stack[(int)sp].A); break; }
                case Op.I64Rotr: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Rotr(slot.A, stack[(int)sp].A); break; }

                case Op.F32Abs: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)((uint)slot.A & 0x7FFF_FFFF); break; }
                case Op.F32Neg: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)((uint)slot.A ^ 0x8000_0000); break; }
                case Op.F32Sqrt: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(MathF.Sqrt(Numerics.F32(slot.A))); break; }
                case Op.F32Add: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.F32(slot.A) + Numerics.F32(stack[(int)sp].A)); break; }
                case Op.F32Sub: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.F32(slot.A) - Numerics.F32(stack[(int)sp].A)); break; }
                case Op.F32Mul: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.F32(slot.A) * Numerics.F32(stack[(int)sp].A)); break; }
                case Op.F32Div: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.F32(slot.A) / Numerics.F32(stack[(int)sp].A)); break; }
                case Op.F32Copysign: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)(((uint)slot.A & 0x7FFF_FFFF) | ((uint)stack[(int)sp].A & 0x8000_0000)); break; }
                case Op.F64Abs: stack[(int)(sp - 1)].A &= 0x7FFF_FFFF_FFFF_FFFF; break;
                case Op.F64Neg: stack[(int)(sp - 1)].A ^= unchecked((long)0x8000_0000_0000_0000); break;
                case Op.F64Sqrt: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Math.Sqrt(Numerics.F64(slot.A))); break; }
                case Op.F64Add: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.F64(slot.A) + Numerics.F64(stack[(int)sp].A)); break; }
                case Op.F64Sub: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.F64(slot.A) - Numerics.F64(stack[(int)sp].A)); break; }
                case Op.F64Mul: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.F64(slot.A) * Numerics.F64(stack[(int)sp].A)); break; }
                case Op.F64Div: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.F64(slot.A) / Numerics.F64(stack[(int)sp].A)); break; }
                case Op.F64Copysign: { sp--; ref var slot = ref stack[(int)(sp - 1)]; slot.A = (slot.A & 0x7FFF_FFFF_FFFF_FFFF) | (stack[(int)sp].A & unchecked((long)0x8000_0000_0000_0000)); break; }

                case Op.I32WrapI64: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A; break; }
                case Op.I64ExtendI32S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A; break; }
                case Op.I64ExtendI32U: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (uint)slot.A; break; }
                case Op.F32ConvertI32S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits((float)(int)slot.A); break; }
                case Op.F32ConvertI32U: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits((float)(uint)slot.A); break; }
                case Op.F32ConvertI64S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.ConvertI64ToF32(slot.A)); break; }
                case Op.F32ConvertI64U: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.ConvertU64ToF32((ulong)slot.A)); break; }
                case Op.F32DemoteF64: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.Demote(Numerics.F64(slot.A))); break; }
                case Op.F64ConvertI32S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits((double)(int)slot.A); break; }
                case Op.F64ConvertI32U: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits((double)(uint)slot.A); break; }
                case Op.F64ConvertI64S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits((double)slot.A); break; }
                case Op.F64ConvertI64U: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.ConvertU64ToF64((ulong)slot.A)); break; }
                case Op.F64PromoteF32: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = Numerics.Bits(Numerics.Promote(Numerics.F32(slot.A))); break; }
                case Op.I32ReinterpretF32:
                case Op.F32ReinterpretI32:
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A;
                    break;
                }
                case Op.I64ReinterpretF64:
                case Op.F64ReinterpretI64:
                    break;
                case Op.I32Extend8S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (sbyte)slot.A; break; }
                case Op.I32Extend16S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (short)slot.A; break; }
                case Op.I64Extend8S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (sbyte)slot.A; break; }
                case Op.I64Extend16S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (short)slot.A; break; }
                case Op.I64Extend32S: { ref var slot = ref stack[(int)(sp - 1)]; slot.A = (int)slot.A; break; }

                // ------------------------------------------------------------------------------------------------
                // References
                // ------------------------------------------------------------------------------------------------

                case Op.BrOnNull:
                    sp--;
                    if (stack[(int)sp].R is null)
                    {
                        if (ins.Flags != 0)
                        {
                            sp = KeepValues(stack, (int)sp, OperandBase(function, (int)fp) + ins.I2, ins.I1);
                        }

                        if (ins.I0 < pc)
                        {
                            pc = ins.I0;
                            goto BackEdge;
                        }

                        pc = ins.I0;
                    }
                    else
                    {
                        sp++;
                    }

                    break;

                case Op.BrOnNonNull:
                    if (stack[(int)(sp - 1)].R is not null)
                    {
                        if (ins.Flags != 0)
                        {
                            sp = KeepValues(stack, (int)sp, OperandBase(function, (int)fp) + ins.I2, ins.I1);
                        }

                        if (ins.I0 < pc)
                        {
                            pc = ins.I0;
                            goto BackEdge;
                        }

                        pc = ins.I0;
                    }
                    else
                    {
                        sp--;
                    }

                    break;

                case Op.BrOnCast:
                case Op.BrOnCastFail:
                {
                    var matches = RuntimeTypes.Matches(stack[(int)(sp - 1)].R, (WasmHeapKind)(ins.Flags >> CastFlags.HeapShift), instance.GetHeapType(ins.I2), (ins.Flags & CastFlags.Nullable) != 0);
                    if (matches == (ins.Op == Op.BrOnCast))
                    {
                        if ((ins.Flags & CastFlags.NeedsCopy) != 0)
                        {
                            ref readonly var kept = ref function.Code.BranchTables[ins.I1];
                            sp = KeepValues(stack, (int)sp, OperandBase(function, (int)fp) + kept.Height, kept.Arity);
                        }

                        if (ins.I0 < pc)
                        {
                            pc = ins.I0;
                            goto BackEdge;
                        }

                        pc = ins.I0;
                    }

                    break;
                }

                // ------------------------------------------------------------------------------------------------
                // Fused operations (see InstructionFuser): pc skips the other instructions of the sequence
                // ------------------------------------------------------------------------------------------------
                case Op.LocalGetLocalGet:
                    CopySlot(ref stack[(int)(fp + ins.I0)], ref stack[(int)sp]);
                    CopySlot(ref stack[(int)(fp + ins.I1)], ref stack[(int)(sp + 1)]);
                    sp += 2;
                    pc++;
                    break;

                case Op.LocalGetConst:
                    CopySlot(ref stack[(int)(fp + ins.I0)], ref stack[(int)sp]);
                    SetNumber(ref stack[(int)(sp + 1)], ins.L0);
                    sp += 2;
                    pc++;
                    break;

                case Op.LocalGetI32ConstI32Add:
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A + (int)ins.L0);
                    pc += 2;
                    break;

                case Op.I32ConstI32Add:
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A + (int)ins.L0;
                    pc++;
                    break;
                }

                case Op.LocalGetI32Load:
                {
                    var memory = instance.Memories[ins.Flags];
                    SetNumber(ref stack[(int)(sp++)], Unsafe.ReadUnaligned<int>(memory.GetAddress(Address(memory, stack[(int)(fp + ins.I0)].A), (ulong)ins.L0, 4)));
                    pc++;
                    break;
                }

                // The operation of a number and a constant, or a local, on the slot of the number
                case Op.I32ConstBinaryFirst: // i32.const, i32.sub
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A - (int)ins.L0;
                    pc++;
                    break;
                }

                case Op.I32ConstBinaryFirst + 1: // i32.const, i32.mul
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A * (int)ins.L0;
                    pc++;
                    break;
                }

                case Op.I32ConstBinaryFirst + 2: // i32.const, i32.and
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A & (int)ins.L0;
                    pc++;
                    break;
                }

                case Op.I32ConstBinaryFirst + 3: // i32.const, i32.or
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A | (int)ins.L0;
                    pc++;
                    break;
                }

                case Op.I32ConstBinaryFirst + 4: // i32.const, i32.xor
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A ^ (int)ins.L0;
                    pc++;
                    break;
                }

                case Op.I32ConstBinaryFirst + 5: // i32.const, i32.shl
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A << ((int)ins.L0 & 31);
                    pc++;
                    break;
                }

                case Op.I32ConstBinaryFirst + 6: // i32.const, i32.shr_s
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A >> ((int)ins.L0 & 31);
                    pc++;
                    break;
                }

                case Op.I32ConstBinaryFirst + 7: // i32.const, i32.shr_u
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)((uint)(int)slot.A >> ((int)ins.L0 & 31));
                    pc++;
                    break;
                }

                case Op.I32ConstBinaryFirst + 8: // i32.const, i32.rotl
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Numerics.Rotl((int)slot.A, (int)ins.L0);
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst: // i64.const, i64.add
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A += ins.L0;
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 1: // i64.const, i64.sub
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A -= ins.L0;
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 2: // i64.const, i64.mul
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A *= ins.L0;
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 3: // i64.const, i64.and
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A &= ins.L0;
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 4: // i64.const, i64.or
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A |= ins.L0;
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 5: // i64.const, i64.xor
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A ^= ins.L0;
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 6: // i64.const, i64.shl
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A <<= (int)(ins.L0 & 63);
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 7: // i64.const, i64.shr_s
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A >>= (int)(ins.L0 & 63);
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 8: // i64.const, i64.shr_u
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (long)((ulong)slot.A >> (int)(ins.L0 & 63));
                    pc++;
                    break;
                }

                case Op.I64ConstBinaryFirst + 9: // i64.const, i64.rotl
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Numerics.Rotl(slot.A, ins.L0);
                    pc++;
                    break;
                }

                case Op.LocalGetI32ConstBinaryFirst: // local.get, i32.const, i32.sub
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A - (int)ins.L0);
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstBinaryFirst + 1: // local.get, i32.const, i32.mul
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A * (int)ins.L0);
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstBinaryFirst + 2: // local.get, i32.const, i32.and
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A & (int)ins.L0);
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstBinaryFirst + 3: // local.get, i32.const, i32.or
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A | (int)ins.L0);
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstBinaryFirst + 4: // local.get, i32.const, i32.xor
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A ^ (int)ins.L0);
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstBinaryFirst + 5: // local.get, i32.const, i32.shl
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A << ((int)ins.L0 & 31));
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstBinaryFirst + 6: // local.get, i32.const, i32.shr_s
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A >> ((int)ins.L0 & 31));
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstBinaryFirst + 7: // local.get, i32.const, i32.shr_u
                    SetNumber(ref stack[(int)(sp++)], (int)((uint)(int)stack[(int)(fp + ins.I0)].A >> ((int)ins.L0 & 31)));
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstBinaryFirst + 8: // local.get, i32.const, i32.rotl
                    SetNumber(ref stack[(int)(sp++)], Numerics.Rotl((int)stack[(int)(fp + ins.I0)].A, (int)ins.L0));
                    pc += 2;
                    break;

                case Op.LocalGetBinaryFirst: // local.get, i32.add
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A + (int)stack[(int)(fp + ins.I0)].A;
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 1: // local.get, i32.sub
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A - (int)stack[(int)(fp + ins.I0)].A;
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 2: // local.get, i32.mul
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A * (int)stack[(int)(fp + ins.I0)].A;
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 3: // local.get, i32.and
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A & (int)stack[(int)(fp + ins.I0)].A;
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 4: // local.get, i32.or
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A | (int)stack[(int)(fp + ins.I0)].A;
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 5: // local.get, i32.xor
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = (int)slot.A ^ (int)stack[(int)(fp + ins.I0)].A;
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 6: // local.get, i64.add
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A += stack[(int)(fp + ins.I0)].A;
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 7: // local.get, i64.xor
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A ^= stack[(int)(fp + ins.I0)].A;
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 8: // local.get, f64.add
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Numerics.Bits(Numerics.F64(slot.A) + Numerics.F64(stack[(int)(fp + ins.I0)].A));
                    pc++;
                    break;
                }

                case Op.LocalGetBinaryFirst + 9: // local.get, f64.mul
                {
                    ref var slot = ref stack[(int)(sp - 1)];
                    slot.A = Numerics.Bits(Numerics.F64(slot.A) * Numerics.F64(stack[(int)(fp + ins.I0)].A));
                    pc++;
                    break;
                }

                case Op.I32ConstI32ShlI32Add:
                    sp--;
                    stack[(int)(sp - 1)].A = (int)stack[(int)(sp - 1)].A + ((int)stack[(int)sp].A << ((int)ins.L0 & 31));
                    pc += 2;
                    break;

                case Op.LocalGetI32ConstI32AddLocalSet:
                    SetNumber(ref stack[(int)(fp + ins.I2)], (int)stack[(int)(fp + ins.I0)].A + ins.I1);
                    pc += 3;
                    break;

                case Op.LocalGetI32ConstI32AddLocalTee:
                {
                    var sum = (int)stack[(int)(fp + ins.I0)].A + ins.I1;
                    SetNumber(ref stack[(int)(fp + ins.I2)], sum);
                    SetNumber(ref stack[(int)(sp++)], sum);
                    pc += 3;
                    break;
                }

                case Op.LocalGetI64Load:
                {
                    var memory = instance.Memories[ins.Flags];
                    SetNumber(ref stack[(int)(sp++)], Unsafe.ReadUnaligned<long>(memory.GetAddress(Address(memory, stack[(int)(fp + ins.I0)].A), (ulong)ins.L0, 8)));
                    pc++;
                    break;
                }

                case Op.LocalGetI32Load8U:
                {
                    var memory = instance.Memories[ins.Flags];
                    SetNumber(ref stack[(int)(sp++)], *memory.GetAddress(Address(memory, stack[(int)(fp + ins.I0)].A), (ulong)ins.L0, 1));
                    pc++;
                    break;
                }

                case Op.LocalSetLocalGet:
                    CopySlot(ref stack[(int)(sp - 1)], ref stack[(int)(fp + ins.I0)]);
                    CopySlot(ref stack[(int)(fp + ins.I1)], ref stack[(int)(sp - 1)]);
                    pc++;
                    break;

                case Op.LocalTeeLocalGet:
                    CopySlot(ref stack[(int)(sp - 1)], ref stack[(int)(fp + ins.I0)]);
                    CopySlot(ref stack[(int)(fp + ins.I1)], ref stack[(int)(sp++)]);
                    pc++;
                    break;

                case Op.I32CompareBrIfFirst: // i32.eqz, br_if
                    sp--;
                    pc++;
                    if ((int)stack[(int)sp].A == 0)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 1: // i32.eq, br_if
                    sp -= 2;
                    pc++;
                    if ((int)stack[(int)sp].A == (int)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 2: // i32.ne, br_if
                    sp -= 2;
                    pc++;
                    if ((int)stack[(int)sp].A != (int)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 3: // i32.lt_s, br_if
                    sp -= 2;
                    pc++;
                    if ((int)stack[(int)sp].A < (int)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 4: // i32.lt_u, br_if
                    sp -= 2;
                    pc++;
                    if ((uint)stack[(int)sp].A < (uint)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 5: // i32.gt_s, br_if
                    sp -= 2;
                    pc++;
                    if ((int)stack[(int)sp].A > (int)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 6: // i32.gt_u, br_if
                    sp -= 2;
                    pc++;
                    if ((uint)stack[(int)sp].A > (uint)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 7: // i32.le_s, br_if
                    sp -= 2;
                    pc++;
                    if ((int)stack[(int)sp].A <= (int)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 8: // i32.le_u, br_if
                    sp -= 2;
                    pc++;
                    if ((uint)stack[(int)sp].A <= (uint)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 9: // i32.ge_s, br_if
                    sp -= 2;
                    pc++;
                    if ((int)stack[(int)sp].A >= (int)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                case Op.I32CompareBrIfFirst + 10: // i32.ge_u, br_if
                    sp -= 2;
                    pc++;
                    if ((uint)stack[(int)sp].A >= (uint)stack[(int)(sp + 1)].A)
                        goto FusedBrIf;

                    break;

                // The jump of an if is taken when the condition is false
                case Op.I32CompareJumpIfZeroFirst: // i32.eqz, if
                    sp--;
                    pc = (int)stack[(int)sp].A == 0 ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 1: // i32.eq, if
                    sp -= 2;
                    pc = (int)stack[(int)sp].A == (int)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 2: // i32.ne, if
                    sp -= 2;
                    pc = (int)stack[(int)sp].A != (int)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 3: // i32.lt_s, if
                    sp -= 2;
                    pc = (int)stack[(int)sp].A < (int)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 4: // i32.lt_u, if
                    sp -= 2;
                    pc = (uint)stack[(int)sp].A < (uint)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 5: // i32.gt_s, if
                    sp -= 2;
                    pc = (int)stack[(int)sp].A > (int)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 6: // i32.gt_u, if
                    sp -= 2;
                    pc = (uint)stack[(int)sp].A > (uint)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 7: // i32.le_s, if
                    sp -= 2;
                    pc = (int)stack[(int)sp].A <= (int)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 8: // i32.le_u, if
                    sp -= 2;
                    pc = (uint)stack[(int)sp].A <= (uint)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 9: // i32.ge_s, if
                    sp -= 2;
                    pc = (int)stack[(int)sp].A >= (int)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.I32CompareJumpIfZeroFirst + 10: // i32.ge_u, if
                    sp -= 2;
                    pc = (uint)stack[(int)sp].A >= (uint)stack[(int)(sp + 1)].A ? pc + 1 : ins.I0;
                    break;

                case Op.LocalGetLocalGetBinaryFirst: // local.get, local.get, i32.add
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A + (int)stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 1: // local.get, local.get, i32.sub
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A - (int)stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 2: // local.get, local.get, i32.mul
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A * (int)stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 3: // local.get, local.get, i32.and
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A & (int)stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 4: // local.get, local.get, i32.or
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A | (int)stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 5: // local.get, local.get, i32.xor
                    SetNumber(ref stack[(int)(sp++)], (int)stack[(int)(fp + ins.I0)].A ^ (int)stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 6: // local.get, local.get, i64.add
                    SetNumber(ref stack[(int)(sp++)], stack[(int)(fp + ins.I0)].A + stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 7: // local.get, local.get, i64.sub
                    SetNumber(ref stack[(int)(sp++)], stack[(int)(fp + ins.I0)].A - stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 8: // local.get, local.get, i64.mul
                    SetNumber(ref stack[(int)(sp++)], stack[(int)(fp + ins.I0)].A * stack[(int)(fp + ins.I1)].A);
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 9: // local.get, local.get, f64.add
                    SetNumber(ref stack[(int)(sp++)], Numerics.Bits(Numerics.F64(stack[(int)(fp + ins.I0)].A) + Numerics.F64(stack[(int)(fp + ins.I1)].A)));
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 10: // local.get, local.get, f64.sub
                    SetNumber(ref stack[(int)(sp++)], Numerics.Bits(Numerics.F64(stack[(int)(fp + ins.I0)].A) - Numerics.F64(stack[(int)(fp + ins.I1)].A)));
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 11: // local.get, local.get, f64.mul
                    SetNumber(ref stack[(int)(sp++)], Numerics.Bits(Numerics.F64(stack[(int)(fp + ins.I0)].A) * Numerics.F64(stack[(int)(fp + ins.I1)].A)));
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetBinaryFirst + 12: // local.get, local.get, f64.div
                    SetNumber(ref stack[(int)(sp++)], Numerics.Bits(Numerics.F64(stack[(int)(fp + ins.I0)].A) / Numerics.F64(stack[(int)(fp + ins.I1)].A)));
                    pc += 2;
                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst: // local.get, local.get, i32.eq, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A == (int)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 1: // local.get, local.get, i32.ne, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A != (int)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 2: // local.get, local.get, i32.lt_s, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A < (int)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 3: // local.get, local.get, i32.lt_u, br_if
                    pc += 3;
                    if ((uint)stack[(int)(fp + ins.I1)].A < (uint)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 4: // local.get, local.get, i32.gt_s, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A > (int)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 5: // local.get, local.get, i32.gt_u, br_if
                    pc += 3;
                    if ((uint)stack[(int)(fp + ins.I1)].A > (uint)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 6: // local.get, local.get, i32.le_s, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A <= (int)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 7: // local.get, local.get, i32.le_u, br_if
                    pc += 3;
                    if ((uint)stack[(int)(fp + ins.I1)].A <= (uint)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 8: // local.get, local.get, i32.ge_s, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A >= (int)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareBrIfFirst + 9: // local.get, local.get, i32.ge_u, br_if
                    pc += 3;
                    if ((uint)stack[(int)(fp + ins.I1)].A >= (uint)stack[(int)(fp + ins.I2)].A)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst: // local.get, i32.const, i32.eq, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A == ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 1: // local.get, i32.const, i32.ne, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A != ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 2: // local.get, i32.const, i32.lt_s, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A < ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 3: // local.get, i32.const, i32.lt_u, br_if
                    pc += 3;
                    if ((uint)stack[(int)(fp + ins.I1)].A < (uint)ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 4: // local.get, i32.const, i32.gt_s, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A > ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 5: // local.get, i32.const, i32.gt_u, br_if
                    pc += 3;
                    if ((uint)stack[(int)(fp + ins.I1)].A > (uint)ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 6: // local.get, i32.const, i32.le_s, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A <= ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 7: // local.get, i32.const, i32.le_u, br_if
                    pc += 3;
                    if ((uint)stack[(int)(fp + ins.I1)].A <= (uint)ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 8: // local.get, i32.const, i32.ge_s, br_if
                    pc += 3;
                    if ((int)stack[(int)(fp + ins.I1)].A >= ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetConstCompareBrIfFirst + 9: // local.get, i32.const, i32.ge_u, br_if
                    pc += 3;
                    if ((uint)stack[(int)(fp + ins.I1)].A >= (uint)ins.I2)
                        goto FusedBrIf;

                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst: // local.get, local.get, i32.eq, if
                    pc = (int)stack[(int)(fp + ins.I1)].A == (int)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 1: // local.get, local.get, i32.ne, if
                    pc = (int)stack[(int)(fp + ins.I1)].A != (int)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 2: // local.get, local.get, i32.lt_s, if
                    pc = (int)stack[(int)(fp + ins.I1)].A < (int)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 3: // local.get, local.get, i32.lt_u, if
                    pc = (uint)stack[(int)(fp + ins.I1)].A < (uint)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 4: // local.get, local.get, i32.gt_s, if
                    pc = (int)stack[(int)(fp + ins.I1)].A > (int)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 5: // local.get, local.get, i32.gt_u, if
                    pc = (uint)stack[(int)(fp + ins.I1)].A > (uint)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 6: // local.get, local.get, i32.le_s, if
                    pc = (int)stack[(int)(fp + ins.I1)].A <= (int)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 7: // local.get, local.get, i32.le_u, if
                    pc = (uint)stack[(int)(fp + ins.I1)].A <= (uint)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 8: // local.get, local.get, i32.ge_s, if
                    pc = (int)stack[(int)(fp + ins.I1)].A >= (int)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetLocalGetCompareJumpIfZeroFirst + 9: // local.get, local.get, i32.ge_u, if
                    pc = (uint)stack[(int)(fp + ins.I1)].A >= (uint)stack[(int)(fp + ins.I2)].A ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst: // local.get, i32.const, i32.eq, if
                    pc = (int)stack[(int)(fp + ins.I1)].A == ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 1: // local.get, i32.const, i32.ne, if
                    pc = (int)stack[(int)(fp + ins.I1)].A != ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 2: // local.get, i32.const, i32.lt_s, if
                    pc = (int)stack[(int)(fp + ins.I1)].A < ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 3: // local.get, i32.const, i32.lt_u, if
                    pc = (uint)stack[(int)(fp + ins.I1)].A < (uint)ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 4: // local.get, i32.const, i32.gt_s, if
                    pc = (int)stack[(int)(fp + ins.I1)].A > ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 5: // local.get, i32.const, i32.gt_u, if
                    pc = (uint)stack[(int)(fp + ins.I1)].A > (uint)ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 6: // local.get, i32.const, i32.le_s, if
                    pc = (int)stack[(int)(fp + ins.I1)].A <= ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 7: // local.get, i32.const, i32.le_u, if
                    pc = (uint)stack[(int)(fp + ins.I1)].A <= (uint)ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 8: // local.get, i32.const, i32.ge_s, if
                    pc = (int)stack[(int)(fp + ins.I1)].A >= ins.I2 ? pc + 3 : ins.I0;
                    break;

                case Op.LocalGetConstCompareJumpIfZeroFirst + 9: // local.get, i32.const, i32.ge_u, if
                    pc = (uint)stack[(int)(fp + ins.I1)].A >= (uint)ins.I2 ? pc + 3 : ins.I0;
                    break;

                default:
                {
                    // A copy of sp is passed by reference: the address of sp would make the JIT keep it in memory in the whole loop
                    var extendedSp = (int)sp;
                    ExecuteExtended(in ins, instance, stack, ref extendedSp);
                    sp = extendedSp;
                    stack = _stack;
                    break;
                }
            }

            continue;

        FusedBrIf:
            // A comparison followed by a br_if whose branch is taken: pc is after the br_if, the operation has the target of the
            // br_if (I0) and, when its flags are not 0, the values it keeps (I1 values at the height I2)
            if (ins.Flags != 0)
            {
                sp = KeepValues(stack, (int)sp, OperandBase(function, (int)fp) + ins.I2, ins.I1);
            }

            if (ins.I0 < pc)
            {
                pc = ins.I0;
                goto BackEdge;
            }

            pc = ins.I0;
            continue;

        BackEdge:
            // A loop: the host can interrupt it, and a loop that runs many times continues in .NET code (OSR)
            if (Volatile.Read(ref _interruptRequested))
            {
                // The action can call functions, which can replace the stack
                CheckInterruptSlow();
                stack = _stack;
            }

            if (++function.Code.BackEdgeCount >= _osrThreshold && TryOsr(function, (int)fp, pc, out exception))
            {
                stack = _stack;
                if (exception is not null)
                {
                    // The compiled code did not catch the exception: the callers handle it
                    unwindCurrentFrame = true;
                    goto HandleException;
                }

                arity = function.Code.Results.Length;
                sp = fp + arity;
                goto DoReturn;
            }

            continue;

        DoCall:
            if (callee is CodeFunction interpreted)
            {
                var calleeCode = interpreted.Code;
                if (calleeCode.Compiled is null && !(ShouldCompile(calleeCode) && CompileForCall(interpreted)))
                {
                    PushFrame(function, pc, (int)fp);
                    fp = (int)sp - interpreted.DefinedType.Parameters.Length;
                    function = interpreted;
                    instrs = calleeCode.Interpreted;
                    instance = interpreted.Instance;
                    sp = EnterFrame(calleeCode, (int)fp);
                    stack = _stack;
                    pc = 0;
                    if (Volatile.Read(ref _interruptRequested))
                    {
                        // The action can call functions, which can replace the stack
                        CheckInterruptSlow();
                        stack = _stack;
                    }

                    continue;
                }
            }

            {
                var calleeFp = (int)sp - callee!.DefinedType.Parameters.Length;
                exception = CallExternal(callee, calleeFp, (int)sp, instance);
                stack = _stack;
                if (exception is not null)
                    goto HandleException;

                sp = calleeFp + callee.DefinedType.Results.Length;
                if (Volatile.Read(ref _interruptRequested))
                {
                    // The host functions and the small compiled functions do not check the interruption
                    CheckInterruptSlow();
                    stack = _stack;
                }

                continue;
            }

        DoTailCall:
            {
                var parameterCount = callee!.DefinedType.Parameters.Length;
                CopySlots(stack, (int)sp - parameterCount, (int)fp, parameterCount);
                if (callee is not CodeFunction tailInterpreted || !IsInterpreted(tailInterpreted))
                {
                    exception = CallExternalTail(callee, (int)fp, instance);
                    stack = _stack;
                    if (exception is not null)
                    {
                        // The frame of the tail call is gone: the handlers of the caller handle the exception
                        unwindCurrentFrame = true;
                        goto HandleException;
                    }

                    if (_tailCallee is not CodeFunction tailCallee)
                    {
                        arity = callee.DefinedType.Results.Length;
                        sp = fp + arity;
                        goto DoReturn;
                    }

                    // The .NET code made a tail call to an interpreted function: its arguments are at the frame pointer
                    _tailCallee = null;
                    tailInterpreted = tailCallee;
                }

                function = tailInterpreted;
                instrs = function.Code.Interpreted;
                instance = function.Instance;
                sp = EnterFrame(function.Code, (int)fp);
                stack = _stack;
                pc = 0;
                if (Volatile.Read(ref _interruptRequested))
                {
                    // The action can call functions, which can replace the stack
                    CheckInterruptSlow();
                    stack = _stack;
                }

                continue;
            }

        DoReturn:
            // Most functions return one value: a copy of the slot, instead of Array.Copy (which copies the references with the
            // write barrier of the GC)
            if (arity == 1)
            {
                CopySlot(ref stack[(int)(sp - 1)], ref stack[(int)fp]);
            }
            else
            {
                CopySlots(stack, (int)sp - arity, (int)fp, arity);
            }

            sp = fp + arity;
            if (_frameCount == _entryFrames)
                return;

            {
                ref var frame = ref _frames[--_frameCount];
                function = frame.Function;
                frame.Function = null!;
                instrs = function.Code.InterpretedOfCaller;
                instance = function.Instance;
                pc = frame.Pc;
                fp = frame.Fp;
                continue;
            }

        HandleException:
            while (true)
            {
                if (!unwindCurrentFrame && FindHandler(function.Code, instance, pc - 1, exception!, out var clause))
                {
                    sp = OperandBase(function, (int)fp) + clause.Height;
                    var payload = exception!.Payload;
                    switch (clause.Kind)
                    {
                        case CatchKind.Catch:
                            Array.Copy(payload, 0, stack, (int)sp, payload.Length);
                            sp += payload.Length;
                            break;
                        case CatchKind.CatchRef:
                            Array.Copy(payload, 0, stack, (int)sp, payload.Length);
                            sp += payload.Length;
                            stack[(int)(sp++)] = new Slot { R = exception };
                            break;
                        case CatchKind.CatchAllRef:
                            stack[(int)(sp++)] = new Slot { R = exception };
                            break;
                    }

                    pc = clause.Pc;
                    exception = null;

                    // The clause can be the only backward branch of a loop
                    if (Volatile.Read(ref _interruptRequested))
                    {
                        CheckInterruptSlow();
                        stack = _stack;
                    }

                    break;
                }

                unwindCurrentFrame = false;
                if (_frameCount == _entryFrames)
                {
                    _pendingException = exception;
                    return;
                }

                ref var frame = ref _frames[--_frameCount];
                function = frame.Function;
                frame.Function = null!;
                instrs = function.Code.InterpretedOfCaller;
                instance = function.Instance;
                pc = frame.Pc;
                fp = frame.Fp;
            }
        }
    }
#pragma warning restore MA0051

    /// <summary>Compiles a function that is called: whether it is compiled (it is called as .NET code).</summary>
    private static bool CompileForCall(CodeFunction function)
    {
        TryCompile(function);
        return function.Code.Compiled is not null;
    }

    internal static bool FindHandler(CompiledCode code, ManagedInstance instance, int pc, ManagedException exception, out CatchClause clause) => FindClause(code, instance, pc, exception, out clause) >= 0;

    /// <summary>
    /// Finds the catch clause that handles an exception thrown at <paramref name="pc"/> (the innermost handler first), and
    /// returns its index in the clauses of the handlers in their order, or -1.
    /// </summary>
    internal static int FindClause(CompiledCode code, ManagedInstance instance, int pc, ManagedException exception, out CatchClause clause)
    {
        var handlers = code.Handlers;
        var index = 0;
        foreach (var handler in handlers)
        {
            index += handler.Catches.Length;
        }

        for (var i = handlers.Length - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            index -= handler.Catches.Length;
            if (pc < handler.Start || pc >= handler.End)
                continue;

            for (var c = 0; c < handler.Catches.Length; c++)
            {
                var candidate = handler.Catches[c];
                if (candidate.Kind is CatchKind.CatchAll or CatchKind.CatchAllRef || ReferenceEquals(instance.Tags[candidate.Tag], exception.ManagedTag))
                {
                    clause = candidate;
                    return index + c;
                }
            }
        }

        clause = default;
        return -1;
    }

    internal static ManagedFunction GetIndirectFunction(ManagedTable table, long indexValue, DefinedType type)
    {
        var index = Address(table, indexValue);
        if (index >= table.Size)
            throw Traps.UndefinedElement();

        var function = (ManagedFunction?)table.Elements[(int)index] ?? throw Traps.UninitializedElement();
        if (!function.DefinedType.IsSubtypeOf(type))
            throw Traps.IndirectCallTypeMismatch();

        return function;
    }
}
