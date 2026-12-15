using System.Net;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Ntp;

/// <summary>
/// An approximate per-source rate limiter that uses a fixed amount of memory.
/// </summary>
/// <remarks>
/// Source addresses on a UDP server are attacker-controlled and trivially spoofed, so the limiter
/// cannot allocate an entry per address without becoming a memory-exhaustion vector itself. Addresses
/// are mapped onto a fixed number of buckets instead; colliding addresses share a budget, which makes
/// the limit conservative rather than leaky. A bucket therefore counts every request that lands in it
/// for the whole window, and never restarts its window because the source address changed: rotating
/// through colliding addresses cannot clear a budget that is already being spent.
/// </remarks>
internal sealed class NtpRateLimiter
{
    private const int BucketCount = 1024;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(1);

    private readonly int _maxRequestsPerWindow;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _lock = new();
    private readonly Bucket[] _buckets = new Bucket[BucketCount];

    public NtpRateLimiter(int maxRequestsPerWindow, TimeProvider timeProvider)
    {
        _maxRequestsPerWindow = maxRequestsPerWindow;
        _timeProvider = timeProvider;
    }

    /// <summary>Records a request and indicates whether it may be answered.</summary>
    /// <param name="address">The source address of the request.</param>
    /// <param name="isFirstRejection">
    /// <see langword="true"/> when this is the first request rejected in the current window. Callers
    /// use it to answer at most one Kiss-o'-Death per window, so that replying to a throttled source
    /// cannot itself be used to reflect traffic.
    /// </param>
    public bool TryAcquire(IPAddress address, out bool isFirstRejection) => TryAcquire(address.GetHashCode(), out isFirstRejection);

    /// <summary>Records a request and indicates whether it may be answered.</summary>
    /// <param name="addressHash">
    /// A hash of the source address of the request. It selects the bucket, so every bit of the address must contribute to it.
    /// </param>
    /// <param name="isFirstRejection">
    /// <see langword="true"/> when this is the first request rejected in the current window.
    /// </param>
    public bool TryAcquire(int addressHash, out bool isFirstRejection)
    {
        isFirstRejection = false;

        var index = (int)((uint)addressHash % BucketCount);
        var now = _timeProvider.GetTimestamp();

        lock (_lock)
        {
            ref var bucket = ref _buckets[index];
            var inWindow = bucket.Count > 0 && _timeProvider.GetElapsedTime(bucket.WindowStart, now) < Window;
            if (!inWindow)
            {
                bucket.WindowStart = now;
                bucket.Count = 1;
                return true;
            }

            bucket.Count++;
            if (bucket.Count <= _maxRequestsPerWindow)
                return true;

            isFirstRejection = bucket.Count == _maxRequestsPerWindow + 1;
            return false;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Bucket
    {
        public long WindowStart;
        public int Count;
    }
}
