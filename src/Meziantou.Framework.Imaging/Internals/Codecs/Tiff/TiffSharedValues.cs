namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The JPEG headers and tables that the pages of a document retain: the pages that read them at the same place of the file
/// share one copy, charged once to the allocation scope until this instance is disposed. Not thread-safe: the pages of a
/// document are resolved one after the other.
/// </summary>
internal sealed class TiffSharedValues : IDisposable
{
    private readonly AllocationScope _scope;
    private readonly Dictionary<(long Offset, int Length), byte[]> _values = [];
    private readonly List<AllocationCharge> _charges = [];

    public TiffSharedValues(AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
    }

    /// <summary>Gets the copy of the bytes at an offset of the file, which must not be modified.</summary>
    /// <param name="offset">The offset the bytes were read from.</param>
    /// <param name="value">The bytes.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ImageResourceLimitException">The copy exceeds the live-allocation limit.</exception>
    public byte[] GetOrAdd(long offset, ReadOnlySpan<byte> value)
    {
        if (_values.TryGetValue((offset, value.Length), out var existing))
            return existing;

        _charges.Add(_scope.Charge(value.Length, AllocationKind.DecoderState));
        var copy = value.ToArray();
        _values.Add((offset, value.Length), copy);
        return copy;
    }

    /// <summary>Releases the charges of the copies.</summary>
    public void Dispose()
    {
        foreach (var charge in _charges)
        {
            charge.Dispose();
        }

        _charges.Clear();
        _values.Clear();
    }
}
