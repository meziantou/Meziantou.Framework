using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class EnumerableConverter<T> : HumanReadableConverter<IEnumerable<T>>, IEnumerableConverter
{
    protected override void WriteValue(HumanReadableTextWriter writer, IEnumerable<T>? value, HumanReadableSerializerOptions options)
    {
        WriteValueCore(writer, value, options);
    }

    ICollection IEnumerableConverter.ReadItems(object value) => ((IEnumerable<T>)value).ToList();

    void IEnumerableConverter.WriteItems(HumanReadableTextWriter writer, ICollection items, HumanReadableSerializerOptions options) => WriteValueCore(writer, (List<T>)items, options);

    internal static void WriteValueCore(HumanReadableTextWriter writer, IEnumerable<T>? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        if (CollectionUtils.IsDefault(value))
        {
            writer.WriteNullValue();
            return;
        }

        WriteItems(writer, value, CollectionUtils.IsOrderedByHashCode(value), options);
    }

    internal static void WriteItems(HumanReadableTextWriter writer, IEnumerable<T> items, bool isOrderedByHashCode, HumanReadableSerializerOptions options)
    {
        if (isOrderedByHashCode)
        {
            WriteUnorderedItems(writer, items, options);
            return;
        }

        var hasItem = false;

        foreach (var item in items)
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
