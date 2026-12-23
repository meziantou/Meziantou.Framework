using System.Numerics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class Vector2Converter : HumanReadableConverter<Vector2>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Vector2 value, HumanReadableSerializerOptions options)
    {
        NumberTupleFormatter.WriteValue(writer, [value.X, value.Y]);
    }
}
