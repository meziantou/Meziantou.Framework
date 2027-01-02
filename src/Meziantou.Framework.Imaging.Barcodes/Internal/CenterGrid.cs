using System.Numerics;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Finds the centers near a point among those a locator found so far, without comparing the point with all of them: an image
/// tiled with patterns has one every few pixels. Each center is in a cell of the grid of its radius, the distance at which
/// another detection can be the same pattern.
/// </summary>
internal sealed class CenterGrid
{
    // The cells of the grids: a grid for each power of two of the radius, whose cells are at least as wide as the radius. They
    // are in a hash table: a bucket is the index of its first center plus one, or 0, and each center gives the next one of its
    // bucket. A photograph has thousands of centers, most of them alone in their cell: no object is created for a cell.
    private int[] _buckets = new int[InitialCapacity];
    private int[] _next = new int[InitialCapacity];
    private ulong[] _centerCells = new ulong[InitialCapacity];
    private readonly int[] _levelCounts = new int[MaximumLevel + 1];

    // A power of two, as the length of the buckets always is
    private const int InitialCapacity = 64;

    // Wider than any image
    private const int MaximumLevel = 31;

    /// <summary>Adds a center.</summary>
    /// <param name="index">The index of the center in the list of the locator: the number of centers already added.</param>
    /// <param name="x">The column of the center.</param>
    /// <param name="y">The row of the center.</param>
    /// <param name="radius">The largest distance, along each axis, of a point that matches the center.</param>
    public void Add(int index, double x, double y, double radius)
    {
        if (index >= _next.Length)
        {
            Grow(index);
        }

        var level = GetLevel(radius);
        Link(index, GetCell(x, y, level));
        _levelCounts[level]++;
    }

    /// <summary>Moves a center, after the detection of the same pattern on another row changed it.</summary>
    public void Move(int index, (double X, double Y, double Radius) previous, (double X, double Y, double Radius) current)
    {
        var level = GetLevel(previous.Radius);
        var newLevel = GetLevel(current.Radius);
        var from = GetCell(previous.X, previous.Y, level);
        var to = GetCell(current.X, current.Y, newLevel);
        if (from == to)
            return;

        // The link to the center, from its bucket or from the previous center of the bucket
        ref var link = ref _buckets[GetBucket(from)];
        while (link != index + 1)
        {
            link = ref _next[link - 1];
        }

        link = _next[index];
        Link(index, to);
        _levelCounts[level]--;
        _levelCounts[newLevel]++;
    }

    /// <summary>
    /// Finds the first center, in the order of the list of the locator, that matches a point, or -1. Only the centers whose
    /// radius reaches the point are tested.
    /// </summary>
    public int FindFirst(double x, double y, Func<int, bool> matches)
    {
        var result = -1;
        for (var level = 0; level <= MaximumLevel; level++)
        {
            if (_levelCounts[level] is 0)
                continue;

            var size = GetCellSize(level);
            var column = (int)Math.Floor(x / size);
            var row = (int)Math.Floor(y / size);
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    var cell = GetKey(level, column + dx, row + dy);
                    for (var index = _buckets[GetBucket(cell)] - 1; index >= 0; index = _next[index] - 1)
                    {
                        if (_centerCells[index] == cell && (result < 0 || index < result) && matches(index))
                        {
                            result = index;
                        }
                    }
                }
            }
        }

        return result;
    }

    private void Link(int index, ulong cell)
    {
        ref var bucket = ref _buckets[GetBucket(cell)];
        _centerCells[index] = cell;
        _next[index] = bucket;
        bucket = index + 1;
    }

    private void Grow(int count)
    {
        var capacity = 2 * _next.Length;
        Array.Resize(ref _next, capacity);
        Array.Resize(ref _centerCells, capacity);
        _buckets = new int[capacity];
        for (var index = 0; index < count; index++)
        {
            Link(index, _centerCells[index]);
        }
    }

    // The highest bits of the product depend on all the bits of the cell
    private int GetBucket(ulong cell) => (int)((cell * 0x9E37_79B9_7F4A_7C15) >> (64 - BitOperations.Log2((uint)_buckets.Length)));

    // The cells of a level are 2^(level + 1) pixels wide, for the radiuses from 2^level (from 0 for the first level)
    private static int GetLevel(double radius) => Math.Min(BitOperations.Log2((uint)Math.Clamp(radius, 1, 1 << 30)), MaximumLevel);

    private static ulong GetCell(double x, double y, int level)
    {
        var size = GetCellSize(level);
        return GetKey(level, (int)Math.Floor(x / size), (int)Math.Floor(y / size));
    }

    private static double GetCellSize(int level) => 2L << level;

    // The cells far apart in an image of more than 2^29 cells on a side share a key: their centers are only tested in vain
    private static ulong GetKey(int level, int column, int row)
    {
        const int CoordinateBits = 29;
        const ulong Mask = (1UL << CoordinateBits) - 1;
        return ((ulong)level << (2 * CoordinateBits)) | (((ulong)column & Mask) << CoordinateBits) | ((ulong)row & Mask);
    }
}
