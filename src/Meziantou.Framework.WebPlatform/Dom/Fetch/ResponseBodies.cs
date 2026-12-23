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
/// was never enumerated, so that the loader closes the connection. The source is disposed once the body is read.
/// </summary>
internal sealed class LoaderResponseBody(IAsyncEnumerable<ReadOnlyMemory<byte>> body, CancellationTokenSource cancellation) : IDiscardableBody
{
    private int _isEnumerated;

    public IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _isEnumerated, 1);

        // The caller that has no cancellation token discards the body to stop an enumerator that waits for a chunk
        return new Enumerator(body.GetAsyncEnumerator(cancellationToken.CanBeCanceled ? cancellationToken : cancellation.Token), cancellation);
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

    private sealed class Enumerator(IAsyncEnumerator<ReadOnlyMemory<byte>> inner, CancellationTokenSource cancellation) : IAsyncEnumerator<ReadOnlyMemory<byte>>
    {
        public ReadOnlyMemory<byte> Current => inner.Current;

        public ValueTask<bool> MoveNextAsync() => inner.MoveNextAsync();

        public ValueTask DisposeAsync()
        {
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
}
