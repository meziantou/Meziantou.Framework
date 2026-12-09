using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.Tds.Tests;

/// <summary>A TDS connection driven byte by byte, to exercise exchanges no client library lets a test control.</summary>
internal sealed class RawTdsConnection : IDisposable
{
    private readonly TcpClient _client;
    private NetworkStream? _stream;
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));

    private RawTdsConnection(TcpClient client)
    {
        _client = client;
    }

    private NetworkStream Stream => _stream ?? throw new InvalidOperationException("The connection is not open.");

    /// <summary>Connects and sends a PRELOGIN that keeps the session in clear text, and asks for MARS when <paramref name="mars"/> is set.</summary>
    public static Task<RawTdsConnection> ConnectAsync(int port, bool mars = false)
    {
        // ENCRYPTION = NOT_SUP and MARS = 0 or 1
        return ConnectAsync(IPAddress.Loopback.ToString(), port, [0x01, 0x00, 0x0B, 0x00, 0x01, 0x04, 0x00, 0x0C, 0x00, 0x01, 0xFF, 0x02, mars ? (byte)1 : (byte)0]);
    }

    /// <summary>
    /// Connects to a server that can be SQL Server, and sends the PRELOGIN of a client that does not support
    /// encryption. SQL Server requires the VERSION option, which comes first.
    /// </summary>
    public static Task<RawTdsConnection> ConnectAsync(string host, int port)
    {
        // VERSION = 16.0.0.0, ENCRYPTION = NOT_SUP and MARS = 0
        return ConnectAsync(host, port, [0x00, 0x00, 0x10, 0x00, 0x06, 0x01, 0x00, 0x16, 0x00, 0x01, 0x04, 0x00, 0x17, 0x00, 0x01, 0xFF, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00]);
    }

    private static async Task<RawTdsConnection> ConnectAsync(string host, int port, byte[] preLogin)
    {
        var client = new TcpClient();
        var connection = new RawTdsConnection(client);
        try
        {
            await client.ConnectAsync(host, port, connection._timeout.Token);
            connection._stream = client.GetStream();
            await connection.SendMessageAsync(0x12, preLogin);
            _ = await connection.ReadMessageAsync();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a LOGIN7 payload with empty variable-length fields, with the SSPI data when one is given, and with the
    /// FEATUREEXT block (the features and their terminator) when one is given.
    /// </summary>
    public static byte[] CreateLogin7(byte[]? sspi = null, uint packetSize = 0, byte[]? featureExtension = null)
    {
        var sspiLength = sspi?.Length ?? 0;
        var payload = new byte[94 + sspiLength + (featureExtension is null ? 0 : 4 + featureExtension.Length)];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), packetSize);
        if (sspi is not null)
        {
            payload[25] = 0x80; // OptionFlags2: fIntSecurity
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(78), 94); // ibSSPI
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(80), (ushort)sspi.Length); // cbSSPI
            sspi.CopyTo(payload, 94);
        }

        if (featureExtension is not null)
        {
            // ibExtension points to a DWORD that holds the offset of the FEATUREEXT block
            var extensionOffset = 94 + sspiLength;
            payload[27] = 0x10; // OptionFlags3: fExtension
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(56), (ushort)extensionOffset); // ibExtension
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(58), 4); // cbExtension
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(extensionOffset), (uint)(extensionOffset + 4));
            featureExtension.CopyTo(payload, extensionOffset + 4);
        }

        return payload;
    }

    /// <summary>
    /// Creates a LOGIN7 payload with a user name and a password, as a client using SQL Server authentication sends it.
    /// The database is empty when <paramref name="database"/> is <see langword="null"/>.
    /// </summary>
    public static byte[] CreateLogin7(string userName, string password, string? database, uint packetSize, uint tdsVersion = 0x74000004)
    {
        // HostName, UserName, Password, AppName, ServerName, (unused), CltIntName, Language and Database, in this order
        string[] fields = ["client", userName, password, "fixture", "server", "", "ODBC", "", database ?? ""];
        var payload = new List<byte>(new byte[94]);
        for (var i = 0; i < fields.Length; i++)
        {
            var bytes = System.Text.Encoding.Unicode.GetBytes(fields[i]);
            if (i is 2)
            {
                // MS-TDS 2.2.6.4: swap the nibbles of each byte of the password, then XOR it with 0xA5
                for (var j = 0; j < bytes.Length; j++)
                {
                    bytes[j] = (byte)(((bytes[j] << 4) | (bytes[j] >> 4)) ^ 0xA5);
                }
            }

            var fieldOffset = 36 + (i * 4);
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(payload);
            BinaryPrimitives.WriteUInt16LittleEndian(span[fieldOffset..], (ushort)(i is 5 ? 0 : payload.Count));
            BinaryPrimitives.WriteUInt16LittleEndian(span[(fieldOffset + 2)..], (ushort)(i is 5 ? 0 : fields[i].Length));
            payload.AddRange(bytes);
        }

        var result = payload.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)result.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), tdsVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), packetSize);
        result[24] = 0xE0; // OptionFlags1: fUseDB, fDatabase (fatal), fSetLang
        result[25] = 0x03; // OptionFlags2: fLanguage (fatal), fODBC
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(32), 0x0409); // ClientLCID
        return result;
    }

    /// <summary>Creates a SQL batch payload with the ALL_HEADERS of a request outside a transaction, as clients send it.</summary>
    public static byte[] CreateSqlBatchWithHeaders(string commandText) => [.. CreateAllHeaders(), .. System.Text.Encoding.Unicode.GetBytes(commandText)];

    /// <summary>Creates the ALL_HEADERS block of a request outside a transaction: a transaction descriptor of 0.</summary>
    public static byte[] CreateAllHeaders()
    {
        var headers = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(headers, 22); // TotalLength
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(4), 18); // HeaderLength
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(8), 2); // Transaction descriptor
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(18), 1); // OutstandingRequestCount
        return headers;
    }

    /// <summary>Creates a SQL batch payload without ALL_HEADERS.</summary>
    public static byte[] CreateSqlBatch(string commandText) => System.Text.Encoding.Unicode.GetBytes(commandText);

    /// <summary>Creates a single-packet TDS message.</summary>
    public static byte[] CreateTdsMessage(byte packetType, ReadOnlySpan<byte> payload) => CreateTdsPacket(packetType, status: 0x01, packetId: 1, payload);

    /// <summary>Creates a TDS packet with the given status: 0x01 ends the message, and 0x02 (with 0x01) asks the server to ignore it.</summary>
    public static byte[] CreateTdsPacket(byte packetType, byte status, byte packetId, ReadOnlySpan<byte> payload)
    {
        var packet = new byte[8 + payload.Length];
        packet[0] = packetType;
        packet[1] = status;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2, 2), (ushort)packet.Length);
        packet[6] = packetId;
        payload.CopyTo(packet.AsSpan(8));
        return packet;
    }

    /// <summary>Returns the number of the first ERROR token of a response, or <see langword="null"/> when it has none.</summary>
    public static uint? GetErrorNumber(byte[] response)
    {
        return response.Length > 7 && response[0] == 0xAA ? BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(3)) : null;
    }

    public async Task SendMessageAsync(byte packetType, byte[] payload)
    {
        await SendAsync(CreateTdsMessage(packetType, payload));
    }

    /// <summary>Sends bytes as-is, such as the packets of <see cref="CreateTdsPacket"/>.</summary>
    public async Task SendAsync(byte[] data)
    {
        await Stream.WriteAsync(data, _timeout.Token);
    }

    /// <summary>Reads a TDS packet, which can be a part of a message.</summary>
    public async Task<byte[]> ReadPacketAsync()
    {
        var header = new byte[8];
        await Stream.ReadExactlyAsync(header, _timeout.Token);
        var data = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2)) - 8];
        await Stream.ReadExactlyAsync(data, _timeout.Token);
        return data;
    }

    /// <summary>Waits until the server sent some data, without reading it.</summary>
    public async Task WaitForDataAsync()
    {
        while (_client.Available is 0)
        {
            await Task.Delay(10, _timeout.Token);
        }
    }

    /// <summary>Closes the sending side of the connection.</summary>
    public void ShutdownSend() => _client.Client.Shutdown(SocketShutdown.Send);

    /// <summary>Reads a TDS message, and returns the type of its packets and its payload.</summary>
    public async Task<(byte PacketType, byte[] Payload)> ReadMessageAsync()
    {
        using var payload = new MemoryStream();
        var header = new byte[8];
        while (true)
        {
            await Stream.ReadExactlyAsync(header, _timeout.Token);
            var data = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2)) - 8];
            await Stream.ReadExactlyAsync(data, _timeout.Token);
            payload.Write(data);
            if ((header[1] & 0x01) != 0)
            {
                return (header[0], payload.ToArray());
            }
        }
    }

    /// <summary>Sends an SMP packet (MARS). A DATA packet carries <paramref name="data"/>.</summary>
    public async Task SendSmpAsync(byte flags, ushort sessionId, uint sequenceNumber, uint window, byte[]? data = null)
    {
        var packet = new byte[16 + (data?.Length ?? 0)];
        packet[0] = 0x53;
        packet[1] = flags;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), sessionId);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), sequenceNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), window);
        data?.CopyTo(packet, 16);
        await Stream.WriteAsync(packet, _timeout.Token);
    }

    public async Task<(byte Flags, ushort SessionId, uint SequenceNumber, uint Window, byte[] Data)> ReadSmpAsync()
    {
        var header = new byte[16];
        await Stream.ReadExactlyAsync(header, _timeout.Token);
        Assert.Equal(0x53, header[0]);
        var data = new byte[BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) - 16];
        await Stream.ReadExactlyAsync(data, _timeout.Token);
        return (header[1], BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)), BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)), BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12)), data);
    }

    /// <summary>Connects and logs in.</summary>
    public static async Task<RawTdsConnection> LoginAsync(int port, bool mars = false)
    {
        var connection = await ConnectAsync(port, mars);
        try
        {
            await connection.SendMessageAsync(0x10, CreateLogin7());
            _ = await connection.ReadMessageAsync();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Closes the connection with a TCP reset, as a client that crashes may do.</summary>
    public void Reset()
    {
        _client.Client.LingerState = new LingerOption(enable: true, seconds: 0);
        _client.Client.Close();
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _client.Dispose();
        _timeout.Dispose();
    }
}
