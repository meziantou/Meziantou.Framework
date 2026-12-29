using System.Buffers.Binary;
using System.Net;
using Meziantou.Framework.DnsClient;
using Meziantou.Framework.DnsClient.Internal;
using Meziantou.Framework.DnsClient.Protocol;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;
using Meziantou.Framework.DnsClient.Transport;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Cryptography;
using DnsResponseCode = Meziantou.Framework.DnsClient.Response.DnsResponseCode;

namespace Meziantou.Framework.DnsFuzz;

/// <summary>
/// Targets of Meziantou.Framework.DnsClient, which decodes the responses it receives from the network (or from an
/// attacker spoofing them): decoding only throws <see cref="DnsProtocolException"/>, the names it returns encode back
/// to the same wire names, and DNSSEC validation of a forged chain never reports Secure or Insecure.
/// </summary>
internal static class DnsClientFuzzTargets
{
    private const int MaxDnssecResponses = 64;
    private const int MaxTransferMessages = 16;

    // The time the TSIG messages of the harness are signed and verified at
    private const ulong TsigTime = 1_700_000_000;

    private static readonly DnsTsigAlgorithm[] TsigAlgorithms = Enum.GetValues<DnsTsigAlgorithm>();
    private static readonly byte[] TsigSecret = [.. Enumerable.Range(0, 32).Select(value => (byte)value)];
    private static readonly byte[] TsigRequestMac = [.. Enumerable.Range(0x40, 32).Select(value => (byte)value)];

    private static readonly uint[] Ages = [0, 1, 60, 3600, uint.MaxValue];

    /// <summary>
    /// The first byte selects the decoding options (raw record data, age of a cached response), the rest is a message.
    /// The options do not change whether a message decodes, nor anything but the TTLs (reduced by the age) and the raw
    /// data. The counts match the header, the response code takes its extended bits from the first OPT record, and every
    /// name is a valid presentation-format name that encodes back to a wire name that decodes to the same text. The
    /// canonical order of these names (<c>DnsNameComparer</c>) is a total order that agrees with its equality. Reusing the
    /// names reached by a compression pointer (<c>DnsNameCache</c>) changes neither the message nor the error. The octets of
    /// the text records are the ones of their RDATA, and their strings are these octets decoded as UTF-8. The records that end
    /// with a name have the end of this name.
    /// </summary>
    [FuzzTarget("dns-client-response")]
    [FuzzSeedSource(nameof(DnsSeeds.GetResponseSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.WireTokens), MemberType = typeof(DnsSeeds))]
    public static void Response(byte options, ReadOnlySpan<byte> data)
    {
        var preserveRawRecordData = (options & 1) is not 0;
        var age = FuzzReader.Pick(Ages, (byte)(options >> 1));

        CheckNameCache(data);

        DnsResponseMessage plain;
        try
        {
            plain = DnsMessageEncoder.DecodeResponse(data);
        }
        catch (DnsProtocolException)
        {
            return;
        }

        DnsResponseMessage response;
        try
        {
            response = DnsMessageEncoder.DecodeResponse(data, preserveRawRecordData, age);
        }
        catch (DnsProtocolException ex)
        {
            throw new FuzzAssertionException("Whether a message decodes must not depend on the decoding options", ex);
        }

        var header = response.Header;
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt16BigEndian(data), header.Id, "Wrong message ID");
        FuzzAssert.Equal(header.QuestionCount, response.Questions.Count, "Wrong number of questions");
        FuzzAssert.Equal(header.AnswerCount, response.Answers.Count, "Wrong number of answers");
        FuzzAssert.Equal(header.AuthorityCount, response.Authorities.Count, "Wrong number of authority records");
        FuzzAssert.Equal(header.AdditionalCount, response.AdditionalRecords.Count, "Wrong number of additional records");

        var opt = response.AdditionalRecords.OfType<DnsOptRecord>().FirstOrDefault();
        var expectedResponseCode = opt is { ExtendedRCode: not 0 } ? (opt.ExtendedRCode << 4) | (data[3] & 0x0F) : data[3] & 0x0F;
        FuzzAssert.Equal(expectedResponseCode, (int)header.ResponseCode, "Wrong response code");

        var records = response.Answers.Concat(response.Authorities).Concat(response.AdditionalRecords).ToArray();
        var plainRecords = plain.Answers.Concat(plain.Authorities).Concat(plain.AdditionalRecords).ToArray();
        for (var i = 0; i < records.Length; i++)
        {
            var record = records[i];
            var expectedTimeToLive = record is DnsOptRecord ? plainRecords[i].TimeToLive : plainRecords[i].TimeToLive - Math.Min(plainRecords[i].TimeToLive, age);
            FuzzAssert.Equal(expectedTimeToLive, record.TimeToLive, "The TTL must be reduced by the age of the response, except for OPT");
            FuzzAssert.Equal(preserveRawRecordData ? record.DataLength : 0, record.RawData.Length, "The raw data must be the RDATA of the record");
            CheckTextOctets(record, preserveRawRecordData);
            CheckNameEnd(record, preserveRawRecordData);
        }

        if (age is 0)
        {
            FuzzAssert.Equal(DnsMessageText.Format(plain, normalizeNames: false, includeResponseCode: true, presentationNames: true, parseServerUnknownTypesAsUnknown: false), DnsMessageText.Format(response, normalizeNames: false, includeResponseCode: true, presentationNames: true, parseServerUnknownTypesAsUnknown: false), "Keeping the raw data must not change the decoded message");
        }

        var names = new List<string>();
        foreach (var question in response.Questions)
        {
            names.Add(question.Name);
        }

        foreach (var record in records)
        {
            names.Add(record.Name);
            _ = DnsRecordFormatter.Format(record, name =>
            {
                names.Add(name);
                return name;
            }, sortTypeBitMaps: false);
        }

        var wireNames = new List<byte[]>(names.Count);
        foreach (var name in names)
        {
            wireNames.Add(CheckName(name));
        }

        CheckComparer(names, wireNames);
    }

    /// <summary>Checks that the name at the end of a record ends with the root label or with a compression pointer.</summary>
    private static void CheckNameEnd(DnsRecord record, bool hasRawData)
    {
        if (!hasRawData || record is not (DnsCnameRecord or DnsNsRecord or DnsPtrRecord or DnsDnameRecord or DnsMxRecord or DnsSrvRecord or DnsNaptrRecord or DnsRpRecord))
            return;

        FuzzAssert.True(record.RawData is [.., 0] or [.., >= 0xC0, _], $"The data of a {record.RecordType} record must end with the end of a name");
    }

    /// <summary>Checks that the text records keep every octet of their RDATA, and that their strings are decoded from them.</summary>
    private static void CheckTextOctets(DnsRecord record, bool hasRawData)
    {
        static byte[] CharacterString(ReadOnlyMemory<byte> value) => [(byte)value.Length, .. value.Span];

        // The RDATA after the fixed-length fields
        (byte[] Data, int Offset, string Text, string ExpectedText)? actual = record switch
        {
            DnsTxtRecord txt => ([.. txt.TextBytes.SelectMany(CharacterString)], 0, string.Join('|', txt.Text), string.Join('|', txt.TextBytes.Select(Decode))),
            DnsCaaRecord caa => ([.. CharacterString(caa.TagBytes), .. caa.ValueBytes.Span], 1, caa.Tag + "|" + caa.Value, Decode(caa.TagBytes) + "|" + Decode(caa.ValueBytes)),
            DnsHinfoRecord hinfo => ([.. CharacterString(hinfo.CpuBytes), .. CharacterString(hinfo.OsBytes)], 0, hinfo.Cpu + "|" + hinfo.Os, Decode(hinfo.CpuBytes) + "|" + Decode(hinfo.OsBytes)),
            DnsNaptrRecord naptr => ([.. CharacterString(naptr.FlagsBytes), .. CharacterString(naptr.ServicesBytes), .. CharacterString(naptr.RegexpBytes)], 4, naptr.Flags + "|" + naptr.Services + "|" + naptr.Regexp, Decode(naptr.FlagsBytes) + "|" + Decode(naptr.ServicesBytes) + "|" + Decode(naptr.RegexpBytes)),
            DnsUriRecord uri => (uri.TargetBytes.ToArray(), 4, uri.Target, Decode(uri.TargetBytes)),
            _ => null,
        };

        if (actual is not { } value)
            return;

        FuzzAssert.Equal(value.ExpectedText, value.Text, "The strings of a record must be its octets decoded as UTF-8");
        if (hasRawData)
        {
            // The replacement name follows the strings of a NAPTR record
            FuzzAssert.True(record.RawData.AsSpan(value.Offset).StartsWith(value.Data), "The octets of a record must be the ones of its RDATA");
        }

        static string Decode(ReadOnlyMemory<byte> octets) => Encoding.UTF8.GetString(octets.Span);
    }

    /// <summary>
    /// The first 2 bytes are the length a server cuts the message that follows at (big-endian), without the care RFC 2181
    /// section 9 asks for. Once the header and the questions can be read, a truncated message decodes, and has the first
    /// records of the whole message, in each section.
    /// </summary>
    [FuzzTarget("dns-client-truncated-response")]
    [FuzzSeedSource(nameof(DnsSeeds.GetTruncatedResponseSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.WireTokens), MemberType = typeof(DnsSeeds))]
    public static void TruncatedResponse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5)
            return;

        var message = data[2..].ToArray();
        var cut = message.AsSpan(0, Math.Min(BinaryPrimitives.ReadUInt16BigEndian(data), message.Length));
        message[2] |= 0x02; // TC

        DnsResponseMessage questions;
        try
        {
            questions = DnsMessageEncoder.DecodeHeaderAndQuestions(cut);
        }
        catch (DnsProtocolException)
        {
            FuzzAssert.True(Decode(cut, allowIncompleteRecords: true) is null, "A message whose questions cannot be read must not decode");
            return;
        }

        var response = Decode(cut, allowIncompleteRecords: true) ?? throw new FuzzAssertionException("A truncated message whose questions can be read must decode");
        FuzzAssert.Equal(questions.Questions.Count, response.Questions.Count, "Wrong number of questions");
        if (Decode(message, allowIncompleteRecords: false) is { } whole)
        {
            CheckIsPrefix(whole.Answers, response.Answers, isNextSectionEmpty: response.Authorities.Count is 0 && response.AdditionalRecords.Count is 0);
            CheckIsPrefix(whole.Authorities, response.Authorities, isNextSectionEmpty: response.AdditionalRecords.Count is 0);
            CheckIsPrefix(whole.AdditionalRecords, response.AdditionalRecords, isNextSectionEmpty: true);
        }

        static DnsResponseMessage? Decode(ReadOnlySpan<byte> message, bool allowIncompleteRecords)
        {
            try
            {
                return DnsMessageEncoder.DecodeResponse(message, allowIncompleteRecords: allowIncompleteRecords);
            }
            catch (DnsProtocolException)
            {
                return null;
            }
        }

        static void CheckIsPrefix(IReadOnlyList<DnsRecord> expected, IReadOnlyList<DnsRecord> actual, bool isNextSectionEmpty)
        {
            FuzzAssert.True(actual.Count == expected.Count || (actual.Count < expected.Count && isNextSectionEmpty), "The records after a missing one must be missing");
            for (var i = 0; i < actual.Count; i++)
            {
                FuzzAssert.Equal(Format(expected[i]), Format(actual[i]), "A record before the cut must be the one of the whole message");
            }
        }

        static string Format(DnsRecord record) => record.Name + " " + DnsRecordFormatter.Format(record, static name => name, sortTypeBitMaps: false);
    }

    /// <summary>
    /// The first byte selects a TSIG algorithm, or no key, the second the length of the cookie, and the rest is the name of
    /// the question and of the key. A padded query is a multiple of 128 bytes long once it is signed, with less than 128
    /// bytes of padding, and only its OPT record differs from the query without padding.
    /// </summary>
    [FuzzTarget("dns-client-query-padding")]
    [FuzzSeedSource(nameof(DnsSeeds.GetPaddingSeeds), MemberType = typeof(DnsSeeds))]
    public static void QueryPadding(byte algorithmIndex, byte cookieLength, ReadOnlySpan<byte> data)
    {
        var name = Encoding.ASCII.GetString(data);
        DnsTsigKey? key = null;
        if (algorithmIndex % (TsigAlgorithms.Length + 1) is not 0 and var index)
        {
            try
            {
                key = new DnsTsigKey(name, TsigAlgorithms[index - 1], TsigSecret);
            }
            catch (ArgumentException)
            {
                return;
            }
        }

        var query = new DnsQueryMessage { Id = 0x1234, EdnsOptions = new DnsEdnsOptions() };
        query.Questions.Add(new DnsQuestion(name, DnsQueryType.A));
        var cookie = new byte[cookieLength % 41];
        byte[] plain;
        try
        {
            plain = DnsMessageEncoder.EncodeQuery(query, out _, cookie, incrementalTransferSerial: null);
        }
        catch (DnsProtocolException)
        {
            return;
        }

        var suffixLength = key is null ? 0 : DnsTsig.GetRecordLength(key);
        var padded = DnsMessageEncoder.EncodeQuery(query, out _, cookie, incrementalTransferSerial: null, suffixLength);
        var opt = (DnsOptRecord)DnsMessageEncoder.DecodeResponse(padded).AdditionalRecords[0];
        var padding = opt.Options[^1];
        FuzzAssert.Equal((ushort)12, padding.Code, "The padding must be the last option");
        FuzzAssert.True(padding.Data.Length < 128 && !padding.Data.AsSpan().ContainsAnyExcept((byte)0), "The padding must be less than 128 zeros");

        // Without the padding option, and with the RDLENGTH of the OPT record that follows, it is the same message
        byte[] withoutPadding = padded[..^(4 + padding.Data.Length)];
        var rdLengthOffset = withoutPadding.Length - (cookie.Length is 0 ? 0 : 4 + cookie.Length) - 2;
        plain.AsSpan(rdLengthOffset, 2).CopyTo(withoutPadding.AsSpan(rdLengthOffset));
        FuzzAssert.True(plain.AsSpan().SequenceEqual(withoutPadding), "The padding must not change the rest of the query");

        var sent = key is null ? padded : DnsTsig.Sign(padded, key, TsigTime, priorMac: [], unsignedMessages: [], timersOnly: false, DnsResponseCode.NoError, out _);
        FuzzAssert.Equal(0, sent.Length % 128, "A padded query must be a multiple of 128 bytes long");
    }

    /// <summary>
    /// The first byte selects the size of the reads, the rest is what a server sends for 4 queries that share a connection.
    /// Each query gets the first message with its identifier, unless a message that belongs to no query, or the end of the
    /// connection, comes before it: it then fails with an exception of the protocol or of the connection, and can be retried.
    /// </summary>
    [FuzzTarget("dns-client-shared-connection")]
    [FuzzSeedSource(nameof(DnsSeeds.GetSharedConnectionSeeds), MemberType = typeof(DnsSeeds))]
    public static void SharedConnection(byte readSize, ReadOnlySpan<byte> data)
    {
        const int QueryCount = 4;
        var expected = new byte[]?[QueryCount];
        var remaining = data;
        while (remaining.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(remaining) is >= 2 and var length && length <= remaining.Length - 2)
        {
            var message = remaining.Slice(2, length);
            remaining = remaining[(2 + length)..];
            var index = BinaryPrimitives.ReadUInt16BigEndian(message) - 0x0100;
            if (index is < 0 or >= QueryCount || expected[index] is not null)
                break;

            expected[index] = message.ToArray();
        }

        using var stream = new ScriptedServerStream(data.ToArray(), (readSize % 16) + 1, QueryCount * 4);
        using var connection = new DnsSharedStreamConnection(_ => Task.FromResult(new DnsStreamConnection(stream, owner: null)), Timeout.InfiniteTimeSpan);
        var exchanges = Enumerable.Range(0, QueryCount).Select(index => new DnsExchange([1, (byte)index], CancellationToken.None)).ToArray();
        foreach (var exchange in exchanges)
        {
            FuzzAssert.Equal(DnsSharedConnectionAddResult.Added, connection.TryAdd(exchange, QueryCount, out _), "A new connection must accept the queries");
        }

        FuzzAssert.Equal(DnsSharedConnectionAddResult.IdentifierUsed, connection.TryAdd(new DnsExchange([1, 0], CancellationToken.None), QueryCount + 1, out var waitingQueryCount), "Two queries with the same identifier must not share a connection");
        FuzzAssert.Equal(QueryCount, waitingQueryCount, "Every query waits for its response");
        FuzzAssert.Equal(DnsSharedConnectionAddResult.Busy, connection.TryAdd(new DnsExchange([1, QueryCount], CancellationToken.None), QueryCount, out _), "A connection with the maximum number of queries must not accept another one");

        connection.Start();
        var results = Task.WhenAll(exchanges.Select(connection.SendAsync)).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        for (var i = 0; i < QueryCount; i++)
        {
            var (response, error, canRetry) = results[i];
            if (expected[i] is { } expectedResponse)
            {
                FuzzAssert.True(response.AsSpan().SequenceEqual(expectedResponse), $"The query {i} must get its response");
            }
            else
            {
                FuzzAssert.True(response is null && error is DnsProtocolException or IOException, $"The query {i} must fail, but its error is {error?.GetType().Name ?? "missing"}");
                FuzzAssert.True(canRetry, $"The query {i} shared its connection, so it can be retried");
            }
        }
    }

    /// <summary>Checks that decoding a message gives the same message, or the same error, with and without the name cache.</summary>
    private static void CheckNameCache(ReadOnlySpan<byte> data)
    {
        // DecodeResponse rejects the messages without a whole header before it creates the reader
        if (data.Length < 12)
            return;

        var cache = default(DnsNameCache);
        var expected = Decode(new DnsWireReader(data));
        var actual = Decode(new DnsWireReader(data, ref cache));
        FuzzAssert.Equal(expected, actual, "Reusing the decoded names must not change the decoded message");

        static string Decode(DnsWireReader reader)
        {
            try
            {
                var response = DnsMessageEncoder.DecodeResponse(reader, preserveRawRecordData: false, ageInSeconds: 0);
                return DnsMessageText.Format(response, normalizeNames: false, includeResponseCode: true, presentationNames: true, parseServerUnknownTypesAsUnknown: false);
            }
            catch (DnsProtocolException ex)
            {
                return "Error: " + ex.Message;
            }
        }
    }

    /// <summary>
    /// The first 4 bytes are the current time (Unix seconds), then come messages, each prefixed with its length (2 bytes,
    /// big-endian): the response to validate, then the responses to the queries the validator sends for the chain of
    /// trust, in order. With the IANA root trust anchors, a forged chain cannot be signed by the root key, so validation
    /// must never report Secure or Insecure (an authenticated unsigned delegation), and it must not throw.
    /// </summary>
    [FuzzTarget("dns-client-dnssec")]
    [FuzzSeedSource(nameof(DnsSeeds.GetDnssecSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.WireTokens), MemberType = typeof(DnsSeeds))]
    public static void Dnssec(ReadOnlySpan<byte> data)
    {
        if (!TryReadDnssecInput(data, signRecords: false, out var now, out var messages))
            return;

        var result = Validate(messages, DnssecTrustAnchors.Root, now);
        FuzzAssert.True(result.Status is DnssecValidationStatus.Bogus or DnssecValidationStatus.Indeterminate, $"A chain the root key did not sign must not validate, but the status is {result.Status}");
    }

    /// <summary>
    /// The input of <see cref="Dnssec"/>, but the harness signs the messages with its own key, which the trust anchor
    /// names: every algorithm 13 DNSKEY gets its public key, every algorithm 13 DS its digest, and every algorithm 13 RRSIG
    /// a valid signature over the RRset it covers. So the fuzzer reaches what comes after the signatures: the chain of
    /// trust, the CNAME and DNAME chains, the wildcard expansions and the NSEC and NSEC3 denial proofs. Validation must not
    /// throw, must explain any status but Secure, and a Secure response is no longer Secure without its RRSIG records, or
    /// with an unsigned answer RRset that does not answer the question, or when its denial rests on NSEC and NSEC3 records
    /// signed as wildcard expansions, on the records of delegations or DNAMEs above the denied name, or on the NSEC record
    /// of the wildcard that answers the name, or when the proof of its wildcard answer is signed by another zone. The records of one
    /// zone are enough to prove a Secure negative response. It stays
    /// Secure when its NSEC and NSEC3 records get more RRSIG records, of another zone, that do not verify. A response that
    /// is not Secure does not become Secure with more RRSIG records that do not verify. The TTL of the answers of a Secure
    /// response is within what their signatures allow, and the chain of trust that another validation kept gives the same
    /// verdict: Secure for the response, but not without its RRSIG records. An invalid signature of the zone above the one of
    /// a record does not make the record Insecure.
    /// </summary>
    [FuzzTarget("dns-client-dnssec-signed")]
    [FuzzSeedSource(nameof(DnsSeeds.GetDnssecSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.WireTokens), MemberType = typeof(DnsSeeds))]
    public static void SignedDnssec(ReadOnlySpan<byte> data)
    {
        if (!TryReadDnssecInput(data, signRecords: true, out var now, out var messages))
            return;

        var result = Validate(messages, [DnssecSigningKey.TrustAnchor], now);
        var response = messages[0]!;
        if (result.Status is DnssecValidationStatus.Secure)
        {
            CheckTimeToLive(response, now);

            // The second validation finds the zones in the cache, unless the TTL of their records is 0: it then has no
            // response for its queries
            var cache = new DnssecChainCache([DnssecSigningKey.TrustAnchor]);
            FuzzAssert.Equal(DnssecValidationStatus.Secure, Validate(messages, [DnssecSigningKey.TrustAnchor], now, cache, out _).Status, "Validating the response again must give the same status");
            var cachedStatus = Validate([response], [DnssecSigningKey.TrustAnchor], now, cache, out var queries).Status;
            FuzzAssert.True(cachedStatus is DnssecValidationStatus.Secure || queries > 0, $"A Secure response must stay Secure with the chain of trust of the cache, but the status is {cachedStatus}");

            // The proof of a negative response comes from the records of one zone: they are enough without the ones of the
            // other zones. The zones come from the cache, as the queries of a smaller response can be in another order.
            if (response.Answers.Count is 0)
            {
                var zoneQueries = 0;
                var isProvenByOneZone = GetDenialByZone(response).Any(zoneResponse =>
                {
                    var status = Validate([zoneResponse], [DnssecSigningKey.TrustAnchor], now, cache, out var zoneResponseQueries).Status;
                    zoneQueries += zoneResponseQueries;
                    return status is DnssecValidationStatus.Secure;
                });
                FuzzAssert.True(isProvenByOneZone || zoneQueries > 0, "The records of one zone must prove a Secure negative response");
            }

            // An answer without a CNAME or DNAME chain also answers a query for ANY
            if (response.Answers.Count > 0 && response.Questions[0] is { Type: not DnsQueryType.ANY } typedQuestion
                && response.Answers.All(record => (record.RecordType == typedQuestion.Type || record is DnsRrsigRecord) && DnssecCanonicalizer.CompareCanonicalNames(record.Name, typedQuestion.Name) is 0))
            {
                messages[0] = new DnsResponseMessage(response.Header)
                {
                    Questions = [new DnsQuestion(typedQuestion.Name, DnsQueryType.ANY, typedQuestion.QueryClass)],
                    Answers = response.Answers,
                    Authorities = response.Authorities,
                    AdditionalRecords = response.AdditionalRecords,
                };

                var anyStatus = Validate(messages, [DnssecSigningKey.TrustAnchor], now).Status;
                FuzzAssert.True(anyStatus is DnssecValidationStatus.Secure, $"The Secure answer of a query for a type must be Secure for ANY, but the status is {anyStatus}");
            }

            // A Secure verdict rests on the signatures of the response: without them, it cannot be Secure
            messages[0] = new DnsResponseMessage(response.Header)
            {
                Questions = response.Questions,
                Answers = [.. response.Answers.Where(record => record is not DnsRrsigRecord)],
                Authorities = [.. response.Authorities.Where(record => record is not DnsRrsigRecord)],
                AdditionalRecords = [.. response.AdditionalRecords.Where(record => record is not DnsRrsigRecord)],
            };

            var unsigned = Validate(messages, [DnssecSigningKey.TrustAnchor], now);
            FuzzAssert.True(unsigned.Status is not DnssecValidationStatus.Secure, "A response without its RRSIG records must not validate as Secure");
            unsigned = Validate(messages, [DnssecSigningKey.TrustAnchor], now, cache, out _);
            FuzzAssert.True(unsigned.Status is not DnssecValidationStatus.Secure, "A response without its RRSIG records must not validate as Secure with the chain of trust of the cache");

            CheckInvalidSignatureOfTheParentZone(messages, now);

            // Secure covers the whole answer section: an unsigned RRset added to it, for another name or for the question
            // name in another class, was not validated. Neither was an OPT pseudo-record, which only belongs to the
            // additional section.
            var question = response.Questions[0];
            DnsRecord[] extraRecords =
            [
                new DnsARecord { Name = "extra.invalid", RecordType = DnsQueryType.A, RecordClass = DnsQueryClass.IN, TimeToLive = 60, Address = IPAddress.Parse("203.0.113.1") },
                new DnsARecord { Name = question.Name, RecordType = DnsQueryType.A, RecordClass = question.QueryClass is DnsQueryClass.CH ? DnsQueryClass.IN : DnsQueryClass.CH, TimeToLive = 60, Address = IPAddress.Parse("203.0.113.2") },
                new DnsOptRecord { Name = "", RecordType = DnsQueryType.OPT, RecordClass = (DnsQueryClass)4096, TimeToLive = 0x8000, UdpPayloadSize = 4096, DnssecOk = true },
            ];
            foreach (var extraRecord in extraRecords)
            {
                messages[0] = new DnsResponseMessage(response.Header)
                {
                    Questions = response.Questions,
                    Answers = [.. response.Answers, extraRecord],
                    Authorities = response.Authorities,
                    AdditionalRecords = response.AdditionalRecords,
                };

                var extra = Validate(messages, [DnssecSigningKey.TrustAnchor], now);
                FuzzAssert.True(extra.Status is not DnssecValidationStatus.Secure, $"A response with an unsigned {extraRecord.RecordType} answer for {FuzzAssert.Format(extraRecord.Name)} in class {extraRecord.RecordClass} must not validate as Secure");
            }

            // RFC 4592 section 4.7: an NSEC record synthesized from a wildcard never proves a negative answer. Without an
            // answer of the question type, the response rests on its NSEC and NSEC3 records: signed as the expansion of a
            // wildcard, they no longer prove anything.
            if (!response.Answers.Any(record => record.RecordType == question.Type || question.Type is DnsQueryType.ANY) && SignDenialAsWildcard(response) is { } wildcardDenial)
            {
                messages[0] = wildcardDenial;
                var wildcardResult = Validate(messages, [DnssecSigningKey.TrustAnchor], now);
                FuzzAssert.True(wildcardResult.Status is not DnssecValidationStatus.Secure, "A denial whose NSEC and NSEC3 records are signed as wildcard expansions must not validate as Secure");
            }

            // RFC 6840 section 4.1: the NSEC or NSEC3 record of a delegation (NS without SOA) or of a DNAME proves nothing
            // about the names below its owner, and the record of a delegation denies no type at its owner but DS
            List<(string Description, DnsResponseMessage Response)> forgedResponses = [.. CreateDenialsAtZoneCut(response)];
            if (MarkNsec3EnclosersAsDelegations(response) is { } nsec3Delegations)
            {
                forgedResponses.Add(("A denial whose NSEC3 records of the queried name and its ancestors are the records of delegations", nsec3Delegations));
            }

            // The proof of a wildcard answer comes from the zone of the wildcard, not from a zone above it
            if (SignDenialByRoot(response) is { } rootDenial)
            {
                forgedResponses.Add(("A wildcard answer whose NSEC and NSEC3 records are signed by the root zone", rootDenial));
            }

            // An NSEC record that matches the wildcard of the closest encloser shows that the wildcard exists and answers the name
            if (CreateNxDomainWithExistingWildcard(response) is { } existingWildcard)
            {
                forgedResponses.Add(("A NXDOMAIN whose NSEC record is owned by the wildcard of the closest encloser", existingWildcard));
            }

            foreach (var (description, forgedResponse) in forgedResponses)
            {
                messages[0] = forgedResponse;
                var forgedResult = Validate(messages, [DnssecSigningKey.TrustAnchor], now);
                FuzzAssert.True(forgedResult.Status is not DnssecValidationStatus.Secure, $"{description} must not validate as Secure");
            }

            // Only the RRSIG records that verify matter: one more RRSIG of another zone does not reject a proof
            if (AddUnverifiableRootSignatures(response) is { } extraSignatures)
            {
                messages[0] = extraSignatures;
                var extraSignaturesResult = Validate(messages, [DnssecSigningKey.TrustAnchor], now);
                FuzzAssert.True(extraSignaturesResult.Status is DnssecValidationStatus.Secure, $"A Secure response must stay Secure when its NSEC and NSEC3 records get RRSIG records of the root zone that do not verify, but the status is {extraSignaturesResult.Status}");
            }
        }
        else if (response.Answers.Count > 0)
        {
            // Only the signatures that verify say how an RRset was signed. An RRSIG that covers all the labels of the
            // owner name must not hide that the one that verifies is the signature of a wildcard, which needs the proof
            // that the queried name does not exist. The signer of the extra RRSIG is below the owner name: the validator
            // rejects it without sending a query, so the next queries get the same responses.
            messages[0] = new DnsResponseMessage(response.Header)
            {
                Questions = response.Questions,
                Answers = [.. response.Answers, .. CreateUnverifiableSignatures(response.Answers)],
                Authorities = response.Authorities,
                AdditionalRecords = response.AdditionalRecords,
            };

            var withExtraSignatures = Validate(messages, [DnssecSigningKey.TrustAnchor], now);
            FuzzAssert.True(withExtraSignatures.Status is not DnssecValidationStatus.Secure, $"A {result.Status} response must not validate as Secure with RRSIG records that do not verify");
        }
    }

    /// <summary>
    /// Checks, for each zone of the chain of trust, that an address of its apex with a signature that does not verify has the
    /// same status when the signer is the zone above it, which has no trust anchor, as when there is no signature.
    /// </summary>
    private static void CheckInvalidSignatureOfTheParentZone(List<DnsResponseMessage?> messages, DateTimeOffset now)
    {
        for (var i = 1; i < messages.Count; i++)
        {
            if (messages[i]?.Answers.OfType<DnsDnskeyRecord>().FirstOrDefault() is not { } dnskey || DnssecCanonicalizer.NormalizeName(dnskey.Name).Length is 0)
                continue;

            var address = new DnsARecord { Name = dnskey.Name, RecordType = DnsQueryType.A, RecordClass = DnsQueryClass.IN, TimeToLive = 60, Address = IPAddress.Parse("203.0.113.1") };
            var signature = new DnsRrsigRecord
            {
                Name = dnskey.Name,
                RecordType = DnsQueryType.RRSIG,
                RecordClass = DnsQueryClass.IN,
                TimeToLive = 60,
                TypeCovered = DnsQueryType.A,
                Algorithm = 13,
                Labels = (byte)DnssecCanonicalizer.CountRrsigLabels(dnskey.Name),
                OriginalTtl = 60,
                SignatureInception = unchecked((uint)now.ToUnixTimeSeconds() - 60),
                SignatureExpiration = unchecked((uint)now.ToUnixTimeSeconds() + 60),
                SignerName = DnssecCanonicalizer.GetParentName(dnskey.Name),
                Signature = new byte[64],
            };
            var status = ValidateAnswers(address);
            FuzzAssert.True(status is not DnssecValidationStatus.Secure, "An address without a signature must not validate as Secure");
            FuzzAssert.Equal(status, ValidateAnswers(address, signature), "An invalid signature of the zone above the one of the record must not change the status");

            DnssecValidationStatus ValidateAnswers(params DnsRecord[] answers)
            {
                var response = new DnsResponseMessage(messages[0]!.Header) { Questions = [new DnsQuestion(dnskey.Name, DnsQueryType.A)], Answers = answers };
                return Validate([response, messages[i]], [DnssecSigningKey.CreateTrustAnchor(dnskey.Name)], now).Status;
            }
        }
    }

    /// <summary>
    /// Checks that the TTL of each answer is at most the original TTL and the remaining time of a signature that covers it
    /// (RFC 4035 section 5.3.3), or the TTL of a DNAME for the CNAME that a server synthesizes from it, which is not signed.
    /// </summary>
    private static void CheckTimeToLive(DnsResponseMessage response, DateTimeOffset now)
    {
        var time = (uint)now.ToUnixTimeSeconds();
        foreach (var record in response.Answers.Where(record => record is not DnsRrsigRecord))
        {
            var isWithinSignature = GetSignatures(response.Answers, record.Name, record.RecordType).Any(signature => record.TimeToLive <= signature.OriginalTtl && record.TimeToLive <= unchecked(signature.SignatureExpiration - time));
            var isWithinDname = record is DnsCnameRecord && response.Answers.Any(answer => answer is DnsDnameRecord && record.TimeToLive <= answer.TimeToLive);
            FuzzAssert.True(isWithinSignature || isWithinDname, $"The TTL of {FuzzAssert.Format(record.Name)} {record.RecordType}, {record.TimeToLive}, is more than its signatures allow");
        }
    }

    /// <summary>
    /// Returns a copy of <paramref name="response"/> whose RRSIG records of NSEC and NSEC3 records in the authority section
    /// are signed as the expansion of the wildcard one label above the owner name, or <see langword="null"/> when there are
    /// none or when one of them is owned by the root, which has no such wildcard.
    /// </summary>
    private static DnsResponseMessage? SignDenialAsWildcard(DnsResponseMessage response)
    {
        var authorities = new List<DnsRecord>(response.Authorities.Count);
        var hasDenialSignature = false;
        foreach (var record in response.Authorities)
        {
            if (record is not DnsRrsigRecord { TypeCovered: DnsQueryType.NSEC or DnsQueryType.NSEC3 } signature)
            {
                authorities.Add(record);
                continue;
            }

            var labels = DnssecCanonicalizer.CountRrsigLabels(signature.Name);
            if (labels is 0)
                return null;

            hasDenialSignature = true;
            authorities.Add(CopySignature(signature, labels: (byte)(labels - 1)));
        }

        if (!hasDenialSignature)
            return null;

        var result = new DnsResponseMessage(response.Header)
        {
            Questions = response.Questions,
            Answers = response.Answers,
            Authorities = authorities,
            AdditionalRecords = response.AdditionalRecords,
        };

        // The harness key signs the RRSIG records again, for the wildcard name their new Labels field gives
        DnssecSigningKey.Sign(result);
        return result;
    }

    /// <summary>
    /// Returns a copy of <paramref name="response"/> where each RRSIG record of an NSEC or NSEC3 record of the authority
    /// section has a copy signed by the root that does not verify, or <see langword="null"/> when there is none. The root
    /// keys are always validated first, so the validator sends no other query.
    /// </summary>
    private static DnsResponseMessage? AddUnverifiableRootSignatures(DnsResponseMessage response)
    {
        var rootSignatures = response.Authorities
            .OfType<DnsRrsigRecord>()
            .Where(signature => signature.TypeCovered is DnsQueryType.NSEC or DnsQueryType.NSEC3)
            .Select(signature =>
            {
                var rootSignature = CopySignature(signature, signerName: ".");
                rootSignature.Signature = new byte[64];
                return rootSignature;
            })
            .ToArray();
        if (rootSignatures.Length is 0)
            return null;

        return new DnsResponseMessage(response.Header)
        {
            Questions = response.Questions,
            Answers = response.Answers,
            Authorities = [.. response.Authorities, .. rootSignatures],
            AdditionalRecords = response.AdditionalRecords,
        };
    }

    /// <summary>
    /// Creates, from the first signed NSEC record of the authority section, denials that rest on it as the record of a
    /// delegation (NS without SOA) or of a DNAME: a NXDOMAIN for the first name below its owner in canonical order, which
    /// the record covers, and for the delegation, a NODATA for a type at its owner. Such records prove neither.
    /// </summary>
    private static IEnumerable<(string Description, DnsResponseMessage Response)> CreateDenialsAtZoneCut(DnsResponseMessage response)
    {
        if (response.Authorities.OfType<DnsNsecRecord>().FirstOrDefault() is not { } nsec)
            yield break;

        var signatures = GetSignatures(response.Authorities, nsec.Name, DnsQueryType.NSEC);
        if (signatures.Length is 0)
            yield break;

        var ownerName = DnssecCanonicalizer.NormalizeName(nsec.Name);
        var questionType = response.Questions[0].Type;
        var belowOwnerName = ownerName.Length is 0 ? @"\000" : @"\000." + ownerName;
        if (DnssecCanonicalizer.GetWireLength(belowOwnerName) <= DnsName.MaxLength)
        {
            DnsQueryType[] delegationTypes = [.. nsec.TypeBitMaps.Append(DnsQueryType.NS).Where(type => type is not DnsQueryType.SOA).Distinct()];
            yield return ("A NXDOMAIN below the owner of the NSEC record of a delegation", CreateNsecDenial(belowOwnerName, questionType, DnsResponseCode.NameError, nsec.Name, nsec, delegationTypes, signatures));

            DnsQueryType[] dnameTypes = [.. nsec.TypeBitMaps.Append(DnsQueryType.DNAME).Distinct()];
            yield return ("A NXDOMAIN below the owner of the NSEC record of a DNAME", CreateNsecDenial(belowOwnerName, questionType, DnsResponseCode.NameError, nsec.Name, nsec, dnameTypes, signatures));
        }

        DnsQueryType[] noDataTypes = [.. nsec.TypeBitMaps.Append(DnsQueryType.NS).Where(type => type is not (DnsQueryType.SOA or DnsQueryType.TXT or DnsQueryType.CNAME)).Distinct()];
        yield return ("A NODATA for TXT at the owner of the NSEC record of a delegation", CreateNsecDenial(ownerName, DnsQueryType.TXT, DnsResponseCode.NoError, nsec.Name, nsec, noDataTypes, signatures));
    }

    /// <summary>
    /// Returns a copy of a denial without answers proven by NSEC3 records only, where the records that match the queried
    /// name or one of its ancestors are the records of delegations (NS without SOA). The closest encloser of a NXDOMAIN is
    /// then a delegation, and the record of the queried name of a NODATA denies no type but DS. Returns
    /// <see langword="null"/> when no record changes, for DS, and for a NODATA without the record of the queried name.
    /// </summary>
    private static DnsResponseMessage? MarkNsec3EnclosersAsDelegations(DnsResponseMessage response)
    {
        var question = response.Questions[0];
        if (response.Answers.Count > 0 || question.Type is DnsQueryType.DS || response.Authorities.Any(record => record is DnsNsecRecord))
            return null;

        var name = DnssecCanonicalizer.NormalizeName(question.Name);
        var authorities = new List<DnsRecord>(response.Authorities.Count);
        var hasDelegation = false;
        var matchesQuestionName = false;
        foreach (var record in response.Authorities)
        {
            if (record is DnsNsec3Record nsec3 && GetMatchedNameOrAncestor(nsec3, name) is { } matchedName)
            {
                hasDelegation = true;
                matchesQuestionName |= matchedName == name;
                authorities.Add(new DnsNsec3Record
                {
                    Name = nsec3.Name,
                    RecordType = nsec3.RecordType,
                    RecordClass = nsec3.RecordClass,
                    TimeToLive = nsec3.TimeToLive,
                    HashAlgorithm = nsec3.HashAlgorithm,
                    Flags = nsec3.Flags,
                    Iterations = nsec3.Iterations,
                    Salt = nsec3.Salt,
                    NextHashedOwnerName = nsec3.NextHashedOwnerName,
                    TypeBitMaps = [.. nsec3.TypeBitMaps.Append(DnsQueryType.NS).Where(type => type is not DnsQueryType.SOA).Distinct()],
                });
            }
            else
            {
                // The harness signs the RRSIG records in place: they are copied so the response keeps its own
                authorities.Add(record is DnsRrsigRecord signature ? CopySignature(signature) : record);
            }
        }

        if (!hasDelegation || (response.Header.ResponseCode is not DnsResponseCode.NameError && !matchesQuestionName))
            return null;

        var result = new DnsResponseMessage(response.Header)
        {
            Questions = response.Questions,
            Answers = response.Answers,
            Authorities = authorities,
            AdditionalRecords = response.AdditionalRecords,
        };

        DnssecSigningKey.Sign(result);
        return result;
    }

    /// <summary>Returns <paramref name="name"/> or its deepest ancestor whose hash is the owner hash of the NSEC3 record, or <see langword="null"/> when there is none.</summary>
    private static string? GetMatchedNameOrAncestor(DnsNsec3Record nsec3, string name)
    {
        var labels = DnsNameComparer.SplitLabels(DnssecCanonicalizer.NormalizeName(nsec3.Name));
        var ownerHash = labels.Length is 0 ? [] : DnssecCanonicalizer.DecodeBase32Hex(labels[0]);
        if (ownerHash.Length is 0)
            return null;

        var candidate = name;
        while (true)
        {
            var hash = DnssecCanonicalizer.ComputeNsec3Hash(candidate, nsec3);
            if (hash.Length > 0 && ownerHash.AsSpan().SequenceEqual(hash))
                return candidate;

            if (candidate.Length is 0)
                return null;

            candidate = DnssecCanonicalizer.GetParentName(candidate);
        }
    }

    /// <summary>
    /// Returns a copy of a response whose answer of the question type is signed only as a wildcard expansion, by zones below
    /// the root, where the RRSIG records of the NSEC and NSEC3 records of the authority section are signed by the root, or
    /// <see langword="null"/> when there is no such answer. The proof then no longer comes from the zone of the wildcard.
    /// </summary>
    private static DnsResponseMessage? SignDenialByRoot(DnsResponseMessage response)
    {
        // A CNAME of the answer can be the one a server synthesizes from a DNAME, which needs no proof
        var question = response.Questions[0];
        if (question.Type is DnsQueryType.CNAME)
            return null;

        var hasWildcardAnswer = response.Answers
            .Where(record => record is not DnsRrsigRecord && record.RecordType == question.Type)
            .Select(record => DnssecCanonicalizer.NormalizeName(record.Name))
            .Distinct(StringComparer.Ordinal)
            .Any(ownerName =>
            {
                var signatures = GetSignatures(response.Answers, ownerName, question.Type);
                return signatures.Length > 0 && signatures.All(signature =>
                    signature.Labels < DnssecCanonicalizer.CountRrsigLabels(ownerName) && DnssecCanonicalizer.NormalizeName(signature.SignerName).Length > 0);
            });
        if (!hasWildcardAnswer)
            return null;

        var result = new DnsResponseMessage(response.Header)
        {
            Questions = response.Questions,
            Answers = response.Answers,
            Authorities =
            [
                .. response.Authorities.Select(record => record is DnsRrsigRecord { TypeCovered: DnsQueryType.NSEC or DnsQueryType.NSEC3 } signature
                    ? CopySignature(signature, signerName: ".")
                    : record),
            ],
            AdditionalRecords = response.AdditionalRecords,
        };

        DnssecSigningKey.Sign(result);
        return result;
    }

    /// <summary>
    /// Returns, for a NXDOMAIN without answers, a NXDOMAIN for the same name whose only NSEC record is owned by the wildcard
    /// of the closest encloser and has the next name of an NSEC record that covers the name, or <see langword="null"/>
    /// when there is no such record. The record covers the name, but it shows that the wildcard exists.
    /// </summary>
    private static DnsResponseMessage? CreateNxDomainWithExistingWildcard(DnsResponseMessage response)
    {
        if (response.Header.ResponseCode is not DnsResponseCode.NameError || response.Answers.Count > 0)
            return null;

        var question = response.Questions[0];
        var name = DnssecCanonicalizer.NormalizeName(question.Name);
        if (response.Authorities.OfType<DnsNsecRecord>().FirstOrDefault(nsec => DnssecCanonicalizer.NsecCovers(nsec.Name, nsec.NextDomainName, name)) is not { } coveringNsec)
            return null;

        var signatures = GetSignatures(response.Authorities, coveringNsec.Name, DnsQueryType.NSEC);
        var ownerSuffix = DnssecCanonicalizer.GetLongestCommonSuffix(name, coveringNsec.Name);
        var nextSuffix = DnssecCanonicalizer.GetLongestCommonSuffix(name, coveringNsec.NextDomainName);
        var closestEncloser = DnssecCanonicalizer.CountLabels(nextSuffix) > DnssecCanonicalizer.CountLabels(ownerSuffix) ? nextSuffix : ownerSuffix;
        var wildcard = closestEncloser.Length is 0 ? "*" : "*." + closestEncloser;

        // When the wildcard is the name or one of its ancestors, it is not the wildcard of the closest encloser
        if (signatures.Length is 0 || DnssecCanonicalizer.CompareCanonicalNames(closestEncloser, name) is 0 || DnssecCanonicalizer.IsAncestorOrEqual(wildcard, name))
            return null;

        return CreateNsecDenial(question.Name, question.Type, DnsResponseCode.NameError, wildcard, coveringNsec, coveringNsec.TypeBitMaps, signatures);
    }

    /// <summary>
    /// Creates a denial whose authority section is a copy of the NSEC record, owned by <paramref name="ownerName"/> with
    /// <paramref name="types"/>, and of its RRSIG records, signed again by the harness key.
    /// </summary>
    private static DnsResponseMessage CreateNsecDenial(string questionName, DnsQueryType questionType, DnsResponseCode responseCode, string ownerName, DnsNsecRecord nsec, IReadOnlyList<DnsQueryType> types, DnsRrsigRecord[] signatures)
    {
        var labels = (byte)DnssecCanonicalizer.CountRrsigLabels(ownerName);
        var header = new DnsResponseHeader
        {
            IsResponse = true,
            ResponseCode = responseCode,
            QuestionCount = 1,
            AuthorityCount = (ushort)(1 + signatures.Length),
        };

        var result = new DnsResponseMessage(header)
        {
            Questions = [new DnsQuestion(questionName, questionType)],
            Authorities =
            [
                new DnsNsecRecord
                {
                    Name = ownerName,
                    RecordType = DnsQueryType.NSEC,
                    RecordClass = nsec.RecordClass,
                    TimeToLive = nsec.TimeToLive,
                    NextDomainName = nsec.NextDomainName,
                    TypeBitMaps = types,
                },
                .. signatures.Select(signature => CopySignature(signature, name: ownerName, labels: labels)),
            ],
        };

        DnssecSigningKey.Sign(result);
        return result;
    }

    /// <summary>Returns the RRSIG records of <paramref name="records"/> that cover the RRset of the type at the owner name.</summary>
    private static DnsRrsigRecord[] GetSignatures(IReadOnlyList<DnsRecord> records, string ownerName, DnsQueryType type)
    {
        var normalizedOwnerName = DnssecCanonicalizer.NormalizeName(ownerName);
        return records
            .OfType<DnsRrsigRecord>()
            .Where(signature => signature.TypeCovered == type && DnssecCanonicalizer.NormalizeName(signature.Name) == normalizedOwnerName)
            .ToArray();
    }

    /// <summary>Copies an RRSIG record, which the harness can then sign again without changing the original.</summary>
    private static DnsRrsigRecord CopySignature(DnsRrsigRecord signature, string? name = null, string? signerName = null, byte? labels = null)
    {
        return new DnsRrsigRecord
        {
            Name = name ?? signature.Name,
            RecordType = signature.RecordType,
            RecordClass = signature.RecordClass,
            TimeToLive = signature.TimeToLive,
            TypeCovered = signature.TypeCovered,
            Algorithm = signature.Algorithm,
            Labels = labels ?? signature.Labels,
            OriginalTtl = signature.OriginalTtl,
            SignatureExpiration = signature.SignatureExpiration,
            SignatureInception = signature.SignatureInception,
            KeyTag = signature.KeyTag,
            SignerName = signerName ?? signature.SignerName,
            Signature = signature.Signature,
        };
    }

    /// <summary>
    /// Creates, for each RRset of <paramref name="records"/>, an RRSIG that covers all the labels of the owner name and
    /// cannot verify: its signer name is below the owner name, so it is not the apex of the zone of the RRset.
    /// </summary>
    private static DnsRrsigRecord[] CreateUnverifiableSignatures(IReadOnlyList<DnsRecord> records)
    {
        return records
            .Where(record => record is not DnsRrsigRecord and not DnsOptRecord)
            .DistinctBy(record => (DnssecCanonicalizer.NormalizeName(record.Name), record.RecordType, record.RecordClass))
            .Select(record =>
            {
                var ownerName = DnssecCanonicalizer.NormalizeName(record.Name);
                return new DnsRrsigRecord
                {
                    Name = record.Name,
                    RecordType = DnsQueryType.RRSIG,
                    RecordClass = record.RecordClass,
                    TimeToLive = record.TimeToLive,
                    TypeCovered = record.RecordType,
                    Algorithm = 13,
                    Labels = (byte)DnssecCanonicalizer.CountLabels(ownerName),
                    OriginalTtl = record.TimeToLive,
                    SignatureExpiration = uint.MaxValue,
                    SignerName = ownerName.Length is 0 ? "unverifiable" : "unverifiable." + ownerName,
                    Signature = new byte[64],
                };
            })
            .ToArray();
    }

    /// <summary>
    /// The first byte selects the algorithm (bit 0: Ed25519 or Ed448) and the mode (bit 1). Mode 0 reads a public key, a
    /// signature and the signed data from the network: verification returns a status and never throws. Mode 1 reads a
    /// byte that picks the bit to flip, a private key and a message: the signature of the message verifies, and flipping
    /// one bit of the signature or of the message makes it invalid. Bit 2 selects ECDSA P-256 or P-384 instead in mode 0:
    /// the public key can be a point that is not on the curve.
    /// </summary>
    [FuzzTarget("dns-client-eddsa")]
    [FuzzSeedSource(nameof(DnsSeeds.GetEdDsaSeeds), MemberType = typeof(DnsSeeds))]
    public static void EdDsa(byte selector, ReadOnlySpan<byte> data)
    {
        if ((selector & 6) is 4)
        {
            var ecdsaKeySize = (selector & 1) is 0 ? 64 : 96;
            var publicKey = data[..Math.Min(ecdsaKeySize, data.Length)];
            data = data[publicKey.Length..];
            var signature = data[..Math.Min(ecdsaKeySize, data.Length)];
            var key = new DnsDnskeyRecord { Flags = 257, Protocol = 3, Algorithm = (selector & 1) is 0 ? (byte)13 : (byte)14, PublicKey = publicKey.ToArray() };
            var status = DnssecCrypto.VerifySignature(key, data[signature.Length..].ToArray(), signature.ToArray());
            FuzzAssert.True(status is DnssecSignatureVerificationStatus.Valid or DnssecSignatureVerificationStatus.Invalid or DnssecSignatureVerificationStatus.InvalidKey, $"Unexpected status {status}");
            return;
        }

        var algorithm = (selector & 1) is 0 ? (byte)15 : (byte)16;
        var keySize = algorithm is 15 ? Ed25519.KeySize : Ed448.KeySize;
        var signatureSize = algorithm is 15 ? Ed25519.SignatureSize : Ed448.SignatureSize;
        if ((selector & 2) is 0)
        {
            var publicKey = data[..Math.Min(keySize, data.Length)];
            data = data[publicKey.Length..];
            var signature = data[..Math.Min(signatureSize, data.Length)];
            var key = new DnsDnskeyRecord { Flags = 257, Protocol = 3, Algorithm = algorithm, PublicKey = publicKey.ToArray() };
            var status = DnssecCrypto.VerifySignature(key, data[signature.Length..].ToArray(), signature.ToArray());
            FuzzAssert.True(status is DnssecSignatureVerificationStatus.Valid or DnssecSignatureVerificationStatus.Invalid or DnssecSignatureVerificationStatus.InvalidKey, $"Unexpected status {status}");
            return;
        }

        if (data.Length < keySize + 1)
            return;

        var flip = data[0];
        var privateKey = data.Slice(1, keySize);
        var message = data[(keySize + 1)..].ToArray();
        var signingKey = new DnsDnskeyRecord
        {
            Flags = 257,
            Protocol = 3,
            Algorithm = algorithm,
            PublicKey = algorithm is 15 ? Ed25519.GetPublicKey(privateKey) : Ed448.GetPublicKey(privateKey),
        };
        var validSignature = algorithm is 15 ? Ed25519.Sign(privateKey, signingKey.PublicKey, message) : Ed448.Sign(privateKey, signingKey.PublicKey, message, context: []);
        FuzzAssert.Equal(DnssecSignatureVerificationStatus.Valid, DnssecCrypto.VerifySignature(signingKey, message, validSignature), "A signature must verify");

        var tamperedSignature = validSignature.ToArray();
        tamperedSignature[flip % tamperedSignature.Length] ^= (byte)(1 << (flip % 8));
        FuzzAssert.Equal(DnssecSignatureVerificationStatus.Invalid, DnssecCrypto.VerifySignature(signingKey, message, tamperedSignature), "A signature with a flipped bit must not verify");

        if (message.Length > 0)
        {
            var tamperedMessage = message.ToArray();
            tamperedMessage[flip % tamperedMessage.Length] ^= (byte)(1 << (flip % 8));
            FuzzAssert.Equal(DnssecSignatureVerificationStatus.Invalid, DnssecCrypto.VerifySignature(signingKey, tamperedMessage, validSignature), "The signature of a message must not verify another message");
        }
    }

    /// <summary>
    /// The first byte selects the TSIG algorithm, the second which messages the harness leaves unsigned (bit i for
    /// message i; the first and the last messages are always signed), the third which byte to change, then come messages,
    /// each prefixed with its length (2 bytes, big-endian), the responses of a transfer. As received, their signatures are
    /// rejected with <see cref="DnsProtocolException"/> only. Signed by the harness as a server does (RFC 8945 section
    /// 5.3.1), they verify, and changing one byte of one of them (after its identifier, before its TSIG record) makes
    /// the verification fail.
    /// </summary>
    [FuzzTarget("dns-client-tsig")]
    [FuzzSeedSource(nameof(DnsSeeds.GetTsigSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.TransferTokens), MemberType = typeof(DnsSeeds))]
    public static void Tsig(byte algorithmIndex, byte unsignedMask, byte tamper, ReadOnlySpan<byte> data)
    {
        var algorithm = FuzzReader.Pick(TsigAlgorithms, algorithmIndex);
        var messages = ReadMessages(data, MaxTransferMessages);
        if (messages.Count is 0)
            return;

        var key = new DnsTsigKey("tsig-key", algorithm, TsigSecret);
        _ = VerifyTsig(messages, key);

        var signedMessages = new List<byte[]>(messages.Count);
        var signedOffsets = new List<int>(messages.Count);
        var priorMac = TsigRequestMac;
        var unsignedMessages = new List<byte>();
        for (var i = 0; i < messages.Count; i++)
        {
            try
            {
                var original = DnsMessageEncoder.DecodeResponse(messages[i]);
                if (original.Answers.Concat(original.Authorities).Concat(original.AdditionalRecords).Any(record => record is DnsTsigRecord))
                    return;
            }
            catch (DnsProtocolException)
            {
                return;
            }

            var isSigned = i is 0 || i == messages.Count - 1 || i >= 8 || (unsignedMask & (1 << i)) is 0;
            if (!isSigned)
            {
                signedMessages.Add(messages[i]);
                signedOffsets.Add(messages[i].Length);
                unsignedMessages.AddRange(messages[i]);
                continue;
            }

            var signed = DnsTsig.Sign(messages[i], key, TsigTime, priorMac, [.. unsignedMessages], timersOnly: i > 0, DnsResponseCode.NoError, out priorMac);
            unsignedMessages.Clear();

            // Bytes after the last record of the input are read as the start of the TSIG record, in its owner name
            IReadOnlyList<DnsRecord> additionalRecords;
            try
            {
                additionalRecords = DnsMessageEncoder.DecodeResponse(signed).AdditionalRecords;
            }
            catch (DnsProtocolException)
            {
                return;
            }

            if (additionalRecords.Count is 0 || additionalRecords[^1] is not DnsTsigRecord tsig || tsig.MessageOffset != messages[i].Length || !tsig.Mac.AsSpan().SequenceEqual(priorMac))
                return;

            signedMessages.Add(signed);
            signedOffsets.Add(tsig.MessageOffset);
        }

        var error = VerifyTsig(signedMessages, key);
        if (error is not null)
            throw new FuzzAssertionException("Messages signed with the key must verify", error);

        var index = tamper % signedMessages.Count;
        var end = signedOffsets[index];
        if (end <= 2)
            return;

        var tampered = signedMessages.ToList();
        tampered[index] = tampered[index].ToArray();
        tampered[index][2 + (tamper % (end - 2))] ^= 0x01;
        FuzzAssert.True(VerifyTsig(tampered, key) is not null, $"Changing a byte of the message {index} must make the verification fail");
    }

    /// <summary>
    /// The first byte selects AXFR or IXFR (bit 0), then come the serial of the client (4 bytes, big-endian) and the
    /// messages the server sends, each prefixed with its length (2 bytes, big-endian), whose identifier the harness sets
    /// to the one of the query. The transfer only fails with <see cref="DnsProtocolException"/>; when it succeeds, a
    /// refused transfer is one message, and an accepted one starts with an SOA record and ends with the SOA record of the
    /// same version, or is the SOA record alone for an IXFR client that is up to date.
    /// </summary>
    [FuzzTarget("dns-client-zone-transfer")]
    [FuzzSeedSource(nameof(DnsSeeds.GetZoneTransferSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.TransferTokens), MemberType = typeof(DnsSeeds))]
    public static void ZoneTransfer(byte options, ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return;

        uint? serial = (options & 1) is 0 ? null : BinaryPrimitives.ReadUInt32BigEndian(data);
        var messages = ReadMessages(data[4..], MaxTransferMessages);

        using var transport = new ScriptedStreamTransport(messages);
        using var client = new DnsClient.DnsClient(transport, DnsClientProtocol.Tcp, new DnsClientOptions { Timeout = Timeout.InfiniteTimeSpan });
        var received = new List<DnsResponseMessage>();
        try
        {
            var transfer = serial is { } currentSerial ? client.TransferZoneAsync("example.com", currentSerial) : client.TransferZoneAsync("example.com");
            var enumerator = transfer.GetAsyncEnumerator();
            try
            {
                while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
                {
                    received.Add(enumerator.Current);
                }
            }
            finally
            {
                enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch (DnsProtocolException)
        {
            return;
        }

        FuzzAssert.True(received.Count >= 1 && received.Count <= messages.Count, $"The transfer returned {received.Count} messages out of {messages.Count}");
        if (received[0].Header.ResponseCode is not DnsResponseCode.NoError)
        {
            FuzzAssert.Equal(1, received.Count, "A refused transfer has one message");
            return;
        }

        FuzzAssert.True(received.All(message => message.Header.ResponseCode is DnsResponseCode.NoError), "Every message of a transfer must succeed");
        var records = received.SelectMany(message => message.Answers).ToList();
        if (records.Count is 0 || records[0] is not DnsSoaRecord firstSoa)
            throw new FuzzAssertionException("A transfer must start with an SOA record");

        if (records.Count is 1)
        {
            FuzzAssert.True(serial is not null, "Only an IXFR can be the SOA record alone");
        }
        else
        {
            FuzzAssert.True(records[^1] is DnsSoaRecord lastSoa && lastSoa.Serial == firstSoa.Serial, "A transfer must end with the SOA record it starts with");
        }
    }

    /// <summary>
    /// The first 8 bytes are the client cookie, the rest is a response. Reading its server cookie only fails with
    /// <see cref="DnsProtocolException"/>, exactly when the COOKIE option is repeated, has an invalid length or does not
    /// echo the client cookie (RFC 7873); otherwise the server cookie is the end of the option.
    /// </summary>
    [FuzzTarget("dns-client-cookie")]
    [FuzzSeedSource(nameof(DnsSeeds.GetCookieSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.TransferTokens), MemberType = typeof(DnsSeeds))]
    public static void Cookie(ReadOnlySpan<byte> data)
    {
        if (data.Length < DnsCookies.ClientCookieLength)
            return;

        var clientCookie = data[..DnsCookies.ClientCookieLength].ToArray();
        DnsResponseMessage response;
        try
        {
            response = DnsMessageEncoder.DecodeResponse(data[DnsCookies.ClientCookieLength..]);
        }
        catch (DnsProtocolException)
        {
            return;
        }

        var cookies = response.AdditionalRecords.OfType<DnsOptRecord>().SelectMany(opt => opt.Options).Where(option => option.Code is DnsCookies.OptionCode).Select(option => option.Data).ToList();
        var isValid = cookies.Count is 0 || (cookies.Count is 1 && cookies[0].Length is 8 or (>= 16 and <= 40) && cookies[0].AsSpan(0, 8).SequenceEqual(clientCookie));
        byte[]? serverCookie;
        try
        {
            serverCookie = DnsCookies.ReadServerCookie(response, clientCookie);
        }
        catch (DnsProtocolException)
        {
            FuzzAssert.False(isValid, "A valid COOKIE option must be accepted");
            return;
        }

        FuzzAssert.True(isValid, "An invalid COOKIE option must be rejected");
        var expected = cookies.Count is 1 && cookies[0].Length > 8 ? cookies[0][8..] : null;
        FuzzAssert.True(serverCookie is null ? expected is null : expected is not null && serverCookie.AsSpan().SequenceEqual(expected), "The server cookie must be the end of the COOKIE option");
    }

    /// <summary>Verifies the TSIG records of the responses to a query, and returns the error, or null when they are valid.</summary>
    private static DnsProtocolException? VerifyTsig(List<byte[]> messages, DnsTsigKey key)
    {
        using var verifier = new DnsTsigVerifier(key, TsigRequestMac, new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds((long)TsigTime)));
        try
        {
            foreach (var message in messages)
            {
                verifier.Verify(message, DnsMessageEncoder.DecodeResponse(message));
            }

            return verifier.IsLastMessageSigned ? null : new DnsProtocolException("The last message is not signed.");
        }
        catch (DnsProtocolException ex)
        {
            return ex;
        }
    }

    /// <summary>Reads messages, each prefixed with its length (2 bytes, big-endian, cut to the end of the input).</summary>
    private static List<byte[]> ReadMessages(ReadOnlySpan<byte> data, int maxCount)
    {
        var messages = new List<byte[]>();
        while (data.Length >= 2 && messages.Count < maxCount)
        {
            var length = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(data), data.Length - 2);
            messages.Add(data.Slice(2, length).ToArray());
            data = data[(2 + length)..];
        }

        return messages;
    }

    /// <summary>The connection to a server that sends its bytes once it has received the queries, then closes the connection.</summary>
    private sealed class ScriptedServerStream(byte[] data, int maxReadSize, int expectedWriteLength) : Stream
    {
        private readonly TaskCompletionSource _queriesReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _position;
        private int _writtenLength;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _queriesReceived.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            var count = Math.Min(Math.Min(buffer.Length, maxReadSize), data.Length - _position);
            data.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;
            return count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _writtenLength += buffer.Length;
            if (_writtenLength >= expectedWriteLength)
            {
                _queriesReceived.TrySetResult();
            }

            return ValueTask.CompletedTask;
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static bool TryReadDnssecInput(ReadOnlySpan<byte> data, bool signRecords, out DateTimeOffset now, out List<DnsResponseMessage?> messages)
    {
        now = DateTimeOffset.FromUnixTimeSeconds(data.Length >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(data) : 0);
        data = data.Length >= 4 ? data[4..] : default;

        // A message the client cannot decode is a failed query, which the validator reports as Indeterminate
        messages = [];
        while (data.Length >= 2 && messages.Count < MaxDnssecResponses)
        {
            var length = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(data), data.Length - 2);
            DnsResponseMessage? message;
            try
            {
                message = DnsMessageEncoder.DecodeResponse(data.Slice(2, length), preserveRawRecordData: true);
            }
            catch (DnsProtocolException)
            {
                message = null;
            }

            if (message is null && messages.Count is 0)
                return false;

            if (message is not null && signRecords)
            {
                DnssecSigningKey.Sign(message);
            }

            messages.Add(message);
            data = data[(2 + length)..];
        }

        return messages.Count > 0;
    }

    /// <summary>Gets the response with the authority records of each zone that signs its NSEC and NSEC3 records.</summary>
    private static IEnumerable<DnsResponseMessage> GetDenialByZone(DnsResponseMessage response)
    {
        var denialSignatures = response.Authorities.OfType<DnsRrsigRecord>().Where(signature => signature.TypeCovered is DnsQueryType.NSEC or DnsQueryType.NSEC3).ToArray();
        foreach (var zone in denialSignatures.GroupBy(signature => DnssecCanonicalizer.NormalizeName(signature.SignerName), StringComparer.Ordinal))
        {
            var rrsets = zone.Select(signature => (DnssecCanonicalizer.NormalizeName(signature.Name), signature.TypeCovered)).ToHashSet();
            yield return new DnsResponseMessage(response.Header)
            {
                Questions = response.Questions,
                Answers = response.Answers,
                Authorities = [.. response.Authorities.Where(record => record is DnsRrsigRecord signature ? zone.Contains(signature) : rrsets.Contains((DnssecCanonicalizer.NormalizeName(record.Name), record.RecordType)))],
                AdditionalRecords = response.AdditionalRecords,
            };
        }
    }

    private static DnssecValidationResult Validate(List<DnsResponseMessage?> messages, IReadOnlyList<DnssecTrustAnchor> trustAnchors, DateTimeOffset now)
    {
        return Validate(messages, trustAnchors, now, chainCache: null, out _);
    }

    private static DnssecValidationResult Validate(List<DnsResponseMessage?> messages, IReadOnlyList<DnssecTrustAnchor> trustAnchors, DateTimeOffset now, DnssecChainCache? chainCache, out int queryCount)
    {
        var next = 1;
        var queries = 0;
        var validator = new DnssecValidator(
            (query, _) =>
            {
                queries++;
                if (next >= messages.Count || messages[next++] is not { } response)
                    throw new DnsProtocolException("The input has no response for this query.");

                return Task.FromResult(response);
            },
            trustAnchors,
            new FixedTimeProvider(now),
            ednsUdpPayloadSize: 1232,
            chainCache);

        var result = validator.ValidateAsync(messages[0]!, CancellationToken.None).GetAwaiter().GetResult();
        FuzzAssert.True(Enum.IsDefined(result.Status) && result.Status is not DnssecValidationStatus.NotValidated, $"Unexpected status {result.Status}");
        FuzzAssert.True(result.Status is DnssecValidationStatus.Secure || result.Issues.Count > 0, $"A {result.Status} validation must report why");
        FuzzAssert.True(queries <= 48, $"The validator sent {queries} queries, more than its budget");
        FuzzAssert.True(validator.SignatureChecks <= DnssecValidator.MaxSignatureChecks, $"The validator checked {validator.SignatureChecks} signatures, more than its limit");
        FuzzAssert.True(validator.SignedDataBuilds <= validator.SignatureChecks, $"The validator built the signed data of {validator.SignedDataBuilds} signatures, but checked {validator.SignatureChecks}");
        queryCount = queries;
        return result;
    }

    /// <summary>Encodes a name with the client's writer, checks the limits of the wire name, and that it decodes to the same text.</summary>
    private static byte[] CheckName(string name)
    {
        FuzzAssert.False(DnsName.EndsWithUnescapedDot(name), $"A decoded name must not end with a dot: {FuzzAssert.Format(name)}");
        byte[] encoded;
        try
        {
            using var writer = new DnsWireWriter(64);
            writer.WriteDomainName(name);
            encoded = writer.ToArray();
        }
        catch (DnsProtocolException ex)
        {
            throw new FuzzAssertionException($"The decoded name {FuzzAssert.Format(name)} cannot be encoded again", ex);
        }

        FuzzAssert.True(encoded.Length <= DnsName.MaxLength, $"The name {FuzzAssert.Format(name)} is longer than 255 bytes");
        var reader = new DnsWireReader(encoded);
        FuzzAssert.Equal(name, reader.ReadDomainName(), "A name must decode to the text it was encoded from");
        FuzzAssert.Equal(encoded.Length, reader.Position, "The encoded name must be read entirely");
        return encoded;
    }

    /// <summary>Checks that the canonical order is a total order, and that names compare equal exactly when their wire forms are equal ignoring ASCII case.</summary>
    private static void CheckComparer(List<string> names, List<byte[]> wireNames)
    {
        var count = Math.Min(names.Count, 8);
        for (var i = 0; i < count; i++)
        {
            FuzzAssert.Equal(0, DnsNameComparer.Compare(names[i], names[i]), "A name must compare equal to itself");
            var labels = DnsNameComparer.SplitLabels(names[i]);
            for (var j = 0; j < count; j++)
            {
                var comparison = Math.Sign(DnsNameComparer.Compare(names[i], names[j]));
                FuzzAssert.Equal(-comparison, Math.Sign(DnsNameComparer.Compare(names[j], names[i])), $"The comparison of {FuzzAssert.Format(names[i])} and {FuzzAssert.Format(names[j])} must be antisymmetric");
                FuzzAssert.Equal(comparison is 0, DnsNameComparer.Equals(names[i], names[j]), "Equals must agree with Compare");

                // A name is above another one when it is the end of its labels
                var otherLabels = DnsNameComparer.SplitLabels(names[j]);
                var isAncestorOrEqual = labels.Length <= otherLabels.Length && DnsNameComparer.Equals(names[i], string.Join('.', otherLabels[(otherLabels.Length - labels.Length)..]));
                FuzzAssert.Equal(isAncestorOrEqual, DnsNameComparer.IsAncestorOrEqual(names[i], names[j]), $"Whether {FuzzAssert.Format(names[i])} is above {FuzzAssert.Format(names[j])} must agree with their labels");
                FuzzAssert.True(!isAncestorOrEqual || comparison <= 0, "A name must come before the names below it");
                FuzzAssert.Equal(EqualsIgnoreAsciiCase(wireNames[i], wireNames[j]), comparison is 0, $"{FuzzAssert.Format(names[i])} and {FuzzAssert.Format(names[j])} must compare equal exactly when their wire names are equal ignoring ASCII case");
                for (var k = 0; k < count; k++)
                {
                    if (comparison <= 0 && DnsNameComparer.Compare(names[j], names[k]) <= 0)
                    {
                        FuzzAssert.True(DnsNameComparer.Compare(names[i], names[k]) <= 0, "The canonical order must be transitive");
                    }
                }
            }
        }
    }

    private static bool EqualsIgnoreAsciiCase(byte[] left, byte[] right)
    {
        if (left.Length != right.Length)
            return false;

        for (var i = 0; i < left.Length; i++)
        {
            if (ToLowerAscii(left[i]) != ToLowerAscii(right[i]))
                return false;
        }

        return true;
    }

    private static byte ToLowerAscii(byte value) => value is >= (byte)'A' and <= (byte)'Z' ? (byte)(value + ('a' - 'A')) : value;

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>A stream transport whose connection answers the query with the messages of the input, with the identifier of the query.</summary>
    private sealed class ScriptedStreamTransport(List<byte[]> messages) : IDnsTransport, IDnsStreamTransport
    {
        public Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DnsStreamConnection> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(new DnsStreamConnection(new ScriptedStream(messages), owner: null));

        public void Dispose()
        {
        }
    }

    private sealed class ScriptedStream(List<byte[]> messages) : Stream
    {
        private MemoryStream? _responses;
        private byte[] _query = [];

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_responses is null)
            {
                // The messages go after the query is written: they get its identifier, which the client chose at random
                _responses = new MemoryStream();
                foreach (var message in messages)
                {
                    var copy = message.ToArray();
                    if (copy.Length >= 2 && _query.Length >= 4)
                    {
                        copy[0] = _query[2];
                        copy[1] = _query[3];
                    }

                    _responses.Write([(byte)(copy.Length >> 8), (byte)copy.Length]);
                    _responses.Write(copy);
                }

                _responses.Position = 0;
            }

            return _responses.Read(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer) => _query = [.. _query, .. buffer];

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _responses?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
