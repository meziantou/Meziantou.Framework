namespace Meziantou.Framework.Hashing.Fuzz;

/// <summary>A stream that returns at most a given number of bytes per read, like a network stream.</summary>
internal sealed class ChunkedStream(byte[] data, int maxLength) : MemoryStream(data)
{
    public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, maxLength)]);
}
