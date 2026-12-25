namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>The operations of the streams of the files that .NET streams do not have.</summary>
internal static class WasiStreams
{
    /// <summary>Writes the bytes of a file to the disk (<c>fsync</c>) when the stream is a file of the disk that can be written, else flushes the stream.</summary>
    public static void FlushToDisk(Stream stream)
    {
        switch (stream)
        {
            case FileStream file:
                if (file.CanWrite)
                {
                    file.Flush(flushToDisk: true);
                }

                break;

            case QuotaFileStream file:
                FlushToDisk(file.InnerStream);
                break;

            default:
                stream.Flush();
                break;
        }
    }
}

/// <summary>The number of bytes that the standard output and the standard error of a module can still receive (see <see cref="WasiOptions.MaxOutputSize"/>).</summary>
internal sealed class WasiOutputLimit(long maximum)
{
    /// <summary>Returns the limit of the outputs of the options, or null when they have none.</summary>
    public static WasiOutputLimit? Create(WasiOptions options) => options.MaxOutputSize == long.MaxValue ? null : new WasiOutputLimit(options.MaxOutputSize);

    private long _remaining = maximum;

    /// <summary>Returns the number of bytes that can be written, at most <paramref name="count"/>, and counts them.</summary>
    /// <exception cref="WasiException">The limit is reached (<see cref="WasiErrno.NoSpace"/>).</exception>
    public int Take(int count)
    {
        if (count == 0)
            return 0;

        // The background copies of a component can write the output and the error at the same time
        while (true)
        {
            var remaining = Interlocked.Read(ref _remaining);
            if (remaining <= 0)
                throw new WasiException(WasiErrno.NoSpace);

            var taken = (int)Math.Min(count, remaining);
            if (Interlocked.CompareExchange(ref _remaining, remaining - taken, remaining) == remaining)
                return taken;
        }
    }
}

/// <summary>The standard output or the standard error of a module, whose number of bytes is limited. The stream of the host is not closed.</summary>
internal sealed class WasiLimitedOutputStream(Stream stream, WasiOutputLimit limit) : Stream
{
    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => stream.CanWrite;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Limits the number of bytes of <paramref name="stream"/>, or returns it when there is no limit. A null stream discards the bytes, which use no space: it has no limit.</summary>
    public static Stream? Create(Stream? stream, WasiOutputLimit? limit) => stream is null || limit is null ? stream : new WasiLimitedOutputStream(stream, limit);

    /// <summary>Writes the bytes that the limit allows, and returns their number.</summary>
    public int WriteSome(ReadOnlySpan<byte> buffer)
    {
        var count = limit.Take(buffer.Length);
        stream.Write(buffer[..count]);
        return count;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            buffer = buffer[WriteSome(buffer)..];
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Flush() => stream.Flush();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
