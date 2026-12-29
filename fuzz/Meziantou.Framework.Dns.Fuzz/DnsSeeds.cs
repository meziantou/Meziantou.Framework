using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Meziantou.Framework.DnsServer.Protocol.Wire;
using Meziantou.Framework.Fuzzing;
using ClientCanonicalizer = Meziantou.Framework.DnsClient.Internal.DnssecCanonicalizer;
using ClientDecoder = Meziantou.Framework.DnsClient.Protocol.DnsMessageEncoder;
using ClientRecords = Meziantou.Framework.DnsClient.Response.Records;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;

namespace Meziantou.Framework.DnsFuzz;

/// <summary>
/// The seeds of the targets: messages with every record type the libraries parse, encoded with the server's encoder, the
/// edge cases of the wire format the unit tests cover (compression pointers, truncated messages, extended response codes),
/// and the filter lists and queried names of the DnsFilter unit tests.
/// </summary>
internal static partial class DnsSeeds
{
    // 2026-01-01T00:00:00Z, within the validity of the RRSIG records of the seeds
    private const uint SeedTime = 1_767_225_600;

    // Characters below 0x80 only: the tokens of a text dictionary are written as UTF-8
    public static byte[][] WireTokens { get; } =
    FuzzDictionary.Binary([
        "\u0000\u0001\u0000\u0001", "\u0000\u001C\u0000\u0001", "\u0000\u0005\u0000\u0001", "\u0000\u000F\u0000\u0001", "\u0000\u0010\u0000\u0001", "\u0000\u0006\u0000\u0001", "\u0000\u0002\u0000\u0001", "\u0000\u000C\u0000\u0001",
        "\u0000!", "\u0000#", "\u0000)", "\u0000+", "\u0000.", "\u0000/", "\u00000", "\u00002", "\u00003", "\u00004", "\u0000,", "\u0000@", "\u0000A",
        "\u0000\u001D", "\u0000\u000D", "\u0000\u0011", "\u0000'", "\u0000;", "\u0000<", "\u0001\u0000", "\u0001\u0001", "\u0000ÿ", "\u0000\u0003", "\u0000\u0004",
        "\u0000\u0000)\u0010\u0000\u0000\u0000\u0000\u0000\u0000\u0000", "\u0000\u0000)\u0004\u0000\u0001\u0000\u0000\u0000\u0000\u0000", "\u0000\u0000\u0000\u0000",
        "\u0007example\u0003com\u0000", "\u0003www", "\u0003com\u0000", "\u0001*", "\u0000", "\u0001\u0000\u0000\u0001\u0000\u0000\u0000\u0000\u0000\u0000", "\u0001\u0000\u0000\u0001\u0000\u0000\u0000\u0000\u0000\u0001",
        "\u0001\u0003\u0008", "\u0001\u0003\u000D", "\u0001\u0001\u0000\u0000", "\u0002h2", "\u0005issue",
    ]);

    // The tokens of TSIG records, cookies and zone transfers
    public static byte[][] TransferTokens { get; } =
    [
        .. WireTokens,
        .. FuzzDictionary.Binary(
            "\u000Bhmac-sha256\u0000", "\u0009hmac-sha1\u0000", "\u0008hmac-md5\u0007sig-alg\u0003reg\u0003int\u0000", "\u0008tsig-key\u0000", "\u0001,",
            "\u0000\u0006\u0000\u0001", "\u0000\n\u0000\u0008", "\u0000\n\u0000\u0010", "\u0000\n\u0000\u0018", "\u0000\u0000\u0000\u0001",
            "\u0000\u0000\u0000\u0002"),
    ];

    // The labels of DNS-SD names, and labels holding the bytes the presentation format escapes
    public static byte[][] ProxyTokens { get; } =
    [.. WireTokens, .. FuzzDictionary.Binary("\u0004_ipp\u0004_tcp\u0005local\u0000", "\u0001 ", "\u0001\\", "\u0001.", "\u0001\u0000", "\u0003a b", "\u0003a\\b", "\u0003a.b")];

    // The names of the configuration of the handler
    public static byte[][] ProxyHandlerTokens { get; } =
    [.. ProxyTokens, .. FuzzDictionary.Binary("\u0007blocked\u0007example\u0000", "\u0001x\u0007blocked\u0007example\u0000", "\u0002x\\\u0007blocked\u0007example\u0000", "\u0006custom\u0007example\u0000", "\u0000=")];

    public static IReadOnlyList<string> FilterTokens { get; } =
    [
        "||", "^", "@@", "$", ",", "|", "~", "*", "/", "\\", "#", "!", "[Adblock Plus 2.0]", "0.0.0.0 ", "127.0.0.1 ", "::1 ", "\n", "\r\n", "\t", "'", "\"",
        "important", "badfilter", "dnstype=", "denyallow=", "dnsrewrite=", "client=", "ctag=", "NOERROR", "NXDOMAIN", "REFUSED", "SERVFAIL", ";A;", ";AAAA;", ";CNAME;", ";TXT;", "TYPE65",
        "example.com", "ads.", "xn--", "localhost", "192.168.0.0/24", "2001:db8::/32", "device_pc", "user_child", "(?:", ")", "[a-z]", "\\d+", "\\.", "^(", "$/", ".*", "+", "?", "{2,}",
        "[]", "[^]", "\\c[", "-[",
    ];

    // The steps of the name compression target, the labels of the seeds, and the non-ASCII characters whose case
    // mapping gives an ASCII letter (long s, Kelvin sign, dotless i, dotted capital I)
    public static IReadOnlyList<string> NameTokens { get; } =
    [
        "\n", "=", "#", ".", "..", "www", "WWW", "example", "Example", "com", "COM", "net", "org", "mail", "a", "b", "c", "*",
        "ſ", "K", "ı", "İ", new string('a', 63), new string('a', 64),
    ];

    public static IEnumerable<(string Name, byte[] Data)> GetNameCompressionSeeds()
    {
        static (string Name, byte[] Data) Seed(string name, params string[] steps) => FuzzSeed.FromText(name, string.Join('\n', steps));

        yield return Seed("same-name-other-case", "www.example.com", "WWW.Example.COM");
        yield return Seed("pointer-chain", "example.com", "www.example.com", "mail.www.example.com", "a.MAIL.www.Example.com", "WWW.example.com", "b.mail.WWW.example.COM");
        yield return Seed("after-max-pointer-offset", "example.com", "#" + new string('x', 64), "www.example.com", "www.example.com", "EXAMPLE.com");
        yield return Seed("many-suffixes", [.. Enumerable.Range(0, 100).Select(i => $"name{i}.sub{i % 7}.example.com"), .. Enumerable.Range(0, 100).Reverse().Select(i => $"NAME{i}.Sub{i % 7}.example.com")]);
        yield return Seed("near-matches", "example.com", "example.co", "example.comm", "a.b.c", "a.b", "b.c", "x.a.b");
        yield return Seed("trailing-dots", "a.b..", "x.b..", "y.b", "a.b", "a.B..", "b.", ".", "");
        yield return Seed("trailing-dots-before-root-labels", "a..", "", "", "x.a...", "x.a..");
        yield return Seed("non-ascii-long-s", "s.example.com", "ſ.example.com");
        yield return Seed("non-ascii-kelvin", "k.example.com", "K.example.com");
        yield return Seed("non-ascii-dotless-i", "i.example.com", "ı.example.com");
        yield return Seed("non-ascii-dotted-i", "I.example.com", "İ.example.com");
        yield return Seed("uncompressed", "example.com", "=www.example.com", "www.example.com", "=WWW.example.com");
        yield return Seed("empty-label", "example.com", "a..example.com");
        yield return Seed("long-label", "example.com", new string('a', 64) + ".example.com");
        yield return Seed("too-long-before-pointer", "example.com", string.Join('.', Enumerable.Repeat(new string('a', 63), 4)) + ".example.com");
        yield return Seed("longest-name-with-pointer", "com", string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 59)) + ".com");
        yield return Seed("too-long-with-pointer", "com", string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 60)) + ".com");
        yield return Seed("root", ".", "", "com", ".");
    }

    public static IEnumerable<(string Name, byte[] Data)> GetMessageSeeds() =>WithPrefix(GetMessages(), [0], [1], [3]);

    public static IEnumerable<(string Name, byte[] Data)> GetRequestSeeds()
    {
        foreach (var (name, message) in GetMessages())
        {
            yield return ("udp-default-" + name, [0, 0x00, .. message]);
            yield return ("tcp-answer-" + name, [1, 0x01, .. message]);
            yield return ("udp-echo-" + name, [0, 0x0A, .. message]);
            yield return ("udp-large-" + name, [0, 0x03, .. message]);
            yield return ("https-noformerr-" + name, [3, 0x05, .. message]);
        }

        // Many records with the long name of the question
        var longName = new DnsMessage { Id = 6 };
        longName.Questions.Add(new DnsQuestion(string.Join('.', Enumerable.Repeat(new string('a', 62), 4)), DnsQueryType.A));
        byte[] longNames = [1, 0x01, .. DnsMessageEncoder.EncodeResponse(longName), .. Enumerable.Repeat<byte[]>([0xC0, 12, 0, 10, 0, 1, 0, 0, 0, 0, 0, 0], 300).SelectMany(record => record)];
        longNames[2 + 10] = 300 >> 8;
        longNames[2 + 11] = 300 & 0xFF;
        yield return ("tcp-answer-compressed-long-names", longNames);
    }

    /// <summary>Each message alone, then 8 of them, whole and cut, with the client that reads the responses and the one that is gone.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetTcpSeeds()
    {
        static byte[] Prefix(byte[] message) => [(byte)(message.Length >> 8), (byte)message.Length, .. message];

        foreach (var (name, message) in GetMessages())
        {
            yield return ("one-" + name, [255, 0, .. Prefix(message)]);
        }

        byte[] messages = [.. GetMessages().Take(8).SelectMany(item => Prefix(item.Message))];
        yield return ("pipelined", [255, 0, .. messages]);
        yield return ("pipelined-asynchronous", [255, 2, .. messages]);
        yield return ("pipelined-small-segments", [2, 2, .. messages]);
        yield return ("pipelined-cut", [16, 0, .. messages[..^5]]);
        yield return ("pipelined-client-gone", [255, 1, .. messages]);
        yield return ("pipelined-asynchronous-client-gone", [255, 3, .. messages]);
        yield return ("empty-messages", [255, 0, 0, 0, 0, 0, .. messages]);
        yield return ("nothing", [0, 0]);
    }

    public static IEnumerable<(string Name, byte[] Data)> GetDnsOverHttpsSeeds()
    {
        foreach (var (name, message) in GetMessages())
        {
            yield return ("post-answer-" + name, [0x18, .. message]);
            yield return ("post-parameters-default-" + name, [0x01, .. message]);
            yield return ("post-json-" + name, [0x02, .. message]);
            yield return ("get-base64url-large-" + name, [0x24, .. message]);
            yield return ("get-parameter-answer-" + name, [0x15, .. FuzzText.Encode(Base64Url.EncodeToString(message))]);
        }

        yield return ("get-without-parameter", [0x06]);
        yield return ("get-empty-parameter", [0x07]);
    }

    public static IEnumerable<(string Name, byte[] Data)> GetResponseSeeds() => WithPrefix(GetMessages(), [0], [3], [4]);

    /// <summary>The messages, each cut after 12 bytes (the header), in the middle, near the end, and not cut.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetTruncatedResponseSeeds()
    {
        foreach (var (name, message) in GetMessages())
        {
            foreach (var length in new[] { 12, message.Length / 2, message.Length - 3, message.Length })
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"{name}-{length}"), [(byte)(length >> 8), (byte)length, .. message]);
            }
        }
    }

    /// <summary>Names of the queries, with every TSIG algorithm and without a key.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetPaddingSeeds()
    {
        string[] names = ["", "com", "www.example.com", "a.very.long.name.with.many.labels." + new string('a', 63) + "." + new string('b', 63) + ".example.com"];
        for (byte algorithm = 0; algorithm < 6; algorithm++)
        {
            for (var i = 0; i < names.Length; i++)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"{algorithm}-{i}"), [algorithm, (byte)(i * 8), .. Encoding.ASCII.GetBytes(names[i])]);
            }
        }
    }

    /// <summary>The bytes a server sends for the queries 0x0100 to 0x0103: in order, in reverse order, twice, with an unknown identifier, cut.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetSharedConnectionSeeds()
    {
        static byte[] Messages(params byte[] ids) => [.. ids.SelectMany(id => (byte[])[0, 4, 1, id, 0x81, 0x80])];

        yield return ("in-order", [0, .. Messages(0, 1, 2, 3)]);
        yield return ("reverse", [1, .. Messages(3, 2, 1, 0)]);
        yield return ("one-missing", [3, .. Messages(0, 3, 1)]);
        yield return ("twice", [5, .. Messages(0, 0, 1)]);
        yield return ("unknown-id", [0, .. Messages(1, 9, 2)]);
        yield return ("cut", [2, .. Messages(1, 2)[..^3]]);
        yield return ("empty-message", [0, .. Messages(1), 0, 0, .. Messages(2)]);
        yield return ("nothing", [0]);
    }

    public static IEnumerable<(string Name, byte[] Data)> GetDifferentialSeeds() => WithPrefix(GetMessages(), Array.Empty<byte>());

    public static IEnumerable<(string Name, byte[] Data)> GetProxySeeds()
    {
        foreach (var seed in GetDifferentialSeeds())
        {
            yield return seed;
        }

        // DNS-SD answers whose instance label holds bytes the presentation format escapes: a space, a backslash, control
        // bytes (the \000 label of the NSEC "black lies"), 63 spaces (252 characters once escaped), and the labels the server
        // cannot represent: a dot and a byte above 0x7F
        (string Name, byte[] Label)[] labels =
        [
            ("space", "My Printer"u8.ToArray()),
            ("backslash", @"back\slash"u8.ToArray()),
            ("control", [0x00, 0x1F, 0x7F]),
            ("long-escaped", [.. Enumerable.Repeat((byte)' ', 63)]),
            ("dot", "My.Printer"u8.ToArray()),
            ("non-ascii", [(byte)'c', (byte)'a', (byte)'f', 0xE9]),
        ];

        foreach (var (name, label) in labels)
        {
            // <label>._ipp._tcp.local, the service name of the question being at offset 12
            byte[] instance = [(byte)label.Length, .. label, 0xC0, 0x0C];
            byte[] target = [(byte)label.Length, .. label, 7, .. "example"u8, 0];
            byte[] message =
            [
                0x12, 0x34, 0x81, 0x80, 0x00, 0x01, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00,
                4, .. "_ipp"u8, 4, .. "_tcp"u8, 5, .. "local"u8, 0, 0x00, 0x0C, 0x00, 0x01,
                0xC0, 0x0C, 0x00, 0x0C, 0x00, 0x01, 0x00, 0x00, 0x01, 0x2C, 0x00, (byte)instance.Length, .. instance,
                .. instance, 0x00, 0x21, 0x00, 0x01, 0x00, 0x00, 0x01, 0x2C, 0x00, (byte)(6 + target.Length), 0x00, 0x00, 0x00, 0x00, 0x02, 0x77, .. target,
            ];
            yield return ("dns-sd-" + name, message);
        }
    }

    /// <summary>The length of a query, the query, then the answer of the upstream server.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetProxyHandlerSeeds()
    {
        static byte[] Query(string name, DnsQueryType type, bool checkingDisabled = false, bool dnssecOk = false)
        {
            // The server library only writes responses, and the handler does not check the QR flag
            var query = new DnsMessage { Id = 0x1234, RecursionDesired = true, CheckingDisabled = checkingDisabled };
            query.Questions.Add(new DnsQuestion(name, type));
            if (dnssecOk)
            {
                query.EdnsOptions = new DnsEdnsOptions { UdpPayloadSize = 1232, DnssecOk = true };
            }

            return DnsMessageEncoder.EncodeResponse(query);
        }

        static byte[] Answer(DnsQueryType type, DnsResourceRecordData data)
        {
            var answer = new DnsMessage { IsResponse = true, RecursionAvailable = true };
            answer.Answers.Add(new DnsResourceRecord { Name = "www.example.com", Type = type, Class = DnsQueryClass.IN, TimeToLive = 300, Data = data });
            return DnsMessageEncoder.EncodeResponse(answer);
        }

        static (string Name, byte[] Data) Seed(string name, byte[] query, byte[] answer) => (name, [(byte)query.Length, .. query, .. answer]);

        var address = Answer(DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback });
        yield return Seed("forwarded", Query("www.example.com", DnsQueryType.A), address);
        yield return Seed("checking-disabled", Query("www.example.com", DnsQueryType.A, checkingDisabled: true, dnssecOk: true), address);
        yield return Seed("unknown-type", Query("www.example.com", (DnsQueryType)61), address);
        yield return Seed("blocked", Query("www.blocked.example", DnsQueryType.A), address);
        yield return Seed("blocked-unusual-label", Query("x=1.blocked.example", DnsQueryType.A), address);
        yield return Seed("blocked-backslash", Query(@"x\.blocked.example", DnsQueryType.A), address);
        yield return Seed("blocked-space", Query("a b.blocked.example", DnsQueryType.A), address);
        yield return Seed("custom-record", Query("custom.example", DnsQueryType.ANY), address);
        yield return Seed("alias", Query("www.example.com", DnsQueryType.A), Answer(DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = "cdn.blocked.example" }));
        yield return Seed("alias-https", Query("www.example.com", DnsQueryType.HTTPS), Answer(DnsQueryType.HTTPS, new DnsSvcbRecordData { Priority = 1, TargetName = "blocked.example" }));

        foreach (var count in new[] { 32, 33 })
        {
            var answer = new DnsMessage { IsResponse = true, RecursionAvailable = true };
            for (var i = 0; i < count; i++)
            {
                answer.Answers.Add(new DnsResourceRecord { Name = "www.example.com", Type = DnsQueryType.CNAME, Class = DnsQueryClass.IN, TimeToLive = 300, Data = new DnsCnameRecordData { CanonicalName = $"a{i}.example.net" } });
            }

            yield return Seed($"aliases-{count}", Query("www.example.com", DnsQueryType.A), DnsMessageEncoder.EncodeResponse(answer));
        }

        var query = Query("example.com", DnsQueryType.A, dnssecOk: true);
        foreach (var (name, message) in GetMessages())
        {
            yield return Seed("answer-" + name, query, message);
            if (message.Length <= byte.MaxValue)
            {
                yield return Seed("query-" + name, message, address);
            }
        }
    }

    public static IEnumerable<(string Name, byte[] Data)> GetRoundTripSeeds()
    {
        yield return ("empty", Array.Empty<byte>());
        yield return ("ascending", Enumerable.Range(0, 256).Select(value => (byte)value).ToArray());
        yield return ("descending", Enumerable.Range(0, 256).Select(value => (byte)(255 - value)).ToArray());
        yield return ("ones", Enumerable.Repeat((byte)0xFF, 512).ToArray());
        // Pseudo-random bytes (xorshift), so that the seeds do not change between runs
        var state = 0x9E3779B9u;
        for (var seed = 0; seed < 32; seed++)
        {
            var bytes = new byte[64 + (seed * 16)];
            for (var i = 0; i < bytes.Length; i++)
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                bytes[i] = (byte)state;
            }

            yield return (string.Create(CultureInfo.InvariantCulture, $"random-{seed}"), bytes);
        }
    }

    public static IEnumerable<(string Name, byte[] Data)> GetDnssecSeeds()
    {
        var root = CreateResponse(".", DnsQueryType.DNSKEY, [Record(".", DnsQueryType.DNSKEY, Dnskey(257, 13)), Record(".", DnsQueryType.RRSIG, Rrsig(DnsQueryType.DNSKEY, 13, 0, "."))]);
        var comDs = CreateResponse("com", DnsQueryType.DS, [Record("com", DnsQueryType.DS, Ds(13)), Record("com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.DS, 13, 1, "."))]);
        var comDnskey = CreateResponse("com", DnsQueryType.DNSKEY, [Record("com", DnsQueryType.DNSKEY, Dnskey(257, 13)), Record("com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.DNSKEY, 13, 1, "com"))]);
        var exampleDs = CreateResponse("example.com", DnsQueryType.DS, [Record("example.com", DnsQueryType.DS, Ds(13)), Record("example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.DS, 13, 2, "com"))]);
        var exampleDnskey = CreateResponse("example.com", DnsQueryType.DNSKEY, [Record("example.com", DnsQueryType.DNSKEY, Dnskey(257, 13)), Record("example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.DNSKEY, 13, 2, "example.com"))]);
        byte[][] chain = [root, comDs, comDnskey, exampleDs, exampleDnskey];

        var positive = CreateResponse("www.example.com", DnsQueryType.A, [Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }), Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 3, "example.com"))]);
        var cname = CreateResponse("alias.example.com", DnsQueryType.A,
        [
            Record("alias.example.com", DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = "www.example.com" }),
            Record("alias.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.CNAME, 13, 3, "example.com")),
            Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 3, "example.com")),
        ]);
        var wildcardName = CreateResponse("*.example.com", DnsQueryType.TXT, [Record("*.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["wildcard"] }), Record("*.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 2, "example.com"))]);
        var any = CreateResponse("www.example.com", DnsQueryType.ANY,
        [
            Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 3, "example.com")),
            Record("www.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["any"] }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 3, "example.com")),
        ]);
        var wildcard = CreateResponse("a.b.example.com", DnsQueryType.TXT, [Record("a.b.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["wildcard"] }), Record("a.b.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 2, "example.com"))], DnsResponseCode.NoError,
        [
            Record("a.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "c.example.com", TypeBitMaps = [DnsQueryType.TXT, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("a.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 3, "example.com")),
        ]);
        DnsResourceRecord[] nxdomainNsecAuthorities =
        [
            Record("example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "www.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.NS, DnsQueryType.SOA, DnsQueryType.RRSIG, DnsQueryType.NSEC, DnsQueryType.DNSKEY] }),
            Record("example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 2, "example.com")),
        ];
        var nxdomainNsec = CreateResponse("missing.example.com", DnsQueryType.A, [], DnsResponseCode.NameError, nxdomainNsecAuthorities);
        var nxdomainNsec3 = CreateResponse("missing.example.com", DnsQueryType.A, [], DnsResponseCode.NameError,
        [
            Record("0p9mhaveqvm6t7vbl5lop2u3t2rp3tom.example.com", DnsQueryType.NSEC3, new DnsNsec3RecordData { HashAlgorithm = 1, Iterations = 0, Salt = [], NextHashedOwnerName = new byte[20], TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG] }),
            Record("0p9mhaveqvm6t7vbl5lop2u3t2rp3tom.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
            Record("example.com", DnsQueryType.SOA, new DnsSoaRecordData { PrimaryNameServer = "ns.example.com", ResponsibleMailbox = "hostmaster.example.com", Serial = 1, Refresh = 3600, Retry = 600, Expire = 86400, Minimum = 300 }),
        ]);
        var nodata = CreateResponse("www.example.com", DnsQueryType.AAAA, [], DnsResponseCode.NoError,
        [
            Record("www.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "z.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 3, "example.com")),
        ]);
        var unsigned = CreateResponse("www.example.org", DnsQueryType.A, [Record("www.example.org", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.2") })]);
        var orgNoDs = CreateResponse("org", DnsQueryType.DS, [], DnsResponseCode.NoError,
        [
            Record("org", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "org.", TypeBitMaps = [DnsQueryType.NS, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("org", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 1, ".")),
        ]);

        // www.example.com is not a zone cut: the signed proof that it has no DS must not make an unsigned answer Insecure
        var wwwNoDs = CreateResponse("www.example.com", DnsQueryType.DS, [], DnsResponseCode.NoError,
        [
            Record("www.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "z.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 3, "example.com")),
        ]);
        var wwwNxDomainDs = CreateResponse("www.example.com", DnsQueryType.DS, [], DnsResponseCode.NameError,
        [
            Record("example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "z.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.NS, DnsQueryType.SOA, DnsQueryType.RRSIG, DnsQueryType.NSEC, DnsQueryType.DNSKEY] }),
            Record("example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 2, "example.com")),
        ]);
        var stripped = CreateResponse("www.example.com", DnsQueryType.A, [Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") })]);
        var nonApexSigner = CreateResponse("www.example.com", DnsQueryType.A, [Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }), Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 3, "www.example.com"))]);
        var nodataWithoutNsec = CreateResponse("www.example.com", DnsQueryType.MX, []);
        var nsec3Owner = Nsec3OwnerName("sub.example.com", "example.com");
        var nsec3Cut = CreateResponse("sub.example.com", DnsQueryType.DS, [], DnsResponseCode.NoError,
        [
            Record(nsec3Owner, DnsQueryType.NSEC3, new DnsNsec3RecordData { HashAlgorithm = 1, Iterations = 0, Salt = [], NextHashedOwnerName = [.. Enumerable.Repeat((byte)0xFF, 20)], TypeBitMaps = [DnsQueryType.NS] }),
            Record(nsec3Owner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
        ]);
        var underNsec3Cut = CreateResponse("host.sub.example.com", DnsQueryType.A, [Record("host.sub.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.3") })]);
        var extraOwner = CreateResponse("www.example.com", DnsQueryType.A,
        [
            Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 3, "example.com")),
            Record("evil.invalid", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("203.0.113.66") }),
        ]);
        var extraClass = CreateResponse("www.example.com", DnsQueryType.A,
        [
            Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 3, "example.com")),
            new DnsResourceRecord { Name = "www.example.com", Type = DnsQueryType.A, Class = DnsQueryClass.CH, TimeToLive = 3600, Data = new DnsARecordData { Address = IPAddress.Parse("203.0.113.67") } },
        ]);
        var nxdomainWithAnswer = CreateResponse("missing.example.com", DnsQueryType.A, [Record("missing.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("203.0.113.68") })], DnsResponseCode.NameError, nxdomainNsecAuthorities);

        // A signed DNAME with the unsigned CNAME a server synthesizes from it, and a CNAME to a name without the type
        var dname = CreateResponse("www.old.example.com", DnsQueryType.A,
        [
            Record("old.example.com", DnsQueryType.DNAME, new DnsDnameRecordData { Target = "example.com" }),
            Record("old.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.DNAME, 13, 3, "example.com")),
            Record("www.old.example.com", DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = "www.example.com" }),
            Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 3, "example.com")),
        ]);
        var cnameNoData = CreateResponse("alias.example.com", DnsQueryType.AAAA,
        [
            Record("alias.example.com", DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = "www.example.com" }),
            Record("alias.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.CNAME, 13, 3, "example.com")),
        ], DnsResponseCode.NoError,
        [
            Record("www.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "z.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 3, "example.com")),
        ]);
        var wildcardNoData = CreateResponse("host.wild.example.com", DnsQueryType.MX, [], DnsResponseCode.NoError,
        [
            Record("*.wild.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "z.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("*.wild.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 4, "example.com")),
        ]);

        // The signature of *.example.com replayed for x.a.example.com: the NSEC shows that a.example.com exists, so the
        // wildcard does not answer it. Then a wildcard answer and an NXDOMAIN proven with NSEC3.
        var wildcardBelowExistingName = CreateResponse("x.a.example.com", DnsQueryType.TXT, [Record("x.a.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["wildcard"] }), Record("x.a.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 2, "example.com"))], DnsResponseCode.NoError,
        [
            Record("a.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "b.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("a.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 3, "example.com")),
        ]);
        var nsec3CoverAllOwner = Nsec3OwnerName(new byte[20], "example.com");
        var nsec3CoverAll = new DnsNsec3RecordData { HashAlgorithm = 1, Iterations = 0, Salt = [], NextHashedOwnerName = [.. Enumerable.Repeat((byte)0xFF, 20)], TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG] };
        var wildcardNsec3 = CreateResponse("a.b.example.com", DnsQueryType.TXT, [Record("a.b.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["wildcard"] }), Record("a.b.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 2, "example.com"))], DnsResponseCode.NoError,
        [
            Record(nsec3CoverAllOwner, DnsQueryType.NSEC3, nsec3CoverAll),
            Record(nsec3CoverAllOwner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
        ]);

        // The signature of *.example.com replayed for www.example.com without the proof that the name does not exist, then
        // with one more RRSIG that covers all the labels of the name and does not verify: it must not hide the wildcard
        // signature. Then an RRSIG whose Labels field is greater than the label count of its owner name.
        var wildcardWithoutDenial = CreateResponse("www.example.com", DnsQueryType.TXT, [Record("www.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["wildcard"] }), Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 2, "example.com"))]);
        var wildcardWithoutDenialExtraRrsig = CreateResponse("www.example.com", DnsQueryType.TXT,
        [
            Record("www.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["wildcard"] }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 2, "example.com")),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 3, "example.org")),
        ]);
        // The NSEC record of *.wild.example.com signed with the Labels field RFC 4034 gives it (the * label does not count),
        // then the NSEC record of *.example.com and its RRSIG moved to www.example.com to deny its A record
        var wildcardNoDataRfcLabels = CreateResponse("host.wild.example.com", DnsQueryType.MX, [], DnsResponseCode.NoError,
        [
            Record("*.wild.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "z.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("*.wild.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 3, "example.com")),
        ]);
        var movedWildcardNsec = CreateResponse("www.example.com", DnsQueryType.A, [], DnsResponseCode.NoError,
        [
            Record("www.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "host.example.com", TypeBitMaps = [DnsQueryType.TXT, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 2, "example.com")),
        ]);
        var labelsAboveOwner = CreateResponse("www.example.com", DnsQueryType.A, [Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }), Record("www.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 4, "example.com"))]);

        var apexNsec3Owner = Nsec3OwnerName("example.com", "example.com");
        var nxdomainNsec3ClosestEncloser = CreateResponse("x.a.example.com", DnsQueryType.A, [], DnsResponseCode.NameError,
        [
            Record(apexNsec3Owner, DnsQueryType.NSEC3, new DnsNsec3RecordData { HashAlgorithm = 1, Iterations = 0, Salt = [], NextHashedOwnerName = [.. Enumerable.Repeat((byte)0xFF, 20)], TypeBitMaps = [DnsQueryType.NS, DnsQueryType.SOA, DnsQueryType.RRSIG, DnsQueryType.DNSKEY, DnsQueryType.NSEC3PARAM] }),
            Record(apexNsec3Owner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
            Record(nsec3CoverAllOwner, DnsQueryType.NSEC3, nsec3CoverAll),
            Record(nsec3CoverAllOwner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
        ]);

        // The NSEC and NSEC3 records of the delegation sub.example.com and of the DNAME old.example.com, used to deny names
        // below them or a type at the delegation, then the NSEC record of *.example.com used to deny a name it answers
        DnsResourceRecord[] delegationNsec =
        [
            Record("sub.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "t.example.com", TypeBitMaps = [DnsQueryType.NS, DnsQueryType.DS, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("sub.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 3, "example.com")),
        ];
        var nxdomainBelowDelegationNsec = CreateResponse("www.sub.example.com", DnsQueryType.A, [], DnsResponseCode.NameError, delegationNsec);
        var nodataAtDelegationNsec = CreateResponse("sub.example.com", DnsQueryType.A, [], DnsResponseCode.NoError, delegationNsec);
        var nxdomainBelowDnameNsec = CreateResponse("missing.old.example.com", DnsQueryType.A, [], DnsResponseCode.NameError,
        [
            Record("old.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "p.example.com", TypeBitMaps = [DnsQueryType.DNAME, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("old.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 3, "example.com")),
        ]);
        var nxdomainBelowDelegationNsec3 = CreateResponse("www.sub.example.com", DnsQueryType.A, [], DnsResponseCode.NameError,
        [
            Record(nsec3Owner, DnsQueryType.NSEC3, new DnsNsec3RecordData { HashAlgorithm = 1, Iterations = 0, Salt = [], NextHashedOwnerName = [.. Enumerable.Repeat((byte)0xFF, 20)], TypeBitMaps = [DnsQueryType.NS, DnsQueryType.DS, DnsQueryType.RRSIG] }),
            Record(nsec3Owner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
            Record(nsec3CoverAllOwner, DnsQueryType.NSEC3, nsec3CoverAll),
            Record(nsec3CoverAllOwner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
        ]);
        var nxdomainExistingWildcardNsec = CreateResponse("foo.example.com", DnsQueryType.A, [], DnsResponseCode.NameError,
        [
            Record("*.example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "host.example.com", TypeBitMaps = [DnsQueryType.TXT, DnsQueryType.RRSIG, DnsQueryType.NSEC] }),
            Record("*.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 2, "example.com")),
        ]);

        // sub.example.com is a signed zone with a wildcard: the proof of its wildcard answer comes from its own NSEC3 chain,
        // not from the one of the parent zone, which covers every hash
        var subDs = CreateResponse("sub.example.com", DnsQueryType.DS, [Record("sub.example.com", DnsQueryType.DS, Ds(13)), Record("sub.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.DS, 13, 3, "example.com"))]);
        var subDnskey = CreateResponse("sub.example.com", DnsQueryType.DNSKEY, [Record("sub.example.com", DnsQueryType.DNSKEY, Dnskey(257, 13)), Record("sub.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.DNSKEY, 13, 3, "sub.example.com"))]);
        DnsResourceRecord[] subWildcardAnswer =
        [
            Record("www.sub.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["wildcard"] }),
            Record("www.sub.example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.TXT, 13, 3, "sub.example.com")),
        ];
        var subNsec3CoverAllOwner = Nsec3OwnerName(new byte[20], "sub.example.com");
        var wildcardChildZoneNsec3 = CreateResponse("www.sub.example.com", DnsQueryType.TXT, subWildcardAnswer, DnsResponseCode.NoError,
        [
            Record(subNsec3CoverAllOwner, DnsQueryType.NSEC3, nsec3CoverAll),
            Record(subNsec3CoverAllOwner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 4, "sub.example.com")),
        ]);
        var wildcardChildZoneParentNsec3 = CreateResponse("www.sub.example.com", DnsQueryType.TXT, subWildcardAnswer, DnsResponseCode.NoError,
        [
            Record(nsec3CoverAllOwner, DnsQueryType.NSEC3, nsec3CoverAll),
            Record(nsec3CoverAllOwner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
        ]);

        // The apex NSEC3 record of sub.example.com is not the closest encloser proof of a name that only the NSEC3 records of
        // the parent zone cover
        var subApexNsec3Owner = Nsec3OwnerName("sub.example.com", "sub.example.com");
        DnsResourceRecord[] subApexNsec3 =
        [
            Record(subApexNsec3Owner, DnsQueryType.NSEC3, new DnsNsec3RecordData { HashAlgorithm = 1, Iterations = 0, Salt = [], NextHashedOwnerName = [.. Enumerable.Repeat((byte)0xFF, 20)], TypeBitMaps = [DnsQueryType.NS, DnsQueryType.SOA, DnsQueryType.RRSIG, DnsQueryType.DNSKEY, DnsQueryType.NSEC3PARAM] }),
            Record(subApexNsec3Owner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 4, "sub.example.com")),
        ];
        DnsResourceRecord[] parentNsec3 =
        [
            Record(nsec3CoverAllOwner, DnsQueryType.NSEC3, nsec3CoverAll),
            Record(nsec3CoverAllOwner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
        ];
        DnsResourceRecord[] subNsec3 =
        [
            Record(subNsec3CoverAllOwner, DnsQueryType.NSEC3, nsec3CoverAll),
            Record(subNsec3CoverAllOwner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 4, "sub.example.com")),
        ];
        var nxdomainNsec3TwoZones = CreateResponse("x.a.sub.example.com", DnsQueryType.A, [], DnsResponseCode.NameError, [.. subApexNsec3, .. parentNsec3]);
        var nxdomainNsec3ChildZone = CreateResponse("x.a.sub.example.com", DnsQueryType.A, [], DnsResponseCode.NameError, [.. subApexNsec3, .. subNsec3, .. parentNsec3]);

        // ent.example.com has no record, but a.ent.example.com exists
        var emptyNonTerminal = CreateResponse("ent.example.com", DnsQueryType.A, [], DnsResponseCode.NoError,
        [
            Record("example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "a.ent.example.com", TypeBitMaps = [DnsQueryType.NS, DnsQueryType.SOA, DnsQueryType.RRSIG, DnsQueryType.NSEC, DnsQueryType.DNSKEY] }),
            Record("example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC, 13, 2, "example.com")),
        ]);

        // The NSEC3 record of the queried name, which proves the NODATA only with known flags and few iterations
        var nsec3NoDataOwner = Nsec3OwnerName("www.example.com", "example.com");
        byte[] CreateNsec3NoData(byte flags, ushort iterations) => CreateResponse("www.example.com", DnsQueryType.AAAA, [], DnsResponseCode.NoError,
        [
            Record(nsec3NoDataOwner, DnsQueryType.NSEC3, new DnsNsec3RecordData { HashAlgorithm = 1, Flags = flags, Iterations = iterations, Salt = [], NextHashedOwnerName = [.. Enumerable.Repeat((byte)0xFF, 20)], TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG] }),
            Record(nsec3NoDataOwner, DnsQueryType.RRSIG, Rrsig(DnsQueryType.NSEC3, 13, 3, "example.com")),
        ]);

        yield return Dnssec("positive", positive, chain);
        yield return Dnssec("cname", cname, chain);
        yield return Dnssec("wildcard", wildcard, chain);
        yield return Dnssec("wildcard-name", wildcardName, chain);
        yield return Dnssec("any", any, chain);
        yield return Dnssec("nxdomain-nsec", nxdomainNsec, chain);
        yield return Dnssec("nxdomain-nsec3", nxdomainNsec3, chain);
        yield return Dnssec("nodata", nodata, chain);
        yield return Dnssec("unsigned", unsigned, [root, orgNoDs]);
        yield return Dnssec("truncated", [.. positive[..2], (byte)(positive[2] | 0x02), .. positive[3..]], chain);
        yield return Dnssec("stripped-nodata-not-a-cut", stripped, [.. chain, wwwNoDs]);
        yield return Dnssec("stripped-nxdomain-not-a-cut", stripped, [.. chain, wwwNxDomainDs]);
        yield return Dnssec("non-apex-signer", nonApexSigner, [.. chain, wwwNoDs]);
        yield return Dnssec("nodata-without-nsec", nodataWithoutNsec, [.. chain, wwwNoDs]);
        yield return Dnssec("nsec3-unsigned-delegation", underNsec3Cut, [.. chain, nsec3Cut]);
        yield return Dnssec("extra-owner", extraOwner, chain);
        yield return Dnssec("extra-class", extraClass, chain);
        yield return Dnssec("nxdomain-with-answer", nxdomainWithAnswer, chain);
        yield return Dnssec("dname", dname, chain);
        yield return Dnssec("cname-nodata", cnameNoData, chain);
        yield return Dnssec("wildcard-nodata", wildcardNoData, chain);
        yield return Dnssec("wildcard-below-existing-name", wildcardBelowExistingName, chain);
        yield return Dnssec("wildcard-nsec3", wildcardNsec3, chain);
        yield return Dnssec("nxdomain-nsec3-closest-encloser", nxdomainNsec3ClosestEncloser, chain);
        yield return Dnssec("wildcard-without-denial", wildcardWithoutDenial, chain);
        yield return Dnssec("wildcard-without-denial-extra-rrsig", wildcardWithoutDenialExtraRrsig, chain);
        yield return Dnssec("rrsig-labels-above-owner", labelsAboveOwner, chain);
        yield return Dnssec("wildcard-nodata-rfc-labels", wildcardNoDataRfcLabels, chain);
        yield return Dnssec("nodata-moved-wildcard-nsec", movedWildcardNsec, chain);
        yield return Dnssec("nxdomain-below-delegation-nsec", nxdomainBelowDelegationNsec, chain);
        yield return Dnssec("nodata-at-delegation-nsec", nodataAtDelegationNsec, chain);
        yield return Dnssec("nxdomain-below-dname-nsec", nxdomainBelowDnameNsec, chain);
        yield return Dnssec("nxdomain-below-delegation-nsec3", nxdomainBelowDelegationNsec3, chain);
        yield return Dnssec("nxdomain-existing-wildcard-nsec", nxdomainExistingWildcardNsec, chain);
        yield return Dnssec("wildcard-child-zone-nsec3", wildcardChildZoneNsec3, [.. chain, subDs, subDnskey]);
        yield return Dnssec("wildcard-child-zone-parent-nsec3", wildcardChildZoneParentNsec3, [.. chain, subDs, subDnskey]);
        yield return Dnssec("nxdomain-nsec3-two-zones", nxdomainNsec3TwoZones, [.. chain, subDs, subDnskey]);
        yield return Dnssec("nxdomain-nsec3-child-zone", nxdomainNsec3ChildZone, [.. chain, subDs, subDnskey]);
        yield return Dnssec("nodata-empty-non-terminal", emptyNonTerminal, chain);
        yield return Dnssec("nodata-nsec3", CreateNsec3NoData(flags: 0, iterations: 0), chain);
        yield return Dnssec("nodata-nsec3-unknown-flag", CreateNsec3NoData(flags: 0x80, iterations: 0), chain);
        yield return Dnssec("nodata-nsec3-iterations", CreateNsec3NoData(flags: 0, iterations: 51), [.. chain, CreateNsec3NoData(flags: 0, iterations: 51)]);
    }

    public static IEnumerable<(string Name, byte[] Data)> GetFilterListSeeds()
    {
        var index = 0;
        foreach (var text in GetFilterTestLiterals().Select(literal => literal.Value).Distinct(StringComparer.Ordinal))
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"auto-{index}"), [(byte)DnsFilter.DnsFilterListFormat.AutoDetect], text);
            if (text.AsSpan().IndexOfAny("|$@^*/") >= 0)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"adblock-{index}"), [(byte)DnsFilter.DnsFilterListFormat.AdBlock], text);
            }

            index++;
        }
    }

    /// <summary>A seed for each test of the engine: the lists it loads, then the names it evaluates.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetFilterEngineSeeds()
    {
        var source = FuzzResources.ReadText(typeof(DnsSeeds).Assembly, "DnsFilterEngineTests.cs");
        var index = 0;
        foreach (var test in TestMethodRegex().Split(source))
        {
            var lists = new List<string>();
            var queries = new List<(string Domain, ushort Type)>();
            foreach (var literal in CSharpStringLiterals.Extract(test))
            {
                var before = test[..literal.Start].TrimEnd();
                var after = test[literal.End..];
                if (before.EndsWith("AddFromList(", StringComparison.Ordinal))
                {
                    lists.Add(literal.Value);
                }
                else if (before.EndsWith("Evaluate(", StringComparison.Ordinal))
                {
                    var type = QueryTypeRegex().Match(after) is { Success: true } match && Enum.TryParse<DnsFilter.DnsFilterQueryType>(match.Groups["type"].Value, ignoreCase: false, out var parsed) ? (ushort)parsed : (ushort)DnsFilter.DnsFilterQueryType.A;
                    queries.Add((literal.Value, type));
                }
            }

            if (lists.Count is 0 || queries.Count is 0)
                continue;

            var data = new List<byte> { (byte)DnsFilter.DnsFilterListFormat.AutoDetect };
            data.AddRange(FuzzText.Encode(string.Join('\n', lists)));
            for (var i = 0; i < queries.Count; i++)
            {
                data.Add(0);
                data.Add((byte)(queries[i].Type >> 8));
                data.Add((byte)queries[i].Type);
                data.Add((byte)i);
                data.AddRange(FuzzText.Encode(queries[i].Domain));
            }

            yield return (string.Create(CultureInfo.InvariantCulture, $"test-{index++}"), data.ToArray());
        }
    }

    private static IEnumerable<CSharpStringLiterals.Literal> GetFilterTestLiterals()
    {
        return CSharpStringLiterals.Extract(FuzzResources.ReadText(typeof(DnsSeeds).Assembly, "DnsFilterListReaderTests.cs"))
            .Concat(CSharpStringLiterals.Extract(FuzzResources.ReadText(typeof(DnsSeeds).Assembly, "DnsFilterEngineTests.cs")));
    }

    /// <summary>The examples of RFC 8080 section 6 (with the signatures of erratum 4935), verified and signed again.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetEdDsaSeeds()
    {
        (byte Algorithm, string PrivateKey, string PublicKey, ushort KeyTag, string Signature)[] examples =
        [
            (15, "ODIyNjAzODQ2MjgwODAxMjI2NDUxOTAyMDQxNDIyNjI=", "l02Woi0iS8Aa25FQkUd9RMzZHJpBoRQwAQEX1SxZJA4=", 3613, "oL9krJun7xfBOIWcGHi7mag5/hdZrKWw15jPGrHpjQeRAvTdszaPD+QLs3fx8A4M3e23mRZ9VrbpMngwcrqNAg=="),
            (15, "DSSF3o0s0f+ElWzj9E/Osxw8hLpk55chkmx0LYN5WiY=", "zPnZ/QwEe7S8C5SPz2OfS5RR40ATk2/rYnE9xHIEijs=", 35217, "zXQ0bkYgQTEFyfLyi9QoiY6D8ZdYo4wyUhVioYZXFdT410QPRITQSqJSnzQoSm5poJ7gD7AQR0O7KuI5k2pcBg=="),
            (16, "xZ+5Cgm463xugtkY5B0Jx6erFTXp13rYegst0qRtNsOYnaVpMx0Z/c5EiA9x8wWbDDct/U3FhYWA", "3kgROaDjrh0H2iuixWBrc8g2EpBBLCdGzHmn+G2MpTPhpj/OiBVHHSfPodx1FYYUcJKm1MDpJtIA", 9713, "3cPAHkmlnxcDHMyg7vFC34l0blBhuG1qpwLmjInI8w1CMB29FkEAIJUA0amxWndkmnBZ6SKiwZSAxGILn/NBtOXft0+Gj7FSvOKxE/07+4RQvE581N3Aj/JtIyaiYVdnYtyMWbSNyGEY2213WKsJlwEA"),
            (16, "WEykD3ht3MHkU8iH4uVOLz8JLwtRBSqiBoM6fF72+Mrp/u5gjxuB1DV6NnPO2BlZdz4hdSTkOdOA", "kkreGWoccSDmUBGAe7+zsbG6ZAFQp+syPmYUurBRQc3tDjeMCJcVMRDmgcNLp5HlHAMy12VoISsA", 38353, "E1/oLjSGIbmLny/4fcgM1z4oL6aqo+izT3urCyHyvEp4Sp8Syg1eI+lJ57CSnZqjJP41O/9l4m0AsQ4f7qI1gVnML8vWWiyW2KXhT9kuAICUSxv5OWbf81Rq7Yu60npabODB0QFPb/rkW3kUZmQ0YQUA"),
        ];

        // Points that are not on the curves
        yield return ("ecdsa-p256-invalid-key", [4, .. new byte[63], 1, .. new byte[64], 1, 2, 3]);
        yield return ("ecdsa-p384-invalid-key", [5, .. new byte[95], 1, .. new byte[96], 1, 2, 3]);

        var index = 0;
        foreach (var example in examples)
        {
            var mx = new ClientRecords.DnsMxRecord { Name = "example.com", RecordType = Meziantou.Framework.DnsClient.Query.DnsQueryType.MX, RecordClass = Meziantou.Framework.DnsClient.Query.DnsQueryClass.IN, TimeToLive = 3600, Preference = 10, Exchange = "mail.example.com" };
            var rrsig = new ClientRecords.DnsRrsigRecord
            {
                Name = "example.com",
                RecordType = Meziantou.Framework.DnsClient.Query.DnsQueryType.RRSIG,
                RecordClass = Meziantou.Framework.DnsClient.Query.DnsQueryClass.IN,
                TimeToLive = 3600,
                TypeCovered = Meziantou.Framework.DnsClient.Query.DnsQueryType.MX,
                Algorithm = example.Algorithm,
                Labels = 2,
                OriginalTtl = 3600,
                SignatureExpiration = 1440021600,
                SignatureInception = 1438207200,
                KeyTag = example.KeyTag,
                SignerName = "example.com",
                Signature = Convert.FromBase64String(example.Signature),
            };
            var signedData = ClientCanonicalizer.GetSignedData([mx], rrsig);
            var selector = example.Algorithm is 15 ? (byte)0 : (byte)1;
            yield return (string.Create(CultureInfo.InvariantCulture, $"rfc8080-verify-{index}"), [selector, .. Convert.FromBase64String(example.PublicKey), .. rrsig.Signature, .. signedData]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"rfc8080-sign-{index}"), [(byte)(selector | 2), (byte)index, .. Convert.FromBase64String(example.PrivateKey), .. signedData]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"rfc8080-sign-empty-{index}"), [(byte)(selector | 2), 0x55, .. Convert.FromBase64String(example.PrivateKey)]);
            index++;
        }
    }

    /// <summary>The responses of the unit tests: the zone transfer dnspython signed (without its TSIG records), and messages with every record type.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetTsigSeeds()
    {
        byte[][] transfer = [.. GetDnspythonTransfer().Select(RemoveTsigRecord)];
        for (byte algorithm = 0; algorithm < 5; algorithm++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"dnspython-axfr-{algorithm}"), [algorithm, 0, 7, .. LengthPrefixed(transfer)]);
        }

        yield return ("dnspython-axfr-unsigned-middle", [0, 0b10, 40, .. LengthPrefixed(transfer)]);
        yield return ("dnspython-axfr-signed", [0, 0, 0, .. LengthPrefixed(GetDnspythonTransfer())]);
        foreach (var (name, message) in GetMessages())
        {
            yield return ("message-" + name, [3, 0, 13, .. LengthPrefixed([message])]);
        }
    }

    /// <summary>The zone transfers of the unit tests: AXFR in three messages, IXFR with differences, IXFR up to date, refused.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetZoneTransferSeeds()
    {
        var soa1 = Record("example.com", DnsQueryType.SOA, Soa(1));
        var soa2 = Record("example.com", DnsQueryType.SOA, Soa(2));
        var oldAddress = Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.10") });
        var newAddress = Record("www.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.11") });
        var ns = Record("example.com", DnsQueryType.NS, new DnsNsRecordData { NameServer = "ns.example.com" });

        yield return TransferSeed("axfr", serial: null,
        [
            TransferMessage(DnsQueryType.AXFR, [soa2, ns]),
            TransferMessage(question: null, [newAddress]),
            TransferMessage(question: null, [soa2]),
        ]);
        yield return TransferSeed("axfr-single-message", serial: null, [TransferMessage(DnsQueryType.AXFR, [soa2, ns, newAddress, soa2])]);
        yield return TransferSeed("axfr-empty-zone", serial: null, [TransferMessage(DnsQueryType.AXFR, [soa2, soa2])]);
        yield return TransferSeed("axfr-refused", serial: null, [TransferMessage(DnsQueryType.AXFR, [], DnsResponseCode.Refused)]);
        yield return TransferSeed("axfr-truncated", serial: null, [TransferMessage(DnsQueryType.AXFR, [soa2, ns])]);
        yield return TransferSeed("ixfr", serial: 1,
        [
            TransferMessage(DnsQueryType.IXFR, [soa2]),
            TransferMessage(question: null, [soa1, oldAddress, soa2, newAddress, soa2]),
        ]);
        yield return TransferSeed("ixfr-up-to-date", serial: 2, [TransferMessage(DnsQueryType.IXFR, [soa2])]);
        yield return TransferSeed("ixfr-full", serial: 1, [TransferMessage(DnsQueryType.IXFR, [soa2, ns, newAddress, soa2])]);
    }

    /// <summary>Responses with a COOKIE option: with a server cookie, the client cookie alone, another client cookie, an invalid length, two options.</summary>
    public static IEnumerable<(string Name, byte[] Data)> GetCookieSeeds()
    {
        byte[] clientCookie = [1, 2, 3, 4, 5, 6, 7, 8];
        byte[][] options =
        [
            [.. clientCookie, 9, 9, 9, 9, 9, 9, 9, 9],
            [.. clientCookie, .. Enumerable.Repeat((byte)7, 32)],
            clientCookie,
            [8, 7, 6, 5, 4, 3, 2, 1, 9, 9, 9, 9, 9, 9, 9, 9],
            [.. clientCookie, 9, 9, 9, 9],
        ];

        var index = 0;
        foreach (var option in options)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"cookie-{index++}"), [.. clientCookie, .. CookieResponse([option])]);
        }

        yield return ("cookie-twice", [.. clientCookie, .. CookieResponse([clientCookie, clientCookie])]);
        yield return ("cookie-badcookie", [.. clientCookie, .. CookieResponse([options[0]], DnsResponseCode.BadCookie)]);
        yield return ("no-cookie", [.. clientCookie, .. CookieResponse([])]);
    }

    private static byte[] CookieResponse(byte[][] cookies, DnsResponseCode responseCode = DnsResponseCode.NoError)
    {
        var message = new DnsMessage { Id = 7, IsResponse = true, RecursionDesired = true, RecursionAvailable = true, ResponseCode = responseCode };
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));
        message.Answers.Add(Record("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }));
        message.AdditionalRecords.Add(new DnsResourceRecord { Name = "", Type = DnsQueryType.OPT, Class = (DnsQueryClass)1232, TimeToLive = (uint)((ushort)responseCode >> 4) << 24, Data = new DnsOptRecordData { Options = [.. cookies.Select(cookie => new DnsEdnsOption { Code = 10, Data = cookie })] } });
        return DnsMessageEncoder.EncodeResponse(message);
    }

    private static byte[] TransferMessage(DnsQueryType? question, DnsResourceRecord[] answers, DnsResponseCode responseCode = DnsResponseCode.NoError)
    {
        var message = new DnsMessage { Id = 0, IsResponse = true, IsAuthoritative = true, ResponseCode = responseCode };
        if (question is { } type)
        {
            message.Questions.Add(new DnsQuestion("example.com", type));
        }

        foreach (var answer in answers)
        {
            message.Answers.Add(answer);
        }

        return DnsMessageEncoder.EncodeResponse(message);
    }

    private static (string Name, byte[] Data) TransferSeed(string name, uint? serial, byte[][] messages)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, serial ?? 0);
        return (name, (byte[])[serial is null ? (byte)0 : (byte)1, .. buffer, .. LengthPrefixed(messages)]);
    }

    private static DnsSoaRecordData Soa(uint serial) => new() { PrimaryNameServer = "ns.example.com", ResponsibleMailbox = "hostmaster.example.com", Serial = serial, Refresh = 3600, Retry = 600, Expire = 86400, Minimum = 60 };

    private static byte[] LengthPrefixed(IEnumerable<byte[]> messages)
    {
        var data = new List<byte>();
        foreach (var message in messages)
        {
            data.Add((byte)(message.Length >> 8));
            data.Add((byte)message.Length);
            data.AddRange(message);
        }

        return [.. data];
    }

    /// <summary>The three messages of an AXFR that dnspython 2.7 signed with HMAC-SHA256 (the vectors of the unit tests).</summary>
    private static byte[][] GetDnspythonTransfer() =>
    [
        Convert.FromHexString("432184000001000200000001076578616d706c6503636f6d0000fc0001c00c0006000100000e100026026e73c00c0a686f73746d6173746572c00c0000000700000e1000000258000151800000003cc00c0002000100000e100002c02908747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c0020d247f4658e06146bff77a37806e896bfa053b137daf05c1ecb285000caf8e141432100000000"),
        Convert.FromHexString("43218400000000010000000103777777076578616d706c6503636f6d000001000100000e100004c000020108747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c00207f6da90bf09e390c438b1a6021f68d4e911de1dd29277451cb06ee925db92bbe432100000000"),
        Convert.FromHexString("432184000000000200000001046d61696c076578616d706c6503636f6d000001000100000e100004c0000202c0110006000100000e100026026e73c0110a686f73746d6173746572c0110000000700000e1000000258000151800000003c08747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c00200f3e1a8f4b118e59f16ccfa202b77db88cfc1d82349a3265835933bc9abd8a19432100000000"),
    ];

    private static byte[] RemoveTsigRecord(byte[] message)
    {
        var tsig = (ClientRecords.DnsTsigRecord)ClientDecoder.DecodeResponse(message).AdditionalRecords[^1];
        var result = message.AsSpan(0, tsig.MessageOffset).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(10), (ushort)(BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(10)) - 1));
        return result;
    }

    private static IEnumerable<(string Name, byte[] Data)> WithPrefix(IEnumerable<(string Name, byte[] Message)> messages, params byte[][] prefixes)
    {
        foreach (var (name, message) in messages)
        {
            foreach (var prefix in prefixes)
            {
                yield return (prefix.Length is 0 ? name : string.Create(CultureInfo.InvariantCulture, $"{prefix[0]}-{name}"), [.. prefix, .. message]);
            }
        }
    }

    /// <summary>Returns the owner name of the NSEC3 record of <paramref name="name"/> (SHA-1, no salt, no extra iteration).</summary>
    private static string Nsec3OwnerName(string name, string zoneName)
    {
        return Nsec3OwnerName(ClientCanonicalizer.ComputeNsec3Hash(name, new ClientRecords.DnsNsec3Record { HashAlgorithm = 1 }), zoneName);
    }

    /// <summary>Returns the owner name of an NSEC3 record whose owner hash is <paramref name="hash"/>.</summary>
    private static string Nsec3OwnerName(byte[] hash, string zoneName)
    {
        const string Base32HexAlphabet = "0123456789abcdefghijklmnopqrstuv";
        var label = new System.Text.StringBuilder();
        var buffer = 0;
        var bits = 0;
        foreach (var value in hash)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                label.Append(Base32HexAlphabet[(buffer >> (bits - 5)) & 0x1F]);
                bits -= 5;
            }

            buffer &= (1 << bits) - 1;
        }

        return label + "." + zoneName;
    }

    private static (string Name, byte[] Data) Dnssec(string name, byte[] response, byte[][] chain)
    {
        var data = new List<byte>();
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, SeedTime);
        data.AddRange(buffer.ToArray());
        foreach (var message in (byte[][])[response, .. chain])
        {
            data.Add((byte)(message.Length >> 8));
            data.Add((byte)message.Length);
            data.AddRange(message);
        }

        return (name, data.ToArray());
    }

    private static IEnumerable<(string Name, byte[] Message)> GetMessages()
    {
        var query = new DnsMessage { Id = 0x1234, RecursionDesired = true, EdnsOptions = new DnsEdnsOptions { UdpPayloadSize = 1232, DnssecOk = true } };
        query.Questions.Add(new DnsQuestion("www.example.com", DnsQueryType.A));
        yield return ("query-edns", DnsMessageEncoder.EncodeResponse(query));

        var plainQuery = new DnsMessage { Id = 1, RecursionDesired = true };
        plainQuery.Questions.Add(new DnsQuestion("example.com", DnsQueryType.AAAA));
        yield return ("query", DnsMessageEncoder.EncodeResponse(plainQuery));
        plainQuery.Questions.Add(new DnsQuestion("Example.COM", DnsQueryType.MX, DnsQueryClass.CH));
        yield return ("query-two-questions", DnsMessageEncoder.EncodeResponse(plainQuery));

        var badVersion = new DnsMessage { Id = 2, EdnsOptions = new DnsEdnsOptions { Version = 1 } };
        badVersion.Questions.Add(new DnsQuestion("example.com", DnsQueryType.TXT));
        yield return ("query-edns-version-1", DnsMessageEncoder.EncodeResponse(badVersion));

        var withCookie = new DnsMessage { Id = 3, RecursionDesired = true, OpCode = DnsOpCode.Notify };
        withCookie.Questions.Add(new DnsQuestion("example.com", DnsQueryType.SOA));
        withCookie.AdditionalRecords.Add(new DnsResourceRecord { Name = "", Type = DnsQueryType.OPT, Class = (DnsQueryClass)4096, Data = new DnsOptRecordData { Options = [new DnsEdnsOption { Code = 10, Data = [1, 2, 3, 4, 5, 6, 7, 8] }, new DnsEdnsOption { Code = 8, Data = [0, 1, 24, 0, 192, 0, 2] }] } });
        yield return ("query-edns-options", DnsMessageEncoder.EncodeResponse(withCookie));

        yield return ("response-all-types", DnsMessageEncoder.EncodeResponse(CreateAllTypesResponse()));

        var extended = new DnsMessage { Id = 4, IsResponse = true, ResponseCode = DnsResponseCode.BadVersion, EdnsOptions = new DnsEdnsOptions() };
        extended.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));
        yield return ("response-badvers", DnsMessageEncoder.EncodeResponse(extended));

        var large = new DnsMessage { Id = 5, IsResponse = true, RecursionDesired = true, RecursionAvailable = true };
        large.Questions.Add(new DnsQuestion("txt.example.com", DnsQueryType.TXT));
        for (var i = 0; i < 20; i++)
        {
            large.Answers.Add(Record("txt.example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = [new string((char)('a' + i), 100)] }));
        }

        yield return ("response-large", DnsMessageEncoder.EncodeResponse(large));

        var nameError = new DnsMessage { Id = 6, IsResponse = true, ResponseCode = DnsResponseCode.NameError, IsAuthoritative = true };
        nameError.Questions.Add(query.Questions[0]);
        nameError.Authorities.Add(Record("example.com", DnsQueryType.SOA, new DnsSoaRecordData { PrimaryNameServer = "ns.example.com", ResponsibleMailbox = "hostmaster.example.com", Serial = 2026010101, Refresh = 3600, Retry = 600, Expire = 604800, Minimum = 300 }));
        yield return ("response-nxdomain", DnsMessageEncoder.EncodeResponse(nameError));

        // The edge cases of the wire format: a pointer back to the question name, a pointer chain, a pointer to a name
        // that the end of the record data cut the first time it was read, a forward pointer (rejected), a label holding a dot, a binary label, a truncated header and record, a record longer than its data
        byte[] header = [0xAB, 0xCD, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00];
        byte[] question = [7, .. "example"u8, 3, .. "com"u8, 0, 0x00, 0x01, 0x00, 0x01];
        yield return ("pointer-to-question", [.. header, .. question, 3, .. "www"u8, 0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04, 192, 0, 2, 1]);
        yield return ("pointer-chain", [.. header, .. question, 3, .. "www"u8, 0xC0, 0x0C, 0x00, 0x05, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x02, 0xC0, 0x1D]);
        yield return ("pointer-to-name-cut-by-record-data", [.. header[..7], 0x03, 0x00, 0x00, 0x00, 0x00, .. question, 0xC0, 0x0C, 0x00, 0x05, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x02, 1, (byte)'a', 1, (byte)'b', 0, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04, 192, 0, 2, 1, 0xC0, 0x29, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04, 192, 0, 2, 2]);
        yield return ("cname-without-root-label", [.. header, .. question, 0xC0, 0x0C, 0x00, 0x05, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04, 3, .. "foo"u8, 0]);
        yield return ("cname-without-data", [.. header, .. question, 0xC0, 0x0C, 0x00, 0x05, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x00, 0]);
        yield return ("cname-with-data-after-the-name", [.. header, .. question, 0xC0, 0x0C, 0x00, 0x05, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x03, 0xC0, 0x0C, 1]);
        yield return ("forward-pointer", [.. header[..5], 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x0E, 1, (byte)'a', 0, 0x00, 0x01, 0x00, 0x01]);
        yield return ("label-with-dot", [.. header[..5], 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 8, .. "evil.com"u8, 0, 0x00, 0x01, 0x00, 0x01]);
        yield return ("binary-label", [.. header[..5], 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 3, (byte)'a', 0xFF, (byte)'\\', 0, 0x00, 0x01, 0x00, 0x01]);
        yield return ("truncated-header", header[..11]);
        yield return ("truncated-record", [.. header, .. question, 0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04, 192, 0]);
        yield return ("long-record-data", [.. header, .. question, 0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x06, 192, 0, 2, 1, 0xFF, 0xFF]);
        yield return ("nsec-window-too-long", [.. header[..5], 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x2F, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x24, 0x00, 0x00, 0x21, .. new byte[33]]);
        yield return ("response-qr", [0x00, 0x07, 0x81, 0x80, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, .. question]);
        yield return ("two-opt-records", [.. header[..5], 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x29, 0x10, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x29, 0x04, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00]);

        // OPT records with options between other additional records, and an option longer than its OPT record
        byte[] address = [0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04, 192, 0, 2, 1];
        byte[] cookieOpt = [0x00, 0x00, 0x29, 0x10, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0x0C, 0x00, 0x0A, 0x00, 0x08, 1, 2, 3, 4, 5, 6, 7, 8];
        byte[] paddingOpt = [0x00, 0x00, 0x29, 0x04, 0xD0, 0x02, 0x00, 0x00, 0x00, 0x00, 0x0B, 0x00, 0x0C, 0x00, 0x03, 0, 0, 0, 0x00, 0x03, 0x00, 0x00];
        yield return ("opt-records-between-additional-records", [.. header[..5], 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x06, .. address, .. cookieOpt, .. address, .. paddingOpt, .. cookieOpt, .. address]);
        yield return ("opt-record-with-truncated-option", [.. header[..5], 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, .. cookieOpt, 0x00, 0x00, 0x29, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x05, 0x00, 0x0A, 0x00, 0x08, 1, .. address]);
    }

    private static DnsMessage CreateAllTypesResponse()
    {
        var message = new DnsMessage { Id = 0xBEEF, IsResponse = true, IsAuthoritative = true, RecursionDesired = true, RecursionAvailable = true, AuthenticatedData = true, EdnsOptions = new DnsEdnsOptions { DnssecOk = true } };
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.ANY));
        message.Answers.Add(Record("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") }));
        message.Answers.Add(Record("example.com", DnsQueryType.AAAA, new DnsAaaaRecordData { Address = IPAddress.Parse("2001:db8::1") }));
        message.Answers.Add(Record("www.example.com", DnsQueryType.CNAME, new DnsCnameRecordData { CanonicalName = "example.com" }));
        message.Answers.Add(Record("example.com", DnsQueryType.MX, new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" }));
        message.Answers.Add(Record("example.com", DnsQueryType.NS, new DnsNsRecordData { NameServer = "ns1.example.com" }));
        message.Answers.Add(Record("1.2.0.192.in-addr.arpa", DnsQueryType.PTR, new DnsPtrRecordData { DomainName = "host.example.com" }));
        message.Answers.Add(Record("example.com", DnsQueryType.SOA, new DnsSoaRecordData { PrimaryNameServer = "ns1.example.com", ResponsibleMailbox = "hostmaster.example.com", Serial = 2026010101, Refresh = 7200, Retry = 3600, Expire = 1209600, Minimum = 3600 }));
        message.Answers.Add(Record("example.com", DnsQueryType.TXT, new DnsTxtRecordData { Text = ["v=spf1 -all", "", "héllo wörld"] }));
        message.Answers.Add(Record("_sip._tcp.example.com", DnsQueryType.SRV, new DnsSrvRecordData { Priority = 10, Weight = 60, Port = 5060, Target = "sip.example.com" }));
        message.Answers.Add(Record("example.com", DnsQueryType.NAPTR, new DnsNaptrRecordData { Order = 100, Preference = 10, Flags = "U", Services = "E2U+sip", Regexp = "!^.*$!sip:info@example.com!", Replacement = "" }));
        message.Answers.Add(Record("example.com", DnsQueryType.CAA, new DnsCaaRecordData { Flags = 0, Tag = "issue", Value = "letsencrypt.org" }));
        message.Answers.Add(Record("example.com", DnsQueryType.DNSKEY, Dnskey(257, 13)));
        message.Answers.Add(Record("example.com", DnsQueryType.DS, Ds(13)));
        message.Answers.Add(Record("example.com", DnsQueryType.RRSIG, Rrsig(DnsQueryType.A, 13, 2, "example.com")));
        message.Answers.Add(Record("example.com", DnsQueryType.NSEC, new DnsNsecRecordData { NextDomainName = "a.example.com", TypeBitMaps = [DnsQueryType.A, DnsQueryType.MX, DnsQueryType.RRSIG, DnsQueryType.NSEC, DnsQueryType.CAA] }));
        message.Answers.Add(Record("example.com", DnsQueryType.NSEC3, new DnsNsec3RecordData { HashAlgorithm = 1, Flags = 1, Iterations = 10, Salt = [0xAB, 0xCD], NextHashedOwnerName = [.. Enumerable.Range(0, 20).Select(value => (byte)value)], TypeBitMaps = [DnsQueryType.A, DnsQueryType.RRSIG] }));
        message.Answers.Add(Record("example.com", DnsQueryType.NSEC3PARAM, new DnsNsec3ParamRecordData { HashAlgorithm = 1, Iterations = 10, Salt = [0xAB, 0xCD] }));
        message.Answers.Add(Record("_443._tcp.example.com", DnsQueryType.TLSA, new DnsTlsaRecordData { CertificateUsage = 3, Selector = 1, MatchingType = 1, CertificateAssociationData = [.. Enumerable.Range(0, 32).Select(value => (byte)value)] }));
        message.Answers.Add(Record("example.com", DnsQueryType.SSHFP, new DnsSshfpRecordData { Algorithm = 4, FingerprintType = 2, Fingerprint = [.. Enumerable.Range(0, 32).Select(value => (byte)value)] }));
        message.Answers.Add(Record("example.com", DnsQueryType.HTTPS, new DnsSvcbRecordData { Priority = 1, TargetName = "", Parameters = [new DnsSvcParam { Key = 1, Value = [2, (byte)'h', (byte)'2'] }, new DnsSvcParam { Key = 3, Value = [0x01, 0xBB] }] }));
        message.Answers.Add(Record("_dns.example.com", DnsQueryType.SVCB, new DnsSvcbRecordData { Priority = 0, TargetName = "dns.example.com", Parameters = [] }));
        message.Answers.Add(Record("example.com", DnsQueryType.LOC, new DnsLocRecordData { Version = 0, Size = 0x12, HorizontalPrecision = 0x16, VerticalPrecision = 0x13, Latitude = 0x8B3E8A3C, Longitude = 0x7A8BE9F2, Altitude = 0x00989680 }));
        message.Answers.Add(Record("example.com", DnsQueryType.HINFO, new DnsHinfoRecordData { Cpu = "INTEL-386", Os = "LINUX" }));
        message.Answers.Add(Record("example.com", DnsQueryType.RP, new DnsRpRecordData { Mailbox = "admin.example.com", TxtDomainName = "info.example.com" }));
        message.Answers.Add(Record("old.example.com", DnsQueryType.DNAME, new DnsDnameRecordData { Target = "example.net" }));
        message.Answers.Add(Record("_http._tcp.example.com", DnsQueryType.URI, new DnsUriRecordData { Priority = 10, Weight = 1, Target = "https://example.com/" }));
        message.Answers.Add(Record("example.com", DnsQueryType.CDS, new DnsUnknownRecordData { Data = [0x12, 0x34, 13, 2, .. Enumerable.Range(0, 32).Select(value => (byte)value)] }));
        message.Answers.Add(Record("example.com", (DnsQueryType)65280, new DnsUnknownRecordData { Data = [1, 2, 3] }));
        message.Authorities.Add(Record("example.com", DnsQueryType.NS, new DnsNsRecordData { NameServer = "ns2.example.net" }));
        message.AdditionalRecords.Add(Record("ns1.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.53") }));
        return message;
    }

    private static byte[] CreateResponse(string name, DnsQueryType type, DnsResourceRecord[] answers, DnsResponseCode responseCode = DnsResponseCode.NoError, DnsResourceRecord[]? authorities = null)
    {
        var message = new DnsMessage { Id = 0x4242, IsResponse = true, RecursionDesired = true, RecursionAvailable = true, CheckingDisabled = true, ResponseCode = responseCode, EdnsOptions = new DnsEdnsOptions { DnssecOk = true } };
        message.Questions.Add(new DnsQuestion(name, type));
        foreach (var answer in answers)
        {
            message.Answers.Add(answer);
        }

        foreach (var authority in authorities ?? [])
        {
            message.Authorities.Add(authority);
        }

        return DnsMessageEncoder.EncodeResponse(message);
    }

    private static DnsResourceRecord Record(string name, DnsQueryType type, DnsResourceRecordData data) => new() { Name = name, Type = type, TimeToLive = 3600, Data = data };

    private static DnsDnskeyRecordData Dnskey(ushort flags, byte algorithm) => new() { Flags = flags, Protocol = 3, Algorithm = algorithm, PublicKey = [.. Enumerable.Range(1, algorithm is 8 ? 260 : 64).Select(value => (byte)value)] };

    private static DnsDsRecordData Ds(byte algorithm) => new() { KeyTag = 12345, Algorithm = algorithm, DigestType = 2, Digest = [.. Enumerable.Range(0, 32).Select(value => (byte)value)] };

    private static DnsRrsigRecordData Rrsig(DnsQueryType typeCovered, byte algorithm, byte labels, string signerName) => new()
    {
        TypeCovered = typeCovered,
        Algorithm = algorithm,
        Labels = labels,
        OriginalTtl = 3600,
        SignatureExpiration = SeedTime + 86400,
        SignatureInception = SeedTime - 86400,
        KeyTag = 12345,
        SignerName = signerName,
        Signature = [.. Enumerable.Range(0, algorithm is 8 ? 256 : 64).Select(value => (byte)value)],
    };

    [GeneratedRegex(@"\[(Fact|Theory)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex TestMethodRegex();

    [GeneratedRegex(@"^\s*,\s*DnsFilterQueryType\.(?<type>\w+)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex QueryTypeRegex();
}
