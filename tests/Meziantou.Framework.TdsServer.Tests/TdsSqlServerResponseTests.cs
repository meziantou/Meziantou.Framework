using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Protocol;
using Microsoft.Data.SqlClient;

namespace Meziantou.Framework.Tds.Tests;

/// <summary>
/// Compares the responses of the server with the responses of SQL Server to the same requests. The responses of SQL
/// Server are recorded in the SqlServerResponses folder: clients are written against SQL Server, and some of them
/// read the tokens at fixed positions or in a fixed order, so a layout that differs from SQL Server can break them
/// even when it follows MS-TDS.
/// </summary>
public sealed class TdsSqlServerResponseTests
{
    /// <summary>
    /// The environment variable that holds the connection string of the SQL Server instance to record the responses
    /// from, such as <c>Data Source=127.0.0.1,1433;User ID=sa;Password=...</c>. The instance must accept connections
    /// without encryption.
    /// </summary>
    private const string CaptureConnectionStringVariable = "MEZIANTOU_TDS_SQLSERVER_CONNECTIONSTRING";

    private const string FixtureFolder = "SqlServerResponses";

    public static TheoryData<string> ScenarioNames => [.. Scenarios.Select(scenario => scenario.Name)];

    private static readonly Request SelectRows = Request.Batch(
        "SELECT Id, Name FROM (VALUES (CAST(1 AS int), CAST(N'a' AS nvarchar(10))), (NULL, NULL)) AS t(Id, Name)",
        () => CreateResult(
            [new TdsColumn("Id", TdsColumnType.Int32), new TdsColumn("Name", TdsColumnType.NVarChar) { MaxLength = 10 }],
            [1, "a"],
            [null, null]));

    // The types that TDS 7.1 and 7.2 do not have: the max types and xml, sent in PLP chunks since TDS 7.2, and the date
    // and time types of TDS 7.3
    private static readonly Request SelectNewerTypes = Request.Batch(
        """
        SELECT Text, Bytes, Xml, Date, Time, DateTime2, DateTimeOffset FROM (VALUES
            (REPLICATE(CAST(N'a' AS nvarchar(max)), 5000), CAST(REPLICATE(CAST('b' AS varchar(max)), 9000) AS varbinary(max)), CAST(N'<a/>' AS xml),
             CAST('2026-12-02' AS date), CAST('15:30:45.1234567' AS time(7)), CAST('2026-12-02 15:30:45.1234567' AS datetime2(7)), CAST('2026-12-02 15:30:45.1234567 +01:00' AS datetimeoffset(7))),
            (NULL, NULL, NULL, NULL, NULL, NULL, NULL)) AS t(Text, Bytes, Xml, Date, Time, DateTime2, DateTimeOffset)
        """,
        () => CreateResult(
            [
                new TdsColumn("Text", TdsColumnType.NVarChar),
                new TdsColumn("Bytes", TdsColumnType.Binary),
                new TdsColumn("Xml", TdsColumnType.Xml),
                new TdsColumn("Date", TdsColumnType.Date),
                new TdsColumn("Time", TdsColumnType.Time),
                new TdsColumn("DateTime2", TdsColumnType.DateTime2),
                new TdsColumn("DateTimeOffset", TdsColumnType.DateTimeOffset),
            ],
            [
                new string('a', 5000),
                Enumerable.Repeat((byte)'b', 9000).ToArray(),
                "<a/>",
                new DateOnly(2026, 12, 2),
                new TimeSpan(0, 15, 30, 45).Add(TimeSpan.FromTicks(1234567)),
                new DateTime(2026, 12, 2, 15, 30, 45).AddTicks(1234567),
                new DateTimeOffset(new DateTime(2026, 12, 2, 15, 30, 45).AddTicks(1234567), TimeSpan.FromHours(1)),
            ],
            [null, null, null, null, null, null, null]));

    private static readonly Request RaiseError = Request.Batch("RAISERROR('Boom', 16, 1)", () => TdsQueryResult.FromError(new TdsQueryError { Message = "Boom" }));

    private static readonly Request RpcOutputParameter = Request.Rpc(
        includeHeaders => CreateSpExecuteSqlWithIntOutputParameter("SET NOCOUNT ON; SET @o = 42", "@o int OUTPUT", "@o", includeHeaders),
        () =>
        {
            var result = new TdsQueryResult { ReturnValue = 0 };
            result.OutputParameters.Add(new TdsOutputParameter("@o", TdsColumnType.Int32, 42));
            return result;
        });

    // A procedure called as the SQL Server ODBC driver of Windows calls it: with ODBC call syntax, by name, with
    // parameters that have no name. The procedure is temporary, so it belongs to the session.
    private static readonly Request CreateProcedure = Request.Batch(
        "CREATE PROCEDURE #GetTotal @region nvarchar(20), @total int OUTPUT AS BEGIN SET NOCOUNT ON; SET @total = 42; RETURN 7; END",
        () => new TdsQueryResult());

    private static readonly Request CallProcedure = Request.Rpc(
        includeHeaders => CreateProcedureCallWithUnnamedParameters("#GetTotal", "West", includeHeaders),
        () =>
        {
            var result = new TdsQueryResult { ReturnValue = 7 };
            result.OutputParameters.Add(new TdsOutputParameter("@total", TdsColumnType.Int32, 42));
            return result;
        });

    private static readonly Scenario[] Scenarios =
    [
        new("Login", PacketSize: 4096, []),
        new("Login_PacketSize8000", PacketSize: 8000, []),
        new("Login_Tds71", PacketSize: 4096, []) { TdsVersion = TdsClientProtocol.Tds71 },
        new("Select_Rows", PacketSize: 4096, [SelectRows]),
        new("Select_Rows_Tds71", PacketSize: 4096, [SelectRows]) { TdsVersion = TdsClientProtocol.Tds71 },
        new("Select_NoRows", PacketSize: 4096,
        [
            Request.Batch(
                "SELECT Id FROM (VALUES (CAST(1 AS int))) AS t(Id) WHERE Id = 0",
                () => CreateResult([new TdsColumn("Id", TdsColumnType.Int32)])),
        ]),
        new("Select_TwoResultSets", PacketSize: 4096,
        [
            Request.Batch(
                "SELECT Id FROM (VALUES (CAST(1 AS int))) AS t(Id); SELECT Name FROM (VALUES (CAST(N'a' AS nvarchar(10)))) AS t(Name)",
                () =>
                {
                    var result = CreateResult([new TdsColumn("Id", TdsColumnType.Int32)], [1]);
                    result.ResultSets.Add(CreateResult([new TdsColumn("Name", TdsColumnType.NVarChar) { MaxLength = 10 }], ["a"]).ResultSets[0]);
                    return result;
                }),
        ]),
        new("Select_NewerTypes", PacketSize: 4096, [SelectNewerTypes]),
        new("Select_NewerTypes_Tds72", PacketSize: 4096, [SelectNewerTypes]) { TdsVersion = TdsClientProtocol.Tds72 },
        new("Select_NewerTypes_Tds71", PacketSize: 4096, [SelectNewerTypes]) { TdsVersion = TdsClientProtocol.Tds71 },
        new("Error", PacketSize: 4096, [RaiseError]),
        new("Error_Tds71", PacketSize: 4096, [RaiseError]) { TdsVersion = TdsClientProtocol.Tds71 },
        new("Rpc_OutputParameter", PacketSize: 4096, [RpcOutputParameter]),
        new("Rpc_OutputParameter_Tds71", PacketSize: 4096, [RpcOutputParameter]) { TdsVersion = TdsClientProtocol.Tds71 },
        new("Rpc_Procedure", PacketSize: 4096, [CreateProcedure, CallProcedure]),
        new("Rpc_Procedure_Tds71", PacketSize: 4096, [CreateProcedure, CallProcedure]) { TdsVersion = TdsClientProtocol.Tds71 },
    ];

    [Theory]
    [MemberData(nameof(ScenarioNames))]
    public async Task Response_HasTheLayoutOfSqlServer(string scenarioName)
    {
        var scenario = Scenarios.Single(scenario => scenario.Name == scenarioName);
        var expected = ReadFixture(scenario.Name);
        Assert.HasCount(1 + scenario.Requests.Length, expected);

        var requestIndex = 0;
        var options = new TdsServerOptions { PacketSize = 32767 };
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(scenario.Requests[requestIndex++].CreateResult()));

        await server.StartAsync();
        var actual = await SendAsync(IPAddress.Loopback.ToString(), Assert.Single(server.Ports), userName: "user", password: "password", scenario);

        Assert.Equal(Describe(expected, scenario.TdsVersion), Describe(actual, scenario.TdsVersion));
    }

    /// <summary>Describes the tokens of the responses, one per line, with a blank line between two responses.</summary>
    private static string Describe(List<byte[]> responses, uint tdsVersion)
    {
        return string.Join("\n\n", responses.Select((response, index) => string.Join('\n', Normalize(TdsTokenDecoder.Decode(response, tdsVersion), isLoginResponse: index is 0))));
    }

    /// <summary>
    /// Records the responses of SQL Server, when <see cref="CaptureConnectionStringVariable"/> is set. To record them
    /// from a container:
    /// <code>
    /// docker run -d -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD=... -p 127.0.0.1:1433:1433 mcr.microsoft.com/mssql/server:2022-latest
    /// </code>
    /// </summary>
    [Fact]
    public async Task CaptureSqlServerResponses()
    {
        var connectionString = Environment.GetEnvironmentVariable(CaptureConnectionStringVariable);
        global::Xunit.Assert.SkipWhen(string.IsNullOrEmpty(connectionString), $"Set {CaptureConnectionStringVariable} to record the responses of SQL Server.");

        var builder = new SqlConnectionStringBuilder(connectionString);
        var dataSource = builder.DataSource.Split(',');
        var host = dataSource[0];
        var port = dataSource.Length > 1 ? int.Parse(dataSource[1], CultureInfo.InvariantCulture) : 1433;

        var folder = Path.Combine(GetSourceFolder(), FixtureFolder);
        Directory.CreateDirectory(folder);
        foreach (var scenario in Scenarios)
        {
            var responses = await SendAsync(host, port, builder.UserID, builder.Password, scenario);
            var loginAck = TdsTokenDecoder.Decode(responses[0], scenario.TdsVersion).Single(token => token.Name is "LOGINACK");
            var lines = new List<string>
            {
                $"# The responses of SQL Server {loginAck.Version} to the requests of the {scenario.Name} scenario of {nameof(TdsSqlServerResponseTests)}.",
                $"# The first line is the login response. Recorded by {nameof(TdsSqlServerResponseTests)}.{nameof(CaptureSqlServerResponses)}.",
            };
            lines.AddRange(responses.Select(Convert.ToHexString));
            await File.WriteAllLinesAsync(Path.Combine(folder, scenario.Name + ".txt"), lines);
        }
    }

    /// <summary>
    /// Removes the tokens SQL Server sends that the server does not, and the values the server does not send as SQL
    /// Server does. Each rule is a difference clients do not depend on, or a known gap of the server: remove the rule
    /// when the server sends what SQL Server sends.
    /// </summary>
    private static List<string> Normalize(List<TdsToken> tokens, bool isLoginResponse)
    {
        var result = new List<string>();
        foreach (var token in tokens)
        {
            // The login response of SQL Server has an INFO token after the database and language ENVCHANGE tokens
            // ("Changed database context to 'master'.", "Changed language setting to us_english."). The server sends
            // no INFO token and does not report a language.
            if (isLoginResponse && token.Name is "INFO")
            {
                continue;
            }

            if (isLoginResponse && token.Name is "ENVCHANGE" && token.EnvironmentChangeType is 2)
            {
                continue;
            }

            var description = token.Description;

            // Known gap: the old value of the database ENVCHANGE of the login response is the default database of the
            // login for SQL Server, and empty for the server.
            if (isLoginResponse && token.Name is "ENVCHANGE" && token.EnvironmentChangeType is 1)
            {
                description = description[..description.IndexOf(" old=", StringComparison.Ordinal)] + " old=?";
            }

            // Known gap: SQL Server does not mark an output parameter as nullable, and the server does.
            if (token.Name is "RETURNVALUE")
            {
                description = string.Join(' ', description.Split(' ').Select(field => field.StartsWith("flags=", StringComparison.Ordinal) ? "flags=?" : field));
            }

            result.Add(description);
        }

        return result;
    }

    private static async Task<List<byte[]>> SendAsync(string host, int port, string userName, string password, Scenario scenario)
    {
        var responses = new List<byte[]>();
        using var connection = await RawTdsConnection.ConnectAsync(host, port);
        await connection.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7(userName, password, "master", scenario.PacketSize, scenario.TdsVersion));
        var (_, loginResponse) = await connection.ReadMessageAsync();
        responses.Add(loginResponse);

        foreach (var request in scenario.Requests)
        {
            // Clients send ALL_HEADERS since TDS 7.2
            await connection.SendMessageAsync(request.PacketType, request.CreatePayload(scenario.TdsVersion >= TdsClientProtocol.Tds72));
            var (_, response) = await connection.ReadMessageAsync();
            responses.Add(response);
        }

        return responses;
    }

    private static List<byte[]> ReadFixture(string scenarioName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, FixtureFolder, scenarioName + ".txt");
        return [.. File.ReadAllLines(path).Where(line => line.Length > 0 && line[0] is not '#').Select(Convert.FromHexString)];
    }

    private static string GetSourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static TdsQueryResult CreateResult(TdsColumn[] columns, params object?[][] rows)
    {
        var resultSet = new TdsResultSet();
        foreach (var column in columns)
        {
            resultSet.Columns.Add(column);
        }

        foreach (var row in rows)
        {
            resultSet.Rows.Add(row);
        }

        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);
        return result;
    }

    /// <summary>
    /// Creates an RPC request that calls sp_executesql with an int output parameter, as ODBC drivers and SqlClient
    /// send a parameterized command.
    /// </summary>
    private static byte[] CreateSpExecuteSqlWithIntOutputParameter(string statement, string parameterDefinitions, string parameterName, bool includeHeaders)
    {
        var payload = new List<byte>(includeHeaders ? RawTdsConnection.CreateAllHeaders() : []);
        payload.AddRange([0xFF, 0xFF, 10, 0]); // ProcIDSwitch and ProcID: sp_executesql
        payload.AddRange([0, 0]); // OptionFlags
        AddNVarCharParameter(statement);
        AddNVarCharParameter(parameterDefinitions);

        payload.Add((byte)parameterName.Length);
        payload.AddRange(System.Text.Encoding.Unicode.GetBytes(parameterName));
        payload.Add(0x01); // StatusFlags: fByRefValue
        payload.AddRange([0x26, 4, 0]); // INTN(4), NULL
        return [.. payload];

        void AddNVarCharParameter(string value)
        {
            var bytes = System.Text.Encoding.Unicode.GetBytes(value);
            payload.Add(0); // no name
            payload.Add(0); // StatusFlags
            payload.AddRange([0xE7, 0x40, 0x1F]); // NVARCHAR(4000)
            payload.AddRange([0x09, 0x04, 0xD0, 0x00, 0x34]); // collation
            payload.AddRange([(byte)bytes.Length, (byte)(bytes.Length >> 8)]);
            payload.AddRange(bytes);
        }
    }

    /// <summary>Creates an RPC request that calls a procedure by name, with an nvarchar(20) input and an int output parameter that have no name.</summary>
    private static byte[] CreateProcedureCallWithUnnamedParameters(string procedureName, string input, bool includeHeaders)
    {
        var payload = new List<byte>(includeHeaders ? RawTdsConnection.CreateAllHeaders() : []);
        payload.AddRange([(byte)procedureName.Length, 0]);
        payload.AddRange(System.Text.Encoding.Unicode.GetBytes(procedureName));
        payload.AddRange([0, 0]); // OptionFlags

        var bytes = System.Text.Encoding.Unicode.GetBytes(input);
        payload.AddRange([0, 0]); // no name, StatusFlags
        payload.AddRange([0xE7, 40, 0]); // NVARCHAR(20)
        payload.AddRange([0x09, 0x04, 0xD0, 0x00, 0x34]); // collation
        payload.AddRange([(byte)bytes.Length, 0]);
        payload.AddRange(bytes);

        payload.AddRange([0, 0x01]); // no name, StatusFlags: fByRefValue
        payload.AddRange([0x26, 4, 0]); // INTN(4), NULL
        return [.. payload];
    }

    private sealed record Scenario(string Name, uint PacketSize, Request[] Requests)
    {
        /// <summary>The TDS version of the LOGIN7 request, 7.4 by default. The SQL Server ODBC driver of Windows sends 7.1.</summary>
        public uint TdsVersion { get; init; } = TdsClientProtocol.Tds74;
    }

    /// <summary>A request, with and without ALL_HEADERS, and the result the server returns for it.</summary>
    private sealed record Request(byte PacketType, Func<bool, byte[]> CreatePayload, Func<TdsQueryResult> CreateResult)
    {
        public static Request Batch(string commandText, Func<TdsQueryResult> createResult)
        {
            return new(0x01, includeHeaders => includeHeaders ? RawTdsConnection.CreateSqlBatchWithHeaders(commandText) : RawTdsConnection.CreateSqlBatch(commandText), createResult);
        }

        public static Request Rpc(Func<bool, byte[]> createPayload, Func<TdsQueryResult> createResult) => new(0x03, createPayload, createResult);
    }

    /// <summary>A token of a response: its name and a description of its fields.</summary>
    private sealed record TdsToken(string Name, string Description)
    {
        public byte EnvironmentChangeType { get; init; }

        public string? Version { get; init; }
    }

    /// <summary>
    /// Decodes the tokens of a response, and describes each one with the fields clients read. It checks that each token
    /// is as long as its fields, and fails on the tokens and types it does not know. Before TDS 7.2, the line number of
    /// INFO and ERROR, the row count of DONE and the user type of a column are 2, 4 and 2 bytes instead of 4, 8 and 4.
    /// </summary>
    private static class TdsTokenDecoder
    {
        public static List<TdsToken> Decode(byte[] response, uint tdsVersion)
        {
            var isTds72OrLater = tdsVersion >= TdsClientProtocol.Tds72;
            var tokens = new List<TdsToken>();
            var reader = new Reader(response);
            List<Column>? columns = null;
            while (!reader.End)
            {
                var token = reader.Byte();
                switch (token)
                {
                    case 0xAD:
                    {
                        var body = reader.Sub(reader.UInt16());
                        var tdsInterface = body.Byte();
                        var loginAckTdsVersion = body.UInt32BigEndian();
                        var programName = body.BVarChar();
                        var version = $"{body.Byte()}.{body.Byte()}.{body.UInt16BigEndian()}";
                        body.AssertEnd("LOGINACK");
                        tokens.Add(new TdsToken("LOGINACK", $"LOGINACK interface={tdsInterface} tds={loginAckTdsVersion:X8} program={Quote(programName)}") { Version = version });
                        break;
                    }

                    case 0xE3:
                    {
                        var body = reader.Sub(reader.UInt16());
                        var type = body.Byte();
                        var isBinary = type is 7 or 8 or 9 or 10 or 11 or 12 or 17 or 19;
                        var newValue = isBinary ? Convert.ToHexString(body.Bytes(body.Byte())) : Quote(body.BVarChar());
                        var oldValue = isBinary ? Convert.ToHexString(body.Bytes(body.Byte())) : Quote(body.BVarChar());
                        body.AssertEnd("ENVCHANGE");
                        tokens.Add(new TdsToken("ENVCHANGE", $"ENVCHANGE type={type} new={newValue} old={oldValue}") { EnvironmentChangeType = type });
                        break;
                    }

                    case 0xAA or 0xAB:
                    {
                        var name = token is 0xAA ? "ERROR" : "INFO";
                        var body = reader.Sub(reader.UInt16());
                        var number = body.UInt32();
                        var state = body.Byte();
                        var severity = body.Byte();
                        var message = body.Chars(body.UInt16());
                        _ = body.BVarChar(); // the server name depends on the server
                        var procedure = body.BVarChar();
                        var line = isTds72OrLater ? body.UInt32() : body.UInt16();
                        body.AssertEnd(name);
                        tokens.Add(new TdsToken(name, $"{name} number={number} state={state} class={severity} message={Quote(message)} procedure={Quote(procedure)} line={line}"));
                        break;
                    }

                    case 0xFD or 0xFE or 0xFF:
                    {
                        // CurCmd is the statement SQL Server ran, such as 0xC1 for SELECT or 0xE0 for EXECUTE: the
                        // server does not run the statements, and clients do not read it
                        var name = token switch { 0xFD => "DONE", 0xFE => "DONEPROC", _ => "DONEINPROC" };
                        var status = reader.UInt16();
                        _ = reader.UInt16();
                        var rows = isTds72OrLater ? reader.UInt64() : reader.UInt32();
                        tokens.Add(new TdsToken(name, $"{name} status=0x{status:X4} rows={rows}"));
                        break;
                    }

                    case 0x79:
                        tokens.Add(new TdsToken("RETURNSTATUS", $"RETURNSTATUS value={reader.Int32()}"));
                        break;

                    case 0x81:
                    {
                        var count = reader.UInt16();
                        columns = [];
                        var descriptions = new List<string>();
                        for (var i = 0; i < count && count is not 0xFFFF; i++)
                        {
                            var userType = isTds72OrLater ? reader.UInt32() : reader.UInt16();
                            var flags = reader.UInt16();
                            var column = ReadTypeInfo(ref reader);
                            var table = "";
                            if (column.IsTextPointer)
                            {
                                // TableName: a US_VARCHAR before TDS 7.2, and NumParts and as many US_VARCHAR since
                                var partCount = isTds72OrLater ? reader.Byte() : 1;
                                var parts = new List<string>();
                                for (var part = 0; part < partCount; part++)
                                {
                                    parts.Add(reader.Chars(reader.UInt16()));
                                }

                                table = $" table={Quote(string.Join('.', parts))}";
                            }

                            var name = reader.BVarChar();
                            columns.Add(column);
                            descriptions.Add($"[{Quote(name)} userType={userType} flags=0x{flags:X4} {column.Description}{table}]");
                        }

                        tokens.Add(new TdsToken("COLMETADATA", $"COLMETADATA {string.Join(' ', descriptions)}"));
                        break;
                    }

                    case 0xD1 or 0xD2:
                    {
                        Assert.NotNull(columns);
                        var nullBitmap = token is 0xD2 ? reader.Bytes((columns.Count + 7) / 8) : [];
                        var values = new List<string>();
                        for (var i = 0; i < columns.Count; i++)
                        {
                            var isNull = token is 0xD2 && (nullBitmap[i / 8] & (1 << (i % 8))) != 0;
                            values.Add(isNull ? "NULL" : ReadValue(ref reader, columns[i]));
                        }

                        // A row is the same whether it is sent as ROW or NBCROW: SQL Server picks the smaller one
                        tokens.Add(new TdsToken("ROW", $"ROW {string.Join(' ', values)}"));
                        break;
                    }

                    case 0xAC:
                    {
                        // Before TDS 7.2, the length of the rest of the token instead of the ordinal
                        var ordinal = reader.UInt16();
                        var name = reader.BVarChar();
                        var status = reader.Byte();
                        var userType = isTds72OrLater ? reader.UInt32() : reader.UInt16();
                        var flags = reader.UInt16();
                        var column = ReadTypeInfo(ref reader);
                        var value = ReadValue(ref reader, column);
                        tokens.Add(new TdsToken("RETURNVALUE", $"RETURNVALUE {(isTds72OrLater ? "ordinal" : "length")}={ordinal} name={Quote(name)} status=0x{status:X2} userType={userType} flags=0x{flags:X4} {column.Description} value={value}"));
                        break;
                    }

                    default:
                        Assert.Fail($"Unexpected token 0x{token:X2} at offset {reader.Position - 1}");
                        break;
                }
            }

            return tokens;
        }

        private static Column ReadTypeInfo(ref Reader reader)
        {
            var type = reader.Byte();
            switch (type)
            {
                case 0x30 or 0x32 or 0x34 or 0x38 or 0x7F or 0x3A or 0x3B or 0x3E or 0x3D or 0x3C or 0x7A:
                    var size = type switch { 0x30 or 0x32 => 1, 0x34 => 2, 0x38 or 0x3A or 0x3B or 0x7A => 4, _ => 8 };
                    return new Column(type, $"type=0x{type:X2}", FixedSize: size);

                case 0x26 or 0x68 or 0x6D or 0x6E or 0x6F or 0x24:
                    return new Column(type, $"type=0x{type:X2} length={reader.Byte()}");

                case 0x6A or 0x6C:
                    return new Column(type, $"type=0x{type:X2} length={reader.Byte()} precision={reader.Byte()} scale={reader.Byte()}");

                case 0x28:
                    return new Column(type, $"type=0x{type:X2}");

                case 0x29 or 0x2A or 0x2B:
                    return new Column(type, $"type=0x{type:X2} scale={reader.Byte()}");

                case 0xA7 or 0xAF or 0xE7 or 0xEF:
                {
                    var maxLength = reader.UInt16();
                    return new Column(type, $"type=0x{type:X2} length={maxLength} collation={Convert.ToHexString(reader.Bytes(5))}", IsUShortLength: maxLength is not 0xFFFF, IsPlp: maxLength is 0xFFFF);
                }

                case 0xA5 or 0xAD:
                {
                    var maxLength = reader.UInt16();
                    return new Column(type, $"type=0x{type:X2} length={maxLength}", IsUShortLength: maxLength is not 0xFFFF, IsPlp: maxLength is 0xFFFF);
                }

                case 0x23 or 0x63:
                    return new Column(type, $"type=0x{type:X2} length={reader.UInt32()} collation={Convert.ToHexString(reader.Bytes(5))}", IsTextPointer: true);

                case 0x22:
                    return new Column(type, $"type=0x{type:X2} length={reader.UInt32()}", IsTextPointer: true);

                case 0xF1:
                {
                    var hasSchema = reader.Byte();
                    if (hasSchema is not 0)
                    {
                        Assert.Fail("An xml column with a schema collection is not expected");
                    }

                    return new Column(type, $"type=0x{type:X2}", IsPlp: true);
                }

                default:
                    Assert.Fail($"Unexpected type 0x{type:X2} at offset {reader.Position - 1}");
                    return null;
            }
        }

        private static string ReadValue(ref Reader reader, Column column)
        {
            if (column.FixedSize is { } fixedSize)
            {
                return Convert.ToHexString(reader.Bytes(fixedSize));
            }

            if (column.IsTextPointer)
            {
                // TextPointer (B_VARBYTE), Timestamp (8 bytes), and the data with a LONG length. They depend on where SQL
                // Server stores the value.
                var textPointerLength = reader.Byte();
                if (textPointerLength is 0)
                {
                    return "NULL";
                }

                _ = reader.Bytes(textPointerLength + 8);
                return Convert.ToHexString(reader.Bytes((int)reader.UInt32()));
            }

            if (column.IsPlp)
            {
                var totalLength = reader.UInt64();
                if (totalLength is ulong.MaxValue)
                {
                    return "NULL";
                }

                var value = new List<byte>();
                while (reader.UInt32() is var chunkLength and not 0)
                {
                    value.AddRange(reader.Bytes((int)chunkLength));
                }

                return Convert.ToHexString([.. value]);
            }

            if (column.IsUShortLength)
            {
                var length = reader.UInt16();
                return length is 0xFFFF ? "NULL" : Convert.ToHexString(reader.Bytes(length));
            }

            var byteLength = reader.Byte();
            return byteLength is 0 ? "NULL" : Convert.ToHexString(reader.Bytes(byteLength));
        }

        private static string Quote(string value) => "\"" + value.Replace("\0", "\\0", StringComparison.Ordinal) + "\"";

        private sealed record Column(byte Type, string Description, int? FixedSize = null, bool IsUShortLength = false, bool IsPlp = false, bool IsTextPointer = false);

        private ref struct Reader(ReadOnlySpan<byte> data)
        {
            private readonly ReadOnlySpan<byte> _data = data;

            public int Position { get; private set; }

            public readonly bool End => Position == _data.Length;

            public ReadOnlySpan<byte> Bytes(int length)
            {
                if (Position + length > _data.Length)
                {
                    Assert.Fail($"The token ends after the end of its data, at offset {Position}");
                }

                var result = _data.Slice(Position, length);
                Position += length;
                return result;
            }

            public Reader Sub(int length) => new(Bytes(length));

            public byte Byte() => Bytes(1)[0];

            public ushort UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));

            public ushort UInt16BigEndian() => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));

            public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));

            public uint UInt32BigEndian() => BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));

            public int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Bytes(4));

            public ulong UInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Bytes(8));

            public string Chars(int count) => System.Text.Encoding.Unicode.GetString(Bytes(count * 2));

            public string BVarChar() => Chars(Byte());

            public readonly void AssertEnd(string token) => Assert.True(End, $"{token} is longer than its fields");
        }
    }
}
