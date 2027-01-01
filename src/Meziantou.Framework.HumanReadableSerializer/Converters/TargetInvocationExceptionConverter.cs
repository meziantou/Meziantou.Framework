using System.Diagnostics;
using System.Reflection;

namespace Meziantou.Framework.HumanReadable.Converters;
internal sealed class TargetInvocationExceptionConverter : HumanReadableConverter<TargetInvocationException>
{
    protected override void WriteValue(HumanReadableTextWriter writer, TargetInvocationException? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        if (value.InnerException is null)
        {
            // HumanReadableSerializer.Serialize would find this converter again
            options.GetConverter(typeof(Exception)).WriteValue(writer, value, value.GetType(), options);
            return;
        }

        HumanReadableSerializer.Serialize(writer, value.InnerException, options);
    }
}
