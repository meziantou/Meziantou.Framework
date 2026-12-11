using System.Diagnostics;
using System.Runtime.Versioning;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>The sleeps of the host functions: they check the interruption of the store of the caller while they wait.</summary>
internal static class WasiSleep
{
    /// <summary>The longest wait between two checks of the interruption of the store (as the waits of the components).</summary>
    public static readonly TimeSpan InterruptionCheckInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Waits <paramref name="delay"/> on the clock of <paramref name="timeProvider"/>. It calls
    /// <see cref="WasmStore.CheckInterrupt"/> of <paramref name="store"/> before it waits, and every
    /// <see cref="InterruptionCheckInterval"/> while it waits: the exception of the interruption action ends the wait.
    /// </summary>
    [UnsupportedOSPlatform("browser")]
    public static void Wait(TimeSpan delay, TimeProvider timeProvider, WasmStore? store)
    {
        store?.CheckInterrupt();
        if (timeProvider == TimeProvider.System)
        {
            // The time is measured, so that the slices do not add their delays
            var start = Stopwatch.GetTimestamp();
            while (delay - Stopwatch.GetElapsedTime(start) is var remaining && remaining > TimeSpan.Zero)
            {
                Thread.Sleep(remaining < InterruptionCheckInterval ? TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)) : InterruptionCheckInterval);
                store?.CheckInterrupt();
            }

            return;
        }

        using var elapsed = new ManualResetEventSlim();
        using var timer = timeProvider.CreateTimer(state => ((ManualResetEventSlim)state!).Set(), elapsed, delay, Timeout.InfiniteTimeSpan);
        while (!elapsed.Wait(InterruptionCheckInterval))
        {
            store?.CheckInterrupt();
        }
    }
}
