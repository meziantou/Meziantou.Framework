using System.Buffers.Binary;
using System.Net;
using Meziantou.Framework.DnsClient.Internal;
using Meziantou.Framework.DnsClient.Protocol;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;
using Meziantou.Framework.DnsClient.Transport;

using DnsResponseCode = Meziantou.Framework.DnsClient.Response.DnsResponseCode;

namespace Meziantou.Framework.DnsClient.Tests;

public sealed class DnsClientDnssecOptionsTests
{
    [Fact]
    public void Constructor_WithLocalValidationAndEdnsDisabled_Throws()
    {
        var exception = Assert.Throws<ArgumentException>(() => new DnsClient("1.1.1.1", DnsClientProtocol.Udp, new DnsClientOptions
        {
            EnableEdns = false,
            DnssecValidationMode = DnssecValidationMode.Local,
        }));

        Assert.Contains("EDNS", exception.Message);
    }

    [Fact]
    public async Task QueryAsync_DefaultOptions_DoesNotSetDnssecValidationBits()
    {
        using var transport = new CapturingTransport();
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);

        var response = await client.QueryAsync("example.com", DnsQueryType.A);

        Assert.NotNull(transport.LastQuery);
        Assert.False(IsCheckingDisabled(transport.LastQuery));
        Assert.False(GetOptDnssecOk(transport.LastQuery));
        Assert.Equal(DnssecValidationStatus.NotValidated, response.DnssecValidationResult.Status);
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_SetsDoAndCdBits()
    {
        using var transport = new CapturingTransport();
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions
        {
            DnssecValidationMode = DnssecValidationMode.Local,
        });

        await client.QueryAsync("example.com", DnsQueryType.A);

        Assert.NotNull(transport.LastQuery);
        Assert.True(IsCheckingDisabled(transport.LastQuery));
        Assert.True(GetOptDnssecOk(transport.LastQuery));
    }

    [Fact]
    public async Task QueryAsync_Https_DefaultOptions_RequestsHttp2OrLower()
    {
        using var handler = new CapturingHttpMessageHandler();
        using var client = new DnsClient("https://example.com/dns-query", DnsClientProtocol.Https, new DnsClientOptions
        {
            HttpHandler = handler,
        });

        await client.QueryAsync("example.com", DnsQueryType.A);

        Assert.Equal(HttpVersion.Version20, handler.RequestVersion);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, handler.RequestVersionPolicy);
    }

    [Fact]
    public async Task QueryAsync_Https_UsesConfiguredHttpVersion()
    {
        using var handler = new CapturingHttpMessageHandler();
        using var client = new DnsClient("https://example.com/dns-query", DnsClientProtocol.Https, new DnsClientOptions
        {
            HttpHandler = handler,
            HttpVersion = HttpVersion.Version20,
            HttpVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        });

        await client.QueryAsync("example.com", DnsQueryType.A);

        Assert.Equal(HttpVersion.Version20, handler.RequestVersion);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, handler.RequestVersionPolicy);
    }

    [Fact]
    public async Task QueryAsync_Https_ResponseWithAnAgeHeader_ReducesTheRecordTimeToLives()
    {
        // RFC 8484 5.1: a response replayed by an HTTP cache still carries the TTLs the resolver first sent, so the
        // time it spent in that cache has to come out of them.
        using var handler = new TimeToLiveHttpMessageHandler(age: TimeSpan.FromSeconds(250));
        using var client = new DnsClient("https://example.com/dns-query", DnsClientProtocol.Https, new DnsClientOptions
        {
            HttpHandler = handler,
        });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken);

        Assert.Equal(350u, Assert.Single(response.Answers).TimeToLive);
        Assert.Equal(650u, Assert.Single(response.Authorities).TimeToLive);
    }

    [Fact]
    public async Task QueryAsync_Https_ResponseWithoutAnAgeHeader_KeepsTheRecordTimeToLives()
    {
        using var handler = new TimeToLiveHttpMessageHandler(age: null);
        using var client = new DnsClient("https://example.com/dns-query", DnsClientProtocol.Https, new DnsClientOptions
        {
            HttpHandler = handler,
        });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken);

        Assert.Equal(600u, Assert.Single(response.Answers).TimeToLive);
        Assert.Equal(900u, Assert.Single(response.Authorities).TimeToLive);
    }

    [Fact]
    public async Task QueryAsync_Https_ResponseWithAnAgeLongerThanTheTimeToLives_ClampsThemToZero()
    {
        using var handler = new TimeToLiveHttpMessageHandler(age: TimeSpan.FromSeconds(5000));
        using var client = new DnsClient("https://example.com/dns-query", DnsClientProtocol.Https, new DnsClientOptions
        {
            HttpHandler = handler,
        });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken);

        Assert.Equal(0u, Assert.Single(response.Answers).TimeToLive);
        Assert.Equal(0u, Assert.Single(response.Authorities).TimeToLive);
    }

    [Fact]
    public async Task QueryAsync_Https_ResponseWithAnAgeHeader_LeavesTheOptRecordMetadataIntact()
    {
        using var handler = new TimeToLiveHttpMessageHandler(age: TimeSpan.FromSeconds(250), optTimeToLive: 0x01008000);
        using var client = new DnsClient("https://example.com/dns-query", DnsClientProtocol.Https, new DnsClientOptions
        {
            HttpHandler = handler,
        });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken);
        var opt = Assert.IsType<DnsOptRecord>(Assert.Single(response.AdditionalRecords));

        Assert.Equal(0x01008000u, opt.TimeToLive);
        Assert.True(opt.DnssecOk);
    }

    [Fact]
    public async Task QueryAsync_Https_UnknownLengthResponseLargerThanADnsMessage_IsRejectedWithoutBufferingItAll()
    {
        // The response declares no Content-Length, so the size limit can only be enforced while reading the body.
        using var handler = new StreamingHttpMessageHandler(totalLength: 1024 * 1024);
        using var client = new DnsClient("https://example.com/dns-query", DnsClientProtocol.Https, new DnsClientOptions
        {
            HttpHandler = handler,
        });

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken));

        Assert.True(handler.BytesRead <= MaxDnsMessageLength + 1, $"The transport read {handler.BytesRead} bytes of an oversized response instead of stopping at {MaxDnsMessageLength + 1}.");
    }

    [Fact]
    public async Task QueryAsync_Https_UnknownLengthResponseWithinTheLimit_IsRead()
    {
        using var handler = new StreamingHttpMessageHandler(totalLength: null);
        using var client = new DnsClient("https://example.com/dns-query", DnsClientProtocol.Https, new DnsClientOptions
        {
            HttpHandler = handler,
        });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.Equal("example.com", response.Questions[0].Name);
    }

    /// <summary>A DNS message can never exceed 65535 bytes; the transport must not buffer more than that.</summary>
    private const int MaxDnsMessageLength = 65535;

    /// <summary>Answers with a body of unknown length, counting how many bytes the transport actually pulls from it.</summary>
    private sealed class StreamingHttpMessageHandler : HttpMessageHandler
    {
        private readonly int? _totalLength;

        /// <param name="totalLength">
        /// The size of the padding body to answer with, representing a resolver that sends far more data than a DNS
        /// message can hold, or <see langword="null" /> to answer with a well-formed response.
        /// </param>
        public StreamingHttpMessageHandler(int? totalLength)
        {
            _totalLength = totalLength;
        }

        public long BytesRead { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = await request.Content!.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var body = _totalLength is { } length ? new byte[length] : CreateEmptyResponse(query);

            // A non-seekable stream is what makes StreamContent report no Content-Length. The response owns it.
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new CountingStream(this, body)),
            };
        }

        private sealed class CountingStream : Stream
        {
            private readonly StreamingHttpMessageHandler _owner;
            private readonly byte[] _content;
            private int _position;

            public CountingStream(StreamingHttpMessageHandler owner, byte[] content)
            {
                _owner = owner;
                _content = content;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                // Answer in small chunks, so a reader that ignores the limit has to come back for more.
                var count = Math.Min(Math.Min(buffer.Length, 4096), _content.Length - _position);
                _content.AsSpan(_position, count).CopyTo(buffer);
                _position += count;
                _owner.BytesRead += count;
                return count;
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
                => ValueTask.FromResult(Read(buffer.Span));

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
                => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override void Flush() => throw new NotSupportedException();

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    private static bool IsCheckingDisabled(byte[] query)
    {
        var flags = (query[2] << 8) | query[3];
        return (flags & 0x0010) != 0;
    }

    private static bool GetOptDnssecOk(byte[] query)
    {
        var position = 12;
        while (query[position] != 0)
        {
            position += query[position] + 1;
        }

        position += 1 + 2 + 2;
        Assert.Equal(0, query[position]);
        Assert.Equal(0, query[position + 1]);
        Assert.Equal((byte)DnsQueryType.OPT, query[position + 2]);

        var flags = (query[position + 7] << 8) | query[position + 8];
        return (flags & 0x8000) != 0;
    }

    private static byte[] CreateEmptyResponse(byte[] query) => DnsTestMessages.CreateEmptyResponse(query);

    private sealed class CapturingTransport : IDnsTransport
    {
        public byte[] LastQuery { get; private set; } = [];

        public Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken)
        {
            LastQuery = query;
            return Task.FromResult(new DnsTransportResponse(CreateEmptyResponse(query)));
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Answers every query with an A record of TTL 600 and an SOA authority record of TTL 900.</summary>
    private sealed class TimeToLiveHttpMessageHandler : HttpMessageHandler
    {
        private readonly TimeSpan? _age;
        private readonly uint _optTimeToLive;

        public TimeToLiveHttpMessageHandler(TimeSpan? age, uint optTimeToLive = 0)
        {
            _age = age;
            _optTimeToLive = optTimeToLive;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = await request.Content!.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var body = DnsTestMessages.CreateResponseWithTimeToLives(query, answerTimeToLive: 600, authorityTimeToLive: 900, _optTimeToLive);

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body),
            };

            response.Headers.Age = _age;
            return response;
        }
    }

    private sealed class CapturingHttpMessageHandler : HttpMessageHandler
    {
        public Version? RequestVersion { get; private set; }

        public HttpVersionPolicy? RequestVersionPolicy { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestVersion = request.Version;
            RequestVersionPolicy = request.VersionPolicy;

            var query = await request.Content!.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(CreateEmptyResponse(query)),
            };
        }
    }

    [Fact]
    public async Task QueryAsync_ResponseWithMismatchedIdentifier_IsRejected()
    {
        using var transport = new ScriptedTransport(query => MutateHeader(DnsTestMessages.CreateEmptyResponse(query), id: 0xFFFF));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task QueryAsync_ResponseAnsweringADifferentQuestion_IsRejected()
    {
        using var transport = new ScriptedTransport(query =>
        {
            // Echo the identifier but answer for a name the caller never asked about.
            var response = DnsTestMessages.CreateEmptyResponse(query);
            var forged = new List<byte>(response[..12]);
            forged.AddRange([8, (byte)'a', (byte)'t', (byte)'t', (byte)'a', (byte)'c', (byte)'k', (byte)'e', (byte)'r', 4, (byte)'t', (byte)'e', (byte)'s', (byte)'t', 0]);
            forged.AddRange([0x00, 0x01, 0x00, 0x01]);
            return [.. forged];
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task QueryAsync_ResponseWithoutTheQueryResponseBit_IsRejected()
    {
        using var transport = new ScriptedTransport(query => MutateHeader(DnsTestMessages.CreateEmptyResponse(query), clearQueryResponseBit: true));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task QueryAsync_MatchingResponse_IsAccepted()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);

        var response = await client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.Equal("example.com", response.Questions[0].Name);
    }

    [Fact]
    public async Task QueryAsync_Quic_SendsMessageIdZeroAndAcceptsAResponseWithIdZero()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        using var client = new DnsClient(transport, DnsClientProtocol.Quic, options: null);

        var response = await client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken);

        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(transport.LastQuery));
        Assert.Equal(0, response.Header.Id);
        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
    }

    [Fact]
    public async Task SendAsync_Quic_SendsMessageIdZeroWhenTheMessageHasAnId()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        using var client = new DnsClient(transport, DnsClientProtocol.Quic, options: null);
        var message = new DnsQueryMessage { Id = 0x1234 };
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));

        var response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(transport.LastQuery));
        Assert.Equal(0, response.Header.Id);
        Assert.Equal((ushort)0x1234, message.Id);
    }

    [Fact]
    public async Task SendAsync_Udp_SendsTheIdOfTheMessage()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);
        var message = new DnsQueryMessage { Id = 0x1234 };
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));

        var response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Equal(0x1234, BinaryPrimitives.ReadUInt16BigEndian(transport.LastQuery));
        Assert.Equal(0x1234, response.Header.Id);
    }

    [Fact]
    public async Task QueryAsync_Quic_ResponseWithANonZeroIdentifier_IsRejected()
    {
        // RFC 9250 section 4.3.3: a DoQ message with a nonzero ID is a protocol error
        using var transport = new ScriptedTransport(query => MutateHeader(DnsTestMessages.CreateEmptyResponse(query), id: 0x1234));
        using var client = new DnsClient(transport, DnsClientProtocol.Quic, options: null);

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendAsync_DoesNotMutateTheCallersMessage()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions
        {
            DnssecValidationMode = DnssecValidationMode.None,
            DnssecOk = true,
        });

        var message = new DnsQueryMessage();
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));

        await client.SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Null(message.EdnsOptions);
        Assert.False(message.CheckingDisabled);
    }

    [Fact]
    public async Task SendAsync_ConvertsUnicodeQuestionNamesToPunycode()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);

        var message = new DnsQueryMessage();
        message.Questions.Add(new DnsQuestion("münchen.de", DnsQueryType.A));

        await client.SendAsync(message, TestContext.Current.CancellationToken);

        var name = ReadQuestionName(transport.LastQuery);
        Assert.Equal("xn--mnchen-3ya.de", name);
    }

    [Fact]
    public async Task SendAsync_DefaultOptions_IncludesAnEdnsOptRecord()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);

        var message = new DnsQueryMessage();
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));

        await client.SendAsync(message, TestContext.Current.CancellationToken);

        // ARCOUNT must be 1: QueryAsync and SendAsync have to agree on whether EDNS is advertised.
        Assert.Equal(1, (transport.LastQuery[10] << 8) | transport.LastQuery[11]);
    }

    [Fact]
    public async Task QueryAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);
        client.Dispose();
        client.Dispose(); // must be idempotent

        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.QueryAsync("example.com", DnsQueryType.A, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveTimeout_ThrowsArgumentOutOfRangeException(int seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var client = new DnsClient("1.1.1.1", DnsClientProtocol.Udp, new DnsClientOptions { Timeout = TimeSpan.FromSeconds(seconds) });
        });
    }

    [Fact]
    public void Constructor_HttpsProtocolWithACleartextUrl_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            using var client = new DnsClient("http://resolver.example/dns-query", DnsClientProtocol.Https);
        });
    }

    [Theory]
    [InlineData("8.8.8.8:70000")]
    [InlineData("8.8.8.8: 53")]
    public void Constructor_MalformedPort_ThrowsArgumentException(string server)
    {
        // A bad port must be reported against the server argument, not as an internal 'port' parameter.
        var exception = Record.Exception(() =>
        {
            using var client = new DnsClient(server, DnsClientProtocol.Udp);
        });

        Assert.IsAssignableTo<ArgumentException>(exception);
    }

    private static string ReadQuestionName(byte[] query)
    {
        var reader = new DnsWireReader(query.AsSpan(12).ToArray());
        return reader.ReadDomainName();
    }

    private static byte[] MutateHeader(byte[] response, ushort? id = null, bool clearQueryResponseBit = false)
    {
        if (id is not null)
        {
            response[0] = (byte)(id.Value >> 8);
            response[1] = (byte)id.Value;
        }

        if (clearQueryResponseBit)
        {
            response[2] &= 0x7F;
        }

        return response;
    }

    private static readonly byte[] TsigSecret = [.. Enumerable.Range(1, 32).Select(value => (byte)value)];

    [Fact]
    public async Task QueryAsync_WithATsigKey_SignsTheQueryAndVerifiesTheResponse()
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret);
        using var transport = new ScriptedTransport(query =>
        {
            var requestMac = DnsTestMessages.VerifyQuerySignature(query, key) ?? throw new InvalidOperationException("The query is not signed with the key");
            var response = DnsTestMessages.CreateResponse(query, [DnsTestMessages.A("example.com", "192.0.2.1")]);
            return DnsTestMessages.SignResponses([response], key, requestMac, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds())[0];
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.Single(response.Answers.OfType<DnsARecord>());
        Assert.IsType<DnsTsigRecord>(response.AdditionalRecords[^1]);
    }

    [Fact]
    public async Task QueryAsync_WithATsigKey_UnsignedResponse_IsRejected()
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret);
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateResponse(query, []));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        var exception = await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken));
        Assert.Contains("not signed", exception.Message);
    }

    [Fact]
    public async Task QueryAsync_WithATsigKey_ResponseSignedWithAnotherSecret_IsRejected()
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret);
        var otherKey = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, new byte[32]);
        using var transport = new ScriptedTransport(query =>
        {
            var requestMac = DnsTestMessages.VerifyQuerySignature(query, key)!;
            return DnsTestMessages.SignResponses([DnsTestMessages.CreateResponse(query, [])], otherKey, requestMac, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds())[0];
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        var exception = await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken));
        Assert.Contains("not valid", exception.Message);
    }

    [Fact]
    public async Task QueryAsync_WithATsigKey_ResponseSignedTooLongAgo_IsRejected()
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret) { Fudge = TimeSpan.FromSeconds(10) };
        using var transport = new ScriptedTransport(query =>
        {
            var requestMac = DnsTestMessages.VerifyQuerySignature(query, key)!;
            return DnsTestMessages.SignResponses([DnsTestMessages.CreateResponse(query, [])], key, requestMac, (ulong)DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds())[0];
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken));
    }

    [Fact]
    public async Task QueryAsync_WithATsigKey_ServerReportsBadKey_ReturnsTheTsigErrorAsTheResponseCode()
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret);
        using var transport = new ScriptedTransport(query =>
        {
            // RFC 8945 section 5.2.2: the server does not know the key, and answers NOTAUTH with an unsigned TSIG record
            var response = DnsTestMessages.CreateResponse(query, [], responseCode: DnsResponseCode.NotAuthoritative);
            return DnsTsig.Sign(response, key, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), priorMac: [], unsignedMessages: [], timersOnly: false, DnsResponseCode.BadKey, out _);
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(DnsResponseCode.BadKey, response.Header.ResponseCode);
    }

    [Theory]
    [InlineData(DnsResponseCode.NameError, DnsResponseCode.NameError)]
    [InlineData(DnsResponseCode.NotAuthoritative, DnsResponseCode.Refused)]
    [InlineData(DnsResponseCode.NameError, DnsResponseCode.BadKey)]
    public async Task QueryAsync_WithATsigKey_UnsignedResponseWithAForgedError_IsRejected(DnsResponseCode responseCode, DnsResponseCode tsigError)
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret);
        using var transport = new ScriptedTransport(query =>
        {
            var response = DnsTestMessages.CreateResponse(query, [], responseCode: responseCode);
            return DnsTsig.Sign(response, key, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), priorMac: [], unsignedMessages: [], timersOnly: false, tsigError, out _);
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken));
    }

    [Fact]
    public async Task QueryAsync_WithATsigKey_BadKeyResponseWithRecords_IsRejected()
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret);
        using var transport = new ScriptedTransport(query =>
        {
            var response = DnsTestMessages.CreateResponse(query, [DnsTestMessages.A("example.com", "192.0.2.66")], responseCode: DnsResponseCode.NotAuthoritative);
            return DnsTsig.Sign(response, key, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), priorMac: [], unsignedMessages: [], timersOnly: false, DnsResponseCode.BadKey, out _);
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken));
    }

    [Fact]
    public async Task QueryAsync_WithATsigKey_SignedBadTimeResponse_ReturnsBadTime()
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret);
        using var transport = new ScriptedTransport(query =>
        {
            // RFC 8945 section 5.2.3: the clocks differ, the server signs its answer with its own time
            var requestMac = DnsTestMessages.VerifyQuerySignature(query, key)!;
            var response = DnsTestMessages.CreateResponse(query, [], responseCode: DnsResponseCode.NotAuthoritative);
            return DnsTsig.Sign(response, key, (ulong)DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds(), requestMac, unsignedMessages: [], timersOnly: false, DnsResponseCode.BadTime, out _);
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(DnsResponseCode.BadTime, response.Header.ResponseCode);
    }

    [Fact]
    public async Task QueryAsync_WithATsigKey_BadTimeResponseSignedWithAnotherSecret_IsRejected()
    {
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret);
        var otherKey = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, new byte[32]);
        using var transport = new ScriptedTransport(query =>
        {
            var requestMac = DnsTestMessages.VerifyQuerySignature(query, key)!;
            var response = DnsTestMessages.CreateResponse(query, [], responseCode: DnsResponseCode.NotAuthoritative);
            return DnsTsig.Sign(response, otherKey, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), requestMac, unsignedMessages: [], timersOnly: false, DnsResponseCode.BadTime, out _);
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { TsigKey = key });

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken));
    }

    [Fact]
    public void DnsTsigKey_InvalidArguments_Throw()
    {
        Assert.Throws<ArgumentException>(() => new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, []));
        Assert.Throws<ArgumentException>(() => new DnsTsigKey("", DnsTsigAlgorithm.HmacSha256, TsigSecret));
        Assert.Throws<ArgumentException>(() => new DnsTsigKey(new string('a', 64), DnsTsigAlgorithm.HmacSha256, TsigSecret));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DnsTsigKey("tsig-key", (DnsTsigAlgorithm)42, TsigSecret));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret) { Fudge = TimeSpan.FromSeconds(65536) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigSecret) { Fudge = TimeSpan.FromMilliseconds(1500) });
    }

    [Fact]
    public async Task QueryAsync_WithCookies_SendsTheClientCookieThenTheServerCookie()
    {
        byte[] serverCookie = [9, 9, 9, 9, 9, 9, 9, 9, 1, 2, 3, 4];
        var cookies = new List<byte[]?>();
        using var transport = new ScriptedTransport(query =>
        {
            var cookie = DnsTestMessages.GetCookie(query);
            cookies.Add(cookie);
            return DnsTestMessages.CreateResponse(query, [], cookie: [.. cookie!.AsSpan(0, 8), .. serverCookie]);
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { EnableCookies = true });

        await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);
        await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.HasCount(2, cookies);
        Assert.HasCount(8, cookies[0]!);
        Assert.Equal([.. cookies[0]!, .. serverCookie], cookies[1]);
    }

    [Fact]
    public async Task QueryAsync_WithCookies_ResponseWithAnotherClientCookie_IsRejected()
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateResponse(query, [], cookie: [1, 2, 3, 4, 5, 6, 7, 8]));
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { EnableCookies = true });

        await Assert.ThrowsAsync<DnsProtocolException>(() => client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken));
    }

    [Fact]
    public async Task QueryAsync_WithCookies_BadCookieResponse_IsRetriedOnceWithTheServerCookie()
    {
        var queryCount = 0;
        using var transport = new ScriptedTransport(query =>
        {
            queryCount++;
            var cookie = DnsTestMessages.GetCookie(query)!;
            var responseCode = cookie.Length is 8 ? DnsResponseCode.BadCookie : DnsResponseCode.NoError;
            return DnsTestMessages.CreateResponse(query, [], responseCode: responseCode, cookie: [.. cookie.AsSpan(0, 8), 1, 2, 3, 4, 5, 6, 7, 8]);
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { EnableCookies = true });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.Equal(2, queryCount);
    }

    [Fact]
    public async Task QueryAsync_WithCookies_RepeatedBadCookie_IsReturned()
    {
        var queryCount = 0;
        using var transport = new ScriptedTransport(query =>
        {
            queryCount++;
            var cookie = DnsTestMessages.GetCookie(query)!;
            return DnsTestMessages.CreateResponse(query, [], responseCode: DnsResponseCode.BadCookie, cookie: [.. cookie.AsSpan(0, 8), 1, 2, 3, 4, 5, 6, 7, (byte)queryCount]);
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { EnableCookies = true });

        var response = await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(DnsResponseCode.BadCookie, response.Header.ResponseCode);
        Assert.Equal(2, queryCount);
    }

    [Fact]
    public async Task QueryAsync_WithoutCookies_SendsNoCookie()
    {
        using var transport = new CapturingTransport();
        using var client = new DnsClient(transport, DnsClientProtocol.Udp, options: null);

        await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Null(DnsTestMessages.GetCookie(transport.LastQuery));
    }

    [Fact]
    public void Constructor_WithCookiesAndEdnsDisabled_Throws()
    {
        using var transport = new CapturingTransport();
        Assert.Throws<ArgumentException>(() => new DnsClient(transport, DnsClientProtocol.Udp, new DnsClientOptions { EnableCookies = true, EnableEdns = false }));
    }

    [Fact]
    public void TransferZoneAsync_OverHttps_ThrowsNotSupportedException()
    {
        using var client = new DnsClient("https://dns.example/dns-query", DnsClientProtocol.Https);

        Assert.Throws<NotSupportedException>(() => client.TransferZoneAsync("example.com"));
    }

    [Theory]
    [InlineData(DnsClientProtocol.Tls)]
    [InlineData(DnsClientProtocol.Https)]
    [InlineData(DnsClientProtocol.Quic)]
    public async Task QueryAsync_EncryptedTransport_PadsTheQueries(DnsClientProtocol protocol)
    {
        foreach (var name in new[] { "a", "example.com", string.Join('.', Enumerable.Repeat(new string('a', 60), 4)) })
        {
            using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
            using var client = new DnsClient(transport, protocol, new DnsClientOptions { EnableCookies = true });

            await client.QueryAsync(name, DnsQueryType.A, XunitCancellationToken);

            Assert.Equal(0, transport.LastQuery.Length % 128);
            Assert.True(HasPadding(transport.LastQuery));
        }
    }

    [Theory]
    [InlineData(DnsTsigAlgorithm.HmacSha256)]
    [InlineData(DnsTsigAlgorithm.HmacSha512)]
    [InlineData(DnsTsigAlgorithm.HmacMd5)]
    public async Task QueryAsync_EncryptedTransportWithATsigKey_PadsTheSignedQuery(DnsTsigAlgorithm algorithm)
    {
        var key = new DnsTsigKey("tsig-key", algorithm, TsigSecret);
        using var transport = new ScriptedTransport(query =>
        {
            // The signature covers the padding
            var requestMac = DnsTestMessages.VerifyQuerySignature(query, key);
            Assert.NotNull(requestMac);
            return DnsTestMessages.SignResponses([DnsTestMessages.CreateEmptyResponse(query)], key, requestMac, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds())[0];
        });
        using var client = new DnsClient(transport, DnsClientProtocol.Tls, new DnsClientOptions { TsigKey = key });

        await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.Equal(0, transport.LastQuery.Length % 128);
        Assert.True(HasPadding(transport.LastQuery));
    }

    [Theory]
    [InlineData(DnsClientProtocol.Udp, true, true)]
    [InlineData(DnsClientProtocol.Tcp, true, true)]
    [InlineData(DnsClientProtocol.Tls, false, true)]
    [InlineData(DnsClientProtocol.Tls, true, false)]
    public async Task QueryAsync_ClearTransportOrDisabledPaddingOrNoEdns_DoesNotPadTheQuery(DnsClientProtocol protocol, bool enablePadding, bool enableEdns)
    {
        using var transport = new ScriptedTransport(query => DnsTestMessages.CreateEmptyResponse(query));
        using var client = new DnsClient(transport, protocol, new DnsClientOptions { EnablePadding = enablePadding, EnableEdns = enableEdns });

        await client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken);

        Assert.False(HasPadding(transport.LastQuery));
    }

    private static bool HasPadding(byte[] query)
    {
        return DnsMessageEncoder.DecodeResponse(query).AdditionalRecords.OfType<DnsOptRecord>().SelectMany(opt => opt.Options).Any(option => option.Code is DnsMessageEncoder.PaddingOptionCode);
    }

    [Theory]
    [InlineData("2001:db8::1", "2001:db8::1", 853)]
    [InlineData("[2001:db8::1]", "2001:db8::1", 853)]
    [InlineData("[2001:db8::1]:8853", "2001:db8::1", 8853)]
    [InlineData("192.0.2.1", "192.0.2.1", 853)]
    [InlineData("192.0.2.1:8853", "192.0.2.1", 8853)]
    public void ParseHostAndEndpoint_Address_ReturnsTheHostWithoutBrackets(string server, string expectedHost, int expectedPort)
    {
        var (host, endpoint) = DnsClient.ParseHostAndEndpoint(server, defaultPort: 853, options: null);

        Assert.Equal(expectedHost, host);
        Assert.Equal(new IPEndPoint(IPAddress.Parse(expectedHost), expectedPort), endpoint);
    }

    [Fact]
    public void HttpsTransport_HasNoTimeoutAndRefusesCookies()
    {
        using var defaultTransport = new DnsHttpsTransport(new Uri("https://dns.example/dns-query"), handler: null, HttpVersion.Version20, HttpVersionPolicy.RequestVersionOrLower);
        Assert.Equal(Timeout.InfiniteTimeSpan, defaultTransport.HttpClientTimeout);

        using var handler = DnsHttpsTransport.CreateDefaultHandler();
        Assert.False(handler.UseCookies);
        Assert.False(handler.AllowAutoRedirect);
        Assert.True(handler.EnableMultipleHttp2Connections);
        Assert.True(handler.EnableMultipleHttp3Connections);
        using var transport = new DnsHttpsTransport(new Uri("https://dns.example/dns-query"), handler, HttpVersion.Version20, HttpVersionPolicy.RequestVersionOrLower);
        Assert.Equal(Timeout.InfiniteTimeSpan, transport.HttpClientTimeout);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task HttpsTransport_Redirect_IsNotFollowedAndThrows(HttpStatusCode statusCode)
    {
        var requestCount = 0;
        using var handler = new RespondingHandler(_ =>
        {
            requestCount++;
            var response = new HttpResponseMessage(statusCode);
            response.Headers.Location = new Uri("http://other.example/dns-query");
            return response;
        });
        using var transport = new DnsHttpsTransport(new Uri("https://dns.example/dns-query"), handler, HttpVersion.Version20, HttpVersionPolicy.RequestVersionOrLower);
        using var client = new DnsClient(transport, DnsClientProtocol.Https, options: null);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.QueryAsync("example.com", DnsQueryType.A, XunitCancellationToken));

        Assert.Equal(statusCode, exception.StatusCode);
        Assert.Contains("http://other.example/dns-query", exception.Message, StringComparison.Ordinal);
        Assert.Equal(1, requestCount);
    }

    [Fact]
    public async Task HttpsTransport_TheQueriesInProgressAreLimited()
    {
        using var handler = new HoldingHandler();
        using var transport = new DnsHttpsTransport(new Uri("https://dns.example/dns-query"), handler, HttpVersion.Version20, HttpVersionPolicy.RequestVersionOrLower);
        var queries = Enumerable.Range(0, DnsHttpsTransport.MaxConcurrentQueries + 100).Select(_ => transport.SendAsync([0], XunitCancellationToken)).ToArray();
        Assert.Equal(DnsHttpsTransport.MaxConcurrentQueries, handler.RequestCount);

        // A query that waits can be canceled
        using var cancellationTokenSource = new CancellationTokenSource();
        var canceledQuery = transport.SendAsync([0], cancellationTokenSource.Token);
        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledQuery);

        handler.Release();
        Assert.HasCount(DnsHttpsTransport.MaxConcurrentQueries + 100, await Task.WhenAll(queries));
        Assert.Equal(DnsHttpsTransport.MaxConcurrentQueries + 100, handler.RequestCount);
    }

    private sealed class HoldingHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requestCount;

        public int RequestCount => Volatile.Read(ref _requestCount);

        public void Release() => _released.SetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            await _released.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0]) };
        }
    }

    private sealed class RespondingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100L * 24 * 3600)]
    public void Constructor_InvalidConnectionIdleTimeout_ThrowsArgumentOutOfRangeException(long seconds)
    {
        using var transport = new CapturingTransport();
        Assert.Throws<ArgumentOutOfRangeException>(() => new DnsClient(transport, DnsClientProtocol.Tcp, new DnsClientOptions { ConnectionIdleTimeout = TimeSpan.FromSeconds(seconds) }));
    }

    private sealed class ScriptedTransport : IDnsTransport
    {
        private readonly Func<byte[], byte[]> _respond;

        public ScriptedTransport(Func<byte[], byte[]> respond)
        {
            _respond = respond;
        }

        public byte[] LastQuery { get; private set; } = [];

        public Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken)
        {
            LastQuery = query;
            return Task.FromResult(new DnsTransportResponse(_respond(query)));
        }

        public void Dispose()
        {
        }
    }
}
