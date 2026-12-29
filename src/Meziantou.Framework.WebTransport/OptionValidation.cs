namespace Meziantou.Framework.WebTransport;

internal static class OptionValidation
{
    // The limit of the timers and of CancellationTokenSource.CancelAfter
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    public static void ValidateTimeout(TimeSpan timeout, string optionName, string paramName)
    {
        if (timeout != Timeout.InfiniteTimeSpan && (timeout <= TimeSpan.Zero || timeout > MaxTimeout))
            throw new ArgumentException($"{optionName} must be positive and at most uint.MaxValue - 1 milliseconds, or Timeout.InfiniteTimeSpan.", paramName);
    }

    // MsQuic only reports invalid values once a connection starts, with the names of its own options
    public static void ValidateMaxIncomingStreams(int maxIncomingStreams, string paramName)
    {
        if (maxIncomingStreams is < 0 or > ushort.MaxValue)
            throw new ArgumentException($"{nameof(WebTransportListenerOptions.MaxIncomingStreams)} must be between 0 and 65535.", paramName);
    }

    public static void ValidateMaxStreamReceiveBufferSize(int maxStreamReceiveBufferSize, string paramName)
    {
        if (maxStreamReceiveBufferSize is < 4 * 1024 or > 1024 * 1024 * 1024)
            throw new ArgumentException($"{nameof(WebTransportListenerOptions.MaxStreamReceiveBufferSize)} must be between 4096 and 1073741824.", paramName);
    }

    public static void ValidateMaxConnectionReceiveBufferSize(int maxConnectionReceiveBufferSize, string paramName)
    {
        if (maxConnectionReceiveBufferSize is < 4 * 1024 or > 1024 * 1024 * 1024)
            throw new ArgumentException($"{nameof(WebTransportListenerOptions.MaxConnectionReceiveBufferSize)} must be between 4096 and 1073741824.", paramName);
    }

    public static void ValidateIdleTimeout(TimeSpan idleTimeout, string paramName)
    {
        if (idleTimeout < TimeSpan.Zero)
            throw new ArgumentException($"{nameof(WebTransportListenerOptions.IdleTimeout)} must not be negative. TimeSpan.Zero keeps the default of MsQuic.", paramName);
    }
}
