namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The scope returned by <see cref="JsEngine.EnterExecutionScope"/>: the calls made until it is disposed are one entry
/// into JavaScript, bounded by its <see cref="JsExecutionLimits"/>. Dispose the scopes in the reverse order they were
/// entered, on the thread that entered them: do not <c>await</c> in a scope, unless the continuation runs on the same
/// thread. To bound a script that waits for .NET tasks, give the limits to
/// <see cref="JsEngine.RunUntilSettledAsync(JsValue, JsExecutionLimits)"/>.
/// </summary>
public sealed class JsExecutionScope : IDisposable
{
    private readonly JsEngine _engine;
    private bool _disposed;

    // What the scope used, kept when it ends
    private long _statementCount;
    private long _allocatedBytes;

    internal JsExecutionScope(JsEngine engine, JsEngine? previousEngine, bool ownsEngine, JsExecutionLimits limits, long startTimestamp, long startCounter, long startAllocatedBytes)
    {
        _engine = engine;
        PreviousEngine = previousEngine;
        OwnsEngine = ownsEngine;
        ThreadId = Environment.CurrentManagedThreadId;
        Limits = limits;
        StartTimestamp = startTimestamp;
        StartCounter = startCounter;
        StartAllocatedBytes = startAllocatedBytes;
    }

    /// <summary>Gets the limits of the scope.</summary>
    public JsExecutionLimits Limits { get; }

    /// <summary>
    /// Gets the number of statements the code of the scope ran so far, counted as <see cref="JsExecutionLimits.MaxStatements"/>
    /// counts them; the total once the scope is disposed. Subtract it from a budget that several scopes share.
    /// </summary>
    public long StatementCount => _disposed ? _statementCount : _engine.GetStatementCount(this);

    /// <summary>
    /// Gets the number of bytes allocated in the scope so far, counted as <see cref="JsExecutionLimits.MemoryLimit"/> counts
    /// them; the total once the scope is disposed. Read it on the thread that entered the scope.
    /// </summary>
    public long AllocatedBytes => _disposed ? _allocatedBytes : JsEngine.GetAllocatedBytes(this);

    internal JsEngine? PreviousEngine { get; }

    // True when the scope took the ownership of the engine (the outermost entry of the thread)
    internal bool OwnsEngine { get; }

    // The thread that entered the scope
    internal int ThreadId { get; }

    internal long StartTimestamp { get; }

    internal long StartCounter { get; set; }

    internal long StartAllocatedBytes { get; set; }

    /// <summary>Gets or sets the registration of the engine in the token of the scope: the cancellation makes the running script check its limits.</summary>
    internal CancellationTokenRegistration InterruptRegistration { get; set; }

    /// <summary>Ends the scope.</summary>
    /// <exception cref="InvalidOperationException">An inner scope is not disposed yet, or another thread entered the scope (e.g. the code after an <c>await</c> runs on another thread).</exception>
    public void Dispose()
    {
        if (_disposed)
            return;

        if (ThreadId != Environment.CurrentManagedThreadId)
        {
            _disposed = true;
            _engine.ThrowScopeDisposedOnAnotherThread(ThreadId, OwnsEngine, this);
        }

        _engine.ExitExecutionScope(this);
        _statementCount = _engine.GetStatementCount(this);
        _allocatedBytes = JsEngine.GetAllocatedBytes(this);
        _disposed = true;
    }
}
