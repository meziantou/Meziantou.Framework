namespace Meziantou.Framework.Geo.Internals;

/// <summary>Builds a <see cref="GeoPositionData"/> position by position: a column is created when its first value is set.</summary>
internal sealed class GeoPositionDataBuilder
{
    private Dictionary<string, List<double?>>? _numbers;
    private Dictionary<string, List<string?>>? _texts;
    private int _index;

    /// <summary>Sets a value of the current position; <see langword="null"/> is ignored.</summary>
    public void Set(string name, double? value)
    {
        if (value is not null)
        {
            Set(_numbers ??= new(StringComparer.Ordinal), name, value);
        }
    }

    /// <summary>Sets a value of the current position.</summary>
    public void Set(string name, string value) => Set(_texts ??= new(StringComparer.Ordinal), name, value);

    /// <summary>Ends the current position.</summary>
    public void MoveNext() => _index++;

    /// <summary>Gets the data of the positions, or <see langword="null"/> when no position has a value.</summary>
    public GeoPositionData? Build()
    {
        if (_numbers is null && _texts is null)
            return null;

        return new GeoPositionData(Pad(_numbers), Pad(_texts));
    }

    private IEnumerable<KeyValuePair<string, IReadOnlyList<T>>> Pad<T>(Dictionary<string, List<T>>? columns)
    {
        foreach (var (name, values) in columns ?? [])
        {
            while (values.Count < _index)
            {
                values.Add(default!);
            }

            yield return new(name, values);
        }
    }

    private void Set<T>(Dictionary<string, List<T>> columns, string name, T value)
    {
        if (!columns.TryGetValue(name, out var values))
        {
            values = [];
            columns.Add(name, values);
        }

        while (values.Count <= _index)
        {
            values.Add(default!);
        }

        values[_index] = value;
    }
}
