using System.Runtime.InteropServices;
using System.Text;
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
        var edits = new Scanner(text, orientation, size).GetEdits();
        if (edits is null or [])
            return profile;

        var builder = new StringBuilder(text.Length);
        var position = 0;
        foreach (var edit in edits)
        {
            builder.Append(text, position, edit.Start - position).Append(edit.Replacement);
            position = edit.End;
            if (edit.Replacement is "")
            {
                XmlScanner.AppendJoinedText(builder, text, ref position);
            }
        }

        builder.Append(text, position, text.Length - position);
        return new XmpProfile(MetadataBlob.FromOwnedArray(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Edit(int Start, int End, string Replacement, bool IsGainMap);

    /// <summary>Finds the properties to change.</summary>
    private sealed class Scanner(string text, ExifOrientation orientation, Size? size)
    {
        private readonly List<Edit> _edits = [];
        private bool _listsGainMap;

        /// <summary>Gets the changes, in the order of the text, or <see langword="null"/> when the packet is not well-formed.</summary>
        public List<Edit>? GetEdits()
        {
            // A byte order mark is not part of the document
            var reader = new XmlScanner(text, start: text is ['\uFEFF', ..] ? 1 : 0);
            var rdfDepth = -1;
            var inDescription = false;
            while (reader.Read())
            {
                if (reader.NodeType is not XmlScannerNodeType.Element)
                    continue;

                if (rdfDepth < 0 || reader.Depth <= rdfDepth)
                {
                    rdfDepth = reader is { LocalName: "RDF", NamespaceUri: GainMapMetadataWriter.RdfNamespace } ? reader.Depth : -1;
                    inDescription = false;
                }
                else if (reader.Depth == rdfDepth + 1)
                {
                    inDescription = reader is { LocalName: "Description", NamespaceUri: GainMapMetadataWriter.RdfNamespace };
                    if (inDescription)
                    {
                        ReadAttributes(reader);
                    }
                }
                else if (inDescription && reader.Depth == rdfDepth + 2)
                {
                    ReadElement(reader);
                }
            }

            if (reader.IsMalformed)
                return null;

            if (!_listsGainMap)
            {
                _edits.RemoveAll(static edit => edit.IsGainMap);
            }

            return _edits;
        }

        private void ReadAttributes(XmlScanner reader)
        {
            foreach (var attribute in reader.Attributes)
            {
                var namespaceUri = reader.GetNamespaceUri(attribute);
                if (GainMapMetadataWriter.IsGainMapNamespace(namespaceUri))
                {
                    // With the whitespace that precedes it, and its closing quote
                    var start = text.AsSpan(0, attribute.Start).TrimEnd().Length;
                    _edits.Add(new Edit(start, attribute.ValueEnd + 1, "", IsGainMap: true));
                }
                else if (GetValue(namespaceUri, reader.GetLocalName(attribute)) is { } replacement && !HasValue(reader.GetValue(attribute), replacement))
                {
                    _edits.Add(new Edit(attribute.ValueStart, attribute.ValueEnd, replacement, IsGainMap: false));
                }
            }
        }

        private void ReadElement(XmlScanner reader)
        {
            var isGainMap = GainMapMetadataWriter.IsGainMapNamespace(reader.NamespaceUri);
            var replacement = isGainMap ? "" : GetValue(reader.NamespaceUri, reader.LocalName);
            if (replacement is null)
                return;

            var start = reader.Start;
            var contentStart = reader.End;
            if (!reader.IsEmptyElement)
            {
                var isDirectory = reader is { LocalName: "Directory", NamespaceUri: GainMapMetadataWriter.ContainerNamespace };
                var depth = reader.Depth;
                var value = new StringBuilder();
                var hasChildren = false;
                var isSemantic = false;
                while (reader.Read() && !(reader.NodeType is XmlScannerNodeType.EndElement && reader.Depth == depth))
                {
                    if (reader.NodeType is XmlScannerNodeType.Element)
                    {
                        hasChildren = true;
                        isSemantic = reader is { LocalName: "Semantic", IsEmptyElement: false, NamespaceUri: GainMapMetadataWriter.ItemNamespace };
                        _listsGainMap |= isDirectory && HasGainMapSemantic(reader);
                    }
                    else if (reader.NodeType is XmlScannerNodeType.EndElement)
                    {
                        isSemantic = false;
                    }
                    else if (!isGainMap)
                    {
                        value.Append(reader.GetValue());
                    }
                    else
                    {
                        _listsGainMap |= isDirectory && isSemantic && reader.GetValue().AsSpan().Trim() is "GainMap";
                    }
                }

                // A property with qualifiers is a structure: its value is not the text of the element
                if (!isGainMap && !hasChildren && !HasValue(value.ToString(), replacement))
                {
                    _edits.Add(new Edit(contentStart, reader.Start, replacement, IsGainMap: false));
                }
            }

            if (isGainMap)
            {
                _edits.Add(new Edit(start, reader.End, "", IsGainMap: true));
            }
        }

        private static bool HasGainMapSemantic(XmlScanner reader)
        {
            foreach (var attribute in reader.Attributes)
            {
                if (reader.GetLocalName(attribute) is "Semantic" && reader.GetNamespaceUri(attribute) is GainMapMetadataWriter.ItemNamespace)
                    return reader.GetValue(attribute) is "GainMap";
            }

            return false;
        }

        /// <summary>Gets the value that a property must have, or <see langword="null"/> when any value is right.</summary>
        private string? GetValue(string namespaceUri, ReadOnlySpan<char> localName)
        {
            var value = namespaceUri switch
            {
                TiffNamespace when localName is "Orientation" => (int)orientation,
                TiffNamespace when localName is "ImageWidth" => size?.Width,
                TiffNamespace when localName is "ImageLength" => size?.Height,
                ExifNamespace when localName is "PixelXDimension" => size?.Width,
                ExifNamespace when localName is "PixelYDimension" => size?.Height,
                _ => null,
            };

            return value?.ToString(CultureInfo.InvariantCulture);
        }

        private static bool HasValue(string value, string expected) => value.AsSpan().Trim().SequenceEqual(expected);
    }
}
