using System.IO.Compression;
using System.Xml;
using Meziantou.Framework.FileConversionTool.Epub;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>
/// The package of an XPS (<c>.xps</c>) or OpenXPS (<c>.oxps</c>) document: a zip archive whose parts are linked by relationships
/// (Open Packaging Conventions, ECMA-376 part 2). The names of the parts start with a slash and ignore the case; a part can be
/// split in pieces (<c>name/[0].piece</c>, <c>name/[1].last.piece</c>).
/// </summary>
internal sealed class XpsPackage : IDisposable
{
    private const string RelationshipNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string XpsNamespace = "http://schemas.microsoft.com/xps/2005/06";
    private const string OpenXpsNamespace = "http://schemas.openxps.org/oxps/v1.0";
    private const string CorePropertiesType = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";

    // The characters of an XML part: a page with a large vector drawing has several megabytes of markup
    private const int MaxXmlLength = 64 * 1024 * 1024;

    private readonly ZipArchive _archive;
    private readonly Dictionary<string, List<(int Index, ZipArchiveEntry Entry)>> _parts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Initializes a new instance of the <see cref="XpsPackage"/> class, which disposes the archive.</summary>
    /// <exception cref="InvalidDataException">The archive is not valid, or it has too many entries.</exception>
    public XpsPackage(ZipArchive archive)
    {
        _archive = archive;
        if (archive.Entries.Count > ZipFiles.MaxEntryCount)
            throw new InvalidDataException($"The archive has more than {ZipFiles.MaxEntryCount.ToString(CultureInfo.InvariantCulture)} entries");

        foreach (var entry in archive.Entries)
        {
            var (name, index) = ParseEntryName(entry.FullName);
            if (ResolvePartName("/", name) is not { } partName)
                continue;

            if (!_parts.TryGetValue(partName, out var pieces))
            {
                _parts.Add(partName, pieces = []);
            }

            pieces.Add((index, entry));
        }

        foreach (var pieces in _parts.Values)
        {
            pieces.Sort((left, right) => left.Index.CompareTo(right.Index));
        }
    }

    /// <summary>Gets a value indicating whether the namespace of an element is the one of the XPS or of the OpenXPS markup.</summary>
    public static bool IsXpsNamespace(string namespaceUri) => namespaceUri is XpsNamespace or OpenXpsNamespace;

    /// <summary>Gets a value indicating whether a zip archive is an XPS document: the package has a relationship to a sequence of fixed documents.</summary>
    public static bool IsXpsDocument(Stream stream)
    {
        try
        {
            using var package = new XpsPackage(new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true));
            return package.FindDocumentSequence() is not null;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
        {
            return false;
        }
        finally
        {
            stream.Position = 0;
        }
    }

    /// <summary>Gets the name of the part of the sequence of fixed documents, which is the start of an XPS document, or null.</summary>
    public string? FindDocumentSequence()
        => FindRelationshipTarget("/", type => type is XpsNamespace + "/fixedrepresentation" or OpenXpsNamespace + "/fixedrepresentation");

    /// <summary>Gets the name of the part that holds the outline of a fixed document, or null.</summary>
    public string? FindDocumentStructure(string documentPartName)
        => FindRelationshipTarget(documentPartName, type => type is XpsNamespace + "/documentstructure" or OpenXpsNamespace + "/documentstructure");

    /// <summary>Reads the title and the author of the package.</summary>
    public (string? Title, string? Author) ReadProperties()
    {
        try
        {
            if (FindRelationshipTarget("/", type => type is CorePropertiesType) is not { } partName || !Exists(partName))
                return (null, null);

            var root = ReadXml(partName).DocumentElement;
            return (GetProperty("title"), GetProperty("creator"));

            string? GetProperty(string name)
            {
                var value = EpubPackage.Descendants(root, name).FirstOrDefault()?.InnerText.Trim();
                return string.IsNullOrEmpty(value) ? null : value;
            }
        }
        catch (InvalidDataException)
        {
            // The pages can be read without the properties
            return (null, null);
        }
    }

    public bool Exists(string partName) => _parts.ContainsKey(partName);

    /// <summary>Reads the content of a part.</summary>
    /// <exception cref="InvalidDataException">The part does not exist, is too large, or its data is not valid.</exception>
    public byte[] ReadPart(string partName)
    {
        if (!_parts.TryGetValue(partName, out var pieces))
            throw new InvalidDataException($"The part '{partName}' of the document does not exist");

        // An entry that is not a piece is the whole part
        if (pieces[0].Index < 0)
            return ZipFiles.ReadEntry(pieces[0].Entry);

        using var result = new MemoryStream();
        foreach (var (_, entry) in pieces)
        {
            result.Write(ZipFiles.ReadEntry(entry, ZipFiles.MaxEntryLength - (int)result.Length));
        }

        return result.ToArray();
    }

    /// <summary>Reads an XML part. DTDs are ignored and no external resource is loaded.</summary>
    /// <exception cref="InvalidDataException">The part does not exist, is too large, or is not well-formed XML.</exception>
    public XmlDocument ReadXml(string partName) => EpubPackage.ParseXml(ReadPart(partName), partName, MaxXmlLength);

    /// <summary>
    /// Resolves a reference to a part against the part it is in. Returns null when the reference is not to a part of the package: it has
    /// a scheme, or it is empty. The fragment is ignored.
    /// </summary>
    public static string? ResolvePartName(string basePartName, string reference)
    {
        var path = reference.Trim();
        var end = path.IndexOfAny(['#', '?']);
        if (end >= 0)
        {
            path = path[..end];
        }

        if (path.Length is 0 || path.Contains(':', StringComparison.Ordinal))
            return null;

        path = Uri.UnescapeDataString(path.Replace('\\', '/'));
        var segments = new List<string>();
        if (!path.StartsWith('/', StringComparison.Ordinal))
        {
            segments.AddRange(basePartName[..(basePartName.LastIndexOf('/', StringComparison.Ordinal) + 1)].Split('/', StringSplitOptions.RemoveEmptyEntries));
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment is "..")
            {
                // As in a URL, the parent of the root is the root
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }
            }
            else if (segment is not ("" or "."))
            {
                segments.Add(segment);
            }
        }

        return segments.Count is 0 ? null : "/" + string.Join('/', segments);
    }

    public void Dispose() => _archive.Dispose();

    /// <summary>Gets the name of the part of an entry, and the index of its piece, or -1 when the entry is the whole part.</summary>
    private static (string PartName, int PieceIndex) ParseEntryName(string name)
    {
        if (name.EndsWith(".piece", StringComparison.OrdinalIgnoreCase) && name.LastIndexOf("/[", StringComparison.Ordinal) is var start and >= 0)
        {
            var end = name.IndexOf(']', start, StringComparison.Ordinal);
            if (end >= 0 && int.TryParse(name.AsSpan((start + 2)..end), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                return (name[..start], index);
        }

        return (name, -1);
    }

    private string? FindRelationshipTarget(string sourcePartName, Func<string, bool> matchType)
    {
        var separator = sourcePartName.LastIndexOf('/', StringComparison.Ordinal) + 1;
        var partName = $"{sourcePartName[..separator]}_rels/{sourcePartName[separator..]}.rels";
        if (!Exists(partName))
            return null;

        foreach (var element in EpubPackage.Descendants(ReadXml(partName).DocumentElement, "Relationship"))
        {
            if (element.NamespaceURI is RelationshipNamespace && matchType(element.GetAttribute("Type")) && element.GetAttribute("TargetMode") is not "External")
                return ResolvePartName(sourcePartName, element.GetAttribute("Target"));
        }

        return null;
    }
}
