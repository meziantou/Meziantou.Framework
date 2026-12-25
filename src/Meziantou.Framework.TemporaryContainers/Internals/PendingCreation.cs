using System.Diagnostics;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Runs the request that creates a resource. A runtime does not stop a creation when its client leaves, so canceling the request would leave behind a resource nobody knows.</summary>
internal static class PendingCreation
{
    /// <summary>The time the runtime has to answer a creation request once the caller canceled it.</summary>
    private static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(10);

    // With the grace period, a canceled creation returns in about 10 seconds when the runtime does not answer.
    private static readonly TimeSpan CanceledCleanupTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Sends a creation request. When the caller cancels it, the request still has <see cref="GracePeriod"/> to complete, and its result is returned: the caller checks its token, and removes the resource.</summary>
    /// <exception cref="OperationCanceledException">The caller canceled the request, and the runtime did not answer in time. The resource may exist.</exception>
    public static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> create, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var cts = new CancellationTokenSource();
        await using var registration = cancellationToken.UnsafeRegister(static state => ((CancellationTokenSource)state!).CancelAfter(GracePeriod), cts).ConfigureAwait(false);
        try
        {
            return await create(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The exception holds the token of the caller rather than the one of this method
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <summary>Determines whether a creation failed without an answer of the runtime, which can then still create the resource.</summary>
    public static bool IsWithoutAnswer(Exception exception) => exception is OperationCanceledException or ContainerRuntimeException { InnerException: HttpRequestException or IOException };

    /// <summary>Waits for a resource whose creation may still be running in the runtime, for a limited time.</summary>
    /// <param name="find">Looks for the resource: <see langword="null"/> when it does not exist, and otherwise whether it is the one that was requested.</param>
    /// <param name="cancellationToken">A token that ends the wait.</param>
    public static async Task<bool> WaitUntilCreatedAsync(Func<CancellationToken, Task<bool?>> find, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (await find(cancellationToken).ConfigureAwait(false) is { } isRequested)
                return isRequested;

            if (stopwatch.Elapsed >= CleanupTimeout)
                return false;

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The time the removal of a resource whose creation failed can take before the failure is reported.</summary>
    public static TimeSpan GetCleanupTimeout(CancellationToken cancellationToken) => cancellationToken.IsCancellationRequested ? CanceledCleanupTimeout : CleanupTimeout;
}
