using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Serialization.Internal;

// The nodes that TomlSerializer writes a document with. Once the document is written as text, its nodes are cleared and used
// again by the next document of the thread, so writing a document allocates almost nothing for its nodes. Only the nodes the
// pool created are used again: the nodes of a converter, such as a TomlTable of the user, are never added to the pool.
internal sealed class TomlNodePool
{
    // The nodes of each kind kept by a thread, so a very large document does not keep its memory
    private const int MaxPooledNodes = 4 * 1024;

    [ThreadStatic]
    private static TomlNodePool? s_cached;

    private Kind<TomlTable> _tables;
    private Kind<TomlArray> _arrays;
    private Kind<TomlTableArray> _tableArrays;
    private Kind<TomlValue<string>> _strings;
    private Kind<TomlValue<long>> _integers;
    private Kind<TomlValue<double>> _floats;
    private Kind<TomlValue<bool>> _booleans;
    private Kind<TomlValue<TomlDateTime>> _dateTimes;

    // A pool of the current thread, to call Return with once the document is written
    public static TomlNodePool Rent()
    {
        var pool = s_cached ?? new TomlNodePool();
        s_cached = null;
        return pool;
    }

    // The nodes must not be used anymore: they are cleared and used for the next document
    public static void Return(TomlNodePool pool)
    {
        foreach (var table in pool._tables.TakeUsed())
        {
            table.ResetForReuse();
        }

        foreach (var array in pool._arrays.TakeUsed())
        {
            array.ResetForReuse();
        }

        foreach (var tableArray in pool._tableArrays.TakeUsed())
        {
            tableArray.ResetForReuse();
        }

        Clear(pool._strings.TakeUsed());
        Clear(pool._integers.TakeUsed());
        Clear(pool._floats.TakeUsed());
        Clear(pool._booleans.TakeUsed());
        Clear(pool._dateTimes.TakeUsed());
        s_cached = pool;
    }

    public TomlTable RentTable(bool inline, int capacity)
    {
        if (_tables.TryTake(out var table))
        {
            table.PrepareForReuse(inline, capacity);
            return table;
        }

        return _tables.Add(new TomlTable(inline, capacity));
    }

    public TomlArray RentArray() => _arrays.TryTake(out var array) ? array : _arrays.Add(new TomlArray());

    public TomlTableArray RentTableArray() => _tableArrays.TryTake(out var array) ? array : _tableArrays.Add(new TomlTableArray());

    public TomlValue RentString(string value) => Rent(ref _strings, value);

    public TomlValue RentInteger(long value) => Rent(ref _integers, value);

    public TomlValue RentFloat(double value) => Rent(ref _floats, value);

    public TomlValue RentBoolean(bool value) => Rent(ref _booleans, value);

    public TomlValue RentDateTime(TomlDateTime value) => Rent(ref _dateTimes, value);

    private static TomlValue<T> Rent<T>(ref Kind<TomlValue<T>> kind, T value)
        where T : notnull
    {
        if (kind.TryTake(out var node))
        {
            node.SetForReuse(value);
            return node;
        }

        return kind.Add(new TomlValue<T>(value));
    }

    // A default value releases the previous one, such as a string of the user
    private static void Clear<T>(Span<TomlValue<T>> values)
        where T : notnull
    {
        foreach (var value in values)
        {
            value.SetForReuse(default!);
        }
    }

    // The nodes of a kind: the first Used ones are in the current document
    [StructLayout(LayoutKind.Auto)]
    private struct Kind<T>
        where T : TomlNode
    {
        private List<T>? _nodes;
        private int _used;

        public bool TryTake(out T node)
        {
            if (_nodes is not null && _used < _nodes.Count)
            {
                node = _nodes[_used++];
                return true;
            }

            node = null!;
            return false;
        }

        // A node beyond the limit is not kept: the garbage collector frees it
        public T Add(T node)
        {
            _nodes ??= [];
            if (_nodes.Count < MaxPooledNodes)
            {
                _nodes.Add(node);
                _used++;
            }

            return node;
        }

        public Span<T> TakeUsed()
        {
            var used = _nodes is null ? [] : CollectionsMarshal.AsSpan(_nodes)[.._used];
            _used = 0;
            return used;
        }
    }
}
