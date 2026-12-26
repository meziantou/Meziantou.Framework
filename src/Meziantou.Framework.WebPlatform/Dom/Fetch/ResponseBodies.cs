namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The rest of the body of a response (<see cref="DocumentResource.RemainingContentBytes"/>) that can be discarded without
/// being read: what sends it (a connection, a service worker) is then released. Disposing an enumerator is not enough: the
/// <c>finally</c> blocks of an async iterator that was never moved do not run.
/// </summary>
internal interface IDiscardableBody : IAsyncEnumerable<ReadOnlyMemory<byte>>
{
    /// <summary>Releases what sends the body. An enumerator that waits for a chunk fails or ends.</summary>
    void Discard();

    /// <summary>The body is given to something that outlives the page (a download): closing the page does not cancel it anymore.</summary>
    void DetachFromPage()
    {
    }
}

/// <summary>
/// The rest of the body of a response whose chunks can share their memory. By default, the chunks are never changed: the
/// application can read the body (a download, a loader that wraps another one) and keep them.
/// </summary>
internal interface IReusableChunksBody
{
    /// <summary>
    /// Lets the body reuse the memory of a chunk for the next one: the caller reads the body, and does not use a chunk once it
    /// asks for the next one. It must be called before the body is enumerated.
    /// </summary>
    void ReuseChunks();
}

/// <summary>Discards the bodies of the responses that are not used (e.g. a response blocked by the CORS check).</summary>
internal static class ResponseBodies
{
    /// <summary>Discards the rest of the body of a resource that arrives over time, if any.</summary>
    public static void Discard(DocumentResource? resource)
    {
        if (resource?.RemainingContentBytes is { } body)
        {
            Discard(body);
        }
    }

    /// <summary>Discards a body that arrives over time.</summary>
    public static void Discard(IAsyncEnumerable<ReadOnlyMemory<byte>> body)
    {
        if (body is IDiscardableBody discardableBody)
        {
            discardableBody.Discard();
            return;
        }

        _ = DisposeEnumeratorAsync(body);

        static async Task DisposeEnumeratorAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> body)
        {
            try
            {
                await body.GetAsyncEnumerator(CancellationToken.None).DisposeAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The body is not needed
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}

/// <summary>
/// The rest of the body of a response of the loader. Discarding it cancels the request given to the loader (with
/// <paramref name="cancellation"/>, the source of the cancellation token of its request), and disposes an enumerator when it
/// was never enumerated, so that the loader closes the connection. The source is disposed once the body is read. Closing the page
/// cancels it too, until <paramref name="pageRegistration"/> is disposed.
/// </summary>
internal sealed class LoaderResponseBody(IAsyncEnumerable<ReadOnlyMemory<byte>> body, CancellationTokenSource cancellation, CancellationTokenRegistration pageRegistration) : IDiscardableBody, IReusableChunksBody
{
    private int _isEnumerated;

    public IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _isEnumerated, 1);

        // The caller that has no cancellation token discards the body to stop an enumerator that waits for a chunk
        return new Enumerator(body.GetAsyncEnumerator(cancellationToken.CanBeCanceled ? cancellationToken : cancellation.Token), cancellation, pageRegistration, cancellationToken);
    }

    public void Discard()
    {
        try
        {
            cancellation.Cancel();
        }
#pragma warning disable CA1031 // The body was read (the source is disposed), or a callback of the loader failed
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        if (Interlocked.Exchange(ref _isEnumerated, 1) == 0)
        {
            ResponseBodies.Discard(body);
        }
    }

    public void DetachFromPage() => _ = pageRegistration.Unregister();

    public void ReuseChunks() => (body as IReusableChunksBody)?.ReuseChunks();

    /// <summary>Cancels the request of a closed page, unless its body was read meanwhile (the source is then disposed).</summary>
    public static void Cancel(CancellationTokenSource cancellation)
    {
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private sealed class Enumerator(IAsyncEnumerator<ReadOnlyMemory<byte>> inner, CancellationTokenSource cancellation, CancellationTokenRegistration pageRegistration, CancellationToken cancellationToken) : IAsyncEnumerator<ReadOnlyMemory<byte>>
    {
        public ReadOnlyMemory<byte> Current => inner.Current;

        public async ValueTask<bool> MoveNextAsync()
        {
            if (await inner.MoveNextAsync().ConfigureAwait(false))
                return true;

            // The sequence of a loader can end without exception when the request is canceled: the chunks received so far are
            // not the complete body (e.g. they must not be stored in the HTTP cache)
            if (cancellation.IsCancellationRequested || cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException("The request was canceled before the end of the body");

            return false;
        }

        public ValueTask DisposeAsync()
        {
            _ = pageRegistration.Unregister();
            cancellation.Dispose();
            return inner.DisposeAsync();
        }
    }
}

/// <summary>A body computed from <paramref name="source"/>, the rest of the body of a response, which is discarded with it.</summary>
internal sealed class TransformedResponseBody(IAsyncEnumerable<ReadOnlyMemory<byte>> body, IAsyncEnumerable<ReadOnlyMemory<byte>> source) : IDiscardableBody
{
    public IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default) => body.GetAsyncEnumerator(cancellationToken);

    public void Discard() => ResponseBodies.Discard(source);

    public void DetachFromPage() => (source as IDiscardableBody)?.DetachFromPage();
}
