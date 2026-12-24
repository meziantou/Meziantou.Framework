namespace Meziantou.Framework.HttpArchive.Fuzz;

/// <summary>A stream that returns at most a given number of bytes at a time, so that the values are split between the reads.</summary>
internal sealed class ChunkedStream(byte[] data, int chunkSize) : MemoryStream(data, writable: false)
{
    public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, chunkSize));

    public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, chunkSize)]);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, chunkSize)], cancellationToken);
}
