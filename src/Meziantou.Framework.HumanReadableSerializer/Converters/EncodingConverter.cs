using System.Diagnostics;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class EncodingConverter : HumanReadableConverter<Encoding>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Encoding? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);
        writer.WriteValue(GetName(value));
    }

    private static string GetName(Encoding encoding)
    {
        try
        {
            return encoding.WebName;
        }
        catch (NotSupportedException)
        {
            // A custom encoding that does not override WebName, and whose code page is unknown
            return TypeUtils.GetHumanDisplayName(encoding.GetType());
        }
    }
}
