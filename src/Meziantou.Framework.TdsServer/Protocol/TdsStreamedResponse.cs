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
        return result.Error is null && (result.StreamedResultSets is not null || result.ResultSets.Any(resultSet => resultSet.StreamedRows is not null));
    }

    /// <summary>Writes the whole response. The exceptions of the rows end it with an error; the others are the ones of the connection.</summary>
    /// <exception cref="OperationCanceledException">The request is canceled, or the connection ended the response.</exception>
    public static async Task WriteAsync(TdsResponseWriter response, TdsQueryResult result, bool isRpc, ILogger logger, CancellationToken cancellationToken, IReadOnlyList<TdsQueryParameter>? requestParameters = null)
    {
        var error = await WriteTokensAsync(response, result, isRpc, requestParameters, logger, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            await response.AppendAsync(error, (writer, error) => TdsResponseSerializer.WriteError(writer, error, response.Protocol)).ConfigureAwait(false);
        }

        await response.CompleteAsync().ConfigureAwait(false);
    }

    /// <summary>Writes the tokens of the response, and returns the error that interrupts it, if any.</summary>
    private static async Task<TdsQueryError?> WriteTokensAsync(TdsResponseWriter response, TdsQueryResult result, bool isRpc, IReadOnlyList<TdsQueryParameter>? requestParameters, ILogger logger, CancellationToken cancellationToken)
    {
        var error = await TryAppendAsync(response, result, (writer, result) => TdsResponseSerializer.WriteInfoMessages(writer, result, response.Protocol), logger, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var resultSets = new ResultSetEnumerator(response, result, logger, cancellationToken);
        try
        {
            error = await WriteResultSetsAsync(response, result, resultSets, isRpc, requestParameters, logger, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            var disposeError = await resultSets.DisposeAsync().ConfigureAwait(false);
            error ??= disposeError;
        }

        return error;
    }

    private static async Task<TdsQueryError?> WriteResultSetsAsync(TdsResponseWriter response, TdsQueryResult result, ResultSetEnumerator resultSets, bool isRpc, IReadOnlyList<TdsQueryParameter>? requestParameters, ILogger logger, CancellationToken cancellationToken)
    {
        // The next result set is only requested once the previous one is sent, as its DONE token tells whether another
        // result set follows
        var (resultSet, error) = await resultSets.MoveNextAsync().ConfigureAwait(false);
        var hasResultSets = resultSet is not null;
        while (error is null && resultSet is not null)
        {
            TdsResponseSerializer.EncodedColumn[] columns;
            try
            {
                columns = TdsResponseSerializer.GetColumns(resultSet, response.Protocol);
            }
            catch (Exception ex)
            {
                return CreateSerializationError(ex, logger);
            }

            error = await TryAppendAsync(response, columns, (writer, columns) => TdsResponseSerializer.WriteColumnMetadata(writer, columns, response.Protocol), logger, cancellationToken).ConfigureAwait(false);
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
            if (error is not null)
            {
                return error;
            }

            (resultSet, error) = await resultSets.MoveNextAsync().ConfigureAwait(false);
            error ??= result.Error;
            error ??= await TryAppendAsync(response, (result, HasNext: resultSet is not null, rowCount, isRpc), (writer, state) => TdsResponseSerializer.WriteResultSetDone(writer, state.result, state.HasNext, state.rowCount, state.isRpc, response.Protocol), logger, cancellationToken).ConfigureAwait(false);
        }

        error ??= result.Error;
        if (error is not null)
        {
            return error;
        }

        return await TryAppendAsync(response, (result, hasResultSets, response.PayloadSizePerPacket, response.Protocol, isRpc, requestParameters), (writer, state) => TdsResponseSerializer.WriteTrailer(writer, state.result, state.hasResultSets, state.PayloadSizePerPacket, state.Protocol, state.isRpc, state.requestParameters), logger, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Moves to the next item, and sends the rows that do not fill a packet unless it comes soon enough.</summary>
    private static async ValueTask<bool> MoveNextAsync<T>(TdsResponseWriter response, IAsyncEnumerator<T> enumerator)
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
        logger.LogError(exception, "Unhandled exception while enumerating the streamed rows or result sets of a query");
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

    /// <summary>Enumerates <see cref="TdsQueryResult.ResultSets"/>, then <see cref="TdsQueryResult.StreamedResultSets"/>.</summary>
    private sealed class ResultSetEnumerator(TdsResponseWriter response, TdsQueryResult result, ILogger logger, CancellationToken cancellationToken)
    {
        private int _index;
        private IAsyncEnumerator<TdsResultSet>? _enumerator;
        private bool _completed;

        /// <summary>Gets the next result set, or <see langword="null"/> when there is none, and the error that ends the enumeration, if any.</summary>
        public async ValueTask<(TdsResultSet? ResultSet, TdsQueryError? Error)> MoveNextAsync()
        {
            if (_index < result.ResultSets.Count)
            {
                return (result.ResultSets[_index++], null);
            }

            if (_completed || result.StreamedResultSets is not { } streamedResultSets)
            {
                return (null, null);
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _enumerator ??= streamedResultSets.GetAsyncEnumerator(cancellationToken);
                if (!await TdsStreamedResponse.MoveNextAsync(response, _enumerator).ConfigureAwait(false))
                {
                    // Disposed before the DONE token of the last result set, so its exception can still end the response
                    _completed = true;
                    return (null, await DisposeAsync().ConfigureAwait(false));
                }

                return _enumerator.Current is { } resultSet
                    ? (resultSet, null)
                    : throw new InvalidOperationException($"{nameof(TdsQueryResult.StreamedResultSets)} cannot contain a null result set.");
            }
            catch (Exception ex) when (!response.IsFaulted && !IsCancellation(ex, cancellationToken))
            {
                _completed = true;
                return (null, CreateHandlerError(ex, logger));
            }
        }

        /// <summary>Disposes the enumerator of the streamed result sets, and returns the error it throws, if any.</summary>
        public async ValueTask<TdsQueryError?> DisposeAsync()
        {
            if (_enumerator is not { } enumerator)
            {
                return null;
            }

            _enumerator = null;
            try
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (!IsCancellation(ex, cancellationToken))
            {
                return CreateHandlerError(ex, logger);
            }

            return null;
        }
    }
}
