using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Hosting;
using Meziantou.Framework.DnsServer.Listeners;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Meziantou.Framework.DnsServer.Protocol.Wire;
using Meziantou.Framework.Fuzzing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using ClientProtocol = Meziantou.Framework.DnsClient.Protocol;
using ClientRecords = Meziantou.Framework.DnsClient.Response.Records;
using ClientResponse = Meziantou.Framework.DnsClient.Response;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;

namespace Meziantou.Framework.DnsFuzz;

/// <summary>
/// Targets of Meziantou.Framework.DnsServer, which decodes the queries it receives from the network: decoding only throws
/// <see cref="DnsProtocolException"/>, a decoded message encodes again unless it holds a value the encoder cannot write,
/// and the request pipeline answers every query with a well-formed response.
/// </summary>
internal static class DnsServerFuzzTargets
{
    // An input this short cannot hold record data that grows past 65535 bytes once encoded again: names behind
    // compression pointers are written in full in the data of the types defined after RFC 1035 (at most two names per
    // record)
    private const int MaxInputLengthWithoutRecordDataOverflow = 20_000;

    private const string SeveralOptRecordsError = "The DNS message has more than one OPT record.";

    private static readonly int[] ResponseSizes = [512, 1232, 4096, ushort.MaxValue];

    private static readonly DnsServerProtocol[] Protocols = [DnsServerProtocol.Udp, DnsServerProtocol.Tcp, DnsServerProtocol.Tls, DnsServerProtocol.Https, DnsServerProtocol.Quic];

    /// <summary>The longest base64url string the DNS over HTTPS endpoint decodes: one that can hold a message of the maximum size.</summary>
    private const int MaxEncodedQueryLength = ((DnsMessageEncoder.MaxMessageSize + 2) / 3 * 4) + 4;

    private static readonly IPEndPoint RemoteEndPoint = new(IPAddress.Loopback, 50000);

    /// <summary>
    /// The first byte selects a size limit, the rest is a message. A decoded message encodes again exactly when every
    /// name splits into valid labels, and the encoding decodes to the same message (names compared ignoring case: the
    /// encoder compresses names case-insensitively) with the same octets in the text records. Encoding is a fixed point
    /// after one round, and does not modify the message. The size-limited encoding fits in the limit: it omits the
    /// additional records first, by whole RRsets, then drops all the records and sets TC.
    /// The additional section, whose only OPT record is extracted without being materialized, gives the same records and
    /// the same exception as when every record is materialized, or an error when it has several OPT records. A message whose
    /// names are longer than the limit of the decoder is rejected.
    /// </summary>
    [FuzzTarget("dns-server-message")]
    [FuzzSeedSource(nameof(DnsSeeds.GetMessageSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.WireTokens), MemberType = typeof(DnsSeeds))]
    public static void Message(byte maxSizeIndex, ReadOnlySpan<byte> data)
    {
        var maxSize = FuzzReader.Pick(ResponseSizes, maxSizeIndex);
        DnsMessage message;
        try
        {
            message = DnsMessageEncoder.DecodeQuery(data);
        }
        catch (DnsProtocolException ex)
        {
            CheckAdditionalSection(message: null, ex.Message, data);
            return;
        }

        CheckDecodedMessage(message, data);
        CheckNameLimit(message, data);
        CheckAdditionalSection(message, error: null, data);

        var isRepresentable = IsRepresentable(message, includeRecords: true);
        byte[] encoded;
        try
        {
            encoded = DnsMessageEncoder.EncodeResponse(message);
        }
        catch (DnsProtocolException ex)
        {
            FuzzAssert.True(!isRepresentable || data.Length > MaxInputLengthWithoutRecordDataOverflow, $"A decoded message must encode again: {ex.Message}");
            return;
        }

        FuzzAssert.True(isRepresentable, "The encoder must reject a name with an empty label");

        var expected = DnsMessageText.Format(message, normalizeNames: true);
        DnsMessage decoded;
        try
        {
            decoded = DnsMessageEncoder.DecodeQuery(encoded);
        }
        catch (DnsProtocolException ex)
        {
            throw new FuzzAssertionException("The server cannot decode a message it encoded", ex);
        }

        FuzzAssert.Equal(expected, DnsMessageText.Format(decoded, normalizeNames: true), "Encoding then decoding must give the same message");
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(DnsMessageEncoder.EncodeResponse(decoded)), "Encoding must be a fixed point after one round");
        FuzzAssert.Equal(FormatTextOctets(message), FormatTextOctets(decoded), "Encoding then decoding must give the same octets in the text records");

        // The client reads the labels as bytes: the server must write the names it read, not only names with the same text
        if (TryDecodeWithClient(data) is { } original)
        {
            var reencoded = TryDecodeWithClient(encoded);
            FuzzAssert.True(reencoded is not null, "The client must decode the encoded message");
            FuzzAssert.Equal(DnsMessageText.Format(original, normalizeNames: true, includeResponseCode: true, presentationNames: true), DnsMessageText.Format(reencoded, normalizeNames: true, includeResponseCode: true, presentationNames: true), "The client must read the same message from the decoded and encoded message");
        }

        CheckSizeLimitedEncoding(decoded, encoded, maxSize);
    }

    /// <summary>Checks <see cref="DnsMessageEncoder.EncodeResponse"/> with a size limit, for a message whose encoding without limit is <paramref name="encoded"/>.</summary>
    private static void CheckSizeLimitedEncoding(DnsMessage message, byte[] encoded, int maxSize)
    {
        var limited = DnsMessageEncoder.EncodeResponse(message, maxSize);
        FuzzAssert.True(DnsMessageEncoder.EncodeResponse(message).AsSpan().SequenceEqual(encoded), "Encoding must not modify the message");
        FuzzAssert.True(limited.Length <= maxSize, $"The response is {limited.Length} bytes, more than the {maxSize}-byte limit");
        if (encoded.Length <= maxSize)
        {
            FuzzAssert.True(limited.AsSpan().SequenceEqual(encoded), "A response within the limit must not change");
            return;
        }

        var truncated = DnsMessageEncoder.DecodeQuery(limited);

        // A second message, which shares the records, to remove the additional ones
        var expected = DnsMessageEncoder.DecodeQuery(encoded);
        var additionalRecords = expected.AdditionalRecords.ToArray();
        expected.AdditionalRecords.Clear();
        if (DnsMessageEncoder.EncodeResponse(expected).Length <= maxSize)
        {
            if (truncated.IsTruncated && !message.IsTruncated)
            {
                FuzzAssert.True(message.Answers.Count is 0 && message.Authorities.Any(record => record.Type is DnsQueryType.NS), "Omitting additional records must only set the TC bit for the glue records of a referral");
                expected.IsTruncated = true;
            }

            var count = truncated.AdditionalRecords.Count;
            FuzzAssert.True(count < additionalRecords.Length, "A response that does not fit must omit additional records");
            foreach (var record in additionalRecords.AsSpan(0, count))
            {
                expected.AdditionalRecords.Add(record);
            }

            FuzzAssert.Equal(DnsMessageText.Format(expected, normalizeNames: true), DnsMessageText.Format(truncated, normalizeNames: true), "The answers, the authority records and the first additional records must be kept");
            FuzzAssert.True(count is 0 || !IsSameRrset(additionalRecords[count - 1], additionalRecords[count]), "An RRset must not be cut");

            var next = count;
            do
            {
                expected.AdditionalRecords.Add(additionalRecords[next++]);
            }
            while (next < additionalRecords.Length && IsSameRrset(additionalRecords[next - 1], additionalRecords[next]));

            FuzzAssert.True(DnsMessageEncoder.EncodeResponse(expected).Length > maxSize, "The next RRset fits, so it must not be omitted");
            return;
        }

        FuzzAssert.True(truncated.IsTruncated, "A response that does not fit must have the TC bit");
        FuzzAssert.True(truncated.Answers.Count is 0 && truncated.Authorities.Count is 0 && truncated.AdditionalRecords.Count is 0, "A truncated response must not keep a partial section");
        FuzzAssert.True(truncated.Questions.Count is 0 || truncated.Questions.Count == message.Questions.Count, "A truncated response keeps all the questions or none");
        FuzzAssert.Equal(message.EdnsOptions is null, truncated.EdnsOptions is null, "Truncation must keep the OPT record");
    }

    private static bool IsSameRrset(DnsResourceRecord first, DnsResourceRecord second)
    {
        return first.Type == second.Type && first.Class == second.Class && string.Equals(first.Name, second.Name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The octets of the records whose text is not always valid UTF-8, one line for each record.</summary>
    private static string FormatTextOctets(DnsMessage message)
    {
        var sb = new StringBuilder();
        foreach (var record in message.Answers.Concat(message.Authorities).Concat(message.AdditionalRecords))
        {
            IEnumerable<ReadOnlyMemory<byte>> values = record.Data switch
            {
                DnsTxtRecordData txt => txt.TextBytes,
                DnsCaaRecordData caa => [caa.TagBytes, caa.ValueBytes],
                DnsHinfoRecordData hinfo => [hinfo.CpuBytes, hinfo.OsBytes],
                DnsNaptrRecordData naptr => [naptr.FlagsBytes, naptr.ServicesBytes, naptr.RegexpBytes],
                DnsUriRecordData uri => [uri.TargetBytes],
                _ => [],
            };

            sb.Append(record.Type).AppendJoin(',', values.Select(value => Convert.ToHexString(value.Span))).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>
    /// A text of lines, each one a step: "=name" writes a name without compression, "#..." writes 256 bytes for each
    /// character after the '#' (to move the names past the offsets a pointer can reach), and any other line writes a
    /// compressible name. The writer must produce the same bytes and throw the same exception at the same step as the
    /// dictionary of suffixes it used before (<see cref="DnsNameCompressionOracle"/>).
    /// </summary>
    [FuzzTarget("dns-server-name-compression", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(DnsSeeds.GetNameCompressionSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.NameTokens), MemberType = typeof(DnsSeeds))]
    public static void NameCompression(ReadOnlySpan<byte> data)
    {
        const int MaxPaddingLength = 0x8000;

        var oracle = new DnsNameCompressionOracle();
        var writer = new DnsWireWriter();
        try
        {
            var step = 0;
            var paddingLength = 0;
            while (!data.IsEmpty)
            {
                var line = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
                if (line.StartsWith('#', StringComparison.Ordinal))
                {
                    var length = Math.Min((line.Length - 1) * 256, MaxPaddingLength - paddingLength);
                    paddingLength += length;
                    var padding = new byte[length];
                    padding.AsSpan().Fill(0xC0);
                    oracle.WriteBytes(padding);
                    writer.WriteBytes(padding);
                    continue;
                }

                var compress = !line.StartsWith('=', StringComparison.Ordinal);
                var name = compress ? line : line[1..];

                // The writer finds a suffix through its hash, so a wrong comparison only shows on a hash collision: compare
                // every suffix of the name with every suffix written so far, as the dictionary does
                foreach (var suffix in DnsNameCompressionOracle.GetSuffixes(name))
                {
                    foreach (var (key, offset) in oracle.NameOffsets)
                    {
                        // Not Equal, which formats its message on every call: a long name has thousands of suffixes
                        var expected = suffix.Span.Equals(key, StringComparison.OrdinalIgnoreCase);
                        FuzzAssert.True(expected == writer.NameEquals(offset, key.EndsWith('.', StringComparison.Ordinal), suffix.Span), $"Comparing {FuzzAssert.Format(suffix.ToString())} with the suffix {FuzzAssert.Format(key)} written at {offset} must return {expected}");
                    }
                }

                var start = writer.Position;
                string? expectedError = null;
                try
                {
                    oracle.WriteDomainName(name, compress);
                }
                catch (DnsProtocolException ex)
                {
                    expectedError = ex.Message;
                }

                string? actualError = null;
                try
                {
                    if (compress)
                    {
                        writer.WriteCompressibleDomainName(name);
                    }
                    else
                    {
                        writer.WriteDomainName(name);
                    }
                }
                catch (DnsProtocolException ex)
                {
                    actualError = ex.Message;
                }

                FuzzAssert.Equal(expectedError, actualError, $"Step {step} ({FuzzAssert.Format(name)}) must throw the same exception as the dictionary of suffixes");

                // The encoder never writes after an exception
                if (expectedError is not null)
                    return;

                // Compare the bytes of each step as it completes: a later step may throw and end the input
                FuzzAssert.Equal(oracle.Position, writer.Position, $"Step {step} ({FuzzAssert.Format(name)}) must write as many bytes as the dictionary of suffixes");
                FuzzAssert.True(oracle.WrittenSpan[start..].SequenceEqual(writer.WrittenSpan[start..]), $"Step {step} ({FuzzAssert.Format(name)}) must write the same bytes as the dictionary of suffixes");
                step++;
            }

            FuzzAssert.True(oracle.WrittenSpan.SequenceEqual(writer.WrittenSpan), "The names must be written as with the dictionary of suffixes");
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>
    /// The first two bytes select the transport, the handler, the size limits and how malformed messages are answered;
    /// the rest is a message, given to the request processor that every transport uses. It never throws for a handler
    /// that only answers the questions; it answers a malformed message, or one with several questions, with FORMERR, ignores a response, answers an
    /// EDNS version other than 0 with BADVERS, and its responses fit the size the transport and the client allow, echo
    /// the ID, the opcode, the RD, CD and DO bits and the questions, and decode with the client.
    /// </summary>
    [FuzzTarget("dns-server-request")]
    [FuzzSeedSource(nameof(DnsSeeds.GetRequestSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.WireTokens), MemberType = typeof(DnsSeeds))]
    public static void Request(byte protocolIndex, byte flags, ReadOnlySpan<byte> data)
    {
        var protocol = FuzzReader.Pick(Protocols, protocolIndex);
        var handlerKind = (RequestHandlerKind)(flags & 0x03);
        var replyWithFormatError = (flags & 0x04) is 0;
        var options = new DnsServerOptions { MaxUdpResponseSize = ResponseSizes[(flags >> 3) & 0x03] };
        var transportMaxSize = protocol is DnsServerProtocol.Udp ? options.MaxUdpResponseSize : DnsMessageEncoder.MaxMessageSize;

        DnsMessage? query;
        var hasSeveralQuestions = data.Length >= DnsMessageEncoder.HeaderSize && BinaryPrimitives.ReadUInt16BigEndian(data[4..]) > 1;
        try
        {
            // The processor rejects a message with several questions without decoding them, and one whose names are too long in total
            query = hasSeveralQuestions ? null : DnsMessageEncoder.DecodeQuery(data, DnsMessageEncoder.MaxTotalNameLengthOfQuery);
            FuzzAssert.True(query is null || GetTotalNameLength(query) <= DnsMessageEncoder.MaxTotalNameLengthOfQuery, "The names of the query are longer than the limit");
        }
        catch (DnsProtocolException)
        {
            query = null;
        }

        var holder = new DnsRequestDelegateHolder();
        if (handlerKind is not RequestHandlerKind.Default)
        {
            holder.SetHandler((context, _) => ValueTask.FromResult(CreateResponse(context, handlerKind)));
        }

        var processor = new DnsRequestProcessor(holder, options, NullLogger<DnsRequestProcessor>.Instance);
        byte[]? response;
        try
        {
            response = processor.ProcessAsync(data.ToArray(), protocol, RemoteEndPoint, transportMaxSize, CancellationToken.None, replyWithFormatError).AsTask().GetAwaiter().GetResult();
        }
        catch (DnsProtocolException ex)
        {
            // Only the echo handler can return records the encoder rejects; the other handlers only answer the questions
            FuzzAssert.True(query is not null && !IsRepresentable(query, includeRecords: handlerKind is RequestHandlerKind.Echo), $"The request processor threw: {ex.Message}");
            return;
        }

        var hasHeader = data.Length >= 12;
        var queryFlags = hasHeader ? BinaryPrimitives.ReadUInt16BigEndian(data[2..]) : 0;
        var isResponse = (queryFlags & 0x8000) is not 0;
        if (query is null ? !hasHeader || isResponse || (!replyWithFormatError && !hasSeveralQuestions) : query.IsResponse)
        {
            FuzzAssert.True(response is null, "A response, or a malformed message that cannot get FORMERR, must be dropped");
            return;
        }

        FuzzAssert.True(response is not null, "A query must get a response");

        var maxSize = protocol is DnsServerProtocol.Udp ? Math.Clamp(query?.EdnsOptions?.UdpPayloadSize ?? 512, 512, options.MaxUdpResponseSize) : transportMaxSize;
        FuzzAssert.True(response.Length <= maxSize, $"The response is {response.Length} bytes, more than the {maxSize} bytes allowed");

        ClientResponse.DnsResponseMessage decoded;
        try
        {
            decoded = ClientProtocol.DnsMessageEncoder.DecodeResponse(response);
        }
        catch (DnsClient.DnsProtocolException ex)
        {
            throw new FuzzAssertionException("The client cannot decode a response of the server", ex);
        }

        var header = decoded.Header;
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt16BigEndian(data), header.Id, "The response must echo the query ID");
        FuzzAssert.True(header.IsResponse, "The response must have the QR bit");
        FuzzAssert.Equal((queryFlags >> 11) & 0x0F, (int)header.OpCode, "The response must echo the opcode");
        FuzzAssert.Equal((queryFlags & 0x0100) is not 0, header.RecursionDesired, "The response must echo the RD bit");
        FuzzAssert.Equal((queryFlags & 0x0010) is not 0, header.CheckingDisabled, "The response must echo the CD bit");

        if (query is null)
        {
            FuzzAssert.Equal(DnsResponseCode.FormError, (DnsResponseCode)header.ResponseCode, "A malformed query must get FORMERR");
            FuzzAssert.True(decoded.Questions.Count is 0 && decoded.Answers.Count is 0 && decoded.Authorities.Count is 0 && decoded.AdditionalRecords.Count is 0, "A FORMERR response must be empty");
            return;
        }

        var optRecord = decoded.AdditionalRecords.OfType<ClientRecords.DnsOptRecord>().SingleOrDefault();
        FuzzAssert.Equal(query.EdnsOptions?.DnssecOk ?? false, optRecord?.DnssecOk ?? false, "The response must echo the DO bit");

        var expectedResponseCode = query.EdnsOptions is { Version: > 0 }
            ? DnsResponseCode.BadVersion
            : handlerKind switch
            {
                RequestHandlerKind.Default => DnsResponseCode.ServerFailure,
                RequestHandlerKind.Echo => query.ResponseCode,
                _ => DnsResponseCode.NoError,
            };

        FuzzAssert.Equal(expectedResponseCode, (DnsResponseCode)header.ResponseCode, "Unexpected response code");
        if (header.IsTruncated && decoded.Questions.Count is 0)
            return;

        // The names are compared as the client reads them, label bytes ignoring ASCII case
        var queryQuestionNames = ReadQuestionNames(data, query.Questions.Count);
        FuzzAssert.Equal(query.Questions.Count, decoded.Questions.Count, "The response must echo the questions");
        for (var i = 0; i < query.Questions.Count; i++)
        {
            var question = decoded.Questions[i];
            FuzzAssert.True(
                ClientProtocol.DnsNameComparer.Equals(queryQuestionNames[i], question.Name) &&
                (ushort)question.Type == (ushort)query.Questions[i].Type && (ushort)question.QueryClass == (ushort)query.Questions[i].QueryClass,
                $"The response must echo question {i}: {FuzzAssert.Format(queryQuestionNames[i])}, but it is {FuzzAssert.Format(question.Name)}");
        }

        if (header.IsTruncated)
        {
            // A referral whose glue records do not fit keeps its authority records
            var isEmpty = decoded.Authorities.Count is 0 && decoded.AdditionalRecords.All(record => record is ClientRecords.DnsOptRecord);
            var isReferral = handlerKind is RequestHandlerKind.Echo && decoded.Authorities.Count == query.Authorities.Count(IsEchoed);
            FuzzAssert.True(decoded.Answers.Count is 0 && (isEmpty || isReferral), "A truncated response must not keep a partial section");
        }
        else if (handlerKind is RequestHandlerKind.Echo && query.EdnsOptions is not { Version: > 0 })
        {
            FuzzAssert.True(decoded.Answers.Count == query.Answers.Count(IsEchoed) && decoded.Authorities.Count == query.Authorities.Count(IsEchoed), "A response that is not truncated must hold all its answers and authority records");
        }
        else if (handlerKind is RequestHandlerKind.Answer && query.EdnsOptions is not { Version: > 0 })
        {
            FuzzAssert.Equal(query.Questions.Count * 2, decoded.Answers.Count, "The response must hold the answers of the handler");
        }
    }

    private static void CheckNameLimit(DnsMessage message, ReadOnlySpan<byte> data)
    {
        var length = GetTotalNameLength(message);
        if (length is 0)
            return;

        try
        {
            _ = DnsMessageEncoder.DecodeQuery(data, length - 1);
        }
        catch (DnsProtocolException)
        {
            return;
        }

        throw new FuzzAssertionException($"The names of the message have {length} characters or more, but the decoder accepts them with a lower limit");
    }

    /// <summary>Returns the number of characters of the names of the questions and of the owners of the records, which are a part of the names the limit counts.</summary>
    private static int GetTotalNameLength(DnsMessage message)
    {
        return message.Questions.Sum(question => question.Name.Length)
            + message.Answers.Concat(message.Authorities).Concat(message.AdditionalRecords).Sum(record => record.Name.Length);
    }

    /// <summary>
    /// The first byte is the size of the segments the server reads and the second one has the state of the client; the rest is
    /// what a TCP client sends before it closes its side of the connection: messages, each prefixed with its length. When the
    /// client reads the responses, each complete query gets the response of the request processor, in any order. When it is
    /// gone, the queries that did not start are dropped.
    /// </summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "DefaultConnectionContext.Abort cancels its token source from the thread pool, which fails once the connection is disposed")]
    [FuzzTarget("dns-server-tcp")]
    [FuzzSeedSource(nameof(DnsSeeds.GetTcpSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.WireTokens), MemberType = typeof(DnsSeeds))]
    public static void Tcp(byte segmentSize, byte flags, ReadOnlySpan<byte> data)
    {
        const int MaxConcurrentQueries = 3;
        var isGone = (flags & 1) is not 0;
        var isAsynchronous = (flags & 2) is not 0;
        var handlerCount = 0;
        var holder = new DnsRequestDelegateHolder();
        holder.SetHandler(async (context, _) =>
        {
            Interlocked.Increment(ref handlerCount);
            if (isAsynchronous)
            {
                await Task.Yield();
            }

            return context.CreateResponse();
        });
        var options = new DnsServerOptions { MaxConcurrentQueriesPerConnection = MaxConcurrentQueries };
        var processor = new DnsRequestProcessor(holder, options, NullLogger<DnsRequestProcessor>.Instance);

        var expectedResponses = new List<string>();
        var remaining = data;
        while (remaining.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(remaining) is var length && length <= remaining.Length - 2)
        {
            var response = processor.ProcessAsync(remaining.Slice(2, length).ToArray(), DnsServerProtocol.Tcp, RemoteEndPoint, DnsMessageEncoder.MaxMessageSize, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            if (response is not null)
            {
                expectedResponses.Add(Convert.ToHexString(response));
            }

            remaining = remaining[(2 + length)..];
        }

        handlerCount = 0;
        var input = new MemoryStream(data.ToArray());
        var output = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        if (isGone)
        {
            output.Reader.Complete();
        }

        // Kestrel cancels ConnectionClosed when it reads the end of the stream of the client
        var connection = new DefaultConnectionContext
        {
            Transport = new DuplexPipe(PipeReader.Create(input, new StreamPipeReaderOptions(bufferSize: segmentSize + 1, minimumReadSize: 1)), output.Writer),
            RemoteEndPoint = RemoteEndPoint,
            ConnectionClosed = new CancellationToken(canceled: true),
        };
        var handler = new DnsTcpConnectionHandler(processor, options, NullLogger<DnsTcpConnectionHandler>.Instance);
        handler.OnConnectedAsync(connection).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        if (isGone)
        {
            FuzzAssert.True(handlerCount <= (isAsynchronous ? expectedResponses.Count : 1), $"{handlerCount} queries ran, but the first response shows that the client is gone");
            return;
        }

        output.Writer.Complete();
        var responses = new List<string>();
        var result = output.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
        var written = result.Buffer.ToArray().AsSpan();
        while (!written.IsEmpty)
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(written);
            responses.Add(Convert.ToHexString(written.Slice(2, length)));
            written = written[(2 + length)..];
        }

        expectedResponses.Sort(StringComparer.Ordinal);
        responses.Sort(StringComparer.Ordinal);
        FuzzAssert.Equal(string.Join('\n', expectedResponses), string.Join('\n', responses), "Each complete query must get its response");
    }

    private sealed record DuplexPipe(PipeReader Input, PipeWriter Output) : IDuplexPipe;

    /// <summary>
    /// The first byte selects the request (bits 0-2: a POST with a DNS content type, another content type or none, a GET
    /// with the rest encoded in base64url, with the rest as the <c>dns</c> parameter, without the parameter, or with an empty one), whether a
    /// POST sends its Content-Length (bit 3), and the handler (bits 4-5); the rest is the message. The endpoints of
    /// <see cref="DnsEndpointRouteBuilderExtensions.MapDnsOverHttps"/> never throw, answer 200 with exactly the response
    /// the request processor gives for the decoded bytes, 400 when it gives none or the parameter is missing or is not
    /// base64url, 413 for a parameter longer than a message can be, and 415 for a POST without the DNS content type.
    /// </summary>
    [FuzzTarget("dns-server-doh")]
    [FuzzSeedSource(nameof(DnsSeeds.GetDnsOverHttpsSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.WireTokens), MemberType = typeof(DnsSeeds))]
    public static void DnsOverHttps(byte flags, ReadOnlySpan<byte> data)
    {
        var mode = (DohMode)(flags & 0x07);
        var server = FuzzReader.Pick(DohServer.All, (byte)(flags >> 4));

        var context = new DefaultHttpContext { RequestServices = server.Services };
        context.Response.Body = new MemoryStream();
        byte[]? queryBytes = null;
        int? expectedStatusCode = null;
        RequestDelegate endpoint;
        if (mode <= DohMode.PostWithoutContentType)
        {
            endpoint = server.Post;
            context.Request.Method = HttpMethods.Post;
            context.Request.ContentType = mode switch
            {
                DohMode.Post => "application/dns-message",
                DohMode.PostWithParameters => "Application/DNS-Message; charset=utf-8",
                DohMode.PostWithOtherContentType => "application/json",
                _ => null,
            };
            context.Request.Body = new MemoryStream(data.ToArray());
            if ((flags & 0x08) is not 0)
            {
                context.Request.ContentLength = data.Length;
            }

            if (mode is DohMode.PostWithOtherContentType or DohMode.PostWithoutContentType)
            {
                expectedStatusCode = StatusCodes.Status415UnsupportedMediaType;
            }
            else if (data.Length > DnsMessageEncoder.MaxMessageSize && context.Request.ContentLength is not null)
            {
                expectedStatusCode = StatusCodes.Status413PayloadTooLarge;
            }
            else
            {
                queryBytes = data.ToArray();
            }
        }
        else
        {
            endpoint = server.Get;
            context.Request.Method = HttpMethods.Get;
            string? parameter = mode switch
            {
                DohMode.GetBase64Url => Base64Url.EncodeToString(data),
                DohMode.GetParameter => FuzzText.Decode(data),
                DohMode.GetEmptyParameter => "",
                _ => null,
            };

            if (parameter is not null)
            {
                context.Request.Query = new QueryCollection(new Dictionary<string, StringValues>(StringComparer.Ordinal) { ["dns"] = parameter });
            }

            if (parameter is null)
            {
                expectedStatusCode = StatusCodes.Status400BadRequest;
            }
            else if (parameter.Length > MaxEncodedQueryLength)
            {
                expectedStatusCode = StatusCodes.Status413PayloadTooLarge;
            }
            else
            {
                try
                {
                    queryBytes = Base64Url.DecodeFromChars(parameter);
                    FuzzAssert.True(mode is not DohMode.GetBase64Url || queryBytes.AsSpan().SequenceEqual(data), "Base64url decoding must give the encoded bytes back");
                }
                catch (FormatException)
                {
                    FuzzAssert.True(mode is not DohMode.GetBase64Url, "A base64url-encoded message must decode");
                    expectedStatusCode = StatusCodes.Status400BadRequest;
                }
            }
        }

        try
        {
            endpoint(context).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not FuzzAssertionException)
        {
            throw new FuzzAssertionException($"The DNS over HTTPS endpoint threw ({mode})", ex);
        }

        var body = ((MemoryStream)context.Response.Body).ToArray();
        byte[]? expectedResponse = null;
        if (queryBytes is not null)
        {
            expectedResponse = server.Processor.ProcessAsync(queryBytes, DnsServerProtocol.Https, new IPEndPoint(IPAddress.Loopback, 0), DnsMessageEncoder.MaxMessageSize, CancellationToken.None, replyWithFormatError: false).AsTask().GetAwaiter().GetResult();
            expectedStatusCode = expectedResponse is null ? StatusCodes.Status400BadRequest : StatusCodes.Status200OK;
        }

        FuzzAssert.Equal(expectedStatusCode, context.Response.StatusCode, $"Unexpected status code ({mode})");
        if (expectedResponse is null)
            return;

        FuzzAssert.Equal("application/dns-message", context.Response.ContentType, "A DNS response must have the DNS content type");
        FuzzAssert.True(body.AsSpan().SequenceEqual(expectedResponse), "The endpoint must answer the response of the request processor for the decoded bytes");
        var cacheControl = context.Response.Headers.CacheControl.ToString();
        FuzzAssert.True(cacheControl is "no-store" || (cacheControl.StartsWith("max-age=", StringComparison.Ordinal) && uint.TryParse(cacheControl.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var maxAge) && maxAge > 0), $"Unexpected Cache-Control {FuzzAssert.Format(cacheControl)}");
    }

    private static ClientResponse.DnsResponseMessage? TryDecodeWithClient(ReadOnlySpan<byte> data)
    {
        try
        {
            return ClientProtocol.DnsMessageEncoder.DecodeResponse(data, preserveRawRecordData: true);
        }
        catch (DnsClient.DnsProtocolException)
        {
            return null;
        }
    }

    /// <summary>Reads the question names of a message the server decoded, in presentation format (client).</summary>
    private static string[] ReadQuestionNames(ReadOnlySpan<byte> data, int count)
    {
        var reader = new ClientProtocol.DnsWireReader(data);
        reader.Skip(12);
        var names = new string[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = reader.ReadDomainName();
            reader.Skip(4);
        }

        return names;
    }

    /// <summary>Gets whether the server can encode a decoded message: the names split into valid labels.</summary>
    public static bool IsRepresentable(DnsMessage message, bool includeRecords)
    {
        var isRepresentable = message.Questions.All(question => IsRepresentableName(question.Name));
        if (!includeRecords)
            return isRepresentable;

        foreach (var record in message.Answers.Concat(message.Authorities).Concat(message.AdditionalRecords))
        {
            isRepresentable &= IsRepresentableName(record.Name);
            _ = DnsRecordFormatter.Format(record.Data, name =>
            {
                isRepresentable &= IsRepresentableName(name);
                return name;
            }, sortTypeBitMaps: false);
        }

        return isRepresentable;
    }

    /// <summary>The encoder drops one trailing dot, then splits the name on the dots: a decoded label holding a dot can leave an empty label.</summary>
    private static bool IsRepresentableName(string name)
    {
        var span = name.AsSpan();
        if (span.EndsWith('.'))
        {
            span = span[..^1];
        }

        if (span.IsEmpty)
            return true;

        foreach (var range in span.Split('.'))
        {
            if (range.Start.Equals(range.End))
                return false;
        }

        return true;
    }

    private static void CheckDecodedMessage(DnsMessage message, ReadOnlySpan<byte> data)
    {
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt16BigEndian(data), message.Id, "Wrong message ID");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt16BigEndian(data[4..]), message.Questions.Count, "Wrong number of questions");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt16BigEndian(data[6..]), message.Answers.Count, "Wrong number of answers");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt16BigEndian(data[8..]), message.Authorities.Count, "Wrong number of authority records");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt16BigEndian(data[10..]), message.AdditionalRecords.Count + (message.EdnsOptions is null ? 0 : 1), "Wrong number of additional records");
        FuzzAssert.True((int)message.ResponseCode <= 0xFFF, "A response code has 12 bits");
        FuzzAssert.True(message.EdnsOptions is not null || (int)message.ResponseCode <= 0x0F, "Only the OPT record carries the extended response code bits");
        FuzzAssert.False(message.AdditionalRecords.Any(record => record.Type is DnsQueryType.OPT) && message.EdnsOptions is null, "An OPT record must give the EDNS options");

        foreach (var question in message.Questions)
        {
            CheckName(question.Name);
        }

        foreach (var record in message.Answers.Concat(message.Authorities).Concat(message.AdditionalRecords))
        {
            CheckName(record.Name);
            FuzzAssert.True(record.Data is not null, "A decoded record must have data");
            _ = DnsRecordFormatter.Format(record.Data, name =>
            {
                CheckName(name);
                return name;
            }, sortTypeBitMaps: false);
        }
    }

    /// <summary>
    /// Decodes the message again with its additional records counted as authority records, which are all materialized,
    /// then extracts the OPT record from the result.
    /// </summary>
    private static void CheckAdditionalSection(DnsMessage? message, string? error, ReadOnlySpan<byte> data)
    {
        const int HeaderLength = 12;
        if (data.Length < HeaderLength)
            return;

        // A name can point into the header, whose record counts are about to change: it would not be the same name
        for (var i = HeaderLength; i < data.Length - 1; i++)
        {
            if (data[i] is 0xC0 && data[i + 1] < HeaderLength)
                return;
        }

        var authorityCount = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
        var recordCount = authorityCount + BinaryPrimitives.ReadUInt16BigEndian(data[10..]);
        if (recordCount > ushort.MaxValue)
            return;

        var copy = data.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(8), (ushort)recordCount);
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(10), 0);

        DnsMessage expected;
        try
        {
            expected = DnsMessageEncoder.DecodeQuery(copy);
        }
        catch (DnsProtocolException ex)
        {
            // The second OPT record can come before the malformed record
            FuzzAssert.True(error == ex.Message || error is SeveralOptRecordsError, $"The additional section must throw the same exception as the authority section ({ex.Message}): {error}");
            return;
        }

        if (expected.Authorities.Skip(authorityCount).Count(record => record.Type is DnsQueryType.OPT) > 1)
        {
            FuzzAssert.Equal(SeveralOptRecordsError, error, "Several OPT records must be rejected");
            return;
        }

        FuzzAssert.True(message is not null, $"The additional section must decode as the authority section does: {error}");

        var additionalRecords = expected.Authorities.Skip(authorityCount).ToList();
        while (expected.Authorities.Count > authorityCount)
        {
            expected.Authorities.RemoveAt(expected.Authorities.Count - 1);
        }

        var optIndex = additionalRecords.FindIndex(record => record.Type is DnsQueryType.OPT);
        if (optIndex >= 0)
        {
            var opt = additionalRecords[optIndex];
            additionalRecords.RemoveAt(optIndex);
            expected.EdnsOptions = new DnsEdnsOptions
            {
                UdpPayloadSize = (ushort)opt.Class,
                ExtendedRCode = (byte)(opt.TimeToLive >> 24),
                Version = (byte)(opt.TimeToLive >> 16),
                DnssecOk = (opt.TimeToLive & 0x8000) is not 0,
            };
            expected.ResponseCode = (DnsResponseCode)(((opt.TimeToLive >> 24) << 4) | (uint)expected.ResponseCode);
        }

        foreach (var record in additionalRecords)
        {
            expected.AdditionalRecords.Add(record);
        }

        FuzzAssert.Equal(DnsMessageText.Format(expected, normalizeNames: false), DnsMessageText.Format(message, normalizeNames: false), "The additional section must give the records of the authority section, without the OPT record");
    }

    private static void CheckName(string name)
    {
        FuzzAssert.True(name.Length <= DnsMessageText.MaxNameTextLength, $"The name {FuzzAssert.Format(name)} is longer than a domain name can be");
        FuzzAssert.True(Ascii.IsValid(name), $"The name {FuzzAssert.Format(name)} must be ASCII");
    }

    private static DnsMessage CreateResponse(DnsRequestContext context, RequestHandlerKind handlerKind)
    {
        var response = context.CreateResponse();
        switch (handlerKind)
        {
            case RequestHandlerKind.Answer:
                foreach (var question in context.Query.Questions)
                {
                    response.Answers.Add(new DnsResourceRecord { Name = question.Name, Type = DnsQueryType.A, TimeToLive = 300, Data = new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") } });
                    response.Answers.Add(new DnsResourceRecord { Name = question.Name, Type = DnsQueryType.TXT, TimeToLive = 300, Data = new DnsTxtRecordData { Text = ["v=spf1 -all"] } });
                }

                break;

            case RequestHandlerKind.Echo:
                // The records the server parsed, which it encodes from their fields: it copies the data of the other
                // types as is, which the client may reject (a CDS shorter than a DS). The OPT records are left out: the
                // client reads the extended response code from the first one.
                response.ResponseCode = context.Query.ResponseCode;
                response.IsAuthoritative = context.Query.IsAuthoritative;
                foreach (var record in context.Query.Answers.Where(IsEchoed))
                {
                    response.Answers.Add(record);
                }

                foreach (var record in context.Query.Authorities.Where(IsEchoed))
                {
                    response.Authorities.Add(record);
                }

                foreach (var record in context.Query.AdditionalRecords.Where(IsEchoed))
                {
                    response.AdditionalRecords.Add(record);
                }

                break;

            case RequestHandlerKind.Large:
                // More than the largest UDP response, so that the server has to truncate it
                var text = new string('x', 250);
                foreach (var question in context.Query.Questions)
                {
                    for (var i = 0; i < 20; i++)
                    {
                        response.Answers.Add(new DnsResourceRecord { Name = question.Name, Type = DnsQueryType.TXT, TimeToLive = 300, Data = new DnsTxtRecordData { Text = [text, text] } });
                    }
                }

                response.AdditionalRecords.Add(new DnsResourceRecord { Name = "ns.example.com", Type = DnsQueryType.AAAA, TimeToLive = 300, Data = new DnsAaaaRecordData { Address = IPAddress.IPv6Loopback } });
                break;
        }

        return response;
    }

    private static bool IsEchoed(DnsResourceRecord record) => record.Data is not DnsUnknownRecordData and not DnsOptRecordData;

    private enum DohMode
    {
        Post,
        PostWithParameters,
        PostWithOtherContentType,
        PostWithoutContentType,
        GetBase64Url,
        GetParameter,
        GetWithoutParameter,
        GetEmptyParameter,
    }

    /// <summary>The endpoints <see cref="DnsEndpointRouteBuilderExtensions.MapDnsOverHttps"/> maps, called without a web server.</summary>
    private sealed class DohServer
    {
        public static DohServer[] All { get; } = [new(RequestHandlerKind.Default), new(RequestHandlerKind.Answer), new(RequestHandlerKind.Large)];

        private DohServer(RequestHandlerKind handlerKind)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(new DnsServerOptions());
            services.AddSingleton<DnsRequestDelegateHolder>();
            services.AddSingleton<DnsRequestProcessor>();
            Services = services.BuildServiceProvider();
            if (handlerKind is not RequestHandlerKind.Default)
            {
                Services.GetRequiredService<DnsRequestDelegateHolder>().SetHandler((context, _) => ValueTask.FromResult(CreateResponse(context, handlerKind)));
            }

            Processor = Services.GetRequiredService<DnsRequestProcessor>();

            var endpoints = new EndpointRouteBuilder(Services);
            endpoints.MapDnsOverHttps();
            var routeEndpoints = endpoints.DataSources.SelectMany(source => source.Endpoints).ToArray();
            Post = GetRequestDelegate(routeEndpoints, HttpMethods.Post);
            Get = GetRequestDelegate(routeEndpoints, HttpMethods.Get);
        }

        public IServiceProvider Services { get; }

        public DnsRequestProcessor Processor { get; }

        public RequestDelegate Post { get; }

        public RequestDelegate Get { get; }

        private static RequestDelegate GetRequestDelegate(Endpoint[] endpoints, string method)
        {
            return endpoints.Single(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method, StringComparer.Ordinal) is true).RequestDelegate!;
        }
    }

    private sealed class EndpointRouteBuilder(IServiceProvider serviceProvider) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider { get; } = serviceProvider;

        public ICollection<EndpointDataSource> DataSources { get; } = [];

        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(ServiceProvider);
    }

    private enum RequestHandlerKind
    {
        /// <summary>No handler registered: SERVFAIL.</summary>
        Default,

        /// <summary>An A and a TXT record for each question.</summary>
        Answer,

        /// <summary>The records and the response code of the query.</summary>
        Echo,

        /// <summary>A response that does not fit in a UDP datagram.</summary>
        Large,
    }
}
