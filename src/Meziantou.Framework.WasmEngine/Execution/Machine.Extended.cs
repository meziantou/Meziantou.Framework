using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.WasmEngine;

internal sealed unsafe partial class Machine
{
    private const int MaxArrayLength = 1 << 28;

    private static readonly byte[] SimdShapes = CreateSimdShapes();

    private static byte[] CreateSimdShapes()
    {
        var shapes = new byte[0x114];
        for (var i = 0; i < shapes.Length; i++)
        {
            shapes[i] = (byte)FunctionCompiler.GetSimdShapeCode((uint)i);
        }

        return shapes;
    }

#pragma warning disable MA0051 // Method is too long
    /// <summary>Runs the instructions that are not in the main loop: GC objects, bulk memory, tables, vectors and atomics.</summary>
    private void ExecuteExtended(in Instr ins, ManagedInstance instance, Slot[] stack, ref int sp)
    {
        switch (ins.Op)
        {
            // GC objects
            case Op.StructNew:
            {
                var type = instance.Types[ins.I1];
                var count = type.Fields.Length;
                sp -= count;
                var fields = GcStruct.CreateFields(type.StructLayout, stack.AsSpan(sp, count));
                stack[sp++] = new Slot { R = CreateStruct(instance.GetObjectType(ins.I1), fields) };
                break;
            }

            case Op.StructNewDefault:
            {
                var type = instance.Types[ins.I1];
                stack[sp++] = new Slot { R = CreateStruct(instance.GetObjectType(ins.I1), new FieldSlot[type.StructLayout.SlotCount]) };
                break;
            }

            case Op.StructGet:
            case Op.StructGetS:
            case Op.StructGetU:
            {
                ref var slot = ref stack[sp - 1];
                var structure = (GcStruct?)slot.R;
                if (structure is null)
                    Traps.Throw(Traps.NullStructureReference());

                var value = structure.Get(ins.I0);
                if (ins.Op != Op.StructGet)
                {
                    var code = structure.DefinedType.Fields[ins.I0].Type.Code;
                    value.A = (ins.Op == Op.StructGetS, code) switch
                    {
                        (true, ValueCode.I8) => (sbyte)value.A,
                        (true, _) => (short)value.A,
                        (false, ValueCode.I8) => (byte)value.A,
                        _ => (ushort)value.A,
                    };
                }

                slot = value;
                break;
            }

            case Op.StructSet:
            {
                sp -= 2;
                var structure = (GcStruct?)stack[sp].R;
                if (structure is null)
                    Traps.Throw(Traps.NullStructureReference());

                structure.Set(ins.I0, in stack[sp + 1]);
                break;
            }

            case Op.ArrayNew:
            {
                sp--;
                var length = CheckArrayLength((uint)stack[sp].A);
                var array = CreateArray(instance.GetObjectType(ins.I1), length);
                array.Fill(0, length, stack[sp - 1]);
                stack[sp - 1] = new Slot { R = array };
                CheckInterrupt();
                break;
            }

            case Op.ArrayNewDefault:
            {
                ref var slot = ref stack[sp - 1];
                slot = new Slot { R = CreateArray(instance.GetObjectType(ins.I1), CheckArrayLength((uint)slot.A)) };
                CheckInterrupt();
                break;
            }

            case Op.ArrayNewFixed:
            {
                var count = ins.I0;
                var array = CreateArray(instance.GetObjectType(ins.I1), count);
                for (var i = 0; i < count; i++)
                {
                    array.Set(i, stack[sp - count + i]);
                }

                sp -= count;
                stack[sp++] = new Slot { R = array };
                break;
            }

            case Op.ArrayNewData:
            {
                sp--;
                var count = (uint)stack[sp].A;
                var offset = (uint)stack[sp - 1].A;
                var type = instance.Types[ins.I1];
                var data = instance.Data[ins.I0];
                var size = (ulong)type.Element.Type.StorageSize;
                if (offset + (count * size) > (ulong)data.Length)
                    Traps.Throw(Traps.OutOfBoundsMemory());

                var array = CreateArray(instance.GetObjectType(ins.I1), CheckArrayLength(count));
                array.InitializeFromBytes(0, data.Span[(int)offset..], (int)count);
                stack[sp - 1] = new Slot { R = array };
                CheckInterrupt();
                break;
            }

            case Op.ArrayNewElem:
            {
                sp--;
                var count = (uint)stack[sp].A;
                var offset = (uint)stack[sp - 1].A;
                var elements = instance.Elements[ins.I0];
                if ((ulong)offset + count > (ulong)elements.Length)
                    Traps.Throw(Traps.OutOfBoundsTable());

                var array = CreateArray(instance.GetObjectType(ins.I1), CheckArrayLength(count));
                array.CopyFrom(elements.AsSpan((int)offset, (int)count), 0);

                stack[sp - 1] = new Slot { R = array };
                CheckInterrupt();
                break;
            }

            case Op.ArrayGet:
            case Op.ArrayGetS:
            case Op.ArrayGetU:
            {
                sp--;
                var index = (uint)stack[sp].A;
                var array = (GcArray?)stack[sp - 1].R;
                if (array is null)
                    Traps.Throw(Traps.NullArrayReference());

                if (index >= (uint)array.Length)
                    Traps.Throw(Traps.OutOfBoundsArray());

                stack[sp - 1] = array.Get((int)index, ins.Op == Op.ArrayGetS);
                break;
            }

            case Op.ArraySet:
            {
                sp -= 3;
                var array = (GcArray?)stack[sp].R;
                if (array is null)
                    Traps.Throw(Traps.NullArrayReference());

                var index = (uint)stack[sp + 1].A;
                if (index >= (uint)array.Length)
                    Traps.Throw(Traps.OutOfBoundsArray());

                array.Set((int)index, stack[sp + 2]);
                break;
            }

            case Op.ArrayLen:
            {
                ref var slot = ref stack[sp - 1];
                var array = (GcArray?)slot.R;
                if (array is null)
                    Traps.Throw(Traps.NullArrayReference());

                slot = new Slot { A = array.Length };
                break;
            }

            case Op.ArrayFill:
            {
                sp -= 4;
                var array = (GcArray?)stack[sp].R;
                if (array is null)
                    Traps.Throw(Traps.NullArrayReference());

                var offset = (uint)stack[sp + 1].A;
                var count = (uint)stack[sp + 3].A;
                if ((ulong)offset + count > (ulong)array.Length)
                    Traps.Throw(Traps.OutOfBoundsArray());

                array.Fill((int)offset, (int)count, stack[sp + 2]);
                CheckInterrupt();
                break;
            }

            case Op.ArrayCopy:
            {
                sp -= 5;
                var destination = (GcArray?)stack[sp].R;
                if (destination is null)
                    Traps.Throw(Traps.NullArrayReference());

                var destinationOffset = (uint)stack[sp + 1].A;
                var source = (GcArray?)stack[sp + 2].R;
                if (source is null)
                    Traps.Throw(Traps.NullArrayReference());

                var sourceOffset = (uint)stack[sp + 3].A;
                var count = (uint)stack[sp + 4].A;
                if ((ulong)destinationOffset + count > (ulong)destination.Length || (ulong)sourceOffset + count > (ulong)source.Length)
                    Traps.Throw(Traps.OutOfBoundsArray());

                destination.CopyFrom(source, (int)sourceOffset, (int)destinationOffset, (int)count);
                CheckInterrupt();
                break;
            }

            case Op.ArrayInitData:
            {
                sp -= 4;
                var array = (GcArray?)stack[sp].R;
                if (array is null)
                    Traps.Throw(Traps.NullArrayReference());

                var destinationOffset = (uint)stack[sp + 1].A;
                var sourceOffset = (uint)stack[sp + 2].A;
                var count = (uint)stack[sp + 3].A;
                if ((ulong)destinationOffset + count > (ulong)array.Length)
                    Traps.Throw(Traps.OutOfBoundsArray());

                var data = instance.Data[ins.I0];
                var size = (ulong)array.DefinedType.Element.Type.StorageSize;
                if (sourceOffset + (count * size) > (ulong)data.Length)
                    Traps.Throw(Traps.OutOfBoundsMemory());

                array.InitializeFromBytes((int)destinationOffset, data.Span[(int)sourceOffset..], (int)count);
                CheckInterrupt();
                break;
            }

            case Op.ArrayInitElem:
            {
                sp -= 4;
                var array = (GcArray?)stack[sp].R;
                if (array is null)
                    Traps.Throw(Traps.NullArrayReference());

                var destinationOffset = (uint)stack[sp + 1].A;
                var sourceOffset = (uint)stack[sp + 2].A;
                var count = (uint)stack[sp + 3].A;
                if ((ulong)destinationOffset + count > (ulong)array.Length)
                    Traps.Throw(Traps.OutOfBoundsArray());

                var elements = instance.Elements[ins.I0];
                if ((ulong)sourceOffset + count > (ulong)elements.Length)
                    Traps.Throw(Traps.OutOfBoundsTable());

                array.CopyFrom(elements.AsSpan((int)sourceOffset, (int)count), (int)destinationOffset);

                CheckInterrupt();
                break;
            }

            // Bulk memory and tables
            case Op.MemoryInit:
            {
                sp -= 3;
                var memory = instance.Memories[ins.I0];
                var destination = Address(memory, stack[sp].A);
                var source = (uint)stack[sp + 1].A;
                var count = (uint)stack[sp + 2].A;
                var data = instance.Data[ins.I1];
                if ((ulong)source + count > (ulong)data.Length)
                    Traps.Throw(Traps.OutOfBoundsMemory());

                var pointer = memory.GetRange(destination, count);
                data.Span.Slice((int)source, (int)count).CopyTo(new Span<byte>(pointer, (int)count));
                CheckInterrupt();
                break;
            }

            case Op.DataDrop:
                instance.Data[ins.I0] = default;
                break;

            case Op.MemoryCopy:
            {
                sp -= 3;
                var destinationMemory = instance.Memories[ins.I0];
                var sourceMemory = instance.Memories[ins.I1];
                var destination = Address(destinationMemory, stack[sp].A);
                var source = Address(sourceMemory, stack[sp + 1].A);
                var count = destinationMemory.Is64 && sourceMemory.Is64 ? (ulong)stack[sp + 2].A : (uint)stack[sp + 2].A;
                var sourcePointer = sourceMemory.GetRange(source, count);
                var destinationPointer = destinationMemory.GetRange(destination, count);
                Buffer.MemoryCopy(sourcePointer, destinationPointer, (long)count, (long)count);
                CheckInterrupt();
                break;
            }

            case Op.MemoryFill:
            {
                sp -= 3;
                var memory = instance.Memories[ins.I0];
                var destination = Address(memory, stack[sp].A);
                var value = (byte)stack[sp + 1].A;
                var count = Address(memory, stack[sp + 2].A);
                var pointer = memory.GetRange(destination, count);
                new Span<byte>(pointer, (int)count).Fill(value);
                CheckInterrupt();
                break;
            }

            case Op.TableInit:
            {
                sp -= 3;
                var table = instance.Tables[ins.I0];
                var destination = Address(table, stack[sp].A);
                var source = (uint)stack[sp + 1].A;
                var count = (uint)stack[sp + 2].A;
                var elements = instance.Elements[ins.I1];
                if ((ulong)source + count > (ulong)elements.Length || destination > table.Size || count > table.Size - destination)
                    Traps.Throw(Traps.OutOfBoundsTable());

                Array.Copy(elements, source, table.Elements, (long)destination, count);
                CheckInterrupt();
                break;
            }

            case Op.ElemDrop:
                instance.Elements[ins.I0] = [];
                break;

            case Op.TableCopy:
            {
                sp -= 3;
                var destinationTable = instance.Tables[ins.I0];
                var sourceTable = instance.Tables[ins.I1];
                var destination = Address(destinationTable, stack[sp].A);
                var source = Address(sourceTable, stack[sp + 1].A);
                var count = destinationTable.Info.Is64 && sourceTable.Info.Is64 ? (ulong)stack[sp + 2].A : (uint)stack[sp + 2].A;
                if (source > sourceTable.Size || count > sourceTable.Size - source || destination > destinationTable.Size || count > destinationTable.Size - destination)
                    Traps.Throw(Traps.OutOfBoundsTable());

                Array.Copy(sourceTable.Elements, (long)source, destinationTable.Elements, (long)destination, (long)count);
                CheckInterrupt();
                break;
            }

            case Op.TableGrow:
            {
                sp--;
                var table = instance.Tables[ins.I0];
                var delta = Address(table, stack[sp].A);
                var result = table.TryGrow(delta, stack[sp - 1].R);
                stack[sp - 1] = new Slot { A = table.Info.Is64 ? result : (int)result };
                CheckInterrupt();
                break;
            }

            case Op.TableSize:
                stack[sp++] = new Slot { A = (long)instance.Tables[ins.I0].Size };
                break;

            case Op.TableFill:
            {
                sp -= 3;
                var table = instance.Tables[ins.I0];
                var destination = Address(table, stack[sp].A);
                var value = stack[sp + 1].R;
                var count = Address(table, stack[sp + 2].A);
                if (destination > table.Size || count > table.Size - destination)
                    Traps.Throw(Traps.OutOfBoundsTable());

                Array.Fill(table.Elements, value, (int)destination, (int)count);
                CheckInterrupt();
                break;
            }

            // Atomics
            case Op.MemoryAtomicNotify:
            {
                sp--;
                var memory = instance.Memories[ins.I0];
                ref var slot = ref stack[sp - 1];
                var pointer = memory.GetAtomicAddress(Address(memory, slot.A), (ulong)ins.L0, 4);
                slot.A = memory.Info.Shared ? AtomicWaiters.Notify((nint)pointer, (uint)stack[sp].A) : 0;
                break;
            }

            case Op.MemoryAtomicWait32:
            case Op.MemoryAtomicWait64:
            {
                sp -= 2;
                var memory = instance.Memories[ins.I0];
                ref var slot = ref stack[sp - 1];
                var size = ins.Op == Op.MemoryAtomicWait32 ? 4 : 8;
                var pointer = memory.GetAtomicAddress(Address(memory, slot.A), (ulong)ins.L0, size);
                if (!memory.Info.Shared)
                    Traps.Throw(Traps.ExpectedSharedMemory());

                if (!_store.Options.AllowBlockingWaits || OperatingSystem.IsBrowser())
                    Traps.Throw(Traps.CannotWait());

                // The stack can be replaced by the action that interrupts the wait
                Action? checkInterrupt = _store.Options.CheckInterrupt is null ? null : CheckInterruptSlow;
                var result = AtomicWaiters.Wait(pointer, stack[sp].A, size, AtomicWaiters.GetTimeout(stack[sp + 1].A), signal: null, checkInterrupt, _runtime.Options.InterruptionCheckInterval);
                GC.KeepAlive(memory);
                _stack[sp - 1].A = (int)result;
                break;
            }

            case Op.AtomicFence:
                Interlocked.MemoryBarrier();
                break;

            case >= Op.I32AtomicLoad and <= Op.I64AtomicLoad32U:
            {
                ref var slot = ref stack[sp - 1];
                slot.A = AtomicLoad(ins.Op - Op.I32AtomicLoad, instance.Memories[ins.I0], slot.A, ins.L0);
                break;
            }

            case >= Op.I32AtomicStore and <= Op.I64AtomicStore32:
                sp -= 2;
                AtomicStore(ins.Op - Op.I32AtomicStore, instance.Memories[ins.I0], stack[sp].A, ins.L0, stack[sp + 1].A);
                break;

            case >= Op.AtomicRmwFirst and <= Op.AtomicRmwLast:
            {
                var index = ins.Op - Op.AtomicRmwFirst;
                var operandCount = index / 7 == 6 ? 3 : 2;
                sp -= operandCount - 1;
                ref var slot = ref stack[sp - 1];
                slot.A = AtomicReadModifyWrite(index, instance.Memories[ins.I0], slot.A, ins.L0, stack[sp].A, operandCount == 3 ? stack[sp + 1].A : 0);
                break;
            }

            // The cold instructions of the main loop: the main loop is smaller, the JIT keeps more of its values in registers
            case Op.TableGet:
            {
                var table = instance.Tables[ins.I0];
                ref var slot = ref stack[sp - 1];
                var index = Address(table, slot.A);
                if (index >= table.Size)
                    Traps.Throw(Traps.OutOfBoundsTable());

                slot.R = table.Elements[(int)index];
                break;
            }

            case Op.TableSet:
            {
                sp -= 2;
                var table = instance.Tables[ins.I0];
                var index = Address(table, stack[sp].A);
                if (index >= table.Size)
                    Traps.Throw(Traps.OutOfBoundsTable());

                table.Elements[(int)index] = stack[sp + 1].R;
                break;
            }

            case Op.MemorySize:
                stack[sp++] = new Slot { A = (long)instance.Memories[ins.I0].Size };
                break;

            case Op.MemoryGrow:
            {
                var memory = instance.Memories[ins.I0];
                ref var slot = ref stack[sp - 1];
                var result = memory.TryGrow(Address(memory, slot.A));
                slot.A = memory.Is64 ? result : (int)result;
                CheckInterrupt();
                break;
            }

            case Op.F32Ceil: stack[sp - 1].A = Numerics.Bits(Numerics.Ceil(Numerics.F32(stack[sp - 1].A))); break;

            case Op.F32Floor: stack[sp - 1].A = Numerics.Bits(Numerics.Floor(Numerics.F32(stack[sp - 1].A))); break;

            case Op.F32Trunc: stack[sp - 1].A = Numerics.Bits(Numerics.Trunc(Numerics.F32(stack[sp - 1].A))); break;

            case Op.F32Nearest: stack[sp - 1].A = Numerics.Bits(Numerics.Nearest(Numerics.F32(stack[sp - 1].A))); break;

            case Op.F32Min: sp--; stack[sp - 1].A = Numerics.Bits(Numerics.Min(Numerics.F32(stack[sp - 1].A), Numerics.F32(stack[sp].A))); break;

            case Op.F32Max: sp--; stack[sp - 1].A = Numerics.Bits(Numerics.Max(Numerics.F32(stack[sp - 1].A), Numerics.F32(stack[sp].A))); break;

            case Op.F64Ceil: stack[sp - 1].A = Numerics.Bits(Numerics.Ceil(Numerics.F64(stack[sp - 1].A))); break;

            case Op.F64Floor: stack[sp - 1].A = Numerics.Bits(Numerics.Floor(Numerics.F64(stack[sp - 1].A))); break;

            case Op.F64Trunc: stack[sp - 1].A = Numerics.Bits(Numerics.Trunc(Numerics.F64(stack[sp - 1].A))); break;

            case Op.F64Nearest: stack[sp - 1].A = Numerics.Bits(Numerics.Nearest(Numerics.F64(stack[sp - 1].A))); break;

            case Op.F64Min: sp--; stack[sp - 1].A = Numerics.Bits(Numerics.Min(Numerics.F64(stack[sp - 1].A), Numerics.F64(stack[sp].A))); break;

            case Op.F64Max: sp--; stack[sp - 1].A = Numerics.Bits(Numerics.Max(Numerics.F64(stack[sp - 1].A), Numerics.F64(stack[sp].A))); break;

            case Op.I32TruncF32S: stack[sp - 1].A = Numerics.TruncI32(Numerics.F32(stack[sp - 1].A)); break;

            case Op.I32TruncF32U: stack[sp - 1].A = (int)Numerics.TruncU32(Numerics.F32(stack[sp - 1].A)); break;

            case Op.I32TruncF64S: stack[sp - 1].A = Numerics.TruncI32(Numerics.F64(stack[sp - 1].A)); break;

            case Op.I32TruncF64U: stack[sp - 1].A = (int)Numerics.TruncU32(Numerics.F64(stack[sp - 1].A)); break;

            case Op.I64TruncF32S: stack[sp - 1].A = Numerics.TruncI64(Numerics.F32(stack[sp - 1].A)); break;

            case Op.I64TruncF32U: stack[sp - 1].A = (long)Numerics.TruncU64(Numerics.F32(stack[sp - 1].A)); break;

            case Op.I64TruncF64S: stack[sp - 1].A = Numerics.TruncI64(Numerics.F64(stack[sp - 1].A)); break;

            case Op.I64TruncF64U: stack[sp - 1].A = (long)Numerics.TruncU64(Numerics.F64(stack[sp - 1].A)); break;

            case Op.I32TruncSatF32S: stack[sp - 1].A = Numerics.TruncSatI32(Numerics.F32(stack[sp - 1].A)); break;

            case Op.I32TruncSatF32U: stack[sp - 1].A = (int)Numerics.TruncSatU32(Numerics.F32(stack[sp - 1].A)); break;

            case Op.I32TruncSatF64S: stack[sp - 1].A = Numerics.TruncSatI32(Numerics.F64(stack[sp - 1].A)); break;

            case Op.I32TruncSatF64U: stack[sp - 1].A = (int)Numerics.TruncSatU32(Numerics.F64(stack[sp - 1].A)); break;

            case Op.I64TruncSatF32S: stack[sp - 1].A = Numerics.TruncSatI64(Numerics.F32(stack[sp - 1].A)); break;

            case Op.I64TruncSatF32U: stack[sp - 1].A = (long)Numerics.TruncSatU64(Numerics.F32(stack[sp - 1].A)); break;

            case Op.I64TruncSatF64S: stack[sp - 1].A = Numerics.TruncSatI64(Numerics.F64(stack[sp - 1].A)); break;

            case Op.I64TruncSatF64U: stack[sp - 1].A = (long)Numerics.TruncSatU64(Numerics.F64(stack[sp - 1].A)); break;

            case Op.I64Add128:
            {
                sp -= 2;
                var (low, high) = Numerics.Add128(stack[sp - 2].A, stack[sp - 1].A, stack[sp].A, stack[sp + 1].A);
                stack[sp - 2].A = low;
                stack[sp - 1].A = high;
                break;
            }

            case Op.I64Sub128:
            {
                sp -= 2;
                var (low, high) = Numerics.Sub128(stack[sp - 2].A, stack[sp - 1].A, stack[sp].A, stack[sp + 1].A);
                stack[sp - 2].A = low;
                stack[sp - 1].A = high;
                break;
            }

            case Op.I64MulWideS:
            {
                var (low, high) = Numerics.MulWideS(stack[sp - 2].A, stack[sp - 1].A);
                stack[sp - 2].A = low;
                stack[sp - 1].A = high;
                break;
            }

            case Op.I64MulWideU:
            {
                var (low, high) = Numerics.MulWideU(stack[sp - 2].A, stack[sp - 1].A);
                stack[sp - 2].A = low;
                stack[sp - 1].A = high;
                break;
            }

            case Op.RefNull:
                stack[sp++] = default;
                break;

            case Op.RefIsNull:
            {
                ref var slot = ref stack[sp - 1];
                slot.A = slot.R is null ? 1 : 0;
                slot.R = null;
                break;
            }

            case Op.RefFunc:
                stack[sp++] = new Slot { R = instance.Functions[ins.I0] };
                break;

            case Op.RefEq:
                sp--;
                stack[sp - 1] = new Slot { A = RuntimeTypes.RefEquals(stack[sp - 1].R, stack[sp].R) ? 1 : 0 };
                break;

            case Op.RefAsNonNull:
                if (stack[sp - 1].R is null)
                    Traps.Throw(Traps.NullReference());

                break;

            case Op.RefTest:
            case Op.RefTestNull:
            {
                ref var slot = ref stack[sp - 1];
                slot.A = RuntimeTypes.Matches(slot.R, (WasmHeapKind)ins.I0, instance.GetHeapType(ins.I1), ins.Flags != 0) ? 1 : 0;
                slot.R = null;
                break;
            }

            case Op.RefCast:
            case Op.RefCastNull:
                if (!RuntimeTypes.Matches(stack[sp - 1].R, (WasmHeapKind)ins.I0, instance.GetHeapType(ins.I1), ins.Flags != 0))
                    Traps.Throw(Traps.CastFailure());

                break;

            case Op.AnyConvertExtern:
            case Op.ExternConvertAny:
                break;

            case Op.RefI31:
            {
                ref var slot = ref stack[sp - 1];
                slot.R = CreateI31(slot.A);
                break;
            }

            case Op.I31GetS:
            case Op.I31GetU:
            {
                ref var slot = ref stack[sp - 1];
                var reference = (WasmI31Reference?)slot.R;
                if (reference is null)
                    Traps.Throw(Traps.NullI31Reference());

                var value = reference.Value;
                slot.A = ins.Op == Op.I31GetS ? value : value & 0x7FFF_FFFF;
                slot.R = null;
                break;
            }

            default:
                if (Op.IsSimd(ins.Op))
                {
                    ExecuteSimd(in ins, instance, stack, ref sp);
                    break;
                }

                ThrowUnknownInstruction(in ins);
                break;
        }
    }
#pragma warning restore MA0051

    // Not in ExecuteExtended: see Traps.Throw
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowUnknownInstruction(in Instr ins) => throw new InvalidOperationException("Unknown instruction " + OpNames.GetName(ins.Op));

    // The number of bytes of GC objects that the machine allocates until the next sample (see GcObjectsEstimator); the first
    // object initializes it
    private long _bytesUntilObjectSample;
    private bool _samplesObjects;

    /// <summary>Counts a GC object that the code creates (see <see cref="WasmStoreOptions.MaxGcObjectsSize"/>).</summary>
    /// <exception cref="WasmTrapException">The objects of the store are too large.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CountObject(object value, long size)
    {
        _bytesUntilObjectSample -= size;
        if (_bytesUntilObjectSample <= 0)
        {
            SampleObject(value);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void SampleObject(object value)
    {
        var objects = _store.GcObjects;
        if (!_samplesObjects)
        {
            _samplesObjects = true;
            _bytesUntilObjectSample += objects.GetNextSampleDistance();
            if (_bytesUntilObjectSample > 0)
                return;
        }

        _bytesUntilObjectSample = objects.AddSamples(value, _bytesUntilObjectSample);
    }

    /// <summary>Creates a struct, whose fields are at the positions of the <see cref="GcStructLayout"/> of its type.</summary>
    /// <exception cref="WasmTrapException">The objects of the store are too large.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal GcStruct CreateStruct(GcObjectType type, FieldSlot[] fields)
    {
        var structure = new GcStruct(type, fields);
        CountObject(structure, GcStruct.GetSize(fields.Length));
        return structure;
    }

    /// <summary>Creates an array whose elements are zero or null.</summary>
    /// <exception cref="WasmTrapException">The array cannot be allocated, or the objects of the store are too large.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal GcArray CreateArray(GcObjectType type, int length)
    {
        var size = GcArray.GetSize(type.DefinedType, length);
        if (size >= LargeObjectSize)
            return CreateLargeArray(type, length, size);

        var array = new GcArray(type, length);
        CountObject(array, size);
        return array;
    }

    /// <summary>The size from which an array can be too large for the memory of the machine, or for the limit of the store: it is checked before the allocation.</summary>
    private const int LargeObjectSize = 1024;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private GcArray CreateLargeArray(GcObjectType type, int length, long size)
    {
        var objects = _store.GcObjects;
        var isLarge = objects.IsLarge(size);
        if (isLarge)
        {
            objects.ReserveLargeObject(size);
        }

        GcArray array;
        try
        {
            array = new GcArray(type, length);
        }
        catch (OutOfMemoryException)
        {
            throw Traps.ArrayTooLarge();
        }

        if (isLarge)
        {
            objects.AddLargeObject(array, size);
        }
        else
        {
            CountObject(array, size);
        }

        return array;
    }

    /// <exception cref="WasmTrapException">The objects of the store are too large.</exception>
    internal ManagedException CreateException(ManagedTag tag, Slot[] payload)
    {
        var exception = new ManagedException(tag, payload);
        CountObject(exception, ManagedException.GetSize(payload.Length));
        return exception;
    }

    /// <summary>Creates a reference to the 31 low bits of a value.</summary>
    /// <exception cref="WasmTrapException">The objects of the store are too large.</exception>
    internal WasmI31Reference CreateI31(long value)
    {
        var signed = (int)(value << 33 >> 33);
        if (WasmI31Reference.GetCached(signed) is { } cached)
            return cached;

        var reference = new WasmI31Reference(signed);
        CountObject(reference, WasmI31Reference.ObjectSize);
        return reference;
    }

    internal static int CheckArrayLength(uint length)
    {
        if (length > MaxArrayLength)
            Traps.Throw(Traps.ArrayTooLarge());

        return (int)length;
    }

    /// <summary>The size of the access of an atomic instruction, in the order of the instructions of a group, and whether its value is an i64.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (int Size, bool Is64) GetAtomicAccess(int index) => index switch
    {
        0 => (4, false),
        1 => (8, true),
        2 => (1, false),
        3 => (2, false),
        4 => (1, true),
        5 => (2, true),
        _ => (4, true),
    };

    /// <summary>An atomic load: <paramref name="index"/> is the index of the instruction from <see cref="Op.I32AtomicLoad"/> (a constant in the compiled code, for which the JIT keeps one case).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long AtomicLoad(int index, ManagedMemory memory, long address, long offset)
    {
        var (size, is64) = GetAtomicAccess(index);
        var pointer = memory.GetAtomicAddress(Address(memory, address), (ulong)offset, size);
        return size switch
        {
            1 => Volatile.Read(ref *pointer),
            2 => Volatile.Read(ref *(ushort*)pointer),
            4 => is64 ? Volatile.Read(ref *(uint*)pointer) : Volatile.Read(ref *(int*)pointer),
            _ => Volatile.Read(ref *(long*)pointer),
        };
    }

    /// <summary>An atomic store: <paramref name="index"/> is the index of the instruction from <see cref="Op.I32AtomicStore"/>.</summary>
    /// <remarks>
    /// The atomic accesses are sequentially consistent: the store is a full barrier, so that a later load cannot be ordered
    /// before it (Volatile.Write only has the release semantics).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void AtomicStore(int index, ManagedMemory memory, long address, long offset, long value)
    {
        var (size, _) = GetAtomicAccess(index);
        var pointer = memory.GetAtomicAddress(Address(memory, address), (ulong)offset, size);
        switch (size)
        {
            case 1:
                Interlocked.Exchange(ref *pointer, (byte)value);
                break;
            case 2:
                Interlocked.Exchange(ref *(ushort*)pointer, (ushort)value);
                break;
            case 4:
                Interlocked.Exchange(ref *(int*)pointer, (int)value);
                break;
            default:
                Interlocked.Exchange(ref *(long*)pointer, value);
                break;
        }
    }

    /// <summary>
    /// An atomic read-modify-write (add, sub, and, or, xor, xchg, cmpxchg): returns the previous value, zero-extended, or
    /// sign-extended for an i32 of 32 bits. <paramref name="index"/> is the index of the instruction from <see cref="Op.AtomicRmwFirst"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long AtomicReadModifyWrite(int index, ManagedMemory memory, long address, long offset, long operand, long replacement)
    {
        var (size, is64) = GetAtomicAccess(index % 7);
        var pointer = memory.GetAtomicAddress(Address(memory, address), (ulong)offset, size);
        switch (size)
        {
            case 1:
                return AtomicReadModifyWriteSmall(pointer, size, index / 7, operand, replacement);

            case 2:
                return AtomicReadModifyWriteSmall(pointer, size, index / 7, operand, replacement);

            case 4:
            {
                ref var target = ref *(int*)pointer;
                var old = (index / 7) switch
                {
                    0 => Interlocked.Add(ref target, (int)operand) - (int)operand,
                    1 => Interlocked.Add(ref target, -(int)operand) + (int)operand,
                    2 => Interlocked.And(ref target, (int)operand),
                    3 => Interlocked.Or(ref target, (int)operand),
                    4 => AtomicXor(ref target, (int)operand),
                    5 => Interlocked.Exchange(ref target, (int)operand),
                    _ => Interlocked.CompareExchange(ref target, (int)replacement, (int)operand),
                };
                return is64 ? (uint)old : old;
            }

            default:
            {
                ref var target = ref *(long*)pointer;
                return (index / 7) switch
                {
                    0 => Interlocked.Add(ref target, operand) - operand,
                    1 => Interlocked.Add(ref target, -operand) + operand,
                    2 => Interlocked.And(ref target, operand),
                    3 => Interlocked.Or(ref target, operand),
                    4 => AtomicXor(ref target, operand),
                    5 => Interlocked.Exchange(ref target, operand),
                    _ => Interlocked.CompareExchange(ref target, replacement, operand),
                };
            }
        }
    }

    private static int AtomicXor(ref int target, int operand)
    {
        while (true)
        {
            var old = Volatile.Read(ref target);
            if (Interlocked.CompareExchange(ref target, old ^ operand, old) == old)
                return old;
        }
    }

    private static long AtomicXor(ref long target, long operand)
    {
        while (true)
        {
            var old = Volatile.Read(ref target);
            if (Interlocked.CompareExchange(ref target, old ^ operand, old) == old)
                return old;
        }
    }

    /// <summary>An atomic read-modify-write of 8 or 16 bits.</summary>
    private static long AtomicReadModifyWriteSmall(byte* pointer, int size, int operation, long operand, long replacement)
    {
        static long Apply(int operation, long old, long operand, long replacement, long mask)
        {
            return operation switch
            {
                0 => old + operand,
                1 => old - operand,
                2 => old & operand,
                3 => old | operand,
                4 => old ^ operand,
                5 => operand,
                _ => old == (operand & mask) ? replacement : old,
            };
        }

        if (size == 1)
        {
            ref var target = ref *pointer;
            while (true)
            {
                var old = Volatile.Read(ref target);
                var value = (byte)Apply(operation, old, operand, replacement, 0xFF);
                if (Interlocked.CompareExchange(ref target, value, old) == old)
                    return old;
            }
        }
        else
        {
            ref var target = ref *(ushort*)pointer;
            while (true)
            {
                var old = Volatile.Read(ref target);
                var value = (ushort)Apply(operation, old, operand, replacement, 0xFFFF);
                if (Interlocked.CompareExchange(ref target, value, old) == old)
                    return old;
            }
        }
    }

    private static void ExecuteSimd(in Instr ins, ManagedInstance instance, Slot[] stack, ref int sp)
    {
        var opcode = ins.Op - Op.SimdPrefix;
        switch (opcode)
        {
            case <= 0x0A or 0x5C or 0x5D: // loads
            {
                var memory = instance.Memories[ins.I0];
                ref var slot = ref stack[sp - 1];
                var pointer = memory.GetAddress(Address(memory, slot.A), (ulong)ins.L0, SimdMemory.GetAccessSize(opcode));
                Simd.Store(SimdMemory.Load(opcode, pointer), ref slot);
                return;
            }

            case 0x0B: // v128.store
            {
                sp -= 2;
                var memory = instance.Memories[ins.I0];
                var pointer = memory.GetAddress(Address(memory, stack[sp].A), (ulong)ins.L0, 16);
                SimdMemory.V128Store(pointer, Simd.ToVector(stack[sp + 1].A, stack[sp + 1].B));
                return;
            }

            case 0x0C: // v128.const
                stack[sp++] = new Slot { A = ins.L0, B = Instr.HighOperand(in ins) };
                return;

            case 0x0D: // i8x16.shuffle
            {
                sp--;
                ref var slot = ref stack[sp - 1];
                Simd.Store(Simd.Shuffle(Simd.ToVector(slot.A, slot.B), Simd.ToVector(stack[sp].A, stack[sp].B), ins.L0, Instr.HighOperand(in ins)), ref slot);
                return;
            }

            case >= 0x0F and <= 0x14: // splat
            {
                ref var slot = ref stack[sp - 1];
                Simd.Store(Simd.Splat(opcode, slot.A), ref slot);
                return;
            }

            case 0x15 or 0x16 or 0x18 or 0x19 or 0x1B or 0x1D or 0x1F or 0x21: // extract_lane
            {
                ref var slot = ref stack[sp - 1];
                var value = Simd.ExtractLane(opcode, Simd.ToVector(slot.A, slot.B), ins.I1);
                slot = new Slot { A = value };
                return;
            }

            case 0x17 or 0x1A or 0x1C or 0x1E or 0x20 or 0x22: // replace_lane
            {
                sp--;
                ref var slot = ref stack[sp - 1];
                Simd.Store(Simd.ReplaceLane(opcode, Simd.ToVector(slot.A, slot.B), ins.I1, stack[sp].A), ref slot);
                return;
            }

            case >= 0x54 and <= 0x57: // load_lane
            {
                sp--;
                var memory = instance.Memories[ins.I0];
                var pointer = memory.GetAddress(Address(memory, stack[sp - 1].A), (ulong)ins.L0, SimdMemory.GetAccessSize(opcode));
                Simd.Store(SimdMemory.LoadLane(opcode, pointer, Simd.ToVector(stack[sp].A, stack[sp].B), ins.Flags), ref stack[sp - 1]);
                return;
            }

            case >= 0x58 and <= 0x5B: // store_lane
            {
                sp -= 2;
                var memory = instance.Memories[ins.I0];
                var pointer = memory.GetAddress(Address(memory, stack[sp].A), (ulong)ins.L0, SimdMemory.GetAccessSize(opcode));
                SimdMemory.StoreLane(opcode, pointer, Simd.ToVector(stack[sp + 1].A, stack[sp + 1].B), ins.Flags);
                return;
            }
        }

        switch (SimdShapes[opcode])
        {
            case 1: // unary
            {
                ref var slot = ref stack[sp - 1];
                Simd.Store(Simd.Unary(opcode, Simd.ToVector(slot.A, slot.B)), ref slot);
                break;
            }

            case 2: // binary
            {
                sp--;
                ref var slot = ref stack[sp - 1];
                Simd.Store(Simd.Binary(opcode, Simd.ToVector(slot.A, slot.B), Simd.ToVector(stack[sp].A, stack[sp].B)), ref slot);
                break;
            }

            case 3: // ternary
            {
                sp -= 2;
                ref var slot = ref stack[sp - 1];
                Simd.Store(Simd.Ternary(opcode, Simd.ToVector(slot.A, slot.B), Simd.ToVector(stack[sp].A, stack[sp].B), Simd.ToVector(stack[sp + 1].A, stack[sp + 1].B)), ref slot);
                break;
            }

            case 4: // test
            {
                ref var slot = ref stack[sp - 1];
                slot = new Slot { A = Simd.Test(opcode, Simd.ToVector(slot.A, slot.B)) };
                break;
            }

            default: // shift
            {
                sp--;
                ref var slot = ref stack[sp - 1];
                Simd.Store(Simd.Shift(opcode, Simd.ToVector(slot.A, slot.B), (int)stack[sp].A), ref slot);
                break;
            }
        }
    }
}
