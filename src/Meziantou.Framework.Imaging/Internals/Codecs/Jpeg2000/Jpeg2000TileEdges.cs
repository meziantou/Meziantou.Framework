using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The pixels of a tile that need a sub-sampled chrominance of another tile: <see cref="Jpeg2000RowWriter"/> keeps the
/// samples of their channels as the tiles are decoded, in any order, and writes the pixels once every tile is decoded.
/// </summary>
/// <remarks>
/// A tile that starts at the column <c>x0</c> of the reference grid holds the samples of a component from the column
/// <c>ceil(x0 / XRsiz)</c> (T.800, equation B-12), while its first pixel takes the sample <c>floor(x0 / XRsiz)</c>. When
/// <c>x0</c> is not a multiple of XRsiz, its first columns thus take a sample that a tile before it holds, and every column
/// does when the tile is too narrow to hold one. It is the same for the rows. These columns and these rows are the edges of
/// the tile; a reduced decode has some at tile sizes that have none at full size (a tile of 1000 columns is 125 columns wide
/// at 1/8). Most images have none, and then nothing is allocated.
/// </remarks>
internal sealed class Jpeg2000TileEdges : IDisposable
{
    private readonly Jpeg2000Area _window;
    private Av1PooledArray<ushort>? _columnSamples;
    private Av1PooledArray<ushort>? _rowSamples;

    private Jpeg2000TileEdges(Jpeg2000Area window, Run[] columns, Run[] rows)
    {
        _window = window;
        Columns = columns;
        Rows = rows;
        ColumnCount = GetCount(columns);
        RowCount = GetCount(rows);
    }

    /// <summary>Gets the edge columns, from left to right.</summary>
    public Run[] Columns { get; }

    /// <summary>Gets the edge rows, from top to bottom.</summary>
    public Run[] Rows { get; }

    /// <summary>Gets the number of columns of <see cref="Columns"/>.</summary>
    public int ColumnCount { get; }

    /// <summary>Gets the number of rows of <see cref="Rows"/>.</summary>
    public int RowCount { get; }

    /// <summary>Finds the edges of the tiles of an image in an area of it.</summary>
    /// <param name="scope">The allocation scope.</param>
    /// <param name="siz">The image and tile size.</param>
    /// <param name="reduction">The number of resolution levels the decoder discards.</param>
    /// <param name="window">The area of the reference grid, at the decoded resolution, that the frame holds.</param>
    /// <param name="channels">The channels of the image.</param>
    /// <returns>The edges, or <see langword="null"/> when every tile holds the samples of its pixels.</returns>
    /// <exception cref="ImageResourceLimitException">The samples exceed the live-allocation limit.</exception>
    public static Jpeg2000TileEdges? Create(AllocationScope scope, Jpeg2000Siz siz, int reduction, Jpeg2000Area window, Jpeg2000Channel[] channels)
    {
        if (siz.TileCount == 1)
            return null;

        var components = channels.Select(channel => siz.Components[channel.Component]).ToArray();
        var columns = GetRuns(siz.TileXOffset, siz.TileWidth, siz.TilesAcross, siz.XOffset, siz.XSize, reduction, window.X0, window.X1, [.. components.Select(component => component.XSubsampling).Distinct()]);
        var rows = GetRuns(siz.TileYOffset, siz.TileHeight, siz.TilesDown, siz.YOffset, siz.YSize, reduction, window.Y0, window.Y1, [.. components.Select(component => component.YSubsampling).Distinct()]);
        if (columns.Length == 0 && rows.Length == 0)
            return null;

        var edges = new Jpeg2000TileEdges(window, columns, rows);
        try
        {
            edges._columnSamples = Av1PooledArray<ushort>.Rent(scope, checked(channels.Length * (window.Y1 - window.Y0) * edges.ColumnCount));
            edges._rowSamples = Av1PooledArray<ushort>.Rent(scope, checked(channels.Length * (window.X1 - window.X0) * edges.RowCount));
            return edges;
        }
        catch
        {
            edges.Dispose();
            throw;
        }
    }

    /// <summary>Gets the samples of a channel for the edge columns of a row of the image: <see cref="ColumnCount"/> samples.</summary>
    /// <param name="channel">The index of the channel.</param>
    /// <param name="y">The row, on the reference grid.</param>
    public Span<ushort> GetColumnSamples(int channel, long y)
        => _columnSamples!.Span.Slice((int)((((channel * (_window.Y1 - _window.Y0)) + y - _window.Y0)) * ColumnCount), ColumnCount);

    /// <summary>Gets the samples of a channel for an edge row, one per column of the window.</summary>
    /// <param name="channel">The index of the channel.</param>
    /// <param name="row">The index of the row among the edge rows (<see cref="Run.Offset"/>).</param>
    public Span<ushort> GetRowSamples(int channel, int row)
    {
        var width = (int)(_window.X1 - _window.X0);
        return _rowSamples!.Span.Slice(((channel * RowCount) + row) * width, width);
    }

    public void Dispose()
    {
        _columnSamples?.Dispose();
        _columnSamples = null;
        _rowSamples?.Dispose();
        _rowSamples = null;
    }

    /// <summary>Gets the edges of the tiles in one direction: the first pixels of each tile that take a sample the tile does not hold.</summary>
    /// <param name="tileOffset">The offset of the first tile (XTOsiz).</param>
    /// <param name="tileSize">The size of a tile (XTsiz).</param>
    /// <param name="tileCount">The number of tiles.</param>
    /// <param name="imageStart">The offset of the image area (XOsiz).</param>
    /// <param name="imageEnd">The end of the image area (Xsiz).</param>
    /// <param name="reduction">The number of resolution levels the decoder discards.</param>
    /// <param name="windowStart">The start of the window, at the decoded resolution.</param>
    /// <param name="windowEnd">The end of the window.</param>
    /// <param name="subsamplings">The sub-samplings of the channels (XRsiz).</param>
    internal static Run[] GetRuns(long tileOffset, long tileSize, long tileCount, long imageStart, long imageEnd, int reduction, long windowStart, long windowEnd, int[] subsamplings)
    {
        if (subsamplings.All(subsampling => subsampling == 1))
            return [];

        var runs = new List<Run>();
        var offset = 0;
        var imageFirst = Jpeg2000TileGeometry.CeilingShift(imageStart, reduction);
        var imageLast = Jpeg2000TileGeometry.CeilingShift(imageEnd, reduction);
        for (var p = 0L; p < tileCount; p++)
        {
            var start = Jpeg2000TileGeometry.CeilingShift(Math.Max(tileOffset + (p * tileSize), imageStart), reduction);
            var end = Jpeg2000TileGeometry.CeilingShift(Math.Min(tileOffset + ((p + 1) * tileSize), imageEnd), reduction);
            if (start >= end || start >= windowEnd || end <= windowStart)
                continue;

            var edgeEnd = start;
            foreach (var subsampling in subsamplings)
            {
                // A component without any sample in the image has none to take from another tile
                var firstSample = Jpeg2000Siz.CeilingDivide(imageFirst, subsampling);
                if (firstSample >= Jpeg2000Siz.CeilingDivide(imageLast, subsampling))
                    continue;

                var tileFirstSample = Jpeg2000Siz.CeilingDivide(start, subsampling);
                if (tileFirstSample >= Jpeg2000Siz.CeilingDivide(end, subsampling))
                {
                    edgeEnd = end;
                }
                else if (Math.Max(start / subsampling, firstSample) < tileFirstSample)
                {
                    edgeEnd = Math.Max(edgeEnd, Math.Min(end, tileFirstSample * subsampling));
                }
            }

            start = Math.Max(start, windowStart);
            edgeEnd = Math.Min(edgeEnd, windowEnd);
            if (start < edgeEnd)
            {
                runs.Add(new Run(start, edgeEnd, offset));
                offset += (int)(edgeEnd - start);
            }
        }

        return [.. runs];
    }

    private static int GetCount(Run[] runs) => runs.Length == 0 ? 0 : runs[^1].Offset + (int)(runs[^1].End - runs[^1].Start);

    /// <summary>Consecutive edge columns, or rows, of a tile.</summary>
    /// <param name="Start">The first one, on the reference grid at the decoded resolution.</param>
    /// <param name="End">The one after the last.</param>
    /// <param name="Offset">The number of edge columns, or rows, before the first one.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Run(long Start, long End, int Offset);
}
