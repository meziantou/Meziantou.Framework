using System.Globalization;
using System.Text;
using System.Xml;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the namespace declarations of the XML serialization: each group of 4 characters of the input adds an element, an
/// attribute or a namespace declaration to a tree, with a prefix and a namespace. The serialized tree is well-formed, and it is parsed to
/// the same names. The attributes in a namespace without a prefix are not compared: as specified, they are written with the last prefix
/// declared for the namespace, even when an inner element binds it to another one.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int XmlSerializerMaxLength = 160;
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    private static readonly string?[] XmlSerializerNamespaces = ["u:1", "u:2", "u:3", null];

    private static readonly string?[] XmlSerializerPrefixes = ["p", "ns1", "ns2", null];

    private static string[] XmlSerializerTokens => ["aaaa", "abcd", "baba", "cbab", "dcba", "ebbb", "fabc"];

    [FuzzTarget("webplatform-xml-serializer", MaxLength = XmlSerializerMaxLength)]
    [FuzzSeedSource(nameof(GetXmlSerializerSeeds))]
    [FuzzDictionary(nameof(XmlSerializerTokens))]
    internal static void WebplatformXmlSerializer(string text)
    {
        var document = XmlDocumentParser.ParseDocument("<r/>");
        var elements = new List<Element> { document.DocumentElement! };
        for (var i = 0; i + 3 < text.Length; i += 4)
        {
            var element = elements[text[i + 1] % elements.Count];
            var ns = XmlSerializerNamespaces[text[i + 2] % XmlSerializerNamespaces.Length];
            var prefix = ns is null ? null : XmlSerializerPrefixes[text[i + 3] % XmlSerializerPrefixes.Length];
            switch (text[i] % 5)
            {
                case 0 or 1:
                    var child = document.CreateElementNS(ns, prefix is null ? "e" : prefix + ":e");
                    element.AppendChild(child);
                    elements.Add(child);
                    break;

                case 2:
                    var name = text[i] % 2 == 0 ? "a" : "b";
                    element.SetAttributeNS(ns, prefix is null ? name : prefix + ":" + name, "v");
                    break;

                case 3 when prefix is not null:
                    element.SetAttributeNS(XmlnsNamespace, "xmlns:" + prefix, ns!);
                    break;

                case 4:
                    element.SetAttributeNS(XmlnsNamespace, "xmlns", ns ?? "");
                    break;
            }
        }

        var xml = new XmlSerializer().SerializeToString(document);
        Document parsed;
        try
        {
            parsed = XmlDocumentParser.ParseDocument(xml);
        }
        catch (XmlException ex)
        {
            throw new InvalidOperationException($"The serialized document is not well-formed: {FuzzAssert.Format(xml)}", ex);
        }

        // The elements are appended in any order: the ones of the document are in tree order, as the parsed ones
        var expected = document.QuerySelectorAll("*");
        var actual = parsed.QuerySelectorAll("*");
        FuzzAssert.Equal(expected.Count, actual.Count, $"The number of elements of {FuzzAssert.Format(xml)}");
        for (var i = 0; i < expected.Count; i++)
        {
            var element = (Element)expected[i];
            var parsedElement = (Element)actual[i];
            FuzzAssert.Equal(element.NamespaceUri, parsedElement.NamespaceUri, $"The namespace of the element {i.ToString(CultureInfo.InvariantCulture)} of {FuzzAssert.Format(xml)}");
            foreach (var attribute in element.Attributes)
            {
                if (attribute.NamespaceUri != XmlnsNamespace && (attribute.NamespaceUri is null || attribute.Prefix is not null))
                {
                    FuzzAssert.True(parsedElement.HasAttributeNS(attribute.NamespaceUri, attribute.LocalName), $"The attribute {attribute.Name} of the element {i.ToString(CultureInfo.InvariantCulture)} of {FuzzAssert.Format(xml)} is in another namespace");
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXmlSerializerSeeds()
    {
        string[] values = ["", "aaaa", "aabbabcb", "baaadbbb", "caabcaba", "aadbdbdbcbdacbba", "abbacbcddabaebbd", "aaddeabbaabbccdddddd", "bacbdbbccbabdbabebdd"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("xml-serializer-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
