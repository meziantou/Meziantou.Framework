namespace Meziantou.Framework;

/// <summary>Runs an action once the interval has elapsed since the last call, with the arguments of this call.</summary>
/// <typeparam name="TArgs">The arguments of the action.</typeparam>
internal sealed class DebouncedAction<TArgs>(Action<TArgs> action, TimeSpan interval, TimeProvider timeProvider, Action<Exception>? onError) : DelayedAction<TArgs>(action, interval, timeProvider, onError)
{
    public override void Invoke(TArgs args)
    {
        lock (SyncRoot)
        {
            SetPendingCall(args);

            // Restart the countdown so only the last call of a burst fires
            StartTimer();
        }
    }

    protected override void OnTimer()
    {
        PendingCall call;
        lock (SyncRoot)
        {
            // A call that restarts the timer after it fired, but before this callback takes the lock, is consumed
            // by this callback: the timer then fires once more with no pending call.
            if (!TryTakePendingCall(out call))
                return;
        }

        Run(call);
    }
}
