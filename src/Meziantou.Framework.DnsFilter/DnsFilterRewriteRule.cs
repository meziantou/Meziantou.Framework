using System.Net;

namespace Meziantou.Framework.DnsFilter;

/// <summary>
/// Represents a <c>$dnsrewrite</c> directive that replaces the DNS response for a matched query.
/// </summary>
public sealed class DnsFilterRewriteRule
{
    /// <summary>
    /// Gets the response code to use. Defaults to <see cref="DnsFilterRewriteResponseCode.NoError"/>.
    /// </summary>
    public DnsFilterRewriteResponseCode ResponseCode { get; init; }

    /// <summary>
    /// Gets the DNS record type for the rewritten response (e.g., <c>A</c>, <c>AAAA</c>, <c>CNAME</c>).
    /// May be <see langword="null"/> when only the response code is set.
    /// </summary>
    public DnsFilterQueryType? RecordType { get; init; }

    /// <summary>
    /// Gets the value for the rewritten response (e.g., an IP address or domain name).
    /// May be <see langword="null"/> when only the response code is set.
    /// </summary>
    public string? Value { get; init; }

    /// <summary>
    /// Returns whether both rules give the same answer, whatever the form of the value: <c>192.0.2.1</c> and
    /// <c>NOERROR;A;192.0.2.1</c>, or two spellings of an IPv6 address or of a domain.
    /// </summary>
    internal bool IsSameRewrite(DnsFilterRewriteRule other)
    {
        if (ResponseCode != other.ResponseCode || RecordType != other.RecordType)
            return false;

        if (Value is null || other.Value is null || Value == other.Value)
            return Value == other.Value;

        return RecordType switch
        {
            DnsFilterQueryType.AAAA => IPAddress.TryParse(Value, out var address) && address.Equals(IPAddress.TryParse(other.Value, out var otherAddress) ? otherAddress : null),
            DnsFilterQueryType.CNAME or DnsFilterQueryType.PTR or DnsFilterQueryType.NS or DnsFilterQueryType.DNAME => DnsDomainName.TryNormalize(Value, out var name) && DnsDomainName.TryNormalize(other.Value, out var otherName) && name == otherName,
            _ => false,
        };
    }
}
