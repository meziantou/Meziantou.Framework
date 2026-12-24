namespace Meziantou.Framework.Tds.Handler;

/// <summary>Delegate used to observe or reject a transaction manager request.</summary>
/// <returns>
/// <see langword="null"/> to accept the request, or the error to send to the client. The error of a rollback that the client
/// did not request, because it disconnected or canceled the beginning of the transaction, is logged: the transaction is over.
/// </returns>
public delegate ValueTask<TdsQueryError?> TdsTransactionDelegate(TdsTransactionContext context, CancellationToken cancellationToken);
