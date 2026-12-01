using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Bencode.Fuzz;

/// <summary>A write-only stream that keeps what is written to it, checks the length of each write, and cancels the operation at a chosen write.</summary>
internal sealed class CheckedWriteStream : Stream
{
    // BencodeStreamEncoder.MaxDirectWriteLength, which is larger than what its buffer holds
    public const int DefaultMaxWriteLength = 64 * 1024;

    private readonly MemoryStream _inner = new();

    /// <summary>Cancels the token when the number of writes reaches <see cref="CancelAtWrite"/>.</summary>
    public CancellationTokenSource? CancellationTokenSource { get; init; }

    public int MaxWriteLength { get; init; } = DefaultMaxWriteLength;

    public int CancelAtWrite { get; init; } = int.MaxValue;

    public int WriteCount { get; private set; }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public byte[] ToArray() => _inner.ToArray();

    // Completes synchronously, so the encoder runs without the thread pool
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        FuzzAssert.False(cancellationToken.IsCancellationRequested, "The encoder wrote after the cancellation");
        FuzzAssert.True(buffer.Length > 0 && buffer.Length <= MaxWriteLength, "A write is empty or larger than the maximum");
        _inner.Write(buffer.Span);
        WriteCount++;
        if (WriteCount == CancelAtWrite)
        {
            CancellationTokenSource?.Cancel();
        }

        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    // The encoders do not flush the stream
    public override void Flush() => throw new NotSupportedException();
}
