using System.Net;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Tds.Handler;

namespace Meziantou.Framework.Tds;

/// <summary>Configuration options for the TDS server.</summary>
public sealed class TdsServerOptions
{
    /// <summary>The smallest packet size a TDS client is required to support.</summary>
    public const int MinimumPacketSize = 512;

    /// <summary>The largest packet size a TDS packet header can describe, since it stores the length in 16 bits.</summary>
    public const int MaximumPacketSize = ushort.MaxValue;

    /// <summary>The default value of <see cref="MaxMessageSize"/>.</summary>
    public const int DefaultMaxMessageSize = 16 * 1024 * 1024;

    /// <summary>The default value of <see cref="MaxMarsSessions"/>.</summary>
    public const int DefaultMaxMarsSessions = 100;

    /// <summary>The default value of <see cref="ProgramName"/>, the name SQL Server reports.</summary>
    public const string DefaultProgramName = "Microsoft SQL Server";

    // B_VARCHAR stores the length of the program name in one byte (MS-TDS 2.2.7.14)
    private const int MaxProgramNameLength = byte.MaxValue;

    private readonly Lock _tlsCertificateLock = new();
    // The largest idle time Linux accepts
    private const int MaxTcpKeepAliveSeconds = 32767;

    private int _packetSize = 4096;
    private TimeSpan? _tcpKeepAliveTime = TimeSpan.FromSeconds(30);
    private int _maxMessageSize = DefaultMaxMessageSize;
    private TimeSpan _loginTimeout = DefaultLoginTimeout;
    private int? _maxConcurrentConnections;
    private int _maxMarsSessions = DefaultMaxMarsSessions;
    private string _programName = DefaultProgramName;
    private Version _serverVersion = DefaultServerVersion;
    private X509Certificate2? _tlsCertificate;
    private bool _tlsCertificateLoaded;
    private int _tlsCertificateReferenceCount;

    internal List<TdsTcpListenerOptions> TcpListeners { get; } = [];

    /// <summary>Gets or sets the clock that measures <see cref="LoginTimeout"/>.</summary>
    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>Gets the default value of <see cref="ServerVersion"/>, the version of SQL Server 2022 (16.0.1000.6).</summary>
    public static Version DefaultServerVersion { get; } = new(16, 0, 1000, 6);

    /// <summary>Gets the default value of <see cref="LoginTimeout"/>, 30 seconds.</summary>
    public static TimeSpan DefaultLoginTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets or sets the program name the server sends to the clients when they log in.</summary>
    /// <remarks>
    /// Must contain between 1 and 255 characters. As SQL Server does, the server follows the name with two NUL characters,
    /// or as many as fit in 255 characters.
    /// </remarks>
    /// <exception cref="ArgumentException">The value is empty.</exception>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The value is longer than 255 characters.</exception>
    public string ProgramName
    {
        get => _programName;
        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Length, MaxProgramNameLength, nameof(value));

            _programName = value;
        }
    }

    /// <summary>Gets or sets the version the server reports to the clients.</summary>
    /// <remarks>
    /// <para>
    /// Clients and tools read this version to know which features the server supports, and some of them reject
    /// servers that report an old version. The default value is the version of SQL Server 2022.
    /// </para>
    /// <para>
    /// The login response only contains the major, minor and build numbers, so <c>SqlConnection.ServerVersion</c>
    /// reports <c>16.00.1000</c> for the default value. The SQL Server Browser responder reports the full version.
    /// The major and minor numbers must be at most 255, and the build number at most 65535.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A part of the version is too large to be sent to the clients.</exception>
    public Version ServerVersion
    {
        get => _serverVersion;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Major, byte.MaxValue, nameof(value));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Minor, byte.MaxValue, nameof(value));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Build, ushort.MaxValue, nameof(value));

            _serverVersion = value;
        }
    }

    /// <summary>Gets or sets the largest packet size used when writing TDS packets.</summary>
    /// <remarks>
    /// The login response announces the size of the packets to the client: the smaller of this value and the size the
    /// client asks for, up to the limits of the protocol, 32767 bytes, and of TLS, 16383 bytes, or 16368 bytes with MARS.
    /// The packets of the login are limited to 4096 bytes.
    /// Must be between <see cref="MinimumPacketSize"/> and <see cref="MaximumPacketSize"/>. The TDS packet
    /// header stores the packet length in 16 bits, so a larger value cannot be represented on the wire.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the supported range.</exception>
    public int PacketSize
    {
        get => _packetSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinimumPacketSize);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaximumPacketSize);

            _packetSize = value;
        }
    }

    /// <summary>Gets or sets the maximum size, in bytes, of a single inbound TDS message.</summary>
    /// <remarks>
    /// A TDS message is made of as many packets as the client decides to send, and the server has to buffer the
    /// whole message before it can be parsed. This limit bounds that buffer. It applies from the very first
    /// packet of a connection, so it also bounds what an unauthenticated client can make the server allocate.
    /// Raise it when clients legitimately send large parameters or SQL batches. Must be at least
    /// <see cref="MaximumPacketSize"/> so that a single full packet always fits.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is smaller than <see cref="MaximumPacketSize"/>.</exception>
    public int MaxMessageSize
    {
        get => _maxMessageSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MaximumPacketSize);

            _maxMessageSize = value;
        }
    }

    /// <summary>
    /// Gets or sets how long a client has to log in, from the moment the server accepts its connection until the login
    /// response is sent, or <see cref="Timeout.InfiniteTimeSpan"/> for no limit. The default value is 30 seconds.
    /// </summary>
    /// <remarks>
    /// The time covers the PRELOGIN exchange, the TLS handshake, the LOGIN7 message, the authentication handler and the
    /// SSPI exchange. When it elapses, the token of the authentication handler is canceled and the connection is closed,
    /// so a client that connects and sends nothing cannot keep a connection open.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero, negative, or longer than about 24 days.</exception>
    public TimeSpan LoginTimeout
    {
        get => _loginTimeout;
        set
        {
            if (value != Timeout.InfiniteTimeSpan)
            {
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero, nameof(value));
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TimeSpan.FromMilliseconds(int.MaxValue - 1), nameof(value));
            }

            _loginTimeout = value;
        }
    }

    /// <summary>
    /// Gets or sets the number of connections the standalone <see cref="TdsServer"/> serves at once, or <see langword="null"/>
    /// for no limit, the default value.
    /// </summary>
    /// <remarks>
    /// The server closes at once the connections it accepts beyond the limit. In an ASP.NET Core application, Kestrel
    /// accepts the connections: use <c>KestrelServerLimits.MaxConcurrentConnections</c> instead.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int? MaxConcurrentConnections
    {
        get => _maxConcurrentConnections;
        set
        {
            if (value is { } count)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(count, 1, nameof(value));
            }

            _maxConcurrentConnections = value;
        }
    }

    /// <summary>Gets or sets the number of MARS sessions a connection can have open at once. The default value is 100.</summary>
    /// <remarks>
    /// Each MARS session buffers its own requests, so the limit bounds the memory one connection can make the server
    /// allocate. The server closes the connection of a client that opens more sessions.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaxMarsSessions
    {
        get => _maxMarsSessions;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);

            _maxMarsSessions = value;
        }
    }

    /// <summary>Gets or sets a value indicating whether encryption is required by the server.</summary>
    /// <remarks>
    /// When this is <see langword="false"/> and no TLS certificate is configured, the server answers PRELOGIN
    /// with NOT_SUPPORTED, and clients that allow it (for example <c>Encrypt=Optional</c>) log in over an
    /// unencrypted connection. The LOGIN7 password is then protected only by the TDS nibble-swap and XOR
    /// obfuscation, which is trivially reversible by anyone on the network path. Configure
    /// <see cref="TlsPfxPath"/> or the PEM options for any deployment that is not loopback-only.
    /// </remarks>
    public bool RequireEncryption { get; set; }

    /// <summary>Gets or sets the handler of the bulk loads sent by <c>SqlBulkCopy</c>.</summary>
    /// <remarks>
    /// When this is <see langword="null"/>, the requests that <c>SqlBulkCopy</c> sends to read the destination table go
    /// to the query handler, and its rows are rejected with the error 50001.
    /// </remarks>
    public TdsBulkLoadHandler? BulkLoadHandler { get; set; }

    /// <summary>Gets or sets the path to a PFX certificate file used for TLS.</summary>
    public string? TlsPfxPath { get; set; }

    /// <summary>Gets or sets the password used to open the PFX certificate file.</summary>
    public string? TlsPfxPassword { get; set; }

    /// <summary>Gets or sets the path to a PEM certificate file used for TLS.</summary>
    public string? TlsPemCertificatePath { get; set; }

    /// <summary>Gets or sets the path to a PEM private key file used for TLS.</summary>
    public string? TlsPemPrivateKeyPath { get; set; }

    /// <summary>Gets or sets the callback invoked when a client begins, commits or rolls back a transaction, or creates a savepoint.</summary>
    /// <remarks>
    /// The server accepts transaction requests without a handler, so <c>SqlConnection.BeginTransaction</c> works
    /// even when nothing tracks transactions. Set it to observe the transactions, or to reject a request by
    /// returning an error. When a connection closes with an active transaction, the handler is called with a
    /// rollback request whose <see cref="Handler.TdsTransactionContext.IsConnectionClosing"/> is <see langword="true"/>.
    /// </remarks>
    public Handler.TdsTransactionDelegate? TransactionHandler { get; set; }

    /// <summary>Gets or sets the callback invoked when an authenticated connection closes.</summary>
    /// <remarks>
    /// <para>
    /// The callback is invoked once per connection whose authentication handler returned a success, whether the client
    /// closes the connection, vanishes, or the server stops. It runs after the other handlers of the connection
    /// completed and its active transaction was rolled back, so it can release what they use. A handler that ignores its
    /// cancellation token delays it.
    /// </para>
    /// <para>The exceptions of the callback are logged. Its cancellation token is never canceled.</para>
    /// </remarks>
    public TdsConnectionClosedDelegate? ConnectionClosedHandler { get; set; }

    /// <summary>
    /// Gets or sets how long a connection stays idle before the server checks, with TCP keep-alive, that the client is
    /// still there, or <see langword="null"/> to leave the sockets unchanged. The default value is 30 seconds.
    /// </summary>
    /// <remarks>
    /// The server closes the connection when the client does not answer any of the probes, sent every second. Without
    /// keep-alive, the connection of a client that vanishes while idle, such as a machine that loses power, can stay open
    /// forever. Must be a whole number of seconds between 1 and 32767.
    /// </remarks>
    /// <exception cref="ArgumentException">The value is not a whole number of seconds.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the supported range.</exception>
    public TimeSpan? TcpKeepAliveTime
    {
        get => _tcpKeepAliveTime;
        set
        {
            if (value is { } time)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(time, TimeSpan.FromSeconds(1), nameof(value));
                ArgumentOutOfRangeException.ThrowIfGreaterThan(time, TimeSpan.FromSeconds(MaxTcpKeepAliveSeconds), nameof(value));
                if (time.Ticks % TimeSpan.TicksPerSecond != 0)
                {
                    throw new ArgumentException("The value must be a whole number of seconds.", nameof(value));
                }
            }

            _tcpKeepAliveTime = value;
        }
    }

    /// <summary>Gets or sets the SQL Server Browser responder options, or <see langword="null"/> to disable the responder.</summary>
    /// <remarks>
    /// The responder answers the SQL Server Resolution Protocol on UDP, so clients can connect with an instance name
    /// (<c>host\INSTANCE</c>) instead of <c>host,port</c>. It advertises the port of the first TCP listener.
    /// </remarks>
    public TdsSqlServerBrowserOptions? SqlServerBrowser { get; set; }

    /// <summary>Enables the SQL Server Browser responder, so clients can connect with an instance name (<c>host\INSTANCE</c>).</summary>
    /// <param name="instanceName">The instance name to advertise.</param>
    /// <param name="port">UDP port to listen on. Clients only query <see cref="TdsSqlServerBrowserOptions.DefaultPort"/>.</param>
    /// <param name="bindAddress">Address to bind to. Defaults to loopback.</param>
    /// <returns>The current options instance.</returns>
    public TdsServerOptions EnableSqlServerBrowser(string instanceName, int port = TdsSqlServerBrowserOptions.DefaultPort, IPAddress? bindAddress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, IPEndPoint.MinPort);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, IPEndPoint.MaxPort);

        SqlServerBrowser = new TdsSqlServerBrowserOptions
        {
            InstanceName = instanceName,
            Port = port,
            BindAddress = bindAddress ?? IPAddress.Loopback,
        };

        return this;
    }

    /// <summary>Adds a TCP listener.</summary>
    /// <param name="port">TCP port to listen on.</param>
    /// <param name="bindAddress">Address to bind to. Defaults to loopback.</param>
    /// <returns>The current options instance.</returns>
    public TdsServerOptions AddTcpListener(int port = 1433, IPAddress? bindAddress = null)
    {
        TcpListeners.Add(new TdsTcpListenerOptions
        {
            Port = port,
            BindAddress = bindAddress ?? IPAddress.Loopback,
        });

        return this;
    }

    /// <summary>
    /// Keeps the TLS certificate until <see cref="ReleaseTlsCertificate"/> is called as many times. The servers that use the
    /// options and their connections hold a reference each.
    /// </summary>
    internal void AddTlsCertificateReference()
    {
        lock (_tlsCertificateLock)
        {
            _tlsCertificateReferenceCount++;
        }
    }

    /// <summary>
    /// Disposes the TLS certificate when nothing uses it anymore: on Windows, the private key of a certificate loaded from a
    /// file is in a key container of the user profile, which is deleted when the certificate is disposed. A server that
    /// starts again with the same options loads the files again.
    /// </summary>
    internal void ReleaseTlsCertificate()
    {
        lock (_tlsCertificateLock)
        {
            _tlsCertificateReferenceCount--;
            if (_tlsCertificateReferenceCount == 0)
            {
                _tlsCertificateLoaded = false;
                _tlsCertificate?.Dispose();
                _tlsCertificate = null;
            }
        }
    }

    internal X509Certificate2? GetTlsCertificate()
    {
        lock (_tlsCertificateLock)
        {
            if (_tlsCertificateLoaded)
            {
                return _tlsCertificate;
            }

            _tlsCertificate = TdsServerCertificateLoader.Load(this);
            _tlsCertificateLoaded = true;
            return _tlsCertificate;
        }
    }
}
