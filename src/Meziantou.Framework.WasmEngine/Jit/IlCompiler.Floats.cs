using System.Reflection;
using System.Reflection.Emit;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The floating-point instructions: the values are <see cref="float"/> and <see cref="double"/> values, which the JIT of
/// .NET keeps in the floating-point registers (see <see cref="ValueKind"/>).
/// </summary>
internal sealed partial class IlCompiler
{
    private static readonly MethodInfo DoubleToBits = GetMethod(typeof(BitConverter), nameof(BitConverter.DoubleToInt64Bits));
    private static readonly MethodInfo BitsToDouble = GetMethod(typeof(BitConverter), nameof(BitConverter.Int64BitsToDouble));
    private static readonly MethodInfo SingleToBits = GetMethod(typeof(BitConverter), nameof(BitConverter.SingleToInt32Bits));
    private static readonly MethodInfo BitsToSingle = GetMethod(typeof(BitConverter), nameof(BitConverter.Int32BitsToSingle));
    private static readonly MethodInfo DoubleSqrt = GetMethod(typeof(Math), nameof(Math.Sqrt));
    private static readonly MethodInfo SingleSqrt = GetMethod(typeof(MathF), nameof(MathF.Sqrt));
    private static readonly MethodInfo ConvertU64ToF64 = GetMethod(typeof(Numerics), nameof(Numerics.ConvertU64ToF64));
    private static readonly MethodInfo ConvertU64ToF32 = GetMethod(typeof(Numerics), nameof(Numerics.ConvertU64ToF32));
    private static readonly MethodInfo Promote = GetMethod(typeof(Numerics), nameof(Numerics.Promote));
    private static readonly MethodInfo Demote = GetMethod(typeof(Numerics), nameof(Numerics.Demote));
    private static readonly FieldInfo DoubleZeroField = GetConstantField(nameof(JitConstants.DoubleZero));
    private static readonly FieldInfo DoubleNegativeZeroField = GetConstantField(nameof(JitConstants.DoubleNegativeZero));
    private static readonly FieldInfo DoubleOneField = GetConstantField(nameof(JitConstants.DoubleOne));
    private static readonly FieldInfo DoubleNegativeOneField = GetConstantField(nameof(JitConstants.DoubleNegativeOne));
    private static readonly FieldInfo SingleZeroField = GetConstantField(nameof(JitConstants.SingleZero));
    private static readonly FieldInfo SingleNegativeZeroField = GetConstantField(nameof(JitConstants.SingleNegativeZero));
    private static readonly FieldInfo SingleOneField = GetConstantField(nameof(JitConstants.SingleOne));
    private static readonly FieldInfo SingleNegativeOneField = GetConstantField(nameof(JitConstants.SingleNegativeOne));

    /// <summary>Whether an instruction reads the operands below the ones it pops, or leaves the function (the branches, the calls, the exceptions): the compiler writes the bits of all the operands before it.</summary>
    private static bool ReadsAllOperands(ushort op) => op is Op.Jump or Op.BrCopy or Op.JumpIfZero or Op.BrIf or Op.BrTable or Op.BrOnNull or Op.BrOnNonNull or Op.BrOnCast or Op.BrOnCastFail
        or Op.Return or Op.End or Op.Unreachable or Op.Throw or Op.ThrowRef
        or Op.Call or Op.CallIndirect or Op.CallRef or Op.ReturnCall or Op.ReturnCallIndirect or Op.ReturnCallRef;

    /// <summary>Emits a floating-point instruction, or returns false.</summary>
#pragma warning disable MA0051 // Method is too long: one case per instruction
    private bool TryEmitFloat(in Instr ins, int h)
    {
        switch (ins.Op)
        {
            case Op.F64Add:
                return EmitFloatBinary(h, ValueKind.F64, OpCodes.Add);
            case Op.F64Sub:
                return EmitFloatBinary(h, ValueKind.F64, OpCodes.Sub);
            case Op.F64Mul:
                return EmitFloatBinary(h, ValueKind.F64, OpCodes.Mul);
            case Op.F64Div:
                return EmitFloatBinary(h, ValueKind.F64, OpCodes.Div);
            case Op.F32Add:
                return EmitFloatBinary(h, ValueKind.F32, OpCodes.Add);
            case Op.F32Sub:
                return EmitFloatBinary(h, ValueKind.F32, OpCodes.Sub);
            case Op.F32Mul:
                return EmitFloatBinary(h, ValueKind.F32, OpCodes.Mul);
            case Op.F32Div:
                return EmitFloatBinary(h, ValueKind.F32, OpCodes.Div);

            case Op.F64Sqrt:
                Load(h - 1, ValueKind.F64);
                _il.Emit(OpCodes.Call, DoubleSqrt);
                Store(h - 1, ValueKind.F64);
                return true;

            case Op.F32Sqrt:
                Load(h - 1, ValueKind.F32);
                _il.Emit(OpCodes.Call, SingleSqrt);
                Store(h - 1, ValueKind.F32);
                return true;

            case Op.F64Eq or Op.F64Ne or Op.F64Lt or Op.F64Gt or Op.F64Le or Op.F64Ge:
                EmitLoadOperands(h, ValueKind.F64);
                EmitComparison(ins.Op);
                Store(h - 2, ValueKind.I32);
                return true;

            case Op.F32Eq or Op.F32Ne or Op.F32Lt or Op.F32Gt or Op.F32Le or Op.F32Ge:
                EmitLoadOperands(h, ValueKind.F32);
                EmitComparison(ins.Op);
                Store(h - 2, ValueKind.I32);
                return true;

            case Op.F64Ceil:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.Ceil));
            case Op.F64Floor:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.Floor));
            case Op.F64Trunc:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.Trunc));
            case Op.F64Nearest:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.Nearest));
            case Op.F64Abs:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.Abs));
            case Op.F64Neg:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.Neg));
            case Op.F64Min:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.Min), operands: 2);
            case Op.F64Max:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.Max), operands: 2);
            case Op.F64Copysign:
                return EmitFloatCall(h, ValueKind.F64, nameof(Numerics.CopySign), operands: 2);
            case Op.F32Ceil:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.Ceil));
            case Op.F32Floor:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.Floor));
            case Op.F32Trunc:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.Trunc));
            case Op.F32Nearest:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.Nearest));
            case Op.F32Abs:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.Abs));
            case Op.F32Neg:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.Neg));
            case Op.F32Min:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.Min), operands: 2);
            case Op.F32Max:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.Max), operands: 2);
            case Op.F32Copysign:
                return EmitFloatCall(h, ValueKind.F32, nameof(Numerics.CopySign), operands: 2);

            case Op.I32TruncF32S or Op.I32TruncF64S:
                return EmitFloatToInteger(h, ins.Op == Op.I32TruncF64S, nameof(Numerics.TruncI32), ValueKind.I32);
            case Op.I32TruncF32U or Op.I32TruncF64U:
                return EmitFloatToInteger(h, ins.Op == Op.I32TruncF64U, nameof(Numerics.TruncU32), ValueKind.I32);
            case Op.I64TruncF32S or Op.I64TruncF64S:
                return EmitFloatToInteger(h, ins.Op == Op.I64TruncF64S, nameof(Numerics.TruncI64), ValueKind.Bits);
            case Op.I64TruncF32U or Op.I64TruncF64U:
                return EmitFloatToInteger(h, ins.Op == Op.I64TruncF64U, nameof(Numerics.TruncU64), ValueKind.Bits);

            // The conversions of .NET saturate, and a NaN gives 0
            case Op.I32TruncSatF32S or Op.I32TruncSatF64S:
                EmitConversion(h, ins.Op == Op.I32TruncSatF64S ? ValueKind.F64 : ValueKind.F32, ValueKind.I32, OpCodes.Conv_I4);
                return true;
            case Op.I32TruncSatF32U or Op.I32TruncSatF64U:
                EmitConversion(h, ins.Op == Op.I32TruncSatF64U ? ValueKind.F64 : ValueKind.F32, ValueKind.I32, OpCodes.Conv_U4);
                return true;
            case Op.I64TruncSatF32S or Op.I64TruncSatF64S:
                EmitConversion(h, ins.Op == Op.I64TruncSatF64S ? ValueKind.F64 : ValueKind.F32, ValueKind.Bits, OpCodes.Conv_I8);
                return true;
            case Op.I64TruncSatF32U or Op.I64TruncSatF64U:
                EmitConversion(h, ins.Op == Op.I64TruncSatF64U ? ValueKind.F64 : ValueKind.F32, ValueKind.Bits, OpCodes.Conv_U8);
                return true;

            // The conversions of integers
            case Op.F64ConvertI32S:
                EmitConversion(h, ValueKind.I32, ValueKind.F64, OpCodes.Conv_R8);
                return true;
            case Op.F64ConvertI32U:
                EmitConversion(h, ValueKind.I32, ValueKind.F64, OpCodes.Conv_R_Un, OpCodes.Conv_R8);
                return true;
            case Op.F64ConvertI64S:
                EmitConversion(h, ValueKind.Bits, ValueKind.F64, OpCodes.Conv_R8);
                return true;
            case Op.F32ConvertI32S:
                EmitConversion(h, ValueKind.I32, ValueKind.F32, OpCodes.Conv_R4);
                return true;
            case Op.F32ConvertI32U:
                EmitConversion(h, ValueKind.I32, ValueKind.F32, OpCodes.Conv_R_Un, OpCodes.Conv_R4);
                return true;
            case Op.F32ConvertI64S:
                EmitConversion(h, ValueKind.Bits, ValueKind.F32, OpCodes.Conv_R4);
                return true;

            case Op.F64ConvertI64U:
                return EmitCallConversion(h, ValueKind.Bits, ConvertU64ToF64, ValueKind.F64);
            case Op.F32ConvertI64U:
                return EmitCallConversion(h, ValueKind.Bits, ConvertU64ToF32, ValueKind.F32);
            case Op.F64PromoteF32:
                return EmitCallConversion(h, ValueKind.F32, Promote, ValueKind.F64);
            case Op.F32DemoteF64:
                return EmitCallConversion(h, ValueKind.F64, Demote, ValueKind.F32);

            default:
                return false;
        }
    }
#pragma warning restore MA0051

    private static FieldInfo GetConstantField(string name) => typeof(JitConstants).GetField(name) ?? throw new InvalidOperationException($"The field {name} does not exist");

    private static FieldInfo? GetDoubleConstantField(long bits) => bits switch
    {
        0L => DoubleZeroField,
        unchecked((long)0x8000_0000_0000_0000) => DoubleNegativeZeroField,
        0x3FF0_0000_0000_0000 => DoubleOneField,
        unchecked((long)0xBFF0_0000_0000_0000) => DoubleNegativeOneField,
        _ => null,
    };

    private static FieldInfo? GetSingleConstantField(uint bits) => bits switch
    {
        0u => SingleZeroField,
        0x8000_0000 => SingleNegativeZeroField,
        0x3F80_0000 => SingleOneField,
        0xBF80_0000 => SingleNegativeOneField,
        _ => null,
    };

    private bool EmitFloatBinary(int h, ValueKind kind, OpCode operation)
    {
        EmitLoadOperands(h, kind);
        _il.Emit(operation);
        Store(h - 2, kind);
        return true;
    }

    /// <summary>Calls a method of <see cref="Numerics"/> with one or two floating-point operands and a result of the same type.</summary>
    private bool EmitFloatCall(int h, ValueKind kind, string method, int operands = 1)
    {
        for (var i = h - operands; i < h; i++)
        {
            Load(i, kind);
        }

        var type = GetLocalType(kind);
        _il.Emit(OpCodes.Call, typeof(Numerics).GetMethod(method, operands == 1 ? [type] : [type, type])!);
        SetBits(h - operands, h);
        Store(h - operands, kind);
        return true;
    }

    private bool EmitCallConversion(int h, ValueKind from, MethodInfo method, ValueKind to)
    {
        Load(h - 1, from);
        _il.Emit(OpCodes.Call, method);
        Store(h - 1, to);
        return true;
    }

    /// <summary>Converts a floating-point value to an integer with a method of <see cref="Numerics"/>, whose parameter is a <see cref="double"/>.</summary>
    private bool EmitFloatToInteger(int h, bool isDouble, string method, ValueKind to)
    {
        Load(h - 1, isDouble ? ValueKind.F64 : ValueKind.F32);
        if (!isDouble)
        {
            _il.Emit(OpCodes.Conv_R8);
        }

        _il.Emit(OpCodes.Call, GetMethod(typeof(Numerics), method));
        Store(h - 1, to);
        return true;
    }

    /// <summary>
    /// Compares the two floating-point values of the stack of the IL, and pushes 1 or 0: eq, ne, lt, gt,
    /// le, ge (the default case). A NaN is unordered: only ne is true (le is "not greater or unordered").
    /// </summary>
    private void EmitComparison(ushort op)
    {
        switch (op)
        {
            case Op.F64Eq or Op.F32Eq:
                _il.Emit(OpCodes.Ceq);
                break;
            case Op.F64Ne or Op.F32Ne:
                _il.Emit(OpCodes.Ceq);
                _il.Emit(OpCodes.Ldc_I4_0);
                _il.Emit(OpCodes.Ceq);
                break;
            case Op.F64Lt or Op.F32Lt:
                _il.Emit(OpCodes.Clt);
                break;
            case Op.F64Gt or Op.F32Gt:
                _il.Emit(OpCodes.Cgt);
                break;
            case Op.F64Le or Op.F32Le:
                _il.Emit(OpCodes.Cgt_Un);
                _il.Emit(OpCodes.Ldc_I4_0);
                _il.Emit(OpCodes.Ceq);
                break;
            default:
                _il.Emit(OpCodes.Clt_Un);
                _il.Emit(OpCodes.Ldc_I4_0);
                _il.Emit(OpCodes.Ceq);
                break;
        }
    }
}
