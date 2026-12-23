using System.Numerics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class Matrix4x4Converter : HumanReadableConverter<Matrix4x4>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Matrix4x4 value, HumanReadableSerializerOptions options)
    {
        NumberTupleFormatter.WriteMatrix(
            writer,
            [
                value.M11, value.M12, value.M13, value.M14,
                value.M21, value.M22, value.M23, value.M24,
                value.M31, value.M32, value.M33, value.M34,
                value.M41, value.M42, value.M43, value.M44,
            ],
            columnCount: 4);
    }
}
