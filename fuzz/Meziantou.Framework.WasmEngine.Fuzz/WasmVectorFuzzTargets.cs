using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.WasmEngine.Fuzz;

/// <summary>
/// The vector instructions, and the numeric and atomic ones that use other types than their bits: the input selects the instructions of a valid function, which the interpreter and the compiled
/// code run with the same result, traps, memory and global. The mutations of a binary module rarely give a valid function
/// with several vector instructions, so this target writes the module.
/// </summary>
public static class WasmVectorFuzzTargets
{
    private static readonly WasmRuntime Runtime = new();

    private const byte I32 = 0x7F;
    private const byte F32 = 0x7D;
    private const byte F64 = 0x7C;
    private const byte V128 = 0x7B;

    // The locals of the function: two of each type, then the count of the loop and a vector for the NaNs
    private static readonly byte[] LocalTypes = [I32, I32, F32, F32, F64, F64, V128, V128];
    private const byte I64 = 0x7E;
    private const byte AnyRef = 0x6E;
    private const byte LoopLocal = 8;
    private const byte VectorLocal = 9;
    private const byte LongLocal = 10;

    // The instructions with floating-point operands: the code, the type and the number of the operands, and the type of the result
    private static readonly (byte[] Code, byte Operand, int Count, byte Result)[] FloatInstructions =
    [
        .. Enumerable.Range(0x8B, 7).Select(op => ((byte[])[(byte)op], F32, 1, F32)),
        .. Enumerable.Range(0x92, 7).Select(op => ((byte[])[(byte)op], F32, 2, F32)),
        .. Enumerable.Range(0x99, 7).Select(op => ((byte[])[(byte)op], F64, 1, F64)),
        .. Enumerable.Range(0xA0, 7).Select(op => ((byte[])[(byte)op], F64, 2, F64)),
        .. Enumerable.Range(0xA8, 4).Select(op => ((byte[])[(byte)op], op < 0xAA ? F32 : F64, 1, I32)),
        .. Enumerable.Range(0xAE, 4).Select(op => ((byte[])[(byte)op], op < 0xB0 ? F32 : F64, 1, I64)),
        .. Enumerable.Range(0, 8).Select(op => ((byte[])[0xFC, (byte)op], (op & 2) == 0 ? F32 : F64, 1, op < 4 ? I32 : I64)),
        ([0xB6], F64, 1, F32),
        ([0xBB], F32, 1, F64),
        ([0xB2], I32, 1, F32),
        ([0xB3], I32, 1, F32),
        ([0xB7], I32, 1, F64),
        ([0xB8], I32, 1, F64),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        // The instruction, then its operands: see Append
        for (var opcode = 0; opcode <= 0x113; opcode++)
        {
            yield return ("simd-" + opcode.ToString("x", System.Globalization.CultureInfo.InvariantCulture), [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 0, (byte)opcode, (byte)(opcode >> 8), 0, 1, 2, 3, 0, (byte)opcode, (byte)(opcode >> 8), 2, 0, 1, 0]);
        }

        for (var i = 0; i < FloatInstructions.Length; i++)
        {
            yield return ("float-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [1, 2, 0xC0, 0x7F, 0x90, 0xBF, 0xF0, 0x41, 0x20, 0xC0, 1, 2, 3, 4, 10, (byte)i, 0, 1, 0, 10, (byte)i, 1, 0, 1]);
        }

        for (var i = 0; i < 0x3F; i++)
        {
            yield return ("atomic-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [8, 0xF0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 12, 7, 0, 1, 0, 12, (byte)i, 0, 1, 1, 0, 0, 12, 0, 0, 0, 1]);
        }

        for (var i = 0; i < 24; i++)
        {
            yield return ("operands-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [1, 2, 0xC0, 0x7F, 0x90, 0xBF, 0xF0, 0x41, 0x20, 0xC0, 1, 2, 3, 4, 14, 23, .. Enumerable.Range(0, 40).Select(index => (byte)((index * ((2 * i) + 1)) + i))]);
        }

        for (var i = 0; i < 8; i++)
        {
            yield return ("bulk-memory-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [1, 2, 0xC0, 0x7F, 0x90, 0xBF, 0xF0, 0x41, 0x20, 0xC0, 1, 2, 3, 4, 0, 0x0B, 0, 0, 0, 15, (byte)i, 0, 1, (byte)(i * 9), 1, 15, (byte)(i + 1), 1, 0, (byte)(i * 5)]);
        }

        for (var kind = 1; kind < 14; kind++)
        {
            yield return ("mixed-" + kind.ToString(System.Globalization.CultureInfo.InvariantCulture), [0, 0, 0xC0, 0x7F, 1, 0, 0xA0, 0x7F, 0, 0, 0x80, 0x3F, 0, 0, 0, 0x80, (byte)kind, 0, 1, 1, 0, 0xE4, 0, 1, 2, (byte)kind, 1, 0, 0]);
        }
    }

    [FuzzTarget("wasm-vectors")]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void VectorsTarget(ReadOnlySpan<byte> data)
    {
        if (data.Length > 512)
            return;

        JitOps.ThrowOnInvalidProgram = true;
        var module = CreateModule(data);
        FuzzAssert.True(Runtime.Validate(module), "The generated module is not valid");
        WasmEngineFuzzTargets.CompareWithInterpreter(module);
    }

    private static byte[] CreateModule(ReadOnlySpan<byte> data)
    {
        var code = new List<byte>();

        // The locals start with the bytes of the input: numbers, and vectors of any bits
        for (var local = 0; local < LocalTypes.Length; local++)
        {
            switch (LocalTypes[local])
            {
                case I32:
                    code.Add(0x41);
                    AppendSigned(code, (sbyte)FuzzReader.ReadByte(ref data) * 257);
                    break;
                case F32:
                    code.AddRange([0x43, FuzzReader.ReadByte(ref data), 0, FuzzReader.ReadByte(ref data), 0x3F]);
                    break;
                case F64:
                    code.AddRange([0x44, 0, 0, 0, 0, FuzzReader.ReadByte(ref data), 0, FuzzReader.ReadByte(ref data), 0x40]);
                    break;
                default:
                    code.AddRange([0xFD, 0x0C]);
                    for (var i = 0; i < 16; i++)
                    {
                        code.Add(i < 4 || !data.IsEmpty ? FuzzReader.ReadByte(ref data) : (byte)(i * 17));
                    }

                    break;
            }

            code.AddRange([0x21, (byte)local]);
        }

        // The instructions run three times
        code.AddRange([0x41, 3, 0x21, LoopLocal, 0x03, 0x40]);
        while (!data.IsEmpty)
        {
            AppendStep(code, ref data);
        }

        code.AddRange([0x20, LoopLocal, 0x41, 1, 0x6B, 0x22, LoopLocal, 0x0D, 0, 0x0B]);

        // The result: a vector, and the numbers as lanes of a vector
        code.AddRange([0x20, 6, 0x20, 7, 0xFD, 0x51]);
        code.AddRange([0x20, 0, 0x20, 1, 0x20, 2, 0xBC, 0x20, 4, 0xBD]);
        code.Add(0x0B);
        return CreateModule(code);
    }

    /// <summary>Appends an instruction whose operands are locals (or a value of the stack), and whose result goes to a local.</summary>
    private static void AppendStep(List<byte> code, ref ReadOnlySpan<byte> data)
    {
        var kind = FuzzReader.ReadByte(ref data);
        switch (kind % 16)
        {
            default:
                AppendVectorInstruction(code, FuzzReader.ReadByte(ref data) | ((FuzzReader.ReadByte(ref data) & 1) << 8), ref data);
                break;

            case 1: // select
            {
                var type = FuzzReader.Pick<byte>([I32, F32, F64, V128], FuzzReader.ReadByte(ref data));
                AppendOperand(code, type, ref data);
                AppendOperand(code, type, ref data);
                AppendOperand(code, I32, ref data);
                code.Add(0x1B);
                AppendResult(code, type, ref data);
                break;
            }

            case 2: // a block with a result, and a conditional branch to its end
            {
                var type = FuzzReader.Pick<byte>([I32, F32, F64, V128], FuzzReader.ReadByte(ref data));
                code.AddRange([0x02, type]);
                AppendOperand(code, type, ref data);
                AppendOperand(code, I32, ref data);
                code.AddRange([0x0D, 0, 0x1A]);
                AppendOperand(code, type, ref data);
                code.Add(0x0B);
                AppendResult(code, type, ref data);
                break;
            }

            case 3: // a call of the function that swaps its vectors
                AppendOperand(code, V128, ref data);
                AppendOperand(code, V128, ref data);
                code.AddRange([0x10, 1]);
                AppendResult(code, V128, ref data);
                AppendResult(code, V128, ref data);
                break;

            case 4: // global.get and global.set
                code.AddRange([0x23, 0]);
                AppendOperand(code, V128, ref data);
                code.AddRange([0x24, 0]);
                AppendResult(code, V128, ref data);
                break;

            case 5: // a constant vector: the special ones are the operands that the JIT of .NET can remove from an operation
            {
                var lane = FuzzReader.Pick<uint>([0, 0x8000_0000, 0x3F80_0000, 0xBF80_0000, 0x7F80_0001, 0x7FC0_0000, uint.MaxValue, 0x0F0F_0F0F], FuzzReader.ReadByte(ref data));
                code.AddRange([0xFD, 0x0C]);
                for (var i = 0; i < 4; i++)
                {
                    code.AddRange(BitConverter.GetBytes(lane));
                }

                AppendResult(code, V128, ref data);
                break;
            }

            case 6: // a splat of a constant
                code.Add(0x41);
                AppendSigned(code, FuzzReader.Pick<int>([0, int.MinValue, 0x3F80_0000, unchecked((int)0xBF80_0000), 0x7F80_0001, -1], FuzzReader.ReadByte(ref data)));
                code.AddRange([0xFD, 0x11]);
                AppendResult(code, V128, ref data);
                break;

            case 7: // i32.add
                AppendOperand(code, I32, ref data);
                AppendOperand(code, I32, ref data);
                code.Add(0x6A);
                AppendResult(code, I32, ref data);
                break;

            case 8: // f32.min and f64.max: a NaN gives the canonical NaN
                AppendOperand(code, F32, ref data);
                AppendOperand(code, F32, ref data);
                code.Add(0x96);
                AppendCanonicalNumber(code, F32, 2);
                AppendOperand(code, F64, ref data);
                AppendOperand(code, F64, ref data);
                code.Add(0xA5);
                AppendCanonicalNumber(code, F64, 4);
                break;

            case 9: // the reads and the writes of a number of the memory
                AppendOperand(code, I32, ref data);
                code.AddRange([0x41, 0xFF, 0xFF, 3, 0x71]);
                AppendOperand(code, F64, ref data);
                code.AddRange([0x39, 0, 0]);
                break;

            case 10: // a floating-point instruction
            {
                var (operation, operand, count, result) = FuzzReader.Pick(FloatInstructions, FuzzReader.ReadByte(ref data));
                for (var i = 0; i < count; i++)
                {
                    AppendOperand(code, operand, ref data);
                }

                code.AddRange(operation);
                if (result is F32 or F64)
                {
                    AppendCanonicalNumber(code, result, GetLocal(result, FuzzReader.ReadByte(ref data)));
                }
                else
                {
                    if (result == I64)
                    {
                        // i64.xor with its high half
                        code.AddRange([0x22, LongLocal, 0x42, 32, 0x88, 0x20, LongLocal, 0x85, 0xA7]);
                    }

                    AppendResult(code, I32, ref data);
                }

                break;
            }

            case 11: // i64.add128, i64.sub128, i64.mul_wide_s and i64.mul_wide_u: the halves are lanes of a vector
            {
                var operation = (byte)(0x13 + (FuzzReader.ReadByte(ref data) & 3));
                for (var i = 0; i < (operation <= 0x14 ? 2 : 1); i++)
                {
                    var local = GetLocal(V128, FuzzReader.ReadByte(ref data));
                    code.AddRange([0x20, local, 0xFD, 0x1D, 0, 0x20, local, 0xFD, 0x1D, 1]);
                }

                code.AddRange([0xFC, operation, 0x21, LongLocal, 0xFD, 0x12, 0x20, LongLocal, 0xFD, 0x1E, 1]);
                AppendResult(code, V128, ref data);
                break;
            }

            case 12: // an atomic access: the values of the i64 instructions are extended
            {
                var operation = 0x10 + (FuzzReader.ReadByte(ref data) % 0x3F);
                var index = operation >= 0x1E ? (operation - 0x1E) % 7 : (operation - 0x10) % 7;
                var isLong = index is 1 or 4 or 5 or 6;
                AppendOperand(code, I32, ref data);
                code.AddRange([0x41, 0xF8, 0xFF, 3, 0x71]);
                for (var i = operation switch { < 0x17 => 0, < 0x48 => 1, _ => 2 }; i > 0; i--)
                {
                    AppendOperand(code, I32, ref data);
                    if (isLong)
                    {
                        code.Add(0xAC);
                    }
                }

                // The alignment is the size of the access; an offset that is not aligned traps
                code.AddRange([0xFE, (byte)operation, index switch { 0 or 6 => 2, 1 => 3, 2 or 4 => 0, _ => 1 }, (byte)(FuzzReader.ReadByte(ref data) & 0x18)]);
                if (operation is >= 0x17 and < 0x1E)
                    break;

                if (isLong)
                {
                    code.Add(0xA7);
                }

                AppendResult(code, I32, ref data);
                break;
            }

            case 13: // a call, or an indirect call, of the function that has parameters and results of all the types
                AppendOperand(code, I32, ref data);
                AppendOperand(code, F32, ref data);
                AppendOperand(code, F64, ref data);
                AppendOperand(code, V128, ref data);
                AppendOperand(code, I32, ref data);
                code.AddRange([0xFB, 0x1C]);
                code.AddRange([0x41, 2]);
                if ((FuzzReader.ReadByte(ref data) & 1) == 0)
                {
                    code.AddRange([0x10, 2]);
                }
                else
                {
                    code.AddRange([0x41, 0, 0x11, 2, 0]);
                }

                AppendResult(code, I32, ref data);

                // The reference is an i31ref
                code.AddRange([0xFB, 0x16, 0x6C, 0xFB, 0x1D]);
                AppendResult(code, I32, ref data);
                AppendResult(code, F64, ref data);
                AppendResult(code, V128, ref data);
                AppendResult(code, F32, ref data);
                break;

            case 14: // instructions that use the values of the stack in any order
                AppendStackInstructions(code, ref data);
                break;

            case 15: // memory.copy and memory.fill: the ranges are at the start of the memory, so that they overlap
            {
                var options = FuzzReader.ReadByte(ref data);
                AppendOperand(code, I32, ref data);
                code.AddRange([0x41, 0xFF, 0, 0x71]);
                AppendOperand(code, I32, ref data);
                code.AddRange([0x41, 0xFF, 0, 0x71]);
                if ((options & 1) == 0)
                {
                    code.Add(0x41);
                    AppendSigned(code, FuzzReader.ReadByte(ref data));
                }
                else
                {
                    // Most sizes are small, and the others are out of the bounds
                    AppendOperand(code, I32, ref data);
                    if ((options & 0x0C) != 0)
                    {
                        code.AddRange([0x41, 0xFF, 1, 0x71]);
                    }
                }

                code.AddRange((options & 2) == 0 ? [0xFC, 10, 0, 0] : [0xFC, 11, 0]);
                break;
            }
        }
    }

    /// <summary>Appends instructions whose operands are the values that the previous ones left on the stack: the locals, the constants and the results are read after other instructions, that write the locals too.</summary>
    private static void AppendStackInstructions(List<byte> code, ref ReadOnlySpan<byte> data)
    {
        var stack = new List<byte>();
        for (var count = FuzzReader.ReadByte(ref data) % 32; count > 0; count--)
        {
            var value = FuzzReader.ReadByte(ref data);
            var top = stack.Count > 0 ? stack[^1] : (byte)0;
            var hasTwo = stack.Count > 1 && stack[^2] == top;
            switch (value & 7)
            {
                case 0 or 1: // a local
                {
                    var type = FuzzReader.Pick<byte>([I32, I32, I64, F32, F64, V128], (byte)(value >> 3));
                    code.AddRange([0x20, type == I64 ? LongLocal : GetLocal(type, (byte)(value >> 7))]);
                    stack.Add(type);
                    break;
                }

                case 2: // a constant
                    switch ((value >> 3) & 3)
                    {
                        case 0:
                            code.Add(0x41);
                            AppendSigned(code, FuzzReader.Pick<int>([0, 1, -1, 31, int.MinValue, 0x7F80_0001, 0x7FC0_0000, 0xFFFF], (byte)(value >> 5)));
                            stack.Add(I32);
                            break;
                        case 1:
                            code.Add(0x42);
                            AppendSigned(code, FuzzReader.Pick<int>([0, 1, -1, 63, int.MinValue, 0x7F80_0001, 32, 0xFFFF], (byte)(value >> 5)));
                            stack.Add(I64);
                            break;
                        case 2:
                            code.Add(0x43);
                            code.AddRange(BitConverter.GetBytes(FuzzReader.Pick<uint>([0, 0x8000_0000, 0x3F80_0000, 0xBF80_0000, 0x7F80_0001, 0x7FC0_0001, 0xFF80_0001, 0x4B00_0000], (byte)(value >> 5))));
                            stack.Add(F32);
                            break;
                        default:
                            code.Add(0x44);
                            code.AddRange(BitConverter.GetBytes(FuzzReader.Pick<ulong>([0, 0x8000_0000_0000_0000, 0x3FF0_0000_0000_0000, 0xBFF0_0000_0000_0000, 0x7FF0_0000_0000_0001, 0x7FF8_0000_0000_0001, 0xFFF0_0000_0000_0001, 0x4330_0000_0000_0000], (byte)(value >> 5))));
                            stack.Add(F64);
                            break;
                    }

                    break;

                case 3 when top != 0: // local.set and local.tee
                    code.AddRange([(value & 8) != 0 ? (byte)0x22 : (byte)0x21, top == I64 ? LongLocal : GetLocal(top, (byte)(value >> 4))]);
                    if ((value & 8) == 0)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }

                    break;

                case 4 when hasTwo && top is I32 or I64:
                {
                    // The comparisons, then the arithmetic; most divisors are not 0
                    var operation = (value >> 3) % 25;
                    var isComparison = operation < 10;
                    if (!isComparison && operation is >= 13 and <= 16)
                    {
                        code.AddRange(top == I32 ? [0x41, 6, 0x72] : [0x42, 6, 0x84]);
                    }

                    code.Add((byte)((top, isComparison) switch { (I32, true) => 0x46, (I32, false) => 0x6A - 10, (_, true) => 0x51, _ => 0x7C - 10 } + operation));
                    stack.RemoveRange(stack.Count - 2, 2);
                    stack.Add(isComparison ? I32 : top);
                    break;
                }

                case 5 when top is not (0 or V128): // a unary instruction, or a conversion that keeps the bits
                {
                    var (operation, result) = top switch
                    {
                        I32 => FuzzReader.Pick<(byte, byte)>([(0x45, I32), (0x67, I32), (0x68, I32), (0x69, I32), (0xAC, I64), (0xAD, I64), (0xBE, F32), (0xC0, I32), (0xC1, I32)], (byte)(value >> 3)),
                        I64 => FuzzReader.Pick<(byte, byte)>([(0x50, I32), (0x79, I64), (0x7A, I64), (0x7B, I64), (0xA7, I32), (0xBF, F64), (0xC2, I64), (0xC3, I64), (0xC4, I64)], (byte)(value >> 3)),
                        F32 => FuzzReader.Pick<(byte, byte)>([(0xBC, I32), (0x8B, F32), (0x8C, F32)], (byte)(value >> 3)),
                        _ => FuzzReader.Pick<(byte, byte)>([(0xBD, I64), (0x99, F64), (0x9A, F64)], (byte)(value >> 3)),
                    };
                    code.Add(operation);
                    stack[^1] = result;
                    break;
                }

                case 6 when top == I32 && (value & 8) == 0: // a load
                {
                    var operation = (byte)(0x28 + ((value >> 4) % 14));
                    code.AddRange([0x41, 0xFF, 0xFF, 3, 0x71, operation, 0, (byte)(value & 1)]);
                    stack[^1] = operation switch { 0x28 or (>= 0x2C and <= 0x2F) => I32, 0x2A => F32, 0x2B => F64, _ => I64 };
                    break;
                }

                case 6 when top is not (0 or V128) && stack.Count > 1 && stack[^2] == I32: // a store
                    code.AddRange([top switch { I32 => FuzzReader.Pick<byte>([0x36, 0x3A, 0x3B], (byte)(value >> 4)), I64 => FuzzReader.Pick<byte>([0x37, 0x3C, 0x3D, 0x3E], (byte)(value >> 4)), F32 => 0x38, _ => 0x39 }, 0, 0]);
                    stack.RemoveRange(stack.Count - 2, 2);
                    break;

                case 7 when hasTwo: // a select
                    code.AddRange([0x20, (byte)(value >> 7), 0x1B]);
                    stack.RemoveAt(stack.Count - 1);
                    break;

                case 7 when top == I32: // a block that the condition leaves: the operands below are used after it
                    code.AddRange([0x04, 0x40]);
                    AppendSmallWrite();
                    code.Add(0x0B);
                    stack.RemoveAt(stack.Count - 1);
                    break;

                case 7:
                    AppendSmallWrite();
                    break;
            }

            void AppendSmallWrite() => code.AddRange([0x41, (byte)(value >> 3), 0x21, (byte)(value >> 7)]);
        }

        for (var i = stack.Count - 1; i >= 0; i--)
        {
            code.AddRange([0x21, stack[i] == I64 ? LongLocal : GetLocal(stack[i], (byte)i)]);
        }
    }

    private static void AppendVectorInstruction(List<byte> code, int opcode, ref ReadOnlySpan<byte> data)
    {
        opcode %= 0x114;
        var shape = FunctionCompiler.GetSimdShapeCode((uint)opcode);
        var isLoad = opcode is <= 0x0A or 0x5C or 0x5D;
        var isLoadLane = opcode is >= 0x54 and <= 0x57;
        var isStoreLane = opcode is >= 0x58 and <= 0x5B;
        var isExtract = opcode is 0x15 or 0x16 or 0x18 or 0x19 or 0x1B or 0x1F or 0x21;
        var isReplace = opcode is 0x17 or 0x1A or 0x1C or 0x20 or 0x22;
        var isSplat = opcode is 0x0F or 0x10 or 0x11 or 0x13 or 0x14;
        if (shape == 0 && !isLoad && !isLoadLane && !isStoreLane && !isExtract && !isReplace && !isSplat && opcode is not (0x0B or 0x0D))
            return;

        var scalar = opcode switch { 0x13 or 0x1F or 0x20 => F32, 0x14 or 0x21 or 0x22 => F64, _ => I32 };
        var isMemory = isLoad || isLoadLane || isStoreLane || opcode == 0x0B;
        if (isMemory)
        {
            // An address close to the end of the memory traps sometimes
            AppendOperand(code, I32, ref data);
            code.AddRange([0x41, 0xFF, 0xFF, 3, 0x71]);
        }

        if (!isLoad && !isSplat)
        {
            AppendOperand(code, V128, ref data);
        }

        if (shape is 2 or 3 || opcode == 0x0D)
        {
            AppendOperand(code, V128, ref data);
        }

        if (shape == 3)
        {
            AppendOperand(code, V128, ref data);
        }

        if (shape == 5)
        {
            AppendOperand(code, I32, ref data);
        }

        if (isReplace || isSplat)
        {
            AppendOperand(code, scalar, ref data);
        }

        code.Add(0xFD);
        AppendUnsigned(code, opcode);
        if (isMemory)
        {
            code.AddRange([0, (byte)(FuzzReader.ReadByte(ref data) & 0x7F)]);
        }

        if (opcode == 0x0D)
        {
            for (var i = 0; i < 16; i++)
            {
                code.Add((byte)(FuzzReader.ReadByte(ref data) % 32));
            }
        }

        if (isLoadLane || isStoreLane || isExtract || isReplace)
        {
            var lanes = opcode switch
            {
                0x15 or 0x16 or 0x17 or 0x54 or 0x58 => 16,
                0x18 or 0x19 or 0x1A or 0x55 or 0x59 => 8,
                0x1B or 0x1C or 0x1F or 0x20 or 0x56 or 0x5A => 4,
                _ => 2,
            };
            code.Add((byte)(FuzzReader.ReadByte(ref data) % lanes));
        }

        if (isStoreLane || opcode == 0x0B)
            return;

        if (isExtract)
        {
            AppendResult(code, scalar, ref data);
            return;
        }

        if (shape == 4)
        {
            AppendResult(code, I32, ref data);
            return;
        }

        // The payload of a NaN can depend on the order of the operands in the registers: the NaNs of the operations are canonical
        var isSingle = opcode is 0x5E or 0x67 or 0x68 or 0x69 or 0x6A or (>= 0xE3 and <= 0xE9) or 0x105 or 0x106 or 0x10D or 0x10E;
        var isDouble = opcode is 0x5F or 0x74 or 0x75 or 0x7A or 0x94 or (>= 0xEF and <= 0xF5) or 0x107 or 0x108 or 0x10F or 0x110;
        if (isSingle || isDouble)
        {
            // bitselect(value, NaN, value == value)
            code.AddRange([0x22, VectorLocal, 0xFD, 0x0C]);
            for (var i = 0; i < 16; i++)
            {
                code.Add((byte)(isSingle ? (i % 4) switch { 2 => 0xC0, 3 => 0x7F, _ => 0 } : (i % 8) switch { 6 => 0xF8, 7 => 0x7F, _ => 0 }));
            }

            code.AddRange([0x20, VectorLocal, 0x20, VectorLocal, 0xFD, isSingle ? (byte)0x41 : (byte)0x47, 0xFD, 0x52]);
        }

        AppendResult(code, V128, ref data);
    }

    /// <summary>Replaces a NaN at the top of the stack by the canonical NaN, and stores the number in a local.</summary>
    private static void AppendCanonicalNumber(List<byte> code, byte type, byte local)
    {
        code.AddRange([0x22, local]);
        code.AddRange(type == F32 ? [0x43, 0, 0, 0xC0, 0x7F] : [0x44, 0, 0, 0, 0, 0, 0, 0xF8, 0x7F]);
        code.AddRange([0x20, local, 0x20, local, type == F32 ? (byte)0x5B : (byte)0x61, 0x1B, 0x21, local]);
    }

    private static byte GetLocal(byte type, byte value) => (byte)(type switch { I32 => 0, F32 => 2, F64 => 4, _ => 6 } + (value & 1));

    private static void AppendOperand(List<byte> code, byte type, ref ReadOnlySpan<byte> data) => code.AddRange([0x20, GetLocal(type, FuzzReader.ReadByte(ref data))]);

    private static void AppendResult(List<byte> code, byte type, ref ReadOnlySpan<byte> data) => code.AddRange([0x21, GetLocal(type, FuzzReader.ReadByte(ref data))]);

    private static void AppendUnsigned(List<byte> code, int value)
    {
        while (value >= 0x80)
        {
            code.Add((byte)(value | 0x80));
            value >>>= 7;
        }

        code.Add((byte)value);
    }

    private static void AppendSigned(List<byte> code, int value)
    {
        while (value is < -64 or > 63)
        {
            code.Add((byte)(value | 0x80));
            value >>= 7;
        }

        code.Add((byte)(value & 0x7F));
    }

    private static byte[] CreateModule(List<byte> code)
    {
        var module = new List<byte> { 0, (byte)'a', (byte)'s', (byte)'m', 1, 0, 0, 0 };
        AppendSection(1, [3, 0x60, 0, 5, V128, I32, I32, I32, I64, 0x60, 2, V128, V128, 2, V128, V128, 0x60, 6, I32, F32, F64, V128, AnyRef, I32, 5, F32, V128, F64, AnyRef, I32]);
        AppendSection(3, [3, 0, 1, 2]);
        AppendSection(4, [1, 0x70, 0, 1]);
        AppendSection(5, [1, 0, 1]);
        AppendSection(6, [1, V128, 1, 0xFD, 0x0C, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 0x0B]);
        AppendSection(7, [3, 3, (byte)'r', (byte)'u', (byte)'n', 0, 0, 1, (byte)'m', 2, 0, 1, (byte)'g', 3, 0]);
        AppendSection(9, [1, 0, 0x41, 0, 0x0B, 1, 2]);

        // The local declarations: a group for each local
        List<byte> body = [(byte)(LocalTypes.Length + 3)];
        foreach (var type in LocalTypes)
        {
            body.AddRange([1, type]);
        }

        body.AddRange([1, I32, 1, V128, 1, I64]);
        body.AddRange(code);
        List<byte> functions = [3];
        AppendUnsigned(functions, body.Count);
        functions.AddRange(body);
        functions.AddRange([6, 0, 0x20, 1, 0x20, 0, 0x0B]);

        // The function calls itself while its last parameter is not 0, and returns its parameters
        List<byte> mixed =
        [
            0, 0x20, 5, 0x45, 0x04, 0x40, 0x20, 1, 0x20, 3, 0x20, 2, 0x20, 4, 0x20, 0, 0x0F, 0x0B,
            0x20, 0, 0x41, 1, 0x6A, 0x20, 1, 0x20, 2, 0x20, 3, 0x20, 4, 0x20, 5, 0x41, 1, 0x6B, 0x10, 2, 0x0B,
        ];
        AppendUnsigned(functions, mixed.Count);
        functions.AddRange(mixed);
        AppendSection(10, functions);
        return [.. module];

        void AppendSection(byte id, List<byte> content)
        {
            module.Add(id);
            AppendUnsigned(module, content.Count);
            module.AddRange(content);
        }
    }
}
