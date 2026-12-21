using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The values of the locals and of the operands. A local of the function is a local of the method of its type. The compiler
/// knows where each operand is: a <c>local.get</c> and a constant do not emit code, the instruction that uses the operand
/// reads the local or pushes the constant; the result of an instruction stays on the stack of the IL when the next one uses
/// it first; the other operands are in a local of the method of their type.
/// <para>
/// The branches and their targets, and the instructions that do not know the operands, use the bits of the operands
/// (<see cref="Slot.A"/>, <see cref="Slot.B"/>) and their references (<see cref="Slot.R"/>): the compiler writes them before.
/// </para>
/// <para>
/// The JIT of .NET does not optimize the methods that have too many references to locals (8000), basic blocks (2000) or
/// instructions: less IL makes the compilation faster, and it lets larger functions be optimized.
/// </para>
/// </summary>
internal sealed partial class IlCompiler
{
    /// <summary>The type of a value: the bits of a slot (an <c>i64</c>, or a value whose type is not known), or a value of .NET.</summary>
    private enum ValueKind : byte
    {
        /// <summary>The bits: <see cref="_stackA"/> and <see cref="_stackB"/>, and the reference (<see cref="_stackR"/>).</summary>
        Bits,

        /// <summary>An <see cref="int"/>.</summary>
        I32,

        /// <summary>A <see cref="double"/>.</summary>
        F64,

        /// <summary>A <see cref="float"/>.</summary>
        F32,

        /// <summary>A <see cref="Vector128{T}"/> of <see cref="byte"/>.</summary>
        V128,

        /// <summary>A reference (<see cref="_stackR"/>).</summary>
        Reference,
    }

    /// <summary>Where an operand is.</summary>
    private enum ValueLocation : byte
    {
        /// <summary>A local of the method for the slot of the operand and the type of its value.</summary>
        Slot,

        /// <summary>A local of the function, which was not written since the operand was pushed.</summary>
        Local,

        /// <summary>A constant.</summary>
        Constant,

        /// <summary>The top of the stack of the IL (one operand at most).</summary>
        IlStack,
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Operand
    {
        public ValueKind Kind;
        public ValueLocation Location;

        /// <summary>The index of the local of the function.</summary>
        public int Local;

        /// <summary>The bits of the constant (the low bits of a vector).</summary>
        public long Constant;
        public long ConstantHigh;
    }

    // The locals of the function, and the types of their values
    private LocalBuilder[] _locals = [];
    private ValueKind[] _localKinds = [];

    // The operands, and the locals of the method for each slot and type
    private Operand[] _operands = [];
    private LocalBuilder?[] _stackA = [];
    private LocalBuilder?[] _stackB = [];
    private LocalBuilder?[] _stackR = [];
    private LocalBuilder?[] _stackI = [];
    private LocalBuilder?[] _stackD = [];
    private LocalBuilder?[] _stackF = [];
    private LocalBuilder?[] _stackV = [];

    // The instruction being compiled, and the next one when it is already compiled (a local.set that receives the result)
    private int _currentPc;
    private int _skippedPc = -1;

    private static ValueKind GetKind(ValType type) => type.Code switch
    {
        ValueCode.I32 => ValueKind.I32,
        ValueCode.I64 => ValueKind.Bits,
        ValueCode.F32 => ValueKind.F32,
        ValueCode.F64 => ValueKind.F64,
        ValueCode.V128 => ValueKind.V128,
        _ => ValueKind.Reference,
    };

    private static Type GetLocalType(ValueKind kind) => kind switch
    {
        ValueKind.I32 => typeof(int),
        ValueKind.F64 => typeof(double),
        ValueKind.F32 => typeof(float),
        ValueKind.V128 => typeof(Vector128<byte>),
        ValueKind.Reference => typeof(object),
        _ => typeof(long),
    };

    private void DeclareValues()
    {
        _locals = new LocalBuilder[_code.Locals.Length];
        _localKinds = new ValueKind[_code.Locals.Length];
        for (var i = 0; i < _locals.Length; i++)
        {
            _localKinds[i] = GetKind(_code.Locals[i]);
            _locals[i] = _il.DeclareLocal(GetLocalType(_localKinds[i]));
        }

        var height = _code.MaxStackHeight;
        _operands = new Operand[height];
        _stackA = new LocalBuilder?[height];
        _stackB = new LocalBuilder?[height];
        _stackR = new LocalBuilder?[height];
        _stackI = new LocalBuilder?[height];
        _stackD = new LocalBuilder?[height];
        _stackF = new LocalBuilder?[height];
        _stackV = new LocalBuilder?[height];
    }

    private LocalBuilder StackA(int h) => _stackA[h] ??= _il.DeclareLocal(typeof(long));

    private LocalBuilder? StackB(int h) => _hasV128 ? _stackB[h] ??= _il.DeclareLocal(typeof(long)) : null;

    private LocalBuilder? StackR(int h) => _hasRefs ? _stackR[h] ??= _il.DeclareLocal(typeof(object)) : null;

    private LocalBuilder StackV(int h) => _stackV[h] ??= _il.DeclareLocal(typeof(Vector128<byte>));

    /// <summary>The local of the method for the values of a type of a slot.</summary>
    private LocalBuilder GetSlot(int h, ValueKind kind) => kind switch
    {
        ValueKind.I32 => _stackI[h] ??= _il.DeclareLocal(typeof(int)),
        ValueKind.F64 => _stackD[h] ??= _il.DeclareLocal(typeof(double)),
        ValueKind.F32 => _stackF[h] ??= _il.DeclareLocal(typeof(float)),
        ValueKind.V128 => StackV(h),
        ValueKind.Reference => StackR(h)!,
        _ => StackA(h),
    };

    /// <summary>The type of the value of an operand.</summary>
    private ValueKind GetOperandKind(int h) => _operands[h].Kind;

    private void SetOperand(int h, ValueKind kind) => _operands[h] = new Operand { Kind = kind };

    /// <summary>Marks the slots [<paramref name="from"/>, <paramref name="to"/>) as bits (the instruction writes them).</summary>
    private void SetBits(int from, int to)
    {
        for (var h = Math.Max(from, 0); h < to && h < _operands.Length; h++)
        {
            _operands[h] = default;
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Reads
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Pushes the value of an operand, as a value of <paramref name="kind"/>. An operand of the stack of the IL can be read
    /// once, before the instruction pushes other values.
    /// </summary>
    private void Load(int h, ValueKind kind)
    {
        ref var operand = ref _operands[h];
        switch (operand.Location)
        {
            case ValueLocation.Constant:
                EmitConstant(in operand, kind);
                return;

            case ValueLocation.IlStack:
                operand.Location = ValueLocation.Slot;
                break;

            case ValueLocation.Local:
                _il.Emit(OpCodes.Ldloc, _locals[operand.Local]);
                break;

            default:
                if (operand.Kind == ValueKind.Bits && kind is ValueKind.V128 or ValueKind.Reference)
                {
                    if (kind == ValueKind.V128)
                    {
                        EmitBitsToVector(StackA(h), StackB(h)!);
                    }
                    else
                    {
                        _il.Emit(OpCodes.Ldloc, StackR(h)!);
                    }

                    return;
                }

                _il.Emit(OpCodes.Ldloc, GetSlot(h, operand.Kind));
                break;
        }

        EmitConvert(operand.Kind, kind);
    }

    /// <summary>Converts the value of the stack of the IL: the bits do not change. An <c>i32</c> is sign-extended, and the bits of an <c>f32</c> are zero-extended (see <see cref="Numerics.Bits(float)"/>).</summary>
    private void EmitConvert(ValueKind from, ValueKind to)
    {
        if (from == to)
            return;

        switch (from, to)
        {
            case (ValueKind.I32, ValueKind.Bits):
                _il.Emit(OpCodes.Conv_I8);
                break;
            case (ValueKind.I32, ValueKind.F32):
                _il.Emit(OpCodes.Call, BitsToSingle);
                break;
            case (ValueKind.F32, ValueKind.I32):
                _il.Emit(OpCodes.Call, SingleToBits);
                break;
            case (ValueKind.F32, ValueKind.Bits):
                _il.Emit(OpCodes.Call, SingleToBits);
                _il.Emit(OpCodes.Conv_U8);
                break;
            case (ValueKind.F64, ValueKind.Bits):
                _il.Emit(OpCodes.Call, DoubleToBits);
                break;
            case (ValueKind.Bits, ValueKind.I32):
                _il.Emit(OpCodes.Conv_I4);
                break;
            case (ValueKind.Bits, ValueKind.F32):
                _il.Emit(OpCodes.Conv_I4);
                _il.Emit(OpCodes.Call, BitsToSingle);
                break;
            case (ValueKind.Bits, ValueKind.F64):
                _il.Emit(OpCodes.Call, BitsToDouble);
                break;
            default:
                throw new InvalidOperationException($"A value of the type {from} is not a value of the type {to}");
        }
    }

    /// <summary>
    /// Pushes a constant. The JIT of .NET keeps the floating-point constants as double values, which makes a signaling NaN
    /// quiet, also when it computes the result of <see cref="BitConverter.Int32BitsToSingle"/>: a constant whose bits are a
    /// signaling NaN goes through <see cref="JitOps.Opaque"/>, and the NaN constants are bits. The constants of the
    /// operations that the JIT removes are fields (see <see cref="JitConstants"/>).
    /// </summary>
    private void EmitConstant(in Operand operand, ValueKind kind)
    {
        var bits = operand.Constant;
        if (operand.Kind == ValueKind.V128)
        {
            EmitVectorConstant(bits, operand.ConstantHigh);
            return;
        }

        if (kind == ValueKind.F64 && !double.IsNaN(BitConverter.Int64BitsToDouble(bits)))
        {
            if (GetDoubleConstantField(bits) is { } field)
            {
                _il.Emit(OpCodes.Ldsfld, field);
            }
            else
            {
                _il.Emit(OpCodes.Ldc_R8, BitConverter.Int64BitsToDouble(bits));
            }

            return;
        }

        if (kind == ValueKind.F32 && !float.IsNaN(BitConverter.Int32BitsToSingle((int)bits)))
        {
            if (GetSingleConstantField((uint)bits) is { } field)
            {
                _il.Emit(OpCodes.Ldsfld, field);
            }
            else
            {
                _il.Emit(OpCodes.Ldc_R4, BitConverter.Int32BitsToSingle((int)bits));
            }

            return;
        }

        var isSignaling = IsSignalingNaN(is32: operand.Kind is ValueKind.I32 or ValueKind.F32, bits);
        if (kind == ValueKind.I32 && !isSignaling)
        {
            EmitInt((int)bits);
            return;
        }

        _il.Emit(OpCodes.Ldc_I8, bits);
        if (isSignaling)
        {
            _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.Opaque)));
        }

        EmitConvert(ValueKind.Bits, kind);
    }

    private static bool IsSignalingNaN(bool is32, long bits)
    {
        if (is32)
        {
            var single = (uint)bits;
            return (single & 0x7FC0_0000) == 0x7F80_0000 && (single & 0x003F_FFFF) != 0;
        }

        return (bits & 0x7FF8_0000_0000_0000) == 0x7FF0_0000_0000_0000 && (bits & 0x0007_FFFF_FFFF_FFFF) != 0;
    }

    /// <summary>Writes the bits and the references of the operands of the slots [<paramref name="from"/>, <paramref name="to"/>).</summary>
    private void MaterializeRange(int from, int to)
    {
        // The operand of the stack of the IL first: the other ones do not read the stack
        for (var h = Math.Min(to, _operands.Length) - 1; h >= Math.Max(from, 0); h--)
        {
            Materialize(h);
        }
    }

    private void MaterializeAll(int height) => MaterializeRange(0, height);

    private void Materialize(int h)
    {
        ref var operand = ref _operands[h];
        if (operand is { Location: ValueLocation.Slot, Kind: ValueKind.Bits or ValueKind.Reference })
        {
            operand = default;
            return;
        }

        if (operand.Kind == ValueKind.V128)
        {
            if (operand.Location == ValueLocation.Constant)
            {
                _il.Emit(OpCodes.Ldc_I8, operand.Constant);
                _il.Emit(OpCodes.Stloc, StackA(h));
                _il.Emit(OpCodes.Ldc_I8, operand.ConstantHigh);
                _il.Emit(OpCodes.Stloc, StackB(h)!);
            }
            else
            {
                if (operand.Location == ValueLocation.IlStack)
                {
                    _il.Emit(OpCodes.Stloc, StackV(h));
                    operand.Location = ValueLocation.Slot;
                }

                Load(h, ValueKind.V128);
                _il.Emit(OpCodes.Call, VectorLowBits);
                _il.Emit(OpCodes.Stloc, StackA(h));
                Load(h, ValueKind.V128);
                _il.Emit(OpCodes.Call, VectorHighBits);
                _il.Emit(OpCodes.Stloc, StackB(h)!);
            }
        }
        else if (operand.Kind == ValueKind.Reference)
        {
            Load(h, ValueKind.Reference);
            _il.Emit(OpCodes.Stloc, StackR(h)!);
        }
        else
        {
            Load(h, ValueKind.Bits);
            _il.Emit(OpCodes.Stloc, StackA(h));
        }

        operand = default;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Writes
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Pops the result of the current instruction, a value of <paramref name="kind"/>, into the slot <paramref name="h"/>:
    /// the local of the next instruction when it is a <c>local.set</c> or a <c>local.tee</c>, the stack of the IL when the
    /// next instruction uses the value first, or a local of the slot.
    /// </summary>
    private void Store(int h, ValueKind kind)
    {
        var next = _currentPc + 1;
        if (next < _instrs.Length && _reachable[next] && !_isTarget[next] && _instrs[next].Op is Op.LocalSet or Op.LocalTee)
        {
            ref readonly var ins = ref _instrs[next];
            EmitConvert(kind, _localKinds[ins.I0]);
            EmitStoreLocal(h, ins.I0, isTee: ins.Op == Op.LocalTee);
            _skippedPc = next;
            return;
        }

        if (IsFirstOperandOfNextInstruction())
        {
            _operands[h] = new Operand { Kind = kind, Location = ValueLocation.IlStack };
            return;
        }

        _il.Emit(OpCodes.Stloc, GetSlot(h, kind));
        SetOperand(h, kind);
    }

    /// <summary>Pops a value of the type of a local of the function into the local: the value is the operand <paramref name="h"/>, which a <c>local.tee</c> keeps.</summary>
    private void EmitStoreLocal(int h, int local, bool isTee)
    {
        // The operands that are the previous value of the local
        for (var i = 0; i < h; i++)
        {
            ref var operand = ref _operands[i];
            if (operand.Location == ValueLocation.Local && operand.Local == local)
            {
                var kind = operand.Kind;
                _il.Emit(OpCodes.Ldloc, _locals[local]);
                _il.Emit(OpCodes.Stloc, GetSlot(i, kind));
                SetOperand(i, kind);
            }
        }

        _il.Emit(OpCodes.Stloc, _locals[local]);
        if (isTee)
        {
            SetLocalOperand(h, local);
        }
        else
        {
            SetOperand(h, ValueKind.Bits);
        }
    }

    private void SetLocalOperand(int h, int local) => _operands[h] = new Operand { Kind = _localKinds[local], Location = ValueLocation.Local, Local = local };

    /// <summary>
    /// Whether the result of the current instruction is the first value that the instruction that uses it reads: this
    /// instruction is the next one, or the one after a <c>local.get</c> or a constant, which do not emit code.
    /// </summary>
    private bool IsFirstOperandOfNextInstruction()
    {
        var pc = _currentPc + 1;
        if (!IsInSameBlock(pc))
            return false;

        ref readonly var ins = ref _instrs[pc];
        if (ins.Op is not (Op.LocalGet or Op.I32Const or Op.I64Const or Op.F32Const or Op.F64Const))
            return IsUnary(in ins) || IsCommutative(ins.Op);

        return IsInSameBlock(pc + 1) && IsBinary(in _instrs[pc + 1]);

        bool IsInSameBlock(int index) => index < _instrs.Length && _reachable[index] && !_isTarget[index];
    }

    /// <summary>Whether an instruction pops one operand, and pushes its value first.</summary>
    private bool IsUnary(in Instr ins) => ins.Op switch
    {
        Op.I32Eqz or Op.I64Eqz or Op.I32Clz or Op.I32Ctz or Op.I32Popcnt or Op.I64Clz or Op.I64Ctz or Op.I64Popcnt => true,
        Op.I32WrapI64 or Op.I64ExtendI32S or Op.I64ExtendI32U or Op.I32Extend8S or Op.I32Extend16S or Op.I64Extend8S or Op.I64Extend16S or Op.I64Extend32S => true,
        Op.I32ReinterpretF32 or Op.I64ReinterpretF64 or Op.F32ReinterpretI32 or Op.F64ReinterpretI64 => true,
        Op.F64Sqrt or Op.F64Ceil or Op.F64Floor or Op.F64Trunc or Op.F64Nearest or Op.F64Abs or Op.F64Neg => true,
        Op.F32Sqrt or Op.F32Ceil or Op.F32Floor or Op.F32Trunc or Op.F32Nearest or Op.F32Abs or Op.F32Neg => true,
        Op.I32TruncF32S or Op.I32TruncF32U or Op.I32TruncF64S or Op.I32TruncF64U or Op.I64TruncF32S or Op.I64TruncF32U or Op.I64TruncF64S or Op.I64TruncF64U => true,
        Op.I32TruncSatF32S or Op.I32TruncSatF32U or Op.I32TruncSatF64S or Op.I32TruncSatF64U or Op.I64TruncSatF32S or Op.I64TruncSatF32U or Op.I64TruncSatF64S or Op.I64TruncSatF64U => true,
        Op.F64ConvertI32S or Op.F64ConvertI32U or Op.F64ConvertI64S or Op.F64ConvertI64U or Op.F32ConvertI32S or Op.F32ConvertI32U or Op.F32ConvertI64S or Op.F32ConvertI64U => true,
        Op.F64PromoteF32 or Op.F32DemoteF64 or Op.JumpIfZero or Op.BrIf => true,
        Op.Return or Op.End => _typed && _code.Results.Length == 1,
        _ => InlineAccesses.ContainsKey(ins.Op) && Loads.ContainsKey(ins.Op) && _inlineMemories.ContainsKey(ins.I0),
    };

    /// <summary>Whether an instruction pops two operands, and pushes the value of the first one first.</summary>
    private bool IsBinary(in Instr ins) => ins.Op switch
    {
        Op.I32Sub or Op.I32Shl or Op.I32ShrS or Op.I32ShrU or Op.I32Rotl or Op.I32Rotr or Op.I64Sub or Op.I64Shl or Op.I64ShrS or Op.I64ShrU or Op.I64Rotl or Op.I64Rotr => true,
        Op.I32DivS or Op.I32DivU or Op.I32RemS or Op.I32RemU or Op.I64DivS or Op.I64DivU or Op.I64RemS or Op.I64RemU => true,
        Op.I32LtS or Op.I32LtU or Op.I32GtS or Op.I32GtU or Op.I32LeS or Op.I32LeU or Op.I32GeS or Op.I32GeU => true,
        Op.I64LtS or Op.I64LtU or Op.I64GtS or Op.I64GtU or Op.I64LeS or Op.I64LeU or Op.I64GeS or Op.I64GeU => true,
        Op.F64Add or Op.F64Sub or Op.F64Mul or Op.F64Div or Op.F64Min or Op.F64Max or Op.F64Copysign or Op.F64Eq or Op.F64Ne or Op.F64Lt or Op.F64Gt or Op.F64Le or Op.F64Ge => true,
        Op.F32Add or Op.F32Sub or Op.F32Mul or Op.F32Div or Op.F32Min or Op.F32Max or Op.F32Copysign or Op.F32Eq or Op.F32Ne or Op.F32Lt or Op.F32Gt or Op.F32Le or Op.F32Ge => true,
        _ => IsCommutative(ins.Op) || (InlineAccesses.ContainsKey(ins.Op) && Stores.ContainsKey(ins.Op) && _inlineMemories.ContainsKey(ins.I0)),
    };

    /// <summary>Whether the order of the operands of an instruction does not matter (the floating-point instructions give the payload of one of their operands).</summary>
    private static bool IsCommutative(ushort op) => op is Op.I32Add or Op.I32Mul or Op.I32And or Op.I32Or or Op.I32Xor or Op.I32Eq or Op.I32Ne
        or Op.I64Add or Op.I64Mul or Op.I64And or Op.I64Or or Op.I64Xor or Op.I64Eq or Op.I64Ne;

    // ------------------------------------------------------------------------------------------------------------
    // The instructions that move values
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Emits the variables, the constants, the branches on a condition, the select and the calls, or returns false.</summary>
    private bool? TryEmitMove(int pc, int h)
    {
        ref readonly var ins = ref _instrs[pc];
        switch (ins.Op)
        {
            case Op.I32Const or Op.I64Const or Op.F32Const or Op.F64Const:
                _operands[h] = new Operand
                {
                    Kind = ins.Op switch { Op.I32Const => ValueKind.I32, Op.I64Const => ValueKind.Bits, Op.F32Const => ValueKind.F32, _ => ValueKind.F64 },
                    Location = ValueLocation.Constant,
                    Constant = ins.L0,
                };
                return true;

            case Op.LocalGet:
                SetLocalOperand(h, ins.I0);
                return true;

            case Op.LocalSet or Op.LocalTee:
                if (_operands[h - 1] is { Location: ValueLocation.Local } operand && operand.Local == ins.I0)
                {
                    // The value of the local
                    if (ins.Op == Op.LocalSet)
                    {
                        SetOperand(h - 1, ValueKind.Bits);
                    }

                    return true;
                }

                Load(h - 1, _localKinds[ins.I0]);
                EmitStoreLocal(h - 1, ins.I0, isTee: ins.Op == Op.LocalTee);
                return true;

            case Op.Drop:
                if (_operands[h - 1].Location == ValueLocation.IlStack)
                {
                    _il.Emit(OpCodes.Pop);
                }

                SetOperand(h - 1, ValueKind.Bits);
                return true;

            case Op.GlobalGet when _module.Globals[ins.I0].Type is { IsNumeric: true } type:
                _il.Emit(OpCodes.Ldloc, GetGlobal(ins.I0));
                _il.Emit(OpCodes.Ldflda, GlobalValue);
                _il.Emit(OpCodes.Ldfld, SlotA);
                EmitConvert(ValueKind.Bits, GetKind(type));
                Store(h, GetKind(type));
                return true;

            case Op.GlobalSet when _module.Globals[ins.I0].Type.IsNumeric && _operands[h - 1].Location != ValueLocation.IlStack:
                _il.Emit(OpCodes.Ldloc, GetGlobal(ins.I0));
                _il.Emit(OpCodes.Ldflda, GlobalValue);
                Load(h - 1, ValueKind.Bits);
                _il.Emit(OpCodes.Stfld, SlotA);
                SetOperand(h - 1, ValueKind.Bits);
                return true;

            case Op.Select:
                return TryEmitSelect(h) ? true : null;

            case Op.JumpIfZero:
                MaterializeAll(h - 1);
                Load(h - 1, ValueKind.I32);
                SetOperand(h - 1, ValueKind.Bits);
                if (ins.I0 > pc)
                {
                    _il.Emit(OpCodes.Brfalse, _labels[ins.I0]);
                }
                else
                {
                    var skip = _il.DefineLabel();
                    _il.Emit(OpCodes.Brtrue, skip);
                    EmitBranch(pc, ins.I0, 0, 0, 0);
                    _il.MarkLabel(skip);
                }

                return true;

            case Op.BrIf:
                MaterializeAll(h - 1);
                Load(h - 1, ValueKind.I32);
                SetOperand(h - 1, ValueKind.Bits);
                if (ins.Flags == 0 && ins.I0 > pc)
                {
                    _il.Emit(OpCodes.Brtrue, _labels[ins.I0]);
                }
                else
                {
                    var skip = _il.DefineLabel();
                    _il.Emit(OpCodes.Brfalse, skip);
                    EmitBranch(pc, ins.I0, h - 1 - ins.I1, ins.I2, ins.Flags != 0 ? ins.I1 : 0);
                    _il.MarkLabel(skip);
                }

                return true;

            case Op.Return or Op.End when _typed:
                if (_isInline)
                {
                    EmitInlineReturn(h - ins.I1);
                }
                else
                {
                    EmitTypedReturn(h - ins.I1);
                }

                return true;

            case Op.Call or Op.CallIndirect or Op.CallRef:
                if (_code.Handlers.Length > 0)
                {
                    // A handler of the function can read all the operands
                    MaterializeAll(h);
                }

                if (!EmitCall(pc, in ins, h))
                    return false;

                SetBits(h - _pops[pc], Math.Max(h, _heights[pc + 1]));
                return TakeCallInlined() || EmitReloadMemories();

            default:
                return null;
        }
    }

    /// <summary>A select of two values whose type is known, or returns false (the references and the unknown types use the bits).</summary>
    private bool TryEmitSelect(int h)
    {
        var kind = GetOperandKind(h - 3) != ValueKind.Bits ? GetOperandKind(h - 3) : GetOperandKind(h - 2);
        if (kind == ValueKind.Reference || (kind == ValueKind.Bits && (_hasRefs || _hasV128)))
            return false;

        var slot = GetSlot(h - 3, kind);
        if (_operands[h - 3].Location != ValueLocation.Slot || GetOperandKind(h - 3) != kind)
        {
            Load(h - 3, kind);
            _il.Emit(OpCodes.Stloc, slot);
            SetOperand(h - 3, kind);
        }

        var skip = _il.DefineLabel();
        Load(h - 1, ValueKind.I32);
        _il.Emit(OpCodes.Brtrue, skip);
        Load(h - 2, kind);
        _il.Emit(OpCodes.Stloc, slot);
        _il.MarkLabel(skip);
        SetBits(h - 2, h);
        return true;
    }
}
