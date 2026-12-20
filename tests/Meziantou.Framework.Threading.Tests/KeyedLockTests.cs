using System.Collections.Concurrent;
using System.Diagnostics;

namespace Meziantou.Framework.Threading.Tests;

public sealed class KeyedLockTests
{
    [Fact]
    public void KeyedLock_Example()
    {
        #region KeyedLock_Usage
        var keyedLock = new KeyedLock<string>(StringComparer.Ordinal);
        var updateCounts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);

        void ProcessUser(string userId)
        {
            using (keyedLock.Lock(userId))
            {
                // Only one operation per userId at a time
                // Multiple different userIds can be processed concurrently
                var count = updateCounts.GetValueOrDefault(userId);
                updateCounts[userId] = count + 1;
            }
        }

        Parallel.Invoke(() => ProcessUser("alice"), () => ProcessUser("alice"), () => ProcessUser("bob"));
        Assert.Equal(2, updateCounts["alice"]);
        Assert.Equal(1, updateCounts["bob"]);
        #endregion
    }

    [Fact]
    public void Test()
    {
        var locks = new KeyedLock<string>(StringComparer.Ordinal);
        using (locks.Lock("a"))
        using (locks.Lock("b"))
        {
            // If a and b are the same instance, this test should timeout
        }
    }

    [Fact]
    public void ReleasedKeysAreEvicted()
    {
        var locks = new KeyedLock<int>();
        for (var i = 0; i < 1000; i++)
        {
            using (locks.Lock(i))
            {
            }
        }

        // Entries must be removed once released, otherwise the table grows without bound.
        Assert.Equal(0, locks.EntryCount);
    }

    [Fact]
    public void NestedKeysAreKeptWhileHeld()
    {
        var locks = new KeyedLock<int>();
        using (locks.Lock(1))
        {
            Assert.Equal(1, locks.EntryCount);
        }
    }

    [Fact]
    public async Task SameKeySerializesConcurrentAccess()
    {
        var locks = new KeyedLock<string>(StringComparer.Ordinal);
        var counter = 0;

        var tasks = Enumerable.Range(0, 50).Select(_ => Task.Run(() =>
        {
            using (locks.Lock("key"))
            {
                // Without real mutual exclusion this read-modify-write would lose updates.
                counter++;
            }
        })).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(50, counter);
    }

    [Fact]
    public async Task CustomComparer_SameKeyDifferentCase_AreTreatedAsSameLock()
    {
        // KeyedLock uses System.Threading.Lock, which is thread-affine: the lease must be acquired
        // and disposed on the same thread (no await in between). All lock handling stays synchronous
        // here; the background acquisition runs on its own thread.
        var locks = new KeyedLock<string>(StringComparer.OrdinalIgnoreCase);
        using var secondAcquired = new ManualResetEventSlim(initialState: false);

        var lease = locks.Lock("KEY");
        var blocked = Task.Run(() =>
        {
            using (locks.Lock("key"))
            {
                secondAcquired.Set();
            }
        });

        Assert.False(secondAcquired.Wait(200)); // blocked by the held "KEY" lock (same entry)
        lease.Dispose(); // released on the acquiring thread

        await blocked.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(secondAcquired.IsSet);
    }

    [Fact]
    public void SameKeyReacquiredAfterRelease()
    {
        var locks = new KeyedLock<int>();
        using (locks.Lock(1))
        {
        }

        // Re-acquiring an evicted key must work (a fresh entry is created).
        using (locks.Lock(1))
        {
        }
    }

    [Fact]
    public async Task Lock_DisposedOnAnotherThread_ThrowsAndKeepsTheLockHeld()
    {
        // System.Threading.Lock is thread-affine, so Exit throws here and the lock remains held by the
        // acquiring thread. The entry must therefore stay in the table: evicting it would let another
        // thread lock a fresh entry for the same key while this critical section is still running.
        var locks = new KeyedLock<int>();
        var lease = locks.Lock(1);

        // A dedicated thread, not the thread pool: xunit runs the test body on a pool thread, so Task.Run can
        // schedule the disposal back onto that same thread and Exit would then legitimately succeed.
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                lease.Dispose();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));

        Assert.IsType<SynchronizationLockException>(captured);
        Assert.Equal(1, locks.EntryCount);

        using var acquired = new ManualResetEventSlim(initialState: false);
        var blocked = Task.Run(() =>
        {
            using (locks.Lock(1))
            {
                acquired.Set();
            }
        });

        Assert.False(acquired.Wait(200)); // still blocked by the lock this thread owns

        // The failed disposal did not consume the lease, so the owning thread can still release the lock.
        lease.Dispose();

        await blocked.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(acquired.IsSet);
        Assert.Equal(0, locks.EntryCount);
    }

    [Fact]
    public void Lock_InterruptedWhileWaiting_ReleasesTheReservation()
    {
        var locks = new KeyedLock<int>();
        var lease = locks.Lock(1);

        Exception? captured = null;
        var waiter = new Thread(() =>
        {
            try
            {
                using (locks.Lock(1))
                {
                }
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        waiter.Start();

        // An interrupt requested before the thread blocks is delivered when it does, and the only blocking call
        // the waiter makes is the acquisition of the held lock.
        waiter.Interrupt();
        Assert.True(waiter.Join(TimeSpan.FromMinutes(1)));

        Assert.IsType<ThreadInterruptedException>(captured);
        Assert.Equal(1, locks.EntryCount);

        lease.Dispose();
        Assert.Equal(0, locks.EntryCount);
    }

    [Fact]
    public void Dispose_InterruptedWhileReleasing_EvictsTheEntry()
    {
        using var shard = new ContendedShard();
        var locks = new KeyedLock<int>(shard);
        using var acquired = new ManualResetEventSlim(initialState: false);

        Exception? captured = null;
        Exception? unexpected = null;
        var owner = new Thread(() =>
        {
            try
            {
                var lease = locks.Lock(1);
                acquired.Set();
                shard.WaitForRelease();
                try
                {
                    lease.Dispose();
                }
                catch (ThreadInterruptedException ex)
                {
                    captured = ex;
                }

                lease.Dispose();
            }
            catch (Exception ex)
            {
                unexpected = ex;
            }
        });

        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromMinutes(1)));
        shard.Hold(() =>
        {
            using (locks.Lock(2))
            {
            }
        });
        shard.InterruptWhileReleasing(owner);
        Assert.True(owner.Join(TimeSpan.FromMinutes(1)));

        Assert.Null(unexpected);
        Assert.NotNull(captured);
        Assert.Equal(0, locks.EntryCount);
    }

    [Fact]
    public void Dispose_NestedLeaseInterruptedWhileReleasing_KeepsTheOuterLeaseHeld()
    {
        using var shard = new ContendedShard();
        var locks = new KeyedLock<int>(shard);
        using var acquired = new ManualResetEventSlim(initialState: false);
        using var innerDisposed = new ManualResetEventSlim(initialState: false);
        using var disposeOuter = new ManualResetEventSlim(initialState: false);

        Exception? captured = null;
        Exception? unexpected = null;
        var owner = new Thread(() =>
        {
            try
            {
                var outer = locks.Lock(1);
                var inner = locks.Lock(1);
                acquired.Set();
                shard.WaitForRelease();
                try
                {
                    inner.Dispose();
                }
                catch (ThreadInterruptedException ex)
                {
                    captured = ex;
                }

                // The retry must not exit the lock a second time, which would release the outer acquisition.
                inner.Dispose();
                innerDisposed.Set();

                disposeOuter.Wait();
                outer.Dispose();
            }
            catch (Exception ex)
            {
                unexpected = ex;
                innerDisposed.Set();
            }
        });

        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromMinutes(1)));
        shard.Hold(() =>
        {
            using (locks.Lock(2))
            {
            }
        });
        shard.InterruptWhileReleasing(owner);
        Assert.True(innerDisposed.Wait(TimeSpan.FromMinutes(1)));

        Assert.Null(unexpected);
        Assert.NotNull(captured);
        Assert.Equal(1, locks.EntryCount);

        using var otherAcquired = new ManualResetEventSlim(initialState: false);
        var other = new Thread(() =>
        {
            using (locks.Lock(1))
            {
                otherAcquired.Set();
            }
        });
        other.Start();

        Assert.False(otherAcquired.Wait(200), "Another thread acquired the key while the outer lease was held");

        disposeOuter.Set();
        Assert.True(owner.Join(TimeSpan.FromMinutes(1)));
        Assert.True(other.Join(TimeSpan.FromMinutes(1)));

        Assert.Null(unexpected);
        Assert.True(otherAcquired.IsSet);
        Assert.Equal(0, locks.EntryCount);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var locks = new KeyedLock<int>();
        var lease = locks.Lock(1);
        lease.Dispose();
        lease.Dispose(); // must not double-release or corrupt the ref count

        Assert.Equal(0, locks.EntryCount);
    }

    [Fact]
    public void KeysDifferingOnlyInTheirHighBits_AreSpreadAcrossShards()
    {
        // The shard index used to come from the low bits of the mixed hash code, which bits 21 to 31 of the hash code
        // never reach: every one of these keys landed in the same shard.
        var table = new KeyedEntryTable<int, TestEntry>(comparer: null, () => new TestEntry());

        var shards = Enumerable.Range(0, 1000).Select(i => table.GetShardIndex(i << 21)).Distinct().Count();

        Assert.Equal(table.ShardCount, shards);
    }

    private sealed class TestEntry : KeyedEntry
    {
    }

    /// <summary>
    /// Puts every key in the same shard, and lets a helper thread block in <see cref="Equals(int, int)"/> while it holds
    /// the shard's monitor, so that a lease disposal waits for the monitor and can be interrupted there.
    /// </summary>
    internal sealed class ContendedShard : IEqualityComparer<int>, IDisposable
    {
        private readonly ManualResetEventSlim _holding = new(initialState: false);
        private readonly ManualResetEventSlim _letGo = new(initialState: false);
        private Thread? _holder;
        private int _armed;
        private int _releaseRequested;

        public bool Equals(int x, int y)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                _holding.Set();
                _letGo.Wait();
            }

            return x == y;
        }

        public int GetHashCode(int obj) => 0;

        /// <summary>Runs <paramref name="reserveAnotherKey"/> on a new thread and returns once that thread holds the shard's monitor.</summary>
        /// <remarks>A key must already be tracked, so that looking up another key compares it with the tracked one.</remarks>
        public void Hold(Action reserveAnotherKey)
        {
            Volatile.Write(ref _armed, 1);
            _holder = new Thread(() => reserveAnotherKey());
            _holder.Start();
            Assert.True(_holding.Wait(TimeSpan.FromMinutes(1)));
        }

        /// <summary>Spins, without blocking, until <see cref="InterruptWhileReleasing"/> is called.</summary>
        public void WaitForRelease()
        {
            while (Volatile.Read(ref _releaseRequested) == 0)
            {
                Thread.SpinWait(10);
            }
        }

        /// <summary>
        /// Interrupts <paramref name="thread"/>, which spins in <see cref="WaitForRelease"/> and then disposes a lease, and
        /// lets the holder go once the disposal is blocked on the shard's monitor.
        /// </summary>
        public void InterruptWhileReleasing(Thread thread)
        {
            // An interrupt requested before the thread blocks is delivered when it does. The thread does not block
            // before the disposal waits for the monitor, which the holder keeps until the thread is seen blocked (or,
            // when the disposal gives up after the interrupt instead of waiting again, until the thread ends).
            thread.Interrupt();
            Volatile.Write(ref _releaseRequested, 1);

            var stopwatch = Stopwatch.StartNew();
            while (thread.IsAlive && !thread.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin))
            {
                Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(1), "The disposal did not block on the shard's monitor");
                Thread.Sleep(1);
            }

            _letGo.Set();
            Assert.True(_holder is not null && _holder.Join(TimeSpan.FromMinutes(1)));
        }

        public void Dispose()
        {
            _letGo.Set();
            _holding.Dispose();
            _letGo.Dispose();
        }
    }
}
