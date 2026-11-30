using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The elements of a page that can match the elements of another page (same content, same style), taken one by one, the
/// first one first. The elements at a place are found in a grid, built once the elements are not in the same order.
/// </summary>
internal sealed class PdfElementMatcher<T>
    where T : notnull
{
    // The coordinates are clamped, so that the rounding errors are smaller than the margin
    private const double MaxCoordinate = 1e9;
    private const double Margin = 1e-6;

    private readonly Func<T, (double A, double B, double C, double D)> _getPlace;
    private readonly Func<T, T, bool> _isAtSamePlace;
    private readonly double _radius;
    private readonly double _cellSize;
    private readonly List<(T Item, bool IsTaken)> _items = [];
    private Dictionary<(double, double, double, double), Cell>? _cells;
    private int _first;

    /// <param name="getPlace">Gets the coordinates of an element.</param>
    /// <param name="isAtSamePlace">Tells whether two elements are at the same place: the coordinates of those that are differ by the tolerance at most.</param>
    /// <param name="tolerance">The tolerance.</param>
    public PdfElementMatcher(Func<T, (double A, double B, double C, double D)> getPlace, Func<T, T, bool> isAtSamePlace, double tolerance)
    {
        _getPlace = getPlace;
        _isAtSamePlace = isAtSamePlace;

        // A cell is wider than the diameter of a place: a place is in two cells at most in each dimension
        _radius = Math.Min(tolerance, 2 * MaxCoordinate) + Margin;
        _cellSize = Math.Max(4 * _radius, 1e-3);
    }

    public void Add(T item) => _items.Add((item, false));

    /// <summary>Takes the first element left at the same place as an element.</summary>
    public bool TryTakeAtSamePlace(T item)
    {
        SkipTaken();
        if (_first == _items.Count)
            return false;

        // The elements are most often in the same order
        var index = _isAtSamePlace(item, _items[_first].Item) ? _first : Find(item);
        if (index < 0)
            return false;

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

    private void Take(int index) => CollectionsMarshal.AsSpan(_items)[index].IsTaken = true;

    private int Find(T item)
    {
        _cells ??= CreateCells();
        var place = _getPlace(item);
        Span<double> low = [GetCell(place.A, -_radius), GetCell(place.B, -_radius), GetCell(place.C, -_radius), GetCell(place.D, -_radius)];
        Span<double> high = [GetCell(place.A, _radius), GetCell(place.B, _radius), GetCell(place.C, _radius), GetCell(place.D, _radius)];
        Span<double> current = [0, 0, 0, 0];
        var result = -1;
        for (var corner = 0; corner < 16; corner++)
        {
            // A dimension whose place is in a single cell is visited once
            var isVisited = false;
            for (var i = 0; i < 4; i++)
            {
                var isHigh = (corner & (1 << i)) != 0;
                current[i] = isHigh ? high[i] : low[i];
                isVisited |= isHigh && low[i].Equals(high[i]);
            }

            if (isVisited || !_cells.TryGetValue((current[0], current[1], current[2], current[3]), out var cell))
                continue;

            var index = cell.Find(this, item, limit: result < 0 ? int.MaxValue : result);
            if (index >= 0)
            {
                result = index;
            }
        }

        return result;
    }

    private Dictionary<(double, double, double, double), Cell> CreateCells()
    {
        var result = new Dictionary<(double, double, double, double), Cell>();
        for (var i = _first; i < _items.Count; i++)
        {
            if (_items[i].IsTaken)
                continue;

            var place = _getPlace(_items[i].Item);
            var key = (GetCell(place.A, 0), GetCell(place.B, 0), GetCell(place.C, 0), GetCell(place.D, 0));
            if (!result.TryGetValue(key, out var cell))
            {
                cell = new Cell();
                result.Add(key, cell);
            }

            cell.Add(i);
        }

        return result;
    }

    private double GetCell(double value, double offset) => Math.Floor((Math.Clamp(value, -MaxCoordinate, MaxCoordinate) + offset) / _cellSize);

    /// <summary>The indexes of the elements of a cell of the grid, in ascending order.</summary>
    private sealed class Cell
    {
        private readonly List<int> _indexes = [];
        private int _first;

        public void Add(int index) => _indexes.Add(index);

        /// <summary>Gets the first index below a limit of an element left at the same place as an element, or -1.</summary>
        public int Find(PdfElementMatcher<T> matcher, T item, int limit)
        {
            while (_first < _indexes.Count && matcher._items[_indexes[_first]].IsTaken)
            {
                _first++;
            }

            for (var i = _first; i < _indexes.Count && _indexes[i] < limit; i++)
            {
                var candidate = matcher._items[_indexes[i]];
                if (!candidate.IsTaken && matcher._isAtSamePlace(item, candidate.Item))
                    return _indexes[i];
            }

            return -1;
        }
    }
}
