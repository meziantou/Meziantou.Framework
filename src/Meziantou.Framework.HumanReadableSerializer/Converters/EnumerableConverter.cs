using System.Collections;
using System.Diagnostics;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class EnumerableConverter : HumanReadableConverter, IEnumerableConverter
{
    public override bool CanConvert(Type type) => typeof(IEnumerable).IsAssignableFrom(type);

    public override void WriteValue(HumanReadableTextWriter writer, object? value, Type valueType, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        // A value serialized as IEnumerable
        if (CollectionUtils.IsDefault(value))
        {
            writer.WriteNullValue();
            return;
        }

        WriteItems(writer, (IEnumerable)value, options);
    }

    ICollection IEnumerableConverter.ReadItems(object value) => ((IEnumerable)value).Cast<object?>().ToList();

    void IEnumerableConverter.WriteItems(HumanReadableTextWriter writer, ICollection items, HumanReadableSerializerOptions options) => WriteItems(writer, items, options);

    private static void WriteItems(HumanReadableTextWriter writer, IEnumerable items, HumanReadableSerializerOptions options)
    {
        var hasItem = false;

        foreach (var item in items)
        {
            if (!hasItem)
            {
                writer.StartArray();
                hasItem = true;
            }

            writer.StartArrayItem();
            HumanReadableSerializer.Serialize(writer, item, options);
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
}
