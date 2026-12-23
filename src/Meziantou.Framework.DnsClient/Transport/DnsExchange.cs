namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>A query sent over a <see cref="DnsSharedConnection"/>. The connection protects its state with its lock.</summary>
internal sealed class DnsExchange
{
    public DnsExchange(byte[] query, CancellationToken cancellationToken)
    {
        Query = query;
        CancellationToken = cancellationToken;
    }

    public byte[] Query { get; }

    /// <summary>Gets the token of the caller. It does not stop the connection, which other queries use.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Gets the completion of the query, whose result is never an exception.</summary>
    public TaskCompletionSource<DnsExchangeResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets or sets a value indicating whether the caller has its result, or no longer waits for it.</summary>
    public bool IsCompleted { get; set; }

    /// <summary>Gets or sets a value indicating whether the first bytes of the query may have been sent.</summary>
    public bool IsSent { get; set; }

    /// <summary>Gets or sets the number of responses the connection had received when the query was added to it.</summary>
    public int InitialResponseCount { get; set; }
}
