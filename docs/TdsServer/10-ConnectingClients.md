---
title: Connecting clients
description: The connection strings and client APIs that work with the server, from logins to stored procedure calls.
---

The server speaks the protocol of SQL Server, so clients connect with their usual SQL Server API. The library is tested with `Microsoft.Data.SqlClient`, which this page uses, and with the ODBC drivers of SQL Server (see [Connect with ODBC](#connect-with-odbc)).

## Connection strings

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_ConnectionString;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

| Keyword | Use |
| --- | --- |
| `Server` / `Data Source` | `host,port`, with a comma. Without a port, the client uses 1433. `host\instance` needs the [SQL Server Browser responder](#connect-with-an-instance-name). |
| `User ID`, `Password` | Sent to the authentication handler ([UserName](cref:Meziantou.Framework.Tds.Handler.TdsAuthenticationContext.UserName), `Password`). |
| `Initial Catalog` / `Database` | Sent to the authentication handler (`Database`). The database the client sees after the login is the one the handler returns. |
| `Application Name` | Sent to the authentication handler ([ApplicationName](cref:Meziantou.Framework.Tds.Handler.TdsAuthenticationContext.ApplicationName)). |
| `Encrypt` | `Optional` to connect to a server without a certificate. See [Encryption](09-Encryption.md). |
| `TrustServerCertificate` | `True` to accept a self-signed certificate, in tests. |
| `Connect Timeout`, `Command Timeout` | As with SQL Server. A command timeout cancels the request on the server. |
| `MultipleActiveResultSets` | `True` to keep several readers open on one connection. See [Concurrency](05-HandlingQueries.md#concurrency). |
| `Integrated Security` | `True` for Windows authentication, when the authentication handler runs the SSPI exchange. See [Integrated Windows authentication](04-Authentication.md#integrated-windows-authentication-sspi). |

Do not set an `Authentication` mode other than SQL Password: the server does not support Microsoft Entra ID authentication.

## Connect with an instance name

A client given an instance name (`host\instance`) instead of a port asks the SQL Server Browser service of the host for the port, on UDP port 1434. Call [EnableSqlServerBrowser](cref:Meziantou.Framework.Tds.TdsServerOptions.EnableSqlServerBrowser) to answer these requests with the port of the first TCP endpoint:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_SqlServerBrowser;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

In an ASP.NET Core application, the responder starts and stops with the application:

<!-- ref:../../samples/Meziantou.Framework.TdsServer.Samples/Examples.cs;region=TdsServer_SqlServerBrowserHosted;format=md-fenced-code-block;dedent=true -->
```csharp
builder.AddTdsServer(options =>
{
    options.AddTcpListener(port: 14330, bindAddress: IPAddress.Any);
    options.EnableSqlServerBrowser("SALES", bindAddress: IPAddress.Any); // UDP port 1434
});
```
<!-- endref -->

- The responder answers the requests for one instance name, without case sensitivity, and the requests that list the instances of the host. It ignores the requests for the dedicated administrator connection (DAC).
- The client also sends the instance name when it connects. The TCP endpoints accept any instance name, so a client that reaches the port another way, without the SQL Server Browser, connects too.
- Clients only send their requests to port 1434, and one program can listen on it per address. It fails to start when the port is in use, for instance by the SQL Server Browser service of a local SQL Server.
- Like the TCP endpoints, it binds to the loopback address by default. Pass `bindAddress` to answer the clients of other machines.
- For more settings (the server name, an existing [TdsSqlServerBrowserOptions](cref:Meziantou.Framework.Tds.TdsSqlServerBrowserOptions)), set [SqlServerBrowser](cref:Meziantou.Framework.Tds.TdsServerOptions.SqlServerBrowser). With [TdsServer](cref:Meziantou.Framework.Tds.TdsServer), port `0` binds a free UDP port, which [SqlServerBrowserPort](cref:Meziantou.Framework.Tds.TdsServer.SqlServerBrowserPort) returns, to test the protocol without the client.

## Run queries

A command without parameters reaches the query handler as a SQL batch, a command with parameters as a call to `sp_executesql`. See [Handling queries](05-HandlingQueries.md#request-types). The results are read as usual, including several result sets and informational messages:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_ReadResultSets;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

## Call stored procedures

Set `CommandType.StoredProcedure`, and the name of the procedure as the command text (`connection` is an open `SqlConnection`):

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_CallStoredProcedure;format=md-fenced-code-block;dedent=true -->
```csharp
await using var command = connection.CreateCommand();
command.CommandType = CommandType.StoredProcedure;
command.CommandText = "GetCustomerName";
command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 1 });

var name = await command.ExecuteScalarAsync();
Assert.Equal("Alice", name);
```
<!-- endref -->

The query handler receives the name in [ProcedureName](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.ProcedureName) and the parameters in [Parameters](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.Parameters). With the [query engine](07-QueryEngine.md#stored-procedures), the call runs the delegate registered under that name.

## Connect with ODBC

Applications such as Visual FoxPro, Access and Excel connect through an ODBC driver. The library is tested with the `SQL Server` driver, which is part of Windows. It speaks an older version of the protocol, TDS 7.1, so it reads the date and time types as text (see [Column types](06-ReturningResults.md#column-types)). The tests also run with `ODBC Driver 17 for SQL Server` and `ODBC Driver 18 for SQL Server` on the machines where they are installed. A connection string names the driver, the host and port of the server, and the credentials the authentication handler receives: `Driver={SQL Server};Server=127.0.0.1,1433;Database=Sales;Uid=app;Pwd=...`.

`ODBC Driver 18 for SQL Server` encrypts the connection by default. Add `Encrypt=no` when the server has no certificate, or configure one (see [Encryption](09-Encryption.md)).

## What clients see

- `ExecuteNonQuery` returns -1, unless the handler sets [RecordsAffected](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.RecordsAffected).
- The connection stays open after an error returned by the server, unless its severity is 20 or more. See [Return an error](06-ReturningResults.md#return-an-error).
- `BeginTransaction` works, even without a transaction handler. See [Transactions](05-HandlingQueries.md#transactions).
