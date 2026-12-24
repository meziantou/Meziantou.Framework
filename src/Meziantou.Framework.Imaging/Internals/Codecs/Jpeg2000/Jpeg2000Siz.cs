namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The SIZ marker segment (T.800, A.5.1): the reference grid, the image area and the tile grid on it, and the components.
/// Coordinates of the reference grid are 32-bit unsigned values and are held in <see cref="long"/>.
/// </summary>
internal sealed class Jpeg2000Siz
{
    public Jpeg2000Siz(int capabilities, long xSize, long ySize, long xOffset, long yOffset, long tileWidth, long tileHeight, long tileXOffset, long tileYOffset, Jpeg2000ComponentSize[] components)
    {
        Capabilities = capabilities;
        XSize = xSize;
        YSize = ySize;
        XOffset = xOffset;
        YOffset = yOffset;
        TileWidth = tileWidth;
        TileHeight = tileHeight;
        TileXOffset = tileXOffset;
        TileYOffset = tileYOffset;
        Components = components;
        TilesAcross = CeilingDivide(xSize - tileXOffset, tileWidth);
        TilesDown = CeilingDivide(ySize - tileYOffset, tileHeight);
    }

    /// <summary>Gets the Rsiz field: the capabilities a decoder needs.</summary>
    public int Capabilities { get; }

    /// <summary>Gets the width of the reference grid (Xsiz).</summary>
    public long XSize { get; }

    /// <summary>Gets the height of the reference grid (Ysiz).</summary>
    public long YSize { get; }

    /// <summary>Gets the horizontal offset of the image area on the reference grid (XOsiz).</summary>
    public long XOffset { get; }

    /// <summary>Gets the vertical offset of the image area on the reference grid (YOsiz).</summary>
    public long YOffset { get; }

    /// <summary>Gets the width of a tile on the reference grid (XTsiz).</summary>
    public long TileWidth { get; }

    /// <summary>Gets the height of a tile on the reference grid (YTsiz).</summary>
    public long TileHeight { get; }

    /// <summary>Gets the horizontal offset of the first tile on the reference grid (XTOsiz).</summary>
    public long TileXOffset { get; }

    /// <summary>Gets the vertical offset of the first tile on the reference grid (YTOsiz).</summary>
    public long TileYOffset { get; }

    public Jpeg2000ComponentSize[] Components { get; }

    /// <summary>Gets the width of the image area on the reference grid.</summary>
    public long Width => XSize - XOffset;

    /// <summary>Gets the height of the image area on the reference grid.</summary>
    public long Height => YSize - YOffset;

    /// <summary>Gets the number of tiles in a row of the tile grid (equation B-5).</summary>
    public long TilesAcross { get; }

    /// <summary>Gets the number of rows of the tile grid (equation B-5).</summary>
    public long TilesDown { get; }

    /// <summary>Gets the number of tiles. It is only meaningful once the grid was checked to hold at most <see cref="Jpeg2000Format.MaxTileCount"/> tiles.</summary>
    public int TileCount => (int)(TilesAcross * TilesDown);

    /// <summary>Gets the area of a tile on the reference grid, clipped to the image area (equations B-7 to B-10).</summary>
    public void GetTileBounds(int tileIndex, out long x0, out long y0, out long x1, out long y1)
    {
        var p = tileIndex % TilesAcross;
        var q = tileIndex / TilesAcross;
        x0 = Math.Max(TileXOffset + (p * TileWidth), XOffset);
        y0 = Math.Max(TileYOffset + (q * TileHeight), YOffset);
        x1 = Math.Min(TileXOffset + ((p + 1) * TileWidth), XSize);
        y1 = Math.Min(TileYOffset + ((q + 1) * TileHeight), YSize);
    }

    /// <summary>
    /// Gets the samples of a component that the pixels of an area of the image take, whatever the tiles that hold them: the
    /// pixel at the column <c>x</c> of the reference grid takes the sample <c>floor(x / XRsiz)</c>, or the first one of the
    /// component when that one is before it; likewise for the rows.
    /// </summary>
    /// <param name="component">The index of the component.</param>
    /// <param name="reduction">The number of resolution levels the decoder discards.</param>
    /// <param name="window">The area of the reference grid, at the decoded resolution.</param>
    /// <returns>The area of the samples, at the decoded resolution: empty when the component has no sample.</returns>
    public Jpeg2000Area GetSampleWindow(int component, int reduction, Jpeg2000Area window)
    {
        var size = Components[component];
        var image = GetComponentArea(component, reduction);
        if (image.IsEmpty || window.IsEmpty)
            return default;

        return new Jpeg2000Area(
            Math.Clamp(window.X0 / size.XSubsampling, image.X0, image.X1 - 1),
            Math.Clamp(window.Y0 / size.YSubsampling, image.Y0, image.Y1 - 1),
            Math.Clamp((window.X1 - 1) / size.XSubsampling, image.X0, image.X1 - 1) + 1,
            Math.Clamp((window.Y1 - 1) / size.YSubsampling, image.Y0, image.Y1 - 1) + 1);
    }

    /// <summary>Gets the area of a component of the image (equation B-2), at a decoded resolution.</summary>
    public Jpeg2000Area GetComponentArea(int component, int reduction)
    {
        var size = Components[component];
        return new Jpeg2000Area(CeilingDivide(XOffset, size.XSubsampling), CeilingDivide(YOffset, size.YSubsampling), CeilingDivide(XSize, size.XSubsampling), CeilingDivide(YSize, size.YSubsampling)).Reduce(reduction);
    }

    /// <summary>Returns the smallest integer that is not less than <paramref name="value"/> / <paramref name="divisor"/>, for non-negative values.</summary>
    public static long CeilingDivide(long value, long divisor) => (value + divisor - 1) / divisor;
}
