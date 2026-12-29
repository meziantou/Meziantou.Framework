using System.Collections.Concurrent;
using TestUtilities;
using System.Net;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.DnsClient.Transport;
using Meziantou.Framework.DnsServer.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using DnsResponseCode = Meziantou.Framework.DnsClient.Response.DnsResponseCode;
using ServerHandler = Meziantou.Framework.DnsServer.Handler;
using ServerProtocol = Meziantou.Framework.DnsServer.Protocol;
using ServerRecords = Meziantou.Framework.DnsServer.Protocol.Records;

namespace Meziantou.Framework.DnsClient.Tests;

public sealed class DnsClientIntegrationTests
{
    /// <summary>
    /// These tests query public resolvers, so they fail for reasons that say nothing about this library: no network,
    /// a restrictive egress policy, or an outage at the resolver. Probe once per endpoint and skip rather than fail,
    /// so a red suite always means a real regression. Hermetic coverage lives in the other test classes.
    /// </summary>
    /// <remarks>
    /// Reachability is tracked per (server, protocol) rather than globally, because the transports use different
    /// ports: a network that allows 443 for DNS over HTTPS may still block 53 and 853.
    /// </remarks>
    private static readonly ConcurrentDictionary<(string Server, DnsClientProtocol Protocol), Lazy<bool>> Reachability = new();

    private const string CloudflareDoH = "https://cloudflare-dns.com/dns-query";
    private const string Quad9DoH = "https://dns.quad9.net/dns-query";
    private const string CloudflareIP = "1.1.1.1";
    private const string AdGuardDoQ = "dns.adguard-dns.com";
    private static readonly string[] DnsOverHttpsFallbackUrls = [CloudflareDoH, Quad9DoH];

    /// <summary>
    /// A local server answers in a few milliseconds, but a busy machine can stop the tests for several seconds.
    /// The tests that expect an answer use this timeout, so that they do not fail in this case.
    /// </summary>
    private static readonly TimeSpan LocalServerTimeout = TimeSpan.FromMinutes(1);

    private static bool IsReachable(string server, DnsClientProtocol protocol)
    {
        var probe = Reachability.GetOrAdd(
            (server, protocol),
            key => new Lazy<bool>(() => Probe(key.Server, key.Protocol), LazyThreadSafetyMode.ExecutionAndPublication));

        return probe.Value;
    }

    private static bool Probe(string server, DnsClientProtocol protocol)
    {
        try
        {
            using var client = new DnsClient(server, protocol, new DnsClientOptions { Timeout = TimeSpan.FromSeconds(10) });
            var response = client.QueryAsync("example.com", DnsQueryType.A).GetAwaiter().GetResult();
            return response.Header.ResponseCode is DnsResponseCode.NoError;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Skips unless at least one of the DNS over HTTPS resolvers the tests fall back over is reachable.</summary>
    private static void SkipIfResolverUnreachable()
    {
        var reachable = Array.Exists(DnsOverHttpsFallbackUrls, url => IsReachable(url, DnsClientProtocol.Https));
        global::Xunit.Assert.SkipUnless(reachable, $"No DNS over HTTPS resolver is reachable from this machine ({string.Join(", ", DnsOverHttpsFallbackUrls)}).");
    }

    /// <summary>Skips unless this specific server and protocol is reachable, for the tests that do not use the DoH fallback list.</summary>
    private static void SkipIfEndpointUnreachable(string server, DnsClientProtocol protocol)
    {
        global::Xunit.Assert.SkipUnless(IsReachable(server, protocol), $"The DNS server '{server}' is not reachable over {protocol} from this machine.");
    }

    private static DnsClient CreateDoHClient(string url = CloudflareDoH, TimeSpan? timeout = null)
    {
        var options = timeout is null ? null : new DnsClientOptions
        {
            Timeout = timeout.Value,
        };

        return new DnsClient(url, DnsClientProtocol.Https, options);
    }

    private static Task<DnsResponseMessage> QueryWithRetryAsync(DnsClient client, string domain, DnsQueryType queryType, DnsQueryClass queryClass = DnsQueryClass.IN)
    {
        return Retry(() => client.QueryAsync(domain, queryType, queryClass, XunitCancellationToken));
    }

    private static Task<DnsResponseMessage> ReverseLookupWithRetryAsync(DnsClient client, IPAddress ipAddress)
    {
        return Retry(() => client.ReverseLookupAsync(ipAddress, XunitCancellationToken));
    }

    private static Task<DnsResponseMessage> SendWithRetryAsync(DnsClient client, DnsQueryMessage query)
    {
        return Retry(() => client.SendAsync(query, XunitCancellationToken));
    }

    private static async Task<DnsResponseMessage> QueryWithFallbackAsync(
        DnsQueryType type,
        string domain = "example.com",
        DnsQueryClass queryClass = DnsQueryClass.IN)
    {
        DnsResponseMessage response;
        try
        {
            using var client = CreateDoHClient(CloudflareDoH);
            response = await QueryWithRetryAsync(client, domain, type, queryClass);
        }
        catch
        {
            using var fallback = CreateDoHClient(Quad9DoH);
            response = await QueryWithRetryAsync(fallback, domain, type, queryClass);
        }

        return response;
    }

    private static async Task<DnsResponseMessage> QueryWithLocalValidationFallbackAsync(string domain, DnsQueryType type)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? exception = null;
        foreach (var url in DnsOverHttpsFallbackUrls)
        {
            try
            {
                using var client = new DnsClient(url, DnsClientProtocol.Https, new DnsClientOptions
                {
                    DnssecValidationMode = DnssecValidationMode.Local,
                    HttpVersion = HttpVersion.Version20,
                    HttpVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
                    Timeout = TimeSpan.FromSeconds(20),
                });

                return await QueryWithRetryAsync(client, domain, type);
            }
            catch (Exception ex)
            {
                exception = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
        }

        exception!.Throw();
        throw new InvalidOperationException("No DNS over HTTPS resolver was configured.");
    }

    [Fact]
    public async Task Query_A_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.True(response.Header.IsResponse);
        Assert.NotEmpty(response.Answers);

        var aRecords = response.Answers.OfType<DnsARecord>().ToList();
        Assert.NotEmpty(aRecords);
        Assert.All(aRecords, r => Assert.Equal(System.Net.Sockets.AddressFamily.InterNetwork, r.Address.AddressFamily));
    }

    [Fact]
    public async Task Query_AAAA_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.AAAA);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var aaaaRecords = response.Answers.OfType<DnsAaaaRecord>().ToList();
        Assert.NotEmpty(aaaaRecords);
        Assert.All(aaaaRecords, r => Assert.Equal(System.Net.Sockets.AddressFamily.InterNetworkV6, r.Address.AddressFamily));
    }

    [Fact]
    public async Task Query_MX_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.MX, "google.com");

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var mxRecords = response.Answers.OfType<DnsMxRecord>().ToList();
        Assert.NotEmpty(mxRecords);
        Assert.All(mxRecords, r =>
        {
            Assert.NotEmpty(r.Exchange);
            Assert.True(r.Preference >= 0);
        });
    }

    [Fact]
    public async Task Query_TXT_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.TXT, "google.com");

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var txtRecords = response.Answers.OfType<DnsTxtRecord>().ToList();
        Assert.NotEmpty(txtRecords);
        Assert.All(txtRecords, r => Assert.NotEmpty(r.Text));
    }

    [Fact]
    public async Task Query_NS_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.NS);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var nsRecords = response.Answers.OfType<DnsNsRecord>().ToList();
        Assert.NotEmpty(nsRecords);
        Assert.All(nsRecords, r => Assert.NotEmpty(r.NameServer));
    }

    [Fact]
    public async Task Query_SOA_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.SOA);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var soaRecords = response.Answers.OfType<DnsSoaRecord>().ToList();
        Assert.NotEmpty(soaRecords);
        Assert.All(soaRecords, r =>
        {
            Assert.NotEmpty(r.PrimaryNameServer);
            Assert.NotEmpty(r.ResponsibleMailbox);
            Assert.True(r.Serial > 0);
        });
    }

    [Fact]
    public async Task Query_CNAME_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.CNAME, "www.microsoft.com");

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        // www.microsoft.com has CNAME records
        var cnameRecords = response.Answers.OfType<DnsCnameRecord>().ToList();
        Assert.NotEmpty(cnameRecords);
        Assert.All(cnameRecords, r => Assert.NotEmpty(r.CanonicalName));
    }

    [Fact]
    public async Task Query_CAA_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.CAA, "google.com");

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var caaRecords = response.Answers.OfType<DnsCaaRecord>().ToList();
        Assert.NotEmpty(caaRecords);
        Assert.All(caaRecords, r =>
        {
            Assert.NotEmpty(r.Tag);
            Assert.NotEmpty(r.Value);
        });
    }

    [Fact]
    public async Task Query_HTTPS_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.HTTPS, "cloudflare.com");

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var svcbRecords = response.Answers.OfType<DnsSvcbRecord>().ToList();
        Assert.NotEmpty(svcbRecords);
    }

    [Fact]
    public async Task Query_NxDomain()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.A, "this-domain-surely-does-not-exist-xyz999.com");

        Assert.Equal(DnsResponseCode.NameError, response.Header.ResponseCode);
    }

    [Fact]
    public async Task Query_RecursionDesired()
    {
        SkipIfResolverUnreachable();

        using var client = CreateDoHClient();
        var response = await QueryWithRetryAsync(client, "example.com", DnsQueryType.A);

        Assert.True(response.Header.RecursionDesired);
        Assert.True(response.Header.RecursionAvailable);
    }

    [Fact]
    public async Task ReverseLookup_IPv4()
    {
        SkipIfResolverUnreachable();

        using var client = CreateDoHClient();
        var response = await ReverseLookupWithRetryAsync(client, IPAddress.Parse("1.1.1.1"));

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var ptrRecords = response.Answers.OfType<DnsPtrRecord>().ToList();
        Assert.NotEmpty(ptrRecords);
        Assert.Contains(ptrRecords, r => r.DomainName.Contains("one.one.one.one", StringComparison.OrdinalIgnoreCase)
                                      || r.DomainName.Contains("cloudflare", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ReverseLookup_IPv6()
    {
        SkipIfResolverUnreachable();

        using var client = CreateDoHClient();
        var response = await ReverseLookupWithRetryAsync(client, IPAddress.Parse("2606:4700:4700::1111"));

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var ptrRecords = response.Answers.OfType<DnsPtrRecord>().ToList();
        Assert.NotEmpty(ptrRecords);
    }

    [Fact]
    public async Task Query_IDN_Unicode()
    {
        SkipIfResolverUnreachable();

        using var client = CreateDoHClient();
        var response = await QueryWithRetryAsync(client, "münchen.de", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
    }

    [Fact]
    public async Task Query_Punycode()
    {
        SkipIfResolverUnreachable();

        using var client = CreateDoHClient();
        var response = await QueryWithRetryAsync(client, "xn--mnchen-3ya.de", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
    }

    [Fact]
    public async Task Query_DNSSEC_AD_Flag()
    {
        SkipIfResolverUnreachable();

        using var client = new DnsClient(CloudflareDoH, DnsClientProtocol.Https, new DnsClientOptions
        {
            DnssecOk = true,
        });

        var query = new DnsQueryMessage
        {
            RecursionDesired = true,
        };
        query.Questions.Add(new DnsQuestion("cloudflare.com", DnsQueryType.A));
        query.EdnsOptions = new DnsEdnsOptions
        {
            UdpPayloadSize = 4096,
            DnssecOk = true,
        };

        var response = await SendWithRetryAsync(client, query);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        // Cloudflare should set AD flag for DNSSEC-signed domains when queried with DO flag
        Assert.True(response.Header.AuthenticatedData);
    }

    [Fact]
    public async Task Query_DNSSEC_LocalValidation()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithLocalValidationFallbackAsync("cloudflare.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.Equal(DnssecValidationStatus.Secure, response.DnssecValidationResult.Status);
    }

    [Fact]
    public async Task Query_DNSKEY_Record()
    {
        SkipIfResolverUnreachable();

        using var client = new DnsClient(CloudflareDoH, DnsClientProtocol.Https, new DnsClientOptions
        {
            DnssecOk = true,
        });

        var query = new DnsQueryMessage
        {
            RecursionDesired = true,
        };
        query.Questions.Add(new DnsQuestion("cloudflare.com", DnsQueryType.DNSKEY));
        query.EdnsOptions = new DnsEdnsOptions
        {
            UdpPayloadSize = 4096,
            DnssecOk = true,
        };

        var response = await SendWithRetryAsync(client, query);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var dnskeyRecords = response.Answers.OfType<DnsDnskeyRecord>().ToList();
        Assert.NotEmpty(dnskeyRecords);
        Assert.All(dnskeyRecords, r =>
        {
            Assert.Equal(3, r.Protocol); // DNSSEC protocol must be 3
            Assert.NotEmpty(r.PublicKey);
        });
    }

    [Fact]
    public async Task Query_DS_Record()
    {
        SkipIfResolverUnreachable();

        using var client = new DnsClient(CloudflareDoH, DnsClientProtocol.Https, new DnsClientOptions
        {
            DnssecOk = true,
        });

        var query = new DnsQueryMessage
        {
            RecursionDesired = true,
        };
        query.Questions.Add(new DnsQuestion("cloudflare.com", DnsQueryType.DS));
        query.EdnsOptions = new DnsEdnsOptions
        {
            UdpPayloadSize = 4096,
            DnssecOk = true,
        };

        var response = await SendWithRetryAsync(client, query);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var dsRecords = response.Answers.OfType<DnsDsRecord>().ToList();
        Assert.NotEmpty(dsRecords);
        Assert.All(dsRecords, r =>
        {
            Assert.True(r.KeyTag > 0);
            Assert.NotEmpty(r.Digest);
        });
    }

    [Fact]
    public async Task Query_SRV_Record()
    {
        SkipIfResolverUnreachable();

        var response = await QueryWithFallbackAsync(DnsQueryType.SRV, "_sip._tcp.example.com");

        // SRV might not exist for this domain, just check no protocol error
        Assert.True(response.Header.ResponseCode is DnsResponseCode.NoError or DnsResponseCode.NameError);
    }

    [Fact]
    public async Task Query_WithDnsOverHttps_Quad9()
    {
        SkipIfResolverUnreachable();

        using var client = CreateDoHClient(Quad9DoH, timeout: TimeSpan.FromSeconds(20));
        var response = await QueryWithRetryAsync(client, "example.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.NotEmpty(response.Answers);
    }

    [Fact]
    public async Task Query_DefaultClassIsIN()
    {
        SkipIfResolverUnreachable();

        using var client = CreateDoHClient();
        var response = await QueryWithRetryAsync(client, "example.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.Single(response.Questions);
        Assert.Equal(DnsQueryClass.IN, response.Questions[0].QueryClass);
    }

    [Fact]
    public async Task Query_MultipleAnswers()
    {
        SkipIfResolverUnreachable();

        using var client = CreateDoHClient();
        var response = await QueryWithRetryAsync(client, "google.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.NotEmpty(response.Answers);
    }

    [Fact]
    public async Task Query_RRSIG_Record()
    {
        SkipIfResolverUnreachable();

        using var client = new DnsClient(CloudflareDoH, DnsClientProtocol.Https, new DnsClientOptions
        {
            DnssecOk = true,
        });

        var query = new DnsQueryMessage
        {
            RecursionDesired = true,
        };
        query.Questions.Add(new DnsQuestion("cloudflare.com", DnsQueryType.A));
        query.EdnsOptions = new DnsEdnsOptions
        {
            UdpPayloadSize = 4096,
            DnssecOk = true,
        };

        var response = await SendWithRetryAsync(client, query);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        // With DO flag, response should include RRSIG records
        var rrsigRecords = response.Answers.OfType<DnsRrsigRecord>().ToList();
        Assert.NotEmpty(rrsigRecords);
        Assert.All(rrsigRecords, r =>
        {
            Assert.NotEmpty(r.SignerName);
            Assert.NotEmpty(r.Signature);
        });
    }

    [Fact]
    public async Task Query_NSEC_InAuthoritySection()
    {
        SkipIfResolverUnreachable();

        using var client = new DnsClient(CloudflareDoH, DnsClientProtocol.Https, new DnsClientOptions
        {
            DnssecOk = true,
        });

        var query = new DnsQueryMessage
        {
            RecursionDesired = true,
        };
        query.Questions.Add(new DnsQuestion("nonexistent-dnssec-test-xyz999.com", DnsQueryType.A));
        query.EdnsOptions = new DnsEdnsOptions
        {
            UdpPayloadSize = 4096,
            DnssecOk = true,
        };

        var response = await SendWithRetryAsync(client, query);

        // For NXDOMAIN with DNSSEC, authority section should contain SOA and possibly NSEC/NSEC3 records
        Assert.Equal(DnsResponseCode.NameError, response.Header.ResponseCode);
        Assert.NotEmpty(response.Authorities);
    }

    [Fact]
    public async Task Query_UDP()
    {
        SkipIfEndpointUnreachable(CloudflareIP, DnsClientProtocol.Udp);

        using var client = new DnsClient(CloudflareIP, DnsClientProtocol.Udp);
        var response = await QueryWithRetryAsync(client, "example.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.NotEmpty(response.Answers);
    }

    [Fact]
    public async Task Query_TCP()
    {
        SkipIfEndpointUnreachable(CloudflareIP, DnsClientProtocol.Tcp);

        using var client = new DnsClient(CloudflareIP, DnsClientProtocol.Tcp);
        var response = await QueryWithRetryAsync(client, "example.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.NotEmpty(response.Answers);
    }

    [Fact]
    public async Task Query_DoT()
    {
        SkipIfEndpointUnreachable(CloudflareIP, DnsClientProtocol.Tls);

        using var client = new DnsClient(CloudflareIP, DnsClientProtocol.Tls);
        var response = await QueryWithRetryAsync(client, "example.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.NotEmpty(response.Answers);
    }

    [Fact]
    public async Task Query_DoQ()
    {
        // A bare return would report this as a passing test that asserted nothing.
        global::Xunit.Assert.SkipUnless(System.Net.Quic.QuicConnection.IsSupported, "QUIC is not supported on this platform.");
        SkipIfEndpointUnreachable(AdGuardDoQ, DnsClientProtocol.Quic);

        using var client = new DnsClient(AdGuardDoQ, DnsClientProtocol.Quic);
        var response = await QueryWithRetryAsync(client, "example.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.NotEmpty(response.Answers);
    }

    // The tests below query a DNS server that runs on the loopback interface, so they do not depend on the network.
    // They hold the examples of the documentation (docs/Dns).

    [Fact]
    public async Task Local_Query_ReturnsTheAddresses()
    {
        await using var server = await LocalDnsServer.StartAsync();
        var serverAddress = server.Address;

        #region DnsClient_GettingStarted
        using var client = new DnsClient(serverAddress, DnsClientProtocol.Udp);
        var response = await client.QueryAsync("www.example.com", DnsQueryType.A);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        var addresses = response.Answers.OfType<DnsARecord>().Select(record => record.Address).ToList();
        Assert.Equal([IPAddress.Parse("192.0.2.10")], addresses);
        #endregion
    }

    [Fact]
    public async Task Local_Query_ReadsTypedRecords()
    {
        await using var server = await LocalDnsServer.StartAsync();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        #region DnsClient_ReadRecords
        var mxResponse = await client.QueryAsync("example.com", DnsQueryType.MX);
        var mailServer = Assert.Single(mxResponse.Answers.OfType<DnsMxRecord>());
        Assert.Equal((ushort)10, mailServer.Preference);
        Assert.Equal("mail.example.com", mailServer.Exchange);
        Assert.Equal(300u, mailServer.TimeToLive);

        var txtResponse = await client.QueryAsync("example.com", DnsQueryType.TXT);
        var txt = Assert.Single(txtResponse.Answers.OfType<DnsTxtRecord>());
        Assert.Equal(["v=spf1 -all"], txt.Text);
        #endregion
    }

    [Fact]
    public async Task Local_Query_DescribesEveryRecordType()
    {
        await using var server = await LocalDnsServer.StartAsync();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        #region DnsClient_SwitchOnRecords
        var response = await client.QueryAsync("example.com", DnsQueryType.ANY);

        var lines = new List<string>();
        foreach (var record in response.Answers)
        {
            lines.Add(record switch
            {
                DnsARecord a => $"A {a.Address}",
                DnsMxRecord mx => $"MX {mx.Preference} {mx.Exchange}",
                DnsTxtRecord txt => $"TXT {string.Join(" ", txt.Text)}",
                DnsUnknownRecord unknown => $"{unknown.RecordType} ({unknown.Data.Length} bytes)",
                _ => record.RecordType.ToString(),
            });
        }

        Assert.Equal(["A 192.0.2.1", "MX 10 mail.example.com", "TXT v=spf1 -all"], lines);
        #endregion
    }

    [Fact]
    public async Task Local_Query_GetIPAddresses()
    {
        await using var server = await LocalDnsServer.StartAsync();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        #region DnsClient_GetIPAddresses
        var ipv4 = await client.QueryAsync("www.example.com", DnsQueryType.A);
        var ipv6 = await client.QueryAsync("www.example.com", DnsQueryType.AAAA);

        var addresses = ipv4.Answers.Concat(ipv6.Answers).GetIPAddresses().ToList();
        Assert.Equal([IPAddress.Parse("192.0.2.10"), IPAddress.Parse("2001:db8::10")], addresses);
        #endregion
    }

    [Fact]
    public async Task Local_Query_NameError()
    {
        await using var server = await LocalDnsServer.StartAsync();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        #region DnsClient_NameError
        var response = await client.QueryAsync("missing.example.com", DnsQueryType.A);

        // NXDOMAIN is an answer, not an exception
        Assert.Equal(DnsResponseCode.NameError, response.Header.ResponseCode);
        Assert.Empty(response.Answers);

        // The SOA record of the zone says how long the absence may be cached
        var soa = Assert.Single(response.Authorities.OfType<DnsSoaRecord>());
        Assert.Equal(60u, soa.Minimum);
        #endregion
    }

    [Fact]
    public async Task Local_ReverseLookup()
    {
        await using var server = await LocalDnsServer.StartAsync();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        #region DnsClient_LocalReverseLookup
        // Queries the PTR record of 10.2.0.192.in-addr.arpa
        var response = await client.ReverseLookupAsync(IPAddress.Parse("192.0.2.10"));

        var ptr = Assert.Single(response.Answers.OfType<DnsPtrRecord>());
        Assert.Equal("www.example.com", ptr.DomainName);
        #endregion
    }

    [Fact]
    public async Task Local_Query_InternationalizedName()
    {
        await using var server = await LocalDnsServer.StartAsync();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        #region DnsClient_LocalIdn
        // Sent as xn--bcher-kva.example.com
        var response = await client.QueryAsync("bücher.example.com", DnsQueryType.A);

        var record = Assert.Single(response.Answers.OfType<DnsARecord>());
        Assert.Equal("xn--bcher-kva.example.com", record.Name);
        #endregion
    }

    [Fact]
    public async Task Local_SendAsync_CustomMessage()
    {
        await using var server = await LocalDnsServer.StartAsync();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        #region DnsClient_SendAsync
        var query = new DnsQueryMessage
        {
            RecursionDesired = false,
            EdnsOptions = new DnsEdnsOptions { UdpPayloadSize = 1400 },
        };
        query.Questions.Add(new DnsQuestion("www.example.com", DnsQueryType.AAAA));

        var response = await client.SendAsync(query);

        var record = Assert.Single(response.Answers.OfType<DnsAaaaRecord>());
        Assert.Equal(IPAddress.Parse("2001:db8::10"), record.Address);
        Assert.False(response.Header.RecursionDesired);
        #endregion
    }

    [Fact]
    public async Task Local_TruncatedAnswer_IsRetriedOverTcp()
    {
        await using var server = await LocalDnsServer.StartAsync();
        var serverAddress = server.Address;

        #region DnsClient_Truncation
        using var client = new DnsClient(serverAddress, DnsClientProtocol.Udp);
        var response = await client.QueryAsync("big.example.com", DnsQueryType.TXT);

        // The answer does not fit in a UDP message: the client asked again over TCP
        Assert.False(response.Header.IsTruncated);
        Assert.HasCount(40, response.Answers);

        using var udpOnlyClient = new DnsClient(serverAddress, DnsClientProtocol.Udp, new DnsClientOptions
        {
            RetryTruncatedOverTcp = false,
        });
        var truncatedResponse = await udpOnlyClient.QueryAsync("big.example.com", DnsQueryType.TXT);
        Assert.True(truncatedResponse.Header.IsTruncated);
        #endregion
    }

    [Fact]
    public async Task Local_Query_Timeout()
    {
        await using var server = await LocalDnsServer.StartAsync();
        var serverAddress = server.Address;

        #region DnsClient_Timeout
        // The server never answers queries for slow.example.com
        using var client = new DnsClient(serverAddress, DnsClientProtocol.Udp, new DnsClientOptions
        {
            Timeout = TimeSpan.FromSeconds(1),
        });

        await Assert.ThrowsAsync<TimeoutException>(() => client.QueryAsync("slow.example.com", DnsQueryType.A));
        #endregion
    }

    [Fact]
    public async Task Local_Query_OverTcp()
    {
        await using var server = await LocalDnsServer.StartAsync();

        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });
        var response = await client.QueryAsync("www.example.com", DnsQueryType.A);

        Assert.Equal(IPAddress.Parse("192.0.2.10"), Assert.Single(response.Answers.OfType<DnsARecord>()).Address);
    }

    [Fact]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation", Justification = "The local server has a self-signed certificate")]
    public async Task Local_Query_OverQuic_SendsMessageIdZero()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
        {
            global::Xunit.Assert.Skip("QUIC is not supported on this platform.");
            return;
        }

        using var certificate = CreateSelfSignedCertificate();
        await using var server = await LocalDnsServer.StartAsync(certificate);
        using var transport = new DnsQuicTransport("127.0.0.1", server.QuicEndPoint!, DnsConnectionOptions.Default)
        {
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        };
        using var client = new DnsClient(transport, DnsClientProtocol.Quic, new DnsClientOptions { Timeout = LocalServerTimeout });

        var response = await client.QueryAsync("www.example.com", DnsQueryType.A, TestContext.Current.CancellationToken);

        Assert.Equal(0, response.Header.Id);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), Assert.Single(response.Answers.OfType<DnsARecord>()).Address);
        Assert.Equal([(ushort)0], server.QuicQueryIds);
    }

    [Fact]
    public async Task Local_ZoneTransfer_ReturnsTheWholeZone()
    {
        await using var server = LocalZoneTransferServer.Start();
        var serverAddress = server.Address;

        #region DnsClient_ZoneTransfer
        using var client = new DnsClient(serverAddress, DnsClientProtocol.Tcp);

        var records = new List<DnsRecord>();
        await foreach (var message in client.TransferZoneAsync("example.com"))
        {
            Assert.Equal(DnsResponseCode.NoError, message.Header.ResponseCode);
            records.AddRange(message.Answers);
        }

        // The transfer starts and ends with the SOA record of the zone
        Assert.Equal(2u, Assert.IsType<DnsSoaRecord>(records[0]).Serial);
        Assert.Equal(2u, Assert.IsType<DnsSoaRecord>(records[^1]).Serial);

        var addresses = records.OfType<DnsARecord>().Select(record => $"{record.Name} {record.Address}").ToList();
        Assert.Equal(["www.example.com 192.0.2.11", "mail.example.com 192.0.2.20"], addresses);
        #endregion
    }

    [Fact]
    public async Task Local_ZoneTransfer_OverAUdpClient_UsesTcp()
    {
        await using var server = LocalZoneTransferServer.Start();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        var messages = await ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken));

        Assert.HasCount(3, messages);
        Assert.Empty(messages[1].Questions);
    }

    [Fact]
    public async Task Local_IncrementalZoneTransfer_ReturnsTheDifferences()
    {
        await using var server = LocalZoneTransferServer.Start();
        var serverAddress = server.Address;

        #region DnsClient_IncrementalZoneTransfer
        using var client = new DnsClient(serverAddress, DnsClientProtocol.Tcp);

        // The client has the version 1 of the zone
        var records = new List<DnsRecord>();
        await foreach (var message in client.TransferZoneAsync("example.com", currentSerial: 1))
        {
            records.AddRange(message.Answers);
        }

        // The current SOA record, then each version: its old SOA record and the deleted records, its new SOA record and
        // the added records, and the current SOA record again
        var lines = records.Select(record => record switch
        {
            DnsSoaRecord soa => $"SOA {soa.Serial}",
            DnsARecord a => $"A {a.Name} {a.Address}",
            _ => record.RecordType.ToString(),
        }).ToList();
        Assert.Equal(["SOA 2", "SOA 1", "A www.example.com 192.0.2.10", "SOA 2", "A www.example.com 192.0.2.11", "SOA 2"], lines);
        #endregion
    }

    [Fact]
    public async Task Local_IncrementalZoneTransfer_UpToDate_ReturnsTheSoaRecordAlone()
    {
        await using var server = LocalZoneTransferServer.Start();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        var messages = await ToListAsync(client.TransferZoneAsync("example.com", currentSerial: 2, XunitCancellationToken));

        var soa = Assert.IsType<DnsSoaRecord>(Assert.Single(Assert.Single(messages).Answers));
        Assert.Equal(2u, soa.Serial);
    }

    [Fact]
    public async Task Local_ZoneTransfer_WithTsig()
    {
        await using var server = LocalZoneTransferServer.Start(new DnsTsigKey("transfer-key", DnsTsigAlgorithm.HmacSha256, Convert.FromBase64String("xnRdh6uLqXIbHHeRPrsytA3ZCoYbpSUjYWBRftgDE/s=")));
        var serverAddress = server.Address;

        #region DnsClient_Tsig
        // The name, algorithm and secret of the key configured on the server
        var key = new DnsTsigKey("transfer-key", DnsTsigAlgorithm.HmacSha256, Convert.FromBase64String("xnRdh6uLqXIbHHeRPrsytA3ZCoYbpSUjYWBRftgDE/s="));
        using var client = new DnsClient(serverAddress, DnsClientProtocol.Tcp, new DnsClientOptions
        {
            TsigKey = key,
        });

        // Every query is signed, and every response is verified: an unsigned or forged response throws
        var recordCount = 0;
        await foreach (var message in client.TransferZoneAsync("example.com"))
        {
            Assert.Equal(DnsResponseCode.NoError, message.Header.ResponseCode);
            recordCount += message.Answers.Count;
        }

        Assert.Equal(5, recordCount);
        #endregion
    }

    [Fact]
    public async Task Local_ZoneTransfer_WithTsig_AcceptsUnsignedMessagesBetweenSignedOnes()
    {
        var key = new DnsTsigKey("transfer-key", DnsTsigAlgorithm.HmacSha512, Convert.FromBase64String("xnRdh6uLqXIbHHeRPrsytA3ZCoYbpSUjYWBRftgDE/s="));
        await using var server = LocalZoneTransferServer.Start(key, isSigned: index => index is not 1);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout, TsigKey = key });

        var messages = await ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken));

        Assert.HasCount(3, messages);
        Assert.Empty(messages[1].AdditionalRecords.OfType<DnsTsigRecord>());
    }

    [Fact]
    public async Task Local_ZoneTransfer_WithTsig_TamperedUnsignedMessage_IsNeverReturned()
    {
        var key = new DnsTsigKey("transfer-key", DnsTsigAlgorithm.HmacSha256, Convert.FromBase64String("xnRdh6uLqXIbHHeRPrsytA3ZCoYbpSUjYWBRftgDE/s="));
        await using var server = LocalZoneTransferServer.Start(respond: query =>
        {
            var responses = LocalZoneTransferServer.AnswerZoneTransfer(query, key, isSigned: index => index is not 1);

            // An attacker changes the address of www.example.com in the unsigned message: its last byte comes before
            // the 32 bytes of the record of mail.example.com
            responses[1][^33] ^= 0x01;
            return responses;
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout, TsigKey = key });

        var received = new List<DnsResponseMessage>();
        await Assert.ThrowsAsync<DnsProtocolException>(async () =>
        {
            await foreach (var message in client.TransferZoneAsync("example.com", XunitCancellationToken))
            {
                received.Add(message);
            }
        });

        // The first message is signed; the unsigned one is held until the next signature, which fails
        Assert.Single(received);
    }

    [Fact]
    public async Task Local_ZoneTransfer_SlowConsumer_DoesNotTimeOut()
    {
        await using var server = LocalZoneTransferServer.Start();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = TimeSpan.FromSeconds(1) });

        var count = 0;
        await foreach (var message in client.TransferZoneAsync("example.com", XunitCancellationToken))
        {
            // Processing a message takes longer than the timeout, which only applies to reading the messages
            if (count++ is 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), XunitCancellationToken);
            }
        }

        Assert.Equal(3, count);
    }

    [Fact]
    public async Task Local_ZoneTransfer_WithCookies_BadCookie_IsRetriedWithTheServerCookie()
    {
        var connections = 0;
        await using var server = LocalZoneTransferServer.Start(respond: query =>
        {
            Interlocked.Increment(ref connections);
            var cookie = DnsTestMessages.GetCookie(query)!;
            if (cookie.Length is 8)
                return [DnsTestMessages.CreateResponse(query, [], responseCode: DnsResponseCode.BadCookie, cookie: [.. cookie, 1, 2, 3, 4, 5, 6, 7, 8])];

            return LocalZoneTransferServer.AnswerZoneTransfer(query, key: null, isSigned: null);
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout, EnableCookies = true });

        var messages = await ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken));

        Assert.HasCount(3, messages);
        Assert.Equal(2, connections);
    }

    [Fact]
    public async Task Local_ZoneTransfer_WithTsig_UnsignedLastMessage_IsRejected()
    {
        var key = new DnsTsigKey("transfer-key", DnsTsigAlgorithm.HmacSha256, Convert.FromBase64String("xnRdh6uLqXIbHHeRPrsytA3ZCoYbpSUjYWBRftgDE/s="));
        await using var server = LocalZoneTransferServer.Start(key, isSigned: index => index is not 2);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout, TsigKey = key });

        await Assert.ThrowsAsync<DnsProtocolException>(() => ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken)));
    }

    [Fact]
    public async Task Local_ZoneTransfer_WithTheWrongTsigKey_ReturnsTheTsigError()
    {
        await using var server = LocalZoneTransferServer.Start(new DnsTsigKey("transfer-key", DnsTsigAlgorithm.HmacSha256, Convert.FromBase64String("xnRdh6uLqXIbHHeRPrsytA3ZCoYbpSUjYWBRftgDE/s=")));
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions
        {
            Timeout = LocalServerTimeout,
            TsigKey = new DnsTsigKey("transfer-key", DnsTsigAlgorithm.HmacSha256, new byte[32]),
        });

        var message = Assert.Single(await ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken)));

        Assert.Equal(DnsResponseCode.BadSignature, message.Header.ResponseCode);
        Assert.Empty(message.Answers);
    }

    [Fact]
    public async Task Local_ZoneTransfer_Refused_ReturnsTheResponseCode()
    {
        await using var server = LocalZoneTransferServer.Start(respond: query => [DnsTestMessages.CreateResponse(query, [], responseCode: DnsResponseCode.Refused)]);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        var message = Assert.Single(await ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken)));

        Assert.Equal(DnsResponseCode.Refused, message.Header.ResponseCode);
    }

    [Fact]
    public async Task Local_ZoneTransfer_ConnectionClosedBeforeTheEnd_Throws()
    {
        await using var server = LocalZoneTransferServer.Start(respond: query => [DnsTestMessages.CreateResponse(query, [DnsTestMessages.Soa("example.com", 2), DnsTestMessages.A("www.example.com", "192.0.2.1")])]);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        var exception = await Assert.ThrowsAsync<DnsProtocolException>(() => ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken)));
        Assert.Contains("closed the connection", exception.Message);
    }

    [Fact]
    public async Task Local_ZoneTransfer_NotStartingWithAnSoaRecord_Throws()
    {
        await using var server = LocalZoneTransferServer.Start(respond: query => [DnsTestMessages.CreateResponse(query, [DnsTestMessages.A("www.example.com", "192.0.2.1")])]);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        await Assert.ThrowsAsync<DnsProtocolException>(() => ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken)));
    }

    [Fact]
    public async Task Local_ZoneTransfer_RecordsAfterTheFinalSoaRecord_Throws()
    {
        await using var server = LocalZoneTransferServer.Start(respond: query =>
        [
            DnsTestMessages.CreateResponse(query, [DnsTestMessages.Soa("example.com", 2), DnsTestMessages.Soa("example.com", 2), DnsTestMessages.A("www.example.com", "192.0.2.1")]),
        ]);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        await Assert.ThrowsAsync<DnsProtocolException>(() => ToListAsync(client.TransferZoneAsync("example.com", XunitCancellationToken)));
    }

    [Fact]
    public async Task Local_Query_WithCookies()
    {
        var serverCookie = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var receivedCookies = new ConcurrentQueue<byte[]?>();
        await using var server = LocalZoneTransferServer.Start(respond: query =>
        {
            var cookie = DnsTestMessages.GetCookie(query);
            receivedCookies.Enqueue(cookie);
            return [DnsTestMessages.CreateResponse(query, [DnsTestMessages.A("www.example.com", "192.0.2.10")], cookie: [.. cookie!.AsSpan(0, 8), .. serverCookie])];
        });
        var serverAddress = server.Address;

        #region DnsClient_Cookies
        using var client = new DnsClient(serverAddress, DnsClientProtocol.Tcp, new DnsClientOptions
        {
            EnableCookies = true,
        });

        // The first query sends a client cookie; the next ones also return the cookie the server sent back
        var response = await client.QueryAsync("www.example.com", DnsQueryType.A);
        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        response = await client.QueryAsync("www.example.com", DnsQueryType.A);
        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        #endregion

        Assert.Equal([8, 16], receivedCookies.Select(cookie => cookie!.Length));
    }

    private static IPAddress GetAddress(DnsResponseMessage response) => Assert.Single(response.Answers.OfType<DnsARecord>()).Address;

    private static byte[] WithAnotherId(byte[] message)
    {
        message = [.. message];
        message[1] ^= 0xFF;
        return message;
    }

    public static TheoryData<string> InvalidDatagrams => ["other-id", "too-short", "other-question", "query", "malformed"];

    [Theory]
    [MemberData(nameof(InvalidDatagrams))]
    public async Task Udp_InvalidDatagramBeforeTheResponse_IsIgnored(string kind)
    {
        await using var server = new ScriptedDnsServer(udp: query => [CreateInvalidDatagram(query, kind), ScriptedDnsServer.Answer(query)]);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        var response = await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(response));
        Assert.Equal(0, server.ConnectionCount);
    }

    [Theory]
    [MemberData(nameof(InvalidDatagrams))]
    public async Task Udp_OnlyInvalidDatagrams_TimesOut(string kind)
    {
        await using var server = new ScriptedDnsServer(udp: query => [CreateInvalidDatagram(query, kind), CreateInvalidDatagram(query, kind)]);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = TimeSpan.FromSeconds(1) });

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken));

        Assert.Contains("2 invalid datagram(s) were ignored", exception.Message);
    }

    private static byte[] CreateInvalidDatagram(byte[] query, string kind)
    {
        var answer = ScriptedDnsServer.Answer(query);
        switch (kind)
        {
            case "other-id":
                return WithAnotherId(answer);
            case "too-short":
                return [1, 2, 3];
            case "other-question":
                answer[13] = (byte)'2';
                return answer;
            case "query":
                return query;
            case "malformed":
                return answer[..^1];
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    [Fact]
    public async Task Udp_WithATsigKey_UnsignedResponseBeforeTheSignedOne_IsIgnored()
    {
        var key = new DnsTsigKey("key", DnsTsigAlgorithm.HmacSha256, RandomNumberGenerator.GetBytes(32));
        await using var server = new ScriptedDnsServer(udp: query =>
        {
            var forged = DnsTestMessages.CreateResponse(query, [DnsTestMessages.A("1.example.com", "203.0.113.1")]);
            var signed = DnsTestMessages.SignResponses([ScriptedDnsServer.Answer(query)], key, DnsTestMessages.VerifyQuerySignature(query, key)!, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return [forged, signed[0]];
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout, TsigKey = key });

        var response = await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(response));
    }

    [Fact]
    public async Task Udp_TruncatedResponseCutAnywhereAfterTheQuestion_IsRetriedOverTcp()
    {
        var removedLength = 0;
        var remainingLength = 0;
        await using var server = new ScriptedDnsServer(udp: query =>
        {
            var answer = CreateTruncatedAnswer(query);
            remainingLength = answer.Length - removedLength - DnsTestMessages.GetQuestionSectionEnd(query);
            return [WithAnotherId(answer[..^removedLength]), answer[..^removedLength]];
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout });

        do
        {
            var response = await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);

            Assert.False(response.Header.IsTruncated);
            Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(response));
            removedLength++;
        }
        while (remainingLength > 0);

        Assert.True(removedLength > 30);
        Assert.Equal(1, server.ConnectionCount);
    }

    [Fact]
    public async Task Udp_TruncatedResponseWithoutRetry_ReturnsTheRecordsBeforeTheCut()
    {
        var removedLength = 0;
        await using var server = new ScriptedDnsServer(udp: query => [CreateTruncatedAnswer(query)[..^removedLength]]);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout, RetryTruncatedOverTcp = false });

        var counts = new List<int>();
        foreach (var length in new[] { 0, 1, 7, 29, 30, 58 })
        {
            removedLength = length;
            var response = await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);
            Assert.True(response.Header.IsTruncated);
            counts.Add(response.Answers.Count);
        }

        // Each record has 29 bytes
        Assert.Equal([2, 1, 1, 1, 0, 0], counts);
        Assert.Equal(0, server.ConnectionCount);
    }

    private static byte[] CreateTruncatedAnswer(byte[] query)
    {
        var answer = DnsTestMessages.CreateResponse(query, [DnsTestMessages.A("1.example.com", "203.0.113.1"), DnsTestMessages.A("1.example.com", "203.0.113.2")]);
        answer[2] |= 0x02; // TC
        return answer;
    }

    [Fact]
    public async Task Udp_WithCookies_ResponseWithoutTheExpectedCookie_IsNotAccepted()
    {
        var queryCount = 0;
        await using var server = new ScriptedDnsServer(
            udp: query => ++queryCount is 1 ? [AnswerWithCookie(query)] : [DnsTestMessages.CreateResponse(query, [DnsTestMessages.A("1.example.com", "203.0.113.1")])],
            tcp: async (connection, _, cancellationToken) =>
            {
                while (await connection.ReadMessageAsync(cancellationToken) is { } query)
                {
                    await connection.WriteMessageAsync(AnswerWithCookie(query), cancellationToken);
                }
            });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout, EnableCookies = true });

        Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken)));
        Assert.Equal(0, server.ConnectionCount);

        // The server still sends cookies over TCP, so its cookie is kept, and the next forged response is refused too
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken)));
            Assert.Equal(1, server.ConnectionCount);
        }

        static byte[] AnswerWithCookie(byte[] query)
        {
            byte[] cookie = [.. DnsTestMessages.GetCookie(query)!.AsSpan(0, 8), 1, 2, 3, 4, 5, 6, 7, 8];
            return DnsTestMessages.CreateResponse(query, [DnsTestMessages.A("1.example.com", "192.0.2.1")], cookie: cookie);
        }
    }

    [Fact]
    public async Task Udp_WithCookies_ServerThatStopsSendingCookies_IsUsedAgainOverUdp()
    {
        var udpQueryCount = 0;
        var tcpQueryCount = 0;
        await using var server = new ScriptedDnsServer(
            udp: query =>
            {
                byte[]? cookie = ++udpQueryCount is 1 ? [.. DnsTestMessages.GetCookie(query)!.AsSpan(0, 8), 1, 2, 3, 4, 5, 6, 7, 8] : null;
                return [DnsTestMessages.CreateResponse(query, [], cookie: cookie)];
            },
            tcp: async (connection, _, cancellationToken) =>
            {
                while (await connection.ReadMessageAsync(cancellationToken) is { } query)
                {
                    tcpQueryCount++;
                    await connection.WriteMessageAsync(ScriptedDnsServer.Answer(query), cancellationToken);
                }
            });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout, EnableCookies = true });

        for (var i = 0; i < 5; i++)
        {
            await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);
        }

        Assert.Equal(5, udpQueryCount);
        Assert.Equal(1, tcpQueryCount);
    }

    [Fact]
    public async Task Udp_WithCookies_ServerThatNeverSendsCookies_IsNotQueriedOverTcp()
    {
        await using var server = new ScriptedDnsServer(udp: query => [ScriptedDnsServer.Answer(query)]);
        using var client = new DnsClient(server.Address, DnsClientProtocol.Udp, new DnsClientOptions { Timeout = LocalServerTimeout, EnableCookies = true });

        for (var i = 0; i < 3; i++)
        {
            await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);
        }

        Assert.Equal(0, server.ConnectionCount);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 10)]
    public async Task Tcp_SequentialQueries_ShareAConnectionUnlessDisabled(bool reuseConnections, int expectedConnectionCount)
    {
        await using var server = new ScriptedDnsServer();
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout, ReuseConnections = reuseConnections });

        for (var i = 0; i < 10; i++)
        {
            var response = await client.QueryAsync(i.ToString(CultureInfo.InvariantCulture) + ".example.com", DnsQueryType.A, XunitCancellationToken);
            Assert.Equal(new IPAddress([192, 0, 2, (byte)i]), GetAddress(response));
        }

        Assert.Equal(expectedConnectionCount, server.ConnectionCount);
    }

    [Fact]
    public async Task Tcp_ConcurrentQueries_ShareAConnectionAndCanBeAnsweredInAnyOrder()
    {
        await using var server = new ScriptedDnsServer(tcp: async (connection, _, cancellationToken) =>
        {
            var queries = new List<byte[]>();
            while (queries.Count < 10 && await connection.ReadMessageAsync(cancellationToken) is { } query)
            {
                queries.Add(query);
            }

            foreach (var query in Enumerable.Reverse(queries))
            {
                await connection.WriteMessageAsync(ScriptedDnsServer.Answer(query), cancellationToken);
            }

            await ScriptedDnsServer.AnswerEveryQueryAsync(connection, 0, cancellationToken);
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        // Two queries with the same random identifier would not share the connection
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => client.SendAsync(CreateQuery(i.ToString(CultureInfo.InvariantCulture) + ".example.com", id: (ushort)i), XunitCancellationToken)));

        Assert.Equal(Enumerable.Range(0, 10).Select(i => new IPAddress([192, 0, 2, (byte)i])), responses.Select(GetAddress));
        Assert.Equal(1, server.ConnectionCount);
    }

    [Fact]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation", Justification = "The local server has a self-signed certificate")]
    public async Task Tls_SequentialAndConcurrentQueries_ShareAConnection()
    {
        using var certificate = CreateSelfSignedCertificate();
        await using var server = new ScriptedDnsServer(certificate: certificate);
        using var transport = new DnsTlsTransport("127.0.0.1", server.EndPoint, DnsConnectionOptions.Default)
        {
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        };
        using var client = new DnsClient(transport, DnsClientProtocol.Tls, new DnsClientOptions { Timeout = LocalServerTimeout });

        await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);
        // Two queries with the same random identifier would not share the connection
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => client.SendAsync(CreateQuery(i.ToString(CultureInfo.InvariantCulture) + ".example.com", id: (ushort)i), XunitCancellationToken)));

        Assert.Equal(Enumerable.Range(0, 10).Select(i => new IPAddress([192, 0, 2, (byte)i])), responses.Select(GetAddress));
        Assert.Equal(1, server.ConnectionCount);
    }

    [Fact]
    public async Task Tcp_ServerThatClosesTheConnectionAfterEachAnswer_FailsNoQuery()
    {
        await using var server = new ScriptedDnsServer(tcp: async (connection, _, cancellationToken) =>
        {
            if (await connection.ReadMessageAsync(cancellationToken) is { } query)
            {
                await connection.WriteMessageAsync(ScriptedDnsServer.Answer(query), cancellationToken);
            }
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        for (var i = 0; i < 20; i++)
        {
            await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);
        }

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => client.QueryAsync(i.ToString(CultureInfo.InvariantCulture) + ".example.com", DnsQueryType.A, XunitCancellationToken)));
        Assert.Equal(Enumerable.Range(0, 10).Select(i => new IPAddress([192, 0, 2, (byte)i])), responses.Select(GetAddress));
    }

    [Fact]
    public async Task Tcp_ServerThatClosesANewConnectionWithoutAnswering_FailsTheQuery()
    {
        await using var server = new ScriptedDnsServer(tcp: async (connection, _, cancellationToken) => await connection.ReadMessageAsync(cancellationToken));
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        await Assert.ThrowsAnyAsync<IOException>(() => client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken));

        Assert.Equal(1, server.ConnectionCount);
    }

    [Fact]
    public async Task Tcp_ResponseWithAnotherId_FailsTheQuery()
    {
        await using var server = new ScriptedDnsServer(tcp: async (connection, _, cancellationToken) =>
        {
            while (await connection.ReadMessageAsync(cancellationToken) is { } query)
            {
                await connection.WriteMessageAsync(WithAnotherId(ScriptedDnsServer.Answer(query)), cancellationToken);
            }
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken));
    }

    [Fact]
    public async Task Tcp_CanceledQuery_DoesNotAffectTheOtherQueriesOfTheConnection()
    {
        var firstQueryReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answerFirstQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ScriptedDnsServer(tcp: async (connection, connectionIndex, cancellationToken) =>
        {
            if (connectionIndex is not 0)
            {
                await ScriptedDnsServer.AnswerEveryQueryAsync(connection, connectionIndex, cancellationToken);
                return;
            }

            var firstQuery = await connection.ReadMessageAsync(cancellationToken);
            firstQueryReceived.SetResult();
            var secondQuery = await connection.ReadMessageAsync(cancellationToken);
            await connection.WriteMessageAsync(ScriptedDnsServer.Answer(secondQuery!), cancellationToken);
            var thirdQuery = await connection.ReadMessageAsync(cancellationToken);
            await answerFirstQuery.Task.WaitAsync(cancellationToken);
            await connection.WriteMessageAsync(ScriptedDnsServer.Answer(firstQuery!), cancellationToken);
            await connection.WriteMessageAsync(ScriptedDnsServer.Answer(thirdQuery!), cancellationToken);
            await ScriptedDnsServer.AnswerEveryQueryAsync(connection, connectionIndex, cancellationToken);
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);

        var firstTask = client.SendAsync(CreateQuery("1.example.com", id: 1), cts.Token);
        await firstQueryReceived.Task;
        Assert.Equal(IPAddress.Parse("192.0.2.2"), GetAddress(await client.SendAsync(CreateQuery("2.example.com", id: 2), XunitCancellationToken)));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstTask);

        // The response to the canceled query is still expected on the connection, so its identifier is not used again there
        var thirdTask = client.SendAsync(CreateQuery("3.example.com", id: 3), XunitCancellationToken);
        Assert.Equal(1, server.ConnectionCount);
        Assert.Equal(IPAddress.Parse("192.0.2.4"), GetAddress(await client.SendAsync(CreateQuery("4.example.com", id: 1), XunitCancellationToken)));
        Assert.Equal(2, server.ConnectionCount);

        answerFirstQuery.SetResult();
        Assert.Equal(IPAddress.Parse("192.0.2.3"), GetAddress(await thirdTask));
        Assert.Equal(IPAddress.Parse("192.0.2.5"), GetAddress(await client.SendAsync(CreateQuery("5.example.com", id: 1), XunitCancellationToken)));
        Assert.Equal(2, server.ConnectionCount);
    }

    private static DnsQueryMessage CreateQuery(string name, ushort id)
    {
        var message = new DnsQueryMessage { Id = id };
        message.Questions.Add(new DnsQuestion(name, DnsQueryType.A));
        return message;
    }

    [Fact]
    public async Task Tcp_ConcurrentQueriesWithTheSameId_UseAnotherConnection()
    {
        var queryCount = 0;
        var allReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ScriptedDnsServer(tcp: async (connection, _, cancellationToken) =>
        {
            while (await connection.ReadMessageAsync(cancellationToken) is { } query)
            {
                if (Interlocked.Increment(ref queryCount) is 3)
                {
                    allReceived.SetResult();
                }

                await allReceived.Task.WaitAsync(cancellationToken);
                await connection.WriteMessageAsync(ScriptedDnsServer.Answer(query), cancellationToken);
            }
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => client.SendAsync(CreateQuery(i.ToString(CultureInfo.InvariantCulture) + ".example.com", id: 42), XunitCancellationToken)));

        Assert.Equal(Enumerable.Range(0, 3).Select(i => new IPAddress([192, 0, 2, (byte)i])), responses.Select(GetAddress));
        Assert.Equal(3, server.ConnectionCount);
    }

    [Fact]
    public async Task Tcp_IdleConnection_IsClosedAfterTheIdleTimeout()
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ScriptedDnsServer(tcp: async (connection, connectionIndex, cancellationToken) =>
        {
            await ScriptedDnsServer.AnswerEveryQueryAsync(connection, connectionIndex, cancellationToken);
            closed.TrySetResult();
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout, ConnectionIdleTimeout = TimeSpan.FromMilliseconds(100) });

        await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30), XunitCancellationToken);
        await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(2, server.ConnectionCount);
    }

    [Fact]
    public async Task Tcp_ConnectionThatNoLongerAnswers_IsNotReusedAfterATimeout()
    {
        await using var server = new ScriptedDnsServer(tcp: async (connection, connectionIndex, cancellationToken) =>
        {
            if (connectionIndex is 0)
            {
                // Answers once, then reads the queries without answering, as when the server disappears from the network
                await connection.WriteMessageAsync(ScriptedDnsServer.Answer((await connection.ReadMessageAsync(cancellationToken))!), cancellationToken);
                while (await connection.ReadMessageAsync(cancellationToken) is not null)
                {
                }
            }
            else
            {
                await ScriptedDnsServer.AnswerEveryQueryAsync(connection, connectionIndex, cancellationToken);
            }
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = TimeSpan.FromSeconds(1) });

        await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);
        await Assert.ThrowsAsync<TimeoutException>(() => client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken));
        await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(2, server.ConnectionCount);
    }

    [Fact]
    public async Task Tcp_Dispose_EndsTheQueriesInProgress()
    {
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ScriptedDnsServer(tcp: async (connection, _, cancellationToken) =>
        {
            await connection.ReadMessageAsync(cancellationToken);
            received.TrySetResult();
            await connection.ReadMessageAsync(cancellationToken);
        });
        var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        var query = client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken);
        await received.Task;
        client.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => query);
    }

    [Fact]
    public async Task Tcp_ServerThatCannotBeReached_FailsEveryQuery()
    {
        string address;
        await using (var server = new ScriptedDnsServer())
        {
            address = server.Address;
        }

        using var client = new DnsClient(address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = TimeSpan.FromSeconds(30) });

        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Assert.ThrowsAsync<SocketException>(() => client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken))));
    }

    [Fact]
    public async Task Tcp_WithATsigKey_SignedQueriesShareAConnection()
    {
        var key = new DnsTsigKey("key", DnsTsigAlgorithm.HmacSha256, RandomNumberGenerator.GetBytes(32));
        await using var server = new ScriptedDnsServer(tcp: async (connection, _, cancellationToken) =>
        {
            while (await connection.ReadMessageAsync(cancellationToken) is { } query)
            {
                var signed = DnsTestMessages.SignResponses([ScriptedDnsServer.Answer(query)], key, DnsTestMessages.VerifyQuerySignature(query, key)!, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                await connection.WriteMessageAsync(signed[0], cancellationToken);
            }
        });
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout, TsigKey = key });

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => client.QueryAsync(i.ToString(CultureInfo.InvariantCulture) + ".example.com", DnsQueryType.A, XunitCancellationToken)));

        Assert.Equal(Enumerable.Range(0, 5).Select(i => new IPAddress([192, 0, 2, (byte)i])), responses.Select(GetAddress));
        Assert.Equal(1, server.ConnectionCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation", Justification = "The local server has a self-signed certificate")]
    public async Task Stream_ManyQueriesWithoutAnswer_DoNotBlockTheNextOnes(bool useTls)
    {
        using var certificate = CreateSelfSignedCertificate();
        using var heldQueries = new HeldQueries(maxCountPerConnection: 16);
        await using var server = new ScriptedDnsServer(tcp: (connection, _, cancellationToken) => heldQueries.HandleConnectionAsync(connection, cancellationToken), certificate: useTls ? certificate : null);
        using IDnsTransport transport = useTls
            ? new DnsTlsTransport("127.0.0.1", server.EndPoint, DnsConnectionOptions.Default) { RemoteCertificateValidationCallback = (_, _, _, _) => true }
            : new DnsTcpTransport(server.EndPoint, DnsConnectionOptions.Default);
        using var client = new DnsClient(transport, useTls ? DnsClientProtocol.Tls : DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        // As many queries as the server handles at once for a connection
        var tasks = Enumerable.Range(0, 16).Select(i => client.SendAsync(CreateQuery("1.held.example.com", id: (ushort)i), XunitCancellationToken)).ToArray();
        await heldQueries.WaitForQueriesAsync(tasks.Length);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(IPAddress.Parse("192.0.2.2"), GetAddress(await client.SendAsync(CreateQuery("2.example.com", id: (ushort)(100 + i)), XunitCancellationToken)));
        }

        Assert.All(tasks, task => Assert.False(task.IsCompleted));
        Assert.Equal(2, server.ConnectionCount);

        heldQueries.Release();
        Assert.All(await Task.WhenAll(tasks), response => Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(response)));
        Assert.Equal(2, server.ConnectionCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Https_Redirect_IsOnlyFollowedByTheHandlerOfTheCaller(bool useCallerHandler)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        var requestCount = 0;
        app.MapPost("/dns-query", () => Results.Redirect("/other", permanent: true, preserveMethod: true));
        app.MapPost("/other", async (HttpContext context) =>
        {
            Interlocked.Increment(ref requestCount);
            using var query = new MemoryStream();
            await context.Request.Body.CopyToAsync(query, context.RequestAborted);
            return Results.Bytes(ScriptedDnsServer.Answer(query.ToArray()), "application/dns-message");
        });
        await app.StartAsync(XunitCancellationToken);

        using var handler = useCallerHandler ? new SocketsHttpHandler() : null;
        using var transport = new DnsHttpsTransport(new Uri(app.Urls.Single() + "/dns-query"), handler, HttpVersion.Version20, HttpVersionPolicy.RequestVersionOrLower);
        using var client = new DnsClient(transport, DnsClientProtocol.Https, new DnsClientOptions { Timeout = LocalServerTimeout });

        if (useCallerHandler)
        {
            Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(await client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken)));
        }
        else
        {
            var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken));
            Assert.Equal(HttpStatusCode.PermanentRedirect, exception.StatusCode);
        }

        Assert.Equal(useCallerHandler ? 1 : 0, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Tcp_ManyQueriesWithoutAnswer_UseABoundedNumberOfConnections()
    {
        using var heldQueries = new HeldQueries(maxCountPerConnection: int.MaxValue);
        await using var server = new ScriptedDnsServer(tcp: (connection, _, cancellationToken) => heldQueries.HandleConnectionAsync(connection, cancellationToken));
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        var count = (DnsConnectionPool.MaxSharedConnections * DnsConnectionPool.MaxWaitingQueriesPerConnection) + 50;
        var tasks = Enumerable.Range(0, count).Select(i => client.SendAsync(CreateQuery("1.held.example.com", id: (ushort)i), XunitCancellationToken)).ToArray();
        await heldQueries.WaitForQueriesAsync(count);
        Assert.Equal(DnsConnectionPool.MaxSharedConnections, server.ConnectionCount);

        heldQueries.Release();
        Assert.All(await Task.WhenAll(tasks), response => Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(response)));
        await client.SendAsync(CreateQuery("2.example.com", id: 1), XunitCancellationToken);
        Assert.Equal(DnsConnectionPool.MaxSharedConnections, server.ConnectionCount);
    }

    [Fact]
    public async Task Tcp_ManyCanceledQueriesWithoutAnswer_AreNotFollowedByOthersOnTheirConnection()
    {
        using var heldQueries = new HeldQueries(maxCountPerConnection: int.MaxValue);
        await using var server = new ScriptedDnsServer(tcp: (connection, _, cancellationToken) => heldQueries.HandleConnectionAsync(connection, cancellationToken));
        using var client = new DnsClient(server.Address, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = LocalServerTimeout });

        for (var i = 0; i < DnsConnectionPool.MaxCanceledQueriesPerConnection; i++)
        {
            Assert.InRange(server.ConnectionCount, 0, 1);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
            var task = client.SendAsync(CreateQuery("1.held.example.com", id: (ushort)i), cts.Token);
            await heldQueries.WaitForQueriesAsync(1);

            // The connection is alive: it answers another query
            await client.SendAsync(CreateQuery("2.example.com", id: 100), XunitCancellationToken);
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        }

        await client.SendAsync(CreateQuery("2.example.com", id: 100), XunitCancellationToken);
        Assert.Equal(2, server.ConnectionCount);
    }

    [Fact]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation", Justification = "The local server has a self-signed certificate")]
    public async Task Quic_ManyQueriesWithoutAnswer_DoNotBlockTheNextOnes()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
        {
            global::Xunit.Assert.Skip("QUIC is not supported on this platform.");
            return;
        }

        const int MaxStreams = 16;
        using var certificate = CreateSelfSignedCertificate();
        var serverOptions = new QuicServerConnectionOptions
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            MaxInboundBidirectionalStreams = MaxStreams,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ApplicationProtocols = [new SslApplicationProtocol("doq")],
            },
        };
        await using var listener = await QuicListener.ListenAsync(new System.Net.Quic.QuicListenerOptions
        {
            ListenEndPoint = QuicTestHelpers.GetUnusedLoopbackEndPoint(),
            ApplicationProtocols = [new SslApplicationProtocol("doq")],
            ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(serverOptions),
        }, XunitCancellationToken);

        using var transport = new DnsQuicTransport("127.0.0.1", listener.LocalEndPoint, DnsConnectionOptions.Default)
        {
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        };
        using var client = new DnsClient(transport, DnsClientProtocol.Quic, new DnsClientOptions { Timeout = LocalServerTimeout });

        // The first connection is accepted before the second one opens, so their order is known
        var tasks = StartQueries(DnsConnectionPool.MaxWaitingQueriesPerConnection);
        await using var firstConnection = await listener.AcceptConnectionAsync(XunitCancellationToken);
        tasks = [.. tasks, .. StartQueries(MaxStreams - tasks.Length)];
        await using var secondConnection = await listener.AcceptConnectionAsync(XunitCancellationToken);
        var nextQuery = client.QueryAsync("2.example.com", DnsQueryType.A, XunitCancellationToken);

#pragma warning disable CA2000 // Dispose objects before losing scope - the QUIC connections own their streams
        var streams = new List<(QuicStream Stream, byte[] Query)>();
        for (var i = 0; i < MaxStreams + 1; i++)
        {
            // The first connection has as many queries as it can have before the next ones use another connection
            var connection = streams.Count < DnsConnectionPool.MaxWaitingQueriesPerConnection ? firstConnection : secondConnection;
            var stream = await connection.AcceptInboundStreamAsync(XunitCancellationToken);
            streams.Add((stream, (await new DnsStreamConnection(stream, owner: null).ReadMessageAsync(XunitCancellationToken))!));
        }

        // The next query is answered before the other ones
        foreach (var (stream, query) in streams.OrderByDescending(item => Protocol.DnsMessageEncoder.DecodeResponse(item.Query).Questions[0].Name, StringComparer.Ordinal))
        {
            await new DnsStreamConnection(stream, owner: null).WriteMessageAsync(ScriptedDnsServer.Answer(query), XunitCancellationToken);
            stream.CompleteWrites();
            Assert.Equal(IPAddress.Parse("192.0.2.2"), GetAddress(await nextQuery));
        }
#pragma warning restore CA2000

        Assert.All(await Task.WhenAll(tasks), response => Assert.Equal(IPAddress.Parse("192.0.2.1"), GetAddress(response)));

        Task<DnsResponseMessage>[] StartQueries(int count)
        {
            return Enumerable.Range(0, count).Select(_ => client.QueryAsync("1.example.com", DnsQueryType.A, XunitCancellationToken)).ToArray();
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation", Justification = "The local server has a self-signed certificate")]
    public async Task Quic_Queries_ShareAConnectionAndOpenANewOneWhenItIsClosed()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
        {
            global::Xunit.Assert.Skip("QUIC is not supported on this platform.");
            return;
        }

        using var certificate = CreateSelfSignedCertificate();
        var serverOptions = new QuicServerConnectionOptions
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ApplicationProtocols = [new SslApplicationProtocol("doq")],
            },
        };
        await using var listener = await QuicListener.ListenAsync(new System.Net.Quic.QuicListenerOptions
        {
            ListenEndPoint = QuicTestHelpers.GetUnusedLoopbackEndPoint(),
            ApplicationProtocols = [new SslApplicationProtocol("doq")],
            ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(serverOptions),
        }, XunitCancellationToken);

        using var transport = new DnsQuicTransport("127.0.0.1", listener.LocalEndPoint, DnsConnectionOptions.Default)
        {
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        };
        using var client = new DnsClient(transport, DnsClientProtocol.Quic, new DnsClientOptions { Timeout = LocalServerTimeout });

        for (var connectionIndex = 0; connectionIndex < 2; connectionIndex++)
        {
            var acceptTask = listener.AcceptConnectionAsync(XunitCancellationToken).AsTask();
            var queries = Enumerable.Range(0, 5).Select(i => client.QueryAsync(i.ToString(CultureInfo.InvariantCulture) + ".example.com", DnsQueryType.A, XunitCancellationToken)).ToArray();
            await using var connection = await acceptTask;
            await AnswerAsync(connection, queries.Length);
            var responses = await Task.WhenAll(queries);
            Assert.Equal(Enumerable.Range(0, 5).Select(i => new IPAddress([192, 0, 2, (byte)i])), responses.Select(GetAddress));

            var sequentialQuery = client.QueryAsync("7.example.com", DnsQueryType.A, XunitCancellationToken);
            await AnswerAsync(connection, count: 1);
            Assert.Equal(IPAddress.Parse("192.0.2.7"), GetAddress(await sequentialQuery));

            // The next queries must open a new connection
            await connection.CloseAsync(0, XunitCancellationToken);
        }

#pragma warning disable CA2000 // Dispose objects before losing scope - the QUIC connection owns its streams
        static async Task AnswerAsync(QuicConnection connection, int count)
        {
            var streams = new List<(QuicStream Stream, byte[] Query)>();
            for (var i = 0; i < count; i++)
            {
                var stream = await connection.AcceptInboundStreamAsync(XunitCancellationToken);
                var query = await new DnsStreamConnection(stream, owner: null).ReadMessageAsync(XunitCancellationToken);
                streams.Add((stream, query!));
            }

            foreach (var (stream, query) in Enumerable.Reverse(streams))
            {
                await new DnsStreamConnection(stream, owner: null).WriteMessageAsync(ScriptedDnsServer.Answer(query), XunitCancellationToken);
                stream.CompleteWrites();
            }
        }
#pragma warning restore CA2000
    }

    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var result = new List<T>();
        await foreach (var item in source)
        {
            result.Add(item);
        }

        return result;
    }

    /// <summary>
    /// A DNS server on the loopback interface that answers each TCP connection with the messages of a handler. The
    /// default handler serves the zone transfers of example.com: its version 2 changed the address of www.example.com.
    /// </summary>
    private sealed class LocalZoneTransferServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<byte[], IReadOnlyList<byte[]>> _respond;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        private LocalZoneTransferServer(Func<byte[], IReadOnlyList<byte[]>> respond)
        {
            _respond = respond;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Address = "127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
            _acceptLoop = AcceptAsync();
        }

        public string Address { get; }

        public static LocalZoneTransferServer Start(DnsTsigKey? key = null, Func<int, bool>? isSigned = null)
        {
            return new LocalZoneTransferServer(query => AnswerZoneTransfer(query, key, isSigned));
        }

        public static LocalZoneTransferServer Start(Func<byte[], IReadOnlyList<byte[]>> respond)
        {
            return new LocalZoneTransferServer(respond);
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            _listener.Stop();
            _listener.Dispose();
            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SocketException)
            {
            }

            _cts.Dispose();
        }

        public static List<byte[]> AnswerZoneTransfer(byte[] query, DnsTsigKey? key, Func<int, bool>? isSigned)
        {
            byte[]? requestMac = null;
            if (key is not null)
            {
                requestMac = DnsTestMessages.VerifyQuerySignature(query, key);
                if (requestMac is null)
                {
                    // RFC 8945 section 5.2.3: the signature of the query is not valid, the answer is unsigned
                    var error = DnsTestMessages.CreateResponse(query, [], responseCode: DnsResponseCode.NotAuthoritative);
                    return [Meziantou.Framework.DnsClient.Internal.DnsTsig.Sign(error, key, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), priorMac: [], unsignedMessages: [], timersOnly: false, DnsResponseCode.BadSignature, out _)];
                }
            }

            var request = Protocol.DnsMessageEncoder.DecodeResponse(query);
            List<List<DnsTestMessages.TestRecord>> messages;
            if (request.Questions[0].Type is DnsQueryType.AXFR)
            {
                messages =
                [
                    [DnsTestMessages.Soa("example.com", 2), new DnsTestMessages.TestRecord("example.com", DnsQueryType.NS, EncodeName("ns.example.com"))],
                    [DnsTestMessages.A("www.example.com", "192.0.2.11"), DnsTestMessages.A("mail.example.com", "192.0.2.20")],
                    [DnsTestMessages.Soa("example.com", 2)],
                ];
            }
            else if (request.Authorities.OfType<DnsSoaRecord>().Single().Serial >= 2)
            {
                messages = [[DnsTestMessages.Soa("example.com", 2)]];
            }
            else
            {
                messages =
                [
                    [DnsTestMessages.Soa("example.com", 2)],
                    [DnsTestMessages.Soa("example.com", 1), DnsTestMessages.A("www.example.com", "192.0.2.10"), DnsTestMessages.Soa("example.com", 2), DnsTestMessages.A("www.example.com", "192.0.2.11"), DnsTestMessages.Soa("example.com", 2)],
                ];
            }

            var responses = messages.Select((records, index) => DnsTestMessages.CreateResponse(query, records, includeQuestion: index is 0)).ToList();
            return key is null ? responses : DnsTestMessages.SignResponses(responses, key, requestMac!, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), isSigned);
        }

        private static byte[] EncodeName(string name)
        {
            using var writer = new Protocol.DnsWireWriter(64);
            writer.WriteDomainName(name);
            return writer.ToArray();
        }

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _ = HandleAsync(client);
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var lengthPrefix = new byte[2];
                    await stream.ReadExactlyAsync(lengthPrefix, _cts.Token);
                    var query = new byte[(lengthPrefix[0] << 8) | lengthPrefix[1]];
                    await stream.ReadExactlyAsync(query, _cts.Token);

                    foreach (var response in _respond(query))
                    {
                        await stream.WriteAsync(new byte[] { (byte)(response.Length >> 8), (byte)response.Length }, _cts.Token);
                        await stream.WriteAsync(response, _cts.Token);
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
                {
                }
            }
        }
    }

    /// <summary>
    /// A server on the loopback interface whose handlers get the raw queries: the UDP handler returns the datagrams to
    /// send, and the TCP handler gets each connection, over TLS when the server has a certificate.
    /// </summary>
    private sealed class ScriptedDnsServer : IAsyncDisposable
    {
        private readonly TcpListener _tcpListener;
        private readonly UdpClient _udpClient;
        private readonly Func<byte[], IReadOnlyList<byte[]>> _respondOverUdp;
        private readonly Func<DnsStreamConnection, int, CancellationToken, Task> _handleConnection;
        private readonly X509Certificate2? _certificate;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _udpLoop;
        private readonly Task _tcpLoop;
        private int _connectionCount;

        public ScriptedDnsServer(Func<byte[], IReadOnlyList<byte[]>>? udp = null, Func<DnsStreamConnection, int, CancellationToken, Task>? tcp = null, X509Certificate2? certificate = null)
        {
            _respondOverUdp = udp ?? (static _ => []);
            _handleConnection = tcp ?? AnswerEveryQueryAsync;
            _certificate = certificate;
            for (var attempt = 1; ; attempt++)
            {
                _tcpListener = new TcpListener(IPAddress.Loopback, 0);
                _tcpListener.Start();
                try
                {
                    _udpClient = new UdpClient((IPEndPoint)_tcpListener.LocalEndpoint);
                    break;
                }
                catch (SocketException) when (attempt < 100)
                {
                    _tcpListener.Dispose();
                }
            }

            EndPoint = (IPEndPoint)_tcpListener.LocalEndpoint;
            _udpLoop = RunUdpAsync();
            _tcpLoop = RunTcpAsync();
        }

        public IPEndPoint EndPoint { get; }

        public string Address => EndPoint.ToString();

        /// <summary>Gets the number of TCP connections the server accepted.</summary>
        public int ConnectionCount => Volatile.Read(ref _connectionCount);

        /// <summary>Answers the queries of a connection until the client closes it.</summary>
        public static async Task AnswerEveryQueryAsync(DnsStreamConnection connection, int connectionIndex, CancellationToken cancellationToken)
        {
            while (await connection.ReadMessageAsync(cancellationToken) is { } query)
            {
                await connection.WriteMessageAsync(Answer(query), cancellationToken);
            }
        }

        /// <summary>Answers a query with an address whose last byte is the first digit of the name, so that a response tells its query.</summary>
        public static byte[] Answer(byte[] query)
        {
            var name = Protocol.DnsMessageEncoder.DecodeResponse(query).Questions[0].Name;
            var digit = name.FirstOrDefault(char.IsAsciiDigit, '0') - '0';
            return DnsTestMessages.CreateResponse(query, [DnsTestMessages.A(name, "192.0.2." + digit.ToString(CultureInfo.InvariantCulture))]);
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            await _udpLoop;
            await _tcpLoop;
            _udpClient.Dispose();
            _tcpListener.Dispose();
            _cts.Dispose();
        }

        private async Task RunUdpAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var query = await _udpClient.ReceiveAsync(_cts.Token);
                    foreach (var datagram in _respondOverUdp(query.Buffer))
                    {
                        await _udpClient.SendAsync(datagram, query.RemoteEndPoint, _cts.Token);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException)
                {
                    // SocketException: the client closed its socket (ICMP port unreachable)
                }
            }
        }

        private async Task RunTcpAsync()
        {
            var connections = new List<Task>();
            try
            {
                while (true)
                {
                    var client = await _tcpListener.AcceptTcpClientAsync(_cts.Token);
                    connections.Add(HandleAsync(client, Interlocked.Increment(ref _connectionCount) - 1));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException) when (_cts.IsCancellationRequested)
            {
                // On Windows, an accept that starts while the token is canceled can fail with OperationAborted
            }

            await Task.WhenAll(connections);
        }

        private async Task HandleAsync(TcpClient client, int index)
        {
            using (client)
            {
                client.NoDelay = true;
                try
                {
                    Stream stream = client.GetStream();
                    if (_certificate is not null)
                    {
                        var sslStream = new SslStream(stream);
                        stream = sslStream;
                        await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _cts.Token);
                    }

                    await using var connection = new DnsStreamConnection(stream, client);
                    await _handleConnection(connection, index, _cts.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
                {
                }
            }
        }
    }

    /// <summary>Handles the connections of a server that answers the queries of the names with a "held" label only once they are released.</summary>
    private sealed class HeldQueries(int maxCountPerConnection) : IDisposable
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _received = new(0);

        public async Task WaitForQueriesAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                await _received.WaitAsync(XunitCancellationToken);
            }
        }

        public void Release() => _released.SetResult();

        public void Dispose() => _received.Dispose();

        public async Task HandleConnectionAsync(DnsStreamConnection connection, CancellationToken cancellationToken)
        {
            using var writeLock = new SemaphoreSlim(1);
            var answers = new List<Task>();
            try
            {
                while (await connection.ReadMessageAsync(cancellationToken) is { } query)
                {
                    if (!Protocol.DnsMessageEncoder.DecodeResponse(query).Questions[0].Name.Contains(".held.", StringComparison.Ordinal))
                    {
                        await AnswerAsync(query);
                        continue;
                    }

                    answers.Add(AnswerWhenReleasedAsync(query));
                    _received.Release();
                    if (answers.Count >= maxCountPerConnection)
                    {
                        // As the servers that do not read more queries until they answer the ones they have
                        await _released.Task.WaitAsync(cancellationToken);
                    }
                }
            }
            finally
            {
                await Task.WhenAll(answers).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            async Task AnswerWhenReleasedAsync(byte[] query)
            {
                await _released.Task.WaitAsync(cancellationToken);
                await AnswerAsync(query);
            }

            async Task AnswerAsync(byte[] query)
            {
                await writeLock.WaitAsync(cancellationToken);
                try
                {
                    await connection.WriteMessageAsync(ScriptedDnsServer.Answer(query), cancellationToken);
                }
                finally
                {
                    writeLock.Release();
                }
            }
        }
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", ecdsa, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(sanBuilder.Build());

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));

        // MsQuic built with OpenSSL (macOS, Linux) exports the certificate as PKCS #12, so the key must be exportable
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>
    /// A DNS server on the loopback interface that answers UDP and TCP queries, and DNS over QUIC queries when it has a
    /// certificate, for a small example.com zone.
    /// </summary>
    private sealed class LocalDnsServer : IAsyncDisposable
    {
        private static readonly ServerRecords.DnsSoaRecordData Soa = new()
        {
            PrimaryNameServer = "ns.example.com",
            ResponsibleMailbox = "hostmaster.example.com",
            Serial = 1,
            Refresh = 3600,
            Retry = 600,
            Expire = 86400,
            Minimum = 60,
        };

        private static readonly (string Name, ServerProtocol.DnsQueryType Type, ServerProtocol.DnsResourceRecordData Data)[] Zone =
        [
            ("example.com", ServerProtocol.DnsQueryType.A, new ServerRecords.DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }),
            ("example.com", ServerProtocol.DnsQueryType.MX, new ServerRecords.DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" }),
            ("example.com", ServerProtocol.DnsQueryType.TXT, new ServerRecords.DnsTxtRecordData { Text = ["v=spf1 -all"] }),
            ("www.example.com", ServerProtocol.DnsQueryType.A, new ServerRecords.DnsARecordData { Address = IPAddress.Parse("192.0.2.10") }),
            ("www.example.com", ServerProtocol.DnsQueryType.AAAA, new ServerRecords.DnsAaaaRecordData { Address = IPAddress.Parse("2001:db8::10") }),
            ("xn--bcher-kva.example.com", ServerProtocol.DnsQueryType.A, new ServerRecords.DnsARecordData { Address = IPAddress.Parse("192.0.2.20") }),
            ("10.2.0.192.in-addr.arpa", ServerProtocol.DnsQueryType.PTR, new ServerRecords.DnsPtrRecordData { DomainName = "www.example.com" }),
            .. Enumerable.Range(0, 40).Select(i => ("big.example.com", ServerProtocol.DnsQueryType.TXT, (ServerProtocol.DnsResourceRecordData)new ServerRecords.DnsTxtRecordData { Text = [new string((char)('a' + (i % 26)), 100)] })),
        ];

        private readonly WebApplication _app;
        private readonly ConcurrentQueue<ushort> _quicQueryIds;

        private LocalDnsServer(WebApplication app, int port, IPEndPoint? quicEndPoint, ConcurrentQueue<ushort> quicQueryIds)
        {
            _app = app;
            _quicQueryIds = quicQueryIds;
            Address = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
            QuicEndPoint = quicEndPoint;
        }

        public string Address { get; }

        /// <summary>Gets the DNS over QUIC endpoint, or <see langword="null"/> when the server was started without a certificate.</summary>
        public IPEndPoint? QuicEndPoint { get; }

        /// <summary>Gets the message IDs of the queries the server received over QUIC.</summary>
        public ushort[] QuicQueryIds => [.. _quicQueryIds];

        public static async Task<LocalDnsServer> StartAsync(X509Certificate2? quicCertificate = null)
        {
            const int MaxAttempts = 10;
            for (var attempt = 1; ; attempt++)
            {
                // The UDP and TCP listeners share a port, which is probed then released: another process can take it
                // in between, so the server is started again on another port when that happens.
                var port = FindPortAvailableOverTcpAndUdp();

                IPEndPoint? quicEndPoint = null;
                if (quicCertificate is not null)
                {
                    using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    quicEndPoint = (IPEndPoint)socket.LocalEndPoint!;
                }

                var builder = WebApplication.CreateBuilder();
                builder.Logging.ClearProviders();
                builder.AddDnsServer(options =>
                {
                    options.AddUdpListener(port, IPAddress.Loopback);
                    options.AddTcpListener(port, IPAddress.Loopback);
                    if (quicEndPoint is not null && quicCertificate is not null)
                    {
                        options.AddQuicListener(quicEndPoint.Port, quicCertificate, IPAddress.Loopback);
                    }
                });

                var quicQueryIds = new ConcurrentQueue<ushort>();
                var app = builder.Build();
                app.MapDnsHandler((context, cancellationToken) =>
                {
                    if (context.Protocol is ServerHandler.DnsServerProtocol.Quic)
                    {
                        quicQueryIds.Enqueue(context.Query.Id);
                    }

                    return HandleAsync(context, cancellationToken);
                });
                try
                {
                    await app.StartAsync();
                    return new LocalDnsServer(app, port, quicEndPoint, quicQueryIds);
                }
                catch (Exception exception) when (attempt < MaxAttempts && IsAddressAlreadyInUse(exception))
                {
                    await app.DisposeAsync();
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        private static async ValueTask<ServerProtocol.DnsMessage> HandleAsync(ServerHandler.DnsRequestContext context, CancellationToken cancellationToken)
        {
            var response = context.CreateResponse();
            response.IsAuthoritative = true;

            var question = context.Query.Questions[0];
            var name = question.Name.TrimEnd('.');
            if (string.Equals(name, "slow.example.com", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            var records = Zone.Where(record => string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (records.Count is 0)
            {
                response.ResponseCode = ServerProtocol.DnsResponseCode.NameError;
            }

            foreach (var record in records)
            {
                if (record.Type == question.Type || question.Type is ServerProtocol.DnsQueryType.ANY)
                {
                    response.Answers.Add(new ServerProtocol.DnsResourceRecord
                    {
                        Name = question.Name,
                        Type = record.Type,
                        Class = ServerProtocol.DnsQueryClass.IN,
                        TimeToLive = 300,
                        Data = record.Data,
                    });
                }
            }

            if (response.Answers.Count is 0)
            {
                response.Authorities.Add(new ServerProtocol.DnsResourceRecord
                {
                    Name = "example.com",
                    Type = ServerProtocol.DnsQueryType.SOA,
                    Class = ServerProtocol.DnsQueryClass.IN,
                    TimeToLive = 60,
                    Data = Soa,
                });
            }

            return response;
        }

        // The candidates are random ports of the dynamic range (RFC 6335), not ports that the system assigns. Windows
        // excludes blocks of ports from this range (Hyper-V, WinNAT), often 100 ports or more, and the blocks of TCP and
        // UDP are different. The system assigns consecutive ports that are only known to be usable over one protocol, so
        // all the attempts can fail in the same excluded block of the other protocol. With random ports, an attempt that
        // falls in a block does not make the next one fail.
        private static int FindPortAvailableOverTcpAndUdp()
        {
            const int MinDynamicPort = 49152;
            const int MaxAttempts = 100;
            for (var attempt = 1; ; attempt++)
            {
                var endPoint = new IPEndPoint(IPAddress.Loopback, RandomNumberGenerator.GetInt32(MinDynamicPort, IPEndPoint.MaxPort + 1));
                using var tcpSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                using var udpSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    tcpSocket.Bind(endPoint);
                    udpSocket.Bind(endPoint);
                    return endPoint.Port;
                }
                catch (SocketException exception) when (attempt < MaxAttempts && exception.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
                {
                }
            }
        }

        private static bool IsAddressAlreadyInUse(Exception exception)
        {
            if (exception is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied })
                return true;

            if (exception.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
                return true;

            // A hosted service failure can be reported as an AggregateException, whose InnerException is only the first
            // of its inner exceptions.
            if (exception is AggregateException aggregateException)
                return aggregateException.InnerExceptions.Any(IsAddressAlreadyInUse);

            return exception.InnerException is not null && IsAddressAlreadyInUse(exception.InnerException);
        }
    }
}
