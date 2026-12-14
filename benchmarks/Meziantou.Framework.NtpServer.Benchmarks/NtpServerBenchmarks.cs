using System.Net;
using System.Net.Sockets;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Ntp.Benchmarks;

/// <summary>
/// Sends a request to a server on the loopback interface and waits for the reply. The client is a connected socket that
/// allocates nothing, so the reported allocations are the ones of the server.
/// </summary>
[MemoryDiagnoser]
public class NtpServerBenchmarks : IDisposable
{
    private const int PacketSize = 48;

    private readonly byte[] _request = new byte[PacketSize];
    private readonly byte[] _response = new byte[128];
    private NtpServer? _server;
    private Socket? _client;

    /// <summary>0 turns the rate limiter off. The other value is never reached, so every request gets the time.</summary>
    [Params(0, 1_000_000_000)]
    public int MaxRequestsPerSecond { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        _server = new NtpServer(new NtpServerOptions
        {
            Port = 0,
            BindAddress = IPAddress.Loopback,
            MaxRequestsPerSecond = MaxRequestsPerSecond,
        });
        await _server.StartAsync();

        _client = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = 5000 };
        _client.Connect(new IPEndPoint(IPAddress.Loopback, _server.Port));

        // Version 4, client mode, with a transmit timestamp
        _request[0] = (4 << 3) | 3;
        _request.AsSpan(40).Fill(0xA0);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _client?.Dispose();
        _server?.Dispose();
    }

    [Benchmark]
    public int RoundTrip()
    {
        _client!.Send(_request);
        var length = _client.Receive(_response);
        if (length is not PacketSize || _response[1] is 0)
            throw new InvalidOperationException("The server did not answer with the time");

        return length;
    }
}
