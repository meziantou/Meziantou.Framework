using System.Diagnostics;

namespace Meziantou.Framework.JavaScriptEngine;

// The interrupt requests of the other threads: a timer (the timeouts) and the cancellation tokens make the running script
// check its limits at its next interrupt point, instead of InterruptCheckInterval points later. Between two points, a
// script runs one operation: 1,024 calls of an expensive built-in function could run for minutes.
//
// The running code only compares its counters with the thresholds of the next checks, as it does without a request: the other
// thread lowers the thresholds. It writes the request first, and the thread of the engine reads the request after it writes a
// threshold, so a request is never lost. The threshold is a long that a 32-bit process may read while it is written, but 0
// makes each half smaller: the script checks its limits too early at worst, and the check itself is exact.
public sealed partial class JsEngine
{
    // The longest delay of a timer (about 49 days)
    private const long MaxTimerMilliseconds = uint.MaxValue - 1L;

    private volatile bool _interruptRequested;

    // The state of the callbacks: a timer or a token that lives longer than the engine does not keep it alive. Null while
    // nothing can request an interrupt.
    private WeakReference<JsEngine>? _interruptTarget;

    private TokenInterrupt? _tokenInterrupt;

    // One timer is shared by the entries, because arming a timer costs more than a small entry (a promise job): an entry that
    // starts while the timer is armed leaves it as is. It fires before the end of the entry, which arms it again for the time
    // left. An idle engine has no timer once it fired.
    private Timer? _interruptTimer;

    // The timestamp when the timer fires, or long.MaxValue when it is not armed (also written by the callback of the timer)
    private long _interruptTimerDue = long.MaxValue;

    /// <summary>Makes the running script check its limits at its next interrupt point. It can be called from any thread.</summary>
    private void RequestInterrupt()
    {
        _interruptRequested = true;
        Volatile.Write(ref _nextInterruptCheck, 0);
        Volatile.Write(ref _nextWorkCheck, 0);
    }

    private static void RequestInterrupt(object? target)
    {
        if (((WeakReference<JsEngine>)target!).TryGetTarget(out var engine))
        {
            engine.RequestInterrupt();
        }
    }

    private static void OnInterruptTimer(object? target)
    {
        if (((WeakReference<JsEngine>)target!).TryGetTarget(out var engine))
        {
            Volatile.Write(ref engine._interruptTimerDue, long.MaxValue);
            engine.RequestInterrupt();
        }
    }

    /// <summary>Clears the request before a check of the limits: a request made from now on is for the next check.</summary>
    private void ClearInterruptRequest()
    {
        if (_interruptRequested)
        {
            // The limits must not be read before the request is cleared
            Interlocked.Exchange(ref _interruptRequested, false);
        }
    }

    /// <summary>Schedules the interrupts of the limits of the running entry: the token and the timeouts.</summary>
    private void ScheduleInterrupts(JsEngineOptions options)
    {
        var token = options.CancellationToken;
        if (token != (_tokenInterrupt?.Token ?? CancellationToken.None))
        {
            _tokenInterrupt?.Dispose();
            _tokenInterrupt = token.CanBeCanceled ? new TokenInterrupt(RegisterInterrupt(token), token) : null;
        }

        if (options.Timeout is { } timeout && _executionStart != 0)
        {
            ScheduleTimer(_executionStart, timeout);
        }

        foreach (var scope in _executionScopes)
        {
            if (scope.Limits.Timeout is { } scopeTimeout)
            {
                ScheduleTimer(scope.StartTimestamp, scopeTimeout);
            }
        }
    }

    /// <summary>Requests an interrupt when a token is canceled, until the registration is disposed.</summary>
    private CancellationTokenRegistration RegisterInterrupt(CancellationToken token)
    {
        return token.UnsafeRegister(RequestInterrupt, _interruptTarget ??= new WeakReference<JsEngine>(this));
    }

    /// <summary>Arms the timer for the end of a timeout, unless it is armed to fire before.</summary>
    private void ScheduleTimer(long start, TimeSpan timeout)
    {
        var maxTicks = MaxTimerMilliseconds / 1000 * Stopwatch.Frequency;
        var ticks = timeout.TotalSeconds * Stopwatch.Frequency;
        var due = start + (ticks < maxTicks ? (long)ticks : maxTicks);
        if (Volatile.Read(ref _interruptTimerDue) > due)
        {
            ArmTimer(due);
        }
    }

    private void ArmTimer(long due)
    {
        // The time already elapsed: the next interrupt point stops the script
        var remaining = due - Stopwatch.GetTimestamp();
        if (remaining <= 0)
        {
            RequestInterrupt();
            return;
        }

        // The only thread of the browser runs the script: the limits are only checked by the counters
        if (OperatingSystem.IsBrowser())
            return;

        var timer = _interruptTimer ??= CreateInterruptTimer();

        // The timer can fire at once: its callback writes the field after it
        Volatile.Write(ref _interruptTimerDue, due);
        timer.Change((long)Math.Ceiling(remaining * 1000d / Stopwatch.Frequency), Timeout.Infinite);
    }

    private Timer CreateInterruptTimer()
    {
        var target = _interruptTarget ??= new WeakReference<JsEngine>(this);
        if (ExecutionContext.IsFlowSuppressed())
            return new Timer(OnInterruptTimer, target, Timeout.Infinite, Timeout.Infinite);

        // The timer does not keep the asynchronous context of the first entry
        using (ExecutionContext.SuppressFlow())
        {
            return new Timer(OnInterruptTimer, target, Timeout.Infinite, Timeout.Infinite);
        }
    }

    /// <summary>
    /// Releases the timer and the registration of the token. The engine can be disposed while a script runs (by the script, or
    /// by another thread): the script checks its limits at its next interrupt point, which creates them again.
    /// </summary>
    private void DisposeInterrupts()
    {
        Interlocked.Exchange(ref _interruptTimer, value: null)?.Dispose();
        Volatile.Write(ref _interruptTimerDue, long.MaxValue);
        Interlocked.Exchange(ref _tokenInterrupt, value: null)?.Dispose();
        RequestInterrupt();
    }

    /// <summary>
    /// The registration of the engine in the token of its options. It is kept from one entry to the next, so an engine that is
    /// not disposed releases it when it is collected: the token can live as long as the application.
    /// </summary>
    private sealed class TokenInterrupt(CancellationTokenRegistration registration, CancellationToken token) : IDisposable
    {
#pragma warning disable MA0055 // The host may not dispose the engine: the token must not keep the registration of a collected engine
        ~TokenInterrupt() => registration.Unregister();
#pragma warning restore MA0055

        public CancellationToken Token => token;

        public void Dispose()
        {
            // The callback only writes fields: there is no need to wait for it
            registration.Unregister();
            GC.SuppressFinalize(this);
        }
    }
}
