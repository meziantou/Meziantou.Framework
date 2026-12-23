using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.AspNetCore.Testing.Internals;

/// <summary>
/// Counts the requests in flight of each browsing context, apart from the long-lived requests (server-sent events, long
/// polling...), which never end while the page is open and so must not prevent the page from being idle. Records why the last
/// navigation of each browsing context failed.
/// </summary>
internal sealed class TrackingDocumentLoader(DocumentLoader inner, Func<DocumentRequest, bool>? isLongLived) : DocumentLoader
{
    private readonly ConditionalWeakTable<BrowsingContext, RequestCounters> _counters = [];

    public RequestCounters GetCounters(BrowsingContext context) => _counters.GetOrCreateValue(context);

    public override async ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
    {
        var counters = request.BrowsingContext is { } context ? GetCounters(context) : null;
        var longLived = isLongLived?.Invoke(request) ?? false;
        counters?.Increment(longLived);
        var isNavigation = counters is not null && request is { Mode: RequestMode.Navigate, Destination: RequestDestination.Document };
        if (isNavigation)
        {
            counters!.NavigationException = null;
        }

        try
        {
            return await inner.LoadAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (isNavigation && ex is not OperationCanceledException)
        {
            counters!.NavigationException = ex;
            throw;
        }
        finally
        {
            counters?.Decrement(longLived);
        }
    }

    public override ValueTask<DocumentResource?> ConnectWebSocketAsync(DocumentRequest request, CancellationToken cancellationToken) => inner.ConnectWebSocketAsync(request, cancellationToken);

    public override ValueTask<WebTransportConnection?> ConnectWebTransportAsync(WebTransportConnectionRequest request, CancellationToken cancellationToken) => inner.ConnectWebTransportAsync(request, cancellationToken);

    internal sealed class RequestCounters
    {
        private int _requests;
        private int _longLivedRequests;

        public int Requests => Volatile.Read(ref _requests);

        /// <summary>Gets or sets the exception of the last navigation, or null.</summary>
        public Exception? NavigationException { get; set; }

        public int LongLivedRequests => Volatile.Read(ref _longLivedRequests);

        public void Increment(bool longLived) => Interlocked.Increment(ref longLived ? ref _longLivedRequests : ref _requests);

        public void Decrement(bool longLived) => Interlocked.Decrement(ref longLived ? ref _longLivedRequests : ref _requests);
    }
}
