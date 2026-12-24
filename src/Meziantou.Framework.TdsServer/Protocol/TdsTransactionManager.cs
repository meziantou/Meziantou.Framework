using System.Buffers.Binary;
using System.Data;
using System.Net;
using System.Security.Claims;
using Meziantou.Framework.Tds.Handler;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds.Protocol;

/// <summary>Tracks the transaction of a connection and answers the transaction manager requests (MS-TDS 2.2.6.9).</summary>
/// <remarks>
/// The MARS sessions of a connection share its transaction, so requests are processed one at a time and the
/// identifier of the transaction can be read from any session.
/// </remarks>
internal sealed class TdsTransactionManager : IDisposable
{
    private const ushort BeginTransactionRequest = 5;
    private const ushort CommitTransactionRequest = 7;
    private const ushort RollbackTransactionRequest = 8;
    private const ushort SaveTransactionRequest = 9;

    private static long s_lastTransactionId;

    private readonly TdsTransactionDelegate? _handler;
    private readonly TdsClientProtocol _protocol;
    private readonly string _connectionId;
    private readonly EndPoint _remoteEndPoint;
    private readonly ClaimsPrincipal? _userContext;
    private readonly ILogger _logger;
    private readonly Func<long, CancellationToken, Task> _waitForCanceledRequestsAsync;
    private readonly List<string> _savepoints = [];
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _transactionName;
    private volatile bool _isConnectionClosing;

    // 0 when there is no transaction: identifiers start at 1.
    private long _transactionId;

    /// <summary>Initializes a new instance of the <see cref="TdsTransactionManager"/> class.</summary>
    /// <param name="handler">The handler of the application.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="remoteEndPoint">The address of the client.</param>
    /// <param name="userContext">The user of the connection.</param>
    /// <param name="protocol">The protocol negotiated with the client.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="waitForCanceledRequestsAsync">Waits until the canceled requests that run in a transaction complete.</param>
    public TdsTransactionManager(TdsTransactionDelegate? handler, string connectionId, EndPoint remoteEndPoint, ClaimsPrincipal? userContext, TdsClientProtocol protocol, ILogger logger, Func<long, CancellationToken, Task> waitForCanceledRequestsAsync)
    {
        _handler = handler;
        _protocol = protocol;
        _connectionId = connectionId;
        _remoteEndPoint = remoteEndPoint;
        _userContext = userContext;
        _logger = logger;
        _waitForCanceledRequestsAsync = waitForCanceledRequestsAsync;
    }

    /// <summary>Gets the identifier of the active transaction, or <see langword="null"/> when there is none.</summary>
    public long? TransactionId
    {
        get => Interlocked.Read(ref _transactionId) is var id and not 0 ? id : null;
        private set => Interlocked.Exchange(ref _transactionId, value ?? 0);
    }

    /// <summary>
    /// Runs a request in the active transaction: sets its transaction identifier, once the transaction manager requests that
    /// are still running, which may be canceled, complete.
    /// </summary>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    public async ValueTask EnlistAsync(ITdsTransactionRequest request, CancellationToken cancellationToken)
    {
        await EnterAsync(request, cancellationToken).ConfigureAwait(false);
        request.TransactionId = TransactionId;
        _lock.Release();
    }

    /// <summary>Processes a request, and gives its response to <paramref name="appendResponseAsync"/>.</summary>
    /// <remarks>
    /// <paramref name="appendResponseAsync"/> throws when the client canceled the request, so it will not know that a transaction
    /// begins: the transaction is rolled back, before the next request can run in it. When the connection is closing,
    /// <see cref="AbortAsync"/> rolls it back.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    public async ValueTask ProcessAsync(ITdsTransactionRequest request, byte[] payload, Func<byte[], ValueTask> appendResponseAsync, CancellationToken cancellationToken)
    {
        await EnterAsync(request, cancellationToken).ConfigureAwait(false);
        try
        {
            var previousTransactionId = TransactionId;
            var response = await ProcessCoreAsync(payload, cancellationToken).ConfigureAwait(false);
            try
            {
                await appendResponseAsync(response).ConfigureAwait(false);
            }
            catch when (!_isConnectionClosing && TransactionId is not null && TransactionId != previousTransactionId)
            {
                try
                {
                    await AbortCoreAsync(isConnectionClosing: false).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unhandled exception in transaction handler while rolling back the transaction of a canceled request");
                }

                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Creates the error of a request whose handler throws.</summary>
    public static TdsQueryError CreateUnhandledExceptionError() => new()
    {
        Number = 50002,
        Message = "Unhandled transaction handler exception",
    };

    private async ValueTask EnterAsync(ITdsTransactionRequest request, CancellationToken cancellationToken)
    {
        // The token of a request whose client stopped sending is already canceled, but the client may still read the
        // response: do not fail when there is nothing to wait for
#pragma warning disable MA0042 // The call does not block
        if (!_lock.Wait(TimeSpan.Zero, CancellationToken.None))
#pragma warning restore MA0042
        {
            await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        // A request can start long after it was received. When the client canceled it meanwhile, the client may already have
        // ended the transaction, or started another one: the request must not run outside of its transaction, nor end the
        // wrong one. A request canceled after this check is counted in its transaction.
        if (request.IsDiscarded)
        {
            _lock.Release();
            throw new OperationCanceledException("The request was canceled before it started.", cancellationToken);
        }
    }

    public void Dispose() => _lock.Dispose();

    /// <summary>Returns whether a request commits or rolls back, so the client must get its outcome even when it cancels the request.</summary>
    public static bool EndsTransaction(byte[] payload) => TryParse(payload, out var request) && request.RequestType is (CommitTransactionRequest or RollbackTransactionRequest);

    /// <summary>Tells that the connection is closing, so <see cref="AbortAsync"/> is called once its requests complete.</summary>
    public void OnConnectionClosing() => _isConnectionClosing = true;

    private async ValueTask<byte[]> ProcessCoreAsync(byte[] payload, CancellationToken cancellationToken)
    {
        if (!TryParse(payload, out var request))
        {
            return TdsResponseSerializer.CreateProtocolError(50001, "Unsupported transaction manager request", _protocol);
        }

        return request.RequestType switch
        {
            BeginTransactionRequest => await BeginAsync(request, cancellationToken).ConfigureAwait(false),
            CommitTransactionRequest or RollbackTransactionRequest => await EndAsync(request, cancellationToken).ConfigureAwait(false),
            SaveTransactionRequest => await SaveAsync(request, cancellationToken).ConfigureAwait(false),
            _ => TdsResponseSerializer.CreateProtocolError(50001, $"Unsupported transaction manager request: {request.RequestType}", _protocol),
        };
    }

    /// <summary>Rolls back the active transaction because the connection is closing, as SQL Server does.</summary>
    public async ValueTask AbortAsync()
    {
        await _lock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await AbortCoreAsync(isConnectionClosing: true).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async ValueTask AbortCoreAsync(bool isConnectionClosing)
    {
        if (TransactionId is not { } transactionId)
        {
            return;
        }

        var context = CreateContext(TdsTransactionRequestType.Rollback, transactionId, savepointName: null, IsolationLevel.Unspecified, isConnectionClosing);
        End();
        if (_handler is null)
        {
            return;
        }

        // The client does not know about the rollback, so there is nobody to send the error to
        var error = await _handler(context, CancellationToken.None).ConfigureAwait(false);
        if (error is not null)
        {
            _logger.LogWarning("The transaction handler returned the error {ErrorNumber} for the rollback of the transaction {TransactionId}, which the client did not request: {ErrorMessage}", error.Number, transactionId, error.Message);
        }
    }

    private async ValueTask<byte[]> BeginAsync(TransactionRequest request, CancellationToken cancellationToken)
    {
        if (TransactionId is not null)
        {
            return CreateError(50006, "The connection already has an active transaction.");
        }

        var transactionId = Interlocked.Increment(ref s_lastTransactionId);
        var error = await InvokeHandlerAsync(TdsTransactionRequestType.Begin, transactionId, request.Name, savepointName: null, request.IsolationLevel, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return CreateError(error);
        }

        Begin(transactionId, request.Name);
        return TdsResponseSerializer.CreateTransactionResponse(endedTransactionId: null, committed: false, begunTransactionId: transactionId, _protocol);
    }

    private async ValueTask<byte[]> EndAsync(TransactionRequest request, CancellationToken cancellationToken)
    {
        var commit = request.RequestType is CommitTransactionRequest;
        if (TransactionId is not { } transactionId)
        {
            return commit
                ? CreateError(3902, "The COMMIT TRANSACTION request has no corresponding BEGIN TRANSACTION.")
                : CreateError(3903, "The ROLLBACK TRANSACTION request has no corresponding BEGIN TRANSACTION.");
        }

        // A canceled request may still change data in the transaction until its handler completes
        await _waitForCanceledRequestsAsync(transactionId, cancellationToken).ConfigureAwait(false);

        // SqlTransaction.Rollback(savePointName) sends the savepoint name. A rollback to a savepoint keeps the
        // transaction open, and the savepoints created after it are gone.
        if (!commit && !string.IsNullOrEmpty(request.Name) && !string.Equals(request.Name, _transactionName, StringComparison.Ordinal))
        {
            var savepointIndex = _savepoints.LastIndexOf(request.Name);
            if (savepointIndex < 0)
            {
                return CreateError(6401, $"Cannot roll back {request.Name}. No transaction or savepoint of that name was found.");
            }

            var savepointError = await InvokeHandlerAsync(TdsTransactionRequestType.Rollback, transactionId, _transactionName, request.Name, IsolationLevel.Unspecified, cancellationToken).ConfigureAwait(false);
            if (savepointError is not null)
            {
                return CreateError(savepointError);
            }

            _savepoints.RemoveRange(savepointIndex + 1, _savepoints.Count - savepointIndex - 1);
            return TdsResponseSerializer.CreateTransactionResponse(endedTransactionId: null, committed: false, begunTransactionId: null, _protocol);
        }

        var error = await InvokeHandlerAsync(commit ? TdsTransactionRequestType.Commit : TdsTransactionRequestType.Rollback, transactionId, _transactionName, savepointName: null, IsolationLevel.Unspecified, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return CreateError(error);
        }

        End();

        // fBeginXact: the client asks for a new transaction as soon as this one ends.
        long? newTransactionId = null;
        if (request.BeginNewTransaction)
        {
            var nextTransactionId = Interlocked.Increment(ref s_lastTransactionId);
            TdsQueryError? beginError;
            try
            {
                beginError = await InvokeHandlerAsync(TdsTransactionRequestType.Begin, nextTransactionId, request.NewName, savepointName: null, request.IsolationLevel, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The client canceled the request, but it must know that the previous transaction ended
                return TdsResponseSerializer.CreateTransactionResponse(transactionId, commit, begunTransactionId: null, _protocol);
            }
            catch (Exception ex)
            {
                // The client must know that the previous transaction ended
                _logger.LogError(ex, "Unhandled exception in transaction handler");
                beginError = CreateUnhandledExceptionError();
            }

            if (beginError is not null)
            {
                return TdsResponseSerializer.CreateTransactionResponse(transactionId, commit, begunTransactionId: null, _protocol, beginError);
            }

            Begin(nextTransactionId, request.NewName);
            newTransactionId = nextTransactionId;
        }

        return TdsResponseSerializer.CreateTransactionResponse(transactionId, commit, newTransactionId, _protocol);
    }

    private async ValueTask<byte[]> SaveAsync(TransactionRequest request, CancellationToken cancellationToken)
    {
        if (TransactionId is not { } transactionId)
        {
            return CreateError(628, "Cannot issue SAVE TRANSACTION when there is no active transaction.");
        }

        if (string.IsNullOrEmpty(request.Name))
        {
            return CreateError(50001, "A savepoint requires a name.");
        }

        await _waitForCanceledRequestsAsync(transactionId, cancellationToken).ConfigureAwait(false);

        var error = await InvokeHandlerAsync(TdsTransactionRequestType.Save, transactionId, _transactionName, request.Name, IsolationLevel.Unspecified, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return CreateError(error);
        }

        _savepoints.Add(request.Name);
        return TdsResponseSerializer.CreateTransactionResponse(endedTransactionId: null, committed: false, begunTransactionId: null, _protocol);
    }

    private void Begin(long transactionId, string? name)
    {
        TransactionId = transactionId;
        _transactionName = string.IsNullOrEmpty(name) ? null : name;
        _savepoints.Clear();
    }

    private void End()
    {
        TransactionId = null;
        _transactionName = null;
        _savepoints.Clear();
    }

    private ValueTask<TdsQueryError?> InvokeHandlerAsync(TdsTransactionRequestType requestType, long transactionId, string? transactionName, string? savepointName, IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        if (_handler is null)
        {
            return ValueTask.FromResult<TdsQueryError?>(null);
        }

        var context = CreateContext(requestType, transactionId, savepointName, isolationLevel, isConnectionClosing: false, transactionName);
        return _handler(context, cancellationToken);
    }

    private TdsTransactionContext CreateContext(TdsTransactionRequestType requestType, long transactionId, string? savepointName, IsolationLevel isolationLevel, bool isConnectionClosing, string? transactionName = null)
    {
        return new TdsTransactionContext
        {
            ConnectionId = _connectionId,
            RemoteEndPoint = _remoteEndPoint,
            UserContext = _userContext,
            RequestType = requestType,
            TransactionId = transactionId,
            TransactionName = string.IsNullOrEmpty(transactionName) ? _transactionName : transactionName,
            SavepointName = savepointName,
            IsolationLevel = isolationLevel,
            IsConnectionClosing = isConnectionClosing,
        };
    }

    private byte[] CreateError(uint number, string message)
    {
        return CreateError(new TdsQueryError { Number = number, Message = message });
    }

    private byte[] CreateError(TdsQueryError error)
    {
        return TdsResponseSerializer.CreateTransactionResponse(endedTransactionId: null, committed: false, begunTransactionId: null, _protocol, error);
    }

    private static bool TryParse(byte[] payload, out TransactionRequest request)
    {
        request = default;
        ReadOnlySpan<byte> data = payload.AsSpan(TdsQueryRequestParser.GetPayloadOffsetAfterAllHeaders(payload));
        if (data.Length < 2)
        {
            return false;
        }

        var requestType = BinaryPrimitives.ReadUInt16LittleEndian(data);
        data = data[2..];
        switch (requestType)
        {
            case BeginTransactionRequest:
                {
                    if (data.Length < 1)
                        return false;

                    var isolationLevel = ToIsolationLevel(data[0]);
                    data = data[1..];
                    if (!TryReadName(ref data, out var name))
                        return false;

                    request = new TransactionRequest(requestType, name, isolationLevel, BeginNewTransaction: false, NewName: null);
                    return true;
                }

            case CommitTransactionRequest:
            case RollbackTransactionRequest:
                {
                    if (!TryReadName(ref data, out var name))
                        return false;

                    if (data.Length < 1)
                        return false;

                    var beginNewTransaction = (data[0] & 0x01) != 0;
                    data = data[1..];
                    var isolationLevel = IsolationLevel.Unspecified;
                    string? newName = null;
                    if (beginNewTransaction)
                    {
                        if (data.Length < 1)
                            return false;

                        isolationLevel = ToIsolationLevel(data[0]);
                        data = data[1..];
                        if (!TryReadName(ref data, out newName))
                            return false;
                    }

                    request = new TransactionRequest(requestType, name, isolationLevel, beginNewTransaction, newName);
                    return true;
                }

            case SaveTransactionRequest:
                {
                    if (!TryReadName(ref data, out var name))
                        return false;

                    request = new TransactionRequest(requestType, name, IsolationLevel.Unspecified, BeginNewTransaction: false, NewName: null);
                    return true;
                }

            default:
                request = new TransactionRequest(requestType, Name: null, IsolationLevel.Unspecified, BeginNewTransaction: false, NewName: null);
                return true;
        }
    }

    /// <summary>Reads a name: unlike most strings of the protocol, its length prefix counts bytes, not characters.</summary>
    private static bool TryReadName(ref ReadOnlySpan<byte> data, out string? value)
    {
        value = null;
        if (data.Length < 1)
        {
            return false;
        }

        var byteLength = data[0];
        if (byteLength % 2 != 0 || data.Length < 1 + byteLength)
        {
            return false;
        }

        value = byteLength == 0 ? null : Encoding.Unicode.GetString(data.Slice(1, byteLength));
        data = data[(1 + byteLength)..];
        return true;
    }

    private static IsolationLevel ToIsolationLevel(byte value)
    {
        return value switch
        {
            1 => IsolationLevel.ReadUncommitted,
            2 => IsolationLevel.ReadCommitted,
            3 => IsolationLevel.RepeatableRead,
            4 => IsolationLevel.Serializable,
            5 => IsolationLevel.Snapshot,
            _ => IsolationLevel.Unspecified,
        };
    }

    private readonly record struct TransactionRequest(ushort RequestType, string? Name, IsolationLevel IsolationLevel, bool BeginNewTransaction, string? NewName);
}
