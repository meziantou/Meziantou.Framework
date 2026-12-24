using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Meziantou.Framework.WasmEngine.Wasi.Internal;

namespace Meziantou.Framework.WasmEngine.Wasi;

/// <summary>
/// A network inside the process: the sockets of the components connect to each other and to the host
/// (<see cref="ConnectAsync"/>, <see cref="Listen"/>), without the network of the machine. It works on every platform,
/// including the browser.
/// </summary>
/// <remarks>
/// <para>
/// The addresses of the network are the loopback addresses (<c>127.0.0.0/8</c> and <c>::1</c>) and the
/// <see cref="LocalAddresses"/>: a socket binds to one of them, or to the unspecified address (all of them). The other
/// addresses are not reachable. The ports are allocated as on a machine: a port 0 is a free port from 49152, and two
/// sockets cannot bind to the same port of the same address.
/// </para>
/// <para>
/// The names are the <see cref="HostNames"/>: <c>localhost</c> is the loopback addresses.
/// </para>
/// <para>
/// The queues are limited as on a machine: a connection to a listening socket whose queue of pending connections is full
/// (its backlog, at most 4096) is refused, and a datagram that does not fit in the receive buffer of its destination
/// (<see cref="WasiUdpSocket.ReceiveBufferSize"/>, at most 4 MiB) is lost.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.WasmEngine.Wasi.Tests/WasiComponentContextTests.cs" ref:region="WasiNetwork_InMemoryNetwork" ref:dedent="true">
/// // A network inside the process: the host listens and connects next to the components, without the network of the machine
/// var network = new WasiInMemoryNetwork();
/// using var listener = network.Listen(new IPEndPoint(IPAddress.Loopback, 8080));
///
/// await using var client = await network.ConnectAsync(new IPEndPoint(IPAddress.Loopback, 8080));
/// await using var server = await listener.AcceptAsync();
/// await client.WriteAsync("ping"u8.ToArray());
///
/// var buffer = new byte[4];
/// await server.ReadExactlyAsync(buffer);
/// Assert.Equal("ping", Encoding.ASCII.GetString(buffer));
///
/// var wasi = new WasiComponentContext(new WasiOptions { Network = network });
/// </code>
/// </example>
public sealed class WasiInMemoryNetwork : WasiNetwork
{
    private const int FirstEphemeralPort = 49152;

    /// <summary>The largest queue of pending connections of a listening socket (as <c>SOMAXCONN</c> on Linux).</summary>
    internal const int MaxListenBacklog = 4096;

    /// <summary>The largest receive buffer of a UDP socket, in bytes.</summary>
    internal const int MaxReceiveBufferSize = 4 * 1024 * 1024;

    /// <summary>The bytes that a datagram uses in the receive buffer in addition to its data, so that the empty datagrams count.</summary>
    internal const int DatagramOverhead = 256;

    private readonly Lock _lock = new();
    private readonly PortTable _tcpPorts = new();
    private readonly PortTable _udpPorts = new();

    /// <summary>Gets the addresses of the network, in addition to the loopback addresses. The default is no address.</summary>
    public IList<IPAddress> LocalAddresses { get; } = [];

    /// <summary>Gets the addresses of the host names (compared without case). The default is <c>localhost</c>, whose addresses are <c>127.0.0.1</c> and <c>::1</c>.</summary>
    public IDictionary<string, IReadOnlyList<IPAddress>> HostNames { get; } = new Dictionary<string, IReadOnlyList<IPAddress>>(StringComparer.OrdinalIgnoreCase)
    {
        ["localhost"] = [IPAddress.Loopback, IPAddress.IPv6Loopback],
    };

    /// <inheritdoc/>
    public override WasiTcpSocket CreateTcpSocket(AddressFamily addressFamily) => new InMemoryTcpSocket(this, CheckFamily(addressFamily));

    /// <inheritdoc/>
    public override WasiUdpSocket CreateUdpSocket(AddressFamily addressFamily) => new InMemoryUdpSocket(this, CheckFamily(addressFamily));

    /// <inheritdoc/>
    public override ValueTask<IReadOnlyList<IPAddress>> ResolveAddressesAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            if (HostNames.TryGetValue(name, out var addresses) && addresses.Count > 0)
                return ValueTask.FromResult<IReadOnlyList<IPAddress>>([.. addresses]);
        }

        return ValueTask.FromException<IReadOnlyList<IPAddress>>(new SocketException((int)SocketError.HostNotFound));
    }

    /// <summary>Connects the host to a listening socket of the network, such as a server of a component.</summary>
    /// <param name="remoteEndPoint">The address of the listening socket.</param>
    /// <param name="cancellationToken">The token to cancel the connection.</param>
    /// <returns>The stream of the connection: dispose it to close the connection.</returns>
    /// <exception cref="SocketException">No socket listens on the address (<see cref="SocketError.ConnectionRefused"/>).</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The stream owns the socket")]
    public async ValueTask<Stream> ConnectAsync(IPEndPoint remoteEndPoint, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(remoteEndPoint);
        var socket = new InMemoryTcpSocket(this, CheckFamily(remoteEndPoint.AddressFamily));
        try
        {
            await socket.ConnectAsync(remoteEndPoint, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new InMemoryTcpStream(socket);
    }

    /// <summary>Listens on an address of the network for the connections of the components, such as a server of the host.</summary>
    /// <param name="localEndPoint">The address. The port 0 is a free port.</param>
    /// <returns>The listener: dispose it to stop listening.</returns>
    /// <exception cref="SocketException">The address is not an address of the network, or is in use.</exception>
    public WasiInMemoryTcpListener Listen(IPEndPoint localEndPoint)
    {
        ArgumentNullException.ThrowIfNull(localEndPoint);
        var socket = new InMemoryTcpSocket(this, CheckFamily(localEndPoint.AddressFamily));
        try
        {
            socket.Bind(localEndPoint);
            socket.Listen(128);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new WasiInMemoryTcpListener(socket);
    }

    private static AddressFamily CheckFamily(AddressFamily addressFamily) => addressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
        ? addressFamily
        : throw new SocketException((int)SocketError.AddressFamilyNotSupported);

    private static IPAddress Unspecified(AddressFamily family) => family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;

    private static IPAddress Loopback(AddressFamily family) => family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;

    private bool IsLocal(IPAddress address) => IPAddress.IsLoopback(address) || LocalAddresses.Contains(address);

    private static bool IsUnspecified(IPAddress address) => WasiAddresses.IsUnspecified(address);

    /// <summary>Whether a socket bound to <paramref name="bound"/> receives the packets sent to <paramref name="destination"/>.</summary>
    private static bool Matches(IPEndPoint bound, IPEndPoint destination) => bound.AddressFamily == destination.AddressFamily && bound.Port == destination.Port && (IsUnspecified(bound.Address) || bound.Address.Equals(destination.Address));

    private static bool Conflicts(IPEndPoint left, IPEndPoint right) => left.AddressFamily == right.AddressFamily && left.Port == right.Port && (IsUnspecified(left.Address) || IsUnspecified(right.Address) || left.Address.Equals(right.Address));

    /// <summary>Allocates a local address to a socket: the port 0 is a free port. The lock of the network is held.</summary>
    private IPEndPoint Bind(PortTable ports, IBoundSocket socket, IPEndPoint endPoint)
    {
        if (!IsUnspecified(endPoint.Address) && !IsLocal(endPoint.Address))
            throw new SocketException((int)SocketError.AddressNotAvailable);

        return ports.Add(socket, endPoint) ?? throw new SocketException((int)SocketError.AddressAlreadyInUse);
    }

    /// <summary>A socket bound to an address. The address can change while the socket is bound, but not the port.</summary>
    private interface IBoundSocket
    {
        IPEndPoint? BoundEndPoint { get; }
    }

    /// <summary>The bound sockets of a protocol, by address family and port.</summary>
    private sealed class PortTable
    {
        private const int EphemeralPortCount = IPEndPoint.MaxPort - FirstEphemeralPort + 1;

        private readonly Dictionary<(AddressFamily Family, int Port), List<IBoundSocket>> _sockets = [];
        private int _nextPort;

        /// <summary>Adds a socket: returns its address, whose port 0 is replaced with a free port, or null when the address is in use.</summary>
        public IPEndPoint? Add(IBoundSocket socket, IPEndPoint endPoint)
        {
            if (endPoint.Port != 0)
                return TryAdd(socket, endPoint) ? endPoint : null;

            // The search starts after the last port that was allocated: the ports before it are probably in use
            for (var i = 0; i < EphemeralPortCount; i++)
            {
                var candidate = new IPEndPoint(endPoint.Address, FirstEphemeralPort + _nextPort);
                _nextPort = (_nextPort + 1) % EphemeralPortCount;
                if (TryAdd(socket, candidate))
                    return candidate;
            }

            return null;
        }

        private bool TryAdd(IBoundSocket socket, IPEndPoint endPoint)
        {
            var key = (endPoint.AddressFamily, endPoint.Port);
            if (!_sockets.TryGetValue(key, out var sockets))
            {
                _sockets.Add(key, [socket]);
                return true;
            }

            if (sockets.Exists(other => Conflicts(other.BoundEndPoint!, endPoint)))
                return false;

            sockets.Add(socket);
            return true;
        }

        public void Remove(IBoundSocket socket)
        {
            var endPoint = socket.BoundEndPoint!;
            var key = (endPoint.AddressFamily, endPoint.Port);
            if (_sockets.TryGetValue(key, out var sockets) && sockets.Remove(socket) && sockets.Count == 0)
            {
                _sockets.Remove(key);
            }
        }

        /// <summary>Returns the socket that receives the packets sent to an address, or null.</summary>
        public T? Find<T>(IPEndPoint destination, Predicate<T> match)
            where T : class, IBoundSocket
        {
            if (_sockets.TryGetValue((destination.AddressFamily, destination.Port), out var sockets))
            {
                foreach (var socket in sockets)
                {
                    if (socket is T result && Matches(result.BoundEndPoint!, destination) && match(result))
                        return result;
                }
            }

            return null;
        }
    }

    private sealed class InMemoryTcpSocket(WasiInMemoryNetwork network, AddressFamily family) : WasiTcpSocket, IBoundSocket
    {
        private Channel<InMemoryTcpSocket>? _pending;
        private WasiBytePipe? _send;
        private WasiBytePipe? _receive;
        private bool _registered;

        public override IPEndPoint? LocalEndPoint => BoundEndPoint;

        public IPEndPoint? BoundEndPoint { get; private set; }

        public override IPEndPoint? RemoteEndPoint => Peer;

        public IPEndPoint? Peer { get; private set; }

        public bool IsListening => _pending is not null;

        public override void Bind(IPEndPoint localEndPoint)
        {
            if (localEndPoint.AddressFamily != family)
                throw new SocketException((int)SocketError.AddressFamilyNotSupported);

            lock (network._lock)
            {
                BoundEndPoint = network.Bind(network._tcpPorts, this, localEndPoint);
                _registered = true;
            }
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The listener accepts the socket of the server, or disposes it")]
        public override ValueTask ConnectAsync(IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
        {
            if (!network.IsLocal(remoteEndPoint.Address))
                throw new SocketException((int)SocketError.HostUnreachable);

            if (BoundEndPoint is null)
            {
                Bind(new IPEndPoint(IPAddress.IsLoopback(remoteEndPoint.Address) ? remoteEndPoint.Address : Loopback(family), 0));
            }
            else if (IsUnspecified(BoundEndPoint.Address))
            {
                // The local address of a socket bound to all the addresses is the address of the route to the remote address
                BoundEndPoint = new IPEndPoint(remoteEndPoint.Address, BoundEndPoint.Port);
            }

            InMemoryTcpSocket? listener;
            lock (network._lock)
            {
                listener = network._tcpPorts.Find<InMemoryTcpSocket>(remoteEndPoint, static socket => socket.IsListening);
            }

            if (listener is null)
                throw new SocketException((int)SocketError.ConnectionRefused);

            // The socket of the server shares the port of the listener: it is not registered
            var server = new InMemoryTcpSocket(network, family)
            {
                BoundEndPoint = remoteEndPoint,
                Peer = BoundEndPoint,
            };

            var toServer = new WasiBytePipe();
            var toClient = new WasiBytePipe();
            server._receive = toServer;
            server._send = toClient;

            // The queue of the pending connections is full, or the listener is closed
            if (!listener._pending!.Writer.TryWrite(server))
            {
                server.Dispose();
                throw new SocketException((int)SocketError.ConnectionRefused);
            }

            _send = toServer;
            _receive = toClient;
            Peer = remoteEndPoint;
            return ValueTask.CompletedTask;
        }

        public override void Listen(int backlog)
        {
            // The connections beyond the backlog are refused (Linux also bounds the backlog with SOMAXCONN)
            _pending = Channel.CreateBounded<InMemoryTcpSocket>(new BoundedChannelOptions(Math.Clamp(backlog, 1, MaxListenBacklog))
            {
                FullMode = BoundedChannelFullMode.Wait,
            });
        }

        public override async ValueTask<WasiTcpSocket> AcceptAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await _pending!.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
                throw new SocketException((int)SocketError.OperationAborted);
            }
        }

        public override async ValueTask SendAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
        {
            var pipe = _send ?? throw new SocketException((int)SocketError.NotConnected);
            bool isOpen;
            try
            {
                isOpen = await pipe.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The writer is completed: the socket shut down its side of the connection
                throw new SocketException((int)SocketError.Shutdown);
            }

            if (!isOpen)
                throw new SocketException((int)SocketError.ConnectionReset);
        }

        public override async ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var pipe = _receive ?? throw new SocketException((int)SocketError.NotConnected);
            try
            {
                return await pipe.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                throw new SocketException((int)SocketError.Shutdown);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The socket is closed
                throw new SocketException((int)SocketError.OperationAborted);
            }
        }

        public override void ShutdownSend() => _send?.CompleteWriter();

        protected override void Dispose(bool disposing)
        {
            if (!disposing)
                return;

            lock (network._lock)
            {
                if (_registered)
                {
                    network._tcpPorts.Remove(this);
                    _registered = false;
                }
            }

            _send?.CompleteWriter();
            _receive?.CompleteReader();
            if (_pending is { } pending)
            {
                pending.Writer.TryComplete();
                while (pending.Reader.TryRead(out var connection))
                {
                    connection.Dispose();
                }
            }
        }
    }

    private sealed class InMemoryUdpSocket(WasiInMemoryNetwork network, AddressFamily family) : WasiUdpSocket, IBoundSocket
    {
        private const int MaxDatagramSize = 65507;

        private readonly Channel<(byte[] Data, IPEndPoint Source)> _datagrams = Channel.CreateUnbounded<(byte[], IPEndPoint)>();
        private int _queuedBytes;
        private IPEndPoint? _remoteEndPoint;
        private IPAddress? _boundAddress;
        private bool _registered;

        public override IPEndPoint? LocalEndPoint => BoundEndPoint;

        public IPEndPoint? BoundEndPoint { get; private set; }

        public override void Bind(IPEndPoint localEndPoint)
        {
            if (localEndPoint.AddressFamily != family)
                throw new SocketException((int)SocketError.AddressFamilyNotSupported);

            lock (network._lock)
            {
                BoundEndPoint = network.Bind(network._udpPorts, this, localEndPoint);
                _boundAddress = BoundEndPoint.Address;
                _registered = true;
            }
        }

        private void BindImplicitly()
        {
            if (BoundEndPoint is null)
            {
                Bind(new IPEndPoint(Unspecified(family), 0));
            }
        }

        public override void Connect(IPEndPoint? remoteEndPoint)
        {
            if (remoteEndPoint is not null)
            {
                BindImplicitly();
            }

            // A connected socket bound to all the addresses gets the address of the route to the remote address
            var address = remoteEndPoint is not null && IsUnspecified(_boundAddress!) && network.IsLocal(remoteEndPoint.Address) ? remoteEndPoint.Address : _boundAddress;
            if (address is not null && BoundEndPoint is { } bound)
            {
                BoundEndPoint = new IPEndPoint(address, bound.Port);
            }

            _remoteEndPoint = remoteEndPoint;
        }

        public override ValueTask SendToAsync(ReadOnlyMemory<byte> datagram, IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
        {
            if (datagram.Length > MaxDatagramSize)
                throw new SocketException((int)SocketError.MessageSize);

            BindImplicitly();

            // A datagram to an unknown address is lost, as on a network
            if (!network.IsLocal(remoteEndPoint.Address))
                return ValueTask.CompletedTask;

            var source = BoundEndPoint!;
            if (IsUnspecified(source.Address))
            {
                source = new IPEndPoint(remoteEndPoint.Address, source.Port);
            }

            InMemoryUdpSocket? destination;
            lock (network._lock)
            {
                destination = network._udpPorts.Find<InMemoryUdpSocket>(remoteEndPoint, static _ => true);
            }

            destination?.Enqueue(datagram.Span, source);
            return ValueTask.CompletedTask;
        }

        /// <summary>Queues a datagram, or drops it when the receive buffer is full, as on a network.</summary>
        private void Enqueue(ReadOnlySpan<byte> datagram, IPEndPoint source)
        {
            // An empty queue accepts a datagram, even when it is larger than the buffer
            var size = datagram.Length + DatagramOverhead;
            var limit = Math.Clamp(ReceiveBufferSize, 0, MaxReceiveBufferSize);
            var queued = Interlocked.Add(ref _queuedBytes, size);
            if (queued != size && queued > limit)
            {
                Interlocked.Add(ref _queuedBytes, -size);
                return;
            }

            if (!_datagrams.Writer.TryWrite((datagram.ToArray(), source)))
            {
                Interlocked.Add(ref _queuedBytes, -size);
            }
        }

        public override async ValueTask<(int Length, IPEndPoint RemoteEndPoint)> ReceiveFromAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            while (true)
            {
                (byte[] Data, IPEndPoint Source) datagram;
                try
                {
                    datagram = await _datagrams.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (ChannelClosedException)
                {
                    throw new SocketException((int)SocketError.OperationAborted);
                }

                Interlocked.Add(ref _queuedBytes, -(datagram.Data.Length + DatagramOverhead));

                if (_remoteEndPoint is not null && !_remoteEndPoint.Equals(datagram.Source))
                    continue;

                var length = Math.Min(datagram.Data.Length, buffer.Length);
                datagram.Data.AsSpan(0, length).CopyTo(buffer.Span);
                return (length, datagram.Source);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (!disposing)
                return;

            lock (network._lock)
            {
                if (_registered)
                {
                    network._udpPorts.Remove(this);
                    _registered = false;
                }
            }

            _datagrams.Writer.TryComplete();
        }
    }

    /// <summary>The stream of a connection of the host.</summary>
    private sealed class InMemoryTcpStream(WasiTcpSocket socket) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => socket.ReceiveAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => socket.SendAsync(buffer, cancellationToken);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                socket.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>Returns the stream of a connection accepted by a listener of the host.</summary>
    internal static Stream CreateStream(WasiTcpSocket socket) => new InMemoryTcpStream(socket);
}

/// <summary>A listener of the host on a <see cref="WasiInMemoryNetwork"/>, created by <see cref="WasiInMemoryNetwork.Listen"/>.</summary>
public sealed class WasiInMemoryTcpListener : IDisposable
{
    private readonly WasiTcpSocket _socket;

    internal WasiInMemoryTcpListener(WasiTcpSocket socket)
    {
        _socket = socket;
    }

    /// <summary>Gets the address of the listener, with its port.</summary>
    public IPEndPoint LocalEndPoint => _socket.LocalEndPoint!;

    /// <summary>Waits for a connection of a component.</summary>
    /// <param name="cancellationToken">The token to stop waiting.</param>
    /// <returns>The stream of the connection: dispose it to close the connection.</returns>
    /// <exception cref="SocketException">The listener is disposed.</exception>
    public async ValueTask<Stream> AcceptAsync(CancellationToken cancellationToken = default)
    {
        var socket = await _socket.AcceptAsync(cancellationToken).ConfigureAwait(false);
        return WasiInMemoryNetwork.CreateStream(socket);
    }

    /// <summary>Stops listening.</summary>
    public void Dispose() => _socket.Dispose();
}
