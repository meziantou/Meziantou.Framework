namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// A list of what the encoder of a JPEG file chose (<see cref="JpegBitstreamModel"/>), which a file may repeat for every
/// block: its elements are rented from the scope of the operation, and nothing is rented for an empty list.
/// </summary>
/// <typeparam name="T">The type of the elements.</typeparam>
internal sealed class JpegBitstreamList<T> : IDisposable
    where T : unmanaged
{
    private const int MinimumCapacity = 64;

    private Av1PooledArray<T>? _elements;

    /// <summary>Gets the number of elements.</summary>
    public int Count { get; private set; }

    /// <summary>Gets the elements.</summary>
    public ReadOnlySpan<T> Span => _elements is null ? [] : _elements.Span[..Count];

    /// <summary>Adds an element.</summary>
    /// <param name="scope">The scope the elements are rented from, the same one for every element.</param>
    /// <param name="element">The element.</param>
    /// <exception cref="ImageResourceLimitException">The elements exceed the live-allocation limit.</exception>
    public void Add(AllocationScope scope, T element)
    {
        if (_elements is null || Count == _elements.Length)
        {
            EnsureCapacity(scope, Math.Max(MinimumCapacity, 2L * Count));
        }

        _elements!.Span[Count++] = element;
    }

    /// <summary>Adds the same element several times.</summary>
    public void AddRepeated(AllocationScope scope, T element, int count)
    {
        EnsureCapacity(scope, (long)Count + count);
        _elements!.Span.Slice(Count, count).Fill(element);
        Count += count;
    }

    public void Dispose()
    {
        _elements?.Dispose();
        _elements = null;
        Count = 0;
    }

    private void EnsureCapacity(AllocationScope scope, long capacity)
    {
        if (_elements is not null && _elements.Length >= capacity)
            return;

        var larger = Av1PooledArray<T>.Rent(scope, Math.Max(capacity, 1), clear: false, AllocationKind.Temporary);
        Span.CopyTo(larger.Span);
        _elements?.Dispose();
        _elements = larger;
    }
}
