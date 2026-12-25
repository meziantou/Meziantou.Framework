using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// Compiles the code of a function to .NET code (a <see cref="DynamicMethod"/>), which the JIT of .NET compiles to native
/// code. The locals and the operands of the function are locals of the method: each one has the bits of its number
/// (<see cref="Slot.A"/>), and, when the function uses them, the high bits of its vector (<see cref="Slot.B"/>) and its
/// reference (<see cref="Slot.R"/>). The calls and the instructions that the method does not implement use the stack of
/// the machine, as the interpreter does.
/// </summary>
[RequiresDynamicCode("The functions are compiled with DynamicMethod")]
internal sealed partial class IlCompiler
{
    /// <summary>The maximum number of locals of a method: a larger function is interpreted.</summary>
    private const int MaxMethodLocals = 2048;

    /// <summary>The maximum estimated size in bytes of a small frame (see <see cref="Machine._jitStackBound"/>).</summary>
    private const int MaxSmallFrameSize = 2048;

    /// <summary>
    /// The maximum number of instructions of a function with a small frame. The JIT of .NET does not optimize the large methods:
    /// their frames have tens of kilobytes whatever the estimated size, below the local whose address is compared to the bound.
    /// </summary>
    private const int MaxSmallFrameInstructions = 4096;

    /// <summary>
    /// The maximum estimated size in bytes of the frame of a method: a function with a larger one (thousands of calls) is
    /// interpreted. The frame is allocated before the code checks the stack of .NET: it must fit in the stack that the check
    /// of the caller ensures.
    /// </summary>
    private const int MaxFrameSize = 80 * 1024;

    // The size in the frame of the values that the JIT of .NET keeps for a call (measured)
    private const int DirectCallFrameSize = 8;
    private const int LargeCallFrameSize = 24;

    // The size in the frame of the values of 100 bytes of IL. The JIT of .NET does not optimize the large methods: it keeps the
    // values they compute in the frame. At most 15 bytes were measured in real modules (the runtime of .NET, a codec) and 33 in
    // the worst code; with the vectors on x64, which have several copies in the frame, 50 to 116. The frame of the worst code of the
    // maximum size is larger than MaxFrameSize, and fits in the 128 KB that the check of the caller ensures (to 2% for the scalars)
    private const int FrameSizePer100BytesOfIL = 21;
    private const int VectorFrameSizePer100BytesOfIL = 90;

    /// <summary>The methods of the typed entries (<see cref="CompiledCode.Typed"/>), by number of parameters.</summary>
    private static readonly MethodInfo[] TypedInvokes =
    [
        typeof(JitTyped0).GetMethod(nameof(JitTyped0.Invoke))!,
        typeof(JitTyped1).GetMethod(nameof(JitTyped1.Invoke))!,
        typeof(JitTyped2).GetMethod(nameof(JitTyped2.Invoke))!,
        typeof(JitTyped3).GetMethod(nameof(JitTyped3.Invoke))!,
        typeof(JitTyped4).GetMethod(nameof(JitTyped4.Invoke))!,
        typeof(JitTyped5).GetMethod(nameof(JitTyped5.Invoke))!,
        typeof(JitTyped6).GetMethod(nameof(JitTyped6.Invoke))!,
        typeof(JitTyped7).GetMethod(nameof(JitTyped7.Invoke))!,
        typeof(JitTyped8).GetMethod(nameof(JitTyped8.Invoke))!,
    ];

    /// <summary>The arrays of the callees that have only numbers and the methods that they call, by number of parameters (see <see cref="JitNumberCallees"/>).</summary>
    private static readonly (FieldInfo Callees, FieldInfo Entry)[] NumberCalleeFields =
    [
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees0))!, typeof(JitCallee<JitTyped0>).GetField(nameof(JitCallee<>.Entry))!),
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees1))!, typeof(JitCallee<JitTyped1>).GetField(nameof(JitCallee<>.Entry))!),
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees2))!, typeof(JitCallee<JitTyped2>).GetField(nameof(JitCallee<>.Entry))!),
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees3))!, typeof(JitCallee<JitTyped3>).GetField(nameof(JitCallee<>.Entry))!),
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees4))!, typeof(JitCallee<JitTyped4>).GetField(nameof(JitCallee<>.Entry))!),
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees5))!, typeof(JitCallee<JitTyped5>).GetField(nameof(JitCallee<>.Entry))!),
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees6))!, typeof(JitCallee<JitTyped6>).GetField(nameof(JitCallee<>.Entry))!),
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees7))!, typeof(JitCallee<JitTyped7>).GetField(nameof(JitCallee<>.Entry))!),
        (typeof(JitNumberCallees).GetField(nameof(JitNumberCallees.Callees8))!, typeof(JitCallee<JitTyped8>).GetField(nameof(JitCallee<>.Entry))!),
    ];

    private static readonly Dictionary<ushort, MethodInfo> Loads = [];
    private static readonly Dictionary<ushort, MethodInfo> Stores = [];
    private static readonly Dictionary<string, MethodInfo> JitOpsMethods = new(StringComparer.Ordinal);

    /// <summary>
    /// The loads and the stores that the compiled code does without <see cref="JitOps"/>, on a memory that is not shared
    /// and has 32-bit addresses: the size of the access, the instruction that reads or writes it, and the conversion of
    /// the value (to the bits of a slot for a load, from them for a store).
    /// </summary>
    private static readonly Dictionary<ushort, (int Size, OpCode Access, OpCode Convert)> InlineAccesses = new()
    {
        [Op.I32Load] = (4, OpCodes.Ldind_I4, OpCodes.Nop),
        [Op.I64Load] = (8, OpCodes.Ldind_I8, OpCodes.Nop),
        [Op.F32Load] = (4, OpCodes.Ldind_R4, OpCodes.Nop),
        [Op.F64Load] = (8, OpCodes.Ldind_R8, OpCodes.Nop),
        [Op.I32Load8S] = (1, OpCodes.Ldind_I1, OpCodes.Nop),
        [Op.I32Load8U] = (1, OpCodes.Ldind_U1, OpCodes.Nop),
        [Op.I32Load16S] = (2, OpCodes.Ldind_I2, OpCodes.Nop),
        [Op.I32Load16U] = (2, OpCodes.Ldind_U2, OpCodes.Nop),
        [Op.I64Load8S] = (1, OpCodes.Ldind_I1, OpCodes.Conv_I8),
        [Op.I64Load8U] = (1, OpCodes.Ldind_U1, OpCodes.Conv_U8),
        [Op.I64Load16S] = (2, OpCodes.Ldind_I2, OpCodes.Conv_I8),
        [Op.I64Load16U] = (2, OpCodes.Ldind_U2, OpCodes.Conv_U8),
        [Op.I64Load32S] = (4, OpCodes.Ldind_I4, OpCodes.Conv_I8),
        [Op.I64Load32U] = (4, OpCodes.Ldind_U4, OpCodes.Conv_U8),
        [Op.I32Store] = (4, OpCodes.Stind_I4, OpCodes.Nop),
        [Op.I64Store] = (8, OpCodes.Stind_I8, OpCodes.Nop),
        [Op.F32Store] = (4, OpCodes.Stind_R4, OpCodes.Nop),
        [Op.F64Store] = (8, OpCodes.Stind_R8, OpCodes.Nop),
        [Op.I32Store8] = (1, OpCodes.Stind_I1, OpCodes.Nop),
        [Op.I32Store16] = (2, OpCodes.Stind_I2, OpCodes.Nop),
        [Op.I64Store8] = (1, OpCodes.Stind_I1, OpCodes.Conv_I4),
        [Op.I64Store16] = (2, OpCodes.Stind_I2, OpCodes.Conv_I4),
        [Op.I64Store32] = (4, OpCodes.Stind_I4, OpCodes.Conv_I4),
    };

    private static readonly FieldInfo SlotA = typeof(Slot).GetField(nameof(Slot.A))!;
    private static readonly FieldInfo SlotB = typeof(Slot).GetField(nameof(Slot.B))!;
    private static readonly FieldInfo SlotR = typeof(Slot).GetField(nameof(Slot.R))!;
    private static readonly FieldInfo GlobalValue = typeof(ManagedGlobal).GetField(nameof(ManagedGlobal.Value))!;
    private static readonly FieldInfo ClosureCode = typeof(JitClosure).GetField(nameof(JitClosure.Code))!;
    private static readonly FieldInfo ClosureInstrs = typeof(JitClosure).GetField(nameof(JitClosure.Instrs))!;
    private static readonly FieldInfo ClosureCallees = typeof(JitClosure).GetField(nameof(JitClosure.Callees))!;
    private static readonly FieldInfo ClosureNumberCallees = typeof(JitClosure).GetField(nameof(JitClosure.NumberCallees))!;
    private static readonly FieldInfo ClosureTypes = typeof(JitClosure).GetField(nameof(JitClosure.Types))!;
    private static readonly FieldInfo CodeTyped = typeof(CompiledCode).GetField(nameof(CompiledCode.Typed))!;
    private static readonly FieldInfo FunctionTyped = typeof(ManagedFunction).GetField(nameof(ManagedFunction.Typed))!;
    private static readonly FieldInfo FunctionTypedWithExceptions = typeof(ManagedFunction).GetField(nameof(ManagedFunction.TypedWithExceptions))!;
    private static readonly FieldInfo FunctionTypedInstance = typeof(ManagedFunction).GetField(nameof(ManagedFunction.TypedInstance))!;
    private static readonly MethodInfo FunctionDefinedType = typeof(ManagedFunction).GetProperty(nameof(ManagedFunction.DefinedType))!.GetMethod!;
    private static readonly MethodInfo TableSize = typeof(ManagedTable).GetProperty(nameof(ManagedTable.Size))!.GetMethod!;
    private static readonly MethodInfo TableElements = typeof(ManagedTable).GetProperty(nameof(ManagedTable.Elements))!.GetMethod!;
    private static readonly MethodInfo CodeFunctionInstance = typeof(CodeFunction).GetProperty(nameof(CodeFunction.Instance))!.GetMethod!;
    private static readonly MethodInfo ObjectGetType = typeof(object).GetMethod(nameof(GetType))!;
    private static readonly MethodInfo TypeFromHandle = typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!;
    private static readonly MethodInfo TypeEquality = typeof(Type).GetMethod("op_Equality")!;
    private static readonly MethodInfo InstanceFunctions = typeof(ManagedInstance).GetProperty(nameof(ManagedInstance.Functions))!.GetMethod!;
    private static readonly MethodInfo InstanceMemories = typeof(ManagedInstance).GetProperty(nameof(ManagedInstance.Memories))!.GetMethod!;
    private static readonly MethodInfo InstanceGlobals = typeof(ManagedInstance).GetProperty(nameof(ManagedInstance.Globals))!.GetMethod!;
    private static readonly MethodInfo InstanceTables = typeof(ManagedInstance).GetProperty(nameof(ManagedInstance.Tables))!.GetMethod!;
    private static readonly MethodInfo MachineStack = typeof(Machine).GetProperty(nameof(Machine.Stack))!.GetMethod!;
    private static readonly MethodInfo MachineJitStack = GetMethod(typeof(Machine), nameof(Machine.JitStack));
    private static readonly MethodInfo MachineJitEnterSmallFrame = GetMethod(typeof(Machine), nameof(Machine.JitEnterSmallFrame));
    private static readonly MethodInfo MachineJitEnterLargeFrame = GetMethod(typeof(Machine), nameof(Machine.JitEnterLargeFrame));
    private static readonly MethodInfo MachineJitCall = GetMethod(typeof(Machine), nameof(Machine.JitCall));
    private static readonly MethodInfo MachineJitCallWithExceptions = GetMethod(typeof(Machine), nameof(Machine.JitCallWithExceptions));
    private static readonly MethodInfo MachineTakePendingException = GetMethod(typeof(Machine), nameof(Machine.TakePendingException));
    private static readonly FieldInfo MachinePendingException = typeof(Machine).GetField(nameof(Machine._pendingException), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo MachineJitExecute = GetMethod(typeof(Machine), nameof(Machine.JitExecute));
    private static readonly MethodInfo MachineCheckInterruptSlow = GetMethod(typeof(Machine), nameof(Machine.CheckInterruptSlow));
    private static readonly FieldInfo MachineInterruptRequested = typeof(Machine).GetField(nameof(Machine._interruptRequested), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo MachineInterruptedLoop = typeof(Machine).GetField(nameof(Machine._interruptedLoop), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo MachineTailCallee = typeof(Machine).GetField(nameof(Machine._tailCallee), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo MachineTailCaller = typeof(Machine).GetField(nameof(Machine._tailCaller), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo MemoryBase = typeof(ManagedMemory).GetProperty(nameof(ManagedMemory.Base))!.GetMethod!;
    private static readonly MethodInfo MemoryUnsharedByteLength = typeof(ManagedMemory).GetProperty(nameof(ManagedMemory.UnsharedByteLength))!.GetMethod!;
    private static readonly MethodInfo MachineJitCheckStack = GetMethod(typeof(Machine), nameof(Machine.JitCheckStack));
    private static readonly MethodInfo MachineJitStackOverflow = GetMethod(typeof(Machine), nameof(Machine.JitStackOverflow));
    private static readonly FieldInfo MachineJitDepthLimit = typeof(Machine).GetField(nameof(Machine._jitDepthLimit), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo MachineJitStackBound = typeof(Machine).GetField(nameof(Machine._jitStackBound), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly CompiledCode _code;
    private readonly Instr[] _instrs;
    private readonly int[] _heights;
    private readonly int[] _pops;
    private readonly ModuleInfo _module;
    private readonly bool[] _reachable;
    private readonly bool[] _isTarget;
    private readonly Label[] _labels;
    private readonly Dictionary<int, LocalBuilder> _memories = [];
    private readonly Dictionary<int, (LocalBuilder Base, LocalBuilder Length)> _inlineMemories = [];

    // The last address of an access of a size in an inline memory: the length of the memory minus the size
    private readonly Dictionary<(int Memory, int Size), LocalBuilder> _memoryLimits = [];
    private readonly Dictionary<int, (LocalBuilder Function, LocalBuilder Typed, LocalBuilder Instance)> _imports = [];
    private readonly Dictionary<int, LocalBuilder> _globals = [];
    private readonly Dictionary<int, LocalBuilder> _tables = [];
    private readonly List<(CatchClause Clause, int Index)> _clauses = [];
    private readonly List<CompiledCode> _callees = [];

    // The functions of the module that the code calls and whose parameters and result are numbers, by number of parameters
    private readonly List<JitCallee>?[] _numberCallees = new List<JitCallee>?[TypedInvokes.Length];
    private readonly List<DefinedType> _types = [];

    // Whether the method takes the parameters as arguments and returns the result (see CompiledCode.Typed)
    private bool _typed;

    // The method of the delegate of the typed entry
    private readonly MethodInfo? _typedInvoke;

    // The index of the frame pointer in the arguments of a typed method: after the closure and the other arguments of the
    // delegate, and before the depth
    private readonly int _typedFpArgument;

    // Whether the method starts at a loop of a running interpreted call (see CompileOsr)
    private readonly bool _osr;
    private DynamicMethod _method = null!;
    private ILGenerator _il = null!;
    private bool _hasV128;
    private bool _hasRefs;
    private int _methodLocals;

    // The estimated size of the frame in bytes: the locals, and the values of the calls
    private int _frameSize;

    // The calls and the loops of the function (see AnalyzeControl)
    private bool _makesCalls;
    private bool _hasLoops;
    private LocalBuilder _scratch = null!;
    private LocalBuilder _slots = null!;
    private LocalBuilder _callee = null!;
    private LocalBuilder _codeCallee = null!;
    private LocalBuilder _address = null!;
    private LocalBuilder _effectiveAddress = null!;
    private LocalBuilder? _pc;
    private LocalBuilder? _entry;
    private LocalBuilder _probe = null!;
    private LocalBuilder? _result;
    private Label _returnLabel;
    private bool _inTry;

    static IlCompiler()
    {
        var operations = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (var field in typeof(Op).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.FieldType == typeof(ushort))
            {
                operations[field.Name] = (ushort)field.GetRawConstantValue()!;
            }
        }

        foreach (var method in typeof(JitOps).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            JitOpsMethods.TryAdd(method.Name, method);
            if (!operations.TryGetValue(method.Name, out var op))
                continue;

            var parameters = method.GetParameters();
            if (method.ReturnType == typeof(long) && parameters.Length == 3 && parameters[0].ParameterType == typeof(ManagedMemory))
            {
                Loads[op] = method;
            }
            else if (method.ReturnType == typeof(void) && parameters.Length == 4 && parameters[0].ParameterType == typeof(ManagedMemory))
            {
                Stores[op] = method;
            }
        }
    }

    private IlCompiler(CompiledCode code, StackInfo stack, ModuleInfo module, bool osr = false, bool canLeaveLoops = true)
    {
        _osr = osr;
        _canLeaveLoops = canLeaveLoops;
        _code = code;
        _instrs = code.Code;
        _heights = stack.Heights;
        _pops = stack.Pops;
        _module = module;
        _reachable = new bool[_instrs.Length];
        _isTarget = new bool[_instrs.Length];
        _labels = new Label[_instrs.Length];
        _typedInvoke = osr ? null : GetTypedInvoke(code.Locals.Parameters, code.Results);
        _typed = _typedInvoke is not null;
        _typedFpArgument = _typed ? _typedInvoke!.GetParameters().Length - 1 : 0;
    }

    private static MethodInfo GetMethod([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type type, string name) => type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)!;

    /// <summary>A method of <see cref="JitOps"/> (resolved once, not at each instruction).</summary>
    private static MethodInfo GetJitOp(string name) => JitOpsMethods[name];

    /// <summary>Compiles a function, or returns null when its code cannot be compiled (it is interpreted).</summary>
    public static JitFunction? Compile(CodeFunction function)
    {
        var code = function.Code;
        var module = function.Instance.Module.Info;
        if (code.GetStack(module) is not { } stack)
            return null;

        var compiler = new IlCompiler(code, stack, module);
        var compiled = compiler.CompileMethod();
        if (compiled is null && compiler._isOsrMethodTooLarge)
        {
            compiled = new IlCompiler(code, stack, module, canLeaveLoops: false).CompileMethod();
        }

        return compiled as JitFunction;
    }

    /// <summary>Compiles the method: a <see cref="JitFunction"/>, or a <see cref="JitOsrFunction"/> for an OSR compiler, or null.</summary>
    private Delegate? CompileMethod()
    {
        if (!Analyze())
            return null;

        // A typed method takes the parameters after the arguments of a JitFunction, and returns its result (or 0)
        // The method of an OSR entry takes the index of its loop (see CompileOsr)
        // The parameters of a typed method are before the frame pointer and the depth, so that the first ones are registers
        Type[] parameterTypes = _typed
            ? [typeof(JitClosure), .. _typedInvoke!.GetParameters().Select(parameter => parameter.ParameterType)]
            : [typeof(JitClosure), typeof(Machine), typeof(ManagedInstance), typeof(int), typeof(int)];
        if (_osr)
        {
            parameterTypes = [.. parameterTypes, typeof(int)];
        }

        // The JIT of .NET compiles a method that is not associated with a module when its delegate is created, instead of when it
        // is called: the exception of an invalid method is not one of the code that the method calls (the host functions)
        _method = new DynamicMethod("wasm$" + _code.Name + (_osr ? "$osr" : ""), _typed ? _typedInvoke!.ReturnType : typeof(void), parameterTypes, restrictedSkipVisibility: true);
        _il = _method.GetILGenerator();
        DeclareLocals();
        EmitPrologue();

        if (_code.Handlers.Length > 0)
        {
            // The handlers of the exceptions: the code is in a try block; the catch block gives the values of the
            // clause to its label, and enters the try block again at the label (the switch of the start of the block)
            _entry = _il.DeclareLocal(typeof(int));
            if (_osr)
            {
                // The entries of the switch: the start, the clauses, then the loops
                _il.Emit(OpCodes.Ldarg_S, (byte)5);
                EmitInt(1 + _clauses.Count);
                _il.Emit(OpCodes.Add);
                _il.Emit(OpCodes.Stloc, _entry);
            }

            var top = _il.DefineLabel();
            _il.Emit(OpCodes.Br, top);
            EmitHandlers(top);
            _il.MarkLabel(top);
            EmitReloadMemories();
            _returnLabel = _il.BeginExceptionBlock();
            _inTry = true;
            _il.Emit(OpCodes.Ldloc, _entry);
            var clauseLabels = new Label[_clauses.Count];
            for (var i = 0; i < _clauses.Count; i++)
            {
                clauseLabels[i] = _labels[_clauses[i].Clause.Pc];
            }

            var start = _il.DefineLabel();
            var loopLabels = DefineLoopEntries();
            _il.Emit(OpCodes.Switch, [start, .. clauseLabels, .. loopLabels]);
            _il.Emit(OpCodes.Br, start);
            EmitLoopEntries(loopLabels);
            _il.MarkLabel(start);
            if (!EmitBody())
                return null;

            _il.BeginCatchBlock(typeof(WasmThrowException));
            EmitCatch();
            _il.EndExceptionBlock();
            EmitReturn();
        }
        else
        {
            if (_osr)
            {
                var loopLabels = DefineLoopEntries();
                _il.Emit(OpCodes.Ldarg_S, (byte)5);
                _il.Emit(OpCodes.Switch, loopLabels);
                EmitLoopEntries(loopLabels);
            }

            if (!EmitBody())
                return null;
        }

        if (!FitsInStack(_il.ILOffset))
            return null;

        if (!_osr && _loopExits.Count > 0 && !FitsInStack(_il.ILOffset + GetMaxOsrCodeSize()))
        {
            _isOsrMethodTooLarge = true;
            return null;
        }

        var closure = new JitClosure { Code = _code, Instrs = _instrs, Callees = [.. _callees], NumberCallees = CreateNumberCallees(), Types = [.. _types] };
        if (_osr)
            return _method.CreateDelegate(typeof(JitOsrFunction), closure);

        if (!_typed)
            return (JitFunction)_method.CreateDelegate(typeof(JitFunction), closure);

        // The machine calls the entry, which reads the parameters from the stack and writes the result to it. The typed
        // method is published once the code ran (see Machine.CallCompiled)
        _code.PendingTyped = _method.CreateDelegate(_typedInvoke!.DeclaringType!, closure);
        return CreateEntry(_code.PendingTyped);
    }

    /// <summary>Returns from the method, at its end: a typed method that has handlers returns the value that the try block left.</summary>
    private void EmitReturn()
    {
        if (_typed)
        {
            _il.Emit(OpCodes.Ldloc, _result!);
        }

        _il.Emit(OpCodes.Ret);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Analysis
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Finds the reachable instructions, the targets of the branches, and the kinds of values the function uses.</summary>
    private bool Analyze()
    {
        var count = _instrs.Length;
        var pending = new Stack<int>();
        void AddTarget(int target)
        {
            if ((uint)target >= (uint)count)
                throw new InvalidOperationException("The target of a branch is out of the code");

            _isTarget[target] = true;
            if (!_reachable[target])
            {
                _reachable[target] = true;
                pending.Push(target);
            }
        }

        void AddNext(int pc)
        {
            if (pc < count && !_reachable[pc])
            {
                _reachable[pc] = true;
                pending.Push(pc);
            }
        }

        var clauseIndex = 0;
        foreach (var handler in _code.Handlers)
        {
            foreach (var clause in handler.Catches)
            {
                _clauses.Add((clause, clauseIndex++));
                AddTarget(clause.Pc);
            }
        }

        _reachable[0] = true;
        pending.Push(0);
        while (pending.Count > 0)
        {
            var pc = pending.Pop();
            ref readonly var ins = ref _instrs[pc];
            switch (ins.Op)
            {
                case Op.ReturnCall when IsSelfTailCall(in ins):
                    AddTarget(0);
                    break;

                case Op.ReturnCall or Op.ReturnCallIndirect or Op.ReturnCallRef:
                    // The machine makes the tail call when the method returns (see EmitTailCall): the callers of the function
                    // call it with the machine. The interpreted call of an OSR method does not expect a tail call
                    if (_osr)
                        return false;

                    _typed = false;
                    break;

                case Op.Unreachable or Op.Return or Op.End or Op.Throw or Op.ThrowRef:
                    break;

                case Op.Jump or Op.BrCopy:
                    AddTarget(ins.I0);
                    break;

                case Op.JumpIfZero or Op.BrIf or Op.BrOnNull or Op.BrOnNonNull or Op.BrOnCast or Op.BrOnCastFail:
                    AddTarget(ins.I0);
                    AddNext(pc + 1);
                    break;

                case Op.BrTable:
                    for (var i = 0; i < ins.I1; i++)
                    {
                        AddTarget(_code.BranchTables[ins.I0 + i].Pc);
                    }

                    break;

                default:
                    AddNext(pc + 1);
                    break;
            }
        }

        foreach (var local in _code.Locals.GetTypes())
        {
            Use(local);
        }

        foreach (var result in _code.Results)
        {
            Use(result);
        }

        if (_code.Handlers.Length > 0)
        {
            _hasRefs = true;
        }

        for (var pc = 0; pc < count; pc++)
        {
            if (!_reachable[pc])
                continue;

            ref readonly var ins = ref _instrs[pc];
            if (_heights[pc] < 0 || _pops[pc] < 0 || _pops[pc] > _heights[pc])
                return false;

            switch (ins.Op)
            {
                case Op.Call or Op.ReturnCall:
                    UseFunctionType(_module.Functions[ins.I0]);
                    break;

                case Op.CallIndirect or Op.CallRef or Op.ReturnCallIndirect or Op.ReturnCallRef:
                    _hasRefs = true;
                    UseFunctionType(_module.Types[ins.I1]);
                    break;

                case Op.GlobalGet or Op.GlobalSet:
                    Use(_module.Globals[ins.I0].Type);
                    break;

                case Op.Throw:
                    _hasRefs = true;
                    UseFunctionType(_module.Tags[ins.I0]);
                    break;

                case Op.ThrowRef or Op.RefNull or Op.RefIsNull or Op.RefFunc or Op.RefEq or Op.RefAsNonNull or Op.BrOnNull or Op.BrOnNonNull or Op.TableGet or Op.TableSet or Op.TableGrow or Op.TableFill:
                    _hasRefs = true;
                    break;

                default:
                    if (ins.Op is >= Op.GcPrefix and < Op.MiscPrefix)
                    {
                        _hasRefs = true;
                        _hasV128 |= UsesVectorFields(in ins);
                    }
                    else if (Op.IsSimd(ins.Op))
                    {
                        _hasV128 = true;
                        _hasVectorArithmetic |= IsVectorArithmetic(ins.Op);
                    }

                    break;
            }
        }

        var parts = 1 + (_hasV128 ? 1 : 0) + (_hasRefs ? 1 : 0);
        _methodLocals = (_code.Locals.Length + _code.MaxStackHeight) * parts;
        _frameSize = _hasV128 ? (_methodLocals * 16) + _instrs.Length : _methodLocals * 8;
        AnalyzeControl();
        PrepareLoopExits();
        return _methodLocals <= MaxMethodLocals && _frameSize <= MaxFrameSize;
    }

    /// <summary>Returns whether the frame of the method, once its code is emitted, is at most <see cref="MaxFrameSize"/> (see <see cref="FrameSizePer100BytesOfIL"/>).</summary>
    private bool FitsInStack(long codeSize)
    {
        var hasLargeVectors = _hasV128 && RuntimeInformation.ProcessArchitecture != Architecture.Arm64;
        var valuesSize = codeSize * (hasLargeVectors ? VectorFrameSizePer100BytesOfIL : FrameSizePer100BytesOfIL) / 100;
        return (_methodLocals * (_hasV128 ? 16L : 8L)) + valuesSize <= MaxFrameSize;
    }

    /// <summary>
    /// Finds whether the function makes calls, and whether it has loops (the backward branches). A function without calls,
    /// loops and handlers is a leaf: its frame is the last one, and it ends after a bounded number of instructions. Its
    /// callers checked the interruption and the stack, so its small frame does not check them again.
    /// </summary>
    private void AnalyzeControl()
    {
        for (var pc = 0; pc < _instrs.Length; pc++)
        {
            if (!_reachable[pc])
                continue;

            ref readonly var ins = ref _instrs[pc];
            switch (ins.Op)
            {
                case Op.ReturnCall when IsSelfTailCall(in ins):
                    AddLoop(0, pc);
                    break;

                case Op.Call or Op.CallIndirect or Op.CallRef or Op.ReturnCall or Op.ReturnCallIndirect or Op.ReturnCallRef:
                    _makesCalls = true;
                    _frameSize += ins.Op is Op.Call or Op.ReturnCall && !_hasV128 ? DirectCallFrameSize : LargeCallFrameSize;
                    break;

                case Op.Jump or Op.BrCopy or Op.JumpIfZero or Op.BrIf or Op.BrOnNull or Op.BrOnNonNull or Op.BrOnCast or Op.BrOnCastFail:
                    AddLoop(ins.I0, pc);
                    break;

                case Op.BrTable:
                    for (var i = 0; i < ins.I1; i++)
                    {
                        AddLoop(_code.BranchTables[ins.I0 + i].Pc, pc);
                    }

                    break;
            }
        }
    }

    private void Use(ValType type)
    {
        if (type.Code == ValueCode.V128)
        {
            _hasV128 = true;
        }
        else if (type.IsRef)
        {
            _hasRefs = true;
        }
    }

    private void UseFunctionType(DefinedType type)
    {
        foreach (var parameter in type.Parameters)
        {
            Use(parameter);
        }

        foreach (var result in type.Results)
        {
            Use(result);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Locals
    // ------------------------------------------------------------------------------------------------------------

    private void DeclareLocals()
    {
        DeclareValues();
        _scratch = _il.DeclareLocal(typeof(int));
        _probe = _il.DeclareLocal(typeof(int));
        _slots = _il.DeclareLocal(typeof(Slot[]));
        _callee = _il.DeclareLocal(typeof(ManagedFunction));
        _codeCallee = _il.DeclareLocal(typeof(CodeFunction));
        _address = _il.DeclareLocal(typeof(ulong));
        _effectiveAddress = _il.DeclareLocal(typeof(ulong));
        if (_code.Handlers.Length > 0)
        {
            _pc = _il.DeclareLocal(typeof(int));
            if (_typed)
            {
                _result = _il.DeclareLocal(_method.ReturnType);
            }
        }

        for (var pc = 0; pc < _instrs.Length; pc++)
        {
            if (_reachable[pc])
            {
                _labels[pc] = _il.DefineLabel();
            }
        }
    }

    private LocalBuilder GetMemory(int index) => GetCached(_memories, index, typeof(ManagedMemory));

    private LocalBuilder GetGlobal(int index) => GetCached(_globals, index, typeof(ManagedGlobal));

    private LocalBuilder GetTable(int index) => GetCached(_tables, index, typeof(ManagedTable));

    private LocalBuilder GetCached(Dictionary<int, LocalBuilder> cache, int index, Type type)
    {
        if (!cache.TryGetValue(index, out var local))
        {
            local = _il.DeclareLocal(type);
            cache.Add(index, local);
        }

        return local;
    }

    private void EmitPrologue()
    {
        // The checks can call the machine: first, when the arguments are the only values. The host can grow the memories
        // in an interruption
        EmitEntryChecks();

        RegisterInstanceObjects();
        LoadInstanceObjects(_memories, InstanceMemories);
        LoadInstanceObjects(_globals, InstanceGlobals);
        LoadInstanceObjects(_tables, InstanceTables);
        foreach (var (index, import) in _imports)
        {
            _il.Emit(OpCodes.Ldarg_2);
            _il.Emit(OpCodes.Call, InstanceFunctions);
            EmitInt(index);
            _il.Emit(OpCodes.Ldelem_Ref);
            _il.Emit(OpCodes.Stloc, import.Function);
            EmitReadImportEntry(import);
        }

        EmitReloadMemories();

        // The parameters: the arguments of a typed method, or the slots at the frame pointer
        if (_typed)
        {
            EmitTypedParameters();
        }
        else
        {
            // An OSR entry reads all the locals of the interpreted frame
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Call, MachineStack);
            _il.Emit(OpCodes.Stloc, _slots);
            for (var i = 0; i < (_osr ? _code.Locals.Length : _code.ParameterCount); i++)
            {
                EmitLoadLocal(i);
            }
        }

        // The scratch slots of an OSR entry are after the interpreted frame (its operands are read by the loop entries)
        EmitLoadArgument(FpArgument);
        EmitInt(_osr ? _code.FrameSize : _code.ParameterCount);
        _il.Emit(OpCodes.Add);
        _il.Emit(OpCodes.Stloc, _scratch);
    }

    /// <summary>Checks the depth of the frame, the stack of .NET and the interruption (a leaf function does not, see <see cref="AnalyzeControl"/>).</summary>
    private void EmitEntryChecks()
    {
        // A leaf function (see AnalyzeControl). The vectors are in two 64-bit locals, or in a 128-bit one
        var small = _frameSize <= MaxSmallFrameSize && _instrs.Length <= MaxSmallFrameInstructions;
        if (small && !_makesCalls && !_hasLoops && _code.Handlers.Length == 0)
            return;

        if (_liveLocals is not null)
        {
            // The function has loops, whose exits write the frame: one call does all the checks. (The address of a local, that
            // the other small frames compare, slows the loops down)
            _il.Emit(OpCodes.Ldarg_1);
            EmitLoadArgument(FpArgument);
            EmitInt(_code.FrameSize);
            _il.Emit(OpCodes.Add);
            EmitLoadArgument(DepthArgument);
            _il.Emit(OpCodes.Call, small ? MachineJitEnterSmallFrame : MachineJitEnterLargeFrame);
            return;
        }

        // The depth of the frame (an argument): the deeper frames trap
        var depthChecked = _il.DefineLabel();
        EmitLoadArgument(DepthArgument);
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldfld, MachineJitDepthLimit);
        _il.Emit(OpCodes.Ble, depthChecked);
        _il.Emit(OpCodes.Call, MachineJitStackOverflow);
        _il.Emit(OpCodes.Throw);
        _il.MarkLabel(depthChecked);

        // The stack of .NET: a small frame compares its address to the bound of the machine, the other frames check it.
        // The address of a local slows the loops down: a function with loops checks the stack (it runs longer than the check)
        var stackChecked = _il.DefineLabel();
        if (small && !_hasLoops)
        {
            _il.Emit(OpCodes.Ldloca, _probe);
            _il.Emit(OpCodes.Conv_U);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldfld, MachineJitStackBound);
            _il.Emit(OpCodes.Bge_Un, stackChecked);
        }

        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Call, MachineJitCheckStack);
        _il.MarkLabel(stackChecked);

        EmitCheckInterrupt();
    }

    /// <summary>Declares the locals of the objects of the instance that the code uses: they are loaded once (the instructions refer to them by index).</summary>
    private void RegisterInstanceObjects()
    {
        for (var pc = 0; pc < _instrs.Length; pc++)
        {
            if (!_reachable[pc])
                continue;

            ref readonly var ins = ref _instrs[pc];
            if (Loads.ContainsKey(ins.Op) || Stores.ContainsKey(ins.Op) || ins.Op is Op.MemorySize or Op.MemoryGrow or Op.MemoryCopy or Op.MemoryFill or (>= Op.I32AtomicLoad and <= Op.AtomicRmwLast) || IsVectorAccess(ins.Op))
            {
                GetMemory(ins.I0);
                if (ins.Op is Op.MemoryCopy)
                {
                    GetMemory(ins.I1);
                }

                if ((InlineAccesses.ContainsKey(ins.Op) || IsVectorAccess(ins.Op) || ins.Op == Op.MemoryFill || (ins.Op == Op.MemoryCopy && ins.I0 == ins.I1)) && _module.Memories[ins.I0] is { Is64: false, Shared: false } && !_inlineMemories.ContainsKey(ins.I0))
                {
                    _inlineMemories.Add(ins.I0, (_il.DeclareLocal(typeof(nint)), _il.DeclareLocal(typeof(ulong))));
                }

                var accessSize = InlineAccesses.TryGetValue(ins.Op, out var inlineAccess) ? inlineAccess.Size : IsVectorAccess(ins.Op) ? SimdMemory.GetAccessSize(ins.Op - Op.SimdPrefix) : 0;
                if (accessSize > 1 && _inlineMemories.ContainsKey(ins.I0) && !_memoryLimits.ContainsKey((ins.I0, accessSize)))
                {
                    _memoryLimits.Add((ins.I0, accessSize), _il.DeclareLocal(typeof(long)));
                }
            }
            else if (ins.Op is Op.GlobalGet or Op.GlobalSet)
            {
                GetGlobal(ins.I0);
            }
            else if (ins.Op is Op.TableGet or Op.TableSet or Op.CallIndirect or Op.ReturnCallIndirect)
            {
                GetTable(ins.I0);
            }
            else if (ins.Op == Op.Call && ins.I0 < _module.ImportedFunctionCount && _module.Functions[ins.I0] is { } importType && GetTypedInvoke(importType.Parameters, importType.Results) is { } importInvoke && !_imports.ContainsKey(ins.I0))
            {
                // An imported function is the same for the instance: the code reads it and its typed entry once
                _imports.Add(ins.I0, (_il.DeclareLocal(typeof(ManagedFunction)), _il.DeclareLocal(importInvoke.DeclaringType!), _il.DeclareLocal(typeof(ManagedInstance))));
            }
        }
    }

    private void LoadInstanceObjects(Dictionary<int, LocalBuilder> locals, MethodInfo getter)
    {
        foreach (var (index, local) in locals)
        {
            _il.Emit(OpCodes.Ldarg_2);
            _il.Emit(OpCodes.Call, getter);
            EmitInt(index);
            _il.Emit(OpCodes.Ldelem_Ref);
            _il.Emit(OpCodes.Stloc, local);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------------------

    private void EmitInt(int value) => _il.Emit(OpCodes.Ldc_I4, value);

    // The arguments of the method: a typed method has its parameters after the instance (see CompileMethod)
    private int FpArgument => _typed ? _typedFpArgument : 3;

    private int DepthArgument => FpArgument + 1;

    private void EmitLoadArgument(int index)
    {
        // The code of an inlined function runs in the method of its caller: it does not read the arguments
        if (_isInline)
            throw new InvalidOperationException("The code of an inlined function cannot read the arguments of the method");

        _il.Emit(OpCodes.Ldarg_S, (byte)index);
    }

    private void EmitLoadInstr(int pc)
    {
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldfld, ClosureInstrs);
        EmitInt(pc);
        _il.Emit(OpCodes.Ldelema, typeof(Instr));
    }

    /// <summary>Pushes the address of the slot <c>base + offset</c> of an array of slots: the base is a local, or the frame pointer when it is null.</summary>
    private void EmitSlotAddress(LocalBuilder slots, LocalBuilder? baseLocal, int offset)
    {
        _il.Emit(OpCodes.Ldloc, slots);
        if (baseLocal is null)
        {
            EmitLoadArgument(FpArgument);
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, baseLocal);
        }

        if (offset != 0)
        {
            EmitInt(offset);
            _il.Emit(OpCodes.Add);
        }

        _il.Emit(OpCodes.Ldelema, typeof(Slot));
    }

    /// <summary>Stores the parts of the slot whose address is on the stack into locals.</summary>
    private void EmitLoadSlot(LocalBuilder a, LocalBuilder? b, LocalBuilder? r)
    {
        if (b is not null)
        {
            _il.Emit(OpCodes.Dup);
            _il.Emit(OpCodes.Ldfld, SlotB);
            _il.Emit(OpCodes.Stloc, b);
        }

        if (r is not null)
        {
            _il.Emit(OpCodes.Dup);
            _il.Emit(OpCodes.Ldfld, SlotR);
            _il.Emit(OpCodes.Stloc, r);
        }

        _il.Emit(OpCodes.Ldfld, SlotA);
        _il.Emit(OpCodes.Stloc, a);
    }

    /// <summary>Stores locals into the parts of the slot whose address is on the stack.</summary>
    private void EmitStoreSlot(LocalBuilder a, LocalBuilder? b, LocalBuilder? r)
    {
        if (b is not null)
        {
            _il.Emit(OpCodes.Dup);
            _il.Emit(OpCodes.Ldloc, b);
            _il.Emit(OpCodes.Stfld, SlotB);
        }

        if (r is not null)
        {
            _il.Emit(OpCodes.Dup);
            _il.Emit(OpCodes.Ldloc, r);
            _il.Emit(OpCodes.Stfld, SlotR);
        }

        _il.Emit(OpCodes.Ldloc, a);
        _il.Emit(OpCodes.Stfld, SlotA);
    }

    private void Copy(LocalBuilder? source, LocalBuilder? destination)
    {
        if (source is not null && destination is not null && source != destination)
        {
            _il.Emit(OpCodes.Ldloc, source);
            _il.Emit(OpCodes.Stloc, destination);
        }
    }

    /// <summary>Copies the operand at <paramref name="source"/> to <paramref name="destination"/>.</summary>
    private void CopyOperand(int source, int destination)
    {
        if (source == destination)
            return;

        Copy(StackA(source), StackA(destination));
        Copy(StackB(source), StackB(destination));
        Copy(StackR(source), StackR(destination));
    }

    /// <summary>Copies the <paramref name="count"/> operands at <paramref name="source"/> to <paramref name="destination"/> (the values of a branch).</summary>
    private void CopyOperands(int source, int destination, int count)
    {
        for (var i = 0; i < count; i++)
        {
            CopyOperand(source + i, destination + i);
        }
    }

    /// <summary>Writes the operands to the stack of the machine, at the scratch slots.</summary>
    private void Spill(int height, int count, int size)
    {
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldloc, _scratch);
        EmitInt(Math.Max(size, 1));
        _il.Emit(OpCodes.Add);
        _il.Emit(OpCodes.Call, MachineJitStack);
        _il.Emit(OpCodes.Stloc, _slots);
        for (var i = 0; i < count; i++)
        {
            EmitSlotAddress(_slots, _scratch, i);
            EmitStoreSlot(StackA(height + i), StackB(height + i), StackR(height + i));
        }
    }

    /// <summary>Reads the operands from the scratch slots of the stack of the machine.</summary>
    private void Unspill(int height, int count)
    {
        if (count == 0)
            return;

        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Call, MachineStack);
        _il.Emit(OpCodes.Stloc, _slots);
        for (var i = 0; i < count; i++)
        {
            EmitSlotAddress(_slots, _scratch, i);
            EmitLoadSlot(StackA(height + i), StackB(height + i), StackR(height + i));
        }
    }

    /// <summary>
    /// Reads again the address and the size of the memories whose accesses are inline (see <see cref="InlineAccesses"/>):
    /// at the start of the function, and after the code that can grow them (the calls, the instructions of the machine,
    /// <c>memory.grow</c>, the interruption action, the handlers of the exceptions). Returns true.
    /// </summary>
    private bool EmitReloadMemories()
    {
        foreach (var (index, (baseLocal, length)) in _inlineMemories)
        {
            var memory = GetMemory(index);
            _il.Emit(OpCodes.Ldloc, memory);
            _il.Emit(OpCodes.Call, MemoryBase);
            _il.Emit(OpCodes.Stloc, baseLocal);
            _il.Emit(OpCodes.Ldloc, memory);
            _il.Emit(OpCodes.Call, MemoryUnsharedByteLength);
            _il.Emit(OpCodes.Stloc, length);
        }

        foreach (var ((index, size), limit) in _memoryLimits)
        {
            _il.Emit(OpCodes.Ldloc, _inlineMemories[index].Length);
            _il.Emit(OpCodes.Ldc_I8, (long)size);
            _il.Emit(OpCodes.Sub);
            _il.Emit(OpCodes.Stloc, limit);
        }

        return true;
    }

    /// <summary>
    /// A load or a store of a memory that is not shared and has 32-bit addresses: the effective address is the address
    /// (32 bits) plus the offset (32 bits), so the end of the access cannot overflow 64 bits.
    /// </summary>
    private void EmitInlineAccess(in Instr ins, int h, (LocalBuilder Base, LocalBuilder Length) memory, (int Size, OpCode Access, OpCode Convert) access)
    {
        var isLoad = Loads.ContainsKey(ins.Op);
        var kind = ins.Op switch
        {
            Op.F32Load or Op.F32Store => ValueKind.F32,
            Op.F64Load or Op.F64Store => ValueKind.F64,
            Op.I32Load or Op.I32Load8S or Op.I32Load8U or Op.I32Load16S or Op.I32Load16U or Op.I32Store or Op.I32Store8 or Op.I32Store16 => ValueKind.I32,
            _ => ValueKind.Bits,
        };
        EmitInlineAddress(in ins, isLoad ? h - 1 : h - 2, memory, access.Size);
        if (!isLoad)
        {
            Load(h - 1, kind);
        }

        // The small integers of the stack of the IL are 32-bit numbers
        if (!isLoad && kind == ValueKind.Bits && access.Convert != OpCodes.Nop)
        {
            _il.Emit(access.Convert);
        }

        if (access.Size > 1)
        {
            _il.Emit(OpCodes.Unaligned, (byte)1);
        }

        _il.Emit(access.Access);
        if (!isLoad)
        {
            SetBits(h - 2, h);
            return;
        }

        if (kind == ValueKind.Bits && access.Convert != OpCodes.Nop)
        {
            _il.Emit(access.Convert);
        }

        Store(h - 1, kind);
    }

    /// <summary>The maximum number of bytes that a <c>memory.copy</c> or a <c>memory.fill</c> of a constant size writes without a call.</summary>
    private const int MaxInlineBulkSize = 64;

    /// <summary>A <c>memory.copy</c> or a <c>memory.fill</c> in a memory whose accesses are inline.</summary>
    private void EmitInlineBulkAccess(ushort op, int h, (LocalBuilder Base, LocalBuilder Length) memory)
    {
        var isInline = _operands[h - 1] is { Location: ValueLocation.Constant, Constant: >= 0 and <= MaxInlineBulkSize };
        _il.Emit(OpCodes.Ldloc, memory.Base);
        _il.Emit(OpCodes.Ldloc, memory.Length);
        Load(h - 3, ValueKind.I32);
        Load(h - 2, ValueKind.I32);
        Load(h - 1, ValueKind.I32);
        _il.Emit(OpCodes.Call, GetJitOp((op, isInline) switch
        {
            (Op.MemoryCopy, true) => nameof(JitOps.CopyInMemoryInline),
            (Op.MemoryCopy, false) => nameof(JitOps.CopyInMemory),
            (_, true) => nameof(JitOps.FillInMemoryInline),
            _ => nameof(JitOps.FillInMemory),
        }));
        if (!isInline)
        {
            EmitCheckInterruptAfterBulkAccess();
        }

        SetBits(h - 3, h);
    }

    // The end of the function that throws the trap of the accesses out of the bounds of the memories: one for all the
    // accesses, because the JIT of .NET does not optimize the methods that have too many blocks
    private Label? _outOfBoundsLabel;

    /// <summary>Checks the bounds of an access of <paramref name="size"/> bytes at the address of the operand <paramref name="h"/>, and pushes the address of its first byte.</summary>
    private void EmitInlineAddress(in Instr ins, int h, (LocalBuilder Base, LocalBuilder Length) memory, int size)
    {
        // The offsets of a 32-bit memory have 32 bits (the comparison of the limit is signed)
        if ((ulong)ins.L0 > uint.MaxValue)
            throw new InvalidOperationException("The offset of the access is too large");

        if (_operands[h].Location == ValueLocation.Constant)
        {
            _il.Emit(OpCodes.Ldc_I8, (uint)_operands[h].Constant + ins.L0);
        }
        else
        {
            Load(h, ValueKind.I32);
            _il.Emit(OpCodes.Conv_U8);
            if (ins.L0 != 0)
            {
                _il.Emit(OpCodes.Ldc_I8, ins.L0);
                _il.Emit(OpCodes.Add);
            }
        }

        _il.Emit(OpCodes.Stloc, _effectiveAddress);
        _il.Emit(OpCodes.Ldloc, _effectiveAddress);
        _outOfBoundsLabel ??= _il.DefineLabel();
        if (size > 1)
        {
            // The effective address is less than 2^33, and the limit is negative when the memory is smaller than the access
            _il.Emit(OpCodes.Ldloc, _memoryLimits[(ins.I0, size)]);
            _il.Emit(OpCodes.Bgt, _outOfBoundsLabel.GetValueOrDefault());
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, memory.Length);
            _il.Emit(OpCodes.Bge_Un, _outOfBoundsLabel.GetValueOrDefault());
        }

        _il.Emit(OpCodes.Ldloc, memory.Base);
        _il.Emit(OpCodes.Ldloc, _effectiveAddress);
        _il.Emit(OpCodes.Conv_U);
        _il.Emit(OpCodes.Add);
    }

    /// <summary>Calls the interruption action when the timer asked for it (see <see cref="Machine.CheckInterrupt"/>): the action is host code, which can grow the memories.</summary>
    private void EmitCheckInterrupt()
    {
        var skip = _il.DefineLabel();
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Volatile);
        _il.Emit(OpCodes.Ldfld, MachineInterruptRequested);
        _il.Emit(OpCodes.Brfalse, skip);
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Call, MachineCheckInterruptSlow);
        EmitReloadMemories();
        _il.MarkLabel(skip);
    }

    // The checks of the interruption after the large bulk accesses, at the end of the method: the loops do not contain them
    private readonly List<(Label Check, Label Next)> _bulkInterruptChecks = [];

    /// <summary>
    /// Checks the interruption after a bulk access of a memory, when it is large (the result of its method, on the stack). The size of a
    /// function limits the time of the small ones.
    /// </summary>
    private void EmitCheckInterruptAfterBulkAccess()
    {
        var check = _il.DefineLabel();
        var next = _il.DefineLabel();
        _bulkInterruptChecks.Add((check, next));
        _il.Emit(OpCodes.Brtrue, check);
        _il.MarkLabel(next);
    }

    private void EmitBulkInterruptChecks()
    {
        foreach (var (check, next) in _bulkInterruptChecks)
        {
            _il.MarkLabel(check);
            EmitCheckInterrupt();
            _il.Emit(OpCodes.Br, next);
        }
    }

    /// <summary>Jumps to an instruction, after copying the values of the branch.</summary>
    private void EmitBranch(int pc, int target, int source, int destination, int arity)
    {
        CopyOperands(source, destination, arity);
        if (target <= pc)
        {
            EmitLoop(target);
        }
        else
        {
            _il.Emit(OpCodes.Br, _labels[target]);
        }
    }

    private void SetPc(int pc)
    {
        if (_pc is not null)
        {
            EmitInt(pc);
            _il.Emit(OpCodes.Stloc, _pc);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // The instructions
    // ------------------------------------------------------------------------------------------------------------

    private bool EmitBody()
    {
        var fallsThrough = true;
        for (var pc = 0; pc < _instrs.Length; pc++)
        {
            if (!_reachable[pc] || pc == _skippedPc)
                continue;

            if (_isTarget[pc])
            {
                // The branches to the instruction give it the bits of the operands
                if (fallsThrough)
                {
                    MaterializeAll(_heights[pc]);
                }

                SetBits(0, _operands.Length);
            }

            _il.MarkLabel(_labels[pc]);
            fallsThrough = _instrs[pc].Op is not (Op.Jump or Op.BrCopy or Op.BrTable or Op.Return or Op.End or Op.Unreachable or Op.Throw or Op.ThrowRef or Op.ReturnCall or Op.ReturnCallIndirect or Op.ReturnCallRef);
            _currentPc = pc;
            if (!EmitInstruction(pc))
                return false;
        }

        EmitBulkInterruptChecks();
        EmitLoopExits();
        EmitPendingException();
        if (_outOfBoundsLabel is { } outOfBounds)
        {
            _il.MarkLabel(outOfBounds);
            _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.OutOfBoundsMemoryTrap)));
            _il.Emit(OpCodes.Throw);
        }

        return true;
    }

#pragma warning disable MA0051 // Method is too long: one case per instruction
    private bool EmitInstruction(int pc)
    {
        ref readonly var ins = ref _instrs[pc];
        var h = _heights[pc];
        var op = ins.Op;
        if (TryEmitMove(pc, h) is { } moved)
            return moved;

        if (TryEmitInteger(op, h) || TryEmitFloat(in ins, h) || TryEmitVector(pc, h))
            return true;

        if (_inlineMemories.TryGetValue(ins.I0, out var inlineMemory) && InlineAccesses.TryGetValue(op, out var access))
        {
            EmitInlineAccess(in ins, h, inlineMemory, access);
            return true;
        }

        if (op == Op.MemoryFill || (op == Op.MemoryCopy && ins.I0 == ins.I1))
        {
            if (_inlineMemories.TryGetValue(ins.I0, out inlineMemory))
            {
                EmitInlineBulkAccess(op, h, inlineMemory);
                return true;
            }
        }

        // The other instructions read and write the bits of their operands
        var pops = _pops[pc];
        if (ReadsAllOperands(op))
        {
            MaterializeAll(h);
        }
        else
        {
            MaterializeRange(h - pops, h);
        }

        SetBits(h - pops, pc + 1 < _instrs.Length ? Math.Max(_heights[pc + 1], h) : h);
        if (Loads.TryGetValue(op, out var load))
        {
            _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
            _il.Emit(OpCodes.Ldloc, StackA(h - 1));
            _il.Emit(OpCodes.Ldc_I8, ins.L0);
            _il.Emit(OpCodes.Call, load);
            _il.Emit(OpCodes.Stloc, StackA(h - 1));
            return true;
        }

        if (Stores.TryGetValue(op, out var store))
        {
            _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
            _il.Emit(OpCodes.Ldloc, StackA(h - 2));
            _il.Emit(OpCodes.Ldc_I8, ins.L0);
            _il.Emit(OpCodes.Ldloc, StackA(h - 1));
            _il.Emit(OpCodes.Call, store);
            return true;
        }

        switch (op)
        {
            case Op.Nop or Op.Drop or Op.AnyConvertExtern or Op.ExternConvertAny:
                return true;

            case Op.Unreachable:
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.UnreachableTrap)));
                _il.Emit(OpCodes.Throw);
                return true;

            // Control
            case Op.Jump:
                EmitBranch(pc, ins.I0, 0, 0, 0);
                return true;

            case Op.BrCopy:
                EmitBranch(pc, ins.I0, h - ins.I1, ins.I2, ins.I1);
                return true;

            case Op.BrTable:
            {
                var count = ins.I1;
                var stubs = new Label[count];
                for (var i = 0; i < count; i++)
                {
                    stubs[i] = _il.DefineLabel();
                }

                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Conv_I4);
                _il.Emit(OpCodes.Switch, stubs[..^1]);
                _il.Emit(OpCodes.Br, stubs[^1]);
                for (var i = 0; i < count; i++)
                {
                    var target = _code.BranchTables[ins.I0 + i];
                    _il.MarkLabel(stubs[i]);
                    EmitBranch(pc, target.Pc, h - 1 - target.Arity, target.Height, target.Arity);
                }

                return true;
            }

            case Op.Return or Op.End:
            {
                var arity = ins.I1;
                _il.Emit(OpCodes.Ldarg_1);
                EmitLoadArgument(FpArgument);
                EmitInt(Math.Max(arity, 1));
                _il.Emit(OpCodes.Add);
                _il.Emit(OpCodes.Call, MachineJitStack);
                _il.Emit(OpCodes.Stloc, _slots);
                for (var i = 0; i < arity; i++)
                {
                    EmitSlotAddress(_slots, baseLocal: null, i);
                    EmitStoreSlot(StackA(h - arity + i), StackB(h - arity + i), StackR(h - arity + i));
                }

                if (_inTry)
                {
                    _il.Emit(OpCodes.Leave, _returnLabel);
                }
                else
                {
                    _il.Emit(OpCodes.Ret);
                }

                return true;
            }

            case Op.ReturnCall or Op.ReturnCallIndirect or Op.ReturnCallRef:
                EmitTailCall(pc, in ins, h);
                return true;

            case Op.Throw:
            {
                var count = _pops[pc];
                SetPc(pc);
                Spill(h - count, count, count);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldarg_2);
                EmitInt(ins.I0);
                _il.Emit(OpCodes.Ldloc, _slots);
                _il.Emit(OpCodes.Ldloc, _scratch);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CreateException)));
                EmitThrow();
                return true;
            }

            case Op.ThrowRef:
                SetPc(pc);
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CheckException)));
                EmitThrow();
                return true;

            case Op.Select:
            {
                var skip = _il.DefineLabel();
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Conv_I4);
                _il.Emit(OpCodes.Brtrue, skip);
                CopyOperand(h - 2, h - 3);
                _il.MarkLabel(skip);
                return true;
            }

            // Variables
            case Op.GlobalGet:
            {
                var type = _module.Globals[ins.I0].Type;
                _il.Emit(OpCodes.Ldloc, GetGlobal(ins.I0));
                _il.Emit(OpCodes.Ldflda, GlobalValue);
                EmitLoadSlot(StackA(h), type.Code == ValueCode.V128 ? StackB(h) : null, type.IsRef ? StackR(h) : null);
                return true;
            }

            case Op.GlobalSet:
            {
                var type = _module.Globals[ins.I0].Type;
                _il.Emit(OpCodes.Ldloc, GetGlobal(ins.I0));
                _il.Emit(OpCodes.Ldflda, GlobalValue);
                EmitStoreSlot(StackA(h - 1), type.Code == ValueCode.V128 ? StackB(h - 1) : null, type.IsRef ? StackR(h - 1) : null);
                return true;
            }

            case Op.TableGet:
                _il.Emit(OpCodes.Ldloc, GetTable(ins.I0));
                EmitTableAddress(in ins, h);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.TableGet)));
                _il.Emit(OpCodes.Stloc, StackR(h - 1)!);
                return true;

            case Op.TableSet:
                _il.Emit(OpCodes.Ldloc, GetTable(ins.I0));
                EmitTableAddress(in ins, h - 1);
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.TableSet)));
                return true;

            case Op.MemorySize:
                _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.MemorySize)));
                _il.Emit(OpCodes.Stloc, StackA(h));
                return true;

            case Op.MemoryGrow:
                _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.MemoryGrow)));
                _il.Emit(OpCodes.Stloc, StackA(h - 1));
                EmitReloadMemories();
                EmitCheckInterrupt();
                return true;

            // The bulk memory operations do not grow the memories: the inline accesses keep their address and size
            case Op.MemoryCopy:
                _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
                _il.Emit(OpCodes.Ldloc, GetMemory(ins.I1));
                _il.Emit(OpCodes.Ldloc, StackA(h - 3));
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.BulkMemoryCopy)));
                EmitCheckInterruptAfterBulkAccess();
                return true;

            case Op.MemoryFill:
                _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
                _il.Emit(OpCodes.Ldloc, StackA(h - 3));
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.BulkMemoryFill)));
                EmitCheckInterruptAfterBulkAccess();
                return true;

            case Op.I64Add128:
                // The carry is 1 when the low half wraps
                _il.Emit(OpCodes.Ldloc, StackA(h - 4));
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Add);
                _il.Emit(OpCodes.Stloc, StackA(h - 4));
                _il.Emit(OpCodes.Ldloc, StackA(h - 3));
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Add);
                _il.Emit(OpCodes.Ldloc, StackA(h - 4));
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Clt_Un);
                _il.Emit(OpCodes.Conv_I8);
                _il.Emit(OpCodes.Add);
                _il.Emit(OpCodes.Stloc, StackA(h - 3));
                return true;

            case Op.I64Sub128:
                // The borrow is 1 when the low half of the first number is smaller
                _il.Emit(OpCodes.Ldloc, StackA(h - 3));
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Sub);
                _il.Emit(OpCodes.Ldloc, StackA(h - 4));
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Clt_Un);
                _il.Emit(OpCodes.Conv_I8);
                _il.Emit(OpCodes.Sub);
                _il.Emit(OpCodes.Stloc, StackA(h - 3));
                _il.Emit(OpCodes.Ldloc, StackA(h - 4));
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Sub);
                _il.Emit(OpCodes.Stloc, StackA(h - 4));
                return true;

            case Op.I64MulWideS or Op.I64MulWideU:
                // The high half needs the two operands, the low half is the product
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Mul);
                _il.Emit(OpCodes.Ldloc, StackA(h - 2));
                _il.Emit(OpCodes.Ldloc, StackA(h - 1));
                _il.Emit(OpCodes.Call, GetJitOp(op == Op.I64MulWideS ? nameof(JitOps.MultiplyHighSigned) : nameof(JitOps.MultiplyHighUnsigned)));
                _il.Emit(OpCodes.Stloc, StackA(h - 1));
                _il.Emit(OpCodes.Stloc, StackA(h - 2));
                return true;

            case >= Op.I32AtomicLoad and <= Op.AtomicRmwLast:
                EmitAtomic(in ins, h);
                return true;

            // References
            case Op.RefNull:
                _il.Emit(OpCodes.Ldnull);
                _il.Emit(OpCodes.Stloc, StackR(h)!);
                return true;

            case Op.RefFunc:
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Call, InstanceFunctions);
                EmitInt(ins.I0);
                _il.Emit(OpCodes.Ldelem_Ref);
                _il.Emit(OpCodes.Stloc, StackR(h)!);
                return true;

            case Op.RefIsNull:
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Ldnull);
                _il.Emit(OpCodes.Ceq);
                _il.Emit(OpCodes.Conv_I8);
                _il.Emit(OpCodes.Stloc, StackA(h - 1));
                _il.Emit(OpCodes.Ldnull);
                _il.Emit(OpCodes.Stloc, StackR(h - 1)!);
                return true;

            case Op.RefEq:
                _il.Emit(OpCodes.Ldloc, StackR(h - 2)!);
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.RefEq)));
                _il.Emit(OpCodes.Stloc, StackA(h - 2));
                _il.Emit(OpCodes.Ldnull);
                _il.Emit(OpCodes.Stloc, StackR(h - 2)!);
                return true;

            case Op.RefAsNonNull:
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CheckNonNull)));
                return true;

            case Op.BrOnNull:
            {
                var skip = _il.DefineLabel();
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Brtrue, skip);
                EmitBranch(pc, ins.I0, h - 1 - ins.I1, ins.I2, ins.Flags != 0 ? ins.I1 : 0);
                _il.MarkLabel(skip);
                return true;
            }

            case Op.BrOnNonNull:
            {
                var skip = _il.DefineLabel();
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Brfalse, skip);
                EmitBranch(pc, ins.I0, h - ins.I1, ins.I2, ins.Flags != 0 ? ins.I1 : 0);
                _il.MarkLabel(skip);
                return true;
            }

            case Op.BrOnCast or Op.BrOnCastFail:
            {
                var skip = _il.DefineLabel();
                EmitMatches(h - 1, (WasmHeapKind)(ins.Flags >> CastFlags.HeapShift), ins.I2, (ins.Flags & CastFlags.Nullable) != 0);
                _il.Emit(op == Op.BrOnCast ? OpCodes.Brfalse : OpCodes.Brtrue, skip);
                var kept = _code.BranchTables[ins.I1];
                EmitBranch(pc, ins.I0, h - kept.Arity, kept.Height, (ins.Flags & CastFlags.NeedsCopy) != 0 ? kept.Arity : 0);
                _il.MarkLabel(skip);
                return true;
            }

            case Op.LocalCopy:
                return false;

            default:
                if (TryEmitGc(in ins, h))
                    return true;

                return EmitFallback(pc, h) && EmitReloadMemories();
        }
    }
#pragma warning restore MA0051

    /// <summary>The atomic accesses: the methods of the machine select the operation with their first argument, a constant.</summary>
    private void EmitAtomic(in Instr ins, int h)
    {
        var (method, first, operands) = ins.Op switch
        {
            <= Op.I64AtomicLoad32U => (nameof(Machine.AtomicLoad), Op.I32AtomicLoad, 0),
            <= Op.I64AtomicStore32 => (nameof(Machine.AtomicStore), Op.I32AtomicStore, 1),
            >= Op.AtomicRmwFirst + (6 * 7) => (nameof(Machine.AtomicReadModifyWrite), Op.AtomicRmwFirst, 2),
            _ => (nameof(Machine.AtomicReadModifyWrite), Op.AtomicRmwFirst, 1),
        };
        EmitInt(ins.Op - first);
        _il.Emit(OpCodes.Ldloc, GetMemory(ins.I0));
        for (var i = h - operands - 1; i < h; i++)
        {
            _il.Emit(OpCodes.Ldloc, StackA(i));
            if (i == h - operands - 1)
            {
                _il.Emit(OpCodes.Ldc_I8, ins.L0);
            }
        }

        if (method == nameof(Machine.AtomicReadModifyWrite) && operands == 1)
        {
            _il.Emit(OpCodes.Ldc_I8, 0L);
        }

        _il.Emit(OpCodes.Call, GetMethod(typeof(Machine), method));
        if (method != nameof(Machine.AtomicStore))
        {
            _il.Emit(OpCodes.Stloc, StackA(h - operands - 1));
        }
    }

    private bool EmitCall(int pc, in Instr ins, int h)
    {
        if (pc + 1 >= _instrs.Length)
            return false;

        var pops = _pops[pc];
        var parameters = ins.Op == Op.Call ? pops : pops - 1;
        var bottom = h - pops;
        var results = _heights[pc + 1] - bottom;
        if (parameters < 0 || results < 0)
            return false;

        // The code reads the function, and the bits of the vectors, several times
        MaterializeRange(bottom + parameters, h);
        var parameterTypes = GetCallType(in ins).Parameters;
        for (var i = 0; i < parameters; i++)
        {
            if (parameterTypes[i].Code == ValueCode.V128)
            {
                Materialize(bottom + i);
            }
        }

        SetPc(pc);
        var done = _il.DefineLabel();
        var staticCallee = ins.Op == Op.Call && ins.I0 >= _module.ImportedFunctionCount;
        (LocalBuilder Function, LocalBuilder Typed, LocalBuilder Instance)? import = null;
        if (ins.Op == Op.Call && _imports.TryGetValue(ins.I0, out var cachedImport) && _module.Functions[ins.I0].Parameters.Length == parameters && _module.Functions[ins.I0].Results.Length == results)
        {
            // The typed entry of the import, read when the function started (or after the last call by the machine)
            import = cachedImport;
            var general = _il.DefineLabel();
            _il.Emit(OpCodes.Ldloc, cachedImport.Typed);
            _il.Emit(OpCodes.Brfalse, general);
            _il.Emit(OpCodes.Ldloc, cachedImport.Typed);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldloc, cachedImport.Instance);
            EmitTypedArgumentsAfterInstance(bottom, _module.Functions[ins.I0].Parameters);
            _il.Emit(OpCodes.Callvirt, GetTypedInvoke(_module.Functions[ins.I0].Parameters, _module.Functions[ins.I0].Results)!);
            EmitTypedResults(bottom, _module.Functions[ins.I0].Results);
            _il.Emit(OpCodes.Br, done);
            _il.MarkLabel(general);
        }

        if (staticCallee)
        {
            var callee = _module.Functions[ins.I0];
            if (GetTypedInvoke(callee.Parameters, callee.Results) is { } invoke && callee.Parameters.Length == parameters && callee.Results.Length == results)
            {
                var calleeCode = _module.Code[ins.I0 - _module.ImportedFunctionCount];
                if (_typed && ReferenceEquals(calleeCode, _code))
                {
                    // A recursive call: the method calls itself
                    _il.Emit(OpCodes.Ldarg_0);
                    EmitTypedArguments(bottom, callee.Parameters);
                    _il.Emit(OpCodes.Call, _method);
                    EmitTypedResults(bottom, callee.Results);
                    return true;
                }

                if (TryEmitInline(calleeCode, bottom))
                {
                    _callInlined = true;
                    return true;
                }

                if (TryEmitNumberCall(calleeCode, callee, bottom))
                    return true;

                // A function of the module: its typed entry, once it is compiled, or the machine
                var notCompiled = _il.DefineLabel();
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldfld, ClosureCallees);
                EmitInt(_callees.Count);
                _il.Emit(OpCodes.Ldelem_Ref);
                _il.Emit(OpCodes.Ldfld, CodeTyped);
                EmitIsInstance(invoke.DeclaringType!);
                _il.Emit(OpCodes.Dup);
                _il.Emit(OpCodes.Brfalse, notCompiled);
                _callees.Add(calleeCode);
                EmitTypedArguments(bottom, callee.Parameters);
                _il.Emit(OpCodes.Callvirt, invoke);
                EmitTypedResults(bottom, callee.Results);
                _il.Emit(OpCodes.Br, done);
                _il.MarkLabel(notCompiled);
                _il.Emit(OpCodes.Pop);
            }
        }

        switch (ins.Op)
        {
            case Op.Call:
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Call, InstanceFunctions);
                EmitInt(ins.I0);
                _il.Emit(OpCodes.Ldelem_Ref);
                break;

            case Op.CallIndirect:
            {
                var typeSlot = _types.Count;
                _types.Add(_module.Types[ins.I1]);
                if (GetCallType(in ins) is var indirectType && GetTypedInvoke(indirectType.Parameters, indirectType.Results) is { } indirectInvoke && indirectType.Parameters.Length == parameters && indirectType.Results.Length == results)
                {
                    EmitTypedIndirectCall(in ins, h, bottom, indirectType, indirectInvoke, typeSlot, done);
                }

                _il.Emit(OpCodes.Ldloc, GetTable(ins.I0));
                EmitTableAddress(in ins, h);
                EmitLoadType(typeSlot);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CallIndirectTarget)));
                break;
            }

            default:
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CallRefTarget)));
                break;
        }

        _il.Emit(OpCodes.Stloc, _callee);
        if (!staticCallee && import is null && GetCallType(in ins) is var callType && GetTypedInvoke(callType.Parameters, callType.Results) is { } dynamicInvoke && callType.Parameters.Length == parameters && callType.Results.Length == results)
        {
            EmitDynamicTypedCall(bottom, callType, dynamicInvoke, done);
        }

        MaterializeRange(bottom, bottom + parameters);
        Spill(bottom, parameters, Math.Max(parameters, results));
        _il.Emit(OpCodes.Ldarg_1);
        // The instance of the function is the caller of a host function (see WasmCaller)
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldloc, _callee);
        _il.Emit(OpCodes.Ldloc, _scratch);
        _il.Emit(OpCodes.Ldloc, _scratch);
        EmitInt(parameters);
        _il.Emit(OpCodes.Add);
        EmitLoadArgument(DepthArgument);
        _il.Emit(OpCodes.Call, ThrowsExceptions ? MachineJitCallWithExceptions : MachineJitCall);
        EmitCheckPendingException();
        Unspill(bottom, results);
        if (import is { } calledImport)
        {
            // The machine called the import: its typed entry can be published now
            EmitReadImportEntry(calledImport);
        }

        _il.MarkLabel(done);
        return true;
    }

    /// <summary>Whether a <c>return_call</c> calls the function itself.</summary>
    private bool IsSelfTailCall(in Instr ins) => ins.I0 >= _module.ImportedFunctionCount && ReferenceEquals(_module.Code[ins.I0 - _module.ImportedFunctionCount], _code);

    /// <summary>
    /// A tail call: the function itself is a loop. For the other functions, the method writes the function and its
    /// arguments, and returns: the machine calls the function (see <see cref="Machine._tailCallee"/>).
    /// </summary>
    private void EmitTailCall(int pc, in Instr ins, int h)
    {
        var bottom = h - _pops[pc];
        if (ins.Op == Op.ReturnCall && IsSelfTailCall(in ins))
        {
            // The operands are bits: they do not read the parameters
            for (var i = 0; i < _code.Locals.Length; i++)
            {
                if (i < _code.ParameterCount)
                {
                    Load(bottom + i, _localKinds[i]);
                    _il.Emit(OpCodes.Stloc, _locals[i]);
                }
                else
                {
                    EmitClearLocal(i);
                }
            }

            EmitLoop(0);
            return;
        }

        var parameters = _pops[pc];
        SetPc(pc);
        switch (ins.Op)
        {
            case Op.ReturnCall:
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Call, InstanceFunctions);
                EmitInt(ins.I0);
                _il.Emit(OpCodes.Ldelem_Ref);
                break;

            case Op.ReturnCallIndirect:
                parameters--;
                _il.Emit(OpCodes.Ldloc, GetTable(ins.I0));
                EmitTableAddress(in ins, h);
                EmitLoadType(_types.Count);
                _types.Add(_module.Types[ins.I1]);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CallIndirectTarget)));
                break;

            default:
                parameters--;
                _il.Emit(OpCodes.Ldloc, StackR(h - 1)!);
                _il.Emit(OpCodes.Call, GetJitOp(nameof(JitOps.CallRefTarget)));
                break;
        }

        _il.Emit(OpCodes.Stloc, _callee);
        _il.Emit(OpCodes.Ldarg_1);
        EmitLoadArgument(FpArgument);
        EmitInt(Math.Max(parameters, 1));
        _il.Emit(OpCodes.Add);
        _il.Emit(OpCodes.Call, MachineJitStack);
        _il.Emit(OpCodes.Stloc, _slots);
        for (var i = 0; i < parameters; i++)
        {
            EmitSlotAddress(_slots, baseLocal: null, i);
            EmitStoreSlot(StackA(bottom + i), StackB(bottom + i), StackR(bottom + i));
        }

        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldloc, _callee);
        _il.Emit(OpCodes.Stfld, MachineTailCallee);
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Stfld, MachineTailCaller);
        if (_inTry)
        {
            _il.Emit(OpCodes.Leave, _returnLabel);
        }
        else
        {
            _il.Emit(OpCodes.Ret);
        }
    }

    /// <summary>Reads a local of the function from its slot in the frame of the machine.</summary>
    private void EmitLoadLocal(int index)
    {
        EmitSlotAddress(_slots, baseLocal: null, index);
        var kind = _localKinds[index];
        if (kind == ValueKind.Reference)
        {
            _il.Emit(OpCodes.Ldfld, SlotR);
        }
        else
        {
            _il.Emit(OpCodes.Ldfld, SlotA);
            if (kind == ValueKind.V128)
            {
                EmitSlotAddress(_slots, baseLocal: null, index);
                _il.Emit(OpCodes.Ldfld, SlotB);
                _il.Emit(OpCodes.Call, BitsToVector);
            }
            else
            {
                EmitConvert(ValueKind.Bits, kind);
            }
        }

        _il.Emit(OpCodes.Stloc, _locals[index]);
    }

    /// <summary>Sets a local of the function to its default value.</summary>
    private void EmitClearLocal(int index)
    {
        switch (_localKinds[index])
        {
            case ValueKind.I32:
                _il.Emit(OpCodes.Ldc_I4_0);
                break;
            case ValueKind.F32:
                _il.Emit(OpCodes.Ldc_R4, 0f);
                break;
            case ValueKind.F64:
                _il.Emit(OpCodes.Ldc_R8, 0d);
                break;
            case ValueKind.Reference:
                _il.Emit(OpCodes.Ldnull);
                break;
            case ValueKind.V128:
                _il.Emit(OpCodes.Ldc_I8, 0L);
                _il.Emit(OpCodes.Ldc_I8, 0L);
                _il.Emit(OpCodes.Call, BitsToVector);
                break;
            default:
                _il.Emit(OpCodes.Ldc_I8, 0L);
                break;
        }

        _il.Emit(OpCodes.Stloc, _locals[index]);
    }

    /// <summary>Reads the typed entry of an imported function and its instance (see <see cref="ManagedFunction.Typed"/>): null when the function is not compiled yet, or is a host function.</summary>
    private void EmitReadImportEntry((LocalBuilder Function, LocalBuilder Typed, LocalBuilder Instance) import)
    {
        _il.Emit(OpCodes.Ldloc, import.Function);
        _il.Emit(OpCodes.Ldfld, ThrowsExceptions ? FunctionTypedWithExceptions : FunctionTyped);
        EmitIsInstance(import.Typed.LocalType);
        _il.Emit(OpCodes.Stloc, import.Typed);
        _il.Emit(OpCodes.Ldloc, import.Function);
        _il.Emit(OpCodes.Ldfld, FunctionTypedInstance);
        _il.Emit(OpCodes.Stloc, import.Instance);
    }

    /// <summary>
    /// Replaces the object on the stack with null when its type is not <paramref name="type"/>, a sealed class: the same as
    /// <c>isinst</c>, which must not be used. The JIT of .NET expands <c>isinst</c> and <c>castclass</c> after its other
    /// optimizations, and can then consider that a loop without calls, after the instruction, has a safe point. The runtime
    /// cannot suspend the thread that runs such a loop: the next garbage collection blocks the process, with the thread of
    /// the interruptions.
    /// </summary>
    private void EmitIsInstance(Type type)
    {
        Debug.Assert(type.IsSealed, "The type of the object is compared to the type");
        var done = _il.DefineLabel();
        _il.Emit(OpCodes.Dup);
        _il.Emit(OpCodes.Brfalse, done);
        _il.Emit(OpCodes.Dup);
        _il.Emit(OpCodes.Call, ObjectGetType);
        _il.Emit(OpCodes.Ldtoken, type);
        _il.Emit(OpCodes.Call, TypeFromHandle);
        _il.Emit(OpCodes.Call, TypeEquality);
        _il.Emit(OpCodes.Brtrue, done);
        _il.Emit(OpCodes.Pop);
        _il.Emit(OpCodes.Ldnull);
        _il.MarkLabel(done);
    }

    /// <summary>Pushes the index of an indirect call in its table (an unsigned 64-bit number): the operand of a 32-bit table is the low bits of its slot.</summary>
    private void EmitTableAddress(in Instr ins, int h)
    {
        _il.Emit(OpCodes.Ldloc, StackA(h - 1));
        if (!_module.Tables[ins.I0].Is64)
        {
            _il.Emit(OpCodes.Conv_U4);
            _il.Emit(OpCodes.Conv_U8);
        }
    }

    /// <summary>Pushes the type of an indirect call or of a GC instruction (see <see cref="JitClosure.Types"/>).</summary>
    private void EmitLoadType(int typeSlot)
    {
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldfld, ClosureTypes);
        EmitInt(typeSlot);
        _il.Emit(OpCodes.Ldelem_Ref);
    }

    /// <summary>
    /// The indirect call of a compiled function of the expected type, whose typed entry is known (see
    /// <see cref="ManagedFunction.Typed"/>): the code reads the table, compares the type and calls the entry, then jumps to
    /// <paramref name="done"/>. The other cases (an index out of the table, a null element, a host function, a subtype, a
    /// function that is not compiled) continue with the general path, which reports the traps.
    /// </summary>
    private void EmitTypedIndirectCall(in Instr ins, int h, int bottom, DefinedType type, MethodInfo invoke, int typeSlot, Label done)
    {
        var general = _il.DefineLabel();
        var generalPop = _il.DefineLabel();
        var table = GetTable(ins.I0);
        EmitTableAddress(in ins, h);
        _il.Emit(OpCodes.Stloc, _address);
        _il.Emit(OpCodes.Ldloc, _address);
        _il.Emit(OpCodes.Ldloc, table);
        _il.Emit(OpCodes.Call, TableSize);
        _il.Emit(OpCodes.Bge_Un, general);
        _il.Emit(OpCodes.Ldloc, table);
        _il.Emit(OpCodes.Call, TableElements);
        _il.Emit(OpCodes.Ldloc, _address);
        _il.Emit(OpCodes.Conv_I4);
        _il.Emit(OpCodes.Ldelem_Ref);
        EmitIsInstance(typeof(CodeFunction));
        _il.Emit(OpCodes.Stloc, _codeCallee);
        _il.Emit(OpCodes.Ldloc, _codeCallee);
        _il.Emit(OpCodes.Brfalse, general);
        _il.Emit(OpCodes.Ldloc, _codeCallee);
        _il.Emit(OpCodes.Call, FunctionDefinedType);
        EmitLoadType(typeSlot);
        _il.Emit(OpCodes.Bne_Un, general);
        _il.Emit(OpCodes.Ldloc, _codeCallee);
        _il.Emit(OpCodes.Ldfld, ThrowsExceptions ? FunctionTypedWithExceptions : FunctionTyped);
        EmitIsInstance(invoke.DeclaringType!);
        _il.Emit(OpCodes.Dup);
        _il.Emit(OpCodes.Brfalse, generalPop);
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldloc, _codeCallee);
        _il.Emit(OpCodes.Call, CodeFunctionInstance);
        EmitTypedArgumentsAfterInstance(bottom, type.Parameters);
        _il.Emit(OpCodes.Callvirt, invoke);
        EmitTypedResults(bottom, type.Results);
        _il.Emit(OpCodes.Br, done);
        _il.MarkLabel(generalPop);
        _il.Emit(OpCodes.Pop);
        _il.MarkLabel(general);
    }

    /// <summary>The type of the function that a call expects: the type of the import, or the type of the indirect call.</summary>
    private DefinedType GetCallType(in Instr ins) => ins.Op == Op.Call ? _module.Functions[ins.I0] : _module.Types[ins.I1];

    /// <summary>
    /// Calls the typed entry of the callee (in <see cref="_callee"/>) when it is a compiled function of a module, and jumps
    /// to <paramref name="done"/>; otherwise, continues with the call by the machine. The callee has the type of the call
    /// (the link and the indirect calls check it): its parameters and its result are the same numbers.
    /// </summary>
    private void EmitDynamicTypedCall(int bottom, DefinedType type, MethodInfo invoke, Label done)
    {
        var notTypedPop = _il.DefineLabel();

        // A host function has no typed entry
        _il.Emit(OpCodes.Ldloc, _callee);
        _il.Emit(OpCodes.Ldfld, ThrowsExceptions ? FunctionTypedWithExceptions : FunctionTyped);
        EmitIsInstance(invoke.DeclaringType!);
        _il.Emit(OpCodes.Dup);
        _il.Emit(OpCodes.Brfalse, notTypedPop);

        // The callee can be a function of another instance
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldloc, _callee);
        _il.Emit(OpCodes.Ldfld, FunctionTypedInstance);
        EmitTypedArgumentsAfterInstance(bottom, type.Parameters);
        _il.Emit(OpCodes.Callvirt, invoke);
        EmitTypedResults(bottom, type.Results);
        _il.Emit(OpCodes.Br, done);
        _il.MarkLabel(notTypedPop);
        _il.Emit(OpCodes.Pop);
    }

    /// <summary>Runs an instruction with the interpreter (<see cref="Machine.JitExecute"/>): its operands are written to the stack of the machine, and its results are read from it.</summary>
    private bool EmitFallback(int pc, int h)
    {
        if (pc + 1 >= _instrs.Length)
            return false;

        var pops = _pops[pc];
        var bottom = h - pops;
        var results = _heights[pc + 1] - bottom;
        if (results is < 0 or > 16)
            return false;

        // The machine reads the operands of the stack only, but the instruction is not known: all the operands are bits
        MaterializeAll(h);
        Spill(bottom, pops, Math.Max(pops, results));
        _il.Emit(OpCodes.Ldarg_1);
        EmitLoadInstr(pc);
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldloc, _scratch);
        EmitInt(pops);
        _il.Emit(OpCodes.Add);
        _il.Emit(OpCodes.Call, MachineJitExecute);
        Unspill(bottom, results);
        return true;
    }
}

/// <summary>The data of the .NET code of a function: the first argument of its method.</summary>
internal sealed class JitClosure
{
    public required CompiledCode Code;

    public required Instr[] Instrs;

    /// <summary>The code of the functions of the module that the function calls (their typed entries, see <see cref="CompiledCode.Typed"/>).</summary>
    public required CompiledCode[] Callees;

    /// <summary>The same for the functions whose parameters and first result are numbers.</summary>
    public required JitNumberCallees NumberCallees;

    /// <summary>The types of the indirect calls and of the GC instructions of the function.</summary>
    public required DefinedType[] Types;
}

/// <summary>The functions that a compiled function calls and whose parameters and first result are numbers, by number of parameters: the arrays have the types of the delegates, so the code does not cast them.</summary>
internal sealed class JitNumberCallees
{
    public JitCallee<JitTyped0>[] Callees0 = [];

    public JitCallee<JitTyped1>[] Callees1 = [];

    public JitCallee<JitTyped2>[] Callees2 = [];

    public JitCallee<JitTyped3>[] Callees3 = [];

    public JitCallee<JitTyped4>[] Callees4 = [];

    public JitCallee<JitTyped5>[] Callees5 = [];

    public JitCallee<JitTyped6>[] Callees6 = [];

    public JitCallee<JitTyped7>[] Callees7 = [];

    public JitCallee<JitTyped8>[] Callees8 = [];
}

// The typed entries of the functions whose parameters and result are numbers (see CompiledCode.Typed): the frame pointer is
// the first free slot of the stack of the machine, the depth is the number of frames of .NET code with this one (see
// Machine._jitDepthLimit), the parameters are the bits of the numbers, and the result is 0 when the function has no result
internal delegate long JitTyped0(Machine machine, ManagedInstance instance, int fp, int depth);

internal delegate long JitTyped1(Machine machine, ManagedInstance instance, long p0, int fp, int depth);

internal delegate long JitTyped2(Machine machine, ManagedInstance instance, long p0, long p1, int fp, int depth);

internal delegate long JitTyped3(Machine machine, ManagedInstance instance, long p0, long p1, long p2, int fp, int depth);

internal delegate long JitTyped4(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, int fp, int depth);

internal delegate long JitTyped5(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, long p4, int fp, int depth);

internal delegate long JitTyped6(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, long p4, long p5, int fp, int depth);

internal delegate long JitTyped7(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, long p4, long p5, long p6, int fp, int depth);

internal delegate long JitTyped8(Machine machine, ManagedInstance instance, long p0, long p1, long p2, long p3, long p4, long p5, long p6, long p7, int fp, int depth);
