namespace Meziantou.Framework;

/// <summary>Runs an action at most once per interval, with the arguments of the last call.</summary>
/// <typeparam name="TArgs">The arguments of the action.</typeparam>
internal sealed class ThrottledAction<TArgs>(Action<TArgs> action, TimeSpan interval, TimeProvider timeProvider, Action<Exception>? onError) : DelayedAction<TArgs>(action, interval, timeProvider, onError)
{
    // The timer is started or the action is running
    private bool _active;

    public override void Invoke(TArgs args)
    {
        lock (SyncRoot)
        {
            SetPendingCall(args);

            // When the action is running, the timer is started once it ends, so the runs do not overlap
            if (_active)
                return;

            StartTimer();
            _active = true;
        }
    }

    protected override void OnTimer()
    {
        PendingCall call;
        lock (SyncRoot)
        {
            if (!TryTakePendingCall(out call))
                return;
        }

        try
        {
            Run(call);
        }
        finally
        {
            // In a finally, so an action that throws does not stall the throttle forever
            lock (SyncRoot)
            {
                _active = HasPendingCall;
                if (_active)
                {
                    StartTimer();
                }
            }
        }
    }
}
