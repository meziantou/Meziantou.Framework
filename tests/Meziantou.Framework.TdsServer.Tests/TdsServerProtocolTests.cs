using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Data.SqlTypes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Hosting;
using Meziantou.Framework.Tds.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.SqlServer.Management.SqlParser.SqlCodeDom;
using Meziantou.Xunit;
using SqlParser = Microsoft.SqlServer.Management.SqlParser.Parser.Parser;
using SqlParserParseOptions = Microsoft.SqlServer.Management.SqlParser.Parser.ParseOptions;
using SqlParserParseResult = Microsoft.SqlServer.Management.SqlParser.Parser.ParseResult;

namespace Meziantou.Framework.Tds.Tests;

[RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
public sealed class TdsServerProtocolTests
{
    [Fact]
    public void TdsQueryParameter_AsJson_ReturnsJsonObject()
    {
        var parameter = new TdsQueryParameter
        {
            Name = "@p",
            Value = "{\"value\":42}",
            Type = TdsColumnType.Json,
        };

        var json = parameter.AsJson();

        Assert.NotNull(json);
        Assert.Equal(42, json!["value"]!.GetValue<int>());
    }

    [Fact]
    public void TdsQueryParameter_AsXml_WithADtd_Throws()
    {
        // The value comes straight off the wire. XDocument.Parse would expand internal entities up to ten
        // million characters, so a handler calling AsXml on a small parameter could allocate megabytes.
        var parameter = new TdsQueryParameter
        {
            Name = "@xml",
            Value = """<?xml version="1.0"?><!DOCTYPE root [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">]><root>&b;</root>""",
            Type = TdsColumnType.NVarChar,
        };

        _ = Assert.Throws<XmlException>(parameter.AsXml);
    }

    [Theory]
    [InlineData("<a/>")]
    [InlineData("<a></a>")]
    [InlineData("<a><b></b><c/></a>")]
    [InlineData("<a> <b/> x &amp; y <!--c--><?d e?></a>")]
    [InlineData("<a>1<![CDATA[2]]>3<![CDATA[4]]><b/></a>")]
    [InlineData("<?xml version=\"1.0\" standalone=\"yes\"?><!--c--><?d e?><a/><!--f-->")]
    [InlineData("<p:a xmlns:p=\"urn:p\" xmlns=\"urn:d\" b=\"1\" p:c=\"2\" xml:space=\"preserve\"><b xmlns=\"\"> </b></p:a>")]
    public void TdsQueryParameter_AsXml_ReturnsTheDocumentOfXDocumentLoad(string xml)
    {
        var parameter = new TdsQueryParameter
        {
            Name = "@xml",
            Value = xml,
            Type = TdsColumnType.Xml,
        };

        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { IgnoreWhitespace = true });
        var expected = XDocument.Load(reader);
        var document = parameter.AsXml();
        Assert.NotNull(document);
        Assert.True(XNode.DeepEquals(expected, document));
        Assert.Equal(expected.ToString(SaveOptions.DisableFormatting), document.ToString(SaveOptions.DisableFormatting));
        Assert.Equal(expected.Declaration?.ToString(), document.Declaration?.ToString());
    }

    [Fact]
    public void TdsQueryParameter_AsXml_WithoutADtd_ReturnsTheDocument()
    {
        var parameter = new TdsQueryParameter
        {
            Name = "@xml",
            Value = """<root><item id="1">Alpha</item></root>""",
            Type = TdsColumnType.NVarChar,
        };

        var document = parameter.AsXml();

        Assert.Equal("Alpha", document?.Root?.Element("item")?.Value);
    }

    [Fact]
    public void TdsQueryParameter_Constructor_WithType_SetsType()
    {
        var parameter = new TdsQueryParameter
        {
            Name = "@p",
            Value = 42,
            Type = TdsColumnType.Int32,
        };

        Assert.Equal(TdsColumnType.Int32, parameter.Type);
    }

    [Fact]
    public void TdsQueryParameter_DbNull_IsHandledAsNull()
    {
        var parameter = new TdsQueryParameter
        {
            Name = "@p",
            Value = DBNull.Value,
            Type = TdsColumnType.NVarChar,
        };

        Assert.True(parameter.IsNull);
        Assert.Null(parameter.AsString());
        Assert.Null(parameter.AsInt32());
        Assert.Null(parameter.AsJson());
    }

    [Theory]
    [InlineData(1e300)]
    [InlineData(-1e300)]
    [InlineData(79228162514264337593543950336d)] // decimal.MaxValue rounds up to this double
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void TdsQueryParameter_AsDecimal_DoubleOutsideTheDecimalRange_ReturnsNull(double value)
    {
        var parameter = new TdsQueryParameter
        {
            Name = "@p",
            Value = value,
            Type = TdsColumnType.Double,
        };

        Assert.Null(parameter.AsDecimal());
    }

    [Theory]
    [InlineData(float.MaxValue)]
    [InlineData(float.MinValue)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void TdsQueryParameter_AsDecimal_SingleOutsideTheDecimalRange_ReturnsNull(float value)
    {
        var parameter = new TdsQueryParameter
        {
            Name = "@p",
            Value = value,
            Type = TdsColumnType.Real,
        };

        Assert.Null(parameter.AsDecimal());
    }

    [Fact]
    public void TdsQueryParameter_AsDecimal_DoubleInsideTheDecimalRange_ReturnsTheValue()
    {
        Assert.Equal(1.5m, CreateParameter(1.5).AsDecimal());
        Assert.Equal(-1.5m, CreateParameter(-1.5).AsDecimal());

        // The largest doubles below decimal.MaxValue, rounded up to a double, still convert
        Assert.NotNull(CreateParameter(Math.BitDecrement(79228162514264337593543950336d)).AsDecimal());
        Assert.NotNull(CreateParameter(Math.BitIncrement(-79228162514264337593543950336d)).AsDecimal());

        static TdsQueryParameter CreateParameter(double value) => new()
        {
            Name = "@p",
            Value = value,
            Type = TdsColumnType.Double,
        };
    }

    [Fact]
    public async Task SqlClient_AuthenticationCallback_ReceivesCredentials()
    {
        const string UserName = "sa";
        const string Password = "Password123!";
        var authenticationContextTask = new TaskCompletionSource<TdsAuthenticationContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) =>
            {
                authenticationContextTask.TrySetResult(context);
                return ValueTask.FromResult(TdsAuthenticationResult.Success("master"));
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, UserName, Password));
        await connection.OpenAsync();

        var capturedContext = await authenticationContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(UserName, capturedContext.UserName);
        Assert.Equal(Password, capturedContext.Password);
        Assert.Equal("master", capturedContext.Database);
    }

    [Fact]
    public async Task SqlClient_ServerVersion_DefaultsToSqlServer2022()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        Assert.Equal("16.00.1000", connection.ServerVersion);
        Assert.Equal(new Version(16, 0, 1000, 6), TdsServerOptions.DefaultServerVersion);
        Assert.Equal("Microsoft SQL Server", options.ProgramName);
    }

    [Theory]
    [InlineData(15, 0, 2000, "15.00.2000")]
    [InlineData(255, 255, 65535, "255.255.65535")]
    [InlineData(9, 0, -1, "09.00.0000")]
    public async Task SqlClient_ServerVersion_UsesConfiguredVersion(int major, int minor, int build, string expectedVersion)
    {
        var options = new TdsServerOptions
        {
            ServerVersion = build < 0 ? new Version(major, minor) : new Version(major, minor, build),
            ProgramName = "Custom server",
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        Assert.Equal(expectedVersion, connection.ServerVersion);
    }

    [Fact]
    public void TdsServerOptions_ServerVersion_RejectsVersionsThatDoNotFitLoginAck()
    {
        var options = new TdsServerOptions();

        Assert.Throws<ArgumentNullException>(() => options.ServerVersion = null!);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.ServerVersion = new Version(256, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.ServerVersion = new Version(16, 256));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.ServerVersion = new Version(16, 0, 65536));
        Assert.Equal(TdsServerOptions.DefaultServerVersion, options.ServerVersion);
    }

    [Fact]
    public void TdsServerOptions_ProgramName_RejectsInvalidNames()
    {
        var options = new TdsServerOptions();

        Assert.Throws<ArgumentNullException>(() => options.ProgramName = null!);
        Assert.Throws<ArgumentException>(() => options.ProgramName = "");
        Assert.Throws<ArgumentOutOfRangeException>(() => options.ProgramName = new string('a', 256));
        var longestName = new string('a', 255);
        options.ProgramName = longestName;
        Assert.Equal(longestName, options.ProgramName);
    }

    [Fact]
    public async Task SqlClient_AuthenticationCallback_WithWrongPassword_Fails()
    {
        const string UserName = "sa";
        const string ExpectedPassword = "P@ssw0rd!<>&\u00e9\u4e2d";

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(
                context.UserName == UserName && context.Password == ExpectedPassword
                    ? TdsAuthenticationResult.Success("master")
                    : TdsAuthenticationResult.Fail("Login failed.")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, UserName, ExpectedPassword + "x"));
        var exception = await Assert.ThrowsAsync<SqlException>(() => connection.OpenAsync());

        Assert.Contains("Login failed.", exception.Message);
    }

    [Fact]
    public async Task SqlClient_TextQuery_WithoutParameters_UsesSqlBatch()
    {
        const string Marker = "TextQueryWithoutParametersMarker";
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.CommandText?.Contains(Marker, StringComparison.Ordinal) == true)
                {
                    queryContextTask.TrySetResult(context);
                    return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 123));
                }

                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT 1 /* {Marker} */";

        var result = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(123, Convert.ToInt32(result, CultureInfo.InvariantCulture));
        Assert.Equal(TdsQueryRequestType.SqlBatch, capturedContext.RequestType);
        Assert.Equal($"SELECT 1 /* {Marker} */", capturedContext.CommandText);
    }

    [Fact]
    public async Task SqlClient_TextQuery_CommandText_ExcludesAllHeaders()
    {
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                queryContextTask.TrySetResult(context);
                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";

        _ = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // The SQLBatch payload starts with an ALL_HEADERS block whose bytes decode to control
        // characters. It must not be exposed through CommandText.
        Assert.Equal("SELECT 1", capturedContext.CommandText);
        Assert.DoesNotContain(capturedContext.CommandText, character => char.IsControl(character));
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query is generated within the test and not user-controlled.")]
    public async Task SqlClient_TextQuery_LargePayload_UsesMultiplePackets()
    {
        const string Marker = "LargePayloadMarker";
        var longComment = new string('a', 7000);
        var query = $"SELECT 1 /* {Marker}{longComment} */";
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.CommandText?.Contains(Marker, StringComparison.Ordinal) == true)
                {
                    queryContextTask.TrySetResult(context);
                    return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 456));
                }

                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await WaitForServerReadyAsync(port, TimeSpan.FromSeconds(30));

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30) + ";Packet Size=512");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = query;

        var result = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(456, Convert.ToInt32(result, CultureInfo.InvariantCulture));
        Assert.Equal(TdsQueryRequestType.SqlBatch, capturedContext.RequestType);
        Assert.Equal(query, capturedContext.CommandText);
    }

    [Fact]
    public async Task SqlClient_TextQuery_UserContext_FromAuthentication_IsAvailableInQueryContext()
    {
        const string Marker = "TextQueryUserContextMarker";
        const string UserId = "42";
        var queryUserIdTask = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master", CreateUserContext(UserId))),
            (context, cancellationToken) =>
            {
                if (context.CommandText?.Contains(Marker, StringComparison.Ordinal) == true)
                {
                    queryUserIdTask.TrySetResult(context.UserContext?.FindFirstValue(ClaimTypes.NameIdentifier));
                    return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
                }

                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT 1 /* {Marker} */";

        var result = await command.ExecuteScalarAsync();
        var capturedUserId = await queryUserIdTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Convert.ToInt32(result, CultureInfo.InvariantCulture));
        Assert.Equal(UserId, capturedUserId);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(4000)]
    [InlineData(4001)]
    [InlineData(100000)]
    public async Task SqlClient_ResultSet_NVarCharValue_IsNotTruncated(int length)
    {
        var expected = string.Create(length, length, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = (char)('a' + (i % 26));
            }
        });

        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.NVarChar));
        resultSet.Rows.Add([expected]);
        resultSet.Rows.Add([null]);

        var rows = await ReadStringColumnAsync(resultSet);

        Assert.Equal([expected, null], rows);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(8000)]
    [InlineData(100000)]
    public async Task SqlClient_ResultSet_BinaryValue_IsNotTruncated(int length)
    {
        var expected = new byte[length];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i % 256);
        }

        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Binary));
        resultSet.Rows.Add([expected]);
        resultSet.Rows.Add([null]);

        var rows = await ReadResultSetAsync(resultSet, (reader, ordinal) => reader.IsDBNull(ordinal) ? null : Convert.ToHexString((byte[])reader.GetValue(ordinal)));

        Assert.Equal([Convert.ToHexString(expected), null], rows);
    }

    [Fact]
    public async Task SqlClient_ResultSet_MixedLengths_UseIndependentColumnFraming()
    {
        var longValue = new string('x', 9000);

        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Short", TdsColumnType.NVarChar));
        resultSet.Columns.Add(new TdsColumn("Long", TdsColumnType.NVarChar));
        resultSet.Rows.Add(["abc", longValue]);
        resultSet.Rows.Add([null, "def"]);

        var rows = await ReadResultSetAsync(resultSet, (reader, _) => (reader.IsDBNull(0) ? null : reader.GetString(0)) + "|" + reader.GetString(1));

        Assert.Equal(["abc|" + longValue, "|def"], rows);
    }

    [Fact]
    public async Task SqlClient_ResultSet_NonUnicodeAndFixedLengthText_AreReadBySqlClient()
    {
        var longValue = new string('x', 9000);

        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Char", TdsColumnType.Char) { MaxLength = 5 });
        resultSet.Columns.Add(new TdsColumn("VarChar", TdsColumnType.VarChar) { MaxLength = 20 });
        resultSet.Columns.Add(new TdsColumn("VarCharMax", TdsColumnType.VarChar));
        resultSet.Columns.Add(new TdsColumn("NChar", TdsColumnType.NChar));
        resultSet.Columns.Add(new TdsColumn("CharFromValues", TdsColumnType.Char));
        resultSet.Rows.Add(["ab", "café €", longValue, "日本", "abc"]);
        resultSet.Rows.Add([null, null, null, "x", "a"]);

        var rows = await ReadResultSetAsync(resultSet, (reader, _) => string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetDataTypeName(i) + ":" + (reader.IsDBNull(i) ? "NULL" : reader.GetString(i)))));

        Assert.Equal(
            [
                "char:ab   |varchar:café €|varchar:" + longValue + "|nchar:日本|char:abc",
                "char:NULL|varchar:NULL|varchar:NULL|nchar:x |char:a  ",
            ],
            rows);
    }

    [Fact]
    public async Task SqlClient_ResultSet_TextAndNText_AreReadBySqlClient()
    {
        var longValue = new string('é', 9000);

        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Text", TdsColumnType.Text));
        resultSet.Columns.Add(new TdsColumn("NText", TdsColumnType.NText));
        resultSet.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32));
        resultSet.Rows.Add(["café € 日", "café € 日", 1]);
        resultSet.Rows.Add([longValue, longValue, 2]);
        resultSet.Rows.Add(["", "", 3]);
        resultSet.Rows.Add([null, null, 4]);
        resultSet.Rows.Add([1.5m, 1.5m, 5]);

        var rows = await ReadResultSetAsync(resultSet, (reader, _) => string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetDataTypeName(i) + ":" + (reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)))));

        Assert.Equal(
            [
                "text:café € ?|ntext:café € 日|int:1",
                "text:" + longValue + "|ntext:" + longValue + "|int:2",
                "text:|ntext:|int:3",
                "text:NULL|ntext:NULL|int:4",
                "text:1.5|ntext:1.5|int:5",
            ],
            rows);
    }

    [Fact]
    public async Task SqlClient_StreamedRows_TextAndNText_DoNotNeedALength()
    {
        var resultSet = CreateStreamedResultSet(ReadRowsAsync(), new TdsColumn("Text", TdsColumnType.Text), new TdsColumn("NText", TdsColumnType.NText));

        var rows = await ReadResultSetAsync(resultSet, (reader, _) => reader.GetString(0) + "|" + reader.GetString(1));

        Assert.Equal(["a|b", new string('c', 9000) + "|" + new string('d', 9000)], rows);

        static async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
        {
            yield return ["a", "b"];
            await Task.CompletedTask;
            yield return [new string('c', 9000), new string('d', 9000)];
        }
    }

    [Fact]
    public async Task SqlClient_OutputParameters_TextAndNText_AreReadBySqlClient()
    {
        var longValue = new string('é', 9000);
        var result = new TdsQueryResult();
        result.OutputParameters.Add(new TdsOutputParameter("@text", TdsColumnType.Text, "café"));
        result.OutputParameters.Add(new TdsOutputParameter("@ntext", TdsColumnType.NText, longValue));
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(result));
        await server.StartAsync();

        await using var connection = new SqlConnection(CreateConnectionString(Assert.Single(server.Ports)));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "GetTexts";
        command.CommandType = CommandType.StoredProcedure;
        var text = command.Parameters.Add(new SqlParameter("@text", SqlDbType.VarChar, -1) { Direction = ParameterDirection.Output });
        var ntext = command.Parameters.Add(new SqlParameter("@ntext", SqlDbType.NVarChar, -1) { Direction = ParameterDirection.Output });
        _ = await command.ExecuteNonQueryAsync();

        Assert.Equal("café", text.Value);
        Assert.Equal(longValue, ntext.Value);
    }

    [Theory]
    [InlineData(TdsColumnType.Text, TdsClientProtocol.Tds71, new byte[] { 0x23, 0xFF, 0xFF, 0xFF, 0x7F, 0x09, 0x04, 0xD0, 0x00, 0x34, 0x00, 0x00 }, new byte[] { 0x01, 0x00, 0x00, 0x00, 0xE9 })]
    [InlineData(TdsColumnType.Text, TdsClientProtocol.Tds74, new byte[] { 0x23, 0xFF, 0xFF, 0xFF, 0x7F, 0x09, 0x04, 0xD0, 0x00, 0x34, 0x01, 0x00, 0x00 }, new byte[] { 0x01, 0x00, 0x00, 0x00, 0xE9 })]
    [InlineData(TdsColumnType.NText, TdsClientProtocol.Tds71, new byte[] { 0x63, 0xFE, 0xFF, 0xFF, 0x7F, 0x09, 0x04, 0xD0, 0x00, 0x34, 0x00, 0x00 }, new byte[] { 0x02, 0x00, 0x00, 0x00, 0xE9, 0x00 })]
    [InlineData(TdsColumnType.NText, TdsClientProtocol.Tds74, new byte[] { 0x63, 0xFE, 0xFF, 0xFF, 0x7F, 0x09, 0x04, 0xD0, 0x00, 0x34, 0x01, 0x00, 0x00 }, new byte[] { 0x02, 0x00, 0x00, 0x00, 0xE9, 0x00 })]
    public void ResponseSerializer_TextAndNText_UseTheirTdsType(TdsColumnType columnType, uint tdsVersion, byte[] expectedTypeInfoAndTableName, byte[] expectedValue)
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("V", columnType));
        resultSet.Rows.Add(["é"]);
        resultSet.Rows.Add([null]);
        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);
        var protocol = new TdsClientProtocol(tdsVersion, IsJsonSupported: false);

        var response = TdsResponseSerializer.CreateQueryResponse(result, payloadSizePerPacket: 4088, protocol);

        // After COLMETADATA, the column count, the user type and the flags: the type, the table name, the column name, a row
        // with a text pointer, a timestamp and the value, then a row with no text pointer, and the DONE token
        var position = 3 + (protocol.IsTds72OrLater ? 4 : 2) + 2;
        byte[] expected = [.. expectedTypeInfoAndTableName, 0x01, 0x56, 0x00, 0xD1, 0x10, .. new byte[16 + 8], .. expectedValue, 0xD1, 0x00, 0xFD];
        Assert.Equal(expected, response.AsSpan(position, expected.Length).ToArray());
    }

    [Fact]
    public async Task SqlClient_ResultSet_VarChar_ReplacesCharactersOutsideTheCodePage()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.VarChar));
        resultSet.Rows.Add(["a日bĀ"]);

        var rows = await ReadStringColumnAsync(resultSet);

        Assert.Equal(["a?bA"], rows);
    }

    [Fact]
    public async Task SqlClient_ResultSet_CharValueLongerThanMaxLength_IsAnError()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Char) { MaxLength = 2 });
        resultSet.Rows.Add(["abc"]);

        var exception = await Assert.ThrowsAsync<SqlException>(() => ReadStringColumnAsync(resultSet));

        Assert.Equal(50005, exception.Number);
    }

    [Theory]
    [InlineData(TdsColumnType.Char, 0xAF, 5)]
    [InlineData(TdsColumnType.VarChar, 0xA7, 20)]
    [InlineData(TdsColumnType.NChar, 0xEF, 10)]
    public void ResponseSerializer_NonUnicodeAndFixedLengthText_UseTheirTdsType(TdsColumnType columnType, byte expectedType, int expectedLength)
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", columnType) { MaxLength = columnType is TdsColumnType.VarChar ? 20 : 5 });
        resultSet.Rows.Add(["é"]);
        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);

        foreach (var protocol in new[] { new TdsClientProtocol(TdsClientProtocol.Tds71, IsJsonSupported: false), new TdsClientProtocol(TdsClientProtocol.Tds74, IsJsonSupported: false) })
        {
            var response = TdsResponseSerializer.CreateQueryResponse(result, payloadSizePerPacket: 4088, protocol);

            // COLMETADATA, the column count, the user type and the flags
            var position = 3 + (protocol.IsTds72OrLater ? 4 : 2) + 2;
            Assert.Equal(expectedType, response[position]);
            Assert.Equal(expectedLength, BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(position + 1)));
            Assert.Equal([0x09, 0x04, 0xD0, 0x00, 0x34], response.AsSpan(position + 3, 5).ToArray());
        }
    }

    [Fact]
    public void ResponseSerializer_VarCharMax_IsSentAsTextBeforeTds72()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.VarChar));
        resultSet.Rows.Add([new string('é', 9000)]);
        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);

        var response = TdsResponseSerializer.CreateQueryResponse(result, payloadSizePerPacket: 4088, new TdsClientProtocol(TdsClientProtocol.Tds71, IsJsonSupported: false));

        // TEXT, its maximum length and the collation
        var position = 3 + 2 + 2;
        Assert.Equal(0x23, response[position]);
        Assert.Equal(int.MaxValue, BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(position + 1)));
        Assert.Equal([0x09, 0x04, 0xD0, 0x00, 0x34], response.AsSpan(position + 5, 5).ToArray());

        // The value is encoded with code page 1252: one byte per character
        var lengthPosition = response.AsSpan().IndexOf(new byte[] { 0x28, 0x23, 0x00, 0x00, 0xE9 });
        Assert.True(lengthPosition > 0);
    }

    [Theory]
    [InlineData(TdsColumnType.NChar, 5, "é", new byte[] { 0x0A, 0x00, 0xE9, 0x00, 0x20, 0x00, 0x20, 0x00, 0x20, 0x00, 0x20, 0x00 })]
    [InlineData(TdsColumnType.NChar, 2, "ab", new byte[] { 0x04, 0x00, 0x61, 0x00, 0x62, 0x00 })]
    [InlineData(TdsColumnType.NChar, 2, "", new byte[] { 0x04, 0x00, 0x20, 0x00, 0x20, 0x00 })]
    [InlineData(TdsColumnType.Char, 5, "ab", new byte[] { 0x05, 0x00, 0x61, 0x62, 0x20, 0x20, 0x20 })]
    [InlineData(TdsColumnType.Char, 3, "é€", new byte[] { 0x03, 0x00, 0xE9, 0x80, 0x20 })]
    [InlineData(TdsColumnType.Char, 1, "", new byte[] { 0x01, 0x00, 0x20 })]
    public void ResponseSerializer_FixedLengthText_IsPaddedWithSpaces(TdsColumnType columnType, int maxLength, string value, byte[] expected)
    {
        var row = SerializeSingleValueRow(new TdsColumn("Value", columnType) { MaxLength = maxLength }, value);

        Assert.Equal(expected, row);
    }

    [Fact]
    public void ResponseSerializer_FixedLengthTextWithoutLength_IsPaddedToTheLongestValue()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("NChar", TdsColumnType.NChar));
        resultSet.Columns.Add(new TdsColumn("Char", TdsColumnType.Char));
        resultSet.Rows.Add(["a", "abc"]);
        resultSet.Rows.Add(["xyz", "b"]);

        var rows = SerializeRows(resultSet);

        Assert.Equal(
            [
                0xD1, 0x06, 0x00, 0x61, 0x00, 0x20, 0x00, 0x20, 0x00, 0x03, 0x00, 0x61, 0x62, 0x63,
                0xD1, 0x06, 0x00, 0x78, 0x00, 0x79, 0x00, 0x7A, 0x00, 0x03, 0x00, 0x62, 0x20, 0x20,
            ],
            rows);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(4000)]
    public void ResponseSerializer_NVarCharOf8000Bytes_HasAFixedLength(int? maxLength)
    {
        var value = CreateLongText(4000);

        var row = SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.NVarChar) { MaxLength = maxLength }, value);

        Assert.Equal([0x40, 0x1F, .. Encoding.Unicode.GetBytes(value)], row);
    }

    [Fact]
    public void ResponseSerializer_NVarCharOver8000Bytes_IsPartiallyLengthPrefixed()
    {
        var value = CreateLongText(4001);

        var row = SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.NVarChar), value);

        Assert.Equal(8002, BinaryPrimitives.ReadInt64LittleEndian(row));
        var position = sizeof(long);
        var actual = new List<byte>();
        while (BinaryPrimitives.ReadInt32LittleEndian(row.AsSpan(position)) is var chunkLength and not 0)
        {
            position += sizeof(int);
            actual.AddRange(row.AsSpan(position, chunkLength));
            position += chunkLength;
        }

        Assert.Equal(row.Length, position + sizeof(int));
        Assert.Equal(Encoding.Unicode.GetBytes(value), actual);
    }

    [Theory]
    [InlineData(TdsColumnType.NVarChar, 2, "abc")]
    [InlineData(TdsColumnType.VarChar, 2, "abc")]
    [InlineData(TdsColumnType.Char, 2, "abc")]
    [InlineData(TdsColumnType.NChar, 1, "ab")]
    public void ResponseSerializer_TextLongerThanMaxLength_Throws(TdsColumnType columnType, int maxLength, string value)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => SerializeSingleValueRow(new TdsColumn("Value", columnType) { MaxLength = maxLength }, value));

        Assert.Equal($"A value of the column 'Value' is longer than its maximum length ({maxLength}).", exception.Message);
    }

    [Fact]
    public void ResponseSerializer_TextWithLoneSurrogate_IsReplaced()
    {
        // Not a theory: the test framework does not keep the lone surrogates of the arguments
        Assert.Equal([0x06, 0x00, 0x61, 0x00, 0xFD, 0xFF, 0x62, 0x00], SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.NVarChar), "a\uD800b"));
        Assert.Equal([0x04, 0x00, 0xFD, 0xFF, 0xFD, 0xFF], SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.NVarChar), "\uDC00\uD800"));
        Assert.Equal([0x03, 0x00, 0x61, 0x3F, 0x62], SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.VarChar), "a\uD800b"));
        Assert.Equal([0x03, 0x00, 0x3F, 0x3F, 0x3F], SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.VarChar), "😀\uDC00"));
        Assert.Equal([0x04, 0x00, 0xFD, 0xFF, 0x20, 0x00], SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.NChar) { MaxLength = 2 }, "\uDC00"));
        Assert.Equal([0x02, 0x00, 0x3F, 0x20], SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.Char) { MaxLength = 2 }, "\uD800"));
    }

    [Fact]
    public void ResponseSerializer_Guid_IsWrittenInMixedEndianOrder()
    {
        var row = SerializeSingleValueRow(new TdsColumn("Value", TdsColumnType.Guid), new Guid("00112233-4455-6677-8899-aabbccddeeff"));

        Assert.Equal([0x10, 0x33, 0x22, 0x11, 0x00, 0x55, 0x44, 0x77, 0x66, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF], row);
    }

    [Fact]
    public void ResponseSerializer_Decimal_UsesTheLargestScaleOfTheValues()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Decimal));
        resultSet.Rows.Add([1.5m]);
        resultSet.Rows.Add([-2.250m]);
        resultSet.Rows.Add([null]);
        resultSet.Rows.Add([79228162514264337593543950335m]);

        var response = SerializeResponse(resultSet);
        var rows = SerializeRows(resultSet);

        // COLMETADATA, the column count, the user type and the flags, then DECIMALN, its length, precision and scale
        Assert.Equal([0x6A, 0x11, 0x26, 0x03], response.AsSpan(3 + 4 + 2, 4).ToArray());
        Assert.Equal(
            [
                0xD1, 0x11, 0x01, 0xDC, 0x05, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0xD1, 0x11, 0x00, 0xCA, 0x08, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0xD1, 0x00,
                0xD1, 0x11, 0x01, 0x18, 0xFC, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xE7, 0x03, 0, 0,
            ],
            rows);
    }

    /// <summary>Serializes a result set with the latest protocol, and returns the response.</summary>
    private static byte[] SerializeResponse(TdsResultSet resultSet)
    {
        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);
        return TdsResponseSerializer.CreateQueryResponse(result, payloadSizePerPacket: 4088, new TdsClientProtocol(TdsClientProtocol.Tds74, IsJsonSupported: true));
    }

    /// <summary>Returns the ROW tokens of the response, between the column metadata and the DONE token.</summary>
    private static byte[] SerializeRows(TdsResultSet resultSet)
    {
        var response = SerializeResponse(resultSet);

        // The column metadata ends with the name of the last column, and the response ends with the DONE token: its
        // token type, status, current command and row count
        var lastColumnName = resultSet.Columns[^1].Name;
        byte[] lastColumnNameBytes = [(byte)lastColumnName.Length, .. Encoding.Unicode.GetBytes(lastColumnName)];
        var rowsStart = response.AsSpan().IndexOf(lastColumnNameBytes) + lastColumnNameBytes.Length;
        Assert.Equal(0xD1, response[rowsStart]);
        Assert.Equal(0xFD, response[^13]);
        return response[rowsStart..^13];
    }

    /// <summary>Returns the bytes of the value in the single ROW token of a single-column result.</summary>
    private static byte[] SerializeSingleValueRow(TdsColumn column, object? value)
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(column);
        resultSet.Rows.Add([value]);

        return SerializeRows(resultSet)[1..];
    }

    [Theory]
    [InlineData(512)]
    [InlineData(513)]
    [InlineData(1000)]
    [InlineData(2048)]
    [InlineData(4096)]
    [InlineData(8000)]
    public void ResponseSerializer_PartiallyLengthPrefixedChunks_AreReadableBySqlClient(int packetSize)
    {
        // SqlClient copies the characters of a chunk from its buffer without reading the header of the packets: a chunk
        // must not span two packets, nor start a packet, unless it is a single byte. The size of the first column moves
        // the chunks of the second one to every position of a packet.
        var payloadSizePerPacket = packetSize - 8;
        var expected = CreateLongText(5000);
        for (var paddingLength = 0; paddingLength < Math.Min(payloadSizePerPacket, 8000); paddingLength++)
        {
            var result = CreatePaddedLongTextResult(paddingLength, expected);
            var response = TdsResponseSerializer.CreateQueryResponse(result, payloadSizePerPacket, new TdsClientProtocol(TdsClientProtocol.Tds74, IsJsonSupported: true)).AsSpan();

            var position = LongTextOffset + paddingLength;
            Assert.Equal(expected.Length * 2, (int)BinaryPrimitives.ReadInt64LittleEndian(response[position..]));
            position += sizeof(long);

            var actual = new List<byte>();
            while (BinaryPrimitives.ReadInt32LittleEndian(response[position..]) is var chunkLength and not 0)
            {
                position += sizeof(int);
                var positionInPacket = position % payloadSizePerPacket;
                Assert.True(positionInPacket + chunkLength <= payloadSizePerPacket, $"The padding {paddingLength} makes a chunk span two packets");
                Assert.True(positionInPacket != 0 || chunkLength == 1, $"The padding {paddingLength} makes a chunk of {chunkLength} bytes start a packet");
                actual.AddRange(response.Slice(position, chunkLength));
                position += chunkLength;
            }

            Assert.Equal(expected, Encoding.Unicode.GetString([.. actual]));
        }
    }

    [Theory]
    [InlineData(512)]
    [InlineData(513)]
    [InlineData(1000)]
    [InlineData(2048)]
    [InlineData(4096)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The command text is the length of the padding.")]
    public async Task SqlClient_ResultSet_LongValue_FirstChunkNearTheEndOfAPacket(int packetSize)
    {
        var expected = CreateLongText(12_000);
        var options = new TdsServerOptions { PacketSize = packetSize };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreatePaddedLongTextResult(int.Parse(context.CommandText!, CultureInfo.InvariantCulture), expected)));

        await server.StartAsync();
        await using var connection = new SqlConnection(CreateConnectionString(Assert.Single(server.Ports)));
        await connection.OpenAsync();

        Assert.Equal(packetSize, connection.PacketSize);

        // With this padding, the length of the first chunk is the end of the first packet
        var alignedPaddingLength = packetSize - 8 - LongTextOffset - sizeof(long) - sizeof(int);
        for (var paddingLength = alignedPaddingLength - 14; paddingLength <= alignedPaddingLength + 14; paddingLength++)
        {
            foreach (var behavior in (CommandBehavior[])[CommandBehavior.Default, CommandBehavior.SequentialAccess])
            {
                await using var command = connection.CreateCommand();
                command.CommandText = paddingLength.ToString(CultureInfo.InvariantCulture);

                using (var reader = command.ExecuteReader(behavior))
                {
                    Assert.True(reader.Read());
                    Assert.Equal(expected, reader.GetString(1));
                }

                await using (var reader = await command.ExecuteReaderAsync(behavior))
                {
                    Assert.True(await reader.ReadAsync());
                    Assert.Equal(expected, reader.GetString(1));
                }

                // The text reader reads the value by pieces
                await using (var reader = await command.ExecuteReaderAsync(behavior))
                {
                    Assert.True(await reader.ReadAsync());
                    using var textReader = reader.GetTextReader(1);
                    Assert.Equal(expected, await textReader.ReadToEndAsync());
                }
            }
        }
    }

    [Theory]
    [InlineData(512)]
    [InlineData(513)]
    [InlineData(520)]
    [InlineData(1000)]
    [InlineData(1023)]
    [InlineData(2048)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(8000)]
    [InlineData(16384)]
    [InlineData(32767)]
    [InlineData(65535)]
    public async Task SqlClient_ResultSet_LongValues_AnyPacketSize(int packetSize)
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32));
        resultSet.Columns.Add(new TdsColumn("Long", TdsColumnType.NVarChar));
        resultSet.Columns.Add(new TdsColumn("Bin", TdsColumnType.Binary));
        for (var i = 0; i < 300; i++)
        {
            resultSet.Rows.Add([i, CreateLongText(i * 37), new byte[i * 30]]);
        }

        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);

        var options = new TdsServerOptions { PacketSize = packetSize };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(result));

        await server.StartAsync();
        await using var connection = new SqlConnection(CreateConnectionString(Assert.Single(server.Ports)) + $";Packet Size={Math.Min(packetSize, MaxSqlClientPacketSize).ToString(CultureInfo.InvariantCulture)}");
        await connection.OpenAsync();
        Assert.Equal(Math.Min(packetSize, 32767), connection.PacketSize);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";

        using (var reader = command.ExecuteReader())
        {
            for (var i = 0; i < 300; i++)
            {
                Assert.True(reader.Read());
                AssertRow(reader, i);
            }

            Assert.False(reader.Read());
        }

        await using (var reader = await command.ExecuteReaderAsync())
        {
            for (var i = 0; i < 300; i++)
            {
                Assert.True(await reader.ReadAsync());
                AssertRow(reader, i);
            }

            Assert.False(await reader.ReadAsync());
        }

        static void AssertRow(SqlDataReader reader, int i)
        {
            Assert.Equal(i, reader.GetInt32(0));
            Assert.Equal(CreateLongText(i * 37), reader.GetString(1));
            Assert.HasCount(i * 30, (byte[])reader.GetValue(2));
        }
    }

    [Theory]
    [InlineData(4096, 8000u, 4096)] // the default of the server and of SqlClient
    [InlineData(4096, 0u, 4096)]
    [InlineData(512, 4096u, 512)]
    [InlineData(8000, 512u, 512)]
    [InlineData(8000, 1u, 512)]
    [InlineData(8000, 511u, 512)]
    [InlineData(8000, 4096u, 4096)]
    [InlineData(8000, 0u, 8000)]
    [InlineData(1023, 8000u, 1023)]
    [InlineData(65535, 0u, 32767)]
    [InlineData(65535, 32768u, 32767)]
    [InlineData(65535, uint.MaxValue, 32767)]
    [InlineData(32767, 32766u, 32766)]
    public async Task RawClient_Login_AnnouncesThePacketSizeOfTheResponses(int serverPacketSize, uint clientPacketSize, int expectedPacketSize)
    {
        var result = new TdsQueryResult();
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Long", TdsColumnType.Binary));
        resultSet.Rows.Add([new byte[100_000]]);
        result.ResultSets.Add(resultSet);

        var options = new TdsServerOptions { PacketSize = serverPacketSize };
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(result));

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7(packetSize: clientPacketSize));
        var (_, loginResponse) = await client.ReadMessageAsync();
        Assert.Equal([expectedPacketSize.ToString(CultureInfo.InvariantCulture)], GetAnnouncedPacketSizes(loginResponse));

        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
        Assert.HasCount(expectedPacketSize - 8, await client.ReadPacketAsync());
        Assert.HasCount(expectedPacketSize - 8, await client.ReadPacketAsync());
    }

    [Fact]
    public async Task RawClient_Login_PacketsOfTheLoginResponse_AreLimitedTo4096Bytes()
    {
        var options = new TdsServerOptions { PacketSize = 32767 };
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Fail(new string('a', 4000))),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7(packetSize: 32767));
        Assert.HasCount(4096 - 8, await client.ReadPacketAsync());
    }

    [Fact]
    public async Task RawClient_Json_WithoutJsonSupport_IsSentAsNVarCharMax()
    {
        // A client that does not ask for JSONSUPPORT, such as tedious, cannot read the json type (0xF4)
        var (loginResponse, response) = await LoginAndSelectJsonAsync(featureExtension: null);
        Assert.DoesNotContain(ReadLoginResponseTokens(loginResponse), token => token.Token is 0xAE);

        var typeInfo = response.AsSpan(9); // COLMETADATA, column count, user type and flags
        Assert.Equal([0xE7, 0xFF, 0xFF, 0x09, 0x04, 0xD0, 0x00, 0x34], typeInfo[..8].ToArray());
        Assert.Equal(JsonTestValue, ReadPartiallyLengthPrefixedValue(typeInfo[8..], Encoding.Unicode));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)] // The server acknowledges the highest version it supports
    public async Task RawClient_Json_WithJsonSupport_IsAcknowledgedAndSentAsJson(byte version)
    {
        // UTF8_SUPPORT comes first, as SqlClient sends it, so the server skips the features it does not answer
        var (loginResponse, response) = await LoginAndSelectJsonAsync(featureExtension: [0x0A, 0x00, 0x00, 0x00, 0x00, 0x0D, 0x01, 0x00, 0x00, 0x00, version, 0xFF]);
        Assert.Equal(
            [
                new LoginResponseToken(0xE3, 1, "master"),
                new LoginResponseToken(0xE3, 7, "0904D00034"),
                new LoginResponseToken(0xAD, 0, "Microsoft SQL Server\0\0"),
                new LoginResponseToken(0xAE, 0, "0D0100000001FF"), // JSONSUPPORT version 1
                new LoginResponseToken(0xE3, 4, "4096"),
                new LoginResponseToken(0xFD, 0, null),
            ],
            ReadLoginResponseTokens(loginResponse));

        var typeInfo = response.AsSpan(9);
        Assert.Equal(0xF4, typeInfo[0]);
        Assert.Equal(JsonTestValue, ReadPartiallyLengthPrefixedValue(typeInfo[1..], Encoding.UTF8));
    }

    [Theory]
    [InlineData(new byte[] { 0x0D, 0x01, 0x00, 0x00, 0x00, 0x00, 0xFF })] // version 0
    [InlineData(new byte[] { 0x0D, 0x00, 0x00, 0x00, 0x00, 0xFF })] // no version
    [InlineData(new byte[] { 0x0A, 0x00, 0x00, 0x00, 0x00, 0xFF, 0x0D, 0x01, 0x00, 0x00, 0x00, 0x01, 0xFF })] // after the terminator
    [InlineData(new byte[] { 0x0A, 0xFF, 0x00, 0x00, 0x00, 0x0D, 0x01, 0x00, 0x00, 0x00, 0x01, 0xFF })] // the previous feature overruns the payload
    public async Task RawClient_Json_WithInvalidJsonSupport_IsSentAsNVarCharMax(byte[] featureExtension)
    {
        var (loginResponse, response) = await LoginAndSelectJsonAsync(featureExtension);
        Assert.DoesNotContain(ReadLoginResponseTokens(loginResponse), token => token.Token is 0xAE);
        Assert.Equal(0xE7, response[9]);
    }

    private const string JsonTestValue = "{\"name\":\"caf\u00E9 \U0001F600\"}";

    /// <summary>Logs in with a raw LOGIN7, then runs a query whose result is a json column, and returns both responses.</summary>
    private static async Task<(byte[] LoginResponse, byte[] Response)> LoginAndSelectJsonAsync(byte[]? featureExtension)
    {
        var result = new TdsQueryResult();
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Data", TdsColumnType.Json));
        resultSet.Rows.Add([JsonTestValue]);
        result.ResultSets.Add(resultSet);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(result));

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7(featureExtension: featureExtension));
        var (_, loginResponse) = await client.ReadMessageAsync();
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT Data"));
        var (_, response) = await client.ReadMessageAsync();
        Assert.Equal(0x81, response[0]);
        return (loginResponse, response);
    }

    /// <summary>Reads the value of a ROW token whose single column is sent partially-length-prefixed, after the column name.</summary>
    private static string ReadPartiallyLengthPrefixedValue(ReadOnlySpan<byte> columnNameAndRow, Encoding encoding)
    {
        var position = 1 + (columnNameAndRow[0] * 2);
        Assert.Equal(0xD1, columnNameAndRow[position++]);
        var totalLength = BinaryPrimitives.ReadInt64LittleEndian(columnNameAndRow[position..]);
        position += sizeof(long);
        var value = new List<byte>();
        while (BinaryPrimitives.ReadInt32LittleEndian(columnNameAndRow[position..]) is var chunkLength and not 0)
        {
            position += sizeof(int);
            value.AddRange(columnNameAndRow.Slice(position, chunkLength));
            position += chunkLength;
        }

        Assert.Equal(totalLength, value.Count);
        return encoding.GetString([.. value]);
    }

    [Theory]
    [InlineData(4096, "Optional", false, null, 4096)]
    [InlineData(4096, "Optional", false, 512, 512)]
    [InlineData(16000, "Optional", false, null, 8000)] // SqlClient asks for 8000 by default
    [InlineData(65535, "Optional", false, 32768, 32767)]
    [InlineData(65535, "Optional", true, 32768, 32767)]
    [InlineData(65535, "LoginOnly", false, 32768, 32767)]
    [InlineData(65535, "LoginOnly", true, 32768, 32767)]
    [InlineData(65535, "True", false, 32768, 16383)]
    [InlineData(65535, "True", true, 32768, 16368)]
    [InlineData(512, "True", false, null, 512)]
    [InlineData(512, "True", true, null, 512)]
    [InlineData(513, "LoginOnly", true, null, 513)]
    public async Task SqlClient_PacketSize_IsNegotiated(int serverPacketSize, string encryption, bool mars, int? clientPacketSize, int expectedPacketSize)
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var options = new TdsServerOptions { PacketSize = serverPacketSize };
        if (encryption is not "Optional")
        {
            options.TlsPfxPath = tlsCertificateFiles.PfxPath;
            options.TlsPfxPassword = tlsCertificateFiles.PfxPassword;
        }

        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                var value = Assert.Single(context.Parameters, parameter => parameter.Name == "@value").AsString()!;
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.NVarChar));
                resultSet.Rows.Add([value]);
                resultSet.Rows.Add(["end"]);

                var result = new TdsQueryResult();
                result.ResultSets.Add(resultSet);
                return ValueTask.FromResult(result);
            });

        await server.StartAsync();
        var connectionString = CreateConnectionString(Assert.Single(server.Ports), encrypt: encryption is "True" ? "True" : "Optional", connectTimeout: 30);
        if (mars)
        {
            connectionString += ";MultipleActiveResultSets=True";
        }

        if (clientPacketSize is not null)
        {
            connectionString += $";Packet Size={clientPacketSize.Value.ToString(CultureInfo.InvariantCulture)}";
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        Assert.Equal(expectedPacketSize, connection.PacketSize);

        // The request and the response both span many packets
        var expected = CreateLongText(100_000);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @value";
        command.Parameters.Add("@value", System.Data.SqlDbType.NVarChar, -1).Value = expected;
        using (var reader = command.ExecuteReader())
        {
            Assert.True(reader.Read());
            Assert.Equal(expected, reader.GetString(0));
            Assert.True(reader.Read());
            Assert.Equal("end", reader.GetString(0));
        }

        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            Assert.Equal(expected, reader.GetString(0));
            Assert.True(await reader.ReadAsync());
            Assert.Equal("end", reader.GetString(0));
        }
    }

    /// <summary>The largest value <c>Packet Size</c> accepts in the connection string.</summary>
    private const int MaxSqlClientPacketSize = 32768;

    /// <summary>Returns the packet sizes that the ENVCHANGE tokens of a login response announce.</summary>
    private static List<string> GetAnnouncedPacketSizes(ReadOnlySpan<byte> loginResponse)
    {
        var result = new List<string>();

        // Every token has a length, except DONE, which is the last one
        while (loginResponse[0] is not 0xFD)
        {
            var body = loginResponse.Slice(3, BinaryPrimitives.ReadUInt16LittleEndian(loginResponse[1..]));
            if (loginResponse[0] is 0xE3 && body[0] is 4)
            {
                result.Add(Encoding.Unicode.GetString(body.Slice(2, body[1] * 2)));
                Assert.Equal("4096", Encoding.Unicode.GetString(body[(3 + (body[1] * 2))..]));
            }

            loginResponse = loginResponse[(3 + body.Length)..];
        }

        return result;
    }

    [Fact]
    public async Task RawClient_Login_SendsTheTokensInTheOrderOfSqlServer()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7(packetSize: 4096));
        var (_, loginResponse) = await client.ReadMessageAsync();

        // The same tokens as the login response of MS-TDS 4.4, without the INFO tokens and the language
        Assert.Equal(
            [
                new LoginResponseToken(0xE3, 1, "master"),
                new LoginResponseToken(0xE3, 7, "0904D00034"),
                new LoginResponseToken(0xAD, 0, "Microsoft SQL Server\0\0"),
                new LoginResponseToken(0xE3, 4, "4096"),
                new LoginResponseToken(0xFD, 0, null),
            ],
            ReadLoginResponseTokens(loginResponse));
    }

    [Theory]
    [InlineData(1, "\0\0")]
    [InlineData(253, "\0\0")]
    [InlineData(254, "\0")]
    [InlineData(255, "")]
    public async Task RawClient_Login_PadsTheProgramNameWhenItFits(int programNameLength, string padding)
    {
        var options = new TdsServerOptions { ProgramName = new string('p', programNameLength) };
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
        var (_, loginResponse) = await client.ReadMessageAsync();

        var loginAck = Assert.Single(ReadLoginResponseTokens(loginResponse), token => token.Token is 0xAD);
        Assert.Equal(options.ProgramName + padding, loginAck.Value);
    }

    [Theory]
    [InlineData(null, 4096u)]
    [InlineData("master", 4096u)]
    [InlineData("master", 1000u)]
    [InlineData("master", 8000u)]
    public async Task RawClient_Login_CanBeReadByTdsProxy(string? database, uint packetSize)
    {
        // https://github.com/meziantou/Meziantou.Framework/issues/5962
        // As with SQL Server, TDSProxy reads the response only when the packet size has 4 digits: the ENVCHANGE token
        // that follows LOGINACK is then as long as the bytes that TDSProxy skips.
        var options = new TdsServerOptions { PacketSize = 8000 };
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success(database)),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7(packetSize: packetSize));
        var (_, loginResponse) = await client.ReadMessageAsync();

        var tokens = ReadLoginResponseTokensAsTdsProxy(loginResponse);
        Assert.Contains((byte)0xAD, tokens);
        Assert.Equal(0xFD, tokens[^1]);
    }

    private sealed record LoginResponseToken(byte Token, byte EnvironmentChangeType, string? Value);

    /// <summary>
    /// Reads the tokens of a login response, and checks that each one is as long as its fields. The value of a token is
    /// the program name of LOGINACK, the new value of ENVCHANGE, in hexadecimal for the collation, or the features of
    /// FEATUREEXTACK in hexadecimal, with their terminator.
    /// </summary>
    private static List<LoginResponseToken> ReadLoginResponseTokens(ReadOnlySpan<byte> response)
    {
        var tokens = new List<LoginResponseToken>();
        while (true)
        {
            var token = response[0];
            if (token is 0xFD)
            {
                Assert.HasCount(13, response); // DONE is the last token
                tokens.Add(new LoginResponseToken(token, 0, null));
                return tokens;
            }

            if (token is 0xAE)
            {
                // FEATUREEXTACK has no length: FeatureId, FeatureAckDataLen and FeatureAckData, until 0xFF
                var length = 1;
                while (response[length] is not 0xFF)
                {
                    length += 5 + (int)BinaryPrimitives.ReadUInt32LittleEndian(response[(length + 1)..]);
                }

                tokens.Add(new LoginResponseToken(token, 0, Convert.ToHexString(response[1..(length + 1)])));
                response = response[(length + 1)..];
                continue;
            }

            var body = response.Slice(3, BinaryPrimitives.ReadUInt16LittleEndian(response[1..]));
            switch (token)
            {
                case 0xAD:
                    // Interface, TDS version, ProgName (B_VARCHAR) and ProgVersion
                    Assert.Equal(1, body[0]);
                    Assert.HasCount(10 + (body[5] * 2), body);
                    tokens.Add(new LoginResponseToken(token, 0, Encoding.Unicode.GetString(body.Slice(6, body[5] * 2))));
                    break;

                case 0xE3:
                    // The new and old values are B_VARCHAR, or B_VARBYTE for the collation
                    var type = body[0];
                    var unitSize = type is 7 ? 1 : 2;
                    var newValue = body.Slice(2, body[1] * unitSize);
                    var oldValueLength = body[2 + newValue.Length] * unitSize;
                    Assert.HasCount(3 + newValue.Length + oldValueLength, body);
                    tokens.Add(new LoginResponseToken(token, type, type is 7 ? Convert.ToHexString(newValue) : Encoding.Unicode.GetString(newValue)));
                    break;

                default:
                    Assert.Fail($"Unexpected token 0x{token:X2} in the login response");
                    break;
            }

            response = response[(3 + body.Length)..];
        }
    }

    /// <summary>
    /// Returns the tokens of a login response as TDSProxy (https://github.com/tech-software/TDSProxy) reads them. It
    /// computes the length of LOGINACK from the characters of the program name instead of its bytes, and skips the
    /// difference after the token: as many bytes as the program name has characters. It fails on unknown tokens.
    /// </summary>
    private static List<byte> ReadLoginResponseTokensAsTdsProxy(ReadOnlySpan<byte> response)
    {
        var tokens = new List<byte>();
        while (true)
        {
            var token = response[0];
            Assert.Contains(token, (byte[])[0xAA, 0xAB, 0xAD, 0xAE, 0xE3, 0xFD]);
            tokens.Add(token);
            if (token is 0xFD)
            {
                return tokens;
            }

            var length = 3 + BinaryPrimitives.ReadUInt16LittleEndian(response[1..]);
            if (token is 0xAD)
            {
                length += response[8]; // the number of characters of ProgName
            }

            response = response[length..];
        }
    }

    /// <summary>The position of the second column in the result of <see cref="CreatePaddedLongTextResult"/> when the padding is empty.</summary>
    private const int LongTextOffset = 3 /* COLMETADATA token and column count */ + 16 /* "Pad" */ + 23 /* "Long" */ + 1 /* ROW token */ + 2 /* length of "Pad" */;

    private static TdsQueryResult CreatePaddedLongTextResult(int paddingLength, string text)
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Pad", TdsColumnType.Binary));
        resultSet.Columns.Add(new TdsColumn("Long", TdsColumnType.NVarChar));
        resultSet.Rows.Add([new byte[paddingLength], text]);

        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);
        return result;
    }

    private static string CreateLongText(int length)
    {
        return string.Create(length, state: 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = (char)('a' + (i % 26));
            }
        });
    }

    [Fact]
    public async Task SqlClient_ResultSet_ValueThatCannotBeSerialized_ReturnsErrorInsteadOfDroppingTheConnection()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Int32));
        resultSet.Rows.Add(["not-a-number"]);

        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(result));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";

        var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteScalarAsync());

        // A SQL error, not "A transport-level error has occurred", which retry logic treats as transient.
        Assert.Equal(50005, exception.Number);
        Assert.Contains("Failed to build the query response", exception.Message);
    }

    [Fact]
    public async Task SqlClient_ResultSet_TypedColumns_UseTheirOwnTdsTypes()
    {
        var expectedGuid = Guid.Parse("1b4e28ba-2fa1-11d2-883f-0016d3cca427");
        var expectedDateTime = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Unspecified);
        var expectedDateTime2 = new DateTime(2020, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified);
        var expectedOffset = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));

        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Decimal", TdsColumnType.Decimal));
        resultSet.Columns.Add(new TdsColumn("Money", TdsColumnType.Money));
        resultSet.Columns.Add(new TdsColumn("SmallMoney", TdsColumnType.SmallMoney));
        resultSet.Columns.Add(new TdsColumn("Guid", TdsColumnType.Guid));
        resultSet.Columns.Add(new TdsColumn("Date", TdsColumnType.Date));
        resultSet.Columns.Add(new TdsColumn("Time", TdsColumnType.Time));
        resultSet.Columns.Add(new TdsColumn("DateTime", TdsColumnType.DateTime));
        resultSet.Columns.Add(new TdsColumn("DateTime2", TdsColumnType.DateTime2));
        resultSet.Columns.Add(new TdsColumn("DateTimeOffset", TdsColumnType.DateTimeOffset));
        resultSet.Columns.Add(new TdsColumn("Xml", TdsColumnType.Xml));
        resultSet.Rows.Add(
        [
            1234.5678m,
            12.34m,
            -1.5m,
            expectedGuid,
            new DateOnly(2020, 1, 2),
            new TimeOnly(3, 4, 5, 123),
            expectedDateTime,
            expectedDateTime2,
            expectedOffset,
            "<root />",
        ]);

        var values = await ReadRowAsync(resultSet);

        // Each value comes back as its CLR type, not as a string.
        Assert.Equal(1234.5678m, values[0]);
        Assert.Equal(12.34m, values[1]);
        Assert.Equal(-1.5m, values[2]);
        Assert.Equal(expectedGuid, values[3]);
        Assert.Equal(new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Unspecified), values[4]);
        Assert.Equal(new TimeSpan(0, 3, 4, 5, 123), values[5]);
        Assert.Equal(expectedDateTime, values[6]);
        Assert.Equal(expectedDateTime2, values[7]);
        Assert.Equal(expectedOffset, values[8]);
        Assert.Equal("<root />", values[9]);
    }

    [Theory]
    [InlineData("2024-01-02T03:04:05.1230000", "2024-01-02T03:04:05.1230000")]
    [InlineData("2024-01-02T03:04:05.9970000", "2024-01-02T03:04:05.9970000")]
    [InlineData("2024-01-02T03:04:05.1234999", "2024-01-02T03:04:05.1230000")]
    [InlineData("2024-01-02T03:04:05.0010000", "2024-01-02T03:04:05.0000000")]
    [InlineData("2024-01-02T03:04:05.0020000", "2024-01-02T03:04:05.0030000")]
    [InlineData("2024-01-02T03:04:05.0050000", "2024-01-02T03:04:05.0070000")]
    [InlineData("2024-01-02T03:04:05.9990000", "2024-01-02T03:04:06.0000000")]
    [InlineData("2024-01-02T23:59:59.9990000", "2024-01-03T00:00:00.0000000")]
    public async Task SqlClient_ResultSet_DateTimeColumn_IsRoundedToTheNearest300thOfASecond(string value, string expected)
    {
        var dateTime = DateTime.ParseExact(value, "O", CultureInfo.InvariantCulture);
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.DateTime));
        resultSet.Rows.Add([dateTime]);

        var values = await ReadRowAsync(resultSet);

        Assert.Equal(DateTime.ParseExact(expected, "O", CultureInfo.InvariantCulture), values[0]);
        Assert.Equal(new SqlDateTime(dateTime).Value, values[0]);
    }

    [Fact]
    public async Task SqlClient_ResultSet_DateTimeColumn_LastDay_RoundsDownToTheLastValue()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.DateTime));
        resultSet.Rows.Add([new DateTime(9999, 12, 31, 23, 59, 59, 998, DateTimeKind.Unspecified)]);

        var values = await ReadRowAsync(resultSet);

        Assert.Equal(SqlDateTime.MaxValue.Value, values[0]);
    }

    [Fact]
    public async Task SqlClient_ResultSet_DateTimeColumn_RoundedUpToTheFirstDay()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.DateTime));
        resultSet.Rows.Add([new DateTime(1752, 12, 31, 23, 59, 59, 999, DateTimeKind.Unspecified)]);

        var values = await ReadRowAsync(resultSet);

        Assert.Equal(SqlDateTime.MinValue.Value, values[0]);
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00.0000000")]
    [InlineData("1752-12-31T23:59:59.9980000")]
    [InlineData("9999-12-31T23:59:59.9990000")]
    [InlineData("9999-12-31T23:59:59.9999999")]
    public async Task SqlClient_ResultSet_DateTimeColumn_OutOfRange_ReturnsError(string value)
    {
        // As SQL Server does (error 242), a value out of the range of datetime once rounded, from 1753-01-01 to
        // 9999-12-31 23:59:59.997, is rejected
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.DateTime));
        resultSet.Rows.Add([DateTime.ParseExact(value, "O", CultureInfo.InvariantCulture)]);

        var exception = await Assert.ThrowsAsync<SqlException>(() => ReadRowAsync(resultSet));

        Assert.Equal(50005, exception.Number);
    }

    [Fact]
    public async Task SqlClient_ResultSet_DateTime2Column_BeforeTheRangeOfDateTime()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.DateTime2));
        resultSet.Rows.Add([DateTime.MinValue]);

        var values = await ReadRowAsync(resultSet);

        Assert.Equal(DateTime.MinValue, values[0]);
    }

    [Fact]
    public async Task SqlClient_ResultSet_TypedColumns_NullValues()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Decimal", TdsColumnType.Decimal));
        resultSet.Columns.Add(new TdsColumn("Money", TdsColumnType.Money));
        resultSet.Columns.Add(new TdsColumn("Guid", TdsColumnType.Guid));
        resultSet.Columns.Add(new TdsColumn("Date", TdsColumnType.Date));
        resultSet.Columns.Add(new TdsColumn("Time", TdsColumnType.Time));
        resultSet.Columns.Add(new TdsColumn("DateTime", TdsColumnType.DateTime));
        resultSet.Columns.Add(new TdsColumn("DateTime2", TdsColumnType.DateTime2));
        resultSet.Columns.Add(new TdsColumn("DateTimeOffset", TdsColumnType.DateTimeOffset));
        resultSet.Columns.Add(new TdsColumn("Xml", TdsColumnType.Xml));
        resultSet.Rows.Add([null, null, null, null, null, null, null, null, null]);

        var values = await ReadRowAsync(resultSet);

        Assert.All(values, value => Assert.Equal(DBNull.Value, value));
    }

    [Fact]
    public async Task SqlClient_ResultSet_DecimalColumn_UsesLargestScaleInTheColumn()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Decimal));
        resultSet.Rows.Add([1m]);
        resultSet.Rows.Add([2.5m]);
        resultSet.Rows.Add([-3.12345m]);

        var rows = await ReadResultSetAsync(resultSet, (reader, ordinal) => reader.GetDecimal(ordinal).ToString(CultureInfo.InvariantCulture));

        Assert.Equal(["1.00000", "2.50000", "-3.12345"], rows);
    }

    [Fact]
    public async Task SqlClient_ResultSet_DecimalColumn_LargeMagnitudeRescaledToTheColumnScale()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Decimal));
        resultSet.Rows.Add([decimal.MaxValue]);
        resultSet.Rows.Add([decimal.MinValue]);
        resultSet.Rows.Add([0.1m]);

        // Lifting decimal.MaxValue to the column's scale needs a magnitude wider than the 96 bits of a decimal,
        // so the values are read as SqlDecimal, which carries the full 38 digits the column advertises.
        var rows = await ReadResultSetAsync(resultSet, (reader, ordinal) => reader.GetSqlDecimal(ordinal).ToString());

        Assert.Equal(["79228162514264337593543950335.0", "-79228162514264337593543950335.0", "0.1"], rows);
    }

    [Fact]
    public async Task SqlClient_ResultSet_DecimalColumn_ScaledValueExceedingThePrecision_ReturnsError()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Decimal));
        resultSet.Rows.Add([10000000000000000000000000000m]);
        resultSet.Rows.Add([0.0000000000000000000000000001m]);

        // A common scale of 28 would need 57 digits, which does not fit the precision the column advertises.
        var exception = await Assert.ThrowsAsync<SqlException>(() => ReadResultSetAsync(resultSet, (reader, ordinal) => reader.GetSqlDecimal(ordinal).ToString()));

        Assert.Equal(50005, exception.Number);
    }

    [Fact]
    public async Task SqlServerBrowser_UnicastInstance_ReturnsTcpPort()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.SqlServerBrowser = new TdsSqlServerBrowserOptions { InstanceName = "TEST", ServerName = "MYSERVER", Port = 0 };

        using var server = CreateBrowserTestServer(options);
        await server.StartAsync();
        var tcpPort = Assert.Single(server.Ports);
        var browserPort = server.SqlServerBrowserPort ?? throw new InvalidOperationException("The SQL Server Browser responder is not running");

        var response = await SendSqlServerBrowserRequestAsync(browserPort, [0x04, .. "test"u8, 0x00]);

        Assert.Equal($"ServerName;MYSERVER;InstanceName;TEST;IsClustered;No;Version;16.0.1000.6;tcp;{tcpPort};;", response);
    }

    [Theory]
    [InlineData("15.0.2000.5", "15.0.2000.5")]
    [InlineData("15.0", "15.0.0.0")]
    public async Task SqlServerBrowser_AdvertisesServerVersion(string serverVersion, string expectedVersion)
    {
        var options = new TdsServerOptions { ServerVersion = Version.Parse(serverVersion) };
        options.AddTcpListener(0, IPAddress.Loopback);
        options.EnableSqlServerBrowser("TEST", port: 0);

        using var server = CreateBrowserTestServer(options);
        await server.StartAsync();

        var response = await SendSqlServerBrowserRequestAsync(server.SqlServerBrowserPort!.Value, [0x04, .. "TEST"u8, 0x00]);

        Assert.Contains($";Version;{expectedVersion};", response);
    }

    [Theory]
    [InlineData((byte)0x02)]
    [InlineData((byte)0x03)]
    public async Task SqlServerBrowser_ListInstances_ReturnsTcpPort(byte requestType)
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.EnableSqlServerBrowser("TEST", port: 0);

        using var server = CreateBrowserTestServer(options);
        await server.StartAsync();
        var tcpPort = Assert.Single(server.Ports);

        var response = await SendSqlServerBrowserRequestAsync(server.SqlServerBrowserPort!.Value, [requestType]);

        Assert.Contains(";InstanceName;TEST;", response);
        Assert.EndsWith($";tcp;{tcpPort};;", response);
    }

    [Fact]
    public async Task SqlServerBrowser_UnknownInstance_DoesNotAnswer()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.EnableSqlServerBrowser("TEST", port: 0);

        using var server = CreateBrowserTestServer(options);
        await server.StartAsync();

        await Assert.ThrowsAsync<TimeoutException>(() => SendSqlServerBrowserRequestAsync(server.SqlServerBrowserPort!.Value, [0x04, .. "OTHER"u8, 0x00], TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task SqlServerBrowser_Hosted_AdvertisesKestrelPort()
    {
        int browserPort;
        using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            browserPort = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.AddTdsServer(options =>
        {
            options.AddTcpListener(0, IPAddress.Loopback);
            options.EnableSqlServerBrowser("HOSTED", browserPort);
            options.ServerVersion = new Version(15, 0, 2000, 5);
        });

        await using var app = builder.Build();
        app.MapTdsHandlers(
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await app.StartAsync();
        try
        {
            var response = await SendSqlServerBrowserRequestAsync(browserPort, [0x04, .. "HOSTED"u8, 0x00]);
            var tcpPort = int.Parse(response.Split(';')[9], CultureInfo.InvariantCulture);
            Assert.NotEqual(0, tcpPort);
            Assert.Contains(";Version;15.0.2000.5;", response);

            await using var connection = new SqlConnection(CreateConnectionString(tcpPort));
            await connection.OpenAsync();
            Assert.Equal("15.00.2000", connection.ServerVersion);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task SqlClient_InstanceName_ConnectsThroughSqlServerBrowser()
    {
        // SqlClient always sends its SQL Server Browser request to UDP port 1434. The test process of each target
        // framework runs this test, so a lock file serializes them. Skip when another program owns the port.
        await using var portLock = await AcquireFileLockAsync(Path.Combine(Path.GetTempPath(), "Meziantou.Framework.TdsServer.Tests.SqlServerBrowser.lock"));
        if (!IsUdpPortAvailable(TdsSqlServerBrowserOptions.DefaultPort))
        {
            global::Xunit.Assert.Skip($"UDP port {TdsSqlServerBrowserOptions.DefaultPort} is not available");
        }

        #region TdsServer_SqlServerBrowser
        var options = new TdsServerOptions();
        options.AddTcpListener(port: 0, bindAddress: IPAddress.Loopback);
        options.EnableSqlServerBrowser("SALES"); // UDP port 1434, on 127.0.0.1

        using var server = new TdsServer(
            options,
            authenticationHandler: (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            queryHandler: (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();

        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = @"127.0.0.1\SALES", // host\instance: the client asks the SQL Server Browser for the port
            UserID = "app",
            Password = "Password123!",
            Encrypt = SqlConnectionEncryptOption.Optional,
        }.ConnectionString;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        #endregion

        Assert.Equal(ConnectionState.Open, connection.State);
    }

    [Fact]
    public async Task TdsServer_PreLogin_AnswersInstanceOptionWithOneByte()
    {
        // The client sends the instance name in INSTOPT. SqlClient rejects a response whose INSTOPT is not 1 byte long,
        // as when it connects through the SQL Server Browser.
        // VERSION, ENCRYPTION (OFF), INSTOPT ("SALES"), THREADID, MARS
        byte[] request =
        [
            0x00, 0x00, 0x1A, 0x00, 0x06, 0x01, 0x00, 0x20, 0x00, 0x01, 0x02, 0x00, 0x21, 0x00, 0x06, 0x03, 0x00, 0x27, 0x00, 0x04, 0x04, 0x00, 0x2B, 0x00, 0x01, 0xFF,
            0x10, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00,
            (byte)'S', (byte)'A', (byte)'L', (byte)'E', (byte)'S', 0x00,
            0x01, 0x02, 0x03, 0x04,
            0x00,
        ];

        var (packetType, payload) = await RawTdsClient.SendPreLoginAsync(request);

        // The data of the options follows the option table without gaps. ENCRYPTION is NOT_SUP, as the server has no
        // certificate, and INSTOPT is 0: the instance name matches.
        byte[] expected =
        [
            0x00, 0x00, 0x1A, 0x00, 0x06, 0x01, 0x00, 0x20, 0x00, 0x01, 0x02, 0x00, 0x21, 0x00, 0x01, 0x03, 0x00, 0x22, 0x00, 0x04, 0x04, 0x00, 0x26, 0x00, 0x01, 0xFF,
            0x10, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x02,
            0x00,
            0x01, 0x02, 0x03, 0x04,
            0x00,
        ];
        Assert.Equal(0x04, packetType); // tabular result
        Assert.Equal(expected, payload);
    }

    [Fact]
    public async Task TdsServer_PreLogin_WithResponseLongerThanTheOffsetsAllow_IsRejected()
    {
        // Two TRACEID options describe the same 60000 bytes. The response repeats the data of each option, and would
        // be longer than the 16-bit offsets of the option table can address.
        var request = new byte[16 + 60000];
        request[0] = 0x01; // ENCRYPTION
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(1, 2), 16);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(3, 2), 1);
        for (var position = 5; position < 15; position += 5)
        {
            request[position] = 0x05; // TRACEID
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(position + 1, 2), 16);
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(position + 3, 2), 60000);
        }

        request[15] = 0xFF;
        request[16] = 0x02;

        var (packetType, payload) = await RawTdsClient.SendPreLoginAsync(request);

        Assert.Equal(0x04, packetType); // tabular result
        Assert.True(payload.AsSpan().IndexOf(Encoding.Unicode.GetBytes("Invalid pre-login packet")) >= 0, "The response should be the pre-login error");
    }

    private static bool IsUdpPortAvailable(int port)
    {
        try
        {
            using var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static async Task<FileStream> AcquireFileLockAsync(string path)
    {
        var deadline = DateTime.UtcNow.AddMinutes(1);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }

    private static TdsServer CreateBrowserTestServer(TdsServerOptions options)
    {
        return new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
    }

    private static async Task<string> SendSqlServerBrowserRequestAsync(int port, byte[] request, TimeSpan? timeout = null)
    {
        using var client = new UdpClient(AddressFamily.InterNetwork);
        await client.SendAsync(request, new IPEndPoint(IPAddress.Loopback, port));
        var result = await client.ReceiveAsync().WaitAsync(timeout ?? TimeSpan.FromSeconds(30));

        var buffer = result.Buffer;
        Assert.Equal(0x05, buffer[0]);
        Assert.Equal(buffer.Length - 3, BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(1)));
        return System.Text.Encoding.ASCII.GetString(buffer, 3, buffer.Length - 3);
    }

    private static async Task<object[]> ReadRowAsync(TdsResultSet resultSet)
    {
        var rows = await ReadResultSetAsync(resultSet, (reader, _) =>
        {
            var values = new object[reader.FieldCount];
            _ = reader.GetValues(values);
            return values;
        });

        return Assert.Single(rows);
    }

    private static Task<List<string?>> ReadStringColumnAsync(TdsResultSet resultSet)
    {
        return ReadResultSetAsync(resultSet, (reader, ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal));
    }

    private static async Task<List<T>> ReadResultSetAsync<T>(TdsResultSet resultSet, Func<SqlDataReader, int, T> readValue)
    {
        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(result));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";

        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(readValue(reader, 0));
        }

        return rows;
    }

    [Fact]
    public async Task SqlClient_TextQuery_WithParameters_UsesRpc()
    {
        const string Marker = "TextQueryWithParametersMarker";
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc &&
                    string.Equals(context.ProcedureName, "sp_executesql", StringComparison.OrdinalIgnoreCase) &&
                    context.Parameters.Any(parameter => parameter.AsString()?.Contains(Marker, StringComparison.Ordinal) == true) &&
                    HasIntParameter(context.Parameters, 42))
                {
                    queryContextTask.TrySetResult(context);
                    return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 42));
                }

                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT @value /* {Marker} */";
        _ = command.Parameters.Add(new SqlParameter("@value", SqlDbType.Int) { Value = 42 });

        var result = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(42, Convert.ToInt32(result, CultureInfo.InvariantCulture));
        Assert.Equal(TdsQueryRequestType.Rpc, capturedContext.RequestType);
        Assert.Equal("sp_executesql", capturedContext.ProcedureName, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(capturedContext.Parameters, parameter => parameter.Type == TdsColumnType.Int32 && IsExpectedIntParameter(parameter, 42));
    }

    [Fact]
    public async Task SqlClient_RpcParameter_VarBinaryMax_PreservesValue()
    {
        var payload = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 };
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc)
                {
                    queryContextTask.TrySetResult(context);
                }

                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @value";
        _ = command.Parameters.Add(new SqlParameter("@value", SqlDbType.VarBinary, -1) { Value = payload });

        _ = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var parameter = Assert.Single(capturedContext.Parameters, candidate => candidate.Name == "@value");
        Assert.Equal(TdsColumnType.Binary, parameter.Type);
        Assert.Equal(payload, parameter.AsBinary());
    }

    [Theory]
    [InlineData(50)]
    [InlineData(-1)]
    public async Task SqlClient_RpcParameter_VarChar_WithNonAsciiCharacters_PreservesValue(int size)
    {
        // varchar values are not Unicode: the client encodes them with the code page of the collation the server
        // advertised at login (CP1252 here), so 'é' travels as the single byte 0xE9.
        const string Expected = "café €";

        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc)
                {
                    queryContextTask.TrySetResult(context);
                }

                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @value";
        _ = command.Parameters.Add(new SqlParameter("@value", SqlDbType.VarChar, size) { Value = Expected });

        _ = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(capturedContext.HasCompleteParameters);
        var parameter = Assert.Single(capturedContext.Parameters, candidate => candidate.Name == "@value");
        Assert.Equal(Expected, parameter.AsString());
    }

    [Theory]
    [InlineData(SqlDbType.NVarChar, 0, 4000)]
    [InlineData(SqlDbType.NVarChar, 0, 4001)]
    [InlineData(SqlDbType.NVarChar, 0, 100_000)]
    [InlineData(SqlDbType.NVarChar, -1, 0)]
    [InlineData(SqlDbType.NVarChar, -1, 10)]
    [InlineData(SqlDbType.NVarChar, 5000, 5000)]
    [InlineData(SqlDbType.VarChar, 0, 8001)]
    [InlineData(SqlDbType.VarChar, -1, 10)]
    [InlineData(SqlDbType.NChar, 0, 4001)]
    [InlineData(SqlDbType.Char, 0, 8001)]
    [InlineData(SqlDbType.NText, 0, 0)]
    [InlineData(SqlDbType.NText, 0, 10)]
    [InlineData(SqlDbType.NText, 0, 5000)]
    [InlineData(SqlDbType.NText, 0, -1)]
    [InlineData(SqlDbType.Text, 0, 0)]
    [InlineData(SqlDbType.Text, 0, 10)]
    [InlineData(SqlDbType.Text, 0, 100_000)]
    [InlineData(SqlDbType.Text, 0, -1)]
    public async Task SqlClient_RpcParameters_LongString_AreAllDecoded(SqlDbType type, int size, int length)
    {
        object expected = length < 0 ? DBNull.Value : new string('\u00E9', length);
        var context = await CaptureRpcAsync(command =>
        {
            command.CommandText = "SELECT @before, @value, @after";
            _ = command.Parameters.Add(new SqlParameter("@before", SqlDbType.Int) { Value = 1 });
            var parameter = new SqlParameter("@value", type) { Value = expected };
            if (size is not 0)
            {
                parameter.Size = size;
            }

            _ = command.Parameters.Add(parameter);
            _ = command.Parameters.Add(new SqlParameter("@after", SqlDbType.NVarChar) { Value = "end" });
        });

        Assert.True(context.HasCompleteParameters);
        Assert.Equal(1, GetParameterValue(context, "@before", TdsColumnType.Int32));
        Assert.Equal(expected, GetParameterValue(context, "@value", TdsColumnType.NVarChar));
        Assert.Equal("end", GetParameterValue(context, "@after", TdsColumnType.NVarChar));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5000)]
    [InlineData(100_000)]
    [InlineData(-1)]
    public async Task SqlClient_RpcParameters_Image_AreAllDecoded(int length)
    {
        object expected = length < 0 ? DBNull.Value : Enumerable.Range(0, length).Select(i => (byte)i).ToArray();
        var context = await CaptureRpcAsync(command =>
        {
            command.CommandText = "SELECT @value, @after";
            _ = command.Parameters.Add(new SqlParameter("@value", SqlDbType.Image) { Value = expected });
            _ = command.Parameters.Add(new SqlParameter("@after", SqlDbType.Int) { Value = 1 });
        });

        Assert.True(context.HasCompleteParameters);
        Assert.Equal(expected, GetParameterValue(context, "@value", TdsColumnType.Binary));
        Assert.Equal(1, GetParameterValue(context, "@after", TdsColumnType.Int32));
    }

    [Theory]
    [InlineData(4000, 3)]
    [InlineData(4001, 3)]
    [InlineData(100_000, 3)]
    [InlineData(100, 500)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statement is a constant padded with spaces")]
    public async Task SqlClient_ExecuteSql_LongStatementOrDeclarations_AreAllDecoded(int statementLength, int parameterCount)
    {
        // SqlClient sends the statement and the parameter declarations as ntext when they exceed 4000 characters
        var statement = "SELECT @p0".PadRight(statementLength);
        var context = await CaptureRpcAsync(command =>
        {
            command.CommandText = statement;
            for (var i = 0; i < parameterCount; i++)
            {
                _ = command.Parameters.Add(new SqlParameter("@p" + i.ToString(CultureInfo.InvariantCulture), SqlDbType.NVarChar) { Value = "value" });
            }
        });

        Assert.True(context.HasCompleteParameters);
        Assert.Equal(parameterCount + 2, context.Parameters.Count);
        Assert.Equal(statement, context.Parameters[0].AsString());
        Assert.StartsWith("@p0 nvarchar", context.Parameters[1].AsString());
        Assert.All(context.Parameters.Skip(2), parameter => Assert.Equal("value", parameter.AsString()));
    }

    [Theory]
    [InlineData(new byte[] { 0x63, 0x04, 0x00, 0x00, 0x00 })] // no collation
    [InlineData(new byte[] { 0x63, 0x04, 0x00, 0x00, 0x00, 0x09, 0x04, 0xD0, 0x00, 0x34, 0x04, 0x00, 0x00 })] // truncated length
    [InlineData(new byte[] { 0x63, 0x04, 0x00, 0x00, 0x00, 0x09, 0x04, 0xD0, 0x00, 0x34, 0x04, 0x00, 0x00, 0x00, 0x61, 0x00 })] // truncated value
    [InlineData(new byte[] { 0x63, 0x04, 0x00, 0x00, 0x00, 0x09, 0x04, 0xD0, 0x00, 0x34, 0xFE, 0xFF, 0xFF, 0xFF })] // negative length
    [InlineData(new byte[] { 0x63, 0x04, 0x00, 0x00, 0x00, 0x09, 0x04, 0xD0, 0x00, 0x34, 0xFF, 0xFF, 0xFF, 0x7F })] // length overflow
    [InlineData(new byte[] { 0x23, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x61 })] // unknown collation
    [InlineData(new byte[] { 0x22, 0x04, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00, 0x61 })] // truncated value
    public async Task RawClient_RpcRequest_InvalidLongValue_ReportsIncompleteParameters(byte[] typeAndValue)
    {
        var payload = new List<byte> { 0x01, 0x00 };
        payload.AddRange(Encoding.Unicode.GetBytes("p"));
        payload.AddRange([0x00, 0x00]); // option flags
        payload.Add(0x02); // parameter name length, in characters
        payload.AddRange(Encoding.Unicode.GetBytes("@v"));
        payload.Add(0x00); // status
        payload.AddRange(typeAndValue);

        var context = await RawTdsClient.SendRpcRequestAsync([.. payload]);

        Assert.False(context.HasCompleteParameters);
        Assert.Empty(context.Parameters);
    }

    private static async Task<TdsQueryContext> CaptureRpcAsync(Action<SqlCommand> configure)
    {
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc)
                {
                    queryContextTask.TrySetResult(context);
                }

                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
            });

        await server.StartAsync();
        await using var connection = new SqlConnection(CreateConnectionString(Assert.Single(server.Ports)));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        configure(command);
        _ = await command.ExecuteScalarAsync();
        return await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SqlClient_RpcParameters_CommonSqlTypes_AreAllDecoded()
    {
        var expectedGuid = Guid.Parse("1b4e28ba-2fa1-11d2-883f-0016d3cca427");
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc)
                {
                    queryContextTask.TrySetResult(context);
                }

                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @guid, @decimal, @money, @smallmoney, @datetime, @smalldatetime, @date, @time, @datetime2, @offset, @int";
        _ = command.Parameters.Add(new SqlParameter("@guid", SqlDbType.UniqueIdentifier) { Value = expectedGuid });
        _ = command.Parameters.Add(new SqlParameter("@decimal", SqlDbType.Decimal) { Precision = 18, Scale = 4, Value = 1234.5678m });
        _ = command.Parameters.Add(new SqlParameter("@money", SqlDbType.Money) { Value = 12.34m });
        _ = command.Parameters.Add(new SqlParameter("@smallmoney", SqlDbType.SmallMoney) { Value = -1.5m });
        _ = command.Parameters.Add(new SqlParameter("@datetime", SqlDbType.DateTime) { Value = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Unspecified) });
        _ = command.Parameters.Add(new SqlParameter("@smalldatetime", SqlDbType.SmallDateTime) { Value = new DateTime(2020, 1, 2, 3, 4, 0, DateTimeKind.Unspecified) });
        _ = command.Parameters.Add(new SqlParameter("@date", SqlDbType.Date) { Value = new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Unspecified) });
        _ = command.Parameters.Add(new SqlParameter("@time", SqlDbType.Time) { Value = new TimeSpan(0, 3, 4, 5, 123) });
        _ = command.Parameters.Add(new SqlParameter("@datetime2", SqlDbType.DateTime2) { Value = new DateTime(2020, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified) });
        _ = command.Parameters.Add(new SqlParameter("@offset", SqlDbType.DateTimeOffset) { Value = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)) });
        _ = command.Parameters.Add(new SqlParameter("@int", SqlDbType.Int) { Value = 42 });

        _ = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(capturedContext.HasCompleteParameters);
        Assert.Equal(expectedGuid, GetParameterValue(capturedContext, "@guid", TdsColumnType.Guid));
        Assert.Equal(1234.5678m, GetParameterValue(capturedContext, "@decimal", TdsColumnType.Decimal));
        Assert.Equal(12.34m, GetParameterValue(capturedContext, "@money", TdsColumnType.Money));
        Assert.Equal(-1.5m, GetParameterValue(capturedContext, "@smallmoney", TdsColumnType.SmallMoney));
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Unspecified), GetParameterValue(capturedContext, "@datetime", TdsColumnType.DateTime));
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 0, DateTimeKind.Unspecified), GetParameterValue(capturedContext, "@smalldatetime", TdsColumnType.DateTime));
        Assert.Equal(new DateOnly(2020, 1, 2), GetParameterValue(capturedContext, "@date", TdsColumnType.Date));
        Assert.Equal(new TimeOnly(3, 4, 5, 123), GetParameterValue(capturedContext, "@time", TdsColumnType.Time));
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified), GetParameterValue(capturedContext, "@datetime2", TdsColumnType.DateTime2));
        Assert.Equal(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)), GetParameterValue(capturedContext, "@offset", TdsColumnType.DateTimeOffset));

        // The int parameter is sent last: before this fix the first undecodable type dropped everything after it.
        Assert.Equal(42, GetParameterValue(capturedContext, "@int", TdsColumnType.Int32));
    }

    [Theory]
    [InlineData("2024-01-02T03:04:05.1230000", "2024-01-02T03:04:05.1230000")]
    [InlineData("2024-01-02T03:04:05.9970000", "2024-01-02T03:04:05.9970000")]
    [InlineData("2024-01-02T03:04:05.0020000", "2024-01-02T03:04:05.0030000")]
    [InlineData("2024-01-02T03:04:05.9990000", "2024-01-02T03:04:06.0000000")]
    [InlineData("2024-01-02T23:59:59.9990000", "2024-01-03T00:00:00.0000000")]
    public async Task SqlClient_RpcParameter_DateTime_IsRoundedToTheMillisecond_AndEchoedUnchanged(string value, string expected)
    {
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType != TdsQueryRequestType.Rpc)
                {
                    return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
                }

                queryContextTask.TrySetResult(context);
                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.DateTime, context.Parameters.First(parameter => parameter.Name == "@value").Value));
            });

        await server.StartAsync();

        await using var connection = new SqlConnection(CreateConnectionString(Assert.Single(server.Ports)));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @value";
        _ = command.Parameters.Add(new SqlParameter("@value", SqlDbType.DateTime) { Value = DateTime.ParseExact(value, "O", CultureInfo.InvariantCulture) });

        var echoed = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // SqlClient rounds the value to 1/300 seconds, and reads them back rounded to the millisecond, as the server does
        var expectedValue = DateTime.ParseExact(expected, "O", CultureInfo.InvariantCulture);
        Assert.Equal(expectedValue, GetParameterValue(capturedContext, "@value", TdsColumnType.DateTime));
        Assert.Equal(expectedValue, echoed);
    }

    [Fact]
    public async Task SqlClient_RpcParameters_UndecodableType_ReportsIncompleteParameters()
    {
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc)
                {
                    queryContextTask.TrySetResult(context);
                }

                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @xml, @int";
        _ = command.Parameters.Add(new SqlParameter("@xml", SqlDbType.Xml) { Value = "<root />" });
        _ = command.Parameters.Add(new SqlParameter("@int", SqlDbType.Int) { Value = 42 });

        _ = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(capturedContext.HasCompleteParameters);
        Assert.DoesNotContain(capturedContext.Parameters, parameter => parameter.Name == "@int");
    }

    [Fact]
    public async Task RawClient_RpcRequest_ThatCannotBeParsed_ReportsIncompleteParameters()
    {
        // The whole RPC payload is undecodable, so there is no parameter list at all. Reporting it as complete
        // would tell a handler the client sent no parameters, which is exactly the case the flag exists to warn
        // about.
        var context = await RawTdsClient.SendRpcRequestAsync([0xAA, 0xBB, 0xCC, 0xDD]);

        Assert.False(context.HasCompleteParameters);
        Assert.Empty(context.Parameters);
    }

    [Fact]
    public async Task RawClient_RpcRequest_WithAnOutOfRangeDate_ReportsIncompleteParameters()
    {
        // A DATE value carries a 24-bit day count, which reaches far past year 9999. Out-of-range values have to
        // take the same "cannot decode" path as any other bad parameter instead of throwing out of the parser.
        var payload = new List<byte> { 0x01, 0x00 };
        payload.AddRange(Encoding.Unicode.GetBytes("p"));
        payload.AddRange([0x00, 0x00]); // option flags
        payload.Add(0x02); // parameter name length, in characters
        payload.AddRange(Encoding.Unicode.GetBytes("@d"));
        payload.Add(0x00); // status
        payload.Add(0x28); // DATEN
        payload.Add(0x03); // value length
        payload.AddRange([0xFF, 0xFF, 0xFF]); // day count far beyond DateOnly.MaxValue

        var context = await RawTdsClient.SendRpcRequestAsync([.. payload]);

        Assert.False(context.HasCompleteParameters);
        Assert.Empty(context.Parameters);
    }

    [Theory]
    // The TYPE_INFO announces a length the value does not have: the type must describe the decoded value, as the
    // serializer and the parameter accessors rely on it
    [InlineData(new byte[] { 0x26, 0x01, 0x08, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 }, TdsColumnType.Int64, 72057594037927937L)]
    [InlineData(new byte[] { 0x26, 0x08, 0x02, 0x34, 0x12 }, TdsColumnType.SmallInt, (short)0x1234)]
    [InlineData(new byte[] { 0x26, 0x01, 0x03, 0x01, 0x02, 0x03 }, TdsColumnType.Variant, null)]
    [InlineData(new byte[] { 0x6D, 0x04, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xF8, 0x3F }, TdsColumnType.Double, 1.5d)]
    [InlineData(new byte[] { 0x6E, 0x04, 0x08, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, TdsColumnType.Money, null)]
    [InlineData(new byte[] { 0x6E, 0x08, 0x04, 0x10, 0x27, 0x00, 0x00 }, TdsColumnType.SmallMoney, null)]
    public async Task RawClient_RpcRequest_ValueLengthDiffersFromTypeInfo_TypeDescribesTheValue(byte[] typeAndValue, TdsColumnType expectedType, object? expectedValue)
    {
        var payload = new List<byte> { 0x01, 0x00 };
        payload.AddRange(Encoding.Unicode.GetBytes("p"));
        payload.AddRange([0x00, 0x00]); // option flags
        payload.Add(0x02); // parameter name length, in characters
        payload.AddRange(Encoding.Unicode.GetBytes("@v"));
        payload.Add(0x00); // status
        payload.AddRange(typeAndValue);

        var context = await RawTdsClient.SendRpcRequestAsync([.. payload]);

        Assert.True(context.HasCompleteParameters);
        var parameter = Assert.Single(context.Parameters);
        Assert.Equal(expectedType, parameter.Type);
        switch (expectedType)
        {
            case TdsColumnType.Variant:
                Assert.Equal(typeAndValue[3..], Assert.IsType<byte[]>(parameter.Value));
                break;
            case TdsColumnType.Money:
                Assert.Equal(429496.7296m, parameter.Value);
                break;
            case TdsColumnType.SmallMoney:
                Assert.Equal(1m, parameter.Value);
                break;
            default:
                Assert.Equal(expectedValue, parameter.Value);
                break;
        }
    }

    private static object? GetParameterValue(TdsQueryContext context, string name, TdsColumnType expectedType)
    {
        var parameter = Assert.Single(context.Parameters, candidate => candidate.Name == name);
        Assert.Equal(expectedType, parameter.Type);
        return parameter.Value;
    }

    [Fact]
    public async Task SqlClient_RpcParameter_VarBinaryMax_Null_IsDecodedAsNull()
    {
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc)
                {
                    queryContextTask.TrySetResult(context);
                }

                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @value";
        _ = command.Parameters.Add(new SqlParameter("@value", SqlDbType.VarBinary, -1) { Value = DBNull.Value });

        _ = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var parameter = Assert.Single(capturedContext.Parameters, candidate => candidate.Name == "@value");
        Assert.Equal(TdsColumnType.Binary, parameter.Type);
        Assert.True(parameter.IsNull);
    }

    [Fact]
    public async Task SqlClient_TextQuery_ParsedWithSqlParser_ReturnsFilteredCustomers()
    {
        const string Query = "SELECT Id, Name FROM customers WHERE Id = 1";
        var parseSucceededTask = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var customers = new[]
        {
            new Customer(1, "Alice"),
            new Customer(2, "Bob"),
            new Customer(3, "Charlie"),
        };

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (!TryParseCustomerQuery(context.CommandText, out var customerId))
                {
                    parseSucceededTask.TrySetResult(false);
                    return ValueTask.FromResult(TdsQueryResult.FromError(new TdsQueryError
                    {
                        Message = "Invalid query",
                    }));
                }

                parseSucceededTask.TrySetResult(true);
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32, isNullable: false));
                resultSet.Columns.Add(new TdsColumn("Name", TdsColumnType.NVarChar, isNullable: false));
                foreach (var customer in customers.Where(customer => customer.Id == customerId))
                {
                    resultSet.Rows.Add([customer.Id, customer.Name]);
                }

                var result = new TdsQueryResult();
                result.ResultSets.Add(resultSet);
                return ValueTask.FromResult(result);
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = Query;
        await using var reader = await command.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal("Alice", reader.GetString(1));
        Assert.False(await reader.ReadAsync());
        Assert.True(await parseSucceededTask.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SqlClient_TextQuery_InvalidQuery_ReturnsServerError()
    {
        const string Query = "SELECT Id, Name FROM customers WHERE Id = ";
        var invalidQueryTask = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (!TryParseCustomerQuery(context.CommandText, out _))
                {
                    invalidQueryTask.TrySetResult(true);
                    return ValueTask.FromResult(TdsQueryResult.FromError(new TdsQueryError
                    {
                        Number = 50001,
                        Message = "Invalid query",
                    }));
                }

                invalidQueryTask.TrySetResult(false);
                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = Query;

        var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteReaderAsync());
        Assert.Equal(50001, exception.Number);
        Assert.Equal("Invalid query", exception.Message);
        Assert.True(await invalidQueryTask.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SqlClient_QueryError_KeepsTheConnectionOpenAndUsable()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.CommandText?.Contains("missing_table", StringComparison.Ordinal) == true)
                {
                    return ValueTask.FromResult(TdsQueryResult.FromError(new TdsQueryError
                    {
                        Number = 208,
                        State = 1,
                        Class = 16,
                        Message = "Invalid object name 'missing_table'.",
                    }));
                }

                var result = new TdsQueryResult();
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Int32));
                resultSet.Rows.Add([42]);
                result.ResultSets.Add(resultSet);
                return ValueTask.FromResult(result);
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        for (var i = 0; i < 2; i++)
        {
            await using (var failingCommand = connection.CreateCommand())
            {
                failingCommand.CommandText = "SELECT * FROM missing_table";
                var exception = await Assert.ThrowsAsync<SqlException>(() => failingCommand.ExecuteReaderAsync());

                // The message is the handler's message only: SqlClient appends "A severe error occurred on the
                // current command" when the server reports the error as severe, and then closes the connection.
                Assert.Equal("Invalid object name 'missing_table'.", exception.Message);
                Assert.Equal(208, exception.Number);
                Assert.Equal(16, exception.Class);
                Assert.Equal(1, exception.State);
                Assert.HasCount(1, exception.Errors);
            }

            Assert.Equal(ConnectionState.Open, connection.State);

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 42";
            Assert.Equal(42, await command.ExecuteScalarAsync());
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The stored procedure name is generated within the test and not user-controlled.")]
    public async Task SqlClient_StoredProcedure_WithoutParameters_UsesRpc()
    {
        var procedureName = "proc_without_params_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc && string.Equals(context.ProcedureName, procedureName, StringComparison.OrdinalIgnoreCase))
                {
                    queryContextTask.TrySetResult(context);
                    return ValueTask.FromResult(new TdsQueryResult());
                }

                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = procedureName;

        _ = await command.ExecuteNonQueryAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(TdsQueryRequestType.Rpc, capturedContext.RequestType);
        Assert.Equal(procedureName, capturedContext.ProcedureName, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(capturedContext.Parameters);
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The stored procedure name is generated within the test and not user-controlled.")]
    public async Task SqlClient_StoredProcedure_UserContext_FromAuthentication_IsAvailableInQueryContext()
    {
        const string UserId = "42";
        var procedureName = "proc_user_context_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var queryUserIdTask = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master", CreateUserContext(UserId))),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc &&
                    string.Equals(context.ProcedureName, procedureName, StringComparison.OrdinalIgnoreCase))
                {
                    queryUserIdTask.TrySetResult(context.UserContext?.FindFirstValue(ClaimTypes.NameIdentifier));
                    return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1));
                }

                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = procedureName;

        var result = await command.ExecuteScalarAsync();
        var capturedUserId = await queryUserIdTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Convert.ToInt32(result, CultureInfo.InvariantCulture));
        Assert.Equal(UserId, capturedUserId);
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The stored procedure name is generated within the test and not user-controlled.")]
    public async Task SqlClient_StoredProcedure_WithParameters_UsesRpc()
    {
        var procedureName = "proc_with_params_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.RequestType == TdsQueryRequestType.Rpc &&
                    string.Equals(context.ProcedureName, procedureName, StringComparison.OrdinalIgnoreCase) &&
                    HasIntParameter(context.Parameters, 7) &&
                    context.Parameters.Any(parameter => string.Equals(parameter.AsString(), "sample", StringComparison.Ordinal)))
                {
                    queryContextTask.TrySetResult(context);
                    return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 7));
                }

                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await WaitForServerReadyAsync(port, TimeSpan.FromSeconds(30));

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = procedureName;
        _ = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 7 });
        _ = command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 50) { Value = "sample" });

        var result = await command.ExecuteScalarAsync();
        var capturedContext = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(7, Convert.ToInt32(result, CultureInfo.InvariantCulture));
        Assert.Equal(TdsQueryRequestType.Rpc, capturedContext.RequestType);
        Assert.Equal(procedureName, capturedContext.ProcedureName, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(capturedContext.Parameters, parameter => IsExpectedIntParameter(parameter, 7));
        Assert.Contains(capturedContext.Parameters, parameter => string.Equals(parameter.AsString(), "sample", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SqlClient_EncryptTrue_WithPfxCertificate_Connects()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();

        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1)));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var value = await ExecuteScalarWithTransientSqlRetryAsync(port, encrypt: "True");

        Assert.Equal(1, value);
    }

    [Fact]
    public async Task SqlClient_EncryptTrue_WithPemCertificate_Connects()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();

        var options = new TdsServerOptions
        {
            TlsPemCertificatePath = tlsCertificateFiles.PemCertificatePath,
            TlsPemPrivateKeyPath = tlsCertificateFiles.PemPrivateKeyPath,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1)));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var value = await ExecuteScalarWithTransientSqlRetryAsync(port, encrypt: "True");

        Assert.Equal(1, value);
    }

    [Fact]
    public async Task SqlClient_EncryptOptional_DowngradesAfterLogin_AndKeepsServingQueries()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();

        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 7)));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        // Encrypt=Optional negotiates ENCRYPT_OFF: the login packet is encrypted and the session then
        // reverts to the raw transport. Several round trips confirm the swap left a usable connection.
        await using var connection = new SqlConnection(CreateConnectionString(port, encrypt: "Optional"));
        await connection.OpenAsync();

        for (var i = 0; i < 3; i++)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            Assert.Equal(7, Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public async Task SqlClient_EncryptOptional_AndEncryptTrue_WorkOnSameEndpoint()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();

        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1)));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var optionalResult = await ExecuteScalarAsync(port, encrypt: "Optional");
        var encryptedResult = await ExecuteScalarWithTransientSqlRetryAsync(port, encrypt: "True");

        Assert.Equal(1, optionalResult);
        Assert.Equal(1, encryptedResult);
    }

    [Fact]
    public async Task SqlClient_EncryptTrue_WhenServerDoesNotSupportEncryption_Throws()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, encrypt: "True"));
        _ = await Assert.ThrowsAnyAsync<SqlException>(() => connection.OpenAsync());
    }

    [Fact]
    public async Task SqlClient_EncryptStrict_Connects()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();

        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 42)));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        // Strict encryption always validates the certificate, so the client pins the self-signed one
        await using var connection = new SqlConnection(CreateStrictConnectionString(port, tlsCertificateFiles.PemCertificatePath));
        await ExecuteWithTransientSqlRetry(async () =>
        {
            await connection.OpenAsync();
            return true;
        });

        for (var i = 0; i < 3; i++)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            Assert.Equal(42, Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public async Task SqlClient_EncryptStrict_AndPreLoginEncryption_WorkOnSameEndpoint()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();

        var options = new TdsServerOptions
        {
            TlsPemCertificatePath = tlsCertificateFiles.PemCertificatePath,
            TlsPemPrivateKeyPath = tlsCertificateFiles.PemPrivateKeyPath,
            RequireEncryption = true,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1)));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var strictResult = await ExecuteWithTransientSqlRetry(async () =>
        {
            await using var connection = new SqlConnection(CreateStrictConnectionString(port, tlsCertificateFiles.PemCertificatePath));
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        });
        var mandatoryResult = await ExecuteScalarWithTransientSqlRetryAsync(port, encrypt: "Mandatory");

        Assert.Equal(1, strictResult);
        Assert.Equal(1, mandatoryResult);
    }

    [Fact]
    public async Task SqlClient_EncryptStrict_WhenServerDoesNotSupportEncryption_Throws()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateStrictConnectionString(port, tlsCertificateFiles.PemCertificatePath));
        _ = await Assert.ThrowsAnyAsync<SqlException>(() => connection.OpenAsync());
    }

    [Fact]
    [SuppressMessage("Security", "CA5398:Avoid hardcoded SslProtocols values", Justification = "The test checks that the server accepts TLS 1.3")]
    public async Task RawClient_EncryptStrict_NegotiatesTds80AlpnOverTls13()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsMacOS(), "SslStream does not support TLS 1.3 on macOS.");
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows() && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348), "TLS 1.3 requires Windows 11 or Windows Server 2022.");

        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        using var serverCertificate = X509Certificate2.CreateFromPem(File.ReadAllText(tlsCertificateFiles.PemCertificatePath));

        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cancellationTokenSource.Token);
        await using var sslStream = new SslStream(client.GetStream());
        await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls13,
            ApplicationProtocols = [new SslApplicationProtocol("tds/8.0")],
            RemoteCertificateValidationCallback = (sender, certificate, chain, errors) => certificate is not null && certificate.GetCertHashString() == serverCertificate.Thumbprint,
        }, cancellationTokenSource.Token);

        Assert.Equal(SslProtocols.Tls13, sslStream.SslProtocol);
        Assert.Equal("tds/8.0", sslStream.NegotiatedApplicationProtocol.ToString());

        // The PRELOGIN exchange happens inside the TLS session, and the server does not offer a second TLS upgrade
        await sslStream.WriteAsync(RawTdsClient.CreateTdsMessage(0x12, [0x01, 0x00, 0x06, 0x00, 0x01, 0xFF, 0x00]), cancellationTokenSource.Token);
        var (preLoginType, preLoginPayload) = await RawTdsClient.ReadTdsMessageAsync(sslStream, cancellationTokenSource.Token);
        Assert.Equal(0x04, preLoginType); // tabular result
        Assert.Equal(0x02, preLoginPayload[6]); // ENCRYPT_NOT_SUP

        await sslStream.WriteAsync(RawTdsClient.CreateTdsMessage(0x10, new byte[94]), cancellationTokenSource.Token);
        var (loginType, loginPayload) = await RawTdsClient.ReadTdsMessageAsync(sslStream, cancellationTokenSource.Token);
        Assert.Equal(0x04, loginType);
        Assert.Contains((byte)0xAD, loginPayload); // LOGINACK
    }

    [Fact]
    public async Task SqlClient_QueryResult_CoversAllColumnTypes()
    {
        const string Marker = "AllDataTypesMarker";
        var queryContextTask = new TaskCompletionSource<TdsQueryContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (resultSet, expectedValues) = CreateResultSetWithAllDataTypes();

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                if (context.CommandText?.Contains(Marker, StringComparison.Ordinal) == true)
                {
                    queryContextTask.TrySetResult(context);
                    var result = new TdsQueryResult();
                    result.ResultSets.Add(resultSet);
                    return ValueTask.FromResult(result);
                }

                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT 1 /* {Marker} */";

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());

        for (var i = 0; i < expectedValues.Count; i++)
        {
            Assert.Equal(resultSet.Columns[i].Name, reader.GetName(i));
            var actualValue = reader.GetValue(i);
            var expectedValue = expectedValues[i];
            if (expectedValue is byte[] expectedBytes)
            {
                Assert.Equal(expectedBytes, Assert.IsType<byte[]>(actualValue));
            }
            else
            {
                Assert.Equal(expectedValue, actualValue);
            }
        }

        Assert.False(await reader.ReadAsync());
        _ = await queryContextTask.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static (TdsResultSet ResultSet, List<object> ExpectedValues) CreateResultSetWithAllDataTypes()
    {
        var resultSet = new TdsResultSet();
        var row = new List<object>();
        var expectedValues = new List<object>();

        foreach (var columnType in Enum.GetValues<TdsColumnType>())
        {
            var value = GetValue(columnType);
            resultSet.Columns.Add(new TdsColumn(columnType.ToString(), columnType, isNullable: false));
            row.Add(value);
            expectedValues.Add(GetExpectedSqlClientValue(columnType, value));
        }

        resultSet.Rows.Add(row);
        return (resultSet, expectedValues);
    }

    private static object GetValue(TdsColumnType columnType)
    {
        return columnType switch
        {
            TdsColumnType.TinyInt => (byte)1,
            TdsColumnType.SmallInt => (short)2,
            TdsColumnType.Int32 => 3,
            TdsColumnType.Int64 => 4L,
            TdsColumnType.Boolean => true,
            TdsColumnType.Real => 1.25f,
            TdsColumnType.Double => 2.5d,
            TdsColumnType.Decimal => 123.45m,
            TdsColumnType.Money => 987.65m,
            TdsColumnType.SmallMoney => 54.32m,
            TdsColumnType.NVarChar => "nvarchar",
            TdsColumnType.Binary => new byte[] { 0x10, 0x20, 0x30 },
            TdsColumnType.Guid => Guid.Parse("9f89d58d-f350-4ad6-af79-b2cbf2f65fd2", CultureInfo.InvariantCulture),
            TdsColumnType.Date => new DateOnly(2024, 05, 01),
            TdsColumnType.Time => new TimeSpan(1, 2, 3),
            TdsColumnType.DateTime => new DateTime(2024, 05, 01, 12, 34, 56, DateTimeKind.Utc),
            TdsColumnType.DateTime2 => new DateTime(2024, 05, 01, 12, 34, 56, DateTimeKind.Utc),
            TdsColumnType.DateTimeOffset => new DateTimeOffset(2024, 05, 01, 12, 34, 56, TimeSpan.FromHours(2)),
            TdsColumnType.Xml => "<root>xml</root>",
            TdsColumnType.Json => "{\"value\":42}",
            TdsColumnType.Variant => "variant",
            TdsColumnType.UserDefined => "userdefined",
            TdsColumnType.Table => "table",
            TdsColumnType.Char => "char",
            TdsColumnType.VarChar => "varchar",
            TdsColumnType.NChar => "nchar",
            TdsColumnType.Text => "text",
            TdsColumnType.NText => "ntext",
            _ => throw new InvalidOperationException($"Unknown column type {columnType}"),
        };
    }

    private static object GetExpectedSqlClientValue(TdsColumnType columnType, object value)
    {
        return columnType switch
        {
            TdsColumnType.TinyInt => (byte)1,
            TdsColumnType.SmallInt => (short)2,
            TdsColumnType.Int32 => 3,
            TdsColumnType.Int64 => 4L,
            TdsColumnType.Boolean => true,
            TdsColumnType.Real => 1.25f,
            TdsColumnType.Double => 2.5d,
            TdsColumnType.Binary => (byte[])value,
            TdsColumnType.Decimal => 123.45m,
            TdsColumnType.Money => 987.65m,
            TdsColumnType.SmallMoney => 54.32m,
            TdsColumnType.Date => new DateTime(2024, 05, 01, 0, 0, 0, DateTimeKind.Unspecified),
            TdsColumnType.Time => new TimeSpan(1, 2, 3),
            TdsColumnType.DateTime => new DateTime(2024, 05, 01, 12, 34, 56, DateTimeKind.Unspecified),
            TdsColumnType.DateTime2 => new DateTime(2024, 05, 01, 12, 34, 56, DateTimeKind.Unspecified),
            TdsColumnType.DateTimeOffset => new DateTimeOffset(2024, 05, 01, 12, 34, 56, TimeSpan.FromHours(2)),
            TdsColumnType.Guid => (Guid)value,
            TdsColumnType.Xml => "<root>xml</root>",
            TdsColumnType.Json => "{\"value\":42}",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    private static bool HasIntParameter(IReadOnlyList<TdsQueryParameter> parameters, int expectedValue)
    {
        return parameters.Any(parameter => IsExpectedIntParameter(parameter, expectedValue));
    }

    private static bool IsExpectedIntParameter(TdsQueryParameter parameter, int expectedValue)
    {
        return parameter.Value switch
        {
            byte typedValue => typedValue == expectedValue,
            short typedValue => typedValue == expectedValue,
            int typedValue => typedValue == expectedValue,
            long typedValue => typedValue == expectedValue,
            _ => false,
        };
    }

    private static bool TryParseCustomerQuery(string? query, out int customerId)
    {
        customerId = default;
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        var parseResult = SqlParser.Parse(query, new SqlParserParseOptions(), out _);
        if (HasSqlParserErrors(parseResult))
        {
            return false;
        }

        if (parseResult.Script.Batches.Count != 1)
        {
            return false;
        }

        if (parseResult.Script.Batches[0].Statements.Count != 1 ||
            parseResult.Script.Batches[0].Statements[0] is not SqlSelectStatement selectStatement ||
            selectStatement.SelectSpecification.QueryExpression is not SqlQuerySpecification querySpecification)
        {
            return false;
        }

        if (querySpecification.SelectClause.SelectExpressions.Count != 2)
        {
            return false;
        }

        if (querySpecification.SelectClause.SelectExpressions[0] is not SqlSelectScalarExpression { Expression: SqlColumnRefExpression firstSelectColumn })
        {
            return false;
        }

        if (querySpecification.SelectClause.SelectExpressions[1] is not SqlSelectScalarExpression { Expression: SqlColumnRefExpression secondSelectColumn })
        {
            return false;
        }

        if (!string.Equals(firstSelectColumn.ColumnName.Value, "Id", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(secondSelectColumn.ColumnName.Value, "Name", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (querySpecification.FromClause is null ||
            querySpecification.FromClause.TableExpressions.Count != 1 ||
            querySpecification.FromClause.TableExpressions[0] is not SqlTableRefExpression tableExpression ||
            !string.Equals(tableExpression.ObjectIdentifier.ObjectName.Value, "customers", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (querySpecification.WhereClause?.Expression is not SqlComparisonBooleanExpression
            {
                ComparisonOperator: SqlComparisonBooleanExpressionType.Equals,
                Left: SqlColumnRefExpression predicateColumn,
                Right: SqlLiteralExpression predicateValue,
            } ||
            !string.Equals(predicateColumn.ColumnName.Value, "Id", StringComparison.OrdinalIgnoreCase) ||
            predicateValue.Type != LiteralValueType.Integer)
        {
            return false;
        }

        return int.TryParse(predicateValue.Value, NumberStyles.None, CultureInfo.InvariantCulture, out customerId);
    }

    private static bool HasSqlParserErrors(SqlParserParseResult parseResult)
    {
        return parseResult.Errors.Any() || parseResult.ParseErrors.Any();
    }

    private static TdsQueryResult CreateScalarResultSet(TdsColumnType columnType, object value)
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Value", columnType, isNullable: false));
        resultSet.Rows.Add([value]);

        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);
        return result;
    }

    private static ClaimsPrincipal CreateUserContext(string userId)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Name, "test-user"),
        ],
        authenticationType: "Test");

        return new ClaimsPrincipal(identity);
    }

    private static async Task<int> ExecuteScalarAsync(int port, string encrypt, int connectTimeout = 5)
    {
        await using var connection = new SqlConnection(CreateConnectionString(port, encrypt: encrypt, connectTimeout: connectTimeout));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        var value = await command.ExecuteScalarAsync();
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static Task<int> ExecuteScalarWithTransientSqlRetryAsync(int port, string encrypt, int connectTimeout = 15)
    {
        return ExecuteWithTransientSqlRetry(() => ExecuteScalarAsync(port, encrypt: encrypt, connectTimeout: connectTimeout));
    }

    private static async Task<T> ExecuteWithTransientSqlRetry<T>(Func<Task<T>> action)
    {
        const int MaxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (SqlException ex) when (attempt < MaxAttempts && IsTransientSqlOpenFailure(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }

    private static bool IsTransientSqlOpenFailure(SqlException exception)
    {
        if (exception.Number != -2)
        {
            return false;
        }

        var hasTimeout = exception.Message.Contains("Connection Timeout Expired", StringComparison.OrdinalIgnoreCase);
        var hasPreLogin = exception.Message.Contains("pre-login", StringComparison.OrdinalIgnoreCase);
        var hasPostLogin = exception.Message.Contains("post-login", StringComparison.OrdinalIgnoreCase);
        return hasTimeout && (hasPreLogin || hasPostLogin);
    }

    private static async Task WaitForServerReadyAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastException = null;

        while (DateTime.UtcNow < deadline)
        {
            using var client = new TcpClient();

            try
            {
                using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await client.ConnectAsync(IPAddress.Loopback, port, cancellationTokenSource.Token);
                return;
            }
            catch (OperationCanceledException ex)
            {
                lastException = ex;
            }
            catch (SocketException ex)
            {
                lastException = ex;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200));
        }

        throw new TimeoutException($"The test server on {IPAddress.Loopback}:{port} was not ready within {timeout}.", lastException);
    }

    [Fact]
    public async Task TdsServer_StartAsync_WhenAListenerCannotBind_RollsBackTheOthers()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        var occupiedPort = ((IPEndPoint)occupied.LocalEndpoint).Port;

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.AddTcpListener(occupiedPort, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        _ = await Assert.ThrowsAsync<SocketException>(() => server.StartAsync());

        // The listener that did bind is released, so the server is not half-started.
        Assert.Empty(server.Ports);

        occupied.Stop();
        await server.StartAsync();
        Assert.Equal(2, server.Ports.Count);
    }

    [Fact]
    public async Task TdsServer_Logger_ReceivesQueryHandlerFailures()
    {
        var logger = new CollectingLogger();

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => throw new InvalidOperationException("boom"),
            logger);

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        _ = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteScalarAsync());

        Assert.Contains(logger.Entries, entry => entry.Contains("Unhandled exception in query handler", StringComparison.Ordinal));
    }

    private sealed class CollectingLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public IReadOnlyCollection<string> Entries => _entries;

        public ConcurrentQueue<Exception> Exceptions { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _entries.Enqueue(formatter(state, exception));
            if (exception is not null)
            {
                Exceptions.Enqueue(exception);
            }
        }
    }

    [Fact]
    public async Task TdsServer_WithoutTlsCertificate_LogsAWarning()
    {
        var logger = new CollectingLogger();

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()),
            logger);

        await server.StartAsync();

        Assert.Contains(logger.Entries, entry => entry.Contains("No TLS certificate is configured", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TdsServer_WithTlsCertificate_DoesNotLogAWarning()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var logger = new CollectingLogger();

        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()),
            logger);

        await server.StartAsync();

        Assert.DoesNotContain(logger.Entries, entry => entry.Contains("No TLS certificate is configured", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TdsServer_Dispose_IsIdempotent()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        server.Dispose();

        Assert.Null(Record.Exception(server.Dispose));
    }

    [Fact]
    public async Task TdsServer_StartAsync_AfterDispose_Throws()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        server.Dispose();

        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => server.StartAsync());
    }

    [Fact]
    public void TdsServer_Dispose_WithoutStart_DoesNotThrow()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        Assert.Null(Record.Exception(server.Dispose));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(511)]
    [InlineData(65536)]
    [InlineData(100000)]
    public void TdsServerOptions_PacketSize_OutsideTheSupportedRange_Throws(int packetSize)
    {
        var options = new TdsServerOptions();

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => options.PacketSize = packetSize);
    }

    [Theory]
    [InlineData(512)]
    [InlineData(4096)]
    [InlineData(65535)]
    public void TdsServerOptions_PacketSize_InsideTheSupportedRange_IsAccepted(int packetSize)
    {
        var options = new TdsServerOptions
        {
            PacketSize = packetSize,
        };

        Assert.Equal(packetSize, options.PacketSize);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(511)]
    [InlineData(65534)]
    public void TdsServerOptions_MaxMessageSize_SmallerThanAPacket_Throws(int maxMessageSize)
    {
        var options = new TdsServerOptions();

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxMessageSize = maxMessageSize);
    }

    [Theory]
    [InlineData(65535)]
    [InlineData(1024 * 1024)]
    [InlineData(int.MaxValue)]
    public void TdsServerOptions_MaxMessageSize_AtLeastAPacket_IsAccepted(int maxMessageSize)
    {
        var options = new TdsServerOptions
        {
            MaxMessageSize = maxMessageSize,
        };

        Assert.Equal(maxMessageSize, options.MaxMessageSize);
    }

    [Fact]
    public void TdsServerOptions_MaxMessageSize_DefaultsToDefaultMaxMessageSize()
    {
        var options = new TdsServerOptions();

        Assert.Equal(TdsServerOptions.DefaultMaxMessageSize, options.MaxMessageSize);
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x01 })] // the value is the ENCRYPTION token itself
    [InlineData(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x01, 0xFF, 0x02 })]
    [InlineData(new byte[] { 0x01, 0x00, 0x06, 0x00, 0x01, 0x00, 0x00, 0x0B, 0x00, 0x00, 0xFF, 0x02 })] // the value is in the VERSION entry
    [InlineData(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x01, 0x01, 0x00, 0x0B, 0x00, 0x01, 0xFF, 0x02 })] // VERSION overlaps the table
    public async Task TdsServer_PreLogin_WithOptionDataInsideTheOptionTable_IsRejected(byte[] preLoginPayload)
    {
        // Answering would write the encryption mode into the option table, and send a malformed PRELOGIN response
        var (packetType, payload) = await RawTdsClient.SendPreLoginAsync(preLoginPayload);

        Assert.Equal(0x04, packetType); // tabular result
        Assert.True(payload.AsSpan().IndexOf(Encoding.Unicode.GetBytes("Invalid pre-login packet")) >= 0, "The response should be the pre-login error");
    }

    [Fact]
    public async Task TdsServer_MessageLargerThanMaxMessageSize_IsRejectedBeforeAuthentication()
    {
        var options = new TdsServerOptions
        {
            MaxMessageSize = TdsServerOptions.MaximumPacketSize,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();

        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Ports[0], cancellationTokenSource.Token);
        using var stream = client.GetStream();

        // PRELOGIN packets that never set the end-of-message bit. The server has to buffer the whole message
        // before it can parse anything, so without a limit this grows a single buffer without bound, and it
        // does so on the first read of the connection: no credentials are involved.
        var header = new byte[8];
        header[0] = 0x12; // PRELOGIN
        header[1] = 0x00; // not the end of the message
        header[2] = 0xFF;
        header[3] = 0xFF;
        var body = new byte[TdsServerOptions.MaximumPacketSize - 8];

        var connectionClosed = false;
        try
        {
            for (var i = 0; i < 256 && !connectionClosed; i++)
            {
                await stream.WriteAsync(header, cancellationTokenSource.Token);
                await stream.WriteAsync(body, cancellationTokenSource.Token);
                await stream.FlushAsync(cancellationTokenSource.Token);
            }

            var buffer = new byte[1];
            connectionClosed = await stream.ReadAsync(buffer, cancellationTokenSource.Token) == 0;
        }
        catch (IOException)
        {
            connectionClosed = true;
        }

        Assert.True(connectionClosed, "The server should close the connection instead of buffering a message larger than MaxMessageSize.");
    }

    [Fact]
    public async Task SqlClient_QueryError_WithAVeryLongMessage_IsTruncatedInsteadOfOverflowingTheToken()
    {
        var result = TdsQueryResult.FromError(new TdsQueryError
        {
            Number = 50004,
            State = 1,
            Class = 16,
            Message = new string('e', 100_000),
        });

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(result));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";

        var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteScalarAsync());

        Assert.Equal(50004, exception.Number);

        // The message fits in the token's 16-bit length field rather than wrapping it.
        Assert.Equal(new string('e', 32_000), exception.Message);
    }

    [Fact]
    public async Task SqlClient_Cancel_CancelsTheRunningQueryHandlerAndKeepsTheConnectionUsable()
    {
        const string BlockingMarker = "CancellationBlockingMarker";
        var handlerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            async (context, cancellationToken) =>
            {
                if (context.CommandText?.Contains(BlockingMarker, StringComparison.Ordinal) == true)
                {
                    await using var registration = cancellationToken.Register(() => handlerCancelled.TrySetResult());
                    handlerStarted.TrySetResult();
                    await releaseHandler.Task.ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var result = new TdsQueryResult();
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Int32));
                resultSet.Rows.Add([42]);
                result.ResultSets.Add(resultSet);
                return result;
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var blockedCommand = connection.CreateCommand();
        blockedCommand.CommandText = $"SELECT 1 /* {BlockingMarker} */";
        var blockedExecution = blockedCommand.ExecuteScalarAsync();

        await handlerStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        blockedCommand.Cancel();

        // The ATTENTION packet must reach the handler even though its query is still running, and the client
        // must complete without waiting for that handler to return.
        await handlerCancelled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _ = await Assert.ThrowsAsync<SqlException>(() => blockedExecution);

        // The connection is back in a usable state right away: the abandoned handler is still blocked here.
        Assert.False(releaseHandler.Task.IsCompleted);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 42";
            Assert.Equal(42, await command.ExecuteScalarAsync());
        }

        releaseHandler.SetResult();
    }

    [Fact]
    public async Task Server_Dispose_CancelsTheTokenOfAnInFlightQuery()
    {
        var handlerTokenTask = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            async (context, cancellationToken) =>
            {
                handlerTokenTask.TrySetResult(cancellationToken);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new TdsQueryResult();
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        var queryTask = command.ExecuteScalarAsync();

        var handlerToken = await handlerTokenTask.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(handlerToken.IsCancellationRequested);

        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = handlerToken.Register(canceled.SetResult);

        server.Dispose();

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _ = await Assert.ThrowsAnyAsync<Exception>(() => queryTask);
    }

    [Fact]
    public async Task Documentation_GettingStarted()
    {
        #region TdsServer_GettingStarted
        var options = new TdsServerOptions();
        options.AddTcpListener(port: 0, bindAddress: IPAddress.Loopback); // 0: the system picks a free port

        using var server = new TdsServer(
            options,
            authenticationHandler: (context, cancellationToken) =>
            {
                var result = context.UserName == "app" && context.Password == "Password123!"
                    ? TdsAuthenticationResult.Success()
                    : TdsAuthenticationResult.Fail("Login failed.");
                return ValueTask.FromResult(result);
            },
            queryHandler: (context, cancellationToken) =>
            {
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Message", TdsColumnType.NVarChar));
                resultSet.Rows.Add([$"You sent: {context.CommandText}"]);

                var result = new TdsQueryResult();
                result.ResultSets.Add(resultSet);
                return ValueTask.FromResult(result);
            });
        await server.StartAsync();

        var port = server.Ports[0];
        await using var connection = new SqlConnection($"Server=127.0.0.1,{port};User ID=app;Password=Password123!;Encrypt=Optional");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        var message = await command.ExecuteScalarAsync();
        Assert.Equal("You sent: SELECT 1", message);
        #endregion
    }

    [Fact]
    public async Task Documentation_Authentication()
    {
        #region TdsServer_Authentication
        TdsAuthenticationDelegate authenticate = (context, cancellationToken) =>
        {
            if (context.UserName != "app" || context.Password != "Password123!")
            {
                return ValueTask.FromResult(TdsAuthenticationResult.Fail($"Login failed for user '{context.UserName}'."));
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "app"), new Claim(ClaimTypes.Role, "reader")], authenticationType: "password");
            return ValueTask.FromResult(TdsAuthenticationResult.Success(database: "Sales", userContext: new ClaimsPrincipal(identity)));
        };

        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            var user = context.UserContext; // the ClaimsPrincipal returned by the authentication handler

            var resultSet = new TdsResultSet();
            resultSet.Columns.Add(new TdsColumn("UserName", TdsColumnType.NVarChar));
            resultSet.Columns.Add(new TdsColumn("IsReader", TdsColumnType.Boolean));
            resultSet.Rows.Add([user?.Identity?.Name, user?.IsInRole("reader") ?? false]);

            var result = new TdsQueryResult();
            result.ResultSets.Add(resultSet);
            return ValueTask.FromResult(result);
        };
        #endregion

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, authenticate, query);
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using (var connection = new SqlConnection(CreateConnectionString(port, "app", "Password123!", connectTimeout: 30)))
        {
            await connection.OpenAsync();
            Assert.Equal("Sales", connection.Database);

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("app", reader.GetString(0));
            Assert.True(reader.GetBoolean(1));
        }

        await using (var connection = new SqlConnection(CreateConnectionString(port, "app", "wrong", connectTimeout: 30)))
        {
            var exception = await Assert.ThrowsAsync<SqlException>(() => connection.OpenAsync());
            Assert.Equal(18456, exception.Number);
            Assert.Contains("Login failed for user 'app'.", exception.Message);
        }
    }

    [Fact]
    public async Task Documentation_ConnectionString()
    {
        #region TdsServer_ConnectionString
        var login = new TaskCompletionSource<TdsAuthenticationContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new TdsServerOptions();
        options.AddTcpListener(port: 0, bindAddress: IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            authenticationHandler: (context, cancellationToken) =>
            {
                login.TrySetResult(context);
                return ValueTask.FromResult(TdsAuthenticationResult.Success());
            },
            queryHandler: (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();

        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = $"127.0.0.1,{server.Ports[0]}", // host,port
            UserID = "app",
            Password = "Password123!",
            InitialCatalog = "Sales",
            ApplicationName = "Reporting",
            Encrypt = SqlConnectionEncryptOption.Optional,
        }.ConnectionString;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        var context = await login.Task;
        Assert.Equal("app", context.UserName);
        Assert.Equal("Password123!", context.Password);
        Assert.Equal("Sales", context.Database);
        Assert.Equal("Reporting", context.ApplicationName);
        #endregion
    }

    [Fact]
    public async Task Documentation_ResultSets()
    {
        #region TdsServer_ResultSets
        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            var products = new TdsResultSet();
            products.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32, isNullable: false));
            products.Columns.Add(new TdsColumn("Name", TdsColumnType.NVarChar));
            products.Columns.Add(new TdsColumn("Price", TdsColumnType.Decimal));
            products.Columns.Add(new TdsColumn("ReleaseDate", TdsColumnType.Date));
            products.Rows.Add([1, "Keyboard", 49.90m, new DateOnly(2024, 3, 1)]);
            products.Rows.Add([2, "Mouse", 19.50m, null]); // null is sent as SQL NULL

            var count = new TdsResultSet();
            count.Columns.Add(new TdsColumn("Count", TdsColumnType.Int32));
            count.Rows.Add([2]);

            var result = new TdsQueryResult();
            result.InfoMessages.Add("2 products found");
            result.ResultSets.Add(products);
            result.ResultSets.Add(count);
            return ValueTask.FromResult(result);
        };
        #endregion

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), query);
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30));

        #region TdsServer_ReadResultSets
        var messages = new List<string>();
        connection.InfoMessage += (sender, e) => messages.Add(e.Message);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM products";
        await using var reader = await command.ExecuteReaderAsync();

        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(reader.GetOrdinal("Name")));
        }

        Assert.True(await reader.NextResultAsync()); // move to the second result set
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt32(0));

        Assert.Equal(["Keyboard", "Mouse"], names);
        Assert.Equal(["2 products found"], messages);
        #endregion
    }

    [Fact]
    public async Task Documentation_ColumnValues()
    {
        var result = new TdsQueryResult();
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32, isNullable: false));
        resultSet.Columns.Add(new TdsColumn("Name", TdsColumnType.NVarChar));
        resultSet.Columns.Add(new TdsColumn("Price", TdsColumnType.Decimal));
        resultSet.Columns.Add(new TdsColumn("ReleaseDate", TdsColumnType.Date));
        resultSet.Rows.Add([2, "Mouse", 19.50m, null]);
        result.ResultSets.Add(resultSet);

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), (context, cancellationToken) => ValueTask.FromResult(result));
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.Equal(19.50m, reader.GetDecimal(2));
        Assert.True(reader.IsDBNull(3));
        Assert.Equal("date", reader.GetDataTypeName(3));
    }

    [Fact]
    public async Task Documentation_Errors()
    {
        #region TdsServer_Errors
        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            if (context.CommandText?.Contains("orders", StringComparison.OrdinalIgnoreCase) == true)
            {
                return ValueTask.FromResult(TdsQueryResult.FromError(new TdsQueryError
                {
                    Number = 208,
                    Class = 16,
                    Message = "Invalid object name 'orders'.",
                }));
            }

            return ValueTask.FromResult(new TdsQueryResult());
        };
        #endregion

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), query);
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM orders";
        var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteScalarAsync());
        Assert.Equal(208, exception.Number);
        Assert.Equal(16, exception.Class);
        Assert.StartsWith("Invalid object name 'orders'.", exception.Message);
    }

    [Fact]
    public async Task Documentation_ParameterizedQuery()
    {
        #region TdsServer_ParameterizedQuery
        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            if (!context.HasCompleteParameters)
            {
                return ValueTask.FromResult(TdsQueryResult.FromError(new TdsQueryError { Message = "A parameter has an unsupported type." }));
            }

            // A command with parameters is sent as a call to sp_executesql: the first parameter is the SQL text,
            // the second one declares the parameters, and the values follow
            if (context.RequestType == TdsQueryRequestType.Rpc && string.Equals(context.ProcedureName, "sp_executesql", StringComparison.OrdinalIgnoreCase))
            {
                var sql = context.Parameters[0].AsString();
                var id = context.Parameters.FirstOrDefault(parameter => parameter.Name == "@id")?.AsInt32();

                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Sql", TdsColumnType.NVarChar));
                resultSet.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32));
                resultSet.Rows.Add([sql, id]);

                var result = new TdsQueryResult();
                result.ResultSets.Add(resultSet);
                return ValueTask.FromResult(result);
            }

            return ValueTask.FromResult(new TdsQueryResult());
        };
        #endregion

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), query);
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name FROM customers WHERE Id = @id";
        _ = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 42 });
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("SELECT Name FROM customers WHERE Id = @id", reader.GetString(0));
        Assert.Equal(42, reader.GetInt32(1));
    }

    [Fact]
    public async Task Documentation_StoredProcedureCall()
    {
        #region TdsServer_StoredProcedureCall
        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            if (context.RequestType == TdsQueryRequestType.Rpc && string.Equals(context.ProcedureName, "GetCustomerName", StringComparison.OrdinalIgnoreCase))
            {
                var id = context.Parameters.FirstOrDefault(parameter => parameter.Name == "@id")?.AsInt32();

                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Name", TdsColumnType.NVarChar));
                resultSet.Rows.Add([id == 1 ? "Alice" : null]);

                var result = new TdsQueryResult();
                result.ResultSets.Add(resultSet);
                return ValueTask.FromResult(result);
            }

            return ValueTask.FromResult(TdsQueryResult.FromError(new TdsQueryError
            {
                Number = 2812,
                Message = $"Could not find stored procedure '{context.ProcedureName}'.",
            }));
        };
        #endregion

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), query);
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30));
        await connection.OpenAsync();

        #region TdsServer_CallStoredProcedure
        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "GetCustomerName";
        command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 1 });

        var name = await command.ExecuteScalarAsync();
        Assert.Equal("Alice", name);
        #endregion
    }

    [Fact]
    public async Task Documentation_RecordsAffected()
    {
        #region TdsServer_RecordsAffected
        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            if (context.CommandText?.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) == true)
            {
                return ValueTask.FromResult(new TdsQueryResult { RecordsAffected = 3 });
            }

            return ValueTask.FromResult(new TdsQueryResult());
        };
        #endregion

        await using var connection = await OpenConnectionAsync(query);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE customers SET Name = 'Bob'";
        Assert.Equal(3, await command.ExecuteNonQueryAsync());

        command.CommandText = "DELETE FROM nothing";
        Assert.Equal(-1, await command.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task Documentation_OutputParameters()
    {
        #region TdsServer_OutputParameters
        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            if (context.RequestType == TdsQueryRequestType.Rpc && string.Equals(context.ProcedureName, "CreateCustomer", StringComparison.OrdinalIgnoreCase))
            {
                var result = new TdsQueryResult
                {
                    RecordsAffected = 1,
                    ReturnValue = 0,
                };

                result.OutputParameters.Add(new TdsOutputParameter("@id", TdsColumnType.Int32, 42));
                return ValueTask.FromResult(result);
            }

            return ValueTask.FromResult(new TdsQueryResult());
        };
        #endregion

        await using var connection = await OpenConnectionAsync(query);

        #region TdsServer_ReadOutputParameters
        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "CreateCustomer";
        command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 100) { Value = "Alice" });
        var id = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Direction = ParameterDirection.Output });
        var returnValue = command.Parameters.Add(new SqlParameter("@return", SqlDbType.Int) { Direction = ParameterDirection.ReturnValue });

        var recordsAffected = await command.ExecuteNonQueryAsync();
        Assert.Equal(1, recordsAffected);
        Assert.Equal(42, id.Value);
        Assert.Equal(0, returnValue.Value);
        #endregion
    }

    [Fact]
    public async Task SqlClient_ResultSet_RowsAreNotCountedAsRecordsAffected()
    {
        var statementCounts = new List<int>();
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            var resultSet = new TdsResultSet();
            resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Int32));
            resultSet.Rows.Add([1]);
            resultSet.Rows.Add([2]);

            var result = new TdsQueryResult();
            result.ResultSets.Add(resultSet);
            return ValueTask.FromResult(result);
        });

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM numbers";
        command.StatementCompleted += (sender, e) => statementCounts.Add(e.RecordCount);

        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            Assert.True(await reader.ReadAsync());
            Assert.False(await reader.ReadAsync());
            Assert.False(await reader.NextResultAsync());
            Assert.Equal(-1, reader.RecordsAffected);
        }

        Assert.Equal(-1, await command.ExecuteNonQueryAsync());
        Assert.Equal([2, 2], statementCounts);
    }

    [Fact]
    public async Task SqlClient_ResultSetsFollowedByRecordsAffected_ReturnsBoth()
    {
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            var result = new TdsQueryResult { RecordsAffected = 5 };
            for (var i = 0; i < 2; i++)
            {
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Int32));
                resultSet.Rows.Add([i]);
                result.ResultSets.Add(resultSet);
            }

            return ValueTask.FromResult(result);
        });

        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE numbers SET Value = 0 OUTPUT inserted.Value";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(0, reader.GetInt32(0));
        Assert.True(await reader.NextResultAsync());
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.False(await reader.NextResultAsync());
        await reader.CloseAsync();
        Assert.Equal(5, reader.RecordsAffected);
    }

    [Fact]
    public async Task SqlClient_StoredProcedure_ResultSetAndOutputParameters()
    {
        TdsQueryContext? capturedContext = null;
        var largeText = new string('x', 20_000);
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            capturedContext = context;
            var resultSet = new TdsResultSet();
            resultSet.Columns.Add(new TdsColumn("Name", TdsColumnType.NVarChar));
            resultSet.Rows.Add(["Alice"]);

            var result = new TdsQueryResult { ReturnValue = 7 };
            result.ResultSets.Add(resultSet);
            result.OutputParameters.Add(new TdsOutputParameter("count", TdsColumnType.Int64, 12L));
            result.OutputParameters.Add(new TdsOutputParameter("@total", TdsColumnType.Decimal, 12.345m));
            result.OutputParameters.Add(new TdsOutputParameter("@text", TdsColumnType.NVarChar, largeText));
            result.OutputParameters.Add(new TdsOutputParameter("@missing", TdsColumnType.Guid, DBNull.Value));
            result.OutputParameters.Add(new TdsOutputParameter("@unknown", TdsColumnType.Int32, 1));
            return ValueTask.FromResult(result);
        });

        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "GetCustomers";
        var input = command.Parameters.Add(new SqlParameter("@filter", SqlDbType.NVarChar, 50) { Value = "A%" });
        var count = command.Parameters.Add(new SqlParameter("@count", SqlDbType.BigInt) { Direction = ParameterDirection.InputOutput, Value = 1L });
        var total = command.Parameters.Add(new SqlParameter("@total", SqlDbType.Decimal) { Direction = ParameterDirection.Output, Precision = 38, Scale = 3 });
        var text = command.Parameters.Add(new SqlParameter("@text", SqlDbType.NVarChar, -1) { Direction = ParameterDirection.Output });
        var missing = command.Parameters.Add(new SqlParameter("@missing", SqlDbType.UniqueIdentifier) { Direction = ParameterDirection.Output });
        var returnValue = command.Parameters.Add(new SqlParameter("@return", SqlDbType.Int) { Direction = ParameterDirection.ReturnValue });

        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            Assert.Equal("Alice", reader.GetString(0));
            Assert.False(await reader.ReadAsync());
        }

        Assert.Equal(12L, count.Value);
        Assert.Equal(12.345m, total.Value);
        Assert.Equal(largeText, text.Value);
        Assert.Equal(DBNull.Value, missing.Value);
        Assert.Equal(7, returnValue.Value);
        Assert.Equal("A%", input.Value);

        Assert.NotNull(capturedContext);
        Assert.False(capturedContext.Parameters.Single(parameter => parameter.Name == "@filter").IsOutput);
        Assert.True(capturedContext.Parameters.Single(parameter => parameter.Name == "@count").IsOutput);
        Assert.True(capturedContext.Parameters.Single(parameter => parameter.Name == "@total").IsOutput);
    }

    [Fact]
    public async Task SqlClient_ParameterizedQuery_OutputParameter()
    {
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            var result = new TdsQueryResult { RecordsAffected = 1 };
            if (context.Parameters.FirstOrDefault(parameter => parameter.Name == "@id") is { IsOutput: true })
            {
                result.OutputParameters.Add(new TdsOutputParameter("@id", TdsColumnType.Int32, 5));
            }

            return ValueTask.FromResult(result);
        });

        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO customers (Name) VALUES (@name); SET @id = SCOPE_IDENTITY()";
        command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 100) { Value = "Alice" });
        var id = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Direction = ParameterDirection.Output });

        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        Assert.Equal(5, id.Value);
    }

    [Fact]
    public async Task SqlClient_Transaction_WithoutHandler_CommitsAndRollsBack()
    {
        var transactionIds = new List<long?>();
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            transactionIds.Add(context.TransactionId);
            return ValueTask.FromResult(new TdsQueryResult { RecordsAffected = 1 });
        });

        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync())
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE customers SET Name = 'Bob'";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            await transaction.CommitAsync();
        }

        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE customers SET Name = 'Bob'";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            await transaction.RollbackAsync();
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE customers SET Name = 'Bob'";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.HasCount(3, transactionIds);
        Assert.NotNull(transactionIds[0]);
        Assert.NotNull(transactionIds[1]);
        Assert.NotEqual(transactionIds[0], transactionIds[1]);
        Assert.Null(transactionIds[2]);
    }

    [Fact]
    public async Task SqlClient_Mars_SessionsShareTheTransactionOfTheConnection()
    {
        var transactionIds = new ConcurrentQueue<long?>();
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            (context, cancellationToken) =>
            {
                transactionIds.Enqueue(context.TransactionId);
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Int32));
                resultSet.Rows.Add([1]);
                resultSet.Rows.Add([2]);

                var result = new TdsQueryResult();
                result.ResultSets.Add(resultSet);
                return ValueTask.FromResult(result);
            });
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30) + ";MultipleActiveResultSets=True");
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        await using var first = connection.CreateCommand();
        first.Transaction = transaction;
        first.CommandText = "SELECT Value FROM first";
        await using var second = connection.CreateCommand();
        second.Transaction = transaction;
        second.CommandText = "SELECT Value FROM second";

        await using (var firstReader = await first.ExecuteReaderAsync())
        await using (var secondReader = await second.ExecuteReaderAsync())
        {
            Assert.True(await firstReader.ReadAsync());
            Assert.True(await secondReader.ReadAsync());
        }

        await transaction.CommitAsync();

        var ids = transactionIds.ToArray();
        Assert.HasCount(2, ids);
        Assert.NotNull(ids[0]);
        Assert.Equal(ids[0], ids[1]);
    }

    [Fact]
    public async Task Documentation_Transactions()
    {
        #region TdsServer_Transactions
        var events = new ConcurrentQueue<string>();
        var options = new TdsServerOptions();
        options.TransactionHandler = (context, cancellationToken) =>
        {
            events.Enqueue($"{context.RequestType} {context.SavepointName} {context.IsolationLevel}".TrimEnd());
            if (context.RequestType is TdsTransactionRequestType.Begin && context.IsolationLevel is IsolationLevel.Snapshot)
            {
                return ValueTask.FromResult<TdsQueryError?>(new TdsQueryError
                {
                    Number = 3952,
                    Message = "Snapshot isolation transaction failed accessing database 'master' because snapshot isolation is not allowed in this database.",
                });
            }

            return ValueTask.FromResult<TdsQueryError?>(null);
        };
        #endregion

        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30));
        await connection.OpenAsync();

        var exception = await Assert.ThrowsAsync<SqlException>(async () => await connection.BeginTransactionAsync(IsolationLevel.Snapshot));
        Assert.Equal(3952, exception.Number);
        Assert.Equal(ConnectionState.Open, connection.State);

        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            transaction.Save("first");
            transaction.Save("second");
            transaction.Rollback("first");
            transaction.Save("third");
            Assert.Throws<SqlException>(() => transaction.Rollback("second"));
            transaction.Commit();
        }

        Assert.Equal(
            [
                "Begin  Snapshot",
                "Begin  ReadCommitted",
                "Save first Unspecified",
                "Save second Unspecified",
                "Rollback first Unspecified",
                "Save third Unspecified",
                "Commit  Unspecified",
            ],
            events.ToArray());
    }

    [Fact]
    public async Task RawClient_Transaction_RolledBackWhenTheConnectionCloses()
    {
        var events = new ConcurrentQueue<TdsTransactionContext>();
        var closingRollback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.TransactionHandler = (context, cancellationToken) =>
        {
            events.Enqueue(context);
            if (context.IsConnectionClosing)
            {
                closingRollback.TrySetResult();
            }

            return ValueTask.FromResult<TdsQueryError?>(null);
        };

        var responses = await RawTdsClient.SendTransactionManagerRequestsAsync(options, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        await closingRollback.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var response = Assert.Single(responses);
        Assert.Equal(0xE3, response[0]); // ENVCHANGE
        Assert.Equal(8, response[3]); // Begin Transaction
        var transactionId = BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(5, 8));

        var contexts = events.ToArray();
        Assert.HasCount(2, contexts);
        Assert.Equal(TdsTransactionRequestType.Begin, contexts[0].RequestType);
        Assert.Equal(IsolationLevel.ReadCommitted, contexts[0].IsolationLevel);
        Assert.Equal(transactionId, contexts[0].TransactionId);
        Assert.False(contexts[0].IsConnectionClosing);
        Assert.Equal(TdsTransactionRequestType.Rollback, contexts[1].RequestType);
        Assert.Equal(transactionId, contexts[1].TransactionId);
        Assert.True(contexts[1].IsConnectionClosing);
    }

    [Fact]
    public async Task RawClient_TransactionManager_InvalidRequests_ReturnErrorsAndKeepTheConnectionOpen()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        var responses = await RawTdsClient.SendTransactionManagerRequestsAsync(
            options,
            CreateTransactionManagerPayload(7, [0x00, 0x00]), // commit without a transaction
            CreateTransactionManagerPayload(8, [0x00, 0x00]), // rollback without a transaction
            CreateTransactionManagerPayload(9, [0x02, (byte)'s', 0x00]), // savepoint without a transaction
            CreateTransactionManagerPayload(0, []), // TM_GET_DTC_ADDRESS
            CreateTransactionManagerPayload(5, [0x02, 0x04, (byte)'t']), // truncated transaction name
            CreateTransactionManagerPayload(5, [0x00, 0x00]), // begin
            CreateTransactionManagerPayload(5, [0x00, 0x00]), // begin while a transaction is active
            CreateTransactionManagerPayload(8, [0x04, (byte)'s', 0x00, (byte)'p', 0x00, 0x00])); // rollback to an unknown savepoint

        Assert.Equal([3902u, 3903u, 628u, 50001u, 50001u, 0u, 50006u, 6401u], responses.Select(GetErrorNumber).ToArray());

        static uint GetErrorNumber(byte[] response)
        {
            return response[0] is 0xAA ? BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(3, 4)) : 0u;
        }
    }

    private static byte[] CreateTransactionManagerPayload(ushort requestType, byte[] data)
    {
        // ALL_HEADERS with a transaction descriptor header, as SqlClient sends it.
        var payload = new byte[22 + 2 + data.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 22);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), 18);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8, 2), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(18, 4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(22, 2), requestType);
        data.CopyTo(payload.AsSpan(24));
        return payload;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The server is disposed with the connection.")]
    private static async Task<SqlConnection> OpenConnectionAsync(TdsQueryDelegate query)
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), query);
        var connection = new SqlConnection();
        connection.Disposed += (sender, e) => server.Dispose();
        try
        {
            await server.StartAsync();
            connection.ConnectionString = CreateConnectionString(Assert.Single(server.Ports), connectTimeout: 30);
            await connection.OpenAsync();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    [Fact]
    public async Task Documentation_BulkLoad()
    {
        #region TdsServer_BulkLoad
        var orders = new List<IReadOnlyList<object?>>();
        var options = new TdsServerOptions();
        options.AddTcpListener(port: 0, bindAddress: IPAddress.Loopback);
        options.BulkLoadHandler = new TdsBulkLoadHandler
        {
            // SqlBulkCopy asks for the columns of the destination table first
            GetTableColumns = (context, cancellationToken) =>
            {
                IReadOnlyList<TdsColumn>? columns = context.TableName == "Orders"
                    ? [new TdsColumn("Id", TdsColumnType.Int32, isNullable: false), new TdsColumn("Customer", TdsColumnType.NVarChar), new TdsColumn("Amount", TdsColumnType.Decimal)]
                    : null; // the table does not exist
                return ValueTask.FromResult(columns);
            },

            // Then it sends the rows, one call per batch
            LoadRows = (context, cancellationToken) =>
            {
                lock (orders)
                {
                    orders.AddRange(context.Rows);
                }

                return ValueTask.FromResult(TdsBulkLoadResult.Success());
            },
        };

        using var server = new TdsServer(
            options,
            authenticationHandler: (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            queryHandler: (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();

        using var table = new DataTable();
        table.Columns.Add("Id", typeof(int));
        table.Columns.Add("Customer", typeof(string));
        table.Columns.Add("Amount", typeof(decimal));
        table.Rows.Add(1, "Alice", 12.5m);
        table.Rows.Add(2, "Bob", 7m);

        await using var connection = new SqlConnection($"Server=127.0.0.1,{server.Ports[0]};User ID=app;Password=Password123!;Encrypt=Optional");
        await connection.OpenAsync();

        using var bulkCopy = new SqlBulkCopy(connection) { DestinationTableName = "dbo.Orders" };
        await bulkCopy.WriteToServerAsync(table);

        Assert.HasCount(2, orders);
        Assert.Equal(1, orders[0][0]);
        Assert.Equal("Alice", orders[0][1]);
        Assert.Equal(12.5m, orders[0][2]);
        #endregion
    }

    [Fact]
    public async Task SqlClient_BulkCopy_TypedColumns_InBatches_ReachTheBulkLoadHandler()
    {
        TdsColumn[] columns =
        [
            new TdsColumn("Id", TdsColumnType.Int32, isNullable: false),
            new TdsColumn("Count", TdsColumnType.Int64),
            new TdsColumn("Flag", TdsColumnType.Boolean),
            new TdsColumn("Ratio", TdsColumnType.Double),
            new TdsColumn("Amount", TdsColumnType.Decimal),
            new TdsColumn("Name", TdsColumnType.NVarChar),
            new TdsColumn("Data", TdsColumnType.Binary),
            new TdsColumn("Key", TdsColumnType.Guid),
            new TdsColumn("Created", TdsColumnType.DateTime2),
            new TdsColumn("Updated", TdsColumnType.DateTimeOffset),
        ];

        var tableContexts = new ConcurrentQueue<TdsBulkLoadTableContext>();
        var loads = new ConcurrentQueue<TdsBulkLoadContext>();
        var queryCount = 0;
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.BulkLoadHandler = new TdsBulkLoadHandler
        {
            GetTableColumns = (context, cancellationToken) =>
            {
                tableContexts.Enqueue(context);
                return ValueTask.FromResult<IReadOnlyList<TdsColumn>?>(columns);
            },
            LoadRows = (context, cancellationToken) =>
            {
                loads.Enqueue(context);
                return ValueTask.FromResult(TdsBulkLoadResult.Success());
            },
        };

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master", CreateUserContext("loader"))),
            (context, cancellationToken) =>
            {
                Interlocked.Increment(ref queryCount);
                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var longName = new string('x', 10_000);
        var key = Guid.NewGuid();
        var created = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Unspecified).AddTicks(1234567);
        var updated = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.FromHours(2));
        using var table = new DataTable();
        foreach (var (name, type) in new[] { ("Id", typeof(int)), ("Count", typeof(long)), ("Flag", typeof(bool)), ("Ratio", typeof(double)), ("Amount", typeof(decimal)), ("Name", typeof(string)), ("Data", typeof(byte[])), ("Key", typeof(Guid)), ("Created", typeof(DateTime)), ("Updated", typeof(DateTimeOffset)) })
        {
            table.Columns.Add(name, type);
        }

        table.Rows.Add(1, 10L, true, 0.5, 123.456m, "Alice", new byte[] { 1, 2, 3 }, key, created, updated);
        table.Rows.Add(2, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
        table.Rows.Add(3, long.MaxValue, false, -1.25, -0.000001m, longName, new byte[9000], key, created, updated);
        table.Rows.Add(4, 0L, true, 0d, 0m, string.Empty, Array.Empty<byte>(), key, created, updated);
        table.Rows.Add(5, -1L, false, 1d, 1m, "Eve", new byte[] { 255 }, key, created, updated);

        await using var connection = new SqlConnection(CreateConnectionString(port, connectTimeout: 30));
        await connection.OpenAsync();

        using (var bulkCopy = new SqlBulkCopy(connection, SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.TableLock, externalTransaction: null))
        {
            bulkCopy.DestinationTableName = "[sales].[Order Lines]";
            bulkCopy.BatchSize = 2;
            await bulkCopy.WriteToServerAsync(table);
        }

        var tableContext = Assert.Single(tableContexts);
        Assert.Equal("Order Lines", tableContext.TableName);
        Assert.Equal("sales", tableContext.SchemaName);
        Assert.Null(tableContext.DatabaseName);
        Assert.Equal("loader", tableContext.UserContext?.FindFirst(ClaimTypes.NameIdentifier)?.Value);

        // Five rows in batches of two
        Assert.Equal([2, 2, 1], loads.Select(load => load.Rows.Count));
        var load = loads.First();
        Assert.Equal("Order Lines", load.TableName);
        Assert.Equal("sales", load.SchemaName);
        Assert.Equal(["KEEP_NULLS", "TABLOCK"], load.Options);
        Assert.Equal(columns.Select(column => (column.Name, column.ColumnType, column.IsNullable)), load.Columns.Select(column => (column.Name, column.ColumnType, column.IsNullable)));

        var rows = loads.SelectMany(load => load.Rows).ToList();
        Assert.Equal([1, 10L, true, 0.5, 123.456m, "Alice", new byte[] { 1, 2, 3 }, key, created, updated], rows[0]);
        Assert.Equal([2, null, null, null, null, null, null, null, null, null], rows[1]);
        Assert.Equal(longName, rows[2][5]);
        Assert.Equal(new byte[9000], rows[2][6]);
        Assert.Equal(-0.000001m, rows[2][4]);
        Assert.Equal(string.Empty, rows[3][5]);
        Assert.Equal(Array.Empty<byte>(), rows[3][6]);

        // The bulk copy requests do not reach the query handler, and the connection keeps serving queries
        Assert.Equal(0, queryCount);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        _ = await command.ExecuteScalarAsync();
        Assert.Equal(1, queryCount);
    }

    [Fact]
    public async Task SqlClient_BulkCopy_UnknownTable_ThrowsInvalidObjectName()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.BulkLoadHandler = new TdsBulkLoadHandler
        {
            GetTableColumns = (context, cancellationToken) => ValueTask.FromResult<IReadOnlyList<TdsColumn>?>(null),
            LoadRows = (context, cancellationToken) => throw new InvalidOperationException("No rows expected"),
        };

        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        using var table = new DataTable();
        table.Columns.Add("Id", typeof(int));
        table.Rows.Add(1);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();
        using var bulkCopy = new SqlBulkCopy(connection) { DestinationTableName = "Missing" };
        // SqlBulkCopy wraps the error of the server, as it does with SQL Server
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => bulkCopy.WriteToServerAsync(table));
        var sqlException = Assert.IsType<SqlException>(exception.InnerException);
        Assert.Equal(208, sqlException.Number);
        Assert.Equal("Invalid object name 'Missing'.", sqlException.Message);
        Assert.Equal(ConnectionState.Open, connection.State);
    }

    [Fact]
    public async Task SqlClient_BulkCopy_HandlerError_IsThrownAndTheConnectionStaysUsable()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.BulkLoadHandler = new TdsBulkLoadHandler
        {
            GetTableColumns = (context, cancellationToken) => ValueTask.FromResult<IReadOnlyList<TdsColumn>?>([new TdsColumn("Id", TdsColumnType.Int32)]),
            LoadRows = (context, cancellationToken) => ValueTask.FromResult(TdsBulkLoadResult.FromError(new TdsQueryError { Number = 2627, Message = "Violation of PRIMARY KEY constraint." })),
        };

        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 42)));
        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        using var table = new DataTable();
        table.Columns.Add("Id", typeof(int));
        table.Rows.Add(1);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();
        using (var bulkCopy = new SqlBulkCopy(connection) { DestinationTableName = "T" })
        {
            var exception = await Assert.ThrowsAsync<SqlException>(() => bulkCopy.WriteToServerAsync(table));
            Assert.Equal(2627, exception.Number);
            Assert.Equal("Violation of PRIMARY KEY constraint.", exception.Message);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 42";
        Assert.Equal(42, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task RawClient_BulkLoad_WithoutBulkLoadHandler_ReturnsAnError()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();

        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
        _ = await client.ReadMessageAsync();

        // A BULK LOAD message with no rows: a DONE token
        await client.SendMessageAsync(0x07, [0xFD, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        var (packetType, payload) = await client.ReadMessageAsync();
        Assert.Equal(0x04, packetType);
        Assert.Equal(50001u, RawTdsConnection.GetErrorNumber(payload));
    }

    [Fact]
    public async Task RawClient_BulkCopy_Tds71_UsesTheLayoutOfTds71()
    {
        var loads = new ConcurrentQueue<TdsBulkLoadContext>();
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        options.BulkLoadHandler = new TdsBulkLoadHandler
        {
            GetTableColumns = (context, cancellationToken) => ValueTask.FromResult<IReadOnlyList<TdsColumn>?>([new TdsColumn("Id", TdsColumnType.Int32, isNullable: false), new TdsColumn("Name", TdsColumnType.NVarChar), new TdsColumn("Doc", TdsColumnType.Xml)]),
            LoadRows = (context, cancellationToken) =>
            {
                loads.Enqueue(context);
                return ValueTask.FromResult(TdsBulkLoadResult.Success());
            },
        };
        using var server = new TdsServer(options, (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()), (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();

        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7("sa", "Password123!", "master", packetSize: 4096, tdsVersion: 0x71000001));
        _ = await client.ReadMessageAsync();

        // The columns of the table: a 2-byte user type, nvarchar(4000), and ntext for the xml column, which TDS 7.1 does not have
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("select @@trancount; SET FMTONLY ON select * from [dbo].[T] SET FMTONLY OFF exec ..sp_tablecollations_100 N'[dbo].[T]'"));
        var (_, metadata) = await client.ReadMessageAsync();
        Assert.Null(RawTdsConnection.GetErrorNumber(metadata));
        var columnMetadata = metadata.AsSpan(metadata.AsSpan().IndexOf((byte)0xFD) + 9);
        Assert.Equal([0x81, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x38, 0x02, (byte)'I', 0x00, (byte)'d', 0x00, 0x00, 0x00, 0x01, 0x00, 0xE7, 0x40, 0x1F], columnMetadata[..20].ToArray());

        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("insert bulk [dbo].[T] ([Id] Int)"));
        var (_, insertBulk) = await client.ReadMessageAsync();
        Assert.Null(RawTdsConnection.GetErrorNumber(insertBulk));

        // COLMETADATA with a 2-byte user type, a row, and a DONE token with a 4-byte row count
        await client.SendMessageAsync(0x07, [0x81, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x38, 0x02, (byte)'I', 0x00, (byte)'d', 0x00, 0xD1, 0x2A, 0x00, 0x00, 0x00, 0xFD, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        var (_, done) = await client.ReadMessageAsync();
        Assert.Equal([0xFD, 0x10, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00], done);

        var load = Assert.Single(loads);
        Assert.Equal("T", load.TableName);
        Assert.Equal(42, Assert.Single(Assert.Single(load.Rows)));
    }

    [Theory]
    [InlineData("Optional")]
    [InlineData("True")]
    public async Task SqlClient_Mars_TwoReadersAreReadAtTheSameTime(string encrypt)
    {
        const int RowCount = 2000;
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var options = new TdsServerOptions
        {
            // Optional downgrades to clear text after the login; True keeps SMP inside TLS
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                // A result large enough to span many packets, so the server has to wait for the client to read it
                var prefix = context.CommandText!.Replace("SELECT ", "", StringComparison.Ordinal);
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.NVarChar));
                for (var i = 0; i < RowCount; i++)
                {
                    resultSet.Rows.Add([$"{prefix}-{i.ToString(CultureInfo.InvariantCulture)}-{new string('-', 40)}"]);
                }

                var result = new TdsQueryResult();
                result.ResultSets.Add(resultSet);
                return ValueTask.FromResult(result);
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port, encrypt: encrypt, connectTimeout: 30) + ";MultipleActiveResultSets=True");
        await connection.OpenAsync();

        await using var command1 = connection.CreateCommand();
        command1.CommandText = "SELECT A";
        await using var reader1 = await command1.ExecuteReaderAsync();
        Assert.True(await reader1.ReadAsync());
        Assert.StartsWith("A-0-", reader1.GetString(0), StringComparison.Ordinal);

        // The second reader opens while the first one has most of its rows left
        await using var command2 = connection.CreateCommand();
        command2.CommandText = "SELECT B";
        await using var reader2 = await command2.ExecuteReaderAsync();
        for (var i = 1; i < RowCount; i++)
        {
            Assert.True(await reader1.ReadAsync());
            Assert.True(await reader2.ReadAsync());
            Assert.StartsWith($"A-{i.ToString(CultureInfo.InvariantCulture)}-", reader1.GetString(0), StringComparison.Ordinal);
            Assert.StartsWith($"B-{(i - 1).ToString(CultureInfo.InvariantCulture)}-", reader2.GetString(0), StringComparison.Ordinal);
        }

        Assert.False(await reader1.ReadAsync());
        Assert.True(await reader2.ReadAsync());
        Assert.False(await reader2.ReadAsync());
        await reader1.CloseAsync();
        await reader2.CloseAsync();

        await using var command3 = connection.CreateCommand();
        command3.CommandText = "SELECT C";
        Assert.Equal("C-0-" + new string('-', 40), await command3.ExecuteScalarAsync());
    }

    [Fact]
    public async Task RawClient_Mars_SessionsAreServedIndependently()
    {
        var secondRequestReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            async (context, cancellationToken) =>
            {
                if (context.CommandText == "first")
                {
                    // Without MARS, this request would block the connection and the second one would never be read
                    await secondRequestReceived.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                }
                else
                {
                    secondRequestReceived.TrySetResult();
                }

                return CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!);
            });

        await server.StartAsync();

        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports), mars: true);
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
        _ = await client.ReadMessageAsync();

        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Syn, sessionId: 1, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("first")));
        await client.SendSmpAsync(Data, sessionId: 1, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("second")));

        // The first request completes only once the second one is handled, so both are answered only if the sessions
        // run independently. Once the second request unblocks the first one, they can be answered in any order.
        var responses = new[] { await client.ReadSmpAsync(), await client.ReadSmpAsync() }.OrderBy(response => response.SessionId).ToArray();
        var firstResponse = responses[0];
        Assert.Equal((Data, (ushort)0, 1u), (firstResponse.Flags, firstResponse.SessionId, firstResponse.SequenceNumber));
        Assert.Equal(0x04, firstResponse.Data[0]); // a TDS packet of tabular result
        Assert.True(ContainsUtf16(firstResponse.Data, "first"));

        var secondResponse = responses[1];
        Assert.Equal((Data, (ushort)1, 1u), (secondResponse.Flags, secondResponse.SessionId, secondResponse.SequenceNumber));
        Assert.True(ContainsUtf16(secondResponse.Data, "second"));

        // Closing a session: the server acknowledges the FIN with its own
        await client.SendSmpAsync(Fin, sessionId: 0, sequenceNumber: 1, window: 5);
        var fin = await client.ReadSmpAsync();
        Assert.Equal((Fin, (ushort)0), (fin.Flags, fin.SessionId));

        // The other session keeps working
        await client.SendSmpAsync(Data, sessionId: 1, sequenceNumber: 2, window: 5, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("third")));
        var thirdResponse = await client.ReadSmpAsync();
        Assert.Equal((Data, (ushort)1, 2u), (thirdResponse.Flags, thirdResponse.SessionId, thirdResponse.SequenceNumber));
        Assert.True(ContainsUtf16(thirdResponse.Data, "third"));
    }

    [Fact]
    public async Task RawClient_Sspi_TheAuthenticationHandlerTakesPartInTheExchange()
    {
        var receivedTokens = new ConcurrentQueue<(bool IsIntegratedSecurity, string Token)>();
        using var state = new DisposableState();
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        var userContextTask = new TaskCompletionSource<ClaimsPrincipal?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) =>
            {
                var token = System.Text.Encoding.ASCII.GetString(context.SspiToken.Span);
                receivedTokens.Enqueue((context.IsIntegratedSecurity, token));
                context.Items[typeof(DisposableState)] = state;
                return ValueTask.FromResult(token switch
                {
                    "negotiate" => TdsAuthenticationResult.ContinueSspi("challenge"u8.ToArray()),
                    "authenticate" => TdsAuthenticationResult.Success("final"u8.ToArray(), "master", CreateUserContext("DOMAIN\\user")),
                    _ => TdsAuthenticationResult.Fail("Unexpected SSPI token"),
                });
            },
            (context, cancellationToken) =>
            {
                userContextTask.TrySetResult(context.UserContext);
                return ValueTask.FromResult(new TdsQueryResult());
            });

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7(sspi: "negotiate"u8.ToArray()));

        // The server sends the handler's token in an SSPI token (0xED), and waits for the client's answer
        var (packetType, challenge) = await client.ReadMessageAsync();
        Assert.Equal(0x04, packetType);
        Assert.Equal([0xED, 9, 0, .. "challenge"u8], challenge);
        Assert.False(state.IsDisposed);

        await client.SendMessageAsync(0x11, "authenticate"u8.ToArray());
        var (_, loginResponse) = await client.ReadMessageAsync();
        Assert.Equal([0xED, 5, 0, .. "final"u8], loginResponse[..8]);
        Assert.Equal(0xE3, loginResponse[8]); // the login response follows the last token
        Assert.Equal([(true, "negotiate"), (true, "authenticate")], receivedTokens);
        Assert.True(state.IsDisposed);

        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
        var userContext = await userContextTask.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("DOMAIN\\user", userContext?.FindFirst(ClaimTypes.NameIdentifier)?.Value);
    }

    [Fact]
    public async Task RawClient_Sspi_ClientThatAnswersWithAnotherMessage_IsRejected()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.ContinueSspi("challenge"u8.ToArray())),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7(sspi: "negotiate"u8.ToArray()));
        _ = await client.ReadMessageAsync();

        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
        var (_, response) = await client.ReadMessageAsync();
        Assert.Equal(18456u, RawTdsConnection.GetErrorNumber(response));
    }

    [Fact]
    public async Task RawClient_Sspi_LongLengthPastThePayload_IsIgnored()
    {
        var receivedTokenLength = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) =>
            {
                receivedTokenLength.TrySetResult(context.SspiToken.Length);
                return ValueTask.FromResult(TdsAuthenticationResult.Fail("No SSPI token"));
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        await server.StartAsync();
        using var client = await RawTdsConnection.ConnectAsync(Assert.Single(server.Ports));

        // ibSSPI + cbSSPILong does not fit in an int
        var login = RawTdsConnection.CreateLogin7(sspi: "negotiate"u8.ToArray());
        BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(78), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(80), ushort.MaxValue);
        BinaryPrimitives.WriteInt32LittleEndian(login.AsSpan(90), int.MaxValue);
        await client.SendMessageAsync(0x10, login);

        var (_, response) = await client.ReadMessageAsync();
        Assert.Equal(0, await receivedTokenLength.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(18456u, RawTdsConnection.GetErrorNumber(response));
    }

    [Fact]
    public async Task Documentation_ConnectionClosed()
    {
        #region TdsServer_ConnectionClosed
        var sessions = new ConcurrentDictionary<string, string>();
        var options = new TdsServerOptions();
        options.AddTcpListener(port: 0, bindAddress: IPAddress.Loopback);
        options.ConnectionClosedHandler = (context, cancellationToken) =>
        {
            sessions.TryRemove(context.ConnectionId, out _);
            return ValueTask.CompletedTask;
        };

        using var server = new TdsServer(
            options,
            authenticationHandler: (context, cancellationToken) =>
            {
                sessions[context.ConnectionId] = context.UserName ?? "";
                return ValueTask.FromResult(TdsAuthenticationResult.Success());
            },
            queryHandler: (context, cancellationToken) =>
            {
                var userName = sessions[context.ConnectionId];
                var result = new TdsQueryResult();
                result.InfoMessages.Add("Hello " + userName);
                return ValueTask.FromResult(result);
            });
        await server.StartAsync();
        #endregion

        await using (var connection = new SqlConnection(CreateConnectionString(Assert.Single(server.Ports), connectTimeout: 30)))
        {
            await connection.OpenAsync();
            Assert.Equal(["sa"], sessions.Values);

            var messages = new List<string>();
            connection.InfoMessage += (sender, e) => messages.Add(e.Message);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteNonQueryAsync();
            Assert.Contains("Hello sa", messages);
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (!sessions.IsEmpty && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(10);
        }

        Assert.Empty(sessions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConnectionClosed_IsNotifiedOnce_WithTheIdOfTheOtherHandlers(bool hosted, bool reset)
    {
        var recorder = new ConnectionClosedRecorder();
        await using var server = await ConnectionServer.StartAsync(hosted, recorder.Options, recorder.AuthenticateAsync, recorder.QueryAsync);
        using (var client = await RawTdsConnection.LoginAsync(server.Port))
        {
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
            _ = await client.ReadMessageAsync();
            if (reset)
            {
                client.Reset();
            }
        }

        var context = await recorder.ReadClosedAsync();
        Assert.NotEqual("", context.ConnectionId);
        Assert.IsType<IPEndPoint>(context.RemoteEndPoint);
        Assert.Equal("user", context.UserContext?.FindFirst(ClaimTypes.NameIdentifier)?.Value);
        Assert.Equal([$"authenticate {context.ConnectionId}", $"query {context.ConnectionId}", $"closed {context.ConnectionId}"], recorder.Events);

        // Another connection has another identifier
        (await RawTdsConnection.LoginAsync(server.Port)).Dispose();
        Assert.NotEqual(context.ConnectionId, (await recorder.ReadClosedAsync()).ConnectionId);
        Assert.HasCount(5, recorder.Events);
    }

    [Theory]
    [InlineData("True")]
    [InlineData("Optional")]
    public async Task ConnectionClosed_EncryptedConnection_IsNotified(string encrypt)
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var recorder = new ConnectionClosedRecorder();
        recorder.Options.TlsPfxPath = tlsCertificateFiles.PfxPath;
        recorder.Options.TlsPfxPassword = tlsCertificateFiles.PfxPassword;
        await using var server = await ConnectionServer.StartAsync(hosted: false, recorder.Options, recorder.AuthenticateAsync, recorder.QueryAsync);
        await using (var connection = new SqlConnection(CreateConnectionString(server.Port, encrypt: encrypt, connectTimeout: 30)))
        {
            await connection.OpenAsync();
        }

        _ = await recorder.ReadClosedAsync();
    }

    [Fact]
    public async Task ConnectionClosed_Mars_IsNotifiedOncePerConnection()
    {
        var recorder = new ConnectionClosedRecorder();
        await using var server = await ConnectionServer.StartAsync(hosted: false, recorder.Options, recorder.AuthenticateAsync, recorder.QueryAsync);
        using (var client = await RawTdsConnection.LoginAsync(server.Port, mars: true))
        {
            for (ushort sessionId = 0; sessionId < 2; sessionId++)
            {
                await client.SendSmpAsync(0x01, sessionId, sequenceNumber: 0, window: 4);
                await client.SendSmpAsync(0x08, sessionId, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1")));
                _ = await client.ReadSmpAsync();
            }
        }

        var id = (await recorder.ReadClosedAsync()).ConnectionId;
        Assert.Equal([$"authenticate {id}", $"query {id}", $"query {id}", $"closed {id}"], recorder.Events);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    public async Task ConnectionClosed_WaitsForTheRunningHandler_ThenForTheRollback(bool hosted, bool mars, bool attention)
    {
        var recorder = new ConnectionClosedRecorder();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recorder.Options.TransactionHandler = (context, cancellationToken) =>
        {
            recorder.Events.Enqueue($"{context.RequestType} {context.ConnectionId}");
            return ValueTask.FromResult<TdsQueryError?>(null);
        };

        await using var server = await ConnectionServer.StartAsync(
            hosted,
            recorder.Options,
            recorder.AuthenticateAsync,
            async (context, cancellationToken) =>
            {
                // Ignores the cancellation
                await using var registration = cancellationToken.Register(() => canceled.TrySetResult());
                started.TrySetResult();
                await release.Task;
                recorder.Events.Enqueue($"query {context.ConnectionId}");
                return new TdsQueryResult();
            });

        using (var client = await RawTdsConnection.LoginAsync(server.Port, mars))
        {
            var sequenceNumber = 0u;
            if (mars)
            {
                await client.SendSmpAsync(0x01, sessionId: 0, sequenceNumber: 0, window: 4);
            }

            await SendAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
            await ReadAsync();
            await SendAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            if (attention)
            {
                await SendAsync(0x06, []);
                await ReadAsync(); // the attention is acknowledged while the handler is running
            }

            async Task SendAsync(byte type, byte[] payload)
            {
                if (mars)
                {
                    await client.SendSmpAsync(0x08, sessionId: 0, ++sequenceNumber, window: 8, RawTdsConnection.CreateTdsMessage(type, payload));
                }
                else
                {
                    await client.SendMessageAsync(type, payload);
                }
            }

            async Task ReadAsync()
            {
                if (mars)
                {
                    _ = await client.ReadSmpAsync();
                }
                else
                {
                    _ = await client.ReadMessageAsync();
                }
            }
        }

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(200);
        Assert.HasCount(2, recorder.Events); // neither rolled back nor closed

        release.SetResult();
        var id = (await recorder.ReadClosedAsync()).ConnectionId;
        Assert.Equal([$"authenticate {id}", $"Begin {id}", $"query {id}", $"Rollback {id}", $"closed {id}"], recorder.Events);
    }

    [Fact]
    public async Task ConnectionClosed_CancellationCallbackThatThrows_DoesNotSkipTheWait()
    {
        var recorder = new ConnectionClosedRecorder();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new CollectingLogger();
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            recorder.Options,
            recorder.AuthenticateAsync,
            async (context, cancellationToken) =>
            {
                await using var registration = cancellationToken.Register(() => throw new InvalidOperationException("callback"));
                started.TrySetResult();
                await release.Task;
                return new TdsQueryResult();
            },
            logger);

        using (var client = await RawTdsConnection.LoginAsync(server.Port))
        {
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await client.SendMessageAsync(0x06, []);
            _ = await client.ReadMessageAsync();
        }

        await Task.Delay(200);
        Assert.Single(recorder.Events);
        Assert.Contains(logger.Entries, entry => entry.Contains("cancellation callback", StringComparison.Ordinal));
        release.SetResult();
        _ = await recorder.ReadClosedAsync();
    }

    [Fact]
    public async Task ConnectionClosed_HandlersThatThrow_AreLogged_AndTheServerKeepsRunning()
    {
        var recorder = new ConnectionClosedRecorder { ThrowOnClosed = true };
        var logger = new CollectingLogger();
        recorder.Options.TransactionHandler = (context, cancellationToken) => context.IsConnectionClosing
            ? throw new InvalidOperationException("rollback")
            : ValueTask.FromResult<TdsQueryError?>(null);
        await using var server = await ConnectionServer.StartAsync(hosted: false, recorder.Options, recorder.AuthenticateAsync, recorder.QueryAsync, logger);
        for (var i = 0; i < 2; i++)
        {
            using (var client = await RawTdsConnection.LoginAsync(server.Port))
            {
                await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
                _ = await client.ReadMessageAsync();
            }

            _ = await recorder.ReadClosedAsync();
        }

        Assert.Contains(logger.Entries, entry => entry.Contains("while rolling back", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry => entry.Contains("Unhandled exception in connection closed handler", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("failed-login")]
    [InlineData("throwing-handler")]
    [InlineData("sspi")]
    [InlineData("probe")]
    public async Task ConnectionClosed_ConnectionThatDidNotLogIn_IsNotNotified(string scenario)
    {
        var recorder = new ConnectionClosedRecorder();
        byte[] prelogin = RawTdsConnection.CreateTdsMessage(0x12, [0x01, 0x00, 0x06, 0x00, 0x01, 0xFF, 0x02]);
        byte[] input = scenario is "probe" ? [] : [.. prelogin, .. RawTdsConnection.CreateTdsMessage(0x10, RawTdsConnection.CreateLogin7())];
        var processor = new TdsConnectionProcessor(
            recorder.Options,
            (context, cancellationToken) => scenario switch
            {
                "failed-login" => ValueTask.FromResult(TdsAuthenticationResult.Fail("no")),
                "sspi" => ValueTask.FromResult(TdsAuthenticationResult.ContinueSspi("challenge"u8.ToArray())),
                _ => throw new InvalidOperationException("authentication"),
            },
            recorder.QueryAsync,
            new CollectingLogger(),
            "id");

        using var inputStream = new MemoryStream(input);
        using var output = new MemoryStream();
        var exception = await Record.ExceptionAsync(() => processor.ProcessAsync(inputStream, output, new IPEndPoint(IPAddress.Loopback, 0), CancellationToken.None));
        await processor.DisposeAsync();

        Assert.Equal(scenario is "throwing-handler", exception is InvalidOperationException);
        Assert.Empty(recorder.Events);
    }

    [Fact]
    public async Task ConnectionClosed_LoginResponseThatCannotBeSent_IsNotified()
    {
        var recorder = new ConnectionClosedRecorder();
        using var output = new MemoryStream();
        var processor = new TdsConnectionProcessor(
            recorder.Options,
            (context, cancellationToken) =>
            {
                output.Dispose(); // the transport breaks before the server answers the login
                return recorder.AuthenticateAsync(context, cancellationToken);
            },
            recorder.QueryAsync,
            new CollectingLogger(),
            "id");

        using var input = new MemoryStream([
            .. RawTdsConnection.CreateTdsMessage(0x12, [0x01, 0x00, 0x06, 0x00, 0x01, 0xFF, 0x02]),
            .. RawTdsConnection.CreateTdsMessage(0x10, RawTdsConnection.CreateLogin7()),
        ]);
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => processor.ProcessAsync(input, output, new IPEndPoint(IPAddress.Loopback, 0), CancellationToken.None));
        Assert.Equal(["authenticate id"], recorder.Events);

        await processor.DisposeAsync();
        Assert.Equal(["authenticate id", "closed id"], recorder.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectionClosed_ServerStop_IsNotified(bool hosted)
    {
        var recorder = new ConnectionClosedRecorder();
        var server = await ConnectionServer.StartAsync(hosted, recorder.Options, recorder.AuthenticateAsync, recorder.QueryAsync);
        await using (server)
        {
            using var client = await RawTdsConnection.LoginAsync(server.Port);
            await server.StopAsync();
            _ = await recorder.ReadClosedAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectionClosed_ServerStop_ClosesTheSocketBeforeWaitingForTheHandler(bool hosted)
    {
        var recorder = new ConnectionClosedRecorder();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(hosted, recorder.Options, recorder.AuthenticateAsync, async (context, cancellationToken) =>
        {
            started.TrySetResult();
            await release.Task;
            return new TdsQueryResult();
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var stopTask = server.StopAsync();

        _ = await Assert.ThrowsAnyAsync<IOException>(() => client.ReadMessageAsync());
        Assert.Single(recorder.Events);

        release.SetResult();
        _ = await recorder.ReadClosedAsync();
        await stopTask;
    }

    [Fact]
    public async Task ConnectionId_IsGivenToTheBulkLoadHandlers()
    {
        var recorder = new ConnectionClosedRecorder();
        recorder.Options.BulkLoadHandler = new TdsBulkLoadHandler
        {
            GetTableColumns = (context, cancellationToken) =>
            {
                recorder.Events.Enqueue($"columns {context.ConnectionId}");
                return ValueTask.FromResult<IReadOnlyList<TdsColumn>?>([new TdsColumn("Id", TdsColumnType.Int32)]);
            },
            LoadRows = (context, cancellationToken) =>
            {
                recorder.Events.Enqueue($"rows {context.ConnectionId}");
                return ValueTask.FromResult(TdsBulkLoadResult.Success());
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, recorder.Options, recorder.AuthenticateAsync, recorder.QueryAsync);
        await using (var connection = new SqlConnection(CreateConnectionString(server.Port, connectTimeout: 30)))
        {
            await connection.OpenAsync();
            using var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Rows.Add(1);
            using var bulkCopy = new SqlBulkCopy(connection) { DestinationTableName = "Orders" };
            await bulkCopy.WriteToServerAsync(table);
        }

        var id = (await recorder.ReadClosedAsync()).ConnectionId;
        Assert.Contains($"columns {id}", recorder.Events);
        Assert.Contains($"rows {id}", recorder.Events);
        Assert.All(recorder.Events, entry => Assert.EndsWith(id, entry, StringComparison.Ordinal));
    }

    [Fact]
    public void TcpKeepAliveTime_ValidatesTheValue()
    {
        var options = new TdsServerOptions();
        Assert.Equal(TimeSpan.FromSeconds(30), options.TcpKeepAliveTime);

        foreach (var seconds in new[] { -1d, 0d, 0.5d, 32768d })
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => options.TcpKeepAliveTime = TimeSpan.FromSeconds(seconds));
        }

        _ = Assert.Throws<ArgumentException>(() => options.TcpKeepAliveTime = TimeSpan.FromSeconds(1.5));
        Assert.Equal(TimeSpan.FromSeconds(30), options.TcpKeepAliveTime);

        foreach (var value in new TimeSpan?[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(32767), null })
        {
            options.TcpKeepAliveTime = value;
            Assert.Equal(value, options.TcpKeepAliveTime);
        }
    }

    [Fact]
    public void ConnectionLimits_ValidateTheValues()
    {
        var options = new TdsServerOptions();
        Assert.Equal(TimeSpan.FromSeconds(30), options.LoginTimeout);
        Assert.Equal(TdsServerOptions.DefaultLoginTimeout, options.LoginTimeout);
        Assert.Null(options.MaxConcurrentConnections);
        Assert.Equal(TdsServerOptions.DefaultMaxMarsSessions, options.MaxMarsSessions);

        foreach (var value in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1), TimeSpan.FromDays(30) })
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => options.LoginTimeout = value);
        }

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxConcurrentConnections = 0);
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxMarsSessions = 0);

        options.LoginTimeout = Timeout.InfiniteTimeSpan;
        Assert.Equal(Timeout.InfiniteTimeSpan, options.LoginTimeout);
        options.MaxConcurrentConnections = 1;
        Assert.Equal(1, options.MaxConcurrentConnections);
        options.MaxConcurrentConnections = null;
        Assert.Null(options.MaxConcurrentConnections);
        options.MaxMarsSessions = 1;
        Assert.Equal(1, options.MaxMarsSessions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_ClientThatDoesNotLogIn_IsDisconnectedAfterTheLoginTimeout(bool hosted, bool sendPreLogin)
    {
        // Without PRELOGIN, nothing tells the client that the server started to measure the time, so the server uses the real clock
        var timeProvider = new FakeTimeProvider();
        var options = sendPreLogin ? new TdsServerOptions { TimeProvider = timeProvider } : new TdsServerOptions { LoginTimeout = TimeSpan.FromMilliseconds(500) };
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        var stream = client.GetStream();
        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        if (sendPreLogin)
        {
            await stream.WriteAsync(RawTdsConnection.CreateTdsMessage(0x12, [0x01, 0x00, 0x06, 0x00, 0x01, 0xFF, 0x02]), cancellationTokenSource.Token);
            _ = await RawTdsClient.ReadTdsMessageAsync(stream, cancellationTokenSource.Token);
            timeProvider.Advance(TdsServerOptions.DefaultLoginTimeout);
        }

        // The client stalls: the server closes the connection
        Assert.Equal(0, await ReadUntilClosedAsync(stream, cancellationTokenSource.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_SlowAuthenticationHandler_IsCanceledAfterTheLoginTimeout(bool hosted)
    {
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeProvider = new FakeTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions { TimeProvider = timeProvider },
            async (context, cancellationToken) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult();
                    throw;
                }

                return TdsAuthenticationResult.Success("master");
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        using var client = await RawTdsConnection.ConnectAsync(server.Port);
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());

        // The clock of the server only moves here, so the timeout cannot elapse before the handler starts
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        timeProvider.Advance(TdsServerOptions.DefaultLoginTimeout);
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _ = await Assert.ThrowsAnyAsync<IOException>(() => client.ReadMessageAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_ClientThatDisconnectsDuringTheAuthentication_CancelsTheAuthenticationHandler(bool hosted, bool reset)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions { LoginTimeout = Timeout.InfiniteTimeSpan },
            async (context, cancellationToken) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult();
                    throw;
                }

                return TdsAuthenticationResult.Success("master");
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        using (var client = await RawTdsConnection.ConnectAsync(server.Port))
        {
            await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            if (reset)
            {
                client.Reset();
            }
        }

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_AuthenticationHandlerThatIgnoresItsToken_TheConnectionClosesAfterTheLoginTimeout(bool hosted)
    {
        var timeProvider = new FakeTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var itemDisposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new ConnectionClosedRecorder();
        recorder.Options.TimeProvider = timeProvider;
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            recorder.Options,
            async (context, cancellationToken) =>
            {
                context.Items["item"] = new DisposeRecorder(itemDisposed);
                started.TrySetResult();

                // The handler ignores its cancellation token
                await release.Task;
                Assert.False(itemDisposed.Task.IsCompleted);
                return TdsAuthenticationResult.Success("master", CreateUserContext("late"));
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        try
        {
            using var client = await RawTdsConnection.ConnectAsync(server.Port);
            await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());

            // The clock of the server only moves here, so the timeout cannot elapse before the handler starts
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            timeProvider.Advance(TdsServerOptions.DefaultLoginTimeout);

            // The connection closes while the handler is still running, and its items live until it returns
            _ = await Assert.ThrowsAnyAsync<IOException>(() => client.ReadMessageAsync());
            Assert.False(itemDisposed.Task.IsCompleted);
            Assert.Empty(recorder.Events);
        }
        finally
        {
            release.TrySetResult();
        }

        await itemDisposed.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // The handler accepted the login, so it may hold resources for the connection
        Assert.Equal("late", (await recorder.ReadClosedAsync()).UserContext?.FindFirst(ClaimTypes.NameIdentifier)?.Value);
    }

    [Fact]
    public async Task RawClient_ClientThatSendsDataDuringTheAuthentication_CancelsTheAuthenticationHandler()
    {
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions { LoginTimeout = Timeout.InfiniteTimeSpan },
            async (context, cancellationToken) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult();
                    throw;
                }

                return TdsAuthenticationResult.Success("master");
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        // A client that sends a byte, then disconnects, must not leave the handler running
        using var client = await RawTdsConnection.ConnectAsync(server.Port);
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await client.SendAsync([0x01]);
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _ = await Assert.ThrowsAnyAsync<IOException>(() => client.ReadMessageAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_Mars_ClosingSessionsWhoseRequestsIgnoreTheirCancellation_IsLimited(bool hosted, bool hasQueuedRequest)
    {
        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        using var started = new SemaphoreSlim(0);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions { MaxMarsSessions = 1 },
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            async (context, cancellationToken) =>
            {
                started.Release();

                // The handler ignores its cancellation token
                await release.Task;
                return CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!);
            });

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        try
        {
            ushort sessionId = 0;
            for (; sessionId < TdsConnectionProcessor.MaxAbandonedRequests; sessionId++)
            {
                // Closing the session abandons its request, and frees its slot
                await client.SendSmpAsync(Syn, sessionId, sequenceNumber: 0, window: 4);
                await client.SendSmpAsync(Data, sessionId, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("canceled")));
                Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)));
                if (hasQueuedRequest)
                {
                    // The session waits for the running request to serve this one, instead of noticing that it is closed
                    await client.SendSmpAsync(Data, sessionId, sequenceNumber: 2, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("queued")));
                }

                await client.SendSmpAsync(Fin, sessionId, sequenceNumber: hasQueuedRequest ? 2u : 1u, window: 4);
                Assert.Equal((Fin, sessionId), await ReadFinAsync());
            }

            // The connection does not open the next session until a canceled request completes
            await client.SendSmpAsync(Syn, sessionId, sequenceNumber: 0, window: 4);
            await client.SendSmpAsync(Data, sessionId, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("next")));
            Assert.False(await started.WaitAsync(TimeSpan.FromMilliseconds(500)));

            release.SetResult();
            Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)));
            while (true)
            {
                var response = await client.ReadSmpAsync();
                if (response.Flags is Data)
                {
                    Assert.Equal(sessionId, response.SessionId);
                    Assert.True(ContainsUtf16(response.Data, "next"));
                    break;
                }
            }
        }
        finally
        {
            release.TrySetResult();
        }

        async Task<(byte Flags, ushort SessionId)> ReadFinAsync()
        {
            while (true)
            {
                var packet = await client.ReadSmpAsync();
                if (packet.Flags is Fin)
                {
                    return (packet.Flags, packet.SessionId);
                }
            }
        }
    }

    private sealed class DisposeRecorder(TaskCompletionSource disposed) : IDisposable
    {
        public void Dispose() => disposed.TrySetResult();
    }

    [Fact]
    public async Task RawClient_SlowAuthenticationHandler_TheClientLogsInAndSendsRequests()
    {
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            async (context, cancellationToken) =>
            {
                // The server watches the connection while the handler runs, and stops when it returns
                await Task.Delay(200, cancellationToken);
                return TdsAuthenticationResult.Success("master");
            },
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!)));

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("first"));
        Assert.True(ContainsUtf16((await client.ReadMessageAsync()).Payload, "first"));
    }

    [Fact]
    public async Task TdsServer_MaxConcurrentConnections_ClosesTheConnectionsBeyondTheLimit()
    {
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions { MaxConcurrentConnections = 1 },
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        using (var first = await RawTdsConnection.LoginAsync(server.Port))
        {
            using var second = new TcpClient();
            using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await second.ConnectAsync(IPAddress.Loopback, server.Port, cancellationTokenSource.Token);
                Assert.Equal(0, await ReadUntilClosedAsync(second.GetStream(), cancellationTokenSource.Token));
            }
            catch (SocketException)
            {
                // On Linux, the reset can reach the client before its connection completes
            }

            // The first connection still works
            await first.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
            _ = await first.ReadMessageAsync();
        }

        // Once the first connection closes, the server accepts a new one
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            try
            {
                using var third = await RawTdsConnection.LoginAsync(server.Port);
                break;
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                await Task.Delay(50, timeout.Token);
            }
        }
    }

    [Fact]
    public async Task TdsServer_ClientsThatResetTheirConnectionBeforeItIsAccepted_DoNotStopTheServer()
    {
        // On Windows, accepting a connection that the client reset while it was in the backlog fails
        var logger = new CollectingLogger();
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()),
            logger);

        // The clients have their own threads: on the ones of the thread pool, they prevent the server from closing the connections it
        // accepted, until the process has too many open files. The number of connections is limited for the same reason.
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var clients = Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(() =>
        {
            for (var i = 0; i < 1000 && stopwatch.Elapsed < TimeSpan.FromSeconds(2); i++)
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    socket.Connect(IPAddress.Loopback, server.Port);
                    socket.LingerState = new LingerOption(enable: true, seconds: 0);
                }
                catch (SocketException)
                {
                }
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        await Task.WhenAll(clients);

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
        _ = await client.ReadMessageAsync();
        Assert.DoesNotContain(logger.Entries, entry => entry.Contains("Failed to accept", StringComparison.Ordinal));
    }

    [Fact]
    public void TdsServer_RetryDelay_GrowsUpToOneSecond()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(10), TdsServer.GetRetryDelay(1));
        Assert.Equal(TimeSpan.FromMilliseconds(20), TdsServer.GetRetryDelay(2));
        Assert.Equal(TimeSpan.FromMilliseconds(640), TdsServer.GetRetryDelay(7));
        Assert.Equal(TimeSpan.FromSeconds(1), TdsServer.GetRetryDelay(8));
        Assert.Equal(TimeSpan.FromSeconds(1), TdsServer.GetRetryDelay(int.MaxValue));
    }

    [Theory]
    [InlineData(false, new uint[] { 5 })]
    [InlineData(false, new uint[] { 1, 1 })]
    [InlineData(true, new uint[] { 5 })]
    [InlineData(true, new uint[] { 1, 1 })]
    public async Task RawClient_Mars_DataOutsideTheReceiveWindow_ClosesTheConnection(bool hosted, uint[] sequenceNumbers)
    {
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        await client.SendSmpAsync(0x01, sessionId: 0, sequenceNumber: 0, window: 4);
        foreach (var sequenceNumber in sequenceNumbers)
        {
            await client.SendSmpAsync(0x08, sessionId: 0, sequenceNumber, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1")));
        }

        // A packet the server accepted may be answered before the connection closes
        _ = await Assert.ThrowsAnyAsync<IOException>(async () =>
        {
            while (true)
            {
                _ = await client.ReadSmpAsync();
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_Mars_TooManySessions_ClosesTheConnection(bool hosted)
    {
        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions { MaxMarsSessions = 2 },
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!)));

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Syn, sessionId: 1, sequenceNumber: 0, window: 4);

        // A closed session leaves room for another one
        await client.SendSmpAsync(Fin, sessionId: 0, sequenceNumber: 0, window: 4);
        Assert.Equal(Fin, (await client.ReadSmpAsync()).Flags);
        await client.SendSmpAsync(Syn, sessionId: 2, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Data, sessionId: 2, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("third")));
        var response = await client.ReadSmpAsync();
        Assert.Equal((Data, (ushort)2), (response.Flags, response.SessionId));
        Assert.True(ContainsUtf16(response.Data, "third"));

        await client.SendSmpAsync(Syn, sessionId: 3, sequenceNumber: 0, window: 4);
        _ = await Assert.ThrowsAnyAsync<IOException>(async () =>
        {
            while (true)
            {
                _ = await client.ReadSmpAsync();
            }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_Attention_TheRequestsThatIgnoreTheirCancellationAreLimited(bool hosted, bool mars)
    {
        using var started = new SemaphoreSlim(0);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            async (context, cancellationToken) =>
            {
                started.Release();

                // The handler ignores its cancellation token
                await release.Task;
                return CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!);
            });

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars);
        var sequenceNumber = 0u;
        if (mars)
        {
            await client.SendSmpAsync(0x01, sessionId: 0, sequenceNumber: 0, window: 4);
        }

        try
        {
            for (var i = 0; i < TdsConnectionProcessor.MaxAbandonedRequests; i++)
            {
                await SendAsync(0x01, RawTdsConnection.CreateSqlBatch("canceled"));
                Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)));

                // The attention is acknowledged at once, while the handler keeps running
                await SendAsync(0x06, []);
                var acknowledgment = await ReadAsync();
                Assert.Equal(0x0020, BinaryPrimitives.ReadUInt16LittleEndian(acknowledgment.AsSpan(1)));
            }

            // The connection does not read the next request until a canceled one completes
            await SendAsync(0x01, RawTdsConnection.CreateSqlBatch("next"));
            Assert.False(await started.WaitAsync(TimeSpan.FromMilliseconds(500)));

            release.SetResult();
            Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.True(ContainsUtf16(await ReadAsync(), "next"));
        }
        finally
        {
            release.TrySetResult();
        }

        async Task SendAsync(byte type, byte[] payload)
        {
            if (mars)
            {
                await client.SendSmpAsync(0x08, sessionId: 0, ++sequenceNumber, window: 4 + sequenceNumber, RawTdsConnection.CreateTdsMessage(type, payload));
            }
            else
            {
                await client.SendMessageAsync(type, payload);
            }
        }

        async Task<byte[]> ReadAsync()
        {
            if (!mars)
            {
                return (await client.ReadMessageAsync()).Payload;
            }

            while (true)
            {
                var smp = await client.ReadSmpAsync();
                if (smp.Flags is 0x08)
                {
                    return smp.Data[8..];
                }
            }
        }
    }

    /// <summary>Reads until the server closes the connection, and returns the result of the last read, 0.</summary>
    private static async Task<int> ReadUntilClosedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken);
                if (read is 0)
                {
                    return 0;
                }
            }
        }
        catch (IOException)
        {
            // A reset
            return 0;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(45)]
    [InlineData(32767)]
    public void TcpKeepAlive_Configure_SetsTheSocketOptions(int? seconds)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var logger = new CollectingLogger();
        TdsTcpKeepAlive.Configure(socket, seconds is { } value ? TimeSpan.FromSeconds(value) : null, logger);

        Assert.Empty(logger.Entries);
        AssertKeepAlive(socket, seconds);

        socket.Dispose();
        TdsTcpKeepAlive.Configure(socket, TimeSpan.FromSeconds(30), logger);
        Assert.Single(logger.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(45)]
    public async Task TcpKeepAlive_Hosted_ConfiguresTheSocketOfTheConnection(int? seconds)
    {
        Socket? socket = null;
        var recorder = new ConnectionClosedRecorder();
        recorder.Options.TcpKeepAliveTime = seconds is { } value ? TimeSpan.FromSeconds(value) : null;
        await using var server = await ConnectionServer.StartAsync(hosted: true, recorder.Options, recorder.AuthenticateAsync, recorder.QueryAsync, onConnected: s => socket = s);
        using var client = await RawTdsConnection.LoginAsync(server.Port);

        Assert.NotNull(socket);
        AssertKeepAlive(socket, seconds);
    }

    private static void AssertKeepAlive(Socket socket, int? seconds)
    {
        Assert.Equal(seconds is not null, (int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive)! != 0);
        if (seconds is not null)
        {
            Assert.Equal(seconds.Value, (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime)!);
            Assert.Equal(1, (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval)!);
            Assert.Equal(10, (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount)!);
        }
    }

    [Fact]
    public async Task Documentation_StreamedRows()
    {
        #region TdsServer_StreamedRows
        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            var result = new TdsQueryResult();
            var measures = new TdsResultSet { StreamedRows = ReadMeasuresAsync(result, cancellationToken) };
            measures.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32, isNullable: false));
            measures.Columns.Add(new TdsColumn("Sensor", TdsColumnType.NVarChar) { MaxLength = 50 });
            measures.Columns.Add(new TdsColumn("Value", TdsColumnType.Decimal) { Scale = 2 });
            result.ResultSets.Add(measures);
            return ValueTask.FromResult(result);
        };

        // Runs once the query handler returned, at the pace the client reads the rows
        static async IAsyncEnumerable<IReadOnlyList<object?>> ReadMeasuresAsync(TdsQueryResult result, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var count = 0;
            for (; count < 10_000; count++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return [count, $"sensor-{count % 10}", count / 4m];
            }

            // Sent after the rows
            result.RecordsAffected = count;
            await Task.CompletedTask;
        }
        #endregion

        await using var connection = await OpenConnectionAsync(query);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM measures";
        await using var reader = await command.ExecuteReaderAsync();
        for (var i = 0; i < 10_000; i++)
        {
            Assert.True(await reader.ReadAsync());
            Assert.Equal((i, $"sensor-{i % 10}", i / 4m), (reader.GetInt32(0), reader.GetString(1), reader.GetDecimal(2)));
        }

        Assert.False(await reader.ReadAsync());
        await reader.CloseAsync();
        Assert.Equal(10_000, reader.RecordsAffected);
    }

    [Fact]
    public async Task Documentation_StreamedResultSets()
    {
        using var dataSet = new DataSet();
        var customers = dataSet.Tables.Add("Customers");
        customers.Columns.Add("Id", typeof(int));
        customers.Columns.Add("Name", typeof(string));
        customers.Rows.Add(1, "Alice");
        customers.Rows.Add(2, "Bob");
        var orders = dataSet.Tables.Add("Orders");
        orders.Columns.Add("Id", typeof(long));
        orders.Columns.Add("Amount", typeof(decimal));
        orders.Columns.Add("Date", typeof(DateTime));
        orders.Rows.Add(10L, 12.5m, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Unspecified));
        Func<CancellationToken, Task<DbDataReader>> executeReaderAsync = cancellationToken => Task.FromResult<DbDataReader>(dataSet.CreateDataReader());

        #region TdsServer_StreamedResultSets
        // executeReaderAsync runs the query on another server, and returns a DbDataReader, such as a SqlDataReader
        TdsQueryDelegate query = (context, cancellationToken) =>
        {
            var result = new TdsQueryResult { StreamedResultSets = ReadResultSetsAsync(executeReaderAsync, cancellationToken) };
            return ValueTask.FromResult(result);
        };

        // Runs once the query handler returned. The next result set is requested once the rows of the previous one are sent.
        static async IAsyncEnumerable<TdsResultSet> ReadResultSetsAsync(Func<CancellationToken, Task<DbDataReader>> executeReaderAsync, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await using var reader = await executeReaderAsync(cancellationToken);
            do
            {
                // The columns of a result set are only known once the reader moved to it
                var resultSet = new TdsResultSet { StreamedRows = ReadRowsAsync(reader, cancellationToken) };
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var columnType = Type.GetTypeCode(reader.GetFieldType(i)) switch
                    {
                        TypeCode.Int32 => TdsColumnType.Int32,
                        TypeCode.Int64 => TdsColumnType.Int64,
                        TypeCode.Decimal => TdsColumnType.Decimal,
                        TypeCode.DateTime => TdsColumnType.DateTime2,
                        _ => TdsColumnType.NVarChar,
                    };
                    resultSet.Columns.Add(new TdsColumn(reader.GetName(i), columnType) { Scale = columnType is TdsColumnType.Decimal ? 2 : null });
                }

                yield return resultSet;
            }
            while (await reader.NextResultAsync(cancellationToken));
        }

        static async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync(DbDataReader reader, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var values = new object?[reader.FieldCount];
            while (await reader.ReadAsync(cancellationToken))
            {
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                yield return values;
            }
        }
        #endregion

        await using var connection = await OpenConnectionAsync(query);
        await using var command = connection.CreateCommand();
        command.CommandText = "EXEC dbo.GetCustomersAndOrders";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.Equal(["Id", "Name"], Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));
        Assert.True(await reader.ReadAsync());
        Assert.Equal((1, "Alice"), (reader.GetInt32(0), reader.GetString(1)));
        Assert.True(await reader.ReadAsync());
        Assert.Equal((2, "Bob"), (reader.GetInt32(0), reader.GetString(1)));
        Assert.False(await reader.ReadAsync());

        Assert.True(await reader.NextResultAsync());
        Assert.Equal(["Id", "Amount", "Date"], Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));
        Assert.True(await reader.ReadAsync());
        Assert.Equal((10L, 12.5m, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Unspecified)), (reader.GetInt64(0), reader.GetDecimal(1), reader.GetDateTime(2)));
        Assert.False(await reader.ReadAsync());
        Assert.False(await reader.NextResultAsync());
    }

    [Fact]
    public async Task StreamedResultSets_AreRequestedOnceThePreviousOneIsSent()
    {
        var events = new ConcurrentQueue<string>();
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            var result = new TdsQueryResult();
            result.ResultSets.Add(CreateResultSet("first", rowCount: 1));
            result.StreamedResultSets = ReadResultSetsAsync();
            return ValueTask.FromResult(result);

            async IAsyncEnumerable<TdsResultSet> ReadResultSetsAsync()
            {
                // The number of result sets is decided while they are sent
                for (var i = 2; i <= 4; i++)
                {
                    await Task.Yield();
                    events.Enqueue($"result set {i}");
                    var resultSet = CreateResultSet(string.Create(CultureInfo.InvariantCulture, $"column{i}"), rowCount: 0);
                    resultSet.StreamedRows = ReadRowsAsync(i);
                    yield return resultSet;
                }

                result.RecordsAffected = 42;
                events.Enqueue("end");
            }

            async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync(int resultSetIndex)
            {
                for (var i = 0; i < resultSetIndex; i++)
                {
                    await Task.Yield();
                    yield return [i];
                }

                events.Enqueue($"rows {resultSetIndex}");
            }
        });

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        await using var reader = await command.ExecuteReaderAsync();
        var resultSets = new List<(string Column, int RowCount)>();
        do
        {
            var rowCount = 0;
            while (await reader.ReadAsync())
            {
                Assert.Equal(rowCount, reader.GetInt32(0));
                rowCount++;
            }

            resultSets.Add((reader.GetName(0), rowCount));
        }
        while (await reader.NextResultAsync());

        await reader.CloseAsync();
        Assert.Equal([("first", 1), ("column2", 2), ("column3", 3), ("column4", 4)], resultSets);
        Assert.Equal(["result set 2", "rows 2", "result set 3", "rows 3", "result set 4", "rows 4", "end"], events);
        Assert.Equal(42, reader.RecordsAffected);

        static TdsResultSet CreateResultSet(string columnName, int rowCount)
        {
            var resultSet = new TdsResultSet();
            resultSet.Columns.Add(new TdsColumn(columnName, TdsColumnType.Int32, isNullable: false));
            for (var i = 0; i < rowCount; i++)
            {
                resultSet.Rows.Add([i]);
            }

            return resultSet;
        }
    }

    [Fact]
    public async Task StreamedResultSets_Empty_SendsNoResultSet()
    {
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            var result = new TdsQueryResult { StreamedResultSets = AsyncEnumerable.Empty<TdsResultSet>() };
            return ValueTask.FromResult(result);
        });

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.Equal(0, reader.FieldCount);
            Assert.False(await reader.NextResultAsync());
        }

        Assert.Equal(-1, await command.ExecuteNonQueryAsync());
    }

    [Theory]
    [InlineData("error", 208)]
    [InlineData("exception", 50002)]
    [InlineData("dispose", 50002)]
    public async Task StreamedResultSets_Failure_EndsTheResponseWithAnError(string failure, int expectedNumber)
    {
        var isDisposed = false;
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            var result = new TdsQueryResult();
            result.StreamedResultSets = ReadResultSetsAsync();
            return ValueTask.FromResult(result);

            async IAsyncEnumerable<TdsResultSet> ReadResultSetsAsync()
            {
                try
                {
                    var resultSet = new TdsResultSet();
                    resultSet.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32, isNullable: false));
                    resultSet.Rows.Add([1]);
                    yield return resultSet;

                    await Task.Yield();
                    switch (failure)
                    {
                        case "error":
                            result.Error = new TdsQueryError { Number = 208, Class = 16, Message = "Invalid object name 'missing'." };
                            yield break;

                        case "exception":
                            throw new InvalidOperationException("The source failed");
                    }
                }
                finally
                {
                    isDisposed = true;
                    if (failure is "dispose")
                    {
#pragma warning disable MA0072 // The disposal of the iterator fails, as when closing the source of the result sets fails
                        throw new InvalidOperationException("The source failed to close");
#pragma warning restore MA0072
                    }
                }
            }
        });

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        var exception = await Assert.ThrowsAsync<SqlException>(async () =>
        {
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1, reader.GetInt32(0));
            Assert.False(await reader.ReadAsync());
            await reader.NextResultAsync();
        });

        Assert.Equal(expectedNumber, exception.Number);
        Assert.True(isDisposed);
    }

    [Theory]
    [InlineData(false, "Optional", false)]
    [InlineData(false, "Optional", true)]
    [InlineData(false, "True", false)]
    [InlineData(false, "True", true)]
    [InlineData(true, "Optional", false)]
    [InlineData(true, "Optional", true)]
    public async Task StreamedRows_AreSentBeforeTheNextOneIsProduced(bool hosted, string encrypt, bool mars)
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var options = new TdsServerOptions();
        if (!hosted)
        {
            options.TlsPfxPath = tlsCertificateFiles.PfxPath;
            options.TlsPfxPassword = tlsCertificateFiles.PfxPassword;
        }

        using var readRows = new SemaphoreSlim(0);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateStreamedResult(ReadRowsAsync(cancellationToken), new TdsColumn("Value", TdsColumnType.Int32), new TdsColumn("Text", TdsColumnType.NVarChar))));

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            for (var i = 0; i < 5; i++)
            {
                // The first rows do not fill a packet, the last ones span several packets
                yield return [i, new string('a', i * 5000)];
                await readRows.WaitAsync(cancellationToken);
            }
        }

        await using var connection = new SqlConnection(CreateConnectionString(server.Port, encrypt: encrypt, connectTimeout: 30) + (mars ? ";MultipleActiveResultSets=True" : ""));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT";
        await using var reader = await command.ExecuteReaderAsync();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(await reader.ReadAsync());
            Assert.Equal(i, reader.GetInt32(0));
            Assert.Equal(new string('a', i * 5000), reader.GetString(1));
            readRows.Release();
        }

        Assert.False(await reader.ReadAsync());
    }

    [Theory]
    [InlineData(512, false)]
    [InlineData(512, true)]
    [InlineData(4096, false)]
    [InlineData(4096, true)]
    [InlineData(8000, false)]
    [InlineData(8000, true)]
    public async Task StreamedRows_AllColumnTypes_AreReadAsTheBufferedOnes(int packetSize, bool asynchronous)
    {
        var (bufferedResultSet, _) = CreateResultSetWithAllDataTypes();
        var row = bufferedResultSet.Rows[0];
        var nulls = new object?[row.Count];
        var columns = bufferedResultSet.Columns.Select(column => new TdsColumn(column.Name, column.ColumnType) { Scale = 10, MaxLength = column.ColumnType is TdsColumnType.Char or TdsColumnType.NChar ? 10 : null }).Append(new TdsColumn("Long", TdsColumnType.NVarChar)).Append(new TdsColumn("LongBinary", TdsColumnType.Binary)).ToArray();
        var rows = Enumerable.Range(0, 300).Select(i => (IReadOnlyList<object?>)[.. i % 3 == 0 ? nulls : row, new string((char)('a' + (i % 26)), i * 37), new byte[i * 11]]).ToArray();

        var bufferedResult = new TdsQueryResult();
        var resultSet = new TdsResultSet();
        foreach (var column in columns)
        {
            resultSet.Columns.Add(column);
        }

        foreach (var value in rows)
        {
            resultSet.Rows.Add(value);
        }

        bufferedResult.ResultSets.Add(resultSet);

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
        {
            var i = 0;
            foreach (var value in rows)
            {
                if (asynchronous)
                {
                    await Task.Yield();
                    if (i++ % 50 == 0)
                    {
                        // Long enough to send a packet that is not full
                        await Task.Delay(50);
                    }
                }

                yield return value;
            }
        }

        var options = new TdsServerOptions { PacketSize = packetSize };
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(context.CommandText == "buffered" ? bufferedResult : CreateStreamedResult(ReadRowsAsync(), columns)));
        await using var connection = new SqlConnection(CreateConnectionString(server.Port));
        await connection.OpenAsync();

        Assert.Equal(await ReadAsync(buffered: true), await ReadAsync(buffered: false));

        async Task<List<string>> ReadAsync(bool buffered)
        {
            await using var command = connection.CreateCommand();
            if (buffered)
            {
                command.CommandText = "buffered";
            }
            else
            {
                command.CommandText = "streamed";
            }

            await using var reader = await command.ExecuteReaderAsync();
            var result = new List<string>();
            while (await reader.ReadAsync())
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var value = reader.GetValue(i);
                    result.Add($"{reader.GetName(i)} {value.GetType()} {(value is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(value, CultureInfo.InvariantCulture))}");
                }
            }

            return result;
        }
    }

    [Fact]
    public async Task StreamedRows_BetweenOtherResults_WithTrailer()
    {
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            var result = new TdsQueryResult();
            result.InfoMessages.Add("message");
            result.ResultSets.Add(Assert.Single(CreateScalarResultSet(TdsColumnType.Int32, 1).ResultSets));
            result.ResultSets.Add(CreateStreamedResultSet(ReadRowsAsync(), new TdsColumn("Value", TdsColumnType.Int32)));
            result.ResultSets.Add(CreateStreamedResultSet(AsyncEnumerable.Empty<IReadOnlyList<object?>>(), new TdsColumn("Value", TdsColumnType.Int32)));
            result.ResultSets.Add(Assert.Single(CreateScalarResultSet(TdsColumnType.Int32, 3).ResultSets));
            return ValueTask.FromResult(result);

            async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
            {
                // The same row is reused
                var row = new object?[1];
                for (var i = 0; i < 1000; i++)
                {
                    await Task.Yield();
                    row[0] = i;
                    yield return row;
                }

                result.ReturnValue = 12;
                result.RecordsAffected = 1000;
                result.OutputParameters.Add(new TdsOutputParameter("@id", TdsColumnType.Int32, 42));
            }
        });

        var messages = new List<string>();
        connection.InfoMessage += (sender, e) => messages.Add(e.Message);
        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "procedure";
        var id = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Direction = ParameterDirection.Output });
        var returnValue = command.Parameters.Add(new SqlParameter("@return", SqlDbType.Int) { Direction = ParameterDirection.ReturnValue });
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<int[]>();
        do
        {
            var resultSet = new List<int>();
            while (await reader.ReadAsync())
            {
                resultSet.Add(reader.GetInt32(0));
            }

            values.Add([.. resultSet]);
        }
        while (await reader.NextResultAsync());
        await reader.CloseAsync();

        Assert.HasCount(4, values);
        Assert.Equal([1], values[0]);
        Assert.Equal(Enumerable.Range(0, 1000), values[1]);
        Assert.Empty(values[2]);
        Assert.Equal([3], values[3]);
        Assert.Equal(["message"], messages);
        Assert.Equal((1000, 42, 12), (reader.RecordsAffected, (int)id.Value, (int)returnValue.Value));
    }

    [Theory]
    [InlineData("throws", 50002)]
    [InlineData("throws after a pause", 50002)]
    [InlineData("throws in finally", 50002)]
    [InlineData("throws on dispose", 50002)]
    [InlineData("cancels itself", 50002)]
    [InlineData("sets an error", 208)]
    [InlineData("invalid value", 50005)]
    [InlineData("too many decimals", 50005)]
    [InlineData("too long", 50005)]
    [InlineData("invalid output parameter", 50005)]
    public async Task StreamedRows_Error_FollowsTheRows_AndTheConnectionStaysUsable(string scenario, int expectedError)
    {
        var isDisposed = false;
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            if (context.CommandText == "next")
                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 42));

            var result = new TdsQueryResult();
            result.ResultSets.Add(CreateStreamedResultSet(
                scenario == "throws on dispose" ? new AsyncEnumerableThatThrows(ReadRowsAsync()) : ReadRowsAsync(),
                new TdsColumn("Value", TdsColumnType.Int32),
                new TdsColumn("Decimal", TdsColumnType.Decimal) { Scale = 2 },
                new TdsColumn("Text", TdsColumnType.NVarChar) { MaxLength = 10 },
                new TdsColumn("Long", TdsColumnType.NVarChar)));
            return ValueTask.FromResult(result);

            async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
            {
                try
                {
                    for (var i = 0; i < 200; i++)
                    {
                        yield return [i, 1.500m, "0123456789", new string('a', i)];
                    }

                    switch (scenario)
                    {
                        case "throws":
                            throw new InvalidOperationException("streamed");

                        case "throws after a pause":
                            await Task.Delay(100, CancellationToken.None);
                            throw new InvalidOperationException("streamed");

                        case "cancels itself":
                            throw new OperationCanceledException();

                        case "sets an error":
                            result.Error = new TdsQueryError { Number = 208, Class = 16, Message = "Invalid object name." };
                            yield break;

                        case "invalid output parameter":
                            result.OutputParameters.Add(new TdsOutputParameter("@id", TdsColumnType.Int32, "a"));
                            yield break;

                        case "invalid value":
                            yield return [200, 1m, "", "", 0];
                            yield return ["a", 1m, "", ""];
                            break;

                        case "too many decimals":
                            yield return [200, 1.501m, "", ""];
                            break;

                        case "too long":
                            yield return [200, 1m, "01234567890", new string('a', 100_000)];
                            break;
                    }
                }
                finally
                {
                    isDisposed = true;
                    ThrowIf(scenario == "throws in finally");
                }
            }
        });

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "stream";
            await using var reader = await command.ExecuteReaderAsync();
            for (var i = 0; i < 200; i++)
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal(i, reader.GetInt32(0));
                Assert.Equal(1.5m, reader.GetDecimal(1));
            }

            var exception = await Assert.ThrowsAsync<SqlException>(async () =>
            {
                while (await reader.ReadAsync())
                {
                }

                await reader.NextResultAsync();
            });
            Assert.Equal(expectedError, exception.Number);
        }

        Assert.True(isDisposed);
        await using var nextCommand = connection.CreateCommand();
        nextCommand.CommandText = "next";
        Assert.Equal(42, await nextCommand.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData("no scale", 50005)]
    [InlineData("both rows", 50005)]
    [InlineData("error", 208)]
    [InlineData("enumerable throws", 50002)]
    public async Task StreamedRows_InvalidResult_ReturnsAnError_WithoutEnumerating(string scenario, int expectedError)
    {
        var isEnumerated = false;
        await using var connection = await OpenConnectionAsync((context, cancellationToken) =>
        {
            if (context.CommandText == "next")
                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 42));

            var result = new TdsQueryResult();
            var resultSet = CreateStreamedResultSet(scenario == "enumerable throws" ? new AsyncEnumerableThatThrows(rows: null) : ReadRowsAsync(), new TdsColumn("Value", scenario == "no scale" ? TdsColumnType.Decimal : TdsColumnType.Int32));
            if (scenario == "both rows")
            {
                resultSet.Rows.Add([1]);
            }

            if (scenario == "error")
            {
                result.Error = new TdsQueryError { Number = 208, Class = 16, Message = "Invalid object name." };
            }

            result.ResultSets.Add(resultSet);
            return ValueTask.FromResult(result);
        });

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
        {
            isEnumerated = true;
            await Task.CompletedTask;
            yield break;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "stream";
        var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(expectedError, exception.Number);
        Assert.False(isEnumerated);

        command.CommandText = "next";
        Assert.Equal(42, await command.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task StreamedRows_Cancel_StopsTheRows_AndTheConnectionStaysUsable(bool hosted, bool mars, bool slow)
    {
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(context.CommandText == "next" ? CreateScalarResultSet(TdsColumnType.Int32, 42) : CreateStreamedResult(ReadRowsAsync(cancellationToken), new TdsColumn("Value", TdsColumnType.Int32), new TdsColumn("Text", TdsColumnType.NVarChar))));

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            try
            {
                // Endless, and ignores its cancellation token when it is not slow
                for (var i = 0; ; i++)
                {
                    yield return [i, new string('a', i % 9000)];
                    if (slow && i == 50)
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }
                }
            }
            finally
            {
                disposed.TrySetResult();
            }
        }

        await using var connection = new SqlConnection(CreateConnectionString(server.Port, connectTimeout: 30) + (mars ? ";MultipleActiveResultSets=True" : ""));
        await connection.OpenAsync();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "stream";
            await using var reader = await command.ExecuteReaderAsync();
            for (var i = 0; i < 50; i++)
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal((i, i), (reader.GetInt32(0), reader.GetString(1).Length));
            }

            command.Cancel();
            await Assert.ThrowsAsync<SqlException>(async () =>
            {
                while (await reader.ReadAsync())
                {
                }
            });
        }

        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await using var nextCommand = connection.CreateCommand();
        nextCommand.CommandText = "next";
        Assert.Equal(42, await nextCommand.ExecuteScalarAsync());
    }

    [Fact]
    public async Task StreamedRows_Cancel_RowsThatIgnoreTheCancellation_DoNotDelayTheAcknowledgment()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = await OpenConnectionAsync((context, cancellationToken) => ValueTask.FromResult(context.CommandText == "next" ? CreateScalarResultSet(TdsColumnType.Int32, 42) : CreateStreamedResult(ReadRowsAsync(), new TdsColumn("Value", TdsColumnType.Int32))));

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
        {
            try
            {
                yield return [1];
                await release.Task;
                yield return [2];
            }
            finally
            {
                disposed.TrySetResult();
            }
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "stream";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            command.Cancel();
            await Assert.ThrowsAsync<SqlException>(() => reader.ReadAsync());
        }

        Assert.False(disposed.Task.IsCompleted);
        await using var nextCommand = connection.CreateCommand();
        nextCommand.CommandText = "next";
        Assert.Equal(42, await nextCommand.ExecuteScalarAsync());

        // The row produced after the acknowledgment is not sent in the middle of the next response
        release.SetResult();
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(42, await nextCommand.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_Attention_InterruptsTheResponseBeingSent(bool streamed)
    {
        // More than the buffers of the sockets hold, so the server is sending when it receives the attention
        const int RowCount = 100_000;
        const int RowLength = 1 + 2 + 2000;
        var rows = Enumerable.Repeat((IReadOnlyList<object?>)[new string('a', 1000)], RowCount);
        var column = new TdsColumn("Value", TdsColumnType.NVarChar) { MaxLength = 1000 };
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                var result = new TdsQueryResult();
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(column);
                if (streamed)
                {
                    resultSet.StreamedRows = rows.ToAsyncEnumerable();
                }
                else
                {
                    foreach (var row in rows)
                    {
                        resultSet.Rows.Add(row);
                    }
                }

                result.ResultSets.Add(context.CommandText == "next" ? Assert.Single(CreateScalarResultSet(TdsColumnType.Int32, 42).ResultSets) : resultSet);
                return ValueTask.FromResult(result);
            });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("large"));

        // The server sent a packet, so it acknowledges the attention after the rows instead of discarding them
        await client.WaitForDataAsync();
        await Task.Delay(200); // the server fills the buffers of the sockets
        await client.SendMessageAsync(0x06, []);
        await Task.Delay(200); // the server receives the attention

        // One message: the columns, complete rows, then the acknowledgment
        var (_, response) = await client.ReadMessageAsync();
        var columnsLength = response.AsSpan().IndexOf((byte)0xD1);
        var (rowCount, remainder) = Math.DivRem(response.Length - columnsLength - 13, RowLength);
        Assert.Equal(0, remainder);
        Assert.InRange(rowCount, 1, RowCount - 1);
        for (var i = 0; i < rowCount; i++)
        {
            Assert.Equal(0xD1, response[columnsLength + (i * RowLength)]);
        }

        AssertAttentionAcknowledgment(response.AsSpan(^13..));

        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("next"));
        (_, response) = await client.ReadMessageAsync();
        Assert.Equal(0x81, response[0]);

        // The response is sent: the acknowledgment is a message of its own
        await client.SendMessageAsync(0x06, []);
        (_, response) = await client.ReadMessageAsync();
        Assert.HasCount(13, response);
        AssertAttentionAcknowledgment(response);

        static void AssertAttentionAcknowledgment(ReadOnlySpan<byte> token)
        {
            Assert.Equal(0xFD, token[0]);
            Assert.Equal(0x0020, BinaryPrimitives.ReadUInt16LittleEndian(token[1..]));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_MessageEndingWithIgnore_IsDiscarded_AndTheAttentionIsAcknowledged(bool mars)
    {
        var commandTexts = new ConcurrentQueue<string?>();
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) =>
            {
                commandTexts.Enqueue(context.CommandText);
                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!));
            });

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars);
        var sequenceNumber = 0u;
        if (mars)
        {
            await client.SendSmpAsync(0x01, sessionId: 0, sequenceNumber: 0, window: 4);
        }

        // SqlClient cancels an async command that is still sending a request that spans several packets by sending
        // the next packet with EOM and IGNORE, then an ATTENTION. The first packet holds a complete statement, which
        // must not run.
        var batch = RawTdsConnection.CreateSqlBatchWithHeaders("DELETE FROM customers; DELETE FROM orders");
        var split = batch.Length - 20;
        await SendAsync(RawTdsConnection.CreateTdsPacket(0x01, status: 0x00, packetId: 1, batch.AsSpan(..split)));
        await SendAsync(RawTdsConnection.CreateTdsPacket(0x01, status: 0x03, packetId: 2, batch.AsSpan(split..)));
        await SendAsync(RawTdsConnection.CreateTdsMessage(0x06, []));

        // The only response is the acknowledgment of the attention: a DONE token with DONE_ATTN
        var response = await ReadAsync();
        Assert.HasCount(13, response);
        Assert.Equal(0xFD, response[0]);
        Assert.Equal(0x0020, BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(1)));

        // The connection keeps serving requests, and the handler only saw this one
        await SendAsync(RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("next")));
        response = await ReadAsync();
        Assert.True(ContainsUtf16(response, "next"));
        Assert.Equal(["next"], commandTexts);

        async Task SendAsync(byte[] packet)
        {
            if (mars)
            {
                await client.SendSmpAsync(0x08, sessionId: 0, ++sequenceNumber, window: 4, packet);
            }
            else
            {
                await client.SendAsync(packet);
            }
        }

        async Task<byte[]> ReadAsync()
        {
            if (!mars)
            {
                return (await client.ReadMessageAsync()).Payload;
            }

            while (true)
            {
                var smp = await client.ReadSmpAsync();
                if (smp.Flags is 0x08)
                {
                    // Each DATA packet carries one TDS packet, and these responses fit in one
                    Assert.Equal(0x01, smp.Data[1] & 0x01);
                    return smp.Data[8..];
                }
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StreamedRows_AreProducedAtThePaceOfTheClient_UntilItDisconnects(bool hosted, bool mars)
    {
        var recorder = new ConnectionClosedRecorder();
        var rowCount = 0;
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            recorder.Options,
            recorder.AuthenticateAsync,
            (context, cancellationToken) => ValueTask.FromResult(CreateStreamedResult(ReadRowsAsync(), new TdsColumn("Value", TdsColumnType.NVarChar))));

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
        {
            var value = new string('a', 10_000);
            try
            {
                // Ignores the cancellation
                while (true)
                {
                    await Task.Yield();
                    Interlocked.Increment(ref rowCount);
                    yield return [value];
                }
            }
            finally
            {
                recorder.Events.Enqueue("disposed");
            }
        }

        using (var client = await RawTdsConnection.LoginAsync(server.Port, mars))
        {
            var request = RawTdsConnection.CreateSqlBatch("SELECT");
            if (mars)
            {
                await client.SendSmpAsync(0x01, sessionId: 0, sequenceNumber: 0, window: 4);
                await client.SendSmpAsync(0x08, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, request));
            }
            else
            {
                await client.SendMessageAsync(0x01, request);
            }

            // The client does not read, so the server stops asking for rows once the buffers of the sockets are full
            await WaitForAsync(() => Volatile.Read(ref rowCount) > 0);
            int previousCount;
            do
            {
                previousCount = Volatile.Read(ref rowCount);
                await Task.Delay(500);
            }
            while (previousCount != Volatile.Read(ref rowCount));

            Assert.InRange(previousCount, 1, 5000);
            Assert.HasCount(1, recorder.Events);
        }

        // The enumeration ends before the connection is reported as closed
        var id = (await recorder.ReadClosedAsync()).ConnectionId;
        Assert.Equal([$"authenticate {id}", "disposed", $"closed {id}"], recorder.Events);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task StreamedRows_ClientDisconnectsOrServerStops_CancelsThePendingRow(bool hosted, bool reset, bool stop)
    {
        var recorder = new ConnectionClosedRecorder();
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            recorder.Options,
            recorder.AuthenticateAsync,
            (context, cancellationToken) => ValueTask.FromResult(CreateStreamedResult(ReadRowsAsync(CancellationToken.None), new TdsColumn("Value", TdsColumnType.NVarChar) { MaxLength = 10 })));

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            try
            {
                yield return ["row"];
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                recorder.Events.Enqueue($"disposed {cancellationToken.IsCancellationRequested}");
            }
        }

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        await client.ReadPacketAsync(); // the first row
        if (stop)
        {
            await server.StopAsync();
        }
        else if (reset)
        {
            client.Reset();
        }
        else
        {
            client.Dispose();
        }

        var id = (await recorder.ReadClosedAsync()).ConnectionId;
        Assert.Equal([$"authenticate {id}", "disposed True", $"closed {id}"], recorder.Events);
    }

    [Fact]
    public async Task RawClient_Mars_ClosingASessionThatIsBeingStreamed_StopsItOnly()
    {
        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(context.CommandText == "next" ? CreateScalarResultSet(TdsColumnType.NVarChar, "next") : CreateStreamedResult(ReadRowsAsync(), new TdsColumn("Value", TdsColumnType.NVarChar))));

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Yield();
                    yield return [new string('a', 5000)];
                }
            }
            finally
            {
                disposed.TrySetResult();
            }
        }

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Syn, sessionId: 1, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("stream")));

        // The session sends as many packets as its window allows, then waits for the client
        for (var i = 0; i < 4; i++)
        {
            var packet = await client.ReadSmpAsync();
            Assert.Equal((Data, (ushort)0), (packet.Flags, packet.SessionId));
        }

        // A session that waits does not block the other one
        await client.SendSmpAsync(Data, sessionId: 1, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("next")));
        var response = await client.ReadSmpAsync();
        Assert.Equal((Data, (ushort)1), (response.Flags, response.SessionId));
        Assert.False(disposed.Task.IsCompleted);

        await client.SendSmpAsync(Fin, sessionId: 0, sequenceNumber: 1, window: 4);
        var fin = await client.ReadSmpAsync();
        Assert.Equal((Fin, (ushort)0), (fin.Flags, fin.SessionId));
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await client.SendSmpAsync(Data, sessionId: 1, sequenceNumber: 2, window: 5, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("next")));
        response = await client.ReadSmpAsync();
        Assert.Equal((Data, (ushort)1), (response.Flags, response.SessionId));
        Assert.True(ContainsUtf16(response.Data, "next"));
    }

    [Fact]
    public async Task RawClient_Mars_ClosingASessionThatWaitsForTheClient_EndsIt()
    {
        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        var logger = new CollectingLogger();
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Binary, new byte[100_000])),
            logger);

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT")));
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(Data, (await client.ReadSmpAsync()).Flags);
        }

        // The session waits for a window that the client will not extend anymore
        await client.SendSmpAsync(Fin, sessionId: 0, sequenceNumber: 1, window: 4);
        Assert.Equal(Fin, (await client.ReadSmpAsync()).Flags);
        await WaitForAsync(() => logger.Entries.Any(message => message.Contains("MARS session 0 closed with exception", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RawClient_Attention_IsAcknowledgedWhileTheRowsBlockTheirThread()
    {
        using var started = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateStreamedResult(ReadRows().ToAsyncEnumerable(), new TdsColumn("Value", TdsColumnType.Int32))));

        IEnumerable<IReadOnlyList<object?>> ReadRows()
        {
            started.Release();
            release.Wait(TimeSpan.FromSeconds(30));
            yield return [1];
        }

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)));
        await client.SendMessageAsync(0x06, []);

        // Nothing was sent, so the acknowledgment is the whole response
        var (_, response) = await client.ReadMessageAsync();
        Assert.False(release.IsSet);
        Assert.HasCount(13, response);
        Assert.Equal(0x0020, BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(1)));
        release.Set();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_HalfClosedConnection_StopsTheStreamedRows(bool hosted)
    {
        var recorder = new ConnectionClosedRecorder();
        var rowCount = 0;
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            recorder.Options,
            recorder.AuthenticateAsync,
            (context, cancellationToken) => ValueTask.FromResult(CreateStreamedResult(ReadRowsAsync(), new TdsColumn("Value", TdsColumnType.NVarChar))));

        async IAsyncEnumerable<IReadOnlyList<object?>> ReadRowsAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Yield();
                    Interlocked.Increment(ref rowCount);
                    yield return [new string('a', 10_000)];
                }
            }
            finally
            {
                disposed.TrySetResult();
            }
        }

        // The client does not read, so the server is blocked while it sends a packet. No error unblocks it: the client
        // keeps its socket open.
        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        await WaitForAsync(() => Volatile.Read(ref rowCount) > 0);
        int previousCount;
        do
        {
            previousCount = Volatile.Read(ref rowCount);
            await Task.Delay(500);
        }
        while (previousCount != Volatile.Read(ref rowCount));

        client.ShutdownSend();
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // Kestrel waits for the client to read what it already accepted
        client.Dispose();
        _ = await recorder.ReadClosedAsync();
    }

    [Fact]
    public async Task RawClient_HalfClosedConnection_ReceivesTheWholeResponse()
    {
        // The client stops sending while the server sends a response that is already complete
        var expectedLength = 0;
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Binary, new byte[expectedLength = 50_000_000])));

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        await client.ReadPacketAsync();
        client.ShutdownSend();
        await Task.Delay(200);
        var (_, response) = await client.ReadMessageAsync();
        Assert.InRange(response.Length, expectedLength, expectedLength + 100_000);
    }

    [Fact]
    public async Task SqlClient_Column_ScaleAndMaxLength_AreDeclared()
    {
        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Decimal", TdsColumnType.Decimal) { Scale = 4 });
        resultSet.Columns.Add(new TdsColumn("Text", TdsColumnType.NVarChar) { MaxLength = 12 });
        resultSet.Columns.Add(new TdsColumn("Binary", TdsColumnType.Binary) { MaxLength = 7 });
        resultSet.Rows.Add([1.5m, "abc", new byte[7]]);
        resultSet.Rows.Add([0.12340m, null, null]);
        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);

        await using var connection = await OpenConnectionAsync((context, cancellationToken) => ValueTask.FromResult(result));
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT";
        await using var reader = await command.ExecuteReaderAsync();
        var schema = await reader.GetColumnSchemaAsync();
        Assert.Equal(4, schema[0].NumericScale);
        Assert.Equal(12, schema[1].ColumnSize);
        Assert.Equal(7, schema[2].ColumnSize);
        Assert.True(await reader.ReadAsync());
        Assert.Equal((1.5m, "abc"), (reader.GetDecimal(0), reader.GetString(1)));
        Assert.True(await reader.ReadAsync());
        Assert.Equal(0.1234m, reader.GetDecimal(0));
        Assert.True(reader.IsDBNull(1));
    }

    [Theory]
    [InlineData(TdsColumnType.NVarChar, 1, true)]
    [InlineData(TdsColumnType.NVarChar, 4000, true)]
    [InlineData(TdsColumnType.NVarChar, 4001, false)]
    [InlineData(TdsColumnType.NVarChar, 0, false)]
    [InlineData(TdsColumnType.Binary, 8000, true)]
    [InlineData(TdsColumnType.Binary, 8001, false)]
    [InlineData(TdsColumnType.Binary, -1, false)]
    public void TdsColumn_MaxLength_IsValidated(TdsColumnType type, int maxLength, bool isValid)
    {
        if (isValid)
        {
            Assert.Equal(maxLength, new TdsColumn("Value", type) { MaxLength = maxLength }.MaxLength);
        }
        else
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new TdsColumn("Value", type) { MaxLength = maxLength });
        }
    }

    [Fact]
    public void TdsColumn_Scale_IsValidated()
    {
        Assert.Null(new TdsColumn("Value", TdsColumnType.Decimal).Scale);
        Assert.Equal((byte?)28, new TdsColumn("Value", TdsColumnType.Decimal) { Scale = 28 }.Scale);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TdsColumn("Value", TdsColumnType.Decimal) { Scale = 29 });
    }

    [Fact]
    public async Task SqlClient_BulkCopy_ColumnsThatDeclareTheirSize_KeepIt()
    {
        var rows = new List<IReadOnlyList<object?>>();
        var options = new TdsServerOptions
        {
            BulkLoadHandler = new TdsBulkLoadHandler
            {
                GetTableColumns = (context, cancellationToken) => ValueTask.FromResult<IReadOnlyList<TdsColumn>?>(
                [
                    new TdsColumn("Decimal", TdsColumnType.Decimal) { Scale = 2 },
                    new TdsColumn("Text", TdsColumnType.NVarChar) { MaxLength = 5 },
                    new TdsColumn("Binary", TdsColumnType.Binary) { MaxLength = 3 },
                    new TdsColumn("LongText", TdsColumnType.NVarChar),
                ]),
                LoadRows = (context, cancellationToken) =>
                {
                    rows.AddRange(context.Rows);
                    return ValueTask.FromResult(TdsBulkLoadResult.Success());
                },
            },
        };
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await using var connection = new SqlConnection(CreateConnectionString(server.Port));
        await connection.OpenAsync();

        // SqlBulkCopy rounds the decimals to the declared scale
        await CopyAsync(1.256m, "abcde", [1, 2, 3], new string('a', 10_000));
        var row = Assert.Single(rows);
        Assert.Equal((1.26m, "abcde", new string('a', 10_000)), ((decimal)row[0]!, (string)row[1]!, (string)row[3]!));
        Assert.Equal([1, 2, 3], (byte[])row[2]!);

        // SqlBulkCopy validates the values against the declared size
        await Assert.ThrowsAsync<InvalidOperationException>(() => CopyAsync(1m, "abcdef", [1], ""));

        async Task CopyAsync(decimal number, string text, byte[] binary, string longText)
        {
            using var table = new DataTable();
            table.Columns.Add("Decimal", typeof(decimal));
            table.Columns.Add("Text", typeof(string));
            table.Columns.Add("Binary", typeof(byte[]));
            table.Columns.Add("LongText", typeof(string));
            table.Rows.Add(number, text, binary, longText);
            using var bulkCopy = new SqlBulkCopy(connection) { DestinationTableName = "Table" };
            await bulkCopy.WriteToServerAsync(table);
        }
    }

    [Fact]
    public async Task SqlClient_BulkCopy_TextAndNTextColumns_ReceiveTheRows()
    {
        var longValue = new string('é', 9000);
        var rows = new List<IReadOnlyList<object?>>();
        var options = new TdsServerOptions
        {
            BulkLoadHandler = new TdsBulkLoadHandler
            {
                GetTableColumns = (context, cancellationToken) => ValueTask.FromResult<IReadOnlyList<TdsColumn>?>([new TdsColumn("Text", TdsColumnType.Text), new TdsColumn("NText", TdsColumnType.NText)]),
                LoadRows = (context, cancellationToken) =>
                {
                    rows.AddRange(context.Rows);
                    return ValueTask.FromResult(TdsBulkLoadResult.Success());
                },
            },
        };
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await using var connection = new SqlConnection(CreateConnectionString(server.Port));
        await connection.OpenAsync();

        using var table = new DataTable();
        table.Columns.Add("Text", typeof(string));
        table.Columns.Add("NText", typeof(string));
        table.Rows.Add("café", "日本");
        table.Rows.Add(longValue, longValue);
        table.Rows.Add(DBNull.Value, DBNull.Value);
        using var bulkCopy = new SqlBulkCopy(connection) { DestinationTableName = "Table" };
        await bulkCopy.WriteToServerAsync(table);

        Assert.HasCount(3, rows);
        Assert.Equal(["café", "日本"], rows[0]);
        Assert.Equal([longValue, longValue], rows[1]);
        Assert.Equal([null, null], rows[2]);
    }

    private static TdsQueryResult CreateStreamedResult(IAsyncEnumerable<IReadOnlyList<object?>> rows, params TdsColumn[] columns)
    {
        var result = new TdsQueryResult();
        result.ResultSets.Add(CreateStreamedResultSet(rows, columns));
        return result;
    }

    private static TdsResultSet CreateStreamedResultSet(IAsyncEnumerable<IReadOnlyList<object?>> rows, params TdsColumn[] columns)
    {
        var resultSet = new TdsResultSet { StreamedRows = rows };
        foreach (var column in columns)
        {
            resultSet.Columns.Add(column);
        }

        return resultSet;
    }

    private static void ThrowIf(bool condition)
    {
        if (condition)
        {
            throw new InvalidOperationException("dispose");
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!condition())
        {
            await Task.Delay(10, cancellationTokenSource.Token);
        }
    }

    /// <summary>Rows that throw when the enumerator is disposed, or when it is created when there are none.</summary>
    private sealed class AsyncEnumerableThatThrows : IAsyncEnumerable<IReadOnlyList<object?>>
    {
        private readonly IAsyncEnumerable<IReadOnlyList<object?>>? _rows;

        public AsyncEnumerableThatThrows(IAsyncEnumerable<IReadOnlyList<object?>>? rows) => _rows = rows;

        public IAsyncEnumerator<IReadOnlyList<object?>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            return _rows is null ? throw new InvalidOperationException("enumerable") : new Enumerator(_rows.GetAsyncEnumerator(cancellationToken));
        }

        private sealed class Enumerator : IAsyncEnumerator<IReadOnlyList<object?>>
        {
            private readonly IAsyncEnumerator<IReadOnlyList<object?>> _enumerator;

            public Enumerator(IAsyncEnumerator<IReadOnlyList<object?>> enumerator) => _enumerator = enumerator;

            public IReadOnlyList<object?> Current => _enumerator.Current;

            public ValueTask<bool> MoveNextAsync() => _enumerator.MoveNextAsync();

            public async ValueTask DisposeAsync()
            {
                await _enumerator.DisposeAsync();
                throw new InvalidOperationException("dispose");
            }
        }
    }

    private static ValueTask<TdsAuthenticationResult> AcceptAsync(TdsAuthenticationContext context, CancellationToken cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master"));

    [Fact]
    public async Task StartAsync_TokenCanceledAfterTheStart_DoesNotStopTheServer()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 1)));
        using var cancellationTokenSource = new CancellationTokenSource();
        await server.StartAsync(cancellationTokenSource.Token);
        using var client = await RawTdsConnection.LoginAsync(Assert.Single(server.Ports));
        await cancellationTokenSource.CancelAsync();

        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
        Assert.Null(RawTdsConnection.GetErrorNumber((await client.ReadMessageAsync()).Payload));
        using var newClient = await RawTdsConnection.LoginAsync(Assert.Single(server.Ports));
    }

    [Fact]
    public async Task StartAsync_CanceledToken_ThrowsAndTheServerCanStartAgain()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.StartAsync(new CancellationToken(canceled: true)));
        Assert.Empty(server.Ports);

        await server.StartAsync();
        using var client = await RawTdsConnection.LoginAsync(Assert.Single(server.Ports));
    }

    [Fact]
    public async Task StartAsync_InvalidCertificate_ThrowsEachTime()
    {
        var options = new TdsServerOptions { TlsPfxPath = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".pfx") };
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await Assert.ThrowsAnyAsync<Exception>(() => server.StartAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => server.StartAsync());
        Assert.Empty(server.Ports);
    }

    [Fact]
    public async Task Dispose_CancellationCallbackThatThrows_StopsTheListeners()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new CollectingLogger();
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            async (context, cancellationToken) =>
            {
                await using var registration = cancellationToken.Register(() => throw new InvalidOperationException("callback"));
                started.TrySetResult();
                await release.Task;
                return TdsAuthenticationResult.Success("master");
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()),
            logger);
        await server.StartAsync();
        var port = Assert.Single(server.Ports);
        using var client = await RawTdsConnection.ConnectAsync(port);
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        server.Dispose();
        await WaitForAsync(() => logger.Entries.Any(entry => entry.Contains("cancellation callback", StringComparison.Ordinal)));
        release.SetResult();
        Assert.Empty(server.Ports);
        using var newClient = new TcpClient();
        await Assert.ThrowsAsync<SocketException>(() => newClient.ConnectAsync(IPAddress.Loopback, port));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectionClosed_Mars_CancellationCallbackThatThrows_DoesNotSkipTheWait(bool hosted)
    {
        var recorder = new ConnectionClosedRecorder();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(hosted, recorder.Options, recorder.AuthenticateAsync, async (context, cancellationToken) =>
        {
            await using var registration = cancellationToken.Register(() =>
            {
                canceled.TrySetResult();
                throw new InvalidOperationException("callback");
            });
            started.TrySetResult();
            await release.Task;
            return new TdsQueryResult();
        });

        using (var client = await RawTdsConnection.LoginAsync(server.Port, mars: true))
        {
            await client.SendSmpAsync(0x01, sessionId: 0, sequenceNumber: 0, window: 4);
            await client.SendSmpAsync(0x08, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1")));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(200);
        Assert.Single(recorder.Events);
        release.SetResult();
        _ = await recorder.ReadClosedAsync();
    }

    [Fact]
    public async Task SqlClient_EncryptOptional_ReceivesTheLoginError()
    {
        // Only the LOGIN7 message is encrypted: SqlClient reads the login error in clear text
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Fail("The user cannot log in.")),
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();

        await using var connection = new SqlConnection(CreateConnectionString(Assert.Single(server.Ports), encrypt: "Optional", connectTimeout: 30));
        var exception = await Assert.ThrowsAsync<SqlException>(() => connection.OpenAsync());
        Assert.Equal(18456, exception.Number);
        Assert.Contains("The user cannot log in.", exception.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_HalfClosedConnection_ReceivesTheResponseBeingSent(bool hosted, bool mars)
    {
        const int Length = 20_000_000;
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions(),
            AcceptAsync,
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Binary, new byte[Length])));

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars);
        var length = 0;
        if (mars)
        {
            // The client cannot extend the window of the session once it stopped sending
            await client.SendSmpAsync(0x01, sessionId: 0, sequenceNumber: 0, window: 100_000);
            await client.SendSmpAsync(0x08, sessionId: 0, sequenceNumber: 1, window: 100_000, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT")));
            length += (await client.ReadSmpAsync()).Data.Length;
            client.ShutdownSend();
            await Task.Delay(200);
            byte[] data;
            do
            {
                var packet = await client.ReadSmpAsync();
                Assert.Equal(0x08, packet.Flags);
                data = packet.Data;
                length += data.Length;
            }
            while ((data[1] & 0x01) == 0);
        }
        else
        {
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
            length += (await client.ReadPacketAsync()).Length;
            client.ShutdownSend();
            await Task.Delay(200);
            length += (await client.ReadMessageAsync()).Payload.Length;
        }

        Assert.InRange(length, Length, Length + 200_000);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_HalfClosedConnection_ReceivesTheResponseOfAHandlerThatCompletes(bool hosted, bool mars)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions(),
            AcceptAsync,
            async (context, cancellationToken) =>
            {
                var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await using var registration = cancellationToken.Register(() => canceled.TrySetResult());
                started.TrySetResult();
                await canceled.Task;
                return CreateScalarResultSet(TdsColumnType.NVarChar, "completed");
            });

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars);
        if (mars)
        {
            await client.SendSmpAsync(0x01, sessionId: 0, sequenceNumber: 0, window: 4);
            await client.SendSmpAsync(0x08, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT")));
        }
        else
        {
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        }

        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        client.ShutdownSend();
        var response = mars ? (await client.ReadSmpAsync()).Data : (await client.ReadMessageAsync()).Payload;
        Assert.True(ContainsUtf16(response, "completed"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_SynchronousHandler_SeesTheAttentionOrTheDisconnection(bool hosted, bool attention)
    {
        using var started = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions(),
            AcceptAsync,
            (context, cancellationToken) =>
            {
                started.Release();
                if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)))
                {
                    canceled.TrySetResult();
                }

                release.Wait(TimeSpan.FromSeconds(30));
                return ValueTask.FromResult(new TdsQueryResult());
            });

        using (var client = await RawTdsConnection.LoginAsync(server.Port))
        {
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
            Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)));
            if (attention)
            {
                await client.SendMessageAsync(0x06, []);
                _ = await client.ReadMessageAsync();
            }
        }

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(20));
        release.Set();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_TransactionRequest_SeesTheAttentionOrTheDisconnection(bool hosted, bool attention)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCount = 0;
        long? transactionId = -1;
        var options = new TdsServerOptions
        {
            TransactionHandler = async (context, cancellationToken) =>
            {
                if (Interlocked.Increment(ref requestCount) is 1)
                {
                    started.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        canceled.TrySetResult();
                        throw;
                    }
                }

                return null;
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted, options, AcceptAsync, (context, cancellationToken) =>
        {
            transactionId = context.TransactionId;
            return ValueTask.FromResult(new TdsQueryResult());
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (!attention)
        {
            client.Dispose();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(20));
            return;
        }

        await client.SendMessageAsync(0x06, []);
        var (_, response) = await client.ReadMessageAsync();
        Assert.HasCount(TdsResponseSerializer.CreateAttentionResponse(TdsClientProtocol.Latest).Length, response);
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(20));

        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        _ = await client.ReadMessageAsync();
        Assert.Null(transactionId);
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        Assert.Null(RawTdsConnection.GetErrorNumber((await client.ReadMessageAsync()).Payload));
    }

    [Fact]
    public async Task RawClient_CanceledBegin_WhoseHandlerCompletes_IsRolledBackBeforeTheNextRequest()
    {
        var requests = new ConcurrentQueue<TdsTransactionRequestType>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long? transactionId = -1;
        var options = new TdsServerOptions
        {
            TransactionHandler = async (context, cancellationToken) =>
            {
                requests.Enqueue(context.RequestType);
                if (context.RequestType is TdsTransactionRequestType.Begin)
                {
                    // Ignores the cancellation
                    started.TrySetResult();
                    await release.Task;
                }

                return null;
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, options, AcceptAsync, (context, cancellationToken) =>
        {
            transactionId = context.TransactionId;
            return ValueTask.FromResult(new TdsQueryResult());
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await client.SendMessageAsync(0x06, []);
        _ = await client.ReadMessageAsync();
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        await Task.Delay(100);
        Assert.Equal(-1, transactionId); // the request waits for the transaction to be settled

        release.SetResult();
        _ = await client.ReadMessageAsync();
        Assert.Null(transactionId);
        Assert.Equal([TdsTransactionRequestType.Begin, TdsTransactionRequestType.Rollback], requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_QueuedRequest_DoesNotHideTheAttentionOrTheDisconnection(bool hosted, bool attention)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new ConcurrentQueue<string?>();
        await using var server = await ConnectionServer.StartAsync(hosted, new TdsServerOptions(), AcceptAsync, async (context, cancellationToken) =>
        {
            commands.Enqueue(context.CommandText);
            if (context.CommandText is "running")
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult();
                    throw;
                }
            }

            return CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!);
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("running"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("queued"));
        if (!attention)
        {
            client.Dispose();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(20));
            return;
        }

        await client.SendMessageAsync(0x06, []);
        _ = await client.ReadMessageAsync();
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(20));

        // The attention cancels everything the client sent before it
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("next"));
        Assert.True(ContainsUtf16((await client.ReadMessageAsync()).Payload, "next"));
        Assert.Equal(["running", "next"], commands);
    }

    [Fact]
    public async Task RawClient_QueuedRequests_AreAnsweredInOrder()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(hosted: false, new TdsServerOptions(), AcceptAsync, async (context, cancellationToken) =>
        {
            await release.Task.WaitAsync(cancellationToken);
            return CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!);
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        for (var i = 0; i < 5; i++)
        {
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch($"request{i}"));
        }

        await Task.Delay(100);
        release.SetResult();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(ContainsUtf16((await client.ReadMessageAsync()).Payload, $"request{i}"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_Attention_IsAcknowledgedWhileACancellationCallbackBlocks(bool hosted)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        await using var server = await ConnectionServer.StartAsync(hosted, new TdsServerOptions(), AcceptAsync, async (context, cancellationToken) =>
        {
            if (context.CommandText is "next")
            {
                return CreateScalarResultSet(TdsColumnType.NVarChar, "next");
            }

            await using var registration = cancellationToken.Register(() => release.Wait(TimeSpan.FromSeconds(30)));
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new TdsQueryResult();
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("blocked"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await client.SendMessageAsync(0x06, []);
        _ = await client.ReadMessageAsync().WaitAsync(TimeSpan.FromSeconds(15));
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("next"));
        Assert.True(ContainsUtf16((await client.ReadMessageAsync().WaitAsync(TimeSpan.FromSeconds(15))).Payload, "next"));
        Assert.False(release.IsSet);
        release.Set();
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(false, 8)]
    [InlineData(true, 7)]
    [InlineData(true, 8)]
    public async Task RawClient_EndOfTransaction_WaitsForTheCanceledRequestsOfTheTransaction(bool closedMarsSession, int requestType)
    {
        var events = new ConcurrentQueue<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new TdsServerOptions
        {
            TransactionHandler = (context, cancellationToken) =>
            {
                events.Enqueue(context.RequestType.ToString());
                return ValueTask.FromResult<TdsQueryError?>(null);
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, options, AcceptAsync, async (context, cancellationToken) =>
        {
            // Ignores the cancellation
            started.TrySetResult();
            await release.Task;
            events.Enqueue("query");
            return new TdsQueryResult();
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port, closedMarsSession);
        var endOfTransaction = CreateTransactionManagerPayload((ushort)requestType, [0x00, 0x00]);
        var beginTransaction = CreateTransactionManagerPayload(5, [0x02, 0x00]);
        if (closedMarsSession)
        {
            const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
            await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
            await client.SendSmpAsync(Syn, sessionId: 1, sequenceNumber: 0, window: 4);
            await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x0E, beginTransaction));
            _ = await client.ReadSmpAsync();
            await client.SendSmpAsync(Data, sessionId: 1, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT")));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await client.SendSmpAsync(Fin, sessionId: 1, sequenceNumber: 1, window: 4);
            await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 2, window: 5, RawTdsConnection.CreateTdsMessage(0x0E, endOfTransaction));
        }
        else
        {
            await client.SendMessageAsync(0x0E, beginTransaction);
            _ = await client.ReadMessageAsync();
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await client.SendMessageAsync(0x06, []);
            _ = await client.ReadMessageAsync();
            await client.SendMessageAsync(0x0E, endOfTransaction);
        }

        await Task.Delay(200);
        Assert.Equal(["Begin"], events);
        release.SetResult();
        await WaitForAsync(() => events.Count == 3);
        Assert.Equal(["Begin", "query", requestType is 7 ? "Commit" : "Rollback"], events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransactionManager_RequestDiscardedBeforeItStarts_DoesNotRun(bool waitsForAnotherRequest)
    {
        var requests = new ConcurrentQueue<TdsTransactionRequestType>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var manager = new TdsTransactionManager(
            async (context, cancellationToken) =>
            {
                requests.Enqueue(context.RequestType);
                await release.Task;
                return null;
            },
            "connection",
            new IPEndPoint(IPAddress.Loopback, 1433),
            userContext: null,
            TdsClientProtocol.Latest,
            NullLogger.Instance,
            (transactionId, cancellationToken) => Task.CompletedTask);
        var begin = manager.ProcessAsync(new TransactionRequest(), CreateTransactionManagerPayload(5, [0x02, 0x00]), response => ValueTask.CompletedTask, CancellationToken.None).AsTask();
        if (!waitsForAnotherRequest)
        {
            release.SetResult();
            await begin;
        }

        // The client canceled the requests, and does not wait for them anymore
        var query = new TransactionRequest { IsDiscarded = true };
        var enlist = manager.EnlistAsync(query, CancellationToken.None).AsTask();
        var commit = manager.ProcessAsync(new TransactionRequest { IsDiscarded = true }, CreateTransactionManagerPayload(7, [0x00, 0x00]), response => ValueTask.CompletedTask, CancellationToken.None).AsTask();
        release.TrySetResult();
        await begin;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => enlist);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commit);
        Assert.Null(query.TransactionId);
        Assert.Equal([TdsTransactionRequestType.Begin], requests);

        // The transaction is still active, and the client that stopped sending still gets a response
        var nextQuery = new TransactionRequest();
        await manager.EnlistAsync(nextQuery, new CancellationToken(canceled: true));
        Assert.NotNull(nextQuery.TransactionId);
        Assert.Equal(manager.TransactionId, nextQuery.TransactionId);
    }

    private sealed class TransactionRequest : ITdsTransactionRequest
    {
        public long? TransactionId { get; set; }

        public bool IsDiscarded { get; init; }
    }

    [Fact]
    public async Task RawClient_EndOfTransaction_WaitingForACanceledRequest_CanBeCanceled()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(hosted: false, new TdsServerOptions(), AcceptAsync, async (context, cancellationToken) =>
        {
            if (context.CommandText is "ignored")
            {
                started.TrySetResult();
                await release.Task;
            }

            return CreateScalarResultSet(TdsColumnType.Boolean, context.TransactionId is not null);
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        _ = await client.ReadMessageAsync();
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("ignored"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await client.SendMessageAsync(0x06, []);
        _ = await client.ReadMessageAsync();
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(7, [0x00, 0x00]));
        await Task.Delay(50);
        await client.SendMessageAsync(0x06, []);
        _ = await client.ReadMessageAsync();

        // The transaction is still active
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("next"));
        Assert.Null(RawTdsConnection.GetErrorNumber((await client.ReadMessageAsync()).Payload));
        release.SetResult();
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(7, [0x00, 0x00]));
        Assert.Null(RawTdsConnection.GetErrorNumber((await client.ReadMessageAsync()).Payload));
    }

    [Fact]
    public async Task RawClient_EndOfTransaction_HandlerOfTheNewTransactionThrows_ReportsTheEndOfTheTransaction()
    {
        var beginCount = 0;
        var options = new TdsServerOptions
        {
            TransactionHandler = (context, cancellationToken) => context.RequestType is TdsTransactionRequestType.Begin && Interlocked.Increment(ref beginCount) is 2
                ? throw new InvalidOperationException("begin")
                : ValueTask.FromResult<TdsQueryError?>(null),
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        _ = await client.ReadMessageAsync();

        // fBeginXact: commit, then begin a transaction
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(7, [0x00, 0x01, 0x02, 0x00]));
        var (_, response) = await client.ReadMessageAsync();
        Assert.Equal((0xE3, 9), (response[0], response[3])); // ENVCHANGE: the transaction is committed
        var errorOffset = 3 + BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(1));
        Assert.Equal(50002u, RawTdsConnection.GetErrorNumber(response[errorOffset..]));

        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        Assert.Null(RawTdsConnection.GetErrorNumber((await client.ReadMessageAsync()).Payload));
    }

    [Theory]
    [InlineData(0x06)]
    [InlineData(0x01)]
    [InlineData(0x0E)]
    [InlineData(0x10)]
    public async Task RawClient_BulkLoad_ThatDoesNotDirectlyFollowInsertBulk_IsRejected(byte packetType)
    {
        var loadCount = 0;
        var options = new TdsServerOptions
        {
            BulkLoadHandler = new TdsBulkLoadHandler
            {
                GetTableColumns = (context, cancellationToken) => ValueTask.FromResult<IReadOnlyList<TdsColumn>?>(null),
                LoadRows = (context, cancellationToken) =>
                {
                    loadCount++;
                    return ValueTask.FromResult(TdsBulkLoadResult.Success());
                },
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("insert bulk [dbo].[T] ([Id] Int)"));
        _ = await client.ReadMessageAsync();
        await client.SendMessageAsync(packetType, packetType switch
        {
            0x01 => RawTdsConnection.CreateSqlBatch("SELECT 1"),
            0x0E => CreateTransactionManagerPayload(5, [0x02, 0x00]),
            _ => [],
        });
        _ = await client.ReadMessageAsync();

        await client.SendMessageAsync(0x07, []);
        var (_, response) = await client.ReadMessageAsync();
        Assert.Equal(4804u, RawTdsConnection.GetErrorNumber(response));
        Assert.True(ContainsUtf16(response, "was not preceded by an 'insert bulk' statement"));
        Assert.Equal(0, loadCount);
    }

    [Fact]
    public void BulkLoad_RowsAreDecodedWhenTheyAreUsed()
    {
        // COLMETADATA with a nullable int and an nvarchar(max) column, then rows of 14 bytes or more, and DONE
        const int RowCount = 1000;
        using var payload = new MemoryStream();
        payload.Write([0x81, 0x02, 0x00, 0, 0, 0, 0, 0x01, 0x00, 0x26, 0x04, 0x02, (byte)'I', 0, (byte)'d', 0, 0, 0, 0, 0, 0x01, 0x00, 0xE7, 0xFF, 0xFF, 0x09, 0x04, 0xD0, 0x00, 0x34, 0x01, (byte)'N', 0]);
        for (var i = 0; i < RowCount; i++)
        {
            payload.Write(i % 2 is 0 ? [0xD1, 0x00] : [0xD1, 0x04, .. BitConverter.GetBytes(i)]);
            var text = Encoding.Unicode.GetBytes(new string('a', i));
            payload.Write([.. BitConverter.GetBytes((ulong)text.Length), .. (text.Length > 0 ? [.. BitConverter.GetBytes(text.Length), .. text] : Array.Empty<byte>()), 0, 0, 0, 0]);
        }

        payload.Write([0xFD, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        var (columns, rows) = TdsBulkLoadParser.Parse(payload.ToArray(), new TdsClientProtocol(TdsClientProtocol.Tds74, IsJsonSupported: false));
        Assert.Equal(["Id", "N"], columns.Select(column => column.Name));
        Assert.HasCount(RowCount, rows);
        var index = 0;
        foreach (var row in rows)
        {
            object? id = index % 2 is 0 ? null : index;
            Assert.Equal([id, new string('a', index)], row);
            Assert.Equal(row, rows[index]);
            index++;
        }

        // The parser does not keep the values, which can take 30 times the size of the message
        var firstRow = rows[0];
        _ = rows[1];
        Assert.NotSame(firstRow, rows[0]);
        Assert.Same(rows[5], rows[5]);
        Assert.Throws<ArgumentOutOfRangeException>(() => rows[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => rows[RowCount]);
    }

    [Fact]
    public async Task RawClient_BulkLoad_RowsWithoutColumns_AreRejected()
    {
        var rowCounts = new ConcurrentQueue<int>();
        var options = new TdsServerOptions
        {
            BulkLoadHandler = new TdsBulkLoadHandler
            {
                GetTableColumns = (context, cancellationToken) => ValueTask.FromResult<IReadOnlyList<TdsColumn>?>(null),
                LoadRows = (context, cancellationToken) =>
                {
                    rowCounts.Enqueue(context.Rows.Count);
                    return ValueTask.FromResult(TdsBulkLoadResult.Success());
                },
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        using var client = await RawTdsConnection.LoginAsync(server.Port);

        // COLMETADATA with 0 columns, 2 ROW tokens, DONE
        Assert.Equal(4804u, await LoadAsync([0x81, 0x00, 0x00, 0xD1, 0xD1, 0xFD, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Empty(rowCounts);

        // Without rows, there is nothing to reject
        Assert.Null(await LoadAsync([0x81, 0x00, 0x00, 0xFD, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Equal([0], rowCounts);

        async Task<uint?> LoadAsync(byte[] payload)
        {
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("insert bulk [dbo].[T] ([Id] Int)"));
            _ = await client.ReadMessageAsync();
            await client.SendMessageAsync(0x07, payload);
            return RawTdsConnection.GetErrorNumber((await client.ReadMessageAsync()).Payload);
        }
    }

    [Fact]
    public async Task RawClient_Rpc_MaximumNumberOfParameters()
    {
        var parameterCounts = new ConcurrentQueue<int>();
        await using var server = await ConnectionServer.StartAsync(hosted: false, new TdsServerOptions(), AcceptAsync, (context, cancellationToken) =>
        {
            Assert.True(context.HasCompleteParameters);
            parameterCounts.Enqueue(context.Parameters.Count);
            return ValueTask.FromResult(new TdsQueryResult());
        });
        using var client = await RawTdsConnection.LoginAsync(server.Port);

        Assert.Equal(8003u, await SendAsync(2101));
        Assert.Null(await SendAsync(2100));
        Assert.Equal([2100], parameterCounts);

        async Task<uint?> SendAsync(int parameterCount)
        {
            // The procedure "p", then parameters without a name that hold a null date
            byte[] parameter = [0x00, 0x00, 0x28, 0x00];
            await client.SendMessageAsync(0x03, [0x01, 0x00, (byte)'p', 0x00, 0x00, 0x00, .. Enumerable.Repeat(parameter, parameterCount).SelectMany(bytes => bytes)]);
            return RawTdsConnection.GetErrorNumber((await client.ReadMessageAsync()).Payload);
        }
    }

    [Fact]
    public async Task TlsCertificate_IsDisposedWithTheLastConnectionOfTheServer()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        options.AddTcpListener(0, IPAddress.Loopback);

        TdsServer CreateServer() => new(options, AcceptAsync, async (context, cancellationToken) =>
        {
            started.TrySetResult();
            await release.Task;
            return new TdsQueryResult();
        });

        var server = CreateServer();
        await server.StartAsync();
        var certificate = options.GetTlsCertificate();
        Assert.NotNull(certificate);
        using (var client = await RawTdsConnection.LoginAsync(Assert.Single(server.Ports)))
        {
            // The handler ignores its cancellation token: the connection is still there once the server is disposed
            await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT 1"));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            server.Dispose();
            server.Dispose();
            Assert.NotEqual(IntPtr.Zero, certificate.Handle);
        }

        release.SetResult();
        await WaitForAsync(() => certificate.Handle == IntPtr.Zero);

        // The options can be used again, by several servers
        using var server2 = CreateServer();
        using var server3 = CreateServer();
        await server2.StartAsync();
        await server3.StartAsync();
        var newCertificate = options.GetTlsCertificate();
        Assert.NotNull(newCertificate);
        server2.Dispose();
        Assert.NotEqual(IntPtr.Zero, newCertificate.Handle);
        server3.Dispose();
        Assert.Equal(IntPtr.Zero, newCertificate.Handle);
    }

    [Fact]
    public async Task TlsCertificate_IsDisposedWithTheHost()
    {
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        TdsServerOptions? options = null;
        var builder = WebApplication.CreateSlimBuilder();
        builder.AddTdsServer(serverOptions =>
        {
            serverOptions.AddTcpListener(0, IPAddress.Loopback);
            serverOptions.TlsPfxPath = tlsCertificateFiles.PfxPath;
            serverOptions.TlsPfxPassword = tlsCertificateFiles.PfxPassword;
            options = serverOptions;
        });
        var app = builder.Build();
        app.MapTdsAuthenticationHandler(AcceptAsync);
        app.MapTdsQueryHandler((context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await app.StartAsync();
        var certificate = options!.GetTlsCertificate();
        Assert.NotNull(certificate);

        await app.StopAsync();
        await app.DisposeAsync();
        Assert.Equal(IntPtr.Zero, certificate.Handle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TlsCertificate_TheKeyContainerIsDeletedWithTheServer(bool pem)
    {
        global::Xunit.Assert.SkipUnless(OperatingSystem.IsWindows(), "The private key is only in a file of the user profile on Windows");

        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        if (pem)
        {
            options.TlsPemCertificatePath = tlsCertificateFiles.PemCertificatePath;
            options.TlsPemPrivateKeyPath = tlsCertificateFiles.PemPrivateKeyPath;
        }
        else
        {
            options.TlsPfxPath = tlsCertificateFiles.PfxPath;
            options.TlsPfxPassword = tlsCertificateFiles.PfxPassword;
        }

        using var server = new TdsServer(options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        await server.StartAsync();
        string? keyName;
        using (var key = Assert.IsType<RSACng>(options.GetTlsCertificate()!.GetRSAPrivateKey()))
        {
            keyName = key.Key.UniqueName;
        }

        Assert.NotNull(keyName);
        Assert.Single(FindKeyFiles(keyName));
        server.Dispose();
        Assert.Empty(FindKeyFiles(keyName));

        static string[] FindKeyFiles(string keyName)
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Crypto");
            return Directory.GetFiles(directory, Path.GetFileName(keyName), new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_Mars_ConnectionKeepsReadingWhileASessionWaitsToWrite(bool hosted)
    {
        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(hosted, new TdsServerOptions(), AcceptAsync, (context, cancellationToken) =>
        {
            if (context.CommandText is "large")
            {
                sending.TrySetResult();
                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Binary, new byte[50_000_000]));
            }

            received.TrySetResult();
            return ValueTask.FromResult(new TdsQueryResult());
        });

        // The client does not read its socket, so the response blocks the server
        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 100_000);
        await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 100_000, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("large")));
        await sending.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(1000);

        // Closing a session is answered with a FIN packet, and a request that spans several packets with an ACK packet
        await client.SendSmpAsync(Syn, sessionId: 1, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Fin, sessionId: 1, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Syn, sessionId: 2, sequenceNumber: 0, window: 4);
        var payload = RawTdsConnection.CreateSqlBatch("test");
        for (var i = 0; i < 4; i++)
        {
            await client.SendSmpAsync(Data, sessionId: 2, sequenceNumber: (uint)i + 1, window: 4, RawTdsConnection.CreateTdsPacket(0x01, status: i == 3 ? (byte)0x01 : (byte)0x00, packetId: (byte)(i + 1), payload.AsSpan(i * 2, 2)));
        }

        await received.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task RawClient_Mars_SessionOpenedWithTheIdentifierOfAClosedOne_KeepsWorking()
    {
        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        await using var server = await ConnectionServer.StartAsync(hosted: false, new TdsServerOptions(), AcceptAsync, async (context, cancellationToken) =>
        {
            if (context.CommandText is "canceled")
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!);
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        for (var i = 0; i < 20; i++)
        {
            await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
            await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("canceled")));
            await client.SendSmpAsync(Fin, sessionId: 0, sequenceNumber: 1, window: 4);
            await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
            Assert.Equal(Fin, (await client.ReadSmpAsync()).Flags);

            // Let the first session end
            await Task.Delay(20);
            await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch($"request{i}")));
            var response = await client.ReadSmpAsync();
            Assert.Equal(Data, response.Flags);
            Assert.True(ContainsUtf16(response.Data, $"request{i}"));
            await client.SendSmpAsync(Fin, sessionId: 0, sequenceNumber: 1, window: 4);
            Assert.Equal(Fin, (await client.ReadSmpAsync()).Flags);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConnectionClosed_HostedServerGracefulStop_EndsTheIdleConnections_ThenTheRunningRequests(bool mars, bool isRunning)
    {
        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        var recorder = new ConnectionClosedRecorder();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(hosted: true, recorder.Options, recorder.AuthenticateAsync, async (context, cancellationToken) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return CreateScalarResultSet(TdsColumnType.NVarChar, "completed");
        }, shutdownTimeout: TimeSpan.FromMinutes(2));

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars);
        if (mars)
        {
            await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
        }

        if (isRunning)
        {
            var message = RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
            await (mars ? client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, message) : client.SendAsync(message));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        else if (mars)
        {
            // The server reads the packets in order: once it answers the FIN of another session, the session 0 is open
            await client.SendSmpAsync(Syn, sessionId: 1, sequenceNumber: 0, window: 4);
            await client.SendSmpAsync(Fin, sessionId: 1, sequenceNumber: 0, window: 4);
            Assert.Equal(Fin, (await client.ReadSmpAsync()).Flags);
        }

        var stopTask = server.StopAsync();
        if (isRunning)
        {
            await Task.Delay(300);
            Assert.False(stopTask.IsCompleted);
            release.SetResult();
            var response = mars ? (await client.ReadSmpAsync()).Data : (await client.ReadMessageAsync()).Payload;
            Assert.True(ContainsUtf16(response, "completed"));
        }

        if (mars)
        {
            Assert.Equal(Fin, (await client.ReadSmpAsync()).Flags);
        }

        await stopTask.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains(recorder.Events, item => item.StartsWith("closed ", StringComparison.Ordinal));
        await Assert.ThrowsAnyAsync<IOException>(() => client.ReadMessageAsync());
    }

    [Fact]
    public async Task ConnectionClosed_HostedServerGracefulStop_EndsTheLogins()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted: true,
            new TdsServerOptions(),
            async (context, cancellationToken) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return TdsAuthenticationResult.Success("master");
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()),
            shutdownTimeout: TimeSpan.FromMinutes(2));
        using var client = await RawTdsConnection.ConnectAsync(server.Port);
        using var loggingInClient = await RawTdsConnection.ConnectAsync(server.Port);
        await loggingInClient.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData(false, "header")]
    [InlineData(true, "header")]
    [InlineData(false, "packet")]
    [InlineData(true, "packet")]
    [InlineData(false, "bulk load")]
    [InlineData(true, "bulk load")]
    public async Task HostedServerGracefulStop_CompletesTheRequestBeingReceived(bool mars, string received)
    {
        const byte Syn = 0x01, Fin = 0x04, Data = 0x08;
        var options = new TdsServerOptions
        {
            BulkLoadHandler = new TdsBulkLoadHandler
            {
                GetTableColumns = (context, cancellationToken) => ValueTask.FromResult<IReadOnlyList<TdsColumn>?>(null),
                LoadRows = (context, cancellationToken) => ValueTask.FromResult(TdsBulkLoadResult.Success()),
            },
        };
        await using var server = await ConnectionServer.StartAsync(
            hosted: true,
            options,
            AcceptAsync,
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!)),
            shutdownTimeout: TimeSpan.FromMinutes(2));

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars);
        var sequenceNumber = 0u;
        if (mars)
        {
            await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 100);
        }

        byte[] end;
        if (received is "bulk load")
        {
            await SendAsync(RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("insert bulk [dbo].[T] ([Id] Int)")));
            _ = await ReadAsync();
            end = RawTdsConnection.CreateTdsMessage(0x07, []);
        }
        else
        {
            var payload = RawTdsConnection.CreateSqlBatch("completed");
            byte[] message = [.. RawTdsConnection.CreateTdsPacket(0x01, status: 0x00, packetId: 1, payload.AsSpan(0, 8)), .. RawTdsConnection.CreateTdsPacket(0x01, status: 0x01, packetId: 2, payload.AsSpan(8))];
            var length = received is "header" ? 3 : 16;
            await SendAsync(message[..length]);
            end = message[length..];

            // Nothing tells that the server received the beginning
            await Task.Delay(1000);
        }

        var stopTask = server.StopAsync();
        await Task.Delay(300);
        Assert.False(stopTask.IsCompleted);
        await SendAsync(end);
        var response = await ReadAsync();
        if (received is "bulk load")
        {
            // The rows are invalid, but the server expected them
            Assert.True(ContainsUtf16(response, "Invalid bulk load data"));
        }
        else
        {
            Assert.True(ContainsUtf16(response, "completed"));
        }

        await stopTask.WaitAsync(TimeSpan.FromSeconds(30));

        Task SendAsync(byte[] data) => mars ? client.SendSmpAsync(Data, sessionId: 0, ++sequenceNumber, window: 100, data) : client.SendAsync(data);

        async Task<byte[]> ReadAsync()
        {
            if (!mars)
            {
                return (await client.ReadMessageAsync()).Payload;
            }

            while (true)
            {
                var packet = await client.ReadSmpAsync();
                Assert.NotEqual(Fin, packet.Flags);
                if (packet.Flags is Data)
                {
                    return packet.Data[8..];
                }
            }
        }
    }

    [Fact]
    public async Task HostedServerGracefulStop_LoginCallbackThatThrows_ClosesTheOtherConnections()
    {
        var recorder = new ConnectionClosedRecorder();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loginCount = 0;
        await using var server = await ConnectionServer.StartAsync(
            hosted: true,
            recorder.Options,
            async (context, cancellationToken) =>
            {
                if (Interlocked.Increment(ref loginCount) is 2)
                {
                    await using var registration = cancellationToken.Register(() =>
                    {
                        canceled.TrySetResult();
                        throw new InvalidOperationException("callback");
                    });
                    started.TrySetResult();
                    await canceled.Task;
                    return TdsAuthenticationResult.Fail("canceled");
                }

                return await recorder.AuthenticateAsync(context, cancellationToken);
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()),
            shutdownTimeout: TimeSpan.FromMinutes(2));
        using var idleClient = await RawTdsConnection.LoginAsync(server.Port);
        using var loggingInClient = await RawTdsConnection.ConnectAsync(server.Port);
        await loggingInClient.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));
        _ = await recorder.ReadClosedAsync();
        await Assert.ThrowsAnyAsync<IOException>(() => idleClient.ReadMessageAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_LoginTimeout_CancellationCallbackThatThrowsOrBlocks_ClosesTheConnection(bool hosted, bool blocks)
    {
        var timeProvider = new FakeTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseCallback = new ManualResetEventSlim();
        var loginCount = 0;
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions { TimeProvider = timeProvider },
            async (context, cancellationToken) =>
            {
                if (Interlocked.Increment(ref loginCount) is 1)
                {
                    // Registered last, the callback runs before the one that ends the wait of the server
                    await Task.Delay(50, CancellationToken.None);
                    _ = cancellationToken.Register(() =>
                    {
                        if (!blocks)
                        {
                            throw new InvalidOperationException("callback");
                        }

                        releaseCallback.Wait();
                    });
                    started.TrySetResult();
                    await release.Task;
                }

                return TdsAuthenticationResult.Success("master");
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        try
        {
            using var client = await RawTdsConnection.ConnectAsync(server.Port);
            await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());

            // The clock of the server only moves here, so the timeout cannot elapse before the handler starts
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            timeProvider.Advance(TdsServerOptions.DefaultLoginTimeout);
            await Assert.ThrowsAnyAsync<IOException>(() => client.ReadMessageAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            using var otherClient = await RawTdsConnection.LoginAsync(server.Port);
        }
        finally
        {
            releaseCallback.Set();
            release.TrySetResult();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawClient_SynchronousAuthenticationHandler_SeesTheTimeoutOrTheDisconnection(bool hosted, bool disconnect)
    {
        var timeProvider = new FakeTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(
            hosted,
            new TdsServerOptions { TimeProvider = timeProvider },
            (context, cancellationToken) =>
            {
                started.TrySetResult();
                isCanceled.TrySetResult(cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)));
                return ValueTask.FromResult(TdsAuthenticationResult.Success("master"));
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        using var client = await RawTdsConnection.ConnectAsync(server.Port);
        await client.SendMessageAsync(0x10, RawTdsConnection.CreateLogin7());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (disconnect)
        {
            client.Dispose();
        }
        else
        {
            timeProvider.Advance(TdsServerOptions.DefaultLoginTimeout);
        }

        Assert.True(await isCanceled.Task.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispose_CancelsTheTokensOfTheRunningRequests_BeforeItReturns(bool mars)
    {
        const byte Syn = 0x01, Data = 0x08;
        const int ConnectionCount = 20;
        var tokens = new ConcurrentQueue<CancellationToken>();
        await using var server = await ConnectionServer.StartAsync(hosted: false, new TdsServerOptions(), AcceptAsync, async (context, cancellationToken) =>
        {
            tokens.Enqueue(cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new TdsQueryResult();
        });
        var clients = new List<RawTdsConnection>();
        try
        {
            for (var i = 0; i < ConnectionCount; i++)
            {
                var client = await RawTdsConnection.LoginAsync(server.Port, mars);
                clients.Add(client);
                var message = RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
                if (mars)
                {
                    await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
                }

                await (mars ? client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, message) : client.SendAsync(message));
            }

            await WaitForAsync(() => tokens.Count is ConnectionCount);
            var stopTask = server.StopAsync();
            Assert.All(tokens, token => Assert.True(token.IsCancellationRequested));
            await stopTask;
        }
        finally
        {
            foreach (var client in clients)
            {
                client.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectionClosed_DuringABegin_RollsBackBecauseTheConnectionIsClosing(bool mars)
    {
        const byte Syn = 0x01, Data = 0x08;
        const int ConnectionCount = 50;
        var rollbacks = new ConcurrentQueue<bool>();
        using var started = new SemaphoreSlim(0);
        var options = new TdsServerOptions
        {
            TransactionHandler = async (context, cancellationToken) =>
            {
                if (context.RequestType is TdsTransactionRequestType.Begin)
                {
                    // Ignores the cancellation
                    started.Release();
                    await Task.Delay(100, CancellationToken.None);
                }
                else
                {
                    rollbacks.Enqueue(context.IsConnectionClosing);
                }

                return null;
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
        for (var i = 0; i < ConnectionCount; i++)
        {
            using var client = await RawTdsConnection.LoginAsync(server.Port, mars);
            var message = RawTdsConnection.CreateTdsMessage(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
            if (mars)
            {
                await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
            }

            await (mars ? client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, message) : client.SendAsync(message));
            Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)));
            client.Reset();
        }

        await WaitForAsync(() => rollbacks.Count is ConnectionCount);
        Assert.All(rollbacks, isConnectionClosing => Assert.True(isConnectionClosing));
    }

    [Fact]
    public async Task RawClient_CanceledBegin_WhoseRollbackFails_LogsTheError()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new CollectingLogger();
        var options = new TdsServerOptions
        {
            TransactionHandler = async (context, cancellationToken) =>
            {
                if (context.RequestType is TdsTransactionRequestType.Begin)
                {
                    // Ignores the cancellation
                    started.TrySetResult();
                    await release.Task;
                    return null;
                }

                return new TdsQueryError { Number = 60000, Message = "The rollback failed" };
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, options, AcceptAsync, (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()), logger);
        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await client.SendMessageAsync(0x06, []);
        _ = await client.ReadMessageAsync();
        release.SetResult();
        await WaitForAsync(() => logger.Entries.Any(entry => entry.Contains("60000", StringComparison.Ordinal) && entry.Contains("The rollback failed", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(7, "none")]
    [InlineData(8, "none")]
    [InlineData(7, "accepted")]
    [InlineData(7, "canceled")]
    public async Task RawClient_CanceledEndOfTransaction_ThatCompletesAnyway_IsReported(int requestType, string newTransaction)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var beginCount = 0;
        long? transactionId = -1;
        var options = new TdsServerOptions
        {
            TransactionHandler = async (context, cancellationToken) =>
            {
                var isFirstBegin = context.RequestType is TdsTransactionRequestType.Begin && Interlocked.Increment(ref beginCount) is 1;
                if (!isFirstBegin && context.RequestType is TdsTransactionRequestType.Begin == newTransaction is not "none")
                {
                    started.TrySetResult();
                    await (newTransaction is "canceled" ? Task.Delay(Timeout.Infinite, cancellationToken) : release.Task);
                }

                return null;
            },
        };
        await using var server = await ConnectionServer.StartAsync(hosted: false, options, AcceptAsync, (context, cancellationToken) =>
        {
            transactionId = context.TransactionId;
            return ValueTask.FromResult(new TdsQueryResult());
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port);
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00]));
        _ = await client.ReadMessageAsync();
        await client.SendMessageAsync(0x0E, CreateTransactionManagerPayload((ushort)requestType, newTransaction is "none" ? [0x00, 0x00] : [0x00, 0x01, 0x02, 0x00]));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await client.SendMessageAsync(0x06, []);
        await Task.Delay(100);
        release.SetResult();

        // The end of the transaction comes before the acknowledgment (DONE with the DONE_ATTN status)
        var response = new List<byte>();
        do
        {
            response.AddRange((await client.ReadMessageAsync()).Payload);
        }
        while (response is not [.., 0xFD, 0x20, _, _, _, _, _, _, _, _, _, _, _]);

        Assert.Equal((0xE3, requestType is 7 ? 9 : 10), (response[0], response[3]));
        await client.SendMessageAsync(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        _ = await client.ReadMessageAsync();
        Assert.Equal(newTransaction is "accepted", transactionId is not null);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(false, 8)]
    [InlineData(false, 9)]
    [InlineData(true, 7)]
    [InlineData(true, 9)]
    public async Task RawClient_Mars_EndOfTransaction_DoesNotWaitForTheClientToReadACanceledResponse(bool isPausedBetweenRows, int requestType)
    {
        const byte Syn = 0x01, Ack = 0x02, Data = 0x08;
        using var rowGate = new SemaphoreSlim(0);
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            AcceptAsync,
            (context, cancellationToken) => ValueTask.FromResult(isPausedBetweenRows ? CreateStreamedResult(GetRowsAsync(), new TdsColumn("Value", TdsColumnType.NVarChar)) : CreateScalarResultSet(TdsColumnType.Binary, new byte[1_000_000])));

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Syn, sessionId: 1, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x0E, CreateTransactionManagerPayload(5, [0x02, 0x00])));
        _ = await client.ReadSmpAsync();
        await client.SendSmpAsync(Data, sessionId: 1, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT")));

        // Fill the window of the session. The rows come one at a time, each in its packet, so the rows can be paused at that point.
        var rowCount = 1;
        rowGate.Release();
        for (var i = 0; i < 4; i++)
        {
            var packet = await client.ReadSmpAsync();
            Assert.Equal((Data, 1), (packet.Flags, packet.SessionId));
            if (i < 3 && ContainsUtf16(packet.Data, $"row{rowCount}"))
            {
                rowCount++;
                rowGate.Release();
            }
        }

        // The client cancels the request, and ends the transaction before it reads the rest of the response
        await client.SendSmpAsync(Data, sessionId: 1, sequenceNumber: 2, window: 4, RawTdsConnection.CreateTdsMessage(0x06, []));
        await Task.Delay(200);
        rowGate.Release(10);
        var payload = requestType is 9 ? CreateTransactionManagerPayload(9, [0x02, (byte)'s', 0x00]) : CreateTransactionManagerPayload((ushort)requestType, [0x00, 0x00]);
        await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 2, window: 8, RawTdsConnection.CreateTdsMessage(0x0E, payload));
        var response = await client.ReadSmpAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal((Data, 0), (response.Flags, response.SessionId));
        Assert.Null(RawTdsConnection.GetErrorNumber(response.Data[8..]));

        // The canceled response ends with the acknowledgment
        await client.SendSmpAsync(Ack, sessionId: 1, sequenceNumber: 2, window: 1000);
        byte[] data;
        do
        {
            data = (await client.ReadSmpAsync()).Data;
        }
        while ((data[1] & 0x01) == 0);
        Assert.Equal((0xFD, 0x20), (data[^13], data[^12]));

        async IAsyncEnumerable<IReadOnlyList<object?>> GetRowsAsync()
        {
            for (var i = 1; i < 100; i++)
            {
                // Ignores the cancellation
                await rowGate.WaitAsync(CancellationToken.None);
                yield return [$"row{i}"];
            }
        }
    }

    [Fact]
    public async Task RawClient_Mars_OpeningASession_DoesNotWaitForTheClientToReadTheCanceledResponses()
    {
        const byte Syn = 0x01, Data = 0x08;
        const int SessionCount = TdsConnectionProcessor.MaxAbandonedRequests + 1;
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            new TdsServerOptions(),
            AcceptAsync,
            (context, cancellationToken) => ValueTask.FromResult(context.CommandText is "large" ? CreateScalarResultSet(TdsColumnType.Binary, new byte[1_000_000]) : CreateScalarResultSet(TdsColumnType.NVarChar, "small")));

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        for (ushort i = 0; i < SessionCount; i++)
        {
            await client.SendSmpAsync(Syn, sessionId: i, sequenceNumber: 0, window: 4);
            await client.SendSmpAsync(Data, sessionId: i, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("large")));
            for (var j = 0; j < 4; j++)
            {
                Assert.Equal((Data, i), (await client.ReadSmpAsync()) is var packet ? (packet.Flags, packet.SessionId) : default);
            }
        }

        for (ushort i = 0; i < SessionCount; i++)
        {
            await client.SendSmpAsync(Data, sessionId: i, sequenceNumber: 2, window: 4, RawTdsConnection.CreateTdsMessage(0x06, []));
        }

        await Task.Delay(200);
        await client.SendSmpAsync(Syn, sessionId: 100, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Data, sessionId: 100, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("small")));
        var response = await client.ReadSmpAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal((Data, 100), (response.Flags, response.SessionId));
        Assert.True(ContainsUtf16(response.Data, "small"));
    }

    [Fact]
    public async Task RawClient_Mars_ControlPackets_CarryTheNumberOfTheLastDataPacketSent()
    {
        const byte Syn = 0x01, Ack = 0x02, Fin = 0x04, Data = 0x08;
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var completed = new SemaphoreSlim(0);
        await using var server = await ConnectionServer.StartAsync(hosted: false, new TdsServerOptions(), AcceptAsync, (context, cancellationToken) =>
        {
            if (context.CommandText is "large")
            {
                sending.TrySetResult();
                return ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Binary, new byte[20_000_000]));
            }

            completed.Release();
            return ValueTask.FromResult(new TdsQueryResult());
        });

        // The client does not read its socket, so the response of the session 0 delays the packets of the other sessions
        using var client = await RawTdsConnection.LoginAsync(server.Port, mars: true);
        await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 100_000);
        await client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 1, window: 100_000, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("large")));
        await sending.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(1000);

        // The server acknowledges the packets of the request of the session 1, and answers it
        await client.SendSmpAsync(Syn, sessionId: 1, sequenceNumber: 0, window: 4);
        var payload = RawTdsConnection.CreateSqlBatch("test");
        for (var i = 0; i < 4; i++)
        {
            await client.SendSmpAsync(Data, sessionId: 1, sequenceNumber: (uint)i + 1, window: 4, RawTdsConnection.CreateTdsPacket(0x01, status: i == 3 ? (byte)0x01 : (byte)0x00, packetId: (byte)(i + 1), payload.AsSpan(i * 2, 2)));
        }

        // The client closes the session 2 while its response waits
        await client.SendSmpAsync(Syn, sessionId: 2, sequenceNumber: 0, window: 4);
        await client.SendSmpAsync(Data, sessionId: 2, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, payload));
        Assert.True(await completed.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(await completed.WaitAsync(TimeSpan.FromSeconds(30)));
        await Task.Delay(200);
        await client.SendSmpAsync(Fin, sessionId: 2, sequenceNumber: 1, window: 4);
        await Task.Delay(200);

        var lastSequenceNumbers = new uint[3];
        var (isAcknowledged, isAnswered, isClosed) = (false, false, false);
        while (!isAcknowledged || !isAnswered || !isClosed)
        {
            var packet = await client.ReadSmpAsync();
            if (packet.Flags is Data)
            {
                isAnswered |= packet.SessionId is 1;
                lastSequenceNumbers[packet.SessionId]++;
            }
            else
            {
                isAcknowledged |= packet is { Flags: Ack, SessionId: 1 };
                isClosed |= packet is { Flags: Fin, SessionId: 2 };
            }

            Assert.Equal(lastSequenceNumbers[packet.SessionId], packet.SequenceNumber);
        }
    }

    [Theory]
    [InlineData(3_000)]
    [InlineData(5_000)]
    [InlineData(30_000)]
    public async Task SqlClient_EncryptOptional_LoginOfSeveralPackets(int tokenLength)
    {
        // Only the first packet of the LOGIN7 message is encrypted
        var token = RandomNumberGenerator.GetBytes(tokenLength);
        byte[]? receivedToken = null;
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            options,
            (context, cancellationToken) =>
            {
                receivedToken = context.SspiToken.ToArray();
                return ValueTask.FromResult(TdsAuthenticationResult.Success("master"));
            },
            (context, cancellationToken) => ValueTask.FromResult(CreateScalarResultSet(TdsColumnType.Int32, 7)));

        await using var connection = new SqlConnection($"Server=127.0.0.1,{server.Port};Database=master;Integrated Security=true;Encrypt=Optional;TrustServerCertificate=True;Pooling=False;Connect Timeout=20;ConnectRetryCount=0")
        {
            SspiContextProvider = new FixedSspiContextProvider(token),
        };
        await connection.OpenAsync();
        Assert.Equal(token, receivedToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        Assert.Equal(7, await command.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(int.MaxValue)]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation", Justification = "The server uses a self-signed certificate.")]
    [SuppressMessage("Security", "CA5398:Avoid hardcoded SslProtocols values", Justification = "The TLS handshake inside the PRELOGIN packets uses TLS 1.2.")]
    public async Task RawClient_LoginOnlyEncryption_ClearPacketsThatFollowTheTlsRecord(int chunkLength)
    {
        var token = RandomNumberGenerator.GetBytes(5_000);
        byte[]? receivedToken = null;
        using var tlsCertificateFiles = CreateTlsCertificateFiles();
        var options = new TdsServerOptions
        {
            TlsPfxPath = tlsCertificateFiles.PfxPath,
            TlsPfxPassword = tlsCertificateFiles.PfxPassword,
        };
        await using var server = await ConnectionServer.StartAsync(
            hosted: false,
            options,
            (context, cancellationToken) =>
            {
                receivedToken = context.SspiToken.ToArray();
                return ValueTask.FromResult(TdsAuthenticationResult.Success("master"));
            },
            (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));

        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var cancellationToken = cancellationTokenSource.Token;
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, server.Port, cancellationToken);
        await using var stream = client.GetStream();

        // ENCRYPT_OFF: only the login is encrypted
        await stream.WriteAsync(RawTdsConnection.CreateTdsMessage(0x12, [0x01, 0x00, 0x06, 0x00, 0x01, 0xFF, 0x00]), cancellationToken);
        _ = await RawTdsClient.ReadTdsMessageAsync(stream, cancellationToken);
        await using var handshakeStream = new PreLoginTlsStream(stream);
        await using var sslStream = new SslStream(handshakeStream, leaveInnerStreamOpen: true);
        await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12,
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        }, cancellationToken);

        // The bytes of the TLS record and of the packets in clear text reach the server together
        handshakeStream.Buffer = new MemoryStream();
        var login = RawTdsConnection.CreateLogin7(token);
        await sslStream.WriteAsync(RawTdsConnection.CreateTdsPacket(0x10, status: 0x00, packetId: 1, login.AsSpan(0, 4000)), cancellationToken);
        await sslStream.FlushAsync(cancellationToken);
        byte[] data = [.. handshakeStream.Buffer.ToArray(), .. RawTdsConnection.CreateTdsPacket(0x10, status: 0x01, packetId: 2, login.AsSpan(4000))];
        foreach (var chunk in data.Chunk(Math.Min(chunkLength, data.Length)))
        {
            await stream.WriteAsync(chunk, cancellationToken);
        }

        Assert.Null(RawTdsConnection.GetErrorNumber((await RawTdsClient.ReadTdsMessageAsync(stream, cancellationToken)).Payload));
        Assert.Equal(token, receivedToken);
        await stream.WriteAsync(RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT")), cancellationToken);
        Assert.Null(RawTdsConnection.GetErrorNumber((await RawTdsClient.ReadTdsMessageAsync(stream, cancellationToken)).Payload));
    }

    private sealed class FixedSspiContextProvider(byte[] token) : SspiContextProvider
    {
        protected override bool GenerateContext(ReadOnlySpan<byte> incomingBlob, System.Buffers.IBufferWriter<byte> outgoingBlobWriter, SspiAuthenticationParameters authParams)
        {
            System.Buffers.BuffersExtensions.Write(outgoingBlobWriter, token);
            return true;
        }
    }

    /// <summary>The TLS handshake of a client: its bytes are sent in PRELOGIN packets, or kept in a buffer when there is one.</summary>
    private sealed class PreLoginTlsStream(Stream stream) : Stream
    {
        private readonly MemoryStream _received = new();

        public MemoryStream? Buffer { get; set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty)
            {
                return 0;
            }

            if (_received.Position == _received.Length)
            {
                var (_, payload) = await RawTdsClient.ReadTdsMessageAsync(stream, cancellationToken);
                _received.SetLength(0);
                _received.Write(payload);
                _received.Position = 0;
            }

            return await _received.ReadAsync(buffer, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Buffer is not null)
            {
                await Buffer.WriteAsync(buffer, cancellationToken);
                return;
            }

            await stream.WriteAsync(RawTdsConnection.CreateTdsMessage(0x12, buffer.Span), cancellationToken);
        }
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ExceptionOfTheApplication_IsLogged_AndNotSentToTheClient()
    {
        var logger = new CollectingLogger();
        var queryEngineOptions = new QueryEngine.TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("customers", context => Enumerable.Range(1, 1).Select(Customer (id) => throw new InvalidCastException("secret cause")).AsQueryable());
        await using var server = await ConnectionServer.StartAsync(hosted: false, new TdsServerOptions(), AcceptAsync, QueryEngine.TdsQueryEngine.CreateQueryHandler(queryEngineOptions), logger);
        await using var connection = new SqlConnection(CreateConnectionString(server.Port, connectTimeout: 30));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM customers";
        var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteScalarAsync());
        Assert.DoesNotContain("secret", exception.Message);
        Assert.Contains(logger.Exceptions, item => item is InvalidCastException { Message: "secret cause" });
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task RawClient_SeveralQueuedRequests_DoNotHideTheAttentionOrTheDisconnection(bool hosted, bool mars, bool attention)
    {
        const byte Syn = 0x01, Data = 0x08;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(hosted, new TdsServerOptions(), AcceptAsync, async (context, cancellationToken) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                canceled.TrySetResult();
                throw;
            }

            return new TdsQueryResult();
        });

        using var client = await RawTdsConnection.LoginAsync(server.Port, mars);
        var message = RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("SELECT"));
        if (mars)
        {
            await client.SendSmpAsync(Syn, sessionId: 0, sequenceNumber: 0, window: 4);
        }

        for (var i = 1u; i <= 3; i++)
        {
            await (mars ? client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: i, window: 4, message) : client.SendAsync(message));
        }

        // Let the server read the requests
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(200);
        if (attention)
        {
            var attentionMessage = RawTdsConnection.CreateTdsMessage(0x06, []);
            await (mars ? client.SendSmpAsync(Data, sessionId: 0, sequenceNumber: 4, window: 4, attentionMessage) : client.SendAsync(attentionMessage));
        }
        else
        {
            client.ShutdownSend();
        }

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawClient_Mars_ClosedSessionsThatWaitForCanceledRequests_DoNotWaitForEachOther(bool disconnect)
    {
        const byte Syn = 0x01, Ack = 0x02, Fin = 0x04, Data = 0x08;

        // The number of canceled requests increases with each session, and the last ones wait
        const int SessionCount = (2 * TdsConnectionProcessor.MaxAbandonedRequests) - 1;
        var recorder = new ConnectionClosedRecorder();
        using var started = new SemaphoreSlim(0);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await ConnectionServer.StartAsync(hosted: false, recorder.Options, recorder.AuthenticateAsync, async (context, cancellationToken) =>
        {
            if (context.CommandText is "ignored")
            {
                started.Release();
                await release.Task;
            }

            return CreateScalarResultSet(TdsColumnType.NVarChar, context.CommandText!);
        });

        using (var client = await RawTdsConnection.LoginAsync(server.Port, mars: true))
        {
            for (var i = 0; i < SessionCount; i++)
            {
                await client.SendSmpAsync(Syn, sessionId: (ushort)i, sequenceNumber: 0, window: 4);
                await client.SendSmpAsync(Data, sessionId: (ushort)i, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("ignored")));
                Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)));
            }

            for (var i = 0; i < SessionCount; i++)
            {
                await client.SendSmpAsync(Data, sessionId: (ushort)i, sequenceNumber: 2, window: 4, RawTdsConnection.CreateTdsMessage(0x06, []));
                Assert.Equal(Data, (await ReadAsync(client)).Flags);
            }

            for (var i = 0; i < SessionCount; i++)
            {
                await client.SendSmpAsync(Fin, sessionId: (ushort)i, sequenceNumber: 2, window: 4);
                Assert.Equal(Fin, (await ReadAsync(client)).Flags);
            }

            release.SetResult();
            if (!disconnect)
            {
                await client.SendSmpAsync(Syn, sessionId: 100, sequenceNumber: 0, window: 4);
                await client.SendSmpAsync(Data, sessionId: 100, sequenceNumber: 1, window: 4, RawTdsConnection.CreateTdsMessage(0x01, RawTdsConnection.CreateSqlBatch("next")));
                Assert.True(ContainsUtf16((await ReadAsync(client).WaitAsync(TimeSpan.FromSeconds(20))).Data, "next"));
            }
        }

        _ = await recorder.ReadClosedAsync();

        static async Task<(byte Flags, byte[] Data)> ReadAsync(RawTdsConnection client)
        {
            while (true)
            {
                var packet = await client.ReadSmpAsync();
                if (packet.Flags is not Ack)
                {
                    return (packet.Flags, packet.Data);
                }
            }
        }
    }

    /// <summary>Records the calls of the handlers, with the identifier of their connection.</summary>
    private sealed class ConnectionClosedRecorder
    {
        private readonly System.Threading.Channels.Channel<TdsConnectionClosedContext> _closed = System.Threading.Channels.Channel.CreateUnbounded<TdsConnectionClosedContext>();

        public ConnectionClosedRecorder()
        {
            Options.ConnectionClosedHandler = (context, cancellationToken) =>
            {
                Events.Enqueue($"closed {context.ConnectionId}");
                _closed.Writer.TryWrite(context);
                return ThrowOnClosed ? throw new InvalidOperationException("closed") : ValueTask.CompletedTask;
            };
        }

        public bool ThrowOnClosed { get; init; }

        public TdsServerOptions Options { get; } = new();

        public ConcurrentQueue<string> Events { get; } = new();

        public ValueTask<TdsAuthenticationResult> AuthenticateAsync(TdsAuthenticationContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Events.Enqueue($"authenticate {context.ConnectionId}");
            return ValueTask.FromResult(TdsAuthenticationResult.Success("master", CreateUserContext("user")));
        }

        public ValueTask<TdsQueryResult> QueryAsync(TdsQueryContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Events.Enqueue($"query {context.ConnectionId}");
            return ValueTask.FromResult(new TdsQueryResult());
        }

        public async Task<TdsConnectionClosedContext> ReadClosedAsync()
        {
            return await _closed.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>A server that is either standalone, or hosted by Kestrel.</summary>
    private sealed class ConnectionServer : IAsyncDisposable
    {
        private readonly TdsServer? _server;
        private readonly WebApplication? _app;

        private ConnectionServer(TdsServer? server, WebApplication? app, int port)
        {
            _server = server;
            _app = app;
            Port = port;
        }

        public int Port { get; }

        public static async Task<ConnectionServer> StartAsync(bool hosted, TdsServerOptions options, TdsAuthenticationDelegate authenticate, TdsQueryDelegate query, ILogger? logger = null, Action<Socket>? onConnected = null, TimeSpan? shutdownTimeout = null)
        {
            if (!hosted)
            {
                options.AddTcpListener(0, IPAddress.Loopback);
                var server = new TdsServer(options, authenticate, query, logger);
                await server.StartAsync();
                return new ConnectionServer(server, app: null, Assert.Single(server.Ports));
            }

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureEndpointDefaults(endpoint => endpoint.Use(next => connection =>
            {
                onConnected?.Invoke(connection.Features.Get<IConnectionSocketFeature>()!.Socket);
                return next(connection);
            })));
            builder.Services.Configure<HostOptions>(hostOptions => hostOptions.ShutdownTimeout = shutdownTimeout ?? TimeSpan.FromSeconds(1));
            builder.AddTdsServer(hostedOptions =>
            {
                hostedOptions.AddTcpListener(0, IPAddress.Loopback);
                hostedOptions.TcpKeepAliveTime = options.TcpKeepAliveTime;
                hostedOptions.LoginTimeout = options.LoginTimeout;
                hostedOptions.TimeProvider = options.TimeProvider;
                hostedOptions.MaxMarsSessions = options.MaxMarsSessions;
                hostedOptions.BulkLoadHandler = options.BulkLoadHandler;
            });

            var app = builder.Build();
            app.MapTdsHandlers(authenticate, query);
            if (options.TransactionHandler is { } transactionHandler)
            {
                app.MapTdsTransactionHandler(transactionHandler);
            }

            if (options.ConnectionClosedHandler is { } connectionClosedHandler)
            {
                app.MapTdsConnectionClosedHandler(connectionClosedHandler);
            }

            await app.StartAsync();
            return new ConnectionServer(server: null, app, new Uri(Assert.Single(app.Urls)).Port);
        }

        public async Task StopAsync()
        {
            _server?.Dispose();
            if (_app is not null)
            {
                await _app.StopAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }
        }
    }

    private static bool ContainsUtf16(byte[] data, string value) => data.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes(value)) >= 0;

    private sealed class DisposableState : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }

    private static string CreateConnectionString(int port, string userName = "sa", string password = "Password123!", string encrypt = "Optional", bool trustServerCertificate = true, int connectTimeout = 5)
    {
        return $"Server={IPAddress.Loopback},{port};User ID={userName};Password={password};Database=master;Encrypt={encrypt};TrustServerCertificate={(trustServerCertificate ? "True" : "False")};Pooling=False;Connect Timeout={connectTimeout}";
    }

    private static string CreateStrictConnectionString(int port, string serverCertificatePath)
    {
        return CreateConnectionString(port, encrypt: "Strict", trustServerCertificate: false, connectTimeout: 15) + $";Server Certificate={serverCertificatePath}";
    }

    private static TlsCertificateFiles CreateTlsCertificateFiles()
    {
        var directoryPath = Path.Combine(AppContext.BaseDirectory, "certificates", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directoryPath);

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(sanBuilder.Build());

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        const string PfxPassword = "Password123!";

        var pfxPath = Path.Combine(directoryPath, "server.pfx");
        File.WriteAllBytes(pfxPath, certificate.Export(X509ContentType.Pfx, PfxPassword));

        var pemCertificatePath = Path.Combine(directoryPath, "server.crt.pem");
        File.WriteAllText(pemCertificatePath, certificate.ExportCertificatePem());

        var pemPrivateKeyPath = Path.Combine(directoryPath, "server.key.pem");
        File.WriteAllText(pemPrivateKeyPath, rsa.ExportPkcs8PrivateKeyPem());

        return new TlsCertificateFiles(directoryPath, pfxPath, PfxPassword, pemCertificatePath, pemPrivateKeyPath);
    }

    private sealed class TlsCertificateFiles : IDisposable
    {
        private readonly string _directoryPath;

        public TlsCertificateFiles(string directoryPath, string pfxPath, string pfxPassword, string pemCertificatePath, string pemPrivateKeyPath)
        {
            _directoryPath = directoryPath;
            PfxPath = pfxPath;
            PfxPassword = pfxPassword;
            PemCertificatePath = pemCertificatePath;
            PemPrivateKeyPath = pemPrivateKeyPath;
        }

        public string PfxPath { get; }

        public string PfxPassword { get; }

        public string PemCertificatePath { get; }

        public string PemPrivateKeyPath { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directoryPath, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed record Customer(int Id, string Name);

}
