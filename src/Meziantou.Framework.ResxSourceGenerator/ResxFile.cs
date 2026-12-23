using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework.Collections;
using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>
/// The content of a resx file. It is compared by value, so the code is only generated again when the resources change.
/// </summary>
/// <param name="Error">The reason why the file cannot be read. There are no entries in this case.</param>
internal sealed record ResxFile(string Path, ImmutableEquatableArray<ResxEntry> Entries, ResxError? Error)
{
    private static readonly XName ParameterElementName = XName.Get("parameter", "https://meziantou.net/meziantou.framework/resxgenerator");

    /// <param name="includePositions">
    /// The positions are only useful to report diagnostics. The generator does not read them, as adding a line at the
    /// start of the file would change all the entries.
    /// </param>
    public static ResxFile Load(AdditionalText file, bool includePositions, CancellationToken cancellationToken)
    {
        var content = file.GetText(cancellationToken);
        return Parse(file.Path, content?.ToString(), includePositions);
    }

    public static ResxFile Parse(string path, string? content, bool includePositions)
    {
        if (content is null)
            return new ResxFile(path, [], Error: null);

        XDocument document;
        try
        {
            document = XDocument.Parse(content, includePositions ? LoadOptions.SetLineInfo : LoadOptions.None);
        }
        catch (XmlException ex)
        {
            return new ResxFile(path, [], new ResxError(ex.Message, new ResxPosition(ex.LineNumber, ex.LinePosition)));
        }

        var root = document.Root;
        if (root is null || root.Name != "root")
            return new ResxFile(path, [], Error: null);

        var entries = new List<ResxEntry>();
        foreach (var element in root.Elements("data"))
        {
            var name = element.Attribute("name")?.Value;
            if (string.IsNullOrEmpty(name))
                continue;

            var parameters = element.Elements(ParameterElementName)
                .Select(parameter => new ResxParameter(parameter.Attribute("name")?.Value, parameter.Attribute("typename")?.Value, parameter.Attribute("comment")?.Value))
                .ToImmutableEquatableArray();

            var lineInfo = (IXmlLineInfo)element;
            entries.Add(new ResxEntry(
                name,
                Value: element.Element("value")?.Value,
                Comment: element.Element("comment")?.Value ?? element.Attribute("comment")?.Value,
                Type: element.Attribute("type")?.Value,
                MimeType: element.Attribute("mimetype")?.Value,
                parameters,
                new ResxPosition(lineInfo.LineNumber, lineInfo.LinePosition)));
        }

        return new ResxFile(path, entries.ToImmutableEquatableArray(), Error: null);
    }
}
