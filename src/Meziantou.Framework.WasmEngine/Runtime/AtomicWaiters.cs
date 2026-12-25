using System.Diagnostics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The waiters of the addresses of the shared memories (memory.atomic.wait and memory.atomic.notify), in the order of their
/// arrival. The addresses are divided into partitions, each one with its lock, so that the memories, and the addresses of a memory, seldom wait for
/// each other. Each waiter waits on its own lock: a notification wakes only the waiters it notifies. The locks are taken in
/// this order: the lock of a partition, then the lock of a waiter.
/// </summary>
internal static unsafe class AtomicWaiters
{
    private const int PartitionCount = 64;

    private static readonly Partition[] Partitions = CreatePartitions();

    private sealed class Partition
    {
        public Lock Lock { get; } = new();

        /// <summary>The waiters by address: an address without waiters has no list.</summary>
        public Dictionary<nint, WaiterList> Lists { get; } = [];
    }

    /// <summary>The waiters of an address: a linked list, so that a waiter leaves it without moving the other ones.</summary>
    private sealed class WaiterList
    {
        public Waiter? First { get; set; }

        public Waiter? Last { get; set; }

        public void Add(Waiter waiter)
        {
            waiter.Previous = Last;
            if (Last is { } last)
            {
                last.Next = waiter;
            }
            else
            {
                First = waiter;
            }

            Last = waiter;
        }

        public void Remove(Waiter waiter)
        {
            if (waiter.Previous is { } previous)
            {
                previous.Next = waiter.Next;
            }
            else
            {
                First = waiter.Next;
            }

            if (waiter.Next is { } next)
            {
                next.Previous = waiter.Previous;
            }
            else
            {
                Last = waiter.Previous;
            }

            waiter.Previous = null;
            waiter.Next = null;
        }
    }

    private sealed class Waiter
    {
        public bool Notified { get; set; }

        public Waiter? Previous { get; set; }

        public Waiter? Next { get; set; }
    }

    private static Partition[] CreatePartitions()
    {
        var partitions = new Partition[PartitionCount];
        for (var i = 0; i < partitions.Length; i++)
        {
            partitions[i] = new Partition();
        }

        return partitions;
    }

    // The addresses are multiples of 4; the high bits of the product depend on all their bits
    private static Partition GetPartition(nint address) => Partitions[(int)(((ulong)address * 0x9E37_79B9_7F4A_7C15) >> 58)];

    /// <summary>Converts a number of ticks of <see cref="Stopwatch"/> to milliseconds, rounded up (0 when it is not positive), and at most <paramref name="maximum"/>.</summary>
    public static int GetMilliseconds(long ticks, int maximum) => GetMilliseconds(ticks, Stopwatch.Frequency, maximum);

    /// <summary>Converts a number of ticks of a clock of <paramref name="frequency"/> ticks per second to milliseconds, rounded up (0 when it is not positive), and at most <paramref name="maximum"/>.</summary>
    internal static int GetMilliseconds(long ticks, long frequency, int maximum)
    {
        if (ticks <= 0)
            return 0;

        // The whole seconds are converted apart: the product of the ticks could overflow
        var (seconds, remainder) = Math.DivRem(ticks, frequency);
        if (seconds > maximum / 1000)
            return maximum;

        return (int)Math.Min((seconds * 1000) + (((remainder * 1000) + frequency - 1) / frequency), maximum);
    }

    /// <summary>
    /// Converts the timeout of <c>memory.atomic.wait32</c> and <c>memory.atomic.wait64</c>, in nanoseconds: it is rounded up to a
    /// tick, and a negative timeout is infinite (null).
    /// </summary>
    public static TimeSpan? GetTimeout(long nanoseconds)
    {
        if (nanoseconds < 0)
            return null;

        var (ticks, remainder) = Math.DivRem(nanoseconds, TimeSpan.NanosecondsPerTick);
        return TimeSpan.FromTicks(remainder == 0 ? ticks : ticks + 1);
    }

    /// <summary>Waits until a notification of the address, or until the timeout elapses.</summary>
    /// <param name="address">The address.</param>
    /// <param name="expected">The value that the address must have.</param>
    /// <param name="size">The size of the value: 4 or 8.</param>
    /// <param name="timeout">The maximum duration of the wait, or null.</param>
    /// <param name="signal">Set right before the thread joins the waiters of the address, or null.</param>
    /// <param name="checkInterrupt">An action called periodically while the thread waits, or null: its exception ends the wait.</param>
    /// <param name="checkInterval">The interval between two calls of <paramref name="checkInterrupt"/>.</param>
    public static WasmWaitResult Wait(byte* address, long expected, int size, TimeSpan? timeout, WasmWaitSignal? signal, Action? checkInterrupt = null, TimeSpan checkInterval = default)
    {
        // The browser (WebAssembly) cannot block its thread
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("memory.atomic.wait is not supported on the browser.");

        var partition = GetPartition((nint)address);
        var waiter = new Waiter();
        lock (partition.Lock)
        {
            // The value is compared under the lock of the lists, which the notifications take: no notification is lost
            var value = size == 4 ? Volatile.Read(ref *(int*)address) : Volatile.Read(ref *(long*)address);
            if (size == 4 ? (int)value != (int)expected : value != expected)
                return WasmWaitResult.NotEqual;

            if (!partition.Lists.TryGetValue((nint)address, out var list))
            {
                list = new WaiterList();
                partition.Lists.Add((nint)address, list);
            }

            list.Add(waiter);
            signal?.Attach([1]);
        }

        // A longer timeout is infinite: 10^9 seconds are 30 years, and the timestamps do not overflow
        long? deadline = timeout is { TotalSeconds: < 1e9 } duration ? Stopwatch.GetTimestamp() + (long)Math.Ceiling(duration.TotalSeconds * Stopwatch.Frequency) : null;
        var step = checkInterrupt is null ? int.MaxValue - 1 : (int)Math.Clamp(Math.Ceiling(checkInterval.TotalMilliseconds), 1, int.MaxValue - 1);
        try
        {
            while (true)
            {
                var remaining = deadline is null ? step : GetMilliseconds(deadline.GetValueOrDefault() - Stopwatch.GetTimestamp(), step);
                lock (waiter)
                {
                    if (!waiter.Notified && remaining > 0)
                    {
                        Monitor.Wait(waiter, remaining);
                    }

                    if (waiter.Notified)
                        return WasmWaitResult.Ok;
                }

                // The timeout elapsed: the waiter leaves the list, unless a notification took it meanwhile
                if (remaining == 0)
                    return TryLeave(partition, (nint)address, waiter) ? WasmWaitResult.TimedOut : WasmWaitResult.Ok;

                // The waiter stays in the list, at its place: a notification during the action ends the wait after it
                checkInterrupt?.Invoke();
            }
        }
        catch
        {
            // The action stops the code, or Thread.Interrupt stops the wait
            TryLeave(partition, (nint)address, waiter);
            throw;
        }
    }

    /// <summary>Removes a waiter from the list of its address, or returns false when it is notified.</summary>
    private static bool TryLeave(Partition partition, nint address, Waiter waiter)
    {
        lock (partition.Lock)
        {
            // The notifications change the field under the lock of the partition
            if (waiter.Notified)
                return false;

            var list = partition.Lists[address];
            list.Remove(waiter);
            if (list.First is null)
            {
                partition.Lists.Remove(address);
            }

            return true;
        }
    }

    /// <summary>Wakes the first waiters of an address, at most <paramref name="count"/>, and returns their number.</summary>
    public static uint Notify(nint address, uint count)
    {
        if (count == 0)
            return 0;

        var partition = GetPartition(address);
        lock (partition.Lock)
        {
            if (!partition.Lists.TryGetValue(address, out var list))
                return 0;

            uint notified = 0;
            while (notified < count && list.First is { } waiter)
            {
                list.Remove(waiter);
                lock (waiter)
                {
                    waiter.Notified = true;
                    Monitor.Pulse(waiter);
                }

                notified++;
            }

            if (list.First is null)
            {
                partition.Lists.Remove(address);
            }

            return notified;
        }
    }
}
