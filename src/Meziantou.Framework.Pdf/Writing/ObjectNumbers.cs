using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Writing;

/// <summary>
/// The numbers that a full save gives the objects of a document. They are in an array, by the number of the object in the
/// document, unless the document has few objects for its highest number: a file can use any number.
/// </summary>
internal sealed class ObjectNumbers
{
    private const int MaxSmallArrayLength = 1024;

    private readonly int[] _numbers;

    /// <summary>The numbers of the objects whose number in the document is not in the array.</summary>
    private readonly Dictionary<int, int> _others = [];

    public ObjectNumbers(PdfIndirectObjectCollection objects)
    {
        var max = objects.MaxObjectNumber;
        _numbers = max < MaxSmallArrayLength || max / 4 < objects.Count ? new int[max + 1] : [];
    }

    /// <summary>Gets the number of objects that have a number.</summary>
    public int Count { get; private set; }

    /// <summary>Gives a number to an object that has none.</summary>
    /// <param name="entry">The object.</param>
    /// <param name="number">The number, at least 1.</param>
    public void Add(IndirectObjectEntry entry, int number)
    {
        var key = entry.Reference.ObjectNumber;
        if ((uint)key < (uint)_numbers.Length)
        {
            _numbers[key] = number;
        }
        else
        {
            _others.Add(key, number);
        }

        Count++;
    }

    /// <summary>Gets the number of an object, or 0 when it has none.</summary>
    public int Get(IndirectObjectEntry entry)
    {
        var key = entry.Reference.ObjectNumber;
        return (uint)key < (uint)_numbers.Length ? _numbers[key] : _others.GetValueOrDefault(key);
    }
}
