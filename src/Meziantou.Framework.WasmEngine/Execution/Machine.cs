using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The interpreter of a store. The values are on a stack of slots: a frame has its locals (the parameters first) and its
/// operands. The calls between interpreted functions do not use the .NET stack; the calls of host functions and of the
/// functions compiled to .NET code do.
/// </summary>
internal sealed unsafe partial class Machine
{
    private const int InitialStackSize = 1024;

    private readonly ManagedStore _store;
    private readonly WasmRuntime _runtime;
    private readonly int _maxSlots;
    private readonly int _maxFrames;
    private Slot[] _stack = new Slot[InitialStackSize];
    private Frame[] _frames = new Frame[64];
    private int _frameCount;
    // The number of frames of .NET code of the running calls, when the .NET code calls the machine (see JitCall): the .NET
    // code gives its depth as an argument to its callees
    private int _nativeDepth;
    private int _top;

    // The number of frames when the running loop of the interpreter started: it returns when it ends the frame above (a
    // field instead of a parameter of Execute, so that the loop has one more register)
    private int _entryFrames;

    // The end of the slots used since the outermost call started: they are cleared when it returns, so that the frames
    // of the finished calls do not keep their references alive
    private int _highWater;
    // Set by the timer of the interruptions of the runtime (see RequestInterruptCheck); the compiled code reads it
    internal bool _interruptRequested;

    // The index of the machine in its timer, or -1 (InterruptionTimer uses it, under its lock)
    internal int _interruptionIndex = -1;

    // Whether _interruptRequested stays set: the machine checks the interruption each time it can
    private readonly bool _alwaysChecksInterrupt;

    // The timestamp of the next call of the action of the store, when the platform has no threads for the timer, or null
    private long? _nextInterruptPoll;
    private readonly int _compilationThreshold;

    // The number of backward branches of the interpreted calls of a function after which a call continues in .NET code
    // (see TryOsr)
    private readonly int _osrThreshold;

    // The arguments and the results of the host functions being called (see CallHost)
    private WasmValue[] _values = new WasmValue[16];
    private int _valueCount;

    // The number of running calls of the host (see Invoke)
    private int _invocations;

    [StructLayout(LayoutKind.Auto)]
    private struct Frame
    {
        public CodeFunction Function;
        public int Pc;
        public int Fp;
    }

    public Machine(ManagedStore store)
    {
        _store = store;
        _runtime = store.Runtime;
        var stackSize = Math.Max(_runtime.Options.MaxStackSize, 16 * 1024);
        _maxSlots = Math.Max(stackSize / 8, 4096);
        _maxFrames = Math.Max(stackSize / 32, 512);
        _compilationThreshold = _runtime.Options.CompilationThreshold;
        _osrThreshold = _compilationThreshold < 0 ? int.MaxValue : _runtime.Options.OsrThreshold ?? Math.Max(_compilationThreshold, 1) * OsrIterationsPerCall;

        _alwaysChecksInterrupt = _runtime.Options.InterruptsAllLoops;

        // Only the stores that can interrupt their code are asked to call their action
        if (store.Options.CheckInterrupt is not null && (_runtime.Options.PollsInterruptions || !_runtime.Interruptions.Register(this)))
        {
            _alwaysChecksInterrupt = true;
            _nextInterruptPoll = Stopwatch.GetTimestamp() + _runtime.Interruptions.Interval;
        }

        _interruptRequested = _alwaysChecksInterrupt;
    }

    public Slot[] Stack => _stack;

    /// <summary>Whether the machine runs code, or a host function that the code calls.</summary>
    public bool IsRunning => _invocations > 0;

    /// <summary>The store whose code the machine runs.</summary>
    public ManagedStore Store => _store;

    /// <summary>The first slot that is not used by the running calls.</summary>
    public int Top
    {
        get => _top;
        set => _top = value;
    }

    /// <summary>Calls a function with the arguments of the host.</summary>
    /// <param name="function">The function.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="results">Receives the results.</param>
    /// <param name="caller">The instance given to a host function as its caller (the instance of a start function), or null when the host calls the function.</param>
    public void Invoke(ManagedFunction function, ReadOnlySpan<WasmValue> arguments, Span<WasmValue> results, ManagedInstance? caller = null)
    {
        var type = function.DefinedType;
        var fp = _top;
        var size = Math.Max(type.Parameters.Length, type.Results.Length);
        EnsureCapacity(fp + size);
        var kinds = type.NumberKinds;
        if (kinds.Parameters is { } parameterKinds)
        {
            var slots = _stack.AsSpan(fp, parameterKinds.Length);
            for (var i = 0; i < slots.Length; i++)
            {
                // A number of the expected kind is the bits of the slot (the conversion reports the other values)
                ref readonly var argument = ref arguments[i];
                if (argument.Kind != parameterKinds[i])
                {
                    _store.ToSlot(argument, type.Parameters[i]);
                }

                SetNumber(ref slots[i], argument.Bits);
            }
        }
        else
        {
            for (var i = 0; i < arguments.Length; i++)
            {
                _stack[fp + i] = _store.ToSlot(arguments[i], type.Parameters[i]);
            }
        }

        // The slots of the running calls that this call interrupts are still used after it: the machine does not give them to
        // the action of the store (see CheckInterruptSlow)
        var savedTop = _top;
        var savedHighWater = _highWater;
        _top = fp + type.Parameters.Length;
        _highWater = fp + size;
        _invocations++;
        try
        {
            Call(function, fp, caller);
            ThrowPendingException();
            if (kinds.Results is { } resultKinds)
            {
                var slots = _stack.AsSpan(fp, resultKinds.Length);
                for (var i = 0; i < slots.Length; i++)
                {
                    var kind = resultKinds[i];
                    var bits = slots[i].A;
                    results[i] = WasmValue.FromNumberBits(kind, kind is WasmValueKind.I32 or WasmValueKind.F32 ? (int)bits : bits);
                }
            }
            else
            {
                for (var i = 0; i < results.Length; i++)
                {
                    results[i] = _stack[fp + i].ToValue(type.Results[i]);
                }
            }
        }
        finally
        {
            // The code uses the addresses of the memories of the instance: they are not collected while it runs
            GC.KeepAlive(function);
            _invocations--;
            _top = savedTop;
            var end = Math.Min(_highWater, _stack.Length);
            _stack.AsSpan(fp, end - fp).Clear();
            _highWater = Math.Max(savedHighWater, fp);
        }
    }

    /// <summary>
    /// Calls a function whose arguments are at <paramref name="fp"/>: its results are written at <paramref name="fp"/>.
    /// <paramref name="caller"/> is the instance of the calling code, given to a host function (see <see cref="WasmCaller"/>).
    /// </summary>
    public void Call(ManagedFunction function, int fp, ManagedInstance? caller)
    {
        CallUntilTailCall(function, fp, caller);
        if (_tailCallee is not null)
        {
            CallTailCallees(fp);
        }
    }

    /// <summary>
    /// The WebAssembly exception that a function did not catch: the function returns to its caller, which reads this field.
    /// An exception of .NET costs microseconds, so it is thrown only to the host, and to the code of the modules that throw
    /// no exceptions, which does not read the field (see <see cref="ModuleInfo.ThrowsExceptions"/>). The host functions throw
    /// exceptions of .NET.
    /// </summary>
    internal ManagedException? _pendingException;

    /// <summary>Returns the exception that the called function did not catch, or null, and resets it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ManagedException? TakePendingException()
    {
        var exception = _pendingException;
        if (exception is not null)
        {
            _pendingException = null;
        }

        return exception;
    }

    /// <summary>Throws the exception that the called function did not catch as an exception of .NET.</summary>
    /// <exception cref="WasmThrowException">The function threw an exception.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowPendingException()
    {
        if (TakePendingException() is { } exception)
            throw new WasmThrowException(exception);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CallTailCallees(int fp)
    {
        while (TakeTailCall(out var caller) is { } callee)
        {
            CallUntilTailCall(callee, fp, caller);
        }
    }

    /// <summary>
    /// The function that the .NET code tail-calls (<c>return_call</c>): the code writes the arguments at its frame pointer and
    /// this field, and returns; the machine calls the function instead of the .NET code, so that the tail calls do not use
    /// the stack of .NET.
    /// </summary>
    internal ManagedFunction? _tailCallee;

    /// <summary>The instance of the function that makes the tail call (the caller of a host function).</summary>
    internal ManagedInstance? _tailCaller;

    /// <summary>Returns the pending tail call, and resets it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ManagedFunction? TakeTailCall(out ManagedInstance? caller)
    {
        caller = null;
        if (_tailCallee is not { } callee)
            return null;

        caller = _tailCaller;
        _tailCallee = null;
        _tailCaller = null;
        return callee;
    }

    /// <summary>Calls a function as <see cref="Call"/>, but leaves the tail call of its .NET code to the caller (see <see cref="TakeTailCall"/>).</summary>
    private void CallUntilTailCall(ManagedFunction function, int fp, ManagedInstance? caller)
    {
        if (function is CodeFunction code)
        {
            var compiledCode = code.Code;
            if (compiledCode.Compiled is null && ShouldCompile(compiledCode))
            {
                TryCompile(code);
            }

            if (compiledCode.Compiled is { } compiled)
            {
                CallCompiled(code, compiled, fp);
            }
            else
            {
                Run(code, fp);
            }
        }
        else
        {
            CallHost((HostFunction)function, fp, caller);
        }
    }

    /// <summary>Counts the calls of an interpreted function: whether it must be compiled to .NET code.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ShouldCompile(CompiledCode code) => _compilationThreshold >= 0 && !code.CompilationFailed && ++code.CallCount > _compilationThreshold;

    /// <summary>Whether a called function is interpreted: it is not compiled, and this call does not compile it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsInterpreted(CodeFunction function) => function.Code.Compiled is null && !(ShouldCompile(function.Code) && CompileForCall(function));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TryCompile(CodeFunction function)
    {
        var code = function.Code;
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            code.CompilationFailed = true;
            return;
        }

        // The compilers need more stack than the interpreter: another call compiles the function
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return;

        // One thread compiles the function, the others interpret it meanwhile (the read avoids an interlocked write per call)
        if (Volatile.Read(ref code.CompilationStarted) != 0 || Interlocked.Exchange(ref code.CompilationStarted, 1) != 0)
            return;

        JitFunction? compiled;
        try
        {
            compiled = IlCompiler.Compile(function);
        }
#pragma warning disable CA1031 // A failure of the compiler must not fail the call: the function is interpreted
        catch (Exception ex) when (!JitOps.ThrowOnInvalidProgram && ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            // A function the compiler does not handle is interpreted
            compiled = null;
        }

        if (compiled is null)
        {
            code.PendingTyped = null;
            code.CompilationFailed = true;
        }
        else
        {
            Volatile.Write(ref code.Compiled, compiled);
        }
    }

    private void CallCompiled(CodeFunction function, JitFunction compiled, int fp)
    {
        // The frames of the machine and of the host before this one can be large, and the machine can run on another
        // thread than before: the stack of .NET is checked when this frame is below the bound of the small frames, or on
        // another thread
        CheckStackFromMachine();
        var depth = _nativeDepth + 1;
        if (depth + _frameCount > _maxFrames)
            throw Traps.StackOverflow();

        // The interpreted frames do not change while the .NET code runs (the calls of the machine end their frames)
        var savedTop = _top;
        var savedLimit = _jitDepthLimit;
        _jitDepthLimit = _maxFrames - _frameCount;
        try
        {
        Start:
            compiled(this, function.Instance, fp, depth);
            if (function.Entry is null)
            {
                PublishEntries(function, compiled);
            }

            if (_tailCallee is CodeFunction { Code.Compiled: { } nextCompiled } next)
            {
                // A tail call to another compiled function: it replaces the frame
                _tailCallee = null;
                _tailCaller = null;
                function = next;
                compiled = nextCompiled;
                goto Start;
            }
        }
        finally
        {
            _jitDepthLimit = savedLimit;
            _top = savedTop;
        }
    }

    /// <summary>Publishes the entries of a function whose code ran: the compiled callers can call it directly.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PublishEntries(CodeFunction function, JitFunction compiled)
    {
        if (function.Code.PendingTyped is { } typed)
        {
            Volatile.Write(ref function.Code.Typed, typed);
            function.Code.PendingTyped = null;
            Interlocked.MemoryBarrier();
            Volatile.Read(ref function.Code.Callee)?.Publish(typed);
        }

        // The compiled callers that find the function at run time read the entries of the function
        if (function.TypedWithExceptions is null && function.Code.Typed is { } published)
        {
            Volatile.Write(ref function.TypedWithExceptions, published);
            if (!function.Instance.Module.Info.ThrowsExceptions)
            {
                Volatile.Write(ref function.Typed, published);
            }
        }

        Volatile.Write(ref function.Entry, compiled);
    }

    private void CallHost(HostFunction function, int fp, ManagedInstance? caller)
    {
        if (function.ParameterKinds is { } numberParameters && function.ResultKinds is { } numberResults)
        {
            var numberCount = numberParameters.Length + numberResults.Length;
            if (numberCount <= SmallHostNumbers.Length)
            {
                // The buffer is in this frame: a call less for the most frequent functions
                var buffer = default(SmallHostNumbers);
                CallHostWithNumbers(function, numberParameters, numberResults, fp, caller, buffer);
                return;
            }

            if (numberCount <= HostNumbers.Length)
            {
                CallHostWithNumbers(function, numberParameters, numberResults, fp, caller);
                return;
            }
        }

        CallHostWithValues(function, fp, caller);
    }

    /// <summary>Calls a host function whose values are in a buffer of the machine: the functions that have references or vectors, or many values.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CallHostWithValues(HostFunction function, int fp, ManagedInstance? caller)
    {
        var type = function.DefinedType;
        var parameters = type.Parameters;
        var resultTypes = type.Results;

        // The arguments and the results are in a buffer of the machine, used as a stack (the callback can call WebAssembly
        // again): a larger buffer replaces it when it is full, the running callbacks keep the previous one
        var count = parameters.Length + resultTypes.Length;
        var start = _valueCount;
        if (start + count > _values.Length)
        {
            _values = new WasmValue[Math.Max(_values.Length * 2, start + count)];
        }

        var values = _values;
        var arguments = values.AsSpan(start, parameters.Length);
        var results = values.AsSpan(start + parameters.Length, resultTypes.Length);
        var parameterKinds = function.ParameterKinds;
        var resultKinds = function.ResultKinds;
        for (var i = 0; i < arguments.Length; i++)
        {
            if (parameterKinds is null)
            {
                arguments[i] = _stack[fp + i].ToValue(parameters[i]);
            }
            else
            {
                var kind = parameterKinds[i];
                var bits = _stack[fp + i].A;
                arguments[i] = WasmValue.FromNumberBits(kind, kind is WasmValueKind.I32 or WasmValueKind.F32 ? (int)bits : bits);
            }
        }

        for (var i = 0; i < results.Length; i++)
        {
            results[i] = resultKinds is null ? WasmValue.Default(resultTypes[i].ToPublic()) : WasmValue.FromNumberBits(resultKinds[i], 0);
        }

        var savedTop = _top;
        _top = fp + Math.Max(parameters.Length, resultTypes.Length);
        _valueCount = start + count;
        try
        {
            if (function.Callback is { } callback)
            {
                callback(arguments, results);
            }
            else
            {
                function.CallerCallback!(new WasmCaller(_store, caller), arguments, results);
            }

            _top = savedTop;
            EnsureCapacity(fp + results.Length);
            for (var i = 0; i < results.Length; i++)
            {
                // A number of the expected kind is the bits of the slot (the conversion reports the other values)
                _stack[fp + i] = resultKinds is not null && results[i].Kind == resultKinds[i] ? new Slot { A = results[i].Bits } : _store.ToSlot(results[i], resultTypes[i]);
            }
        }
        finally
        {
            _top = savedTop;
            _valueCount = start;
            values.AsSpan(start, count).Clear();
        }
    }

    /// <summary>The arguments and the results of a host function whose values are numbers, on the stack of .NET (see <see cref="CallHostWithNumbers(HostFunction, WasmValueKind[], WasmValueKind[], int, ManagedInstance?, Span{WasmValue})"/>).</summary>
    [InlineArray(Length)]
    private struct HostNumbers
    {
        public const int Length = 8;

        private WasmValue _element;
    }

    /// <summary>The buffer of the host functions that have few numbers: a smaller frame to clear (a large one is cleared with <c>dc zva</c> on ARM64, which costs more than the call).</summary>
    [InlineArray(Length)]
    private struct SmallHostNumbers
    {
        public const int Length = 4;

        private WasmValue _element;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CallHostWithNumbers(HostFunction function, WasmValueKind[] parameterKinds, WasmValueKind[] resultKinds, int fp, ManagedInstance? caller)
    {
        var buffer = default(HostNumbers);
        CallHostWithNumbers(function, parameterKinds, resultKinds, fp, caller, buffer);
    }

    /// <summary>
    /// Calls a host function whose parameters and results are numbers (<paramref name="parameterKinds"/>, <paramref name="resultKinds"/>):
    /// the values are in a buffer on the stack of .NET (<paramref name="values"/>), which is not cleared after the call and
    /// whose writes do not mark the cards of the GC, unlike the buffer of the machine (see <see cref="CallHost"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CallHostWithNumbers(HostFunction function, WasmValueKind[] parameterKinds, WasmValueKind[] resultKinds, int fp, ManagedInstance? caller, Span<WasmValue> values)
    {
        var arguments = values[..parameterKinds.Length];
        var results = values.Slice(parameterKinds.Length, resultKinds.Length);
        var stack = _stack;
        for (var i = 0; i < arguments.Length; i++)
        {
            var kind = parameterKinds[i];
            var bits = stack[fp + i].A;
            arguments[i] = WasmValue.FromNumberBits(kind, kind is WasmValueKind.I32 or WasmValueKind.F32 ? (int)bits : bits);
        }

        for (var i = 0; i < results.Length; i++)
        {
            results[i] = WasmValue.FromNumberBits(resultKinds[i], 0);
        }

        var savedTop = _top;
        _top = fp + Math.Max(arguments.Length, results.Length);
        try
        {
            if (function.Callback is { } callback)
            {
                callback(arguments, results);
            }
            else
            {
                function.CallerCallback!(new WasmCaller(_store, caller), arguments, results);
            }

            _top = savedTop;
            EnsureCapacity(fp + results.Length);
            stack = _stack;
            for (var i = 0; i < results.Length; i++)
            {
                // A number of the expected kind is the bits of the slot (the conversion reports the other values)
                ref readonly var result = ref results[i];
                stack[fp + i] = result.Kind == resultKinds[i] ? new Slot { A = result.Bits } : _store.ToSlot(result, function.DefinedType.Results[i]);
            }
        }
        finally
        {
            _top = savedTop;
        }
    }

    /// <summary>
    /// Calls a function that is not interpreted by the running loop, and returns the WebAssembly exception it throws, or null.
    /// </summary>
    private ManagedException? CallExternal(ManagedFunction function, int fp, int top, ManagedInstance caller)
    {
        var savedTop = _top;
        _top = top;
        try
        {
            Call(function, fp, caller);
            return TakePendingException();
        }
        catch (WasmThrowException ex) when (ex.Exception is ManagedException exception)
        {
            return exception;
        }
        finally
        {
            _top = savedTop;
        }
    }

    /// <summary>
    /// Calls a function as <see cref="CallExternal"/> for a tail call of the running loop, and the functions that it
    /// tail-calls, until a function that the loop interprets, which it leaves in <see cref="_tailCallee"/>: the loop does not
    /// call itself, so the tail calls between the interpreted and the compiled functions do not use the stack of .NET.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private ManagedException? CallExternalTail(ManagedFunction function, int fp, ManagedInstance caller)
    {
        var savedTop = _top;
        try
        {
            while (true)
            {
                _top = fp + function.DefinedType.Parameters.Length;
                CallUntilTailCall(function, fp, caller);
                if (_pendingException is not null)
                    return TakePendingException();

                if (_tailCallee is not { } callee || (callee is CodeFunction code && IsInterpreted(code)))
                    return null;

                function = callee;
                caller = _tailCaller!;
                _tailCallee = null;
            }
        }
        catch (WasmThrowException ex) when (ex.Exception is ManagedException exception)
        {
            return exception;
        }
        finally
        {
            _tailCaller = null;
            _top = savedTop;
        }
    }

    /// <summary>Evaluates a constant expression of an instance.</summary>
    public Slot Evaluate(CompiledCode code, ManagedInstance instance)
    {
        // Most expressions are one instruction: a segment can have thousands of them
        if (code.Code is { Length: 2 } instrs && instrs[1].Op == Op.End)
        {
            ref readonly var ins = ref instrs[0];
            switch (ins.Op)
            {
                case Op.I32Const or Op.I64Const or Op.F32Const or Op.F64Const:
                    return new Slot { A = ins.L0 };

                case Op.RefNull:
                    return default;

                case Op.RefFunc:
                    return new Slot { R = instance.Functions[ins.I0] };

                case Op.GlobalGet:
                    return instance.Globals[ins.I0].Value;
            }
        }

        var function = new CodeFunction(_store, code.ConstantExpressionType ??= _runtime.Registry.GetFunctionType([], code.Results), instance, code);
        var fp = _top;
        EnsureCapacity(fp + code.FrameSize);
        Run(function, fp);
        var result = _stack[fp];
        _stack[fp] = default;
        return result;
    }

    private void EnsureCapacity(int size)
    {
        if (size > _stack.Length)
        {
            Array.Resize(ref _stack, Math.Max(size, Math.Min(_stack.Length * 2, Math.Max(_maxSlots, size))));
        }
    }

    /// <summary>Starts a frame: the locals that are not parameters are zeroed. Returns the first slot of the operands.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int EnterFrame(CompiledCode code, int fp)
    {
        var end = fp + code.FrameSize;
        if (end > _stack.Length)
        {
            if (end > _maxSlots)
                Traps.Throw(Traps.StackOverflow());

            EnsureCapacity(end);
        }

        if (end > _highWater)
        {
            _highWater = end;
        }

        var locals = code.Locals.Length;
        var parameters = code.ParameterCount;
        if (locals > parameters)
        {
            Array.Clear(_stack, fp + parameters, locals - parameters);
        }

        return fp + locals;
    }

    private void PushFrame(CodeFunction function, int pc, int fp)
    {
        if (_frameCount + _nativeDepth >= _maxFrames)
            throw Traps.StackOverflow();

        if (_frameCount == _frames.Length)
        {
            Array.Resize(ref _frames, _frames.Length * 2);
        }

        _frames[_frameCount++] = new Frame { Function = function, Pc = pc, Fp = fp };
    }

    /// <summary>Asks the running code to call <see cref="WasmStoreOptions.CheckInterrupt"/> (the timer of the interruptions of the runtime calls it at each interval).</summary>
    internal void RequestInterruptCheck() => Volatile.Write(ref _interruptRequested, value: true);

    /// <summary>
    /// Lets the host interrupt the running code (<see cref="WasmStoreOptions.CheckInterrupt"/>), when the timer of the
    /// interruptions asked for it: the running code reads a field of the machine (the read is volatile, so that the loops
    /// read it again).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CheckInterrupt()
    {
        if (Volatile.Read(ref _interruptRequested))
        {
            CheckInterruptSlow();
        }
    }

    /// <summary>
    /// The size, in bytes, of the bulk memory instructions after which the compiled code checks the interruption: the largest
    /// function runs its smaller ones in a few milliseconds. The loops and the interpreter check in any case.
    /// </summary>
    internal const int InterruptibleBulkSize = 256;

    /// <summary>Calls <see cref="WasmStoreOptions.CheckInterrupt"/> (the compiled code calls it when <see cref="_interruptRequested"/> is set).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void CheckInterruptSlow()
    {
        Volatile.Write(ref _interruptRequested, _alwaysChecksInterrupt);
        if (_store.Options.CheckInterrupt is not { } checkInterrupt)
            return;

        if (_nextInterruptPoll is { } nextPoll)
        {
            var now = Stopwatch.GetTimestamp();
            if (now < nextPoll)
                return;

            _nextInterruptPoll = now + _runtime.Interruptions.Interval;
        }

        // The action can call functions of the store: their frames are after all the slots that the interrupted code uses
        var savedTop = _top;
        _top = Math.Max(_top, _highWater);
        try
        {
            checkInterrupt();
        }
        catch
        {
            _runtime.Telemetry.RecordInterruption();
            throw;
        }
        finally
        {
            _top = savedTop;
        }
    }

    /// <summary>Runs an interpreted function whose arguments are at <paramref name="fp"/>.</summary>
    public void Run(CodeFunction function, int fp)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw Traps.StackOverflow();

        var entryFrames = _frameCount;
        var savedEntryFrames = _entryFrames;
        var savedTop = _top;
        _entryFrames = entryFrames;
        try
        {
            Execute(function, fp);
        }
        finally
        {
            _frameCount = entryFrames;
            _entryFrames = savedEntryFrames;
            _top = savedTop;
        }
    }

    private static ulong Address(ManagedMemory memory, long value) => memory.Is64 ? (ulong)value : (uint)value;

    private static ulong Address(ManagedTable table, long value) => table.Info.Is64 ? (ulong)value : (uint)value;

    /// <summary>
    /// Copies a slot: the reference is written only when one of the slots has one, because the write of a reference in an
    /// array calls the write barrier of the GC (most values are numbers).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopySlot(ref Slot source, ref Slot destination)
    {
        destination.A = source.A;
        destination.B = source.B;
        var reference = source.R;
        if (reference is not null || destination.R is not null)
        {
            destination.R = reference;
        }
    }

    /// <summary>Writes a number to a slot (see <see cref="CopySlot"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetNumber(ref Slot slot, long value)
    {
        slot.A = value;
        slot.B = 0;
        if (slot.R is not null)
        {
            slot.R = null;
        }
    }

    private static void CopySlots(Slot[] stack, int source, int destination, int count)
    {
        if (source != destination && count > 0)
        {
            Array.Copy(stack, source, stack, destination, count);
        }
    }

    /// <summary>
    /// Moves the <paramref name="arity"/> values at the top of the operand stack to <paramref name="height"/> (the values a
    /// branch keeps), and returns the new top.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int KeepValues(Slot[] stack, int sp, int height, int arity)
    {
        CopySlots(stack, sp - arity, height, arity);
        return height + arity;
    }

    /// <summary>
    /// The first slot of the operands of a frame (after its locals). The interpreter computes it when a branch keeps values,
    /// instead of keeping it in a local: the loop has more registers for the values it uses at each instruction.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int OperandBase(CodeFunction function, int fp) => fp + function.Code.Locals.Length;
}

/// <summary>The .NET code of a function of an instance: its arguments are at <c>fp</c> on the stack of the machine, where it writes its results; <c>depth</c> is the number of frames of .NET code with this one.</summary>
internal delegate void JitFunction(Machine machine, ManagedInstance instance, int fp, int depth);
