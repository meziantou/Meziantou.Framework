using System.Xml;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>Converts an XPS document to a PDF document: the text stays text, and the drawings stay vector graphics.</summary>
internal static class XpsConverter
{
    /// <summary>Converts the pages of all the fixed documents of a package, with their links and their outlines.</summary>
    /// <param name="package">The package.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="warn">Receives the warnings: a font or an image that cannot be read.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <exception cref="InvalidDataException">The package is not an XPS document, it has no page, or a page cannot be read.</exception>
    public static PdfDocument Convert(XpsPackage package, ConversionSettings settings, Action<string> warn, CancellationToken cancellationToken)
    {
        var resources = new XpsResources(package, settings, warn);
        while (true)
        {
            var document = ConvertPages(package, resources, warn, cancellationToken);
            if (resources.CheckFonts())
                return document;
        }
    }

    private static PdfDocument ConvertPages(XpsPackage package, XpsResources resources, Action<string> warn, CancellationToken cancellationToken)
    {
        var sequencePartName = package.FindDocumentSequence() ?? throw new InvalidDataException("The file is not an XPS document: it has no sequence of fixed documents");
        var document = new PdfDocument();
        var navigation = new XpsNavigation();
        var documentPartNames = new List<string>();
        foreach (var documentPartName in ReadReferences(package, sequencePartName, "DocumentReference"))
        {
            documentPartNames.Add(documentPartName);
            foreach (var pagePartName in ReadReferences(package, documentPartName, "PageContent"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (document.Pages.Count >= ZipFiles.MaxEntryCount)
                    throw new InvalidDataException($"The document has more than {ZipFiles.MaxEntryCount.ToString(CultureInfo.InvariantCulture)} pages");

                new XpsPageRenderer(document, resources, navigation, documentPartName, pagePartName, cancellationToken).Render(package.ReadXml(pagePartName));
            }
        }

        if (document.Pages.Count is 0)
            throw new InvalidDataException("The document has no page");

        navigation.WriteLinks(document);
        foreach (var documentPartName in documentPartNames)
        {
            AddOutline(package, document, navigation, documentPartName, warn);
        }

        return document;
    }

    /// <summary>Reads the parts that the elements of a part refer to, in order.</summary>
    private static List<string> ReadReferences(XpsPackage package, string partName, string elementName)
    {
        var result = new List<string>();
        if (package.ReadXml(partName).DocumentElement is { } root)
        {
            foreach (var element in XpsElement.Children(root, elementName))
            {
                result.Add(XpsPackage.ResolvePartName(partName, element.GetAttribute("Source")) ?? throw new InvalidDataException($"The '{partName}' part has a {elementName} element without a valid source"));
            }
        }

        return result;
    }

    private static void AddOutline(XpsPackage package, PdfDocument document, XpsNavigation navigation, string documentPartName, Action<string> warn)
    {
        XmlDocument structure;
        string structurePartName;
        try
        {
            if (package.FindDocumentStructure(documentPartName) is not { } partName)
                return;

            structurePartName = partName;
            structure = package.ReadXml(partName);
        }
        catch (InvalidDataException ex)
        {
            warn($"The outline of the document cannot be read: {ex.Message}");
            return;
        }

        // The entries are a flat list: an entry is a child of the last one whose level is lower
        var parents = new Stack<(int Level, PdfOutlineItem Item)>();
        foreach (var entry in Epub.EpubPackage.Descendants(structure.DocumentElement, "OutlineEntry"))
        {
            var title = entry.GetAttribute("Description");
            if (string.IsNullOrWhiteSpace(title))
                continue;

            var level = int.TryParse(entry.GetAttribute("OutlineLevel"), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 1;
            while (parents.TryPeek(out var last) && last.Level >= level)
            {
                parents.Pop();
            }

            var item = new PdfOutlineItem(title, navigation.FindDestination(document, documentPartName, structurePartName, entry.GetAttribute("OutlineTarget")));
            (parents.TryPeek(out var parent) ? parent.Item.Children : document.Outlines).Add(item);
            parents.Push((level, item));
        }
    }
}
