using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// Validates the code of a function or of a constant expression
/// (https://webassembly.github.io/spec/core/appendix/algorithm.html), and compiles it to the instructions of the
/// interpreter: the blocks disappear, the branches have their target, the number of values they keep and the height of
/// the operand stack at their label.
/// </summary>
internal sealed partial class FunctionCompiler
{
    // The maximum height of the operand stack: an instruction of 2 bytes can push 1,000 values
    private const int MaxOperandCount = 1_000_000;

    // The cancellation is checked each time the validation read this number of instructions
    private const int CancellationInterval = 4096;

    private readonly ModuleInfo _module;
    private readonly CancellationToken _cancellationToken;
    private readonly LocalTypes _locals;
    private readonly int _parameterCount;
    // The types of the first locals, that most instructions use (the other ones are searched in the runs of the locals)
    private readonly ValType[] _firstLocals;
    private readonly int _firstLocalCount;
    private readonly bool _isConstant;
    private readonly int _globalLimit;
    private readonly Buffers _buffers;
    // The operand stack: the types of the values (a list costs more in the validation of each instruction)
    private ValType[] _stack;
    private int _stackCount;
    private readonly List<Control> _controls;
    private int _controlCount;
    private readonly List<Instr> _code;
    private readonly List<BranchTarget> _branchTables;
    private readonly List<HandlerInfo> _handlers;
    // The locals that have no default value (non-nullable references) and that are set: _initializedLocals has their indexes
    private bool[] _localInitialized;
    private readonly List<int> _initializedLocals;
    private int _maxHeight;

    // The locals that hold the exceptions of the handlers of the legacy try instructions, after the locals of the function:
    // one per nesting level of the handlers
    private int _exceptionLocalDepth;
    private int _exceptionLocalCount;

    // Whether the list of the handlers has the ones of legacy try instructions without handler, whose start is -1
    private bool _hasRemovedHandlers;
    private int _branchTableCount;

    // The height of the operand stack before each instruction, and the number of operands it pops (the compiler to
    // .NET code maps the operands to locals): recorded by AnalyzeStack only
    private readonly bool _recordStack;
    private readonly List<int> _heights;
    private readonly List<int> _pops;
    private int _instructionHeight;
    private int _minimumHeight;

    private FunctionCompiler(ModuleInfo module, LocalTypes locals, bool isConstant, int globalLimit, CancellationToken cancellationToken, bool recordStack = false)
    {
        _module = module;
        _cancellationToken = cancellationToken;
        _locals = locals;
        _parameterCount = locals.Parameters.Length;
        _isConstant = isConstant;
        _globalLimit = globalLimit;
        _recordStack = recordStack;
        _buffers = Buffers.Rent();
        _stack = _buffers.Stack;
        _controls = _buffers.Controls;
        _code = _buffers.Code;
        _branchTables = _buffers.BranchTables;
        _handlers = _buffers.Handlers;
        _initializedLocals = _buffers.InitializedLocals;
        _heights = _buffers.Heights;
        _pops = _buffers.Pops;
        _localInitialized = _buffers.LocalInitialized;
        _firstLocals = _buffers.FirstLocals;
        _firstLocalCount = Math.Min(locals.Length, _firstLocals.Length);
        locals.CopyTo(_firstLocals.AsSpan(0, _firstLocalCount));
    }

    private enum ControlKind : byte
    {
        Function,
        Block,
        Loop,
        If,
        Else,
        TryTable,

        /// <summary>The body of a legacy <c>try</c>.</summary>
        Try,

        /// <summary>A <c>catch</c> handler of a legacy <c>try</c>.</summary>
        Catch,

        /// <summary>The <c>catch_all</c> handler of a legacy <c>try</c> (the last one).</summary>
        CatchAll,
    }

    private enum FixupKind : byte
    {
        Instruction,
        TableEntry,
        Catch,
    }

    private readonly record struct Fixup(FixupKind Kind, int Index, HandlerInfo? Handler = null);

    /// <summary>A block of the code: the compilers of a thread reuse the objects (see <see cref="PushControl"/>).</summary>
    private sealed class Control
    {
        public ControlKind Kind { get; set; }

        public ValType[] Parameters { get; set; } = [];

        public ValType[] Results { get; set; } = [];

        public int Height { get; set; }

        public bool Unreachable { get; set; }

        /// <summary>The target of the branches to a loop.</summary>
        public int StartPc { get; set; }

        /// <summary>The branches to the end of the block, patched at its end.</summary>
        public List<Fixup> Fixups { get; private set; } = [];

        /// <summary>The conditional jump of an if, patched at its else or at its end, or -1.</summary>
        public int ElseFixup { get; set; } = -1;

        public int InitHeight { get; set; }

        public HandlerInfo? Handler { get; set; }

        /// <summary>The clauses of a legacy <c>try</c>, which <see cref="Handler"/> has at its end.</summary>
        public List<CatchClause>? Catches { get; set; }

        /// <summary>The number of the last <c>br_table</c> that targets the label (see <see cref="CompileBranchTable"/>).</summary>
        public int LastBranchTable { get; set; }

        /// <summary>The local that holds the exception of the handlers of a legacy <c>try</c> (for <c>rethrow</c>), or -1.</summary>
        public int ExceptionLocal { get; set; } = -1;

        /// <summary>The handlers of the legacy <c>try</c> ... <c>delegate</c> that target this label, whose exceptions are thrown again in its code.</summary>
        public List<HandlerInfo>? Delegates { get; set; }

        public ValType[] LabelTypes => Kind == ControlKind.Loop ? Parameters : Results;

        /// <summary>Clears the state of the previous block of the object, so that it does not keep its values alive.</summary>
        public void Reset()
        {
            Parameters = [];
            Results = [];
            Handler = null;
            Catches = null;
            Delegates = null;

            // The list of a block with many branches is not kept (a br_table adds an entry per label)
            if (Fixups.Capacity > Buffers.MaxRetainedCapacity)
            {
                Fixups = [];
            }
            else
            {
                Fixups.Clear();
            }
        }
    }

    public static CompiledCode CompileFunction(ModuleInfo module, ref WasmReader reader, DefinedType type, LocalTypes locals, CancellationToken cancellationToken)
    {
        var compiler = new FunctionCompiler(module, locals, isConstant: false, module.Globals.Count, cancellationToken);
        try
        {
            compiler.PushControl(ControlKind.Function, [], type.Results);
            compiler.Compile(ref reader);
            return compiler.CreateCode(type.Results);
        }
        finally
        {
            compiler.ReturnBuffers();
        }
    }

    /// <summary>
    /// Compiles a function of the module again, to get the operands of its instructions (see <see cref="CompiledCode.GetStack"/>).
    /// </summary>
    /// <param name="module">The module of the function.</param>
    /// <param name="reader">The reader of the body of the function, at its first instruction.</param>
    /// <param name="type">The type of the function.</param>
    /// <param name="locals">The types of the locals (the parameters first).</param>
    /// <param name="code">The code of the function.</param>
    /// <returns>The operands of the instructions of <paramref name="code"/>, or null when the body does not give the same instructions (the binary of the module or its code cache changed).</returns>
    public static StackInfo? AnalyzeStack(ModuleInfo module, ref WasmReader reader, DefinedType type, LocalTypes locals, CompiledCode code)
    {
        var compiler = new FunctionCompiler(module, locals, isConstant: false, module.Globals.Count, CancellationToken.None, recordStack: true);
        try
        {
            compiler.PushControl(ControlKind.Function, [], type.Results);
            compiler.Compile(ref reader);
            var instructions = CollectionsMarshal.AsSpan(compiler._code);
            if (!MemoryMarshal.AsBytes(instructions).SequenceEqual(MemoryMarshal.AsBytes(code.Code.AsSpan())))
                return null;

            return new StackInfo([.. compiler._heights], [.. compiler._pops]);
        }
        finally
        {
            compiler.ReturnBuffers();
        }
    }

    /// <summary>Compiles a constant expression (https://webassembly.github.io/spec/core/valid/instructions.html#constant-expressions) whose type is <paramref name="type"/>.</summary>
    /// <param name="module">The module of the expression.</param>
    /// <param name="reader">The reader of the expression, at its first instruction.</param>
    /// <param name="type">The type of the value of the expression.</param>
    /// <param name="globalLimit">The number of globals the expression can read (the previous globals).</param>
    /// <param name="cancellationToken">The token that cancels the compilation.</param>
    public static CompiledCode CompileConstant(ModuleInfo module, ref WasmReader reader, ValType type, int globalLimit, CancellationToken cancellationToken)
    {
        var compiler = new FunctionCompiler(module, LocalTypes.Empty, isConstant: true, globalLimit, cancellationToken);
        try
        {
            compiler.PushControl(ControlKind.Function, [], [type]);
            compiler.Compile(ref reader);
            return compiler.CreateCode([type]);
        }
        finally
        {
            compiler.ReturnBuffers();
        }
    }

    /// <summary>Gives the lists of the compiler to the next compiler of the thread.</summary>
    private void ReturnBuffers()
    {
        // The values that remain on the stack (the code is not valid) do not keep the types of the module alive
        Array.Clear(_stack, 0, _stackCount);
        _stackCount = 0;
        Array.Clear(_firstLocals, 0, _firstLocalCount);
        ResetLocals(0);
        _buffers.Return();
    }

    private CompiledCode CreateCode(ValType[] results)
    {
        if (_hasRemovedHandlers)
        {
            _handlers.RemoveAll(handler => handler.Start < 0);
        }

        return new([.. _code], [.. _branchTables], [.. _handlers])
        {
            Locals = _locals.Append(ValType.ExnRef, _exceptionLocalCount),
            MaxStackHeight = _maxHeight,
            ParameterCount = _parameterCount,
            Results = results,
        };
    }

    private static WasmDecodeException Error(string message) => new(message);

    /// <summary>
    /// The lists of a compiler, which the next compiler of the thread reuses: the growth of the lists of each function is
    /// most of the memory that the compilation of a module allocates otherwise.
    /// </summary>
    private sealed class Buffers
    {
        // The lists of a larger function are not kept, so that a thread does not keep the memory of its largest function (each
        // list grows on its own: a br_table adds a branch target per label for one instruction)
        public const int MaxRetainedCapacity = 16 * 1024;

        [ThreadStatic]
        private static Buffers? s_cached;

        /// <summary>The operand stack, whose slots above the height of the stack are empty.</summary>
        public ValType[] Stack { get; set; } = new ValType[64];

        /// <summary>The types of the first locals of the function.</summary>
        public ValType[] FirstLocals { get; } = new ValType[256];

        /// <summary>Whether each local without a default value is set: all false between two functions.</summary>
        public bool[] LocalInitialized { get; set; } = [];

        /// <summary>The blocks of the function, then the objects of the blocks that ended, which the next blocks reuse.</summary>
        public List<Control> Controls { get; } = [];

        public List<Instr> Code { get; } = [];

        public List<BranchTarget> BranchTables { get; } = [];

        public List<HandlerInfo> Handlers { get; } = [];

        public List<int> InitializedLocals { get; } = [];

        public List<int> Heights { get; } = [];

        public List<int> Pops { get; } = [];

        public static Buffers Rent()
        {
            var buffers = s_cached;
            if (buffers is null)
                return new Buffers();

            s_cached = null;
            return buffers;
        }

        public void Return()
        {
            if (Stack.Length > MaxRetainedCapacity
                || Controls.Capacity > MaxRetainedCapacity
                || Code.Capacity > MaxRetainedCapacity
                || BranchTables.Capacity > MaxRetainedCapacity
                || Handlers.Capacity > MaxRetainedCapacity
                || InitializedLocals.Capacity > MaxRetainedCapacity
                || Heights.Capacity > MaxRetainedCapacity
                || Pops.Capacity > MaxRetainedCapacity)
            {
                return;
            }

            foreach (var control in Controls)
            {
                control.Reset();
            }

            Code.Clear();
            BranchTables.Clear();
            Handlers.Clear();
            InitializedLocals.Clear();
            Heights.Clear();
            Pops.Clear();
            s_cached = this;
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // The operand and control stacks
    // ------------------------------------------------------------------------------------------------------------

    private int Height => _stackCount;

    private Control CurrentControl => _controls[_controlCount - 1];

    private void Push(ValType type)
    {
        var count = _stackCount;
        var stack = _stack;
        if ((uint)count >= (uint)stack.Length)
        {
            stack = GrowStack();
        }

        stack[count] = type;
        count++;
        _stackCount = count;
        if (count > _maxHeight)
        {
            _maxHeight = count;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private ValType[] GrowStack()
    {
        if (_stack.Length >= MaxOperandCount)
            throw Error("too many operands on the stack");

        Array.Resize(ref _stack, _stack.Length * 2);
        _buffers.Stack = _stack;
        return _stack;
    }

    private void Push(ValType[] types)
    {
        foreach (var type in types)
        {
            Push(type);
        }
    }

    private ValType Pop()
    {
        var control = CurrentControl;
        var count = _stackCount;
        if (count == control.Height)
        {
            if (control.Unreachable)
                return ValType.Bottom;

            throw Error("type mismatch: operand stack underflow");
        }

        count--;
        _stackCount = count;
        ref var slot = ref _stack[count];
        var result = slot;
        if (result.Defined is not null)
        {
            // The slots above the stack do not keep the types of the module alive (the buffers of the thread are reused)
            slot = default;
        }

        if (count < _minimumHeight)
        {
            _minimumHeight = count;
        }

        return result;
    }

    private ValType Pop(ValType expected)
    {
        var actual = Pop();
        if (!TypeRelations.IsSubtype(actual, expected))
            throw Error("type mismatch: expected " + expected + ", got " + actual);

        return actual;
    }

    private void Pop(ValType[] expected)
    {
        for (var i = expected.Length - 1; i >= 0; i--)
        {
            Pop(expected[i]);
        }
    }

    /// <summary>Pops a reference: a reference to the bottom heap type in unreachable code.</summary>
    private ValType PopRef()
    {
        var actual = Pop();
        if (actual.Code == ValueCode.Bottom)
            return ValType.BottomRef;

        if (actual.Code != ValueCode.BottomRef && !actual.IsRef)
            throw Error("type mismatch: expected a reference, got " + actual);

        return actual;
    }

    private Control PushControl(ControlKind kind, ValType[] parameters, ValType[] results, HandlerInfo? handler = null)
    {
        // The object of a block that ended at this depth is reused: the code of an ended block does not use it after the block
        // that ends it (see CompileEnd)
        Control control;
        if (_controlCount < _controls.Count)
        {
            control = _controls[_controlCount];
            control.Reset();
        }
        else
        {
            control = new Control();
            _controls.Add(control);
        }

        _controlCount++;
        control.Kind = kind;
        control.Parameters = parameters;
        control.Results = results;
        control.Height = _stackCount;
        control.Unreachable = false;
        control.StartPc = _code.Count;
        control.ElseFixup = -1;
        control.InitHeight = _initializedLocals.Count;
        control.Handler = handler;
        control.ExceptionLocal = -1;
        control.LastBranchTable = 0;
        Push(parameters);
        return control;
    }

    private Control PopControl()
    {
        var control = CurrentControl;
        Pop(control.Results);
        if (_stackCount != control.Height)
            throw Error("type mismatch: values remaining on the stack at the end of the block");

        _controlCount--;
        ResetLocals(control.InitHeight);
        return control;
    }

    private void SetUnreachable()
    {
        var control = CurrentControl;
        Array.Clear(_stack, control.Height, _stackCount - control.Height);
        _stackCount = control.Height;
        control.Unreachable = true;
    }

    private void ResetLocals(int initHeight)
    {
        for (var i = _initializedLocals.Count - 1; i >= initHeight; i--)
        {
            _localInitialized[_initializedLocals[i]] = false;
            _initializedLocals.RemoveAt(i);
        }
    }

    private Control GetLabel(uint depth)
    {
        if (depth >= (uint)_controlCount)
            throw Error("unknown label " + depth);

        return _controls[_controlCount - 1 - (int)depth];
    }

    // ------------------------------------------------------------------------------------------------------------
    // Emission
    // ------------------------------------------------------------------------------------------------------------

    private int Emit(ushort op, int i0 = 0, int i1 = 0, int i2 = 0, int flags = 0) => Emit(new Instr { Op = op, Flags = (ushort)flags, I0 = i0, I1 = i1, I2 = i2 });

    /// <summary>Emits an instruction with a 64-bit operand: a constant, or the offset of a memory access.</summary>
    private void EmitWide(ushort op, long value, int i0 = 0, int flags = 0) => Emit(new Instr { Op = op, Flags = (ushort)flags, I0 = i0, L0 = value });

    /// <summary>
    /// Emits an instruction with a 128-bit operand: its high bits are the operand of the <c>nop</c> that follows the
    /// instruction (see <see cref="Instr.HighOperand"/>).
    /// </summary>
    private void EmitVector(ushort op, long low, long high)
    {
        EmitWide(op, low);
        _instructionHeight = Height;
        _minimumHeight = Height;
        EmitWide(Op.Nop, high);
    }

    private int Emit(in Instr instr)
    {
        _code.Add(instr);
        if (_recordStack)
        {
            _heights.Add(_instructionHeight);
            _pops.Add(_instructionHeight - _minimumHeight);
        }

        return _code.Count - 1;
    }

    /// <summary>Records the branch of an instruction to a label: a loop has its target, a block is patched at its end.</summary>
    private void SetBranchTarget(int instruction, Control label)
    {
        if (label.Kind == ControlKind.Loop)
        {
            var instr = _code[instruction];
            instr.I0 = label.StartPc;
            _code[instruction] = instr;
        }
        else
        {
            label.Fixups.Add(new Fixup(FixupKind.Instruction, instruction));
        }
    }

    private void Patch(Control control, int target)
    {
        foreach (var fixup in control.Fixups)
        {
            switch (fixup.Kind)
            {
                case FixupKind.Instruction:
                    var instr = _code[fixup.Index];
                    instr.I0 = target;
                    _code[fixup.Index] = instr;
                    break;
                case FixupKind.TableEntry:
                    var entry = _branchTables[fixup.Index];
                    entry.Pc = target;
                    _branchTables[fixup.Index] = entry;
                    break;
                case FixupKind.Catch:
                    fixup.Handler!.Catches[fixup.Index].Pc = target;
                    break;
            }
        }
    }

    /// <summary>Emits a branch to a label, whose values are on the top of the stack.</summary>
    private void EmitBranch(Control label, int heightBefore)
    {
        var arity = label.LabelTypes.Length;
        var needsCopy = heightBefore - arity != label.Height;
        var instruction = Emit(needsCopy ? Op.BrCopy : Op.Jump, i1: arity, i2: label.Height);
        SetBranchTarget(instruction, label);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Immediates
    // ------------------------------------------------------------------------------------------------------------

    private static int ReadIndex(ref WasmReader reader) => (int)Math.Min(reader.ReadU32(), int.MaxValue);

    private DefinedType GetType(int index)
    {
        if ((uint)index >= (uint)_module.Types.Count)
            throw Error("unknown type " + index);

        return _module.Types[index];
    }

    private DefinedType ReadStructType(ref WasmReader reader, out int index)
    {
        index = ReadIndex(ref reader);
        var type = GetType(index);
        if (!type.IsStruct)
            throw Error("type mismatch: expected a struct type");

        return type;
    }

    private DefinedType ReadArrayType(ref WasmReader reader, out int index)
    {
        index = ReadIndex(ref reader);
        var type = GetType(index);
        if (!type.IsArray)
            throw Error("type mismatch: expected an array type");

        return type;
    }

    private DefinedType ReadFunctionType(ref WasmReader reader, out int index)
    {
        index = ReadIndex(ref reader);
        var type = GetType(index);
        if (!type.IsFunc)
            throw Error("type mismatch: expected a function type");

        return type;
    }

    private ValType ReadValType(ref WasmReader reader) => ModuleDecoder.Resolve(_module, ModuleDecoder.ReadRawValType(ref reader));

    /// <summary>Reads a heap type: the index of a concrete type is its index in the module, the one of an abstract type is -1.</summary>
    private (WasmHeapKind Heap, DefinedType? Defined, int TypeIndex) ReadHeapType(ref WasmReader reader)
    {
        var (heap, index) = ModuleDecoder.ReadHeapType(ref reader);
        if (index < 0)
            return (heap, null, -1);

        var type = GetType(index);
        return (new ValType(nullable: true, type).Heap, type, index);
    }

    private static ValType MakeRef(bool nullable, WasmHeapKind heap, DefinedType? defined) => defined is null ? new ValType(nullable, heap) : new ValType(nullable, defined);

    private (ValType[] Parameters, ValType[] Results) ReadBlockType(ref WasmReader reader)
    {
        var b = reader.PeekByte();
        if (b == 0x40)
        {
            reader.ReadByte();
            return ([], []);
        }

        if (b is 0x7F or 0x7E or 0x7D or 0x7C or 0x7B or 0x63 or 0x64 || ModuleDecoder.GetAbstractHeapType(b) is not null)
            return ([], [ReadValType(ref reader)]);

        var index = reader.ReadS33();
        if (index < 0)
            throw Error("malformed block type");

        var type = GetType((int)Math.Min(index, int.MaxValue));
        if (!type.IsFunc)
            throw Error("type mismatch: block type is not a function type");

        return (type.Parameters, type.Results);
    }

    private ValType GetLocal(int index)
    {
        if ((uint)index < (uint)_firstLocalCount)
            return _firstLocals[index];

        if ((uint)index >= (uint)_locals.Length)
            throw Error("unknown local " + index);

        return _locals[index];
    }

    private GlobalInfo GetGlobal(int index)
    {
        if ((uint)index >= (uint)_module.Globals.Count || (_isConstant && index >= _globalLimit))
            throw Error("unknown global " + index);

        return _module.Globals[index];
    }

    private TableInfo GetTable(int index)
    {
        if ((uint)index >= (uint)_module.Tables.Count)
            throw Error("unknown table " + index);

        return _module.Tables[index];
    }

    private MemoryInfo GetMemory(int index)
    {
        if ((uint)index >= (uint)_module.Memories.Count)
            throw Error("unknown memory " + index);

        return _module.Memories[index];
    }

    private DefinedType GetTag(int index)
    {
        if ((uint)index >= (uint)_module.Tags.Count)
            throw Error("unknown tag " + index);

        return _module.Tags[index];
    }

    private ElementSegment GetElement(int index)
    {
        if ((uint)index >= (uint)_module.Elements.Count)
            throw Error("unknown elem segment " + index);

        return _module.Elements[index];
    }

    private void CheckData(int index)
    {
        if (_module.DataCount is not { } count)
            throw Error("data count section required");

        if ((uint)index >= (uint)count)
            throw Error("unknown data segment " + index);
    }

    /// <summary>Reads a memarg (https://webassembly.github.io/spec/core/binary/instructions.html#memory-instructions): the alignment, the memory and the offset.</summary>
    private (int Memory, MemoryInfo Info, ulong Offset) ReadMemArg(ref WasmReader reader, int naturalAlignment, bool exact = false)
    {
        var align = reader.ReadU32();
        var memoryIndex = 0;
        if ((align & 0x40) != 0)
        {
            align &= ~0x40u;
            memoryIndex = ReadIndex(ref reader);
        }

        var offset = reader.ReadU64();
        var memory = GetMemory(memoryIndex);
        if (align >= 32 || (exact ? align != naturalAlignment : align > naturalAlignment))
            throw Error(exact ? "alignment must be equal to natural" : "alignment must not be larger than natural");

        if (!memory.Is64 && offset > uint.MaxValue)
            throw Error("offset out of range");

        return (memoryIndex, memory, offset);
    }

    // ------------------------------------------------------------------------------------------------------------
    // The instructions
    // ------------------------------------------------------------------------------------------------------------

    private void Compile(ref WasmReader reader)
    {
        for (var count = 1; ; count++)
        {
            if (count % CancellationInterval == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            if (reader.AtEnd)
                throw Error(_isConstant ? "unexpected end of section or function" : "unexpected end of section or function: END opcode expected");

            var opcode = reader.ReadByte();
            _instructionHeight = Height;
            _minimumHeight = Height;
            if (_isConstant && !IsConstantInstruction(opcode, ref reader))
                throw Error("constant expression required");

            if (opcode == 0x0B && _controlCount == 1)
            {
                CompileEnd();
                return;
            }

            CompileInstruction(opcode, ref reader);
        }
    }

    private static bool IsConstantInstruction(byte opcode, ref WasmReader reader)
    {
        switch (opcode)
        {
            case 0x0B or 0x41 or 0x42 or 0x43 or 0x44 or 0x23 or 0xD0 or 0xD2:
            case 0x6A or 0x6B or 0x6C or 0x7C or 0x7D or 0x7E:
                return true;
            case 0xFD:
                var position = reader.Position;
                var simd = reader.ReadU32();
                reader.Position = position;
                return simd == 0x0C;
            case 0xFB:
                position = reader.Position;
                var gc = reader.ReadU32();
                reader.Position = position;
                return gc is 0 or 1 or 6 or 7 or 8 or 26 or 27 or 28;
            default:
                return false;
        }
    }

    private void CompileEnd()
    {
        var control = PopControl();
        if (control.Kind == ControlKind.If && !CheckIfWithoutElse(control))
            throw Error("type mismatch: if without else must have the same parameter and result types");

        EmitDelegates(control, jump: true);
        var target = _code.Count;
        if (control.ElseFixup >= 0)
        {
            var instr = _code[control.ElseFixup];
            instr.I0 = target;
            _code[control.ElseFixup] = instr;
        }

        if (control.Kind == ControlKind.Function)
        {
            Patch(control, target);

            // The end can follow code that the validator knows unreachable (after a branch to the function): the results
            // are on the stack of the function, which has their slots even when no instruction pushed them (fuzz regression:
            // the body of a function that returns a value is only unreachable)
            _instructionHeight = control.Height + control.Results.Length;
            _maxHeight = Math.Max(_maxHeight, _instructionHeight);
            Emit(Op.End, i1: control.Results.Length);
            return;
        }

        Patch(control, target);
        switch (control.Kind)
        {
            case ControlKind.Try:
                // A legacy try without handler is a block: its handler is removed at the end of the function, because the
                // handlers of the blocks that it has are after it in the list
                control.Handler!.Start = -1;
                _hasRemovedHandlers = true;
                break;

            case ControlKind.Catch or ControlKind.CatchAll:
                control.Handler!.Catches = [.. control.Catches!];

                // The handlers of a legacy try end at its first handler
                _exceptionLocalDepth--;
                break;

            default:
                if (control.Handler is { } handler)
                {
                    handler.End = target;
                }

                break;
        }

        Push(control.Results);
    }

    // ------------------------------------------------------------------------------------------------------------
    // The legacy exception handling (https://github.com/WebAssembly/exception-handling/blob/main/proposals/exception-handling/legacy/Exceptions.md)
    // ------------------------------------------------------------------------------------------------------------

    // A legacy try is a handler whose range is its body, with a clause per catch: the clause gives the exception to the
    // handler code (catch_ref, catch_all_ref), which stores it in a local for the rethrow instructions. A try ... delegate
    // is a handler with a catch_all_ref clause whose target is a throw_ref in the code of the label of the delegate: the
    // handlers that enclose this code receive the exception, as if the code of the label threw it.

    private void CompileTry(ref WasmReader reader)
    {
        var (parameters, results) = ReadBlockType(ref reader);
        Pop(parameters);
        var handler = new HandlerInfo { Start = _code.Count };
        _handlers.Add(handler);
        PushControl(ControlKind.Try, parameters, results, handler);
    }

    private void CompileCatch(ref WasmReader reader, bool all)
    {
        var control = CurrentControl;
        if (control.Kind is not (ControlKind.Try or ControlKind.Catch))
            throw Error(all ? "catch_all without try" : "catch without try");

        var tag = all ? -1 : ReadIndex(ref reader);
        var values = all ? [] : GetTag(tag).Parameters;

        // The end of the previous part of the try, as an else
        Pop(control.Results);
        if (_stackCount != control.Height)
            throw Error("type mismatch: values remaining on the stack at the end of the block");

        var jump = Emit(Op.Jump);
        control.Fixups.Add(new Fixup(FixupKind.Instruction, jump));
        EmitDelegates(control, jump: false);
        if (control.Kind == ControlKind.Try)
        {
            control.Handler!.End = _code.Count;
            control.ExceptionLocal = _locals.Length + _exceptionLocalDepth;
            _exceptionLocalDepth++;
            _exceptionLocalCount = Math.Max(_exceptionLocalCount, _exceptionLocalDepth);
        }

        (control.Catches ??= []).Add(new CatchClause { Kind = all ? CatchKind.CatchAllRef : CatchKind.CatchRef, Tag = tag, Pc = _code.Count, Arity = values.Length + 1, Height = control.Height });

        // The code of the handler starts with the values of the tag and the exception, which it stores
        _instructionHeight = control.Height + values.Length + 1;
        _minimumHeight = _instructionHeight - 1;
        _maxHeight = Math.Max(_maxHeight, _instructionHeight);
        Emit(Op.LocalSet, i0: control.ExceptionLocal);

        control.Kind = all ? ControlKind.CatchAll : ControlKind.Catch;
        control.Unreachable = false;
        ResetLocals(control.InitHeight);
        Push(values);
    }

    private void CompileDelegate(ref WasmReader reader)
    {
        var control = CurrentControl;
        if (control.Kind != ControlKind.Try)
            throw Error("delegate without try");

        var depth = reader.ReadU32();
        PopControl();
        EmitDelegates(control, jump: true);
        var target = _code.Count;
        Patch(control, target);
        var handler = control.Handler!;
        handler.End = target;
        handler.Catches = [new CatchClause { Kind = CatchKind.CatchAllRef, Tag = -1, Arity = 1 }];

        // The label is one of the blocks that enclose the try
        var label = GetLabel(depth);
        (label.Delegates ??= []).Add(handler);
        Push(control.Results);
    }

    private void CompileRethrow(ref WasmReader reader)
    {
        var label = GetLabel(reader.ReadU32());
        if (label.Kind is not (ControlKind.Catch or ControlKind.CatchAll))
            throw Error("invalid rethrow label");

        Emit(Op.LocalGet, i0: label.ExceptionLocal);
        Push(ValType.ExnRef);
        _instructionHeight = Height;
        _minimumHeight = Height;
        Pop();
        Emit(Op.ThrowRef);
        SetUnreachable();
    }

    /// <summary>
    /// Emits the <c>throw_ref</c> that throws again, in the code of a label, the exceptions of the <c>delegate</c>
    /// instructions that target it, and sets the target of their clauses.
    /// </summary>
    /// <param name="label">The label, whose code ends.</param>
    /// <param name="jump">Whether the code before can reach the <c>throw_ref</c>, and jumps over it.</param>
    private void EmitDelegates(Control label, bool jump)
    {
        if (label.Delegates is not { Count: > 0 } delegates)
            return;

        var instructionHeight = _instructionHeight;
        var minimumHeight = _minimumHeight;
        var skip = -1;
        if (jump)
        {
            // The values of the label are on the stack
            _instructionHeight = label.Height + label.Results.Length;
            _minimumHeight = label.Height;
            skip = Emit(Op.Jump);
        }

        var pc = _code.Count;
        _instructionHeight = label.Height + 1;
        _minimumHeight = label.Height;
        _maxHeight = Math.Max(_maxHeight, _instructionHeight);
        Emit(Op.ThrowRef);
        foreach (var handler in delegates)
        {
            handler.Catches[0].Pc = pc;
            handler.Catches[0].Height = label.Height;
        }

        delegates.Clear();
        if (skip >= 0)
        {
            var instr = _code[skip];
            instr.I0 = _code.Count;
            _code[skip] = instr;
        }

        _instructionHeight = instructionHeight;
        _minimumHeight = minimumHeight;
    }

    private static bool CheckIfWithoutElse(Control control)
    {
        if (control.Parameters.Length != control.Results.Length)
            return false;

        for (var i = 0; i < control.Parameters.Length; i++)
        {
            if (!TypeRelations.IsSubtype(control.Parameters[i], control.Results[i]))
                return false;
        }

        return true;
    }

    private void CompileInstruction(byte opcode, ref WasmReader reader)
    {
        switch (opcode)
        {
            case 0x0B: // end
                CompileEnd();
                break;

            case 0x0C: // br
            {
                var label = GetLabel(reader.ReadU32());
                var heightBefore = Height;
                Pop(label.LabelTypes);
                EmitBranch(label, heightBefore);
                SetUnreachable();
                break;
            }

            case 0x0D: // br_if
            {
                var label = GetLabel(reader.ReadU32());
                Pop(ValType.I32);
                var heightBefore = Height;
                var types = label.LabelTypes;
                Pop(types);
                Push(types);
                var needsCopy = heightBefore - types.Length != label.Height;
                var instruction = Emit(Op.BrIf, i1: types.Length, i2: label.Height, flags: needsCopy ? 1 : 0);
                SetBranchTarget(instruction, label);
                break;
            }

            case 0x10: // call
            {
                var index = ReadIndex(ref reader);
                var type = GetFunction(index);
                Pop(type.Parameters);
                Push(type.Results);
                Emit(Op.Call, i0: index);
                break;
            }

            case 0x1A: // drop
                Pop();
                Emit(Op.Drop);
                break;

            case 0x20: // local.get
            {
                var index = ReadIndex(ref reader);
                var type = GetLocal(index);
                if (!type.IsDefaultable && !IsLocalInitialized(index))
                    throw Error("uninitialized local " + index);

                Push(type);
                Emit(Op.LocalGet, i0: index);
                break;
            }

            case 0x21: // local.set
            {
                var index = ReadIndex(ref reader);
                var type = GetLocal(index);
                Pop(type);
                InitializeLocal(index, type);
                Emit(Op.LocalSet, i0: index);
                break;
            }

            case 0x22: // local.tee
            {
                var index = ReadIndex(ref reader);
                var type = GetLocal(index);
                Pop(type);
                InitializeLocal(index, type);
                Push(type);
                Emit(Op.LocalTee, i0: index);
                break;
            }

            case 0x23: // global.get
            {
                var index = ReadIndex(ref reader);
                var global = GetGlobal(index);
                if (_isConstant && global.Mutable)
                    throw Error("constant expression required: global is mutable");

                Push(global.Type);
                Emit(Op.GlobalGet, i0: index);
                break;
            }

            case 0x41:
                Push(ValType.I32);
                EmitWide(Op.I32Const, reader.ReadS32());
                break;

            case 0x42:
                Push(ValType.I64);
                EmitWide(Op.I64Const, reader.ReadS64());
                break;

            case 0x43:
                Push(ValType.F32);
                EmitWide(Op.F32Const, reader.ReadF32Bits());
                break;

            case 0x44:
                Push(ValType.F64);
                EmitWide(Op.F64Const, (long)reader.ReadF64Bits());
                break;

            case >= 0x02 and <= 0x04: // block, loop, if
                CompileBlock(opcode, ref reader);
                break;

            case >= 0x28 and <= 0x3E: // loads, stores
                CompileMemoryAccess(opcode, ref reader);
                break;

            case >= 0x45 and <= 0xC4:
                CompileNumeric(opcode);
                break;

            default:
                CompileOtherInstruction(opcode, ref reader);
                break;
        }
    }

    private void CompileBlock(byte opcode, ref WasmReader reader)
    {
        switch (opcode)
        {
            case 0x02: // block
            {
                var (parameters, results) = ReadBlockType(ref reader);
                Pop(parameters);
                PushControl(ControlKind.Block, parameters, results);
                break;
            }

            case 0x03: // loop
            {
                var (parameters, results) = ReadBlockType(ref reader);
                Pop(parameters);
                PushControl(ControlKind.Loop, parameters, results);
                break;
            }

            case 0x04: // if
            {
                var (parameters, results) = ReadBlockType(ref reader);
                Pop(ValType.I32);
                Pop(parameters);
                var jump = Emit(Op.JumpIfZero);
                var control = PushControl(ControlKind.If, parameters, results);
                control.ElseFixup = jump;
                break;
            }
        }
    }

    private void CompileMemoryAccess(byte opcode, ref WasmReader reader)
    {
        switch (opcode)
        {
            case >= 0x28 and <= 0x35: // loads
            {
                var (size, result) = opcode switch
                {
                    0x28 => (2, ValType.I32),
                    0x29 => (3, ValType.I64),
                    0x2A => (2, ValType.F32),
                    0x2B => (3, ValType.F64),
                    0x2C or 0x2D => (0, ValType.I32),
                    0x2E or 0x2F => (1, ValType.I32),
                    0x30 or 0x31 => (0, ValType.I64),
                    0x32 or 0x33 => (1, ValType.I64),
                    _ => (2, ValType.I64),
                };
                var (memory, info, offset) = ReadMemArg(ref reader, size);
                Pop(info.AddressType);
                Push(result);
                EmitWide(opcode, (long)offset, i0: memory);
                break;
            }

            case >= 0x36 and <= 0x3E: // stores
            {
                var (size, value) = opcode switch
                {
                    0x36 => (2, ValType.I32),
                    0x37 => (3, ValType.I64),
                    0x38 => (2, ValType.F32),
                    0x39 => (3, ValType.F64),
                    0x3A => (0, ValType.I32),
                    0x3B => (1, ValType.I32),
                    0x3C => (0, ValType.I64),
                    0x3D => (1, ValType.I64),
                    _ => (2, ValType.I64),
                };
                var (memory, info, offset) = ReadMemArg(ref reader, size);
                Pop(value);
                Pop(info.AddressType);
                EmitWide(opcode, (long)offset, i0: memory);
                break;
            }
        }
    }

    /// <summary>Compiles the instructions that <see cref="CompileInstruction"/> does not: a separate method, so that the locals of their cases do not make the frame of the common instructions larger (it is zeroed at each call).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CompileOtherInstruction(byte opcode, ref WasmReader reader)
    {
        switch (opcode)
        {
            case 0x00: // unreachable
                Emit(Op.Unreachable);
                SetUnreachable();
                break;

            case 0x01: // nop
                break;

            case 0x05: // else
            {
                var control = CurrentControl;
                if (control.Kind != ControlKind.If)
                    throw Error("else without if");

                Pop(control.Results);
                if (_stackCount != control.Height)
                    throw Error("type mismatch: values remaining on the stack at the end of the block");

                var jump = Emit(Op.Jump);
                control.Fixups.Add(new Fixup(FixupKind.Instruction, jump));
                EmitDelegates(control, jump: false);
                var instr = _code[control.ElseFixup];
                instr.I0 = _code.Count;
                _code[control.ElseFixup] = instr;
                control.ElseFixup = -1;
                control.Kind = ControlKind.Else;
                control.Unreachable = false;
                ResetLocals(control.InitHeight);
                Push(control.Parameters);
                break;
            }

            case 0x06: // try (legacy)
                CompileTry(ref reader);
                break;

            case 0x07: // catch (legacy)
                CompileCatch(ref reader, all: false);
                break;

            case 0x19: // catch_all (legacy)
                CompileCatch(ref reader, all: true);
                break;

            case 0x18: // delegate (legacy)
                CompileDelegate(ref reader);
                break;

            case 0x09: // rethrow (legacy)
                CompileRethrow(ref reader);
                break;

            case 0x08: // throw
            {
                var tagIndex = ReadIndex(ref reader);
                var tag = GetTag(tagIndex);
                Pop(tag.Parameters);
                Emit(Op.Throw, i0: tagIndex);
                SetUnreachable();
                break;
            }

            case 0x0A: // throw_ref
                Pop(ValType.ExnRef);
                Emit(Op.ThrowRef);
                SetUnreachable();
                break;

            case 0x0E: // br_table
                CompileBranchTable(ref reader);
                break;

            case 0x0F: // return
                Pop(_controls[0].Results);
                Emit(Op.Return, i1: _controls[0].Results.Length);
                SetUnreachable();
                break;

            case 0x11: // call_indirect
            {
                var type = ReadFunctionType(ref reader, out var typeIndex);
                var tableIndex = ReadIndex(ref reader);
                var table = GetTable(tableIndex);
                if (!TypeRelations.IsSubtype(table.ElementType, ValType.FuncRef))
                    throw Error("type mismatch: call_indirect requires a table of functions");

                Pop(table.AddressType);
                Pop(type.Parameters);
                Push(type.Results);
                Emit(Op.CallIndirect, i0: tableIndex, i1: typeIndex);
                break;
            }

            case 0x12: // return_call
            {
                var index = ReadIndex(ref reader);
                var type = GetFunction(index);
                CheckTailCallResults(type);
                Pop(type.Parameters);
                Emit(Op.ReturnCall, i0: index);
                SetUnreachable();
                break;
            }

            case 0x13: // return_call_indirect
            {
                var type = ReadFunctionType(ref reader, out var typeIndex);
                var tableIndex = ReadIndex(ref reader);
                var table = GetTable(tableIndex);
                if (!TypeRelations.IsSubtype(table.ElementType, ValType.FuncRef))
                    throw Error("type mismatch: return_call_indirect requires a table of functions");

                CheckTailCallResults(type);
                Pop(table.AddressType);
                Pop(type.Parameters);
                Emit(Op.ReturnCallIndirect, i0: tableIndex, i1: typeIndex);
                SetUnreachable();
                break;
            }

            case 0x14: // call_ref
            {
                var type = ReadFunctionType(ref reader, out var typeIndex);
                Pop(new ValType(nullable: true, type));
                Pop(type.Parameters);
                Push(type.Results);
                Emit(Op.CallRef, i1: typeIndex);
                break;
            }

            case 0x15: // return_call_ref
            {
                var type = ReadFunctionType(ref reader, out var typeIndex);
                CheckTailCallResults(type);
                Pop(new ValType(nullable: true, type));
                Pop(type.Parameters);
                Emit(Op.ReturnCallRef, i1: typeIndex);
                SetUnreachable();
                break;
            }

            case 0x1B: // select
            {
                Pop(ValType.I32);
                var t1 = Pop();
                var t2 = Pop();
                if (t1.IsRef || t2.IsRef || t1.Code == ValueCode.BottomRef || t2.Code == ValueCode.BottomRef)
                    throw Error("type mismatch: select without type requires numeric or vector operands");

                if (t1.Code != ValueCode.Bottom && t2.Code != ValueCode.Bottom && t1.Code != t2.Code)
                    throw Error("type mismatch: select operands have different types");

                Push(t1.Code == ValueCode.Bottom ? t2 : t1);
                Emit(Op.Select);
                break;
            }

            case 0x1C: // select t*
            {
                var count = reader.ReadU32();
                if (count != 1)
                    throw Error("invalid result arity");

                var type = ReadValType(ref reader);
                Pop(ValType.I32);
                Pop(type);
                Pop(type);
                Push(type);
                Emit(Op.Select);
                break;
            }

            case 0x1F: // try_table
                CompileTryTable(ref reader);
                break;

            case 0x24: // global.set
            {
                var index = ReadIndex(ref reader);
                var global = GetGlobal(index);
                if (!global.Mutable)
                    throw Error("global is immutable");

                Pop(global.Type);
                Emit(Op.GlobalSet, i0: index);
                break;
            }

            case 0x25: // table.get
            {
                var index = ReadIndex(ref reader);
                var table = GetTable(index);
                Pop(table.AddressType);
                Push(table.ElementType);
                Emit(Op.TableGet, i0: index);
                break;
            }

            case 0x26: // table.set
            {
                var index = ReadIndex(ref reader);
                var table = GetTable(index);
                Pop(table.ElementType);
                Pop(table.AddressType);
                Emit(Op.TableSet, i0: index);
                break;
            }

            case 0x3F: // memory.size
            {
                var index = ReadIndex(ref reader);
                var memory = GetMemory(index);
                Push(memory.AddressType);
                Emit(Op.MemorySize, i0: index);
                break;
            }

            case 0x40: // memory.grow
            {
                var index = ReadIndex(ref reader);
                var memory = GetMemory(index);
                Pop(memory.AddressType);
                Push(memory.AddressType);
                Emit(Op.MemoryGrow, i0: index);
                break;
            }

            case 0xD0: // ref.null
            {
                var (heap, defined, _) = ReadHeapType(ref reader);
                Push(MakeRef(nullable: true, heap, defined));
                Emit(Op.RefNull);
                break;
            }

            case 0xD1: // ref.is_null
                PopRef();
                Push(ValType.I32);
                Emit(Op.RefIsNull);
                break;

            case 0xD2: // ref.func
            {
                var index = ReadIndex(ref reader);
                var type = GetFunction(index);
                if (_isConstant)
                {
                    _module.DeclaredFunctionReferences.Add(index);
                }
                else if (!_module.DeclaredFunctionReferences.Contains(index))
                {
                    throw Error("undeclared function reference");
                }

                Push(new ValType(nullable: false, type));
                Emit(Op.RefFunc, i0: index);
                break;
            }

            case 0xD3: // ref.eq
                Pop(new ValType(nullable: true, WasmHeapKind.Eq));
                Pop(new ValType(nullable: true, WasmHeapKind.Eq));
                Push(ValType.I32);
                Emit(Op.RefEq);
                break;

            case 0xD4: // ref.as_non_null
            {
                var type = PopRef();
                Push(type.AsNonNullable());
                Emit(Op.RefAsNonNull);
                break;
            }

            case 0xD5: // br_on_null
            {
                var label = GetLabel(reader.ReadU32());
                var type = PopRef();
                var heightBefore = Height;
                var types = label.LabelTypes;
                Pop(types);
                Push(types);
                Push(type.AsNonNullable());
                var needsCopy = heightBefore - types.Length != label.Height;
                var instruction = Emit(Op.BrOnNull, i1: types.Length, i2: label.Height, flags: needsCopy ? 1 : 0);
                SetBranchTarget(instruction, label);
                break;
            }

            case 0xD6: // br_on_non_null
            {
                var label = GetLabel(reader.ReadU32());
                var types = label.LabelTypes;
                if (types.Length == 0 || !types[^1].IsRef)
                    throw Error("type mismatch: br_on_non_null requires a label whose last type is a reference");

                var type = PopRef();
                if (!TypeRelations.IsSubtype(type.AsNonNullable(), types[^1]))
                    throw Error("type mismatch: br_on_non_null operand does not match the label");

                var heightBefore = Height + 1;
                var prefix = types[..^1];
                Pop(prefix);
                Push(prefix);
                var needsCopy = heightBefore - types.Length != label.Height;
                var instruction = Emit(Op.BrOnNonNull, i1: types.Length, i2: label.Height, flags: needsCopy ? 1 : 0);
                SetBranchTarget(instruction, label);
                break;
            }

            case 0xFB:
                CompileGc(ref reader);
                break;

            case 0xFC:
                CompileMisc(ref reader);
                break;

            case 0xFD:
                CompileSimd(ref reader);
                break;

            case 0xFE:
                CompileAtomic(ref reader);
                break;

            default:
                throw Error("illegal opcode " + opcode.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private void CompileBranchTable(ref WasmReader reader)
    {
        var count = reader.ReadCount();
        var depths = new uint[count + 1];
        for (var i = 0; i <= count; i++)
        {
            depths[i] = reader.ReadU32();
        }

        Pop(ValType.I32);
        var heightBefore = Height;
        var defaultLabel = GetLabel(depths[count]);
        var arity = defaultLabel.LabelTypes.Length;
        var tableStart = _branchTables.Count;
        var number = ++_branchTableCount;
        ValType[]? checkedTypes = null;
        for (var i = 0; i <= count; i++)
        {
            // The operands are checked once for each label, and once for the consecutive labels of the same type
            var label = GetLabel(depths[i]);
            if (label.LastBranchTable != number)
            {
                label.LastBranchTable = number;
                var types = label.LabelTypes;
                if (types.Length != arity)
                    throw Error("type mismatch: br_table targets have different arities");

                if (!ReferenceEquals(types, checkedTypes))
                {
                    CheckOperands(types);
                    checkedTypes = types;
                }
            }

            _branchTables.Add(new BranchTarget { Pc = label.StartPc, Arity = arity, Height = label.Height });
            if (label.Kind != ControlKind.Loop)
            {
                label.Fixups.Add(new Fixup(FixupKind.TableEntry, _branchTables.Count - 1));
            }
        }

        Pop(defaultLabel.LabelTypes);
        Emit(Op.BrTable, i0: tableStart, i1: count + 1, i2: heightBefore);
        SetUnreachable();
    }

    /// <summary>Checks the types of the operands at the top of the stack, without popping them.</summary>
    private void CheckOperands(ValType[] expected)
    {
        var control = CurrentControl;
        var available = _stackCount - control.Height;
        if (available < expected.Length)
        {
            if (!control.Unreachable)
                throw Error("type mismatch: operand stack underflow");

            // The missing operands have the bottom type, which matches any type
            expected = expected[^available..];
        }

        var operands = _stack.AsSpan(_stackCount - expected.Length, expected.Length);
        for (var i = 0; i < operands.Length; i++)
        {
            if (!TypeRelations.IsSubtype(operands[i], expected[i]))
                throw Error("type mismatch: expected " + expected[i] + ", got " + operands[i]);
        }
    }

    private DefinedType GetFunction(int index)
    {
        if ((uint)index >= (uint)_module.Functions.Count)
            throw Error("unknown function " + index);

        return _module.Functions[index];
    }

    private void CheckTailCallResults(DefinedType callee)
    {
        var results = _controls[0].Results;
        if (callee.Results.Length != results.Length)
            throw Error("type mismatch: tail call results do not match the results of the function");

        for (var i = 0; i < results.Length; i++)
        {
            if (!TypeRelations.IsSubtype(callee.Results[i], results[i]))
                throw Error("type mismatch: tail call results do not match the results of the function");
        }
    }

    /// <summary>Whether a local whose type has no default value is set.</summary>
    private bool IsLocalInitialized(int index) => index < _parameterCount || ((uint)index < (uint)_localInitialized.Length && _localInitialized[index]);

    private void InitializeLocal(int index, ValType type)
    {
        if (type.IsDefaultable || IsLocalInitialized(index))
            return;

        if (index >= _localInitialized.Length)
        {
            Array.Resize(ref _localInitialized, _locals.Length);
            _buffers.LocalInitialized = _localInitialized;
        }

        _localInitialized[index] = true;
        _initializedLocals.Add(index);
    }

    private void CompileTryTable(ref WasmReader reader)
    {
        var (parameters, results) = ReadBlockType(ref reader);
        var count = reader.ReadCount();
        var catches = new CatchClause[count];
        var labels = new Control[count];
        for (var i = 0; i < count; i++)
        {
            var kind = reader.ReadByte();
            if (kind > 3)
                throw Error("malformed catch clause");

            if (i % CancellationInterval == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            // The values of the tag, then the exception
            var tagIndex = kind is 0 or 1 ? ReadIndex(ref reader) : -1;
            var label = GetLabel(reader.ReadU32());
            var values = tagIndex >= 0 ? GetTag(tagIndex).Parameters : [];
            var hasException = kind is 1 or 3;
            var arity = values.Length + (hasException ? 1 : 0);
            var labelTypes = label.LabelTypes;
            if (labelTypes.Length != arity)
                throw Error("type mismatch: catch clause does not match the label");

            for (var j = 0; j < values.Length; j++)
            {
                if (!TypeRelations.IsSubtype(values[j], labelTypes[j]))
                    throw Error("type mismatch: catch clause does not match the label");
            }

            if (hasException && !TypeRelations.IsSubtype(new ValType(nullable: false, WasmHeapKind.Exn), labelTypes[^1]))
                throw Error("type mismatch: catch clause does not match the label");

            catches[i] = new CatchClause { Kind = (CatchKind)kind, Tag = tagIndex, Pc = label.StartPc, Arity = arity, Height = label.Height };
            labels[i] = label;
        }

        Pop(parameters);
        var handler = new HandlerInfo { Start = _code.Count, Catches = catches };
        for (var i = 0; i < count; i++)
        {
            if (labels[i].Kind != ControlKind.Loop)
            {
                labels[i].Fixups.Add(new Fixup(FixupKind.Catch, i, handler));
            }
        }

        _handlers.Add(handler);
        PushControl(ControlKind.TryTable, parameters, results, handler);
    }

    private void CompileNumeric(byte opcode)
    {
        var (parameters, result) = GetNumericSignature(opcode);
        Pop(parameters);
        Push(result);
        Emit(opcode);
    }

    private static readonly ValType[] I32x1 = [ValType.I32];
    private static readonly ValType[] I32x2 = [ValType.I32, ValType.I32];
    private static readonly ValType[] I64x1 = [ValType.I64];
    private static readonly ValType[] I64x2 = [ValType.I64, ValType.I64];
    private static readonly ValType[] F32x1 = [ValType.F32];
    private static readonly ValType[] F32x2 = [ValType.F32, ValType.F32];
    private static readonly ValType[] F64x1 = [ValType.F64];
    private static readonly ValType[] F64x2 = [ValType.F64, ValType.F64];

    private static (ValType[] Parameters, ValType Result) GetNumericSignature(int opcode) => opcode switch
    {
        0x45 => (I32x1, ValType.I32),
        >= 0x46 and <= 0x4F => (I32x2, ValType.I32),
        0x50 => (I64x1, ValType.I32),
        >= 0x51 and <= 0x5A => (I64x2, ValType.I32),
        >= 0x5B and <= 0x60 => (F32x2, ValType.I32),
        >= 0x61 and <= 0x66 => (F64x2, ValType.I32),
        >= 0x67 and <= 0x69 => (I32x1, ValType.I32),
        >= 0x6A and <= 0x78 => (I32x2, ValType.I32),
        >= 0x79 and <= 0x7B => (I64x1, ValType.I64),
        >= 0x7C and <= 0x8A => (I64x2, ValType.I64),
        >= 0x8B and <= 0x91 => (F32x1, ValType.F32),
        >= 0x92 and <= 0x98 => (F32x2, ValType.F32),
        >= 0x99 and <= 0x9F => (F64x1, ValType.F64),
        >= 0xA0 and <= 0xA6 => (F64x2, ValType.F64),
        0xA7 => (I64x1, ValType.I32),
        0xA8 or 0xA9 => (F32x1, ValType.I32),
        0xAA or 0xAB => (F64x1, ValType.I32),
        0xAC or 0xAD => (I32x1, ValType.I64),
        0xAE or 0xAF => (F32x1, ValType.I64),
        0xB0 or 0xB1 => (F64x1, ValType.I64),
        0xB2 or 0xB3 => (I32x1, ValType.F32),
        0xB4 or 0xB5 => (I64x1, ValType.F32),
        0xB6 => (F64x1, ValType.F32),
        0xB7 or 0xB8 => (I32x1, ValType.F64),
        0xB9 or 0xBA => (I64x1, ValType.F64),
        0xBB => (F32x1, ValType.F64),
        0xBC => (F32x1, ValType.I32),
        0xBD => (F64x1, ValType.I64),
        0xBE => (I32x1, ValType.F32),
        0xBF => (I64x1, ValType.F64),
        0xC0 or 0xC1 => (I32x1, ValType.I32),
        _ => (I64x1, ValType.I64),
    };
}
