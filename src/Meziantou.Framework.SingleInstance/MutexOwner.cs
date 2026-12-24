namespace Meziantou.Framework;

/// <summary>Owns a named mutex until it is disposed, whatever the threads that create and dispose it.</summary>
/// <remarks>
/// A mutex belongs to the thread that acquired it: it is abandoned when this thread ends, and no other thread can release
/// it. A dedicated thread acquires it, waits, and releases it.
/// </remarks>
internal sealed class MutexOwner : IDisposable
{
    private readonly ManualResetEventSlim _releaseRequested = new();
    private readonly TaskCompletionSource<bool> _acquired = new();
    private readonly Thread _thread;

    private MutexOwner(string name)
    {
        _thread = new Thread(() => OwnMutex(name))
        {
            IsBackground = true,
            Name = "SingleInstance mutex",
        };
        _thread.UnsafeStart();
    }

    /// <summary>Tries to acquire the mutex, without waiting for its owner to release it.</summary>
    /// <returns>The owner of the mutex, or <see langword="null"/> when another one has it.</returns>
    public static MutexOwner? TryAcquire(string name)
    {
        var owner = new MutexOwner(name);
        var acquired = false;
        try
        {
            acquired = owner._acquired.Task.GetAwaiter().GetResult();
        }
        finally
        {
            if (!acquired)
            {
                owner.Dispose();
            }
        }

        return acquired ? owner : null;
    }

    private void OwnMutex(string name)
    {
        try
        {
            using var mutex = new Mutex(initiallyOwned: false, name);
            if (!TryAcquire(mutex))
            {
                _acquired.SetResult(false);
                return;
            }

            _acquired.SetResult(true);
            _releaseRequested.Wait();

            // Closing the mutex is not enough: it stays owned as long as another process has it open
            mutex.ReleaseMutex();
        }
        catch (Exception ex)
        {
            // Creating the mutex failed. The exception is for the thread that waits for the result.
            _acquired.TrySetException(ex);
        }
    }

    private static bool TryAcquire(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // The previous owner ended without releasing the mutex
            return true;
        }
    }

    /// <summary>Releases the mutex. Another instance can acquire it as soon as this method returns.</summary>
    public void Dispose()
    {
        _releaseRequested.Set();
        _thread.Join();
        _releaseRequested.Dispose();
    }
}
