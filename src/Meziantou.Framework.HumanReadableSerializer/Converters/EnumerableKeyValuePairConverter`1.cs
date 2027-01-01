using System.Collections;
using System.Diagnostics;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class EnumerableKeyValuePairConverter<T> : HumanReadableConverter<IEnumerable<KeyValuePair<string, T>>>, IEnumerableConverter
{
    protected override void WriteValue(HumanReadableTextWriter writer, IEnumerable<KeyValuePair<string, T>>? value, HumanReadableSerializerOptions options)
    {
        WriteValueCore(writer, value, options);
    }

    ICollection IEnumerableConverter.ReadItems(object value) => ((IEnumerable<KeyValuePair<string, T>>)value).ToList();

    void IEnumerableConverter.WriteItems(HumanReadableTextWriter writer, ICollection items, HumanReadableSerializerOptions options) => WriteValueCore(writer, (List<KeyValuePair<string, T>>)items, options);

    internal static void WriteValueCore(HumanReadableTextWriter writer, IEnumerable<KeyValuePair<string, T>>? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);
        if (CollectionUtils.IsDefault(value))
        {
            writer.WriteNullValue();
            return;
        }

        var keyOrder = options.DictionaryKeyOrder ?? (CollectionUtils.IsOrderedByHashCode(value) ? StringComparer.Ordinal : null);
        if (keyOrder is not null)
        {
            value = value.OrderBy(value => value.Key, keyOrder);
        }

        var hasItem = false;
        foreach (var prop in value)
        {
            if (!hasItem)
            {
                writer.StartObject();
                hasItem = true;
            }

            writer.WritePropertyName(prop.Key);
            HumanReadableSerializer.Serialize(writer, prop.Value, options);
        }

        if (hasItem)
        {
            writer.EndObject();
        }
        else
        {
            writer.WriteEmptyObject();
        }
    }
}
