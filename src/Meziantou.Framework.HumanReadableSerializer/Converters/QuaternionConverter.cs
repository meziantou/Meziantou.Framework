using System.Numerics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class QuaternionConverter : HumanReadableConverter<Quaternion>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Quaternion value, HumanReadableSerializerOptions options)
    {
        NumberTupleFormatter.WriteValue(writer, [value.X, value.Y, value.Z, value.W]);
    }
}
