namespace Meziantou.Framework.Bencode.Tests;

/// <summary>A write-only stream that only keeps the length of what is written to it.</summary>
internal sealed class CountingStream(bool isAsynchronous = false) : Stream
{
    public long TotalLength { get; private set; }

    public int MaxWriteLength { get; private set; }

    public Action? OnWrite { get; init; }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (isAsynchronous)
        {
            await Task.Yield();
        }

        TotalLength += buffer.Length;
        MaxWriteLength = Math.Max(MaxWriteLength, buffer.Length);
        OnWrite?.Invoke();
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Flush() => throw new NotSupportedException();
}
