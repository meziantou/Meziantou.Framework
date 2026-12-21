using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The integer instructions: the compiler emits the IL instructions of the operations instead of calls of
/// methods. The JIT of .NET stops inlining when a method has too many calls (it
/// limits its own work), so a large function would call a method for each addition.
/// </summary>
internal sealed partial class IlCompiler
{
    private static readonly MethodInfo LeadingZeroCount32 = GetBitOperation(nameof(BitOperations.LeadingZeroCount), typeof(uint));
    private static readonly MethodInfo LeadingZeroCount64 = GetBitOperation(nameof(BitOperations.LeadingZeroCount), typeof(ulong));
    private static readonly MethodInfo TrailingZeroCount32 = GetBitOperation(nameof(BitOperations.TrailingZeroCount), typeof(uint));
    private static readonly MethodInfo TrailingZeroCount64 = GetBitOperation(nameof(BitOperations.TrailingZeroCount), typeof(ulong));
    private static readonly MethodInfo PopCount64 = GetBitOperation(nameof(BitOperations.PopCount), typeof(ulong));
    private static readonly MethodInfo RotateLeft64 = GetBitOperation(nameof(BitOperations.RotateLeft), typeof(ulong), typeof(int));
    private static readonly MethodInfo RotateRight32 = GetBitOperation(nameof(BitOperations.RotateRight), typeof(uint), typeof(int));
    private static readonly MethodInfo RotateRight64 = GetBitOperation(nameof(BitOperations.RotateRight), typeof(ulong), typeof(int));

    private static MethodInfo GetBitOperation(string name, params Type[] parameters) => typeof(BitOperations).GetMethod(name, parameters)!;

    /// <summary>Emits an integer instruction, or returns false.</summary>
#pragma warning disable MA0051 // Method is too long: one case per instruction
    private bool TryEmitInteger(ushort op, int h)
    {
        switch (op)
        {
            case Op.I32Eqz:
                EmitCompareWithZero(h, is32: true);
                return true;

            case Op.I32Eq:
                EmitCompare(h, is32: true, OpCodes.Ceq, negate: false);
                return true;

            case Op.I32Ne:
                EmitCompare(h, is32: true, OpCodes.Ceq, negate: true);
                return true;

            case Op.I32LtS:
                EmitCompare(h, is32: true, OpCodes.Clt, negate: false);
                return true;

            case Op.I32LtU:
                EmitCompare(h, is32: true, OpCodes.Clt_Un, negate: false);
                return true;

            case Op.I32GtS:
                EmitCompare(h, is32: true, OpCodes.Cgt, negate: false);
                return true;

            case Op.I32GtU:
                EmitCompare(h, is32: true, OpCodes.Cgt_Un, negate: false);
                return true;

            case Op.I32LeS:
                EmitCompare(h, is32: true, OpCodes.Cgt, negate: true);
                return true;

            case Op.I32LeU:
                EmitCompare(h, is32: true, OpCodes.Cgt_Un, negate: true);
                return true;

            case Op.I32GeS:
                EmitCompare(h, is32: true, OpCodes.Clt, negate: true);
                return true;

            case Op.I32GeU:
                EmitCompare(h, is32: true, OpCodes.Clt_Un, negate: true);
                return true;

            case Op.I32Add:
                EmitBinary(h, is32: true, OpCodes.Add);
                return true;

            case Op.I32Sub:
                EmitBinary(h, is32: true, OpCodes.Sub);
                return true;

            case Op.I32Mul:
                EmitBinary(h, is32: true, OpCodes.Mul);
                return true;

            case Op.I32And:
                EmitBinary(h, is32: true, OpCodes.And);
                return true;

            case Op.I32Or:
                EmitBinary(h, is32: true, OpCodes.Or);
                return true;

            case Op.I32Xor:
                EmitBinary(h, is32: true, OpCodes.Xor);
                return true;

            case Op.I32Shl:
                EmitShift(h, is32: true, OpCodes.Shl);
                return true;

            case Op.I32ShrS:
                EmitShift(h, is32: true, OpCodes.Shr);
                return true;

            case Op.I32ShrU:
                EmitShift(h, is32: true, OpCodes.Shr_Un);
                return true;

            case Op.I32Rotl:
                // A rotation to the right: with the constant count of a left rotation, the JIT of .NET rotates the 8 or 16 bits
                // of a value that was just loaded or sign-extended from them
                EmitRotation(h, is32: true, RotateRight32, negateCount: true);
                return true;

            case Op.I32Rotr:
                EmitRotation(h, is32: true, RotateRight32);
                return true;

            case Op.I32Clz:
                EmitBitCount(h, is32: true, LeadingZeroCount32);
                return true;

            case Op.I32Ctz:
                EmitBitCount(h, is32: true, TrailingZeroCount32);
                return true;

            case Op.I32Popcnt:
                // The bits of the 64-bit value: the JIT of .NET 11 counts the 8 or 16 bits of a value that was just loaded or
                // sign-extended from them
                Load(h - 1, ValueKind.I32);
                _il.Emit(OpCodes.Conv_U8);
                _il.Emit(OpCodes.Call, PopCount64);
                Store(h - 1, ValueKind.I32);
                return true;

            case Op.I64Eqz:
                EmitCompareWithZero(h, is32: false);
                return true;

            case Op.I64Eq:
                EmitCompare(h, is32: false, OpCodes.Ceq, negate: false);
                return true;

            case Op.I64Ne:
                EmitCompare(h, is32: false, OpCodes.Ceq, negate: true);
                return true;

            case Op.I64LtS:
                EmitCompare(h, is32: false, OpCodes.Clt, negate: false);
                return true;

            case Op.I64LtU:
                EmitCompare(h, is32: false, OpCodes.Clt_Un, negate: false);
                return true;

            case Op.I64GtS:
                EmitCompare(h, is32: false, OpCodes.Cgt, negate: false);
                return true;

            case Op.I64GtU:
                EmitCompare(h, is32: false, OpCodes.Cgt_Un, negate: false);
                return true;

            case Op.I64LeS:
                EmitCompare(h, is32: false, OpCodes.Cgt, negate: true);
                return true;

            case Op.I64LeU:
                EmitCompare(h, is32: false, OpCodes.Cgt_Un, negate: true);
                return true;

            case Op.I64GeS:
                EmitCompare(h, is32: false, OpCodes.Clt, negate: true);
                return true;

            case Op.I64GeU:
                EmitCompare(h, is32: false, OpCodes.Clt_Un, negate: true);
                return true;

            case Op.I64Add:
                EmitBinary(h, is32: false, OpCodes.Add);
                return true;

            case Op.I64Sub:
                EmitBinary(h, is32: false, OpCodes.Sub);
                return true;

            case Op.I64Mul:
                EmitBinary(h, is32: false, OpCodes.Mul);
                return true;

            case Op.I64And:
                EmitBinary(h, is32: false, OpCodes.And);
                return true;

            case Op.I64Or:
                EmitBinary(h, is32: false, OpCodes.Or);
                return true;

            case Op.I64Xor:
                EmitBinary(h, is32: false, OpCodes.Xor);
                return true;

            case Op.I64Shl:
                EmitShift(h, is32: false, OpCodes.Shl);
                return true;

            case Op.I64ShrS:
                EmitShift(h, is32: false, OpCodes.Shr);
                return true;

            case Op.I64ShrU:
                EmitShift(h, is32: false, OpCodes.Shr_Un);
                return true;

            case Op.I64Rotl:
                EmitRotation(h, is32: false, RotateLeft64);
                return true;

            case Op.I64Rotr:
                EmitRotation(h, is32: false, RotateRight64);
                return true;

            case Op.I64Clz:
                EmitBitCount(h, is32: false, LeadingZeroCount64);
                return true;

            case Op.I64Ctz:
                EmitBitCount(h, is32: false, TrailingZeroCount64);
                return true;

            case Op.I64Popcnt:
                EmitBitCount(h, is32: false, PopCount64);
                return true;

            case Op.I32DivS:
                EmitDivision(h, is32: true, nameof(JitOps.I32DivS));
                return true;
            case Op.I32DivU:
                EmitDivision(h, is32: true, nameof(JitOps.I32DivU));
                return true;
            case Op.I32RemS:
                EmitDivision(h, is32: true, nameof(JitOps.I32RemS));
                return true;
            case Op.I32RemU:
                EmitDivision(h, is32: true, nameof(JitOps.I32RemU));
                return true;
            case Op.I64DivS:
                EmitDivision(h, is32: false, nameof(JitOps.I64DivS));
                return true;
            case Op.I64DivU:
                EmitDivision(h, is32: false, nameof(JitOps.I64DivU));
                return true;
            case Op.I64RemS:
                EmitDivision(h, is32: false, nameof(JitOps.I64RemS));
                return true;
            case Op.I64RemU:
                EmitDivision(h, is32: false, nameof(JitOps.I64RemU));
                return true;

            case Op.I32WrapI64:
                EmitConversion(h, ValueKind.Bits, ValueKind.I32, OpCodes.Conv_I4);
                return true;

            case Op.I64ExtendI32S:
                EmitConversion(h, ValueKind.I32, ValueKind.Bits, OpCodes.Conv_I8);
                return true;

            case Op.I64ExtendI32U:
                EmitConversion(h, ValueKind.I32, ValueKind.Bits, OpCodes.Conv_U8);
                return true;

            case Op.I32Extend8S:
                EmitConversion(h, ValueKind.I32, ValueKind.I32, OpCodes.Conv_I1);
                return true;

            case Op.I32Extend16S:
                EmitConversion(h, ValueKind.I32, ValueKind.I32, OpCodes.Conv_I2);
                return true;

            case Op.I64Extend8S:
                EmitConversion(h, ValueKind.Bits, ValueKind.Bits, OpCodes.Conv_I1, OpCodes.Conv_I8);
                return true;

            case Op.I64Extend16S:
                EmitConversion(h, ValueKind.Bits, ValueKind.Bits, OpCodes.Conv_I2, OpCodes.Conv_I8);
                return true;

            case Op.I64Extend32S:
                EmitConversion(h, ValueKind.Bits, ValueKind.Bits, OpCodes.Conv_I4, OpCodes.Conv_I8);
                return true;

            // The value is read as the type of the result: the bits are the same
            case Op.I32ReinterpretF32:
                EmitConversion(h, ValueKind.I32, ValueKind.I32);
                return true;

            case Op.F32ReinterpretI32:
                EmitConversion(h, ValueKind.F32, ValueKind.F32);
                return true;

            case Op.I64ReinterpretF64:
                EmitConversion(h, ValueKind.Bits, ValueKind.Bits);
                return true;

            case Op.F64ReinterpretI64:
                EmitConversion(h, ValueKind.F64, ValueKind.F64);
                return true;

            default:
                return false;
        }
    }
#pragma warning restore MA0051

    private static ValueKind GetIntegerKind(bool is32) => is32 ? ValueKind.I32 : ValueKind.Bits;

    private void EmitBinary(int h, bool is32, OpCode operation)
    {
        EmitLoadOperands(h, GetIntegerKind(is32));
        _il.Emit(operation);
        Store(h - 2, GetIntegerKind(is32));
    }

    private void EmitCompare(int h, bool is32, OpCode comparison, bool negate)
    {
        EmitLoadOperands(h, GetIntegerKind(is32));
        _il.Emit(comparison);
        if (negate)
        {
            _il.Emit(OpCodes.Ldc_I4_0);
            _il.Emit(OpCodes.Ceq);
        }

        Store(h - 2, ValueKind.I32);
    }

    /// <summary>Pushes the two operands of an instruction: the second one can be on the stack of the IL when the order does not matter (see <see cref="IsCommutative"/>).</summary>
    private void EmitLoadOperands(int h, ValueKind kind)
    {
        if (_operands[h - 1].Location == ValueLocation.IlStack)
        {
            Load(h - 1, kind);
            Load(h - 2, kind);
        }
        else
        {
            Load(h - 2, kind);
            Load(h - 1, kind);
        }

        SetBits(h - 2, h);
    }

    private void EmitCompareWithZero(int h, bool is32)
    {
        Load(h - 1, GetIntegerKind(is32));
        _il.Emit(OpCodes.Ldc_I4_0);
        if (!is32)
        {
            _il.Emit(OpCodes.Conv_I8);
        }

        _il.Emit(OpCodes.Ceq);
        Store(h - 1, ValueKind.I32);
    }

    private void EmitShift(int h, bool is32, OpCode operation)
    {
        // The count is modulo the number of bits
        Load(h - 2, GetIntegerKind(is32));
        Load(h - 1, ValueKind.I32);
        EmitInt(is32 ? 31 : 63);
        _il.Emit(OpCodes.And);
        _il.Emit(operation);
        SetBits(h - 2, h);
        Store(h - 2, GetIntegerKind(is32));
    }

    private void EmitRotation(int h, bool is32, MethodInfo method, bool negateCount = false)
    {
        Load(h - 2, GetIntegerKind(is32));
        Load(h - 1, ValueKind.I32);
        if (negateCount)
        {
            _il.Emit(OpCodes.Neg);
        }

        _il.Emit(OpCodes.Call, method);
        SetBits(h - 2, h);
        Store(h - 2, GetIntegerKind(is32));
    }

    /// <summary>The divisions can trap: a method checks the operands.</summary>
    private void EmitDivision(int h, bool is32, string method)
    {
        EmitLoadOperands(h, GetIntegerKind(is32));
        _il.Emit(OpCodes.Call, GetJitOp(method));
        Store(h - 2, GetIntegerKind(is32));
    }

    private void EmitBitCount(int h, bool is32, MethodInfo method)
    {
        Load(h - 1, GetIntegerKind(is32));
        _il.Emit(OpCodes.Call, method);
        if (!is32)
        {
            _il.Emit(OpCodes.Conv_I8);
        }

        Store(h - 1, GetIntegerKind(is32));
    }

    /// <summary>Converts the operand from a type to another one, with the conversions of the IL.</summary>
    private void EmitConversion(int h, ValueKind from, ValueKind to, params ReadOnlySpan<OpCode> conversions)
    {
        Load(h - 1, from);
        foreach (var conversion in conversions)
        {
            _il.Emit(conversion);
        }

        Store(h - 1, to);
    }
}
