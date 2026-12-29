using System.Net;
using Meziantou.DnsProxy;
using Meziantou.DnsProxy.History;
using Meziantou.DnsProxy.Proxy;
using Meziantou.Framework.DnsClient;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Meziantou.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using DnsServerQuestion = Meziantou.Framework.DnsServer.Protocol.DnsQuestion;

namespace Meziantou.Framework.DnsProxy.Tests;

public sealed class DnsProxyOptionsTests
{
    [Fact]
    public void DnsProxyOptions_Defaults_AreExpected()
    {
        var options = new DnsProxyOptions();
        options.ApplyDefaults();

        Assert.Equal(5053, options.DnsPort);
        Assert.Equal(5080, options.HttpPort);
        Assert.Equal(0, options.DnsOverHttpsPort);
        Assert.Equal("/dns-query", options.DnsOverHttpsPath);
        Assert.Equal(0, options.DnsOverTlsPort);
        Assert.Equal(0, options.DnsOverQuicPort);
        Assert.True(string.IsNullOrEmpty(options.CertificatePath));
        Assert.True(string.IsNullOrEmpty(options.CertificatePassword));
        Assert.False(options.HasSecureServerListenerConfigured);
        Assert.Equal(10_000, options.DiagnosticsHistoryCapacity);
        Assert.Equal(TimeSpan.FromMinutes(30), options.FilterRefreshInterval);
        Assert.Equal(DnsProxyOptions.GetDefaultBlockListCacheFolderPath(), options.BlockListCacheFolderPath);
        Assert.Equal(TimeSpan.FromMinutes(5), options.PositiveCacheDuration);
        Assert.Equal(TimeSpan.FromMinutes(5), options.NegativeCacheDuration);
        Assert.Equal(TimeSpan.FromHours(1), options.MaximumCacheDuration);
        Assert.Equal(10_000, options.MaxCacheEntries);
        Assert.Equal(32 * 1024 * 1024, options.MaxCacheSizeInBytes);
        Assert.Equal(600, options.MaxDnsQueriesPerClientPerMinute);
        Assert.Equal(64, options.RateLimitIPv6PrefixLength);
        Assert.Equal(4096, options.MaxConcurrentUdpQueries);
        Assert.True(options.FilterAliases);
        Assert.Equal(["127.0.0.1", "::1"], options.BindAddresses);
        Assert.True(options.UsesDefaultBindAddresses);
        Assert.Equal(DnssecValidationMode.None, options.DnssecValidationMode);
        Assert.Empty(options.CustomRecords);
        Assert.Collection(options.BootstrapDnsServers,
            item => Assert.Equal("9.9.9.9", item),
            item => Assert.Equal("149.112.112.112", item),
            item => Assert.Equal("1.1.1.1", item),
            item => Assert.Equal("1.0.0.1", item),
            item => Assert.Equal("2620:fe::fe", item),
            item => Assert.Equal("2620:fe::9", item),
            item => Assert.Equal("2606:4700:4700::1111", item),
            item => Assert.Equal("2606:4700:4700::1001", item));
        Assert.Collection(options.Filters,
            item =>
            {
                Assert.Equal("https://adguardteam.github.io/HostlistsRegistry/assets/filter_1.txt", item.Url);
                Assert.Equal("AdBlock", item.Format);
            },
            item =>
            {
                Assert.Equal("https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts", item.Url);
                Assert.Equal("Hosts", item.Format);
            });
        Assert.Collection(options.Upstreams,
            item =>
            {
                Assert.Equal("Cloudflare H3", item.Name);
                Assert.Equal(new Uri("h3://cloudflare-dns.com/dns-query"), item.Url);
                Assert.Equal(0, item.Priority);
            },
            item =>
            {
                Assert.Equal("NextDNS DoQ", item.Name);
                Assert.Equal(new Uri("quic://dns.nextdns.io"), item.Url);
                Assert.Equal(1, item.Priority);
            },
            item =>
            {
                Assert.Equal("Quad9 DoQ", item.Name);
                Assert.Equal(new Uri("quic://dns.quad9.net"), item.Url);
                Assert.Equal(2, item.Priority);
            },
            item =>
            {
                Assert.Equal("Cloudflare DoH", item.Name);
                Assert.Equal(new Uri("https://cloudflare-dns.com/dns-query"), item.Url);
                Assert.Equal(3, item.Priority);
            },
            item =>
            {
                Assert.Equal("NextDNS DoH", item.Name);
                Assert.Equal(new Uri("https://dns.nextdns.io"), item.Url);
                Assert.Equal(4, item.Priority);
            },
            item =>
            {
                Assert.Equal("Quad9 DoH", item.Name);
                Assert.Equal(new Uri("https://dns.quad9.net/dns-query"), item.Url);
                Assert.Equal(5, item.Priority);
            });
    }

    [Fact]
    public void CustomDnsRecordProvider_ReturnsSingleARecord()
    {
        var provider = CreateCustomDnsRecordProvider(
            new CustomDnsRecordOption { Domain = "Sample.Local.", Type = "A", Value = "192.168.1.11" });
        var response = new DnsMessage();

        Assert.True(provider.TryApply(new DnsServerQuestion("sample.local", DnsQueryType.A), response));

        var answer = Assert.Single(response.Answers);
        Assert.Equal("sample.local", answer.Name);
        Assert.Equal(DnsQueryType.A, answer.Type);
        Assert.Equal(DnsQueryClass.IN, answer.Class);
        Assert.Equal(60u, answer.TimeToLive);
        Assert.Equal(IPAddress.Parse("192.168.1.11"), Assert.IsType<DnsARecordData>(answer.Data).Address);
    }

    [Fact]
    public void CustomDnsRecordProvider_ReturnsMultipleValuesForSameEntry()
    {
        var provider = CreateCustomDnsRecordProvider(
            new CustomDnsRecordOption
            {
                Domain = "sample.local",
                Type = "A",
                Values = ["192.168.1.11", "192.168.1.12"],
            });
        var response = new DnsMessage();

        Assert.True(provider.TryApply(new DnsServerQuestion("sample.local", DnsQueryType.A), response));

        Assert.Equal(
            [IPAddress.Parse("192.168.1.11"), IPAddress.Parse("192.168.1.12")],
            response.Answers.Select(answer => Assert.IsType<DnsARecordData>(answer.Data).Address).ToArray());
    }

    [Fact]
    public void CustomDnsRecordProvider_SelectsQuestionType()
    {
        var provider = CreateCustomDnsRecordProvider(
            new CustomDnsRecordOption { Domain = "sample.local", Type = "A", Value = "192.168.1.11" },
            new CustomDnsRecordOption { Domain = "sample.local", Type = "AAAA", Value = "::1" });
        var response = new DnsMessage();

        Assert.True(provider.TryApply(new DnsServerQuestion("sample.local", DnsQueryType.AAAA), response));

        var answer = Assert.Single(response.Answers);
        Assert.Equal(DnsQueryType.AAAA, answer.Type);
        Assert.Equal(IPAddress.IPv6Loopback, Assert.IsType<DnsAaaaRecordData>(answer.Data).Address);
    }

    [Fact]
    public void CustomDnsRecordProvider_AnyReturnsAllTypesForDomain()
    {
        var provider = CreateCustomDnsRecordProvider(
            new CustomDnsRecordOption { Domain = "sample.local", Type = "A", Value = "192.168.1.11" },
            new CustomDnsRecordOption { Domain = "sample.local", Type = "TXT", Value = "hello" },
            new CustomDnsRecordOption { Domain = "other.local", Type = "A", Value = "192.168.1.13" });
        var response = new DnsMessage();

        Assert.True(provider.TryApply(new DnsServerQuestion("sample.local", DnsQueryType.ANY), response));

        Assert.Equal([DnsQueryType.A, DnsQueryType.TXT], response.Answers.Select(answer => answer.Type).ToArray());
    }

    [Fact]
    public void CustomDnsRecordProvider_SkipsInvalidRecords()
    {
        var provider = CreateCustomDnsRecordProvider(
            new CustomDnsRecordOption { Domain = "sample.local", Type = "A", Value = "::1" },
            new CustomDnsRecordOption { Domain = "sample.local", Type = "NotAType", Value = "192.168.1.11" },
            new CustomDnsRecordOption { Domain = "", Type = "A", Value = "192.168.1.12" });
        var response = new DnsMessage();

        Assert.False(provider.TryApply(new DnsServerQuestion("sample.local", DnsQueryType.A), response));
        Assert.Empty(response.Answers);
    }

    [Fact]
    public void CustomDnsRecordProvider_SupportsStructuredRecordTypes()
    {
        var provider = CreateCustomDnsRecordProvider(
            new CustomDnsRecordOption { Domain = "mx.local", Type = "MX", Value = "10 mail.sample.local" },
            new CustomDnsRecordOption { Domain = "srv.local", Type = "SRV", Value = "20 30 443 service.sample.local" },
            new CustomDnsRecordOption { Domain = "caa.local", Type = "CAA", Value = "0 issue letsencrypt.org" },
            new CustomDnsRecordOption { Domain = "ns.local", Type = "NS", Value = "ns.sample.local" },
            new CustomDnsRecordOption { Domain = "ptr.local", Type = "PTR", Value = "host.sample.local" },
            new CustomDnsRecordOption { Domain = "cname.local", Type = "CNAME", Value = "target.sample.local" });

        AssertCustomRecord<DnsMxRecordData>(provider, "mx.local", DnsQueryType.MX, data =>
        {
            Assert.Equal(10, data.Preference);
            Assert.Equal("mail.sample.local", data.Exchange);
        });
        AssertCustomRecord<DnsSrvRecordData>(provider, "srv.local", DnsQueryType.SRV, data =>
        {
            Assert.Equal(20, data.Priority);
            Assert.Equal(30, data.Weight);
            Assert.Equal(443, data.Port);
            Assert.Equal("service.sample.local", data.Target);
        });
        AssertCustomRecord<DnsCaaRecordData>(provider, "caa.local", DnsQueryType.CAA, data =>
        {
            Assert.Equal(0, data.Flags);
            Assert.Equal("issue", data.Tag);
            Assert.Equal("letsencrypt.org", data.Value);
        });
        AssertCustomRecord<DnsNsRecordData>(provider, "ns.local", DnsQueryType.NS, data => Assert.Equal("ns.sample.local", data.NameServer));
        AssertCustomRecord<DnsPtrRecordData>(provider, "ptr.local", DnsQueryType.PTR, data => Assert.Equal("host.sample.local", data.DomainName));
        AssertCustomRecord<DnsCnameRecordData>(provider, "cname.local", DnsQueryType.CNAME, data => Assert.Equal("target.sample.local", data.CanonicalName));
    }

    [Fact]
    public void DnsProxyOptions_HasSecureServerListenerConfigured_WhenAnySecurePortIsSet()
    {
        Assert.False(new DnsProxyOptions().HasSecureServerListenerConfigured);
        Assert.True(new DnsProxyOptions { DnsOverHttpsPort = 443 }.HasSecureServerListenerConfigured);
        Assert.True(new DnsProxyOptions { DnsOverTlsPort = 853 }.HasSecureServerListenerConfigured);
        Assert.True(new DnsProxyOptions { DnsOverQuicPort = 853 }.HasSecureServerListenerConfigured);
    }

    [Fact]
    public void RequestHistoryStore_UsesConfiguredCapacity()
    {
        var options = Options.Create(new DnsProxyOptions { DiagnosticsHistoryCapacity = 2 });
        var store = new RequestHistoryStore(options);

        for (var i = 0; i < 3; i++)
        {
            store.Add(new RequestHistoryEntry(
                TimestampUtc: DateTimeOffset.UtcNow.AddSeconds(i),
                Client: "127.0.0.1",
                Protocol: "Udp",
                QuestionName: $"example{i}.com",
                QuestionType: "A",
                Result: "Forwarded",
                Upstream: "Cloudflare",
                LatencyMs: 1,
                ResponseCode: "NoError",
                Answers: ["example.com A 1.2.3.4"]));
        }

        var snapshot = store.GetSnapshot();
        Assert.Equal(2, snapshot.Count);
        Assert.DoesNotContain(snapshot, item => item.QuestionName == "example0.com");
        Assert.Equal(["example2.com", "example1.com"], snapshot.Select(item => item.QuestionName).ToArray());
    }

    [Fact]
    public void ClientRateLimiter_EnforcesConfiguredLimitPerClient()
    {
        using var limiter = new ClientRateLimiter(
            Options.Create(new DnsProxyOptions
            {
                MaxDnsQueriesPerClientPerMinute = 2,
            }));
        var clientAddress = IPAddress.Parse("192.0.2.1");

        Assert.True(limiter.TryAcquire(clientAddress));
        Assert.True(limiter.TryAcquire(clientAddress));
        Assert.False(limiter.TryAcquire(clientAddress));
        Assert.True(limiter.TryAcquire(IPAddress.Parse("192.0.2.2")));
    }

    [Fact]
    public async Task ClientRateLimiter_LimitsTheUpstreamQueriesPerClient()
    {
        using var limiter = new ClientRateLimiter(Options.Create(new DnsProxyOptions { MaxConcurrentUpstreamQueriesPerClient = 1 })) { UpstreamQueryWaitTimeout = TimeSpan.FromMinutes(1) };
        var address = IPAddress.Parse("2001:db8::1");
        var lease = await limiter.AcquireUpstreamQueryAsync(address, XunitCancellationToken);
        Assert.True(lease.IsAcquired);

        // The addresses of a network are the same client
        var waitingQueries = Enumerable.Range(0, ClientRateLimiter.MaxWaitingQueriesPerClient).Select(_ => limiter.AcquireUpstreamQueryAsync(IPAddress.Parse("2001:db8::2"), XunitCancellationToken).AsTask()).ToArray();
        Assert.All(waitingQueries, query => Assert.False(query.IsCompleted));
        using (var refusedLease = await limiter.AcquireUpstreamQueryAsync(address, XunitCancellationToken))
        {
            Assert.False(refusedLease.IsAcquired);
        }

        using (var otherLease = await limiter.AcquireUpstreamQueryAsync(IPAddress.Parse("2001:db8:1::1"), XunitCancellationToken))
        {
            Assert.True(otherLease.IsAcquired);
        }

        foreach (var query in waitingQueries)
        {
            Assert.False(query.IsCompleted);
            lease.Dispose();
            lease = await query;
            Assert.True(lease.IsAcquired);
        }

        lease.Dispose();
    }

    [Fact]
    public async Task ClientRateLimiter_UpstreamQueries_ZeroDisablesTheLimit()
    {
        using var limiter = new ClientRateLimiter(Options.Create(new DnsProxyOptions { MaxConcurrentUpstreamQueriesPerClient = 0 }));
        for (var i = 0; i < 1000; i++)
        {
            Assert.True((await limiter.AcquireUpstreamQueryAsync(IPAddress.Loopback, XunitCancellationToken)).IsAcquired);
        }
    }

    [Fact]
    public void ClientRateLimiter_WhenDisabled_AllowsRequests()
    {
        using var limiter = new ClientRateLimiter(
            Options.Create(new DnsProxyOptions
            {
                MaxDnsQueriesPerClientPerMinute = 0,
            }));
        var clientAddress = IPAddress.Parse("192.0.2.1");

        Assert.True(limiter.TryAcquire(clientAddress));
        Assert.True(limiter.TryAcquire(clientAddress));
        Assert.True(limiter.TryAcquire(clientAddress));
    }

    [Fact]
    public void CustomDnsRecordProvider_DoesNotAnswerQueriesFromAnotherClass()
    {
        var provider = CreateCustomDnsRecordProvider(new CustomDnsRecordOption { Domain = "sample.local", Type = "A", Value = "192.168.1.11" });
        var response = new DnsMessage();

        Assert.False(provider.TryApply(new DnsServerQuestion("sample.local", DnsQueryType.A, DnsQueryClass.CH), response));
        Assert.Empty(response.Answers);
    }

    [Fact]
    public void ClientAccessPolicy_WithoutConfiguredNetworks_AllowsEveryClient()
    {
        var policy = CreateAccessPolicy();

        Assert.False(policy.HasRestrictions);
        Assert.True(policy.IsAllowed(IPAddress.Parse("203.0.113.7")));
    }

    [Fact]
    public void ClientAccessPolicy_AllowsClientsInsideTheConfiguredNetworks()
    {
        var policy = CreateAccessPolicy("192.168.1.0/24", "203.0.113.7");

        Assert.True(policy.HasRestrictions);
        Assert.True(policy.IsAllowed(IPAddress.Parse("192.168.1.42")));
        Assert.True(policy.IsAllowed(IPAddress.Parse("203.0.113.7")));
    }

    [Fact]
    public void ClientAccessPolicy_RejectsClientsOutsideTheConfiguredNetworks()
    {
        var policy = CreateAccessPolicy("192.168.1.0/24");

        Assert.False(policy.IsAllowed(IPAddress.Parse("192.168.2.42")));
        Assert.False(policy.IsAllowed(IPAddress.Parse("203.0.113.8")));
    }

    [Fact]
    public void ClientAccessPolicy_AlwaysAllowsLoopbackSoTheLocalEndpointsKeepWorking()
    {
        var policy = CreateAccessPolicy("192.168.1.0/24");

        Assert.True(policy.IsAllowed(IPAddress.Loopback));
        Assert.True(policy.IsAllowed(IPAddress.IPv6Loopback));
        Assert.True(policy.IsAllowed(clientAddress: null));
    }

    [Fact]
    public void ClientAccessPolicy_MatchesIPv4MappedAddresses()
    {
        var policy = CreateAccessPolicy("192.168.1.0/24");

        Assert.True(policy.IsAllowed(IPAddress.Parse("192.168.1.42").MapToIPv6()));
    }

    [Fact]
    public void ApplyDefaults_DoesNotAddToCollectionsThatConfigurationAlreadyProvided()
    {
        // Configuration binding appends to a pre-populated collection, so the defaults must only fill empty ones.
        var options = new DnsProxyOptions
        {
            Upstreams = [new UpstreamServerOption { Name = "Only", Url = new("https://example.com/dns-query") }],
            Filters = [new FilterListOption { Url = "https://example.com/list.txt" }],
            BootstrapDnsServers = ["203.0.113.53"],
            BindAddresses = ["0.0.0.0"],
        };

        options.ApplyDefaults();

        Assert.Equal("Only", Assert.Single(options.Upstreams).Name);
        Assert.Equal("https://example.com/list.txt", Assert.Single(options.Filters).Url);
        Assert.Equal("203.0.113.53", Assert.Single(options.BootstrapDnsServers));
        Assert.Equal("0.0.0.0", Assert.Single(options.BindAddresses));
        Assert.False(options.UsesDefaultBindAddresses);
    }

    [Fact]
    public void BindAddressResolver_SkipsTheDefaultAddressesTheHostDoesNotHave()
    {
        var options = new DnsProxyOptions();
        options.ApplyDefaults();

        var addresses = BindAddressResolver.GetBindAddresses(options, out var skippedAddresses, address => address.Equals(IPAddress.Loopback));

        Assert.Equal([IPAddress.Loopback], addresses);
        Assert.Equal([IPAddress.IPv6Loopback], skippedAddresses);
    }

    [Fact]
    public void BindAddressResolver_KeepsTheDefaultAddressesWhenNoneIsAvailable()
    {
        var options = new DnsProxyOptions();
        options.ApplyDefaults();

        var addresses = BindAddressResolver.GetBindAddresses(options, out var skippedAddresses, _ => false);

        Assert.Equal([IPAddress.Loopback, IPAddress.IPv6Loopback], addresses);
        Assert.Empty(skippedAddresses);
    }

    [Fact]
    public void BindAddressResolver_KeepsTheConfiguredAddressesTheHostDoesNotHave()
    {
        var options = new DnsProxyOptions { BindAddresses = ["127.0.0.1", "192.0.2.1", "127.0.0.1"] };
        options.ApplyDefaults();

        var addresses = BindAddressResolver.GetBindAddresses(options, out var skippedAddresses);

        Assert.Equal([IPAddress.Loopback, IPAddress.Parse("192.0.2.1")], addresses);
        Assert.Empty(skippedAddresses);
    }

    [Fact]
    public void BindAddressResolver_InvalidAddress_Throws()
    {
        var options = new DnsProxyOptions { BindAddresses = ["localhost"] };

        var exception = Assert.Throws<InvalidOperationException>(() => BindAddressResolver.GetBindAddresses(options, out _));

        Assert.Contains("'localhost'", exception.Message);
    }

    [Theory]
    [InlineData("2001:db8:0:1::1", "2001:db8:0:1:ffff:ffff:ffff:ffff", 64, true)]
    [InlineData("2001:db8:0:1::1", "2001:db8:0:2::1", 64, false)]
    [InlineData("2001:db8:0:1::1", "2001:db8:0:1::2", 128, false)]
    [InlineData("2001:db8:0:10::1", "2001:db8:0:1f::1", 60, true)]
    [InlineData("2001:db8:0:10::1", "2001:db8:0:20::1", 60, false)]
    [InlineData("192.0.2.10", "::ffff:192.0.2.10", 64, true)]
    [InlineData("::ffff:192.0.2.10", "::ffff:192.0.2.11", 64, false)]
    [InlineData("fe80::1", "fe80::2", 64, false)]
    public void ClientRateLimiter_IdentifiesTheClientByItsNetwork(string firstAddress, string secondAddress, int prefixLength, bool sameClient)
    {
        using var limiter = new ClientRateLimiter(
            Options.Create(new DnsProxyOptions
            {
                MaxDnsQueriesPerClientPerMinute = 1,
                RateLimitIPv6PrefixLength = prefixLength,
            }));

        Assert.True(limiter.TryAcquire(IPAddress.Parse(firstAddress)));
        Assert.Equal(!sameClient, limiter.TryAcquire(IPAddress.Parse(secondAddress)));
    }

    [Fact]
    public void CustomDnsRecordProvider_ConvertsInternationalizedNamesToPunycode()
    {
        var provider = CreateCustomDnsRecordProvider(
            new CustomDnsRecordOption { Domain = "пример.example", Type = "A", Value = "192.168.1.11" },
            new CustomDnsRecordOption { Domain = "_srv.пример.example.", Type = "SRV", Value = "1 2 3 пример.example" },
            new CustomDnsRecordOption { Domain = "cname.example", Type = "CNAME", Value = "пример.example" },
            new CustomDnsRecordOption { Domain = "mx.example", Type = "MX", Value = "10 пример.example" });

        AssertCustomRecord<DnsARecordData>(provider, "xn--e1afmkfd.example", DnsQueryType.A, data => Assert.Equal(IPAddress.Parse("192.168.1.11"), data.Address));
        AssertCustomRecord<DnsSrvRecordData>(provider, "_srv.xn--e1afmkfd.example", DnsQueryType.SRV, data => Assert.Equal("xn--e1afmkfd.example", data.Target));
        AssertCustomRecord<DnsCnameRecordData>(provider, "cname.example", DnsQueryType.CNAME, data => Assert.Equal("xn--e1afmkfd.example", data.CanonicalName));
        AssertCustomRecord<DnsMxRecordData>(provider, "mx.example", DnsQueryType.MX, data => Assert.Equal("xn--e1afmkfd.example", data.Exchange));
    }

    [Fact]
    public void CustomDnsRecordProvider_SplitsLongTexts()
    {
        var ascii = new string('a', 300);
        var nonAscii = "a" + string.Concat(Enumerable.Repeat("é", 200));
        var provider = CreateCustomDnsRecordProvider(
            new CustomDnsRecordOption { Domain = "short.example", Type = "TXT", Value = new string('a', 255) },
            new CustomDnsRecordOption { Domain = "ascii.example", Type = "TXT", Value = ascii },
            new CustomDnsRecordOption { Domain = "nonascii.example", Type = "TXT", Value = nonAscii });

        AssertCustomRecord<DnsTxtRecordData>(provider, "short.example", DnsQueryType.TXT, data => Assert.Equal([255], data.Text.Select(text => text.Length)));
        AssertCustomRecord<DnsTxtRecordData>(provider, "ascii.example", DnsQueryType.TXT, data =>
        {
            Assert.Equal([255, 45], data.Text.Select(text => text.Length));
            Assert.Equal(ascii, string.Concat(data.Text));
        });
        AssertCustomRecord<DnsTxtRecordData>(provider, "nonascii.example", DnsQueryType.TXT, data =>
        {
            Assert.Equal([255, 146], data.Text.Select(text => Encoding.UTF8.GetByteCount(text)));
            Assert.Equal(nonAscii, string.Concat(data.Text));
        });
    }

    [Theory]
    [InlineData("CNAME", "a..example")]
    [InlineData("PTR", "0123456789012345678901234567890123456789012345678901234567890123.example")]
    [InlineData("MX", "10 a..example")]
    [InlineData("SRV", "1 2 3 a..example")]
    [InlineData("NS", "éééééééééééééééééééééééééééééééééééééééééééééééééééééééééééééééé.example")]
    public void CustomDnsRecordProvider_ReportsTheValuesThatCannotBeEncoded(string type, string value)
    {
        AssertReportsTheValueThatCannotBeEncoded(type, value);
    }

    // Without ICU, IdnMapping accepts the characters that IDNA does not allow
    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void CustomDnsRecordProvider_ReportsTheValuesWithACharacterThatIdnaDoesNotAllow()
    {
        AssertReportsTheValueThatCannotBeEncoded("NS", "\u200E.example");
    }

    private static void AssertReportsTheValueThatCannotBeEncoded(string type, string value)
    {
        var logger = new ListLogger<CustomDnsRecordProvider>();
        var provider = new CustomDnsRecordProvider(
            Options.Create(new DnsProxyOptions { CustomRecords = [new CustomDnsRecordOption { Domain = "sample.local", Type = type, Value = value }] }),
            logger);

        Assert.False(provider.TryApply(new DnsServerQuestion("sample.local", DnsQueryType.ANY), new DnsMessage()));
        Assert.Contains("sample.local", Assert.Single(logger.Messages));
    }

    [Fact]
    public void CustomDnsRecordProvider_ReportsTheDomainsThatCannotBeEncoded()
    {
        var logger = new ListLogger<CustomDnsRecordProvider>();
        _ = new CustomDnsRecordProvider(
            Options.Create(new DnsProxyOptions { CustomRecords = [new CustomDnsRecordOption { Domain = "a..example", Type = "A", Value = "192.0.2.1" }] }),
            logger);

        Assert.Contains("a..example", Assert.Single(logger.Messages));
    }

    [Theory]
    [InlineData("not-a-network")]
    [InlineData("192.168.1.0/33")]
    [InlineData("192.168.1.0/")]
    [InlineData("10/8")]
    [InlineData("10.1/16")]
    [InlineData("010.0.0.0/8")]
    [InlineData("0x0a.0.0.0/8")]
    [InlineData("192.168.1")]
    [InlineData("010.0.0.1")]
    [InlineData("2001:db8::/129")]
    public void ClientAccessPolicy_InvalidNetwork_Throws(string network)
    {
        // The proxy does not start: without the network, it would refuse its clients, or allow all of them when the list is empty
        var exception = Assert.Throws<InvalidOperationException>(() => CreateAccessPolicy("192.0.2.0/24", network));

        Assert.Contains($"'{network}'", exception.Message);
    }

    [Theory]
    [InlineData(" 10.0.0.0/8 ", "10.1.2.3")]
    [InlineData("10.1.2.3", "10.1.2.3")]
    [InlineData("::ffff:10.1.2.3", "10.1.2.3")]
    [InlineData("2001:DB8::/32", "2001:db8::1")]
    [InlineData("2001:0db8:0::1", "2001:db8::1")]
    public void ClientAccessPolicy_ValidNetwork_AllowsItsClients(string network, string client)
    {
        var policy = CreateAccessPolicy("", network);

        Assert.True(policy.HasRestrictions);
        Assert.True(policy.IsAllowed(IPAddress.Parse(client)));
        Assert.False(policy.IsAllowed(IPAddress.Parse("192.0.2.1")));
    }

    private static ClientAccessPolicy CreateAccessPolicy(params string[] allowedClientNetworks)
    {
        return new ClientAccessPolicy(Options.Create(new DnsProxyOptions { AllowedClientNetworks = [.. allowedClientNetworks] }));
    }

    private static CustomDnsRecordProvider CreateCustomDnsRecordProvider(params CustomDnsRecordOption[] customRecords)
    {
        return new CustomDnsRecordProvider(
            Options.Create(new DnsProxyOptions { CustomRecords = [.. customRecords] }),
            NullLogger<CustomDnsRecordProvider>.Instance);
    }

    private static void AssertCustomRecord<T>(CustomDnsRecordProvider provider, string domain, DnsQueryType type, Action<T> assert)
        where T : DnsResourceRecordData
    {
        var response = new DnsMessage();

        Assert.True(provider.TryApply(new DnsServerQuestion(domain, type), response));
        assert(Assert.IsType<T>(Assert.Single(response.Answers).Data));
    }
}
