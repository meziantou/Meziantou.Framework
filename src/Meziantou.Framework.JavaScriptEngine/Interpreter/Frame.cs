using System.Runtime.CompilerServices;
using Meziantou.Framework.JavaScriptEngine.Compiler;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>
/// The execution context of a function call (or a script, eval code): its registers, its arguments, its operand stack and
/// its position. <see cref="Values"/> holds the registers, then a copy of the arguments, then the operand stack.
/// </summary>
/// <remarks>
/// The frames of the ordinary calls come from the <see cref="FramePool"/> of the engine and go back to it when the call
/// completes (<see cref="IsPooled"/>): nothing may keep a reference to them after that. The frames of the generators,
/// the async functions, the scripts, the modules and eval code are not pooled (a generator keeps its frame).
/// </remarks>
internal sealed class Frame
{
    // Fields (not automatic properties): the compiled code writes them without a call (JitCompiler)
    private int _pc;
    private int _sp;
    private JsValue _this;

    public Frame(FunctionTemplate code, JsRealm realm, Environment environment, ReadOnlySpan<JsValue> arguments)
    {
        Values = new JsValue[code.RegisterCount + arguments.Length + code.MaxStack];
        Initialize(code, realm, environment, arguments);
    }

    /// <summary>
    /// Prepares the frame for a call (a new frame, or a frame of the pool whose values are cleared). A frame of the pool
    /// keeps the code, the realm, the environment, the function and the script of its last call (<see cref="Clear"/>): a
    /// field is written only when it changes (the frames of the pool are old objects: each write of a reference runs the
    /// write barrier of the GC, and the calls of a loop reuse the same frame for the same function).
    /// </summary>
    internal void Initialize(FunctionTemplate code, JsRealm realm, Environment environment, ReadOnlySpan<JsValue> arguments)
    {
        // The inline caches depend on the code and the engine, and the engine of a frame does not change (the pool belongs to the engine)
        if (!ReferenceEquals(Code, code))
        {
            Code = code;
            Caches = realm.Engine.GetInlineCaches(code);
        }

        IsStrict = code.IsStrict;
        if (!ReferenceEquals(Realm, realm))
        {
            Realm = realm;
        }

        if (!ReferenceEquals(Environment, environment))
        {
            Environment = environment;
        }

        ArgumentCount = arguments.Length;

        // A few arguments are copied one by one: the bulk copy of references has a fixed cost
        if (arguments.Length <= 4)
        {
            var values = Values;
            var start = code.RegisterCount;
            for (var i = 0; i < arguments.Length; i++)
            {
                values[start + i] = arguments[i];
            }
        }
        else
        {
            arguments.CopyTo(Values.AsSpan(code.RegisterCount));
        }

        Sp = code.RegisterCount + arguments.Length;
    }

    /// <summary>
    /// Clears the frame before it goes back to the pool: no reference is kept to the values of the call. The code, the
    /// realm, the environment, the function and the script are kept until the next call, which writes them only when they
    /// change (<see cref="Initialize"/>, <see cref="SetFunction"/>), and so is a parent that is a frame of the pool too.
    /// </summary>
    internal void Clear()
    {
        Values.AsSpan(0, Code.RegisterCount + ArgumentCount + Code.MaxStack).Clear();
        This = default;
        NewTarget = null;
        Pc = 0;
        if (Parent is { IsPooled: false })
        {
            Parent = null;
        }

        IsConstruct = false;
        IsForwarded = false;
        State = FrameState.Running;
        RethrowLocation = null;
    }

    /// <summary>Sets the function being called and its script (written only when they change: see <see cref="Initialize"/>).</summary>
    internal void SetFunction(JsClosure function)
    {
        if (!ReferenceEquals(Function, function))
        {
            Function = function;
        }

        var script = function.Script;
        if (!ReferenceEquals(Script, script))
        {
            Script = script;
        }
    }

    /// <summary>
    /// Prepares a frame of the leaf functions (<see cref="FramePool.RentLeaf"/>) for another call of the same function: the
    /// code, the realm, the function and the script are those of its last call.
    /// </summary>
    internal void InitializeLeaf(Environment environment, ReadOnlySpan<JsValue> arguments)
    {
        // The last call can have left the environment of a block
        if (!ReferenceEquals(Environment, environment))
        {
            Environment = environment;
        }

        var values = Values;
        var start = Code.RegisterCount;
        for (var i = 0; i < arguments.Length; i++)
        {
            values[start + i] = arguments[i];
        }

        ArgumentCount = arguments.Length;
        Sp = start + arguments.Length;
    }

    /// <summary>
    /// Clears a frame of the leaf functions, whose call completed in the compiled code (<see cref="FunctionTemplate.LeafJitCode"/>):
    /// the registers and the operands are locals of this code, so that it only wrote the arguments and the result.
    /// </summary>
    internal void ClearLeaf()
    {
        var values = Values;
        var end = Math.Max(Sp, StackBase);
        for (var i = Code.RegisterCount; i < end; i++)
        {
            values[i] = default;
        }

        This = default;
        Pc = 0;
        IsLeafInUse = false;
    }

    /// <summary>Gets the length of <see cref="Values"/> needed by a call.</summary>
    internal static int GetValueCount(FunctionTemplate code, int argumentCount) => code.RegisterCount + argumentCount + code.MaxStack;

    public FunctionTemplate Code { get; private set; } = null!;

    /// <summary>Gets the inline caches of the code for the engine of the frame (<see cref="JsEngine.GetInlineCaches"/>).</summary>
    public PropertyCacheEntry?[] Caches { get; private set; } = null!;

    /// <summary>
    /// Gets or sets whether the running code is strict: the code of the template, or a class definition (its heritage and
    /// computed keys) in sloppy code, between <see cref="OpCode.EnterStrictCode"/> and <see cref="OpCode.ExitStrictCode"/>.
    /// </summary>
    public bool IsStrict { get; set; }

    public JsRealm Realm { get; private set; } = null!;

    /// <summary>Gets or sets the function being called (null for script and eval code).</summary>
    public JsClosure? Function { get; set; }

    /// <summary>Gets or sets the this binding (a hole in a derived constructor before super()).</summary>
    public JsValue This
    {
        get => _this;
        set => _this = value;
    }

    public JsObject? NewTarget { get; set; }

    /// <summary>Gets or sets the current lexical environment.</summary>
    public Environment Environment { get; set; } = null!;

    /// <summary>Gets the registers, the arguments, then the operand stack.</summary>
    public JsValue[] Values { get; internal set; }

    /// <summary>Gets or sets the position of the top of the operand stack in <see cref="Values"/>.</summary>
    public int Sp
    {
        get => _sp;
        set => _sp = value;
    }

    /// <summary>Gets or sets the position of the current instruction (while running) or of the next one (suspended, or a caller).</summary>
    public int Pc
    {
        get => _pc;
        set => _pc = value;
    }

    /// <summary>Gets the number of arguments (stored after the registers).</summary>
    public int ArgumentCount { get; private set; }

    /// <summary>Gets the arguments of the call.</summary>
    public ReadOnlySpan<JsValue> Arguments => Values.AsSpan(Code.RegisterCount, ArgumentCount);

    /// <summary>Gets the position of the bottom of the operand stack in <see cref="Values"/>.</summary>
    public int StackBase => Code.RegisterCount + ArgumentCount;

    /// <summary>Gets or sets the caller frame in the same run of the interpreter (meaningless for the entry frame of the run: see <see cref="Clear"/>).</summary>
    public Frame? Parent { get; set; }

    public IScriptOrModule? Script { get; set; }

    /// <summary>Gets or sets whether the frame is a [[Construct]] (the result is this when the function does not return an object).</summary>
    public bool IsConstruct { get; set; }

    /// <summary>
    /// Gets or sets whether the function was called through another one (a bound function, call, apply: JsInterpreter.ForwardCall):
    /// a tail call does not replace the frame, so that the stack traces are the ones of the compiled code, where such a call
    /// is a nested one.
    /// </summary>
    public bool IsForwarded { get; set; }

    /// <summary>Gets whether the frame comes from the <see cref="FramePool"/> (it is returned to the pool when the call completes).</summary>
    public bool IsPooled { get; init; }

    /// <summary>Gets or sets whether a call uses the frame, for a frame of the leaf functions (<see cref="FramePool.RentLeaf"/>).</summary>
    public bool IsLeafInUse { get; set; }

    public FrameState State { get; set; }

    /// <summary>Gets or sets the generator or the async function that owns the frame.</summary>
    public object? Owner { get; set; }

    /// <summary>Gets or sets the value given to a resumed frame, and how it is resumed (0 next, 1 throw, 2 return).</summary>
    public JsValue ResumeValue { get; set; }

    public int ResumeKind { get; set; }

    /// <summary>Gets or sets whether the frame resumes by throwing <see cref="ResumeValue"/> at its suspension point (await).</summary>
    public bool PendingThrow { get; set; }

    /// <summary>
    /// Gets or sets the location where the exception handled by a handler that rethrows it (<see cref="ExceptionHandler.Rethrows"/>)
    /// was thrown: the throw of the handler reports it, not the position of its own instruction.
    /// </summary>
    public JsSourceLocation? RethrowLocation { get; set; }

    /// <summary>
    /// Gets or sets whether a yield of the generator gives its value instead of an iterator result object: the generator is
    /// resumed by the step of an iteration (<see cref="JsGenerator.Step"/>), which never exposes the object.
    /// </summary>
    public bool YieldsValue { get; set; }

    /// <summary>Gets or sets whether the last yield gave its value instead of an iterator result object (<see cref="YieldsValue"/>).</summary>
    public bool YieldedValue { get; set; }
}

/// <summary>
/// The free frames of an engine. The frames of the ordinary calls are reused: a call allocates neither its frame nor its
/// values (registers, arguments, stack). A frame keeps its values array, which grows when a call needs more.
/// </summary>
internal sealed class FramePool
{
    // The frames beyond this number are left to the GC (a deep recursion does not keep its frames forever)
    private const int MaxFreeFrames = 128;

    // A stack of free frames. It grows up to MaxFreeFrames: most scripts need a few frames. The items after the count are
    // the frames that were rented from there: a frame that goes back to its place is not written again.
    private Frame?[] _free = new Frame?[8];
    private int _freeCount;

    // The frames of the last calls of the leaf functions, by the id of their template
    private const int LeafFrameCount = 64;
    private readonly Frame?[] _leafFrames = new Frame?[LeafFrameCount];

    public Frame Rent(FunctionTemplate code, JsRealm realm, Environment environment, ReadOnlySpan<JsValue> arguments)
    {
        if (_freeCount == 0)
            return new Frame(code, realm, environment, arguments) { IsPooled = true };

        var frame = _free[--_freeCount]!;
        var length = Frame.GetValueCount(code, arguments.Length);
        if (frame.Values.Length < length)
        {
            frame.Values = new JsValue[Math.Max(length, frame.Values.Length * 2)];
        }

        frame.Initialize(code, realm, environment, arguments);
        return frame;
    }

    /// <summary>Returns a frame whose call completed (no-op for a frame that is not pooled).</summary>
    public void Return(Frame frame)
    {
        if (!frame.IsPooled)
            return;

        frame.Clear();
        if (_freeCount == _free.Length && !TryGrow())
        {
            // The frames of the pool do not keep a chain of parents alive (the frames of a deep recursion)
            frame.Parent = null;
            return;
        }

        ref var item = ref _free[_freeCount++];
        if (!ReferenceEquals(item, frame))
        {
            item = frame;
        }
    }

    /// <summary>
    /// Gets the frame of a call of a leaf function (<see cref="FunctionTemplate.LeafJitCode"/>), without its this value: the
    /// frame of the previous call of the same function when it is free, whose fields are already set. The caller gives it
    /// back with <see cref="ReturnLeaf"/>.
    /// </summary>
    public Frame RentLeaf(JsClosure function, ReadOnlySpan<JsValue> arguments)
    {
        var frame = _leafFrames[function.Template.Id & (LeafFrameCount - 1)];
        if (frame is null || !ReferenceEquals(frame.Function, function) || frame.IsLeafInUse || frame.Values.Length < Frame.GetValueCount(frame.Code, arguments.Length))
            return RentLeafSlow(function, arguments);

        frame.IsLeafInUse = true;
        frame.InitializeLeaf(function.Environment, arguments);
        return frame;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Frame RentLeafSlow(JsClosure function, ReadOnlySpan<JsValue> arguments)
    {
        var template = function.Template;
        ref var item = ref _leafFrames[template.Id & (LeafFrameCount - 1)];
        var frame = item;
        if (frame is { IsLeafInUse: false } && frame.Values.Length >= Frame.GetValueCount(template, arguments.Length))
        {
            // The frame of another function
            frame.Initialize(template, function.Realm, function.Environment, arguments);
        }
        else
        {
            frame = Rent(template, function.Realm, function.Environment, arguments);
            if (item is { IsLeafInUse: true })
            {
                // The function calls itself through a built-in (a getter, valueOf...): the frame goes back to the pool
                frame.SetFunction(function);
                return frame;
            }

            item = frame;
        }

        frame.SetFunction(function);
        frame.IsLeafInUse = true;
        return frame;
    }

    /// <summary>Returns a frame of <see cref="RentLeaf"/>, or a frame of <see cref="Rent"/>.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="completed">Whether the compiled code ran the whole call: the interpreter writes the other values of the frame.</param>
    public void ReturnLeaf(Frame frame, bool completed)
    {
        if (frame.IsLeafInUse)
        {
            if (completed)
            {
                frame.ClearLeaf();
                return;
            }

            frame.IsLeafInUse = false;
            ref var item = ref _leafFrames[frame.Code.Id & (LeafFrameCount - 1)];
            if (ReferenceEquals(item, frame))
            {
                item = null;
            }
        }

        Return(frame);
    }

    /// <summary>Drops the free frames: they keep the code, the realm, the environment and the function of their last call.</summary>
    public void Clear()
    {
        Array.Clear(_leafFrames);
        Array.Clear(_free);
        _freeCount = 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryGrow()
    {
        if (_free.Length >= MaxFreeFrames)
            return false;

        Array.Resize(ref _free, _free.Length * 2);
        return true;
    }
}
