using System.Numerics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class Matrix3x2Converter : HumanReadableConverter<Matrix3x2>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Matrix3x2 value, HumanReadableSerializerOptions options)
    {
        NumberTupleFormatter.WriteMatrix(
            writer,
            [
                value.M11, value.M12,
                value.M21, value.M22,
                value.M31, value.M32,
            ],
            columnCount: 2);
    }
}
