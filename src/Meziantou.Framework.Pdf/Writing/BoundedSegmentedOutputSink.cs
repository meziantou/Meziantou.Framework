using Meziantou.Framework.Pdf.Parsing;

namespace Meziantou.Framework.Pdf.Writing;

/// <summary>
/// Keeps the bytes as a <see cref="SegmentedOutputSink"/> does while the blocks it keeps in memory are smaller than a
/// limit. Above it, the blocks are released and the next ones are ignored: the writer then only counts the bytes.
/// </summary>
internal sealed class BoundedSegmentedOutputSink(long maxLength) : PdfOutputSink
{
    private long _allocated;

    /// <summary>Gets the bytes, or <see langword="null"/> when they are larger than the limit.</summary>
    public SegmentedOutputSink? Segments { get; private set; } = new();

    public override bool KeepsInputs => Segments is null or { KeepsInputs: true };

    public override byte[] Flush(byte[] buffer, int count)
    {
        Allocate(count);
        return Segments?.Flush(buffer, count) ?? buffer;
    }

    public override void Write(ReadOnlySpan<byte> data)
    {
        Allocate(data.Length);
        Segments?.Write(data);
    }

    public override void Write(ReadOnlyMemory<byte> data, bool isImmutable)
    {
        Allocate(data.Length);
        Segments?.Write(data, isImmutable);
    }

    public override void Write(PdfInput input, long offset, long length) => Segments?.Write(input, offset, length);

    private void Allocate(long count)
    {
        _allocated += count;
        if (_allocated > maxLength)
        {
            Segments = null;
        }
    }
}
