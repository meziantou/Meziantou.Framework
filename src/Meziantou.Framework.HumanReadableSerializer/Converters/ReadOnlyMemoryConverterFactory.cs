namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class ReadOnlyMemoryConverterFactory : HumanReadableConverterFactory
{
    public override bool CanConvert(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>);

    public override HumanReadableConverter? CreateConverter(Type typeToConvert, HumanReadableSerializerOptions options)
    {
        if (typeToConvert == typeof(ReadOnlyMemory<char>))
            return new ReadOnlyMemoryCharConverter();

        if (typeToConvert == typeof(ReadOnlyMemory<byte>))
            return new ReadOnlyMemoryByteConverter();

        return (HumanReadableConverter?)Activator.CreateInstance(typeof(ReadOnlyMemoryConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]));
    }

    [SuppressMessage("Performance", "CA1812", Justification = "The class is instantiated using Activator.CreateInstance")]
    private sealed class ReadOnlyMemoryConverter<T> : HumanReadableConverter<ReadOnlyMemory<T>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, ReadOnlyMemory<T> value, HumanReadableSerializerOptions options)
        {
            if (value.IsEmpty)
            {
                writer.WriteEmptyArray();
            }
            else
            {
                writer.StartArray();
                foreach (var item in value.Span)
                {
                    writer.StartArrayItem();
                    HumanReadableSerializer.Serialize(writer, item, item?.GetType() ?? typeof(T), options);
                    writer.EndArrayItem();
                }

                writer.EndArray();
            }
        }
    }

    private sealed class ReadOnlyMemoryByteConverter : HumanReadableConverter<ReadOnlyMemory<byte>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, ReadOnlyMemory<byte> value, HumanReadableSerializerOptions options)
        {
            writer.WriteValue(Convert.ToBase64String(value.Span));
        }
    }

    private sealed class ReadOnlyMemoryCharConverter : HumanReadableConverter<ReadOnlyMemory<char>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, ReadOnlyMemory<char> value, HumanReadableSerializerOptions options)
        {
            writer.WriteTextValue(value.Span);
        }
    }
}
