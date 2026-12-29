namespace Meziantou.Framework.MsQuic;

/// <summary>The options of a QUIC connection, common to the client and the server.</summary>
public abstract class MsQuicConnectionOptions
{
    private protected MsQuicConnectionOptions()
    {
    }

    /// <summary>Gets or sets the number of bidirectional streams the peer can have open at the same time. The default is 100.</summary>
    public int MaxInboundBidirectionalStreams { get; set; } = 100;

    /// <summary>Gets or sets the number of unidirectional streams the peer can have open at the same time. The default is 100.</summary>
    public int MaxInboundUnidirectionalStreams { get; set; } = 100;

    /// <summary>
    /// Gets or sets the number of bytes a stream keeps when the application does not read it, from 4 KiB to 1 GiB. Beyond it,
    /// the peer waits for flow control credit. The default is 256 KiB. <see cref="MaxConnectionReceiveBufferSize"/> limits all the streams together.
    /// </summary>
    public int MaxStreamReceiveBufferSize { get; set; } = DefaultMaxStreamReceiveBufferSize;

    /// <summary>
    /// Gets or sets the number of bytes that all the streams of the connection keep when the application does not read them, from 4 KiB to
    /// 1 GiB. Beyond it, a stream only gets data when the application read all the data it has, by blocks of 4 KiB, so that a stream
    /// that is read never waits for the other ones. The default is 16 MiB. A value lower than <see cref="MaxStreamReceiveBufferSize"/>
    /// has the effect of that one.
    /// </summary>
    public int MaxConnectionReceiveBufferSize { get; set; } = DefaultMaxConnectionReceiveBufferSize;

    /// <summary>Gets or sets the time without activity after which the connection is closed. <see cref="TimeSpan.Zero"/> keeps the default of MsQuic (30 seconds).</summary>
    public TimeSpan IdleTimeout { get; set; }

    /// <summary>
    /// Gets or sets the time the handshake can take. <see cref="TimeSpan.Zero"/> keeps the default (10 seconds). For a
    /// connection of a <see cref="MsQuicListener"/>, it starts when <see cref="MsQuicListenerOptions.ConnectionOptionsCallback"/>
    /// returns the options. MsQuic also closes a connection that receives nothing for this time during the handshake.
    /// </summary>
    public TimeSpan HandshakeTimeout { get; set; }

    /// <summary>Gets or sets the interval of the keep-alive packets. <see cref="TimeSpan.Zero"/> disables them.</summary>
    public TimeSpan KeepAliveInterval { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the connection accepts QUIC datagrams (RFC 9221). The peer must enable
    /// them too before either side can send one.
    /// </summary>
    public bool EnableDatagrams { get; set; }

    /// <summary>
    /// Gets or sets the number of received datagrams kept until <see cref="MsQuicConnection.ReceiveDatagramAsync"/>
    /// reads them. When the queue is full, the oldest datagram is dropped. The default is 1024.
    /// </summary>
    public int ReceivedDatagramQueueCapacity { get; set; } = 1024;

    /// <summary>Gets or sets the congestion control algorithm.</summary>
    public MsQuicCongestionControlAlgorithm CongestionControlAlgorithm { get; set; }

    /// <summary>Gets or sets the error code sent to the peer when a stream is disposed without being completed, or when an operation is canceled.</summary>
    public long DefaultStreamErrorCode { get; set; }

    /// <summary>Gets or sets the error code sent to the peer when the connection is disposed without being closed.</summary>
    public long DefaultCloseErrorCode { get; set; }

    /// <summary>
    /// Gets or sets the time disposing a stream waits for the peer to acknowledge the data written to it. Past this time,
    /// the stream is aborted with <see cref="DefaultStreamErrorCode"/>: a peer that does not read the stream or does not
    /// acknowledge its data cannot block the disposal. The default is 10 seconds; <see cref="Timeout.InfiniteTimeSpan"/>
    /// waits without limit.
    /// </summary>
    public TimeSpan StreamDisposeTimeout { get; set; } = DefaultStreamDisposeTimeout;

    internal static TimeSpan DefaultStreamDisposeTimeout => TimeSpan.FromSeconds(10);

    internal const int DefaultMaxStreamReceiveBufferSize = 256 * 1024;

    internal const int DefaultMaxConnectionReceiveBufferSize = 16 * 1024 * 1024;

    // The default of MsQuic
    internal static TimeSpan DefaultHandshakeTimeout => TimeSpan.FromSeconds(10);

    internal static void Validate(MsQuicConnectionOptions options)
    {
        if (options.MaxInboundBidirectionalStreams is < 0 or > ushort.MaxValue)
            throw new ArgumentException($"{nameof(MaxInboundBidirectionalStreams)} must be between 0 and 65535.", nameof(options));

        if (options.MaxInboundUnidirectionalStreams is < 0 or > ushort.MaxValue)
            throw new ArgumentException($"{nameof(MaxInboundUnidirectionalStreams)} must be between 0 and 65535.", nameof(options));

        if (options.MaxStreamReceiveBufferSize is < 4 * 1024 or > 1024 * 1024 * 1024)
            throw new ArgumentException($"{nameof(MaxStreamReceiveBufferSize)} must be between 4096 and 1073741824.", nameof(options));

        if (options.MaxConnectionReceiveBufferSize is < 4 * 1024 or > 1024 * 1024 * 1024)
            throw new ArgumentException($"{nameof(MaxConnectionReceiveBufferSize)} must be between 4096 and 1073741824.", nameof(options));

        if (options.ReceivedDatagramQueueCapacity < 1)
            throw new ArgumentException($"{nameof(ReceivedDatagramQueueCapacity)} must be at least 1.", nameof(options));

        if (options.IdleTimeout < TimeSpan.Zero || options.HandshakeTimeout < TimeSpan.Zero || options.KeepAliveInterval < TimeSpan.Zero)
            throw new ArgumentException("The timeouts must not be negative.", nameof(options));

        // The limit of Task.WaitAsync
        if (options.StreamDisposeTimeout != Timeout.InfiniteTimeSpan && (options.StreamDisposeTimeout < TimeSpan.Zero || options.StreamDisposeTimeout.TotalMilliseconds > uint.MaxValue - 1))
            throw new ArgumentException($"{nameof(StreamDisposeTimeout)} must be between 0 and {uint.MaxValue - 1} milliseconds, or {nameof(Timeout)}.{nameof(Timeout.InfiniteTimeSpan)}.", nameof(options));

        if (!IsValidErrorCode(options.DefaultStreamErrorCode) || !IsValidErrorCode(options.DefaultCloseErrorCode))
            throw new ArgumentException("The error codes must be between 0 and 2^62-1.", nameof(options));
    }

    internal static bool IsValidErrorCode(long errorCode) => errorCode is >= 0 and <= (1L << 62) - 1;

    internal static void ValidateErrorCode(long errorCode, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(errorCode))] string? paramName = null)
    {
        // QUIC error codes are variable-length integers: 62 bits
        if (!IsValidErrorCode(errorCode))
            throw new ArgumentOutOfRangeException(paramName, errorCode, "The error code must be between 0 and 2^62-1.");
    }
}
