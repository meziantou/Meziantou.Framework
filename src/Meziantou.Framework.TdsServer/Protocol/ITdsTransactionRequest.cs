namespace Meziantou.Framework.Tds.Protocol;

/// <summary>A request that can run in the transaction of the connection.</summary>
internal interface ITdsTransactionRequest
{
    /// <summary>Gets or sets the identifier of the transaction the request runs in, or <see langword="null"/> when there is none.</summary>
    long? TransactionId { get; set; }

    /// <summary>
    /// Gets a value indicating whether the client does not wait for the request anymore, so it must not start. The token of the
    /// request is canceled before. The token alone does not tell: the client may still read the response of a request whose token
    /// is canceled because the client stopped sending.
    /// </summary>
    bool IsDiscarded { get; }
}
