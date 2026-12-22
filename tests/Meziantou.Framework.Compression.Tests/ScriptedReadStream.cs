namespace Meziantou.Framework.Compression.Tests;

/// <summary>A read-only stream over an array, whose reads behave as the ones of a connection: small, asynchronous only, without an end, or failing.</summary>
internal sealed class ScriptedReadStream(byte[] data) : Stream
{
    private int _position;

    /// <summary>Gets or sets the maximum number of bytes that a read returns.</summary>
    public int ChunkSize { get; set; } = int.MaxValue;

    /// <summary>Gets or sets a value indicating whether the synchronous reads throw.</summary>
    public bool AsyncOnly { get; set; }

    /// <summary>Gets or sets a value indicating whether a read after the data waits forever (asynchronous), or throws (synchronous).</summary>
    public bool StaysOpen { get; set; }

    /// <summary>Gets or sets the action to run before each read, which receives the 0-based index of the read.</summary>
    public Action<int>? OnRead { get; set; }

    public int ReadCount { get; private set; }

    public bool Seekable { get; set; }

    public override bool CanRead => true;

    public override bool CanSeek => Seekable;

    public override bool CanWrite => false;

    public override long Length => Seekable ? data.Length : throw new NotSupportedException();

    public override long Position
    {
        get => Seekable ? _position : throw new NotSupportedException();
        set => _position = Seekable ? (int)value : throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (AsyncOnly)
            throw new InvalidOperationException("Synchronous operations are disallowed.");

        OnRead?.Invoke(ReadCount++);
        if (StaysOpen && _position == data.Length)
            throw new InvalidOperationException("The read would wait forever.");

        return ReadData(buffer);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        OnRead?.Invoke(ReadCount++);
        if (StaysOpen && _position == data.Length)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return ReadData(buffer.Span);
    }

    private int ReadData(Span<byte> buffer)
    {
        var count = Math.Min(Math.Min(buffer.Length, ChunkSize), data.Length - _position);
        data.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Reads the stream to its end asynchronously, and reads again after the exceptions of the type <typeparamref name="T"/>.</summary>
    public static async Task<byte[]> ReadAllAsync<T>(Stream stream, int readSize, CancellationToken cancellationToken)
        where T : Exception
    {
        using var output = new MemoryStream();
        var buffer = new byte[readSize];
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, cancellationToken);
            }
            catch (T)
            {
                continue;
            }

            if (read == 0)
                return output.ToArray();

            output.Write(buffer, 0, read);
        }
    }
}
