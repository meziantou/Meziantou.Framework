---
title: Returning results
description: Return result sets with typed columns, stream large ones, return several result sets, informational messages, row counts, output parameters and SQL Server-style errors.
---

The query handler returns a [TdsQueryResult](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult), which holds the result sets, the informational messages, the number of affected
rows, the output parameters and the return value, or an error.
An empty [TdsQueryResult](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult) is a valid answer: the command succeeds and returns no rows.

## Return rows

A [TdsResultSet](cref:Meziantou.Framework.Tds.Handler.TdsResultSet) is a list of columns and a list of rows. Each row has one value per column, in the order of the
columns:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_ResultSets;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

- A [TdsColumn](cref:Meziantou.Framework.Tds.Handler.TdsColumn) has a name, a type and a nullability (`isNullable`, `true` by default). Declare a column as not
  nullable only when none of its values is `null`.
- A `null` value is a SQL `NULL`. A row shorter than the list of columns gets `NULL` for the missing values.
- Each result set in [ResultSets](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.ResultSets) is a result set for the client, in order.
- [InfoMessages](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.InfoMessages) are sent before the result sets, as informational messages (severity 10), like the output of `PRINT`
  in SQL Server. `SqlClient` raises them with the `SqlConnection.InfoMessage` event.

The client reads them as it reads the results of SQL Server. Here, `connection` is a `SqlConnection` to the server:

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

## Column types

The type of a column sets the SQL Server type the client receives, and how the values of the column are converted:

| [TdsColumnType](cref:Meziantou.Framework.Tds.Handler.TdsColumnType) | SQL Server type | Values |
| --- | --- | --- |
| [TinyInt](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.TinyInt), [SmallInt](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.SmallInt), [Int32](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Int32), [Int64](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Int64) | `tinyint`, `smallint`, `int`, `bigint` | Any value `Convert` can turn into the integer type |
| [Boolean](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Boolean) | `bit` | A `bool`, or a value `Convert.ToBoolean` accepts |
| [Real](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Real), [Double](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Double) | `real`, `float` | `float`, `double`, or any convertible number |
| [Decimal](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Decimal) | `decimal(38, s)` | A `decimal`, or any convertible number |
| [Money](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Money), [SmallMoney](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.SmallMoney) | `money`, `smallmoney` | A `decimal`, or any convertible number |
| [NVarChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.NVarChar), [NChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.NChar) | `nvarchar`, `nchar` | A `string`; other values are converted with the invariant culture |
| [VarChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.VarChar), [Char](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Char) | `varchar`, `char` | A `string`; other values are converted with the invariant culture. The text is encoded with code page 1252 (see below) |
| [Text](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Text), [NText](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.NText) | `text`, `ntext` | As [VarChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.VarChar) and [NVarChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.NVarChar) (see below) |
| [Binary](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Binary) | `varbinary` | A `byte[]`; other values are sent as the UTF-8 bytes of their text |
| `Guid` | `uniqueidentifier` | A `Guid`, or its text |
| [Date](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Date) | `date` | A `DateOnly`, a `DateTime` or a `DateTimeOffset` (date part) |
| [Time](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Time) | `time(7)` | A `TimeOnly`, a `TimeSpan`, or a `DateTime` (time of day) |
| `DateTime` | `datetime` | A `DateTime`, a `DateOnly` or a `DateTimeOffset` |
| [DateTime2](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.DateTime2) | `datetime2(7)` | A `DateTime`, a `DateOnly` or a `DateTimeOffset` |
| `DateTimeOffset` | `datetimeoffset(7)` | A `DateTimeOffset`; a `DateTime` gets the offset 0 |
| [Xml](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Xml) | `xml` | The text of the value (`ToString()`), for instance a `string` or an `XDocument` |
| [Json](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Json) | `json`, or `nvarchar(max)` (see below) | A JSON `string`, a `JsonNode`, a `JsonElement`, a `JsonDocument`, or any object, serialized with `System.Text.Json` (not in [trimmed applications](03-HostingTheServer.md#trimming-and-native-aot)) |
| [Variant](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Variant), [UserDefined](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.UserDefined), `Table` | `nvarchar` | The text of the value (`ToString()`) |

- Unless the column sets its [Scale](cref:Meziantou.Framework.Tds.Handler.TdsColumn.Scale), the scale of a [Decimal](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Decimal) column is the largest scale of its values, so `49.90m` and `19.5m` are sent with two
  decimals. A value that does not fit in 38 digits at that scale makes the whole response an error (50005).
- Text and binary values of any length are sent in full, including values longer than 8,000 bytes, unless the column sets
  its [MaxLength](cref:Meziantou.Framework.Tds.Handler.TdsColumn.MaxLength).
- [VarChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.VarChar) and [Char](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Char) values are not Unicode: they are encoded with code page 1252, the code page of the
  collation of the server (`SQL_Latin1_General_CP1_CI_AS`). As SQL Server does, a character the code page does not have
  becomes a similar character when there is one (`Ā` becomes `A`), and `?` otherwise. Their [MaxLength](cref:Meziantou.Framework.Tds.Handler.TdsColumn.MaxLength) is a number of bytes, from 1 to 8,000. Use these types for clients that expect
  them, such as Visual FoxPro applications, which read `nvarchar` columns differently from `varchar` columns.
- [Char](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Char) and [NChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.NChar) columns have a fixed length, and their values are padded with spaces, as SQL Server
  stores them. The length is the [MaxLength](cref:Meziantou.Framework.Tds.Handler.TdsColumn.MaxLength) of the column, or else the length of the longest value. It
  cannot exceed 8,000 bytes (`char(8000)`, `nchar(4000)`).
- [Text](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Text) and [NText](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.NText) are the legacy types `text` and `ntext`, for the clients that expect them. Prefer
  [VarChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.VarChar) and [NVarChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.NVarChar), which hold values of any length too. A [Text](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Text) value is encoded with
  code page 1252. These columns ignore [MaxLength](cref:Meziantou.Framework.Tds.Handler.TdsColumn.MaxLength). SQL Server has no `text` and `ntext` output parameters, so
  these output parameters are sent as `varchar` and `nvarchar`.
- `datetime` counts time in 1/300 seconds. As SQL Server does, the time of a `DateTime` column is rounded to the nearest
  1/300 second, which the client reads rounded to the millisecond: 12:30:45.123 and 12:30:45.997 are read unchanged,
  12:30:45.002 is read as 12:30:45.003, and 12:30:45.999 as 12:30:46, so 23:59:59.999 becomes midnight of the next day.
  As SQL Server does, a value out of the range of `datetime` once rounded, from 1753-01-01 00:00:00 to
  9999-12-31 23:59:59.997, makes the whole response an error (50005): `DateTime.MinValue`, `DateTime.MaxValue`, or
  23:59:59.999 on 9999-12-31. 1752-12-31 23:59:59.999 rounds up to 1753-01-01.
  Use [DateTime2](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.DateTime2) to keep the full precision and range of a `DateTime`.
- `json` is a recent SQL Server type. As SQL Server does, the server sends a [Json](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Json) column, or a `Json`
  output parameter, as `json` only to the clients that ask for it when they log in (the JSONSUPPORT feature of LOGIN7),
  such as `Microsoft.Data.SqlClient` 6.1 and later. The other clients, such as `Microsoft.Data.SqlClient` 5.x or tedious
  (Node.js), get the same text as `nvarchar(max)`.
- The server speaks the version of the protocol (TDS) of each client, from TDS 7.1 to 7.4, and, as SQL Server does,
  sends the newer types in a form an older client reads. Before TDS 7.3 (the `SQL Server` ODBC driver of Windows, for
  instance), [Date](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Date), [Time](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Time), [DateTime2](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.DateTime2) and [DateTimeOffset](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.DateTimeOffset) columns are sent as `nvarchar` text, such as
  `2026-12-02 15:30:45.0000000 +01:00`. Before TDS 7.2, the text values longer than 8,000 bytes, [Xml](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Xml) and [Json](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Json)
  are sent as `ntext`, the [VarChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.VarChar) values longer than 8,000 bytes as `text`, and the binary values longer than
  8,000 bytes as `image`.

A value that cannot be converted to the type of its column (a text in an [Int32](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Int32) column, for instance) makes the
server return the error 50005 "Failed to build the query response" instead of the result sets (after the previous rows
when they are [streamed](#stream-rows)). The connection is not dropped by the server.

## Stream rows

By default, the server serializes the whole response before it sends it, so the memory it uses grows with the number of
rows, and a response cannot exceed about 2 GB. For large result sets, set
[StreamedRows](cref:Meziantou.Framework.Tds.Handler.TdsResultSet.StreamedRows) instead of adding rows to [Rows](cref:Meziantou.Framework.Tds.Handler.TdsResultSet.Rows). The server enumerates the rows
once the handler returned, and sends them while they are produced:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_StreamedRows;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

- The rows are produced at the pace the client reads them: the server holds about one packet, or one row when a row is
  larger. The rows that do not fill a packet are sent when the next one takes more than a few milliseconds to come.
- A row is serialized before the next one is requested, so the same array can be used for all the rows.
- Streamed and other result sets can be mixed in a [TdsQueryResult](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult). A result set cannot have both
  [Rows](cref:Meziantou.Framework.Tds.Handler.TdsResultSet.Rows) and [StreamedRows](cref:Meziantou.Framework.Tds.Handler.TdsResultSet.StreamedRows).
- [RecordsAffected](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.RecordsAffected), [OutputParameters](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.OutputParameters) and
  [ReturnValue](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.ReturnValue) are sent after the rows, so the enumeration can set them.
- The enumeration is canceled when the client cancels the command or disconnects, and when the server stops. Both the
  token of the handler and the `[EnumeratorCancellation]` token are canceled. See
  [Cancellation](05-HandlingQueries.md#cancellation).
- The rows are not enumerated when the response is an error, or when the client cancels before. Open the resources that
  produce the rows, such as a database connection, in the iterator: it also disposes them in all cases.
- The result sets of the [query engine](07-QueryEngine.md) are not streamed.

### Declare the size of the columns

The columns are sent before the rows, so the server cannot look at the values to size them:

- A [Decimal](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Decimal) column needs a [Scale](cref:Meziantou.Framework.Tds.Handler.TdsColumn.Scale), from 0 to 28. A value with more
  decimals is an error: round it in the handler.
- A text or binary column is declared `nvarchar(max)` or `varbinary(max)`. Set its [MaxLength](cref:Meziantou.Framework.Tds.Handler.TdsColumn.MaxLength) when the values are
  short: clients read it faster. A longer value is an error.
- A [Char](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Char) or [NChar](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.NChar) column needs a [MaxLength](cref:Meziantou.Framework.Tds.Handler.TdsColumn.MaxLength), its length.

Both properties also apply to result sets that are not streamed, and to the columns of [bulk loads](11-BulkLoads.md).

### Report an error after some rows

An error ends the response after the rows already sent. The client reads these rows, then gets the exception.

- To return a SQL Server-style error, set [Error](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.Error) in the iterator, then end it with `yield break`.
- An exception of the iterator is logged and sent as the error 50002.
- A value that cannot be sent is the error 50005. No part of its row is sent.

### Discover the result sets while they are sent

When the number of result sets or their columns are only known while the response is sent, as when the handler
forwards the result sets of a `SqlDataReader` read with `NextResultAsync`, set
[StreamedResultSets](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.StreamedResultSets) instead of adding the result sets to [ResultSets](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.ResultSets):

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_StreamedResultSets;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

- The server requests the next result set once the rows of the previous one are sent, so the iterator can move a
  reader to its next result set, and read its columns, only when it is needed.
- The columns of a result set are set before it is returned. Its rows can be [Rows](cref:Meziantou.Framework.Tds.Handler.TdsResultSet.Rows) or
  [StreamedRows](cref:Meziantou.Framework.Tds.Handler.TdsResultSet.StreamedRows), which can read the same reader.
- The result sets of [ResultSets](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.ResultSets) are sent first.
- Errors and cancellation work as for the rows: an exception of the iterator is sent as the error 50002 after the
  result sets already sent, and [Error](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.Error) set in the iterator is sent instead.

## Return a row count

Set [RecordsAffected](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.RecordsAffected) to the number of rows an `INSERT`, `UPDATE` or `DELETE` changed:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_RecordsAffected;format=md-fenced-code-block;dedent=true -->
```csharp
TdsQueryDelegate query = (context, cancellationToken) =>
{
    if (context.CommandText?.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) == true)
    {
        return ValueTask.FromResult(new TdsQueryResult { RecordsAffected = 3 });
    }

    return ValueTask.FromResult(new TdsQueryResult());
};
```
<!-- endref -->

- `ExecuteNonQuery` returns it, and so does `SqlDataReader.RecordsAffected` once the reader is closed. Data access
  code that checks the count, like the optimistic concurrency checks of EF Core, relies on it.
- When it is `null`, no count is sent and `ExecuteNonQuery` returns -1, as with `SET NOCOUNT ON`.
- The rows of the result sets are not counted: SQL Server does not count the rows of a `SELECT` either. `SqlClient`
  still reports them with the `SqlCommand.StatementCompleted` event.

## Return output parameters and a return value

A parameter that the client declares with the direction `Output` or `InputOutput` has
[IsOutput](cref:Meziantou.Framework.Tds.Handler.TdsQueryParameter.IsOutput) set. Send its value back with [OutputParameters](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.OutputParameters), and the return status of a stored procedure with
[ReturnValue](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.ReturnValue):

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_OutputParameters;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

The client reads them from its parameters once the command completes; with `ExecuteReader`, once the reader is closed:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_ReadOutputParameters;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

- A [TdsOutputParameter](cref:Meziantou.Framework.Tds.Handler.TdsOutputParameter) has a name, with or without its `@` prefix, a type and a value; `null` and `DBNull.Value` are
  SQL `NULL`. The values are converted as the values of a column of the same type, see [Column types](#column-types).
- The client matches the values to its parameters by name, and ignores a value whose name has no `Output` or
  `InputOutput` parameter.
- [ReturnValue](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.ReturnValue) goes to the parameter whose direction is `ReturnValue`. When it is `null`, that parameter keeps its value.
- Output parameters also work with the commands sent through `sp_executesql`, such as
  `INSERT … ; SET @id = SCOPE_IDENTITY()`.

## Return an error

Return [TdsQueryResult.FromError](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.FromError) to fail the command with a SQL Server-style error:

<!-- ref:../../tests/Meziantou.Framework.TdsServer.Tests/TdsServerProtocolTests.cs;region=TdsServer_Errors;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

The client throws a `SqlException` with the [Number](cref:Meziantou.Framework.Tds.Handler.TdsQueryError.Number), [Class](cref:Meziantou.Framework.Tds.Handler.TdsQueryError.Class) (severity) and [State](cref:Meziantou.Framework.Tds.Handler.TdsQueryError.State) of the error; they default to
50000, 16 and 1. Use the numbers of SQL Server (208 for an unknown object, 2812 for an unknown stored procedure, …)
when the client handles specific errors. Unless it is set while rows are [streamed](#report-an-error-after-some-rows),
when [Error](cref:Meziantou.Framework.Tds.Handler.TdsQueryResult.Error) is set, the result sets and informational messages are not
sent. Messages longer than the protocol allows are truncated.

The connection stays open after an error, as with SQL Server: the next command runs on the same connection. Like
SQL Server, `SqlClient` closes the connection when the severity is 20 or more, so keep the default severity, 16, for
the errors of a command.

## Errors sent by the server

| Number | Cause |
| --- | --- |
| 18456 | A rejected login, unless the authentication handler sets another number. |
| 50001 | A request type that the server does not support, such as a distributed transaction request. |
| 50002 | The query handler threw an exception. |
| 50003 | No query handler is registered (ASP.NET Core hosting). |
| 50005 | The result could not be serialized: a value does not match its column type. |
