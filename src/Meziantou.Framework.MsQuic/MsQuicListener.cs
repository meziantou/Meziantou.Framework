using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Threading.Channels;
using Meziantou.Framework.MsQuic.Interop;

namespace Meziantou.Framework.MsQuic;

/// <summary>Listens for QUIC connections.</summary>
public sealed class MsQuicListener : IAsyncDisposable
{
    private readonly MsQuicApi _api;
    private readonly MsQuicSafeHandle _handle;
    private readonly MsQuicListenerOptions _options;
    private readonly Channel<MsQuicConnection> _acceptedConnections = Channel.CreateUnbounded<MsQuicConnection>();
    private readonly TaskCompletionSource _stopComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly Lock _configurationsLock = new();

    // The configuration of each options instance the callback returned, as long as the instance is alive: a callback that
    // returns a new instance for each connection does not keep a configuration per connection until the listener is
    // disposed. MsQuic keeps its own reference on the configuration of each connection, so the handle can be closed (by
    // its finalizer, once the instance is collected) while connections use it.
    private readonly ConditionalWeakTable<MsQuicServerConnectionOptions, Lazy<MsQuicSafeHandle>> _configurations = new();

    // The connections whose handshake completed and that wait for AcceptConnectionAsync
    private int _queuedConnections;
    private int _disposed;

    internal MsQuicListener(MsQuicApi api, MsQuicListenerOptions options)
    {
        _api = api;
        _options = options;
        var context = GCHandle.Alloc(this);
        nint handle;
        unsafe
        {
            var status = api.Table->ListenerOpen(api.Registration, &NativeCallback, (void*)GCHandle.ToIntPtr(context), &handle);
            if (MsQuicStatus.IsFailure(status))
            {
                context.Free();
                MsQuicApi.ThrowIfFailure(status, "ListenerOpen");
            }

            _handle = new MsQuicSafeHandle(handle, api.Table->ListenerClose, context);
        }

        try
        {
            using var alpn = new MsQuicConfiguration.ApplicationProtocolBuffers(options.ApplicationProtocols);
            Span<byte> address = stackalloc byte[MsQuicAddress.Size];
            MsQuicAddress.Write(options.ListenEndPoint, address, dualMode: true);
            unsafe
            {
                fixed (byte* addressPointer = address)
                {
                    MsQuicApi.ThrowIfFailure(api.Table->ListenerStart(handle, alpn.Buffers, (uint)alpn.Count, addressPointer), "ListenerStart");
                    var length = (uint)MsQuicAddress.Size;
                    MsQuicApi.ThrowIfFailure(api.Table->GetParam(handle, QuicParameters.ListenerLocalAddress, &length, addressPointer), "GetParam(LISTENER_LOCAL_ADDRESS)");
                }
            }

            LocalEndPoint = MsQuicAddress.Read(address) ?? options.ListenEndPoint;
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    /// <summary>Gets a value indicating whether MsQuic is available, see <see cref="MsQuicLibrary"/>.</summary>
    public static bool IsSupported => MsQuicLibrary.IsSupported;

    /// <summary>Gets the address the listener listens on, with the port it picked when the options set port 0.</summary>
    public IPEndPoint LocalEndPoint { get; }

    /// <summary>Starts listening.</summary>
    /// <exception cref="PlatformNotSupportedException">MsQuic is not available.</exception>
    /// <exception cref="MsQuicException">The listener could not start, for instance because the address is in use.</exception>
    public static ValueTask<MsQuicListener> ListenAsync(MsQuicListenerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        MsQuicListenerOptions.Validate(options);
        cancellationToken.ThrowIfCancellationRequested();
        var api = MsQuicApi.Get();
#pragma warning disable CA2000 // Dispose objects before losing scope: the caller owns the listener
        return ValueTask.FromResult(new MsQuicListener(api, options));
#pragma warning restore CA2000
    }

    /// <summary>Waits for the next connection whose handshake completed.</summary>
    /// <exception cref="ObjectDisposedException">The listener is disposed.</exception>
    public async ValueTask<MsQuicConnection> AcceptConnectionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        try
        {
            var connection = await _acceptedConnections.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Decrement(ref _queuedConnections);
            return connection;
        }
        catch (ChannelClosedException ex)
        {
            throw new ObjectDisposedException(GetType().FullName, ex);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        try
        {
            await _disposeCancellation.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException)
        {
            // A callback the application registered on the token of ConnectionOptionsCallback failed: the listener must still
            // stop, as a second call does nothing
        }

        unsafe
        {
            _api.Table->ListenerStop(_handle.DangerousGetHandle());
        }

        await _stopComplete.Task.ConfigureAwait(false);
        _handle.Dispose();

        _acceptedConnections.Writer.TryComplete();

        // At the same time: each one can wait for a client that does not answer
        var disposals = new List<Task>();
        while (_acceptedConnections.Reader.TryRead(out var connection))
        {
            disposals.Add(connection.DisposeAsync().AsTask());
        }

        await Task.WhenAll(disposals).ConfigureAwait(false);

        lock (_configurationsLock)
        {
            // MsQuic keeps a reference on the configuration of each connection. GetConfiguration disposes the ones that are
            // still being created.
            foreach (var (_, configuration) in _configurations)
            {
                if (configuration.IsValueCreated)
                {
                    configuration.Value.Dispose();
                }
            }

            _configurations.Clear();
        }

        _disposeCancellation.Dispose();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NativeCallback(nint handle, void* context, QuicListenerEvent* listenerEvent)
    {
        unsafe
        {
            if (GCHandle.FromIntPtr((nint)context).Target is not MsQuicListener listener)
                return MsQuicStatus.Success;

            try
            {
                switch (listenerEvent->Type)
                {
                    case QuicListenerEvent.NewConnection:
                        return listener.OnNewConnection(listenerEvent->NewConnectionConnection, listenerEvent->NewConnectionInfo);

                    case QuicListenerEvent.StopComplete:
                        listener._stopComplete.TrySetResult();
                        break;
                }
            }
            catch
            {
                return MsQuicStatus.InternalError;
            }

            return MsQuicStatus.Success;
        }
    }

    private int OnNewConnection(nint handle, QuicNewConnectionInfo* info)
    {
        unsafe
        {
            // The connections still in the handshake do not count: a client that never completes its handshake would
            // keep the other clients out. HandshakeAsync bounds the time they take, and MsQuic makes the clients prove their
            // address (Retry) once the handshakes use too much memory.
            if (_disposed != 0 || Volatile.Read(ref _queuedConnections) >= _options.ListenBacklog)
                return MsQuicStatus.ConnectionRefused;

            var serverName = MsQuicApi.GetAsciiString(info->ServerName, info->ServerNameLength);
    #pragma warning disable CA2000 // Dispose objects before losing scope: HandshakeAsync disposes it or hands it to AcceptConnectionAsync
            var connection = MsQuicConnection.CreateInbound(_api, handle, info);
    #pragma warning restore CA2000

            // MsQuic waits for ConnectionSetConfiguration to continue the handshake: it is called once the options are known
            _ = HandshakeAsync(connection, serverName);
            return MsQuicStatus.Success;
        }
    }

    private async Task HandshakeAsync(MsQuicConnection connection, string serverName)
    {
        // Leaves the thread of MsQuic, which indicates the events of the other connections: the options can be available
        // immediately, and creating their configuration takes several milliseconds
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            // The work started for a connection stops when the connection closes (the client left), when the listener is
            // disposed and when the handshake takes too long. The handshake timeout of MsQuic is not enough: it is an idle
            // timeout, which a client that keeps sending packets extends. So the callback, then the end of the handshake
            // once the options are known, have an absolute time limit. The connection does not wait for a callback that
            // ignores the token, nor for one that blocks before it returns its task: it has its own work item.
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_disposeCancellation.Token, connection.ClosedToken);
            cancellation.CancelAfter(_options.ConnectionOptionsCallbackTimeout);
            var cancellationToken = cancellation.Token;
#pragma warning disable CA5398 // Avoid hardcoded SslProtocols values: QUIC always uses TLS 1.3 (RFC 9001)
            var clientHello = new SslClientHelloInfo(serverName, SslProtocols.Tls13);
#pragma warning restore CA5398
            var options = await Task.Run(() => _options.ConnectionOptionsCallback!(clientHello, cancellationToken).AsTask(), cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (options is null)
                throw new InvalidOperationException($"{nameof(MsQuicListenerOptions.ConnectionOptionsCallback)} returned null.");

            MsQuicServerConnectionOptions.Validate(options);
            cancellation.CancelAfter(GetHandshakeTimeout(options));
#pragma warning disable CA2000 // Dispose objects before losing scope: the listener owns the configurations it caches
            var configuration = GetConfiguration(options);
#pragma warning restore CA2000
            await connection.StartServerAsync(options, configuration, cancellationToken).ConfigureAwait(false);

            // The queue may have filled during the handshake
            if (Interlocked.Increment(ref _queuedConnections) > _options.ListenBacklog || !_acceptedConnections.Writer.TryWrite(connection))
            {
                Interlocked.Decrement(ref _queuedConnections);
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static TimeSpan GetHandshakeTimeout(MsQuicConnectionOptions options)
    {
        if (options.HandshakeTimeout == TimeSpan.Zero)
            return MsQuicConnectionOptions.DefaultHandshakeTimeout;

        // The limit of CancellationTokenSource.CancelAfter
        var maximum = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
        return options.HandshakeTimeout < maximum ? options.HandshakeTimeout : maximum;
    }

    // Loading the certificate takes several milliseconds, so the configuration is created outside of the lock: only the
    // connections with the same options wait for it
    private MsQuicSafeHandle GetConfiguration(MsQuicServerConnectionOptions options)
    {
        Lazy<MsQuicSafeHandle>? lazyConfiguration;
        lock (_configurationsLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (!_configurations.TryGetValue(options, out lazyConfiguration))
            {
                lazyConfiguration = new Lazy<MsQuicSafeHandle>(() => MsQuicConfiguration.CreateServer(_api, options, _options.ApplicationProtocols));
                _configurations.Add(options, lazyConfiguration);
            }
        }

        MsQuicSafeHandle configuration;
        try
        {
            configuration = lazyConfiguration.Value;
        }
        catch
        {
            // Lazy keeps the exception: the next connection tries again
            lock (_configurationsLock)
            {
                if (_configurations.TryGetValue(options, out var current) && ReferenceEquals(current, lazyConfiguration))
                {
                    _configurations.Remove(options);
                }
            }

            throw;
        }

        lock (_configurationsLock)
        {
            if (_disposed != 0)
            {
                // The listener was disposed during the creation, maybe before the configuration was there to dispose
                configuration.Dispose();
                throw new ObjectDisposedException(GetType().FullName);
            }
        }

        return configuration;
    }

    internal int CachedConfigurationCount
    {
        get
        {
            lock (_configurationsLock)
            {
                return _configurations.Count();
            }
        }
    }

    internal int QueuedConnectionCount => Volatile.Read(ref _queuedConnections);
}
