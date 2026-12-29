using System.Buffers.Binary;
using System.Diagnostics;

namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>
/// A TCP or TLS connection that carries several queries at once. The server can answer them in any order, so a response is
/// paired with its query by the identifier of the message (RFC 7766 section 7).
/// </summary>
internal sealed class DnsSharedStreamConnection : DnsSharedConnection
{
    private readonly Func<CancellationToken, Task<DnsStreamConnection>> _connect;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// The queries without a response, by identifier. The ones that timed out are kept: their response can still arrive, and
    /// must not be taken for the one of another query.
    /// </summary>
    private readonly Dictionary<ushort, DnsExchange> _exchanges = [];
    private DnsStreamConnection? _connection;

    public DnsSharedStreamConnection(Func<CancellationToken, Task<DnsStreamConnection>> connect, TimeSpan idleTimeout)
        : base(idleTimeout)
    {
        _connect = connect;
    }

    /// <summary>Gets the number of queries without a response, including the canceled ones: the server is not told that they are canceled.</summary>
    protected override int WaitingQueryCount => _exchanges.Count;

    protected override bool TryRegister(DnsExchange exchange)
    {
        return _exchanges.TryAdd(GetId(exchange.Query), exchange);
    }

    protected override async Task ConnectAsync(CancellationToken cancellationToken)
    {
        _connection = await _connect(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ReceiveAsync(CancellationToken cancellationToken)
    {
        Debug.Assert(_connection is not null);
        while (true)
        {
            var message = await _connection.ReadMessageAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new EndOfStreamException("The server closed the connection without answering.");
            if (message.Length < 2)
                throw new DnsProtocolException("DNS message is too short (minimum 12 bytes for header).");

            var id = GetId(message);
            DnsExchange? exchange;
            lock (SyncRoot)
            {
                if (_exchanges.TryGetValue(id, out exchange) && exchange.IsSent)
                {
                    _exchanges.Remove(id);
                }
                else
                {
                    exchange = null;
                }
            }

            // The next responses cannot be trusted to be paired with their query
            if (exchange is null)
                throw new DnsProtocolException($"The DNS response identifier (0x{id:X4}) does not match the identifier of a query.");

            SetResponse(exchange, message);
        }
    }

    protected override async Task SendCoreAsync(DnsExchange exchange)
    {
        Debug.Assert(_connection is not null);
        await _writeLock.WaitAsync(ClosedToken).ConfigureAwait(false);
        try
        {
            if (!TryMarkAsSent(exchange))
            {
                // The query was canceled before it was sent: it will not get a response
                lock (SyncRoot)
                {
                    _exchanges.Remove(GetId(exchange.Query));
                }

                return;
            }

            // Not the token of the caller: a message that is partially written would corrupt the connection
            await _connection.WriteMessageAsync(exchange.Query, ClosedToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    protected override async ValueTask DisposeConnectionAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static ushort GetId(byte[] message) => BinaryPrimitives.ReadUInt16BigEndian(message);
}
