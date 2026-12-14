using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Meziantou.DnsProxy.History;
using Meziantou.DnsProxy.Proxy;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Hosting;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using DnsProxyProgram = global::Program;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;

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
