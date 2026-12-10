using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.DnsFuzz;

/// <summary>
/// The targets of the DNS libraries, which all read untrusted input: Meziantou.Framework.DnsServer decodes the queries of
/// any client (<see cref="DnsServerFuzzTargets"/>), Meziantou.Framework.DnsClient decodes and validates the responses of
/// a server or of an attacker spoofing it (<see cref="DnsClientFuzzTargets"/>), the two libraries have their own wire reader
/// and encoder, which must agree (<see cref="DnsInteropFuzzTargets"/>), Meziantou.Framework.DnsFilter parses filter lists
/// downloaded from third parties (<see cref="DnsFilterFuzzTargets"/>), and Meziantou.DnsProxy forwards the records of the
/// upstream answers from one library to the other (<see cref="DnsProxyFuzzTargets"/>).
/// </summary>
public static class DnsFuzzTargets
{
    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("dns-server-message", DnsServerFuzzTargets.Message) { Seeds = DnsSeeds.GetMessageSeeds, Dictionary = DnsSeeds.WireTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-server-request", DnsServerFuzzTargets.Request) { Seeds = DnsSeeds.GetRequestSeeds, Dictionary = DnsSeeds.WireTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-server-name-compression", DnsServerFuzzTargets.NameCompression) { Seeds = DnsSeeds.GetNameCompressionSeeds, Dictionary = DnsSeeds.NameTokens },
        new("dns-server-doh",DnsServerFuzzTargets.DnsOverHttps) { Seeds = DnsSeeds.GetDnsOverHttpsSeeds, Dictionary = DnsSeeds.WireTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-client-response", DnsClientFuzzTargets.Response) { Seeds = DnsSeeds.GetResponseSeeds, Dictionary = DnsSeeds.WireTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-client-dnssec", DnsClientFuzzTargets.Dnssec) { Seeds = DnsSeeds.GetDnssecSeeds, Dictionary = DnsSeeds.WireTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-client-dnssec-signed", DnsClientFuzzTargets.SignedDnssec) { Seeds = DnsSeeds.GetDnssecSeeds, Dictionary = DnsSeeds.WireTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-client-eddsa", DnsClientFuzzTargets.EdDsa) { Seeds = DnsSeeds.GetEdDsaSeeds },
        new("dns-client-tsig", DnsClientFuzzTargets.Tsig) { Seeds = DnsSeeds.GetTsigSeeds, Dictionary = DnsSeeds.TransferTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-client-zone-transfer", DnsClientFuzzTargets.ZoneTransfer) { Seeds = DnsSeeds.GetZoneTransferSeeds, Dictionary = DnsSeeds.TransferTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-client-cookie", DnsClientFuzzTargets.Cookie) { Seeds = DnsSeeds.GetCookieSeeds, Dictionary = DnsSeeds.TransferTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-wire-differential", DnsInteropFuzzTargets.Decoders) { Seeds = DnsSeeds.GetDifferentialSeeds, Dictionary = DnsSeeds.WireTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-message-roundtrip", DnsInteropFuzzTargets.RoundTrip) { Seeds = DnsSeeds.GetRoundTripSeeds },
        new("dns-proxy-records", DnsProxyFuzzTargets.Records) { Seeds = DnsSeeds.GetProxySeeds, Dictionary = DnsSeeds.ProxyTokens, DictionaryEncoding = FuzzDictionaryEncoding.Binary },
        new("dns-filter-list", DnsFilterFuzzTargets.List) { Seeds = DnsSeeds.GetFilterListSeeds, Dictionary = DnsSeeds.FilterTokens },
        new("dns-filter-engine", DnsFilterFuzzTargets.Engine) { Seeds = DnsSeeds.GetFilterEngineSeeds, Dictionary = DnsSeeds.FilterTokens },
    ];
}
