using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Finds the centers near a point among those a locator found so far, without comparing the point with all of them: an image
/// tiled with patterns has one every few pixels. Each center is in a cell of the grid of its radius, the distance at which
/// another detection can be the same pattern.
/// </summary>
internal sealed class CenterGrid
{
    // The cells of the grids: a grid for each power of two of the radius, whose cells are at least as wide as the radius
    private readonly Dictionary<ulong, List<int>> _cells = [];
    private readonly int[] _levelCounts = new int[MaximumLevel + 1];

    // Wider than any image
    private const int MaximumLevel = 31;

    /// <summary>Adds a center.</summary>
    /// <param name="index">The index of the center in the list of the locator.</param>
    /// <param name="x">The column of the center.</param>
    /// <param name="y">The row of the center.</param>
    /// <param name="radius">The largest distance, along each axis, of a point that matches the center.</param>
    public void Add(int index, double x, double y, double radius)
    {
        var level = GetLevel(radius);
        ref var indexes = ref CollectionsMarshal.GetValueRefOrAddDefault(_cells, GetCell(x, y, level), out _);
        indexes ??= [];
        indexes.Add(index);
        _levelCounts[level]++;
    }

    /// <summary>Moves a center, after the detection of the same pattern on another row changed it.</summary>
    public void Move(int index, (double X, double Y, double Radius) previous, (double X, double Y, double Radius) current)
    {
        var level = GetLevel(previous.Radius);
        var from = GetCell(previous.X, previous.Y, level);
        if (from == GetCell(current.X, current.Y, GetLevel(current.Radius)))
            return;

        _cells[from].Remove(index);
        _levelCounts[level]--;
        Add(index, current.X, current.Y, current.Radius);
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
                    if (!_cells.TryGetValue(GetKey(level, column + dx, row + dy), out var indexes))
                        continue;

                    foreach (var index in indexes)
                    {
                        if ((result < 0 || index < result) && matches(index))
                        {
                            result = index;
                        }
                    }
                }
            }
        }

        return result;
    }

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
