using System.Diagnostics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The timer of the interruptions of a runtime (see <see cref="WasmStoreOptions.CheckInterrupt"/>): at each interval, it
/// asks the machines of the stores that have a <see cref="WasmStoreOptions.CheckInterrupt"/> action to call it (see
/// <see cref="Machine.RequestInterruptCheck"/>). The running code only reads a field of its machine. The timer runs while
/// such stores exist.
/// </summary>
/// <remarks>
/// The timer references the machines weakly, and does not reference the runtime: the stores and the runtime that are not
/// disposed can be collected.
/// </remarks>
internal sealed class InterruptionTimer : IDisposable
{
    // The locks are taken in this order: the lock of a timer, then the lock of the thread (see InterruptionThread)
    private readonly Lock _lock = new();
    private readonly List<WeakReference<Machine>> _machines = [];
    private bool _running;
    private bool _disposed;

    public InterruptionTimer(TimeSpan interval)
    {
        // The timestamps do not overflow: 10^9 seconds are 30 years
        Interval = Math.Max(1, (long)(Math.Min(interval.TotalSeconds, 1e9) * Stopwatch.Frequency));
    }

    /// <summary>The interval, in ticks of <see cref="Stopwatch"/>.</summary>
    public long Interval { get; }

    /// <summary>The timestamp of the next <see cref="Tick"/> (<see cref="InterruptionThread"/> uses it, under its lock).</summary>
    public long NextTick { get; set; }

    /// <summary>Whether the timer runs: a registered machine exists.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _running;
            }
        }
    }

    /// <summary>Adds a machine, and returns whether the timer notifies it: otherwise, the platform has no threads, and the machine reads the clock itself.</summary>
    public bool Register(Machine machine)
    {
        lock (_lock)
        {
            if (_disposed)
                return true;

            if (!_running)
            {
                if (!InterruptionThread.TryAdd(this))
                    return false;

                _running = true;
            }

            machine._interruptionIndex = _machines.Count;
            _machines.Add(new WeakReference<Machine>(machine));
            return true;
        }
    }

    public void Unregister(Machine machine)
    {
        lock (_lock)
        {
            if (machine._interruptionIndex < 0)
                return;

            RemoveAt(machine._interruptionIndex);
            machine._interruptionIndex = -1;
            StopIfEmpty();
        }
    }

    /// <summary>Removes a machine: the last one replaces it.</summary>
    private void RemoveAt(int index)
    {
        var last = _machines.Count - 1;
        if (index != last)
        {
            var moved = _machines[last];
            _machines[index] = moved;
            if (moved.TryGetTarget(out var machine))
            {
                machine._interruptionIndex = index;
            }
        }

        _machines.RemoveAt(last);
    }

    /// <summary>Asks the machines to call the action of their store.</summary>
    public void Tick()
    {
        lock (_lock)
        {
            // The machines of the collected stores are removed: the machine that replaces one was already notified
            for (var i = _machines.Count - 1; i >= 0; i--)
            {
                if (_machines[i].TryGetTarget(out var machine))
                {
                    machine.RequestInterruptCheck();
                }
                else
                {
                    RemoveAt(i);
                }
            }

            StopIfEmpty();
        }
    }

    private void StopIfEmpty()
    {
        if (_running && _machines.Count == 0)
        {
            _running = false;
            InterruptionThread.Remove(this);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (var reference in _machines)
            {
                if (reference.TryGetTarget(out var machine))
                {
                    machine._interruptionIndex = -1;
                }
            }

            _machines.Clear();
            StopIfEmpty();
        }
    }
}
