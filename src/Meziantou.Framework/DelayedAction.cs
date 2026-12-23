using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>The behavior shared by <see cref="ThrottleExtensions"/> and <see cref="DebounceExtensions"/>: an action that a timer runs with the arguments of the last call.</summary>
/// <typeparam name="TArgs">The arguments of the action.</typeparam>
internal abstract class DelayedAction<TArgs>
{
    // The maximum due time of a timer
    private const long MaxIntervalInMilliseconds = uint.MaxValue - 1;

    private readonly Action<TArgs> _action;
    private readonly TimeSpan _interval;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Exception>? _onError;
    private ITimer? _timer;
    private PendingCall _pendingCall;

    protected DelayedAction(Action<TArgs> action, TimeSpan interval, TimeProvider timeProvider, Action<Exception>? onError)
    {
        // The same check as the timers, where -1 millisecond is Timeout.InfiniteTimeSpan. Without it, the first call would throw.
        var milliseconds = (long)interval.TotalMilliseconds;
        ArgumentOutOfRangeException.ThrowIfLessThan(milliseconds, Timeout.Infinite, nameof(interval));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, MaxIntervalInMilliseconds, nameof(interval));

        _action = action;
        _interval = interval;
        _timeProvider = timeProvider;
        _onError = onError;
    }

    /// <summary>The scheduling decisions are made under this lock, so they are never made against a stale value.</summary>
    protected Lock SyncRoot { get; } = new();

    /// <summary>Indicates whether a call was made since the last call to <see cref="TryTakePendingCall"/>. Must be read under the lock.</summary>
    protected bool HasPendingCall => _pendingCall.HasValue;

    public abstract void Invoke(TArgs args);

    protected abstract void OnTimer();

    /// <summary>Replaces the arguments of the previous call. Must be called under the lock.</summary>
    protected void SetPendingCall(TArgs args)
    {
        _pendingCall = new PendingCall(args, ExecutionContext.Capture());
    }

    /// <summary>
    /// Gets the last call, and forgets it: the delegate lives as long as its owner, so keeping the arguments and the execution
    /// context of the last call would keep them alive long after the action used them. Must be called under the lock.
    /// </summary>
    protected bool TryTakePendingCall(out PendingCall call)
    {
        call = _pendingCall;
        _pendingCall = default;
        return call.HasValue;
    }

    /// <summary>Starts the timer, or restarts it when it is running. Must be called under the lock.</summary>
    protected void StartTimer()
    {
        // A single timer is reused, instead of allocating a delay and a continuation for each call
        _timer ??= CreateTimer();
        _timer.Change(_interval, Timeout.InfiniteTimeSpan);
    }

    protected void Run(PendingCall call)
    {
        // The context is null when the caller suppressed its flow
        if (call.ExecutionContext is null)
        {
            RunCore(call.Args);
        }
        else
        {
            ExecutionContext.Run(call.ExecutionContext, _ => RunCore(call.Args), state: null);
        }
    }

    private void RunCore(TArgs args)
    {
        try
        {
            _action(args);
        }
        catch (Exception ex) when (_onError is not null)
        {
            _onError(ex);
        }
    }

    // A timer captures the execution context of its creator, which is the first call. The action must not run in this
    // context, which would also stay alive as long as the timer.
    private ITimer CreateTimer()
    {
        if (ExecutionContext.IsFlowSuppressed())
            return CreateTimerCore();

        using (ExecutionContext.SuppressFlow())
        {
            return CreateTimerCore();
        }

        ITimer CreateTimerCore() => _timeProvider.CreateTimer(_ => OnTimer(), state: null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    [StructLayout(LayoutKind.Auto)]
    protected readonly struct PendingCall(TArgs args, ExecutionContext? executionContext)
    {
        public bool HasValue { get; } = true;
        public TArgs Args { get; } = args;
        public ExecutionContext? ExecutionContext { get; } = executionContext;
    }
}
