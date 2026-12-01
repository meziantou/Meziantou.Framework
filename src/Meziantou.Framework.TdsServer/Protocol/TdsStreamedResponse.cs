using System.Collections.ObjectModel;
using Meziantou.Framework.Tds.Handler;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds.Protocol;

/// <summary>Writes the response of a query while its rows are produced.</summary>
internal static class TdsStreamedResponse
{
    /// <summary>
    /// The time to wait for the next row before sending the rows that do not fill a packet. It avoids a packet per row
    /// when each row completes asynchronously.
    /// </summary>
    private static readonly TimeSpan PartialPacketDelay = TimeSpan.FromMilliseconds(20);

    public static bool IsStreamed(TdsQueryResult result)
    {
        return result.Error is null && result.ResultSets.Any(resultSet => resultSet.StreamedRows is not null);
    }

    /// <summary>Writes the whole response. The exceptions of the rows end it with an error; the others are the ones of the connection.</summary>
    /// <exception cref="OperationCanceledException">The request is canceled, or the connection ended the response.</exception>
    public static async Task WriteAsync(TdsResponseWriter response, TdsQueryResult result, bool isRpc, ILogger logger, CancellationToken cancellationToken)
    {
        var error = await WriteTokensAsync(response, result, isRpc, logger, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            await response.AppendAsync(error, TdsResponseSerializer.WriteError).ConfigureAwait(false);
        }

        await response.CompleteAsync().ConfigureAwait(false);
    }

    /// <summary>Writes the tokens of the response, and returns the error that interrupts it, if any.</summary>
    private static async Task<TdsQueryError?> WriteTokensAsync(TdsResponseWriter response, TdsQueryResult result, bool isRpc, ILogger logger, CancellationToken cancellationToken)
    {
        var error = await TryAppendAsync(response, result, TdsResponseSerializer.WriteInfoMessages, logger, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        for (var i = 0; i < result.ResultSets.Count; i++)
        {
            var resultSet = result.ResultSets[i];
            TdsResponseSerializer.EncodedColumn[] columns;
            try
            {
                columns = TdsResponseSerializer.GetColumns(resultSet);
            }
            catch (Exception ex)
            {
                return CreateSerializationError(ex, logger);
            }

            error = await TryAppendAsync(response, columns, TdsResponseSerializer.WriteColumnMetadata, logger, cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                return error;
            }

            ulong rowCount;
            (rowCount, error) = resultSet.StreamedRows is { } streamedRows
                ? await WriteStreamedRowsAsync(response, columns, streamedRows, logger, cancellationToken).ConfigureAwait(false)
                : await WriteRowsAsync(response, columns, resultSet.Rows, logger, cancellationToken).ConfigureAwait(false);

            // The enumeration can set the error of the result
            error ??= result.Error;
            error ??= await TryAppendAsync(response, (result, i, rowCount, isRpc), (writer, state) => TdsResponseSerializer.WriteResultSetDone(writer, state.result, state.i, state.rowCount, state.isRpc), logger, cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                return error;
            }
        }

        return await TryAppendAsync(response, (result, response.PayloadSizePerPacket, isRpc), (writer, state) => TdsResponseSerializer.WriteTrailer(writer, state.result, state.PayloadSizePerPacket, state.isRpc), logger, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(ulong RowCount, TdsQueryError? Error)> WriteRowsAsync(TdsResponseWriter response, TdsResponseSerializer.EncodedColumn[] columns, Collection<IReadOnlyList<object?>> rows, ILogger logger, CancellationToken cancellationToken)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var error = await TryAppendRowAsync(response, columns, rows[i], logger, cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                return ((ulong)i, error);
            }
        }

        return ((ulong)rows.Count, null);
    }

    private static async Task<(ulong RowCount, TdsQueryError? Error)> WriteStreamedRowsAsync(TdsResponseWriter response, TdsResponseSerializer.EncodedColumn[] columns, IAsyncEnumerable<IReadOnlyList<object?>> rows, ILogger logger, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IAsyncEnumerator<IReadOnlyList<object?>> enumerator;
        try
        {
            enumerator = rows.GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception ex) when (!IsCancellation(ex, cancellationToken))
        {
            return (0, CreateHandlerError(ex, logger));
        }

        var rowCount = 0UL;
        TdsQueryError? error = null;
        try
        {
            while (error is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<object?> row;
                try
                {
                    if (!await MoveNextAsync(response, enumerator).ConfigureAwait(false))
                    {
                        break;
                    }

                    row = enumerator.Current;
                }
                catch (Exception ex) when (!response.IsFaulted && !IsCancellation(ex, cancellationToken))
                {
                    error = CreateHandlerError(ex, logger);
                    break;
                }

                error = await TryAppendRowAsync(response, columns, row, logger, cancellationToken).ConfigureAwait(false);
                if (error is null)
                {
                    rowCount++;
                }
            }
        }
        finally
        {
            try
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!IsCancellation(ex, cancellationToken))
                {
                    var disposeError = CreateHandlerError(ex, logger);
                    error ??= disposeError;
                }
            }
        }

        return (rowCount, error);
    }

    /// <summary>Moves to the next row, and sends the rows that do not fill a packet unless it comes soon enough.</summary>
    private static async ValueTask<bool> MoveNextAsync(TdsResponseWriter response, IAsyncEnumerator<IReadOnlyList<object?>> enumerator)
    {
        var moveNext = enumerator.MoveNextAsync();
        if (moveNext.IsCompleted || !response.HasUnsentTokens)
        {
            return await moveNext.ConfigureAwait(false);
        }

        var task = moveNext.AsTask();
        await ((Task)task).WaitAsync(PartialPacketDelay, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!task.IsCompleted)
        {
            try
            {
                await response.SendAsync().ConfigureAwait(false);
            }
            catch
            {
                // An enumerator cannot be disposed while it is moving to the next row
                await ((Task)task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw;
            }
        }

        return await task.ConfigureAwait(false);
    }

    private static async ValueTask<TdsQueryError?> TryAppendRowAsync(TdsResponseWriter response, TdsResponseSerializer.EncodedColumn[] columns, IReadOnlyList<object?> row, ILogger logger, CancellationToken cancellationToken)
    {
        var error = await TryAppendAsync(response, (columns, row, response.PayloadSizePerPacket), (writer, state) => TdsResponseSerializer.WriteRow(writer, state.columns, state.row, state.PayloadSizePerPacket), logger, cancellationToken).ConfigureAwait(false);
        if (error is null)
        {
            await response.SendFullPacketsAsync().ConfigureAwait(false);
        }

        return error;
    }

    private static async ValueTask<TdsQueryError?> TryAppendAsync<TState>(TdsResponseWriter response, TState state, Action<BinaryWriter, TState> write, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await response.AppendAsync(state, write).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (!IsCancellation(ex, cancellationToken))
        {
            return CreateSerializationError(ex, logger);
        }
    }

    private static bool IsCancellation(Exception exception, CancellationToken cancellationToken)
    {
        return exception is OperationCanceledException && cancellationToken.IsCancellationRequested;
    }

    private static TdsQueryError CreateHandlerError(Exception exception, ILogger logger)
    {
        logger.LogError(exception, "Unhandled exception while enumerating the streamed rows of a query");
        return new TdsQueryError
        {
            Number = 50002,
            State = 1,
            Class = 16,
            Message = "Unhandled query handler exception",
        };
    }

    private static TdsQueryError CreateSerializationError(Exception exception, ILogger logger)
    {
        logger.LogError(exception, "Failed to build the TDS response");
        return new TdsQueryError
        {
            Number = 50005,
            State = 1,
            Class = 16,
            Message = "Failed to build the query response",
        };
    }
}
