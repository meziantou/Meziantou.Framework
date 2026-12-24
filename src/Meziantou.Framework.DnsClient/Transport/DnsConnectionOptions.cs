namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>How the queries of a client share the connections of a transport (TCP, DNS over TLS, DNS over QUIC).</summary>
/// <param name="Reuse">Whether the queries share a connection, or each one opens its own.</param>
/// <param name="IdleTimeout">How long a connection stays open without a query in progress.</param>
internal readonly record struct DnsConnectionOptions(bool Reuse, TimeSpan IdleTimeout)
{
    public static DnsConnectionOptions Default { get; } = new(Reuse: true, IdleTimeout: TimeSpan.FromSeconds(10));
}
