using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The vectors: the values are <see cref="Vector128{T}"/> values, which the JIT of .NET keeps in the vector registers (see
/// <see cref="ValueKind"/>), and the instructions call the methods of <see cref="SimdOps"/> and <see cref="SimdMemory"/>,
/// which it inlines.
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

    private bool _hasVectorArithmetic;

    private void EmitBitsToVector(LocalBuilder low, LocalBuilder high)
    {
        _il.Emit(OpCodes.Ldloc, low);
        _il.Emit(OpCodes.Ldloc, high);
        _il.Emit(OpCodes.Call, BitsToVector);
    }

    private static bool IsVectorAccess(ushort op) => Op.IsSimd(op) && SimdMemory.GetAccessSize(op - Op.SimdPrefix) != 0;

    /// <summary>Emits an instruction with vectors, or returns false (the instruction reads and writes bits).</summary>
    private bool TryEmitVector(int pc, int h)
    {
        ref readonly var ins = ref _instrs[pc];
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
                _operands[h] = new Operand { Kind = ValueKind.V128, Location = ValueLocation.Constant, Constant = ins.L0, ConstantHigh = Instr.HighOperand(in ins) };
                return true;

            case 0x0D: // i8x16.shuffle
                EmitShuffle(Vector128.Create(ins.L0, Instr.HighOperand(in ins)).AsByte(), h);
                return true;

            case >= 0x0F and <= 0x14: // splat
                EmitSplat(opcode, h);
                return true;

            case 0x1F: // f32x4.extract_lane
                Load(h - 1, ValueKind.V128);
                EmitInt(ins.I1);
                _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.GetSingle)));
                Store(h - 1, ValueKind.F32);
                return true;

            case 0x21: // f64x2.extract_lane
                Load(h - 1, ValueKind.V128);
                EmitInt(ins.I1);
                _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.GetDouble)));
                Store(h - 1, ValueKind.F64);
                return true;

            case 0x15 or 0x16 or 0x18 or 0x19 or 0x1B or 0x1D: // extract_lane
                Load(h - 1, ValueKind.V128);
                EmitInt(ins.I1);
                _il.Emit(OpCodes.Call, VectorMethods.Value[opcode]);
                Store(h - 1, ValueKind.Bits);
                return true;

            case 0x17 or 0x1A or 0x1C or 0x1E or 0x20 or 0x22: // replace_lane
            {
                var kind = (opcode, GetOperandKind(h - 1)) switch
                {
                    (0x20, ValueKind.F32) => ValueKind.F32,
                    (0x22, ValueKind.F64) => ValueKind.F64,
                    _ => ValueKind.Bits,
                };
                Load(h - 2, ValueKind.V128);
                EmitInt(ins.I1);
                Load(h - 1, kind);
                _il.Emit(OpCodes.Call, kind switch
                {
                    ValueKind.F32 => GetMethod(typeof(SimdOps), nameof(SimdOps.WithSingle)),
                    ValueKind.F64 => GetMethod(typeof(SimdOps), nameof(SimdOps.WithDouble)),
                    _ => VectorMethods.Value[opcode],
                });
                SetBits(h - 2, h);
                Store(h - 2, ValueKind.V128);
                return true;
            }
        }

        // The other instructions have vector operands only, except the count of a shift
        var method = VectorMethods.Value[opcode];
        var shape = FunctionCompiler.GetSimdShapeCode((uint)opcode);
        var pops = shape switch { 1 or 4 => 1, 3 => 3, _ => 2 };
        var bottom = h - pops;
        for (var i = bottom; i < h; i++)
        {
            Load(i, shape == 5 && i == h - 1 ? ValueKind.I32 : ValueKind.V128);
        }

        _il.Emit(OpCodes.Call, method);
        SetBits(bottom, h);
        Store(bottom, shape == 4 ? ValueKind.Bits : ValueKind.V128);
        return true;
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

    private void EmitSplat(int opcode, int h)
    {
        // The splat of a constant is a constant vector: the JIT computes it too, but it must not see some of them
        if (_operands[h - 1] is { Location: ValueLocation.Constant } constant)
        {
            var vector = Simd.Splat(opcode, constant.Constant).AsInt64();
            _operands[h - 1] = new Operand { Kind = ValueKind.V128, Location = ValueLocation.Constant, Constant = vector.GetElement(0), ConstantHigh = vector.GetElement(1) };
            return;
        }

        var (kind, method) = (opcode, GetOperandKind(h - 1)) switch
        {
            (0x13, ValueKind.F32) => (ValueKind.F32, GetMethod(typeof(SimdOps), nameof(SimdOps.SplatSingle))),
            (0x14, ValueKind.F64) => (ValueKind.F64, GetMethod(typeof(SimdOps), nameof(SimdOps.SplatDouble))),
            _ => (ValueKind.Bits, VectorMethods.Value[opcode]),
        };
        Load(h - 1, kind);
        _il.Emit(OpCodes.Call, method);
        Store(h - 1, ValueKind.V128);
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
        if (usesFirst && usesSecond && AdvSimd.Arm64.IsSupported)
        {
            Load(h - 2, ValueKind.V128);
            Load(h - 1, ValueKind.V128);
            EmitLanes(lanes.AsInt64());
            _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.LookupArm64)));
        }
        else
        {
            var swizzle = VectorMethods.Value[0x0E];
            if (usesFirst)
            {
                Load(h - 2, ValueKind.V128);
                EmitLanes(firstLanes);
                _il.Emit(OpCodes.Call, swizzle);
            }

            if (usesSecond)
            {
                Load(h - 1, ValueKind.V128);
                EmitLanes(secondLanes);
                _il.Emit(OpCodes.Call, swizzle);
            }

            if (usesFirst && usesSecond)
            {
                _il.Emit(OpCodes.Call, GetMethod(typeof(SimdOps), nameof(SimdOps.V128Or)));
            }
        }

        SetBits(h - 2, h);
        Store(h - 2, ValueKind.V128);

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
        if (_inlineMemories.TryGetValue(ins.I0, out var memory))
        {
            EmitInlineAddress(in ins, addressSlot, memory, size);
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
            Load(addressSlot, ValueKind.Bits);
            _il.Emit(OpCodes.Ldc_I8, ins.L0);
            EmitInt(size);
            _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.GetMemoryAddress)));
        }

        if (hasVector)
        {
            Load(h - 1, ValueKind.V128);
        }

        if (isLane)
        {
            EmitInt(ins.Flags);
        }

        _il.Emit(OpCodes.Call, VectorMethods.Value[opcode]);
        SetBits(addressSlot, h);
        if (!isStore)
        {
            Store(addressSlot, ValueKind.V128);
        }
    }
}
