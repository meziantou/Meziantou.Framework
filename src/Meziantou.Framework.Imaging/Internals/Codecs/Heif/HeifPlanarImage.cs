namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The decoded planes of an image of the HEIF family, at their output size: what a codec hands to
/// <see cref="HeifFrameWriter"/>, which converts them to pixels.
/// </summary>
internal abstract class HeifPlanarImage : IDisposable
{
    /// <summary>Gets the sample format and the color description of the bitstream of the image.</summary>
    public abstract HeifBitstreamFormat Format { get; }

    /// <summary>Gets the number of luma samples of a row.</summary>
    public abstract int Width { get; }

    /// <summary>Gets the number of luma rows.</summary>
    public abstract int Height { get; }

    public int PlaneCount => Format.PlaneCount;

    public abstract Av1Plane GetPlane(int plane);

    /// <summary>Gets the row <paramref name="y"/> of a plane, whose rows are numbered from the top of the image.</summary>
    /// <param name="plane">The plane: 0 for luma or the alpha samples, 1 and 2 for chroma.</param>
    /// <param name="y">The row, in samples of the plane.</param>
    /// <returns>The samples of the row: at least the width of the plane.</returns>
    public virtual Span<ushort> GetRow(int plane, int y) => GetPlane(plane).GetRow(y);

    /// <summary>
    /// Gets the number of rows, of the width of the image, that a worker needs to read the planes at the same time as other ones
    /// (<see cref="CreateWorkerView"/>): 0 when <see cref="GetRow"/> is thread-safe.
    /// </summary>
    public virtual int WorkerRowCount => 0;

    /// <summary>Gets the planes for one worker, whose rows are read in <paramref name="rows"/>, from the index <paramref name="start"/>.</summary>
    public virtual HeifPlanarImage CreateWorkerView(Av1PooledArray<ushort> rows, int start) => this;

    /// <summary>Returns whether tiles of this size can be copied from one place of the planes to another: no sample belongs to two tiles.</summary>
    /// <param name="image">The grid.</param>
    public static bool CanCopyTiles(HeifCodedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.TileSize.Width % (1 << image.SubsamplingX) is 0 && image.TileSize.Height % (1 << image.SubsamplingY) is 0;
    }

    /// <summary>Copies the samples of a tile to another tile (<see cref="CanCopyTiles"/>), at positions in luma samples.</summary>
    /// <param name="fromX">The column of the first sample of the tile to copy.</param>
    /// <param name="fromY">The row of the first sample of the tile to copy.</param>
    /// <param name="toX">The column of the first sample of the tile that receives the samples.</param>
    /// <param name="toY">The row of the first sample of the tile that receives the samples.</param>
    /// <param name="size">The size of the tiles.</param>
    public void CopyTile(int fromX, int fromY, int toX, int toY, Size size)
    {
        for (var plane = 0; plane < PlaneCount; plane++)
        {
            var subX = plane > 0 ? Format.SubsamplingX : 0;
            var subY = plane > 0 ? Format.SubsamplingY : 0;
            var width = size.Width >> subX;
            for (var row = 0; row < size.Height >> subY; row++)
            {
                GetRow(plane, (fromY >> subY) + row).Slice(fromX >> subX, width).CopyTo(GetRow(plane, (toY >> subY) + row)[(toX >> subX)..]);
            }
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected abstract void Dispose(bool disposing);
}
