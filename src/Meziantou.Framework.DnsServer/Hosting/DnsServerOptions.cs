using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.DnsServer.Hosting;

/// <summary>Configures the DNS server listeners.</summary>
public sealed class DnsServerOptions
{
    /// <summary>The longest time a timer accepts.</summary>
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private int _maxUdpResponseSize = 1232;
    private int _maxConcurrentUdpQueries = 10_000;
    private TimeSpan _tcpIdleTimeout = TimeSpan.FromSeconds(30);
    private TimeSpan _quicIdleTimeout = TimeSpan.FromSeconds(30);
    private int _maxConcurrentQuicConnections = 10_000;
    private int _maxPendingQuicConnections = 10_000;
    private int _maxConcurrentQueriesPerConnection = 16;

    internal List<UdpListenerOptions> UdpListeners { get; } = [];
    internal List<TcpListenerOptions> TcpListeners { get; } = [];
    internal List<TlsListenerOptions> TlsListeners { get; } = [];
    internal List<QuicListenerOptions> QuicListeners { get; } = [];

    /// <summary>
    /// Gets or sets the largest UDP response the server will send, in bytes. A client's advertised EDNS
    /// payload size is clamped to this value; larger answers are truncated so the client retries over TCP.
    /// Defaults to 1232 bytes, the size recommended by DNS Flag Day 2020, which also limits how much a
    /// spoofed query can amplify.
    /// </summary>
    public int MaxUdpResponseSize
    {
        get => _maxUdpResponseSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 512);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, ushort.MaxValue);
            _maxUdpResponseSize = value;
        }
    }

    /// <summary>
    /// Gets or sets how many UDP queries the server may have in progress at once, for all its UDP listeners. The queries
    /// received above this limit are dropped, and the clients send them again. Defaults to 10,000.
    /// </summary>
    public int MaxConcurrentUdpQueries
    {
        get => _maxConcurrentUdpQueries;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxConcurrentUdpQueries = value;
        }
    }

    /// <summary>
    /// Gets or sets how long a TCP or DNS over TLS connection may sit without a query in progress and without sending a
    /// complete query before the server closes it (RFC 7766 6.2.3), and how long the server waits for a client that does
    /// not read its responses. Defaults to 30 seconds. Use <see cref="Timeout.InfiniteTimeSpan"/> to disable, at the cost
    /// of letting idle connections accumulate.
    /// </summary>
    public TimeSpan TcpIdleTimeout
    {
        get => _tcpIdleTimeout;
        set
        {
            ThrowIfInvalidTimeout(value);
            _tcpIdleTimeout = value;
        }
    }

    /// <summary>
    /// Gets or sets how long a DNS over QUIC connection may stay idle before it is closed, how long a client has to send
    /// a complete query once it opened a stream, and how long the server waits for a client that does not read its
    /// responses. Defaults to 30 seconds. Use <see cref="Timeout.InfiniteTimeSpan"/> to disable, at the cost of letting
    /// idle connections and incomplete queries accumulate.
    /// </summary>
    public TimeSpan QuicIdleTimeout
    {
        get => _quicIdleTimeout;
        set
        {
            ThrowIfInvalidTimeout(value);
            _quicIdleTimeout = value;
        }
    }

    /// <summary>
    /// Gets or sets how many DNS over QUIC connections may be open at once, for all the QUIC listeners. The connections
    /// above this limit are closed as soon as they are established. Defaults to 10,000. The limits of Kestrel do not apply
    /// to the QUIC listeners.
    /// </summary>
    public int MaxConcurrentQuicConnections
    {
        get => _maxConcurrentQuicConnections;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxConcurrentQuicConnections = value;
        }
    }

    /// <summary>
    /// Gets or sets how many DNS over QUIC connections each QUIC listener can have in progress: their handshake is not
    /// complete, or the server did not accept them yet. The listener refuses the new connections above this limit. Defaults
    /// to 10,000.
    /// </summary>
    public int MaxPendingQuicConnections
    {
        get => _maxPendingQuicConnections;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxPendingQuicConnections = value;
        }
    }

    /// <summary>
    /// Gets or sets how many queries a single TCP, TLS or QUIC connection may have in flight at once. Defaults to 16.
    /// </summary>
    public int MaxConcurrentQueriesPerConnection
    {
        get => _maxConcurrentQueriesPerConnection;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxConcurrentQueriesPerConnection = value;
        }
    }

    /// <summary>Adds a UDP listener on the specified port.</summary>
    public DnsServerOptions AddUdpListener(int port = 53, IPAddress? bindAddress = null)
    {
        UdpListeners.Add(new UdpListenerOptions
        {
            Port = port,
            BindAddress = bindAddress ?? IPAddress.Any,
        });

        return this;
    }

    /// <summary>Adds a TCP listener on the specified port.</summary>
    public DnsServerOptions AddTcpListener(int port = 53, IPAddress? bindAddress = null)
    {
        TcpListeners.Add(new TcpListenerOptions
        {
            Port = port,
            BindAddress = bindAddress ?? IPAddress.Any,
        });

        return this;
    }

    /// <summary>Adds a DNS over TLS listener on the specified port.</summary>
    public DnsServerOptions AddTlsListener(int port, X509Certificate2 certificate, IPAddress? bindAddress = null)
    {
        return AddTlsListener(port, certificate, additionalCertificates: [], bindAddress);
    }

    /// <summary>
    /// Adds a DNS over TLS listener on the specified port, which sends the intermediate certificates of
    /// <paramref name="additionalCertificates"/> with its certificate.
    /// </summary>
    /// <param name="port">The port to listen on.</param>
    /// <param name="certificate">The certificate of the server, with its private key.</param>
    /// <param name="additionalCertificates">
    /// The certificates to build the chain with. The certificates that are not in the chain, such as
    /// <paramref name="certificate"/> itself, are ignored, so it can be the whole content of a PFX file.
    /// </param>
    /// <param name="bindAddress">The address to bind to. Defaults to <see cref="IPAddress.Any"/>.</param>
    /// <remarks>
    /// On Windows, the system only sends the intermediate certificates that are in the certificate stores of the machine. .NET
    /// adds the missing ones to them, which needs administrator privileges.
    /// </remarks>
    public DnsServerOptions AddTlsListener(int port, X509Certificate2 certificate, X509Certificate2Collection additionalCertificates, IPAddress? bindAddress = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(additionalCertificates);

        TlsListeners.Add(new TlsListenerOptions
        {
            Port = port,
            BindAddress = bindAddress ?? IPAddress.Any,
            Certificate = certificate,
            AdditionalCertificates = additionalCertificates,
        });

        return this;
    }

    /// <summary>Adds a DNS over QUIC listener on the specified port.</summary>
    public DnsServerOptions AddQuicListener(int port, X509Certificate2 certificate, IPAddress? bindAddress = null)
    {
        return AddQuicListener(port, certificate, additionalCertificates: [], bindAddress);
    }

    /// <summary>
    /// Adds a DNS over QUIC listener on the specified port, which sends the intermediate certificates of
    /// <paramref name="additionalCertificates"/> with its certificate.
    /// </summary>
    /// <param name="port">The port to listen on.</param>
    /// <param name="certificate">The certificate of the server, with its private key.</param>
    /// <param name="additionalCertificates">
    /// The certificates to build the chain with. The certificates that are not in the chain, such as
    /// <paramref name="certificate"/> itself, are ignored, so it can be the whole content of a PFX file.
    /// </param>
    /// <param name="bindAddress">The address to bind to. Defaults to <see cref="IPAddress.Any"/>.</param>
    /// <remarks>
    /// On Windows, the system only sends the intermediate certificates that are in the certificate stores of the machine. .NET
    /// adds the missing ones to them, which needs administrator privileges.
    /// </remarks>
    public DnsServerOptions AddQuicListener(int port, X509Certificate2 certificate, X509Certificate2Collection additionalCertificates, IPAddress? bindAddress = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(additionalCertificates);

        QuicListeners.Add(new QuicListenerOptions
        {
            Port = port,
            BindAddress = bindAddress ?? IPAddress.Any,
            Certificate = certificate,
            AdditionalCertificates = additionalCertificates,
        });

        return this;
    }

    private static void ThrowIfInvalidTimeout(TimeSpan value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (value == Timeout.InfiniteTimeSpan)
            return;

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero, paramName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxTimeout, paramName);
    }
}
