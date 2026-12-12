using System.Data;
using System.Data.Odbc;
using System.Globalization;
using System.Net;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Xunit;
using Microsoft.Win32;

namespace Meziantou.Framework.Tds.Tests;

/// <summary>
/// Connects with the ODBC drivers of SQL Server installed on the machine. Applications such as Visual FoxPro, Access
/// and Excel connect through them, and they read the responses differently from SqlClient. The SQL Server driver is
/// part of Windows and speaks TDS 7.1. The tests of a driver that is not installed are skipped.
/// </summary>
[RunIf(TestOperatingSystems.Windows, TestGlobalizationMode.NotInvariant)]
public sealed class TdsServerOdbcTests
{
    public static TheoryData<string> Drivers => ["SQL Server", "ODBC Driver 17 for SQL Server", "ODBC Driver 18 for SQL Server"];

    [Theory]
    [MemberData(nameof(Drivers))]
    public async Task Odbc_Login_ReportsTheUserAndTheDatabase(string driver)
    {
        TdsAuthenticationContext? login = null;
        using var server = await StartServerAsync(
            driver,
            authenticationHandler: (context, cancellationToken) =>
            {
                login = context;
                return ValueTask.FromResult(TdsAuthenticationResult.Success("Sales"));
            });

        using var connection = new OdbcConnection(GetConnectionString(driver, server, database: "Sales"));
        connection.Open();

        Assert.Equal("Sales", connection.Database);
        Assert.NotNull(login);
        Assert.Equal("app", login.UserName);
        Assert.Equal("Password123!", login.Password);
        Assert.Equal("Sales", login.Database);
    }

    [Theory]
    [MemberData(nameof(Drivers))]
    public async Task Odbc_Login_Rejected_ThrowsOdbcException(string driver)
    {
        using var server = await StartServerAsync(
            driver,
            authenticationHandler: (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Fail("Invalid password")));

        using var connection = new OdbcConnection(GetConnectionString(driver, server));

        var exception = Assert.Throws<OdbcException>(connection.Open);
        Assert.Contains("Invalid password", exception.Message);
    }

    [Theory]
    [MemberData(nameof(Drivers))]
    public async Task Odbc_Query_ReadsEveryColumnType(string driver)
    {
        var id = new Guid("6f9619ff-8b86-d011-b42d-00c04fc964ff");
        using var server = await StartServerAsync(driver, queryHandler: (context, cancellationToken) =>
        {
            var resultSet = new TdsResultSet();
            resultSet.Columns.Add(new TdsColumn("TinyInt", TdsColumnType.TinyInt));
            resultSet.Columns.Add(new TdsColumn("SmallInt", TdsColumnType.SmallInt));
            resultSet.Columns.Add(new TdsColumn("Int", TdsColumnType.Int32));
            resultSet.Columns.Add(new TdsColumn("BigInt", TdsColumnType.Int64));
            resultSet.Columns.Add(new TdsColumn("Bit", TdsColumnType.Boolean));
            resultSet.Columns.Add(new TdsColumn("Real", TdsColumnType.Real));
            resultSet.Columns.Add(new TdsColumn("Float", TdsColumnType.Double));
            resultSet.Columns.Add(new TdsColumn("Decimal", TdsColumnType.Decimal) { Scale = 2 });
            resultSet.Columns.Add(new TdsColumn("Money", TdsColumnType.Money));
            resultSet.Columns.Add(new TdsColumn("NVarChar", TdsColumnType.NVarChar) { MaxLength = 50 });
            resultSet.Columns.Add(new TdsColumn("NVarCharMax", TdsColumnType.NVarChar));
            resultSet.Columns.Add(new TdsColumn("Char", TdsColumnType.Char) { MaxLength = 5 });
            resultSet.Columns.Add(new TdsColumn("VarChar", TdsColumnType.VarChar) { MaxLength = 50 });
            resultSet.Columns.Add(new TdsColumn("VarCharMax", TdsColumnType.VarChar));
            resultSet.Columns.Add(new TdsColumn("NChar", TdsColumnType.NChar) { MaxLength = 3 });
            resultSet.Columns.Add(new TdsColumn("Text", TdsColumnType.Text));
            resultSet.Columns.Add(new TdsColumn("NText", TdsColumnType.NText));
            resultSet.Columns.Add(new TdsColumn("Binary", TdsColumnType.Binary) { MaxLength = 10 });
            resultSet.Columns.Add(new TdsColumn("Guid", TdsColumnType.Guid));
            resultSet.Columns.Add(new TdsColumn("DateTime", TdsColumnType.DateTime));
            resultSet.Columns.Add(new TdsColumn("Null", TdsColumnType.Int32));
            resultSet.Rows.Add([(byte)1, (short)2, 3, 4L, true, 1.5f, 2.5d, 12.34m, 56.78m, "café", new string('x', 9000), "ab", "café", new string('é', 9000), "é", "café", new string('日', 9000), new byte[] { 1, 2, 3 }, id, new DateTime(2026, 12, 2, 15, 30, 45), null]);

            var result = new TdsQueryResult();
            result.ResultSets.Add(resultSet);
            return ValueTask.FromResult(result);
        });

        using var connection = new OdbcConnection(GetConnectionString(driver, server));
        connection.Open();
        using var command = new OdbcCommand("SELECT * FROM AllTypes", connection);
        using var reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal(1, Convert.ToInt32(reader["TinyInt"], CultureInfo.InvariantCulture));
        Assert.Equal(2, Convert.ToInt32(reader["SmallInt"], CultureInfo.InvariantCulture));
        Assert.Equal(3, Convert.ToInt32(reader["Int"], CultureInfo.InvariantCulture));
        Assert.Equal(4L, Convert.ToInt64(reader["BigInt"], CultureInfo.InvariantCulture));
        Assert.True(Convert.ToBoolean(reader["Bit"], CultureInfo.InvariantCulture));
        Assert.Equal(1.5d, Convert.ToDouble(reader["Real"], CultureInfo.InvariantCulture));
        Assert.Equal(2.5d, Convert.ToDouble(reader["Float"], CultureInfo.InvariantCulture));
        Assert.Equal(12.34m, Convert.ToDecimal(reader["Decimal"], CultureInfo.InvariantCulture));
        Assert.Equal(56.78m, Convert.ToDecimal(reader["Money"], CultureInfo.InvariantCulture));
        Assert.Equal("café", reader["NVarChar"]);
        Assert.Equal(new string('x', 9000), reader["NVarCharMax"]);
        Assert.Equal("ab   ", reader["Char"]);
        Assert.Equal("café", reader["VarChar"]);
        Assert.Equal(new string('é', 9000), reader["VarCharMax"]);
        Assert.Equal("é  ", reader["NChar"]);
        Assert.Equal("café", reader["Text"]);
        Assert.Equal(new string('日', 9000), reader["NText"]);
        Assert.Equal([1, 2, 3], (byte[])reader["Binary"]);
        Assert.Equal(id, Guid.Parse(Convert.ToString(reader["Guid"], CultureInfo.InvariantCulture)!));
        Assert.Equal(new DateTime(2026, 12, 2, 15, 30, 45), reader["DateTime"]);
        Assert.True(reader.IsDBNull(reader.GetOrdinal("Null")));
        Assert.False(reader.Read());
    }

    [Theory]
    [MemberData(nameof(Drivers))]
    public async Task Odbc_Query_ReadsSeveralResultSets(string driver)
    {
        using var server = await StartServerAsync(driver, queryHandler: (context, cancellationToken) =>
        {
            var result = new TdsQueryResult();
            for (var i = 1; i <= 2; i++)
            {
                var resultSet = new TdsResultSet();
                resultSet.Columns.Add(new TdsColumn("Value", TdsColumnType.Int32));
                resultSet.Rows.Add([i]);
                result.ResultSets.Add(resultSet);
            }

            return ValueTask.FromResult(result);
        });

        using var connection = new OdbcConnection(GetConnectionString(driver, server));
        connection.Open();
        using var command = new OdbcCommand("SELECT 1; SELECT 2", connection);
        using var reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.True(reader.NextResult());
        Assert.True(reader.Read());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.False(reader.NextResult());
    }

    [Theory]
    [MemberData(nameof(Drivers))]
    public async Task Odbc_ParameterizedQuery_ReceivesTheParameters(string driver)
    {
        TdsQueryContext? query = null;
        using var server = await StartServerAsync(driver, queryHandler: (context, cancellationToken) =>
        {
            query = context;
            var resultSet = new TdsResultSet();
            resultSet.Columns.Add(new TdsColumn("Name", TdsColumnType.NVarChar) { MaxLength = 50 });
            resultSet.Rows.Add(["Contoso"]);
            var result = new TdsQueryResult();
            result.ResultSets.Add(resultSet);
            return ValueTask.FromResult(result);
        });

        using var connection = new OdbcConnection(GetConnectionString(driver, server));
        connection.Open();
        using var command = new OdbcCommand("SELECT Name FROM Customers WHERE Id = ? AND Region = ?", connection);
        command.Parameters.Add(new OdbcParameter { OdbcType = OdbcType.Int, Value = 42 });
        command.Parameters.Add(new OdbcParameter { OdbcType = OdbcType.NVarChar, Size = 20, Value = "West" });

        Assert.Equal("Contoso", command.ExecuteScalar());

        // The drivers send the command as a call to sp_executesql: the SQL text, the declarations, then the values
        Assert.NotNull(query);
        Assert.Equal("sp_executesql", query.ProcedureName);
        Assert.Contains("Customers", query.Parameters[0].AsString());
        var values = query.Parameters.Skip(2).Select(parameter => parameter.Value).ToList();
        Assert.Contains(42, values);
        Assert.Contains("West", values);
    }

    [Theory]
    [MemberData(nameof(Drivers))]
    public async Task Odbc_StoredProcedure_ReadsTheOutputParameterAndTheReturnValue(string driver)
    {
        TdsQueryContext? query = null;
        using var server = await StartServerAsync(driver, queryHandler: (context, cancellationToken) =>
        {
            query = context;
            var result = new TdsQueryResult { ReturnValue = 7 };
            result.OutputParameters.Add(new TdsOutputParameter("@total", TdsColumnType.Int32, 42));
            return ValueTask.FromResult(result);
        });

        using var connection = new OdbcConnection(GetConnectionString(driver, server));
        connection.Open();
        using var command = new OdbcCommand("{? = CALL dbo.GetTotal(?, ?)}", connection);
        var returnValue = command.Parameters.Add(new OdbcParameter("@RETURN_VALUE", OdbcType.Int) { Direction = ParameterDirection.ReturnValue });
        command.Parameters.Add(new OdbcParameter("@region", OdbcType.NVarChar, 20) { Value = "West" });
        var total = command.Parameters.Add(new OdbcParameter("@total", OdbcType.Int) { Direction = ParameterDirection.Output });
        command.ExecuteNonQuery();

        Assert.Equal(7, (int)returnValue.Value!);
        Assert.Equal(42, (int)total.Value!);
        Assert.NotNull(query);
        Assert.Equal("dbo.GetTotal", query.ProcedureName);
    }

    [Theory]
    [MemberData(nameof(Drivers))]
    public async Task Odbc_Error_ThrowsOdbcException(string driver)
    {
        using var server = await StartServerAsync(driver, queryHandler: (context, cancellationToken) =>
            ValueTask.FromResult(TdsQueryResult.FromError(new TdsQueryError { Number = 50001, Message = "Boom" })));

        using var connection = new OdbcConnection(GetConnectionString(driver, server));
        connection.Open();
        using var command = new OdbcCommand("SELECT 1", connection);

        var exception = Assert.Throws<OdbcException>(() => command.ExecuteNonQuery());
        Assert.Contains("Boom", exception.Message);
        Assert.Equal(50001, exception.Errors[0].NativeError);
    }

    private static string GetConnectionString(string driver, TdsServer server, string database = "master")
    {
        // ODBC Driver 18 encrypts by default; the server has no certificate
        return $"Driver={{{driver}}};Server=127.0.0.1,{server.Ports[0]};Database={database};Uid=app;Pwd=Password123!;Encrypt=no";
    }

    private static async Task<TdsServer> StartServerAsync(string driver, TdsAuthenticationDelegate? authenticationHandler = null, TdsQueryDelegate? queryHandler = null)
    {
        global::Xunit.Assert.SkipUnless(IsDriverInstalled(driver), $"The ODBC driver '{driver}' is not installed.");

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        var server = new TdsServer(
            options,
            authenticationHandler ?? ((context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master"))),
            queryHandler ?? ((context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult())));

        await server.StartAsync();
        return server;
    }

    private static bool IsDriverInstalled(string driver)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var drivers = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers");
        return drivers?.GetValue(driver) is "Installed";
    }
}
