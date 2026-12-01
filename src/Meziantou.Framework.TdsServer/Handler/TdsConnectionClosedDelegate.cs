namespace Meziantou.Framework.Tds.Handler;

/// <summary>Delegate used to observe the end of an authenticated connection.</summary>
public delegate ValueTask TdsConnectionClosedDelegate(TdsConnectionClosedContext context, CancellationToken cancellationToken);
