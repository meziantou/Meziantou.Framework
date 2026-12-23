using System.Numerics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class Vector4Converter : HumanReadableConverter<Vector4>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Vector4 value, HumanReadableSerializerOptions options)
    {
        NumberTupleFormatter.WriteValue(writer, [value.X, value.Y, value.Z, value.W]);
    }
}
