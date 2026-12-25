namespace Meziantou.Framework.WasmEngine.Components.Runtime;

/// <summary>A table of handles (canonical ABI "Table"): index 0 is never used, the free indices are reused (last freed first).</summary>
internal sealed class ComponentTable<T>(ComponentInstanceState owner)
    where T : class
{
    public const int MaxLength = (1 << 28) - 1;

    private readonly List<T?> _array = [null];
    private readonly Stack<int> _free = new();

    /// <summary>The number of items (the finalizer of the instance reads it).</summary>
    public int Count { get; private set; }

    public T Get(long index)
    {
        if (index < 0 || index >= _array.Count || _array[(int)index] is not { } item)
            throw ComponentTrap.Create("unknown handle index " + index.ToString(System.Globalization.CultureInfo.InvariantCulture));

        return item;
    }

    public bool TryGet(long index, out T? item)
    {
        if (index < 0 || index >= _array.Count)
        {
            item = null;
            return false;
        }

        item = _array[(int)index];
        return item is not null;
    }

    public int Add(T item)
    {
        owner.Store.CountHandle();
        if (_free.TryPop(out var index))
        {
            _array[index] = item;
            Count++;
            return index;
        }

        index = _array.Count;
        if (index > MaxLength)
        {
            owner.Store.ReleaseHandle();
            throw ComponentTrap.Create("handle table is full");
        }

        _array.Add(item);
        Count++;
        return index;
    }

    public T Remove(long index)
    {
        var item = Get(index);
        _array[(int)index] = null;
        _free.Push((int)index);
        Count--;
        owner.Store.ReleaseHandle();
        return item;
    }
}

/// <summary>Creates the traps of the component model.</summary>
internal static class ComponentTrap
{
    public static WasmTrapException Create(string message)
    {
        ComponentThread.Current?.Task.Instance.Store.LockDown();
        return new WasmTrapException(message);
    }

    /// <summary>The trap of a WebAssembly exception that reaches the boundary of a component: the other components, and the host, cannot catch it.</summary>
    public static WasmTrapException CreateFromException(WasmThrowException exception)
    {
        ComponentThread.Current?.Task.Instance.Store.LockDown();
        return new WasmTrapException("an exception escaped a component function: " + exception.Message, exception);
    }

    public static void ThrowIf(bool condition, string message)
    {
        if (condition)
            throw Create(message);
    }
}
