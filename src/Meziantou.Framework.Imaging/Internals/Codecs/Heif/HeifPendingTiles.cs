namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The decoded tiles of a grid whose samples are not in the planes of the image yet: they are copied at once by several
/// workers, then released. The tiles do not share any sample.
/// </summary>
/// <typeparam name="T">The decoded tiles.</typeparam>
internal sealed class HeifPendingTiles<T> : IDisposable
{
    // The tiles that are copied at once: enough of them to share the copy, and few enough for their memory
    private const int MaxTiles = 4;

    private readonly HeifGridWorkers? _workers;
    private readonly Action<T, int, int> _copy;
    private readonly Action<T> _release;
    private readonly List<(T Tile, int X, int Y)> _tiles = [];

    /// <summary>Creates the list of the tiles of a grid.</summary>
    /// <param name="workers">The workers of the grid, or <see langword="null"/> to copy each tile on its own.</param>
    /// <param name="copy">Copies a tile to the planes, at a position in luma samples.</param>
    /// <param name="release">Releases a tile.</param>
    public HeifPendingTiles(HeifGridWorkers? workers, Action<T, int, int> copy, Action<T> release)
    {
        _workers = workers;
        _copy = copy;
        _release = release;
        workers?.CopyPendingTiles = Copy;
    }

    /// <summary>Takes the ownership of a tile, to copy at a position in luma samples. The planes that receive it exist.</summary>
    public void Add(T tile, int x, int y)
    {
        _tiles.Add((tile, x, y));
        if (_workers is null or { IsSequential: true } || _tiles.Count == MaxTiles)
        {
            Copy();
        }
    }

    /// <summary>Copies the tiles to the planes, and releases them.</summary>
    public void Copy()
    {
        if (_workers is null || _tiles.Count <= 1)
        {
            foreach (var (tile, x, y) in _tiles)
            {
                _copy(tile, x, y);
            }
        }
        else
        {
            _workers.RunInItemOrder(_tiles.Count, _workers.MaxDegreeOfParallelism, (k, _) => _copy(_tiles[k].Tile, _tiles[k].X, _tiles[k].Y));
        }

        Dispose();
    }

    public void Dispose()
    {
        foreach (var (tile, _, _) in _tiles)
        {
            _release(tile);
        }

        _tiles.Clear();
    }
}
