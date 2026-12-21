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

    private static readonly ConstructorInfo StructConstructor = typeof(GcStruct).GetConstructor([typeof(DefinedType), typeof(Slot[])]) ?? throw new InvalidOperationException("The constructor of the structs does not exist");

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
                EmitLoadGcType(type);
                EmitInt(type.Fields.Length);
                _il.Emit(OpCodes.Newarr, typeof(Slot));
                for (var i = 0; i < type.Fields.Length; i++)
                {
                    _il.Emit(OpCodes.Dup);
                    EmitInt(i);
                    _il.Emit(OpCodes.Ldelema, typeof(Slot));
                    EmitStoreTypedSlot(type.Fields[i].Type, bottom + i);
                }

                _il.Emit(OpCodes.Newobj, StructConstructor);
                _il.Emit(OpCodes.Stloc, StackR(bottom)!);
                return true;
            }

            case Op.StructNewDefault:
            {
                var type = _module.Types[ins.I1];
                EmitLoadGcType(type);
                EmitInt(type.Fields.Length);
                _il.Emit(OpCodes.Newarr, typeof(Slot));
                _il.Emit(OpCodes.Newobj, StructConstructor);
                _il.Emit(OpCodes.Stloc, StackR(h)!);
                return true;
            }

            case Op.StructGet or Op.StructGetS or Op.StructGetU:
            {
                var type = _module.Types[ins.I1].Fields[ins.I0].Type;
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                EmitInt(ins.I0);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.StructField)));
                EmitLoadSlot(_stackA[h - 1], type.Code == ValueCode.V128 ? StackB(h - 1) : null, type.IsRef ? StackR(h - 1) : null);
                if (!type.IsRef)
                {
                    EmitClearReference(h - 1);
                }

                if (ins.Op != Op.StructGet)
                {
                    // A packed field keeps the bits of the value that was written
                    _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
                    _il.Emit((ins.Op == Op.StructGetS, type.Code == ValueCode.I8) switch
                    {
                        (true, true) => OpCodes.Conv_I1,
                        (true, false) => OpCodes.Conv_I2,
                        (false, true) => OpCodes.Conv_U1,
                        _ => OpCodes.Conv_U2,
                    });
                    _il.Emit(OpCodes.Conv_I8);
                    _il.Emit(OpCodes.Stloc, _stackA[h - 1]);
                }

                return true;
            }

            case Op.StructSet:
                _il.Emit(OpCodes.Ldloc, StackR(h - 2)!);
                EmitInt(ins.I0);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.StructField)));
                EmitStoreTypedSlot(_module.Types[ins.I1].Fields[ins.I0].Type, h - 1);
                return true;

            case Op.ArrayNewDefault:
                EmitLoadGcType(_module.Types[ins.I1]);
                _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CreateArray)));
                _il.Emit(OpCodes.Stloc, StackR(h - 1)!);
                return true;

            case Op.ArrayNew when GetElementAccess(ins.I1) is not null:
            {
                var element = _module.Types[ins.I1].Element.Type;
                EmitLoadGcType(_module.Types[ins.I1]);
                _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
                _il.Emit(OpCodes.Ldloc, element.IsRef ? StackR(h - 2)! : _stackA[h - 2]);
                _il.Emit(OpCodes.Call, GetJitOp(element.IsRef ? nameof(JitOps.CreateArrayOfReferences) : nameof(JitOps.CreateArrayOfNumbers)));
                _il.Emit(OpCodes.Stloc, StackR(h - 2)!);
                return true;
            }

            case Op.ArrayNewFixed when ins.I0 <= MaxInlineGcValues && GetElementAccess(ins.I1) is { } access:
            {
                var bottom = h - ins.I0;
                var isReference = _module.Types[ins.I1].Element.Type.IsRef;
                EmitLoadGcType(_module.Types[ins.I1]);
                _il.Emit(OpCodes.Ldc_I8, (long)ins.I0);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CreateArray)));
                for (var i = 0; i < ins.I0; i++)
                {
                    _il.Emit(OpCodes.Dup);
                    _il.Emit(OpCodes.Ldc_I8, (long)i);
                    _il.Emit(OpCodes.Ldloc, isReference ? StackR(bottom + i)! : _stackA[bottom + i]);
                    _il.Emit(OpCodes.Call, access.Set);
                }

                _il.Emit(OpCodes.Stloc, StackR(bottom)!);
                return true;
            }

            case Op.ArrayGet or Op.ArrayGetS or Op.ArrayGetU when GetElementAccess(ins.I1) is { } access:
            {
                var isReference = _module.Types[ins.I1].Element.Type.IsRef;
                _il.Emit(OpCodes.Ldloc, StackR(h - 2)!);
                _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
                _il.Emit(OpCodes.Call, ins.Op == Op.ArrayGetS ? access.GetSigned : access.Get);
                _il.Emit(OpCodes.Stloc, isReference ? StackR(h - 2)! : _stackA[h - 2]);
                if (!isReference)
                {
                    EmitClearReference(h - 2);
                }

                return true;
            }

            case Op.ArraySet when GetElementAccess(ins.I1) is { } access:
                _il.Emit(OpCodes.Ldloc, StackR(h - 3)!);
                _il.Emit(OpCodes.Ldloc, _stackA[h - 2]);
                _il.Emit(OpCodes.Ldloc, _module.Types[ins.I1].Element.Type.IsRef ? StackR(h - 1)! : _stackA[h - 1]);
                _il.Emit(OpCodes.Call, access.Set);
                return true;

            case Op.ArrayLen:
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.GetArrayLength)));
                _il.Emit(OpCodes.Stloc, _stackA[h - 1]);
                EmitClearReference(h - 1);
                return true;

            case Op.ArrayCopy:
                _il.Emit(OpCodes.Ldloc, StackR(h - 5)!);
                _il.Emit(OpCodes.Ldloc, _stackA[h - 4]);
                _il.Emit(OpCodes.Ldloc, StackR(h - 3)!);
                _il.Emit(OpCodes.Ldloc, _stackA[h - 2]);
                _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CopyArray)));
                return true;

            case Op.RefTest or Op.RefTestNull:
                EmitMatches(h - 1, (WasmHeapKind)ins.I0, ins.I1, ins.Flags != 0);
                _il.Emit(OpCodes.Conv_I8);
                _il.Emit(OpCodes.Stloc, _stackA[h - 1]);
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
                _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CreateI31)));
                _il.Emit(OpCodes.Stloc, StackR(h - 1)!);
                return true;

            case Op.I31GetS or Op.I31GetU:
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(ins.Op == Op.I31GetS ? nameof(JitOps.GetI31Signed) : nameof(JitOps.GetI31Unsigned)));
                _il.Emit(OpCodes.Stloc, _stackA[h - 1]);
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

    /// <summary>Stores the operand <paramref name="h"/> into the slot whose address is on the stack: the parts of its type.</summary>
    private void EmitStoreTypedSlot(ValType type, int h)
    {
        if (type.IsRef)
        {
            _il.Emit(OpCodes.Ldloc, StackR(h)!);
            _il.Emit(OpCodes.Stfld, SlotR);
        }
        else
        {
            EmitStoreSlot(_stackA[h], type.Code == ValueCode.V128 ? StackB(h) : null, r: null);
        }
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
