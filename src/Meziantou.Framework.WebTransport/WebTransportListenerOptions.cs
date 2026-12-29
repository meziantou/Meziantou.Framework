using System.Net;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.MsQuic;

namespace Meziantou.Framework.WebTransport;

/// <summary>The options of a <see cref="WebTransportListener"/>.</summary>
public sealed class WebTransportListenerOptions
{
    /// <summary>Gets or sets the address to listen on. Port 0 picks a free port.</summary>
    public IPEndPoint ListenEndPoint { get; set; } = new(IPAddress.IPv6Any, 0);

    /// <summary>Gets or sets the certificate of the server, with its private key. On Linux and macOS, the private key must be exportable.</summary>
    public X509Certificate2? ServerCertificate { get; set; }

    /// <summary>Gets or sets the congestion control algorithm of the connections.</summary>
    public MsQuicCongestionControlAlgorithm CongestionControlAlgorithm { get; set; }

    /// <summary>Gets or sets the time without activity after which a connection is closed. <see cref="TimeSpan.Zero"/> keeps the default of MsQuic.</summary>
    public TimeSpan IdleTimeout { get; set; }

    /// <summary>
    /// Gets or sets the number of received datagrams kept per session until <see cref="WebTransportSession.ReceiveDatagramAsync"/>
    /// reads them; the oldest are dropped. The queue holds at most 1500 bytes per datagram of this capacity, so fewer datagrams
    /// are kept when they are larger than that. The default is 1024.
    /// </summary>
    public int ReceivedDatagramQueueCapacity { get; set; } = 1024;

    /// <summary>Gets or sets the number of streams a client can open at the same time, of each type, from 0 to 65535. The default is 100.</summary>
    public int MaxIncomingStreams { get; set; } = 100;

    /// <summary>
    /// Gets or sets the number of bytes a stream keeps when the application does not read it, from 4 KiB to 1 GiB. Beyond it,
    /// the client waits. The default is 256 KiB. <see cref="MaxConnectionReceiveBufferSize"/> limits all the streams together.
    /// </summary>
    public int MaxStreamReceiveBufferSize { get; set; } = 256 * 1024;

    /// <summary>
    /// Gets or sets the number of bytes that all the streams of the connection keep when the application does not read them, from 4 KiB to
    /// 1 GiB. Beyond it, a stream only gets data when the application read all the data it has, by blocks of 4 KiB, so that a stream
    /// that is read never waits for the other ones. The default is 16 MiB. A value lower than <see cref="MaxStreamReceiveBufferSize"/>
    /// has the effect of that one.
    /// </summary>
    public int MaxConnectionReceiveBufferSize { get; set; } = 16 * 1024 * 1024;

    /// <summary>
    /// Gets or sets the number of session requests kept until <see cref="WebTransportListener.AcceptAsync"/> returns them. When
    /// the queue is full, the listener rejects the next requests with a 503 response. The default is 128.
    /// </summary>
    public int MaxPendingSessionRequests { get; set; } = 128;

    /// <summary>
    /// Gets or sets the number of connections the listener keeps open at the same time, or <see langword="null"/> for no
    /// limit. Only the connections whose handshake completed count. When the limit is reached, the listener closes the next
    /// connections with <c>H3_EXCESSIVE_LOAD</c>. The default is <see langword="null"/>.
    /// </summary>
    public int? MaxConnections { get; set; }

    /// <summary>
    /// Gets or sets the time a client has, once it opens a stream, to send the header of the stream and, for a request, its
    /// HEADERS frame. The listener then resets the stream with <c>H3_REQUEST_REJECTED</c>.
    /// <see cref="Timeout.InfiniteTimeSpan"/> disables the limit. The default is 10 seconds; the maximum is
    /// <see cref="uint.MaxValue"/> - 1 milliseconds.
    /// </summary>
    public TimeSpan RequestHeadersTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or sets the time after which the listener closes a connection that has no session and no request waiting for an
    /// answer, even when the client keeps the connection active. It starts when the connection is accepted, and again when the
    /// last session or request of the connection ends. The connection is closed with <c>H3_NO_ERROR</c>.
    /// <see cref="Timeout.InfiniteTimeSpan"/> disables the limit. The default is 30 seconds; the maximum is
    /// <see cref="uint.MaxValue"/> - 1 milliseconds.
    /// </summary>
    public TimeSpan UnusedConnectionTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
