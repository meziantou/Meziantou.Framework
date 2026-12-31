using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The workers of a grid that is decoded by several of them (<see cref="HeifGridTiles.Decode"/>): the calling thread and
/// threads of the pool, which run jobs (the tiles to decode), the turn (what one worker does at a time, in the order of
/// the tiles), and the items of the operations of the turn (the copy of tiles, the conversion of rows). A worker that finishes
/// something takes the next thing to do, so that no worker waits for the slowest tile of a batch.
/// </summary>
/// <remarks>
/// The turn has priority over the jobs: the memory of the decoded tiles is released as soon as possible. It moves from a
/// worker to another one, but the lock orders its steps: what only the turn uses does not need to be thread-safe. A thread of
/// the pool that finds nothing to do ends, so that none is blocked, and the calling thread runs what the pool does not start.
/// </remarks>
internal sealed class HeifGridWorkers
{
    private readonly object _lock = new();
    private readonly Queue<Job> _jobs = new();
    private readonly int _maxPoolWorkers;
    private Operation? _operation;
    private int _poolWorkers;
    private int _runningJobs;
    private int _waitingThreads;
    private Func<bool>? _canTakeTurn;
    private Action? _takeTurn;
    private bool _isTurnTaken;
    private ExceptionDispatchInfo? _failure;

    /// <summary>Creates the workers of a grid.</summary>
    /// <param name="maxDegreeOfParallelism">The largest number of threads that run at once, the calling thread included.</param>
    public HeifGridWorkers(int maxDegreeOfParallelism)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, 1);
        MaxDegreeOfParallelism = maxDegreeOfParallelism;
        _maxPoolWorkers = maxDegreeOfParallelism - 1;
    }

    /// <summary>Gets the largest number of threads that run at once, the calling thread included.</summary>
    public int MaxDegreeOfParallelism { get; }

    /// <summary>Gets or sets the callback that releases the memory of the tiles that are decoded ahead (<see cref="Allocate{T}"/>).</summary>
    internal Action? ReleaseTilesAhead { get; set; }

    /// <summary>Gets or sets the callback that copies the decoded tiles that wait for it (<see cref="HeifPendingTiles{T}"/>), and releases them.</summary>
    internal Action? CopyPendingTiles { get; set; }

    /// <summary>
    /// Gets a value indicating whether the memory of the workers exceeded the live-allocation limit: the other tiles are
    /// decoded, and copied, one by one.
    /// </summary>
    public bool IsSequential { get; private set; }

    /// <summary>
    /// Stops the jobs, and copies and releases the tiles that wait for it, to use the memory of one worker from now on.
    /// Called in turn.
    /// </summary>
    public void SwitchToSequential()
    {
        Stop();
        IsSequential = true;
        CopyPendingTiles?.Invoke();
    }

    /// <summary>
    /// Runs the turns and the jobs that they add, until there is none left. The exception of a turn stops the jobs, and is
    /// thrown once no worker runs any more.
    /// </summary>
    /// <param name="canTakeTurn">Whether there is something to do in turn. It is called under the lock, when no worker has the turn.</param>
    /// <param name="takeTurn">Does what can be done in turn, on one worker at a time.</param>
    public void Run(Func<bool> canTakeTurn, Action takeTurn)
    {
        ArgumentNullException.ThrowIfNull(canTakeTurn);
        ArgumentNullException.ThrowIfNull(takeTurn);
        lock (_lock)
        {
            _canTakeTurn = canTakeTurn;
            _takeTurn = takeTurn;
        }

        while (true)
        {
            if (TryRunNext())
                continue;

            lock (_lock)
            {
                if (HasWork())
                    continue;

                if (!_isTurnTaken && _runningJobs is 0)
                {
                    _canTakeTurn = null;
                    _takeTurn = null;
                    break;
                }

                Wait();
            }
        }

        var failure = _failure;
        _failure = null;
        failure?.Throw();
    }

    /// <summary>Adds a job, which a worker runs after the ones that were added before it. Called in turn.</summary>
    public void Add(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        lock (_lock)
        {
            _jobs.Enqueue(job);
            StartPoolWorkers(1);
            WakeThreads();
        }
    }

    /// <summary>Removes the jobs that no worker has started, and waits for the other ones. Called in turn.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _jobs.Clear();
            while (_runningJobs > 0)
            {
                Wait();
            }
        }
    }

    /// <summary>
    /// Runs the items of an operation, as <see cref="RowBands.RunParallelInItemOrder"/> does: this thread takes the items, and
    /// so do the workers once their tile is decoded. The exception is the one of the first item that failed (a cancellation
    /// first). Called in turn, or when no job runs.
    /// </summary>
    /// <param name="items">The number of items.</param>
    /// <param name="workers">The largest number of workers of the operation.</param>
    /// <param name="item">Runs the item of the first argument on the worker of the second one, whose scratch it can use.</param>
    public void RunInItemOrder(int items, int workers, Action<int, int> item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (items <= 0)
            return;

        var operation = new Operation(items, Math.Min(workers, items), item);
        if (operation.MaxWorkers > 1)
        {
            lock (_lock)
            {
                _operation = operation;
                StartPoolWorkers(operation.MaxWorkers - 1);
                WakeThreads();
            }
        }

        operation.RunItems(worker: 0);
        lock (_lock)
        {
            _operation = null;
            while (operation.OtherRunningWorkers > 0)
            {
                Wait();
            }
        }

        operation.ThrowFailure();
    }

    /// <summary>
    /// Allocates, in turn, memory that a sequential decoding needs too. When it exceeds the live-allocation limit, the tiles
    /// that are decoded ahead are released, to be decoded again later: they never fail a file that one worker decodes.
    /// </summary>
    public T Allocate<T>(Func<T> allocate)
    {
        ArgumentNullException.ThrowIfNull(allocate);
        try
        {
            return allocate();
        }
        catch (ImageResourceLimitException) when (ReleaseTilesAhead is not null)
        {
            ReleaseTilesAhead();
            return allocate();
        }
    }

    // Under the lock
    private void StartPoolWorkers(int count)
    {
        // The threads of the pool do not run while the only thread of the browser decodes: it runs everything
        if (OperatingSystem.IsBrowser())
            return;

        for (; count > 0 && _poolWorkers < _maxPoolWorkers; count--)
        {
            _poolWorkers++;
            ThreadPool.QueueUserWorkItem(static workers => workers.RunPoolWorker(), this, preferLocal: false);
        }
    }

    private void RunPoolWorker()
    {
        while (TryRunNext())
        {
        }

        // Something may have been added since
        lock (_lock)
        {
            _poolWorkers--;
            if (HasWork())
            {
                StartPoolWorkers(1);
            }
        }
    }

    // Under the lock
    private bool HasWork() => HasOperationItems() || CanTakeTurn() || _jobs.Count > 0;

    // Under the lock
    private bool HasOperationItems() => _operation is { HasItems: true } operation && operation.StartedWorkers < operation.MaxWorkers;

    // Under the lock
    private bool CanTakeTurn() => !_isTurnTaken && _canTakeTurn is not null && _canTakeTurn();

    // Runs the items of the operation, the turn or the next job
    private bool TryRunNext()
    {
        Operation? operation = null;
        Job? job = null;
        Action? turn = null;
        var worker = 0;
        lock (_lock)
        {
            if (HasOperationItems())
            {
                operation = _operation!;
                worker = operation.StartedWorkers++;
                operation.OtherRunningWorkers++;
            }
            else if (CanTakeTurn())
            {
                turn = _takeTurn!;
                _isTurnTaken = true;
            }
            else if (_jobs.TryDequeue(out job))
            {
                _runningJobs++;
            }
            else
            {
                return false;
            }
        }

        if (operation is not null)
        {
            operation.RunItems(worker);
            lock (_lock)
            {
                operation.OtherRunningWorkers--;
                WakeThreads();
            }
        }
        else if (turn is not null)
        {
            ExceptionDispatchInfo? failure = null;
            try
            {
                turn();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }

            lock (_lock)
            {
                if (failure is not null)
                {
                    _failure = failure;
                    _jobs.Clear();
                    _canTakeTurn = null;
                }

                _isTurnTaken = false;
                WakeThreads();
            }
        }
        else
        {
            job!.Run();
            lock (_lock)
            {
                job.IsCompleted = true;
                _runningJobs--;
                WakeThreads();
            }
        }

        return true;
    }

    // Under the lock, which is released while the thread waits
    private void Wait()
    {
        if (OperatingSystem.IsBrowser())
            throw new UnreachableException();

        _waitingThreads++;
        Monitor.Wait(_lock);
        _waitingThreads--;
    }

    // Under the lock
    private void WakeThreads()
    {
        if (_waitingThreads > 0)
        {
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>Something that a worker runs once.</summary>
    internal abstract class Job
    {
        private volatile bool _isCompleted;

        /// <summary>Gets or sets a value indicating whether the job is done: the turn can use its result.</summary>
        public bool IsCompleted
        {
            get => _isCompleted;
            set => _isCompleted = value;
        }

        /// <summary>Runs the job. It does not throw: it keeps its error.</summary>
        public abstract void Run();
    }

    // The items of a call of RunInItemOrder
    private sealed class Operation(int items, int maxWorkers, Action<int, int> item)
    {
        private readonly Exception?[] _failures = new Exception?[items];
        private int _next = -1;

        public int MaxWorkers { get; } = maxWorkers;

        // The thread that starts the operation is the worker 0. The two counts are read and written under the lock
        public int StartedWorkers { get; set; } = 1;

        public int OtherRunningWorkers { get; set; }

        public bool HasItems => Volatile.Read(ref _next) < _failures.Length - 1;

        public void RunItems(int worker)
        {
            int index;
            while ((index = Interlocked.Increment(ref _next)) < _failures.Length)
            {
                try
                {
                    item(index, worker);
                }
                catch (Exception exception)
                {
                    _failures[index] = exception;
                }
            }
        }

        public void ThrowFailure()
        {
            var failure = Array.Find(_failures, e => e is OperationCanceledException) ?? Array.Find(_failures, e => e is not null);
            if (failure is not null)
            {
                ExceptionDispatchInfo.Throw(failure);
            }
        }
    }
}
