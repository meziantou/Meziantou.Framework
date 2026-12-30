using System.Diagnostics;
using System.Runtime.CompilerServices;
using Meziantou.Framework.JavaScriptEngine.Text;

namespace Meziantou.Framework.JavaScriptEngine.Compiler;

/// <summary>
/// The compiled code of a function, a script, a module or eval code. It is immutable and does not reference any realm:
/// it can be shared by the engines of all the threads.
/// </summary>
/// <remarks>
/// The body of a nested function is compiled on its first call (<see cref="EnsureCompiled"/>): until then, the template only
/// has what creating the function object needs (the name, the length, the flags, the source text and the environment of
/// the name), and the members of the code (<see cref="Code"/>...) are not set. The compiled code is the same whichever
/// thread compiles it, and it is published once.
/// </remarks>
internal sealed class FunctionTemplate
{
    private static int s_lastId;

    private LazyFunction? _lazy;
    private int[] _code = null!;
    private JsValue[] _constants = null!;
    private PropertyKey[] _keys = null!;
    private object[] _objects = null!;
    private int _registerCount;
    private int _maxStack;
    private PropertyCacheEntry?[] _caches = [];
    private ExceptionHandler[] _handlers = null!;
    private int[] _positions = null!;
    private int[] _callSites = [];
    private string[]? _parameterNames;
    private int _completionRegister = -1;
    private Interpreter.JitCode? _jitCode;
    private Interpreter.JitCode? _leafJitCode;
    private Interpreter.JitCode? _directJitCode;

    public required string Name { get; init; }

    /// <summary>Gets <see cref="Name"/> as a string value (shared by the functions created from the template).</summary>
    public JsString NameValue => field ??= JsString.Create(Name);

    /// <summary>Gets the value of the <c>length</c> property (ExpectedArgumentCount).</summary>
    public required int Length { get; init; }

    public required FunctionTemplateFlags Flags { get; init; }

    public int[] Code { get => _code; init => _code = value; }

    public JsValue[] Constants { get => _constants; init => _constants = value; }

    public PropertyKey[] Keys { get => _keys; init => _keys = value; }

    public object[] Objects { get => _objects; init => _objects = value; }

    public int RegisterCount { get => _registerCount; init => _registerCount = value; }

    public int MaxStack { get => _maxStack; init => _maxStack = value; }

    /// <summary>Gets a number that identifies the template in the process (the index of the caches of the engines, <see cref="JsEngine.GetInlineCaches"/>).</summary>
    public int Id { get; } = Interlocked.Increment(ref s_lastId);

    /// <summary>Gets the inline caches of the property accesses of the code (the last operand of these instructions is the index of their cache).</summary>
    public PropertyCacheEntry?[] Caches { get => _caches; init => _caches = value; }

    public ExceptionHandler[] Handlers { get => _handlers; init => _handlers = value; }

    /// <summary>Gets the pairs (pc, source offset) of the instructions, sorted by pc.</summary>
    public int[] Positions { get => _positions; init => _positions = value; }

    /// <summary>Gets the triples (pc, callee start, callee end) of the calls, sorted by pc (the callee of the error messages).</summary>
    public int[] CallSites { get => _callSites; init => _callSites = value; }

    /// <summary>Gets the .NET code compiled from the bytecode once the function is hot (<see cref="Interpreter.JitCompiler"/>), or null.</summary>
    public Interpreter.JitCode? JitCode => Volatile.Read(ref _jitCode);

    /// <summary>
    /// Gets <see cref="JitCode"/> when it runs the function from its start to its return, or null: its callers do not need
    /// the interpreter (<see cref="Interpreter.JsInterpreter.CallLeaf"/>).
    /// </summary>
    public Interpreter.JitCode? LeafJitCode => Volatile.Read(ref _leafJitCode);

    /// <summary>
    /// Gets <see cref="JitCode"/> when the compiled code of a caller can run it without the dispatch loop of the interpreter
    /// (<see cref="Interpreter.JsInterpreter.CallDirect"/>), or null: a function that is not a leaf, without handler nor
    /// tail call. The interpreter ends the call when the function leaves its compiled code.
    /// </summary>
    public Interpreter.JitCode? DirectJitCode => Volatile.Read(ref _directJitCode);

    /// <summary>The function is not called without the interpreter anymore: <see cref="LeafJitCode"/> is null.</summary>
    internal void DisableLeafCalls() => Volatile.Write(ref _leafJitCode, null);

    /// <summary>The function is not called by the compiled code of its callers anymore: <see cref="DirectJitCode"/> is null.</summary>
    internal void DisableDirectCalls() => Volatile.Write(ref _directJitCode, null);

    /// <summary>Gets or sets the number of calls and loop iterations counted to decide when to compile the function (not synchronized: an estimate).</summary>
    public int HotCount { get; set; }

    /// <summary>Gets whether the compilation to .NET code was attempted (the function is not counted anymore).</summary>
    public bool IsJitCompilationAttempted { get; private set; }

    /// <summary>
    /// Compiles the bytecode to .NET code; returns null when the code cannot be compiled. Two threads can compile the
    /// same function at the same time: the code is the same, the first one is kept. The code of a function with the same
    /// bytecode compiled recently is reused (<see cref="Interpreter.JitCodeCache"/>).
    /// </summary>
    internal Interpreter.JitCode? CompileJitCode()
    {
        if (!IsJitCompilationAttempted)
        {
            IsJitCompilationAttempted = true;
            var jitCode = GetOrCompileJitCode(keepsValuesInFrame: false, out var isLeaf);
            if (jitCode is not null)
            {
                Interlocked.CompareExchange(ref _jitCode, jitCode, comparand: null);
                if (isLeaf)
                {
                    Volatile.Write(ref _leafJitCode, jitCode);
                }
                else if (Interpreter.JitCompiler.CanBeCalledDirectly(this))
                {
                    Volatile.Write(ref _directJitCode, jitCode);
                }
            }
        }

        return JitCode;
    }

    // The exits of the compiled code before it is replaced, for each call or iteration that compiles a function: the
    // functions called by a loop are first interpreted until they are hot too, which must not count
    private const int JitCodeExitFactor = 4;

    private int _jitCodeExitCount;

    /// <summary>
    /// Counts an exit of the compiled code for the interpreter, in a function whose loops with calls keep their values in a
    /// buffer. A function that often exits (it calls functions that are not compiled, or that the compiled code cannot
    /// call) gets the code that keeps the values in the frame instead: it has the same entry points, so the running calls
    /// continue in it (the count is not synchronized: an estimate).
    /// </summary>
    internal void CountJitCodeExit(int compilationThreshold)
    {
        var limit = (long)compilationThreshold * JitCodeExitFactor;
        if (_jitCodeExitCount > limit)
            return;

        _jitCodeExitCount++;
        if (_jitCodeExitCount > limit)
        {
            ReplaceJitCode();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReplaceJitCode()
    {
        if (GetOrCompileJitCode(keepsValuesInFrame: true, out _) is not { } jitCode)
            return;

        // (a function whose direct calls are disabled stays so)
        Volatile.Write(ref _jitCode, jitCode);
        if (DirectJitCode is { } directJitCode)
        {
            Interlocked.CompareExchange(ref _directJitCode, jitCode, directJitCode);
        }
    }

    private Interpreter.JitCode? GetOrCompileJitCode(bool keepsValuesInFrame, out bool isLeaf)
    {
        var compile = Interpreter.JitCompiler.IsSupported ? JsEngineTelemetry.StartCompile(JsCodeKind.Jit, traced: false) : default;
        Interpreter.JitCode? jitCode;
        try
        {
            jitCode = Interpreter.JitCodeCache.Shared.GetOrCompile(this, out isLeaf, keepsValuesInFrame);
        }
        catch (Exception ex) when (compile.Fail(ex))
        {
            throw;
        }

        compile.Stop();
        return jitCode;
    }

    public required SourceText Source { get; init; }

    /// <summary>Gets the start of the source text of the function (Function.prototype.toString).</summary>
    public required int SourceStart { get; init; }

    public required int SourceEnd { get; init; }

    /// <summary>Gets the environment of the name of a named function expression (null when the name is not captured).</summary>
    public ScopeInfo? NameScope { get; init; }

    /// <summary>Gets the names of the parameters of a function with a mapped arguments object (simple parameters).</summary>
    public string[]? ParameterNames { get => _parameterNames; init => _parameterNames = value; }

    /// <summary>Gets the register that holds the completion value of script and eval code (-1 otherwise).</summary>
    public int CompletionRegister { get => _completionRegister; init => _completionRegister = value; }

    /// <summary>Gets the function to compile on the first call (null when the code is compiled).</summary>
    public LazyFunction? Lazy { get => Volatile.Read(ref _lazy); init => _lazy = value; }

    /// <summary>Gets whether the code is compiled (the members of the code are set).</summary>
    public bool IsCompiled => Lazy is null;

    public bool IsStrict => (Flags & FunctionTemplateFlags.Strict) != 0;

    public bool IsArrow => (Flags & FunctionTemplateFlags.Arrow) != 0;

    public bool IsAsync => (Flags & FunctionTemplateFlags.Async) != 0;

    public bool IsGenerator => (Flags & FunctionTemplateFlags.Generator) != 0;

    public bool IsClassConstructor => (Flags & FunctionTemplateFlags.ClassConstructor) != 0;

    public bool IsDerivedConstructor => (Flags & FunctionTemplateFlags.DerivedConstructor) != 0;

    public string GetSourceText() => Source.Text[SourceStart..SourceEnd];

    /// <summary>Compiles the code of the function if it is not compiled yet (before the first call).</summary>
    /// <exception cref="JsException">The code is nested too deeply for the stack of the thread (a RangeError).</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureCompiled()
    {
        if (Volatile.Read(ref _lazy) is { } lazy)
        {
            Compile(lazy);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Compile(LazyFunction lazy)
    {
        lock (lazy.Lock)
        {
            if (_lazy is null)
                return;

            FunctionTemplate compiled;
            try
            {
                compiled = CodeGenerator.CompileLazyFunction(lazy);
            }
            catch (JsSyntaxErrorException ex) when (ex.Message.StartsWith(CompilerStack.NestedTooDeeplyMessage, StringComparison.Ordinal))
            {
                // The code was compiled with the rest of its source text: only the stack can be too small now (a call
                // nested in deep .NET calls). The function is compiled by a later call.
                ThrowHelper.ThrowRangeError("Maximum call stack size exceeded");
                return;
            }

            Debug.Assert(compiled.Flags == Flags && compiled.Length == Length && compiled.SourceStart == SourceStart && compiled.SourceEnd == SourceEnd, "The compiled function does not match its template");
            _code = compiled._code;
            _constants = compiled._constants;
            _keys = compiled._keys;
            _objects = compiled._objects;
            _registerCount = compiled._registerCount;
            _maxStack = compiled._maxStack;
            _caches = compiled._caches;
            _handlers = compiled._handlers;
            _positions = compiled._positions;
            _callSites = compiled._callSites;
            _parameterNames = compiled._parameterNames;
            _completionRegister = compiled._completionRegister;

            // The members of the code are written before the template is seen as compiled by the other threads
            Volatile.Write(ref _lazy, null);
        }
    }

    /// <summary>Gets the source range of the callee of a call instruction; false when it is unknown.</summary>
    public bool TryGetCallSite(int pc, out int calleeStart, out int calleeEnd)
    {
        var callSites = CallSites;
        var low = 0;
        var high = (callSites.Length / 3) - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var sitePc = callSites[middle * 3];
            if (sitePc == pc)
            {
                calleeStart = callSites[(middle * 3) + 1];
                calleeEnd = callSites[(middle * 3) + 2];
                return true;
            }

            if (sitePc < pc)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        calleeStart = -1;
        calleeEnd = -1;
        return false;
    }

    /// <summary>Gets the source offset of an instruction.</summary>
    public int GetSourceOffset(int pc)
    {
        var positions = Positions;
        var low = 0;
        var high = (positions.Length / 2) - 1;
        var result = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (positions[middle * 2] <= pc)
            {
                result = positions[(middle * 2) + 1];
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return result < 0 ? SourceStart : result;
    }
}
