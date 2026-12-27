---
title: Handling queries
description: Read the SQL text, the stored procedure name and the parameters of each request, and handle cancellation.
---

The query handler is called once for each request of a connection, with a [TdsQueryContext](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext) that describes the request, and returns a [TdsQueryResult](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult). This page covers what a request contains; [Returning results](06-ReturningResults.md) covers the answer.

<!-- ref:../../samples/Meziantou.Framework.TdsServer.Samples/ReadmeExamples.cs;region=TdsServer_AccessRequest;format=md-fenced-code-block;dedent=true -->
```csharp
app.MapTdsHandlers(
    authenticate: (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
    query: (context, cancellationToken) =>
    {
        if (context.RequestType == TdsQueryRequestType.SqlBatch)
        {
            var commandText = context.CommandText; // e.g. "SELECT * FROM Users WHERE Id = @id"
        }
        else if (context.RequestType == TdsQueryRequestType.Rpc)
        {
            var procedureName = context.ProcedureName; // e.g. "sp_executesql" or your procedure name
        }

        foreach (var parameter in context.Parameters)
        {
            var parameterName = parameter.Name;
            var rawValue = parameter.Value; // DBNull.Value for SQL NULL
            var columnType = parameter.Type;
            var stringValue = parameter.AsString();
            var intValue = parameter.AsInt32();
            var json = parameter.AsJson();
            var xml = parameter.AsXml();
        }

        var user = context.UserContext; // ClaimsPrincipal from authentication result, if any

        return ValueTask.FromResult(new TdsQueryResult());
    });
```
<!-- endref -->

## Request types

[RequestType](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.RequestType) tells how the client sent the request:

| [RequestType](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.RequestType) | Sent by the client for | Read |
| --- | --- | --- |
| [SqlBatch](cref:Meziantou.Framework.Tds.Handler.TdsQueryRequestType.SqlBatch) | A command without parameters (`CommandType.Text`) | [CommandText](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.CommandText) |
| [Rpc](cref:Meziantou.Framework.Tds.Handler.TdsQueryRequestType.Rpc) | A stored procedure call (`CommandType.StoredProcedure`) | [ProcedureName](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.ProcedureName) and [Parameters](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.Parameters) |
| [Rpc](cref:Meziantou.Framework.Tds.Handler.TdsQueryRequestType.Rpc) | A command with parameters, as a call to `sp_executesql` | [ProcedureName](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.ProcedureName) is `sp_executesql`; the SQL text is in [Parameters](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.Parameters) |

[CommandText](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.CommandText) is the SQL text as the client wrote it, and is `null` for RPC requests. The server does not parse or run it: matching it, or parsing it with a SQL parser, is up to the handler, unless you use the [query engine](07-QueryEngine.md).

## Read the parameters of a query

`SqlClient` sends a command that has parameters as a call to the `sp_executesql` system procedure. Its first parameter is the SQL text, the second one declares the parameters (`@id int`), and the values of the parameters follow, with their names:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_ParameterizedQuery;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

For the command `SELECT Name FROM customers WHERE Id = @id` with `@id` set to 42, this handler returns the SQL text and 42.

## Answer a stored procedure call

A stored procedure call has the name of the procedure in [ProcedureName](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.ProcedureName) and its parameters in [Parameters](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.Parameters):

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_StoredProcedureCall;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

The client calls it as it would call a SQL Server procedure. See [Connecting clients](10-ConnectingClients.md).

## Parameters

Each [TdsQueryParameter](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter) has a [Name](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.Name) (with its `@` prefix, as the client sent it), a [Type](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.Type) (a [TdsColumnType](cref:Meziantou.Framework.Tds.Handler.TdsColumnType)) and a `Value`. A SQL `NULL` is `DBNull.Value`, and [IsNull](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.IsNull) is `true`. [IsOutput](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.IsOutput) is `true` for the parameters the client declares as `Output` or `InputOutput`: return their values as shown in [Return output parameters and a return value](06-ReturningResults.md#return-output-parameters-and-a-return-value).

The conversion methods return `null` for a SQL `NULL`, and for a value they cannot convert:

| Method | Returns |
| --- | --- |
| [AsString()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsString) | The text of the value; binary values are Base64-encoded |
| [AsInt32()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsInt32), [AsInt64()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsInt64) | An integer, from any integer type or from text, when it is in range |
| [AsBoolean()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsBoolean) | A Boolean, from `bit`, an integer (non-zero is `true`) or `"true"`/`"false"` |
| [AsDouble()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsDouble), [AsDecimal()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsDecimal) | A number, from any numeric type or from text (invariant culture) |
| [AsBinary()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsBinary) | The bytes of a binary value |
| [AsJson()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsJson) | A `JsonObject`; throws when the value is not a JSON object |
| [AsXml()](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.AsXml) | An `XDocument`; throws when the value is not well-formed XML or declares a DTD |

The deprecated types are read as their replacements: `text` and `ntext` as `nvarchar`, and `image` as `varbinary`. SqlClient uses `ntext` when the statement or the parameter declarations of `sp_executesql` exceed 4000 characters.

`datetime` and `smalldatetime` parameters are read as a `DateTime`. A `datetime` counts time in 1/300 seconds: as SqlClient does, the server rounds it to the millisecond, so a client that sends 12:30:45.123 gets a parameter of 12:30:45.123, not 12:30:45.1233333. A `datetime` value out of the range of the type, before 1753-01-01 or after 9999-12-31, which SQL Server rejects and SqlClient does not send, is not read as a `DateTime`: the parameter holds its raw bytes, as a [Variant](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Variant).

### Incomplete parameters

When the client sends a parameter whose type the server cannot decode, or a malformed request, [Parameters](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.Parameters) stops before that parameter, and [HasCompleteParameters](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.HasCompleteParameters) is `false`. Reject such requests, as the first example of [Read the parameters of a query](#read-the-parameters-of-a-query) does, rather than run them with missing values. The query engine rejects them.

## Transactions

The server accepts the transactions of the client: `SqlConnection.BeginTransaction`, `SqlTransaction.Commit`, `Rollback` and `Save`, so code that runs its commands in a transaction, like the `SaveChanges` of EF Core, works without a handler. The server tracks the transaction of each connection:

- [TransactionId](cref:Meziantou.Framework.Tds.Handler.TdsQueryContext.TransactionId) is the identifier of the transaction a request runs in, or `null` outside a transaction. Use it to stage the changes of a transaction until it is committed.
- Savepoints are tracked by name: a rollback to a savepoint keeps the transaction, and drops the savepoints created after it.
- When a connection closes during a transaction, the transaction is rolled back, once the running handlers of the connection complete.
- A commit, a rollback or a savepoint waits for the canceled requests of the transaction whose handlers are still running, so an abandoned handler does not change the data of a transaction that ended. It does not wait for the requests that the other sessions of a MARS connection still run: the client must complete them first.
- When the client cancels a commit or a rollback, the server acknowledges the cancellation once the transaction handler returns. When the handler ended the transaction anyway, the client is told.
- A `BeginTransaction` that the client cancels while the transaction handler runs does not start a transaction: when the handler accepts it anyway, the server calls the handler again to roll it back. The token of this rollback is never canceled. When the handler returns an error for it, the server logs the error, as no client waits for it, and the transaction is over.

The server does not run the T-SQL statements `BEGIN TRANSACTION`, `COMMIT` or `ROLLBACK`: they reach the query handler as any other SQL text.

To observe the transactions, or to reject a request, set [TransactionHandler](cref:Meziantou.Framework.Tds.TdsServerOptions.TransactionHandler). Its token is canceled like the one of the [query handler](#cancellation). Return `null` to accept the request, or the error to send to the client:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_Transactions;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

In an ASP.NET Core application, `app.MapTdsTransactionHandler(handler)` sets the same option. See [Hosting the server](03-HostingTheServer.md).

The [TdsTransactionContext](cref:Meziantou.Framework.Tds.Handler.TdsTransactionContext) gives the request:

| Property | Value |
| --- | --- |
| [RequestType](cref:Meziantou.Framework.Tds.Handler.TdsTransactionContext.RequestType) | [Begin](cref:Meziantou.Framework.Tds.Handler.TdsTransactionRequestType.Begin), [Commit](cref:Meziantou.Framework.Tds.Handler.TdsTransactionRequestType.Commit), [Rollback](cref:Meziantou.Framework.Tds.Handler.TdsTransactionRequestType.Rollback) or [Save](cref:Meziantou.Framework.Tds.Handler.TdsTransactionRequestType.Save) |
| [TransactionId](cref:Meziantou.Framework.Tds.Handler.TdsTransactionContext.TransactionId) | The transaction; for [Begin](cref:Meziantou.Framework.Tds.Handler.TdsTransactionRequestType.Begin), the identifier it gets when the request is accepted |
| [IsolationLevel](cref:Meziantou.Framework.Tds.Handler.TdsTransactionContext.IsolationLevel) | The isolation level requested by [Begin](cref:Meziantou.Framework.Tds.Handler.TdsTransactionRequestType.Begin) |
| [SavepointName](cref:Meziantou.Framework.Tds.Handler.TdsTransactionContext.SavepointName) | The savepoint to create, or to roll back to; `null` when a rollback ends the transaction |
| [TransactionName](cref:Meziantou.Framework.Tds.Handler.TdsTransactionContext.TransactionName) | The name given to `BeginTransaction`, if any |
| [IsConnectionClosing](cref:Meziantou.Framework.Tds.Handler.TdsTransactionContext.IsConnectionClosing) | `true` for the rollback of a connection that closed during a transaction; the error returned is logged, not sent |

When the handler rejects a request of the client, the transaction is unchanged. The server returns the errors of SQL Server for the requests that do not match the state of the transaction:

| Number | Cause |
| --- | --- |
| 628 | A savepoint without a transaction. |
| 3902, 3903 | A commit or a rollback without a transaction. |
| 6401 | A rollback to a savepoint that does not exist. |
| 50006 | A transaction begins while another one is active. |

## Cancellation

The `CancellationToken` of the handler is canceled when the client cancels the command (`SqlCommand.Cancel`, or the command timeout), when the client disconnects, and when the server stops. Pass it to the asynchronous calls of the handler. The query engine checks it while it runs a query: see [Cancellation](07-QueryEngine.md#cancellation).

When the client cancels, the server acknowledges the cancellation at once, even when the handler ignores the token, and the connection stays usable. The exception is a commit or a rollback: see [Transactions](#transactions). The result of the abandoned handler is discarded. When the response is already being sent, it ends after the current row. The token is also canceled while rows are [streamed](06-ReturningResults.md#stream-rows), and the enumeration stops.

The server notices the cancellation and the disconnection even when the handler blocks its thread instead of awaiting, or when the client already sent other requests: these are canceled too. It reads up to [MaxMessageSize](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxMessageSize) bytes of requests in advance: beyond that, it notices them once the running request completes.

A client that stops sending without closing the connection (a TCP half-close) looks like a client that disconnected, so the token is canceled. When the handler returns a result anyway, the server still sends it. A handler that stops on its token sends no response, and rows being streamed stop, so a client must read the response before it stops sending.

A command canceled while the client is still sending it, such as a large batch or a call with large parameter values, never reaches the handler: the client marks the request as ignored, and the server discards it and acknowledges the cancellation.

To release the resources of a connection when it closes, see [Connection lifetime](03-HostingTheServer.md#connection-lifetime).

## Concurrency

A connection runs one request at a time: the handler is not called again for the same connection until it returns and its response is sent. The exception is a canceled request: the client can send the next one while the abandoned handler is still running. Up to 8 canceled requests of a connection can be running: beyond that, the connection still acknowledges the cancellation at once, but does not read the next request until one of them completes. Different connections call the handler concurrently.

A connection with Multiple Active Result Sets (`MultipleActiveResultSets=True`) is the exception: the client opens several sessions on the connection, one per open `SqlDataReader`, and each session runs its requests independently of the others. Only a transaction request (begin, commit, rollback or savepoint) holds up the others: the new requests of every session wait until it completes, so they never start in a transaction that is ending. The handler can then be called concurrently for the same connection, and a slow request does not hold up the requests of the other sessions. The server sends the rows of a session as fast as the client reads them, so a reader the client leaves open does not block the other readers.

## Exceptions

When the handler throws, the server logs the exception and returns the error 50002 "Unhandled query handler exception" to the client: the message of the exception is not sent. To send a meaningful error, return it. See [Return an error](06-ReturningResults.md#return-an-error).
