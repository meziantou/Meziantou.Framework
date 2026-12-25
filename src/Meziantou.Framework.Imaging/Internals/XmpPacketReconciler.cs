using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Makes the properties of an XMP packet that describe the file agree with the file being written, as
/// <see cref="ExifTiff.Rewrite"/> does for EXIF data:
/// <list type="bullet">
/// <item>existing <c>tiff:Orientation</c> properties get the authoritative typed value: some readers use them when the file has no other orientation;</item>
/// <item>existing dimensions (<c>tiff:ImageWidth</c>, <c>tiff:ImageLength</c>, <c>exif:PixelXDimension</c> and
/// <c>exif:PixelYDimension</c>) get the size of the image;</item>
/// <item>a <c>Container:Directory</c> that lists the gain map of an Ultra HDR file is removed with the <c>hdrgm</c> properties:
/// the gain map is not in the written image (<see cref="GainMapMetadataWriter"/> adds them again to the files that have one).</item>
/// </list>
/// </summary>
/// <remarks>
/// Only the properties of the descriptions of the <c>rdf:RDF</c> element are changed, not those of the structures inside them
/// (the versions of the image, the documents it is made from). The other bytes of the packet are kept as they are, and so is a
/// packet that is not well-formed XML.
/// </remarks>
internal static class XmpPacketReconciler
{
    private const string TiffNamespace = "http://ns.adobe.com/tiff/1.0/";
    private const string ExifNamespace = "http://ns.adobe.com/exif/1.0/";

    /// <summary>Gets the packet to write for an image.</summary>
    /// <param name="profile">The packet of the image.</param>
    /// <param name="orientation">The orientation of the stored pixels.</param>
    /// <param name="size">The size of the image, or <see langword="null"/> to keep the dimensions of the packet.</param>
    /// <returns><paramref name="profile"/> itself when it agrees with the image, or a changed copy.</returns>
    public static XmpProfile Reconcile(XmpProfile profile, ExifOrientation orientation, Size? size)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var data = profile.Data.Span;
        if (data.IndexOf("http://ns.adobe.com/tiff/1.0/"u8) < 0 && data.IndexOf("http://ns.adobe.com/exif/1.0/"u8) < 0 && data.IndexOf("http://ns.google.com/photos/1.0/container/"u8) < 0)
            return profile;

        var text = Encoding.UTF8.GetString(data);
        List<Edit>? edits;
        try
        {
            edits = new Scanner(text, orientation, size).GetEdits();
        }
        catch (XmlException)
        {
            return profile;
        }

        if (edits is null or [])
            return profile;

        var builder = new StringBuilder(text.Length);
        var position = 0;
        foreach (var edit in edits)
        {
            builder.Append(text, position, edit.Start - position).Append(edit.Replacement);
            position = edit.End;
        }

        builder.Append(text, position, text.Length - position);
        return new XmpProfile(MetadataBlob.FromOwnedArray(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Edit(int Start, int End, string Replacement, bool IsGainMap);

    /// <summary>Finds the properties to change with an XML reader, whose line information gives their position in the text.</summary>
    private sealed class Scanner(string text, ExifOrientation orientation, Size? size)
    {
        private readonly List<Edit> _edits = [];
        private int _line = 1;
        private int _lineStart;
        private bool _listsGainMap;

        /// <summary>Gets the changes, in the order of the text, or <see langword="null"/> when a property is not where the reader reports it.</summary>
        public List<Edit>? GetEdits()
        {
            // A byte order mark is not part of the document
            var origin = text is ['\uFEFF', ..] ? 1 : 0;
            _lineStart = origin;
            using var input = new StringReader(text);
            if (origin > 0)
            {
                _ = input.Read();
            }

            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var rdfDepth = -1;
            var inDescription = false;
            while (reader.Read())
            {
                if (reader.NodeType is not XmlNodeType.Element)
                    continue;

                if (rdfDepth < 0 || reader.Depth <= rdfDepth)
                {
                    rdfDepth = reader is { LocalName: "RDF", NamespaceURI: GainMapMetadataWriter.RdfNamespace } ? reader.Depth : -1;
                    inDescription = false;
                }
                else if (reader.Depth == rdfDepth + 1)
                {
                    inDescription = reader is { LocalName: "Description", NamespaceURI: GainMapMetadataWriter.RdfNamespace };
                    if (inDescription && !ReadAttributes(reader))
                        return null;
                }
                else if (inDescription && reader.Depth == rdfDepth + 2 && !ReadElement(reader))
                {
                    return null;
                }
            }

            if (!_listsGainMap)
            {
                _edits.RemoveAll(static edit => edit.IsGainMap);
            }

            return _edits;
        }

        private bool ReadAttributes(XmlReader reader)
        {
            while (reader.MoveToNextAttribute())
            {
                var isGainMap = GainMapMetadataWriter.IsGainMapNamespace(reader.NamespaceURI);
                var replacement = isGainMap ? "" : GetValue(reader);
                if (replacement is null || (!isGainMap && HasValue(reader.Value, replacement)))
                    continue;

                // Name = "value", with either quotes: a name has no equals sign and a value has no quote of its own kind
                if (GetPosition(reader) is not { } start)
                    return false;

                var open = text.AsSpan(start).IndexOfAny('"', '\'') + start;
                if (open < start)
                    return false;

                var close = text.AsSpan(open + 1).IndexOf(text[open]) + open + 1;
                if (close <= open)
                    return false;

                if (isGainMap)
                {
                    while (char.IsWhiteSpace(text[start - 1]))
                    {
                        start--;
                    }

                    _edits.Add(new Edit(start, close + 1, "", IsGainMap: true));
                }
                else
                {
                    _edits.Add(new Edit(open + 1, close, replacement, IsGainMap: false));
                }
            }

            _ = reader.MoveToElement();
            return true;
        }

        private bool ReadElement(XmlReader reader)
        {
            var isGainMap = GainMapMetadataWriter.IsGainMapNamespace(reader.NamespaceURI);
            var replacement = isGainMap ? "" : GetValue(reader);
            if (replacement is null)
                return true;

            if (GetPosition(reader) is not { } name)
                return false;

            var isDirectory = reader is { LocalName: "Directory", NamespaceURI: GainMapMetadataWriter.ContainerNamespace };
            var contentStart = FindTagEnd(name);
            var end = contentStart;
            if (!reader.IsEmptyElement)
            {
                var depth = reader.Depth;
                var value = new StringBuilder();
                var hasChildren = false;
                var isSemantic = false;
                while (reader.Read() && !(reader.NodeType is XmlNodeType.EndElement && reader.Depth == depth))
                {
                    if (reader.NodeType is XmlNodeType.Element)
                    {
                        hasChildren = true;
                        isSemantic = reader is { LocalName: "Semantic", IsEmptyElement: false, NamespaceURI: GainMapMetadataWriter.ItemNamespace };
                        _listsGainMap |= isDirectory && reader.GetAttribute("Semantic", GainMapMetadataWriter.ItemNamespace) is "GainMap";
                    }
                    else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                    {
                        value.Append(reader.Value);
                        _listsGainMap |= isDirectory && isSemantic && reader.Value.AsSpan().Trim() is "GainMap";
                    }
                    else if (reader.NodeType is XmlNodeType.EndElement)
                    {
                        isSemantic = false;
                    }
                }

                if (GetPosition(reader) is not { } endName)
                    return false;

                // A property with qualifiers is a structure: its value is not the text of the element
                if (!isGainMap)
                {
                    if (!hasChildren && !HasValue(value.ToString(), replacement))
                    {
                        _edits.Add(new Edit(contentStart, endName - 2, replacement, IsGainMap: false));
                    }

                    return true;
                }

                end = FindTagEnd(endName);
            }

            if (isGainMap)
            {
                _edits.Add(new Edit(name - 1, end, "", IsGainMap: true));
            }

            return true;
        }

        /// <summary>Gets the value that the property of the current node must have, or <see langword="null"/> when any value is right.</summary>
        private string? GetValue(XmlReader reader)
        {
            int? value = (reader.NamespaceURI, reader.LocalName) switch
            {
                (TiffNamespace, "Orientation") => (int)orientation,
                (TiffNamespace, "ImageWidth") or (ExifNamespace, "PixelXDimension") => size?.Width,
                (TiffNamespace, "ImageLength") or (ExifNamespace, "PixelYDimension") => size?.Height,
                _ => null,
            };

            return value?.ToString(CultureInfo.InvariantCulture);
        }

        private static bool HasValue(string value, string expected) => value.AsSpan().Trim().SequenceEqual(expected);

        /// <summary>Gets the position of the name of the current node, or <see langword="null"/> when the text has another name there.</summary>
        private int? GetPosition(XmlReader reader)
        {
            var (line, column) = reader is IXmlLineInfo info ? (info.LineNumber, info.LinePosition) : (0, 0);
            while (_line < line)
            {
                var lineBreak = text.AsSpan(_lineStart).IndexOfAny('\r', '\n');
                if (lineBreak < 0)
                    return null;

                lineBreak += _lineStart;
                _lineStart = lineBreak + (text.AsSpan(lineBreak).StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1);
                _line++;
            }

            var position = _lineStart + column - 1;
            return _line == line && position > 0 && position < text.Length && text.AsSpan(position).StartsWith(reader.Name, StringComparison.Ordinal) ? position : null;
        }

        /// <summary>Gets the position after the tag whose name is at a position: attribute values can contain <c>&gt;</c>.</summary>
        private int FindTagEnd(int position)
        {
            while (text[position] is not '>')
            {
                position = text[position] is '"' or '\'' ? text.AsSpan(position + 1).IndexOf(text[position]) + position + 2 : position + 1;
            }

            return position + 1;
        }
    }
}
