using System.Numerics;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class VectorConverterFactory : HumanReadableConverterFactory
{
    // The members of a vector whose elements are not numbers (e.g. Vector128<bool>) throw, including Count
    public override bool CanConvert(Type type) => GetConverterType(type) is not null && type.GetProperty(nameof(Vector<>.IsSupported))?.GetValue(obj: null) is true;

    public override HumanReadableConverter? CreateConverter(Type typeToConvert, HumanReadableSerializerOptions options)
    {
        return (HumanReadableConverter?)Activator.CreateInstance(GetConverterType(typeToConvert)!.MakeGenericType(typeToConvert.GetGenericArguments()[0]));
    }

    private static Type? GetConverterType(Type type)
    {
        if (!type.IsGenericType)
            return null;

        var definition = type.GetGenericTypeDefinition();
        return definition switch
        {
            _ when definition == typeof(Vector<>) => typeof(VectorConverter<>),
            _ when definition == typeof(Vector64<>) => typeof(Vector64Converter<>),
            _ when definition == typeof(Vector128<>) => typeof(Vector128Converter<>),
            _ when definition == typeof(Vector256<>) => typeof(Vector256Converter<>),
            _ when definition == typeof(Vector512<>) => typeof(Vector512Converter<>),
            _ => null,
        };
    }

    [SuppressMessage("Performance", "CA1812", Justification = "The class is instantiated using Activator.CreateInstance")]
    private sealed class VectorConverter<T> : HumanReadableConverter<Vector<T>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, Vector<T> value, HumanReadableSerializerOptions options)
        {
            var items = new T[Vector<T>.Count];
            value.CopyTo(items);
            NumberTupleFormatter.WriteValue<T>(writer, items);
        }
    }

    [SuppressMessage("Performance", "CA1812", Justification = "The class is instantiated using Activator.CreateInstance")]
    private sealed class Vector64Converter<T> : HumanReadableConverter<Vector64<T>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, Vector64<T> value, HumanReadableSerializerOptions options)
        {
            var items = new T[Vector64<T>.Count];
            value.CopyTo(items);
            NumberTupleFormatter.WriteValue<T>(writer, items);
        }
    }

    [SuppressMessage("Performance", "CA1812", Justification = "The class is instantiated using Activator.CreateInstance")]
    private sealed class Vector128Converter<T> : HumanReadableConverter<Vector128<T>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, Vector128<T> value, HumanReadableSerializerOptions options)
        {
            var items = new T[Vector128<T>.Count];
            value.CopyTo(items);
            NumberTupleFormatter.WriteValue<T>(writer, items);
        }
    }

    [SuppressMessage("Performance", "CA1812", Justification = "The class is instantiated using Activator.CreateInstance")]
    private sealed class Vector256Converter<T> : HumanReadableConverter<Vector256<T>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, Vector256<T> value, HumanReadableSerializerOptions options)
        {
            var items = new T[Vector256<T>.Count];
            value.CopyTo(items);
            NumberTupleFormatter.WriteValue<T>(writer, items);
        }
    }

    [SuppressMessage("Performance", "CA1812", Justification = "The class is instantiated using Activator.CreateInstance")]
    private sealed class Vector512Converter<T> : HumanReadableConverter<Vector512<T>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, Vector512<T> value, HumanReadableSerializerOptions options)
        {
            var items = new T[Vector512<T>.Count];
            value.CopyTo(items);
            NumberTupleFormatter.WriteValue<T>(writer, items);
        }
    }
}
