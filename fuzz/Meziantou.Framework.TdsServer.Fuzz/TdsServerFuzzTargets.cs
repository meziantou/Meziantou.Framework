using System.Buffers.Binary;
using System.Net;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Tds;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Protocol;
using Meziantou.Framework.Tds.QueryEngine;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.TdsServer.Fuzz;

/// <summary>
/// A TDS connection is fed in process, through <c>TdsConnectionProcessor</c> over memory streams: malformed framing only
/// throws <see cref="InvalidDataException"/> or <see cref="EndOfStreamException"/>, which close the connection, and every
/// other malformed request gets an error response. The responses are well-formed packets whose messages end with a DONE
/// token. A request the server can decode must not fail: the echo handler returns values the serializer always accepts,
/// so an error logged by the processor (a parser or a serializer exception it turned into error 50005) is a failure.
/// The request parser never throws, and the query engine returns an error result for anything it does not support, SQL
/// text or RPC call. Every tabular result is decoded as a client reads it.
/// </summary>
public static partial class TdsServerFuzzTargets
{
    private const int PayloadSizePerPacket = 4096 - 8;

    private const string ConnectionId = "fuzz-connection";
    private static readonly IPEndPoint RemoteEndPoint = new(IPAddress.Loopback, 50000);

    private static readonly int[] PacketSizes = [512, 513, 1000, 4096, 8000, 32768, ushort.MaxValue];

    private static readonly uint[] ClientPacketSizes = [0, 4096, 8000, 1, 512, 32767, uint.MaxValue];

    // The TDS versions of the clients: the server sends the types and the layout of each one. TDS 7.1 is second, so that
    // the first byte of tds-messages, which has room for three versions only, reaches it.
    private static readonly uint[] ClientTdsVersions = [TdsClientProtocol.Tds74, TdsClientProtocol.Tds71, TdsClientProtocol.Tds72, TdsClientProtocol.Tds73A];

    private static readonly TdsClientProtocol LatestProtocolWithJson = new(TdsClientProtocol.Tds74, IsJsonSupported: true);

    private static readonly string[] SqlTokens =
    [
        "SELECT ", " FROM ", " WHERE ", " AND ", " OR ", " NOT ", " IN ", " IS NULL", " IS NOT NULL", " LIKE ", " BETWEEN ", " EXISTS ", " AS ", " ON ", " JOIN ", " INNER JOIN ", " LEFT JOIN ", " RIGHT JOIN ", " FULL JOIN ", " CROSS APPLY ",
        " GROUP BY ", " HAVING ", " ORDER BY ", " ASC", " DESC", " OFFSET ", " ROWS", " FETCH NEXT ", " ROWS ONLY", " TOP ", " DISTINCT ", " UNION ", " UNION ALL ", " INTERSECT ", " EXCEPT ", "WITH ", " CASE ", " WHEN ", " THEN ", " ELSE ", " END",
        "COUNT(*)", "COUNT(", "SUM(", "AVG(", "MIN(", "MAX(", "CAST(", "CONVERT(", "TRY_CAST(", "COALESCE(", "ISNULL(", "NULLIF(", "IIF(", "LEN(", "UPPER(", "LOWER(", "LTRIM(", "RTRIM(", "TRIM(", "SUBSTRING(", "REPLACE(", "CHARINDEX(", "CONCAT(",
        "ABS(", "ROUND(", "FLOOR(", "CEILING(", "DATEADD(", "DATEDIFF(", "YEAR(", "MONTH(", "DAY(", "GETDATE()", "SYSDATETIME()", "JSON_VALUE(", "JSON_QUERY(", "JSON_PATH_EXISTS(", "ISJSON(", "OPENJSON(", ".value(", ".query(", ".exist(", ".nodes(", "'lax $.name'", "'strict $.items[0]'", "'$..*'", "FORMAT(", "'D4'",
        " AS int)", " AS nvarchar(max))", " AS bigint)", " AS decimal(38, 10))", " AS float)", " AS date)", " AS datetime2)", " AS xml)", " AS bit)", " AS uniqueidentifier)",
        "customers", "orders", "nullable_customers", "json_docs", "xml_docs", "employees", "products", "Id", "Name", "Region", "Amount", "Score", "Payload", "ManagerId", "Price", "Stock",
        "INSERT INTO ", " VALUES ", " DEFAULT VALUES", "DEFAULT", "UPDATE ", " SET ", "+=", "DELETE ", "DELETE FROM ", " OUTPUT ", " OPTION (MAXRECURSION ", "WITH c AS (", "WITH c (n) AS (", " FROM c",  "c.", "o.", "*", ", ", "(", ")", "'", "''", "N'", "[", "]", "\"", "@p0", "@id", "--", "/*", "*/", ";",
        "=", "<>", "!=", "<", "<=", ">", ">=", "+", "-", "/", "%", "&", "|", "^", "~", "0", "1", "-1", "2147483647", "-2147483648", "9223372036854775807", "1.5", "1e308", "0x1F", "NULL", "'2024-01-31'", "'12:34:56'", "'/root/item'", "'(/root/item/@id)[1]'",
    ];

    // Characters below 0x80 only (the tokens of a text dictionary are written as UTF-8): packet headers, the ALL_HEADERS
    // block, UTF-16 text, and the TYPE_INFO of the parameter types whose token is ASCII
    private static readonly string[] MessageTokens =
    [
        "\u0001\u0001", "\u0003\u0001", "\u0006\u0001", "\u0010\u0001", "\u0012\u0001", "\u0001\u0000", "\u0001\u0003", "\u0003\u0003", "\u0000\u0008", "\u0016\u0000\u0000\u0000\u0012\u0000\u0000\u0000\u0002\u0000",
        "S\u0000E\u0000L\u0000E\u0000C\u0000T\u0000 \u0000", "@\u0000p\u0000", "\u0002@\u0000p\u0000", "\u000A\u0000", "\u000D\u0000", "\u0000\u0000", "\u0000\u0000\u0000\u0000", "\u0001\u0000\u0000\u0000",
        "&\u0001\u0001", "&\u0002\u0002", "&\u0004\u0004", "&\u0008\u0008", "&\u0004\u0000", "h\u0001\u0001", "m\u0004\u0004", "m\u0008\u0008", "$\u0010\u0010", "j\u0011&\u0002\u0011\u0001", "l\u0011&\u0000\u0005\u0000",
        "n\u0004\u0004", "n\u0008\u0008", "o\u0004\u0004", "o\u0008\u0008", "(\u0003", ")\u0007\u0005", ")\u0000\u0003", "*\u0007\u0008", "*\u0003\u0006", "+\u0007\u000A", "+\u0000\u0005", "\u0009\u0004\u0000\u0000\u0034", "\u0000\u0000\u0000\u0004\u0000",
        "c\u0004\u0000\u0000\u0000\u0009\u0004\u0000\u0000\u0034", "#\u0004\u0000\u0000\u0000\u0009\u0004\u0000\u0000\u0034", "\u0022\u0004\u0000\u0000\u0000", "\u000E", "\u0005\u0000", "\u0007\u0000", "\u0008\u0000", "\u0009\u0000",
    ];

    private static readonly string[] LoginTokens =
    [
        "\u005E\u0000", "\u0000\u0000", "\u0001\u0000", "\u0004\u0000\u0000\u0074", "s\u0000a\u0000", "\u0000\u0000\u0000\u0000",
        "\u0000\u0000\u000B\u0000\u0006", "\u0001\u0000\u0011\u0000\u0001", "\u0001\u0000\u0006\u0000\u0001\u007F", "\u0002", "\u0003", "\u007F",

        // FEATUREEXT: fExtension, cbExtension, JSONSUPPORT version 1, UTF8_SUPPORT
        "\u0010", "\u0004\u0000", "\u000D\u0001\u0000\u0000\u0000\u0001", "\u000A\u0000\u0000\u0000\u0000",
    ];

    // The FEATUREEXT block of SqlClient, reduced to the features that do not depend on the connection: UTF8_SUPPORT,
    // then JSONSUPPORT version 1
    private static readonly byte[] JsonSupportFeatureExtension = [0x0A, 0x00, 0x00, 0x00, 0x00, 0x0D, 0x01, 0x00, 0x00, 0x00, 0x01, 0xFF];

    private const string DeniedProcedureName = "denied_customers";

    private const string ExecuteSqlParameterDeclarations = "@id int, @name nvarchar(50), @offset int, @factor int";

    private static readonly string[] GuidFormats = ["D", "N", "B", "P"];

    private static readonly TdsColumnType[] ColumnTypes = Enum.GetValues<TdsColumnType>();

    private static readonly UInt128 MaxDecimalMagnitude = UInt128.Parse(new string('9', 38), CultureInfo.InvariantCulture);

    private static readonly Customer[] Customers = [new(1, "Alice"), new(2, "Bob"), new(4, "David")];

    /// <summary>The rows the write handlers of the query engine received during the current input.</summary>
    [ThreadStatic]
    private static long s_modifiedRows;

    /// <summary>Whether the current input uses a resource that the authorization handler denies.</summary>
    [ThreadStatic]
    private static bool s_isAccessDenied;

    /// <summary>Whether the query engine reads a column of <c>products</c> during the current input.</summary>
    [ThreadStatic]
    private static bool s_readsProductColumns;

    // Queries over these rows mirror the query engine tests. Each authorization mode gets its own handler, as the
    // options are snapshotted when the handler is created.
    private static readonly TdsQueryDelegate[] QueryEngineRpcHandlers = [.. Enum.GetValues<QueryEngineAuthorization>().Select(authorization => TdsQueryEngine.CreateQueryHandler(CreateQueryEngineOptions(authorization)))];

    private static readonly TdsQueryDelegate QueryEngineHandler = QueryEngineRpcHandlers[(int)QueryEngineAuthorization.AllowAll];

    private static readonly TdsQueryDelegate OtherProviderQueryEngineHandler = TdsQueryEngine.CreateQueryHandler(CreateQueryEngineOptions(QueryEngineAuthorization.AllowAll, useOtherProvider: true));

    private static readonly HashSet<string> StoredProcedureNames = new(CreateQueryEngineOptions(QueryEngineAuthorization.AllowAll).StoredProcedures.Keys, StringComparer.OrdinalIgnoreCase);

    // The procedure and parameter names as UTF-16, and the SQL of the custom scalar functions
    private static readonly string[] QueryEngineRpcTokens =
    [
        .. StoredProcedureNames.Concat(["@id", "@name", "@limit", "@number", "@flag", "@real", "@amount", "@offset", "@text", "@data", "@dayOfWeek", "@a", "@b"]).Select(name => string.Concat(name.Select(c => $"{c}\0"))),
        .. ((string[])["FUZZ_TEXT(", "FUZZ_COALESCE(", "SELECT ", " FROM ", "customers", "orders", " WHERE ", "Id", "Name", " = @id", "@name"]).Select(text => string.Concat(text.Select(c => $"{c}\0"))),
    ];

    private static readonly string[] XmlMethodTokens =
    [
        "/", "//", "*", "@", ".", "..", "|", "[", "]", "[1]", "[last()]", "text()", "node()", "comment()", "processing-instruction()", "position()", "count(", "string(", "name()", "ancestor::", "descendant::", "following::", "preceding::", "following-sibling::", "preceding-sibling::", "namespace::", "parent::", "self::", " and ", " or ", "=", "'", "\0",
        "<a>", "</a>", "<b/>", "<b>", "</b>", "<b c='1'>", " xmlns='urn:a'", " xmlns:p='urn:p'", "<p:a>", " xml:space='preserve'", "<!--", "-->", "<?a b?>", "<![CDATA[", "]]>", "&#xD;", "&#xA;", "&#9;", "&lt;", "&amp;", "&quot;", "\r\n", "  ",
    ];

    private static readonly char?[] LikeEscapeCharacters = [null, '!', '%', '_', '[', '\\'];

    private static readonly string[] LikePatternTokens = ["%", "_", "[", "]", "[^", "-", "!", "\n", "[a-z]", "[^a-z]", "[]", "[^]", "%_%", "\u00E9", "\U0001F600"];

    /// <summary>The input is everything the client sends on the connection.</summary>
    [FuzzTarget("tds-session", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetSessionSeeds))]
    [FuzzDictionary(nameof(MessageTokens))]
    [FuzzDictionary(nameof(LoginTokens))]
    internal static void Session(ReadOnlySpan<byte> data)
    {
        var options = new TdsServerOptions();
        var logger = new RecordingLogger();
        using var output = new MemoryStream();
        try
        {
            _ = AnswersPreLogin(data, out var isMarsRequested);
            RunConnection(options, logger, data.ToArray(), isMarsRequested, output, new BulkLoadRecorder());
        }
        catch (InvalidDataException)
        {
            // Malformed framing: the server closes the connection
        }
        catch (EndOfStreamException)
        {
            // A packet shorter than its header says
        }

        // A MARS session logs the malformed framing of its packets, as it cannot throw it, and the client may close it,
        // or the input end, while the session writes a response
        CheckLogs(logger, allowIOExceptions: true);
        var answersPreLogin = AnswersPreLogin(data, out var usesMars);
        _ = CheckResponses(output.ToArray(), Math.Min(options.PacketSize, 4096), answersPreLogin: answersPreLogin, protocol: answersPreLogin ? GetLoginProtocol(data) : null, usesMars: usesMars);
    }

    /// <summary>
    /// Gets the protocol the server negotiates with the LOGIN7 message that follows the PRELOGIN message of
    /// <paramref name="input"/>. The server answers a LOGIN7 message it rejects, such as a failed login, in the TDS version
    /// of the client, which may be older than the one it uses before reading LOGIN7.
    /// </summary>
    private static TdsClientProtocol? GetLoginProtocol(ReadOnlySpan<byte> input)
    {
        try
        {
            using var stream = new MemoryStream(input.ToArray());
            var maxMessageSize = new TdsServerOptions().MaxMessageSize;
            _ = TdsPacketReader.ReadAsync(stream, maxMessageSize, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            var packet = TdsPacketReader.ReadAsync(stream, maxMessageSize, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            if (packet is null || packet.Type is not TdsPacketType.Login7)
            {
                return null;
            }

            var login = TdsLoginParser.Parse(packet.Payload);
            var tdsVersion = TdsClientProtocol.Negotiate(login.TdsVersion);
            return new TdsClientProtocol(tdsVersion, IsJsonSupported: login.JsonSupportVersion > 0 && tdsVersion >= TdsClientProtocol.Tds74);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Gets whether the server answers the first message of <paramref name="input"/> with a PRELOGIN response.</summary>
    private static bool AnswersPreLogin(ReadOnlySpan<byte> input) => AnswersPreLogin(input, out _);

    /// <summary>
    /// Gets whether the server answers the first message of <paramref name="input"/> with a PRELOGIN response, and whether
    /// this message asks for MARS, which makes the connection switch to SMP after a successful login.
    /// </summary>
    private static bool AnswersPreLogin(ReadOnlySpan<byte> input, out bool usesMars)
    {
        usesMars = false;
        TdsPacket? packet;
        try
        {
            using var stream = new MemoryStream(input.ToArray());
            packet = TdsPacketReader.ReadAsync(stream, new TdsServerOptions().MaxMessageSize, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return false;
        }

        if (packet is null || packet.Type is not TdsPacketType.PreLogin)
        {
            return false;
        }

        try
        {
            // The server has no certificate, so it answers NOT_SUPPORTED whatever the client asks
            _ = TdsPreLoginMessage.ParseEncryptionMode(packet.Payload);
            _ = TdsPreLoginMessage.CreateResponse(packet.Payload, TdsPreLoginEncryptionMode.NotSupported);
            usesMars = TdsSmpConnection.IsMarsRequested(packet.Payload);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// The harness logs in, then the input is a sequence of messages the harness frames correctly: a byte for the type
    /// and the packet split, two bytes for the length, then the payload. So mutations reach the request parsers instead
    /// of breaking the framing. The first byte selects the packet sizes of the server and of the client, the version of
    /// the server, whether the client negotiates JSONSUPPORT, and the TDS version of the client. A raw packet type with
    /// its high bit set is a message the client cancels while sending it: its last packet carries IGNORE, and the server
    /// must discard it without answering.
    /// </summary>
    [FuzzTarget("tds-messages", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetMessagesSeeds))]
    [FuzzDictionary(nameof(MessageTokens))]
    internal static void Messages(byte optionsByte, ReadOnlySpan<byte> data)
    {
        var options = new TdsServerOptions
        {
            PacketSize = FuzzReader.Pick(PacketSizes, optionsByte),
            ServerVersion = new Version(optionsByte, optionsByte ^ 0x5A, optionsByte * 257),
            ProgramName = new string('p', (optionsByte % 255) + 1),
        };
        var input = new List<byte>();
        TdsWire.WriteMessage(input, TdsWire.PreLogin, TdsWire.PreLoginPayload(TdsWire.EncryptionNotSupported));
        var clientPacketSize = FuzzReader.Pick(ClientPacketSizes, (byte)(optionsByte / PacketSizes.Length));
        var asksForJson = optionsByte / (PacketSizes.Length * ClientPacketSizes.Length) % 2 == 1;
        var tdsVersion = FuzzReader.Pick(ClientTdsVersions, (byte)(optionsByte / (PacketSizes.Length * ClientPacketSizes.Length * 2)));
        TdsWire.WriteMessage(input, TdsWire.Login7, TdsWire.Login7Payload("sa", "password", "fuzz", "master", packetSize: clientPacketSize, featureExtension: asksForJson ? JsonSupportFeatureExtension : null, tdsVersion: tdsVersion));

        // FEATUREEXT came with TDS 7.4: an older client does not get JSONSUPPORT
        var protocol = new TdsClientProtocol(tdsVersion, IsJsonSupported: asksForJson && tdsVersion >= TdsClientProtocol.Tds74);

        var expectedResponses = new List<(byte Type, byte[] Payload)>();
        while (!data.IsEmpty)
        {
            var header = FuzzReader.ReadByte(ref data);
            var packetType = (header & 0x03) switch
            {
                0 => TdsWire.SqlBatch,
                1 => TdsWire.Rpc,
                2 => TdsWire.Attention,
                _ => FuzzReader.ReadByte(ref data),
            };

            var ignored = (header & 0x03) == 3 && packetType >= 0x80;
            if (ignored)
            {
                packetType &= 0x7F;
            }

            var chunkSize = ((header >> 2) & 0x0F) is var split and not 0 ? split * 7 : int.MaxValue;
            var length = FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8);
            var payload = data[..Math.Min(length, data.Length)];
            data = data[payload.Length..];
            TdsWire.WriteMessage(input, packetType, payload, chunkSize, extraStatus: (header & 0x40) != 0 ? (byte)0x08 : (byte)0x00, ignore: ignored);
            if (!ignored)
            {
                expectedResponses.Add((packetType, payload.ToArray()));
            }

            // An ATTENTION after the response of a request, as a client that cancels it too late sends: RequestResponseStream
            // gives it to the server once the response is sent
            if ((header & 0x80) != 0)
            {
                TdsWire.WriteMessage(input, TdsWire.Attention, []);
                expectedResponses.Add((TdsWire.Attention, []));
            }
        }

        var logger = new RecordingLogger();
        using var output = new MemoryStream();
        var bulkLoads = new BulkLoadRecorder();

        // The framing is valid and every message fits in MaxMessageSize, so nothing may escape
        RunConnection(options, logger, [.. input], usesMars: false, output, bulkLoads);
        CheckLogs(logger);
        var responses = CheckResponses(output.ToArray(), Math.Min(options.PacketSize, 4096), answersPreLogin: true, protocol: protocol);
        FuzzAssert.Equal(expectedResponses.Count + 2, responses.Count, "Each message must get exactly one response, and a message the client ignores none");
        FuzzAssert.False(IsError(responses[1].Payload), "The login must succeed");
        var loginResponse = TdsWire.ReadTabularResult(responses[1].Payload, protocol: protocol);
        FuzzAssert.Equal(tdsVersion, loginResponse.TdsVersion, "The LOGINACK token must announce the TDS version of the client");
        CheckNegotiatedPacketSize(loginResponse.PacketSize, options.PacketSize, clientPacketSize);
        var loginAck = loginResponse.LoginAck;
        FuzzAssert.True(loginAck is not null, "The login response must contain a LOGINACK token");
        var expectedProgramName = (options.ProgramName + "\0\0")[..Math.Min(options.ProgramName.Length + 2, byte.MaxValue)];
        FuzzAssert.Equal(expectedProgramName, loginAck.Value.ProgramName, "The LOGINACK token must contain the program name, followed by the NUL characters that fit");
        FuzzAssert.Equal(options.ServerVersion, loginAck.Value.Version, "The LOGINACK token must contain the server version");
        if (protocol.IsJsonSupported)
        {
            FuzzAssert.True(loginResponse.FeatureAcks is { Count: 1 } featureAcks && featureAcks.TryGetValue(0x0D, out var jsonSupportVersion) && jsonSupportVersion is [1], "The login response must acknowledge JSONSUPPORT version 1, and only it");
        }
        else
        {
            FuzzAssert.True(loginResponse.FeatureAcks is null, "A login without FEATUREEXT, or older than TDS 7.4, must not get a FEATUREEXTACK token");
        }

        var bulkCopy = new BulkCopyChecker(protocol, bulkLoads);
        for (var i = 0; i < expectedResponses.Count; i++)
        {
            var response = responses[i + 2].Payload;
            var (requestType, requestPayload) = expectedResponses[i];
            if (requestType is not (TdsWire.SqlBatch or TdsWire.BulkLoad))
            {
                bulkCopy.OnOtherMessage();
            }

            switch (requestType)
            {
                case TdsWire.Attention:
                    FuzzAssert.True(response.AsSpan().SequenceEqual(TdsResponseSerializer.CreateAttentionResponse(protocol)), "An ATTENTION must be acknowledged with DONE_ATTN");
                    break;

                case TdsWire.SqlBatch or TdsWire.Rpc:
                    // The echo handler cannot fail, so an error token means that the request parser or the serializer threw
                    FuzzAssert.False(IsError(response), "A request got an error response");
                    if (requestType is TdsWire.SqlBatch)
                    {
                        bulkCopy.CheckSqlBatch(requestPayload, response);
                    }

                    break;

                case TdsWire.BulkLoad:
                    bulkCopy.CheckBulkLoad(requestPayload, response);
                    break;

                case TdsWire.TransactionManager:
                    // Whether a request succeeds depends on the transaction state, but a client must read every response
                    _ = TdsWire.ReadTabularResult(response, protocol: protocol);
                    break;

                default:
                    FuzzAssert.True(IsError(response), $"The unsupported packet type {requestType} must get an error response");
                    break;
            }
        }

        bulkCopy.CheckAllHandled();
    }

    /// <summary>
    /// The first byte selects SQLBatch or RPC, whether the client negotiated JSONSUPPORT, and the TDS version of the client.
    /// The rest is the payload of the message.
    /// </summary>
    [FuzzTarget("tds-request-parser", MaxLength = 12 * 1024)]
    [FuzzSeedSource(nameof(GetRequestParserSeeds))]
    [FuzzDictionary(nameof(MessageTokens))]
    internal static void RequestParser(byte header, ReadOnlySpan<byte> data)
    {
        var isRpc = (header & 1) != 0;
        var tdsVersion = FuzzReader.Pick(ClientTdsVersions, (byte)(header >> 2));
        var protocol = new TdsClientProtocol(tdsVersion, IsJsonSupported: (header & 2) == 0 && tdsVersion >= TdsClientProtocol.Tds74);
        var packet = new TdsPacket { Type = isRpc ? TdsPacketType.Rpc : TdsPacketType.SqlBatch, Payload = data.ToArray() };

        // RPC parsing reports what it cannot decode through HasCompleteParameters, it never throws
        var context = TdsQueryRequestParser.Parse(packet, ConnectionId, RemoteEndPoint, userContext: null);
        if (!isRpc)
        {
            FuzzAssert.True(context.RequestType is TdsQueryRequestType.SqlBatch && context.CommandText is not null, "A SQL batch must have a command text");
            FuzzAssert.Equal(0, context.Parameters.Count, "A SQL batch has no parameter");
        }
        else
        {
            FuzzAssert.True(context.RequestType is TdsQueryRequestType.Rpc, "An RPC request must be reported as such");
            FuzzAssert.True(context.Parameters.Count <= TdsQueryRequestParser.MaxParameterCount, "The number of parameters must be limited");
            FuzzAssert.False(context.HasTooManyParameters && context.HasCompleteParameters, "A request with too many parameters is not complete");
        }

        foreach (var parameter in context.Parameters)
        {
            CheckParameter(parameter);
        }

        // The echo holds the parameters in columns of their own type: the serializer accepts every value the parser decodes,
        // and a client reads back the values
        var echo = Echo(context);
        var decoded = TdsWire.ReadTabularResult(TdsResponseSerializer.CreateQueryResponse(echo, PayloadSizePerPacket, protocol), PayloadSizePerPacket, protocol);
        CheckDecodedResult(echo, decoded, protocol);
    }

    /// <summary>
    /// The first byte selects the type and the second the size of the PLP chunks, then come five bytes of collation (except
    /// for image) and the value. A text, ntext or image parameter decodes to the same value as the same bytes sent as its
    /// (max) counterpart, and a truncated one is rejected.
    /// </summary>
    [FuzzTarget("tds-long-parameter", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetLongParameterSeeds))]
    [FuzzDictionary(nameof(MessageTokens))]
    internal static void LongParameter(ReadOnlySpan<byte> data)
    {
        var (longToken, maxToken, hasCollation) = (FuzzReader.ReadByte(ref data) % 3) switch
        {
            0 => ((byte)0x63, (byte)0xE7, true),
            1 => ((byte)0x23, (byte)0xA7, true),
            _ => ((byte)0x22, (byte)0xA5, false),
        };
        var chunkSize = FuzzReader.ReadByte(ref data) + 1;
        var collation = new byte[hasCollation ? 5 : 0];
        for (var i = 0; i < collation.Length; i++)
        {
            collation[i] = FuzzReader.ReadByte(ref data);
        }

        var longBytes = TdsWire.Parameter("@p", TdsWire.LongValue(longToken, collation, data));
        var longPosition = 0;
        var longParameter = TdsQueryRequestParser.TryParseParameter(longBytes, ref longPosition);

        var maxBytes = TdsWire.Parameter("@p", TdsWire.MaxValue(maxToken, collation, data, chunkSize));
        var maxPosition = 0;
        var maxParameter = TdsQueryRequestParser.TryParseParameter(maxBytes, ref maxPosition);

        FuzzAssert.Equal(maxParameter is null, longParameter is null, "Both forms must be decoded, or none");
        if (longParameter is null || maxParameter is null)
            return;

        CheckParameter(longParameter);
        FuzzAssert.Equal(longBytes.Length, longPosition, "The whole parameter must be read");
        FuzzAssert.Equal(maxBytes.Length, maxPosition, "The whole (max) parameter must be read");
        FuzzAssert.Equal(maxParameter.Type, longParameter.Type, "Both forms must have the same type");
        if (longParameter.Value is byte[] binary)
        {
            FuzzAssert.True(binary.AsSpan().SequenceEqual((byte[])maxParameter.Value), "Both forms must have the same value");
        }
        else
        {
            FuzzAssert.Equal((string)maxParameter.Value, (string)longParameter.Value, "Both forms must have the same value");
        }

        var truncatedPosition = 0;
        var truncated = longBytes.AsSpan(0, longBytes.Length - 1);
        FuzzAssert.True(TdsQueryRequestParser.TryParseParameter(truncated, ref truncatedPosition) is null, "A truncated parameter must be rejected");
        FuzzAssert.True(truncatedPosition <= truncated.Length, "The position must stay in the payload");
    }

    [FuzzTarget("tds-login")]
    [FuzzSeedSource(nameof(GetLoginSeeds))]
    [FuzzDictionary(nameof(LoginTokens))]
    internal static void Login(ReadOnlySpan<byte> data)
    {
        TdsLoginRequest login;
        try
        {
            login = TdsLoginParser.Parse(data);
        }
        catch (InvalidDataException)
        {
            FuzzAssert.True(data.Length < GetLogin7FixedLength(data), "Only a payload shorter than the fixed part of LOGIN7 is invalid");
            return;
        }

        FuzzAssert.True(data.Length >= GetLogin7FixedLength(data), "A payload shorter than the fixed part of LOGIN7 must be rejected");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(data[4..]), login.TdsVersion, "The TDS version must be the one of the payload");
        foreach (var value in (string?[])[login.UserName, login.Password, login.ApplicationName, login.Database])
        {
            FuzzAssert.True(value is null || (value.Length > 0 && value.Length <= ushort.MaxValue), $"Invalid login field length: {FuzzAssert.Format(value)}");
        }

        FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(data[8..]), login.PacketSize, "The packet size must be the one of the payload");
        foreach (var serverPacketSize in PacketSizes)
        {
            // TLS and MARS only lower the limit
            var packetSize = TdsPacketSize.Negotiate(serverPacketSize, login.PacketSize, usesTls: false, usesMars: false);
            var packetSizeOverTls = TdsPacketSize.Negotiate(serverPacketSize, login.PacketSize, usesTls: true, usesMars: false);
            var packetSizeOverTlsWithMars = TdsPacketSize.Negotiate(serverPacketSize, login.PacketSize, usesTls: true, usesMars: true);
            CheckNegotiatedPacketSize(packetSize, serverPacketSize, login.PacketSize);
            FuzzAssert.Equal(packetSize, TdsPacketSize.Negotiate(serverPacketSize, login.PacketSize, usesTls: false, usesMars: true), "MARS does not change the packet size without TLS");
            FuzzAssert.Equal(Math.Min(packetSize, 16383), packetSizeOverTls, "A packet must fit in a TLS record");
            FuzzAssert.Equal(Math.Min(packetSize, 16368), packetSizeOverTlsWithMars, "A packet and its SMP header must fit in a TLS record");
        }

        FuzzAssert.Equal(GetJsonSupportVersion(data), login.JsonSupportVersion, "The version of JSONSUPPORT must be the one of the FEATUREEXT block");
        FuzzAssert.True(login.JsonSupportVersion is 0 || (data[27] & 0x10) != 0, "JSONSUPPORT can only be requested with fExtension");
        FuzzAssert.True(login.Sspi.Length <= data.Length, "The SSPI blob is longer than the payload");
        if (login.AuthenticationToken is { } token)
        {
            FuzzAssert.True(Convert.FromBase64String(token).AsSpan().SequenceEqual(login.Sspi), "The authentication token must be the SSPI blob");
        }
    }

    /// <summary>
    /// Gets the length of the fixed part of LOGIN7: 94 bytes, or 86 before TDS 7.2, which has no ibChangePassword,
    /// cchChangePassword and cbSSPILong.
    /// </summary>
    private static int GetLogin7FixedLength(ReadOnlySpan<byte> login) => login.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(login[4..]) < TdsClientProtocol.Tds72 ? 86 : 94;

    /// <summary>
    /// A reference reader of the FEATUREEXT block: the version of the first JSONSUPPORT feature, or 0 when the block does
    /// not reach a complete one.
    /// </summary>
    private static byte GetJsonSupportVersion(ReadOnlySpan<byte> login)
    {
        if ((login[27] & 0x10) == 0 || BinaryPrimitives.ReadUInt16LittleEndian(login[58..]) < 4)
            return 0;

        long extensionOffset = BinaryPrimitives.ReadUInt16LittleEndian(login[56..]);
        if (extensionOffset + 4 > login.Length)
            return 0;

        long position = BinaryPrimitives.ReadUInt32LittleEndian(login[(int)extensionOffset..]);
        while (position + 5 <= login.Length && login[(int)position] is var featureId and not 0xFF)
        {
            long length = BinaryPrimitives.ReadUInt32LittleEndian(login[(int)(position + 1)..]);
            position += 5;
            if (position + length > login.Length)
                return 0;

            if (featureId is 0x0D)
                return length is 0 ? (byte)0 : login[(int)position];

            position += length;
        }

        return 0;
    }

    /// <summary>Checks the packet size of a connection without TLS.</summary>
    private static void CheckNegotiatedPacketSize(int? packetSize, int serverPacketSize, uint clientPacketSize)
    {
        // A client accepts the sizes from 512 to 32767 only
        var expected = Math.Min(serverPacketSize, 32767);
        if (clientPacketSize is not 0 && clientPacketSize < expected)
        {
            expected = Math.Max((int)clientPacketSize, 512);
        }

        FuzzAssert.Equal(expected, packetSize, "The packet size must be the smaller of those of the server and of the client");
    }

    [FuzzTarget("tds-prelogin", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetPreLoginSeeds))]
    [FuzzDictionary(nameof(LoginTokens))]
    internal static void PreLogin(ReadOnlySpan<byte> data)
    {
        TdsPreLoginEncryptionMode mode;
        try
        {
            mode = TdsPreLoginMessage.ParseEncryptionMode(data);
        }
        catch (InvalidDataException)
        {
            // The server only answers a payload it parsed, but CreateResponse must still only reject the others with
            // InvalidDataException. It does not validate the encryption mode it replaces, so it may accept them.
            try
            {
                _ = TdsPreLoginMessage.CreateResponse(data, TdsPreLoginEncryptionMode.NotSupported);
            }
            catch (InvalidDataException)
            {
            }

            return;
        }

        FuzzAssert.True(Enum.IsDefined(mode), $"Unexpected encryption mode {mode}");
        var requestOptions = ReadPreLoginOptions(data);
        var expectedLength = 0L;
        foreach (var option in requestOptions)
        {
            expectedLength += IsOneBytePreLoginAnswer(option.Token) ? 1 : option.Length;
        }

        expectedLength += (requestOptions.Count * 5) + 1;
        foreach (var responseMode in (TdsPreLoginEncryptionMode[])[TdsPreLoginEncryptionMode.Off, TdsPreLoginEncryptionMode.On, TdsPreLoginEncryptionMode.NotSupported, TdsPreLoginEncryptionMode.Required])
        {
            byte[] response;
            try
            {
                response = TdsPreLoginMessage.CreateResponse(data, responseMode);
            }
            catch (InvalidDataException)
            {
                FuzzAssert.True(expectedLength > ushort.MaxValue, "CreateResponse must answer every request ParseEncryptionMode accepts, unless the response does not fit the 16-bit offsets");
                return;
            }

            FuzzAssert.Equal(expectedLength, (long)response.Length, "The response must have the options of the request, and the data of ENCRYPTION and INSTOPT must be 1 byte long");
            FuzzAssert.Equal(responseMode, TdsPreLoginMessage.ParseEncryptionMode(response), "The response must carry the negotiated encryption mode");

            // As SqlClient checks: the options are the ones of the request, the data follows the option table without
            // gaps, and the server answers INSTOPT with one byte, 0 when the instance name matches.
            var responseOptions = ReadPreLoginOptions(response);
            FuzzAssert.Equal(requestOptions.Count, responseOptions.Count, "The response must have the options of the request");
            var dataOffset = (requestOptions.Count * 5) + 1;
            for (var i = 0; i < requestOptions.Count; i++)
            {
                var requestOption = requestOptions[i];
                var responseOption = responseOptions[i];
                FuzzAssert.Equal(requestOption.Token, responseOption.Token, "The response must keep the order of the options");
                FuzzAssert.Equal(dataOffset, responseOption.Offset, "The option data must follow the option table without gaps");
                switch (responseOption.Token)
                {
                    case 0x01:
                        FuzzAssert.Equal(1, responseOption.Length, "ENCRYPTION must be 1 byte long");
                        break;

                    case 0x02:
                        FuzzAssert.Equal(1, responseOption.Length, "INSTOPT must be 1 byte long");
                        FuzzAssert.Equal((byte)0, response[responseOption.Offset], "INSTOPT must state that the instance name matches");
                        break;

                    default:
                        FuzzAssert.True(
                            response.AsSpan(responseOption.Offset, responseOption.Length).SequenceEqual(data.Slice(requestOption.Offset, requestOption.Length)),
                            "The response must repeat the data of the other options");
                        break;
                }

                dataOffset += responseOption.Length;
            }

            FuzzAssert.Equal(response.Length, dataOffset, "The options must describe every byte of the response");
        }
    }

    private static bool IsOneBytePreLoginAnswer(byte token) => token is 0x01 or 0x02; // ENCRYPTION, INSTOPT

    /// <summary>Reads the option table of a PRELOGIN payload that <see cref="TdsPreLoginMessage.ParseEncryptionMode"/> accepted.</summary>
    private static List<(byte Token, int Offset, int Length)> ReadPreLoginOptions(ReadOnlySpan<byte> payload)
    {
        var options = new List<(byte Token, int Offset, int Length)>();
        for (var position = 0; payload[position] != 0xFF; position += 5)
        {
            options.Add((payload[position], BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(position + 1, 2)), BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(position + 3, 2))));
        }

        return options;
    }

    /// <summary>The input is the SQL text of a SQLBatch request, run against in-memory query roots.</summary>
    [FuzzTarget("tds-query-engine")]
    [FuzzSeedSource(nameof(GetQueryEngineSeeds))]
    [FuzzDictionary(nameof(SqlTokens))]
    internal static void QueryEngine(string text)
    {
        var context = new TdsQueryContext
        {
            RemoteEndPoint = RemoteEndPoint,
            RequestType = TdsQueryRequestType.SqlBatch,
            CommandText = text,
        };

        // Unsupported SQL is reported as an error result (50004): an exception escaping the engine is a failure
        s_modifiedRows = 0;
        var result = QueryEngineHandler(context, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        if (result.Error is null)
        {
            // The handlers are called only for statements that modify at least one row, with the rows they count
            FuzzAssert.Equal(s_modifiedRows, result.RecordsAffected ?? 0, "The count of modified rows must be the number of rows passed to the write handlers");
        }

        // The engine builds the result sets from the query, so the serializer must accept them
        var response = TdsResponseSerializer.CreateQueryResponse(result, PayloadSizePerPacket, LatestProtocolWithJson);
        _ = TdsWire.ReadTabularResult(response, PayloadSizePerPacket, LatestProtocolWithJson);

        // With LINQ to objects, the values that an expression uses several times are stored in variables. Another provider
        // gets the expression without variables, whose cost doubles with each nested function: only the short statements
        // are compared, and not the ones that read the current time. It also gets the arithmetic operators, Length and Trim
        // of .NET, so the statements that fail because of the values of a number, and the ones that use LEN or TRIM, are not
        // compared.
        if (result.Error?.Number is not (8115 or 8134 or 3623) && text.Length <= 512 && text.Count('(') + CaseRegex().Count(text) <= 10 && !text.Contains("DATE", StringComparison.OrdinalIgnoreCase) && !text.Contains("LEN", StringComparison.OrdinalIgnoreCase) && !text.Contains("TRIM", StringComparison.OrdinalIgnoreCase))
        {
            var otherResult = OtherProviderQueryEngineHandler(context, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            FuzzAssert.Equal(result.Error?.Number, otherResult.Error?.Number, "The error must not depend on the query provider");
            if (result.Error is null)
            {
                var otherResponse = TdsResponseSerializer.CreateQueryResponse(otherResult, PayloadSizePerPacket, LatestProtocolWithJson);
                FuzzAssert.True(response.AsSpan().SequenceEqual(otherResponse), "The result must not depend on the query provider");
            }
        }
    }

    /// <summary>
    /// <c>operation, left type, right type, left value, right value, text</c>: the operations between integers give the exact
    /// result or an overflow error, and the functions of a text select the characters that their definition gives.
    /// </summary>
    [FuzzTarget("tds-scalar-expressions")]
    [FuzzSeedSource(nameof(GetScalarExpressionSeeds))]
    internal static void ScalarExpressions(byte operationByte, byte leftTypeByte, byte rightTypeByte, long left, long right, string text)
    {
        var (leftType, leftMinimum, leftMaximum) = FuzzReader.Pick(SqlIntegerTypes, leftTypeByte);
        var (rightType, rightMinimum, rightMaximum) = FuzzReader.Pick(SqlIntegerTypes, rightTypeByte);
        left = Reduce(left, leftMinimum, leftMaximum);
        right = Reduce(right, rightMinimum, rightMaximum);
        var leftSql = string.Create(CultureInfo.InvariantCulture, $"CAST('{left}' AS {leftType})");
        var rightSql = string.Create(CultureInfo.InvariantCulture, $"CAST('{right}' AS {rightType})");

        // The result of an operation is at least an int
        var isLong = leftType is "bigint" || rightType is "bigint";
        var operation = "+-*/%"[operationByte % 5];
        if (right is 0 && (operation is '/' or '%'))
        {
            AssertScalar($"{leftSql} {operation} {rightSql}", expected: null, expectedErrorNumber: 8134);
        }
        else
        {
            var exact = operation switch
            {
                '+' => (Int128)left + right,
                '-' => (Int128)left - right,
                '*' => (Int128)left * right,
                '/' => (Int128)left / right,

                // The remainder of the minimum value and -1 is computed by a division, which overflows
                _ when right is -1 && left == (isLong ? long.MinValue : int.MinValue) => Int128.MinValue,
                _ => (Int128)left % right,
            };
            AssertInteger($"{leftSql} {operation} {rightSql}", exact, isLong);
        }


        // The opposite of a number has its type, except for a tinyint, and so does its absolute value
        var hasOpposite = left != leftMinimum || leftType is "tinyint";
        AssertScalar($"-{leftSql}", hasOpposite ? -(Int128)left : null, hasOpposite ? null : 8115);
        AssertScalar($"ABS({leftSql})", hasOpposite ? Int128.Abs(left) : null, hasOpposite ? null : 8115);
        AssertScalar($"IIF({leftSql} < {rightSql}, 1, 0)", left < right ? 1 : 0, expectedErrorNumber: null);
        AssertScalar($"IIF({leftSql} = {rightSql}, 1, 0)", left == right ? 1 : 0, expectedErrorNumber: null);

        // The positions of a text are around its characters
        var start = (int)(left % (text.Length + 3));
        var length = (int)Math.Abs(right % (text.Length + 3));
        var textSql = "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";
        var characters = Enumerable.Range(1, text.Length).Where(position => position >= start && position < start + length).Select(position => text[position - 1]);
        AssertText(string.Create(CultureInfo.InvariantCulture, $"SUBSTRING({textSql}, {start}, {length})"), string.Concat(characters));
        AssertText(string.Create(CultureInfo.InvariantCulture, $"LEFT({textSql}, {length})"), text[..Math.Min(length, text.Length)]);
        AssertText(string.Create(CultureInfo.InvariantCulture, $"RIGHT({textSql}, {length})"), text[Math.Max(0, text.Length - length)..]);
        AssertText(string.Create(CultureInfo.InvariantCulture, $"CAST({textSql} AS nvarchar({length + 1}))"), text[..Math.Min(length + 1, text.Length)]);
        AssertScalar($"LEN({textSql})", text.TrimEnd(' ').Length, expectedErrorNumber: null);

        static long Reduce(long value, long minimum, long maximum)
        {
            return value >= minimum && value <= maximum ? value : (long)(minimum + ((Int128)value - minimum + ((Int128)1 << 65)) % ((Int128)maximum - minimum + 1));
        }

        static void AssertInteger(string expression, Int128 expected, bool isLong)
        {
            var isValid = isLong ? expected >= long.MinValue && expected <= long.MaxValue : expected >= int.MinValue && expected <= int.MaxValue;
            AssertScalar(expression, isValid ? expected : null, isValid ? null : 8115);
        }

        static void AssertText(string expression, string expected)
        {
            FuzzAssert.Equal(expected, (string?)Execute(expression, expectedErrorNumber: null), $"The value of {expression} is wrong");
        }

        static void AssertScalar(string expression, Int128? expected, int? expectedErrorNumber)
        {
            var actual = Execute(expression, expectedErrorNumber);
            FuzzAssert.Equal(expected, actual is null ? null : Convert.ToInt64(actual, CultureInfo.InvariantCulture), $"The value of {expression} is wrong");
        }

        static object? Execute(string expression, int? expectedErrorNumber)
        {
            var context = new TdsQueryContext { RemoteEndPoint = RemoteEndPoint, RequestType = TdsQueryRequestType.SqlBatch, CommandText = $"SELECT {expression} AS X FROM customers WHERE Id = 1" };
            var result = QueryEngineHandler(context, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            FuzzAssert.Equal((uint?)expectedErrorNumber, result.Error?.Number, $"The error of {expression} is wrong: {result.Error?.Message}");
            return result.Error is null ? result.ResultSets[0].Rows[0][0] : null;
        }
    }

    private static readonly (string Name, long Minimum, long Maximum)[] SqlIntegerTypes =
    [
        ("tinyint", byte.MinValue, byte.MaxValue),
        ("smallint", short.MinValue, short.MaxValue),
        ("int", int.MinValue, int.MaxValue),
        ("bigint", long.MinValue, long.MaxValue),
    ];

    /// <summary>An XPath expression and an XML document, separated by a NUL byte. The methods must select the nodes that .NET selects, and keep their text.</summary>
    [FuzzTarget("tds-xml-methods", MaxLength = 2 * 1024)]
    [FuzzSeedSource(nameof(GetXmlMethodSeeds))]
    [FuzzDictionary(nameof(XmlMethodTokens))]
    internal static void XmlMethods(ReadOnlySpan<byte> data)
    {
        var path = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var xml = FuzzText.Decode(data);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
        XElement root;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root!;
        }
        catch (XmlException)
        {
            try
            {
                _ = XmlDocumentLoader.Load(xml, settings, convertCDataToText: false);
            }
            catch (XmlException)
            {
                return;
            }

            FuzzAssert.Fail("The loader of the engine accepts a document that .NET rejects");
            return;
        }

        if (root.DescendantsAndSelf().Any(element => element.Name.Namespace == XNamespace.Xmlns))
        {
            // The reader of .NET accepts <xmlns:a/>, and its writer does not
            try
            {
                _ = XmlDocumentLoader.Load(xml, settings, convertCDataToText: false);
            }
            catch (XmlException)
            {
                return;
            }

            FuzzAssert.Fail("The loader of the engine accepts an element that cannot be written");
            return;
        }

        FuzzAssert.True(XNode.DeepEquals(root, XmlDocumentLoader.Load(xml, settings, convertCDataToText: false).Root), "The loader of the engine and .NET must read the same document");

        var options = new TdsQueryEngineOptions();
        options.AddQueryRoot("documents", _ => new[] { new XmlFuzzDocument(xml) }.AsQueryable());
        var handler = TdsQueryEngine.CreateQueryHandler(options);

        // Writing the document again must not change it
        var rootText = GetSingleText(Execute("SELECT Payload.query('/*') AS X FROM documents"));
        var writtenRoot = XElement.Parse(rootText, LoadOptions.PreserveWhitespace);
        FuzzAssert.Equal(root.Value, writtenRoot.Value, "The text of the document must be kept");
        FuzzAssert.Equal(root.DescendantsAndSelf().Count(), writtenRoot.DescendantsAndSelf().Count(), "The elements of the document must be kept");

        List<XPathNavigator> expectedNodes = [];
        try
        {
            if (root.CreateNavigator().Evaluate(path) is not XPathNodeIterator iterator)
                return;

            while (iterator.MoveNext())
            {
                expectedNodes.Add(iterator.Current!.Clone());
            }
        }
        catch (XPathException)
        {
            return;
        }

        var sqlPath = path.Replace("'", "''", StringComparison.Ordinal);
        var nodes = Execute($"SELECT n.Item AS X FROM documents CROSS APPLY Payload.nodes('{sqlPath}') AS n(Item)");
        var query = Execute($"SELECT Payload.query('{sqlPath}') AS X FROM documents");
        FuzzAssert.Equal(nodes.Error is null, query.Error is null, "nodes and query must accept the same expressions");
        if (nodes.Error is not null)
            return;

        var rows = nodes.ResultSets[0].Rows;
        FuzzAssert.Equal(expectedNodes.Count, rows.Count, "nodes must return the selected nodes");
        FuzzAssert.Equal(string.Concat(rows.Select(row => row[0])), GetSingleText(query), "query must return the nodes that nodes returns");
        for (var i = 0; i < rows.Count; i++)
        {
            if (expectedNodes[i].NodeType is XPathNodeType.Element)
            {
                FuzzAssert.Equal(expectedNodes[i].Value, XElement.Parse((string)rows[i][0]!, LoadOptions.PreserveWhitespace).Value, "The text of a node must be kept");
            }
        }

        TdsQueryResult Execute(string commandText)
        {
            return handler(new TdsQueryContext { RemoteEndPoint = RemoteEndPoint, RequestType = TdsQueryRequestType.SqlBatch, CommandText = commandText }, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        static string GetSingleText(TdsQueryResult result)
        {
            FuzzAssert.True(result.Error is null, $"The query failed: {result.Error?.Message}");
            return (string)result.ResultSets[0].Rows[0][0]!;
        }
    }

    internal sealed record XmlFuzzDocument(string Payload);

    private static IEnumerable<(string Name, byte[] Data)> GetXmlMethodSeeds()
    {
        yield return FuzzSeed.FromText("nested", "//a\0<a><a><a><b/></a></a></a>");
        yield return FuzzSeed.FromText("whitespace", "/a/b\0<a>\n  <b> x </b>\r\n  <b>y&#xD;\nz&#9;</b>\n</a>");
        yield return FuzzSeed.FromText("attributes", "/root/item[@id='2']/@id\0<root><item id='1'>A&amp;B</item><item id='2' name='a&#xA;b'/></root>");
        yield return FuzzSeed.FromText("namespaces", "/*/*\0<p:a xmlns:p='urn:p' xmlns='urn:d'><p:b p:c='1'/><d/></p:a>");
        yield return FuzzSeed.FromText("node-types", "/a/node()\0<a><b/><!--c--><?d e?>f<![CDATA[g<]]></a>");
        yield return FuzzSeed.FromText("predicates", "//*[count(ancestor::*) > 1 or position() = last()][last()]/..\0<a><b><c/><c/></b><b/></a>");
        yield return FuzzSeed.FromText("axes", "//c/preceding::*|//b/following-sibling::*|//c/namespace::*\0<a><b><c/></b><b><c/></b></a>");
    }

    /// <summary>
    /// The first byte selects the escape character, then the pattern and the value of a <c>LIKE</c> are separated by a NUL byte.
    /// </summary>
    [FuzzTarget("tds-like-pattern")]
    [FuzzSeedSource(nameof(GetLikePatternSeeds))]
    [FuzzDictionary(nameof(LikePatternTokens))]
    internal static void LikePattern(ReadOnlySpan<byte> data)
    {
        var escape = FuzzReader.Pick(LikeEscapeCharacters, FuzzReader.ReadByte(ref data));
        var pattern = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var value = FuzzText.Decode(data);
        var isMatch = SqlLikePattern.IsMatch(value, pattern, escape);

        // The LINQ provider runs the simple patterns as string methods: both must agree
        if (SqlLikePattern.TryGetSimplePattern(pattern, escape, out var kind, out var text))
        {
            var expected = kind switch
            {
                SqlLikePattern.SimplePatternKind.Equals => string.Equals(value, text, StringComparison.Ordinal),
                SqlLikePattern.SimplePatternKind.StartsWith => value.StartsWith(text, StringComparison.Ordinal),
                SqlLikePattern.SimplePatternKind.EndsWith => value.EndsWith(text, StringComparison.Ordinal),
                _ => value.Contains(text, StringComparison.Ordinal),
            };
            FuzzAssert.Equal(expected, isMatch, $"The {kind} pattern {FuzzAssert.Format(pattern)} disagrees with the matcher on {FuzzAssert.Format(value)}");
        }

        // A value whose characters are all escaped matches itself only
        var escapedValue = string.Concat(value.Select(c => $"!{c}"));
        FuzzAssert.True(SqlLikePattern.IsMatch(value, escapedValue, '!'), $"The escaped value {FuzzAssert.Format(value)} must match itself");
        FuzzAssert.False(SqlLikePattern.IsMatch(value + "x", escapedValue, '!'), $"The escaped value {FuzzAssert.Format(value)} must not match a longer value");

        // Surrounding the pattern with '%' finds it anywhere (unless '%' is the escape character), and a '_' per
        // character matches any value of that length
        if (isMatch && escape is not '%')
        {
            FuzzAssert.True(SqlLikePattern.IsMatch("ab" + value + "cd", "%" + pattern + "%", escape), $"The pattern {FuzzAssert.Format(pattern)} matches {FuzzAssert.Format(value)} but not inside a longer value");
        }

        FuzzAssert.True(SqlLikePattern.IsMatch(value, new string('_', value.Length), escape: null), "A '_' per character must match the value");
    }

    /// <summary>
    /// The first byte selects what <see cref="TdsQueryEngineOptions.IsAuthorized"/> denies, the rest is an RPC payload:
    /// sp_executesql runs its statement with its parameters, any other procedure calls one of the stored procedures.
    /// </summary>
    [FuzzTarget("tds-query-engine-rpc")]
    [FuzzSeedSource(nameof(GetQueryEngineRpcSeeds))]
    [FuzzDictionary(nameof(MessageTokens))]
    [FuzzDictionary(nameof(QueryEngineRpcTokens))]
    internal static void QueryEngineRpc(byte authorizationByte, ReadOnlySpan<byte> data)
    {
        var authorization = authorizationByte is (byte)QueryEngineAuthorization.DenyReadingProducts
            ? QueryEngineAuthorization.DenyReadingProducts
            : (QueryEngineAuthorization)(authorizationByte & 0x03);
        s_isAccessDenied = false;
        s_readsProductColumns = false;
        var packet = new TdsPacket { Type = TdsPacketType.Rpc, Payload = data.ToArray() };
        var context = TdsQueryRequestParser.Parse(packet, ConnectionId, RemoteEndPoint, userContext: null);

        // Unsupported SQL, unknown procedures, and parameters that do not convert are error results
        var result = QueryEngineRpcHandlers[(int)authorization](context, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        var decoded = TdsWire.ReadTabularResult(TdsResponseSerializer.CreateQueryResponse(result, PayloadSizePerPacket, LatestProtocolWithJson), PayloadSizePerPacket, LatestProtocolWithJson);
        FuzzAssert.Equal(result.Error is null ? 0 : 1, decoded.Errors.Count, "An error result must be serialized as one ERROR token");
        FuzzAssert.Equal(s_isAccessDenied, result.Error?.Number is 229, "A request must be rejected if and only if it uses a denied resource");
        FuzzAssert.False(authorization is QueryEngineAuthorization.DenyReadingProducts && s_readsProductColumns, "The columns of a table that cannot be read must not be read");
        if (result.Error is null)
        {
            CheckDecodedResult(result, decoded, LatestProtocolWithJson);
        }

        if (!context.HasCompleteParameters)
        {
            FuzzAssert.Equal(50004u, result.Error?.Number, "A request with incomplete parameters must be rejected");
            return;
        }

        if (context.ProcedureName is { } procedureName && StoredProcedureNames.Contains(procedureName))
        {
            var isDenied = authorization switch
            {
                QueryEngineAuthorization.DenyOrders => string.Equals(procedureName, DeniedProcedureName, StringComparison.OrdinalIgnoreCase),
                QueryEngineAuthorization.DenyAll or QueryEngineAuthorization.DenyStoredProcedures => true,
                _ => false,
            };

            if (isDenied)
            {
                FuzzAssert.Equal(229u, result.Error?.Number, $"The call to the denied procedure {procedureName} must be rejected");
            }
            else
            {
                FuzzAssert.True(result.Error?.Number is null or 50004, $"Unexpected error {result.Error?.Number} for the procedure {procedureName}");
            }
        }
    }

    /// <summary>
    /// The input describes a result: the packet size, the TDS version of the client and whether it negotiated JSONSUPPORT, the columns and their
    /// types, then the rows. A value of each type is either the CLR type the column maps to or another one it converts
    /// from without loss. The serializer must accept them, and a client must read back the same values.
    /// </summary>
    [FuzzTarget("tds-response-serializer")]
    [FuzzSeedSource(nameof(GetResponseSerializerSeeds))]
    internal static void ResponseSerializer(ReadOnlySpan<byte> data)
    {
        var (payloadSizePerPacket, protocol, result) = ReadResult(ref data);
        byte[] response;
        try
        {
            response = TdsResponseSerializer.CreateQueryResponse(result, payloadSizePerPacket, protocol);
        }
        catch (OverflowException) when (result.ResultSets.Any(HasOverflow))
        {
            // A decimal column has a single scale: the values whose magnitude does not fit in decimal(38, scale) once
            // rescaled to the largest scale of the column cannot be sent. Nor can a datetime that rounds past the last day.
            return;
        }

        FuzzAssert.False(result.ResultSets.Any(HasOverflow), "A decimal column whose values do not fit in decimal(38, scale), or a datetime past 9999-12-31 23:59:59.997, must be rejected");
        CheckDecodedResult(result, TdsWire.ReadTabularResult(response, payloadSizePerPacket, protocol), protocol);
    }

    private static (int PayloadSizePerPacket, TdsClientProtocol Protocol, TdsQueryResult Result) ReadResult(ref ReadOnlySpan<byte> data)
    {
        var packetSizeByte = FuzzReader.ReadByte(ref data);
        var payloadSizePerPacket = FuzzReader.Pick(PacketSizes, packetSizeByte) - 8;
        var tdsVersion = FuzzReader.Pick(ClientTdsVersions, (byte)(packetSizeByte / (PacketSizes.Length * 2)));
        var protocol = new TdsClientProtocol(tdsVersion, IsJsonSupported: packetSizeByte / PacketSizes.Length % 2 == 0 && tdsVersion >= TdsClientProtocol.Tds74);
        var result = new TdsQueryResult();
        var resultSetCount = (FuzzReader.ReadByte(ref data) % 3) + 1;
        for (var resultSetIndex = 0; resultSetIndex < resultSetCount && !data.IsEmpty; resultSetIndex++)
        {
            var resultSet = new TdsResultSet();
            var columnCount = (FuzzReader.ReadByte(ref data) % 8) + 1;
            for (var i = 0; i < columnCount; i++)
            {
                var header = FuzzReader.ReadByte(ref data);
                resultSet.Columns.Add(new TdsColumn(string.Create(CultureInfo.InvariantCulture, $"c{i}"), FuzzReader.Pick(ColumnTypes, (byte)(header & 0x3F)), isNullable: (header & 0x80) != 0));
            }

            var rowCount = FuzzReader.ReadByte(ref data) % 16;
            for (var row = 0; row < rowCount; row++)
            {
                var values = new object?[resultSet.Columns.Count];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = CreateValue(resultSet.Columns[i], ref data);
                }

                resultSet.Rows.Add(values);
            }

            result.ResultSets.Add(resultSet);
        }

        return (payloadSizePerPacket, protocol, result);
    }

    /// <summary>
    /// The first bytes select how the response is interrupted, where, and after which rows a packet that is not full is
    /// sent. The rest describes a result, as for the serializer, whose rows are streamed: a client must read the rows
    /// sent before the interruption, then the acknowledgment of its attention or the error. When a bit is set, the result
    /// sets after the first one are streamed too, and must be requested only once the rows of the previous one are sent.
    /// </summary>
    [FuzzTarget("tds-streamed-response")]
    [FuzzSeedSource(nameof(GetStreamedResponseSeeds))]
    internal static void StreamedResponse(byte interruptionByte, byte interruptedRowByte, byte sendMask, byte maxLengthMask, ReadOnlySpan<byte> data)
    {
        var interruption = (StreamInterruption)(interruptionByte % 4);
        var interruptedRow = interruptedRowByte % 16;
        var (payloadSizePerPacket, protocol, source) = ReadResult(ref data);
        if (source.ResultSets.Count == 0)
            return;

        var interruptedResultSet = (interruptionByte >> 2) % source.ResultSets.Count;
        var logger = new RecordingLogger();
        using var output = new MemoryStream();
        using var cancellationTokenSource = new CancellationTokenSource();
        var response = new TdsResponseWriter(new TdsPacketWriter(output, payloadSizePerPacket + 8), protocol, CancellationToken.None);
        var expected = new TdsQueryResult();
        var isOutputEmpty = false;
        var result = new TdsQueryResult();
        result.InfoMessages.Add("message");
        expected.InfoMessages.Add("message");
        var streamResultSets = (interruptionByte & 0x40) != 0;
        var completedRows = 0;
        var resultSets = new TdsResultSet[source.ResultSets.Count];
        var isResultSetEnumerationStarted = false;
        var isResultSetEnumerationDisposed = false;
        for (var i = 0; i < source.ResultSets.Count; i++)
        {
            var resultSet = new TdsResultSet { StreamedRows = ReadRowsAsync(i) };
            for (var column = 0; column < source.ResultSets[i].Columns.Count; column++)
            {
                resultSet.Columns.Add(CreateStreamedColumn(source.ResultSets[i], column, declareMaxLength: (maxLengthMask & (1 << column)) != 0));
            }

            resultSets[i] = resultSet;
            if (i == 0 || !streamResultSets)
            {
                result.ResultSets.Add(resultSet);
            }
        }

        if (streamResultSets)
        {
            result.StreamedResultSets = ReadResultSetsAsync();
        }

        var hasOverflow = source.ResultSets.Any(HasOverflow);
        try
        {
            TdsStreamedResponse.WriteAsync(response, result, isRpc: (interruptionByte & 0x80) != 0, logger, cancellationTokenSource.Token).GetAwaiter().GetResult();
            FuzzAssert.False(cancellationTokenSource.IsCancellationRequested, "A response interrupted by an attention must not complete");
        }
        catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
        {
        }

        FuzzAssert.Equal(isResultSetEnumerationStarted, isResultSetEnumerationDisposed, "The enumeration of the result sets must be disposed");

        // A chunk of a PLP value ends with its packet, whose length is only known when every packet but the last one is full
        var messages = CheckResponses(output.ToArray(), payloadSizePerPacket + 8, checkChunks: sendMask == 0, protocol: protocol);
        FuzzAssert.Equal(1, messages.Count, "The response must be one message");
        var message = messages[0].Payload;
        var decoded = TdsWire.ReadTabularResult(message, protocol: protocol);
        var isInterrupted = expected.ResultSets.Count - 1 == interruptedResultSet && interruption is not StreamInterruption.None && expected.ResultSets[interruptedResultSet].Rows.Count == interruptedRow;
        if (cancellationTokenSource.IsCancellationRequested)
        {
            FuzzAssert.Equal((ushort)0x0020, decoded.DoneStatuses[^1], "An ATTENTION must be acknowledged with DONE_ATTN");
            FuzzAssert.Equal(0, decoded.Errors.Count, "An attention is not an error");
            if (isOutputEmpty)
            {
                FuzzAssert.Equal(GetDoneLength(protocol), message.Length, "The tokens that were not sent must be dropped");
                return;
            }

            CheckDecodedResult(expected, decoded, protocol);
            return;
        }

        if (decoded.Errors.Count == 0)
        {
            FuzzAssert.False(hasOverflow, "A decimal column whose values do not fit in decimal(38, scale), or a datetime past 9999-12-31 23:59:59.997, must be rejected");
            FuzzAssert.False(isInterrupted, "The error of the rows must be sent");
            FuzzAssert.Equal(source.ResultSets.Count, expected.ResultSets.Count, "Every result set must be enumerated");
            CheckDecodedResult(expected, decoded, protocol);
            return;
        }

        FuzzAssert.Equal(1, decoded.Errors.Count, "Only one error must interrupt the response");
        var error = decoded.Errors[0].Number;
        FuzzAssert.Equal((ushort)0x0002, decoded.DoneStatuses[^1], "An error must end the response with DONE_ERROR");
        if (error == 50005)
        {
            // The row that cannot be sent was enumerated, but a client does not see any part of it
            FuzzAssert.True(hasOverflow, "The rows must be serialized");
            expected.ResultSets[^1].Rows.RemoveAt(expected.ResultSets[^1].Rows.Count - 1);
        }
        else
        {
            FuzzAssert.True(isInterrupted, "The rows must not fail");
            FuzzAssert.Equal(interruption is StreamInterruption.Throws ? 50002u : 208u, error, "The error must be the one of the rows");
        }

        CheckDecodedResult(expected, decoded, protocol);

        async IAsyncEnumerable<TdsResultSet> ReadResultSetsAsync()
        {
            isResultSetEnumerationStarted = true;
            try
            {
                for (var i = 1; i < resultSets.Length; i++)
                {
                    FuzzAssert.Equal(i, completedRows, "A result set must be requested once the rows of the previous one are sent");
                    await Task.CompletedTask.ConfigureAwait(false);
                    yield return resultSets[i];
                }
            }
            finally
            {
                isResultSetEnumerationDisposed = true;
            }
        }

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync(int resultSetIndex)
        {
            var sourceResultSet = source.ResultSets[resultSetIndex];
            var expectedResultSet = new TdsResultSet();
            for (var i = 0; i < sourceResultSet.Columns.Count; i++)
            {
                expectedResultSet.Columns.Add(resultSets[resultSetIndex].Columns[i]);
            }

            expected.ResultSets.Add(expectedResultSet);
            for (var i = 0; i <= sourceResultSet.Rows.Count; i++)
            {
                if (interruption is not StreamInterruption.None && resultSetIndex == interruptedResultSet && i == interruptedRow)
                {
                    switch (interruption)
                    {
                        case StreamInterruption.Attention:
                            isOutputEmpty = output.Length == 0;
                            await cancellationTokenSource.CancelAsync().ConfigureAwait(false);
                            await response.EndWithAttentionAsync().ConfigureAwait(false);
                            break;

                        case StreamInterruption.Throws:
                            throw new InvalidOperationException("The rows failed");

                        default:
                            result.Error = new TdsQueryError { Number = 208, Message = "The rows failed" };
                            yield break;
                    }
                }

                if (i == sourceResultSet.Rows.Count)
                {
                    completedRows++;
                    break;
                }

                if (!cancellationTokenSource.IsCancellationRequested)
                {
                    expectedResultSet.Rows.Add(sourceResultSet.Rows[i]);
                    if ((sendMask & (1 << (i % 8))) != 0)
                    {
                        await response.SendAsync().ConfigureAwait(false);
                    }
                }

                yield return sourceResultSet.Rows[i];
            }
        }
    }

    /// <summary>Creates a column with the size of its values, which the server cannot compute when the rows are streamed.</summary>
    private static TdsColumn CreateStreamedColumn(TdsResultSet resultSet, int index, bool declareMaxLength)
    {
        var column = resultSet.Columns[index];
        // A char or nchar column has a fixed length, which a streamed result set must declare
        var isFixedLength = column.ColumnType is TdsColumnType.Char or TdsColumnType.NChar;
        var length = declareMaxLength || isFixedLength ? resultSet.Rows.Select(row => GetLength(column.ColumnType, row[index])).DefaultIfEmpty(0).Max() : 0;
        if (isFixedLength)
        {
            length = Math.Max(length, 1);
        }

        var isLengthValid = length >= 1 && length <= (column.ColumnType is TdsColumnType.Binary or TdsColumnType.VarChar or TdsColumnType.Char ? 8000 : 4000);
        return new TdsColumn(column.Name, column.ColumnType, column.IsNullable)
        {
            Scale = column.ColumnType is TdsColumnType.Decimal ? GetDecimalScale(resultSet, index) : null,
            MaxLength = isLengthValid ? length : null,
        };

        static int GetLength(TdsColumnType columnType, object? value) => (columnType, value) switch
        {
            (_, null) => 0,
            (TdsColumnType.Binary, byte[] bytes) => bytes.Length,
            (TdsColumnType.Binary, _) => Encoding.UTF8.GetByteCount(value.ToString() ?? ""),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)?.Length ?? 0,
        };
    }

    private enum StreamInterruption
    {
        None,
        Attention,
        Throws,
        SetsError,
    }

    private static object? CreateValue(TdsColumn column, ref ReadOnlySpan<byte> data)
    {
        var selector = FuzzReader.ReadByte(ref data);
        if (column.IsNullable && selector % 8 == 0)
            return null;

        // Another CLR type the value converts from without loss
        var other = (selector & 0x08) != 0;
        var bytes = ReadBytes(ref data, 8);
        var int64 = BinaryPrimitives.ReadInt64LittleEndian(bytes);
        var int32 = (int)int64;
        return column.ColumnType switch
        {
            TdsColumnType.TinyInt => other ? (object)(int)bytes[0] : bytes[0],
            TdsColumnType.SmallInt => other ? (object)(sbyte)bytes[0] : (short)int32,
            TdsColumnType.Int32 => other ? (object)(ushort)int32 : int32,
            TdsColumnType.Int64 => other ? (object)(uint)int32 : int64,
            TdsColumnType.Boolean => other ? (object)(int)bytes[0] : (bytes[0] & 1) != 0,
            TdsColumnType.Real => other ? (object)(short)int32 : BitConverter.Int32BitsToSingle(int32),
            TdsColumnType.Double => other ? (object)BitConverter.Int32BitsToSingle(int32) : BitConverter.Int64BitsToDouble(int64),
            TdsColumnType.Decimal => other ? (object)int64 : CreateDecimal(bytes, ReadBytes(ref data, 5)),
            TdsColumnType.Money => other ? (object)int32 : int64 / 10000m,
            TdsColumnType.SmallMoney => other ? (object)(short)int32 : int32 / 10000m,
            TdsColumnType.NVarChar or TdsColumnType.Variant or TdsColumnType.UserDefined or TdsColumnType.Table or TdsColumnType.Xml or TdsColumnType.Text or TdsColumnType.NText => other ? (object)int32 : CreateText(bytes[0], ref data),

            // A varchar value has one byte per character: repeat it past the 8000 bytes of a varchar(8000). A char or
            // nchar value is short, as its column cannot be longer than 8000 bytes.
            TdsColumnType.VarChar => other ? (object)int32 : CreateText(bytes[0], ref data, minimumRepeatedLength: 8001),
            TdsColumnType.Char or TdsColumnType.NChar => other ? (object)int32 : CreateText((byte)(bytes[0] & 0x7F), ref data),
            TdsColumnType.Json => (selector >> 4) switch
            {
                0 => (object)int32,
                1 => JsonValue.Create(int64),
                2 => new JsonObject { ["text"] = CreateText(bytes[0], ref data) },
                _ => CreateText(bytes[0], ref data),
            },
            TdsColumnType.Binary => other ? (object)CreateText(bytes[0], ref data) : CreateBinary(bytes[0], ref data),
            TdsColumnType.Guid => other ? (object)new Guid([.. bytes, .. bytes]).ToString(FuzzReader.Pick(GuidFormats, bytes[1]), CultureInfo.InvariantCulture) : new Guid([.. bytes, .. ReadBytes(ref data, 8)]),
            TdsColumnType.Date => other ? (object)CreateDateTime(int64) : DateOnly.FromDateTime(CreateDateTime(int64)),
            TdsColumnType.Time => other ? (object)TimeSpan.FromTicks((long)((ulong)int64 % TimeSpan.TicksPerDay)) : new TimeOnly((long)((ulong)int64 % TimeSpan.TicksPerDay)),
            // Most datetime values are in the range of datetime, from 1753-01-01: a value out of range fails the response
            TdsColumnType.DateTime when (selector & 0x10) == 0 => other ? (object)DateOnly.FromDateTime(CreateSqlDateTime(int64)) : CreateSqlDateTime(int64),
            TdsColumnType.DateTime or TdsColumnType.DateTime2 => other ? (object)DateOnly.FromDateTime(CreateDateTime(int64)) : CreateDateTime(int64),
            _ => other ? (object)CreateDateTime(int64) : CreateDateTimeOffset(CreateDateTime(int64), (short)(BinaryPrimitives.ReadInt16LittleEndian(ReadBytes(ref data, 2)) % 841)),
        };
    }

    private static ReadOnlySpan<byte> ReadBytes(ref ReadOnlySpan<byte> data, int count)
    {
        var result = new byte[count];
        var available = Math.Min(count, data.Length);
        data[..available].CopyTo(result);
        data = data[available..];
        return result;
    }

    private static decimal CreateDecimal(ReadOnlySpan<byte> low, ReadOnlySpan<byte> high)
    {
        return new decimal(BinaryPrimitives.ReadInt32LittleEndian(low), BinaryPrimitives.ReadInt32LittleEndian(low[4..]), BinaryPrimitives.ReadInt32LittleEndian(high), (high[4] & 0x80) != 0, (byte)((high[4] & 0x7F) % 29));
    }

    /// <summary>A text of up to 127 bytes, repeated past the 4000 characters that fit in an nvarchar(4000) when the length has its high bit.</summary>
    private static string CreateText(byte length, ref ReadOnlySpan<byte> data, int minimumRepeatedLength = 4001)
    {
        var text = FuzzText.Decode(ReadBytes(ref data, length & 0x7F));
        return (length & 0x80) != 0 ? string.Concat(Enumerable.Repeat(text.Length == 0 ? "x" : text, (minimumRepeatedLength / Math.Max(text.Length, 1)) + 1)) : text;
    }

    /// <summary>Up to 127 bytes, repeated past the 8000 bytes that fit in a varbinary(8000) when the length has its high bit.</summary>
    private static byte[] CreateBinary(byte length, ref ReadOnlySpan<byte> data)
    {
        var bytes = ReadBytes(ref data, length & 0x7F).ToArray();
        return (length & 0x80) != 0 ? [.. Enumerable.Repeat(bytes.Length == 0 ? [0] : bytes, (8001 / Math.Max(bytes.Length, 1)) + 1).SelectMany(chunk => chunk)] : bytes;
    }

    private static DateTime CreateDateTime(long ticks) => new((long)((ulong)ticks % ((ulong)DateTime.MaxValue.Ticks + 1)), DateTimeKind.Unspecified);

    private static readonly long SqlDateTimeMinTicks = new DateTime(1753, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).Ticks;

    /// <summary>A value from 1753-01-01, the first day of datetime: an earlier value is moved into the range.</summary>
    private static DateTime CreateSqlDateTime(long ticks)
    {
        var value = CreateDateTime(ticks);
        return value.Ticks >= SqlDateTimeMinTicks ? value : value.AddTicks(SqlDateTimeMinTicks);
    }

    private static DateTimeOffset CreateDateTimeOffset(DateTime utc, short offsetMinutes)
    {
        // The local time of the value must stay in the range of DateTime
        var offset = TimeSpan.FromMinutes(offsetMinutes);
        var localTicks = utc.Ticks + offset.Ticks;
        return new DateTimeOffset(utc, TimeSpan.Zero).ToOffset(localTicks >= 0 && localTicks <= DateTime.MaxValue.Ticks ? offset : TimeSpan.Zero);
    }

    /// <summary>Gets whether a result set holds a value the serializer rejects with an <see cref="OverflowException"/>.</summary>
    private static bool HasOverflow(TdsResultSet resultSet) => HasDecimalOverflow(resultSet) || HasDateTimeOverflow(resultSet);

    private static bool HasDateTimeOverflow(TdsResultSet resultSet)
    {
        for (var i = 0; i < resultSet.Columns.Count; i++)
        {
            if (resultSet.Columns[i].ColumnType is TdsColumnType.DateTime && resultSet.Rows.Any(row => row[i] is { } value && IsDateTimeOverflow(ToDateTime(value))))
                return true;
        }

        return false;

        static DateTime ToDateTime(object value) => value switch
        {
            DateOnly date => date.ToDateTime(TimeOnly.MinValue),
            DateTimeOffset dateTimeOffset => dateTimeOffset.DateTime,
            _ => (DateTime)value,
        };
    }

    private static bool HasDecimalOverflow(TdsResultSet resultSet)
    {
        for (var i = 0; i < resultSet.Columns.Count; i++)
        {
            if (resultSet.Columns[i].ColumnType is not TdsColumnType.Decimal)
                continue;

            var scale = GetDecimalScale(resultSet, i);
            if (resultSet.Rows.Any(row => row[i] is { } value && GetDecimalMagnitude(Convert.ToDecimal(value, CultureInfo.InvariantCulture), scale) is null))
                return true;
        }

        return false;
    }

    private static byte GetDecimalScale(TdsResultSet resultSet, int column)
    {
        return resultSet.Rows.Select(row => row[column] is { } value ? Convert.ToDecimal(value, CultureInfo.InvariantCulture).Scale : (byte)0).DefaultIfEmpty((byte)0).Max();
    }

    /// <summary>The unscaled magnitude of the value at a larger scale, or null when it exceeds the 38 digits of decimal(38, scale).</summary>
    private static UInt128? GetDecimalMagnitude(decimal value, byte scale)
    {
        Span<int> bits = stackalloc int[4];
        _ = decimal.GetBits(value, bits);
        var magnitude = new UInt128((uint)bits[2], ((ulong)(uint)bits[1] << 32) | (uint)bits[0]);
        for (var i = value.Scale; i < scale; i++)
        {
            if (magnitude > MaxDecimalMagnitude / 10)
                return null;

            magnitude *= 10;
        }

        return magnitude <= MaxDecimalMagnitude ? magnitude : null;
    }

    /// <summary>Checks that the decoded tokens hold the info messages, the columns and the values of the result.</summary>
    /// <param name="protocol">
    /// What the client reads: without JSONSUPPORT, JSON is sent as nvarchar(max), and before TDS 7.2, the (max) types as
    /// text, ntext and image. Before TDS 7.3, the date and time types are sent as text.
    /// </param>
    private static void CheckDecodedResult(TdsQueryResult result, TdsWire.DecodedTabularResult decoded, TdsClientProtocol protocol)
    {
        if (result.Error is not null)
            return;

        FuzzAssert.Equal(result.InfoMessages.Count, decoded.InfoMessages.Count, "Each info message must be an INFO token");
        FuzzAssert.Equal(result.ResultSets.Count, decoded.ResultSets.Count, "Each result set must be decoded");
        for (var i = 0; i < result.ResultSets.Count; i++)
        {
            var resultSet = result.ResultSets[i];
            var decodedResultSet = decoded.ResultSets[i];
            FuzzAssert.Equal(resultSet.Columns.Count, decodedResultSet.Columns.Count, "Each column must be in COLMETADATA");
            FuzzAssert.Equal(resultSet.Rows.Count, decodedResultSet.Rows.Count, "Each row must be a ROW token");
            for (var column = 0; column < resultSet.Columns.Count; column++)
            {
                var expectedColumn = resultSet.Columns[column];
                var decodedColumn = decodedResultSet.Columns[column];
                FuzzAssert.Equal(expectedColumn.Name, decodedColumn.Name, "The column name must be in COLMETADATA");
                FuzzAssert.Equal(expectedColumn.IsNullable, decodedColumn.IsNullable, $"The nullability of the column {expectedColumn.Name} must be in COLMETADATA");
                if (expectedColumn.ColumnType is TdsColumnType.Json)
                {
                    var (expectedType, expectedLength) = protocol switch
                    {
                        { IsTds72OrLater: false } => ((byte)0x63, int.MaxValue - 1),
                        { IsJsonSupported: true } => ((byte)0xF4, 0xFFFF),
                        _ => ((byte)0xE7, 0xFFFF),
                    };
                    FuzzAssert.Equal(expectedType, decodedColumn.Type, $"The json column {expectedColumn.Name} must be sent as json only when the client negotiated JSONSUPPORT, and as ntext before TDS 7.2");
                    FuzzAssert.Equal(expectedLength, decodedColumn.Length, $"The json column {expectedColumn.Name} must be a (max) or ntext column");
                }

                if (expectedColumn.ColumnType is TdsColumnType.Text or TdsColumnType.NText)
                {
                    FuzzAssert.Equal(expectedColumn.ColumnType is TdsColumnType.Text ? (byte)0x23 : (byte)0x63, decodedColumn.Type, $"The type of the {expectedColumn.ColumnType} column {expectedColumn.Name}");
                }
                else if (protocol.IsTds72OrLater)
                {
                    FuzzAssert.True(decodedColumn.Type is not (0x23 or 0x63), $"The {expectedColumn.ColumnType} column {expectedColumn.Name} must be sent as text or ntext only before TDS 7.2");
                }

                var fixedLength = GetFixedTextLength(resultSet, column, protocol);
                if (fixedLength > 0)
                {
                    FuzzAssert.Equal(fixedLength * (expectedColumn.ColumnType is TdsColumnType.NChar ? 2 : 1), decodedColumn.Length, $"The length of the {expectedColumn.ColumnType} column {expectedColumn.Name}");
                }

                var scale = expectedColumn.ColumnType is TdsColumnType.Decimal ? expectedColumn.Scale ?? GetDecimalScale(resultSet, column) : (byte)0;
                for (var row = 0; row < resultSet.Rows.Count; row++)
                {
                    var value = column < resultSet.Rows[row].Count ? resultSet.Rows[row][column] : null;
                    var expected = value is null ? null : GetWireValue(expectedColumn.ColumnType, value, scale, protocol);
                    if (fixedLength > 0 && expected is string text)
                    {
                        expected = text.PadRight(fixedLength);
                    }

                    var actual = decodedResultSet.Rows[row][column];
                    FuzzAssert.True(AreWireValuesEqual(expected, actual),$"The value {FuzzAssert.Format(value)} of the {expectedColumn.ColumnType} column {expectedColumn.Name} must be decoded as {FuzzAssert.Format(expected)}, not {FuzzAssert.Format(actual)}");
                }
            }
        }
    }

    /// <summary>
    /// Gets the length, in characters, of a char or nchar column: its declared length, or else the length of its longest
    /// value, and at least 1. The values are padded with spaces to it. Returns 0 for the other types.
    /// </summary>
    private static int GetFixedTextLength(TdsResultSet resultSet, int column, TdsClientProtocol protocol)
    {
        var expectedColumn = resultSet.Columns[column];
        if (expectedColumn.ColumnType is not (TdsColumnType.Char or TdsColumnType.NChar))
            return 0;

        var length = expectedColumn.MaxLength ?? resultSet.Rows.Select(row => column < row.Count && row[column] is { } value ? ((string)GetWireValue(expectedColumn.ColumnType, value, 0, protocol)).Length : 0).DefaultIfEmpty(0).Max();
        return Math.Max(length, 1);
    }

    private static bool AreWireValuesEqual(object? expected, object? actual) => (expected, actual) switch
    {
        (byte[] expectedBytes, byte[] actualBytes) => expectedBytes.AsSpan().SequenceEqual(actualBytes),
        (DateTimeOffset expectedOffset, DateTimeOffset actualOffset) => expectedOffset == actualOffset && expectedOffset.Offset == actualOffset.Offset,
        _ => Equals(expected, actual),
    };

    /// <summary>Gets the value a client decodes from a column of the type, as <see cref="TdsWire.ReadTabularResult"/> represents it.</summary>
    private static object GetWireValue(TdsColumnType columnType, object value, byte scale, TdsClientProtocol protocol)
    {
        // Before TDS 7.3, the date and time types are sent as the text SQL Server sends for them
        if (!protocol.IsTds73OrLater && columnType is TdsColumnType.Date or TdsColumnType.Time or TdsColumnType.DateTime2 or TdsColumnType.DateTimeOffset)
        {
            return GetWireValue(columnType, value, scale, protocol with { TdsVersion = TdsClientProtocol.Tds74 }) switch
            {
                DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                TimeSpan time => time.ToString(@"hh\:mm\:ss\.fffffff", CultureInfo.InvariantCulture),
                DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
                var dateTimeOffset => ((DateTimeOffset)dateTimeOffset).ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture),
            };
        }

        return columnType switch
        {
            TdsColumnType.TinyInt or TdsColumnType.SmallInt or TdsColumnType.Int32 or TdsColumnType.Int64 => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            TdsColumnType.Boolean => Convert.ToBoolean(value, CultureInfo.InvariantCulture),
            TdsColumnType.Real => Convert.ToSingle(value, CultureInfo.InvariantCulture),
            TdsColumnType.Double => Convert.ToDouble(value, CultureInfo.InvariantCulture),
            TdsColumnType.Decimal => new TdsWire.DecodedDecimal(Convert.ToDecimal(value, CultureInfo.InvariantCulture) < 0, GetDecimalMagnitude(Convert.ToDecimal(value, CultureInfo.InvariantCulture), scale)!.Value, scale),

            // MONEY is a whole number of ten-thousandths
            TdsColumnType.Money or TdsColumnType.SmallMoney => decimal.Truncate(Convert.ToDecimal(value, CultureInfo.InvariantCulture) * 10000m) / 10000m,
            TdsColumnType.Binary => value as byte[] ?? Encoding.UTF8.GetBytes(value.ToString() ?? ""),
            TdsColumnType.Guid => value as Guid? ?? Guid.Parse((string)value, CultureInfo.InvariantCulture),
            TdsColumnType.Date => DateOnly.FromDateTime(ToDateTime(value)),
            TdsColumnType.Time => value switch
            {
                TimeOnly time => time.ToTimeSpan(),
                _ => (TimeSpan)value,
            },
            TdsColumnType.DateTime => GetDateTimeWireValue(ToDateTime(value)),
            TdsColumnType.DateTime2 => ToDateTime(value),
            TdsColumnType.DateTimeOffset => value as DateTimeOffset? ?? new DateTimeOffset((DateTime)value, TimeSpan.Zero),

            // JSON is sent as UTF-8, or as UTF-16 (nvarchar(max)) to a client that did not negotiate JSONSUPPORT. Neither
            // carries an unpaired surrogate.
            TdsColumnType.Json => RoundTrip(protocol.IsJsonSupported ? Encoding.UTF8 : Encoding.Unicode, value switch
            {
                string text => text,
                JsonNode node => node.ToJsonString(),
                _ => JsonSerializer.Serialize(value),
            }),

            // char, varchar and text values are encoded with code page 1252
            TdsColumnType.Char or TdsColumnType.VarChar or TdsColumnType.Text => RoundTrip(TdsWire.Windows1252, Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""),

            // The other types are sent as UTF-16 text. The encoder replaces an unpaired surrogate with U+FFFD, which is
            // what SqlClient decodes it to anyway.
            _ => Encoding.Unicode.GetString(Encoding.Unicode.GetBytes(columnType is TdsColumnType.NVarChar or TdsColumnType.NChar or TdsColumnType.NText ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : value.ToString() ?? "")),
        };

        static string RoundTrip(Encoding encoding, string text) => encoding.GetString(encoding.GetBytes(text));

        static DateTime ToDateTime(object value) => value switch
        {
            DateOnly date => date.ToDateTime(TimeOnly.MinValue),
            DateTimeOffset dateTimeOffset => dateTimeOffset.DateTime,
            _ => (DateTime)value,
        };
    }

    /// <summary>
    /// Gets the days since 1900-01-01 and the 1/300 seconds of a datetime value, rounded to the nearest as
    /// <see cref="System.Data.SqlTypes.SqlDateTime"/> computes them. A time that rounds up to the end of the day is
    /// midnight of the next day. See <see cref="IsDateTimeOverflow"/> for the range of datetime.
    /// </summary>
    private static TdsWire.DecodedDateTime GetDateTimeWireValue(DateTime value)
    {
        var days = (value.Date - new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)).Days;
        var ticks300 = (uint)(((double)value.TimeOfDay.Ticks / TimeSpan.TicksPerMillisecond * 0.3) + 0.5);
        return ticks300 < 300 * 60 * 60 * 24 ? new(days, ticks300) : new(days + 1, 0);
    }

    /// <summary>
    /// Gets whether a datetime value, once rounded, is out of the range of datetime, from 1753-01-01 to
    /// 9999-12-31 23:59:59.997, which SQL Server rejects.
    /// </summary>
    private static bool IsDateTimeOverflow(DateTime value) => GetDateTimeWireValue(value).Days is < -53690 or > 2958463;

    private static void RunConnection(TdsServerOptions options, RecordingLogger logger, byte[] input, bool usesMars, MemoryStream output, BulkLoadRecorder bulkLoads)
    {
        RunConnectionAsync(options, logger, input, usesMars, output, bulkLoads).GetAwaiter().GetResult();
    }

    private static async Task RunConnectionAsync(TdsServerOptions options, RecordingLogger logger, byte[] input, bool usesMars, MemoryStream output, BulkLoadRecorder bulkLoads)
    {
        var authenticated = false;
        options.BulkLoadHandler = bulkLoads.CreateHandler();
        var closedCount = 0;
        options.ConnectionClosedHandler = (context, cancellationToken) =>
        {
            closedCount++;
            FuzzAssert.Equal(ConnectionId, context.ConnectionId, "The connection closed handler must get the identifier of the connection");
            return ValueTask.CompletedTask;
        };

        var processor = new TdsConnectionProcessor(
            options,
            async (context, cancellationToken) =>
            {
                var result = await Authenticate(context).ConfigureAwait(false);
                authenticated = result.IsAuthenticated;
                return result;
            },
            EchoAsync,
            logger,
            ConnectionId);
        try
        {
            using var stream = new RequestResponseStream(input, usesMars, output);
            await processor.ProcessAsync(stream, stream, RemoteEndPoint, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await processor.DisposeAsync().ConfigureAwait(false);

            // Here because malformed framing, which the callers expect, makes the processor throw
            FuzzAssert.Equal(authenticated ? 1 : 0, closedCount, "The connection closed handler must be called once, and only after a successful login");
        }
    }

    private static ValueTask<TdsAuthenticationResult> Authenticate(TdsAuthenticationContext context)
    {
        // The login fields flow into the responses: the database into an ENVCHANGE token, the user name into an error
        if (context.Password is { } password && password.StartsWith("deny", StringComparison.Ordinal))
            return ValueTask.FromResult(TdsAuthenticationResult.Fail($"Login failed for user '{context.UserName}'."));

        return ValueTask.FromResult(TdsAuthenticationResult.Success(context.Database ?? "master"));
    }

    private static ValueTask<TdsQueryResult> EchoAsync(TdsQueryContext context, CancellationToken cancellationToken)
    {
        foreach (var parameter in context.Parameters)
        {
            CheckParameter(parameter);
        }

        return ValueTask.FromResult(Echo(context));
    }

    /// <summary>
    /// A result that echoes the request in text and Variant columns, which serialize any value, then the parameters again,
    /// each in a column of the type the parser decoded.
    /// </summary>
    private static TdsQueryResult Echo(TdsQueryContext context)
    {
        var result = new TdsQueryResult();
        if (context.CommandText is not null)
        {
            result.InfoMessages.Add(context.CommandText);
        }

        var request = new TdsResultSet();
        request.Columns.Add(new TdsColumn("command_text", TdsColumnType.NVarChar));
        request.Columns.Add(new TdsColumn("procedure_name", TdsColumnType.NVarChar));
        request.Columns.Add(new TdsColumn("complete", TdsColumnType.Boolean, isNullable: false));
        request.Columns.Add(new TdsColumn("parameter_count", TdsColumnType.Int32, isNullable: false));
        request.Rows.Add([context.CommandText, context.ProcedureName, context.HasCompleteParameters, context.Parameters.Count]);
        result.ResultSets.Add(request);

        if (context.Parameters.Count > 0)
        {
            var parameters = new TdsResultSet();
            parameters.Columns.Add(new TdsColumn("name", TdsColumnType.NVarChar));
            parameters.Columns.Add(new TdsColumn("type", TdsColumnType.NVarChar, isNullable: false));
            parameters.Columns.Add(new TdsColumn("value", TdsColumnType.Variant));
            parameters.Columns.Add(new TdsColumn("text", TdsColumnType.NVarChar));
            parameters.Columns.Add(new TdsColumn("binary", TdsColumnType.Binary));
            foreach (var parameter in context.Parameters)
            {
                parameters.Rows.Add([parameter.Name, parameter.Type.ToString(), parameter.IsNull ? null : parameter.Value, parameter.AsString(), parameter.AsBinary()]);
            }

            result.ResultSets.Add(parameters);

            var typed = new TdsResultSet();
            for (var i = 0; i < context.Parameters.Count; i++)
            {
                typed.Columns.Add(new TdsColumn(string.Create(CultureInfo.InvariantCulture, $"p{i}"), context.Parameters[i].Type));
            }

            typed.Rows.Add([.. context.Parameters.Select(parameter => parameter.IsNull ? null : parameter.Value)]);
            result.ResultSets.Add(typed);
        }

        return result;
    }

    /// <summary>The accessors of a decoded parameter return <see langword="null"/> when the value does not convert, they do not throw.</summary>
    private static void CheckParameter(TdsQueryParameter parameter)
    {
        FuzzAssert.True(parameter.Name is not null && parameter.Value is not null, "A parameter must have a name and a value (DBNull for NULL)");
        FuzzAssert.Equal(parameter.Value is DBNull, parameter.IsNull, "IsNull must match a DBNull value");
        FuzzAssert.True(Enum.IsDefined(parameter.Type), $"Unexpected parameter type {parameter.Type}");
        _ = parameter.AsString();
        _ = parameter.AsInt32();
        _ = parameter.AsInt64();
        _ = parameter.AsBoolean();
        _ = parameter.AsDouble();
        _ = parameter.AsDecimal();
        _ = parameter.AsBinary();
        if (parameter.IsNull)
        {
            FuzzAssert.True(parameter.AsString() is null && parameter.AsInt32() is null && parameter.AsBinary() is null, "A NULL parameter must convert to null");
        }

        // Any value goes through the text or binary form the JSON and XML parsers read
        try
        {
            FuzzAssert.True(parameter.AsJson() is not null || parameter.IsNull, "A non-NULL parameter must parse as a JSON object or throw");
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            // A value that is not a JSON object
        }

        try
        {
            FuzzAssert.True(parameter.AsXml() is not null || parameter.IsNull, "A non-NULL parameter must parse as XML or throw");
        }
        catch (XmlException)
        {
            // Documented for a value that is not well-formed XML, or that declares a DTD
        }

        // A datetime counts 1/300 seconds, which the parser rounds to the millisecond as SqlClient does (a smalldatetime
        // counts whole minutes). Sent back as a datetime, the value is unchanged.
        if (parameter is { Type: TdsColumnType.DateTime, Value: DateTime dateTime })
        {
            FuzzAssert.Equal(0L, dateTime.Ticks % TimeSpan.TicksPerMillisecond, "A datetime parameter must be a whole number of milliseconds");
            var wireValue = GetDateTimeWireValue(dateTime);
            var position = 0;
            var roundTrip = TdsQueryRequestParser.TryParseParameter(TdsWire.Parameter("@p", TdsWire.DateTimeN(wireValue.Days, wireValue.Ticks300)), ref position);
            FuzzAssert.Equal<object?>(dateTime, roundTrip?.Value, "A datetime parameter must be unchanged once sent back as a datetime");
        }
    }

    /// <summary>
    /// The processor logs the exceptions it turns into responses; the only expected ones are the PRELOGIN and LOGIN7 payloads
    /// it cannot parse, and, when <paramref name="allowIOExceptions"/> is <see langword="true"/>, the I/O errors that end a
    /// MARS session: a truncated packet, or a session the client closed while the server was writing to it.
    /// </summary>
    private static void CheckLogs(RecordingLogger logger, bool allowIOExceptions = false)
    {
        foreach (var entry in logger.Entries)
        {
            if (entry.Level >= LogLevel.Warning)
                throw new FuzzAssertionException($"The connection processor logged an error: {entry.Message}", entry.Exception ?? new InvalidOperationException(entry.Message));

            if (allowIOExceptions && entry.Exception is IOException)
                continue;

            if (entry.Exception is not null and not InvalidDataException)
                throw new FuzzAssertionException($"Unexpected exception while parsing a login payload: {entry.Message}", entry.Exception);
        }
    }

    /// <summary>Gets the length of a DONE token: its row count has 8 bytes since TDS 7.2, and 4 before.</summary>
    private static int GetDoneLength(TdsClientProtocol protocol) => protocol.IsTds72OrLater ? 13 : 9;

    /// <summary>
    /// Splits the server output into messages, checking the framing of every packet and the DONE token that ends a tabular
    /// result. The packets have at most <paramref name="packetSize"/> bytes, until a message announces another size, which
    /// applies to the messages that follow it. When <paramref name="answersPreLogin"/> is <see langword="true"/>, the first
    /// message is the PRELOGIN response. The messages are read as a client of <paramref name="protocol"/> reads them, until
    /// a LOGINACK token announces another TDS version. When <paramref name="usesMars"/> is <see langword="true"/>, the output
    /// that follows the response of a successful login is made of SMP packets. When <paramref name="allowTruncatedMessage"/>
    /// is <see langword="true"/>, the last message may lack its last packets.
    /// </summary>
    private static List<(byte Type, byte[] Payload)> CheckResponses(byte[] output, int packetSize, bool checkChunks = true, bool answersPreLogin = false, TdsClientProtocol? protocol = null, bool usesMars = false, bool allowTruncatedMessage = false)
    {
        var client = protocol ?? LatestProtocolWithJson;
        var messages = new List<(byte Type, byte[] Payload)>();
        var payload = new List<byte>();
        byte? messageType = null;
        var position = 0;
        while (position < output.Length)
        {
            FuzzAssert.True(output.Length - position >= 8, "The output ends with a truncated packet header");
            var type = output[position];
            var status = output[position + 1];
            var length = BinaryPrimitives.ReadUInt16BigEndian(output.AsSpan(position + 2, 2));
            FuzzAssert.Equal(TdsWire.TabularResult, type, "Every response must be a tabular result");
            FuzzAssert.True(messageType is null || messageType == type, "The packets of a response message must share their type");
            FuzzAssert.True(length >= 8 && length <= packetSize, $"Invalid response packet length {length} (packet size {packetSize})");
            FuzzAssert.True(position + length <= output.Length, "The output ends with a truncated packet");
            messageType = type;
            payload.AddRange(output.AsSpan(position + 8, length - 8));
            position += length;
            if ((status & 0x01) != 0)
            {
                var message = payload.ToArray();
                if (answersPreLogin && messages.Count == 0)
                {
                    // The server has no certificate, so it answers NOT_SUPPORTED, in a copy of the options of the request
                    FuzzAssert.Equal(TdsPreLoginEncryptionMode.NotSupported, TdsPreLoginMessage.ParseEncryptionMode(message), "The PRELOGIN response must advertise NOT_SUPPORTED");
                }
                else
                {
                    // RPC responses end with DONEPROC, the others with DONE.
                    // The DONE token of the login response has the layout of the TDS version its LOGINACK token announces
                    var decoded = TdsWire.ReadTabularResult(message, checkChunks ? packetSize - 8 : null, client);
                    packetSize = decoded.PacketSize ?? packetSize;
                    if (decoded.TdsVersion is { } tdsVersion)
                    {
                        client = client with { TdsVersion = tdsVersion };
                    }

                    var doneLength = GetDoneLength(client);
                    FuzzAssert.True(message.Length >= doneLength && message[^doneLength] is 0xFD or 0xFE, "A tabular result must end with a DONE or DONEPROC token");
                    if (usesMars && decoded.LoginAck is not null)
                    {
                        messages.Add((type, message));
                        messages.AddRange(CheckSmpResponses(output.AsSpan(position), packetSize, client));
                        return messages;
                    }
                }

                messages.Add((type, message));
                payload.Clear();
                messageType = null;
            }
        }

        FuzzAssert.True(allowTruncatedMessage || messageType is null, "The output ends in the middle of a message");
        return messages;
    }

    /// <summary>
    /// Checks the SMP packets that follow the response of a MARS login, and the responses that each session sends. A
    /// session stops when the client closes it, or when the input ends, so its last response may be incomplete.
    /// </summary>
    internal static List<(byte Type, byte[] Payload)> CheckSmpResponses(ReadOnlySpan<byte> output, int packetSize, TdsClientProtocol protocol)
    {
        const int SmpHeaderLength = 16;
        var sessionOutputs = new List<List<byte>>();
        var currentSessionOutputs = new Dictionary<ushort, (List<byte> Output, uint SequenceNumber)>();
        while (!output.IsEmpty)
        {
            FuzzAssert.True(output.Length >= SmpHeaderLength, "The output ends with a truncated SMP header");
            FuzzAssert.Equal((byte)0x53, output[0], "Every packet of a MARS connection must be an SMP packet");
            var flags = output[1];
            var sessionId = BinaryPrimitives.ReadUInt16LittleEndian(output[2..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(output[4..]);
            var sequenceNumber = BinaryPrimitives.ReadUInt32LittleEndian(output[8..]);
            FuzzAssert.True(flags is 0x02 or 0x04 or 0x08, $"The server must only send ACK, FIN and DATA packets, not 0x{flags:X2}");
            FuzzAssert.True(length >= SmpHeaderLength && length <= output.Length, "The output ends with a truncated SMP packet");
            if (flags != 0x08)
            {
                // A client drops the connection when a control packet carries the number of a DATA packet it did not receive
                FuzzAssert.Equal((uint)SmpHeaderLength, length, "An SMP control packet must have no payload");
                var lastSequenceNumber = currentSessionOutputs.TryGetValue(sessionId, out var controlledSession) ? controlledSession.SequenceNumber : 0;
                FuzzAssert.Equal(lastSequenceNumber, sequenceNumber, "An SMP control packet must carry the number of the last DATA packet of its session");
                if (flags == 0x04)
                {
                    // A client may open a session again with the identifier of a closed one, which numbers its DATA
                    // packets from 1 again
                    currentSessionOutputs.Remove(sessionId);
                }
            }
            else
            {
                // Each DATA packet carries one TDS packet. The DATA packets of a session are numbered from 1.
                var data = output[SmpHeaderLength..(int)length];
                FuzzAssert.True(data.Length >= 8 && BinaryPrimitives.ReadUInt16BigEndian(data[2..]) == data.Length, "An SMP DATA packet must carry one TDS packet");
                if (!currentSessionOutputs.TryGetValue(sessionId, out var session))
                {
                    session = ([], 0);
                    sessionOutputs.Add(session.Output);
                }

                FuzzAssert.Equal(session.SequenceNumber + 1, sequenceNumber, "The DATA packets of a session must be numbered in sequence from 1");
                session.Output.AddRange(data);
                currentSessionOutputs[sessionId] = (session.Output, sequenceNumber);
            }

            output = output[(int)length..];
        }

        var messages = new List<(byte Type, byte[] Payload)>();
        foreach (var sessionOutput in sessionOutputs)
        {
            messages.AddRange(CheckResponses([.. sessionOutput], packetSize, protocol: protocol, allowTruncatedMessage: true));
        }

        return messages;
    }

    private static bool IsError(byte[] tabularResult) => tabularResult is [0xAA, ..];

    private static TdsQueryEngineOptions CreateQueryEngineOptions(QueryEngineAuthorization authorization, bool useOtherProvider = false)
    {
        var options = new TdsQueryEngineOptions();
        options.IsAuthorized = authorization switch
        {
            QueryEngineAuthorization.DenyOrders => (_, resourceKind, resourceName) => !string.Equals(resourceName, resourceKind is TdsQueryEngineResourceKind.StoredProcedure ? DeniedProcedureName : "orders", StringComparison.OrdinalIgnoreCase),
            QueryEngineAuthorization.DenyAll => (_, _, _) => false,
            QueryEngineAuthorization.DenyStoredProcedures => (_, resourceKind, _) => resourceKind is not TdsQueryEngineResourceKind.StoredProcedure,

            // The rows of the table can be modified, but not read
            QueryEngineAuthorization.DenyReadingProducts => (_, resourceKind, resourceName) => resourceKind is not TdsQueryEngineResourceKind.QueryRoot || resourceName is not "products",
            _ => options.IsAuthorized,
        };
        var isAuthorized = options.IsAuthorized;
        options.IsAuthorized = (context, resourceKind, resourceName) =>
        {
            var names = resourceKind is TdsQueryEngineResourceKind.StoredProcedure ? options.StoredProcedures.Keys : options.QueryRoots.Select(queryRoot => queryRoot.Name);
            FuzzAssert.True(names.Contains(resourceName, StringComparer.Ordinal), $"The authorization handler must receive the registered name of the resource, not {resourceName}");
            var result = isAuthorized(context, resourceKind, resourceName);
            s_isAccessDenied |= !result;
            return result;
        };

        // The procedures cannot fail: the engine converts the RPC parameters to their parameter types, or reports an error
        options.StoredProcedures.Add("get_customer", (int id) => Customers.AsQueryable().Where(customer => customer.Id == id));
        options.StoredProcedures.Add("find_customers", FindCustomers);
        options.StoredProcedures.Add("echo_types", EchoTypes);
        options.StoredProcedures.Add("add", (long a, long b) => Task.FromResult(unchecked(a + b)));
        options.StoredProcedures.Add("text_length", (string? text) => ValueTask.FromResult(text?.Length));
        options.StoredProcedures.Add("nothing", () => { });
        options.StoredProcedures.Add("complete", (CancellationToken cancellationToken) => Task.Delay(0, cancellationToken));
        options.StoredProcedures.Add("result", (TdsQueryContext context) =>
        {
            var result = new TdsQueryResult();
            result.InfoMessages.Add(string.Create(CultureInfo.InvariantCulture, $"{context.Parameters.Count} parameters"));
            return result;
        });
        options.StoredProcedures.Add(DeniedProcedureName, () => Customers);

        // Custom scalar functions get the translated arguments, whatever their types
        options.AddScalarFunction("FUZZ_TEXT", arguments => arguments is [var argument]
            ? Expression.Call(typeof(Convert).GetMethod(nameof(Convert.ToString), [typeof(object), typeof(IFormatProvider)])!, Expression.Convert(argument, typeof(object)), Expression.Constant(CultureInfo.InvariantCulture, typeof(IFormatProvider)))
            : Expression.Constant(null, typeof(string)));
        options.AddScalarFunction("FUZZ_COALESCE", arguments => arguments is [var first, var second] && first.Type == second.Type && !first.Type.IsValueType
            ? Expression.Coalesce(first, second)
            : arguments.Count > 0 ? arguments[0] : Expression.Constant(null, typeof(object)));

        // A recursive common table expression can grow exponentially, or without end with MAXRECURSION 0
        options.MaxRecursiveCommonTableExpressionRows = 1000;
        options.AddQueryRoot("customers", _ => CreateRoot(Customers.AsQueryable()));
        options.AddQueryRoot("employees", _ => CreateRoot(new[] { new Employee(1, "Alice", null), new Employee(2, "Bob", 1), new Employee(3, "Carol", 1), new Employee(4, "Dave", 2), new Employee(5, "Eve", 4) }.AsQueryable()));

        // Each request reads new rows, so an UPDATE does not change the rows of the next input
        options.AddQueryRoot("products", _ => CreateRoot(new[] { new Product { Id = 1, Name = "Keyboard", Price = 49.90m, Stock = 5 }, new Product { Id = 2, Name = "Mouse", Price = 19.50m } }.AsQueryable()), new TdsQueryRootWriteHandlers<Product>
        {
            Insert = (_, rows, _) => CountModifiedRows(rows),
            Update = (_, rows, _) => CountModifiedRows(rows),
            Delete = (_, rows, _) => CountModifiedRows(rows),
        });
        options.AddQueryRoot("orders", _ => CreateRoot(new[] { new Order(1, "North", 10), new Order(2, "North", 20), new Order(3, "South", 5) }.AsQueryable()));
        options.AddQueryRoot("nullable_customers", _ => CreateRoot(new[] { new NullableCustomer(1, "Alice", 100), new NullableCustomer(2, "Bob", 5), new NullableCustomer(3, null, null) }.AsQueryable()));
        options.AddQueryRoot("json_docs", _ => CreateRoot(new[]
        {
            new JsonDocumentRow(1, """{"name":"Alice","address":{"city":"Paris"},"items":[1,2]}"""),
            new JsonDocumentRow(2, """{"name":"Bob"}"""),
            new JsonDocumentRow(3, "{ invalid }"),
            new JsonDocumentRow(4, null),
        }.AsQueryable()));
        options.AddQueryRoot("xml_docs", _ => CreateRoot(new[]
        {
            new XmlDocumentRow(1, "<root><item id=\"1\">Alpha</item><item id=\"2\">Beta</item></root>"),
            new XmlDocumentRow(2, "<root><item id=\"3\">Gamma</item></root>"),
        }.AsQueryable()));
        return options;

        IQueryable<T> CreateRoot<T>(IQueryable<T> source) => useOtherProvider ? new OtherProviderQueryable<T>(source, expression: null) : source;
    }

    private static ValueTask CountModifiedRows(IReadOnlyList<Product> rows)
    {
        FuzzAssert.True(rows.Count > 0, "A write handler must not be called without rows");
        var readsProductColumns = s_readsProductColumns;
        foreach (var row in rows)
        {
            FuzzAssert.True(row is not null, "A write handler must not receive a null row");
            FuzzAssert.True(row.Name is not null, "A non-nullable column must not be set to NULL");
        }

        // This handler reads the columns, not the query engine
        s_readsProductColumns = readsProductColumns;
        s_modifiedRows += rows.Count;
        return ValueTask.CompletedTask;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSessionSeeds()
    {
        var preLogin = TdsWire.Message(TdsWire.PreLogin, TdsWire.PreLoginPayload(TdsWire.EncryptionNotSupported));
        var login = TdsWire.Message(TdsWire.Login7, TdsWire.Login7Payload("sa", "Password123!", "fuzz", "master"));
        yield return Seed("empty", []);
        yield return Seed("prelogin", preLogin);
        yield return Seed("prelogin-encryption-off", TdsWire.Message(TdsWire.PreLogin, TdsWire.PreLoginPayload(TdsWire.EncryptionOff)));
        yield return Seed("prelogin-encryption-required", TdsWire.Message(TdsWire.PreLogin, TdsWire.PreLoginPayload(TdsWire.EncryptionRequired)));
        yield return Seed("prelogin-minimal", TdsWire.Message(TdsWire.PreLogin, [0x01, 0x00, 0x06, 0x00, 0x01, 0xFF, 0x02]));
        yield return Seed("login-empty-fields", [.. preLogin, .. TdsWire.Message(TdsWire.Login7, new byte[94])]);
        yield return Seed("login-sspi", [.. preLogin, .. TdsWire.Message(TdsWire.Login7, TdsWire.Login7Payload(null, null, "fuzz", null, [0x4E, 0x54, 0x4C, 0x4D, 0x53, 0x53, 0x50, 0x00, 0x01]))]);
        yield return Seed("login-denied", [.. preLogin, .. TdsWire.Message(TdsWire.Login7, TdsWire.Login7Payload("guest", "deny", "fuzz", "master"))]);
        yield return Seed("sql-batch", [.. preLogin, .. login, .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 1"))]);
        yield return Seed("sql-batch-without-headers", [.. preLogin, .. login, .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT name FROM sys.databases", withAllHeaders: false))]);
        yield return Seed("sql-batch-split", [.. preLogin, .. login, .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT * FROM customers WHERE Id = 1"), chunkSize: 9)]);
        yield return Seed("rpc", [.. preLogin, .. login, .. TdsWire.Message(TdsWire.Rpc, CreateExecuteSqlPayload())]);
        yield return Seed("rpc-then-attention", [.. preLogin, .. login, .. TdsWire.Message(TdsWire.Rpc, CreateExecuteSqlPayload()), .. TdsWire.Message(TdsWire.Attention, [])]);
        yield return Seed("sql-batch-ignored-attention", [.. preLogin, .. login, .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("DELETE FROM customers; DELETE FROM orders"), chunkSize: 30, ignore: true), .. TdsWire.Message(TdsWire.Attention, []), .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 1"))]);
        yield return Seed("attention", [.. preLogin, .. login, .. TdsWire.Message(TdsWire.Attention, []), .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 2"))]);
        yield return Seed("unsupported-packet", [.. preLogin, .. login, .. TdsWire.Message(0x0E, [0x01, 0x02]), .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 3"))]);
        yield return Seed("login-first", login);

        // MARS: after the login, each TDS packet travels in an SMP DATA packet of its session
        var marsPreLogin = TdsWire.Message(TdsWire.PreLogin, TdsWire.MarsPreLoginPayload(TdsWire.EncryptionNotSupported));
        yield return Seed("mars", [
            .. marsPreLogin,
            .. login,
            .. TdsWire.SmpPacket(0x01, 0, 0, 4),
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 1"))),
            .. TdsWire.SmpPacket(0x01, 1, 0, 4),
            .. TdsWire.SmpPacket(0x08, 1, 1, 4, TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT * FROM customers"))),
            .. TdsWire.SmpPacket(0x02, 0, 1, 6),
            .. TdsWire.SmpPacket(0x04, 0, 1, 6),
        ]);

        // A DATA packet beyond the receive window the server advertised, or that repeats a sequence number, closes the connection
        yield return Seed("mars-beyond-window", [
            .. marsPreLogin,
            .. login,
            .. TdsWire.SmpPacket(0x01, 0, 0, 4),
            .. TdsWire.SmpPacket(0x08, 0, 5, 4, TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 1"))),
        ]);
        yield return Seed("mars-repeated-sequence-number", [
            .. marsPreLogin,
            .. login,
            .. TdsWire.SmpPacket(0x01, 0, 0, 4),
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 1"))),
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 2"))),
        ]);

        // The SQL Server ODBC driver of Windows speaks TDS 7.1: its LOGIN7 has no ibChangePassword and cbSSPILong
        var tds71Login = TdsWire.Message(TdsWire.Login7, TdsWire.Login7Payload("sa", "Password123!", "fuzz", "master", tdsVersion: TdsClientProtocol.Tds71));
        yield return Seed("tds71-sql-batch", [.. preLogin, .. tds71Login, .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 1", withAllHeaders: false))]);
        yield return Seed("tds71-login-denied", [.. preLogin, .. TdsWire.Message(TdsWire.Login7, TdsWire.Login7Payload("guest", "deny", "fuzz", "master", tdsVersion: TdsClientProtocol.Tds71))]);
        yield return Seed("tds71-rpc", [.. preLogin, .. tds71Login, .. TdsWire.Message(TdsWire.Rpc, TdsWire.RpcPayload("dbo.GetTotal", TdsWire.Parameter("", TdsWire.NVarChar("West")), TdsWire.Parameter("", TdsWire.IntN(4, null), status: 1)))]);
        yield return Seed("tds72-sql-batch", [.. preLogin, .. TdsWire.Message(TdsWire.Login7, TdsWire.Login7Payload("sa", "Password123!", "fuzz", "master", tdsVersion: TdsClientProtocol.Tds72)), .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("SELECT 1"))]);
        yield return Seed("bulk-copy", [.. preLogin, .. login, .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload(SqlClientMetadataQuery)), .. TdsWire.Message(TdsWire.SqlBatch, TdsWire.SqlBatchPayload(SqlClientInsertBulk)), .. TdsWire.Message(TdsWire.BulkLoad, Convert.FromHexString(SqlClientBulkLoad), chunkSize: 100)]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMessagesSeeds()
    {
        yield return Seed("nothing", [3]);
        yield return Seed("sql-batch", CreateMessagesInput(3, (0x00, TdsWire.SqlBatchPayload("SELECT 1"))));
        yield return Seed("sql-batch-split", CreateMessagesInput(0, (0x0C, TdsWire.SqlBatchPayload("SELECT Id, Name FROM customers ORDER BY Name"))));
        yield return Seed("rpc", CreateMessagesInput(3, (0x01, CreateExecuteSqlPayload())));
        yield return Seed("rpc-split-attention", CreateMessagesInput(1, (0x85, CreateExecuteSqlPayload())));

        // SqlClient cancels a request it is still sending with a last packet that carries IGNORE, then sends an ATTENTION:
        // the server answers the attention only, and the next request as usual
        yield return Seed("sql-batch-ignored-attention", CreateMessagesInput(3, (0x87, (byte)(TdsWire.SqlBatch | 0x80), TdsWire.SqlBatchPayload("DELETE FROM customers; DELETE FROM orders")), (0x00, null, TdsWire.SqlBatchPayload("SELECT 1"))));
        yield return Seed("rpc-ignored-attention", CreateMessagesInput(3, (0x8B, (byte)(TdsWire.Rpc | 0x80), CreateExecuteSqlPayload()), (0x01, null, CreateExecuteSqlPayload())));
        yield return Seed("bulk-load-ignored", CreateMessagesInput(3, (0x00, null, TdsWire.SqlBatchPayload("insert bulk db..Orders ([Id] Int) with (TABLOCK)")), (0x83, (byte)(TdsWire.BulkLoad | 0x80), Convert.FromHexString(SqlClientBulkLoad))));

        yield return Seed("rpc-by-name", CreateMessagesInput(2, (0x01, TdsWire.RpcPayload("dbo.GetCustomer", TdsWire.Parameter("@id", TdsWire.IntN(4, 1)), TdsWire.Parameter("@name", TdsWire.NVarChar("Alice"), status: 1)))));
        yield return Seed("all-types", CreateMessagesInput(6, (0x01, CreateAllTypesPayload())));
        yield return Seed("all-types-json-support", CreateMessagesInput((byte)(6 + (PacketSizes.Length * ClientPacketSizes.Length)), (0x01, CreateAllTypesPayload())));
        yield return Seed("nulls-json-support", CreateMessagesInput((byte)(3 + (PacketSizes.Length * ClientPacketSizes.Length)), (0x01, CreateNullsPayload())));

        // The first byte selects the TDS version of the client after the packet sizes and JSONSUPPORT, which TDS 7.1 and 7.2 ignore
        foreach (var (version, name) in ((int, string)[])[(1, "tds71"), (2, "tds72")])
        {
            var optionsByte = (byte)(6 + (version * PacketSizes.Length * ClientPacketSizes.Length * 2));
            yield return Seed($"all-types-{name}", CreateMessagesInput(optionsByte, (0x01, CreateAllTypesPayload())));
            yield return Seed($"nulls-{name}", CreateMessagesInput(optionsByte, (0x01, CreateNullsPayload())));
            yield return Seed($"all-types-json-support-{name}", CreateMessagesInput((byte)(optionsByte + (PacketSizes.Length * ClientPacketSizes.Length)), (0x01, CreateAllTypesPayload())));
            yield return Seed($"rpc-by-name-{name}", CreateMessagesInput(optionsByte, (0x01, TdsWire.RpcPayload("dbo.GetTotal", TdsWire.Parameter("", TdsWire.NVarChar("West")), TdsWire.Parameter("", TdsWire.IntN(4, null), status: 1)))));
            yield return Seed($"sql-batch-attention-{name}", CreateMessagesInput(optionsByte, (0x80, TdsWire.SqlBatchPayload("SELECT 1", withAllHeaders: false))));
        }
        for (var i = 0; i < PacketSizes.Length * ClientPacketSizes.Length; i++)
        {
            yield return Seed($"packet-size-{i}", CreateMessagesInput((byte)i, (0x00, TdsWire.SqlBatchPayload(new string('x', 9000)))));
        }

        yield return Seed("long-text", CreateMessagesInput(0, (0x00, TdsWire.SqlBatchPayload(new string('x', 300) + "\u00E9\U0001F600"))));
        yield return Seed("mixed", CreateMessagesInput(3, (0x02, []), (0x03, [0x01]), (0x40, TdsWire.SqlBatchPayload("SELECT 2")), (0x01, TdsWire.RpcPayload(13))));
        yield return Seed("transaction", CreateMessagesInput(3, (0x03, [.. TdsWire.AllHeaders(), 0x05, 0x00, 0x02, 0x02, 0x74, 0x00]), (0x03, [.. TdsWire.AllHeaders(), 0x09, 0x00, 0x02, 0x73, 0x00]), (0x03, [.. TdsWire.AllHeaders(), 0x08, 0x00, 0x02, 0x73, 0x00, 0x00]), (0x03, [.. TdsWire.AllHeaders(), 0x07, 0x00, 0x00, 0x01, 0x00, 0x00]), (0x03, [.. TdsWire.AllHeaders(), 0x05, 0x00, 0x00, 0x00])));
        foreach (var seed in GetBulkCopyMessagesSeeds())
        {
            yield return seed;
        }
    }

    private static (string Name, byte[] Data) Seed(string name, byte[] data) => (name, data);

    private static byte[] CreateMessagesInput(byte packetSize, params (byte Header, byte[] Payload)[] messages)
    {
        return CreateMessagesInput(packetSize, [.. messages.Select(message => (message.Header, (byte?)null, message.Payload))]);
    }

    /// <summary>Creates an input of tds-messages. A raw packet type is the transaction manager, unless the message has another one.</summary>
    private static byte[] CreateMessagesInput(byte packetSize, params (byte Header, byte? PacketType, byte[] Payload)[] messages)
    {
        var result = new List<byte> { packetSize };
        foreach (var (header, packetType, payload) in messages)
        {
            result.Add(header);
            if ((header & 0x03) == 3)
            {
                result.Add(packetType ?? TdsWire.TransactionManager);
            }

            result.Add((byte)payload.Length);
            result.Add((byte)(payload.Length >> 8));
            result.AddRange(payload);
        }

        return [.. result];
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRequestParserSeeds()
    {
        yield return Seed("sql-batch", [0, .. TdsWire.SqlBatchPayload("SELECT 1")]);
        yield return Seed("sql-batch-without-headers", [0, .. TdsWire.SqlBatchPayload("SELECT @@VERSION", withAllHeaders: false)]);
        yield return Seed("rpc-sp-executesql", [1, .. CreateExecuteSqlPayload()]);
        yield return Seed("rpc-all-types", [1, .. CreateAllTypesPayload()]);
        yield return Seed("rpc-all-types-without-json-support", [3, .. CreateAllTypesPayload()]);
        yield return Seed("rpc-too-many-parameters", [1, .. TdsWire.RpcPayload("p", [.. Enumerable.Repeat(TdsWire.Parameter("", [0x28, 0x00]), TdsQueryRequestParser.MaxParameterCount + 1)])]);
        yield return Seed("rpc-nulls", [1, .. CreateNullsPayload()]);
        yield return Seed("rpc-nulls-without-json-support", [3, .. CreateNullsPayload()]);
        yield return Seed("rpc-by-name", [1, .. TdsWire.RpcPayload("dbo.GetCustomer", TdsWire.Parameter("@id", TdsWire.IntN(8, long.MinValue)))]);
        yield return Seed("rpc-prepare", [1, .. TdsWire.RpcPayload(11, TdsWire.Parameter("@handle", TdsWire.IntN(4, null), status: 1), TdsWire.Parameter("@params", TdsWire.NVarChar("@p0 int")), TdsWire.Parameter("@stmt", TdsWire.NVarChar("SELECT @p0")))]);
        yield return Seed("rpc-varchar-collations", [1, .. CreateVarCharPayload()]);
        yield return Seed("rpc-long-values", [1, .. CreateLongValuesPayload()]);
        yield return Seed("rpc-ntext-negative-length", [1, .. TdsWire.RpcPayload("p", TdsWire.Parameter("@v", [0x63, 0x04, 0x00, 0x00, 0x00, .. TdsWire.DefaultCollation, 0xFE, 0xFF, 0xFF, 0xFF]))]);
        yield return Seed("rpc-ntext-length-overflow", [1, .. TdsWire.RpcPayload("p", TdsWire.Parameter("@v", [0x63, 0x04, 0x00, 0x00, 0x00, .. TdsWire.DefaultCollation, 0xFF, 0xFF, 0xFF, 0x7F]))]);
        yield return Seed("rpc-date-out-of-range", [1, .. TdsWire.RpcPayload("p", TdsWire.Parameter("@d", [0x28, 0x03, 0xFF, 0xFF, 0xFF]))]);

        // .003, .007, .123, .997 and the last 1/300 second of a day (23:59:59.997), then one past the end of the day
        yield return Seed("rpc-datetime-fractions", [1, .. TdsWire.RpcPayload(
            "p",
            TdsWire.Parameter("@a", TdsWire.DateTimeN(45000, 1)),
            TdsWire.Parameter("@b", TdsWire.DateTimeN(45000, 2)),
            TdsWire.Parameter("@c", TdsWire.DateTimeN(45000, 37)),
            TdsWire.Parameter("@d", TdsWire.DateTimeN(45000, 299)),
            TdsWire.Parameter("@e", TdsWire.DateTimeN(45000, (300 * 60 * 60 * 24) - 1)),
            TdsWire.Parameter("@f", TdsWire.DateTimeN(45000, 300 * 60 * 60 * 24)))]);

        // The first byte selects the TDS version of the client from its third bit: the older ones read other types
        for (var version = 1; version < ClientTdsVersions.Length; version++)
        {
            yield return Seed($"rpc-all-types-tds-{ClientTdsVersions[version]:x8}", [(byte)(1 | (version << 2)), .. CreateAllTypesPayload()]);
            yield return Seed($"rpc-nulls-tds-{ClientTdsVersions[version]:x8}", [(byte)(1 | (version << 2)), .. CreateNullsPayload()]);
            yield return Seed($"rpc-long-values-tds-{ClientTdsVersions[version]:x8}", [(byte)(1 | (version << 2)), .. CreateLongValuesPayload()]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLongParameterSeeds()
    {
        yield return Seed("ntext", [0, 6, .. TdsWire.DefaultCollation, .. Encoding.Unicode.GetBytes("SELECT @p0")]);
        yield return Seed("ntext-empty", [0, 6, .. TdsWire.DefaultCollation]);
        yield return Seed("ntext-long", [0, 255, .. TdsWire.DefaultCollation, .. Encoding.Unicode.GetBytes(new string('\u00E9', 4001))]);
        yield return Seed("text", [1, 6, .. TdsWire.DefaultCollation, 0x63, 0x61, 0x66, 0xE9]);
        yield return Seed("text-utf8", [1, 0, 0x09, 0x04, 0xD0, 0x04, 0x00, .. "\u00E9"u8]);
        yield return Seed("text-unknown-collation", [1, 6, 0x00, 0x00, 0x00, 0x00, 0x00, 0x61]);
        yield return Seed("image", [2, 6, 0x01, 0x02, 0x03]);
        yield return Seed("image-empty", [2, 6]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLoginSeeds()
    {
        yield return Seed("empty-fields", new byte[94]);
        yield return Seed("short", new byte[93]);
        yield return Seed("tds71-empty-fields", [0, 0, 0, 0, 0x01, 0x00, 0x00, 0x71, .. new byte[78]]);
        yield return Seed("tds71-short", [0, 0, 0, 0, 0x01, 0x00, 0x00, 0x71, .. new byte[77]]);
        yield return Seed("tds72-short", [0, 0, 0, 0, 0x02, 0x00, 0x09, 0x72, .. new byte[78]]);
        yield return Seed("tds71-fields", TdsWire.Login7Payload("sa", "Password123!", "Microsoft SQL Server ODBC Driver", "master", tdsVersion: TdsClientProtocol.Tds71));
        yield return Seed("tds71-sspi", TdsWire.Login7Payload(null, null, "app", null, [0x4E, 0x54, 0x4C, 0x4D, 0x53, 0x53, 0x50, 0x00, 0x01, 0x00, 0x00, 0x00], tdsVersion: TdsClientProtocol.Tds71));
        yield return Seed("fields", TdsWire.Login7Payload("sa", "Password123!", "Microsoft SqlClient Data Provider", "master"));
        yield return Seed("unicode", TdsWire.Login7Payload("us\u00E9r", "p\u00E2ss\U0001F511", "app", "d\u00E9"));
        foreach (var packetSize in ClientPacketSizes)
        {
            yield return Seed($"packet-size-{packetSize}", TdsWire.Login7Payload("sa", "Password123!", "app", "master", packetSize: packetSize));
        }

        yield return Seed("sspi", TdsWire.Login7Payload(null, null, "app", null, [0x4E, 0x54, 0x4C, 0x4D, 0x53, 0x53, 0x50, 0x00, 0x01, 0x00, 0x00, 0x00]));
        yield return Seed("json-support", TdsWire.Login7Payload("sa", "Password123!", "app", "master", featureExtension: JsonSupportFeatureExtension));
        yield return Seed("json-support-after-sspi", TdsWire.Login7Payload(null, null, "app", null, [0x4E, 0x54, 0x4C, 0x4D], featureExtension: [0x0D, 0x01, 0x00, 0x00, 0x00, 0x02, 0xFF]));
        yield return Seed("json-support-version-0", TdsWire.Login7Payload("sa", null, null, null, featureExtension: [0x0D, 0x01, 0x00, 0x00, 0x00, 0x00, 0xFF]));
        yield return Seed("json-support-without-data", TdsWire.Login7Payload("sa", null, null, null, featureExtension: [0x0D, 0x00, 0x00, 0x00, 0x00, 0xFF]));
        yield return Seed("feature-ext-without-terminator", TdsWire.Login7Payload("sa", null, null, null, featureExtension: [0x0A, 0x00, 0x00, 0x00, 0x00, 0x0D, 0x01, 0x00, 0x00, 0x00, 0x01]));
        yield return Seed("feature-ext-overrun", TdsWire.Login7Payload("sa", null, null, null, featureExtension: [0x0A, 0xFF, 0xFF, 0xFF, 0xFF, 0x0D, 0x01, 0x00, 0x00, 0x00, 0x01, 0xFF]));
        var truncated = TdsWire.Login7Payload("sa", null, null, null, featureExtension: JsonSupportFeatureExtension);
        yield return Seed("feature-ext-truncated", truncated[..^3]);
        yield return Seed("feature-ext-offset-out-of-range", [.. truncated[..^(4 + JsonSupportFeatureExtension.Length)], 0xFF, 0xFF, 0xFF, 0xFF]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPreLoginSeeds()
    {
        yield return Seed("empty", []);
        yield return Seed("not-supported", TdsWire.PreLoginPayload(TdsWire.EncryptionNotSupported));
        yield return Seed("off", TdsWire.PreLoginPayload(TdsWire.EncryptionOff));
        yield return Seed("required", TdsWire.PreLoginPayload(TdsWire.EncryptionRequired));
        yield return Seed("minimal", new byte[] { 0x01, 0x00, 0x06, 0x00, 0x01, 0xFF, 0x02 });

        // VERSION, ENCRYPTION, INSTOPT, THREADID, MARS, as SqlClient sends them
        yield return Seed("sqlclient", new byte[]
        {
            0x00, 0x00, 0x1A, 0x00, 0x06, 0x01, 0x00, 0x20, 0x00, 0x01, 0x02, 0x00, 0x21, 0x00, 0x01, 0x03, 0x00, 0x22, 0x00, 0x04, 0x04, 0x00, 0x26, 0x00, 0x01, 0xFF,
            0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        });

        // The same, with the instance name SALES in INSTOPT, as SqlClient sends it to connect to host\SALES
        yield return Seed("sqlclient-instance", new byte[]
        {
            0x00, 0x00, 0x1A, 0x00, 0x06, 0x01, 0x00, 0x20, 0x00, 0x01, 0x02, 0x00, 0x21, 0x00, 0x06, 0x03, 0x00, 0x27, 0x00, 0x04, 0x04, 0x00, 0x2B, 0x00, 0x01, 0xFF,
            0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, (byte)'S', (byte)'A', (byte)'L', (byte)'E', (byte)'S', 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        });

        // Two TRACEID options describe the same 60000 bytes: answering them would not fit the 16-bit offsets of the response
        var overlapping = new byte[16 + 60000];
        overlapping[0] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(overlapping.AsSpan(1, 2), 16);
        BinaryPrimitives.WriteUInt16BigEndian(overlapping.AsSpan(3, 2), 1);
        for (var position = 5; position < 15; position += 5)
        {
            overlapping[position] = 0x05;
            BinaryPrimitives.WriteUInt16BigEndian(overlapping.AsSpan(position + 1, 2), 16);
            BinaryPrimitives.WriteUInt16BigEndian(overlapping.AsSpan(position + 3, 2), 60000);
        }

        overlapping[15] = 0xFF;
        overlapping[16] = 0x02;
        yield return Seed("overlapping-options", overlapping);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScalarExpressionSeeds()
    {
        (int Operation, int LeftType, int RightType, long Left, long Right, string Text)[] cases =
        [
            (0, 2, 2, int.MaxValue, 1, "abc"),
            (1, 2, 2, int.MinValue, 1, "a b "),
            (2, 2, 2, 65536, 65536, ""),
            (3, 2, 2, int.MinValue, -1, "it's"),
            (4, 3, 3, long.MinValue, -1, "abc"),
            (3, 3, 0, 5, 0, "\t a "),
            (0, 3, 2, long.MaxValue, 1, "\u00E9\u00E8"),
            (1, 0, 0, 0, 255, "abcdef"),
            (2, 0, 1, 255, -32768, "abc"),
            (2, 3, 3, 4294967296, 4294967296, "x"),
        ];
        for (var i = 0; i < cases.Length; i++)
        {
            var (operation, leftType, rightType, left, right, text) = cases[i];
            var header = new byte[19];
            header[0] = (byte)operation;
            header[1] = (byte)leftType;
            header[2] = (byte)rightType;
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(3), left);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(11), right);
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"scalar-{i}"), header, text);
        }
    }

    /// <summary>The SQL texts of the query engine tests.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetLikePatternSeeds()
    {
        // The patterns of the LIKE tests of the query engine, against the names of the customers
        (string Pattern, char? Escape)[] patterns =
        [
            ("A%", null), ("%i%", null), ("[A-C]_%", null), ("_li%", null), ("B%!_!%", '!'), ("%e", null), ("Bob", null), ("_ob", null), ("A%e", null), ("D_v%", null), ("%", null), ("", null),
            ("_____", null), ("%_%_%_%_%_%", null), ("[AB]%", null), ("[^AB]%", null), ("[C-A]%", null), ("%[dD]", null), ("[-B]%", null), ("[B-]%", null), ("[]%", null), ("[^]%", null),
            ("[A", null), ("%[A", null), ("Bob.*", null), ("Bo!b", '!'), ("Bob!", '!'), ("%!%", '!'), ("%![x]", '!'), ("%[!x]", '!'), ("Bob%%", '%'), ("%__", '_'),
        ];
        var index = 0;
        foreach (var (pattern, escape) in patterns)
        {
            foreach (var value in (string[])["Alice", "Bob", "David", ""])
            {
                var selector = (byte)Array.IndexOf(LikeEscapeCharacters, escape);
                yield return (string.Create(CultureInfo.InvariantCulture, $"like-{index++}"), [selector, .. FuzzText.Encode(pattern), 0, .. FuzzText.Encode(value)]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetQueryEngineSeeds()
    {
        var index = 0;
        foreach (var commandText in GetQueryEngineTestCommandTexts())
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"test-{index++}"), commandText);
        }

        index = 0;
        foreach (Match match in InlineDataRegex().Matches(FuzzResources.ReadText(typeof(TdsServerFuzzTargets).Assembly, "TdsQueryEngineTests.cs")))
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"inline-data-{index++}"), Regex.Unescape(match.Groups["text"].Value));
        }

        yield return FuzzSeed.FromText("json-path-too-many-nodes", "SELECT JSON_VALUE('[[[[1,2,3]]]]', '$..*..*') AS X FROM customers");
        foreach (var expression in (string[])
            [
                "Score + 1", "-CAST(Score AS tinyint)", "Name + 'z' + Score", "Name || 'z'", "Score / CAST(0 AS float)", "2147483647 + Id", "SQRT(-Score)", "POWER(Score, 400)", "ROUND(Score, -1, 1)", "LOG(Score, 10)",
                "SUBSTRING(Name, 0, 3)", "STUFF(Name, Id, 1, 'x')", "RIGHT(Name, Score)", "LEN(Name + '  ')", "CAST(Name AS varchar(2))", "CAST(Score AS nvarchar(2))", "CAST(1234.567 AS decimal(6, 2))", "CONVERT(char(10), Name)", "TRY_CAST('' AS int)",
                "CAST('20240229' AS date)", "DATEDIFF(week, '2024-01-06', '2024-01-07')", "DATEDIFF(year, '2023-12-31', '2024-01-01')", "DATEDIFF(second, '1900-01-01', '2024-01-01')", "EOMONTH('2024-01-31', Score)", "NULLIF(Id, 2.7)", "IIF(Id > 1, Score, 2.5)",
            ])
        {
            yield return FuzzSeed.FromText("expression-" + expression, $"SELECT {expression} AS X FROM nullable_customers");
        }

        yield return FuzzSeed.FromText("not-in-empty-subquery", "SELECT Id FROM nullable_customers WHERE Score NOT IN (SELECT Id FROM customers WHERE Id > 100)");
        yield return FuzzSeed.FromText("compare-with-other-types", "SELECT Id FROM customers WHERE Id < 2.7 OR Id = 3000000000 OR Id IN (1, 2.5)");
        yield return FuzzSeed.FromText("group-by-same-names", "SELECT c.Id, o.Id AS OrderId, COUNT(*) AS N FROM customers c INNER JOIN orders o ON c.Id = o.Id GROUP BY c.Id, o.Id");
        yield return FuzzSeed.FromText("divide", "SELECT Id / 2 AS Half, Amount % 3 AS Remainder FROM orders WHERE Amount > 0");
        yield return FuzzSeed.FromText("cast", "SELECT CAST(Id AS nvarchar(10)) AS Text, CAST('12' AS int) AS Number FROM customers");
        yield return FuzzSeed.FromText("not-a-select", "UPDATE customers SET Name = 'x'");
        yield return FuzzSeed.FromText("not-supported", "DECLARE @x int");
        yield return FuzzSeed.FromText("insert", "INSERT INTO products (Id, Name, Price) VALUES (3, 'Pen', 1.5), (4, 'Ink', DEFAULT); INSERT INTO products VALUES (5, 'Cable', 2, NULL); INSERT INTO products DEFAULT VALUES");
        yield return FuzzSeed.FromText("insert-select", "INSERT INTO products (Id, Name) SELECT Id + 10, Name FROM customers WHERE Id > 1");
        yield return FuzzSeed.FromText("insert-null", "INSERT INTO products (Id, Name) VALUES (3, NULL)");
        yield return FuzzSeed.FromText("update", "UPDATE p SET Price = Price * 2, Stock += 1, Name = UPPER(Name) FROM products AS p WHERE p.Name LIKE 'K%'");
        yield return FuzzSeed.FromText("update-null", "UPDATE products SET Price = NULLIF(Id, 2)");
        yield return FuzzSeed.FromText("delete", "DELETE TOP (1) FROM products WHERE Id NOT IN (SELECT Id FROM orders); DELETE products");
        yield return FuzzSeed.FromText("recursive", "WITH c (n) AS (SELECT Id FROM customers WHERE Id = 1 UNION ALL SELECT n + 1 FROM c WHERE n < 10) SELECT n FROM c OPTION (MAXRECURSION 5)");
        yield return FuzzSeed.FromText("recursive-unbounded", "WITH c (n) AS (SELECT Id FROM customers WHERE Id = 1 UNION ALL SELECT n + 1 FROM c) SELECT n FROM c OPTION (MAXRECURSION 0)");
        yield return FuzzSeed.FromText("recursive-exponential", "WITH c AS (SELECT Id, Region FROM orders UNION ALL SELECT o.Id, o.Region FROM orders o INNER JOIN c ON o.Region = c.Region) SELECT Id FROM c");
        yield return FuzzSeed.FromText("recursive-errors", "WITH c AS (SELECT Id FROM customers UNION SELECT c.Id FROM c) SELECT Id FROM c; WITH d AS (SELECT Id FROM d) SELECT Id FROM d");
        yield return FuzzSeed.FromText("recursive-delete", "WITH ids (n) AS (SELECT Id FROM products WHERE Id = 1 UNION ALL SELECT n + 1 FROM ids WHERE n < 2) DELETE FROM products WHERE Id IN (SELECT n FROM ids)");
        yield return FuzzSeed.FromText("nested-functions", $"SELECT {string.Concat(Enumerable.Repeat("UPPER(LTRIM(", 20))}Name{string.Concat(Enumerable.Repeat("))", 20))} AS X FROM nullable_customers");
        yield return FuzzSeed.FromText("nested-nullif", $"SELECT {string.Concat(Enumerable.Repeat("ISNULL(NULLIF(", 20))}Name{string.Concat(Enumerable.Repeat(", 'Bob'), 'x')", 20))} AS X FROM nullable_customers");
        yield return FuzzSeed.FromText("shared-values", "SELECT CASE WHEN LEN(UPPER(Name)) > 3 AND LEN(LOWER(Name)) < 9 THEN REPLACE(LOWER(Name), 'a', 'b') ELSE LTRIM(UPPER(Name)) END AS X FROM nullable_customers");
        yield return FuzzSeed.FromText("shared-values-not-in", "SELECT Id FROM nullable_customers WHERE UPPER(Name) NOT IN ('ALICE', NULL) OR LEN(Score) = 1");
        yield return FuzzSeed.FromText("nested-too-deeply", $"SELECT Id{string.Concat(Enumerable.Repeat("+1", 1900))} AS X FROM customers");
        yield return FuzzSeed.FromText("long-condition", $"SELECT Id FROM customers WHERE {string.Join(" OR ", Enumerable.Range(0, 300).Select(i => string.Create(CultureInfo.InvariantCulture, $"Id = {i}")))}");
        yield return FuzzSeed.FromText("cte-doubling", $"WITH c0 AS (SELECT Id FROM customers){string.Concat(Enumerable.Range(1, 30).Select(i => string.Create(CultureInfo.InvariantCulture, $", c{i} AS (SELECT Id FROM c{i - 1} UNION SELECT Id FROM c{i - 1})")))} SELECT Id FROM c30");
        yield return FuzzSeed.FromText("invalid", "SELECT FROM WHERE");
        yield return FuzzSeed.FromText("custom-functions", "SELECT FUZZ_TEXT(Id) AS Text, FUZZ_COALESCE(Name, 'x') AS Name, FUZZ_TEXT() AS Empty FROM customers");
    }

    private static IEnumerable<string> GetQueryEngineTestCommandTexts()
    {
        var source = FuzzResources.ReadText(typeof(TdsServerFuzzTargets).Assembly, "TdsQueryEngineTests.cs");
        foreach (Match match in CommandTextRegex().Matches(source))
        {
            yield return GetRawStringValue(match);
        }
    }

    /// <summary>The parameterized SQL texts of the query engine tests through sp_executesql, and calls to each stored procedure in each authorization mode.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetQueryEngineRpcSeeds()
    {
        var index = 0;
        foreach (var commandText in GetQueryEngineTestCommandTexts().Where(text => text.Contains('@', StringComparison.Ordinal)))
        {
            yield return Seed(string.Create(CultureInfo.InvariantCulture, $"test-{index++}"), [(byte)QueryEngineAuthorization.AllowAll, .. CreateExecuteSqlPayload(commandText)]);
        }

        foreach (var authorization in Enum.GetValues<QueryEngineAuthorization>())
        {
            var mode = (byte)authorization;
            var name = authorization.ToString().ToLowerInvariant();
            yield return Seed($"{name}-orders", [mode, .. CreateExecuteSqlPayload("SELECT o.Id, c.Name FROM orders o INNER JOIN customers c ON c.Id = o.Id WHERE o.Id <> @id")]);
            yield return Seed($"{name}-no-table", [mode, .. CreateExecuteSqlPayload("SELECT @id + @offset AS Total, FUZZ_TEXT(@name) AS Text")]);
            yield return Seed($"{name}-get-customer", [mode, .. TdsWire.RpcPayload("get_customer", TdsWire.Parameter("@id", TdsWire.IntN(4, 2)))]);
            yield return Seed($"{name}-denied", [mode, .. TdsWire.RpcPayload(DeniedProcedureName)]);
            yield return Seed($"{name}-read-products", [mode, .. CreateExecuteSqlPayload("SELECT Name FROM Products WHERE Id = @id")]);
            yield return Seed($"{name}-insert", [mode, .. CreateExecuteSqlPayload("INSERT INTO products (Id, Name) VALUES (@id, @name)")]);
            yield return Seed($"{name}-update", [mode, .. CreateExecuteSqlPayload("UPDATE products SET Name = @name, Stock = @id")]);
            yield return Seed($"{name}-update-reading", [mode, .. CreateExecuteSqlPayload("UPDATE p SET Price = Price * @factor FROM products AS p WHERE p.Id = @id")]);
            yield return Seed($"{name}-delete", [mode, .. CreateExecuteSqlPayload("DELETE FROM products")]);
            yield return Seed($"{name}-delete-reading", [mode, .. CreateExecuteSqlPayload("DELETE FROM products WHERE Id = @id")]);
        }

        yield return Seed("custom-functions", [0, .. CreateExecuteSqlPayload("SELECT FUZZ_TEXT(Id) AS Text, FUZZ_COALESCE(Name, @name) AS Name FROM customers WHERE Id > @id")]);
        yield return Seed("find-customers", [0, .. TdsWire.RpcPayload("find_customers", TdsWire.Parameter("@name", TdsWire.NVarChar("li")))]);
        yield return Seed("find-customers-limit", [0, .. TdsWire.RpcPayload("dbo.find_customers", TdsWire.Parameter("@name", TdsWire.NVarChar(null)), TdsWire.Parameter("@limit", TdsWire.IntN(8, 1)))]);
        yield return Seed("echo-types", [0, .. TdsWire.RpcPayload(
            "echo_types",
            TdsWire.Parameter("@number", TdsWire.IntN(8, long.MinValue)),
            TdsWire.Parameter("@flag", TdsWire.BitN(value: true)),
            TdsWire.Parameter("@real", TdsWire.FloatN(double.NaN)),
            TdsWire.Parameter("@amount", TdsWire.DecimalN(-12345.6789m)),
            TdsWire.Parameter("@id", TdsWire.GuidN(new Guid("6f9619ff-8b86-d011-b42d-00c04fc964ff"))),
            TdsWire.Parameter("@moment", TdsWire.DateTime2N(new DateTime(2024, 2, 29, 12, 30, 0, DateTimeKind.Unspecified))),
            TdsWire.Parameter("@day", TdsWire.DateN(new DateOnly(1, 1, 1))),
            TdsWire.Parameter("@time", TdsWire.TimeN(new TimeOnly(23, 59, 59))),
            TdsWire.Parameter("@offset", TdsWire.DateTimeOffsetN(new DateTimeOffset(2024, 1, 1, 0, 30, 0, TimeSpan.FromHours(-14)))),
            TdsWire.Parameter("@data", TdsWire.VarBinaryMax([1, 2, 3])),
            TdsWire.Parameter("@text", TdsWire.NVarChar("héllo")),
            TdsWire.Parameter("@dayOfWeek", TdsWire.NVarChar("friday")))]);
        yield return Seed("echo-types-conversions", [0, .. TdsWire.RpcPayload(
            "echo_types",
            TdsWire.Parameter("@number", TdsWire.NVarChar("42")),
            TdsWire.Parameter("@flag", TdsWire.IntN(4, 1)),
            TdsWire.Parameter("@amount", TdsWire.MoneyN(1.5m)),
            TdsWire.Parameter("@id", TdsWire.NVarChar("6f9619ff-8b86-d011-b42d-00c04fc964ff")),
            TdsWire.Parameter("@day", TdsWire.NVarChar("2024-02-29")),
            TdsWire.Parameter("@dayOfWeek", TdsWire.IntN(4, 3)))]);
        yield return Seed("echo-types-invalid", [0, .. TdsWire.RpcPayload("echo_types", TdsWire.Parameter("@id", TdsWire.IntN(4, 1)), TdsWire.Parameter("@offset", TdsWire.NVarChar("x")))]);
        yield return Seed("add", [0, .. TdsWire.RpcPayload("add", TdsWire.Parameter("@a", TdsWire.IntN(8, long.MaxValue)), TdsWire.Parameter("@b", TdsWire.IntN(1, 1)))]);
        yield return Seed("add-missing", [0, .. TdsWire.RpcPayload("add", TdsWire.Parameter("@a", TdsWire.IntN(8, 1)))]);
        yield return Seed("text-length", [0, .. TdsWire.RpcPayload("text_length", TdsWire.Parameter("@text", TdsWire.NVarCharMax("abc")))]);
        yield return Seed("nothing", [0, .. TdsWire.RpcPayload("nothing")]);
        yield return Seed("complete", [0, .. TdsWire.RpcPayload("complete")]);
        yield return Seed("result", [0, .. TdsWire.RpcPayload("result", TdsWire.Parameter("@x", TdsWire.BitN(null)))]);
        yield return Seed("unknown", [2, .. TdsWire.RpcPayload("missing_proc")]);
        yield return Seed("incomplete", [0, .. TdsWire.RpcPayload("get_customer", TdsWire.Parameter("@id", [0x99, 0x01]))]);
        yield return Seed("execute-sql-without-statement", [0, .. TdsWire.RpcPayload(10)]);
    }

    /// <summary>Each column type, nullable or not, with the values of its CLR type and of the other types it converts from.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetResponseSerializerSeeds()
    {
        var filler = Enumerable.Range(0, 512).Select(i => (byte)((i * 37) + 11)).ToArray();
        for (var type = 0; type < ColumnTypes.Length; type++)
        {
            var name = ColumnTypes[type].ToString().ToLowerInvariant();
            yield return Seed(name, [3, 0, 0, (byte)type, 4, .. filler]);
            yield return Seed($"{name}-nullable", [5, 0, 0, (byte)(type | 0x80), 8, .. filler.Reverse()]);
            yield return Seed($"{name}-other", [0, 0, 0, (byte)type, 2, 0x09, .. filler[..64], 0x0B, .. filler[64..]]);
            if (ColumnTypes[type] is TdsColumnType.Json)
            {
                // The first byte selects the packet size, and whether the client negotiated JSONSUPPORT
                yield return Seed($"{name}-without-json-support", [(byte)(3 + PacketSizes.Length), 0, 0, (byte)type, 4, .. filler]);
                yield return Seed($"{name}-nullable-without-json-support", [(byte)(5 + PacketSizes.Length), 0, 0, (byte)(type | 0x80), 8, .. filler.Reverse()]);
                yield return Seed($"{name}-other-without-json-support", [(byte)(0 + PacketSizes.Length), 0, 0, (byte)type, 2, 0x09, .. filler[..64], 0x0B, .. filler[64..]]);
            }
        }

        // The first byte selects the TDS version of the client after the packet size and JSONSUPPORT
        for (var version = 1; version < ClientTdsVersions.Length; version++)
        {
            var versionByte = version * PacketSizes.Length * 2;
            for (var type = 0; type < ColumnTypes.Length; type++)
            {
                var name = $"{ColumnTypes[type].ToString().ToLowerInvariant()}-tds-{ClientTdsVersions[version]:x8}";
                yield return Seed(name, [(byte)(3 + versionByte), 0, 0, (byte)type, 4, .. filler]);
                yield return Seed($"{name}-nullable", [(byte)(5 + versionByte), 0, 0, (byte)(type | 0x80), 8, .. filler.Reverse()]);
            }

            yield return Seed($"long-text-tds-{ClientTdsVersions[version]:x8}", [(byte)versionByte, 0, 1, 10, 0x8A, 2, 1, 0x85, 0, 0, 0, 0, 0, 0, 0, (byte)'a', (byte)'b', (byte)'c', (byte)'d', (byte)'e', 1, 0x10, 0, 0, 0, 0, 0, 0, 0, (byte)'x']);
        }

        yield return Seed("all-columns", [4, 2, 7, 0x80, 0x81, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87, 3, .. filler, 7, 0x88, 0x89, 0x8A, 0x8B, 0x8C, 0x8D, 0x8E, 0x8F, 3, .. filler]);
        yield return Seed("long-text", [0, 0, 1, 10, 0x8A, 2, 1, 0x85, 0, 0, 0, 0, 0, 0, 0, (byte)'a', (byte)'b', (byte)'c', (byte)'d', (byte)'e', 1, 0x10, 0, 0, 0, 0, 0, 0, 0, (byte)'x']);

        // Four binary columns of 405 bytes in total, so that the length of the first chunk of the text is the end of a 512-byte packet
        byte[] padding = [.. Enumerable.Repeat<byte[]>([1, 127, 0, 0, 0, 0, 0, 0, 0, .. filler[..127]], 3).SelectMany(value => value), 1, 24, 0, 0, 0, 0, 0, 0, 0, .. filler[..24]];
        yield return Seed("long-text-chunk-length-ends-packet", [0, 0, 4, 11, 11, 11, 11, 10, 1, .. padding, 1, 0x85, 0, 0, 0, 0, 0, 0, 0, (byte)'a', (byte)'b', (byte)'c', (byte)'d', (byte)'e']);
        yield return Seed("long-binary", [6, 0, 0, 11, 1, 1, 0x83, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3]);
        yield return Seed("decimal-overflow", [3, 0, 0, 7, 2, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 28]);
        yield return Seed("decimal-scales", [3, 0, 0, 0x87, 3, 1, 0x39, 0x30, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x02, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0, 0x80, 0, 0]);

        // datetime rounds to the nearest 1/300 second: .123, .997, .1234999, .999 (the next second), 23:59:59.999 (the next
        // day), and 1752-12-31 23:59:59.999 (1753-01-01, the first day of datetime)
        DateTime[] dateTimes =
        [
            new(2024, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified),
            new(2024, 1, 2, 3, 4, 5, 997, DateTimeKind.Unspecified),
            new DateTime(2024, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified).AddTicks(4999),
            new(2024, 1, 2, 3, 4, 5, 999, DateTimeKind.Unspecified),
            new(2024, 1, 2, 23, 59, 59, 999, DateTimeKind.Unspecified),
        ];
        yield return Seed("datetime-rounding", [3, 0, 0, (byte)Array.IndexOf(ColumnTypes, TdsColumnType.DateTime), (byte)(dateTimes.Length + 1), .. dateTimes.SelectMany(value => CreateDateTimeValue(value)), .. CreateDateTimeValue(new DateTime(1752, 12, 31, 23, 59, 59, 999, DateTimeKind.Unspecified), anyDate: true)]);

        // Out of the range of datetime: the day before 1753-01-01, and a value that rounds past 9999-12-31 23:59:59.997
        yield return Seed("datetime-before-range", [3, 0, 0, (byte)Array.IndexOf(ColumnTypes, TdsColumnType.DateTime), 1, .. CreateDateTimeValue(new DateTime(1752, 12, 31, 12, 0, 0, DateTimeKind.Unspecified), anyDate: true)]);
        yield return Seed("datetime-after-range", [3, 0, 0, (byte)Array.IndexOf(ColumnTypes, TdsColumnType.DateTime), 1, .. CreateDateTimeValue(new DateTime(9999, 12, 31, 23, 59, 59, 999, DateTimeKind.Unspecified))]);

        // A value selector (a DateTime, not another type; 0x10: any date, not only those from 1753-01-01), then the ticks
        // the value is created from
        static byte[] CreateDateTimeValue(DateTime value, bool anyDate = false)
        {
            var bytes = new byte[9];
            bytes[0] = anyDate ? (byte)0x11 : (byte)1;
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(1), value.Ticks);
            return bytes;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStreamedResponseSeeds()
    {
        var index = 0;
        foreach (var seed in GetResponseSerializerSeeds())
        {
            foreach (var interruption in Enum.GetValues<StreamInterruption>())
            {
                index++;
                var name = interruption.ToString().ToLowerInvariant();
                yield return Seed($"{seed.Name}-{name}", [(byte)interruption, (byte)(index % 4), 0, 0, .. seed.Data]);
                yield return Seed($"{seed.Name}-{name}-partial-packets", [(byte)((int)interruption | 0x80), (byte)(index % 3), (byte)(index * 37), 0xFF, .. seed.Data]);
                yield return Seed($"{seed.Name}-{name}-streamed-result-sets", [(byte)((int)interruption | 0x40 | ((index % 4) << 2)), (byte)(index % 3), 0, 0, .. seed.Data]);
            }
        }
    }

    /// <summary>Gets the value of a raw string literal: the lines between the quotes, without the indentation of the closing quotes.</summary>
    private static string GetRawStringValue(Match match)
    {
        var indentation = match.Groups["indent"].Value;
        var lines = match.Groups["body"].Value.ReplaceLineEndings("\n").Split('\n');
        return string.Join('\n', lines.Select(line => line.StartsWith(indentation, StringComparison.Ordinal) ? line[indentation.Length..] : line.TrimStart()));
    }

    private static byte[] CreateExecuteSqlPayload(string statement)
    {
        return TdsWire.RpcPayload(
            10,
            TdsWire.Parameter("@stmt", TdsWire.NVarChar(statement)),
            TdsWire.Parameter("@params", TdsWire.NVarChar(ExecuteSqlParameterDeclarations)),
            TdsWire.Parameter("@id", TdsWire.IntN(4, 1)),
            TdsWire.Parameter("@name", TdsWire.NVarChar("Alice")),
            TdsWire.Parameter("@offset", TdsWire.IntN(4, 10)),
            TdsWire.Parameter("@factor", TdsWire.IntN(4, 2)));
    }

    private static IQueryable<Customer> FindCustomers(string? name, int limit = 10)
    {
        var customers = Customers.AsQueryable();
        return (name is null ? customers : customers.Where(customer => customer.Name.Contains(name, StringComparison.OrdinalIgnoreCase))).Take(limit);
    }

    private static EchoTypesRow EchoTypes(TdsQueryContext context, long number = 0, bool flag = false, double real = 0, decimal amount = 0, Guid id = default, DateTime moment = default, DateOnly day = default, TimeOnly time = default, DateTimeOffset offset = default, byte[]? data = null, string? text = null, DayOfWeek dayOfWeek = DayOfWeek.Sunday)
    {
        return new EchoTypesRow(context.Parameters.Count, number, flag, real, amount, id, moment, day, time, offset, data, text, dayOfWeek);
    }

    private static byte[] CreateExecuteSqlPayload()
    {
        return TdsWire.RpcPayload(
            10,
            TdsWire.Parameter("@stmt", TdsWire.NVarChar("SELECT Id, Name FROM customers WHERE Id = @p0 AND Name <> @p1")),
            TdsWire.Parameter("@params", TdsWire.NVarChar("@p0 int, @p1 nvarchar(4000)")),
            TdsWire.Parameter("@p0", TdsWire.IntN(4, 2)),
            TdsWire.Parameter("@p1", TdsWire.NVarCharMax("Alice")));
    }

    private static byte[] CreateAllTypesPayload()
    {
        return TdsWire.RpcPayload(
            10,
            TdsWire.Parameter("@stmt", TdsWire.NVarChar("SELECT 1")),
            TdsWire.Parameter("@tiny", TdsWire.IntN(1, 255)),
            TdsWire.Parameter("@small", TdsWire.IntN(2, -32768)),
            TdsWire.Parameter("@int", TdsWire.IntN(4, int.MaxValue)),
            TdsWire.Parameter("@big", TdsWire.IntN(8, long.MaxValue)),
            TdsWire.Parameter("@bit", TdsWire.BitN(value: true)),
            TdsWire.Parameter("@real", TdsWire.RealN(1.5f)),
            TdsWire.Parameter("@float", TdsWire.FloatN(-2.25e10)),
            TdsWire.Parameter("@guid", TdsWire.GuidN(new Guid("6f9619ff-8b86-d011-b42d-00c04fc964ff"))),
            TdsWire.Parameter("@decimal", TdsWire.DecimalN(-12345.6789m)),
            TdsWire.Parameter("@money", TdsWire.MoneyN(922337203685477.5807m)),
            TdsWire.Parameter("@smallmoney", TdsWire.SmallMoneyN(-214748.3648m)),
            TdsWire.Parameter("@datetime", TdsWire.DateTimeN(45000, 300 * 3600)),
            TdsWire.Parameter("@smalldatetime", TdsWire.SmallDateTimeN(45000, 720)),
            TdsWire.Parameter("@date", TdsWire.DateN(new DateOnly(2024, 2, 29))),
            TdsWire.Parameter("@time", TdsWire.TimeN(new TimeOnly(23, 59, 59, 999))),
            TdsWire.Parameter("@datetime2", TdsWire.DateTime2N(new DateTime(9999, 12, 31, 23, 59, 59, DateTimeKind.Unspecified))),
            TdsWire.Parameter("@dto", TdsWire.DateTimeOffsetN(new DateTimeOffset(2024, 1, 1, 0, 30, 0, TimeSpan.FromHours(14)))),
            TdsWire.Parameter("@nvarchar", TdsWire.NVarChar("h\u00E9llo \U0001F600")),
            TdsWire.Parameter("@xml", TdsWire.NVarChar("<root a=\"1\"><item>x</item></root>")),
            TdsWire.Parameter("@varchar", TdsWire.VarChar(TdsWire.DefaultCollation, "caf\u00E9"u8)),
            TdsWire.Parameter("@varbinary", TdsWire.VarBinary([0x01, 0x02, 0x03])),
            TdsWire.Parameter("@varbinarymax", TdsWire.VarBinaryMax([0x10, 0x20, 0x30, 0x40, 0x50])),
            TdsWire.Parameter("@json", TdsWire.Json("""{"a":[1,2,{"b":null}],"c":"d"}""")),
            TdsWire.Parameter("@output", TdsWire.IntN(4, null), status: 1));
    }

    private static byte[] CreateNullsPayload()
    {
        return TdsWire.RpcPayload(
            12,
            TdsWire.Parameter("@int", TdsWire.IntN(4, null)),
            TdsWire.Parameter("@bit", TdsWire.BitN(null)),
            TdsWire.Parameter("@nvarchar", TdsWire.NVarChar(null)),
            TdsWire.Parameter("@varbinarymax", [0xA5, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]),
            TdsWire.Parameter("@json", [0xF4, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]),
            TdsWire.Parameter(string.Empty, [0x24, 16, 0]));
    }

    private static byte[] CreateLongValuesPayload()
    {
        return TdsWire.RpcPayload(
            10,
            TdsWire.Parameter("@stmt", TdsWire.LongValue(0x63, TdsWire.DefaultCollation, Encoding.Unicode.GetBytes("SELECT @text, @image"))),
            TdsWire.Parameter("@text", TdsWire.LongValue(0x23, TdsWire.DefaultCollation, [0x63, 0x61, 0x66, 0xE9])),
            TdsWire.Parameter("@image", TdsWire.LongValue(0x22, [], [0x01, 0x02, 0x03])),
            TdsWire.Parameter("@null", [0x63, 0xFF, 0xFF, 0xFF, 0x7F, .. TdsWire.DefaultCollation, 0xFF, 0xFF, 0xFF, 0xFF]),
            TdsWire.Parameter("@int", TdsWire.IntN(4, 1)));
    }

    private static byte[] CreateVarCharPayload()
    {
        return TdsWire.RpcPayload(
            "p",
            TdsWire.Parameter("@latin1", TdsWire.VarChar(TdsWire.DefaultCollation, [0x63, 0x61, 0x66, 0xE9])),
            TdsWire.Parameter("@japanese", TdsWire.VarChar([0x11, 0x04, 0xD0, 0x00, 0x00], [0x82, 0xA0])),
            TdsWire.Parameter("@utf8", TdsWire.VarChar([0x09, 0x04, 0xD0, 0x04, 0x00], "\u00E9"u8)),
            TdsWire.Parameter("@sortid", TdsWire.VarChar([0x00, 0x00, 0x00, 0x00, 0xC0], [0x82, 0xA0])),
            TdsWire.Parameter("@unknown", TdsWire.VarChar([0x00, 0x10, 0x00, 0x00, 0x00], [0x41])));
    }

    // command.CommandText = """ ... """; in the query engine tests
    [GeneratedRegex("""CommandText\s*=\s*(?<!\$)\"{3}[ \t]*\r?\n(?<body>[\s\S]*?)\r?\n(?<indent>[ \t]*)\"{3}(?!\")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex CommandTextRegex();

    // [InlineData("SELECT ...")] in the query engine tests
    [GeneratedRegex("CASE", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex CaseRegex();

    [GeneratedRegex("""\[InlineData\("(?<text>(SELECT|INSERT|UPDATE|DELETE|WITH) ([^"\\]|\\.)*)"[,)]""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex InlineDataRegex();

    private sealed record Customer(int Id, string Name);

    private sealed record Order(int Id, string Region, int Amount);

    private sealed record NullableCustomer(int Id, string? Name, int? Score);

    private sealed record Employee(int Id, string Name, int? ManagerId);

    private sealed class Product
    {
        private static T Read<T>(T value)
        {
            s_readsProductColumns = true;
            return value;
        }

        public int Id { get => Read(field); set; }

        public string Name { get => Read(field); set; } = "";

        public decimal Price { get => Read(field); set; }

        public int? Stock { get => Read(field); set; }
    }

    /// <summary>A query provider that is not the one of LINQ to objects, which runs the queries.</summary>
    private sealed class OtherProviderQueryable<T>(IQueryable<T>? source, Expression? expression) : IOrderedQueryable<T>, IQueryProvider, IOtherProviderQueryable
    {
        private Expression? _expression = expression;

        public Type ElementType => typeof(T);

        public Expression Expression => _expression ??= Expression.Constant(this, typeof(IQueryable<T>));

        public IQueryProvider Provider => this;

        public IQueryable Source => source!;

        public IQueryable CreateQuery(Expression expression)
        {
            var elementType = expression.Type.GetInterfaces().Append(expression.Type).First(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IQueryable<>)).GetGenericArguments()[0];
            return (IQueryable)Activator.CreateInstance(typeof(OtherProviderQueryable<>).MakeGenericType(elementType), [null, expression])!;
        }

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new OtherProviderQueryable<TElement>(source: null, expression);

        public object? Execute(Expression expression) => Array.Empty<T>().AsQueryable().Provider.Execute(new SourceVisitor().Visit(expression));

        public TResult Execute<TResult>(Expression expression) => Array.Empty<T>().AsQueryable().Provider.Execute<TResult>(new SourceVisitor().Visit(expression));

        public IEnumerator<T> GetEnumerator() => Array.Empty<T>().AsQueryable().Provider.CreateQuery<T>(new SourceVisitor().Visit(Expression)).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private interface IOtherProviderQueryable
    {
        IQueryable Source { get; }
    }

    private sealed class SourceVisitor : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node) => node.Value is IOtherProviderQueryable queryable ? Expression.Constant(queryable.Source, node.Type) : node;
    }

    private sealed record JsonDocumentRow(int Id, string? Payload);

    private sealed record XmlDocumentRow(int Id, string Payload);

    private sealed record EchoTypesRow(int ParameterCount, long Number, bool Flag, double Real, decimal Amount, Guid Id, DateTime Moment, DateOnly Day, TimeOnly Time, DateTimeOffset Offset, byte[]? Data, string? Text, DayOfWeek DayOfWeek);

    private enum QueryEngineAuthorization
    {
        AllowAll,
        DenyOrders,
        DenyAll,
        DenyStoredProcedures,
        DenyReadingProducts,
    }
}
