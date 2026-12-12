using System.Buffers.Binary;
using System.Net;
using System.Security.Claims;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Protocol;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds;

internal sealed partial class TdsConnectionProcessor
{
    private const byte DoneMore = 0x01;

    /// <summary>The scale of the decimal columns of a destination table: decimal(38, 10) holds 28 digits before the decimal point.</summary>
    private const byte BulkLoadDecimalScale = 10;

    /// <summary>The length of the char and nchar columns of a destination table that do not declare one: char(8000) and nchar(4000).</summary>
    private const ushort MaxFixedTextLength = 8000;

    // sp_tablecollations_100 reports the collation of the text columns. It matches the collation of the result sets.
    private const string DefaultCollationName = "SQL_Latin1_General_CP1_CI_AS";
    private static readonly byte[] DefaultCollationBytes = [0x09, 0x04, 0xD0, 0x00, 0x34];

    /// <summary>
    /// Answers the statements <c>SqlBulkCopy</c> sends before the rows: the query that reads the columns of the
    /// destination table, and <c>insert bulk</c>. Returns <see langword="null"/> for any other request, and when no
    /// bulk load handler is configured, so the query handler answers them.
    /// </summary>
    private async Task<byte[]?> TryExecuteBulkCopyCommandAsync(TdsQueryContext queryContext, TdsSessionState session, int payloadSizePerPacket, CancellationToken cancellationToken)
    {
        if (_options.BulkLoadHandler is not { } handler || queryContext.RequestType != TdsQueryRequestType.SqlBatch || queryContext.CommandText is not { } commandText)
        {
            return null;
        }

        if (TdsBulkCopyCommandParser.TryParseInsertBulk(commandText, out var insertTableName, out var options))
        {
            session.PendingBulkLoad = new TdsPendingBulkLoad(insertTableName, options);
            return TdsResponseSerializer.CreateQueryResponse(new TdsQueryResult(), payloadSizePerPacket, _protocol);
        }

        if (!TdsBulkCopyCommandParser.TryParseMetadataQuery(commandText, out var tableName, out var readsColumnAliases))
        {
            return null;
        }

        var (name, schema, database) = SplitTableName(tableName);
        IReadOnlyList<TdsColumn>? columns;
        try
        {
            columns = await handler.GetTableColumns(new TdsBulkLoadTableContext
            {
                ConnectionId = _connectionId,
                RemoteEndPoint = queryContext.RemoteEndPoint,
                UserContext = queryContext.UserContext,
                TableName = name,
                SchemaName = schema,
                DatabaseName = database,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception in bulk load table handler");
            return CreateErrorResponse(50002, "Unhandled bulk load handler exception", payloadSizePerPacket);
        }

        if (columns is null || columns.Count == 0)
        {
            // The message SQL Server returns for a table that does not exist
            return CreateErrorResponse(208, $"Invalid object name '{string.Join('.', tableName)}'.", payloadSizePerPacket);
        }

        return CreateTableMetadataResponse(columns, readsColumnAliases, transactionCount: queryContext.TransactionId is null ? 0 : 1, payloadSizePerPacket, _protocol);
    }

    private async Task<byte[]> ExecuteBulkLoadAsync(TdsPacket packet, EndPoint remoteEndPoint, ClaimsPrincipal? userContext, TdsSessionState session, int payloadSizePerPacket, CancellationToken cancellationToken)
    {
        var pendingBulkLoad = session.PendingBulkLoad;
        session.PendingBulkLoad = null;
        if (_options.BulkLoadHandler is not { } handler)
        {
            return CreateErrorResponse(50001, "Bulk loads (SqlBulkCopy) are not supported: no bulk load handler is configured.", payloadSizePerPacket);
        }

        if (pendingBulkLoad is null)
        {
            return CreateErrorResponse(4804, "The bulk load data was not preceded by an 'insert bulk' statement.", payloadSizePerPacket);
        }

        IReadOnlyList<TdsColumn> columns;
        IReadOnlyList<IReadOnlyList<object?>> rows;
        try
        {
            (columns, rows) = TdsBulkLoadParser.Parse(packet.Payload, _protocol);
        }
        catch (InvalidDataException ex)
        {
            _logger.LogDebug(ex, "Failed to parse the bulk load data");
            return CreateErrorResponse(4804, "Invalid bulk load data: " + ex.Message, payloadSizePerPacket);
        }

        var (name, schema, database) = SplitTableName(pendingBulkLoad.TableName);
        TdsBulkLoadResult result;
        try
        {
            result = await handler.LoadRows(new TdsBulkLoadContext
            {
                ConnectionId = _connectionId,
                RemoteEndPoint = remoteEndPoint,
                UserContext = userContext,
                TableName = name,
                SchemaName = schema,
                DatabaseName = database,
                Columns = columns,
                Rows = rows,
                Options = pendingBulkLoad.Options,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception in bulk load handler");
            return CreateErrorResponse(50002, "Unhandled bulk load handler exception", payloadSizePerPacket);
        }

        if (result.Error is not null)
        {
            return TdsResponseSerializer.CreateQueryResponse(TdsQueryResult.FromError(result.Error), payloadSizePerPacket, _protocol);
        }

        // DONE with DONE_COUNT: the number of rows copied, in the layout of the TDS version of the client
        return TdsResponseSerializer.CreateQueryResponse(new TdsQueryResult { RecordsAffected = rows.Count }, payloadSizePerPacket, _protocol);
    }

    /// <summary>
    /// Creates the result sets <c>SqlBulkCopy</c> reads to learn the destination table: <c>@@TRANCOUNT</c>, the columns
    /// (an empty result set, as <c>SET FMTONLY ON</c> returns), the output of <c>sp_tablecollations_100</c>, and the
    /// column aliases of graph tables for SqlClient 7 and later.
    /// </summary>
    private static byte[] CreateTableMetadataResponse(IReadOnlyList<TdsColumn> columns, bool readsColumnAliases, int transactionCount, int payloadSizePerPacket, TdsClientProtocol protocol)
    {
        // The client sends the rows with the types of the columns, and the bulk load parser does not read text and ntext: ask
        // for the types that replace them, which carry the same values.
        columns = columns.Select(column => column.ColumnType switch
        {
            TdsColumnType.Text => new TdsColumn(column.Name, TdsColumnType.VarChar, column.IsNullable),
            TdsColumnType.NText => new TdsColumn(column.Name, TdsColumnType.NVarChar, column.IsNullable),
            _ => column,
        }).ToArray();

        var transactionCountResultSet = new TdsResultSet();
        transactionCountResultSet.Columns.Add(new TdsColumn("TranCount", TdsColumnType.Int32));
        transactionCountResultSet.Rows.Add([transactionCount]);

        var tableColumns = new TdsResultSet();
        foreach (var column in columns)
        {
            tableColumns.Columns.Add(column);
        }

        var collations = new TdsResultSet();
        collations.Columns.Add(new TdsColumn("colid", TdsColumnType.Int32));
        collations.Columns.Add(new TdsColumn("name", TdsColumnType.NVarChar));
        collations.Columns.Add(new TdsColumn("tds_collation_100", TdsColumnType.Binary));
        collations.Columns.Add(new TdsColumn("collation_name", TdsColumnType.NVarChar));
        for (var i = 0; i < columns.Count; i++)
        {
            var isText = columns[i].ColumnType is TdsColumnType.NVarChar or TdsColumnType.NChar or TdsColumnType.VarChar or TdsColumnType.Char or TdsColumnType.Variant or TdsColumnType.UserDefined or TdsColumnType.Table;
            collations.Rows.Add([i + 1, columns[i].Name, isText ? DefaultCollationBytes : null, isText ? DefaultCollationName : null]);
        }

        var otherResults = new TdsQueryResult();
        otherResults.ResultSets.Add(collations);
        if (readsColumnAliases)
        {
            var aliases = new TdsResultSet();
            aliases.Columns.Add(new TdsColumn("Canonical_Column_Name", TdsColumnType.NVarChar));
            aliases.Columns.Add(new TdsColumn("Aliased_Column_Name", TdsColumnType.NVarChar));
            otherResults.ResultSets.Add(aliases);
        }

        var transactionCountResponse = CreateSingleResultResponse(transactionCountResultSet, payloadSizePerPacket, protocol);
        var tableColumnsResponse = CreateSingleResultResponse(tableColumns, payloadSizePerPacket, protocol);
        WidenColumnMetadata(tableColumnsResponse, columns, protocol);
        return [.. transactionCountResponse, .. tableColumnsResponse, .. TdsResponseSerializer.CreateQueryResponse(otherResults, payloadSizePerPacket, protocol)];

        static byte[] CreateSingleResultResponse(TdsResultSet resultSet, int payloadSizePerPacket, TdsClientProtocol protocol)
        {
            var result = new TdsQueryResult();
            result.ResultSets.Add(resultSet);
            var response = TdsResponseSerializer.CreateQueryResponse(result, payloadSizePerPacket, protocol);

            // Other result sets follow: set DONE_MORE on the DONE token that ends the response
            response[^12] |= DoneMore;
            return response;
        }
    }

    /// <summary>
    /// Declares the columns of an empty result set with the widest types: the serializer sizes text, binary and decimal
    /// columns from their values, and <c>SqlBulkCopy</c> converts the rows to the declared types, so an empty result set
    /// would limit text to 4000 characters and round decimals to integers. The columns that declare their size keep it.
    /// Before TDS 7.2, which has no (max) types and a 2-byte user type, the text columns already have the widest type.
    /// </summary>
    private static void WidenColumnMetadata(byte[] response, IReadOnlyList<TdsColumn> columns, TdsClientProtocol protocol)
    {
        if (response.Length < 3 || response[0] != 0x81)
        {
            throw new InvalidOperationException("The response does not start with a COLMETADATA token.");
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(1));
        var position = 3;
        for (var i = 0; i < count; i++)
        {
            position += (protocol.IsTds72OrLater ? 4 : 2) + 2; // user type and flags
            var typeToken = response[position++];
            switch (typeToken)
            {
                case 0x63 or 0x23 or 0x22:
                    // ntext and text (with a collation) and image, then the table name, a US_VARCHAR
                    position += 4 + (typeToken is 0x63 or 0x23 ? TdsCollation.Size : 0);
                    position += 2 + (BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(position)) * 2);
                    break;

                case 0x26 or 0x68 or 0x6D or 0x6E or 0x6F or 0x24 or 0x29 or 0x2A or 0x2B or 0xF1:
                    position++; // length, scale or XML schema flag
                    break;

                case 0x6A or 0x6C:
                    response[position + 2] = columns[i].Scale ?? BulkLoadDecimalScale;
                    position += 3;
                    break;

                case 0xA5 or 0xAD:
                    Widen(response.AsSpan(position), columns[i]);
                    position += 2;
                    break;

                case 0xE7 or 0xA7:
                    Widen(response.AsSpan(position), columns[i]);
                    position += 2 + TdsCollation.Size;
                    break;

                case 0xEF or 0xAF:
                    // char and nchar have no max type: they are sized from the values, which an empty result set does not have
                    if (columns[i].MaxLength is null)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(position), MaxFixedTextLength);
                    }

                    position += 2 + TdsCollation.Size;
                    break;
            }

            position += 1 + (response[position] * 2); // column name
        }

        void Widen(Span<byte> declaredLength, TdsColumn column)
        {
            if (column.MaxLength is null && protocol.IsTds72OrLater)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(declaredLength, ushort.MaxValue);
            }
        }
    }

    private static (string Name, string? Schema, string? Database) SplitTableName(IReadOnlyList<string> parts)
    {
        static string? GetPart(IReadOnlyList<string> parts, int indexFromEnd) => parts.Count >= indexFromEnd && parts[^indexFromEnd].Length > 0 ? parts[^indexFromEnd] : null;

        return (parts[^1], GetPart(parts, 2), GetPart(parts, 3));
    }

    private byte[] CreateErrorResponse(uint number, string message, int payloadSizePerPacket)
    {
        return TdsResponseSerializer.CreateQueryResponse(
            TdsQueryResult.FromError(new TdsQueryError
            {
                Number = number,
                State = 1,
                Class = 16,
                Message = message,
            }),
            payloadSizePerPacket,
            _protocol);
    }

    /// <summary>The state of one session, the connection or a MARS session, between its requests.</summary>
    private sealed class TdsSessionState
    {
        /// <summary>Gets or sets the <c>insert bulk</c> statement whose rows the client sends next.</summary>
        public TdsPendingBulkLoad? PendingBulkLoad { get; set; }
    }

    private sealed record TdsPendingBulkLoad(IReadOnlyList<string> TableName, IReadOnlyList<string> Options);
}
