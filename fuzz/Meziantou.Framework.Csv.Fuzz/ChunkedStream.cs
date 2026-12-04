namespace Meziantou.Framework.Csv.Fuzz;

/// <summary>
/// A read-only stream over bytes whose reads return the number of bytes a <see cref="ChunkSizer"/> gives. The synchronous reads complete
/// synchronously, and the asynchronous reads complete asynchronously when the <see cref="ChunkSizer"/> says so.
/// </summary>
internal sealed class ChunkedStream(byte[] data, ChunkSizer sizer) : Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => data.Length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var count = (int)Math.Min(Math.Min(buffer.Length, data.Length - _position), (long)sizer.Next());
        data.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var count = Read(buffer.Span);
        return sizer.CompletesAsynchronously ? Yield(count) : ValueTask.FromResult(count);
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    // The caller awaits the read: its continuation runs on another thread, after the data is copied
    private static async ValueTask<int> Yield(int count)
    {
        await Task.Yield();
        return count;
    }
}
