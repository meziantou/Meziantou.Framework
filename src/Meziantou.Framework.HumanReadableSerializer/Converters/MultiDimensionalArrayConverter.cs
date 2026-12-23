using System.Diagnostics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class MultiDimensionalArrayConverter : HumanReadableConverter
{
    // Also handles the single-dimension arrays with a non-zero lower bound (e.g. int[*]), whose indices are not implied by the position
    public override bool CanConvert(Type type) => type.IsArray && !type.IsSZArray;

    public override void WriteValue(HumanReadableTextWriter writer, object? value, Type valueType, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        var array = (Array)value;
        var lowerBounds = new int[array.Rank];
        var upperBounds = new int[array.Rank];
        for (var dimension = 0; dimension < lowerBounds.Length; dimension++)
        {
            lowerBounds[dimension] = array.GetLowerBound(dimension);
            upperBounds[dimension] = array.GetUpperBound(dimension);
        }

        // The array enumerates its items with the last index changing first
        var indices = lowerBounds.ToArray();

        var hasItem = false;
        foreach (var item in array)
        {
            if (!hasItem)
            {
                writer.StartArray();
                hasItem = true;
            }

            writer.StartArrayItem(indices);
            HumanReadableSerializer.Serialize(writer, item, options);
            writer.EndArrayItem();

            for (var dimension = indices.Length - 1; dimension >= 0; dimension--)
            {
                if (indices[dimension] < upperBounds[dimension])
                {
                    indices[dimension]++;
                    break;
                }

                indices[dimension] = lowerBounds[dimension];
            }
        }

        if (hasItem)
        {
            writer.EndArray();
        }
        else
        {
            writer.WriteEmptyArray();
        }
    }
}
