using System.Numerics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class Vector3Converter : HumanReadableConverter<Vector3>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Vector3 value, HumanReadableSerializerOptions options)
    {
        NumberTupleFormatter.WriteValue(writer, [value.X, value.Y, value.Z]);
    }
}
