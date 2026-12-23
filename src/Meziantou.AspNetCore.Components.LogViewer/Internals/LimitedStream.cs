namespace Meziantou.AspNetCore.Components.Internals;

/// <summary>A stream that keeps the first bytes it receives, and stops the writer once it has too many of them.</summary>
internal sealed class LimitedStream(int maxLength) : Stream
{
    private readonly MemoryStream _content = new();

    /// <summary>Gets a value indicating whether some bytes were not kept.</summary>
    public bool IsFull { get; private set; }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Gets the content, read as UTF-8.</summary>
    public string GetText() => Encoding.UTF8.GetString(_content.GetBuffer(), 0, (int)_content.Length);

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        var remaining = maxLength - (int)_content.Length;
        if (buffer.Length <= remaining)
        {
            _content.Write(buffer);
            return;
        }

        _content.Write(buffer[..remaining]);
        IsFull = true;
        throw new IOException("The content is too long");
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _content.Dispose();
        }

        base.Dispose(disposing);
    }
}
