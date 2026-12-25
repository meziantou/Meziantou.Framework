using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The elements of a page that can match the elements of another page (same content, same style), taken one by one, the
/// first one first. The elements at a place are found in a tree, built once the elements are not in the same order.
/// </summary>
internal sealed class PdfElementMatcher<T>
    where T : notnull
{
    // The coordinates are clamped, so that the rounding errors are smaller than the margin
    private const double MaxCoordinate = 1e9;
    private const double Margin = 1e-6;

    // A coordinate that is not a number is only at the same place as itself: outside the other coordinates
    private const double NotANumber = 4 * MaxCoordinate;

    private readonly Func<T, (double A, double B, double C, double D)> _getPlace;
    private readonly Func<T, T, bool> _isAtSamePlace;
    private readonly double _radius;
    private readonly List<(T Item, bool IsTaken)> _items = [];
    private Tree? _tree;
    private int _first;

    /// <param name="getPlace">Gets the coordinates of an element.</param>
    /// <param name="isAtSamePlace">Tells whether two elements are at the same place: the coordinates of those that are differ by the tolerance at most.</param>
    /// <param name="tolerance">The tolerance.</param>
    public PdfElementMatcher(Func<T, (double A, double B, double C, double D)> getPlace, Func<T, T, bool> isAtSamePlace, double tolerance)
    {
        _getPlace = getPlace;
        _isAtSamePlace = isAtSamePlace;
        _radius = Math.Min(tolerance, 2 * MaxCoordinate) + Margin;
    }

    /// <summary>Adds an element. The elements are added before the first one is taken.</summary>
    public void Add(T item) => _items.Add((item, false));

    /// <summary>Takes the first element left at the same place as an element.</summary>
    public bool TryTakeAtSamePlace(T item)
    {
        SkipTaken();
        if (_first == _items.Count)
            return false;

        // The elements are most often in the same order
        var index = _first;
        if (!_isAtSamePlace(item, _items[_first].Item))
        {
            _tree ??= new Tree(this);
            index = _tree.Find(item);
            if (index < 0)
                return false;
        }

        Take(index);
        return true;
    }

    /// <summary>Takes the first element left.</summary>
    public bool TryTakeFirst([MaybeNullWhen(false)] out T item)
    {
        SkipTaken();
        if (_first == _items.Count)
        {
            item = default;
            return false;
        }

        item = _items[_first].Item;
        Take(_first);
        return true;
    }

    /// <summary>Gets the elements left, in their order.</summary>
    public IEnumerable<T> GetRemaining() => _items.Where(item => !item.IsTaken).Select(item => item.Item);

    private void SkipTaken()
    {
        while (_first < _items.Count && _items[_first].IsTaken)
        {
            _first++;
        }
    }

    private void Take(int index)
    {
        CollectionsMarshal.AsSpan(_items)[index].IsTaken = true;
        _tree?.Remove(index);
    }

    private Place GetPlace(T item)
    {
        var place = _getPlace(item);
        return new Place(Clamp(place.A), Clamp(place.B), Clamp(place.C), Clamp(place.D));

        static double Clamp(double value) => double.IsNaN(value) ? NotANumber : Math.Clamp(value, -MaxCoordinate, MaxCoordinate);
    }

    /// <summary>
    /// The elements left when the tree is created, split again and again into two halves along the coordinate that spreads
    /// them the most (a k-d tree). Each node keeps the box of its elements and the first one left, so that a search visits
    /// neither the nodes away from the place nor those whose elements are after the one found: many elements closer to each
    /// other than the tolerance, or already taken, are not visited one by one.
    /// </summary>
    private sealed class Tree
    {
        private const int LeafSize = 8;
        private const int NoElement = int.MaxValue;

        private readonly PdfElementMatcher<T> _matcher;
        private readonly int[] _order;
        private readonly int[] _positions;
        private readonly Node[] _nodes;

        public Tree(PdfElementMatcher<T> matcher)
        {
            _matcher = matcher;
            var items = matcher._items;
            _positions = new int[items.Count];
            var order = new List<int>(items.Count - matcher._first);
            for (var i = matcher._first; i < items.Count; i++)
            {
                if (!items[i].IsTaken)
                {
                    order.Add(i);
                }
            }

            _order = [.. order];

            // The children of the node n are 2n + 1 and 2n + 2: the halves have the same size, so a level is full before the next one
            var count = 1;
            for (var size = _order.Length; size > LeafSize; size = (size + 1) / 2)
            {
                count = (count * 2) + 1;
            }

            _nodes = new Node[count];
            var places = new Place[_order.Length];
            for (var i = 0; i < places.Length; i++)
            {
                places[i] = matcher.GetPlace(items[_order[i]].Item);
            }

            Build(node: 0, _order, places, new double[places.Length], start: 0);
            for (var i = 0; i < _order.Length; i++)
            {
                _positions[_order[i]] = i;
            }
        }

        /// <summary>Gets the index of the first element left at the same place as an element, or -1.</summary>
        public int Find(T item)
        {
            var place = _matcher.GetPlace(item);
            var result = NoElement;
            Find(node: 0, start: 0, _order.Length, item, place.Add(-_matcher._radius), place.Add(_matcher._radius), ref result);
            return result == NoElement ? -1 : result;
        }

        public void Remove(int index)
        {
            // The elements before the first one left when the tree is created are not in the tree
            var position = _positions[index];
            if (position < _order.Length && _order[position] == index)
            {
                Remove(node: 0, start: 0, _order.Length, position);
            }
        }

        private void Find(int node, int start, int end, T item, in Place low, in Place high, ref int result)
        {
            ref readonly var current = ref _nodes[node];
            if (current.First >= result || !current.Low.IsAtMost(high) || !low.IsAtMost(current.High))
                return;

            if (end - start <= LeafSize)
            {
                for (var i = start; i < end; i++)
                {
                    var index = _order[i];
                    if (index < result && _matcher._items[index] is { IsTaken: false } candidate && _matcher._isAtSamePlace(item, candidate.Item))
                    {
                        result = index;
                    }
                }

                return;
            }

            // The half that has the first element first: the other one is skipped when this element is at the place
            var middle = GetMiddle(start, end);
            var (left, right) = ((2 * node) + 1, (2 * node) + 2);
            if (_nodes[left].First < _nodes[right].First)
            {
                Find(left, start, middle, item, low, high, ref result);
                Find(right, middle, end, item, low, high, ref result);
            }
            else
            {
                Find(right, middle, end, item, low, high, ref result);
                Find(left, start, middle, item, low, high, ref result);
            }
        }

        private void Remove(int node, int start, int end, int position)
        {
            if (end - start <= LeafSize)
            {
                _nodes[node].First = GetFirst(start, end);
                return;
            }

            var middle = GetMiddle(start, end);
            var (left, right) = ((2 * node) + 1, (2 * node) + 2);
            if (position < middle)
            {
                Remove(left, start, middle, position);
            }
            else
            {
                Remove(right, middle, end, position);
            }

            _nodes[node].First = Math.Min(_nodes[left].First, _nodes[right].First);
        }

        private void Build(int node, Span<int> order, Span<Place> places, Span<double> keys, int start)
        {
            var low = new Place(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
            var high = new Place(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
            foreach (var place in places)
            {
                low = low.Min(place);
                high = high.Max(place);
            }

            ref var current = ref _nodes[node];
            (current.Low, current.High) = (low, high);
            if (order.Length <= LeafSize)
            {
                current.First = GetFirst(start, start + order.Length);
                return;
            }

            var dimension = low.GetWidestDimension(high);
            for (var i = 0; i < places.Length; i++)
            {
                keys[i] = places[i][dimension];
            }

            // The two arrays are sorted by the same keys, which gives the same order only when no two keys are equal: the
            // elements are sorted, then their places are read again
            keys[..order.Length].Sort(order);
            for (var i = 0; i < places.Length; i++)
            {
                places[i] = _matcher.GetPlace(_matcher._items[order[i]].Item);
            }

            var middle = GetMiddle(0, order.Length);
            var (left, right) = ((2 * node) + 1, (2 * node) + 2);
            Build(left, order[..middle], places[..middle], keys[..middle], start);
            Build(right, order[middle..], places[middle..], keys[middle..], start + middle);
            current.First = Math.Min(_nodes[left].First, _nodes[right].First);
        }

        private int GetFirst(int start, int end)
        {
            var result = NoElement;
            for (var i = start; i < end; i++)
            {
                if (!_matcher._items[_order[i]].IsTaken)
                {
                    result = Math.Min(result, _order[i]);
                }
            }

            return result;
        }

        private static int GetMiddle(int start, int end) => end - ((end - start) / 2);
    }

    /// <summary>The first element left of a node of the tree, and the box of the places of its elements.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Node
    {
        public int First;
        public Place Low;
        public Place High;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Place(double A, double B, double C, double D)
    {
        public double this[int dimension] => dimension switch
        {
            0 => A,
            1 => B,
            2 => C,
            _ => D,
        };

        public Place Add(double value) => new(A + value, B + value, C + value, D + value);

        public Place Min(in Place other) => new(Math.Min(A, other.A), Math.Min(B, other.B), Math.Min(C, other.C), Math.Min(D, other.D));

        public Place Max(in Place other) => new(Math.Max(A, other.A), Math.Max(B, other.B), Math.Max(C, other.C), Math.Max(D, other.D));

        public bool IsAtMost(in Place other) => A <= other.A && B <= other.B && C <= other.C && D <= other.D;

        public int GetWidestDimension(in Place high)
        {
            var result = 0;
            for (var i = 1; i < 4; i++)
            {
                if (high[i] - this[i] > high[result] - this[result])
                {
                    result = i;
                }
            }

            return result;
        }
    }
}
