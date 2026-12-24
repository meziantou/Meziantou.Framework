using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The rest of the body of a response given to several readers, as the branches of a tee
/// (https://streams.spec.whatwg.org/#readable-stream-tee): each branch gives all the chunks, at the speed of its reader. A chunk is
/// read from the source when the first branch needs it, and is kept until the last branch gives it. The source is discarded once
/// all the branches are discarded and <see cref="Close"/> was called.
/// </summary>
internal sealed class SharedResponseBody(IAsyncEnumerable<ReadOnlyMemory<byte>> source)
{
    private readonly Lock _lock = new();
    private readonly FetchBodyReader _source = FetchBodyReader.Create(source);

    // The start of the list of the chunks, or null once no branch can be created: the chunks that all the branches gave are then
    // not referenced anymore
    private Position? _start = new(ReadOnlyMemory<byte>.Empty);

    // The number of branches that are not discarded, and one more until Close()
    private int _useCount = 1;

    /// <summary>Creates a reader of all the chunks. It must be called before <see cref="Close"/>.</summary>
    public IDiscardableBody CreateBranch()
    {
        lock (_lock)
        {
            if (_start is not { } start)
                throw new InvalidOperationException("The body is closed");

            _useCount++;
            return new Branch(this, start);
        }
    }

    /// <summary>No other branch will be created.</summary>
    public void Close()
    {
        lock (_lock)
        {
            if (_start is null)
                return;

            _start = null;
        }

        Release();
    }

    private void Release()
    {
        lock (_lock)
        {
            if (--_useCount > 0)
                return;
        }

        _source.Cancel();
    }

    /// <summary>Returns the position after a position, once its chunk is read, or null at the end of the body.</summary>
    private Task<Position?> MoveNextAsync(Position position)
    {
        TaskCompletionSource<Position?> completion;
        lock (_lock)
        {
            if (position.Next is { } next)
                return next;

            // The reader of a branch does not run in the read that the other branches wait for: it could block them
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            position.Next = completion.Task;
        }

        _ = ReadAsync(completion);
        return completion.Task;
    }

    private async Task ReadAsync(TaskCompletionSource<Position?> completion)
    {
        Position? next;
        try
        {
            // The source can reuse the memory of the chunk for the next one, that another branch reads
            next = await _source.ReadAsync().ConfigureAwait(false) is { } chunk ? new Position(chunk.ToArray()) : null;
        }
#pragma warning disable CA1031 // The branches fail as the source
        catch (Exception ex)
#pragma warning restore CA1031
        {
            completion.SetException(ex);
            _ = completion.Task.Exception;
            return;
        }

        completion.SetResult(next);
    }

    private sealed class Position(ReadOnlyMemory<byte> chunk)
    {
        /// <summary>The last chunk before the position.</summary>
        public ReadOnlyMemory<byte> Chunk { get; } = chunk;

        /// <summary>The next position (changed under the lock of the body), or null when no branch needed it.</summary>
        public Task<Position?>? Next { get; set; }
    }

    [SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The cancellation token source has no timer and no linked token, so there is nothing to release, and a branch can be discarded while it is read")]
    private sealed class Branch(SharedResponseBody body, Position start) : IDiscardableBody
    {
        private readonly CancellationTokenSource _discarded = new();
        private Position? _start = start;
        private int _isDiscarded;

        public async IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            var position = Interlocked.Exchange(ref _start, null) ?? throw new InvalidOperationException("The body is already read or discarded");
            try
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _discarded.Token);
                while (await body.MoveNextAsync(position).WaitAsync(cancellation.Token).ConfigureAwait(false) is { } next)
                {
                    position = next;
                    yield return next.Chunk;
                }
            }
            finally
            {
                Discard();
            }
        }

        public void Discard()
        {
            if (Interlocked.Exchange(ref _isDiscarded, 1) != 0)
                return;

            _start = null;
            _discarded.Cancel();
            body.Release();
        }
    }
}
