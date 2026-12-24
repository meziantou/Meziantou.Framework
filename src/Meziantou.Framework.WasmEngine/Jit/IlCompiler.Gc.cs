using System.Reflection;
using System.Reflection.Emit;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The instructions of the GC objects: the module gives the types of the fields and of the elements, so the compiled code
/// reads and writes them without the machine. The arrays of vectors, and the instructions that read the segments, use the
/// machine (see <see cref="EmitFallback"/>).
/// </summary>
internal sealed partial class IlCompiler
{
    /// <summary>The maximum number of values of a struct or an array that the compiled code creates: the machine creates the larger ones.</summary>
    private const int MaxInlineGcValues = 16;

    private static readonly FieldInfo FieldSlotA = typeof(FieldSlot).GetField(nameof(FieldSlot.A)) ?? throw new InvalidOperationException("The field of the numbers does not exist");
    private static readonly FieldInfo FieldSlotR = typeof(FieldSlot).GetField(nameof(FieldSlot.R)) ?? throw new InvalidOperationException("The field of the references does not exist");

    // The index in _types of the types of the GC instructions
    private readonly Dictionary<DefinedType, int> _gcTypes = [];

    /// <summary>Emits an instruction of the GC objects whose operands are bits and references, or returns false (the machine runs it).</summary>
    private bool TryEmitGc(in Instr ins, int h)
    {
        switch (ins.Op)
        {
            case Op.StructNew when _module.Types[ins.I1].Fields.Length <= MaxInlineGcValues:
            {
                var type = _module.Types[ins.I1];
                var bottom = h - type.Fields.Length;
                var layout = type.StructLayout;
                EmitInt(layout.SlotCount);
                _il.Emit(OpCodes.Newarr, typeof(FieldSlot));
                for (var i = 0; i < type.Fields.Length; i++)
                {
                    EmitStoreNewField(layout.Fields[i].Position, FieldValue.First, type.Fields[i].Type, bottom + i);
                    if (type.Fields[i].Type.Code == ValueCode.V128)
                    {
                        EmitStoreNewField(layout.Fields[i].Position + 1, FieldValue.HighBits, type.Fields[i].Type, bottom + i);
                    }
                }

                EmitCreateStruct(ins.I1);
                _il.Emit(OpCodes.Stloc, StackR(bottom)!);
                return true;
            }

            case Op.StructNewDefault:
            {
                var type = _module.Types[ins.I1];
                EmitInt(type.StructLayout.SlotCount);
                _il.Emit(OpCodes.Newarr, typeof(FieldSlot));
                EmitCreateStruct(ins.I1);
                _il.Emit(OpCodes.Stloc, StackR(h)!);
                return true;
            }

            case Op.StructGet or Op.StructGetS or Op.StructGetU:
            {
                var type = _module.Types[ins.I1].Fields[ins.I0].Type;
                var position = _module.Types[ins.I1].StructLayout.Fields[ins.I0].Position;
                if (type.Code == ValueCode.V128)
                {
                    EmitStructField(h - 1, position + 1);
                    _il.Emit(OpCodes.Ldfld, FieldSlotA);
                    _il.Emit(OpCodes.Stloc, StackB(h - 1)!);
                }

                EmitStructField(h - 1, position);
                _il.Emit(OpCodes.Ldfld, type.IsRef ? FieldSlotR : FieldSlotA);
                _il.Emit(OpCodes.Stloc, type.IsRef ? StackR(h - 1)! : StackA(h - 1));
                if (!type.IsRef)
                {
                    EmitClearReference(h - 1);
                }

                if (ins.Op != Op.StructGet)
                {
                    // A packed field keeps the bits of the value that was written
                    _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                    _il.Emit((ins.Op == Op.StructGetS, type.Code == ValueCode.I8) switch
                    {
                        (true, true) => OpCodes.Conv_I1,
                        (true, false) => OpCodes.Conv_I2,
                        (false, true) => OpCodes.Conv_U1,
                        _ => OpCodes.Conv_U2,
                    });
                    _il.Emit(OpCodes.Conv_I8);
                    _il.Emit(OpCodes.Stloc, StackA(h - 1));
                }

                return true;
            }

            case Op.StructSet:
            {
                var type = _module.Types[ins.I1].Fields[ins.I0].Type;
                var position = _module.Types[ins.I1].StructLayout.Fields[ins.I0].Position;
                EmitStructField(h - 2, position);
                EmitStoreField(FieldValue.First, type, h - 1);
                if (type.Code == ValueCode.V128)
                {
                    EmitStructField(h - 2, position + 1);
                    EmitStoreField(FieldValue.HighBits, type, h - 1);
                }

                return true;
            }

            case Op.ArrayNewDefault:
                EmitLoadNewObjectArguments(ins.I1);
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CreateArray)));
                _il.Emit(OpCodes.Stloc, StackR(h - 1)!);
                EmitCheckInterrupt();
                return true;

            case Op.ArrayNew when GetElementAccess(ins.I1) is not null:
            {
                var element = _module.Types[ins.I1].Element.Type;
                EmitLoadNewObjectArguments(ins.I1);
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Ldloc, element.IsRef ? StackR(h - 2)! : StackA(h - 2));
                _il.Emit(OpCodes.Call, GetJitOp(element.IsRef ? nameof(JitOps.CreateArrayOfReferences) : nameof(JitOps.CreateArrayOfNumbers)));
                _il.Emit(OpCodes.Stloc, StackR(h - 2)!);
                EmitCheckInterrupt();
                return true;
            }

            case Op.ArrayNewFixed when ins.I0 <= MaxInlineGcValues && GetElementAccess(ins.I1) is { } access:
            {
                var bottom = h - ins.I0;
                var isReference = _module.Types[ins.I1].Element.Type.IsRef;
                EmitLoadNewObjectArguments(ins.I1);
                _il.Emit(OpCodes.Ldc_I8, (long)ins.I0);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CreateArray)));
                for (var i = 0; i < ins.I0; i++)
                {
                    _il.Emit(OpCodes.Dup);
                    _il.Emit(OpCodes.Ldc_I8, (long)i);
                    _il.Emit(OpCodes.Ldloc, isReference ? StackR(bottom + i)! : StackA(bottom + i));
                    _il.Emit(OpCodes.Call, access.Set);
                }

                _il.Emit(OpCodes.Stloc, StackR(bottom)!);
                return true;
            }

            case Op.ArrayGet or Op.ArrayGetS or Op.ArrayGetU when GetElementAccess(ins.I1) is { } access:
            {
                var isReference = _module.Types[ins.I1].Element.Type.IsRef;
                _il.Emit(OpCodes.Ldloc, StackR(h - 2)!);
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Call, ins.Op == Op.ArrayGetS ? access.GetSigned : access.Get);
                _il.Emit(OpCodes.Stloc, isReference ? StackR(h - 2)! : StackA(h - 2));
                if (!isReference)
                {
                    EmitClearReference(h - 2);
                }

                return true;
            }

            case Op.ArraySet when GetElementAccess(ins.I1) is { } access:
                _il.Emit(OpCodes.Ldloc, StackR(h - 3)!);
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Ldloc, _module.Types[ins.I1].Element.Type.IsRef ? StackR(h - 1)! : StackA(h - 1));
                _il.Emit(OpCodes.Call, access.Set);
                return true;

            case Op.ArrayLen:
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.GetArrayLength)));
                _il.Emit(OpCodes.Stloc, StackA(h - 1));
                EmitClearReference(h - 1);
                return true;

            case Op.ArrayCopy:
                _il.Emit(OpCodes.Ldloc, StackR(h - 5)!);
                _il.Emit(OpCodes.Ldloc, StackA(h - 4));
                _il.Emit(OpCodes.Ldloc, StackR(h - 3)!);
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CopyArray)));
                EmitCheckInterrupt();
                return true;

            case Op.RefTest or Op.RefTestNull:
                EmitMatches(h - 1, (WasmHeapKind)ins.I0, ins.I1, ins.Flags != 0);
                _il.Emit(OpCodes.Conv_I8);
                _il.Emit(OpCodes.Stloc, StackA(h - 1));
                EmitClearReference(h - 1);
                return true;

            case Op.RefCast or Op.RefCastNull:
            {
                var matches = _il.DefineLabel();
                EmitMatches(h - 1, (WasmHeapKind)ins.I0, ins.I1, ins.Flags != 0);
                _il.Emit(OpCodes.Brtrue, matches);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CastFailureTrap)));
                _il.Emit(OpCodes.Throw);
                _il.MarkLabel(matches);
                return true;
            }

            case Op.RefI31:
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CreateI31)));
                _il.Emit(OpCodes.Stloc, StackR(h - 1)!);
                return true;

            case Op.I31GetS or Op.I31GetU:
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(ins.Op == Op.I31GetS ? nameof(JitOps.GetI31Signed) : nameof(JitOps.GetI31Unsigned)));
                _il.Emit(OpCodes.Stloc, StackA(h - 1));
                EmitClearReference(h - 1);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Whether an instruction reads or writes the vectors of a struct or of an array: the operands have two parts, even when the function has no vector instruction.</summary>
    private bool UsesVectorFields(in Instr ins) => ins.Op is >= Op.StructNew and <= Op.ArrayInitElem and not Op.ArrayLen && Array.Exists(_module.Types[ins.I1].Fields, field => field.Type.Code == ValueCode.V128);

    /// <summary>The methods that read and write the elements of an array type, or null for the vectors.</summary>
    private (MethodInfo Get, MethodInfo GetSigned, MethodInfo Set)? GetElementAccess(int typeIndex)
    {
        return _module.Types[typeIndex].Element.Type.Code switch
        {
            ValueCode.I8 => (GetJitOp(nameof(JitOps.GetByteElement)), GetJitOp(nameof(JitOps.GetSByteElement)), GetJitOp(nameof(JitOps.SetByteElement))),
            ValueCode.I16 => (GetJitOp(nameof(JitOps.GetUInt16Element)), GetJitOp(nameof(JitOps.GetInt16Element)), GetJitOp(nameof(JitOps.SetInt16Element))),
            ValueCode.I32 or ValueCode.F32 => Same(nameof(JitOps.GetInt32Element), nameof(JitOps.SetInt32Element)),
            ValueCode.I64 or ValueCode.F64 => Same(nameof(JitOps.GetInt64Element), nameof(JitOps.SetInt64Element)),
            ValueCode.V128 => null,
            _ => Same(nameof(JitOps.GetReferenceElement), nameof(JitOps.SetReferenceElement)),
        };

        static (MethodInfo Get, MethodInfo GetSigned, MethodInfo Set) Same(string get, string set) => (GetJitOp(get), GetJitOp(get), GetJitOp(set));
    }

    private void EmitLoadGcType(DefinedType type)
    {
        if (!_gcTypes.TryGetValue(type, out var slot))
        {
            slot = _types.Count;
            _types.Add(type);
            _gcTypes.Add(type, slot);
        }

        EmitLoadType(slot);
    }

    /// <summary>The part of a value that a <see cref="FieldSlot"/> receives.</summary>
    private enum FieldValue
    {
        /// <summary>The number or the reference, or the low bits of a vector.</summary>
        First,

        /// <summary>The high bits of a vector.</summary>
        HighBits,
    }

    /// <summary>Pushes the address of a slot of the fields of the struct in the operand <paramref name="h"/>.</summary>
    private void EmitStructField(int h, int position)
    {
        _il.Emit(OpCodes.Ldloc, StackR(h)!);
        EmitInt(position);
        _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.StructField)));
    }

    /// <summary>Stores a part of the operand <paramref name="h"/> into the slot whose address is on the stack.</summary>
    private void EmitStoreField(FieldValue part, ValType type, int h)
    {
        _il.Emit(OpCodes.Ldloc, type.IsRef ? StackR(h)! : part == FieldValue.HighBits ? StackB(h)! : StackA(h));
        _il.Emit(OpCodes.Stfld, type.IsRef ? FieldSlotR : FieldSlotA);
    }

    /// <summary>Stores a part of the operand <paramref name="h"/> into the array of the fields of a new struct, which is on the stack and stays on it.</summary>
    private void EmitStoreNewField(int position, FieldValue part, ValType type, int h)
    {
        _il.Emit(OpCodes.Dup);
        EmitInt(position);
        _il.Emit(OpCodes.Ldelema, typeof(FieldSlot));
        EmitStoreField(part, type, h);
    }

    /// <summary>Pushes the machine, the instance, and the index of the type of a new object.</summary>
    private void EmitLoadNewObjectArguments(int typeIndex)
    {
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldarg_2);
        EmitInt(typeIndex);
    }

    /// <summary>Replaces the array of the fields on the stack by a struct.</summary>
    private void EmitCreateStruct(int typeIndex)
    {
        EmitLoadNewObjectArguments(typeIndex);
        _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CreateStruct)));
    }

    /// <summary>Clears the reference of a slot that receives a number, so that it does not keep the object alive.</summary>
    private void EmitClearReference(int h)
    {
        _il.Emit(OpCodes.Ldnull);
        _il.Emit(OpCodes.Stloc, StackR(h)!);
    }

    /// <summary>Pushes whether the reference of a slot matches a type (<see cref="RuntimeTypes.Matches(object?, WasmHeapKind, DefinedType?, bool)"/>).</summary>
    private void EmitMatches(int h, WasmHeapKind heap, int typeIndex, bool nullable)
    {
        var type = typeIndex < 0 ? null : _module.Types[typeIndex];
        _il.Emit(OpCodes.Ldloc, StackR(h)!);
        if (type is { IsFunc: false })
        {
            EmitLoadGcType(type);
            EmitInt(nullable ? 1 : 0);
            _il.Emit(OpCodes.Call, GetJitOp(type.IsStruct ? nameof(JitOps.IsStructOfType) : nameof(JitOps.IsArrayOfType)));
            return;
        }

        EmitInt((int)heap);
        if (type is null)
        {
            _il.Emit(OpCodes.Ldnull);
        }
        else
        {
            EmitLoadGcType(type);
        }

        EmitInt(nullable ? 1 : 0);
        _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.IsOfType)));
    }
}
