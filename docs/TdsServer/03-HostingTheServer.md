---
title: Hosting the server
description: Run the server in an ASP.NET Core application or on its own, choose its endpoints, and set its limits and logging.
---

The server runs in one of two ways:

- **In an ASP.NET Core application** ([AddTdsServer](cref:Meziantou.Framework.Tds.Hosting.TdsServerBuilderExtensions.AddTdsServer)): Kestrel accepts the connections, and the server starts, stops and logs with the application. Use it for a service.
- **On its own** ([TdsServer](cref:Meziantou.Framework.Tds.TdsServer)): you start and dispose it yourself. Use it in tests and small tools.

Both take the same [TdsServerOptions](cref:Meziantou.Framework.Tds.TdsServerOptions) and the same two callbacks.

## Host the server in ASP.NET Core

Call [AddTdsServer](cref:Meziantou.Framework.Tds.Hosting.TdsServerBuilderExtensions.AddTdsServer) on the application builder to add the endpoints, then register the callbacks on the built application:

<!-- ref:../../samples/Meziantou.Framework.TdsServer.Samples/ReadmeExamples.cs;region=TdsServer_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddTdsServer(options =>
{
    options.AddTcpListener(port: 14330, bindAddress: IPAddress.Loopback);
});

var app = builder.Build();
app.MapTdsHandlers(
    authenticate: (context, cancellationToken) =>
    {
        if (context.UserName == "sa" && context.Password == "Password123!")
        {
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, "42"),
                new Claim(ClaimTypes.Name, context.UserName ?? "sa"),
            ],
            authenticationType: "password");
            return ValueTask.FromResult(TdsAuthenticationResult.Success(userContext: new ClaimsPrincipal(identity)));
        }

        return ValueTask.FromResult(TdsAuthenticationResult.Fail("Login failed"));
    },
    query: (context, cancellationToken) =>
    {
        var user = context.UserContext;

        var resultSet = new TdsResultSet();
        resultSet.Columns.Add(new TdsColumn("Message", TdsColumnType.NVarChar));
        resultSet.Rows.Add(["Hello from TDS server"]);

        var result = new TdsQueryResult();
        result.ResultSets.Add(resultSet);
        return ValueTask.FromResult(result);
    });

app.Run();
```
<!-- endref -->

The callbacks are registered with:

| Method | Registers |
| --- | --- |
| `MapTdsHandlers(authenticate, query)` | Both callbacks |
| `MapTdsAuthenticationHandler(handler)` | The authentication callback |
| `MapTdsQueryHandler(handler)` | The query callback |
| `MapTdsQueryEngine(options)` | The [query engine](07-QueryEngine.md) as the query callback |
| `MapTdsBulkLoadHandler(handler)` | The [bulk load](11-BulkLoads.md) callbacks, in [TdsServerOptions.BulkLoadHandler](cref:Meziantou.Framework.Tds.TdsServerOptions.BulkLoadHandler) |
| `MapTdsTransactionHandler(handler)` | The [transaction](05-HandlingQueries.md#transactions) callback, in [TdsServerOptions.TransactionHandler](cref:Meziantou.Framework.Tds.TdsServerOptions.TransactionHandler) |
| `MapTdsConnectionClosedHandler(handler)` | The callback invoked when an authenticated connection closes, in [TdsServerOptions.ConnectionClosedHandler](cref:Meziantou.Framework.Tds.TdsServerOptions.ConnectionClosedHandler) |

Without an authentication callback, every login fails with "No authentication handler configured"; without a query callback, every request returns the error 50003 "No query handler configured".

The callbacks are registered after `Build`, so they can use the services of the application through `app.Services`. They are shared by all the connections and can run concurrently: anything they capture must be thread-safe.

### Serve HTTP from the same application

[AddTdsServer](cref:Meziantou.Framework.Tds.Hosting.TdsServerBuilderExtensions.AddTdsServer) declares its endpoints to Kestrel in code. Kestrel then ignores the URLs configured with `ASPNETCORE_URLS`, `--urls` or `UseUrls`, and logs "Overriding address(es)". If the application also serves HTTP, declare the HTTP endpoints in code too:

<!-- ref:../../samples/Meziantou.Framework.TdsServer.Samples/Examples.cs;region=TdsServer_ServeHttpToo;format=md-fenced-code-block;dedent=true -->
```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddTdsServer(options => options.AddTcpListener(port: 14330));

// AddTdsServer declares Kestrel endpoints in code, so Kestrel no longer binds the default HTTP URLs
builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenLocalhost(5000));

var app = builder.Build();
app.MapGet("/health", () => "OK");
app.MapTdsHandlers(
    authenticate: (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
    query: (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()));
app.Run();
```
<!-- endref -->

At startup, Kestrel logs the TDS endpoints as `Now listening on: http://…`: the scheme is the one Kestrel uses for all its endpoints, the protocol on that port is TDS.

## Run the server on its own

Create a [TdsServer](cref:Meziantou.Framework.Tds.TdsServer) with the options and the two callbacks, call [StartAsync](cref:Meziantou.Framework.Tds.TdsServer.StartAsync), and dispose it to stop:

<!-- ref:../../samples/Meziantou.Framework.TdsServer.Samples/Examples.cs;region=TdsServer_StandaloneWithLogging;format=md-fenced-code-block;dedent=true -->
```csharp
using var loggerFactory = LoggerFactory.Create(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Debug));

var options = new TdsServerOptions();
options.AddTcpListener(port: 14330);

using var server = new TdsServer(
    options,
    authenticationHandler: (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
    queryHandler: (context, cancellationToken) => ValueTask.FromResult(new TdsQueryResult()),
    logger: loggerFactory.CreateLogger<TdsServer>());
await server.StartAsync();

Console.WriteLine("Listening on port " + server.Ports[0] + ". Press Enter to stop.");
Console.ReadLine();
```
<!-- endref -->

- [StartAsync](cref:Meziantou.Framework.Tds.TdsServer.StartAsync) binds every endpoint, then returns: connections are accepted in the background. If one endpoint cannot be bound, the others are released and the exception is thrown. Its cancellation token only cancels the start: once the server is started, dispose it to stop it.
- [Ports](cref:Meziantou.Framework.Tds.TdsServer.Ports) lists the bound ports. Use port `0` to get a free port, for instance in tests run in parallel.
- [Dispose](cref:Meziantou.Framework.Tds.TdsServer.Dispose) stops listening and cancels the token of the requests in progress. It waits neither for the handlers, nor for the callbacks registered on their token. The server cannot be started again.
- The logger is optional. Without it, connections that fail to negotiate, to log in or to answer a query fail silently. With it, exceptions thrown by the query handler are logged as errors, and failed negotiations and connections closed by an exception at the `Debug` level.

## Endpoints

`AddTcpListener(port, bindAddress)` adds an endpoint. The port defaults to `1433`, the SQL Server port, and the address to the loopback address (`127.0.0.1`), which only accepts connections from the local machine. Without any call, the server listens on `127.0.0.1:1433`.

To accept connections from other machines, bind to `IPAddress.Any` (IPv4), `IPAddress.IPv6Any`, or the address of one network interface, and [configure TLS](09-Encryption.md) first:

<!-- ref:../../samples/Meziantou.Framework.TdsServer.Samples/Examples.cs;region=TdsServer_ServerOptions;format=md-fenced-code-block;dedent=true -->
```csharp
builder.AddTdsServer(options =>
{
    options.AddTcpListener(port: 1433, bindAddress: IPAddress.Any); // every IPv4 interface
    options.AddTcpListener(port: 1433, bindAddress: IPAddress.IPv6Any);
    options.PacketSize = 8192; // largest size of the packets
    options.MaxMessageSize = 64 * 1024 * 1024; // largest request a client can send
    options.TlsPfxPath = "certificates/server.pfx";
    options.TlsPfxPassword = builder.Configuration["Tds:CertificatePassword"];
});
```
<!-- endref -->

## Options

| Option | Default | Description |
| --- | --- | --- |
| [PacketSize](cref:Meziantou.Framework.Tds.TdsServerOptions.PacketSize) | 4096 | The largest size of the packets the server writes, from [MinimumPacketSize](cref:Meziantou.Framework.Tds.TdsServerOptions.MinimumPacketSize) (512) to [MaximumPacketSize](cref:Meziantou.Framework.Tds.TdsServerOptions.MaximumPacketSize) (65535). The client can ask for a smaller one: see [Packet size](#packet-size). |
| [MaxMessageSize](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxMessageSize) | 16 MB ([DefaultMaxMessageSize](cref:Meziantou.Framework.Tds.TdsServerOptions.DefaultMaxMessageSize)) | The largest request a client can send, at least [MaximumPacketSize](cref:Meziantou.Framework.Tds.TdsServerOptions.MaximumPacketSize). |
| [RequireEncryption](cref:Meziantou.Framework.Tds.TdsServerOptions.RequireEncryption) | `false` | Rejects the clients that do not encrypt. See [Encryption](09-Encryption.md). |
| [TlsPfxPath](cref:Meziantou.Framework.Tds.TdsServerOptions.TlsPfxPath), [TlsPfxPassword](cref:Meziantou.Framework.Tds.TdsServerOptions.TlsPfxPassword) | none | The TLS certificate, as a PFX file. |
| [TlsPemCertificatePath](cref:Meziantou.Framework.Tds.TdsServerOptions.TlsPemCertificatePath), [TlsPemPrivateKeyPath](cref:Meziantou.Framework.Tds.TdsServerOptions.TlsPemPrivateKeyPath) | none | The TLS certificate, as PEM files. |
| [SqlServerBrowser](cref:Meziantou.Framework.Tds.TdsServerOptions.SqlServerBrowser) | none | Answers the SQL Server Browser requests, so clients can connect with an instance name. See [Connect with an instance name](10-ConnectingClients.md#connect-with-an-instance-name). |
| [ServerVersion](cref:Meziantou.Framework.Tds.TdsServerOptions.ServerVersion) | `16.0.1000.6` ([DefaultServerVersion](cref:Meziantou.Framework.Tds.TdsServerOptions.DefaultServerVersion)) | The version the server reports to the clients, SQL Server 2022 by default. |
| [ProgramName](cref:Meziantou.Framework.Tds.TdsServerOptions.ProgramName) | `Microsoft SQL Server` ([DefaultProgramName](cref:Meziantou.Framework.Tds.TdsServerOptions.DefaultProgramName)) | The program name the server reports to the clients when they log in, from 1 to 255 characters. |
| [ConnectionClosedHandler](cref:Meziantou.Framework.Tds.TdsServerOptions.ConnectionClosedHandler) | none | The callback called when an authenticated connection closes. See [Connection lifetime](#connection-lifetime). |
| [TcpKeepAliveTime](cref:Meziantou.Framework.Tds.TdsServerOptions.TcpKeepAliveTime) | 30 seconds | How long a connection stays idle before the server checks that the client is still there; `null` to leave the sockets unchanged. See [Detect the clients that vanish](#detect-the-clients-that-vanish). |
| [LoginTimeout](cref:Meziantou.Framework.Tds.TdsServerOptions.LoginTimeout) | 30 seconds ([DefaultLoginTimeout](cref:Meziantou.Framework.Tds.TdsServerOptions.DefaultLoginTimeout)) | How long a client has to log in once connected; `Timeout.InfiniteTimeSpan` for no limit. See [Limit the resources of the clients](#limit-the-resources-of-the-clients). |
| [MaxConcurrentConnections](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxConcurrentConnections) | none | The number of connections the standalone server serves at once. In an ASP.NET Core application, use the limit of Kestrel. |
| [MaxMarsSessions](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxMarsSessions) | 100 ([DefaultMaxMarsSessions](cref:Meziantou.Framework.Tds.TdsServerOptions.DefaultMaxMarsSessions)) | The number of MARS sessions a connection can have open at once. |

The server buffers a whole request before it parses it, so [MaxMessageSize](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxMessageSize) bounds the memory of this buffer, including before the client logs in. A larger request closes the connection. Raise the limit when clients send large SQL batches or parameters.

The values the server decodes for the handlers come on top of the buffer, once the client is logged in. An RPC request has at most 2,100 parameters, as with SQL Server: a request with more gets the error 8003, and the query handler is not called. The rows of a [bulk load](11-BulkLoads.md#large-copies) are decoded as the handler reads them: they only take more memory than the message, up to about 30 times its size, when the handler keeps them.

Clients and tools read the server version to know which features the server supports, and some of them reject a server that reports an old version, so the server reports the version of SQL Server 2022 by default. Set [ServerVersion](cref:Meziantou.Framework.Tds.TdsServerOptions.ServerVersion) to mimic another version. The login response only contains the major, minor and build numbers, which must be at most 255, 255 and 65535: `SqlConnection.ServerVersion` reports `16.00.1000` for the default value. The [SQL Server Browser responder](10-ConnectingClients.md#connect-with-an-instance-name) advertises the four parts of the version.

The login response has the layout of the one of SQL Server: the database and the collation, the program name followed by two NUL characters, and then the packet size. Some clients and proxies depend on it. For instance, TDSProxy skips extra bytes after the program name, as many as the name has characters. As with SQL Server, these bytes are exactly the packet size only with the default program name and a packet size of 4 digits, such as 4096 or 8000.

The TLS certificate is loaded when the server starts ([AddTdsServer](cref:Meziantou.Framework.Tds.Hosting.TdsServerBuilderExtensions.AddTdsServer) or [StartAsync](cref:Meziantou.Framework.Tds.TdsServer.StartAsync)): a missing file or an invalid combination of options throws there, not on the first connection.

### Packet size

A client asks for a packet size when it logs in, and the login response announces the size that both sides use from then on: the smaller of the size the client asks for and [PacketSize](cref:Meziantou.Framework.Tds.TdsServerOptions.PacketSize). `SqlConnection.PacketSize` reports it.

- `SqlClient` asks for 8000 bytes, unless the connection string sets `Packet Size`. To use larger packets, set both `Packet Size` and [PacketSize](cref:Meziantou.Framework.Tds.TdsServerOptions.PacketSize).
- A client that asks for 0 leaves the choice to the server.
- A packet has at least 512 bytes, even when the client asks for less.
- TDS limits the announced size to 32767 bytes, so a larger [PacketSize](cref:Meziantou.Framework.Tds.TdsServerOptions.PacketSize) has the same effect as 32767.
- When TLS encrypts the whole session, the limit is 16383 bytes, or 16368 bytes with MARS, as for SQL Server.
- The packets of the login itself have at most 4096 bytes.

## Connection lifetime

Every handler context has a `ConnectionId`, which identifies the connection among those of the process. Set [ConnectionClosedHandler](cref:Meziantou.Framework.Tds.TdsServerOptions.ConnectionClosedHandler) to release what you keep for a connection when it closes. In an ASP.NET Core application, you can also register it with [MapTdsConnectionClosedHandler](cref:Meziantou.Framework.Tds.Hosting.TdsEndpointRouteBuilderExtensions.MapTdsConnectionClosedHandler).

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_ConnectionClosed;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

The handler is called once for each connection whose authentication handler returned a success, even when the login response cannot be sent, or when the handler accepted the login after the login timeout or after the client disconnected. It is not called for failed logins, nor for clients that never log in. The [TdsConnectionClosedContext](cref:Meziantou.Framework.Tds.Handler.TdsConnectionClosedContext) gives the identifier, the endpoint and the user of the connection.

- The cause does not matter: the client closes the connection or crashes, the network fails, or the server stops. TDS has no message to announce a disconnection, so the handler is not told why.
- The handler runs last: after the running handlers of the connection complete, then after the active transaction is rolled back. It can release the resources they use.
- A handler that ignores its cancellation token delays the rollback and the notification. The socket is closed before, unless the client closes the connection while the handler runs its request: the server cannot tell such a client from one that only stopped sending and still reads, so it keeps the socket until the handler returns.
- Its cancellation token is never canceled, and the exceptions it throws are logged.
- All the sessions of a MARS connection have the same identifier, and the handler is called once for the connection.
- When an ASP.NET Core application stops, the server closes the idle connections at once and lets the running requests complete, until the `HostOptions.ShutdownTimeout` of the application elapses: then the token of the handlers is canceled. The application waits for the handler of these connections, until shortly after this timeout. A connection is idle when it runs no request, when the server has received no part of the next one, and when it does not wait for the rows of a bulk load. The active transaction of an idle connection is rolled back, and a `SqlBulkCopy` that sends several batches can stop between two of them.
- With connection pooling, which is the default of `SqlClient`, closing a `SqlConnection` returns the connection to the pool. The handler is called when the pool closes it.

### Detect the clients that vanish

A client that loses power or network does not close its connection. The server uses TCP keep-alive to notice it: after [TcpKeepAliveTime](cref:Meziantou.Framework.Tds.TdsServerOptions.TcpKeepAliveTime) without traffic, the system sends a probe every second, and closes the connection after 10 probes without an answer. With the default of 30 seconds, an idle client that vanishes is detected after about 40 seconds. The operating system of the client answers the probes, so a connection is not closed because a query takes long.

An outage longer than that closes the idle connections, which could otherwise survive it. Set a longer time, or `null` to leave the sockets unchanged. When the client has not acknowledged a response yet, the TCP retransmission timeout of the system applies instead.

## Limit the resources of the clients

A client that reaches the port can open connections without logging in, and a logged-in client can send requests that hold memory or handlers. The server bounds what each one can take:

- **Login**: a client has [LoginTimeout](cref:Meziantou.Framework.Tds.TdsServerOptions.LoginTimeout), 30 seconds by default, from the moment the server accepts its connection until the login response, for the PRELOGIN exchange, the TLS handshake, the LOGIN7 message, the authentication handler and the SSPI exchange. Then the server cancels the token of the authentication handler and closes the connection, even when the handler ignores its token, so a client that connects and sends nothing does not hold a connection. The token is also canceled, and the connection closed, when the client disconnects or sends data while the handler runs: the client has nothing to send before the server answers. A handler that ignores its token keeps running after the connection closes, and the items of its context are disposed when it returns. When it accepts the login anyway, the [connection closed handler](#connection-lifetime) is called, so the resources that the authentication handler created can be released.
- **Connections**: set [MaxConcurrentConnections](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxConcurrentConnections) to bound the connections of the standalone server: it closes at once the connections beyond the limit. In an ASP.NET Core application, set `KestrelServerLimits.MaxConcurrentConnections` instead.
- **Memory of a connection**: a request holds up to [MaxMessageSize](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxMessageSize). A MARS connection has one request per session, so it holds up to [MaxMarsSessions](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxMarsSessions) times as much. While a request runs, the server also reads the requests that the client sends in advance, to see a cancellation or a disconnection that follows them: they can hold up to twice as much again, and the canceled requests that still run keep theirs. The server closes the connection of a client that opens more sessions, or that sends more MARS packets than the window the server advertised.
- **Canceled requests**: up to 8 canceled requests of a connection can be running, whether the client canceled them or closed their MARS session. Beyond that, the server does not read the next request, nor open the next MARS session, until one of them completes. See [Concurrency](05-HandlingQueries.md#concurrency).

The standalone server keeps accepting connections when accepting one fails, for instance when the process runs out of file descriptors, or when a client resets its connection before the server accepts it.

## Trimming and Native AOT

The package is trimmable and compatible with Native AOT: the server, the hosting extensions and the SQL Server Browser responder do not use reflection. The [query engine](07-QueryEngine.md) does: it translates SQL to LINQ expression trees and creates types at run time, so [TdsQueryEngineOptions](cref:Meziantou.Framework.Tds.QueryEngine.TdsQueryEngineOptions), [CreateQueryHandler](cref:Meziantou.Framework.Tds.QueryEngine.TdsQueryEngine.CreateQueryHandler) and [MapTdsQueryEngine](cref:Meziantou.Framework.Tds.Hosting.TdsEndpointRouteBuilderExtensions.MapTdsQueryEngine) are marked with `RequiresUnreferencedCode` and `RequiresDynamicCode`, and the compiler warns when a trimmed or Native AOT application uses them. Write your own query handler in these applications.

A `Json` column accepts a `string`, a `JsonNode`, a `JsonElement` or a `JsonDocument`. Other values are serialized with `JsonSerializer` and reflection, which trimmed and Native AOT applications disable by default: the request then fails. Serialize these values yourself.
