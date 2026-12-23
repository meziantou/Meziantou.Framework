using System.Diagnostics;
using System.Xml.Linq;
using Meziantou.Framework.HumanReadable.ValueFormatters;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class XObjectConverter : HumanReadableConverter<XObject>
{
    protected override void WriteValue(HumanReadableTextWriter writer, XObject? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        // XNode.ToString() indents the elements, and XmlFormatter could not tell this whitespace from the whitespace of the document.
        // The other formatters may not indent the text, and XmlFormatter writes a document without a root element as is.
        var text = value is XElement or XDocument { Root: not null } && options.GetFormatter(ValueFormatter.XmlMediaTypeName) is XmlFormatter
            ? ((XNode)value).ToString(SaveOptions.DisableFormatting)
            : value.ToString();
        writer.WriteFormattedValue(ValueFormatter.XmlMediaTypeName, text ?? "");
    }
}
