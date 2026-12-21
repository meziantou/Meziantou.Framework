using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The vectors: the <c>v128</c> locals and the operands that the vector instructions produce are <see cref="Vector128{T}"/>
/// locals of the method, which the JIT of .NET keeps in the vector registers, and the instructions call the methods of
/// <see cref="SimdOps"/> and <see cref="SimdMemory"/>, which it inlines. As for the floating-point values, the other
/// instructions, the branches and their targets see the bits (<see cref="Slot.A"/> and <see cref="Slot.B"/>).
/// </summary>
internal sealed partial class IlCompiler
{
    private static readonly MethodInfo BitsToVector = GetMethod(typeof(Simd), nameof(Simd.ToVector));
    private static readonly MethodInfo VectorLowBits = GetMethod(typeof(SimdOps), nameof(SimdOps.GetLowBits));
    private static readonly MethodInfo VectorHighBits = GetMethod(typeof(SimdOps), nameof(SimdOps.GetHighBits));
    private static readonly FieldInfo VectorZeroField = GetConstantField(nameof(JitConstants.VectorZero));
    private static readonly FieldInfo SingleNegativeZerosField = GetConstantField(nameof(JitConstants.SingleNegativeZeros));
    private static readonly FieldInfo SingleOnesField = GetConstantField(nameof(JitConstants.SingleOnes));
    private static readonly FieldInfo SingleNegativeOnesField = GetConstantField(nameof(JitConstants.SingleNegativeOnes));
    private static readonly FieldInfo DoubleNegativeZerosField = GetConstantField(nameof(JitConstants.DoubleNegativeZeros));
    private static readonly FieldInfo DoubleOnesField = GetConstantField(nameof(JitConstants.DoubleOnes));
    private static readonly FieldInfo DoubleNegativeOnesField = GetConstantField(nameof(JitConstants.DoubleNegativeOnes));

    /// <summary>The methods of the vector instructions, by opcode (see <see cref="SimdInstructionAttribute"/>).</summary>
    private static readonly Lazy<Dictionary<int, MethodInfo>> VectorMethods = new(() =>
    {
        var result = new Dictionary<int, MethodInfo>();
        foreach (var method in (MethodInfo[])[.. typeof(SimdOps).GetMethods(BindingFlags.Public | BindingFlags.Static), .. typeof(SimdMemory).GetMethods(BindingFlags.Public | BindingFlags.Static)])
        {
            foreach (var opcode in method.GetCustomAttribute<SimdInstructionAttribute>()?.Opcodes ?? [])
            {
                result.Add(opcode, method);
            }
        }

        return result;
    });

    private LocalBuilder?[] _stackV = [];
    private LocalBuilder?[] _localV = [];
    private bool _hasVectorArithmetic;

    private LocalBuilder StackV(int h) => _stackV[h] ??= _il.DeclareLocal(typeof(Vector128<byte>));

    private void EmitBitsToVector(LocalBuilder low, LocalBuilder high)
    {
        _il.Emit(OpCodes.Ldloc, low);
        _il.Emit(OpCodes.Ldloc, high);
        _il.Emit(OpCodes.Call, BitsToVector);
    }

    /// <summary>Makes the operand of the slot <paramref name="h"/> a vector local, and returns it.</summary>
    private LocalBuilder ToVector(int h)
    {
        var v = StackV(h);
        if (_kinds[h] != ValueKind.V128)
        {
            EmitBitsToVector(_stackA[h], _stackB![h]);
            _il.Emit(OpCodes.Stloc, v);
            _kinds[h] = ValueKind.V128;
        }

        return v;
    }

    private void StoreVector(int h)
    {
        _il.Emit(OpCodes.Stloc, StackV(h));
        _kinds[h] = ValueKind.V128;
    }

    private static bool IsVectorAccess(ushort op) => Op.IsSimd(op) && SimdMemory.GetAccessSize(op - Op.SimdPrefix) != 0;

    /// <summary>Emits an instruction with vectors, or returns false (the instruction reads and writes bits).</summary>
    private bool TryEmitVector(int pc, int h)
    {
        ref readonly var ins = ref _instrs[pc];
        switch (ins.Op)
        {
            case Op.LocalGet when _localV[ins.I0] is { } v:
                _il.Emit(OpCodes.Ldloc, v);
                StoreVector(h);
                return true;

            case Op.LocalSet or Op.LocalTee when _localV[ins.I0] is { } v:
                _il.Emit(OpCodes.Ldloc, ToVector(h - 1));
                _il.Emit(OpCodes.Stloc, v);
                return true;

            case Op.Select when _kinds[h - 2] != ValueKind.Bits || _kinds[h - 3] != ValueKind.Bits:
                EmitTypedSelect(h);
                return true;
        }

        if (!Op.IsSimd(ins.Op))
            return false;

        var opcode = ins.Op - Op.SimdPrefix;
        if (SimdMemory.GetAccessSize(opcode) is not 0 and var size)
        {
            EmitVectorAccess(in ins, opcode, size, h);
            return true;
        }

        switch (opcode)
        {
            case 0x0C: // v128.const
                EmitVectorConstant(ins.L0, Instr.HighOperand(in ins));
                StoreVector(h);
                return true;

            case 0x0D: // i8x16.shuffle
                EmitShuffle(Vector128.Create(ins.L0, Instr.HighOperand(in ins)).AsByte(), h);
                return true;

            case >= 0x0F and <= 0x14: // splat
                EmitSplat(pc, opcode, h);
                return true;

            case 0x1F: // f32x4.extract_lane
                _il.Emit(OpCodes.Ldloc, ToVector(h - 1));
                EmitInt(ins.I1);
                _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.GetSingle)));
                _il.Emit(OpCodes.Stloc, StackF(h - 1));
                _kinds[h - 1] = ValueKind.F32;
                return true;

            case 0x21: // f64x2.extract_lane
                _il.Emit(OpCodes.Ldloc, ToVector(h - 1));
                EmitInt(ins.I1);
                _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.GetDouble)));
                _il.Emit(OpCodes.Stloc, StackD(h - 1));
                _kinds[h - 1] = ValueKind.F64;
                return true;

            case 0x15 or 0x16 or 0x18 or 0x19 or 0x1B or 0x1D: // extract_lane
                _il.Emit(OpCodes.Ldloc, ToVector(h - 1));
                EmitInt(ins.I1);
                _il.Emit(OpCodes.Call, VectorMethods.Value[opcode]);
                _il.Emit(OpCodes.Stloc, _stackA[h - 1]);
                _kinds[h - 1] = ValueKind.Bits;
                return true;

            case 0x17 or 0x1A or 0x1C or 0x1E or 0x20 or 0x22: // replace_lane
            {
                var isFloat = (opcode == 0x20 && _kinds[h - 1] == ValueKind.F32) || (opcode == 0x22 && _kinds[h - 1] == ValueKind.F64);
                if (!isFloat)
                {
                    MaterializeRange(h - 1, h);
                }

                _il.Emit(OpCodes.Ldloc, ToVector(h - 2));
                EmitInt(ins.I1);
                _il.Emit(OpCodes.Ldloc, !isFloat ? _stackA[h - 1] : opcode == 0x20 ? StackF(h - 1) : StackD(h - 1));
                _il.Emit(OpCodes.Call, !isFloat ? VectorMethods.Value[opcode] : GetMethod(typeof(SimdOps), opcode == 0x20 ? nameof(SimdOps.WithSingle) : nameof(SimdOps.WithDouble)));
                StoreVector(h - 2);
                _kinds[h - 1] = ValueKind.Bits;
                return true;
            }
        }

        // The other instructions have vector operands only, except the count of a shift
        var method = VectorMethods.Value[opcode];
        var shape = FunctionCompiler.GetSimdShapeCode((uint)opcode);
        var pops = shape switch { 1 or 4 => 1, 3 => 3, _ => 2 };
        var bottom = h - pops;
        if (shape == 5)
        {
            MaterializeRange(h - 1, h);
            _il.Emit(OpCodes.Ldloc, ToVector(bottom));
            _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
            _il.Emit(OpCodes.Conv_I4);
        }
        else
        {
            for (var i = bottom; i < h; i++)
            {
                _il.Emit(OpCodes.Ldloc, ToVector(i));
            }
        }

        _il.Emit(OpCodes.Call, method);
        SetBits(bottom, h);
        if (shape == 4)
        {
            _il.Emit(OpCodes.Stloc, _stackA[bottom]);
        }
        else
        {
            StoreVector(bottom);
        }

        return true;
    }

    /// <summary>A select of floating-point values or of vectors: it copies their locals, not their bits.</summary>
    private void EmitTypedSelect(int h)
    {
        var kind = _kinds[h - 3] == ValueKind.Bits ? _kinds[h - 2] : _kinds[h - 3];
        Func<int, LocalBuilder> convert = kind switch
        {
            ValueKind.F64 => ToDouble,
            ValueKind.F32 => ToSingle,
            _ => ToVector,
        };
        var first = convert(h - 3);
        var second = convert(h - 2);
        var skip = _il.DefineLabel();
        MaterializeRange(h - 1, h);
        _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
        _il.Emit(OpCodes.Conv_I4);
        _il.Emit(OpCodes.Brtrue, skip);
        _il.Emit(OpCodes.Ldloc, second);
        _il.Emit(OpCodes.Stloc, first);
        _il.MarkLabel(skip);
        SetBits(h - 2, h);
    }

    /// <summary>Pushes a constant vector: a constant of the operations that the JIT removes is a field when the function has these operations (see <see cref="JitConstants"/>).</summary>
    private void EmitVectorConstant(long low, long high)
    {
        if (_hasVectorArithmetic && low == high && GetVectorConstantField(low) is { } field)
        {
            _il.Emit(OpCodes.Ldsfld, field);
            return;
        }

        _il.Emit(OpCodes.Ldc_I8, low);
        _il.Emit(OpCodes.Ldc_I8, high);
        _il.Emit(OpCodes.Call, BitsToVector);
    }

    private static FieldInfo? GetVectorConstantField(long lane) => (ulong)lane switch
    {
        0ul => VectorZeroField,
        0x8000_0000_8000_0000 => SingleNegativeZerosField,
        0x3F80_0000_3F80_0000 => SingleOnesField,
        0xBF80_0000_BF80_0000 => SingleNegativeOnesField,
        0x8000_0000_0000_0000 => DoubleNegativeZerosField,
        0x3FF0_0000_0000_0000 => DoubleOnesField,
        0xBFF0_0000_0000_0000 => DoubleNegativeOnesField,
        _ => null,
    };

    /// <summary>Whether an instruction is an addition, a subtraction, a multiplication or a division of floating-point vectors: the relaxed fused multiplications are included.</summary>
    private static bool IsVectorArithmetic(ushort op) => op - Op.SimdPrefix is (>= 0xE4 and <= 0xE7) or (>= 0xF0 and <= 0xF3) or (>= 0x105 and <= 0x108);

    private void EmitSplat(int pc, int opcode, int h)
    {
        // The splat of a constant is a constant vector: the JIT computes it too, but it must not see some of them
        if (pc > 0 && !_isTarget[pc] && _instrs[pc - 1] is { Op: Op.I32Const or Op.I64Const or Op.F32Const or Op.F64Const } constant)
        {
            var vector = Simd.Splat(opcode, constant.L0).AsInt64();
            EmitVectorConstant(vector.GetElement(0), vector.GetElement(1));
            StoreVector(h - 1);
            return;
        }

        if (opcode == 0x13 && _kinds[h - 1] == ValueKind.F32)
        {
            _il.Emit(OpCodes.Ldloc, StackF(h - 1));
            _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.SplatSingle)));
        }
        else if (opcode == 0x14 && _kinds[h - 1] == ValueKind.F64)
        {
            _il.Emit(OpCodes.Ldloc, StackD(h - 1));
            _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.SplatDouble)));
        }
        else
        {
            MaterializeRange(h - 1, h);
            _il.Emit(OpCodes.Ldloc, _stackA[h - 1]);
            _il.Emit(OpCodes.Call, VectorMethods.Value[opcode]);
        }

        StoreVector(h - 1);
    }

    /// <summary>
    /// A shuffle whose lanes are constants: the lanes 0 to 15 select the bytes of the first vector, and the lanes 16 to 31
    /// the bytes of the second one. The lookup instruction of ARM64 reads both vectors. On the other platforms, each
    /// vector gives its bytes and zeros (a lane out of the vector gives 0), and the JIT finds the best instruction for them.
    /// </summary>
    private void EmitShuffle(Vector128<byte> lanes, int h)
    {
        var second = Vector128.GreaterThan(lanes, Vector128.Create((byte)15));
        var firstLanes = (lanes | second).AsInt64();
        var secondLanes = ((lanes - Vector128.Create((byte)16)) | ~second).AsInt64();
        var usesFirst = second != Vector128<byte>.AllBitsSet;
        var usesSecond = second != Vector128<byte>.Zero;
        var a = ToVector(h - 2);
        var b = ToVector(h - 1);
        if (usesFirst && usesSecond && AdvSimd.Arm64.IsSupported)
        {
            _il.Emit(OpCodes.Ldloc, a);
            _il.Emit(OpCodes.Ldloc, b);
            EmitLanes(lanes.AsInt64());
            _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.LookupArm64)));
        }
        else
        {
            var swizzle = VectorMethods.Value[0x0E];
            if (usesFirst)
            {
                _il.Emit(OpCodes.Ldloc, a);
                EmitLanes(firstLanes);
                _il.Emit(OpCodes.Call, swizzle);
            }

            if (usesSecond)
            {
                _il.Emit(OpCodes.Ldloc, b);
                EmitLanes(secondLanes);
                _il.Emit(OpCodes.Call, swizzle);
            }

            if (usesFirst && usesSecond)
            {
                _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.V128Or)));
            }
        }

        _kinds[h - 1] = ValueKind.Bits;
        StoreVector(h - 2);

        void EmitLanes(Vector128<long> value)
        {
            _il.Emit(OpCodes.Ldc_I8, value.GetElement(0));
            _il.Emit(OpCodes.Ldc_I8, value.GetElement(1));
            _il.Emit(OpCodes.Call, BitsToVector);
        }
    }

    /// <summary>A load or a store of a vector instruction: the address of its first byte, then the method of <see cref="SimdMemory"/>.</summary>
    private void EmitVectorAccess(in Instr ins, int opcode, int size, int h)
    {
        var isStore = opcode is 0x0B or (>= 0x58 and <= 0x5B);
        var isLane = opcode is >= 0x54 and <= 0x5B;
        var hasVector = isStore || isLane;
        var addressSlot = hasVector ? h - 2 : h - 1;
        MaterializeRange(addressSlot, addressSlot + 1);
        var vector = hasVector ? ToVector(h - 1) : null;
        if (_inlineMemories.TryGetValue(ins.I0, out var memory))
        {
            EmitInlineAddress(in ins, _stackA[addressSlot], memory, size);
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
            _il.Emit(OpCodes.Ldloc, _stackA[addressSlot]);
            _il.Emit(OpCodes.Ldc_I8, ins.L0);
            EmitInt(size);
            _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.GetMemoryAddress)));
        }

        if (vector is not null)
        {
            _il.Emit(OpCodes.Ldloc, vector);
        }

        if (isLane)
        {
            EmitInt(ins.Flags);
        }

        _il.Emit(OpCodes.Call, VectorMethods.Value[opcode]);
        SetBits(addressSlot, h);
        if (!isStore)
        {
            StoreVector(addressSlot);
        }
    }
}
