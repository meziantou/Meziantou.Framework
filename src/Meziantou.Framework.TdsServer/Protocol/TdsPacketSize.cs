namespace Meziantou.Framework.Tds.Protocol;

/// <summary>The size of the packets the server writes.</summary>
internal static class TdsPacketSize
{
    /// <summary>The largest size MS-TDS allows until the login response is sent (2.2.3.1.3).</summary>
    private const int MaximumBeforeLogin = 4096;

    /// <summary>The largest size the login response can announce (MS-TDS 2.2.7.9, ENVCHANGE type 4).</summary>
    private const int Maximum = 32767;

    /// <summary>The largest size of SQL Server over TLS, whose records hold at most 16 KiB.</summary>
    private const int MaximumOverTls = 16383;

    /// <summary>The largest size of SQL Server over TLS with MARS, which adds a 16-byte header to each packet.</summary>
    private const int MaximumOverTlsWithMars = 16368;

    /// <summary>Gets the size of the packets of the login sequence, including those of the login response.</summary>
    public static int GetSizeBeforeLogin(int serverPacketSize)
    {
        return Math.Min(serverPacketSize, MaximumBeforeLogin);
    }

    /// <summary>
    /// Gets the size of the packets that follow the login response, which announces it: the smaller of the size of the
    /// server and the one the client asks for in LOGIN7. A client that asks for 0 leaves the choice to the server.
    /// </summary>
    public static int Negotiate(int serverPacketSize, uint clientPacketSize, bool usesTls, bool usesMars)
    {
        var maximum = (usesTls, usesMars) switch
        {
            (true, true) => MaximumOverTlsWithMars,
            (true, false) => MaximumOverTls,
            (false, _) => Maximum,
        };

        var packetSize = Math.Min(serverPacketSize, maximum);
        if (clientPacketSize is 0)
        {
            return packetSize;
        }

        return (int)Math.Clamp(clientPacketSize, TdsServerOptions.MinimumPacketSize, (uint)packetSize);
    }
}
