using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The XML scanner that finds the properties of an XMP packet: it accepts and rejects the documents that <see cref="XmlReader"/> does,
/// reads the same nodes at the same positions, and a save writes the packet that the previous implementation, on that reader, wrote.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static string[] XmlScannerTokens =>
    [
        "<a>", "</a>", "<a/>", "<b ", " b='", "xmlns=\"", "xmlns:", " xmlns:p='u'", "p:", "xml:space='preserve'", "xml:lang", "xmlns:xml=\"http://www.w3.org/XML/1998/namespace\"", "http://www.w3.org/2000/xmlns/",
        "&#", "&#x", "&#54;", "&#x36;", "&#x20;", "&amp;", "&apos;", "&quot;", "&lt;", "<?", "?>", "<?xml version=\"1.0\"", " encoding=\"utf-8\"", " standalone='yes'", "--", "]]", "<!DOCTYPE ", "\t", "\r", "\u00E9", "\u4E00", "\U0001F600", "\uFFFF",
        "http://www.w3.org/1999/02/22-rdf-syntax-ns#", "http://ns.adobe.com/tiff/1.0/", "http://ns.adobe.com/exif/1.0/", "http://ns.adobe.com/hdr-gain-map/1.0/", "http://ns.google.com/photos/1.0/container/", "http://ns.google.com/photos/1.0/container/item/",
    ];

    // XmlReader reads its input by blocks of 4,096 characters, and counts some line breaks twice at the end of a block: a document has a single one
    [FuzzTarget("imaging-xml-scanner", MaxLength = 4000)]
    [FuzzSeedSource(nameof(GetXmpSeeds))]
    [FuzzSeedSource(nameof(GetXmlScannerSeeds))]
    [FuzzDictionary(nameof(XmpTokens))]
    [FuzzDictionary(nameof(XmlScannerTokens))]
    internal static void XmlScannerTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || !System.Text.Unicode.Utf8.IsValid(data))
            return;

        var text = Encoding.UTF8.GetString(data);
        var origin = text is ['\uFEFF', ..] ? 1 : 0;
        var expected = ReadWithXmlReader(text[origin..]);
        var actual = ReadWithScanner(text, origin);
        if (actual is null && expected is not null)
        {
            // The only known differences are malformed documents: XmlReader keeps the low bits of the two surrogates of a reference, and only reads the start of the version
            FuzzAssert.True(HasReferenceAboveTheLastCharacter(text) || LongVersion().IsMatch(text.AsSpan(origin)), $"The scanner rejects a document that XmlReader accepts: {text}");
        }
        else
        {
            FuzzAssert.True(actual is null == expected is null, $"The scanner accepts a document that XmlReader rejects: {text}");
            if (expected is not null)
            {
                FuzzAssert.Equal(string.Join('\n', expected), string.Join('\n', actual!), "The nodes of the document");
            }
        }

        var profile = new XmpProfile(new MetadataBlob(data));
        foreach (var size in (Size?[])[new Size(12, 345), null])
        {
            var result = XmpPacketReconciler.Reconcile(profile, ExifOrientation.LeftBottom, size);
            var reference = actual is null ? profile : XmlReaderXmpPacketReconciler.Reconcile(profile, ExifOrientation.LeftBottom, size);
            FuzzAssert.True(ReferenceEquals(result, profile) == ReferenceEquals(reference, profile), $"A single implementation changes the packet: {text}");
            FuzzAssert.True(result.Data.Span.SequenceEqual(reference.Data.Span), $"The changed packets are different: {text}");
        }
    }

    /// <summary>
    /// The gain map properties of an XMP packet are the ones that the previous implementation, on <see cref="XmlReader"/>, read, and the merge of
    /// new ones gives the document that the previous implementation, on <see cref="XmlDocument"/>, wrote.
    /// </summary>
    [FuzzTarget("imaging-gain-map-xmp", MaxLength = 4000)]
    [FuzzSeedSource(nameof(GetXmpSeeds))]
    [FuzzSeedSource(nameof(GetXmlScannerSeeds))]
    [FuzzSeedSource(nameof(GetGainMapXmpSeeds))]
    [FuzzDictionary(nameof(XmpTokens))]
    [FuzzDictionary(nameof(XmlScannerTokens))]
    internal static void GainMapXmpTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        if (!System.Text.Unicode.Utf8.IsValid(data))
        {
            FuzzAssert.True(GainMapMetadataReader.ReadXmpProperties(data) is null, "A packet that is not UTF-8 is read");
            var isMerged = true;
            try
            {
                GainMapMetadataWriter.MergePrimaryXmp(data, gainMapLength: 7);
            }
            catch (InvalidImageContentException)
            {
                isMerged = false;
            }

            FuzzAssert.True(!isMerged, "A packet that is not UTF-8 is merged");
            return;
        }

        var text = Encoding.UTF8.GetString(data);
        if (text is ['\uFEFF', ..])
        {
            text = text[1..];
        }

        var properties = GainMapMetadataReader.ReadXmpProperties(data);
        Dictionary<string, List<string>>? expectedProperties = new(StringComparer.Ordinal);
        try
        {
            XmlDocumentGainMapMetadata.ReadXmpProperties(text, expectedProperties);
        }
        catch (XmlException)
        {
            expectedProperties = null;
        }

        if (!IsKnownDifference(properties is null, expectedProperties is null))
        {
            FuzzAssert.True(properties is null == expectedProperties is null, $"A single reader accepts the packet: {text}");
            FuzzAssert.Equal(Describe(expectedProperties), Describe(properties), "The properties of the gain map");
        }

        byte[]? merged;
        try
        {
            merged = GainMapMetadataWriter.MergePrimaryXmp(data, gainMapLength: 7);
        }
        catch (InvalidImageContentException)
        {
            merged = null;
        }

        string? expected;
        try
        {
            // The description that is merged is the one of an empty packet
            var packet = Encoding.UTF8.GetString(GainMapMetadataWriter.MergePrimaryXmp([], gainMapLength: 7));
            var description = packet[packet.IndexOf("<rdf:Description", StringComparison.Ordinal)..packet.IndexOf("</rdf:RDF>", StringComparison.Ordinal)];
            expected = XmlDocumentGainMapMetadata.Merge(text, description);
        }
        catch (Exception exception) when (exception is XmlException or InvalidImageContentException)
        {
            expected = null;
        }
        catch (ArgumentException)
        {
            // XmlDocument checks the end of the version, and cannot write an element whose prefix is xmlns
            return;
        }

        if (!IsKnownDifference(merged is null, expected is null))
        {
            FuzzAssert.True(merged is null == expected is null, $"A single implementation merges the packet: {text}");
            if (merged is not null)
            {
                // XmlDocument writes both documents, so that only the changes of the document count
                FuzzAssert.Equal(expected, LoadXmp(merged)?.OuterXml, "The merged packet");
            }
        }

        bool IsKnownDifference(bool isRejected, bool isRejectedByReference)
            => isRejected && !isRejectedByReference && (HasReferenceAboveTheLastCharacter(text) || LongVersion().IsMatch(text));

        static string? Describe(Dictionary<string, List<string>>? properties)
            => properties is null ? null : string.Join('\n', properties.OrderBy(property => property.Key, StringComparer.Ordinal).Select(property => $"{property.Key}={string.Join('|', property.Value)}"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGainMapXmpSeeds()
    {
        const string Namespaces = "xmlns:r='http://www.w3.org/1999/02/22-rdf-syntax-ns#' xmlns:g='http://ns.adobe.com/hdr-gain-map/1.0/'";
        yield return FuzzSeed.FromText("gain-map-attributes", $"<r:RDF {Namespaces}><r:Description g:Version='1.0' a='b' g:GainMapMax=' 1 '/><g:a>1</g:a></r:RDF>");
        yield return FuzzSeed.FromText("gain-map-elements", $"<m><r:RDF {Namespaces}><r:Description><g:Gamma><r:Seq><r:li>1</r:li><r:li>2<!-- -->3</r:li></r:Seq></g:Gamma><b><g:a/></b><g:Version/></r:Description></r:RDF></m>");
        yield return FuzzSeed.FromText("gain-map-empty-rdf", $"<m {Namespaces}><r:RDF a='>' /><r:RDF><r:Description g:a=''/></r:RDF></m>");
        yield return FuzzSeed.FromText("gain-map-fragment", $"text<a/><g:Version {Namespaces}>1.0</g:Version><![CDATA[a]]>&#65;");
    }

    private static List<string>? ReadWithScanner(string text, int origin)
    {
        var nodes = new List<string>();
        var scanner = new XmlScanner(text, origin);
        var end = origin;
        while (scanner.Read())
        {
            FuzzAssert.True(scanner.Start >= end && scanner.End >= scanner.Start && scanner.End <= text.Length, "The nodes are not in order");
            end = scanner.End;
            if (scanner.NodeType is XmlScannerNodeType.Element)
            {
                FuzzAssert.True(text[scanner.Start] is '<' && text[scanner.End - 1] is '>', "The bounds of a start tag");
                nodes.Add($"{scanner.Depth} {scanner.Start + 1 - origin} <{{{scanner.NamespaceUri}}}{scanner.LocalName} {scanner.IsEmptyElement}");
                foreach (var attribute in scanner.Attributes)
                {
                    FuzzAssert.True(text[attribute.ValueStart - 1] is '"' or '\'' && text[attribute.ValueStart - 1] == text[attribute.ValueEnd], "The quotes of an attribute");
                    nodes.Add($"{attribute.Start - origin} {{{scanner.GetNamespaceUri(attribute)}}}{scanner.GetLocalName(attribute)}={scanner.GetValue(attribute)}");
                }
            }
            else if (scanner.NodeType is XmlScannerNodeType.EndElement)
            {
                FuzzAssert.True(text.AsSpan(scanner.Start).StartsWith("</", StringComparison.Ordinal) && text[scanner.End - 1] is '>', "The bounds of an end tag");
                nodes.Add($"{scanner.Depth} {scanner.Start + 2 - origin} >");
            }
            else
            {
                nodes.Add(scanner.GetValue());
            }
        }

        return scanner.IsMalformed ? null : nodes;
    }

    private static List<string>? ReadWithXmlReader(string text)
    {
        var lines = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\n' || (text[i] is '\r' && (i + 1 == text.Length || text[i + 1] is not '\n')))
            {
                lines.Add(i + 1);
            }
        }

        var nodes = new List<string>();
        try
        {
            using var input = new StringReader(text);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var position = (IXmlLineInfo)reader;
            while (reader.Read())
            {
                if (reader.NodeType is XmlNodeType.Element)
                {
                    nodes.Add($"{reader.Depth} {GetPosition()} <{{{reader.NamespaceURI}}}{reader.LocalName} {reader.IsEmptyElement}");
                    while (reader.MoveToNextAttribute())
                    {
                        nodes.Add($"{GetPosition()} {{{reader.NamespaceURI}}}{reader.LocalName}={reader.Value}");
                    }
                }
                else if (reader.NodeType is XmlNodeType.EndElement)
                {
                    nodes.Add($"{reader.Depth} {GetPosition()} >");
                }
                else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                {
                    nodes.Add(reader.Value);
                }
            }

            int GetPosition() => lines[position.LineNumber - 1] + position.LinePosition - 1;
        }
        catch (XmlException)
        {
            return null;
        }

        return nodes;
    }

    [GeneratedRegex("&#(?:x(?<hex>[0-9A-Fa-f]+)|(?<dec>[0-9]+));", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex CharacterReference();

    [GeneratedRegex("^<\\?xml\\s+version\\s*=\\s*(?:\"1\\.0[^\"]|'1\\.0[^'])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex LongVersion();

    private static bool HasReferenceAboveTheLastCharacter(string text)
    {
        foreach (var match in CharacterReference().EnumerateMatches(text))
        {
            var digits = text.AsSpan(match.Index, match.Length)[2..^1];
            var isParsed = digits[0] is 'x'
                ? int.TryParse(digits[1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
                : int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            if (!isParsed || value > 0x10FFFF)
                return true;
        }

        return false;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXmlScannerSeeds()
    {
        const string Tiff = "xmlns:t='http://ns.adobe.com/tiff/1.0/'";
        const string Rdf = "xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'";
        yield return FuzzSeed.FromText("names", "<\u00E9l\u00E9ment \u4E00='\U0001F600'>\U0001F600</\u00E9l\u00E9ment>");
        yield return FuzzSeed.FromText("attributes", "<a b='&lt;&#65;&#x1F600; 1\t2\n3\r4\r\n5&#10;' c = \"'\" d='>/>'/>");
        yield return FuzzSeed.FromText("texts", "<a>1<b/> \r\n<b/>&#32;<b/>&#32;2<![CDATA[]]><![CDATA[ &lt;<c>]]]]>]]&gt;<!-- - -> <b> & -->2<?p <b> ? > & ?>\r</a>");
        yield return FuzzSeed.FromText("namespaces", "<p:a p:b='1' b='2' xmlns:p='u' xmlns='v'><p:b xmlns:p='v' p:c='1'><p:c/><c xmlns=''/></p:b><p:b/><b/></p:a>");
        yield return FuzzSeed.FromText("reserved-names", "<a xml:lang='fr' xml:space=' preserve ' xmlns:xml='http://www.w3.org/XML/1998/namespace'><xml:b/><xmlns:c/></a>");
        yield return FuzzSeed.FromText("many-attributes", "<a b1='' b2='' b3='' b4='' b5='' b6='' b7='' b8='' b9='' b10='' p:b1='' xmlns:p='u'/>");
        yield return FuzzSeed.FromText("declaration", "<?xml version = \"1.0\" encoding='iso-8859-1'\r\nstandalone='yes' ?>\n<!-- --><?p v?><a/><!-- --><?p?>\n");
        yield return FuzzSeed.FromText("dtd", "<!DOCTYPE a [<!ENTITY b 'c'>]><a>&b;</a>");
        yield return FuzzSeed.FromText("duplicated-attributes", "<a xmlns:p='u' xmlns:q='&#117;' p:b='1' q:b='1'/>");
        yield return FuzzSeed.FromText("mismatched-tags", "<a><b></a></b>");
        yield return FuzzSeed.FromText("large-reference", "<a>&#x4010000;</a>");
        yield return FuzzSeed.FromText("long-version", "<?xml version='1.0.1'?><a/>");
        yield return FuzzSeed.FromText("xmp-namespaces", $"<R:RDF xmlns:R='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><R:Description t:Orientation='&#x36;' {Tiff} xmlns='http://ns.adobe.com/tiff/1.0/'><Orientation>6</Orientation><t:Orientation xmlns:t='u'>6</t:Orientation></R:Description></R:RDF>");
        yield return FuzzSeed.FromText("xmp-values", $"<rdf:RDF {Rdf}><rdf:Description {Tiff}><t:ImageWidth>1<!-- --> <!-- -->2</t:ImageWidth><t:ImageLength><![CDATA[ 345 ]]></t:ImageLength><t:Orientation>6<b/></t:Orientation></rdf:Description></rdf:RDF>");
        yield return FuzzSeed.FromText("xmp-semantic-element", $"<rdf:RDF {Rdf}><rdf:Description xmlns:h='http://ns.adobe.com/hdr-gain-map/1.0/' h:Version='1.0'><C:Directory xmlns:C='http://ns.google.com/photos/1.0/container/' xmlns:I='http://ns.google.com/photos/1.0/container/item/'><I:Semantic> GainMap </I:Semantic></C:Directory><h:Gamma>1</h:Gamma></rdf:Description></rdf:RDF>");
    }
}
