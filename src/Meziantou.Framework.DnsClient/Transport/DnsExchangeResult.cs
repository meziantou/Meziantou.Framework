using System.Runtime.InteropServices;

namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>The end of a <see cref="DnsExchange"/>: a response, or the error of the connection.</summary>
/// <param name="Response">The response, or <see langword="null"/> when the query failed.</param>
/// <param name="Error">The reason of the failure.</param>
/// <param name="CanRetry">
/// Whether the query can be sent again on another connection: this one carried other queries, so the failure may
/// only mean that the server closed it because it was idle, or after some queries.
/// </param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DnsExchangeResult(byte[]? Response, Exception? Error, bool CanRetry);
