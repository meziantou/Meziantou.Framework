using System.Globalization;
using System.Text;
using System.Xml;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Reads the elements of the XML formats that are read forward: GPX and TCX.</summary>
internal static class XmlElementReader
{
    /// <summary>
    /// Creates the settings of the readers. The DTD is ignored rather than prohibited, so a document with a DOCTYPE is still
    /// read; it is never processed, so no entity is expanded and no external resource is loaded.
    /// </summary>
    public static XmlReaderSettings CreateSettings() => new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
        CloseInput = false,
    };

    /// <summary>Moves to the first child element of the current element, or after the element when it has none.</summary>
    public static bool MoveToFirstChild(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return false;
        }

        reader.Read();
        return MoveToNextChild(reader);
    }

    /// <summary>Moves to the next child element, or after the end of the parent element when there is none.</summary>
    public static bool MoveToNextChild(XmlReader reader)
    {
        while (true)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    return true;
                case XmlNodeType.EndElement:
                    reader.Read();
                    return false;
                default:
                    if (!reader.Read())
                        throw new FormatException("The document ends before the end of an element.");

                    break;
            }
        }
    }

    /// <summary>Reads the text of the current element and moves after it. The text is <see langword="null"/> when the element has child elements.</summary>
    public static string? ReadOptionalText(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return "";
        }

        reader.Read();
        string? text = null;
        StringBuilder? builder = null;
        var isValid = true;
        while (true)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.EndElement:
                    reader.Read();
                    return isValid ? builder?.ToString() ?? text ?? "" : null;

                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace:
                    if (text is null)
                    {
                        text = reader.Value;
                    }
                    else
                    {
                        builder ??= new StringBuilder(text);
                        builder.Append(reader.Value);
                    }

                    break;

                case XmlNodeType.Element:
                    isValid = false;
                    reader.Skip();
                    continue;
            }

            if (!reader.Read())
                throw new FormatException("The document ends before the end of an element.");
        }
    }

    /// <summary>Reads the finite number of the current element and moves after it. Anything else is <see langword="null"/>.</summary>
    public static double? ReadOptionalNumber(XmlReader reader)
    {
        return double.TryParse(ReadOptionalText(reader), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    }

    public static double ParseCoordinate(string? text, string element, string attribute, double limit)
    {
        if (text is null)
            throw new FormatException($"A '{element}' element must have a '{attribute}' attribute.");

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !(Math.Abs(value) <= limit))
            throw new FormatException($"The '{attribute}' attribute of a '{element}' element must be a number from -{limit} to {limit}: '{text}'.");

        return value;
    }

    public static double ParseNumber(string text, string element)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            throw new FormatException($"The '{element}' element must be a number: '{text}'.");

        return value;
    }

    public static DateTimeOffset ParseTime(string text, string element)
    {
        if (!TryParseTime(text, out var value))
            throw new FormatException($"The '{element}' element must be a date and a time: '{text}'.");

        return value;
    }

    public static bool TryParseTime(string? text, out DateTimeOffset value) => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out value);
}
