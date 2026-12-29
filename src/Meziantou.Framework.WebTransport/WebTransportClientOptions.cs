using System.Net.Security;
using Meziantou.Framework.MsQuic;

namespace Meziantou.Framework.WebTransport;

/// <summary>The options of <see cref="WebTransportSession.ConnectAsync"/>.</summary>
public sealed class WebTransportClientOptions
{
    /// <summary>
    /// Gets the headers added to the CONNECT request, such as <c>origin</c>. The names are tokens, sent in lowercase; the
    /// values have no NUL, CR or LF, and no whitespace around them. Pseudo-headers and connection-specific headers are not
    /// allowed.
    /// </summary>
    public IList<KeyValuePair<string, string>> Headers { get; } = [];

    /// <summary>Gets the application protocols the client offers, sent in the <c>wt-available-protocols</c> header. The server picks one in <see cref="WebTransportSession.Protocol"/>.</summary>
    public IList<string> Protocols { get; } = [];

    /// <summary>
    /// Gets the SHA-256 hashes of the certificates the client accepts. When the list is not empty, the certificate of the
    /// server is accepted when its hash is in the list, instead of being validated against the trusted roots, as the
    /// <c>serverCertificateHashes</c> option of the browsers does. The certificate must be valid now, for at most 14 days,
    /// and its key must not be an RSA key: use ECDSA with the P-256 curve.
    /// </summary>
    public IList<byte[]> ServerCertificateHashes { get; } = [];

    /// <summary>Gets or sets the callback that validates the certificate of the server, when <see cref="ServerCertificateHashes"/> is empty.</summary>
    public RemoteCertificateValidationCallback? RemoteCertificateValidationCallback { get; set; }

    /// <summary>Gets or sets the congestion control algorithm of the connection.</summary>
    public MsQuicCongestionControlAlgorithm CongestionControlAlgorithm { get; set; }

    /// <summary>
    /// Gets or sets the time <see cref="WebTransportSession.ConnectAsync"/> can take, from the resolution of the host name to
    /// the response of the server. Past this time, it throws a <see cref="WebTransportException"/> whose
    /// <see cref="WebTransportException.Error"/> is <see cref="WebTransportError.ConnectionFailed"/>.
    /// <see cref="Timeout.InfiniteTimeSpan"/> disables the limit. The default is 30 seconds; the maximum is
    /// <see cref="uint.MaxValue"/> - 1 milliseconds.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets or sets the time without activity after which the connection is closed. <see cref="TimeSpan.Zero"/> keeps the default of MsQuic.</summary>
    public TimeSpan IdleTimeout { get; set; }

    /// <summary>
    /// Gets or sets the number of received datagrams kept until <see cref="WebTransportSession.ReceiveDatagramAsync"/> reads them;
    /// the oldest are dropped. The queue holds at most 1500 bytes per datagram of this capacity, so fewer datagrams are kept
    /// when they are larger than that. The default is 1024.
    /// </summary>
    public int ReceivedDatagramQueueCapacity { get; set; } = 1024;

    /// <summary>Gets or sets the number of streams the server can open at the same time, of each type, from 0 to 65535. The default is 100.</summary>
    public int MaxIncomingStreams { get; set; } = 100;

    /// <summary>
    /// Gets or sets the number of bytes a stream keeps when the application does not read it, from 4 KiB to 1 GiB. Beyond it,
    /// the server waits. The default is 256 KiB. <see cref="MaxConnectionReceiveBufferSize"/> limits all the streams together.
    /// </summary>
    public int MaxStreamReceiveBufferSize { get; set; } = 256 * 1024;

    /// <summary>
    /// Gets or sets the number of bytes that all the streams of the connection keep when the application does not read them, from 4 KiB to
    /// 1 GiB. Beyond it, a stream only gets data when the application read all the data it has, by blocks of 4 KiB, so that a stream
    /// that is read never waits for the other ones. The default is 16 MiB. A value lower than <see cref="MaxStreamReceiveBufferSize"/>
    /// has the effect of that one.
    /// </summary>
    public int MaxConnectionReceiveBufferSize { get; set; } = 16 * 1024 * 1024;
}
