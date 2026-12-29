namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>The result of adding a query to a <see cref="DnsSharedConnection"/>.</summary>
internal enum DnsSharedConnectionAddResult
{
    /// <summary>The query is added.</summary>
    Added,

    /// <summary>The connection no longer accepts queries.</summary>
    Closed,

    /// <summary>Too many queries of the connection wait for their response.</summary>
    Busy,

    /// <summary>Another query of the connection has the same identifier.</summary>
    IdentifierUsed,
}
