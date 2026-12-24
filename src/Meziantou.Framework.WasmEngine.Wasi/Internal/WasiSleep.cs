using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>The interruption of the host functions that wait or do a long work: they check the interruption of the store of the caller.</summary>
internal static class WasiSleep
{
    /// <summary>The longest wait between two checks of the interruption of the store (as the waits of the components).</summary>
    public static readonly TimeSpan InterruptionCheckInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Waits <paramref name="delay"/> on the clock of <paramref name="timeProvider"/>. It calls
    /// <see cref="WasmStore.CheckInterrupt"/> of <paramref name="store"/> before it waits, and every
    /// <see cref="InterruptionCheckInterval"/> while it waits: the exception of the interruption action ends the wait,
    /// wrapped in an <see cref="InterruptedException"/>.
    /// </summary>
    [UnsupportedOSPlatform("browser")]
    public static void Wait(TimeSpan delay, TimeProvider timeProvider, WasmStore? store)
    {
        CheckInterrupt(store);
        if (timeProvider == TimeProvider.System)
        {
            // The time is measured, so that the slices do not add their delays
            var start = Stopwatch.GetTimestamp();
            while (delay - Stopwatch.GetElapsedTime(start) is var remaining && remaining > TimeSpan.Zero)
            {
                Thread.Sleep(remaining < InterruptionCheckInterval ? TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)) : InterruptionCheckInterval);
                CheckInterrupt(store);
            }

            return;
        }

        using var elapsed = new ManualResetEventSlim();
        using var timer = timeProvider.CreateTimer(state => ((ManualResetEventSlim)state!).Set(), elapsed, delay, Timeout.InfiniteTimeSpan);
        while (!elapsed.Wait(InterruptionCheckInterval))
        {
            CheckInterrupt(store);
        }
    }

    /// <summary>
    /// Calls the interruption action of a store: its exception is wrapped in an <see cref="InterruptedException"/>, whose
    /// <see cref="InterruptedException.Interruption"/> the function of WASI throws.
    /// </summary>
    public static void CheckInterrupt(WasmStore? store)
    {
        if (store is null)
            return;

        try
        {
            store.CheckInterrupt();
        }
        catch (Exception ex)
        {
            // The functions of WASI convert some exceptions (IOException...) to error codes: the wrapper escapes them, so that
            // the module stops instead of receiving an error
            throw new InterruptedException(ExceptionDispatchInfo.Capture(ex));
        }
    }

    /// <summary>The exception of the interruption action, while it leaves the function of WASI: the caller throws <see cref="Interruption"/> then.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "The exception only carries an exception of the interruption action")]
    public sealed class InterruptedException : Exception
    {
        public InterruptedException(ExceptionDispatchInfo interruption)
            : base("The interruption action of the store stopped the function", interruption.SourceException)
        {
            Interruption = interruption;
        }

        public ExceptionDispatchInfo Interruption { get; }
    }
}
