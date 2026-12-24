using System.Diagnostics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The thread that runs the timers of the interruptions of all the runtimes of the process. The callbacks of
/// <see cref="Timer"/> need a free thread of the thread pool: they would not run when the code to interrupt uses all these
/// threads. The thread sleeps between the intervals, and ends when no timer runs for a while.
/// </summary>
internal static class InterruptionThread
{
    /// <summary>The time that the thread waits for a new timer before it ends: the applications that create a store for each operation do not create a thread for each store.</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(10);

    private static readonly object SyncRoot = new();
    private static readonly List<InterruptionTimer> Timers = [];
    private static bool s_isRunning;

    /// <summary>Starts a timer, or returns false when the platform cannot create the thread.</summary>
    public static bool TryAdd(InterruptionTimer timer)
    {
        if (OperatingSystem.IsBrowser())
            return false;

        lock (SyncRoot)
        {
            if (!s_isRunning)
            {
                // The thread does not keep the asynchronous locals of the caller that starts it
                var thread = new Thread(Run) { IsBackground = true, Name = "WasmEngine interruptions", Priority = ThreadPriority.AboveNormal };
                try
                {
                    thread.UnsafeStart();
                }
                catch (Exception ex) when (ex is PlatformNotSupportedException or ThreadStartException or OutOfMemoryException)
                {
                    return false;
                }

                s_isRunning = true;
            }

            timer.NextTick = Stopwatch.GetTimestamp() + timer.Interval;
            Timers.Add(timer);
            Monitor.Pulse(SyncRoot);
            return true;
        }
    }

    public static void Remove(InterruptionTimer timer)
    {
        lock (SyncRoot)
        {
            Timers.Remove(timer);
        }
    }

    private static void Run()
    {
        var elapsed = new List<InterruptionTimer>();
        while (WaitForTimers(elapsed))
        {
            // The lock is released: a timer takes its lock, and then the one of the thread to stop
            foreach (var timer in elapsed)
            {
                timer.Tick();
            }

            // The thread does not keep the timers of the runtimes that are not used anymore
            elapsed.Clear();
        }
    }

    /// <summary>Waits until the interval of a timer elapses, and adds these timers to a list. Returns false when no timer runs for a while: the thread ends.</summary>
    private static bool WaitForTimers(List<InterruptionTimer> elapsed)
    {
        Debug.Assert(!OperatingSystem.IsBrowser(), "The platform has no threads");
        lock (SyncRoot)
        {
            while (true)
            {
                if (Timers.Count == 0)
                {
                    if (!WaitForPulse((int)IdleTimeout.TotalMilliseconds) && Timers.Count == 0)
                    {
                        s_isRunning = false;
                        return false;
                    }

                    continue;
                }

                var now = Stopwatch.GetTimestamp();
                var next = long.MaxValue;
                foreach (var timer in Timers)
                {
                    if (timer.NextTick <= now)
                    {
                        elapsed.Add(timer);
                        timer.NextTick = now + timer.Interval;
                    }

                    next = Math.Min(next, timer.NextTick);
                }

                if (elapsed.Count > 0)
                    return true;

                WaitForPulse(AtomicWaiters.GetMilliseconds(next - now, int.MaxValue - 1));
            }
        }
    }

    private static bool WaitForPulse(int milliseconds)
    {
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("The platform has no threads");

        return Monitor.Wait(SyncRoot, milliseconds);
    }
}
