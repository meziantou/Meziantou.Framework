namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The planes of a grid that is converted one row of tiles at a time, read in the decoded pictures of the tiles: only the
/// last rows of a row of tiles are copied, for the conversion of the first rows of the next one. The rows of the image are
/// gathered from the tiles when they are read (<see cref="GetRow"/>).
/// </summary>
internal sealed class HeicTileRowImage : HeifPlanarImage
{
    /// <summary>The rows of each plane that are kept from the row of tiles above.</summary>
    public const int Overlap = 2;

    // The conversion of a row reads one luma row and two consecutive rows of each chroma plane
    private const int GatheredRows = 5;

    private readonly HevcPicture?[] _pictures;
    private readonly Size _tileSize;
    private readonly Av1PooledArray<ushort> _rows;
    private readonly View _view;
    private int _top;

    private HeicTileRowImage(in HeifBitstreamFormat format, int columns, int rows, Size tileSize, Av1PooledArray<ushort> storage)
    {
        Format = format;
        Width = columns * tileSize.Width;
        Height = rows * tileSize.Height;
        _tileSize = tileSize;
        _pictures = new HevcPicture?[columns];
        _rows = storage;
        _view = new View(this, storage, start: 0);
    }

    public override HeifBitstreamFormat Format { get; }

    public override int Width { get; }

    public override int Height { get; }

    public override int WorkerRowCount => GatheredRows;

    /// <summary>Creates the planes of a grid, without any tile, and rents the rows that they keep.</summary>
    /// <exception cref="ImageResourceLimitException">The rows exceed the live-allocation limit.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The rows are kept by the image, which disposes them.")]
    public static HeicTileRowImage Create(AllocationScope scope, in HeifBitstreamFormat format, int columns, int rows, Size tileSize)
    {
        var storage = Av1PooledArray<ushort>.Rent(scope, (long)columns * tileSize.Width * (GatheredRows + (format.PlaneCount * Overlap)), clear: true);
        return new HeicTileRowImage(format, columns, rows, tileSize, storage);
    }

    /// <summary>Moves to the row of tiles whose first luma row is <paramref name="top"/>, which has no tile yet.</summary>
    public void BeginTileRow(int top)
    {
        _top = top;
        _view.Reset();
    }

    /// <summary>Takes the ownership of the picture of a tile.</summary>
    public void SetTile(int column, HevcPicture picture)
    {
        _pictures[column]?.Release();
        _pictures[column] = picture;
    }

    /// <summary>Gives the picture of a tile to another tile of the row.</summary>
    public void CopyTile(int from, int to)
    {
        var picture = _pictures[from] ?? throw new InvalidOperationException("The tile is not decoded.");
        picture.AddReference();
        SetTile(to, picture);
    }

    /// <summary>Keeps the last rows of the row of tiles, and releases its pictures.</summary>
    public void EndTileRow()
    {
        for (var plane = 0; plane < PlaneCount; plane++)
        {
            var tileHeight = GetTileHeight(plane);
            for (var row = 0; row < Overlap; row++)
            {
                Gather(plane, tileHeight - Overlap + row, GetKeptRow(plane, row));
            }
        }

        ReleasePictures();
    }

    public override Av1Plane GetPlane(int plane) => throw new NotSupportedException("The samples of the tiles are not in one plane.");

    public override Span<ushort> GetRow(int plane, int y) => _view.GetRow(plane, y);

    public override HeifPlanarImage CreateWorkerView(Av1PooledArray<ushort> rows, int start) => new View(this, rows, start);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleasePictures();
            _view.Dispose();
            _rows.Dispose();
        }
    }

    private void ReleasePictures()
    {
        for (var i = 0; i < _pictures.Length; i++)
        {
            _pictures[i]?.Release();
            _pictures[i] = null;
        }
    }

    private int GetTileHeight(int plane)
    {
        var subY = plane > 0 ? Format.SubsamplingY : 0;
        return (_tileSize.Height + subY) >> subY;
    }

    private Span<ushort> GetKeptRow(int plane, int row) => _rows.Span.Slice((GatheredRows + (plane * Overlap) + row) * Width, Width);

    // Copies a row of a plane, numbered from the first row of the tiles
    private void Gather(int plane, int row, Span<ushort> destination)
    {
        var subX = plane > 0 ? Format.SubsamplingX : 0;
        var subY = plane > 0 ? Format.SubsamplingY : 0;
        var width = (_tileSize.Width + subX) >> subX;
        for (var column = 0; column < _pictures.Length; column++)
        {
            var picture = _pictures[column] ?? throw new InvalidOperationException("The tile is not decoded.");
            var source = picture.GetPlane(plane);
            var sps = picture.Sps;
            source.Samples.Slice((((sps.OutputTop >> subY) + row) * source.Stride) + (sps.OutputLeft >> subX), width).CopyTo(destination[((column * _tileSize.Width) >> subX)..]);
        }
    }

    // The rows that a worker reads: the last ones that were gathered are kept, since two luma rows read the same chroma rows
    private sealed class View(HeicTileRowImage image, Av1PooledArray<ushort> storage, int start) : HeifPlanarImage
    {
        private readonly int[] _gathered = [-1, -1, -1, -1, -1];

        public override HeifBitstreamFormat Format => image.Format;

        public override int Width => image.Width;

        public override int Height => image.Height;

        public void Reset() => Array.Fill(_gathered, -1);

        public override Av1Plane GetPlane(int plane) => image.GetPlane(plane);

        public override Span<ushort> GetRow(int plane, int y)
        {
            var row = y - (image._top >> (plane > 0 ? image.Format.SubsamplingY : 0));
            if (row < 0)
                return image.GetKeptRow(plane, Overlap + row);

            var slot = plane is 0 ? 0 : (2 * plane) - 1 + (y & 1);
            var destination = storage.Span.Slice(start + (slot * image.Width), image.Width);
            if (_gathered[slot] != y)
            {
                image.Gather(plane, row, destination);
                _gathered[slot] = y;
            }

            return destination;
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
