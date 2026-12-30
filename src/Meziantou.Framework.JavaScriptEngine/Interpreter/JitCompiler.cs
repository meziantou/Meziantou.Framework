using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meziantou.Framework.JavaScriptEngine.Compiler;
using DynamicMethod = System.Reflection.Emit.DynamicMethod;
using EmitOpCode = System.Reflection.Emit.OpCode;
using EmitOpCodes = System.Reflection.Emit.OpCodes;
using ILGenerator = System.Reflection.Emit.ILGenerator;
using ILLabel = System.Reflection.Emit.Label;
using LocalBuilder = System.Reflection.Emit.LocalBuilder;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>
/// The compiled code of a function (<see cref="JitCompiler"/>): it runs the bytecode of the frame from <see cref="Frame.Pc"/>
/// until an instruction it leaves to the interpreter, and sets <see cref="Frame.Pc"/> (that instruction) and
/// <see cref="Frame.Sp"/>.
/// </summary>
internal delegate void JitCode(Frame frame, JsEngine engine);

/// <summary>
/// Compiles the bytecode of the hot functions to .NET code (a <see cref="DynamicMethod"/>), which the .NET JIT compiles
/// to machine code: one block of IL per instruction, without the dispatch of the interpreter, the operands as constants,
/// and the registers and the slots of the operand stack at known offsets (the depth of the stack at each instruction is
/// known).
/// </summary>
/// <remarks>
/// <para>
/// The compiled code is an accelerator of the interpreter, not a separate execution model: the state is in the frame
/// (registers, operand stack, environment, position) whenever the interpreter runs, so the interpreter can take over at
/// any instruction. In a function with a loop that stays in the compiled code (no call that pushes a frame, or
/// calls that rarely do: <see cref="JsInterpreter.JitCountExit"/>), the registers and the operand stack are in a local buffer of the compiled method while it runs
/// (<see cref="JitFrameBuffers"/>), whose stores need no write barrier: the buffer is copied from the frame at the entry
/// points, and the values that changed are copied back before an instruction of the interpreter, when the compiled code
/// returns, and in an exception filter. In the smaller functions, the values are in separate locals, which the .NET JIT
/// keeps in CPU registers (a buffer whose address is taken stays in memory, and each value read after a write waits for
/// the store), and the buffer gets the values that changed before each instruction that may throw: the exception filter
/// reads the buffer. The other functions write each slot about once between two copies, so they keep
/// the values in the frame. The compiled code leaves to the interpreter the instructions that change the running frame (the calls that push a frame, return,
/// throw, yield, await) and the paths the interpreter handles without a .NET exception (the TypeError of a property of
/// null...). The interpreter enters the compiled code again when it enters a frame (a call, a return to the caller, a
/// handler, a resumed generator) or takes a backward jump, at the positions that are entry points of the compiled code.
/// The calls of JavaScript functions push their frames in the loop of the interpreter, without .NET recursion, except the
/// calls of the leaf functions (<see cref="IsLeaf"/>, <see cref="FunctionTemplate.LeafJitCode"/>) and, up to a depth, of
/// the functions without handler (<see cref="FunctionTemplate.DirectJitCode"/>): the compiled code calls their compiled
/// code. A leaf function has its values in separate locals, without a buffer.
/// </para>
/// <para>
/// The compiled code checks the depth of the stack when it is entered and after the instructions it runs in the
/// interpreter (<see cref="JsInterpreter.JitExecuteCold"/>): when it is not the expected one, it returns and the
/// interpreter runs the instruction.
/// </para>
/// </remarks>
internal sealed class JitCompiler
{
    // The size of the functions that are compiled: the .NET JIT does not optimize the very large methods (MinOpts), and
    // the code of a large function is less likely to be hot
    private const int MaxCodeLength = 8_000;
    private const int MaxILSize = 60_000;

    /// <summary>The largest number of values copied between the frame and the buffer by inline code, instead of a helper.</summary>
    private const int InlineCopyLimit = 8;

    /// <summary>
    /// The largest function whose calls are inline (<see cref="JsInterpreter.JitCall"/>): the calls create many locals, and the
    /// .NET JIT does not inline anything after the 512th one.
    /// </summary>
    private const int MaxInlineCallCodeLength = 400;

    /// <summary>The largest number of registers and slots of the operand stack kept in separate locals (which the .NET JIT can keep in CPU registers), instead of a buffer.</summary>
    private const int MaxSlotLocals = 32;
    private static readonly int ValueSize = Unsafe.SizeOf<JsValue>();
    private static readonly ConcurrentDictionary<string, MethodInfo> Helpers = new(StringComparer.Ordinal);

    private static readonly MethodInfo FrameGetValues = typeof(Frame).GetProperty(nameof(Frame.Values))!.GetMethod!;
    private static readonly MethodInfo FrameGetArgumentCount = typeof(Frame).GetProperty(nameof(Frame.ArgumentCount))!.GetMethod!;
    private static readonly MethodInfo FrameGetCode = typeof(Frame).GetProperty(nameof(Frame.Code))!.GetMethod!;
    private static readonly MethodInfo FrameGetPc = typeof(Frame).GetProperty(nameof(Frame.Pc))!.GetMethod!;
    /// <summary>The largest number of arguments of a super call that the compiled code gives to a helper as separate values.</summary>
    internal const int MaxInlineSuperCallArguments = 3;

    private static readonly MethodInfo FrameGetSp = typeof(Frame).GetProperty(nameof(Frame.Sp))!.GetMethod!;

    // The .NET JIT does not inline calls anymore in a method that has 512 locals, and the inlined calls create locals: the
    // frequent operations of the large functions are written in IL, on the fields
    private static readonly FieldInfo FramePc = typeof(Frame).GetField("_pc", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo FrameSp = typeof(Frame).GetField("_sp", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo ValueCell = typeof(JsValue).GetField(JsValue.CellFieldName, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo ValueNumber = typeof(JsValue).GetField(JsValue.NumberFieldName, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo FrameThis = typeof(Frame).GetField("_this", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo HoleCellInstance = typeof(HoleCell).GetField(nameof(HoleCell.Instance))!;
    private static readonly FieldInfo NumberCellInstance = typeof(NumberCell).GetField(nameof(NumberCell.Instance))!;
    private static readonly MethodInfo TemplateGetConstants = typeof(FunctionTemplate).GetProperty(nameof(FunctionTemplate.Constants))!.GetMethod!;
    private static readonly MethodInfo CountInterruptPoint = typeof(JsEngine).GetMethod(nameof(JsEngine.CountInterruptPoint), BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo CountInterruptPointIsDue = typeof(JsEngine).GetMethod(nameof(JsEngine.CountInterruptPointIsDue), BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo CheckInterrupt = typeof(JsEngine).GetMethod(nameof(JsEngine.CheckInterrupt), BindingFlags.Instance | BindingFlags.Public)!;
    private static readonly MethodInfo Store = typeof(JsValue).GetMethod(nameof(JsValue.Store), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo StoreNumber = typeof(JsValue).GetMethod(nameof(JsValue.StoreNumber), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly ConstructorInfo NumberConstructor = typeof(JsValue).GetConstructor([typeof(double)])!;
    private static readonly MethodInfo GetNull = typeof(JsValue).GetProperty(nameof(JsValue.Null))!.GetMethod!;
    private static readonly MethodInfo GetTrue = typeof(JsValue).GetProperty(nameof(JsValue.True))!.GetMethod!;
    private static readonly MethodInfo GetFalse = typeof(JsValue).GetProperty(nameof(JsValue.False))!.GetMethod!;
    private static readonly MethodInfo GetHole = typeof(JsValue).GetProperty(nameof(JsValue.Hole), BindingFlags.Static | BindingFlags.NonPublic)!.GetMethod!;
    private static readonly MethodInfo GetIsUndefined = typeof(JsValue).GetProperty(nameof(JsValue.IsUndefined))!.GetMethod!;
    private static readonly MethodInfo GetIsNullOrUndefined = typeof(JsValue).GetProperty(nameof(JsValue.IsNullOrUndefined))!.GetMethod!;

    private static readonly MethodInfo AddOperator = typeof(Operators).GetMethod(nameof(Operators.Add))!;
    private static readonly MethodInfo BinaryOperator = typeof(Operators).GetMethod(nameof(Operators.Binary))!;

    private static readonly MethodInfo FrameGetCaches = typeof(Frame).GetProperty(nameof(Frame.Caches))!.GetMethod!;
    private static readonly MethodInfo ObjectGetMap = typeof(JsObject).GetProperty(nameof(JsObject.Map), BindingFlags.Instance | BindingFlags.NonPublic)!.GetMethod!;
    private static readonly MethodInfo ObjectGetSlots = typeof(JsObject).GetProperty(nameof(JsObject.Slots), BindingFlags.Instance | BindingFlags.NonPublic)!.GetMethod!;
    private static readonly MethodInfo EntryGetMap = typeof(PropertyCacheEntry).GetProperty(nameof(PropertyCacheEntry.Map))!.GetMethod!;
    private static readonly MethodInfo EntryGetKind = typeof(PropertyCacheEntry).GetProperty(nameof(PropertyCacheEntry.Kind))!.GetMethod!;
    private static readonly MethodInfo EntryGetPosition = typeof(PropertyCacheEntry).GetProperty(nameof(PropertyCacheEntry.Position))!.GetMethod!;
    private static readonly MethodInfo GetPropertyHelper = typeof(JsInterpreter).GetMethod(nameof(JsInterpreter.GetProperty), BindingFlags.Static | BindingFlags.NonPublic, [typeof(Frame), typeof(int), typeof(int), typeof(JsValue)])!;
    private static readonly MethodInfo SetPropertyHelper = typeof(JsInterpreter).GetMethod(nameof(JsInterpreter.SetProperty), BindingFlags.Static | BindingFlags.NonPublic, [typeof(Frame), typeof(int), typeof(int), typeof(JsValue), typeof(JsValue)])!;

    private readonly JitCodeKey _key;
    private readonly int[] _code;
    private readonly int[] _depths;
    private readonly bool[] _isEntryPoint;
    private ILGenerator _il = null!;
    private ILLabel[] _labels = null!;
    private LocalBuilder _values = null!;
    private LocalBuilder _stackBase = null!;
    private LocalBuilder _registers = null!;
    private LocalBuilder _stack = null!;
    private LocalBuilder _constants = null!;
    private LocalBuilder _temp = null!;
    private LocalBuilder _caches = null!;

    // The temporary values of the operations written in IL
    private LocalBuilder _object = null!;
    private LocalBuilder _entry = null!;
    private LocalBuilder _reference = null!;

    // The buffer of the registers and the operand stack (null when the function needs more values than the largest
    // buffer: the compiled code reads and writes the values of the frame), and whether the frame holds the values of the
    // buffer (an instruction of the interpreter runs)
    private Type? _bufferType;
    private ulong[] _dirtyRegisters = null!;
    private ulong[] _dirtyStack = null!;
    private LocalBuilder? _buffer;
    // The registers and the slots of the operand stack in separate locals (null when they are only in the buffer), and at
    // each instruction, the locals that may differ from the buffer
    private LocalBuilder[]? _slots;
    private ulong[]? _shadowRegisters;
    private ulong[]? _shadowStack;

    // Whether the values are in the buffer only because of loops with calls (see JsInterpreter.JitCountExit)
    private bool _countsExits;

    // Whether the values are in separate locals without a buffer (see IsLeaf)
    private bool _isLeaf;
    private LocalBuilder _synced = null!;
    private ILLabel _return;

    /// <summary>Gets whether the registers and the operand stack are in locals of the compiled method (a buffer, or separate locals and their copy in the buffer).</summary>
    private bool HasLocalValues => _buffer is not null || _slots is not null;

    private JitCompiler(JitCodeKey key)
    {
        _key = key;
        _code = key.Code;
        _depths = new int[_code.Length];
        _isEntryPoint = new bool[_code.Length];
        _bufferType = JitFrameBuffers.GetBufferType(key.RegisterCount + key.MaxStack);
    }

    /// <summary>Gets whether the runtime can compile code (false with Native AOT).</summary>
    public static bool IsSupported => RuntimeFeature.IsDynamicCodeSupported;

    /// <summary>Gets whether the bytecode of a function (compiled by <see cref="FunctionTemplate.EnsureCompiled"/>) may be compiled: the runtime can compile code, and the function is not too large.</summary>
    public static bool CanCompile(FunctionTemplate template) => IsSupported && template.Code.Length <= MaxCodeLength;

    /// <summary>Gets whether the compiled code of another function may call the compiled code of a function that is not a leaf: no handler, no tail call (it replaces the frame) and no suspension.</summary>
    public static bool CanBeCalledDirectly(FunctionTemplate template)
    {
        if (template.Handlers.Length != 0)
            return false;

        var code = template.Code;
        for (var pc = 0; pc < code.Length; pc += 1 + BytecodeBuilder.GetOperandCount((OpCode)code[pc]))
        {
            if ((OpCode)code[pc] is OpCode.TailCall or OpCode.TailCallSpread or OpCode.TailCallEval or OpCode.TailCallEvalSpread or OpCode.CallEval or OpCode.CallEvalSpread
                or OpCode.GeneratorStart or OpCode.Yield or OpCode.Await)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Compiles bytecode; null when it cannot be compiled. The compiler reads only the key (the IL references no object, and
    /// the constants, the keys, the objects and the inline caches are read from the frame when the code runs), so the code
    /// can run the frames of every function whose key is equal (<see cref="JitCodeCache"/>).
    /// </summary>
    /// <param name="key">The bytecode.</param>
    /// <param name="isLeaf">Whether the code runs from the start of the function to its return (see <see cref="IsLeaf"/>).</param>
    public static JitCode? Compile(JitCodeKey key, out bool isLeaf)
    {
        isLeaf = false;
        if (!RuntimeFeature.IsDynamicCodeSupported || key.Code.Length > MaxCodeLength)
            return null;

        var compiler = new JitCompiler(key);
        if (!compiler.Analyze())
            return null;

        isLeaf = compiler._isLeaf;
        return compiler.Emit();
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Analysis
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Computes the depth of the stack at each reachable instruction, and the entry points; false when the code is not supported.</summary>
    private bool Analyze()
    {
        var code = _code;
        var isStart = new bool[code.Length];
        for (var pc = 0; pc < code.Length;)
        {
            var op = (OpCode)code[pc];
            if ((uint)op > (uint)OpCode.DebugStatement)
                return false;

            // The code compiled for a debugger is interpreted: the debugger observes each statement
            if (op is OpCode.DebugStatement or OpCode.Debugger)
                return false;

            var next = pc + 1 + BytecodeBuilder.GetOperandCount(op);
            if (next > code.Length)
                return false;

            // The registers are accessed without bounds checks
            if (op is OpCode.LoadLocal or OpCode.StoreLocal or OpCode.LoadLocalChecked or OpCode.StoreLocalChecked or OpCode.IncrementLocal or OpCode.DecrementLocal
                && (uint)code[pc + 1] >= (uint)_key.RegisterCount)
            {
                return false;
            }

            isStart[pc] = true;
            pc = next;
        }

        Array.Fill(_depths, -1);
        var pending = new Stack<(int Pc, int Depth)>();
        pending.Push((0, 0));
        _isEntryPoint[0] = true;
        foreach (var handler in _key.Handlers)
        {
            if (handler.IsExclusion)
                continue;

            if ((uint)handler.Target >= (uint)code.Length)
                return false;

            pending.Push((handler.Target, handler.StackDepth + 1));
            _isEntryPoint[handler.Target] = true;
        }

        var hasLoopWithoutCall = false;
        var hasLoopWithCall = false;
        while (pending.TryPop(out var item))
        {
            var (pc, depth) = item;
            if ((uint)pc >= (uint)code.Length || !isStart[pc])
                return false;

            if (_depths[pc] >= 0)
            {
                if (_depths[pc] != depth)
                    return false;

                continue;
            }

            _depths[pc] = depth;
            var op = (OpCode)code[pc];
            var operandCount = BytecodeBuilder.GetOperandCount(op);
            var after = depth + BytecodeBuilder.GetStackEffect(op, operandCount > 0 ? code[pc + 1] : 0);
            if (after < 0 || after > _key.MaxStack || depth > _key.MaxStack)
                return false;

            var next = pc + 1 + operandCount;
            if (IsJump(op))
            {
                var target = code[pc + 1];
                pending.Push((target, GetDepthAtTarget(op, after)));
                if (target <= pc)
                {
                    // A loop: the interpreter enters the compiled code at its start (on-stack replacement)
                    if ((uint)target >= (uint)code.Length || !isStart[target])
                        return false;

                    _isEntryPoint[target] = true;
                    hasLoopWithoutCall |= !HasFrameExit(target, pc);
                    hasLoopWithCall |= !HasSuspension(target, pc);
                }
            }

            if (op is OpCode.Jump or OpCode.Throw or OpCode.Return or OpCode.ThrowError)
                continue;

            if (next >= code.Length)
                return false;

            // The interpreter resumes the frame after a call that pushed a frame, a yield or an await
            if (IsFrameExit(op))
            {
                _isEntryPoint[next] = true;
            }

            pending.Push((next, after));
        }

        // The buffer is copied from the frame when the code is entered, and back when it leaves for a call that pushes a
        // frame: it saves the write barriers of the loops that stay in the compiled code. Elsewhere, the code writes most
        // slots once per copy, and the copies cost more than the write barriers. A loop with calls stays in the compiled code
        // when it calls built-ins and compiled functions, which is only known when it runs: its code counts the times it
        // leaves for the interpreter, and is replaced by the code that keeps the values in the frame when it often does.
        _countsExits = !hasLoopWithoutCall && hasLoopWithCall && !_key.KeepsValuesInFrame;
        if (!hasLoopWithoutCall && !_countsExits)
        {
            _bufferType = null;
            if (IsLeaf())
            {
                _isLeaf = true;
                AnalyzeDirtyValues();
            }
        }

        if (_bufferType is not null)
        {
            AnalyzeDirtyValues();
            if (_key.RegisterCount + _key.MaxStack <= MaxSlotLocals && !HasTemplate())
            {
                AnalyzeShadowValues();
            }
        }

        return true;
    }

    /// <summary>
    /// Gets whether the function builds a string from a template literal: the helpers read and write the slots in the buffer, so
    /// the values in separate locals would be copied to the buffer and back each time, which costs more than it saves.
    /// </summary>
    private bool HasTemplate()
    {
        for (var pc = 0; pc < _code.Length; pc++)
        {
            if (_depths[pc] >= 0 && (OpCode)_code[pc] is (OpCode.TemplateToString or OpCode.TemplateConcat))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets whether the function runs in the compiled code from its start to its return, without a loop: no call that pushes
    /// a frame, no handler, no instruction of the interpreter. The values are then in separate locals without a buffer: no
    /// code reads the frame of a function that throws and has no handler, except its position.
    /// </summary>
    private bool IsLeaf()
    {
        if (_key.Handlers.Length != 0 || _key.RegisterCount + _key.MaxStack > MaxSlotLocals)
            return false;

        for (var pc = 0; pc < _code.Length; pc++)
        {
            if (_depths[pc] < 0)
                continue;

            var op = (OpCode)_code[pc];
            var operand1 = pc + 1 < _code.Length ? _code[pc + 1] : 0;
            if (pc != 0 && _isEntryPoint[pc])
                return false;

            var isSupported = IsPure(op, pc, operand1) || IsInlineInstruction(op) || op switch
            {
                OpCode.Return or OpCode.LoadThis or OpCode.DefineField or OpCode.LoadArgumentsElement
                    or OpCode.RequireObjectCoercible or OpCode.RequireObjectCoercibleBase
                    or OpCode.PushScope or OpCode.CopyScope => true,
                OpCode.SuperCall => operand1 <= MaxInlineSuperCallArguments,
                OpCode.GetPrivate or OpCode.SetPrivate => operand1 >= 0,
                _ => false,
            };
            if (!isSupported)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Computes, at each instruction, the registers and the slots of the operand stack the compiled code may have written
    /// to the buffer since it was copied from the frame (a bit per register or slot; all of them when there are more than
    /// 64): the instructions of the interpreter copy them to the frame first. The compiled code copies the frame to the
    /// buffer at its entry points, and the registers after the instructions of the interpreter that write registers.
    /// </summary>
    private void AnalyzeDirtyValues()
    {
        var code = _code;
        var dirtyRegisters = new ulong[code.Length];
        var dirtyStack = new ulong[code.Length];
        var trackRegisters = _key.RegisterCount <= 64;
        var trackStack = _key.MaxStack <= 64;
        var pending = new Stack<int>();
        for (var pc = 0; pc < code.Length; pc++)
        {
            if (_depths[pc] >= 0)
            {
                pending.Push(pc);
            }
        }

        while (pending.TryPop(out var pc))
        {
            var op = (OpCode)code[pc];
            var operandCount = BytecodeBuilder.GetOperandCount(op);
            var registers = dirtyRegisters[pc];
            if (IsRegisterInstructionOfInterpreter(op))
            {
                registers = 0;
            }
            else if (op is OpCode.StoreLocal or OpCode.StoreLocalChecked or OpCode.IncrementLocal or OpCode.DecrementLocal)
            {
                registers |= trackRegisters ? 1UL << code[pc + 1] : ulong.MaxValue;
            }

            // An instruction writes the slots near the top of the stack: its results, and the operands it replaces (at most
            // 3 slots below the lower of the depths before and after it, as Rot3). The instructions of the interpreter copy
            // the slots to the frame, but count as written too: the analysis does not need to know which instructions the
            // compiled code runs.
            var depth = _depths[pc];
            var after = depth + BytecodeBuilder.GetStackEffect(op, operandCount > 0 ? code[pc + 1] : 0);
            var stack = dirtyStack[pc] | (trackStack ? GetSlotMask(Math.Max(0, Math.Min(depth, after) - 3), Math.Max(depth, after)) : ulong.MaxValue);

            if (IsJump(op))
            {
                Propagate(code[pc + 1]);
            }

            if (op is not (OpCode.Jump or OpCode.Throw or OpCode.Return or OpCode.ThrowError or OpCode.TailCallEval or OpCode.TailCallEvalSpread
                or OpCode.GeneratorStart or OpCode.Yield or OpCode.Await))
            {
                Propagate(pc + 1 + operandCount);
            }

            void Propagate(int target)
            {
                if ((uint)target < (uint)code.Length && _depths[target] >= 0
                    && ((dirtyRegisters[target] | registers) != dirtyRegisters[target] || (dirtyStack[target] | stack) != dirtyStack[target]))
                {
                    dirtyRegisters[target] |= registers;
                    dirtyStack[target] |= stack;
                    pending.Push(target);
                }
            }
        }

        _dirtyRegisters = dirtyRegisters;
        _dirtyStack = dirtyStack;
    }

    /// <summary>
    /// Computes, at each instruction, the registers and the slots of the operand stack whose locals may differ from the
    /// buffer, when the values are in separate locals: the .NET JIT keeps them in CPU registers, but the exception filter
    /// reads the buffer (a local used by a filter would stay in memory). The code copies these locals to the buffer before
    /// each instruction that is not pure (<see cref="IsPure"/>), the only ones that may throw; the copies of the frame
    /// write both.
    /// </summary>
    private void AnalyzeShadowValues()
    {
        var code = _code;
        var shadowRegisters = new ulong[code.Length];
        var shadowStack = new ulong[code.Length];
        var visited = new bool[code.Length];
        var pending = new Stack<int>();
        for (var pc = 0; pc < code.Length; pc++)
        {
            if (_depths[pc] >= 0)
            {
                pending.Push(pc);
            }
        }

        while (pending.TryPop(out var pc))
        {
            visited[pc] = true;
            var op = (OpCode)code[pc];
            var operandCount = BytecodeBuilder.GetOperandCount(op);
            var operand1 = operandCount > 0 ? code[pc + 1] : 0;
            var depth = _depths[pc];
            var (syncedRegisters, syncedStack) = GetShadowSync(pc, op, operand1, depth);
            var registers = shadowRegisters[pc] & ~syncedRegisters;
            var stack = shadowStack[pc] & ~syncedStack;
            if (op is OpCode.StoreLocal or OpCode.StoreLocalChecked or OpCode.IncrementLocal or OpCode.DecrementLocal)
            {
                registers |= 1UL << operand1;
            }

            var after = depth + BytecodeBuilder.GetStackEffect(op, operand1);
            stack |= GetWrittenSlots(op, depth, after);

            if (IsJump(op))
            {
                Propagate(operand1);
            }

            if (op is not (OpCode.Jump or OpCode.Throw or OpCode.Return or OpCode.ThrowError or OpCode.TailCallEval or OpCode.TailCallEvalSpread
                or OpCode.GeneratorStart or OpCode.Yield or OpCode.Await))
            {
                Propagate(pc + 1 + operandCount);
            }

            void Propagate(int target)
            {
                if ((uint)target < (uint)code.Length && _depths[target] >= 0
                    && (!visited[target] || (shadowRegisters[target] | registers) != shadowRegisters[target] || (shadowStack[target] | stack) != shadowStack[target]))
                {
                    shadowRegisters[target] |= registers;
                    shadowStack[target] |= stack;
                    pending.Push(target);
                }
            }
        }

        _shadowRegisters = shadowRegisters;
        _shadowStack = shadowStack;
    }

    /// <summary>
    /// The registers and the slots of the operand stack copied to the buffer before an instruction (when they changed): the
    /// values the frame needs when the instruction throws. The handler of the exception in the function (the first one
    /// whose range has the instruction, as <see cref="JsInterpreter"/> finds it) reads the registers and the slots below
    /// its depth; without a handler, the frame is discarded. The other instructions that are not pure (the instructions
    /// of the interpreter, the calls, the templates: they read the slots of the buffer) copy every value.
    /// </summary>
    private (ulong Registers, ulong Stack) GetShadowSync(int pc, OpCode op, int operand1, int depth)
    {
        if (IsPure(op, pc, operand1))
            return (0, 0);

        var allRegisters = GetSlotMask(0, _key.RegisterCount);
        if (!IsInlineInstruction(op))
            return (allRegisters, GetSlotMask(0, depth));

        var handler = ExceptionHandler.Find(_key.Handlers, pc);
        return handler >= 0 ? (allRegisters, GetSlotMask(0, Math.Clamp(_key.Handlers[handler].StackDepth, 0, depth))) : (0, 0);
    }

    /// <summary>The instructions the compiled code runs without the interpreter, and that do not read the buffer.</summary>
    private static bool IsInlineInstruction(OpCode op)
    {
        return op is OpCode.Add or OpCode.Subtract or OpCode.Multiply or OpCode.Divide or OpCode.Modulo
            or OpCode.LeftShift or OpCode.RightShift or OpCode.UnsignedRightShift or OpCode.BitwiseAnd or OpCode.BitwiseOr or OpCode.BitwiseXor
            or OpCode.BitwiseNot or OpCode.ToNumber or OpCode.Negate or OpCode.ToNumeric or OpCode.LogicalNot or OpCode.TypeOf
            or OpCode.Increment or OpCode.Decrement
            or OpCode.Equal or OpCode.NotEqual or OpCode.StrictEqual or OpCode.StrictNotEqual
            or OpCode.LessThan or OpCode.GreaterThan or OpCode.LessThanOrEqual or OpCode.GreaterThanOrEqual
            or OpCode.LoadLocalChecked or OpCode.StoreLocalChecked or OpCode.LoadContextChecked or OpCode.StoreContextChecked
            or OpCode.LoadGlobal or OpCode.StoreGlobal or OpCode.GetProperty or OpCode.SetProperty or OpCode.GetElement or OpCode.SetElement
            or OpCode.GetMethod or OpCode.ToPropertyKey or OpCode.InstanceOf or OpCode.NewObject or OpCode.NewArray or OpCode.ArrayAppend
            or OpCode.CreateClosure or OpCode.Jump
            or OpCode.LoadRestArguments or OpCode.CreateArguments or OpCode.CreateArgumentsForRead or OpCode.GetTemplateObject or OpCode.CreateRegExp
            or OpCode.LoadFunction or OpCode.LoadNewTarget or OpCode.LoadHomeObject or OpCode.LoadSuperBase or OpCode.GetSuperProperty
            or OpCode.InitializeInstanceElements or OpCode.BindThis or OpCode.SuperCallForward
            or OpCode.Rot4 or OpCode.In or OpCode.LoadGlobalOrUndefined or OpCode.DeleteProperty or OpCode.DeleteElement
            or OpCode.DefineFieldComputed or OpCode.DefineMethod or OpCode.CopyDataProperties or OpCode.ArrayAppendSpread
            or OpCode.ForInPrepare or OpCode.IteratorNextOrUndefined or OpCode.IteratorIsDone or OpCode.IteratorClose
            || BytecodeBuilder.IsCompareJump(op);
    }

    /// <summary>The slots of the operand stack an instruction may write (see <see cref="AnalyzeDirtyValues"/>), exactly for the frequent instructions.</summary>
    private static ulong GetWrittenSlots(OpCode op, int depth, int after)
    {
        return op switch
        {
            OpCode.PushUndefined or OpCode.PushNull or OpCode.PushTrue or OpCode.PushFalse or OpCode.PushHole or OpCode.PushInt or OpCode.PushConst
                or OpCode.Dup or OpCode.LoadLocal or OpCode.LoadLocalChecked or OpCode.LoadContext or OpCode.LoadContextChecked or OpCode.LoadGlobal
                or OpCode.LoadArgument or OpCode.LoadArgumentsLength or OpCode.LoadThis or OpCode.NewObject or OpCode.NewArray or OpCode.CreateClosure
                => GetSlotMask(depth, depth + 1),
            OpCode.Add or OpCode.Subtract or OpCode.Multiply or OpCode.Divide or OpCode.Modulo
                or OpCode.LeftShift or OpCode.RightShift or OpCode.UnsignedRightShift or OpCode.BitwiseAnd or OpCode.BitwiseOr or OpCode.BitwiseXor
                or OpCode.Equal or OpCode.NotEqual or OpCode.StrictEqual or OpCode.StrictNotEqual
                or OpCode.LessThan or OpCode.GreaterThan or OpCode.LessThanOrEqual or OpCode.GreaterThanOrEqual or OpCode.GetElement
                => GetSlotMask(depth - 2, depth - 1),
            OpCode.BitwiseNot or OpCode.ToNumber or OpCode.Negate or OpCode.ToNumeric or OpCode.LogicalNot or OpCode.TypeOf
                or OpCode.Increment or OpCode.Decrement or OpCode.GetProperty
                => GetSlotMask(depth - 1, depth),
            OpCode.Pop or OpCode.StoreLocal or OpCode.StoreLocalChecked or OpCode.IncrementLocal or OpCode.DecrementLocal or OpCode.StoreContext
                or OpCode.Jump or OpCode.JumpIfTrue or OpCode.JumpIfFalse or OpCode.JumpIfTrueKeep or OpCode.JumpIfFalseKeep
                or OpCode.JumpIfNullishKeep or OpCode.JumpIfNotNullishKeep or OpCode.JumpIfNotUndefinedKeep or OpCode.JumpIfUndefinedPop
                => 0,
            OpCode.Rot4 => GetSlotMask(depth - 4, depth),
            _ when BytecodeBuilder.IsCompareJump(op) => 0,
            _ => GetSlotMask(Math.Max(0, Math.Min(depth, after) - 3), Math.Max(depth, after)),
        };
    }

    /// <summary>The bits of the slots [<paramref name="start"/>, <paramref name="end"/>) (the slots are below 64).</summary>
    private static ulong GetSlotMask(int start, int end)
    {
        var mask = end >= 64 ? ulong.MaxValue : (1UL << end) - 1;
        return mask & ~((1UL << start) - 1);
    }

    /// <summary>Gets whether the instructions from <paramref name="start"/> to <paramref name="end"/> include one that leaves the compiled code for a new frame (a call, a yield, an await).</summary>
    private bool HasFrameExit(int start, int end)
    {
        for (var pc = start; pc <= end; pc += 1 + BytecodeBuilder.GetOperandCount((OpCode)_code[pc]))
        {
            if (IsFrameExit((OpCode)_code[pc]))
                return true;
        }

        return false;
    }

    /// <summary>Gets whether the instructions from <paramref name="start"/> to <paramref name="end"/> include one that suspends the frame: it leaves the compiled code each time.</summary>
    private bool HasSuspension(int start, int end)
    {
        for (var pc = start; pc <= end; pc += 1 + BytecodeBuilder.GetOperandCount((OpCode)_code[pc]))
        {
            if ((OpCode)_code[pc] is OpCode.GeneratorStart or OpCode.Yield or OpCode.Await)
                return true;
        }

        return false;
    }

    /// <summary>The instructions after which the interpreter resumes the frame: they push a frame, or suspend the running one.</summary>
    private static bool IsFrameExit(OpCode op)
    {
        return op is OpCode.Call or OpCode.TailCall or OpCode.TailCallEval or OpCode.CallSpread or OpCode.TailCallSpread or OpCode.TailCallEvalSpread
            or OpCode.New or OpCode.NewSpread or OpCode.GeneratorStart or OpCode.Yield or OpCode.Await;
    }

    /// <summary>The instructions of the interpreter (<see cref="JsInterpreter.ExecuteCold"/>) that read or write a register.</summary>
    private static bool IsRegisterInstructionOfInterpreter(OpCode op) => op is OpCode.SaveEnvironment or OpCode.RestoreEnvironment or OpCode.ThrowConstAssignLocal;

    private static bool IsJump(OpCode op)
    {
        return op is OpCode.Jump or OpCode.JumpIfTrue or OpCode.JumpIfFalse or OpCode.JumpIfTrueKeep or OpCode.JumpIfFalseKeep
            or OpCode.JumpIfNullishKeep or OpCode.JumpIfNotNullishKeep or OpCode.JumpIfNotUndefinedKeep or OpCode.JumpIfUndefinedPop
            or OpCode.IteratorNext or OpCode.IteratorStepFinish or OpCode.ForInNext or OpCode.AsyncDisposeNext
            || BytecodeBuilder.IsCompareJump(op);
    }

    /// <summary>The depth of the stack at the target of a jump (see BytecodeBuilder.EmitJump): the iteration jumps pop the value they would produce.</summary>
    private static int GetDepthAtTarget(OpCode op, int depthAfter)
    {
        return op is OpCode.IteratorNext or OpCode.ForInNext or OpCode.IteratorStepFinish or OpCode.JumpIfUndefinedPop or OpCode.AsyncDisposeNext ? depthAfter - 1 : depthAfter;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Code generation
    // ------------------------------------------------------------------------------------------------------------------

    [RequiresDynamicCode("The compiled code is a DynamicMethod")]
    private JitCode? Emit()
    {
        var method = new DynamicMethod("js:" + _key.Name, returnType: null, [typeof(Frame), typeof(JsEngine)], typeof(JitCompiler).Module, skipVisibility: true);
        _il = method.GetILGenerator(_code.Length * 16);
        _labels = new ILLabel[_code.Length];
        for (var pc = 0; pc < _code.Length; pc++)
        {
            if (_depths[pc] >= 0)
            {
                _labels[pc] = _il.DefineLabel();
            }
        }

        EmitPrologue();
        for (var pc = 0; pc < _code.Length; pc++)
        {
            if (_depths[pc] < 0)
                continue;

            _il.MarkLabel(_labels[pc]);
            EmitInstruction(pc, (OpCode)_code[pc], _depths[pc]);
        }

        EmitEpilogue();
        if (_il.ILOffset > MaxILSize)
            return null;

        return method.CreateDelegate<JitCode>();
    }

    private void EmitPrologue()
    {
        var il = _il;
        _values = il.DeclareLocal(typeof(JsValue[]));
        _stackBase = il.DeclareLocal(typeof(int));
        _registers = il.DeclareLocal(typeof(JsValue).MakeByRefType());
        _stack = il.DeclareLocal(typeof(JsValue).MakeByRefType());
        _constants = il.DeclareLocal(typeof(JsValue[]));
        _temp = il.DeclareLocal(typeof(int));
        _synced = il.DeclareLocal(typeof(int));
        _caches = il.DeclareLocal(typeof(PropertyCacheEntry[]));
        _object = il.DeclareLocal(typeof(JsObject));
        _entry = il.DeclareLocal(typeof(PropertyCacheEntry));
        _reference = il.DeclareLocal(typeof(JsValue).MakeByRefType());
        _return = il.DefineLabel();

        // values = frame.Values; stackBase = registerCount + frame.ArgumentCount (the operand stack is after the arguments)
        il.Emit(EmitOpCodes.Ldarg_0);
        il.Emit(EmitOpCodes.Call, FrameGetValues);
        il.Emit(EmitOpCodes.Stloc, _values);
        il.Emit(EmitOpCodes.Ldc_I4, _key.RegisterCount);
        il.Emit(EmitOpCodes.Ldarg_0);
        il.Emit(EmitOpCodes.Call, FrameGetArgumentCount);
        il.Emit(EmitOpCodes.Add);
        il.Emit(EmitOpCodes.Stloc, _stackBase);

        il.Emit(EmitOpCodes.Ldarg_0);
        il.Emit(EmitOpCodes.Call, FrameGetCode);
        il.Emit(EmitOpCodes.Call, TemplateGetConstants);
        il.Emit(EmitOpCodes.Stloc, _constants);

        il.Emit(EmitOpCodes.Ldarg_0);
        il.Emit(EmitOpCodes.Call, FrameGetCaches);
        il.Emit(EmitOpCodes.Stloc, _caches);

        if (_bufferType is not null)
        {
            // The registers and the stack are in a local buffer, copied from the frame (the slots are at constant offsets
            // of the local, so the .NET JIT knows the writes are not in the heap: no write barrier). The exception filter
            // copies them back to the frame.
            _buffer = il.DeclareLocal(_bufferType);
            if (_shadowRegisters is not null)
            {
                DeclareSlots();
            }

            il.BeginExceptionBlock();
        }
        else if (_isLeaf)
        {
            DeclareSlots();
        }
        else
        {
            // registers = ref values[0]; stack = ref values[stackBase]: the slots are at constant offsets of these references
            // (the values are never empty: a function has at least the slot of its return value)
            il.Emit(EmitOpCodes.Ldloc, _values);
            il.Emit(EmitOpCodes.Ldc_I4_0);
            il.Emit(EmitOpCodes.Ldelema, typeof(JsValue));
            il.Emit(EmitOpCodes.Stloc, _registers);
            il.Emit(EmitOpCodes.Ldloc, _registers);
            il.Emit(EmitOpCodes.Ldloc, _stackBase);
            il.Emit(EmitOpCodes.Ldc_I4, ValueSize);
            il.Emit(EmitOpCodes.Mul);
            il.Emit(EmitOpCodes.Add);
            il.Emit(EmitOpCodes.Stloc, _stack);
        }

        // Dispatch on the position of the frame: an entry point whose stack has the expected depth, or back to the interpreter
        var entryPoints = new List<int>();
        for (var pc = 0; pc < _code.Length; pc++)
        {
            if (_isEntryPoint[pc] && _depths[pc] >= 0)
            {
                entryPoints.Add(pc);
            }
        }

        il.Emit(EmitOpCodes.Ldarg_0);
        il.Emit(EmitOpCodes.Call, FrameGetPc);
        il.Emit(EmitOpCodes.Stloc, _temp);
        var exit = il.DefineLabel();
        var entryLabels = new ILLabel[entryPoints.Count];
        for (var i = 0; i < entryLabels.Length; i++)
        {
            entryLabels[i] = il.DefineLabel();
        }

        EmitDispatch(entryPoints, entryLabels, 0, entryPoints.Count - 1, exit);
        for (var i = 0; i < entryLabels.Length; i++)
        {
            var pc = entryPoints[i];
            il.MarkLabel(entryLabels[i]);
            var other = il.DefineLabel();
            il.Emit(EmitOpCodes.Ldarg_0);
            il.Emit(EmitOpCodes.Call, FrameGetSp);
            EmitAbsoluteIndex(_depths[pc]);
            il.Emit(EmitOpCodes.Bne_Un, other);
            EmitLoadRegisters();
            EmitLoadStack(_depths[pc]);
            il.Emit(EmitOpCodes.Br, _labels[pc]);
            il.MarkLabel(other);
            il.Emit(EmitOpCodes.Leave, _return);
        }

        il.MarkLabel(exit);
        il.Emit(EmitOpCodes.Leave, _return);
    }

    private void DeclareSlots()
    {
        _slots = new LocalBuilder[_key.RegisterCount + _key.MaxStack];
        for (var i = 0; i < _slots.Length; i++)
        {
            _slots[i] = _il.DeclareLocal(typeof(JsValue));
        }
    }

    /// <summary>The exception filter of the buffer (it copies the values to the frame and does not catch the exception), then the return.</summary>
    private void EmitEpilogue()
    {
        var il = _il;
        if (_buffer is not null)
        {
            il.BeginExceptFilterBlock();
            il.Emit(EmitOpCodes.Pop);
            il.Emit(EmitOpCodes.Ldloc, _values);
            il.Emit(EmitOpCodes.Ldloca, _buffer);
            EmitInt(_key.RegisterCount);
            il.Emit(EmitOpCodes.Ldloc, _stackBase);
            EmitInt(_key.MaxStack);
            il.Emit(EmitOpCodes.Ldloc, _synced);
            EmitCall(nameof(JsInterpreter.JitSpillFrameOnException));
            il.BeginCatchBlock(exceptionType: null);
            il.Emit(EmitOpCodes.Pop);
            il.Emit(EmitOpCodes.Rethrow);
            il.EndExceptionBlock();
        }

        il.MarkLabel(_return);
        il.Emit(EmitOpCodes.Ret);
    }

    /// <summary>Copies the registers of the frame to the buffer.</summary>
    private void EmitLoadRegisters()
    {
        if (!HasLocalValues || _key.RegisterCount == 0)
            return;

        if (_isLeaf)
        {
            // The only entry point is the start of the function: the registers of a frame are undefined, as the locals
            return;
        }

        if (_key.RegisterCount <= InlineCopyLimit)
        {
            for (var register = 0; register < _key.RegisterCount; register++)
            {
                EmitShadowReference(register);
                _il.Emit(EmitOpCodes.Ldloc, _values);
                EmitInt(register);
                _il.Emit(EmitOpCodes.Ldelem, typeof(JsValue));
                _il.Emit(EmitOpCodes.Stobj, typeof(JsValue));
            }
        }
        else
        {
            var il = _il;
            il.Emit(EmitOpCodes.Ldloc, _values);
            il.Emit(EmitOpCodes.Ldloca, _buffer!);
            EmitInt(_key.RegisterCount);
            EmitCall(nameof(JsInterpreter.JitLoadRegisters));
        }

        EmitLoadLocalsFromShadow(0, _key.RegisterCount);
    }

    /// <summary>Copies values of the buffer to their locals (when the values are in locals).</summary>
    private void EmitLoadLocalsFromShadow(int start, int count)
    {
        if (_slots is null)
            return;

        for (var index = start; index < start + count; index++)
        {
            EmitShadowReference(index);
            _il.Emit(EmitOpCodes.Ldobj, typeof(JsValue));
            _il.Emit(EmitOpCodes.Stloc, _slots[index]);
        }
    }

    /// <summary>Copies the locals that may differ from the buffer before the instruction at <paramref name="pc"/> to the buffer, which the exception filter copies to the frame.</summary>
    private void EmitSyncShadow(int pc, OpCode op, int operand1, int depth)
    {
        if (_slots is null || _isLeaf)
            return;

        var (registers, stack) = GetShadowSync(pc, op, operand1, depth);
        EmitSyncShadow(_shadowRegisters![pc] & registers, _shadowStack![pc] & stack);
    }

    private void EmitSyncShadow(ulong registers, ulong stack)
    {
        for (var mask = registers; mask != 0; mask &= mask - 1)
        {
            EmitSyncShadowValue(BitOperations.TrailingZeroCount(mask));
        }

        for (var mask = stack; mask != 0; mask &= mask - 1)
        {
            EmitSyncShadowValue(_key.RegisterCount + BitOperations.TrailingZeroCount(mask));
        }
    }

    private void EmitSyncShadowValue(int index)
    {
        EmitShadowReference(index);
        _il.Emit(EmitOpCodes.Ldloc, _slots![index]);
        _il.Emit(EmitOpCodes.Stobj, typeof(JsValue));
    }

    /// <summary>Copies the <paramref name="depth"/> slots of the operand stack of the frame to the buffer.</summary>
    private void EmitLoadStack(int depth)
    {
        if (!HasLocalValues || depth == 0)
            return;

        if (depth <= InlineCopyLimit)
        {
            for (var slot = 0; slot < depth; slot++)
            {
                EmitShadowReference(_key.RegisterCount + slot);
                _il.Emit(EmitOpCodes.Ldloc, _values);
                EmitAbsoluteIndex(slot);
                _il.Emit(EmitOpCodes.Ldelem, typeof(JsValue));
                _il.Emit(EmitOpCodes.Stobj, typeof(JsValue));
            }
        }
        else
        {
            var il = _il;
            il.Emit(EmitOpCodes.Ldloc, _values);
            il.Emit(EmitOpCodes.Ldloca, _buffer!);
            EmitInt(_key.RegisterCount);
            il.Emit(EmitOpCodes.Ldloc, _stackBase);
            EmitInt(depth);
            EmitCall(nameof(JsInterpreter.JitLoadStack));
        }

        EmitLoadLocalsFromShadow(_key.RegisterCount, depth);
    }

    /// <summary>
    /// Copies the registers (when <paramref name="registers"/>) and the slots of the operand stack below
    /// <paramref name="depth"/> written since the buffer was loaded to the frame, before the interpreter runs the
    /// instruction at <paramref name="pc"/>.
    /// </summary>
    private void EmitSpillFrame(int pc, bool registers, int depth)
    {
        if (!HasLocalValues)
            return;

        var dirtyRegisters = registers ? _dirtyRegisters[pc] : 0;
        var dirtyStack = depth == 0 ? 0 : _dirtyStack[pc] == ulong.MaxValue ? ulong.MaxValue : _dirtyStack[pc] & GetSlotMask(0, depth);
        if (dirtyRegisters == 0 && dirtyStack == 0)
            return;

        if (_slots is not null)
        {
            // The locals are at most MaxSlotLocals: every register and slot has a bit
            if (dirtyRegisters == ulong.MaxValue)
            {
                dirtyRegisters = GetSlotMask(0, _key.RegisterCount);
            }

            if (dirtyStack == ulong.MaxValue)
            {
                dirtyStack = GetSlotMask(0, depth);
            }

            for (var mask = dirtyRegisters; mask != 0; mask &= mask - 1)
            {
                EmitSpillSlot(BitOperations.TrailingZeroCount(mask), isRegister: true);
            }

            for (var mask = dirtyStack; mask != 0; mask &= mask - 1)
            {
                EmitSpillSlot(BitOperations.TrailingZeroCount(mask), isRegister: false);
            }

            return;
        }

        if (dirtyRegisters != ulong.MaxValue && dirtyStack != ulong.MaxValue && BitOperations.PopCount(dirtyRegisters) + BitOperations.PopCount(dirtyStack) <= InlineCopyLimit)
        {
            for (var mask = dirtyRegisters; mask != 0; mask &= mask - 1)
            {
                var register = BitOperations.TrailingZeroCount(mask);
                _il.Emit(EmitOpCodes.Ldloc, _values);
                EmitInt(register);
                _il.Emit(EmitOpCodes.Ldelema, typeof(JsValue));
                EmitStoreToHeap(() => EmitBufferReference(register));
            }

            for (var mask = dirtyStack; mask != 0; mask &= mask - 1)
            {
                var slot = BitOperations.TrailingZeroCount(mask);
                _il.Emit(EmitOpCodes.Ldloc, _values);
                EmitAbsoluteIndex(slot);
                _il.Emit(EmitOpCodes.Ldelema, typeof(JsValue));
                EmitStoreToHeap(() => EmitBufferReference(_key.RegisterCount + slot));
            }

            return;
        }

        var il = _il;
        il.Emit(EmitOpCodes.Ldloc, _values);
        il.Emit(EmitOpCodes.Ldloca, _buffer!);
        il.Emit(EmitOpCodes.Ldc_I8, (long)dirtyRegisters);
        il.Emit(EmitOpCodes.Ldc_I8, (long)dirtyStack);
        EmitInt(_key.RegisterCount);
        il.Emit(EmitOpCodes.Ldloc, _stackBase);
        EmitInt(depth);
        EmitCall(nameof(JsInterpreter.JitSpillFrame));
    }

    /// <summary>Copies a register or a slot of the operand stack of the locals to the frame.</summary>
    private void EmitSpillSlot(int index, bool isRegister)
    {
        _il.Emit(EmitOpCodes.Ldloc, _values);
        if (isRegister)
        {
            EmitInt(index);
        }
        else
        {
            EmitAbsoluteIndex(index);
        }

        _il.Emit(EmitOpCodes.Ldelema, typeof(JsValue));
        EmitStoreToHeap(() => EmitBufferReference(isRegister ? index : _key.RegisterCount + index));
    }

    /// <summary>Sets what the frame holds while an instruction of the interpreter runs (1: the stack, 2: the registers): the exception filter must not overwrite the values it wrote.</summary>
    private void EmitSetSynced(int synced)
    {
        if (!HasLocalValues)
            return;

        EmitInt(synced);
        _il.Emit(EmitOpCodes.Stloc, _synced);
    }

    /// <summary>A binary search of the position of the frame (in <see cref="_temp"/>) in the sorted entry points.</summary>
    private void EmitDispatch(List<int> entryPoints, ILLabel[] entryLabels, int low, int high, ILLabel exit)
    {
        var il = _il;
        if (high - low < 4)
        {
            for (var i = low; i <= high; i++)
            {
                il.Emit(EmitOpCodes.Ldloc, _temp);
                il.Emit(EmitOpCodes.Ldc_I4, entryPoints[i]);
                il.Emit(EmitOpCodes.Beq, entryLabels[i]);
            }

            il.Emit(EmitOpCodes.Br, exit);
            return;
        }

        var middle = (low + high) / 2;
        var lower = il.DefineLabel();
        il.Emit(EmitOpCodes.Ldloc, _temp);
        il.Emit(EmitOpCodes.Ldc_I4, entryPoints[middle]);
        il.Emit(EmitOpCodes.Blt, lower);
        EmitDispatch(entryPoints, entryLabels, middle, high, exit);
        il.MarkLabel(lower);
        EmitDispatch(entryPoints, entryLabels, low, middle - 1, exit);
    }

    private void EmitInstruction(int pc, OpCode op, int d)
    {
        var code = _code;
        var operand1 = pc + 1 < code.Length ? code[pc + 1] : 0;
        var operand2 = pc + 2 < code.Length ? code[pc + 2] : 0;
        var operand3 = pc + 3 < code.Length ? code[pc + 3] : 0;
        if (!IsPure(op, pc, operand1))
        {
            // The position of the running instruction: the handlers, the locations of the errors, the stack traces
            EmitSetPc(pc);
            EmitSyncShadow(pc, op, operand1, d);
        }

        if (TryEmitStoreToLocal(pc, op, operand1))
            return;

        switch (op)
        {
            // ---- Constants and stack ------------------------------------------------------------------------------
            case OpCode.PushUndefined:
                EmitSlot(d);
                _il.Emit(EmitOpCodes.Initobj, typeof(JsValue));
                break;
            case OpCode.PushNull:
                EmitStoreSlot(d, GetNull);
                break;
            case OpCode.PushTrue:
                EmitStoreSlot(d, GetTrue);
                break;
            case OpCode.PushFalse:
                EmitStoreSlot(d, GetFalse);
                break;
            case OpCode.PushHole:
                EmitStoreSlot(d, GetHole);
                break;
            case OpCode.PushInt:
                EmitSlot(d);
                _il.Emit(EmitOpCodes.Ldc_R8, (double)operand1);
                EmitStoreNumber();
                break;
            case OpCode.PushConst:
                EmitSlot(d);
                _il.Emit(EmitOpCodes.Ldloc, _constants);
                _il.Emit(EmitOpCodes.Ldc_I4, operand1);
                _il.Emit(EmitOpCodes.Ldelem, typeof(JsValue));
                EmitStore();
                break;
            case OpCode.Pop:
                break;
            case OpCode.Dup:
                EmitSlot(d);
                EmitSlotValue(d - 1);
                EmitStore();
                break;
            case OpCode.Dup2:
                EmitSlot(d);
                EmitSlotValue(d - 2);
                EmitStore();
                EmitSlot(d + 1);
                EmitSlotValue(d - 1);
                EmitStore();
                break;
            case OpCode.Swap:
                EmitSlot(d - 1);
                EmitSlot(d - 2);
                EmitCall(nameof(JsInterpreter.JitSwap));
                break;
            case OpCode.Rot3:
                EmitSlot(d - 3);
                EmitSlot(d - 2);
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitRot3));
                break;
            case OpCode.Rot4:
                EmitSlot(d - 4);
                EmitSlot(d - 3);
                EmitSlot(d - 2);
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitRot4));
                break;

            // ---- Registers and environments -----------------------------------------------------------------------
            case OpCode.LoadLocal:
                EmitCopyValue(() => EmitSlot(d), () => EmitRegister(operand1));
                break;
            case OpCode.LoadLocalChecked:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d);
                EmitRegisterValue(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitLoadChecked));
                break;
            case OpCode.StoreLocal:
                EmitCopyValue(() => EmitRegister(operand1), () => EmitSlot(d - 1));
                break;
            case OpCode.StoreLocalChecked:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitRegister(operand1);
                EmitSlotValue(d - 1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitStoreChecked));
                break;
            case OpCode.IncrementLocal:
            case OpCode.DecrementLocal:
                EmitRegister(operand1);
                EmitInt(op == OpCode.IncrementLocal ? 1 : -1);
                EmitCall(nameof(JsInterpreter.JitIncrementLocal));
                break;
            case OpCode.LoadContext:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitLoadContext));
                break;
            case OpCode.LoadContextChecked:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitInt(operand3);
                EmitCall(nameof(JsInterpreter.JitLoadContextChecked));
                break;
            case OpCode.StoreContext:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitStoreContext));
                break;
            case OpCode.StoreContextChecked:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitInt(operand3);
                EmitCall(nameof(JsInterpreter.JitStoreContextChecked));
                break;
            case OpCode.LoadGlobal:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitLoadGlobal));
                break;
            case OpCode.StoreGlobal:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitInt(operand3);
                EmitCall(nameof(JsInterpreter.JitStoreGlobal));
                break;
            case OpCode.PushScope:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitInt(operand1);
                EmitCall(nameof(JsInterpreter.JitPushScope));
                break;
            case OpCode.PopScope:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitCall(nameof(JsInterpreter.JitPopScope));
                break;
            case OpCode.CopyScope:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitCall(nameof(JsInterpreter.JitCopyScope));
                break;
            case OpCode.LoadArgument:
                _il.Emit(EmitOpCodes.Ldarg_0);
                _il.Emit(EmitOpCodes.Ldloc, _values);
                EmitSlot(d);
                EmitInt(operand1);
                EmitCall(nameof(JsInterpreter.JitLoadArgument));
                break;
            case OpCode.LoadArgumentsLength:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d);
                EmitCall(nameof(JsInterpreter.JitLoadArgumentsLength));
                break;
            case OpCode.LoadArgumentsElement:
                _il.Emit(EmitOpCodes.Ldarg_0);
                _il.Emit(EmitOpCodes.Ldloc, _values);
                EmitSlot(d - 1);
                EmitInt(operand1);
                EmitCall(nameof(JsInterpreter.JitLoadArgumentsElement));
                break;
            case OpCode.LoadThis:
                _il.Emit(EmitOpCodes.Ldarg_0);
                if (_slots is null)
                {
                    EmitSlot(d);
                    EmitCall(nameof(JsInterpreter.JitLoadThis));
                }
                else
                {
                    _il.Emit(EmitOpCodes.Ldfld, FrameThis);
                    _il.Emit(EmitOpCodes.Stloc, _slots[_key.RegisterCount + d]);
                    EmitThrowIfThisIsHole(d);
                }

                break;

            // ---- Operators ------------------------------------------------------------------------------------------
            case OpCode.Add:
                EmitArithmetic(d, op, EmitOpCodes.Add);
                break;
            case OpCode.Subtract:
                EmitArithmetic(d, op, EmitOpCodes.Sub);
                break;
            case OpCode.Multiply:
                EmitArithmetic(d, op, EmitOpCodes.Mul);
                break;
            case OpCode.Divide:
                EmitArithmetic(d, op, EmitOpCodes.Div);
                break;
            case OpCode.Modulo:
                EmitBinary(d, nameof(JsInterpreter.JitModulo));
                break;
            case OpCode.LeftShift:
            case OpCode.RightShift:
            case OpCode.UnsignedRightShift:
            case OpCode.BitwiseAnd:
            case OpCode.BitwiseOr:
            case OpCode.BitwiseXor:
                EmitSlot(d - 2);
                EmitSlotValue(d - 1);
                EmitInt((int)op);
                EmitCall(nameof(JsInterpreter.JitBitwise));
                break;
            case OpCode.BitwiseNot:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitBitwiseNot));
                break;
            case OpCode.ToNumber:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitToNumber));
                break;
            case OpCode.TemplateToString:
                EmitSlotRange(d - operand1 - 2);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitTemplateToString));
                EmitSlotRangeResult(d - operand1 - 2, operand1, 2);
                break;
            case OpCode.TemplateConcat:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotRange(d - operand1 - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitTemplateConcat));
                EmitSlotRangeResult(d - operand1 - 1, 0, 1);
                break;
            case OpCode.Equal:
            case OpCode.NotEqual:
                EmitSlot(d - 2);
                EmitSlotValue(d - 1);
                EmitInt(op == OpCode.NotEqual ? 1 : 0);
                EmitCall(nameof(JsInterpreter.JitEqual));
                break;
            case OpCode.StrictEqual:
            case OpCode.StrictNotEqual:
                EmitSlot(d - 2);
                EmitSlotValue(d - 1);
                EmitInt(op == OpCode.StrictNotEqual ? 1 : 0);
                EmitCall(nameof(JsInterpreter.JitStrictEqual));
                break;
            case OpCode.LessThan:
                EmitBinary(d, nameof(JsInterpreter.JitLessThan));
                break;
            case OpCode.GreaterThan:
                EmitBinary(d, nameof(JsInterpreter.JitGreaterThan));
                break;
            case OpCode.LessThanOrEqual:
                EmitBinary(d, nameof(JsInterpreter.JitLessThanOrEqual));
                break;
            case OpCode.GreaterThanOrEqual:
                EmitBinary(d, nameof(JsInterpreter.JitGreaterThanOrEqual));
                break;
            case OpCode.Negate:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitNegate));
                break;
            case OpCode.ToNumeric:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitToNumeric));
                break;
            case OpCode.LogicalNot:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitLogicalNot));
                break;
            case OpCode.TypeOf:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitTypeOf));
                break;
            case OpCode.Increment:
            case OpCode.Decrement:
                EmitSlot(d - 1);
                EmitInt(op == OpCode.Increment ? 1 : -1);
                EmitCall(nameof(JsInterpreter.JitIncrement));
                break;

            // ---- Control flow ---------------------------------------------------------------------------------------
            case OpCode.Jump:
                EmitJump(pc, operand1);
                break;
            case OpCode.JumpIfTrue:
            case OpCode.JumpIfFalse:
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitToBoolean));
                EmitConditionalJump(pc, operand1, jumpIfTrue: op == OpCode.JumpIfTrue);
                break;
            case OpCode.JumpIfTrueKeep:
            case OpCode.JumpIfFalseKeep:
                // As in the interpreter, not a loop: no check of the limits
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitToBoolean));
                _il.Emit(op == OpCode.JumpIfTrueKeep ? EmitOpCodes.Brtrue : EmitOpCodes.Brfalse, _labels[operand1]);
                break;
            case OpCode.JumpIfNullishKeep:
            case OpCode.JumpIfNotNullishKeep:
                // Optional chains and ??: as in the interpreter, not a loop (no check of the limits)
                EmitSlot(d - 1);
                _il.Emit(EmitOpCodes.Call, GetIsNullOrUndefined);
                _il.Emit(op == OpCode.JumpIfNullishKeep ? EmitOpCodes.Brtrue : EmitOpCodes.Brfalse, _labels[operand1]);
                break;
            case OpCode.JumpIfNotUndefinedKeep:
            case OpCode.JumpIfUndefinedPop:
                // Default values: JumpIfUndefinedPop pops the value when it jumps (the depth at its target is one less)
                EmitSlot(d - 1);
                _il.Emit(EmitOpCodes.Call, GetIsUndefined);
                _il.Emit(op == OpCode.JumpIfUndefinedPop ? EmitOpCodes.Brtrue : EmitOpCodes.Brfalse, _labels[operand1]);
                break;
            case >= OpCode.JumpIfLessThan and <= OpCode.JumpIfStrictNotEqual:
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitInt((int)op);
                EmitCall(nameof(JsInterpreter.JitCompareJump));
                EmitConditionalJump(pc, operand1, jumpIfTrue: true);
                break;

            // ---- Objects and properties -------------------------------------------------------------------------------
            case OpCode.NewObject:
                EmitLoadFrameValue(nameof(JsInterpreter.JitNewObject), d, operand1);
                break;
            case OpCode.NewArray:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d);
                EmitCall(nameof(JsInterpreter.JitNewArray));
                break;
            case OpCode.ArrayAppend:
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitArrayAppend));
                break;
            case OpCode.NewArgumentList:
                EmitSlot(d);
                EmitCall(nameof(JsInterpreter.JitNewArgumentList));
                break;
            case OpCode.ArgumentListAppend:
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitArgumentListAppend));
                break;
            case OpCode.GetProperty:
                EmitGetProperty(pc, d, operand1, operand2);
                break;
            case OpCode.GetMethod:
                // object -> function object
                if (_slots is null)
                {
                    _il.Emit(EmitOpCodes.Ldarg_0);
                    EmitSlot(d - 1);
                    EmitSlot(d);
                    EmitInt(operand1);
                    EmitInt(operand2);
                    EmitCall(nameof(JsInterpreter.JitGetMethod));
                    EmitExitIfFalse(pc, d);
                    break;
                }

                EmitExitIfNullish(pc, d);
                EmitCopyValue(() => EmitSlot(d), () => EmitSlot(d - 1));
                EmitGetPropertyCall(d, operand1, operand2);
                break;
            case OpCode.SetProperty:
                EmitSetProperty(d, operand1, operand2);
                break;
            case OpCode.GetElement:
                EmitSlot(d - 2);
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitCall(nameof(JsInterpreter.JitGetElement));
                EmitStore();
                break;
            case OpCode.SetElement:
                EmitSlot(d - 3);
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 3);
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitSetElement));
                EmitStore();
                break;
            case OpCode.ToPropertyKey:
                EmitSlot(d - 1);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitToPropertyKey));
                EmitStore();
                break;
            case OpCode.RequireObjectCoercible:
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitRequireObjectCoercible));
                break;
            case OpCode.RequireObjectCoercibleBase:
                EmitSlotValue(d - 2);
                EmitCall(nameof(JsInterpreter.JitRequireObjectCoercibleBase));
                break;
            case OpCode.GetPrivate when operand1 >= 0:
                // The private name is in an environment (a negative depth: it is on the stack, the interpreter runs the instruction)
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitGetPrivate));
                break;
            case OpCode.SetPrivate when operand1 >= 0:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d - 2);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitSetPrivate));
                break;
            case OpCode.InstanceOf:
                EmitSlot(d - 2);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitInstanceOf));
                break;
            case OpCode.DefineField:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitDefineField));
                break;

            // ---- Iteration -----------------------------------------------------------------------------------------------
            case OpCode.GetIterator:
                EmitSlot(d - 1);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitGetIterator));
                EmitStore();
                break;
            case OpCode.IteratorNext:
                // The value replaces the record, or the record is popped and the loop ends
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d - 1);
                EmitAbsoluteIndex(d);
                EmitCall(nameof(JsInterpreter.JitIteratorNext));
                EmitConditionalJump(pc, operand1, jumpIfTrue: false);
                break;

            // ---- Calls --------------------------------------------------------------------------------------------------
            case OpCode.Call:
            case OpCode.TailCall:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotRange(d - operand1 - 2);
                EmitInt(operand1);
                EmitAbsoluteIndex(d - operand1 - 2);
                EmitCall(op != OpCode.Call ? nameof(JsInterpreter.JitTailCall) : _code.Length <= MaxInlineCallCodeLength ? nameof(JsInterpreter.JitCall) : nameof(JsInterpreter.JitCallNotInlined));
                EmitExitIfFalse(pc, d, calleeDepth: d - operand1 - 2);
                EmitSlotRangeResult(d - operand1 - 2, 0, 1);
                break;
            case OpCode.CallSpread:
            case OpCode.TailCallSpread:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotRange(d - 3);
                EmitAbsoluteIndex(d - 3);
                EmitCall(nameof(JsInterpreter.JitCallSpread));
                EmitExitIfFalse(pc, d, calleeDepth: d - 3);
                EmitSlotRangeResult(d - 3, 0, 1);
                break;
            case OpCode.New:
            case OpCode.NewSpread:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotRange(op == OpCode.New ? d - operand1 - 1 : d - 2);
                EmitInt(op == OpCode.New ? operand1 : 0);
                EmitInt(op == OpCode.New ? 0 : 1);
                EmitAbsoluteIndex(op == OpCode.New ? d - operand1 - 1 : d - 2);
                EmitCall(nameof(JsInterpreter.JitNew));
                EmitExitIfFalse(pc, d, calleeDepth: op == OpCode.New ? d - operand1 - 1 : d - 2);
                EmitSlotRangeResult(op == OpCode.New ? d - operand1 - 1 : d - 2, 0, 1);
                break;
            case OpCode.CreateClosure:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d);
                EmitInt(operand1);
                EmitCall(nameof(JsInterpreter.JitCreateClosure));
                break;

            // ---- The values of the frame, and super -----------------------------------------------------------------
            case OpCode.LoadRestArguments:
                EmitLoadFrameValue(nameof(JsInterpreter.JitLoadRestArguments), d, operand1);
                break;
            case OpCode.CreateArguments:
                EmitLoadFrameValue(nameof(JsInterpreter.JitCreateArguments), d, operand1);
                break;
            case OpCode.CreateArgumentsForRead:
                EmitLoadFrameValue(nameof(JsInterpreter.JitCreateArgumentsForRead), d, operand1);
                break;
            case OpCode.GetTemplateObject:
                EmitLoadFrameValue(nameof(JsInterpreter.JitGetTemplateObject), d, operand1);
                break;
            case OpCode.CreateRegExp:
                EmitLoadFrameValue(nameof(JsInterpreter.JitCreateRegExp), d, operand1);
                break;
            case OpCode.LoadFunction:
                EmitLoadFrameValue(nameof(JsInterpreter.JitLoadFunction), d, operand: null);
                break;
            case OpCode.LoadNewTarget:
                EmitLoadFrameValue(nameof(JsInterpreter.JitLoadNewTarget), d, operand: null);
                break;
            case OpCode.LoadHomeObject:
                EmitLoadFrameValue(nameof(JsInterpreter.JitLoadHomeObject), d, operand: null);
                break;
            case OpCode.LoadSuperBase:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitLoadSuperBase));
                break;
            case OpCode.GetSuperProperty:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d - 2);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitCall(nameof(JsInterpreter.JitGetSuperProperty));
                break;
            case OpCode.InitializeInstanceElements:
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitInitializeInstanceElements));
                break;
            case OpCode.BindThis:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitBindThis));
                break;
            case OpCode.SuperCallForward:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d - 2);
                EmitSlotValue(d - 1);
                EmitAbsoluteIndex(d - 2);
                EmitCall(nameof(JsInterpreter.JitSuperCallForward));
                break;
            case OpCode.SuperCall when operand1 <= MaxInlineSuperCallArguments:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d - operand1 - 2);
                for (var i = 0; i <= MaxInlineSuperCallArguments; i++)
                {
                    // new.target, then the arguments (new.target again for those that are missing: they are not used)
                    EmitSlotValue(d - operand1 - 1 + (i <= operand1 ? i : 0));
                }

                EmitInt(operand1);
                EmitAbsoluteIndex(d - operand1 - 2);
                EmitCall(nameof(JsInterpreter.JitSuperCall));
                break;

            // ---- Properties, iterations and destructuring --------------------------------------------------------------
            case OpCode.In:
                EmitBinary(d, nameof(JsInterpreter.JitIn));
                break;
            case OpCode.LoadGlobalOrUndefined:
                EmitLoadFrameValue(nameof(JsInterpreter.JitLoadGlobalOrUndefined), d, operand1);
                break;
            case OpCode.DeleteProperty:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlot(d - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitDeleteProperty));
                break;
            case OpCode.DeleteElement:
                EmitSlot(d - 2);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitCall(nameof(JsInterpreter.JitDeleteElement));
                break;
            case OpCode.DefineFieldComputed:
                EmitSlotValue(d - 3);
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitDefineFieldComputed));
                break;
            case OpCode.DefineMethod:
                EmitSlotValue(d - 3);
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitInt(operand1);
                EmitInt(operand2);
                EmitCall(nameof(JsInterpreter.JitDefineMethod));
                break;
            case OpCode.CopyDataProperties:
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitCall(nameof(JsInterpreter.JitCopyDataProperties));
                break;
            case OpCode.ArrayAppendSpread:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 2);
                EmitSlotValue(d - 1);
                EmitAbsoluteIndex(d - 1);
                EmitCall(nameof(JsInterpreter.JitArrayAppendSpread));
                break;
            case OpCode.ForInPrepare:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitForInPrepare));
                break;
            case OpCode.ForInNext:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitForInNext));
                EmitConditionalJump(pc, operand1, jumpIfTrue: false);
                break;
            case OpCode.IteratorNextOrUndefined:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitIteratorNextOrUndefined));
                break;
            case OpCode.IteratorIsDone:
                EmitSlot(d - 1);
                EmitCall(nameof(JsInterpreter.JitIteratorIsDone));
                break;
            case OpCode.IteratorClose:
                _il.Emit(EmitOpCodes.Ldarg_0);
                EmitSlotValue(d - 1);
                EmitAbsoluteIndex(d - 1);
                EmitCall(nameof(JsInterpreter.JitIteratorClose));
                break;

            // ---- The instructions of the interpreter: they change the running frame, or suspend it ---------------------
            case OpCode.Throw:
            case OpCode.Return:
            case OpCode.TailCallEval:
            case OpCode.TailCallEvalSpread:
            case OpCode.GeneratorStart:
            case OpCode.Yield:
            case OpCode.Await:
                EmitExit(pc, d);
                break;

            default:
                EmitCold(pc, op, d, operand1);
                break;
        }
    }

    /// <summary>
    /// A constant or a register pushed, then stored to a register by the next instruction (e.g. the initialization of the
    /// bindings with a TDZ, <c>let x = 0</c>): the value is written to the register, and the code continues after the
    /// store. The slot of the stack is not written (a write barrier of the GC when the stack is in the frame). The code of
    /// the store stays for the jumps to it.
    /// </summary>
    private bool TryEmitStoreToLocal(int pc, OpCode op, int operand1)
    {
        if (op is not (OpCode.PushUndefined or OpCode.PushNull or OpCode.PushTrue or OpCode.PushFalse or OpCode.PushHole or OpCode.PushInt or OpCode.PushConst or OpCode.LoadLocal))
            return false;

        var code = _code;
        var store = pc + 1 + BytecodeBuilder.GetOperandCount(op);
        if (store + 1 >= code.Length || (OpCode)code[store] != OpCode.StoreLocal)
            return false;

        var next = store + 1 + BytecodeBuilder.GetOperandCount(OpCode.StoreLocal);
        if (next >= code.Length || _depths[next] < 0)
            return false;

        var register = code[store + 1];
        switch (op)
        {
            case OpCode.PushUndefined:
                EmitRegister(register);
                _il.Emit(EmitOpCodes.Initobj, typeof(JsValue));
                break;
            case OpCode.PushInt:
                EmitRegister(register);
                _il.Emit(EmitOpCodes.Ldc_R8, (double)operand1);
                _il.Emit(EmitOpCodes.Call, StoreNumber);
                break;
            case OpCode.PushConst:
                EmitRegister(register);
                _il.Emit(EmitOpCodes.Ldloc, _constants);
                _il.Emit(EmitOpCodes.Ldc_I4, operand1);
                _il.Emit(EmitOpCodes.Ldelem, typeof(JsValue));
                EmitCopy();
                break;
            case OpCode.LoadLocal:
                EmitCopyValue(() => EmitRegister(register), () => EmitRegister(operand1));
                break;
            default:
                EmitRegister(register);
                _il.Emit(EmitOpCodes.Call, op switch
                {
                    OpCode.PushNull => GetNull,
                    OpCode.PushTrue => GetTrue,
                    OpCode.PushFalse => GetFalse,
                    _ => GetHole,
                });
                EmitCopy();
                break;
        }

        _il.Emit(EmitOpCodes.Br, _labels[next]);
        return true;
    }

    /// <summary>Whether an instruction cannot throw, call code or observe the position of the frame (the position is not set before it).</summary>
    private static bool IsPure(OpCode op, int pc, int operand1)
    {
        return op is OpCode.PushUndefined or OpCode.PushNull or OpCode.PushTrue or OpCode.PushFalse or OpCode.PushInt or OpCode.PushConst or OpCode.PushHole
            or OpCode.Pop or OpCode.Dup or OpCode.Dup2 or OpCode.Swap or OpCode.Rot3
            or OpCode.LoadLocal or OpCode.StoreLocal or OpCode.LoadContext or OpCode.StoreContext
            or OpCode.LoadArgument or OpCode.LoadArgumentsLength or OpCode.PopScope
            or OpCode.JumpIfTrue or OpCode.JumpIfFalse or OpCode.JumpIfTrueKeep or OpCode.JumpIfFalseKeep
            or OpCode.JumpIfNullishKeep or OpCode.JumpIfNotNullishKeep or OpCode.JumpIfNotUndefinedKeep or OpCode.JumpIfUndefinedPop
            || (op == OpCode.Jump && operand1 > pc);
    }

    /// <summary>An instruction of <see cref="JsInterpreter.JitExecuteCold"/>: the compiled code continues at the next instruction (or the target of a jump) when the position and the depth of the stack are the expected ones.</summary>
    private void EmitCold(int pc, OpCode op, int d, int operand1)
    {
        // The instruction reads and writes the stack of the frame (and its registers for a few instructions)
        var il = _il;
        var registers = IsRegisterInstructionOfInterpreter(op);
        var operandCount = BytecodeBuilder.GetOperandCount(op);
        var after = d + BytecodeBuilder.GetStackEffect(op, operandCount > 0 ? operand1 : 0);
        EmitSpillFrame(pc, registers, d);
        EmitSetSynced(registers ? 3 : 1);
        il.Emit(EmitOpCodes.Ldarg_0);
        EmitInt((int)op);
        EmitAbsoluteIndex(d);
        EmitCall(nameof(JsInterpreter.JitExecuteCold));
        il.Emit(EmitOpCodes.Stloc, _temp);
        if (registers)
        {
            EmitLoadRegisters();
        }

        EmitLoadStack(Math.Max(after, 0));
        EmitSetSynced(0);

        var next = pc + 1 + operandCount;
        if (op is not OpCode.ThrowError && next < _code.Length && _depths[next] == after)
        {
            EmitContinueIf(next, after);
        }

        if (IsJump(op) && (uint)operand1 < (uint)_code.Length && _depths[operand1] == GetDepthAtTarget(op, after))
        {
            EmitContinueIf(operand1, _depths[operand1]);
        }

        // Not the expected state: the interpreter continues from the position set by the instruction, with the registers
        // of the buffer (the instruction wrote the stack of the frame)
        EmitSpillFrame(pc, registers: !registers, depth: 0);
        il.Emit(EmitOpCodes.Ldarg_0);
        il.Emit(EmitOpCodes.Ldloc, _temp);
        il.Emit(EmitOpCodes.Stfld, FrameSp);
        il.Emit(EmitOpCodes.Leave, _return);
    }

    /// <summary>Continues at an instruction when the position of the frame is this instruction and the stack pointer (in <see cref="_temp"/>) has its depth.</summary>
    private void EmitContinueIf(int target, int depth)
    {
        var il = _il;
        var skip = il.DefineLabel();
        il.Emit(EmitOpCodes.Ldarg_0);
        il.Emit(EmitOpCodes.Call, FrameGetPc);
        EmitInt(target);
        il.Emit(EmitOpCodes.Bne_Un, skip);
        il.Emit(EmitOpCodes.Ldloc, _temp);
        EmitAbsoluteIndex(depth);
        il.Emit(EmitOpCodes.Beq, _labels[target]);
        il.MarkLabel(skip);
    }

    /// <summary>A helper that writes a value of the frame to the next slot of the operand stack.</summary>
    private void EmitLoadFrameValue(string helper, int d, int? operand)
    {
        _il.Emit(EmitOpCodes.Ldarg_0);
        EmitSlot(d);
        if (operand is { } value)
        {
            EmitInt(value);
        }

        EmitCall(helper);
    }

    private void EmitBinary(int d, string helper)
    {
        EmitSlot(d - 2);
        EmitSlotValue(d - 1);
        EmitCall(helper);
    }

    private void EmitJump(int pc, int target)
    {
        if (target <= pc)
        {
            // A loop: the limits of the script are checked as in the interpreter
            EmitCountInterruptPoint();
        }

        _il.Emit(EmitOpCodes.Br, _labels[target]);
    }

    private void EmitConditionalJump(int pc, int target, bool jumpIfTrue)
    {
        if (target > pc)
        {
            _il.Emit(jumpIfTrue ? EmitOpCodes.Brtrue : EmitOpCodes.Brfalse, _labels[target]);
            return;
        }

        var skip = _il.DefineLabel();
        _il.Emit(jumpIfTrue ? EmitOpCodes.Brfalse : EmitOpCodes.Brtrue, skip);
        EmitSetPc(pc);
        EmitCountInterruptPoint();
        _il.Emit(EmitOpCodes.Br, _labels[target]);
        _il.MarkLabel(skip);
    }

    private void EmitCountInterruptPoint()
    {
        if (_slots is null)
        {
            _il.Emit(EmitOpCodes.Ldarg_1);
            _il.Emit(EmitOpCodes.Call, CountInterruptPoint);
            return;
        }

        // The check of the limits may throw: the buffer gets the values of the locals first
        var skip = _il.DefineLabel();
        _il.Emit(EmitOpCodes.Ldarg_1);
        _il.Emit(EmitOpCodes.Call, CountInterruptPointIsDue);
        _il.Emit(EmitOpCodes.Brfalse, skip);
        EmitSyncShadow(GetSlotMask(0, _key.RegisterCount), GetSlotMask(0, _key.MaxStack));
        _il.Emit(EmitOpCodes.Ldarg_1);
        _il.Emit(EmitOpCodes.Callvirt, CheckInterrupt);
        _il.MarkLabel(skip);
    }

    /// <summary>Leaves the instruction to the interpreter when the helper returned false.</summary>
    private void EmitExitIfFalse(int pc, int d, int calleeDepth = -1)
    {
        var next = _il.DefineLabel();
        _il.Emit(EmitOpCodes.Brtrue, next);
        EmitExit(pc, d, calleeDepth);
        _il.MarkLabel(next);
    }

    /// <summary>
    /// Leaves the instruction to the interpreter: its position, and the stack pointer before it. The slot at
    /// <paramref name="calleeDepth"/> is the callee of a call, whose helper can have replaced it by an error.
    /// </summary>
    private void EmitExit(int pc, int d, int calleeDepth = -1)
    {
        if (_countsExits && (OpCode)_code[pc] != OpCode.Return)
        {
            _il.Emit(EmitOpCodes.Ldarg_0);
            _il.Emit(EmitOpCodes.Ldarg_1);
            EmitCall(nameof(JsInterpreter.JitCountExit));
        }

        // The interpreter reads the result of a return, and the whole frame after the other instructions
        EmitSpillFrame(pc, registers: (OpCode)_code[pc] != OpCode.Return, d);
        if (calleeDepth >= 0 && HasLocalValues)
        {
            _il.Emit(EmitOpCodes.Ldarg_0);
            EmitSlotRange(calleeDepth);
            EmitAbsoluteIndex(calleeDepth);
            EmitCall(nameof(JsInterpreter.JitSpillCallee));
        }

        EmitSetPc(pc);
        _il.Emit(EmitOpCodes.Ldarg_0);
        EmitAbsoluteIndex(d);
        _il.Emit(EmitOpCodes.Stfld, FrameSp);
        _il.Emit(EmitOpCodes.Leave, _return);
    }

    private void EmitSetPc(int pc)
    {
        _il.Emit(EmitOpCodes.Ldarg_0);
        EmitInt(pc);
        _il.Emit(EmitOpCodes.Stfld, FramePc);
    }

    private void EmitInt(int value) => _il.Emit(EmitOpCodes.Ldc_I4, value);

    /// <summary>The index in the values of the frame of a slot of the operand stack.</summary>
    private void EmitAbsoluteIndex(int depth)
    {
        _il.Emit(EmitOpCodes.Ldloc, _stackBase);
        if (depth != 0)
        {
            EmitInt(depth);
            _il.Emit(EmitOpCodes.Add);
        }
    }

    /// <summary>A reference to a slot of the operand stack (the depth is checked by the analysis: it is below the size of the stack).</summary>
    private void EmitSlot(int depth)
    {
        if (HasLocalValues)
        {
            EmitBufferReference(_key.RegisterCount + depth);
        }
        else
        {
            EmitReference(_stack, depth);
        }
    }

    /// <summary>
    /// A reference to the first of consecutive slots of the operand stack, for a helper that reads them as a span: the slots
    /// of the buffer when the values are in separate locals (the buffer has their values before an instruction that is not
    /// pure, see <see cref="EmitSyncShadow(int, OpCode, int, int)"/>), and <see cref="EmitSlotRangeResult"/> copies the results to the locals.
    /// </summary>
    private void EmitSlotRange(int depth)
    {
        if (_slots is null)
        {
            EmitSlot(depth);
        }
        else
        {
            EmitShadowReference(_key.RegisterCount + depth);
        }
    }

    /// <summary>Copies the slots written by a helper that received <see cref="EmitSlotRange"/> to the locals: <paramref name="count"/> slots from the <paramref name="offset"/>th one.</summary>
    private void EmitSlotRangeResult(int depth, int offset, int count) => EmitLoadLocalsFromShadow(_key.RegisterCount + depth + offset, count);

    private void EmitSlotValue(int depth)
    {
        EmitSlot(depth);
        _il.Emit(EmitOpCodes.Ldobj, typeof(JsValue));
    }

    /// <summary>
    /// Stores the value on the evaluation stack to the slot below it: a store to the local buffer (the .NET JIT knows it
    /// is not in the heap: no write barrier), or <see cref="JsValue.Store"/> to the frame (no write barrier when the cell
    /// does not change).
    /// </summary>
    private void EmitStore()
    {
        if (HasLocalValues)
        {
            _il.Emit(EmitOpCodes.Stobj, typeof(JsValue));
        }
        else
        {
            _il.Emit(EmitOpCodes.Call, Store);
        }
    }

    /// <summary>
    /// Stores the value of a slot (on the evaluation stack) to the slot below it with <see cref="JsValue.Store"/>, also in the
    /// local buffer: it reads the fields one by one. The arithmetic writes only the number of their slot, and a copy of the
    /// whole value reads it with a single 16-byte load, which the CPU cannot forward from these stores (a stall on each
    /// iteration of the loops). Skipping the store of the cell when it does not change also keeps it out of the loops.
    /// </summary>
    private void EmitCopy() => _il.Emit(EmitOpCodes.Call, Store);

    /// <summary><see cref="JsValue.Store"/> from a reference to the reference on the evaluation stack (in the heap): the cell is written only when it changes.</summary>
    private void EmitStoreToHeap(Action emitSource)
    {
        var il = _il;
        var sameCell = il.DefineLabel();
        il.Emit(EmitOpCodes.Stloc, _reference);
        il.Emit(EmitOpCodes.Ldloc, _reference);
        il.Emit(EmitOpCodes.Ldfld, ValueCell);
        emitSource();
        il.Emit(EmitOpCodes.Ldfld, ValueCell);
        il.Emit(EmitOpCodes.Beq, sameCell);
        il.Emit(EmitOpCodes.Ldloc, _reference);
        emitSource();
        il.Emit(EmitOpCodes.Ldfld, ValueCell);
        il.Emit(EmitOpCodes.Stfld, ValueCell);
        il.MarkLabel(sameCell);
        il.Emit(EmitOpCodes.Ldloc, _reference);
        emitSource();
        il.Emit(EmitOpCodes.Ldfld, ValueNumber);
        il.Emit(EmitOpCodes.Stfld, ValueNumber);
    }

    /// <summary>
    /// Sets <see cref="_reference"/> to the own data property of the object of a slot that the first entry of the inline cache
    /// describes (the first case of <see cref="JsInterpreter.GetProperty"/> and <see cref="JsInterpreter.SetProperty"/>), or jumps to <paramref name="miss"/>.
    /// </summary>
    private void EmitCachedPropertyReference(int depth, int cache, ILLabel miss)
    {
        var il = _il;
        EmitSlot(depth);
        il.Emit(EmitOpCodes.Ldfld, ValueCell);
        il.Emit(EmitOpCodes.Isinst, typeof(JsObject));
        il.Emit(EmitOpCodes.Stloc, _object);
        il.Emit(EmitOpCodes.Ldloc, _object);
        il.Emit(EmitOpCodes.Brfalse, miss);
        il.Emit(EmitOpCodes.Ldloc, _caches);
        EmitInt(cache);
        il.Emit(EmitOpCodes.Ldelem_Ref);
        il.Emit(EmitOpCodes.Stloc, _entry);
        il.Emit(EmitOpCodes.Ldloc, _entry);
        il.Emit(EmitOpCodes.Brfalse, miss);
        il.Emit(EmitOpCodes.Ldloc, _object);
        il.Emit(EmitOpCodes.Call, ObjectGetMap);
        il.Emit(EmitOpCodes.Ldloc, _entry);
        il.Emit(EmitOpCodes.Call, EntryGetMap);
        il.Emit(EmitOpCodes.Bne_Un, miss);
        il.Emit(EmitOpCodes.Ldloc, _entry);
        il.Emit(EmitOpCodes.Call, EntryGetKind);
        EmitInt((int)PropertyCacheKind.OwnSlot);
        il.Emit(EmitOpCodes.Bne_Un, miss);
        il.Emit(EmitOpCodes.Ldloc, _object);
        il.Emit(EmitOpCodes.Call, ObjectGetSlots);
        il.Emit(EmitOpCodes.Ldloc, _entry);
        il.Emit(EmitOpCodes.Call, EntryGetPosition);
        il.Emit(EmitOpCodes.Ldelema, typeof(JsValue));
        il.Emit(EmitOpCodes.Stloc, _reference);
    }

    /// <summary>object -> value, or leaves the instruction to the interpreter when the object is null or undefined (it throws the TypeError).</summary>
    private void EmitGetProperty(int pc, int d, int name, int cache)
    {
        var il = _il;
        var miss = il.DefineLabel();
        var end = il.DefineLabel();
        EmitCachedPropertyReference(d - 1, cache, miss);
        EmitCopyValue(() => EmitSlot(d - 1), () => il.Emit(EmitOpCodes.Ldloc, _reference));
        il.Emit(EmitOpCodes.Br, end);

        il.MarkLabel(miss);
        EmitExitIfNullish(pc, d);
        EmitGetPropertyCall(d, name, cache);
        il.MarkLabel(end);
    }

    private void EmitGetPropertyCall(int d, int name, int cache)
    {
        EmitSlot(d - 1);
        _il.Emit(EmitOpCodes.Ldarg_0);
        EmitInt(name);
        EmitInt(cache);
        EmitSlotValue(d - 1);
        _il.Emit(EmitOpCodes.Call, GetPropertyHelper);
        EmitStore();
    }

    /// <summary>Leaves the instruction to the interpreter when the object on the operand stack is null or undefined.</summary>
    private void EmitExitIfNullish(int pc, int d)
    {
        EmitSlot(d - 1);
        _il.Emit(EmitOpCodes.Ldfld, ValueCell);
        EmitCall(nameof(JsInterpreter.JitIsNotNullish));
        EmitExitIfFalse(pc, d);
    }

    private void EmitThrowIfThisIsHole(int depth)
    {
        var initialized = _il.DefineLabel();
        EmitSlot(depth);
        _il.Emit(EmitOpCodes.Ldfld, ValueCell);
        _il.Emit(EmitOpCodes.Ldsfld, HoleCellInstance);
        _il.Emit(EmitOpCodes.Bne_Un, initialized);
        EmitCall(nameof(JsInterpreter.ThrowThisNotInitialized));
        _il.MarkLabel(initialized);
    }

    /// <summary>object value -> value</summary>
    private void EmitSetProperty(int d, int name, int cache)
    {
        var il = _il;
        var miss = il.DefineLabel();
        var end = il.DefineLabel();
        EmitCachedPropertyReference(d - 2, cache, miss);
        il.Emit(EmitOpCodes.Ldloc, _reference);
        EmitStoreToHeap(() => EmitSlot(d - 1));
        il.Emit(EmitOpCodes.Br, end);

        il.MarkLabel(miss);
        il.Emit(EmitOpCodes.Ldarg_0);
        EmitInt(name);
        EmitInt(cache);
        EmitSlotValue(d - 2);
        EmitSlotValue(d - 1);
        il.Emit(EmitOpCodes.Call, SetPropertyHelper);
        il.MarkLabel(end);
        EmitCopyValue(() => EmitSlot(d - 2), () => EmitSlot(d - 1));
    }

    /// <summary>As <see cref="EmitCopy"/>, from a reference to another one.</summary>
    private void EmitCopyValue(Action emitDestination, Action emitSource)
    {
        if (_slots is null)
        {
            emitDestination();
            emitSource();
            _il.Emit(EmitOpCodes.Ldobj, typeof(JsValue));
            EmitCopy();
            return;
        }

        foreach (var field in (ReadOnlySpan<FieldInfo>)[ValueCell, ValueNumber])
        {
            emitDestination();
            emitSource();
            _il.Emit(EmitOpCodes.Ldfld, field);
            _il.Emit(EmitOpCodes.Stfld, field);
        }
    }

    /// <summary>left right -> number, or the result of <see cref="Operators.Binary"/> (<see cref="Operators.Add"/>) when a value is not a number.</summary>
    private void EmitArithmetic(int d, OpCode op, EmitOpCode operation)
    {
        var slow = _il.DefineLabel();
        var end = _il.DefineLabel();
        EmitBranchIfNotNumber(d - 2, slow);
        EmitBranchIfNotNumber(d - 1, slow);
        EmitSlot(d - 2);
        EmitSlotNumber(d - 2);
        EmitSlotNumber(d - 1);
        _il.Emit(operation);
        _il.Emit(EmitOpCodes.Stfld, ValueNumber);
        _il.Emit(EmitOpCodes.Br, end);
        _il.MarkLabel(slow);
        EmitSlot(d - 2);
        if (op != OpCode.Add)
        {
            EmitInt((int)op);
        }

        EmitSlotValue(d - 2);
        EmitSlotValue(d - 1);
        _il.Emit(EmitOpCodes.Call, op == OpCode.Add ? AddOperator : BinaryOperator);
        _il.Emit(EmitOpCodes.Stobj, typeof(JsValue));
        _il.MarkLabel(end);
    }

    private void EmitBranchIfNotNumber(int depth, ILLabel target)
    {
        EmitSlot(depth);
        _il.Emit(EmitOpCodes.Ldfld, ValueCell);
        _il.Emit(EmitOpCodes.Ldsfld, NumberCellInstance);
        _il.Emit(EmitOpCodes.Bne_Un, target);
    }

    private void EmitSlotNumber(int depth)
    {
        EmitSlot(depth);
        _il.Emit(EmitOpCodes.Ldfld, ValueNumber);
    }

    /// <summary>Stores the number on the evaluation stack to the slot below it (see <see cref="EmitStore"/>).</summary>
    private void EmitStoreNumber()
    {
        if (HasLocalValues)
        {
            _il.Emit(EmitOpCodes.Newobj, NumberConstructor);
            _il.Emit(EmitOpCodes.Stobj, typeof(JsValue));
        }
        else
        {
            _il.Emit(EmitOpCodes.Call, StoreNumber);
        }
    }

    private void EmitStoreSlot(int depth, MethodInfo getValue)
    {
        EmitSlot(depth);
        _il.Emit(EmitOpCodes.Call, getValue);
        EmitStore();
    }

    /// <summary>A reference to a register (the register is checked by the analysis: it is below the number of registers).</summary>
    private void EmitRegister(int register)
    {
        if (HasLocalValues)
        {
            EmitBufferReference(register);
        }
        else
        {
            EmitReference(_registers, register);
        }
    }

    /// <summary>A reference to a register or a slot of the operand stack: its local, or the buffer.</summary>
    private void EmitBufferReference(int index)
    {
        if (_slots is not null)
        {
            _il.Emit(EmitOpCodes.Ldloca, _slots[index]);
            return;
        }

        EmitShadowReference(index);
    }

    /// <summary>A reference to a value of the buffer: the address of the local at a constant offset.</summary>
    private void EmitShadowReference(int index)
    {
        _il.Emit(EmitOpCodes.Ldloca, _buffer!);
        if (index != 0)
        {
            EmitInt(index * ValueSize);
            _il.Emit(EmitOpCodes.Add);
        }
    }

    private void EmitRegisterValue(int register)
    {
        EmitRegister(register);
        _il.Emit(EmitOpCodes.Ldobj, typeof(JsValue));
    }

    private void EmitReference(LocalBuilder baseReference, int index)
    {
        _il.Emit(EmitOpCodes.Ldloc, baseReference);
        if (index != 0)
        {
            EmitInt(index * ValueSize);
            _il.Emit(EmitOpCodes.Add);
        }
    }

    private void EmitCall(string helper)
    {
        var method = Helpers.GetOrAdd(helper, name => typeof(JsInterpreter).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Unknown helper " + name));
        _il.Emit(EmitOpCodes.Call, method);
    }
}
