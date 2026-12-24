using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.DnsServer.Listeners;

internal sealed class DnsUdpListener : BackgroundService
{
    /// <summary>How long shutdown waits for in-flight requests before dropping them.</summary>
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Number of consecutive receive failures after which the loop pauses, so a permanently broken socket cannot spin the CPU.</summary>
    private const int ConsecutiveErrorsBeforeBackoff = 10;

    /// <summary>SIO_UDP_CONNRESET, which the <see cref="IOControlCode"/> enum has no member for.</summary>
    private const int SioUdpConnectionReset = -1744830452;

    /// <summary>Larger than any datagram, so that none is truncated.</summary>
    private const int ReceiveBufferSize = ushort.MaxValue;

    /// <summary>The minimum time between two logs about the dropped queries, so that a flood of queries does not flood the logs.</summary>
    private static readonly TimeSpan DroppedQueriesLogInterval = TimeSpan.FromSeconds(10);

    private readonly DnsServerOptions _options;
    private readonly DnsRequestProcessor _processor;
    private readonly ILogger<DnsUdpListener> _logger;
    private readonly PendingRequestTracker _pendingRequests = new();

    // Published once by StartAsync and never mutated afterwards: ExecuteAsync can still be iterating it
    // when a failed startup makes the host dispose the services underneath it.
    private (Socket Socket, IPEndPoint Endpoint)[] _listeners = [];

    private int _activeQueries;
    private long _droppedQueries;
    private long _lastDroppedQueriesLog = long.MinValue;

    public DnsUdpListener(DnsServerOptions options, DnsRequestProcessor processor, ILogger<DnsUdpListener> logger)
    {
        _options = options;
        _processor = processor;
        _logger = logger;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Bind up front so that a port conflict surfaces as a startup failure rather than faulting the
        // background task later, which would take the whole host down with it.
        var listeners = new List<(Socket Socket, IPEndPoint Endpoint)>(_options.UdpListeners.Count);
        try
        {
            foreach (var listenerOptions in _options.UdpListeners)
            {
                var endpoint = new IPEndPoint(listenerOptions.BindAddress, listenerOptions.Port);
                listeners.Add((CreateSocket(endpoint), endpoint));
            }
        }
        catch
        {
            foreach (var (socket, _) in listeners)
            {
                socket.Dispose();
            }

            throw;
        }

        _listeners = [.. listeners];

        return base.StartAsync(cancellationToken);
    }

    private static Socket CreateSocket(IPEndPoint endpoint)
    {
        Socket? socket = null;
        try
        {
            socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            if (MustSelectSourceAddress(endpoint))
            {
                // Set before the socket is bound, so that no datagram is received without its destination address
                var level = endpoint.AddressFamily is AddressFamily.InterNetworkV6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP;
                socket.SetSocketOption(level, SocketOptionName.PacketInformation, optionValue: true);
            }

            socket.Bind(endpoint);

            if (OperatingSystem.IsWindows())
            {
                // Without this, an ICMP "port unreachable" caused by a client that already closed its
                // socket makes the next receive fail (SIO_UDP_CONNRESET).
                socket.IOControl(SioUdpConnectionReset, [0, 0, 0, 0], optionOutValue: null);
            }

            return socket;
        }
        catch (SocketException exception)
        {
            socket?.Dispose();

            // The message of the operating system does not tell which one of the listeners failed
            throw new SocketException((int)exception.SocketErrorCode, $"Failed to bind the DNS UDP listener to {endpoint}: {exception.Message}");
        }
        catch
        {
            socket?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets whether the responses need an explicit source address: a socket bound to a wildcard address receives the queries
    /// sent to every address of the machine, and must answer each one from the address it was sent to (RFC 2181 4.1).
    /// </summary>
    private static bool MustSelectSourceAddress(IPEndPoint endpoint)
    {
        return DatagramSender.IsSupported && (endpoint.Address.Equals(IPAddress.Any) || endpoint.Address.Equals(IPAddress.IPv6Any));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tasks = new List<Task>(_listeners.Length);
        foreach (var (socket, endpoint) in _listeners)
        {
            tasks.Add(RunListenerAsync(socket, endpoint, stoppingToken));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);

        if (!await _pendingRequests.DrainAsync(DrainTimeout).ConfigureAwait(false))
        {
            _logger.LogWarning("Some UDP DNS requests were still running after {Timeout} and were abandoned", DrainTimeout);
        }

        DisposeListeners();
    }

    public override void Dispose()
    {
        DisposeListeners();
        base.Dispose();
    }

    private void DisposeListeners()
    {
        // Socket.Dispose is idempotent, so StopAsync and Dispose can both run this.
        foreach (var (socket, _) in _listeners)
        {
            socket.Dispose();
        }
    }

    private async Task RunListenerAsync(Socket socket, IPEndPoint endpoint, CancellationToken stoppingToken)
    {
        var selectSourceAddress = MustSelectSourceAddress(endpoint);
        var anyEndPoint = new IPEndPoint(endpoint.AddressFamily is AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        var buffer = new byte[ReceiveBufferSize];

        _logger.LogInformation("DNS UDP listener started on {Endpoint}", endpoint);

        var consecutiveErrors = 0;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                int receivedBytes;
                IPEndPoint remoteEndPoint;
                IPPacketInformation? packetInformation = null;
                try
                {
                    if (selectSourceAddress)
                    {
                        var result = await socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, anyEndPoint, stoppingToken).ConfigureAwait(false);
                        receivedBytes = result.ReceivedBytes;
                        remoteEndPoint = (IPEndPoint)result.RemoteEndPoint;
                        packetInformation = result.PacketInformation;
                    }
                    else
                    {
                        var result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, anyEndPoint, stoppingToken).ConfigureAwait(false);
                        receivedBytes = result.ReceivedBytes;
                        remoteEndPoint = (IPEndPoint)result.RemoteEndPoint;
                    }

                    consecutiveErrors = 0;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException exception) when (exception.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted or SocketError.Shutdown)
                {
                    // The socket was closed underneath the pending receive; that is shutdown, not an error.
                    break;
                }
                catch (SocketException exception)
                {
                    // A datagram socket reports per-peer errors on receive. They say nothing about the
                    // socket's health, so log and carry on serving instead of taking the host down.
                    _logger.LogWarning(exception, "Error receiving a UDP DNS request on {Endpoint}", endpoint);

                    if (++consecutiveErrors >= ConsecutiveErrorsBeforeBackoff)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(100), stoppingToken).ConfigureAwait(false);
                    }

                    continue;
                }

                // The source address of a datagram can be forged, so the limits by client that a handler can have do not
                // bound the number of queries in progress.
                if (Interlocked.Increment(ref _activeQueries) > _options.MaxConcurrentUdpQueries)
                {
                    Interlocked.Decrement(ref _activeQueries);
                    ReportDroppedQuery();
                    continue;
                }

                _pendingRequests.Begin();

                // Fire and forget to handle concurrent requests
#pragma warning disable CA2025 // The socket outlives the task
                _ = HandleRequestAsync(socket, buffer.AsSpan(0, receivedBytes).ToArray(), remoteEndPoint, packetInformation, stoppingToken);
#pragma warning restore CA2025
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected during shutdown
        }

        _logger.LogInformation("DNS UDP listener stopped on {Endpoint}", endpoint);
    }

    private void ReportDroppedQuery()
    {
        Interlocked.Increment(ref _droppedQueries);

        var now = Environment.TickCount64;
        var lastLog = Volatile.Read(ref _lastDroppedQueriesLog);
        if (lastLog is not long.MinValue && now - lastLog < DroppedQueriesLogInterval.TotalMilliseconds)
            return;

        // Several listeners can get here at the same time
        if (Interlocked.CompareExchange(ref _lastDroppedQueriesLog, now, lastLog) == lastLog)
        {
            _logger.LogWarning("{MaxConcurrentUdpQueries} UDP DNS queries are in progress: {DroppedQueries} queries were dropped since the last report", _options.MaxConcurrentUdpQueries, Interlocked.Exchange(ref _droppedQueries, 0));
        }
    }

    private async Task HandleRequestAsync(Socket socket, byte[] query, IPEndPoint remoteEndPoint, IPPacketInformation? packetInformation, CancellationToken stoppingToken)
    {
        try
        {
            var responseBytes = await _processor.ProcessAsync(query, DnsServerProtocol.Udp, remoteEndPoint, _options.MaxUdpResponseSize, stoppingToken).ConfigureAwait(false);
            if (responseBytes is null)
                return;

            // The address of the query cannot always send: it can be a broadcast address, or have been removed since then
            if (packetInformation is { } information && DatagramSender.TrySend(socket, responseBytes, remoteEndPoint.Serialize(), information.Address, information.Interface))
                return;

            await socket.SendToAsync(responseBytes, SocketFlags.None, remoteEndPoint, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected during shutdown
        }
        catch (ObjectDisposedException)
        {
            // The listener was disposed while the response was being sent
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling UDP DNS request from {RemoteEndPoint}", remoteEndPoint);
        }
        finally
        {
            Interlocked.Decrement(ref _activeQueries);
            _pendingRequests.End();
        }
    }
}
