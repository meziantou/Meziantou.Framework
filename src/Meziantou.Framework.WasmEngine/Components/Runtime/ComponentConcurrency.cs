using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

namespace Meziantou.Framework.WasmEngine.Components.Runtime;

/// <summary>
/// The component model state of a store (canonical ABI "Store"): the waiting threads, the lock down after a trap, the
/// operations of the host that complete later, and the workers that run the threads that need a stack of their own.
/// </summary>
internal sealed class ComponentStoreState : IDisposable
{
    /// <summary>The approximate size of an error context without its message.</summary>
    private const int ErrorContextOverhead = 64;

    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _posted = new();
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The operations of the host can end after the store is disposed, and the wait handle of the event is not used")]
    private readonly ManualResetEventSlim _postedSignal = new();
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "The list is empty on the browser, which has no worker")]
    private readonly Stack<ContinuationWorker> _idleWorkers = new();
    private readonly HashSet<Continuation> _liveContinuations = [];
    private readonly CancellationTokenSource _disposedCancellation = new();

    // The handles of the components that own a resource of the host whose type has a destructor, in the order they were
    // created: the destructors of the remaining ones run when the store is disposed
    private readonly LinkedList<ResourceHandle> _ownedHostResources = [];

    // The threads parked by an inline thread (see ComponentThread.Parked)
    private readonly LinkedList<ComponentThread> _parked = [];
    private int _pendingHostOperations;
    private int _usedWorkers;
    private long _handles;
    private long _errorContextsSize;
    private volatile bool _disposed;

#if DEBUG
    // Checks that no signal is missing: a thread whose condition is met is always in the list of the candidates
    private readonly HashSet<ComponentThread> _allWaiting = [];
#endif

    public ComponentStoreState(ManagedStore store)
    {
        Store = store;
        SynchronizationContext = new ComponentSynchronizationContext(this);
        DisposedToken = _disposedCancellation.Token;
    }

    public ManagedStore Store { get; }

    /// <summary>What the instances that were collected still had.</summary>
    public CollectedComponentResources CollectedResources { get; } = new();

    /// <summary>The token that is cancelled when the store is disposed (see <see cref="ComponentCallContext.StoreDisposedToken"/>).</summary>
    public CancellationToken DisposedToken { get; }

    /// <summary>
    /// The waiting threads whose condition can be met, in the order they became candidates. The other waiting threads are in
    /// the <see cref="WaitQueue"/> of the change that they wait for, so the scheduler does not evaluate their conditions again.
    /// </summary>
    public LinkedList<ComponentThread> Candidates { get; } = [];

    public int NestingDepth { get; set; }

    /// <summary>The number of workers that run or block a continuation.</summary>
    public int UsedWorkers => Volatile.Read(ref _usedWorkers);

    public bool IsLockedDown { get; private set; }

    /// <summary>The synchronization context of the host code that runs between the calls of the components: its continuations run on the thread of the store.</summary>
    public ComponentSynchronizationContext SynchronizationContext { get; }

    public bool HasPendingHostOperations => Volatile.Read(ref _pendingHostOperations) > 0 || !_posted.IsEmpty;

    public void LockDown() => IsLockedDown = true;

    /// <summary>
    /// Locks the store, and returns <see langword="false"/>: it is the filter of a catch clause that does not catch the
    /// exception (a catch clause that throws the exception again uses more stack).
    /// </summary>
    public bool LockDownOnException()
    {
        LockDown();
        return false;
    }

    public void ThrowIfLockedDown()
    {
        if (IsLockedDown)
            throw new WasmTrapException("the store is locked down: a component trapped");
    }

    // ------------------------------------------------------------------------------------------------------------
    // Limits
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Counts a handle, before it is added to the table of an instance.</summary>
    public void CountHandle()
    {
        if (_handles >= Store.Options.MaxComponentHandles)
        {
            // The handles of the instances that were collected do not exist anymore
            _handles -= CollectedResources.TakeHandles();
            ComponentTrap.ThrowIf(_handles >= Store.Options.MaxComponentHandles, "the components of the store have too many handles");
        }

        _handles++;
    }

    public void ReleaseHandle() => _handles--;

    /// <summary>Counts the message of an error context, before its handle is added to the table of an instance: returns its size.</summary>
    public long CountErrorContext(ComponentErrorContext errorContext)
    {
        var size = ErrorContextOverhead + ((long)errorContext.DebugMessage.Length * sizeof(char));
        if (_errorContextsSize + size > Store.Options.MaxComponentErrorContextsSize)
        {
            _errorContextsSize -= CollectedResources.TakeErrorContextsSize();
            ComponentTrap.ThrowIf(_errorContextsSize + size > Store.Options.MaxComponentErrorContextsSize, "the error contexts of the store are too large");
        }

        _errorContextsSize += size;
        return size;
    }

    public void ReleaseErrorContext(long size) => _errorContextsSize -= size;

    // ------------------------------------------------------------------------------------------------------------
    // Resources of the host
    // ------------------------------------------------------------------------------------------------------------

    public void AddOwnedResource(ResourceHandle handle)
    {
        if (handle.Type.HostDestructor is not null)
        {
            handle.OwnedNode = _ownedHostResources.AddLast(handle);
        }
    }

    public void RemoveOwnedResource(ResourceHandle handle)
    {
        if (handle.OwnedNode is { } node)
        {
            handle.OwnedNode = null;
            _ownedHostResources.Remove(node);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Operations of the host
    // ------------------------------------------------------------------------------------------------------------

    public void BeginHostOperation() => Interlocked.Increment(ref _pendingHostOperations);

    public void EndHostOperation() => Interlocked.Decrement(ref _pendingHostOperations);

    public void Post(SendOrPostCallback callback, object? state)
    {
        if (_disposed)
            return;

        _posted.Enqueue((callback, state));
        _postedSignal.Set();
    }

    /// <summary>
    /// Runs the callbacks posted by the host operations that completed: returns whether one ran. The callbacks that they
    /// post run the next time, so a loop of the host that yields does not prevent the threads of the store from running.
    /// </summary>
    public bool RunPosted()
    {
        var ran = false;
        for (var count = _posted.Count; count > 0 && _posted.TryDequeue(out var item); count--)
        {
            ran = true;
            CheckInterrupt();
            var previous = System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(SynchronizationContext);
            try
            {
                item.Callback(item.State);
            }
            catch (WasmThrowException ex)
            {
                // The code of the component that waits cannot catch an exception of the host
                throw ComponentTrap.CreateFromException(ex);
            }
            finally
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        return ran;
    }

    /// <summary>
    /// Runs the posted callbacks, and the ones that they post, before a call returns. An operation of the host that always
    /// yields continues during the next call: it does not prevent this one from returning.
    /// </summary>
    public void RunRemainingPosted()
    {
        const int MaxPasses = 1000;
        for (var i = 0; i < MaxPasses && RunPosted(); i++)
        {
        }
    }

    /// <summary>Waits until a host operation posts a callback (the callbacks are run by <see cref="RunPosted"/>).</summary>
    [UnsupportedOSPlatform("browser")]
    public void WaitForPosted()
    {
        while (true)
        {
            // The event is reset before the queue is read: a callback posted after that sets it again
            _postedSignal.Reset();
            if (!_posted.IsEmpty || Volatile.Read(ref _pendingHostOperations) <= 0)
                return;

            Store.CheckInterrupt();
            _postedSignal.Wait(TimeSpan.FromMilliseconds(50));
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Scheduler
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Lets the host interrupt the loops of the scheduler: the code that they run can be too short to check the interruption.
    /// As in the code, the action of the store is called when the timer of the interruptions asked for it.
    /// </summary>
    public void CheckInterrupt() => Store.Machine.CheckInterrupt();

    /// <summary>
    /// Runs the waiting threads that are ready and the host callbacks until <paramref name="done"/> is true: the
    /// candidates are the threads of <paramref name="instance"/>, or all the waiting threads of the store when null.
    /// </summary>
    public void RunUntil(Func<bool> done, ComponentInstanceState? instance)
    {
        while (!done())
        {
            CheckInterrupt();
            var ranPosted = RunPosted();
            if (ranPosted && done())
                return;

            var candidate = FindReadyThread(instance);
            if (candidate is not null)
            {
                candidate.Resume();
                continue;
            }

            if (ranPosted)
                continue;

            if (HasPendingHostOperations)
            {
                if (OperatingSystem.IsBrowser())
                    throw new PlatformNotSupportedException("The asynchronous operations of the host cannot be awaited synchronously on the browser");

                WaitForPosted();
                continue;
            }

            throw ComponentTrap.Create("deadlock detected: the call cannot complete");
        }
    }

    /// <summary>Resumes the continuations parked to let an inline thread lower on another stack run, until none is left.</summary>
    public void RunParked()
    {
        while (_parked.First is { } node)
        {
            CheckInterrupt();
            node.Value.Resume();
        }
    }

    public void AddParked(LinkedListNode<ComponentThread> node) => _parked.AddLast(node);

    public void RemoveParked(LinkedListNode<ComponentThread> node) => _parked.Remove(node);

    public ComponentThread? FindReadyThread(ComponentInstanceState? instance)
    {
        var candidates = instance is null ? Candidates : instance.Candidates;
        while (candidates.First is { } node)
        {
            var thread = node.Value;
            if (thread.Ready())
                return thread;

            // The thread is a candidate again after the change that it waits for
            thread.Sleep();
        }

        CheckNoReadyThread(instance);
        return null;
    }

    [Conditional("DEBUG")]
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "The method has no body in Release")]
    public void AddWaiting(ComponentThread thread)
    {
#if DEBUG
        _allWaiting.Add(thread);
#endif
    }

    [Conditional("DEBUG")]
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "The method has no body in Release")]
    public void RemoveWaiting(ComponentThread thread)
    {
#if DEBUG
        _allWaiting.Remove(thread);
#endif
    }

    [Conditional("DEBUG")]
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "The method has no body in Release")]
    private void CheckNoReadyThread(ComponentInstanceState? instance)
    {
#if DEBUG
        foreach (var thread in _allWaiting)
        {
            Debug.Assert((instance is not null && thread.Task.Instance != instance) || !thread.Ready(), "A thread is ready, but it is not in the list of the candidates");
        }
#endif
    }

    // ------------------------------------------------------------------------------------------------------------
    // Continuations and workers
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Starts a body on a worker: the continuation returns when the body blocks or ends.</summary>
    [UnsupportedOSPlatform("browser")]
    public void StartOnWorker(Continuation continuation, IComponentThreadBody body)
    {
        ComponentTrap.ThrowIf(_usedWorkers >= Store.Options.MaxComponentThreads, "the components of the store use too many threads");
        ContinuationWorker? worker;
        lock (_idleWorkers)
        {
            _idleWorkers.TryPop(out worker);
        }

        worker ??= new ContinuationWorker(this);
        lock (_liveContinuations)
        {
            _liveContinuations.Add(continuation);
        }

        _usedWorkers++;
        continuation.Signals = worker.Signals;
        worker.Start(continuation, body);
    }

    /// <summary>Called by a worker when its body ended, before control returns to the thread that resumed the continuation: the next body can use the worker at once.</summary>
    [UnsupportedOSPlatform("browser")]
    public void ReturnWorker(ContinuationWorker worker, Continuation continuation)
    {
        lock (_liveContinuations)
        {
            _liveContinuations.Remove(continuation);
        }

        // The threads of a store that is disposed end at the same time
        Interlocked.Decrement(ref _usedWorkers);
        lock (_idleWorkers)
        {
            if (!_disposed)
            {
                _idleWorkers.Push(worker);
                return;
            }
        }

        worker.Stop();
    }

    /// <summary>
    /// Releases the threads that are blocked (their calls end with an exception that does not reach the host), and the
    /// resources of the host that the components still own. The functions of the store cannot be called anymore.
    /// </summary>
    /// <exception cref="AggregateException">Several destructors, or callbacks of <see cref="DisposedToken"/>, threw an exception. A single exception is thrown as is.</exception>
    public void Dispose()
    {
        _disposed = true;
        if (!OperatingSystem.IsBrowser())
        {
            Continuation[] continuations;
            lock (_liveContinuations)
            {
                continuations = [.. _liveContinuations];
                _liveContinuations.Clear();
            }

            foreach (var continuation in continuations)
            {
                continuation.Abandon();
            }

            lock (_idleWorkers)
            {
                while (_idleWorkers.TryPop(out var worker))
                {
                    worker.Stop();
                }
            }
        }

        // The operations of the host that outlive their call stop, then the resources are released: the last one that the
        // components received is the first one released, since it can depend on the previous ones
        List<Exception>? exceptions = null;
        try
        {
            _disposedCancellation.Cancel();
        }
        catch (AggregateException ex)
        {
            (exceptions ??= []).AddRange(ex.InnerExceptions);
        }

        _disposedCancellation.Dispose();
        while (_ownedHostResources.Last is { Value: var handle })
        {
            RemoveOwnedResource(handle);
            handle.Destroyed = true;
            handle.Resource.Dropped = true;
            try
            {
                handle.Type.HostDestructor!(handle.Resource);
            }
#pragma warning disable CA1031 // The other destructors run, then the exception is thrown
            catch (Exception ex)
#pragma warning restore CA1031
            {
                (exceptions ??= []).Add(ex);
            }
        }

        if (exceptions is [var single])
        {
            ExceptionDispatchInfo.Capture(single).Throw();
        }
        else if (exceptions is not null)
        {
            throw new AggregateException(exceptions);
        }
    }
}

/// <summary>Posts the continuations of the host code to the store, so that they run on the thread that runs the components.</summary>
internal sealed class ComponentSynchronizationContext(ComponentStoreState store) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => store.Post(d, state);

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("The store cannot run a callback synchronously");

    public override SynchronizationContext CreateCopy() => this;
}

/// <summary>
/// A worker of a store: an OS thread, and the interpreter that it uses for the store. The OS thread does not reference the
/// worker while it is idle, so the store can be collected: the finalizer of the worker ends the OS thread.
/// </summary>
[UnsupportedOSPlatform("browser")]
[SuppressMessage("Design", "MA0055:Do not use finalizer", Justification = "The finalizer ends the OS thread of a store that is collected without being disposed")]
internal sealed class ContinuationWorker
{
    private const int StackSize = 16 * 1024 * 1024;

    private readonly ComponentStoreState _store;
    private readonly Machine _machine;
    private readonly WorkerThread _thread;

    public ContinuationWorker(ComponentStoreState store)
    {
        _store = store;
        _machine = store.Store.CreateThreadMachine();
        _thread = new WorkerThread();
        try
        {
            new Thread(_thread.Run, StackSize) { IsBackground = true, Name = "WasmEngine component thread" }.Start();
        }
        catch (Exception ex) when (ex is OutOfMemoryException or ThreadStartException)
        {
            // The system limits the threads of the process, below the limit of the store
            Stop();
            throw ComponentTrap.Create("the system cannot create a thread for the component");
        }
    }

    ~ContinuationWorker() => _thread.Stop();

    public ContinuationSignals Signals { get; } = new();

    public void Start(Continuation continuation, IComponentThreadBody body) => _thread.Start(this, continuation, body);

    /// <summary>Ends the OS thread, once its body ended.</summary>
    public void Stop()
    {
        GC.SuppressFinalize(this);
        _store.Store.ReleaseThreadMachine(_machine);
        _thread.Stop();
    }

    private void Run(Continuation continuation, IComponentThreadBody body)
    {
        ManagedStore.SetThreadMachine(_machine);
        try
        {
            continuation.RunBody(body);
        }
        finally
        {
            // The worker can run another body as soon as it is returned: this method does not use its fields after that
            ManagedStore.SetThreadMachine(null);
            _store.ReturnWorker(this, continuation);
            continuation.End();
        }
    }

    /// <summary>The part of a worker that its OS thread references.</summary>
    [SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The thread waits for the semaphore until it is stopped")]
    private sealed class WorkerThread
    {
        private readonly SemaphoreSlim _signal = new(0);
        private (ContinuationWorker Worker, Continuation Continuation, IComponentThreadBody Body)? _work;
        private volatile bool _stopped;

        public void Start(ContinuationWorker worker, Continuation continuation, IComponentThreadBody body)
        {
            _work = (worker, continuation, body);
            _signal.Release();
        }

        public void Stop()
        {
            _stopped = true;
            _signal.Release();
        }

        public void Run()
        {
            while (true)
            {
                _signal.Wait();
                if (!RunWork())
                    return;
            }
        }

        // In its own method: its frame references the worker, and it does not exist while the thread is idle
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool RunWork()
        {
            if (_work is not var (worker, continuation, body))
                return !_stopped;

            _work = null;
            worker.Run(continuation, body);
            return true;
        }
    }
}

/// <summary>Thrown in the threads of a store that is disposed: it unwinds their calls.</summary>
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "The exception never reaches the host: the threads catch it")]
internal sealed class ContinuationAbandonedException : Exception
{
    public ContinuationAbandonedException()
        : base("The store of the component is disposed")
    {
    }

    public ContinuationAbandonedException(string message)
        : base(message)
    {
    }

    public ContinuationAbandonedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The signals between a worker and the thread that resumes its continuation. They belong to the worker, which runs many
/// short continuations: the first wait on a new semaphore is slow.
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "A thread can wait for a semaphore until the store is disposed")]
internal sealed class ContinuationSignals
{
    /// <summary>Released to let the blocked body continue.</summary>
    public SemaphoreSlim Resumed { get; } = new(0);

    /// <summary>Released when the body blocks or ends.</summary>
    public SemaphoreSlim Returned { get; } = new(0);
}

/// <summary>
/// The computation of a thread that has a stack of its own (canonical ABI "Continuation"): a body that runs on a worker.
/// Control goes back and forth between the worker and the thread that resumes the continuation, and only one of them runs.
/// </summary>
[UnsupportedOSPlatform("browser")]
internal sealed class Continuation(ComponentThread thread)
{
    [ThreadStatic]
    private static Continuation? s_current;

    private ComponentThread? _switchTo;
    private Exception? _error;
    private bool _ended;
    private volatile bool _abandoned;

    /// <summary>The thread whose continuation runs on the current OS thread, or null outside of a continuation.</summary>
    public static ComponentThread? RunningThread => s_current?.Thread;

    public ComponentThread Thread { get; } = thread;

    /// <summary>The signals of the worker that runs the body (set before it starts).</summary>
    public ContinuationSignals Signals { get; set; } = null!;

    /// <summary>Starts the body on a worker, and returns when it blocks or ends (see <see cref="Resume"/>).</summary>
    public (bool Ended, ComponentThread? SwitchTo) Start(ComponentStoreState store, IComponentThreadBody body)
    {
        store.StartOnWorker(this, body);
        return WaitUntilReturned();
    }

    /// <summary>Resumes the blocked body, and returns when it blocks again (with the thread it switches to) or ends.</summary>
    public (bool Ended, ComponentThread? SwitchTo) Resume()
    {
        Signals.Resumed.Release();
        return WaitUntilReturned();
    }

    private (bool Ended, ComponentThread? SwitchTo) WaitUntilReturned()
    {
        Signals.Returned.Wait();
        if (_error is { } error)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }

        var switchTo = _switchTo;
        _switchTo = null;
        return (_ended, switchTo);
    }

    /// <summary>Runs the body on the current OS thread, which is a worker.</summary>
    public void RunBody(IComponentThreadBody body)
    {
        s_current = this;
        ComponentThread.Current = Thread;
        try
        {
            body.Run(Thread);
        }
        catch (ContinuationAbandonedException)
        {
            // Nothing waits for the continuation: its store is disposed
        }
#pragma warning disable CA1031 // The exception is thrown by the thread that resumed the continuation
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _error = ex;
        }
        finally
        {
            s_current = null;
            ComponentThread.Current = null;
        }
    }

    /// <summary>Returns control to the thread that resumed the continuation, once its body ended.</summary>
    public void End()
    {
        _ended = true;
        Signals.Returned.Release();
    }

    /// <summary>Blocks the current continuation: control returns to the thread that resumed it.</summary>
    public static void Block(ComponentThread? switchTo)
    {
        var continuation = s_current ?? throw new InvalidOperationException("The thread is not running in a continuation");
        continuation._switchTo = switchTo;
        continuation.Signals.Returned.Release();
        continuation.Signals.Resumed.Wait();
        if (continuation._abandoned)
            throw new ContinuationAbandonedException();

        ComponentThread.Current = continuation.Thread;
    }

    /// <summary>Unwinds the blocked body: its store is disposed.</summary>
    public void Abandon()
    {
        _abandoned = true;
        Signals.Resumed.Release();
    }
}

/// <summary>
/// The code of a thread. When it waits between two calls of the code of the component, it does not need to keep its stack:
/// it calls <see cref="ComponentThread.WaitForNextStep"/> and returns, and <see cref="Run"/> is called again when the thread is resumed.
/// </summary>
internal interface IComponentThreadBody
{
    void Run(ComponentThread thread);
}

/// <summary>The waiting threads that no candidate list has, until a change that can meet their condition.</summary>
internal sealed class WaitQueue
{
    public LinkedList<ComponentThread> Threads { get; } = [];

    /// <summary>The change happened: the conditions of the threads are evaluated again.</summary>
    public void Signal()
    {
        while (Threads.First is { } node)
        {
            node.Value.Wake();
        }
    }
}

/// <summary>The condition that a waiting thread waits for (canonical ABI "ready_func").</summary>
internal abstract class WaitCondition
{
    /// <summary>The thread only lets the other threads run.</summary>
    public static WaitCondition Always { get; } = new AlwaysCondition();

    /// <summary>The task can enter its instance.</summary>
    public static WaitCondition CanEnter { get; } = new CanEnterCondition();

    /// <summary>No thread runs exclusively in the instance.</summary>
    public static WaitCondition NoExclusiveThread { get; } = new NoExclusiveThreadCondition();

    public abstract bool IsMet(ComponentThread thread);

    /// <summary>When the condition is not met: the queue that is signaled by the changes that can meet it.</summary>
    public abstract WaitQueue GetQueue(ComponentThread thread);

    private sealed class AlwaysCondition : WaitCondition
    {
        public override bool IsMet(ComponentThread thread) => true;

        public override WaitQueue GetQueue(ComponentThread thread) => throw new UnreachableException();
    }

    private sealed class CanEnterCondition : WaitCondition
    {
        public override bool IsMet(ComponentThread thread) => !thread.Task.HasBackpressure();

        public override WaitQueue GetQueue(ComponentThread thread) => thread.Task.Instance.EntryQueue;
    }

    private sealed class NoExclusiveThreadCondition : WaitCondition
    {
        public override bool IsMet(ComponentThread thread) => thread.Task.Instance.ExclusiveThread is null;

        public override WaitQueue GetQueue(ComponentThread thread) => thread.Task.Instance.EntryQueue;
    }
}

/// <summary>
/// A thread of the component model (canonical ABI "Thread"). The thread of a synchronous call runs inline, on the stack of
/// its caller: when it waits, it runs the other ready threads of its instance. The other threads run their body on the stack
/// of the thread that resumes them when their instance cannot block in the middle of its code (see
/// <see cref="ComponentInstanceState.CanBlock"/>), and on a worker otherwise.
/// </summary>
internal sealed class ComponentThread
{
    [ThreadStatic]
    private static ComponentThread? s_current;

    private readonly IComponentThreadBody? _body;

    // The blocked continuation, when the body is suspended in the middle of its code
    private object? _continuation;
    private WaitCondition? _condition;
    private bool _hasNextStep;
    private bool _running;
    private bool _exited;
    private bool _inlineBlocked;
    private bool _usesStackOfCaller;
    private int _osThreadId;
    private long[]? _storage;

    // The places of the thread in the lists of the scheduler. A waiting thread is a candidate of its store and of its
    // instance, or in the queue of a change
    private LinkedListNode<ComponentThread>? _storeNode;
    private LinkedListNode<ComponentThread>? _node;
    private LinkedListNode<ComponentThread>? _parkedNode;
    private WaitQueue? _queue;

    private ComponentThread(ComponentTask task, IComponentThreadBody? body)
    {
        Task = task;
        _body = body;
    }

    public static ComponentThread? Current
    {
        get => s_current;
        set => s_current = value;
    }

    public ComponentTask Task { get; }

    public bool IsInline => _body is null;

    public int? Index { get; set; }

    /// <summary>The values of <c>context.get</c> and <c>context.set</c>: most threads do not use them, so the array is created by the first use.</summary>
    public long[] Storage => _storage ??= new long[2];

    public bool Cancellable { get; set; }

    private ComponentStoreState Store => Task.Instance.Store;

    /// <summary>Creates a suspended thread: its body runs when it is resumed. It does not use an OS thread until then.</summary>
    public static ComponentThread Create(ComponentTask task, IComponentThreadBody body) => new(task, body) { _hasNextStep = true };

    /// <summary>Creates a running thread whose body runs inline on the current OS thread.</summary>
    public static ComponentThread CreateInline(ComponentTask task) => new(task, body: null) { _running = true, _osThreadId = Environment.CurrentManagedThreadId };

    /// <summary>Whether the continuation of the thread blocked to let an inline thread lower on another stack run: it runs before the call of the host returns.</summary>
    private bool Parked => _parkedNode is not null;

    public bool Running => _running && !_inlineBlocked;

    public bool Exited => _exited;

    public bool Blocked => !Running && !Exited;

    public bool Suspended => Blocked && _condition is null;

    public bool Waiting => Blocked && _condition is not null;

    public bool Ready() => Waiting && _condition!.IsMet(this);

    public void MarkExited()
    {
        _running = false;
        _exited = true;
    }

    private void StartWaiting(WaitCondition condition)
    {
        _condition = condition;
        if (!IsInline)
        {
            Store.AddWaiting(this);
            AddCandidate();
        }
    }

    public void StopWaiting()
    {
        _condition = null;
        if (!IsInline)
        {
            Store.RemoveWaiting(this);
            RemoveFromLists();
        }
    }

    private void AddCandidate()
    {
        Store.Candidates.AddLast(_storeNode ??= new LinkedListNode<ComponentThread>(this));
        Task.Instance.Candidates.AddLast(_node ??= new LinkedListNode<ComponentThread>(this));
    }

    private void RemoveFromLists()
    {
        if (_queue is { } queue)
        {
            _queue = null;
            queue.Threads.Remove(_node!);
        }
        else
        {
            Store.Candidates.Remove(_storeNode!);
            Task.Instance.Candidates.Remove(_node!);
        }
    }

    /// <summary>The condition of the thread is not met: it is not a candidate until a change can meet it.</summary>
    public void Sleep()
    {
        var queue = _condition!.GetQueue(this);
        RemoveFromLists();
        _queue = queue;
        queue.Threads.AddLast(_node!);
    }

    /// <summary>A change can meet the condition of the thread.</summary>
    public void Wake()
    {
        if (_queue is not null)
        {
            RemoveFromLists();
            AddCandidate();
        }
    }

    public void ResumeLater() => StartWaiting(WaitCondition.Always);

    /// <summary>Resumes a blocked thread (and the threads it switches to) until it blocks again or ends.</summary>
    public void Resume()
    {
        if (IsInline)
        {
            // The loop of the inline thread sees that it is ready
            if (!Waiting)
            {
                ResumeLater();
            }

            return;
        }

        if (Waiting)
        {
            StopWaiting();
        }

        if (_parkedNode is { } parkedNode)
        {
            _parkedNode = null;
            Store.RemoveParked(parkedNode);
        }

        var thread = this;
        while (thread is not null)
        {
            thread._running = true;
            ComponentThread? next;
            try
            {
                next = thread.RunUntilBlocked();
            }
            finally
            {
                thread._running = false;
            }

            if (thread._continuation is null && !thread._hasNextStep)
            {
                thread._exited = true;
            }

            if (next is { IsInline: true })
            {
                // The inline thread runs on the stack that waits for it: it sees that it is ready when control returns to it
                next.Resume();
                break;
            }

            thread = next;
        }
    }

    /// <summary>Runs the body until it blocks (returns the thread it switches to) or ends.</summary>
    private ComponentThread? RunUntilBlocked()
    {
        bool ended;
        ComponentThread? switchTo;
        if (_continuation is not null)
        {
            if (OperatingSystem.IsBrowser())
                throw new UnreachableException();

            (ended, switchTo) = ((Continuation)_continuation).Resume();
        }
        else
        {
            _hasNextStep = false;

            // The body returns when it waits between two calls of the code of the component: it needs a stack of its own only
            // when the code can block. It also gets one when the stack of the caller is almost exhausted.
            var canBlock = Task.Instance.CanBlock();
            if (OperatingSystem.IsBrowser())
            {
                if (canBlock)
                    throw new PlatformNotSupportedException("The asynchronous functions that block, and the threads of the components, are not supported on the browser");
            }
            else if (canBlock || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                var continuation = new Continuation(this);
                _continuation = continuation;
                (ended, switchTo) = continuation.Start(Store, _body!);
                if (ended)
                {
                    _continuation = null;
                }

                return switchTo;
            }

            RunOnStackOfCaller();
            return null;
        }

        if (ended)
        {
            _continuation = null;
        }

        return switchTo;
    }

    private void RunOnStackOfCaller()
    {
        var previous = Current;
        Current = this;
        _usesStackOfCaller = true;
        try
        {
            _body!.Run(this);
        }
        finally
        {
            _usesStackOfCaller = false;
            Current = previous;
        }
    }

    /// <summary>
    /// The body of the thread waits, and returns: its <see cref="IComponentThreadBody.Run"/> is called again when the thread is
    /// resumed. The body that calls it must return right away.
    /// </summary>
    public void WaitForNextStep(WaitCondition condition)
    {
        _hasNextStep = true;
        StartWaiting(condition);
    }

    private void Block(ComponentThread? switchTo)
    {
        if (IsInline)
        {
            InlineWait(switchTo);
            return;
        }

        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("The threads of the components are not supported on the browser");

        // The instance says that its code cannot block: blocking would suspend the frames of the caller too
        if (_usesStackOfCaller)
            throw new InvalidOperationException("The thread does not have a stack of its own");

        Continuation.Block(switchTo);
    }

    /// <summary>Waits, on the stack of the inline thread, until its condition is met.</summary>
    private void InlineWait(ComponentThread? switchTo)
    {
        // The thread is blocked while the thread it switches to runs: that thread can resume it
        _inlineBlocked = true;
        try
        {
            switchTo?.Resume();
            var store = Store;
            var instance = Task.Instance;
            if (!OperatingSystem.IsBrowser() && switchTo is { IsInline: true } && switchTo._osThreadId != Environment.CurrentManagedThreadId && Continuation.RunningThread is { } running)
            {
                // The thread to switch to waits lower on the stack of another OS thread: the continuation that runs this
                // thread blocks, so that control returns to it. The continuation is resumed later, as a ready thread.
                ParkContinuation(running);
            }

            // A thread that yields lets another ready thread of its instance run first
            var ranOther = switchTo is not null;
            while (true)
            {
                store.CheckInterrupt();
                if (ranOther && _condition is not null && _condition.IsMet(this))
                    break;

                var ranPosted = store.RunPosted();
                if (ranPosted)
                {
                    ranOther = true;
                    if (_condition is not null && _condition.IsMet(this))
                        break;
                }

                var candidate = store.FindReadyThread(instance);
                if (candidate is not null)
                {
                    candidate.Resume();
                    ranOther = true;
                    continue;
                }

                if (ranPosted)
                    continue;

                if (_condition is not null && _condition.IsMet(this))
                    break;

                if (store.HasPendingHostOperations)
                {
                    if (OperatingSystem.IsBrowser())
                        throw new PlatformNotSupportedException("The asynchronous operations of the host cannot be awaited synchronously on the browser");

                    store.WaitForPosted();
                    continue;
                }

                throw ComponentTrap.Create("deadlock detected: the synchronous call cannot complete");
            }

            _condition = null;
        }
        finally
        {
            _inlineBlocked = false;
        }
    }

    [UnsupportedOSPlatform("browser")]
    private static void ParkContinuation(ComponentThread running)
    {
        var current = Current;
        if (!running.Parked)
        {
            running._parkedNode = new LinkedListNode<ComponentThread>(running);
            running.Store.AddParked(running._parkedNode);
        }

        running.StartWaiting(WaitCondition.Always);
        Continuation.Block(switchTo: null);
        Current = current;
    }

    public void Suspend() => Block(switchTo: null);

    public void WaitUntil(WaitCondition condition)
    {
        StartWaiting(condition);
        Block(switchTo: null);
    }

    public void Yield() => WaitUntil(WaitCondition.Always);

    public void SuspendThenResume(ComponentThread other) => Block(switchTo: other);

    public void YieldThenResume(ComponentThread other)
    {
        StartWaiting(WaitCondition.Always);
        Block(switchTo: other);
    }

    public void SuspendThenPromote(ComponentThread other)
    {
        if (other.Ready())
        {
            other.StopWaiting();
            SuspendThenResume(other);
        }
        else
        {
            Suspend();
        }
    }

    public void YieldThenPromote(ComponentThread other)
    {
        if (other.Ready())
        {
            other.StopWaiting();
            YieldThenResume(other);
        }
        else
        {
            Yield();
        }
    }
}

/// <summary>The canonical options of a lift, a lower or a built-in, resolved to the core definitions of an instance.</summary>
internal sealed class CanonicalOptions
{
    public static CanonicalOptions Default { get; } = new();

    public ComponentStringEncoding StringEncoding { get; init; }

    public WasmMemory? Memory { get; init; }

    public WasmFunction? Realloc { get; init; }

    public WasmFunction? PostReturn { get; init; }

    public bool Async { get; init; }

    public WasmFunction? Callback { get; init; }

    public bool Is64 => Memory?.Type.Is64 ?? false;

    public int PointerSize => Is64 ? 8 : 4;
}

/// <summary>A call of a lifted function (canonical ABI "Task").</summary>
internal sealed class ComponentTask
{
    public enum TaskState
    {
        Initial,
        Started,
        PendingCancel,
        CancelDelivered,
        Resolved,
    }

    public ComponentTask(ComponentFunctionType type, CanonicalOptions options, ComponentInstanceState instance, Func<ComponentValue[]> onStart, Action<ComponentValue[]?> onResolve)
    {
        Type = type;
        Options = options;
        Instance = instance;
        OnStart = onStart;
        OnResolve = onResolve;
    }

    public ComponentFunctionType Type { get; }

    public CanonicalOptions Options { get; }

    public ComponentInstanceState Instance { get; }

    public Func<ComponentValue[]> OnStart { get; }

    public Action<ComponentValue[]?> OnResolve { get; }

    public TaskState State { get; set; }

    public int BorrowCount { get; set; }

    public ComponentThread? ImplicitThread { get; set; }

    public bool NeedsExclusive() => !Options.Async || Options.Callback is not null;

    public bool HasBackpressure() => Instance.Backpressure > 0 || (NeedsExclusive() && Instance.ExclusiveThread is not null);

    /// <summary>
    /// The implicit thread enters the instance (canonical ABI "enter_implicit_thread"). Returns false when it must wait: the
    /// caller waits for <see cref="WaitCondition.CanEnter"/>, then calls <see cref="EnterAfterWait"/>.
    /// </summary>
    public bool TryEnterImplicitThread(ComponentThread thread)
    {
        ImplicitThread = thread;
        if (Type.IsAsync)
        {
            if (HasBackpressure() || Instance.WaitingToEnter > 0)
            {
                Instance.WaitingToEnter++;
                return false;
            }

            AcquireExclusive(thread);
        }

        thread.Index = Instance.Threads.Add(thread);
        return true;
    }

    /// <summary>The implicit thread waited to enter the instance: returns false when the call was cancelled before it started.</summary>
    public bool EnterAfterWait(ComponentThread thread)
    {
        Instance.WaitingToEnter--;
        if (DeliverPendingCancel())
        {
            Cancel();
            return false;
        }

        AcquireExclusive(thread);
        thread.Index = Instance.Threads.Add(thread);
        return true;
    }

    private void AcquireExclusive(ComponentThread thread)
    {
        if (NeedsExclusive())
        {
            Instance.ExclusiveThread = thread;
        }
    }

    public void ExitImplicitThread()
    {
        Instance.Threads.Remove(ImplicitThread!.Index!.Value);
        if (Type.IsAsync && NeedsExclusive())
        {
            Instance.ExclusiveThread = null;
        }
    }

    public void RequestCancellation()
    {
        if (State == TaskState.Initial)
        {
            State = TaskState.PendingCancel;
            ImplicitThread!.Resume();
        }
        else if (State == TaskState.Started)
        {
            State = TaskState.PendingCancel;
            if (ImplicitThread!.Cancellable && ImplicitThread.Ready())
            {
                ImplicitThread.Resume();
            }
            else
            {
                // The thread is ready when it can run: it receives the cancellation then
                ImplicitThread.Wake();
            }
        }
    }

    public bool HasPendingCancel => State == TaskState.PendingCancel;

    public bool DeliverPendingCancel()
    {
        if (!HasPendingCancel)
            return false;

        State = TaskState.CancelDelivered;
        return true;
    }

    public ComponentValue[] Start()
    {
        State = TaskState.Started;
        return OnStart();
    }

    public void Return(ComponentValue[] result)
    {
        ComponentTrap.ThrowIf(State == TaskState.Resolved, "cannot call task.return more than once");
        ComponentTrap.ThrowIf(BorrowCount > 0, "borrow handles still remain at the end of the call");
        OnResolve(result);
        State = TaskState.Resolved;
    }

    public void Cancel()
    {
        ComponentTrap.ThrowIf(State != TaskState.CancelDelivered, "task.cancel called when the cancellation was not delivered");
        ComponentTrap.ThrowIf(BorrowCount > 0, "borrow handles still remain at the end of the call");
        OnResolve(null);
        State = TaskState.Resolved;
    }
}

internal enum EventCode
{
    None = 0,
    Subtask = 1,
    StreamRead = 2,
    StreamWrite = 3,
    FutureRead = 4,
    FutureWrite = 5,
    TaskCancelled = 6,
}

/// <summary>An object that a thread can wait for (canonical ABI "Waitable"). As a condition, it is met when it has a pending event.</summary>
internal abstract class Waitable : WaitCondition
{
    private Func<(EventCode Code, uint Index, uint Payload)>? _pendingEvent;
    private LinkedListNode<Waitable>? _pendingNode;

    public WaitableSet? Set { get; private set; }

    public bool HasSyncWaiter { get; set; }

    /// <summary>The action called when an event becomes pending: the host operations that wait for the waitable.</summary>
    public Action? OnPendingEvent { get; set; }

    /// <summary>The threads that wait for this object (most objects have none).</summary>
    protected WaitQueue? Waiters { get; private set; }

    public void SetPendingEvent(Func<(EventCode Code, uint Index, uint Payload)> pendingEvent)
    {
        var wasPending = HasPendingEvent();
        _pendingEvent = pendingEvent;
        if (!wasPending)
        {
            Set?.AddPending(_pendingNode ??= new LinkedListNode<Waitable>(this));
        }

        Waiters?.Signal();
        OnPendingEvent?.Invoke();
    }

    public bool HasPendingEvent() => _pendingEvent is not null;

    public bool InWaitableSet => Set is not null;

    public override bool IsMet(ComponentThread thread) => HasPendingEvent();

    public override WaitQueue GetQueue(ComponentThread thread) => Waiters ??= new WaitQueue();

    public void WaitForPendingEvent() => WaitSynchronously(this);

    protected void WaitSynchronously(WaitCondition condition)
    {
        HasSyncWaiter = true;
        try
        {
            ComponentThread.Current!.WaitUntil(condition);
        }
        finally
        {
            HasSyncWaiter = false;
        }
    }

    public (EventCode Code, uint Index, uint Payload) GetPendingEvent()
    {
        var pendingEvent = _pendingEvent!;
        _pendingEvent = null;
        Set?.RemovePending(_pendingNode!);
        return pendingEvent();
    }

    public void Join(WaitableSet? set)
    {
        if (Set is { } previous)
        {
            previous.Count--;
            if (HasPendingEvent())
            {
                previous.RemovePending(_pendingNode!);
            }
        }

        Set = set;
        if (set is not null)
        {
            set.Count++;
            if (HasPendingEvent())
            {
                set.AddPending(_pendingNode ??= new LinkedListNode<Waitable>(this));
            }
        }
    }

    public virtual void Drop() => Join(null);
}

/// <summary>A set of waitables (canonical ABI "WaitableSet"). As a condition, it is met when one of them has a pending event.</summary>
internal sealed class WaitableSet : WaitCondition
{
    // The waitables that have a pending event, in the order of the events
    private readonly LinkedList<Waitable> _pending = [];
    private WaitQueue? _waiters;
    private CallbackCondition? _callbackCondition;

    /// <summary>The number of waitables of the set.</summary>
    public int Count { get; set; }

    public int WaitingCount { get; set; }

    /// <summary>The condition of a callback function that waits for the set: it also needs to run exclusively in its instance, and a cancellation ends the wait.</summary>
    public WaitCondition ForCallback => _callbackCondition ??= new CallbackCondition(this);

    public bool HasPendingEvent() => _pending.Count > 0;

    public override bool IsMet(ComponentThread thread) => HasPendingEvent();

    public override WaitQueue GetQueue(ComponentThread thread) => _waiters ??= new WaitQueue();

    public void AddPending(LinkedListNode<Waitable> node)
    {
        _pending.AddLast(node);
        _waiters?.Signal();
    }

    public void RemovePending(LinkedListNode<Waitable> node) => _pending.Remove(node);

    public (EventCode Code, uint Index, uint Payload) GetPendingEvent()
    {
        var first = _pending.First ?? throw new InvalidOperationException("The set has no pending event");
        return first.Value.GetPendingEvent();
    }

    public (EventCode Code, uint Index, uint Payload) Wait()
    {
        WaitingCount++;
        try
        {
            ComponentThread.Current!.WaitUntil(this);
        }
        finally
        {
            WaitingCount--;
        }

        return GetPendingEvent();
    }

    public (EventCode Code, uint Index, uint Payload) Poll() => HasPendingEvent() ? GetPendingEvent() : (EventCode.None, 0, 0);

    public void Drop()
    {
        ComponentTrap.ThrowIf(Count > 0, "cannot drop a waitable set with waiters");
        ComponentTrap.ThrowIf(WaitingCount > 0, "cannot drop a waitable set with waiters");
    }

    private sealed class CallbackCondition(WaitableSet set) : WaitCondition
    {
        private bool HasEvent(ComponentThread thread) => set.HasPendingEvent() || thread.Task.HasPendingCancel;

        public override bool IsMet(ComponentThread thread) => thread.Task.Instance.ExclusiveThread is null && HasEvent(thread);

        public override WaitQueue GetQueue(ComponentThread thread) => HasEvent(thread) ? thread.Task.Instance.EntryQueue : set.GetQueue(thread);
    }
}

/// <summary>The call of a lowered function, seen by the caller (canonical ABI "Subtask").</summary>
internal sealed class Subtask : Waitable
{
    public enum SubtaskState
    {
        Starting = 0,
        Started = 1,
        Returned = 2,
        CancelledBeforeStarted = 3,
        CancelledBeforeReturned = 4,
    }

    // The handles lent to the call: most calls lend none, so the list is created by the first one
    private List<ResourceHandle>? _lenders;
    private bool _resolveDelivered;

    public SubtaskState State { get; set; }

    public Action? OnCancel { get; set; }

    public bool CancellationRequested { get; set; }

    public List<WasmValue> FlatResults { get; private set; } = [];

    public bool Resolved() => State is SubtaskState.Returned or SubtaskState.CancelledBeforeStarted or SubtaskState.CancelledBeforeReturned;

    public void AddLender(ResourceHandle handle)
    {
        handle.LendCount++;
        (_lenders ??= []).Add(handle);
    }

    public void Resolve(SubtaskState state, List<WasmValue> flatResults)
    {
        State = state;
        FlatResults = flatResults;
        Waiters?.Signal();
    }

    /// <summary>Waits until the call returns or is cancelled.</summary>
    public void WaitUntilResolved() => WaitSynchronously(new ResolvedCondition(this));

    public void DeliverResolve()
    {
        if (_lenders is { } lenders)
        {
            foreach (var handle in lenders)
            {
                handle.LendCount--;
            }

            _lenders = null;
        }

        _resolveDelivered = true;
    }

    public bool ResolveDelivered() => _resolveDelivered;

    private sealed class ResolvedCondition(Subtask subtask) : WaitCondition
    {
        public override bool IsMet(ComponentThread thread) => subtask.Resolved();

        public override WaitQueue GetQueue(ComponentThread thread) => subtask.GetQueue(thread);
    }

    public override void Drop()
    {
        ComponentTrap.ThrowIf(!ResolveDelivered(), "cannot drop a subtask which has not yet resolved");
        base.Drop();
    }
}

/// <summary>A handle to a resource in the table of an instance (canonical ABI "ResourceHandle").</summary>
internal sealed class ResourceHandle(ComponentResource resource, bool own, ComponentTask? borrowScope)
{
    public ComponentResource Resource { get; } = resource;

    public ComponentResourceType Type => Resource.Type;

    public bool Own { get; } = own;

    public ComponentTask? BorrowScope { get; } = borrowScope;

    public int LendCount { get; set; }

    /// <summary>The place of the handle in the resources of the host that the store releases (see <see cref="ComponentStoreState.AddOwnedResource"/>).</summary>
    public LinkedListNode<ResourceHandle>? OwnedNode { get; set; }

    /// <summary>Whether the store is disposed, and ran the destructor: a component that still runs can drop the handle after that.</summary>
    public bool Destroyed { get; set; }
}

/// <summary>An <c>error-context</c> in the table of an instance.</summary>
internal sealed class ErrorContextHandle(ComponentErrorContext errorContext, long size)
{
    public ComponentErrorContext ErrorContext { get; } = errorContext;

    /// <summary>The size that the store counted for the handle.</summary>
    public long Size { get; } = size;
}

/// <summary>What the instances of a store that were collected still had. The methods can be called from any thread (the finalizers).</summary>
internal sealed class CollectedComponentResources
{
    private long _handles;
    private long _errorContextsSize;

    public void Add(long handles, long errorContextsSize)
    {
        Interlocked.Add(ref _handles, handles);
        Interlocked.Add(ref _errorContextsSize, errorContextsSize);
    }

    public long TakeHandles() => Interlocked.Exchange(ref _handles, 0);

    public long TakeErrorContextsSize() => Interlocked.Exchange(ref _errorContextsSize, 0);
}

/// <summary>
/// What a component instance uses of the limits of its store, given back when the instance is collected. The instance does not have a
/// finalizer, which would keep all the objects that it references (its handles, and the memories they use) for one more collection.
/// </summary>
[SuppressMessage("Design", "MA0055:Do not use finalizer", Justification = "The store counts the handles of its instances, and does not reference the instances")]
internal sealed class ComponentInstanceResources(CollectedComponentResources collected)
{
    ~ComponentInstanceResources() => collected.Add(Handles, ErrorContextsSize);

    /// <summary>The number of handles and of threads.</summary>
    public long Handles { get; set; }

    /// <summary>The size of the error contexts.</summary>
    public long ErrorContextsSize { get; set; }
}

/// <summary>The state of a component instance (canonical ABI "ComponentInstance").</summary>
internal sealed class ComponentInstanceState
{
    private ComponentThread? _exclusiveThread;
    private int _backpressure;

    // The instances whose synchronous functions this instance calls
    private List<ComponentInstanceState>? _syncCallees;
    private bool _blocks;
    private bool _switchesThreads;
    private bool _instantiated;
    private bool? _canBlock;

    public ComponentInstanceState(ComponentStoreState store)
    {
        Store = store;
        Resources = new(store.CollectedResources);
        Handles = new(this);
        Threads = new(this);
    }

    public ComponentStoreState Store { get; }

    /// <summary>What the instance uses of the limits of the store.</summary>
    public ComponentInstanceResources Resources { get; }

    /// <summary>The handles: resource handles, waitables, waitable sets and error contexts.</summary>
    public ComponentTable<object> Handles { get; }

    public ComponentTable<ComponentThread> Threads { get; }

    /// <summary>The candidates of the scheduler (see <see cref="ComponentStoreState.Candidates"/>) that are threads of this instance.</summary>
    public LinkedList<ComponentThread> Candidates { get; } = [];

    /// <summary>The threads that wait until they can run in the instance: the backpressure ends, or no thread runs exclusively.</summary>
    public WaitQueue EntryQueue { get; } = new();

    public bool MayLeave { get; set; } = true;

    public int Backpressure
    {
        get => _backpressure;
        set
        {
            _backpressure = value;
            if (value <= 0)
            {
                EntryQueue.Signal();
            }
        }
    }

    public int WaitingToEnter { get; set; }

    public ComponentThread? ExclusiveThread
    {
        get => _exclusiveThread;
        set
        {
            _exclusiveThread = value;
            if (value is null)
            {
                EntryQueue.Signal();
            }
        }
    }

    public int AddErrorContext(ComponentErrorContext errorContext)
    {
        var size = Store.CountErrorContext(errorContext);
        Resources.ErrorContextsSize += size;
        return Handles.Add(new ErrorContextHandle(errorContext, size));
    }

    public void ReleaseErrorContext(ErrorContextHandle handle)
    {
        Resources.ErrorContextsSize -= handle.Size;
        Store.ReleaseErrorContext(handle.Size);
    }

    public int AddOwnedResource(ComponentResource resource)
    {
        var handle = new ResourceHandle(resource, own: true, borrowScope: null);
        var index = Handles.Add(handle);
        Store.AddOwnedResource(handle);
        return index;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Code that blocks
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The instance has a built-in function that can block its caller.</summary>
    public void AddBlockingFunction() => _blocks = true;

    /// <summary>The instance has a built-in function that switches to another thread of the instance.</summary>
    public void AddThreadSwitch()
    {
        _blocks = true;
        _switchesThreads = true;
    }

    /// <summary>The instance can call the synchronous functions of another instance.</summary>
    public void AddSyncCallee(ComponentInstanceState callee)
    {
        if (callee != this)
        {
            (_syncCallees ??= []).Add(callee);
        }
    }

    /// <summary>The definitions of the instance are evaluated: it does not get other functions.</summary>
    public void MarkInstantiated() => _instantiated = true;

    /// <summary>
    /// Whether the code of the instance can block before it returns to its caller, so that it needs a stack of its own. A
    /// synchronous function of another instance blocks on the stack of its caller, and runs the threads it waits for there:
    /// it returns control to a thread that is lower on the stack only when it switches to it.
    /// </summary>
    public bool CanBlock()
    {
        if (_blocks)
            return true;

        if (_canBlock is { } known)
            return known;

        if (_syncCallees is null)
            return false;

        HashSet<ComponentInstanceState> visited = [this];
        var isFinal = _instantiated;
        var result = SwitchesThreads(_syncCallees, visited, ref isFinal);
        if (isFinal)
        {
            _canBlock = result;
        }

        return result;
    }

    private static bool SwitchesThreads(List<ComponentInstanceState> instances, HashSet<ComponentInstanceState> visited, ref bool isFinal)
    {
        // The depth of the calls is not limited by the depth of the instances: the search does not recurse
        var pending = new Stack<ComponentInstanceState>(instances);
        while (pending.TryPop(out var instance))
        {
            if (!visited.Add(instance))
                continue;

            if (instance._switchesThreads)
                return true;

            isFinal &= instance._instantiated;
            foreach (var callee in instance._syncCallees ?? [])
            {
                pending.Push(callee);
            }
        }

        return false;
    }
}
