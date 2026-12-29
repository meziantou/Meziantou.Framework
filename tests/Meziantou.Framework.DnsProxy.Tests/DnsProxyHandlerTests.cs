using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Meziantou.DnsProxy;
using Meziantou.DnsProxy.Filtering;
using Meziantou.DnsProxy.Forwarding;
using Meziantou.DnsProxy.History;
using Meziantou.DnsProxy.Proxy;
using Meziantou.Framework.DnsClient;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Hosting;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ClientMessageEncoder = Meziantou.Framework.DnsClient.Protocol.DnsMessageEncoder;
using ClientQueryType = Meziantou.Framework.DnsClient.Query.DnsQueryType;
using DnsEdnsOptions = Meziantou.Framework.DnsServer.Protocol.DnsEdnsOptions;
using DnsOpCode = Meziantou.Framework.DnsServer.Protocol.DnsOpCode;
using DnsProxyProgram = global::Program;
using DnsQueryClass = Meziantou.Framework.DnsServer.Protocol.DnsQueryClass;
using DnsQueryType = Meziantou.Framework.DnsServer.Protocol.DnsQueryType;
using DnsQuestion = Meziantou.Framework.DnsServer.Protocol.DnsQuestion;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;
using ServerMessageEncoder = Meziantou.Framework.DnsServer.Protocol.Wire.DnsMessageEncoder;

namespace Meziantou.Framework.DnsProxy.Tests;

/// <summary>
/// Drives the proxy end to end against a fake upstream DNS server running on loopback, so the pipeline is covered
/// without depending on the public internet.
/// </summary>
[Collection("DnsProxyEnvironment")]
public sealed class DnsProxyHandlerTests
{
    private const ushort OptRecordType = 41;
    private const ushort RrsigRecordType = 46;

    [Fact(DisableParallelization = true)]
    public async Task ForwardsTheDnssecOkBitToTheUpstreamServer()
    {
        DnsMessage? receivedQuery = null;
        await using var upstream = FakeUpstream.Start(context =>
        {
            receivedQuery = context.Query;
            var response = context.CreateResponse();
            response.Answers.Add(CreateARecord(context, "203.0.113.10"));
            response.Answers.Add(new DnsResourceRecord
            {
                Name = context.Query.Questions[0].Name,
                Type = DnsQueryType.RRSIG,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsRrsigRecordData
                {
                    TypeCovered = DnsQueryType.A,
                    Algorithm = 13,
                    Labels = 2,
                    OriginalTtl = 300,
                    SignatureExpiration = 2_000_000_000,
                    SignatureInception = 1_000_000_000,
                    KeyTag = 1234,
                    SignerName = "example",
                    Signature = [1, 2, 3, 4],
                },
            });

            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);

        var response = await QueryAsync(factory, "signed.example", dnssecOk: true);

        Assert.NotNull(receivedQuery);
        Assert.NotNull(receivedQuery.EdnsOptions);
        Assert.True(receivedQuery.EdnsOptions.DnssecOk, "The DNSSEC-OK bit was not forwarded to the upstream server.");
        Assert.Equal(1, CountRecords(response, RrsigRecordType));
    }

    [Fact(DisableParallelization = true)]
    public async Task DoesNotSetDnssecOkUpstreamWhenTheClientDidNotAskForIt()
    {
        DnsMessage? receivedQuery = null;
        await using var upstream = FakeUpstream.Start(context =>
        {
            receivedQuery = context.Query;
            var response = context.CreateResponse();
            response.Answers.Add(CreateARecord(context, "203.0.113.11"));
            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);

        _ = await QueryAsync(factory, "unsigned.example", dnssecOk: false);

        Assert.NotNull(receivedQuery);
        Assert.False(receivedQuery.EdnsOptions?.DnssecOk);
    }

    [Fact(DisableParallelization = true)]
    public async Task AdvertisesItsOwnPayloadSizeInsteadOfEchoingTheClientValue()
    {
        await using var upstream = FakeUpstream.Start(context =>
        {
            var response = context.CreateResponse();
            response.Answers.Add(CreateARecord(context, "203.0.113.12"));
            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);

        var response = await QueryAsync(factory, "payload.example", dnssecOk: false, udpPayloadSize: 512);

        var opt = Assert.Single(ReadRecords(response), record => record.Type == OptRecordType);
        Assert.Equal(1232, opt.Class);
    }

    [Fact(DisableParallelization = true)]
    public async Task UnsupportedEdnsVersionIsAnsweredWithBadVersion()
    {
        await using var upstream = FakeUpstream.Start(context => context.CreateResponse());

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);

        var response = await QueryAsync(factory, "badvers.example", dnssecOk: false, ednsVersion: 1);

        var opt = Assert.Single(ReadRecords(response), record => record.Type == OptRecordType);
        Assert.Equal(0, response[3] & 0x0F);
        Assert.Equal(1u, opt.TimeToLive >> 24); // BADVERS (16) is carried in the upper 8 bits
        Assert.Equal(0u, (opt.TimeToLive >> 16) & 0xFF); // the highest supported version is 0
    }

    [Fact(DisableParallelization = true)]
    public async Task DropsTheUpstreamOptRecordSoTheResponseCarriesExactlyOne()
    {
        await using var upstream = FakeUpstream.Start(context =>
        {
            var response = context.CreateResponse();
            response.Answers.Add(CreateARecord(context, "203.0.113.13"));
            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);

        var response = await QueryAsync(factory, "opt.example", dnssecOk: true);

        Assert.Equal(1, CountRecords(response, OptRecordType));
    }

    [Fact(DisableParallelization = true)]
    public async Task FailsOverToTheNextUpstreamOnServerFailure()
    {
        var brokenUpstreamCallCount = 0;
        await using var broken = FakeUpstream.Start(context =>
        {
            brokenUpstreamCallCount++;
            var response = context.CreateResponse();
            response.ResponseCode = DnsResponseCode.ServerFailure;
            return response;
        });

        await using var healthy = FakeUpstream.Start(context =>
        {
            var response = context.CreateResponse();
            response.Answers.Add(CreateARecord(context, "203.0.113.14"));
            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(broken.Url, healthy.Url);

        var response = await QueryAsync(factory, "failover.example", dnssecOk: false);

        Assert.Equal(0, response[3] & 0x0F); // NOERROR
        Assert.Equal(1, brokenUpstreamCallCount);
        Assert.Contains(ReadRecords(response), record => record.Type == 1);
    }

    [Fact(DisableParallelization = true)]
    public async Task DoesNotFailOverOnNameError()
    {
        await using var nxdomain = FakeUpstream.Start(context =>
        {
            var response = context.CreateResponse();
            response.ResponseCode = DnsResponseCode.NameError;
            return response;
        });

        var secondUpstreamCallCount = 0;
        await using var second = FakeUpstream.Start(context =>
        {
            secondUpstreamCallCount++;
            var response = context.CreateResponse();
            response.Answers.Add(CreateARecord(context, "203.0.113.15"));
            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(nxdomain.Url, second.Url);

        var response = await QueryAsync(factory, "missing.example", dnssecOk: false);

        Assert.Equal(3, response[3] & 0x0F); // NXDOMAIN is an answer, not a failure
        Assert.Equal(0, secondUpstreamCallCount);
    }

    [Fact(DisableParallelization = true)]
    public async Task ReturnsServerFailureWhenEveryUpstreamIsUnhealthy()
    {
        await using var broken = FakeUpstream.Start(context =>
        {
            var response = context.CreateResponse();
            response.ResponseCode = DnsResponseCode.Refused;
            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(broken.Url);

        var response = await QueryAsync(factory, "allbroken.example", dnssecOk: false);

        Assert.Equal(5, response[3] & 0x0F); // the upstream's REFUSED is surfaced to the client
    }

    [Fact(DisableParallelization = true)]
    public async Task MultipleQuestionsAreRejectedWithFormError()
    {
        await using var upstream = FakeUpstream.Start(context => context.CreateResponse());

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);

        var query = BuildQuery(["first.example", "second.example"], dnssecOk: false, udpPayloadSize: 1232, ednsVersion: 0);
        var response = await SendAsync(factory, query);

        Assert.Equal(1, response[3] & 0x0F); // FORMERR
    }

    [Fact(DisableParallelization = true)]
    public async Task AppliesADnsRewriteRuleWithoutContactingAnUpstream()
    {
        var upstreamCallCount = 0;
        await using var upstream = FakeUpstream.Start(context =>
        {
            upstreamCallCount++;
            return context.CreateResponse();
        });

        await using var filterList = FakeFilterList.Start("||rewritten.example^$dnsrewrite=203.0.113.99");

        await using var factory = DnsProxyApplicationFactory.ForUpstreams([upstream.Url], filterList.Url);
        await WaitForFilterRulesAsync(factory);

        var response = await QueryAsync(factory, "rewritten.example", dnssecOk: false);

        Assert.Equal(0, response[3] & 0x0F); // NOERROR
        Assert.Equal(0, upstreamCallCount);
        var answer = Assert.Single(ReadRecords(response), record => record.Type == 1);
        Assert.Equal(1, answer.Class);
    }

    [Fact(DisableParallelization = true)]
    public async Task ForwardsNamesWithSpacesAndBackslashesWithTheSameBytes()
    {
        // DnsServer names are the labels joined with dots, as they are on the wire, and DnsClient names are in presentation
        // format, where a backslash starts an escape sequence and the label "My Printer" is "My\032Printer"
        var longLabel = new string(' ', 63); // 252 characters once each space is escaped
        DnsMessage? receivedQuery = null;
        await using var upstream = FakeUpstream.Start(context =>
        {
            receivedQuery = context.Query;
            var response = context.CreateResponse();
            response.Answers.Add(new DnsResourceRecord
            {
                Name = context.Query.Questions[0].Name,
                Type = DnsQueryType.PTR,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsPtrRecordData { DomainName = "My Printer._ipp._tcp.local" },
            });
            response.Answers.Add(new DnsResourceRecord
            {
                Name = longLabel + ".example",
                Type = DnsQueryType.CNAME,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsCnameRecordData { CanonicalName = @"back\slash.example" },
            });

            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);

        var response = await QueryAsync(factory, @"a b\c._ipp._tcp.local", dnssecOk: false);

        Assert.NotNull(receivedQuery);
        Assert.Equal(@"a b\c._ipp._tcp.local", receivedQuery.Questions[0].Name);
        Assert.Equal(0, response[3] & 0x0F); // NOERROR
        var records = ReadRecords(response);
        var ptr = Assert.Single(records, record => record.Type is 12);
        Assert.Equal(@"a b\c._ipp._tcp.local", ptr.Name);
        var dataOffset = ptr.DataOffset;
        Assert.Equal("My Printer._ipp._tcp.local", ReadDomainName(response, ref dataOffset));
        var cname = Assert.Single(records, record => record.Type is 5);
        Assert.Equal(longLabel + ".example", cname.Name);
        dataOffset = cname.DataOffset;
        Assert.Equal(@"back\slash.example", ReadDomainName(response, ref dataOffset));
    }

    [Theory(DisableParallelization = true)]
    [InlineData(new byte[] { 10, (byte)'M', (byte)'y', (byte)'.', (byte)'P', (byte)'r', (byte)'i', (byte)'n', (byte)'t', (byte)'e', (byte)'r', 4, (byte)'_', (byte)'i', (byte)'p', (byte)'p', 4, (byte)'_', (byte)'t', (byte)'c', (byte)'p', 5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0 })] // a label holding a dot
    [InlineData(new byte[] { 4, (byte)'c', (byte)'a', (byte)'f', 0xE9, 7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e', 0 })] // a byte above 0x7F
    public async Task AnswersServerFailureWhenAnUpstreamNameCannotBeForwarded(byte[] ptrData)
    {
        var upstreamCallCount = 0;
        await using var upstream = FakeUpstream.Start(context =>
        {
            upstreamCallCount++;
            var response = context.CreateResponse();
            response.Answers.Add(CreateARecord(context, "203.0.113.14"));

            // DnsServer cannot write such a name, so the PTR data is written as raw bytes
            response.Answers.Add(new DnsResourceRecord
            {
                Name = context.Query.Questions[0].Name,
                Type = DnsQueryType.PTR,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsUnknownRecordData { Data = ptrData },
            });

            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);

        var response = await QueryAsync(factory, "printer.example", dnssecOk: false);

        // Without the PTR record, the answer would have another meaning, and DnsServer would split the label on its dot
        Assert.Equal(2, response[3] & 0x0F); // SERVFAIL
        Assert.DoesNotContain(ReadRecords(response), record => record.Type is not OptRecordType);
        Assert.Equal(1, upstreamCallCount);

        // The failure is not cached
        response = await QueryAsync(factory, "printer.example", dnssecOk: false);
        Assert.Equal(2, response[3] & 0x0F);
        Assert.Equal(2, upstreamCallCount);
    }

    [Fact(DisableParallelization = true)]
    public async Task HistoryKeepsTheAnswersOfATruncatedUdpResponse()
    {
        // The answers fit in the 1232 bytes the proxy accepts from the upstream server, but not in the 512 bytes of the client
        var addresses = Enumerable.Range(1, 40).Select(i => "203.0.113." + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        await using var upstream = FakeUpstream.Start(context =>
        {
            var response = context.CreateResponse();
            foreach (var address in addresses)
            {
                response.Answers.Add(CreateARecord(context, address));
            }

            return response;
        });

        await using var factory = DnsProxyApplicationFactory.ForUpstreams(upstream.Url);
        var handler = factory.Services.GetRequiredService<DnsProxyHandler>();
        await using var server = FakeUpstream.Start(handler.HandleAsync);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = new UdpClient();
        client.Connect(IPAddress.Loopback, new Uri(server.Url).Port);

        // The first query is forwarded and the second one is answered from the cache
        for (var i = 0; i < 2; i++)
        {
            await client.SendAsync(BuildQuery(["large.example"], dnssecOk: false, udpPayloadSize: 512, ednsVersion: 0), timeout.Token);
            var response = (await client.ReceiveAsync(timeout.Token)).Buffer;
            Assert.Equal(0x02, response[2] & 0x02);
            Assert.Equal(0, CountRecords(response, recordType: 1));
        }

        var entries = factory.Services.GetRequiredService<RequestHistoryStore>().GetSnapshot();
        Assert.Equal(["CacheHit", "Forwarded"], entries.Select(entry => entry.Result));
        var expectedAnswers = addresses.Select(address => "large.example A " + address).ToArray();
        foreach (var entry in entries)
        {
            Assert.Equal(expectedAnswers, entry.Answers);
        }
    }

    [Fact]
    public void HistoryFormatsEveryRecordType()
    {
        (DnsQueryType Type, DnsResourceRecordData? Data, string Expected)[] records =
        [
            (DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }, "example.com A 192.0.2.1"),
            (DnsQueryType.AAAA, new DnsAaaaRecordData { Address = IPAddress.Parse("2001:db8::1") }, "example.com AAAA 2001:db8::1"),
            (DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = "web.example.com" }, "example.com CNAME web.example.com"),
            (DnsQueryType.PTR, new DnsPtrRecordData { DomainName = "host.example.com" }, "example.com PTR host.example.com"),
            (DnsQueryType.NS, new DnsNsRecordData { NameServer = "ns1.example.com" }, "example.com NS ns1.example.com"),
            (DnsQueryType.TXT, new DnsTxtRecordData { Text = ["v=spf1", "-all"] }, "example.com TXT v=spf1 -all"),
            (DnsQueryType.MX, new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" }, "example.com MX 10 mail.example.com"),
            (DnsQueryType.SRV, new DnsSrvRecordData { Priority = 10, Weight = 60, Port = 5060, Target = "sip.example.com" }, "example.com SRV 10 60 5060 sip.example.com"),
            (DnsQueryType.CAA, new DnsCaaRecordData { Flags = 0, Tag = "issue", Value = "letsencrypt.org" }, "example.com CAA 0 issue letsencrypt.org"),
            (DnsQueryType.RRSIG, new DnsRrsigRecordData { Signature = [1, 2, 3, 4] }, "example.com RRSIG"),
            (DnsQueryType.A, null, "example.com A <empty>"),
        ];

        var response = new DnsMessage();
        foreach (var (type, data, _) in records)
        {
            response.Answers.Add(new DnsResourceRecord { Name = "example.com", Type = type, Data = data });
        }

        Assert.Equal(records.Select(record => record.Expected).ToArray(), RequestHistoryEntryBuilder.FormatAnswers(response.Answers));
    }

    [Fact]
    public void HistoryLimitsTheSizeOfTheAnswers()
    {
        var response = new DnsMessage();
        for (var i = 0; i < 1000; i++)
        {
            response.Answers.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.A, Data = new DnsARecordData { Address = IPAddress.Loopback } });
        }

        var answers = RequestHistoryEntryBuilder.FormatAnswers(response.Answers);
        Assert.Equal(RequestHistoryEntryBuilder.MaxAnswerCount + 1, answers.Count);
        Assert.Equal("... (950 more)", answers[^1]);

        response.Answers.Clear();
        for (var i = 0; i < 3; i++)
        {
            response.Answers.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.TXT, Data = new DnsTxtRecordData { Text = [.. Enumerable.Repeat(new string('a', 255), 230)] } });
        }

        answers = RequestHistoryEntryBuilder.FormatAnswers(response.Answers);
        Assert.Equal(2, answers.Count);
        Assert.StartsWith("example.com TXT aaa", answers[0]);
        Assert.EndsWith("a...", answers[0]);
        Assert.HasCount(RequestHistoryEntryBuilder.MaxAnswersLength + 3, answers[0]);
        Assert.Equal("... (2 more)", answers[1]);
    }

    [Fact]
    public async Task TheTsigRecordOfTheUpstream_IsNotForwarded()
    {
        using var proxy = await InMemoryProxy.CreateAsync(query =>
        {
            // An empty algorithm name, and all the fields set to 0
            var upstreamResponse = CreateUpstreamResponse(query, CreateRecord(query, DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }));
            upstreamResponse.AdditionalRecords.Add(new DnsResourceRecord { Name = "key.example", Type = DnsQueryType.TSIG, Class = DnsQueryClass.ANY, Data = new DnsUnknownRecordData { Data = new byte[17] } });
            return upstreamResponse;
        });

        var response = await proxy.QueryAsync("example.com");

        Assert.Single(response.Answers);
        Assert.Empty(response.AdditionalRecords);
    }

    [Fact]
    public async Task OctetsThatAreNotText_AreForwarded()
    {
        DnsResourceRecordData[] records =
        [
            new DnsTxtRecordData { TextBytes = [new byte[] { 0xFF, 0x00 }, new byte[] { 0x41 }] },
            new DnsCaaRecordData { TagBytes = new byte[] { 0xFE }, ValueBytes = new byte[] { 0xE9, 0xFF } },
            new DnsHinfoRecordData { CpuBytes = new byte[] { 0xFD }, OsBytes = new byte[] { 0xFC } },
            new DnsNaptrRecordData { FlagsBytes = new byte[] { 0xFB }, ServicesBytes = new byte[] { 0xFA }, RegexpBytes = new byte[] { 0xF9 }, Replacement = "example.net" },
            new DnsUriRecordData { TargetBytes = new byte[] { 0x41, 0xF8 } },
        ];
        DnsQueryType[] types = [DnsQueryType.TXT, DnsQueryType.CAA, DnsQueryType.HINFO, DnsQueryType.NAPTR, DnsQueryType.URI];
        for (var i = 0; i < records.Length; i++)
        {
            var (type, data) = (types[i], records[i]);
            var expected = new DnsMessage { Id = 1, IsResponse = true };
            expected.Answers.Add(new DnsResourceRecord { Name = "example.com", Type = type, Class = DnsQueryClass.IN, TimeToLive = 300, Data = data });
            using var proxy = await InMemoryProxy.CreateAsync(query => CreateUpstreamResponse(query, CreateRecord(query, type, data)));

            // The second answer comes from the cache
            foreach (var response in new[] { await proxy.QueryAsync("example.com", type), await proxy.QueryAsync("example.com", type) })
            {
                var actual = new DnsMessage { Id = 1, IsResponse = true };
                var answer = Assert.Single(response.Answers);
                actual.Answers.Add(new DnsResourceRecord { Name = answer.Name, Type = answer.Type, Class = answer.Class, TimeToLive = 300, Data = answer.Data });
                Assert.Equal(ServerMessageEncoder.EncodeResponse(expected), ServerMessageEncoder.EncodeResponse(actual));
            }

            Assert.Single(proxy.UpstreamQueries);
        }
    }

    [Fact]
    public async Task CheckingDisabledFlag_IsForwardedAndCopiedToTheAnswer()
    {
        using var proxy = await InMemoryProxy.CreateAsync(query => CreateUpstreamResponse(query, CreateRecord(query, DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback })));

        // The second query with the same flag is answered from the cache
        foreach (var checkingDisabled in new[] { true, false, true, false })
        {
            var response = await proxy.QueryAsync("example.com", checkingDisabled: checkingDisabled);
            Assert.Equal(checkingDisabled, response.CheckingDisabled);
            Assert.Single(response.Answers);
        }

        Assert.Equal([true, false], proxy.UpstreamQueries.Select(query => query.CheckingDisabled));
    }

    [Theory]
    [InlineData("||example.com^$dnstype=TYPE61", 61, true)]
    [InlineData("||example.com^$dnstype=TYPE61", 62, false)]
    [InlineData("||example.com^$dnstype=ANY", 61, false)]
    [InlineData("||example.com^$dnstype=ANY", 255, true)]
    [InlineData("||example.com^$dnstype=~TYPE61", 61, false)]
    [InlineData("||example.com^$dnstype=~TYPE61", 62, true)]
    public async Task DnsTypeRules_ApplyToTheTypesWithoutAName(string rule, int queryType, bool isBlocked)
    {
        using var proxy = await InMemoryProxy.CreateAsync(query => CreateUpstreamResponse(query), rule);

        var response = await proxy.QueryAsync("example.com", (DnsQueryType)queryType);

        Assert.Equal(isBlocked ? DnsResponseCode.NameError : DnsResponseCode.NoError, response.ResponseCode);
        Assert.HasCount(isBlocked ? 0 : 1, proxy.UpstreamQueries);
    }

    [Theory]
    [InlineData("cname.example.com", DnsQueryType.A)]
    [InlineData("https.example.com", DnsQueryType.HTTPS)]
    public async Task AliasOfABlockedDomain_IsBlocked(string name, DnsQueryType queryType)
    {
        using var proxy = await InMemoryProxy.CreateAsync(AnswerWithAnAliasOfTheTracker, "||tracker.example.net^");

        // The second query is answered from the cache
        for (var i = 0; i < 2; i++)
        {
            var response = await proxy.QueryAsync(name, queryType);
            Assert.Equal(DnsResponseCode.NameError, response.ResponseCode);
            Assert.Empty(response.Answers);
        }

        Assert.Single(proxy.UpstreamQueries);
        var entries = proxy.History.GetSnapshot();
        Assert.Equal(["Cache", "In memory"], entries.Select(entry => entry.Upstream));
        Assert.All(entries, entry =>
        {
            Assert.Equal("Blocked", entry.Result);
            Assert.Equal("cdn.tracker.example.net: ||tracker.example.net^", entry.Reason);
            Assert.Empty(entry.Answers);
        });
    }

    [Theory]
    [InlineData("||tracker.example.net^", "@@||cname.example.com^")]
    [InlineData("||tracker.example.net^", "@@||cdn.tracker.example.net^")]
    [InlineData("||tracker.example.net^$dnstype=AAAA", "")]
    [InlineData("||tracker.example.net^$client=192.0.2.1", "")]
    public async Task AliasThatIsNotBlocked_IsAnswered(string rule, string exception)
    {
        using var proxy = await InMemoryProxy.CreateAsync(AnswerWithAnAliasOfTheTracker, rule, exception);

        var response = await proxy.QueryAsync("cname.example.com");

        Assert.Equal(DnsResponseCode.NoError, response.ResponseCode);
        Assert.HasCount(2, response.Answers);
        Assert.Null(Assert.Single(proxy.History.GetSnapshot()).Reason);
    }

    [Theory]
    [InlineData(32, DnsResponseCode.NoError, "")]
    [InlineData(33, DnsResponseCode.ServerFailure, "")]
    [InlineData(33, DnsResponseCode.NoError, "@@||example.com^")]
    public async Task Aliases_TheNumberOfNamesToEvaluateIsLimited(int aliasCount, DnsResponseCode expectedResponseCode, string exception)
    {
        // The records of the same target, in any case, count once
        using var proxy = await InMemoryProxy.CreateAsync(
            query => CreateUpstreamResponse(query, [.. Enumerable.Range(0, aliasCount * 2).Select(i => CreateRecord(query, DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = $"{(i < aliasCount ? "alias" : "ALIAS")}{i % aliasCount}.example.net" }))]),
            "||ads*.example.org^",
            exception);

        // The second query is answered from the cache
        for (var i = 0; i < 2; i++)
        {
            var response = await proxy.QueryAsync("example.com");
            Assert.Equal(expectedResponseCode, response.ResponseCode);
            Assert.HasCount(expectedResponseCode is DnsResponseCode.NoError ? aliasCount * 2 : 0, response.Answers);
        }

        Assert.Single(proxy.UpstreamQueries);
        Assert.Equal(
            expectedResponseCode is DnsResponseCode.NoError ? ["CacheHit", "Forwarded"] : ["TooManyAliases", "TooManyAliases"],
            proxy.History.GetSnapshot().Select(entry => entry.Result));
    }

    [Fact]
    public async Task Aliases_TheLastNameIsEvaluated()
    {
        using var proxy = await InMemoryProxy.CreateAsync(
            query => CreateUpstreamResponse(query, [.. Enumerable.Range(1, 32).Select(i => CreateRecord(query, DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = $"alias{i}.example.net" }))]),
            "||alias32.example.net^");

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(DnsResponseCode.NameError, (await proxy.QueryAsync("example.com")).ResponseCode);
        }

        Assert.All(proxy.History.GetSnapshot(), entry => Assert.Equal("alias32.example.net: ||alias32.example.net^", entry.Reason));
    }

    [Fact]
    public async Task Aliases_ManyNamesAreNotEvaluatedByTheCaller()
    {
        var count = 1;
        using var proxy = await InMemoryProxy.CreateAsync(query => CreateUpstreamResponse(query, [.. Enumerable.Range(0, count).Select(i => CreateRecord(query, DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = $"alias{i}.example.net" }))]));
        await proxy.QueryAsync("one.example.com");
        count = 32;
        await proxy.QueryAsync("many.example.com");

        // Both answers come from the cache. The receive loop of the UDP listener calls the handler: a query with a few names
        // completes in the call, and the other ones leave the thread before the evaluation.
        Assert.True(proxy.QueryAsync("one.example.com").IsCompletedSuccessfully);

        using var context = new RecordingSynchronizationContext();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        Task<DnsMessage> task;
        try
        {
            task = proxy.QueryAsync("many.example.com");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        Assert.False(task.IsCompleted);
        context.RunPendingWork();
        Assert.HasCount(32, (await task).Answers);
    }

    [Fact]
    public async Task AliasOfABlockedDomain_IsAnsweredWhenTheOptionIsDisabled()
    {
        using var proxy = await InMemoryProxy.CreateAsync(new DnsProxyOptions { FilterAliases = false }, AnswerWithAnAliasOfTheTracker, "||tracker.example.net^");

        var response = await proxy.QueryAsync("cname.example.com");

        Assert.HasCount(2, response.Answers);
        Assert.Equal(DnsResponseCode.NameError, (await proxy.QueryAsync("tracker.example.net")).ResponseCode);
    }

    [Fact]
    public async Task HistoryShowsTheRuleThatBlocksTheQuestion()
    {
        using var proxy = await InMemoryProxy.CreateAsync(query => CreateUpstreamResponse(query), "||ads.example.com^");

        await proxy.QueryAsync("www.ads.example.com");

        Assert.Equal("||ads.example.com^", Assert.Single(proxy.History.GetSnapshot()).Reason);
    }

    [Fact]
    public async Task ConcurrentIdenticalQueries_AreSentOnceToTheUpstream()
    {
        const int QueryCount = 100;
        var answer = new TaskCompletionSource<DnsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var proxy = await InMemoryProxy.CreateAsync((_, _) => answer.Task);

        var queries = Enumerable.Range(0, QueryCount).Select(i => proxy.QueryAsync(i % 2 == 0 ? "example.com" : "EXAMPLE.com", id: (ushort)i)).ToArray();
        var otherQuery = proxy.QueryAsync("example.com", DnsQueryType.AAAA);
        Assert.HasCount(2, proxy.UpstreamQueries);

        answer.SetResult(CreateUpstreamResponse(proxy.UpstreamQueries.First(), CreateRecord(proxy.UpstreamQueries.First(), DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback })));
        var responses = await Task.WhenAll(queries);
        await otherQuery;

        Assert.HasCount(2, proxy.UpstreamQueries);
        for (var i = 0; i < QueryCount; i++)
        {
            Assert.Equal((ushort)i, responses[i].Id);
            Assert.Equal(i % 2 == 0 ? "example.com" : "EXAMPLE.com", responses[i].Questions[0].Name);
            Assert.Single(responses[i].Answers);
        }
    }

    [Fact]
    public async Task UpstreamQueriesOfAClient_AreLimited()
    {
        var firstClient = IPAddress.Parse("192.0.2.1");
        var secondClient = IPAddress.Parse("192.0.2.2");
        var answers = new ConcurrentQueue<TaskCompletionSource>();
        var options = new DnsProxyOptions { MaxConcurrentUpstreamQueriesPerClient = 2 };
        using var proxy = await InMemoryProxy.CreateAsync(options, async (query, cancellationToken) =>
        {
            if (query.Questions[0].Name.StartsWith("held", StringComparison.Ordinal))
            {
                var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                answers.Enqueue(answer);
                await answer.Task.WaitAsync(cancellationToken);
            }

            return CreateUpstreamResponse(query, CreateRecord(query, DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
        }, rules: []);

        var heldQueries = Enumerable.Range(0, 4).Select(i => proxy.QueryAsync($"held{i}.example.com", client: firstClient)).ToArray();
        var sharedQuery = proxy.QueryAsync("held0.example.com", client: firstClient);
        var identicalQuery = proxy.QueryAsync("held2.example.com", client: firstClient);
        Assert.Equal(["held0.example.com", "held1.example.com"], proxy.UpstreamQueries.Select(query => query.Questions[0].Name));

        // The other clients do not wait
        Assert.Equal(DnsResponseCode.NoError, (await proxy.QueryAsync("other.example.com", client: secondClient).WaitAsync(TimeSpan.FromSeconds(30))).ResponseCode);

        // Each answer lets the next query of the client start
        var releasedCount = 0;
        while (!Task.WhenAll([.. heldQueries, sharedQuery, identicalQuery]).IsCompleted)
        {
            if (answers.TryDequeue(out var answer))
            {
                releasedCount++;
                answer.SetResult();
            }

            await Task.Delay(1, XunitCancellationToken);
        }

        Assert.Equal(4, releasedCount);
        Assert.All(await Task.WhenAll([.. heldQueries, sharedQuery, identicalQuery]), response => Assert.Equal(DnsResponseCode.NoError, response.ResponseCode));
    }

    [Fact]
    public async Task UpstreamQueriesOfAClient_WaitForALimitedTime()
    {
        using var proxy = await InMemoryProxy.CreateAsync(
            new DnsProxyOptions { MaxConcurrentUpstreamQueriesPerClient = 1 },
            async (query, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return CreateUpstreamResponse(query);
            },
            rules: [],
            upstreamQueryWaitTimeout: TimeSpan.FromMilliseconds(1));
        using var cancellationTokenSource = new CancellationTokenSource();

        var heldQuery = proxy.QueryAsync("held.example.com", cancellationToken: cancellationTokenSource.Token);
        Assert.Equal(DnsResponseCode.Refused, (await proxy.QueryAsync("example.com")).ResponseCode);
        Assert.Equal("TooManyUpstreamQueries", proxy.History.GetSnapshot()[0].Result);

        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heldQuery);
    }

    /// <summary>The upstream has 8 connections of 12 queries: the ones of a client that get no answer leave some to the others.</summary>
    [Fact]
    public async Task UnansweredQueriesOfAClient_LeaveConnectionsToTheOtherClients()
    {
        var port = GetAvailableTcpPort();
        using var receivedQueries = new SemaphoreSlim(0);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddDnsServer(options => options.AddTcpListener(port, IPAddress.Loopback));
        await using var app = builder.Build();
        app.MapDnsHandler(async (context, cancellationToken) =>
        {
            if (context.Query.Questions[0].Name.StartsWith("held", StringComparison.Ordinal))
            {
                receivedQueries.Release();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return context.CreateResponse();
        });
        await app.StartAsync(XunitCancellationToken);
        using var client = new DnsClient.DnsClient($"127.0.0.1:{port}", DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = TimeSpan.FromSeconds(30) });
        using var proxy = await InMemoryProxy.CreateAsync(
            new DnsProxyOptions(),
            async (query, cancellationToken) =>
            {
                await client.SendAsync(query, cancellationToken);
                return CreateUpstreamResponse(query);
            },
            rules: []);
        using var cancellationTokenSource = new CancellationTokenSource();

        var heldQueries = Enumerable.Range(0, 200).Select(i => proxy.QueryAsync($"held{i}.example.com", client: IPAddress.Parse("192.0.2.1"), cancellationToken: cancellationTokenSource.Token)).ToArray();
        for (var i = 0; i < new DnsProxyOptions().MaxConcurrentUpstreamQueriesPerClient; i++)
        {
            Assert.True(await receivedQueries.WaitAsync(TimeSpan.FromSeconds(30), XunitCancellationToken));
        }

        var response = await proxy.QueryAsync("example.com", client: IPAddress.Parse("192.0.2.2")).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(DnsResponseCode.NoError, response.ResponseCode);

        await cancellationTokenSource.CancelAsync();
        await Task.WhenAll(heldQueries).ContinueWith(_ => { }, TaskScheduler.Default);

        static int GetAvailableTcpPort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }

    [Fact]
    public async Task ConcurrentIdenticalQueries_TheFirstClientCancels_TheOthersAreAnswered()
    {
        var answer = new TaskCompletionSource<DnsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var proxy = await InMemoryProxy.CreateAsync((_, cancellationToken) => answer.Task.WaitAsync(cancellationToken));
        using var cancellationTokenSource = new CancellationTokenSource();

        var firstQuery = proxy.QueryAsync("example.com", cancellationToken: cancellationTokenSource.Token);
        var secondQuery = proxy.QueryAsync("example.com");
        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstQuery);

        answer.SetResult(CreateUpstreamResponse(proxy.UpstreamQueries.First()));
        Assert.Equal(DnsResponseCode.NoError, (await secondQuery).ResponseCode);
        Assert.Single(proxy.UpstreamQueries);
    }

    [Fact]
    public async Task ConcurrentIdenticalQueries_AllTheClientsCancel_TheUpstreamQueryIsCanceled()
    {
        var isCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var proxy = await InMemoryProxy.CreateAsync(async (query, cancellationToken) =>
        {
            if (query.Questions[0].Name is "other.example.com")
                return CreateUpstreamResponse(query);

            // A callback registered on the token can be removed before it runs, because Task.Delay is canceled first
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("Unreachable");
            }
            catch (OperationCanceledException)
            {
                isCanceled.SetResult();
                throw;
            }
        });
        using var cancellationTokenSource = new CancellationTokenSource();

        var queries = new[] { proxy.QueryAsync("example.com", cancellationToken: cancellationTokenSource.Token), proxy.QueryAsync("example.com", cancellationToken: cancellationTokenSource.Token) };
        await cancellationTokenSource.CancelAsync();
        foreach (var query in queries)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query);
        }

        await isCanceled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(DnsResponseCode.NoError, (await proxy.QueryAsync("other.example.com")).ResponseCode);
    }

    [Fact]
    public async Task FailedUpstreamQuery_IsLoggedWithTheUpstreamAndNotKept()
    {
        var isFailing = true;
        using var proxy = await InMemoryProxy.CreateAsync(query => isFailing ? throw new SocketException((int)SocketError.NetworkUnreachable) : CreateUpstreamResponse(query));

        Assert.Equal(DnsResponseCode.ServerFailure, (await proxy.QueryAsync("example.com")).ResponseCode);
        Assert.Contains(proxy.Logger.Messages, message => message.Contains("In memory", StringComparison.Ordinal));

        isFailing = false;
        Assert.Equal(DnsResponseCode.NoError, (await proxy.QueryAsync("example.com")).ResponseCode);
        Assert.HasCount(2, proxy.UpstreamQueries);
    }

    [Fact]
    public async Task UpstreamTimeout_IsLoggedWithoutTheException()
    {
        using var proxy = await InMemoryProxy.CreateAsync(_ => throw new TimeoutException("The query timed out"));

        Assert.Equal(DnsResponseCode.ServerFailure, (await proxy.QueryAsync("example.com")).ResponseCode);
        Assert.Equal("The upstream In memory did not answer in time", Assert.Single(proxy.Logger.Messages));
        Assert.Equal("UpstreamFailure", Assert.Single(proxy.History.GetSnapshot()).Result);
    }

    [Fact]
    public async Task TruncatedUpstreamAnswer_IsAFailureAndNotKept()
    {
        var isTruncated = true;
        using var proxy = await InMemoryProxy.CreateAsync(query =>
        {
            var response = CreateUpstreamResponse(query);
            response.IsTruncated = isTruncated;
            if (!isTruncated)
            {
                response.Answers.Add(CreateRecord(query, DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
            }

            return response;
        });

        var answer = await proxy.QueryAsync("example.com");
        Assert.Equal(DnsResponseCode.ServerFailure, answer.ResponseCode);
        Assert.Equal("UpstreamFailure", Assert.Single(proxy.History.GetSnapshot()).Result);

        isTruncated = false;
        answer = await proxy.QueryAsync("example.com");
        Assert.Equal(DnsResponseCode.NoError, answer.ResponseCode);
        Assert.Single(answer.Answers);
        Assert.HasCount(2, proxy.UpstreamQueries);
    }

    [Fact]
    public async Task TruncatedUpstreamAnswer_TriesTheNextUpstream()
    {
        var queryCount = 0;
        using var proxy = await InMemoryProxy.CreateAsync(query =>
        {
            var response = CreateUpstreamResponse(query, CreateRecord(query, DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
            response.IsTruncated = queryCount++ is 0;
            return response;
        });
        proxy.UpstreamCount = 2;

        var answer = await proxy.QueryAsync("example.com");
        Assert.Equal(DnsResponseCode.NoError, answer.ResponseCode);
        Assert.False(answer.IsTruncated);
        Assert.Single(answer.Answers);
        Assert.Equal(2, queryCount);
    }

    private static DnsMessage AnswerWithAnAliasOfTheTracker(DnsQueryMessage query)
    {
        return query.Questions[0].Type is ClientQueryType.HTTPS
            ? CreateUpstreamResponse(query, CreateRecord(query, DnsQueryType.HTTPS, new DnsSvcbRecordData { Priority = 1, TargetName = "cdn.tracker.example.net" }))
            : CreateUpstreamResponse(
                query,
                CreateRecord(query, DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = "cdn.tracker.example.net" }),
                new DnsResourceRecord { Name = "cdn.tracker.example.net", Type = DnsQueryType.A, Class = DnsQueryClass.IN, TimeToLive = 300, Data = new DnsARecordData { Address = IPAddress.Loopback } });
    }

    private static DnsResourceRecord CreateRecord(DnsQueryMessage query, DnsQueryType type, DnsResourceRecordData data)
    {
        return new DnsResourceRecord { Name = query.Questions[0].Name, Type = type, Class = DnsQueryClass.IN, TimeToLive = 300, Data = data };
    }

    private static DnsMessage CreateUpstreamResponse(DnsQueryMessage query, params DnsResourceRecord[] answers)
    {
        var response = new DnsMessage { IsResponse = true, RecursionAvailable = true };
        response.Questions.Add(new DnsQuestion(query.Questions[0].Name, (DnsQueryType)query.Questions[0].Type, (DnsQueryClass)query.Questions[0].QueryClass));
        foreach (var answer in answers)
        {
            response.Answers.Add(answer);
        }

        return response;
    }

    private static async Task WaitForFilterRulesAsync(WebApplicationFactory<DnsProxyProgram> factory)
    {
        var webClient = factory.CreateClient();
        for (var i = 0; i < 100; i++)
        {
            var html = await webClient.GetStringAsync("/");
            if (!html.Contains("<span class='mono'>LoadedFilterRules</span>: 0", StringComparison.Ordinal))
                return;

            await Task.Delay(50);
        }

        Assert.Fail("The filter list was never loaded.");
    }

    private static DnsResourceRecord CreateARecord(DnsRequestContext context, string address)
    {
        return new DnsResourceRecord
        {
            Name = context.Query.Questions[0].Name,
            Type = DnsQueryType.A,
            Class = DnsQueryClass.IN,
            TimeToLive = 300,
            Data = new DnsARecordData { Address = IPAddress.Parse(address) },
        };
    }

    private static async Task<byte[]> QueryAsync(WebApplicationFactory<DnsProxyProgram> factory, string domain, bool dnssecOk, ushort udpPayloadSize = 1232, byte ednsVersion = 0)
    {
        var query = BuildQuery([domain], dnssecOk, udpPayloadSize, ednsVersion);
        return await SendAsync(factory, query);
    }

    private static async Task<byte[]> SendAsync(WebApplicationFactory<DnsProxyProgram> factory, byte[] query)
    {
        var webClient = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/dns-query")
        {
            Content = new ByteArrayContent(query),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
        using var response = await webClient.SendAsync(request);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsByteArrayAsync();
    }

    private static byte[] BuildQuery(string[] domains, bool dnssecOk, ushort udpPayloadSize, byte ednsVersion)
    {
        using var stream = new MemoryStream();
        WriteUInt16(stream, 0x4242);
        WriteUInt16(stream, 0x0100); // recursion desired
        WriteUInt16(stream, (ushort)domains.Length);
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 1); // one OPT record

        foreach (var domain in domains)
        {
            WriteDomainName(stream, domain);
            WriteUInt16(stream, 1); // A
            WriteUInt16(stream, 1); // IN
        }

        stream.WriteByte(0); // OPT owner name is the root
        WriteUInt16(stream, OptRecordType);
        WriteUInt16(stream, udpPayloadSize);
        stream.WriteByte(0); // extended rcode
        stream.WriteByte(ednsVersion);
        WriteUInt16(stream, (ushort)(dnssecOk ? 0x8000 : 0));
        WriteUInt16(stream, 0); // rdlength

        return stream.ToArray();
    }

    private static int CountRecords(byte[] message, ushort recordType)
    {
        return ReadRecords(message).Count(record => record.Type == recordType);
    }

    private static List<WireRecord> ReadRecords(byte[] message)
    {
        // The four section counts live in the header, at offsets 4, 6, 8 and 10.
        var countOffset = 4;
        var questionCount = ReadUInt16(message, ref countOffset);
        var recordCount = ReadUInt16(message, ref countOffset) + ReadUInt16(message, ref countOffset) + ReadUInt16(message, ref countOffset);

        var offset = 12;
        for (var i = 0; i < questionCount; i++)
        {
            SkipDomainName(message, ref offset);
            offset += 4;
        }

        var records = new List<WireRecord>();
        for (var i = 0; i < recordCount; i++)
        {
            var name = ReadDomainName(message, ref offset);
            var type = ReadUInt16(message, ref offset);
            var recordClass = ReadUInt16(message, ref offset);
            var timeToLive = (uint)((message[offset] << 24) | (message[offset + 1] << 16) | (message[offset + 2] << 8) | message[offset + 3]);
            offset += 4;
            var rdLength = ReadUInt16(message, ref offset);
            records.Add(new WireRecord(name, type, recordClass, timeToLive, offset));
            offset += rdLength;
        }

        return records;
    }

    /// <summary>Reads a name the way DnsServer represents it: the labels, as ASCII, joined with dots.</summary>
    private static string ReadDomainName(byte[] message, ref int offset)
    {
        var labels = new List<string>();
        var position = offset;
        var jumped = false;
        while (true)
        {
            var length = message[position];
            if (length is 0)
            {
                position++;
                break;
            }

            if ((length & 0b1100_0000) == 0b1100_0000)
            {
                if (!jumped)
                {
                    offset = position + 2;
                    jumped = true;
                }

                position = ((length & 0b0011_1111) << 8) | message[position + 1];
                continue;
            }

            labels.Add(Encoding.ASCII.GetString(message, position + 1, length));
            position += 1 + length;
        }

        if (!jumped)
        {
            offset = position;
        }

        return string.Join('.', labels);
    }

    private static void WriteDomainName(MemoryStream stream, string domain)
    {
        foreach (var label in domain.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var labelBytes = Encoding.ASCII.GetBytes(label);
            stream.WriteByte((byte)labelBytes.Length);
            stream.Write(labelBytes, 0, labelBytes.Length);
        }

        stream.WriteByte(0);
    }

    private static void WriteUInt16(MemoryStream stream, ushort value)
    {
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)(value & 0xFF));
    }

    private static ushort ReadUInt16(byte[] data, ref int offset)
    {
        var value = (ushort)((data[offset] << 8) | data[offset + 1]);
        offset += 2;
        return value;
    }

    private static void SkipDomainName(byte[] data, ref int offset)
    {
        while (offset < data.Length)
        {
            var length = data[offset];
            if (length is 0)
            {
                offset++;
                return;
            }

            if ((length & 0b1100_0000) == 0b1100_0000)
            {
                offset += 2;
                return;
            }

            offset += 1 + length;
        }
    }

    /// <summary>Runs the handler of the proxy with an upstream in memory.</summary>
    private sealed class InMemoryProxy : IUpstreamDnsClientProvider, IUpstreamDnsClient, IDisposable
    {
        private readonly Func<DnsQueryMessage, CancellationToken, Task<DnsMessage>> _upstream;
        private readonly ConcurrentQueue<DnsQueryMessage> _upstreamQueries = new();
        private readonly ClientRateLimiter _rateLimiter;
        private readonly TemporaryDirectory _cacheDirectory;
        private readonly DnsProxyHandler _handler;

        private InMemoryProxy(DnsProxyOptions proxyOptions, TemporaryDirectory cacheDirectory, FilterEngineProvider filterEngineProvider, Func<DnsQueryMessage, CancellationToken, Task<DnsMessage>> upstream, TimeSpan upstreamQueryWaitTimeout)
        {
            var options = Options.Create(proxyOptions);
            _upstream = upstream;
            _cacheDirectory = cacheDirectory;
            _rateLimiter = new ClientRateLimiter(options) { UpstreamQueryWaitTimeout = upstreamQueryWaitTimeout };
            History = new RequestHistoryStore(options);
            _handler = new DnsProxyHandler(
                filterEngineProvider,
                new FilteringPauseState(TimeProvider.System),
                new CustomDnsRecordProvider(options, NullLogger<CustomDnsRecordProvider>.Instance),
                this,
                new DnsResponseCache(options, TimeProvider.System),
                _rateLimiter,
                new ClientAccessPolicy(options),
                History,
                options,
                TimeProvider.System,
                Logger);
        }

        public string DisplayName => "In memory";

        public RequestHistoryStore History { get; }

        public ListLogger<DnsProxyHandler> Logger { get; } = new();

        public ConcurrentQueue<DnsQueryMessage> UpstreamQueries => _upstreamQueries;

        public static Task<InMemoryProxy> CreateAsync(Func<DnsQueryMessage, DnsMessage> upstream, params string[] rules) => CreateAsync(new DnsProxyOptions(), upstream, rules);

        public static Task<InMemoryProxy> CreateAsync(DnsProxyOptions options, Func<DnsQueryMessage, DnsMessage> upstream, params string[] rules)
            => CreateAsync(options, (query, _) => Task.FromResult(upstream(query)), rules);

        public static Task<InMemoryProxy> CreateAsync(Func<DnsQueryMessage, CancellationToken, Task<DnsMessage>> upstream) => CreateAsync(new DnsProxyOptions(), upstream, []);

        public static async Task<InMemoryProxy> CreateAsync(DnsProxyOptions options, Func<DnsQueryMessage, CancellationToken, Task<DnsMessage>> upstream, string[] rules, TimeSpan? upstreamQueryWaitTimeout = null)
        {
            var cacheDirectory = TemporaryDirectory.Create();
            options.MaxDnsQueriesPerClientPerMinute = 0;
            options.BlockListCacheFolderPath = cacheDirectory.FullPath;
            options.Filters = [new FilterListOption { Url = "https://filters.example/list.txt", Format = "AdBlock" }];
            using var httpClientFactory = new FilterListHttpClientFactory(string.Join('\n', rules));
            var filterEngineProvider = new FilterEngineProvider(httpClientFactory, Options.Create(options), NullLogger<FilterEngineProvider>.Instance);
            await filterEngineProvider.RefreshAsync(CancellationToken.None);

            return new InMemoryProxy(options, cacheDirectory, filterEngineProvider, upstream, upstreamQueryWaitTimeout ?? TimeSpan.FromMinutes(1));
        }

        public async Task<DnsMessage> QueryAsync(string name, DnsQueryType type = DnsQueryType.A, ushort id = 1, bool checkingDisabled = false, IPAddress? client = null, CancellationToken cancellationToken = default)
        {
            var query = new DnsMessage { Id = id, RecursionDesired = true, CheckingDisabled = checkingDisabled };
            query.Questions.Add(new DnsQuestion(name, type));
            return await _handler.HandleAsync(new DnsRequestContext(query, DnsServerProtocol.Udp, new IPEndPoint(client ?? IPAddress.Loopback, 12345)), cancellationToken);
        }

        public int UpstreamCount { get; set; } = 1;

        public IReadOnlyList<IUpstreamDnsClient> GetUpstreams() => [.. Enumerable.Repeat(this, UpstreamCount)];

        public async Task<DnsResponseMessage> SendAsync(DnsQueryMessage query, CancellationToken cancellationToken)
        {
            _upstreamQueries.Enqueue(query);
            var response = await _upstream(query, cancellationToken);
            return ClientMessageEncoder.DecodeResponse(ServerMessageEncoder.EncodeResponse(response));
        }

        public void Dispose()
        {
            _rateLimiter.Dispose();
            _cacheDirectory.Dispose();
        }

        private sealed class FilterListHttpClientFactory(string content) : HttpMessageHandler, IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        }
    }

    /// <summary>Holds the continuations posted to it until <see cref="RunPendingWork"/>.</summary>
    private sealed class RecordingSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _work = new();

        public override void Post(SendOrPostCallback d, object? state) => _work.Enqueue((d, state));

        public void RunPendingWork()
        {
            while (_work.TryDequeue(out var item))
            {
                item.Callback(item.State);
            }
        }

        public void Dispose() => Assert.Empty(_work);
    }

    private sealed record WireRecord(string Name, ushort Type, ushort Class, uint TimeToLive, int DataOffset);

    /// <summary>A DNS server on loopback that answers with whatever the test's handler returns.</summary>
    private sealed class FakeUpstream : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private FakeUpstream(WebApplication app, int port)
        {
            _app = app;
            Url = $"udp://127.0.0.1:{port}";
        }

        public string Url { get; }

        public static FakeUpstream Start(Func<DnsRequestContext, DnsMessage> handler) => Start((context, cancellationToken) => ValueTask.FromResult(handler(context)));

        public static FakeUpstream Start(DnsRequestDelegate handler)
        {
            var port = GetAvailableUdpPort();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));

            var app = builder.Build();
            app.MapDnsHandler(handler);
            app.StartAsync().GetAwaiter().GetResult();

            return new FakeUpstream(app, port);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        private static int GetAvailableUdpPort()
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));

            return ((IPEndPoint)socket.LocalEndPoint!).Port;
        }
    }

    /// <summary>Serves a filter list over loopback HTTP so the refresh service has something to download.</summary>
    private sealed class FakeFilterList : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private FakeFilterList(WebApplication app, int port)
        {
            _app = app;
            Url = $"http://127.0.0.1:{port}/filters.txt";
        }

        public string Url { get; }

        public static FakeFilterList Start(string content)
        {
            var port = GetAvailableTcpPort();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls($"http://127.0.0.1:{port}");

            var app = builder.Build();
            app.MapGet("/filters.txt", () => Results.Text(content, "text/plain"));
            app.StartAsync().GetAwaiter().GetResult();

            return new FakeFilterList(app, port);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        private static int GetAvailableTcpPort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            return port;
        }
    }

    /// <summary>
    /// Applies the test configuration to a single host instead of the process-wide environment variables, so
    /// concurrently running tests cannot observe each other's settings.
    /// </summary>
    private sealed class DnsProxyApplicationFactory : WebApplicationFactory<DnsProxyProgram>
    {
        private const int ConfiguredUpstreamCount = 6;
        private const string UnreachableFilterUrl = "http://127.0.0.1:1/filters.txt";

        private readonly Dictionary<string, string> _settings;
        private readonly TemporaryDirectory _blockListCacheDirectory;

        private DnsProxyApplicationFactory(Dictionary<string, string> settings, TemporaryDirectory blockListCacheDirectory)
        {
            _settings = settings;
            _blockListCacheDirectory = blockListCacheDirectory;
        }

        public static DnsProxyApplicationFactory ForUpstreams(params string[] upstreamUrls) => ForUpstreams(upstreamUrls, filterListUrl: null);

        public static DnsProxyApplicationFactory ForUpstreams(string[] upstreamUrls, string? filterListUrl)
        {
            // The block-list cache defaults to the user profile, which the two target framework test processes would
            // share, and where the cached lists would be read back by the next run through FilterEngineProvider.
            var blockListCacheDirectory = TemporaryDirectory.Create();
            var settings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DnsProxy:DnsPort"] = "0",
                ["DnsProxy:HttpPort"] = "0",
                ["DnsProxy:FilterRefreshInterval"] = "01:00:00",
                ["DnsProxy:BlockListCacheFolderPath"] = blockListCacheDirectory.FullPath,
                ["DnsProxy:Filters:0:Url"] = filterListUrl ?? UnreachableFilterUrl,
                ["DnsProxy:Filters:0:Format"] = "AdBlock",
                ["DnsProxy:Filters:1:Url"] = UnreachableFilterUrl,
            };

            // appsettings.json declares six upstreams; every one of them must point at a fake server, otherwise a
            // failover test would fall through to a real public resolver.
            for (var i = 0; i < ConfiguredUpstreamCount; i++)
            {
                var url = upstreamUrls[Math.Min(i, upstreamUrls.Length - 1)];
                settings[$"DnsProxy:Upstreams:{i}:Url"] = url;
                settings[$"DnsProxy:Upstreams:{i}:Name"] = $"Fake {i}";
                settings[$"DnsProxy:Upstreams:{i}:Priority"] = i.ToString(CultureInfo.InvariantCulture);
            }

            return new DnsProxyApplicationFactory(settings, blockListCacheDirectory);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            foreach (var (name, value) in _settings)
            {
                builder.UseSetting(name, value);
            }
        }

        /// <summary>
        /// <see cref="WebApplicationFactory{TEntryPoint}.DisposeAsync"/> ends by calling this method once the host is
        /// stopped, so the cache folder is deleted on the async disposal path the tests use as well as the sync one.
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            if (disposing)
            {
                _blockListCacheDirectory.Dispose();
            }
        }
    }
}
