using System.Numerics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class PlaneConverter : HumanReadableConverter<Plane>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Plane value, HumanReadableSerializerOptions options)
    {
        writer.StartObject();
        writer.WritePropertyName(nameof(Plane.Normal));
        HumanReadableSerializer.Serialize(writer, value.Normal, options);
        writer.WritePropertyName(nameof(Plane.D));
        HumanReadableSerializer.Serialize(writer, value.D, options);
        writer.EndObject();
    }
}
