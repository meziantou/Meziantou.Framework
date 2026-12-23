namespace Meziantou.Framework.HumanReadable.Converters;

// Writes the components of a vector the same way as the parts of a complex number: <1; 2>
internal static class NumberTupleFormatter
{
    public static void WriteValue<T>(HumanReadableTextWriter writer, ReadOnlySpan<T> values)
    {
        var sb = new StringBuilder();
        sb.Append('<');
        for (var i = 0; i < values.Length; i++)
        {
            if (i > 0)
            {
                sb.Append("; ");
            }

            sb.Append(CultureInfo.InvariantCulture, $"{values[i]}");
        }

        sb.Append('>');
        writer.WriteValue(sb.ToString());
    }

    // One item per row
    public static void WriteMatrix(HumanReadableTextWriter writer, ReadOnlySpan<float> values, int columnCount)
    {
        writer.StartArray();
        for (var i = 0; i < values.Length; i += columnCount)
        {
            writer.StartArrayItem();
            WriteValue(writer, values.Slice(i, columnCount));
            writer.EndArrayItem();
        }

        writer.EndArray();
    }
}
