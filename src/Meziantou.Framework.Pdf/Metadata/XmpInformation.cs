using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Meziantou.Framework.Pdf.Metadata;

/// <summary>
/// The properties of an XMP packet that have an entry in the document information dictionary (ISO 19005-1, 6.7.3), each in
/// the form the writer gives it, or <see langword="null"/> when the packet has no usable value.
/// </summary>
internal sealed class XmpInformation
{
    private static readonly XNamespace Rdf = XmpPacketWriter.RdfNamespace;
    private static readonly XNamespace DublinCore = XmpPacketWriter.DublinCoreNamespace;
    private static readonly XNamespace Pdf = XmpPacketWriter.PdfNamespace;
    private static readonly XNamespace Xmp = XmpPacketWriter.XmpNamespace;

    // ISO 16684-1, 8.2.1.2: the parts of a date can be missing from the end, and the time zone too
    private static readonly string[] DateTimeFormats = ["yyyy-MM-dd'T'HH:mmzzz", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"];
    private static readonly string[] PartialDateFormats = ["yyyy", "yyyy-MM", "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"];

    public static readonly XName TitleName = DublinCore + "title";
    public static readonly XName AuthorName = DublinCore + "creator";
    public static readonly XName SubjectName = DublinCore + "description";
    public static readonly XName KeywordsName = Pdf + "Keywords";
    public static readonly XName ProducerName = Pdf + "Producer";
    public static readonly XName TrappedName = Pdf + "Trapped";
    public static readonly XName CreatorName = Xmp + "CreatorTool";
    public static readonly XName CreationDateName = Xmp + "CreateDate";
    public static readonly XName ModificationDateName = Xmp + "ModifyDate";

    public XElement? Title { get; private set; }

    public XElement? Author { get; private set; }

    public XElement? Subject { get; private set; }

    public XElement? Keywords { get; private set; }

    public XElement? Producer { get; private set; }

    public XElement? Trapped { get; private set; }

    public XElement? Creator { get; private set; }

    public XElement? CreationDate { get; private set; }

    public XElement? ModificationDate { get; private set; }

    /// <summary>Reads the properties of a packet; the first value of a property is used.</summary>
    public static XmpInformation Read(XDocument packet)
    {
        var result = new XmpInformation();
        foreach (var description in XmpPacketWriter.GetDescriptions(packet))
        {
            // The abbreviated form: the simple properties are attributes of rdf:Description
            foreach (var attribute in description.Attributes())
            {
                result.Add(attribute.Name, new XElement(attribute.Name, attribute.Value));
            }

            foreach (var element in description.Elements())
            {
                result.Add(element.Name, element);
            }
        }

        return result;
    }

    /// <summary>Gets the text of a property: the default language of a text with alternatives, the only item of a list; <see langword="null"/> for a list of several items.</summary>
    public static string? GetText(XElement? property)
    {
        if (property is null)
            return null;

        if (property.Element(Rdf + "Alt") is { } alternatives)
            return GetDefaultItem(alternatives)?.Value;

        if (property.Element(Rdf + "Seq") is { } list)
            return list.Elements().Count() == 1 ? list.Value : null;

        return property.Value;
    }

    /// <summary>Gets a date that has a time and a time zone, the only ones that an information dictionary holds without adding to them.</summary>
    public static DateTimeOffset? GetDate(XElement? property)
        => DateTimeOffset.TryParseExact(ToOffset(GetText(property)), DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private void Add(XName name, XElement property)
    {
        if (name == TitleName)
        {
            Title ??= ReadLanguageAlternatives(property);
        }
        else if (name == AuthorName)
        {
            Author ??= ReadList(property);
        }
        else if (name == SubjectName)
        {
            Subject ??= ReadLanguageAlternatives(property);
        }
        else if (name == KeywordsName)
        {
            Keywords ??= ReadSimple(property);
        }
        else if (name == ProducerName)
        {
            Producer ??= ReadSimple(property);
        }
        else if (name == TrappedName)
        {
            Trapped ??= ReadSimple(property);
        }
        else if (name == CreatorName)
        {
            Creator ??= ReadSimple(property);
        }
        else if (name == CreationDateName)
        {
            CreationDate ??= ReadDate(property);
        }
        else if (name == ModificationDateName)
        {
            ModificationDate ??= ReadDate(property);
        }
    }

    private static XElement? ReadLanguageAlternatives(XElement property)
    {
        var alternatives = property.Element(Rdf + "Alt") ?? property.Element(Rdf + "Seq") ?? property.Element(Rdf + "Bag");
        if (alternatives is null)
            return ReadSimple(property) is { } simple ? XmpPacketWriter.CreateLanguageAlternative(property.Name, simple.Value) : null;

        if (GetDefaultItem(alternatives) is not { Value: { Length: > 0 } text } defaultItem || string.IsNullOrWhiteSpace(text))
            return null;

        // ISO 16684-1, 8.2.2.4: the default language is the first item, and each language has one item
        var result = XmpPacketWriter.CreateLanguageAlternative(property.Name, text);
        var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "x-default" };
        foreach (var item in alternatives.Elements(Rdf + "li"))
        {
            if (item != defaultItem && !item.HasElements && !string.IsNullOrWhiteSpace(item.Value) && item.Attribute(XNamespace.Xml + "lang")?.Value is { Length: > 0 } language && languages.Add(language))
            {
                result.Element(Rdf + "Alt")!.Add(XmpPacketWriter.CreateLanguageItem(language, item.Value));
            }
        }

        return result;
    }

    private static XElement? ReadList(XElement property)
    {
        var list = property.Element(Rdf + "Seq") ?? property.Element(Rdf + "Bag") ?? property.Element(Rdf + "Alt");
        if (list is null)
            return ReadSimple(property) is { } simple ? XmpPacketWriter.CreateList(property.Name, [simple.Value]) : null;

        var items = list.Elements(Rdf + "li").Where(item => !item.HasElements && !string.IsNullOrWhiteSpace(item.Value)).Select(item => item.Value).ToList();
        return items.Count > 0 ? XmpPacketWriter.CreateList(property.Name, items) : null;
    }

    private static XElement? ReadSimple(XElement property)
        => property.HasElements || string.IsNullOrWhiteSpace(property.Value) ? null : new XElement(property.Name, property.Value);

    private static XElement? ReadDate(XElement property)
    {
        if (ReadSimple(property) is not { } simple)
            return null;

        var text = simple.Value.Trim();
        return DateTimeOffset.TryParseExact(ToOffset(text), DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || DateTime.TryParseExact(text, PartialDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? new XElement(property.Name, text)
            : null;
    }

    private static XElement? GetDefaultItem(XElement alternatives)
    {
        XElement? first = null;
        foreach (var item in alternatives.Elements(Rdf + "li"))
        {
            if (item.HasElements)
                continue;

            if (string.Equals(item.Attribute(XNamespace.Xml + "lang")?.Value, "x-default", StringComparison.OrdinalIgnoreCase))
                return item;

            first ??= item;
        }

        return first;
    }

    private static string? ToOffset(string? date) => date is [.. var local, 'Z'] ? local + "+00:00" : date;
}
