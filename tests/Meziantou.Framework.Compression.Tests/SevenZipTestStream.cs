namespace Meziantou.Framework.Compression.Tests;

/// <summary>A stream in memory that can fail once, refuse the synchronous reads and writes, and count the bytes written.</summary>
internal sealed class SevenZipTestStream : MemoryStream
{
    /// <summary>Gets or sets the number of writes before the one that fails, or -1.</summary>
    public int WritesBeforeFailure { get; set; } = -1;

    /// <summary>Gets or sets a value indicating whether the writes and the changes of the length also fail after the first failure.</summary>
    public bool KeepsFailing { get; set; }

    public bool FailsOnSetLength { get; set; }

    public bool IsAsyncOnly { get; set; }

    /// <summary>Gets or sets an action called before each asynchronous write.</summary>
    public Action? WritingAsync { get; set; }

    public bool HasFailed { get; private set; }

    public long WrittenLength { get; private set; }

    private void OnWrite(int count, bool isAsync)
    {
        if (IsAsyncOnly && !isAsync)
            throw new InvalidOperationException("Synchronous operations are disallowed.");

        if ((WritesBeforeFailure >= 0 && WritesBeforeFailure-- is 0) || (HasFailed && KeepsFailing))
        {
            HasFailed = true;
            throw new IOException("There is not enough space on the disk");
        }

        WrittenLength += count;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        OnWrite(buffer.Length, isAsync: false);
        WriteCore(buffer);
    }

    public override void WriteByte(byte value) => Write([value]);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        WritingAsync?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        OnWrite(buffer.Length, isAsync: true);
        WriteCore(buffer.Span);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (IsAsyncOnly)
            throw new InvalidOperationException("Synchronous operations are disallowed.");

        return ReadCore(buffer);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        return ReadCore(buffer.Span);
    }

    // The methods of MemoryStream that take a span call the ones that take an array in a derived class
    private void WriteCore(ReadOnlySpan<byte> buffer) => base.Write(buffer.ToArray(), 0, buffer.Length);

    private int ReadCore(Span<byte> buffer)
    {
        var bytes = new byte[buffer.Length];
        var read = base.Read(bytes, 0, bytes.Length);
        bytes.AsSpan(0, read).CopyTo(buffer);
        return read;
    }

    public override void SetLength(long value)
    {
        if (FailsOnSetLength || (HasFailed && KeepsFailing))
            throw new IOException("There is not enough space on the disk");

        base.SetLength(value);
    }
}
