using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// An ECMAScript agent (https://tc39.es/ecma262/#sec-agents): it owns the realms, the job queue and the execution limits
/// of the scripts it runs. An engine is used by one thread at a time.
/// </summary>
public sealed partial class JsEngine : IDisposable
{
    [ThreadStatic]
    private static JsEngine? s_current;

    private readonly List<JsRealm> _realms = [];

    // The owner of an engine whose scope was disposed on another thread while the engine was running: it stays in this state
    private const int AbandonedOwnerThreadId = -1;

    // The managed thread id of the thread that entered the engine (0: none)
    private int _ownerThreadId;

    /// <summary>Initializes a new instance of the <see cref="JsEngine"/> class.</summary>
    public JsEngine(JsEngineOptions? options = null)
    {
        // The engine uses its own copy: the options given to the constructor can be changed or shared afterwards
        Options = (options ?? new JsEngineOptions()).CreateEngineCopy();
        HostHooks = Options.Host ?? JsHost.Default;
        ShapeRoots = new ShapeRoots(this);
        IsCompilationEnabled = Options.EnableCompilation && Interpreter.JitCompiler.IsSupported;
        CompilationThreshold = Options.CompilationThreshold;
    }

    /// <summary>
    /// Gets the options of the engine: a copy of the options given to the constructor. The limits can be changed on the
    /// thread of the engine; the other options cannot (see <see cref="JsEngineOptions"/>).
    /// </summary>
    public JsEngineOptions Options { get; }

    /// <summary>Gets the engine whose code runs on the current thread, if any.</summary>
    internal static JsEngine? Current => s_current;

    /// <summary>
    /// Gets the engine entered by the current thread, if any. Unlike <see cref="Current"/>, it is null when the scope of the
    /// thread was disposed on another thread (an <c>await</c> in the scope): the thread cannot be told that it left the
    /// engine. The members of the public API that need a scope use it.
    /// </summary>
    internal static JsEngine? CurrentEntered => s_current is { } engine && engine.IsOwnedByCurrentThread ? engine : null;

    private bool IsOwnedByCurrentThread => Volatile.Read(ref _ownerThreadId) == Environment.CurrentManagedThreadId;

    /// <summary>Gets the managed thread id of the last thread that entered the engine (the thread of the engine).</summary>
    internal int LastEnteredThreadId { get; private set; }

    /// <summary>Gets the realm of the running execution context (the current realm).</summary>
    public JsRealm? CurrentRealm { get; internal set; }

    /// <summary>Sets <see cref="CurrentRealm"/> when it changes (most calls stay in their realm: no write of the reference).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SwitchRealm(JsRealm? realm)
    {
        if (!ReferenceEquals(CurrentRealm, realm))
        {
            CurrentRealm = realm;
        }
    }

    /// <summary>Gets whether a value is an object known to belong to another engine (see <see cref="JsObject.KnownOwner"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsForeign(JsValue value) => value.Cell is JsObject obj && obj.KnownOwner is { } owner && !ReferenceEquals(owner, this);

    /// <summary>
    /// Gets the value that the scripts of <paramref name="realm"/> get for a thrown value: the value, or an error of the realm
    /// when it belongs to another engine (<see cref="JsRealm.CreateLocalError"/>). The functions of the host already check what
    /// they throw; the other callbacks of the host (the internal methods of the host objects, the module loaders...) do not.
    /// </summary>
    internal JsValue GetLocalThrownValue(JsValue value, JsRealm? realm)
    {
        if (!IsForeign(value) || (realm ?? (_realms.Count > 0 ? _realms[0] : null)) is not { } localRealm)
            return value;

        return localRealm.CreateLocalError(value);
    }

    /// <summary>Gets the depth of the running calls.</summary>
    internal int CallDepth { get; set; }

    /// <summary>Gets or sets the number of nested calls that the compiled code does without the interpreter (<see cref="Interpreter.JsInterpreter.CallDirect"/>).</summary>
    internal int DirectCallDepth { get; set; }

    /// <summary>Gets the free frames of the ordinary calls.</summary>
    internal Interpreter.FramePool FramePool { get; } = new();

    /// <summary>Gets whether the hot functions run compiled to .NET code (<see cref="JsEngineOptions.EnableCompilation"/>, and the runtime can generate code).</summary>
    internal bool IsCompilationEnabled { get; }

    /// <summary>Gets the number of calls and loop iterations after which a function is compiled (<see cref="JsEngineOptions.CompilationThreshold"/>).</summary>
    internal int CompilationThreshold { get; }

    /// <summary>Gets the roots of the shapes of the objects of the engine.</summary>
    internal ShapeRoots ShapeRoots { get; }

    /// <summary>Gets the inline cache shared by the megamorphic property accesses (created on first use).</summary>
    internal MegamorphicCache MegamorphicCache => _megamorphicCache ??= new();

    /// <summary>[[ModuleAsyncEvaluationCount]] of the agent.</summary>
    internal long ModuleAsyncEvaluationCount { get; set; }

    /// <summary>Gets the realms created by <see cref="CreateRealm"/> (the realms of the ShadowRealm objects are not included).</summary>
    public IReadOnlyList<JsRealm> Realms => _realms;

    /// <summary>Creates a realm with its intrinsics and an ordinary global object.</summary>
    public JsRealm CreateRealm()
    {
        using var scope = Enter();
        var realm = new JsRealm(this);
        _realms.Add(realm);
        return realm;
    }

    /// <summary>
    /// Removes a realm from <see cref="Realms"/>, so that the engine no longer keeps it alive: the realm is collected when no
    /// object references it. Its code still runs when it is called (e.g. a function of the realm stored by another realm).
    /// The inline caches of the engine that can reference the objects of the realm are cleared.
    /// </summary>
    /// <param name="realm">The realm to remove.</param>
    /// <returns><see langword="true"/> if the realm was in <see cref="Realms"/>; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException">The realm belongs to another engine.</exception>
    public bool RemoveRealm(JsRealm realm)
    {
        ArgumentNullException.ThrowIfNull(realm);
        if (!ReferenceEquals(realm.Engine, this))
            throw new ArgumentException("The realm belongs to another engine", nameof(realm));

        if (!_realms.Remove(realm))
            return false;

        ClearEngineInlineCaches();

        // The free frames keep the realm, the environment and the function of their last call
        FramePool.Clear();
        return true;
    }

    /// <summary>
    /// Creates the realm of a ShadowRealm object (InitializeHostDefinedRealm): an ordinary global object whose properties
    /// are the ones of ECMAScript. It is not added to <see cref="Realms"/>: it is collected with its ShadowRealm object.
    /// </summary>
    internal JsRealm CreateShadowRealm() => new(this);

    /// <summary>
    /// Makes the engine the engine of the current thread until the returned scope is disposed. The methods of the objects
    /// (<see cref="JsObject.GetProperty(JsPropertyKey)"/>...) need it when they are not called by the engine (a callback).
    /// </summary>
    /// <remarks>
    /// An engine is used by one thread at a time: the thread that enters it owns it until it disposes its outermost scope.
    /// The owning thread can enter the engine again (nested scopes, callbacks); another thread gets an
    /// <see cref="InvalidOperationException"/> instead of corrupting the state of the engine.
    /// Dispose the scope on the thread that entered it: do not <c>await</c> in the scope, unless the continuation runs on the
    /// same thread. <see cref="JsEngineScope.Dispose"/> throws on another thread.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Another thread is using the engine.</exception>
    public JsEngineScope Enter() => EnterCore(AcquireOwnership());

    private JsEngineScope EnterCore(bool ownsEngine)
    {
        var previous = s_current;
        s_current = this;
        SyncDetachedInlineCacheInvalidations();
        return new JsEngineScope(this, previous, Environment.CurrentManagedThreadId, ownsEngine);
    }

    /// <summary>
    /// Makes the current thread the owner of the engine when it is not the engine of the thread yet; returns true when
    /// the caller took the ownership (it must call <see cref="ReleaseOwnership"/> when it exits).
    /// </summary>
    /// <exception cref="InvalidOperationException">Another thread is using the engine.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool AcquireOwnership()
    {
        // The engine of the thread is not enough: it stays the engine of the thread after a scope disposed on another thread
        if (ReferenceEquals(s_current, this) && IsOwnedByCurrentThread)
            return false;

        if (!TryAcquireOwnershipCore(out var ownsEngine))
            ThrowConcurrentAccess();

        return ownsEngine;
    }

    /// <summary>Makes the current thread the owner of the engine; returns false when another thread uses it.</summary>
    private bool TryAcquireOwnershipCore(out bool ownsEngine)
    {
        // The first entry of the thread takes the ownership of the engine; a thread that owns it already (it entered
        // another engine in the meantime) keeps it
        var threadId = Environment.CurrentManagedThreadId;
        var owner = Interlocked.CompareExchange(ref _ownerThreadId, threadId, 0);
        ownsEngine = owner == 0;
        if (owner != 0 && owner != threadId)
            return false;

        LastEnteredThreadId = threadId;
        if (ownsEngine && ReferenceEquals(s_current, this))
        {
            // Left by a scope that was disposed on another thread: it must not be restored when the thread leaves the engine
            s_current = null;
        }

        return true;
    }

    /// <summary>
    /// Releases the ownership taken by the outermost <see cref="Enter"/> of the thread, and wakes the waiters of
    /// <see cref="WaitForJobsAsync"/> when the thread leaves jobs in the queue.
    /// </summary>
    internal void ReleaseOwnership()
    {
        // Read before the release: another thread can use the queue afterwards
        var hasPendingJobs = HasPendingJobs;
        if (Volatile.Read(ref _ownerThreadId) is not AbandonedOwnerThreadId)
        {
            Volatile.Write(ref _ownerThreadId, 0);
        }

        SignalRelease();
        if (hasPendingJobs)
        {
            SignalPendingJobs();
        }
    }

    /// <summary>
    /// Handles a scope disposed on another thread than the one that entered it, which still believes that it uses the
    /// engine: releases the engine that the scope owns, then throws.
    /// </summary>
    /// <param name="threadId">The thread that entered the scope.</param>
    /// <param name="ownsEngine">Whether the scope took the ownership of the engine.</param>
    /// <param name="executionScope">The scope, when it is an execution scope.</param>
    [DoesNotReturn]
    internal void ThrowScopeDisposedOnAnotherThread(int threadId, bool ownsEngine, JsExecutionScope? executionScope = null)
    {
        // From now on, no thread can enter the engine, and the thread that entered the scope no longer owns it. An inner scope
        // of Enter has no state in the engine: the outermost scope, which is still open, keeps the ownership
        if ((ownsEngine || executionScope is not null) && Interlocked.CompareExchange(ref _ownerThreadId, AbandonedOwnerThreadId, threadId) == threadId)
        {
            // When the thread runs code in the engine (it entered it again, as a nested scope), its state cannot be used by
            // another thread nor repaired from this one: the engine stays abandoned
            var canRelease = ownsEngine && (executionScope is null ? !IsExecuting : TryAbandonExecutionScope(executionScope));
            if (canRelease)
            {
                Volatile.Write(ref _ownerThreadId, 0);
            }

            SignalRelease();
            SignalPendingJobs();
        }

        throw new InvalidOperationException("The scope of the engine is disposed on another thread than the one that entered it: do not use 'await' in the scope of an engine (enter the engine again after the 'await')");
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowConcurrentAccess()
    {
        throw new InvalidOperationException(Volatile.Read(ref _ownerThreadId) == AbandonedOwnerThreadId
            ? "The engine cannot be used anymore: one of its scopes was disposed on another thread while the engine was running"
            : "The engine is used by another thread: an engine is used by one thread at a time (create one engine per thread)");
    }

    /// <summary>Enters a call: checks the recursion limit and makes the realm of the callee current; returns the previous realm.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsRealm? EnterNativeCall(JsRealm realm)
    {
        CheckCallDepth();
        CallDepth++;
        var previous = CurrentRealm;
        SwitchRealm(realm);
        return previous;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitNativeCall(JsRealm? previousRealm)
    {
        CallDepth--;
        SwitchRealm(previousRealm);
    }

    /// <summary>Throws a RangeError when the calls are too deep (the limit of the options, or the .NET stack is almost full).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CheckCallDepth()
    {
        if (CallDepth >= Options.RecursionLimit || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            ThrowStackOverflow();
        }

        // A deep recursion without loops (e.g. a naive Fibonacci) must also check the limits
        CountInterruptPoint();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowStackOverflow() => ThrowHelper.ThrowRangeError("Maximum call stack size exceeded");

    /// <summary>Releases the resources of the engine: the work posted afterwards does not run (<see cref="Post"/>), and the pending tasks of <see cref="ToTask"/> are canceled.</summary>
    public void Dispose()
    {
        DisposeInterrupts();
        DisposeAsyncState();
    }

    internal static void RestoreCurrent(JsEngine? previous) => s_current = previous;
}
