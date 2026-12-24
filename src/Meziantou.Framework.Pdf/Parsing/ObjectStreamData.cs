namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>The decoded data of an object stream (ISO 32000-2, 7.5.7): the numbers and offsets of its objects.</summary>
internal sealed class ObjectStreamData(byte[] data, int first, (int Number, int Offset)[] objects)
{
    private Dictionary<int, int>? _indexes;
    private int[]? _sortedOffsets;

    public byte[] Data { get; } = data;

    public int First { get; } = first;

    public (int Number, int Offset)[] Objects { get; } = objects;

    /// <summary>Gets the numbers and the offsets of the objects, without the data.</summary>
    public ObjectStreamData WithoutData() => new([], First, Objects);

    /// <summary>Gets the position in the data an object ends before: the next object in the data, or the end of the data. The objects are not always in the order of their offsets.</summary>
    public int GetEnd(int index)
    {
        if (_sortedOffsets is null)
        {
            _sortedOffsets = new int[Objects.Length];
            for (var i = 0; i < Objects.Length; i++)
            {
                _sortedOffsets[i] = Objects[i].Offset;
            }

            _sortedOffsets.AsSpan().Sort();
        }

        var offset = Objects[index].Offset;
        if (offset == int.MaxValue)
            return Data.Length;

        var next = _sortedOffsets.AsSpan().BinarySearch(offset + 1);
        if (next < 0)
        {
            next = ~next;
        }

        return next < _sortedOffsets.Length ? (int)Math.Min((long)First + _sortedOffsets[next], Data.Length) : Data.Length;
    }

    /// <summary>Finds the index of an object when the index of its cross-reference entry is wrong.</summary>
    /// <remarks>The table is built on the first miss, so that a damaged stream costs one pass over its objects, not one per object resolved.</remarks>
    public int IndexOf(int number)
    {
        if (_indexes is null)
        {
            _indexes = new Dictionary<int, int>(Objects.Length);
            for (var i = 0; i < Objects.Length; i++)
            {
                // The first occurrence wins, as the linear search did
                _indexes.TryAdd(Objects[i].Number, i);
            }
        }

        return _indexes.GetValueOrDefault(number, -1);
    }
}
