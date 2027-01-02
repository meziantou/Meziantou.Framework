using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The content of a file of a journaling archive: its fragments, whose hashes are checked before they are returned.</summary>
internal sealed class ZpaqFragmentStream(ZpaqContentReader reader, uint[] fragments) : ReadOnlyStreamBase
{
    private ReadOnlyMemory<byte> _current;
    private int _index;
    private bool _disposed;

    protected override int ReadCore(Span<byte> buffer)
    {
        MoveToContentAsync(buffer.IsEmpty, async: false, CancellationToken.None).GetCompletedResult();
        return Copy(buffer);
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        await MoveToContentAsync(buffer.IsEmpty, async: true, cancellationToken).ConfigureAwait(false);
        return Copy(buffer.Span);
    }

    private async ValueTask MoveToContentAsync(bool isBufferEmpty, bool async, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (!isBufferEmpty && _current.IsEmpty && _index < fragments.Length)
        {
            _current = await reader.ReadFragmentAsync(fragments[_index], async, cancellationToken).ConfigureAwait(false);
            _index++;
        }
    }

    private int Copy(Span<byte> buffer)
    {
        var length = Math.Min(buffer.Length, _current.Length);
        _current.Span[..length].CopyTo(buffer);
        _current = _current[length..];
        return length;
    }

    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        _current = default;
        base.Dispose(disposing);
    }
}
