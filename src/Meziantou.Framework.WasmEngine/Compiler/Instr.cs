using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// An instruction of the validated code that the interpreter runs. The branches have their target, the number of values
/// they keep and the height of the operand stack at the target (relative to the base of the operands of the frame).
/// </summary>
/// <remarks>
/// The code of a module is mostly an array of instructions per function, so an instruction has 16 bytes: the 64-bit
/// operand (a constant, or the offset of a memory access) takes the place of <see cref="I1"/> and <see cref="I2"/>, a
/// type is its index in the types of the module, and the high bits of a 128-bit operand are in the next instruction (see
/// <see cref="HighOperand"/>).
/// </remarks>
[StructLayout(LayoutKind.Explicit, Size = 16)]
internal struct Instr
{
    [FieldOffset(0)]
    public ushort Op;

    /// <summary>
    /// Whether a conditional branch moves the values it keeps, the options of a cast (see <see cref="CastFlags"/>), the
    /// lane of an access of a vector, or the memory of a fused load.
    /// </summary>
    [FieldOffset(2)]
    public ushort Flags;

    [FieldOffset(4)]
    public int I0;

    [FieldOffset(8)]
    public int I1;

    [FieldOffset(12)]
    public int I2;

    /// <summary>The 64-bit operand: an instruction that has one does not use <see cref="I1"/> and <see cref="I2"/>.</summary>
    [FieldOffset(8)]
    public long L0;

    /// <summary>Whether the instruction has a 128-bit operand (see <see cref="HighOperand"/>).</summary>
    public readonly bool HasVectorOperand => Op is WasmEngine.Op.SimdPrefix + 0x0C or WasmEngine.Op.SimdPrefix + 0x0D;

    /// <summary>
    /// The high bits of the 128-bit operand of <paramref name="instr"/> (<c>v128.const</c> and <c>i8x16.shuffle</c>), whose
    /// low bits are <see cref="L0"/>: the operand of the <c>nop</c> that always follows it in its array.
    /// </summary>
    public static long HighOperand(ref readonly Instr instr) => Unsafe.Add(ref Unsafe.AsRef(in instr), 1).L0;

    public override readonly string ToString() => OpNames.GetName(Op) + " " + Flags + " " + I0 + " " + I1 + " " + I2;
}

/// <summary>The <see cref="Instr.Flags"/> of <c>br_on_cast</c> and <c>br_on_cast_fail</c>.</summary>
internal static class CastFlags
{
    /// <summary>The branch moves the values it keeps.</summary>
    public const int NeedsCopy = 1;

    /// <summary>A null reference matches the type.</summary>
    public const int Nullable = 2;

    /// <summary>The position of the <see cref="WasmHeapKind"/> of the type.</summary>
    public const int HeapShift = 8;
}

/// <summary>The operands of the instructions of a function (see <see cref="CompiledCode.GetStack"/>).</summary>
/// <param name="Heights">The height of the operand stack before each instruction.</param>
/// <param name="Pops">The number of operands each instruction pops.</param>
internal sealed record StackInfo(int[] Heights, int[] Pops);

/// <summary>The target of an entry of a br_table.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct BranchTarget
{
    public int Pc;

    public int Arity;

    public int Height;
}

internal enum CatchKind : byte
{
    Catch,
    CatchRef,
    CatchAll,
    CatchAllRef,
}

/// <summary>A catch clause of a try_table: the values are given to the label.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct CatchClause
{
    public CatchKind Kind;

    public int Tag;

    public int Pc;

    public int Arity;

    public int Height;
}

/// <summary>The instructions of a try_table, and its catch clauses (the handlers are sorted by start).</summary>
internal sealed class HandlerInfo
{
    public int Start { get; set; }

    public int End { get; set; }

    public CatchClause[] Catches { get; set; } = [];
}

/// <summary>The compiled code of a function or of a constant expression.</summary>
/// <remarks>
/// The code of a function of a code cache is decoded when it is used the first time (<see cref="Code"/>,
/// <see cref="BranchTables"/> and <see cref="Handlers"/>), by any thread: each one of these properties is null until a
/// thread sees its decoded value. The other properties are always available.
/// </remarks>
internal sealed class CompiledCode
{
    private Instr[]? _interpreted;
    private StackInfo? _stack;
    private Instr[]? _code;
    private BranchTarget[]? _branchTables;
    private HandlerInfo[]? _handlers;

    public CompiledCode(Instr[] code, BranchTarget[] branchTables, HandlerInfo[] handlers)
    {
        _code = code;
        _branchTables = branchTables;
        _handlers = handlers;
    }

    /// <summary>Creates the code of a function that is decoded from a code cache when it is used.</summary>
    public CompiledCode(CachedCode cached)
    {
        Cached = cached;
    }

    /// <summary>The position of the code in the code cache of its module, or the default value when it does not come from a code cache.</summary>
    public CachedCode Cached { get; }

    public Instr[] Code => _code ?? Load()._code!;

    /// <summary>Whether the code is available, or is still to be decoded from the code cache.</summary>
    public bool IsDecoded => Volatile.Read(ref _code) is not null;

    /// <summary>
    /// The instructions that the interpreter runs: <see cref="Code"/> with fused operations (see <see cref="InstructionFuser"/>),
    /// at the same indexes. They are created when the interpreter runs the function the first time, so that the functions
    /// that are not interpreted do not have them.
    /// </summary>
    public Instr[] Interpreted
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _interpreted ?? CreateInterpreted();
    }

    /// <summary>
    /// The instructions of a function whose frame the interpreter returns to: the interpreter created them when it called the
    /// function (a field read, without the check of <see cref="Interpreted"/>).
    /// </summary>
    public Instr[] InterpretedOfCaller => _interpreted!;

    public BranchTarget[] BranchTables => _branchTables ?? Load()._branchTables!;

    public HandlerInfo[] Handlers => _handlers ?? Load()._handlers!;

    /// <summary>The types of the locals (the parameters first).</summary>
    public LocalTypes Locals { get; init; } = LocalTypes.Empty;

    /// <summary>The maximum height of the operand stack.</summary>
    public int MaxStackHeight { get; set; }

    public int ParameterCount { get; set; }

    public ValType[] Results { get; set; } = [];

    /// <summary>The type of the function that evaluates a constant expression, or null before its first evaluation (see <see cref="Machine.Evaluate"/>).</summary>
    public DefinedType? ConstantExpressionType { get; set; }

    /// <summary>The number of slots of a frame: the locals and the operands.</summary>
    public int FrameSize => Locals.Length + MaxStackHeight;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private CompiledCode Load()
    {
        // Two threads can decode the code at the same time: the results are the same
        Instr[] code;
        BranchTarget[] branchTables;
        HandlerInfo[] handlers;
        try
        {
            (code, branchTables, handlers) = CodeCache.Decode(Cached);
        }
        catch (CodeCacheFormatException ex)
        {
            // The hash of the cache was checked: only a cache written on purpose is malformed
            throw new InvalidOperationException("The code cache of the module is malformed", ex);
        }

        Volatile.Write(ref _branchTables, branchTables);
        Volatile.Write(ref _handlers, handlers);
        Volatile.Write(ref _code, code);
        return this;
    }

    /// <summary>An estimate of the memory of the code, in bytes, without what is created when the function runs.</summary>
    public long EstimateSize()
    {
        // The object, its arrays and their headers
        var size = 250 + Locals.EstimateSize() + ((long)Code.Length * Unsafe.SizeOf<Instr>()) + ((long)BranchTables.Length * Unsafe.SizeOf<BranchTarget>());
        foreach (var handler in Handlers)
        {
            size += 64 + ((long)handler.Catches.Length * Unsafe.SizeOf<CatchClause>());
        }

        return size;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Instr[] CreateInterpreted()
    {
        // Two threads can create them at the same time: the instructions are the same
        var interpreted = InstructionFuser.Fuse(Code);
        Volatile.Write(ref _interpreted, interpreted);
        return interpreted;
    }

    /// <summary>
    /// The operands of the instructions, which only the compiler to .NET code reads, or null when they cannot be computed
    /// (the function is interpreted). Few functions are compiled to .NET code: the operands are computed when they are
    /// needed, by the validation of the function in the binary of the module.
    /// </summary>
    public StackInfo? GetStack(ModuleInfo module)
    {
        // Two threads can compute them at the same time: the result is the same
        if (Volatile.Read(ref _stack) is { } stack)
            return stack;

        stack = ModuleDecoder.AnalyzeStack(module, this);
        Volatile.Write(ref _stack, stack);
        return stack;
    }

    /// <summary>The number of calls, used to decide when the function is compiled to .NET code.</summary>
    public int CallCount;

    /// <summary>The .NET code of the function (a <see cref="JitFunction"/>), or null.</summary>
    public JitFunction? Compiled;

    /// <summary>
    /// The typed entry of the .NET code (a <see cref="JitTyped0"/>, <see cref="JitTyped1"/>, ... delegate), once the code ran:
    /// the compiled functions of the module call it directly, with their arguments. Null when the function is not compiled,
    /// or when its type has references, vectors, more than one result or too many parameters.
    /// </summary>
    public Delegate? Typed;

    /// <summary>What the compiled functions of the module call, once a function that calls this one is compiled (see <see cref="JitCallee"/>).</summary>
    public JitCallee? Callee;

    /// <summary>The typed entry, until the .NET code of the function ran (the JIT of .NET compiled it without errors).</summary>
    public Delegate? PendingTyped;

    /// <summary>Whether the compilation to .NET code failed or is not possible: the function is interpreted.</summary>
    public bool CompilationFailed;

    /// <summary>0 before the compilation to .NET code, 1 once it started (a thread compiles it, the others interpret it).</summary>
    public int CompilationStarted;

    /// <summary>The number of backward branches of the interpreted calls: a call whose loops run many times continues in .NET code (OSR, see <see cref="Machine"/>).</summary>
    public int BackEdgeCount;

    /// <summary>The OSR method of the function (see <see cref="IlCompiler.CompileOsr"/>), or null.</summary>
    public JitOsrFunction? Osr;

    /// <summary>The instructions of the loops of <see cref="Osr"/>, in the order of their indexes.</summary>
    public int[] OsrLoops = [];

    /// <summary>0 before the compilation of the OSR method, 1 once it started or failed.</summary>
    public int OsrStarted;

    /// <summary>The index of the function in its module, or -1 for a constant expression.</summary>
    public int FunctionIndex { get; set; } = -1;

    /// <summary>The position of the body of the function (its locals) in the binary of the module (see <see cref="ModuleInfo.Bytes"/>).</summary>
    public int BodyStart { get; set; }

    /// <summary>The position of the end of the body of the function in the binary of the module.</summary>
    public int BodyEnd { get; set; }

    /// <summary>A name for the diagnostics (the index of the function), computed when it is used.</summary>
    public string Name => FunctionIndex < 0 ? "" : "func" + FunctionIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
