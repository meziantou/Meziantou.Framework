namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The stored samples of a DNG raw image (stage 1 before opcode list 1), decoded one row of blocks at a time
/// (<see cref="DngSampleReader"/>). The rows of a strip are expanded by bands from the decoded strip, so a file whose image
/// is one strip does not hold its samples twice.
/// </summary>
internal sealed class DngStoredSource : DngRowSource
{
    private readonly RandomAccessSource _source;
    private readonly TiffPage _page;
    private readonly TiffBlockReader? _reader;
    private int _strip = -1;

    public DngStoredSource(RandomAccessSource source, DngRawDescriptor raw, ImageCodecContext context)
        : base(context, raw.Page.Size.Width, raw.Page.Size.Height, raw.Page.SamplesPerPixel)
    {
        _source = source;
        _page = raw.Page;
        _reader = IsJpegXl ? null : new TiffBlockReader(source, raw.Page);
    }

    private bool IsJpegXl => _page.Compression == TiffFormat.CompressionJpegXl;

    protected override int GetBandEnd(int first)
    {
        var blockEnd = (int)Math.Min(((long)(first / _page.BlockHeight) + 1) * _page.BlockHeight, Height);
        return IsJpegXl || _page.BlocksAcross > 1 ? blockEnd : Math.Min(blockEnd, first + BandRows);
    }

    protected override void Compute(DngPlanes rows)
    {
        var blockRow = rows.FirstRow / _page.BlockHeight;
        if (_reader is null)
        {
            DngSampleReader.ReadJpegXlBlocks(_source, _page, blockRow, rows, Context);
            return;
        }

        var top = blockRow * _page.BlockHeight;
        var visibleRows = Math.Min(_page.BlockHeight, Height - top);
        for (var blockColumn = 0; blockColumn < _page.BlocksAcross; blockColumn++)
        {
            Context.CancellationToken.ThrowIfCancellationRequested();
            var index = (blockRow * _page.BlocksAcross) + blockColumn;
            var block = _strip == index ? _reader.GetLastBlock() : _reader.ReadBlock(index, _page.IsTiled ? _page.BlockHeight : visibleRows);
            _strip = _page.BlocksAcross == 1 ? index : -1;
            var left = blockColumn * _page.BlockWidth;
            var columns = Math.Min(_page.BlockWidth, Width - left);
            for (var y = rows.FirstRow; y < rows.EndRow; y++)
            {
                DngSampleReader.Expand(_page, block.Slice((y - top) * _page.BlockRowLength, _page.BlockRowLength), rows.GetRow(y).Slice(left * Planes, columns * Planes));
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        _reader?.Dispose();
        base.Dispose(disposing);
    }
}
