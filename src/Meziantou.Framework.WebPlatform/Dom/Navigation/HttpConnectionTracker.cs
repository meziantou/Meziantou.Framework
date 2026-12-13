using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// Opens the connections of the shared <see cref="HttpClient"/> of <see cref="HttpDocumentLoader"/>, and keeps the address
/// space of the server of each host and port: the <see cref="HttpClient"/> does not tell the connection of a response.
/// </summary>
/// <remarks>
/// All the open connections to a host and a port are in the same address space: a connection to another one is refused while
/// there are open connections, so the address space of a response is not ambiguous (e.g. with a DNS rebinding attack).
/// </remarks>
[UnsupportedOSPlatform("browser")]
internal sealed class HttpConnectionTracker
{
    /// <summary>The number of hosts from which the ones without open connection are forgotten.</summary>
    private const int MaxIdleEndPoints = 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<(string Host, int Port), (IPAddressSpace AddressSpace, int Connections)> _endPoints = [];

    /// <summary>The <see cref="SocketsHttpHandler.ConnectCallback"/> of the handler.</summary>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
#pragma warning disable CA2000 // The stream owns the socket
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
#pragma warning restore CA2000
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken).ConfigureAwait(false);
            var key = GetKey(context.DnsEndPoint.Host, context.DnsEndPoint.Port);
            if (!TryAddConnection(key, LocalNetworkAccess.GetAddressSpace(((IPEndPoint)socket.RemoteEndPoint!).Address)))
                throw new HttpRequestException($"The address of '{context.DnsEndPoint.Host}' moved to another address space");

            return new TrackedNetworkStream(socket, this, key);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The address space of the last connections to the host of a URL, or null when the host was not connected (e.g. the
    /// requests are sent to a proxy).
    /// </summary>
    public IPAddressSpace? GetAddressSpace(UrlRecord url)
    {
        if (url.Host is not { } host)
            return null;

        var port = url.Port >= 0 ? url.Port : url.Scheme == "https" ? 443 : 80;
        lock (_lock)
        {
            return _endPoints.TryGetValue(GetKey(host.Serialized, port), out var state) ? state.AddressSpace : null;
        }
    }

    private static (string Host, int Port) GetKey(string host, int port) => (host.Trim('[', ']').ToLowerInvariant(), port);

    private bool TryAddConnection((string Host, int Port) key, IPAddressSpace addressSpace)
    {
        lock (_lock)
        {
            if (!_endPoints.TryGetValue(key, out var state))
            {
                if (_endPoints.Count >= MaxIdleEndPoints)
                {
                    foreach (var idleKey in _endPoints.Where(endPoint => endPoint.Value.Connections == 0).Select(endPoint => endPoint.Key).ToArray())
                    {
                        _endPoints.Remove(idleKey);
                    }
                }
            }
            else if (state.Connections > 0 && state.AddressSpace != addressSpace)
            {
                return false;
            }

            _endPoints[key] = (addressSpace, state.Connections + 1);
            return true;
        }
    }

    private void RemoveConnection((string Host, int Port) key)
    {
        lock (_lock)
        {
            // The address space is kept for the responses received before the connection was closed
            var (addressSpace, connections) = _endPoints[key];
            _endPoints[key] = (addressSpace, connections - 1);
        }
    }

    private sealed class TrackedNetworkStream(Socket socket, HttpConnectionTracker tracker, (string Host, int Port) key) : NetworkStream(socket, ownsSocket: true)
    {
        private int _removed;

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _removed, 1) == 0)
            {
                tracker.RemoveConnection(key);
            }

            base.Dispose(disposing);
        }
    }
}
