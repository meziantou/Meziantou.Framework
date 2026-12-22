using System.Diagnostics;

namespace Meziantou.Framework.JavaScriptEngine;

// The asynchronous embedding API: the work posted by the host, the promises of .NET tasks and the tasks of promises, the
// event loop that waits for them, and the reporting of the unhandled rejections.
public sealed partial class JsEngine
{
    // The longest delay of CancellationTokenSource.CancelAfter is 2^32 - 2 milliseconds
    private static readonly TimeSpan MaxCancelDelay = TimeSpan.FromDays(49);

    private volatile bool _isDisposed;

    /// <summary>Gets whether the engine was disposed.</summary>
    internal bool IsDisposed => _isDisposed;

    // Completed when a job is ready: a job queued from outside the engine (the posted work, the generic and timeout jobs), or
    // the promise jobs that a thread leaves in the queue when it leaves the engine. Wakes WaitForJobsAsync. Created by the
    // first waiter.
    private TaskCompletionSource? _jobSignal;

    // Completed when a thread leaves the engine: wakes RunUntilSettledAsync when another thread used the engine
    private TaskCompletionSource? _releaseSignal;

    // The tasks of ToTask that are not completed yet: canceled when the engine is disposed
    private readonly Lock _pendingTasksLock = new();
    private HashSet<PromiseTaskSource>? _pendingTasks;

    // The promises rejected without a handler since the last checkpoint (in the order of the rejections, null for the ones
    // handled since: see RemovePendingRejection), and the ones reported as unhandled
    private List<JsPromise?>? _pendingRejections;
    private int _handledPendingRejectionCount;
    private System.Runtime.CompilerServices.ConditionalWeakTable<JsPromise, object>? _reportedRejections;

    /// <summary>
    /// Occurs when a promise is rejected and has no handler at the end of <see cref="RunJobs"/> (once the job queue is empty:
    /// a handler attached by a job of the same <see cref="RunJobs"/> call, or by the script before the call, prevents it).
    /// It is raised on the thread of the engine. A promise rejected by a script that runs without a call to
    /// <see cref="RunJobs"/> is reported by the next call.
    /// </summary>
    public event EventHandler<JsPromiseRejectionEventArgs>? UnhandledRejection;

    /// <summary>Occurs when a handler is attached to a promise that <see cref="UnhandledRejection"/> reported.</summary>
    public event EventHandler<JsPromiseRejectionEventArgs>? RejectionHandled;

    /// <summary>
    /// Posts work to run on the thread of the engine. It can be called from any thread (e.g. the continuation of an I/O
    /// operation). The work runs from <see cref="RunJobs"/> as a task of the event loop: after the promise jobs already in
    /// the queue, in the order it was posted, and followed by the promise jobs it enqueues. A <see cref="JsException"/>
    /// thrown by the work goes to <see cref="JsHost.ReportJobException"/>; another exception comes out of
    /// <see cref="RunJobs"/>. A host whose <see cref="JsHost.EnqueueGenericJob"/> is overridden runs the work in its own
    /// event loop.
    /// </summary>
    /// <param name="action">The work.</param>
    /// <param name="realm">The realm that is current while the work runs, or null to keep the current realm.</param>
    /// <returns>false when the engine is disposed: the work does not run.</returns>
    public bool Post(Action action, JsRealm? realm = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_isDisposed)
            return false;

        HostHooks.EnqueueGenericJob(this, new JsHostJob(this, new JsJob(static (state, _) => ((Action)state!)(), action, default, realm)));
        return true;
    }

    /// <summary>
    /// Waits until a job is ready to run: a promise job, work posted by <see cref="Post"/>, a generic job, or a timeout job
    /// whose delay has elapsed. It completes at once when one is already queued. A host calls it between two calls to
    /// <see cref="RunJobs"/>, while the engine does not run, to implement its event loop. The promise jobs that code run by
    /// the host queues during the wait are ready once the thread that ran the code has left the engine.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public async Task WaitForJobsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        await WaitForJobsCoreAsync(settled: null, cancellationToken).ConfigureAwait(false);
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }

    /// <summary>Waits until a job is ready, <paramref name="settled"/> completes, or the engine is disposed.</summary>
    private async Task WaitForJobsCoreAsync(Task? settled, CancellationToken cancellationToken)
    {
        // The signal is created before the queue is read, and the thread that leaves jobs in the queue reads the signal after
        // it wrote them (SignalPendingJobs): one of them sees the other
        var signal = GetSignal(ref _jobSignal);
        if (_isDisposed || HasPendingJobs)
            return;

        var delay = GetDelayUntilNextTimeoutJob();
        if (delay == TimeSpan.Zero)
            return;

        Task ready = settled is null ? signal.Task : Task.WhenAny(signal.Task, settled);
        if (delay is null)
        {
            await ready.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            try
            {
                await ready.WaitAsync(delay.Value, Options.TimeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // A timeout job is due
            }
        }
    }

    /// <summary>
    /// Gets a task that completes when the promise settles: its result is the value of a fulfilled promise, and the
    /// <see cref="JsException"/> of the rejection reason for a rejected promise. A value that is not a promise is resolved as
    /// <c>Promise.resolve</c> does. The promise settles while the engine runs its jobs (<see cref="RunJobs"/>, or
    /// <see cref="RunUntilSettledAsync(JsValue, CancellationToken)"/>), and the continuations of the task run on the thread
    /// pool, after the job. The task is canceled when the engine is disposed first.
    /// </summary>
    /// <exception cref="InvalidOperationException">The promise belongs to another engine, or the engine has no realm to resolve a value that is not a promise.</exception>
    /// <exception cref="JsTerminationException">The execution is canceled, or a getter of the value exceeded a limit.</exception>
    public Task<JsValue> ToTask(JsValue promise)
    {
        return CreatePromiseTask(promise).Task;
    }

    private PromiseTaskSource CreatePromiseTask(JsValue promise)
    {
        JsObject.CheckValueOwner(this, promise);
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        var source = new PromiseTaskSource(this);

        // The properties "constructor" and "then" of the value may run code: the limits apply to it
        using (EnterHostEntry())
        {
            if (promise.Cell is not JsPromise jsPromise)
            {
                var realm = CurrentRealm ?? (_realms.Count > 0 ? _realms[0] : throw new InvalidOperationException("The engine has no realm"));
                jsPromise = JsPromise.PromiseResolve(realm, promise);
            }

            lock (_pendingTasksLock)
            {
                (_pendingTasks ??= []).Add(source);
            }

            JsPromise.PerformPromiseThen(
                jsPromise,
                static (state, value) => ((PromiseTaskSource)state!).Complete(value, exception: null),
                static (state, reason) => ((PromiseTaskSource)state!).Complete(default, new JsException(reason)),
                source);
        }

        return source;
    }

    /// <summary>
    /// Runs the event loop of the engine until the promise settles: runs the jobs (<see cref="RunJobs"/>), and waits for
    /// posted work and timeout jobs (<see cref="WaitForJobsAsync"/>) while the promise is pending. The engine is free between
    /// two runs of the jobs: the work of the host (e.g. the continuations of its tasks) reaches it with <see cref="Post"/>.
    /// </summary>
    /// <remarks>
    /// The limits of <see cref="JsEngineOptions"/> apply to each job: use
    /// <see cref="RunUntilSettledAsync(JsValue, JsExecutionLimits)"/> to bound the jobs and the waits as a whole. A
    /// cancellation stops the running job, whose code does not resume; the other jobs stay in the queue, and the engine can
    /// be used again. Do not call it in a scope of the engine (<see cref="Enter"/>, <see cref="EnterExecutionScope"/>) that is
    /// open during the <c>await</c>: the jobs run on another thread.
    /// </remarks>
    /// <param name="promise">The promise. A value that is not a promise is resolved as <c>Promise.resolve</c> does.</param>
    /// <param name="cancellationToken">A token that stops the running job and the wait.</param>
    /// <returns>The value of the fulfilled promise.</returns>
    /// <exception cref="JsException">The promise is rejected, or a job threw an exception that the host does not handle.</exception>
    /// <exception cref="JsTerminationException">A job exceeded a limit of the options, or <see cref="JsEngineOptions.CancellationToken"/> is canceled (also while the engine waits).</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)] // RunUntilSettledAsync(promise, default)
    public Task<JsValue> RunUntilSettledAsync(JsValue promise, CancellationToken cancellationToken = default)
    {
        var limits = cancellationToken.CanBeCanceled ? new JsExecutionLimits { CancellationToken = cancellationToken } : null;
        return RunUntilSettledCoreAsync(promise, limits, cancellationToken);
    }

    /// <summary>
    /// Runs the event loop of the engine until the promise settles, as
    /// <see cref="RunUntilSettledAsync(JsValue, CancellationToken)"/> does. The limits apply to the operation as a whole, in
    /// addition to the limits of <see cref="JsEngineOptions"/>, which apply to each job.
    /// </summary>
    /// <remarks>
    /// <see cref="JsExecutionLimits.Timeout"/> bounds the duration of the operation, including the waits for the tasks and
    /// the timers. <see cref="JsExecutionLimits.MemoryLimit"/> and <see cref="JsExecutionLimits.MaxStatements"/> count the
    /// jobs that the operation runs, on any thread. Unlike an execution scope (<see cref="EnterExecutionScope"/>), which
    /// belongs to one thread, the limits follow the operation when it resumes on another thread.
    /// </remarks>
    /// <param name="promise">The promise. A value that is not a promise is resolved as <c>Promise.resolve</c> does.</param>
    /// <param name="limits">The limits of the operation.</param>
    /// <returns>The value of the fulfilled promise.</returns>
    /// <exception cref="JsException">The promise is rejected, or a job threw an exception that the host does not handle.</exception>
    /// <exception cref="JsTerminationException">A limit is exceeded, or a cancellation token (of <paramref name="limits"/> or of the options) is canceled, while a job runs or while the engine waits.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public Task<JsValue> RunUntilSettledAsync(JsValue promise, JsExecutionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        return RunUntilSettledCoreAsync(promise, limits, cancellationToken: default);
    }

    private async Task<JsValue> RunUntilSettledCoreAsync(JsValue promise, JsExecutionLimits? limits, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The scope is not an entry into JavaScript: each job is an entry, with the full limits of the options
#pragma warning disable CA2000 // Dispose exits the scope, and this one is not entered: RunWithLimits applies its limits
        var scope = limits is null ? null : new JsExecutionScope(this, previousEngine: null, ownsEngine: false, limits, Stopwatch.GetTimestamp(), startCounter: 0, startAllocatedBytes: 0);
#pragma warning restore CA2000
        PromiseTaskSource? source = null;
        try
        {
            // A caller that keeps the engine until the promise settles (an await in a scope) would never leave it
            var isEngineKeptByCaller = !AcquireOwnership();
            using (EnterCore(!isEngineKeptByCaller))
            {
                RunWithLimits(scope, () =>
                {
                    source = CreatePromiseTask(promise);
                    RunJobsCore(scope);
                });
            }

            var task = source!.Task;
            var isEngineBusy = false;
            while (!task.IsCompleted)
            {
                await WaitAsync(task, isEngineBusy, limits, scope, cancellationToken).ConfigureAwait(false);

                // The jobs were run by the host, or by another call of this method
                if (task.IsCompleted)
                    break;

                // The host can use the engine during the wait: the jobs run once it leaves the engine
                isEngineBusy = !TryEnter(out var engineScope);
                if (isEngineBusy)
                {
                    if (isEngineKeptByCaller)
                        ThrowConcurrentAccess();
                }
                else
                {
                    using (engineScope)
                    {
                        RunWithLimits(scope, () => RunJobsCore(scope));
                    }
                }
            }

            return await task.ConfigureAwait(false);
        }
        catch (JsTerminationException ex) when (ex.Reason is JsTerminationReason.Canceled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        finally
        {
            // The operation stopped before the promise settled: nobody waits for the task anymore
            source?.Abandon();
        }
    }

    /// <summary>
    /// Waits until the promise settles, or until a job is ready (or, when another thread uses the engine, until it leaves
    /// it). The cancellations and the timeout of the limits stop the wait.
    /// </summary>
    private async Task WaitAsync(Task<JsValue> task, bool isEngineBusy, JsExecutionLimits? limits, JsExecutionScope? scope, CancellationToken cancellationToken)
    {
        // The token of the options can be replaced between two entries
        var engineToken = Options.CancellationToken;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(engineToken, limits?.CancellationToken ?? default);
        if (limits?.Timeout is { } timeout)
        {
            var remaining = timeout - Stopwatch.GetElapsedTime(scope!.StartTimestamp);
            if (remaining < MaxCancelDelay)
            {
                stop.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            }
        }

        var isStopped = false;
        try
        {
            await (isEngineBusy ? WaitForReleaseAsync(stop.Token) : WaitForJobsCoreAsync(task, stop.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            isStopped = true;
        }

        if (task.IsCompleted && !task.IsCanceled)
            return;

        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (!isStopped)
            return;

        cancellationToken.ThrowIfCancellationRequested();
        throw engineToken.IsCancellationRequested || limits?.CancellationToken.IsCancellationRequested is true
            ? new JsTerminationException(JsTerminationReason.Canceled, "The script was canceled")
            : new JsTerminationException(JsTerminationReason.Timeout, "The script exceeded its time limit");
    }

    /// <summary>
    /// Runs an action on the thread of the engine with the limits of an operation that spans several runs. The memory and the
    /// statements of the other runs (possibly on other threads) are counted; the ones of the host in between are not.
    /// </summary>
    private void RunWithLimits(JsExecutionScope? scope, Action action)
    {
        if (scope is null)
        {
            action();
            return;
        }

        // Between two runs, the scope holds what the runs used, as negative starts
        scope.StartCounter += _interruptCounter;
        scope.StartAllocatedBytes += GetAllocatedBytesForCurrentThread();
        _executionScopes.Add(scope);
        _operationScopeCount++;
        if (scope.Limits.CancellationToken.CanBeCanceled)
        {
            scope.InterruptRegistration = RegisterInterrupt(scope.Limits.CancellationToken);
        }

        ScheduleChecks(Options);
        try
        {
            CheckScopeLimits(scope, additionalBytes: 0);
            action();
        }
        finally
        {
            scope.InterruptRegistration.Unregister();
            _executionScopes.Remove(scope);
            _operationScopeCount--;
            scope.StartCounter -= _interruptCounter;
            scope.StartAllocatedBytes -= GetAllocatedBytesForCurrentThread();
        }
    }

    /// <summary>Enters the engine as <see cref="Enter"/>, or returns false when another thread uses it.</summary>
    private bool TryEnter(out JsEngineScope scope)
    {
        if (TryAcquireOwnershipCore(out var ownsEngine))
        {
            scope = EnterCore(ownsEngine);
            return true;
        }

        if (Volatile.Read(ref _ownerThreadId) == AbandonedOwnerThreadId)
            ThrowConcurrentAccess();

        scope = default;
        return false;
    }

    /// <summary>Waits until the thread that uses the engine leaves it (another thread can enter it in the meantime).</summary>
    private async Task WaitForReleaseAsync(CancellationToken cancellationToken)
    {
        var signal = GetSignal(ref _releaseSignal);

        // ReleaseOwnership runs for each entry, and this method almost never: the cost of the barrier between the release and
        // the read of the signal is paid here
        Interlocked.MemoryBarrierProcessWide();
        if (Volatile.Read(ref _ownerThreadId) is 0 or AbandonedOwnerThreadId)
            return;

        await signal.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Releases the resources of the engine: the posted work no longer runs, and the tasks of the promises are canceled.</summary>
    private void DisposeAsyncState()
    {
        _isDisposed = true;
        DisposeAtomicsWaiters();
        SignalJobs();
        PromiseTaskSource[] pending;
        lock (_pendingTasksLock)
        {
            if (_pendingTasks is null)
                return;

            pending = [.. _pendingTasks];
            _pendingTasks = null;
        }

        foreach (var source in pending)
        {
            source.TrySetCanceled();
        }
    }

    /// <summary>Gets a signal, or creates it: the continuations of its task do not run on the thread that completes it.</summary>
    private static TaskCompletionSource GetSignal(ref TaskCompletionSource? field)
    {
        var signal = Volatile.Read(ref field);
        if (signal is null)
        {
            var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            signal = Interlocked.CompareExchange(ref field, created, comparand: null) ?? created;
        }

        return signal;
    }

    /// <summary>Wakes the waiters of <see cref="WaitForJobsAsync"/>: a job is ready.</summary>
    internal void SignalJobs() => Interlocked.Exchange(ref _jobSignal, null)?.TrySetResult();

    /// <summary>Wakes the waiters of <see cref="WaitForReleaseAsync"/>, if any: the engine is released.</summary>
    private void SignalRelease()
    {
        if (Volatile.Read(ref _releaseSignal) is not null)
        {
            Interlocked.Exchange(ref _releaseSignal, null)?.TrySetResult();
        }
    }

    /// <summary>
    /// Wakes the waiters, if any, when the thread leaves the engine with jobs in the queue. They are not woken when the
    /// job is queued: they would run the jobs while the script that queued it still uses the engine.
    /// </summary>
    private void SignalPendingJobs()
    {
        // The jobs must be visible to a waiter that creates the signal after this read
        Interlocked.MemoryBarrier();
        if (Volatile.Read(ref _jobSignal) is not null)
        {
            SignalJobs();
        }
    }

    /// <summary>Tracks the promises rejected without a handler for <see cref="UnhandledRejection"/> (HostPromiseRejectionTracker).</summary>
    private void TrackUnhandledRejection(JsPromise promise, JsPromiseRejectionOperation operation)
    {
        if (UnhandledRejection is null && RejectionHandled is null)
            return;

        if (operation is JsPromiseRejectionOperation.Reject)
        {
            _pendingRejections ??= [];
            _pendingRejections.Add(promise);
            promise.PendingRejectionNumber = _pendingRejections.Count;
        }
        else if (!RemovePendingRejection(promise) && _reportedRejections is not null && _reportedRejections.Remove(promise))
        {
            RejectionHandled?.Invoke(this, new JsPromiseRejectionEventArgs(promise, promise.Result));
        }
    }

    /// <summary>Removes a promise from the pending rejections, in constant (amortized) time, keeping the order of the others.</summary>
    private bool RemovePendingRejection(JsPromise promise)
    {
        var index = promise.PendingRejectionNumber - 1;
        if (_pendingRejections is not { } pending || index < 0 || index >= pending.Count || !ReferenceEquals(pending[index], promise))
            return false;

        promise.PendingRejectionNumber = 0;
        pending[index] = null;
        _handledPendingRejectionCount++;

        // The list does not keep more removed promises than pending ones: a script that handles its rejections at once does
        // not make it grow
        if (_handledPendingRejectionCount * 2 >= pending.Count)
        {
            pending.RemoveAll(static item => item is null);
            for (var i = 0; i < pending.Count; i++)
            {
                pending[i]!.PendingRejectionNumber = i + 1;
            }

            _handledPendingRejectionCount = 0;
        }

        return true;
    }

    /// <summary>Reports the promises that are still rejected without a handler (at the end of <see cref="RunJobs"/>).</summary>
    private void NotifyUnhandledRejections()
    {
        if (_pendingRejections is not { Count: > 0 } pending)
            return;

        var promises = pending.ToArray();
        pending.Clear();
        _handledPendingRejectionCount = 0;
        foreach (var promise in promises)
        {
            if (promise is null || promise.IsHandled)
                continue;

            (_reportedRejections ??= []).AddOrUpdate(promise, value: null!);
            UnhandledRejection?.Invoke(this, new JsPromiseRejectionEventArgs(promise, promise.Result));
        }
    }

    private sealed class PromiseTaskSource(JsEngine engine) : TaskCompletionSource<JsValue>(TaskCreationOptions.RunContinuationsAsynchronously)
    {
        /// <summary>Cancels the task when the promise has not settled it: a later rejection is not an unobserved exception.</summary>
        public void Abandon()
        {
            if (Task.IsCompleted)
                return;

            Remove();
            TrySetCanceled();
        }

        private void Remove()
        {
            lock (engine._pendingTasksLock)
            {
                engine._pendingTasks?.Remove(this);
            }
        }

        public void Complete(JsValue value, JsException? exception)
        {
            Remove();

            if (exception is null)
            {
                TrySetResult(value);
            }
            else
            {
                TrySetException(exception);
            }
        }
    }
}

/// <summary>The arguments of <see cref="JsEngine.UnhandledRejection"/> and <see cref="JsEngine.RejectionHandled"/>.</summary>
public sealed class JsPromiseRejectionEventArgs : EventArgs
{
    internal JsPromiseRejectionEventArgs(JsObject promise, JsValue reason)
    {
        Promise = promise;
        Reason = reason;
    }

    /// <summary>Gets the rejected promise.</summary>
    public JsObject Promise { get; }

    /// <summary>Gets the rejection reason of the promise.</summary>
    public JsValue Reason { get; }
}

// The promises of the .NET tasks
public sealed partial class JsRealm
{
    /// <summary>
    /// Creates a promise of the realm that settles when the task completes: it is fulfilled with undefined, or rejected
    /// (see <see cref="CreatePromise{T}(Task{T}, Func{T, JsValue})"/>).
    /// </summary>
    public JsObject CreatePromise(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return CreatePromiseCore(task, static _ => JsValue.Undefined);
    }

    /// <summary>
    /// Creates a promise of the realm that settles when the task completes (see <see cref="CreatePromise{T}(Task{T}, Func{T, JsValue})"/>).
    /// The value of the task must not be an object created out of the thread of the engine: use
    /// <see cref="CreatePromise{T}(Task{T}, Func{T, JsValue})"/> to create it when the promise settles.
    /// </summary>
    public JsObject CreatePromise(Task<JsValue> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return CreatePromiseCore(task, static task => ((Task<JsValue>)task).Result);
    }

    /// <summary>
    /// Creates a promise of the realm that settles when the task completes. The task can complete on any thread: the
    /// engine settles the promise on its own thread, as work posted by <see cref="JsEngine.Post"/>, so the host runs the
    /// jobs (<see cref="JsEngine.RunJobs"/>, or <see cref="JsEngine.RunUntilSettledAsync(JsValue, CancellationToken)"/>). The promise is:
    /// <list type="bullet">
    /// <item><description>fulfilled with the result converted by <paramref name="convertResult"/>, which runs on the thread of the engine (it can create objects);</description></item>
    /// <item><description>rejected with the value of a <see cref="JsException"/> thrown by the task or by <paramref name="convertResult"/>;</description></item>
    /// <item><description>rejected with an <c>Error</c> whose message is the message of any other exception thrown by the task, or of the <see cref="OperationCanceledException"/> of a canceled task.</description></item>
    /// </list>
    /// Another exception thrown by <paramref name="convertResult"/> is a failure of the host, as an exception thrown by a
    /// .NET function: it comes out of <see cref="JsEngine.RunJobs"/> (or of this method, when the task is already completed),
    /// and the promise is rejected with an <c>Error</c>, so that the code that waits for it does not wait forever.
    /// When the engine is disposed before the task completes, the promise stays pending.
    /// </summary>
    public JsObject CreatePromise<T>(Task<T> task, Func<T, JsValue> convertResult)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(convertResult);
        return CreatePromiseCore(task, task => convertResult(((Task<T>)task).Result));
    }

    private JsPromise CreatePromiseCore(Task task, Func<Task, JsValue> getResult)
    {
        using var scope = Engine.Enter();
        var capability = PromiseCapability.CreateIntrinsic(this);
        if (task.IsCompleted)
        {
            // An exception goes to the caller: the promise is not returned
            Settle(capability, task, getResult);
        }
        else
        {
            _ = task.ContinueWith(
                completed => Engine.Post(() => SettlePosted(capability, completed, getResult), this),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return (JsPromise)capability.Promise;
    }

    private void SettlePosted(PromiseCapability capability, Task task, Func<Task, JsValue> getResult)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo failure;
        try
        {
            Settle(capability, task, getResult);
            return;
        }
        catch (Exception exception)
        {
            failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
        }

        // The script already has the promise: it is rejected before the exception goes to the host, as the promise of an
        // async function. The conversion, or the "then" getter of its result, failed: nothing else can settle it
        var promise = (JsPromise)capability.Promise;
        if (promise.State is PromiseState.Pending)
        {
            promise.Reject(Interpreter.JsInterpreter.CreateAbortError(this, failure.SourceException));
        }

        failure.Throw();
    }

    private void Settle(PromiseCapability capability, Task task, Func<Task, JsValue> getResult)
    {
        JsValue result;
        try
        {
            if (!task.IsCompletedSuccessfully)
            {
                var exception = task.IsCanceled ? new TaskCanceledException(task) : task.Exception!.InnerExceptions.Count == 1 ? task.Exception.InnerException! : task.Exception;
                capability.Reject(exception is JsException jsException ? jsException.Value : new JsValue(CreateError(ErrorType.Error, exception.Message)));
                return;
            }

            result = getResult(task);
            if (Engine.IsForeign(result))
            {
                // The object would give the scripts access to the other engine
                JsObject.ThrowForeignObject();
            }
        }
        catch (JsException exception)
        {
            capability.Reject(exception.Value);
            return;
        }

        capability.Resolve(result);
    }
}
