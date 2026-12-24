using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Quic;
using System.Runtime.Versioning;

namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>A QUIC connection that carries several queries at once, each one with its response on its own stream (RFC 9250 section 4.2).</summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("windows")]
internal sealed class DnsSharedQuicConnection : DnsSharedConnection
{
    /// <summary>DOQ_NO_ERROR (RFC 9250 section 4.3).</summary>
    public const long NoErrorCode = 0;

    /// <summary>DOQ_REQUEST_CANCELLED (RFC 9250 section 4.3).</summary>
    public const long RequestCancelledErrorCode = 3;

    private readonly Func<CancellationToken, ValueTask<QuicConnection>> _connect;
    private QuicConnection? _connection;

    public DnsSharedQuicConnection(Func<CancellationToken, ValueTask<QuicConnection>> connect, TimeSpan idleTimeout)
        : base(idleTimeout)
    {
        _connect = connect;
    }

    protected override async Task ConnectAsync(CancellationToken cancellationToken)
    {
        _connection = await _connect(cancellationToken).ConfigureAwait(false);
    }

    protected override Task ReceiveAsync(CancellationToken cancellationToken)
    {
        // Each query reads its own stream. When the server closes the connection, the next query fails, and opens another one.
        return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    protected override async Task SendCoreAsync(DnsExchange exchange)
    {
        Debug.Assert(_connection is not null);
        if (!TryMarkAsSent(exchange))
            return;

        // A stream belongs to its query, so it can be canceled with it
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(exchange.CancellationToken, ClosedToken);
        try
        {
            SetResponse(exchange, await SendAsync(_connection, exchange.Query, cts.Token).ConfigureAwait(false));
        }
        catch (QuicException ex) when (ex.QuicError is QuicError.StreamAborted)
        {
            SetError(exchange, ex);
        }
        catch (EndOfStreamException ex)
        {
            SetError(exchange, ex);
        }
        catch (OperationCanceledException) when (exchange.CancellationToken.IsCancellationRequested)
        {
            // The caller no longer waits for the response
        }
    }

    protected override async ValueTask DisposeConnectionAsync()
    {
        if (_connection is not null)
        {
            // Closes the connection with DefaultCloseErrorCode
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> SendAsync(QuicConnection connection, byte[] query, CancellationToken cancellationToken)
    {
        // Disposing a stream that is not complete aborts it with DefaultStreamErrorCode
        var stream = await connection.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, cancellationToken).ConfigureAwait(false);
        await using var streamScope = stream.ConfigureAwait(false);

        // RFC 9250 section 4.2: a 2-byte length prefix, as over TCP
        var message = new byte[query.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(message, (ushort)query.Length);
        query.CopyTo(message, 2);
        await stream.WriteAsync(message, completeWrites: true, cancellationToken).ConfigureAwait(false);

        var lengthPrefix = new byte[2];
        await stream.ReadExactlyAsync(lengthPrefix, cancellationToken).ConfigureAwait(false);
        var response = new byte[BinaryPrimitives.ReadUInt16BigEndian(lengthPrefix)];
        await stream.ReadExactlyAsync(response, cancellationToken).ConfigureAwait(false);
        return response;
    }
}
