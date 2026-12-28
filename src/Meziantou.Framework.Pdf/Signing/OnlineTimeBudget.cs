namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// The time the online checks of a document can take. The system takes a timeout for each address, and the certificates
/// choose how many addresses they have: the time that is left is shared between the addresses of a chain.
/// </summary>
internal sealed class OnlineTimeBudget(TimeSpan total, TimeProvider timeProvider)
{
    // The certificates of the authorities have one to four addresses
    private const int MinAddressCount = 4;

    private static readonly TimeSpan MaxRetrievalTimeout = TimeSpan.FromSeconds(15);

    // A server cannot answer in less time; the system also reads a timeout of zero as its default one
    private static readonly TimeSpan MinRetrievalTimeout = TimeSpan.FromMilliseconds(50);

    private TimeSpan _spent;

    /// <summary>The timeout of each address of a chain; <see langword="null"/> when there is no time left for all of them.</summary>
    /// <param name="addressCount">The number of addresses the system can contact.</param>
    public TimeSpan? GetRetrievalTimeout(int addressCount)
    {
        if (total == Timeout.InfiniteTimeSpan)
            return MaxRetrievalTimeout;

        var timeout = (total - _spent) / Math.Max(addressCount, MinAddressCount);
        return timeout < MinRetrievalTimeout ? null
            : timeout < MaxRetrievalTimeout ? timeout
            : MaxRetrievalTimeout;
    }

    /// <summary>Runs an online check, and counts its time.</summary>
    public T Run<T>(Func<T> check)
    {
        var start = timeProvider.GetTimestamp();
        try
        {
            return check();
        }
        finally
        {
            _spent += timeProvider.GetElapsedTime(start);
        }
    }
}
