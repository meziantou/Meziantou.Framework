using System.Collections.Concurrent;

namespace Meziantou.Framework.JavaScriptEngine;

// The job queue of the agent (https://tc39.es/ecma262/#sec-jobs) and the [[KeptAlive]] list of the WeakRefs.
public sealed partial class JsEngine
{
    // The generic jobs can be enqueued from any thread: they wait here until RunJobs moves them to the current queue (created
    // by the first one: most engines never get one)
    private ConcurrentQueue<JsJob>? _genericJobInbox;
    private readonly Lock _timeoutJobsLock = new();
    private PriorityQueue<JsJob, (long DueTimestamp, long Sequence)>? _timeoutJobs;
    private long _timeoutJobSequence;
    private JobQueue _jobQueue = new(parent: null);

    // The largest capacity of the list of the kept objects that is used again
    private const int MaxRetainedKeptObjectsCapacity = 1024;
    private List<JsCell>? _keptAlive;

    /// <summary>Gets or sets the host-defined operations (job scheduling, rejection tracking, job callbacks, error reporting).</summary>
    internal JsHost HostHooks { get; set; }

    /// <summary>Gets whether a job is ready to run (a promise job, or a generic job); the timeout jobs whose delay has not elapsed are not counted.</summary>
    internal bool HasPendingJobs => _jobQueue.PromiseJobs.Count > 0 || _jobQueue.Tasks.Count > 0 || Volatile.Read(ref _genericJobInbox) is { IsEmpty: false };

    /// <summary>
    /// Runs the jobs until the queue is empty: the promise jobs first (in the order they were enqueued), then the generic
    /// jobs and the timeout jobs whose delay has elapsed, each followed by the promise jobs it enqueued. The timeout jobs
    /// whose delay has not elapsed stay in the queue.
    /// </summary>
    /// <remarks>
    /// Each job is an entry into JavaScript: the limits of <see cref="JsEngineOptions"/> apply to each job, not to the
    /// whole drain, so jobs that keep enqueuing jobs can run forever. Run the jobs in an execution scope
    /// (<see cref="EnterExecutionScope"/>) to bound the drain as a whole: the jobs are then part of the entry of the scope.
    /// The jobs do not run once the execution is canceled.
    /// Once the queue is empty, it raises <see cref="UnhandledRejection"/> for the promises still rejected without a handler.
    /// </remarks>
    /// <exception cref="JsException">A job threw an exception, and the host does not handle the job errors (the other jobs stay in the queue).</exception>
    /// <exception cref="JsTerminationException">A job was terminated, or the execution is canceled (the other jobs stay in the queue).</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed. When a job disposes the engine, the method returns after the job.</exception>
    public void RunJobs() => RunJobsCore(limits: null);

    /// <summary>
    /// Runs the jobs as <see cref="RunJobs"/> does, until the queue is empty or the host stops them: jobs that keep enqueuing
    /// jobs can run forever.
    /// </summary>
    /// <param name="shouldStop">Called before each job, while the queue is not empty: the job, and the next ones, stay in the queue when it returns true.</param>
    /// <returns>True when the queue is empty; false when <paramref name="shouldStop"/> stopped the jobs.</returns>
    /// <remarks><see cref="UnhandledRejection"/> is not raised when the jobs are stopped: the next call that empties the queue raises it.</remarks>
    /// <exception cref="JsException">A job threw an exception, and the host does not handle the job errors (the other jobs stay in the queue).</exception>
    /// <exception cref="JsTerminationException">A job was terminated, or the execution is canceled (the other jobs stay in the queue).</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed. When a job disposes the engine, the method returns after the job.</exception>
    public bool RunJobsUntil(Func<bool> shouldStop)
    {
        ArgumentNullException.ThrowIfNull(shouldStop);
        return RunJobsCore(limits: null, shouldStop);
    }

    /// <summary><see cref="RunJobsUntil"/>; the limits of <paramref name="limits"/>, if any, apply to the jobs as a whole, in addition to the limits of each job.</summary>
    private bool RunJobsCore(JsExecutionScope? limits, Func<bool>? shouldStop = null)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        using var scope = Enter();
        while (!_isDisposed && HasJobToRun())
        {
            if (shouldStop is not null && shouldStop())
                return false;

            // A job too short to reach an interrupt point still checks the limits of the running entry (an execution
            // scope). The limits are checked before the job is dequeued: a canceled job stays in the queue
            if (limits is not null)
            {
                CheckScopeLimits(limits, additionalBytes: 0);
            }

            if (IsExecuting)
            {
                CheckLimits();
            }
            else if (Options.CancellationToken.IsCancellationRequested)
            {
                throw new JsTerminationException(JsTerminationReason.Canceled, "The script was canceled");
            }

            TryDequeueJob(out var job);
            RunJob(job);
        }

        // The objects kept by the scripts of the execution scope, when no job ran
        ClearKeptObjectsAfterSequence();
        NotifyUnhandledRejections();
        return true;
    }

    /// <summary>Gets the delay until the next timeout job can run (zero when one is due), or null when there is no timeout job.</summary>
    internal TimeSpan? GetDelayUntilNextTimeoutJob()
    {
        lock (_timeoutJobsLock)
        {
            if (_timeoutJobs is null || !_timeoutJobs.TryPeek(out _, out var priority))
                return null;

            var now = Options.TimeProvider.GetTimestamp();
            if (priority.DueTimestamp <= now)
                return TimeSpan.Zero;

            return Options.TimeProvider.GetElapsedTime(now, priority.DueTimestamp);
        }
    }

    /// <summary>
    /// Makes the jobs enqueued from now on go to a new queue, which <see cref="RunJobs"/> runs, until the returned scope
    /// is disposed. The jobs of the outer queue do not run in the meantime. When the scope is disposed, the jobs left in
    /// the nested queue are appended to the outer queue.
    /// </summary>
    private NestedJobQueueScope EnterNestedJobQueueCore()
    {
        var queue = new JobQueue(_jobQueue);
        _jobQueue = queue;
        return new NestedJobQueueScope(this, queue);
    }

    /// <summary>HostEnqueuePromiseJob(job, realm)</summary>
    internal void EnqueuePromiseJob(JsJobAction action, object? state, JsValue argument, JsRealm? realm) => HostHooks.EnqueuePromiseJob(this, new JsJob(action, state, argument, realm));

    /// <summary>HostEnqueueGenericJob(job, realm): it can be called from any thread.</summary>
    internal void EnqueueGenericJob(JsJobAction action, object? state, JsValue argument, JsRealm realm) => HostHooks.EnqueueGenericJob(this, new JsHostJob(this, new JsJob(action, state, argument, realm)));

    /// <summary>HostEnqueueTimeoutJob(timeoutJob, realm, milliseconds)</summary>
    internal void EnqueueTimeoutJob(JsJobAction action, object? state, JsValue argument, JsRealm realm, TimeSpan delay) => HostHooks.EnqueueTimeoutJob(this, new JsHostJob(this, new JsJob(action, state, argument, realm)), delay);

    /// <summary>The default implementation of HostEnqueuePromiseJob: adds the job to the current job queue.</summary>
    internal void EnqueuePromiseJobCore(in JsJob job) => _jobQueue.PromiseJobs.Enqueue(job);

    /// <summary>The default implementation of HostEnqueueGenericJob (thread-safe).</summary>
    internal void EnqueueGenericJobCore(in JsJob job)
    {
        var inbox = Volatile.Read(ref _genericJobInbox);
        if (inbox is null)
        {
            Interlocked.CompareExchange(ref _genericJobInbox, new ConcurrentQueue<JsJob>(), comparand: null);
            inbox = _genericJobInbox;
        }

        inbox.Enqueue(job);
        SignalJobs();
    }

    /// <summary>The default implementation of HostEnqueueTimeoutJob: the job runs from <see cref="RunJobs"/> once the delay has elapsed.</summary>
    internal void EnqueueTimeoutJobCore(in JsJob job, TimeSpan delay)
    {
        var timeProvider = Options.TimeProvider;
        var ticks = delay <= TimeSpan.Zero ? 0 : (long)Math.Min(delay.TotalSeconds * timeProvider.TimestampFrequency, long.MaxValue / 2);
        var due = timeProvider.GetTimestamp() + ticks;
        lock (_timeoutJobsLock)
        {
            _timeoutJobs ??= new PriorityQueue<JsJob, (long, long)>();
            _timeoutJobs.Enqueue(job, (due, _timeoutJobSequence++));
        }

        SignalJobs();
    }

    /// <summary>HostMakeJobCallback(callback)</summary>
    internal JsJobCallback MakeJobCallback(JsObject callback) => HostHooks.MakeJobCallback(this, callback);

    /// <summary>HostCallJobCallback(jobCallback, V, argumentsList)</summary>
    internal JsValue CallJobCallback(in JsJobCallback jobCallback, JsValue thisValue, ReadOnlySpan<JsValue> arguments) => HostHooks.CallJobCallback(this, jobCallback, thisValue, arguments);

    /// <summary>HostMakeJobCallback for a handler created by the engine (see <see cref="JsHost.MakeContinuationHostDefined"/>).</summary>
    internal object? MakeContinuationHostDefined() => HostHooks.MakeContinuationHostDefined(this);

    /// <summary>HostPromiseRejectionTracker(promise, operation)</summary>
    internal void TrackPromiseRejection(JsPromise promise, JsPromiseRejectionOperation operation)
    {
        TrackUnhandledRejection(promise, operation);
        HostHooks.PromiseRejectionTracker(this, promise, operation);
    }

    /// <summary>AddToKeptObjects(value): keeps the target of a WeakRef alive until <see cref="ClearKeptObjects"/>.</summary>
    internal void AddToKeptObjects(JsCell value) => (_keptAlive ??= []).Add(value);

    /// <summary>Gets the number of calls of <see cref="ClearKeptObjects"/> that cleared the list: a target added since then is still kept.</summary>
    internal int KeptObjectsVersion { get; private set; }

    /// <summary>ClearKeptObjects()</summary>
    private void ClearKeptObjects()
    {
        if (_keptAlive is not { Count: > 0 } keptAlive)
            return;

        KeptObjectsVersion++;
        keptAlive.Clear();
        if (keptAlive.Capacity > MaxRetainedKeptObjectsCapacity)
        {
            _keptAlive = null;
        }
    }

    /// <summary>
    /// Calls <see cref="ClearKeptObjects"/> when a synchronous sequence of executions is complete: no code runs, and the
    /// promise jobs enqueued by the script or by the job have run. As in the browsers, a target that a WeakRef returned
    /// stays alive in the promise jobs that follow.
    /// </summary>
    private void ClearKeptObjectsAfterSequence()
    {
        if (_keptAlive is not { Count: > 0 })
            return;

        // The entries of the execution scopes do not run code themselves
        if (_frames.Count > 0 || _hostEntryDepth > _executionScopes.Count - _operationScopeCount)
            return;

        for (var queue = _jobQueue; queue is not null; queue = queue.Parent)
        {
            if (queue.PromiseJobs.Count > 0)
                return;
        }

        ClearKeptObjects();
    }

    private bool TryDequeueJob(out JsJob job)
    {
        var queue = _jobQueue;
        if (queue.PromiseJobs.TryDequeue(out job))
            return true;

        MoveReadyTasks(queue);
        return queue.Tasks.TryDequeue(out job);
    }

    /// <summary>Gets whether a job can run now (<see cref="TryDequeueJob"/> returns it).</summary>
    private bool HasJobToRun()
    {
        var queue = _jobQueue;
        if (queue.PromiseJobs.Count > 0)
            return true;

        MoveReadyTasks(queue);
        return queue.Tasks.Count > 0;
    }

    /// <summary>Moves the generic jobs and the timeout jobs whose delay has elapsed to the tasks, when no task is ready.</summary>
    private void MoveReadyTasks(JobQueue queue)
    {
        if (queue.Tasks.Count == 0)
        {
            if (Volatile.Read(ref _genericJobInbox) is { } inbox)
            {
                while (inbox.TryDequeue(out var genericJob))
                {
                    queue.Tasks.Enqueue(genericJob);
                }
            }

            EnqueueDueTimeoutJobs(queue);
        }
    }

    private void EnqueueDueTimeoutJobs(JobQueue queue)
    {
        lock (_timeoutJobsLock)
        {
            if (_timeoutJobs is null || _timeoutJobs.Count == 0)
                return;

            var now = Options.TimeProvider.GetTimestamp();
            while (_timeoutJobs.TryPeek(out _, out var priority) && priority.DueTimestamp <= now)
            {
                queue.Tasks.Enqueue(_timeoutJobs.Dequeue());
            }
        }
    }

    internal void RunJob(in JsJob job)
    {
        RunJobEntry(job);
        ClearKeptObjectsAfterSequence();
    }

    private void RunJobEntry(in JsJob job)
    {
        // A job is an entry into JavaScript, unless it runs in an execution scope or from a running script
        using var entry = EnterHostEntry();
        var previousRealm = CurrentRealm;
        if (job.Realm is not null)
        {
            SwitchRealm(job.Realm);
        }

        try
        {
            job.Action(job.State, job.Argument);
        }
        catch (JsException exception)
        {
            SwitchRealm(previousRealm);
            HostHooks.ReportJobException(this, exception);
        }
        finally
        {
            SwitchRealm(previousRealm);
        }
    }

    private sealed class JobQueue(JobQueue? parent)
    {
        public JobQueue? Parent { get; } = parent;

        public Queue<JsJob> PromiseJobs { get; } = new();

        // The generic jobs and the timeout jobs whose delay has elapsed
        public Queue<JsJob> Tasks { get; } = new();
    }

    private sealed class NestedJobQueueScope(JsEngine engine, JobQueue queue) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            if (!ReferenceEquals(engine._jobQueue, queue))
                throw new InvalidOperationException("The nested job queues must be exited in the reverse order they were entered");

            _disposed = true;
            var parent = queue.Parent!;
            while (queue.PromiseJobs.TryDequeue(out var job))
            {
                parent.PromiseJobs.Enqueue(job);
            }

            while (queue.Tasks.TryDequeue(out var job))
            {
                parent.Tasks.Enqueue(job);
            }

            engine._jobQueue = parent;
        }
    }
}
