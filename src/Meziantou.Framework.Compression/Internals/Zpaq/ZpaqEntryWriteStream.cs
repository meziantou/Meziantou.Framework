using System.Buffers;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The content of a new entry. The entry has its fragments once the stream is disposed.</summary>
internal sealed class ZpaqEntryWriteStream(ZpaqArchiveWriter writer, ZpaqFileItem item, Action completed) : WriteOnlyStreamBase
{
    private bool _disposed;

    public ZpaqFileItem Item => item;

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // The writer has a single method for the synchronous and the asynchronous writes, whose data is in the heap
        var rented = ArrayPool<byte>.Shared.Rent(Math.Min(buffer.Length, 81920));
        try
        {
            while (!buffer.IsEmpty)
            {
                var length = Math.Min(buffer.Length, rented.Length);
                buffer[..length].CopyTo(rented);
                writer.WriteAsync(rented.AsMemory(0, length), async: false, CancellationToken.None).GetCompletedResult();
                buffer = buffer[length..];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        ObjectDisposedException.ThrowIf(_disposed, this);
        writer.WriteAsync(buffer.AsMemory(offset, count), async: false, CancellationToken.None).GetCompletedResult();
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return writer.WriteAsync(buffer, async: true, cancellationToken);
    }

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        return cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : Task.CompletedTask;
    }

    /// <summary>Closes the stream of an entry that is removed. The fragments that are written are not used.</summary>
    public void Discard()
    {
        _disposed = true;
        completed();
    }

    private async ValueTask CompleteAsync(bool async)
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            if (writer.Failure is null)
            {
                (item.Fragments, item.Length) = await writer.CompleteFileAsync(async, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            completed();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CompleteAsync(async: false).GetCompletedResult();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await CompleteAsync(async: true).ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
