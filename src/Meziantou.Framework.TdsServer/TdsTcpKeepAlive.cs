using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds;

/// <summary>Enables TCP keep-alive, the only way to notice that the client of an idle connection vanished without closing it.</summary>
internal static class TdsTcpKeepAlive
{
    private const int IntervalInSeconds = 1;

    /// <summary>The number of probes Windows sends before it closes the connection.</summary>
    private const int RetryCount = 10;

    public static void Configure(Socket socket, TimeSpan? keepAliveTime, ILogger logger)
    {
        if (keepAliveTime is not { } time)
        {
            return;
        }

        try
        {
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, (int)time.TotalSeconds);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, IntervalInSeconds);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, RetryCount);
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, optionValue: true);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // The client may already be gone, or the system may not support an option or the kind of socket
            logger.LogDebug(ex, "Failed to configure TCP keep-alive");
        }
    }
}
