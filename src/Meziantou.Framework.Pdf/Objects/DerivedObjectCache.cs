using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Pdf.Objects;

/// <summary>
/// What was made from the objects of a document (a CMap, the widths of a font, a color table), found by the object it was
/// made from and by its type: the objects of a file are often shared, by its fonts for instance, and are read once.
/// </summary>
/// <remarks>
/// The values must not be changed: several objects use them. The cache does not know that an object changed: its owner
/// clears it. It is not thread-safe.
/// </remarks>
internal sealed class DerivedObjectCache
{
    /// <summary>The bytes of a unit of <see cref="Weight"/>, roughly: a small object, or an entry of a map.</summary>
    public const int BytesPerUnit = 32;

    private readonly Dictionary<(PdfObject Source, Type Type), object?> _values = new(KeyComparer.Instance);

    /// <summary>Gets the size of the values, measured roughly.</summary>
    public long Weight { get; private set; }

    /// <summary>Gets the value made from an object, creating it the first time.</summary>
    /// <param name="source">The object the value is made from.</param>
    /// <param name="create">Creates the value. The value is not kept when it throws.</param>
    /// <param name="getWeight">Gets the size of the value, in units of <see cref="BytesPerUnit"/>.</param>
    /// <returns>The value, or <see langword="null"/> when <paramref name="create"/> returned it, or needs the value it creates.</returns>
    public T? GetOrCreate<T>(PdfObject source, Func<T?> create, Func<T, int> getWeight)
        where T : class
    {
        var key = (source, typeof(T));
        if (_values.TryGetValue(key, out var value))
            return (T?)value;

        // An object that refers to itself (a CMap that uses itself) finds no value while it is read
        _values.Add(key, null);
        T? result = null;
        var isCreated = false;
        try
        {
            result = create();
            isCreated = true;
        }
        finally
        {
            if (isCreated)
            {
                _values[key] = result;
                Weight += 4L + (result is null ? 0 : getWeight(result));
            }
            else
            {
                _values.Remove(key);
            }
        }

        return result;
    }

    public void Clear()
    {
        _values.Clear();
        Weight = 0;
    }

    private sealed class KeyComparer : IEqualityComparer<(PdfObject Source, Type Type)>
    {
        public static KeyComparer Instance { get; } = new();

        public bool Equals((PdfObject Source, Type Type) x, (PdfObject Source, Type Type) y) => ReferenceEquals(x.Source, y.Source) && x.Type == y.Type;

        public int GetHashCode((PdfObject Source, Type Type) obj) => HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Source), obj.Type);
    }
}
