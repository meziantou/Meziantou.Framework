using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

[SuppressMessage("Performance", "CA1812", Justification = "The class is instantiated using Activator.CreateInstance")]
internal sealed class EnumerableConverter<T> : HumanReadableConverter<IEnumerable<T>>
{
    protected override void WriteValue(HumanReadableTextWriter writer, IEnumerable<T>? value, HumanReadableSerializerOptions options)
    {
        WriteValueCore(writer, value, options);
    }

    internal static void WriteValueCore(HumanReadableTextWriter writer, IEnumerable<T>? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        if (CollectionUtils.IsDefault(value))
        {
            writer.WriteNullValue();
            return;
        }

        if (CollectionUtils.IsOrderedByHashCode(value))
        {
            WriteUnorderedItems(writer, value, options);
            return;
        }

        var hasItem = false;

        foreach (var item in value)
        {
            if (!hasItem)
            {
                writer.StartArray();
                hasItem = true;
            }

            writer.StartArrayItem();
            HumanReadableSerializer.Serialize(writer, item, item?.GetType() ?? typeof(T), options);
            writer.EndArrayItem();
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

    private static void WriteUnorderedItems(HumanReadableTextWriter writer, IEnumerable<T> value, HumanReadableSerializerOptions options)
    {
        var positions = new List<int>();
        foreach (var item in value)
        {
            if (positions.Count is 0)
            {
                writer.StartArray();
            }

            positions.Add(writer.StartUnorderedArrayItem());
            HumanReadableSerializer.Serialize(writer, item, item?.GetType() ?? typeof(T), options);
            writer.EndArrayItem();
        }

        if (positions.Count > 0)
        {
            writer.SortArrayItems(CollectionsMarshal.AsSpan(positions));
            writer.EndArray();
        }
        else
        {
            writer.WriteEmptyArray();
        }
    }
}
