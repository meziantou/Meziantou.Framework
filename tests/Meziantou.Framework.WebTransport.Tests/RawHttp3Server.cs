using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.MsQuic;
using Meziantou.Framework.WebTransport.Http3;
using TestUtilities;

namespace Meziantou.Framework.WebTransport.Tests;

// A QUIC server that speaks HTTP/3 to the client, to send what the listener does not send
internal sealed class RawHttp3Server : IAsyncDisposable
{
    private readonly MsQuicListener _listener;
    private readonly X509Certificate2 _certificate;

    private RawHttp3Server(MsQuicListener listener, X509Certificate2 certificate)
    {
        _listener = listener;
        _certificate = certificate;
    }

    public static async Task<RawHttp3Server> StartAsync()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        global::Xunit.Assert.SkipUnless(MsQuicLibrary.IsSupported, "MsQuic is not available: " + MsQuicLibrary.NotSupportedReason);

        var certificate = LoopbackWebTransport.CreateCertificate();
        var connectionOptions = new MsQuicServerConnectionOptions
        {
            EnableDatagrams = true,
            KeepAliveInterval = TimeSpan.FromMilliseconds(200),
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ApplicationProtocols = [SslApplicationProtocol.Http3],
            },
        };
        var options = new MsQuicListenerOptions
        {
            ListenEndPoint = QuicTestHelpers.GetUnusedLoopbackEndPoint(),
            ConnectionOptionsCallback = (_, _) => ValueTask.FromResult(connectionOptions),
        };
        options.ApplicationProtocols.Add(SslApplicationProtocol.Http3);
        return new RawHttp3Server(await MsQuicListener.ListenAsync(options), certificate);
    }

    public Task<WebTransportSession> ConnectAsync(Action<WebTransportClientOptions>? configure = null, CancellationToken cancellationToken = default)
    {
        var options = new WebTransportClientOptions();
        options.ServerCertificateHashes.Add(SHA256.HashData(_certificate.RawData));
        configure?.Invoke(options);
        return WebTransportSession.ConnectAsync(new Uri($"https://localhost:{_listener.LocalEndPoint.Port}/"), options, cancellationToken).AsTask();
    }

    public async Task<MsQuicConnection> AcceptConnectionAsync() => await _listener.AcceptConnectionAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

    // Opens the control stream, and sends the SETTINGS and the other frames in the same packet
    public static async Task<MsQuicStream> SendSettingsAsync(MsQuicConnection connection, params byte[][] frames)
    {
        var stream = await connection.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
        await stream.WriteAsync(new byte[] { (byte)Http3StreamType.Control }.Concat(Http3Settings.EncodeLocalSettings(Http3Connection.MaxFieldSectionSize, maxSessions: 1)).Concat(frames.SelectMany(frame => frame)).ToArray());
        return stream;
    }

    // Waits for the CONNECT request
    public static async Task<MsQuicStream> AcceptRequestAsync(MsQuicConnection connection)
    {
        while (true)
        {
            var stream = await connection.AcceptInboundStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (stream.Type is not MsQuicStreamType.Bidirectional)
                continue;

            await Http3Connection.ReadHeadersAsync(new Http3FrameReader(stream), firstFrameType: null, firstFrameTypeLength: 0, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            return stream;
        }
    }

    public static Task SendStatusAsync(MsQuicStream stream, string status) => Http3Connection.WriteHeadersAsync(stream, [new(":status", status)], completeWrites: false, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await _listener.DisposeAsync();
        _certificate.Dispose();
    }
}
