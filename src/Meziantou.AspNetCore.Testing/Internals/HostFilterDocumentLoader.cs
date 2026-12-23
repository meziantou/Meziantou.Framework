using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.AspNetCore.Testing.Internals;

/// <summary>
/// Sends the requests for some hosts to a loader. The requests for the other hosts fail: an application in memory answers any
/// host, and its content must not be taken for the content of another site.
/// </summary>
internal sealed class HostFilterDocumentLoader(DocumentLoader inner, IReadOnlyList<string> hosts) : DocumentLoader
{
    public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
    {
        ThrowIfNotAllowed(request.Url);
        return inner.LoadAsync(request, cancellationToken);
    }

    public override ValueTask<DocumentResource?> ConnectWebSocketAsync(DocumentRequest request, CancellationToken cancellationToken)
    {
        ThrowIfNotAllowed(request.Url);
        return inner.ConnectWebSocketAsync(request, cancellationToken);
    }

    public override ValueTask<WebTransportConnection?> ConnectWebTransportAsync(WebTransportConnectionRequest request, CancellationToken cancellationToken)
    {
        ThrowIfNotAllowed(request.Url);
        return inner.ConnectWebTransportAsync(request, cancellationToken);
    }

    private void ThrowIfNotAllowed(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "ws" or "wss" && !IsAllowed(uri.Host))
            throw new HttpRequestException($"The host '{uri.Host}' is not a host of the application under test. Add it to {nameof(WebAppBrowserOptions)}.{nameof(WebAppBrowserOptions.ApplicationHosts)} when the application answers it.");
    }

    internal bool IsAllowed(string host)
    {
        foreach (var allowed in hosts)
        {
            if (allowed == "*" || string.Equals(allowed, host, StringComparison.OrdinalIgnoreCase))
                return true;

            if (allowed.StartsWith("*.", StringComparison.Ordinal) && host.Length > allowed.Length - 1 && host.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
