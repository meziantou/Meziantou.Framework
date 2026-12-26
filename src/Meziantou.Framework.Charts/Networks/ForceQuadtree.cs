using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Charts;

/// <summary>A quadtree of the nodes of a network, for the Barnes–Hut approximation: each cell knows the number of its nodes and their center, so a far cell counts as a single node.</summary>
internal sealed class ForceQuadtree
{
    // Nodes closer than the extent divided by 2^MaxDepth stay in the same leaf: coincident nodes can never be separated
    private const int MaxDepth = 40;

    // The square of the Barnes–Hut theta, which is 0.9: the nodes of a cell narrower than theta times its distance count as a single one
    private const double Theta2 = 0.81;

    private Cell[] _cells;
    private int _count;
    private OrderedCell[] _orderedCells = [];
    private int _orderedCount;

    public ForceQuadtree(int nodeCount)
    {
        _cells = new Cell[Math.Max(16, nodeCount * 2)];
        NextNodes = new int[nodeCount];
    }

    /// <summary>The cells that have nodes, each one before its children, which are in order.</summary>
    public ReadOnlySpan<OrderedCell> OrderedCells => _orderedCells.AsSpan(0, _orderedCount);

    /// <summary>The next node of the leaf of each node, or -1.</summary>
    public int[] NextNodes { get; }

    /// <summary>Builds the tree of the nodes, or returns <see langword="false"/> when their positions are out of the range of <see cref="double"/>.</summary>
    /// <param name="x">The x coordinates of the nodes.</param>
    /// <param name="y">The y coordinates of the nodes.</param>
    /// <param name="strength">The strength of the force of a node.</param>
    public bool Build(double[] x, double[] y, double strength)
    {
        var (minX, maxX, minY, maxY) = (double.PositiveInfinity, double.NegativeInfinity, double.PositiveInfinity, double.NegativeInfinity);
        for (var i = 0; i < x.Length; i++)
        {
            minX = Math.Min(minX, x[i]);
            maxX = Math.Max(maxX, x[i]);
            minY = Math.Min(minY, y[i]);
            maxY = Math.Max(maxY, y[i]);
        }

        var width = Math.Max(maxX - minX, maxY - minY);
        if (!double.IsFinite(width))
            return false;

        _count = 1;
        _cells[0] = CreateCell(minX, minY, width);
        for (var i = 0; i < x.Length; i++)
        {
            Insert(i, x, y);
        }

        // The cells: the root is the first one, and the 4 children of a cell follow each other.
        // The children are after their parent, so the last cells come first
        for (var i = _count - 1; i >= 0; i--)
        {
            ref var cell = ref _cells[i];
            var (sumX, sumY, count) = (0.0, 0.0, 0);
            if (cell.FirstChild > 0)
            {
                for (var child = cell.FirstChild; child < cell.FirstChild + 4; child++)
                {
                    sumX += _cells[child].CenterX * _cells[child].Count;
                    sumY += _cells[child].CenterY * _cells[child].Count;
                    count += _cells[child].Count;
                }
            }
            else
            {
                for (var node = cell.FirstNode; node >= 0; node = NextNodes[node])
                {
                    sumX += x[node];
                    sumY += y[node];
                    count++;
                }
            }

            cell.Count = count;
            if (count > 0)
            {
                cell.CenterX = sumX / count;
                cell.CenterY = sumY / count;
            }
        }

        if (_orderedCells.Length < _count)
        {
            _orderedCells = new OrderedCell[_cells.Length];
        }

        _orderedCount = 0;
        if (_cells[0].Count > 0)
        {
            AddOrderedCell(in _cells[0], strength);
        }

        return true;
    }

    // The depth is at most MaxDepth
    private void AddOrderedCell(in Cell cell, double strength)
    {
        var index = _orderedCount++;
        if (cell.FirstChild > 0)
        {
            foreach (ref readonly var child in _cells.AsSpan(cell.FirstChild, 4))
            {
                if (child.Count > 0)
                {
                    AddOrderedCell(in child, strength);
                }
            }
        }

        _orderedCells[index] = new OrderedCell
        {
            Center = Vector128.Create(cell.CenterX, cell.CenterY),
            SquaredReach = cell.Count is 1 && cell.FirstChild is 0 ? -1 : cell.Width * cell.Width / Theta2,
            Strength = strength * cell.Count,
            Next = _orderedCount,
            FirstNode = cell.FirstNode,
            IsSharedLeaf = cell.Count > 1 && cell.FirstChild is 0,
        };
    }

    private void Insert(int node, double[] x, double[] y)
    {
        var index = 0;
        for (var depth = 0; ; depth++)
        {
            if (_cells[index].FirstChild is 0)
            {
                var other = _cells[index].FirstNode;
                if (other < 0 || depth >= MaxDepth || (x[other] == x[node] && y[other] == y[node]))
                {
                    NextNodes[node] = other;
                    _cells[index].FirstNode = node;
                    return;
                }

                // The nodes of a leaf above the maximum depth are all at the same place: they go to the same child
                Divide(index);
                _cells[GetChild(index, x[other], y[other])].FirstNode = other;
            }

            index = GetChild(index, x[node], y[node]);
        }
    }

    private void Divide(int index)
    {
        if (_count + 4 > _cells.Length)
        {
            Array.Resize(ref _cells, _cells.Length * 2);
        }

        ref var cell = ref _cells[index];
        var half = cell.Width / 2;
        cell.FirstNode = -1;
        cell.FirstChild = _count;
        for (var child = 0; child < 4; child++)
        {
            _cells[_count++] = CreateCell(cell.X + ((child & 1) * half), cell.Y + ((child >> 1) * half), half);
        }
    }

    private int GetChild(int index, double x, double y)
    {
        ref readonly var cell = ref _cells[index];
        var half = cell.Width / 2;
        return cell.FirstChild + (x >= cell.X + half ? 1 : 0) + (y >= cell.Y + half ? 2 : 0);
    }

    private static Cell CreateCell(double x, double y, double width) => new() { X = x, Y = y, Width = width, FirstNode = -1 };

    /// <summary>What the force of a cell needs.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly struct OrderedCell
    {
        /// <summary>The average position of the nodes: x, then y.</summary>
        public Vector128<double> Center { get; init; }

        /// <summary>
        /// The nodes of the cell count as a single one when the square of its distance is greater than this value, which is
        /// negative for the leaf of a single node: it is at the center of the cell.
        /// </summary>
        public double SquaredReach { get; init; }

        /// <summary>The strength of the force of all the nodes.</summary>
        public double Strength { get; init; }

        /// <summary>The index of the first cell after this one and its children.</summary>
        public int Next { get; init; }

        /// <summary>The first node of a leaf, or -1.</summary>
        public int FirstNode { get; init; }

        /// <summary>Whether the cell is a leaf with several nodes.</summary>
        public bool IsSharedLeaf { get; init; }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Cell
    {
        public double X { get; init; }

        public double Y { get; init; }

        public double Width { get; init; }

        /// <summary>The average position of the nodes.</summary>
        public double CenterX { get; set; }

        public double CenterY { get; set; }

        /// <summary>The number of nodes.</summary>
        public int Count { get; set; }

        /// <summary>The index of the first child, or 0 for a leaf.</summary>
        public int FirstChild { get; set; }

        /// <summary>The first node of a leaf, or -1.</summary>
        public int FirstNode { get; set; }
    }
}
