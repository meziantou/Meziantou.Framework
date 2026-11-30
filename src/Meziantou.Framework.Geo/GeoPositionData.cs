using System.Collections.ObjectModel;

namespace Meziantou.Framework.Geo;

/// <summary>
/// The data of the positions of a geometry that <see cref="GeoPosition"/> does not hold, such as the heart rate or the
/// power recorded at each point of a track: named columns with a value, or <see langword="null"/>, per position.
/// </summary>
/// <remarks>
/// The values are in the order of <see cref="GeoGeometry.GetPositions"/>. The constants name the columns that the formats
/// share; a column can have any other name. The instances are immutable.
/// </remarks>
public sealed class GeoPositionData
{
    /// <summary>The name of the column of the heart rate, in beats per minute.</summary>
    public const string HeartRate = "heartRate";

    /// <summary>The name of the column of the cadence, in revolutions per minute (strides per minute when running).</summary>
    public const string Cadence = "cadence";

    /// <summary>The name of the column of the power, in watts.</summary>
    public const string Power = "power";

    /// <summary>The name of the column of the ambient temperature, in degrees Celsius.</summary>
    public const string Temperature = "temperature";

    /// <summary>The name of the column of the water temperature, in degrees Celsius.</summary>
    public const string WaterTemperature = "waterTemperature";

    /// <summary>The name of the column of the depth, in meters.</summary>
    public const string Depth = "depth";

    /// <summary>The name of the column of the speed, in meters per second.</summary>
    public const string Speed = "speed";

    /// <summary>The name of the column of the course, the direction of the movement, in degrees clockwise from the north.</summary>
    public const string Course = "course";

    /// <summary>The name of the column of the bearing, in degrees clockwise from the north.</summary>
    public const string Bearing = "bearing";

    /// <summary>The name of the column of the distance since the start of the activity, in meters.</summary>
    public const string Distance = "distance";

    /// <summary>Initializes a new instance of the <see cref="GeoPositionData"/> class.</summary>
    /// <param name="numbers">The columns of numbers, or <see langword="null"/> for none. The values are copied.</param>
    /// <param name="texts">The columns of texts, or <see langword="null"/> for none. The values are copied.</param>
    /// <exception cref="ArgumentException">There is no column, the columns do not have the same number of values, or a name is used twice.</exception>
    public GeoPositionData(IEnumerable<KeyValuePair<string, IReadOnlyList<double?>>>? numbers, IEnumerable<KeyValuePair<string, IReadOnlyList<string?>>>? texts = null)
    {
        var count = -1;
        var names = new HashSet<string>(StringComparer.Ordinal);
        Numbers = Copy(numbers, names, ref count, nameof(numbers));
        Texts = Copy(texts, names, ref count, nameof(texts));
        if (count < 0)
            throw new ArgumentException("The data must have at least a column.", nameof(numbers));

        Count = count;
    }

    /// <summary>Gets the number of positions: the number of values of every column.</summary>
    public int Count { get; }

    /// <summary>Gets the columns of numbers.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<double?>> Numbers { get; }

    /// <summary>Gets the columns of texts.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string?>> Texts { get; }

    /// <summary>Gets the number of a position.</summary>
    /// <param name="name">The name of the column.</param>
    /// <param name="index">The index of the position, in the order of <see cref="GeoGeometry.GetPositions"/>.</param>
    /// <returns>The number, or <see langword="null"/> when the position has none or when there is no such column of numbers.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is negative, or not less than <see cref="Count"/>.</exception>
    public double? GetNumber(string name, int index)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureIndex(index);
        return Numbers.TryGetValue(name, out var column) ? column[index] : null;
    }

    /// <summary>Gets the text of a position.</summary>
    /// <param name="name">The name of the column.</param>
    /// <param name="index">The index of the position, in the order of <see cref="GeoGeometry.GetPositions"/>.</param>
    /// <returns>The text, or <see langword="null"/> when the position has none or when there is no such column of texts.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is negative, or not less than <see cref="Count"/>.</exception>
    public string? GetText(string name, int index)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureIndex(index);
        return Texts.TryGetValue(name, out var column) ? column[index] : null;
    }

    private void EnsureIndex(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
    }

    private static ReadOnlyDictionary<string, IReadOnlyList<T>> Copy<T>(IEnumerable<KeyValuePair<string, IReadOnlyList<T>>>? columns, HashSet<string> names, ref int count, string paramName)
    {
        var result = new Dictionary<string, IReadOnlyList<T>>(StringComparer.Ordinal);
        foreach (var (name, column) in columns ?? [])
        {
            if (name is null || column is null)
                throw new ArgumentException("A column must have a name and values.", paramName);

            if (!names.Add(name))
                throw new ArgumentException($"Several columns are named '{name}'.", paramName);

            T[] values = [.. column];
            if (count >= 0 && values.Length != count)
                throw new ArgumentException($"The column '{name}' has {values.Length} values instead of {count}.", paramName);

            count = values.Length;
            result.Add(name, Array.AsReadOnly(values));
        }

        return new ReadOnlyDictionary<string, IReadOnlyList<T>>(result);
    }
}
