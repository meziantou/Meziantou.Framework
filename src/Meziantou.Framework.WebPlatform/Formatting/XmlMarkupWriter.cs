using System.Buffers;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Formatting;

/// <summary>
/// Writes the markup of a node with the XML serialization algorithm (https://w3c.github.io/DOM-Parsing/#dfn-xml-serialization).
/// A derived class customizes the output by overriding the methods that write each kind of node.
/// </summary>
/// <remarks>
/// The tree is walked iteratively, so deep trees do not overflow the stack. An instance writes one node: create a new writer
/// for each call (see <see cref="XmlFormatter"/>).
/// </remarks>
internal class XmlMarkupWriter
{
    private static readonly HashSet<string> VoidElements = new(StringComparer.Ordinal)
    {
        "area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "img", "input", "keygen", "link", "menuitem", "meta", "param", "source", "track", "wbr",
    };

    private static readonly SearchValues<char> TextEscapeChars = SearchValues.Create("&<>");
    private static readonly SearchValues<char> AttributeEscapeChars = SearchValues.Create("&\"<>\t\n\r");

    /// <summary>The values of the attributes of the element being written (see <see cref="GetAttributeValue"/>), null for the attributes that are not written.</summary>
    private readonly List<string?> _attributeValues = [];

    private int _prefixIndex = 1;

    /// <summary>Creates a writer that emits XML markup to the given output.</summary>
    /// <param name="output">The writer the markup is written to.</param>
    /// <param name="requireWellFormed">Whether a node that cannot be serialized as well-formed XML throws a <see cref="NotWellFormedException"/>.</param>
    public XmlMarkupWriter(TextWriter output, bool requireWellFormed = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        Output = output;
        RequireWellFormed = requireWellFormed;
    }

    /// <summary>The writer the markup is written to.</summary>
    protected TextWriter Output { get; }

    /// <summary>Whether a node that cannot be serialized as well-formed XML throws a <see cref="NotWellFormedException"/>.</summary>
    protected bool RequireWellFormed { get; }

    /// <summary>The node passed to <see cref="Write"/> or <see cref="WriteChildren"/>.</summary>
    protected Node? Root { get; private set; }

    /// <summary>Writes <paramref name="node"/>: an element with its start tag, its descendants and its end tag, the children of a document or a document fragment.</summary>
    public virtual void Write(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Root = node;
        List<Frame> frames = [new Frame(node, isSingleNode: true, endElement: null, qualifiedName: null, @namespace: null, CreateRootMap())];
        Run(frames);
    }

    /// <summary>Writes the children of <paramref name="node"/> (the fragment serializing algorithm of the XML documents): the content of a template element.</summary>
    public void WriteChildren(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Root = node;
        var children = node is HtmlTemplateElement template ? template.Content : node;
        List<Frame> frames = [new Frame(children.FirstChild, isSingleNode: false, endElement: null, qualifiedName: null, @namespace: null, CreateRootMap())];
        Run(frames);
    }

    /// <summary>Returns whether <paramref name="node"/> and its descendants are written. Returns true by default.</summary>
    protected virtual bool ShouldWrite(Node node) => true;

    /// <summary>
    /// Returns the value written for the attribute at <paramref name="index"/> of the element, or null to not write the attribute.
    /// The namespace declarations (the attributes in the XMLNS namespace) that are not written are not in scope for the
    /// descendants. Returns the value of the attribute by default.
    /// </summary>
    protected virtual string? GetAttributeValue(Element element, int index) => element.GetAttributeValue(index);

    /// <summary>Returns the local name written for the element. Returns the local name of the element by default.</summary>
    protected virtual string GetLocalName(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.LocalName;
    }

    /// <summary>Returns the local name written for the attribute at <paramref name="index"/> of the element. Returns the local name of the attribute by default.</summary>
    protected virtual string GetAttributeLocalName(Element element, int index)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.GetAttributeLocalName(index);
    }

    /// <summary>Returns whether the element has a child that is written (see <see cref="ShouldWrite"/>): the element is written as an empty element tag otherwise.</summary>
    protected virtual bool HasChildrenToWrite(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        for (var child = element.FirstChild; child is not null; child = child.NextSibling)
        {
            if (ShouldWrite(child))
                return true;
        }

        return false;
    }

    /// <summary>Writes <c>="value"</c>: the value of an attribute, escaped (https://w3c.github.io/DOM-Parsing/#dfn-serializing-an-attribute-value).</summary>
    protected virtual void WriteAttributeValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (RequireWellFormed && !IsXmlChars(value))
            Fail("The attribute value contains characters that are not allowed in XML");

        Output.Write("=\"");
        var span = value.AsSpan();
        while (span.IndexOfAny(AttributeEscapeChars) is var index && index >= 0)
        {
            Output.Write(span[..index]);
            Output.Write(span[index] switch
            {
                '&' => "&amp;",
                '"' => "&quot;",
                '<' => "&lt;",
                '>' => "&gt;",
                '\t' => "&#9;",
                '\n' => "&#xA;",
                _ => "&#xD;",
            });
            span = span[(index + 1)..];
        }

        Output.Write(span);
        Output.Write('"');
    }

    /// <summary>Writes a text node, escaped, or a CDATA section.</summary>
    protected virtual void WriteText(Text text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text is CDataSection cdata)
        {
            if (RequireWellFormed && (!IsXmlChars(cdata.Data) || cdata.Data.Contains("]]>", StringComparison.Ordinal)))
                Fail("The CDATA section is not well-formed");

            Output.Write("<![CDATA[");
            Output.Write(cdata.Data);
            Output.Write("]]>");
            return;
        }

        if (RequireWellFormed && !IsXmlChars(text.Data))
            Fail("The text contains characters that are not allowed in XML");

        var span = text.Data.AsSpan();
        while (span.IndexOfAny(TextEscapeChars) is var index && index >= 0)
        {
            Output.Write(span[..index]);
            Output.Write(span[index] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                _ => "&gt;",
            });
            span = span[(index + 1)..];
        }

        Output.Write(span);
    }

    /// <summary>Writes <c>&lt;!--data--&gt;</c>.</summary>
    protected virtual void WriteComment(Comment comment)
    {
        ArgumentNullException.ThrowIfNull(comment);
        if (RequireWellFormed && (!IsXmlChars(comment.Data) || comment.Data.Contains("--", StringComparison.Ordinal) || comment.Data.EndsWith('-', StringComparison.Ordinal)))
            Fail("The comment is not well-formed");

        Output.Write("<!--");
        Output.Write(comment.Data);
        Output.Write("-->");
    }

    /// <summary>Writes <c>&lt;?target data?&gt;</c>.</summary>
    protected virtual void WriteProcessingInstruction(ProcessingInstruction processingInstruction)
    {
        ArgumentNullException.ThrowIfNull(processingInstruction);
        if (RequireWellFormed && (processingInstruction.Target.Contains(':', StringComparison.Ordinal) || InfraAscii.EqualsIgnoreAsciiCase(processingInstruction.Target, "xml")))
            Fail("The processing instruction target is not well-formed");

        if (RequireWellFormed && (!IsXmlChars(processingInstruction.Data) || processingInstruction.Data.Contains("?>", StringComparison.Ordinal)))
            Fail("The processing instruction data is not well-formed");

        Output.Write("<?");
        Output.Write(processingInstruction.Target);
        Output.Write(' ');
        Output.Write(processingInstruction.Data);
        Output.Write("?>");
    }

    /// <summary>Writes the document type (https://w3c.github.io/DOM-Parsing/#dfn-xml-serializing-a-documenttype-node).</summary>
    protected virtual void WriteDocumentType(DocumentType documentType)
    {
        ArgumentNullException.ThrowIfNull(documentType);
        if (RequireWellFormed && !documentType.PublicId.All(IsPubidChar))
            Fail("The public identifier is not well-formed");

        if (RequireWellFormed && (!IsXmlChars(documentType.SystemId) || (documentType.SystemId.Contains('"', StringComparison.Ordinal) && documentType.SystemId.Contains('\'', StringComparison.Ordinal))))
            Fail("The system identifier is not well-formed");

        Output.Write("<!DOCTYPE ");
        Output.Write(documentType.Name);
        if (documentType.PublicId.Length > 0)
        {
            Output.Write(" PUBLIC ");
            WriteId(documentType.PublicId);
        }

        if (documentType.SystemId.Length > 0)
        {
            if (documentType.PublicId.Length == 0)
            {
                Output.Write(" SYSTEM");
            }

            Output.Write(' ');
            WriteId(documentType.SystemId);
        }

        Output.Write('>');

        // Browsers always use QUOTATION MARK, even when the identifier contains one (checked by WPT domparsing/xml-serialization.xhtml)
        void WriteId(string id)
        {
            Output.Write('"');
            Output.Write(id);
            Output.Write('"');
        }
    }

    /// <summary>Writes the end of the start tag of an HTML void element that has no children: <c>" /&gt;"</c>.</summary>
    protected virtual void WriteVoidElementEnd() => Output.Write(" />");

    /// <summary>Throws a <see cref="NotWellFormedException"/>.</summary>
    protected static void Fail(string message) => throw new NotWellFormedException(message);

    private static NamespacePrefixMap CreateRootMap()
    {
        var map = new NamespacePrefixMap(parent: null);
        map.Add(Namespaces.Xml, "xml");
        return map;
    }

    private void Run(List<Frame> frames)
    {
        while (frames.Count > 0)
        {
            // The reference is not used after a frame is pushed (the list may be reallocated)
            ref var frame = ref CollectionsMarshal.AsSpan(frames)[^1];
            var current = frame.Next;
            if (current is null)
            {
                var endElement = frame.EndElement;
                var qualifiedName = frame.QualifiedName;
                frames.RemoveAt(frames.Count - 1);
                if (endElement is not null)
                {
                    Output.Write("</");
                    Output.Write(qualifiedName);
                    Output.Write('>');
                }

                continue;
            }

            frame.Next = frame.IsSingleNode ? null : current.NextSibling;
            var @namespace = frame.Namespace;
            var map = frame.Map;
            if (current is not (Document or DocumentFragment) && !ShouldWrite(current))
                continue;

            switch (current)
            {
                case Element element:
                    WriteElement(element, @namespace, map, frames);
                    break;

                case Document document:
                    if (RequireWellFormed && document.DocumentElement is null)
                        Fail("The document has no document element");

                    frames.Add(new Frame(document.FirstChild, isSingleNode: false, endElement: null, qualifiedName: null, @namespace, map));
                    break;

                case DocumentFragment fragment:
                    frames.Add(new Frame(fragment.FirstChild, isSingleNode: false, endElement: null, qualifiedName: null, @namespace, map));
                    break;

                case Comment comment:
                    WriteComment(comment);
                    break;

                case Text text:
                    WriteText(text);
                    break;

                case DocumentType documentType:
                    WriteDocumentType(documentType);
                    break;

                case ProcessingInstruction processingInstruction:
                    WriteProcessingInstruction(processingInstruction);
                    break;

                case Attr:
                    break;

                default:
                    throw new TypeErrorException("Only Nodes and Attrs can be serialized");
            }
        }
    }

    /// <summary>
    /// Writes the start tag of an element (https://w3c.github.io/DOM-Parsing/#dfn-xml-serializing-an-element-node) and pushes
    /// the frame that writes its children and its end tag.
    /// </summary>
    private void WriteElement(Element node, string? namespaceParameter, NamespacePrefixMap parentMap, List<Frame> frames)
    {
        var localName = GetLocalName(node);
        if (RequireWellFormed && (localName.Contains(':', StringComparison.Ordinal) || !XmlNames.IsName(localName)))
            Fail("The element name is not well-formed");

        _attributeValues.Clear();
        for (var i = 0; i < node.AttributeCount; i++)
        {
            _attributeValues.Add(GetAttributeValue(node, i));
        }

        Output.Write('<');
        string qualifiedName;
        var ignoreNamespaceDefinitionAttribute = false;

        // The map of the element is created when a prefix is added: the elements that declare no namespace share the map of their parent
        var map = parentMap;
        Dictionary<string, string>? localPrefixes = null;
        var localDefaultNamespace = RecordNamespaceInformation(node, ref map, parentMap, ref localPrefixes);
        var inheritedNs = namespaceParameter;
        var ns = node.NamespaceUri;
        if (inheritedNs == ns)
        {
            if (localDefaultNamespace is not null)
            {
                ignoreNamespaceDefinitionAttribute = true;
            }

            qualifiedName = ns == Namespaces.Xml ? "xml:" + localName : localName;
            Output.Write(qualifiedName);
        }
        else
        {
            var prefix = node.Prefix;
            var candidatePrefix = map.RetrievePreferredPrefix(ns, prefix);
            if (prefix == "xmlns")
            {
                if (RequireWellFormed)
                    Fail("An element cannot have the xmlns prefix");

                candidatePrefix = prefix;
            }

            if (candidatePrefix is not null)
            {
                qualifiedName = candidatePrefix + ":" + localName;
                if (localDefaultNamespace is not null && localDefaultNamespace != Namespaces.Xml)
                {
                    inheritedNs = localDefaultNamespace.Length == 0 ? null : localDefaultNamespace;
                }

                Output.Write(qualifiedName);
            }
            else if (prefix is not null)
            {
                if (localPrefixes is not null && localPrefixes.ContainsKey(prefix))
                {
                    prefix = GeneratePrefix(ref map, parentMap, ns);
                }

                Own(ref map, parentMap).Add(ns, prefix);
                (localPrefixes ??= new(StringComparer.Ordinal))[prefix] = ns ?? "";
                qualifiedName = prefix + ":" + localName;
                Output.Write(qualifiedName);
                Output.Write(" xmlns:");
                Output.Write(prefix);
                WriteAttributeValue(ns ?? "");
                if (localDefaultNamespace is not null)
                {
                    inheritedNs = localDefaultNamespace.Length == 0 ? null : localDefaultNamespace;
                }
            }
            else if (localDefaultNamespace is null || localDefaultNamespace != (ns ?? ""))
            {
                ignoreNamespaceDefinitionAttribute = true;
                qualifiedName = localName;
                inheritedNs = ns;
                Output.Write(qualifiedName);
                Output.Write(" xmlns");
                WriteAttributeValue(ns ?? "");
            }
            else
            {
                qualifiedName = localName;
                inheritedNs = ns;
                Output.Write(qualifiedName);
            }
        }

        if (node.SerializesCustomElementRegistryAttribute)
        {
            Output.Write(" customelementregistry");
            WriteAttributeValue("");
        }

        WriteAttributes(node, qualifiedName, ref map, parentMap, ref localPrefixes, ignoreNamespaceDefinitionAttribute);

        var isHtml = ns == Namespaces.Html;
        var isTemplate = isHtml && node.LocalName == "template";
        if (isHtml && !isTemplate && VoidElements.Contains(node.LocalName) && !HasChildrenToWrite(node))
        {
            WriteVoidElementEnd();
            return;
        }

        if (!isHtml && !HasChildrenToWrite(node))
        {
            Output.Write("/>");
            return;
        }

        Output.Write('>');
        var children = isTemplate ? ((HtmlTemplateElement)node).Content : (Node)node;
        frames.Add(new Frame(children.FirstChild, isSingleNode: false, node, qualifiedName, inheritedNs, map));
    }

    /// <summary>Returns the map of the element, created from the map of its parent the first time a prefix is added.</summary>
    private static NamespacePrefixMap Own(ref NamespacePrefixMap map, NamespacePrefixMap parentMap)
    {
        if (ReferenceEquals(map, parentMap))
        {
            map = new NamespacePrefixMap(parentMap);
        }

        return map;
    }

    /// <summary>https://w3c.github.io/DOM-Parsing/#dfn-recording-the-namespace-information</summary>
    private string? RecordNamespaceInformation(Element element, ref NamespacePrefixMap map, NamespacePrefixMap parentMap, ref Dictionary<string, string>? localPrefixes)
    {
        string? defaultNamespaceAttributeValue = null;
        for (var i = 0; i < element.AttributeCount; i++)
        {
            var value = _attributeValues[i];
            if (value is null)
                continue;

            // An attribute named "xmlns" without namespace (e.g. created by setAttribute()) is handled as a default
            // namespace declaration, as browsers do (checked by WPT domparsing/XMLSerializer-serializeToString.html)
            if (IsNullNamespaceXmlnsAttribute(element, i))
            {
                defaultNamespaceAttributeValue = value;
                continue;
            }

            if (element.GetAttributeNamespace(i) != Namespaces.Xmlns)
                continue;

            if (element.GetAttributePrefix(i) is null)
            {
                defaultNamespaceAttributeValue = value;
                continue;
            }

            var prefixDefinition = element.GetAttributeLocalName(i);
            string? namespaceDefinition = value;
            if (namespaceDefinition == Namespaces.Xml)
                continue;

            if (namespaceDefinition.Length == 0)
            {
                namespaceDefinition = null;
            }

            if (map.IsFound(namespaceDefinition, prefixDefinition))
                continue;

            Own(ref map, parentMap).Add(namespaceDefinition, prefixDefinition);
            (localPrefixes ??= new(StringComparer.Ordinal))[prefixDefinition] = namespaceDefinition ?? "";
        }

        return defaultNamespaceAttributeValue;
    }

    private static bool IsNullNamespaceXmlnsAttribute(Element element, int index) =>
        element.GetAttributeNamespace(index) is null && element.GetAttributePrefix(index) is null && element.GetAttributeLocalName(index) == "xmlns";

    /// <summary>https://w3c.github.io/DOM-Parsing/#dfn-xml-serialization-of-the-attributes</summary>
    private void WriteAttributes(Element element, string qualifiedName, ref NamespacePrefixMap map, NamespacePrefixMap parentMap, ref Dictionary<string, string>? localPrefixes, bool ignoreNamespaceDefinitionAttribute)
    {
        HashSet<string>? writtenPrefixes = null;
        HashSet<(string?, string)>? localNameSet = RequireWellFormed && element.AttributeCount > 1 ? [] : null;
        for (var i = 0; i < element.AttributeCount; i++)
        {
            var value = _attributeValues[i];
            if (value is null)
                continue;

            var attributeNamespace = element.GetAttributeNamespace(i);
            var localName = GetAttributeLocalName(element, i);
            if (localNameSet is not null && !localNameSet.Add((attributeNamespace, localName)))
                Fail("The element has two attributes with the same name and namespace");

            if (ignoreNamespaceDefinitionAttribute && IsNullNamespaceXmlnsAttribute(element, i))
                continue;

            string? candidatePrefix = null;
            if (attributeNamespace is not null)
            {
                var prefix = element.GetAttributePrefix(i);

                // An attribute without prefix is written with the last declared prefix, even when it is bound to another namespace
                // here, as specified (checked by WPT domparsing/XMLSerializer-serializeToString.html)
                candidatePrefix = map.RetrievePreferredPrefix(attributeNamespace, prefix, includeRebound: prefix is null);
                if (prefix is null && candidatePrefix is not null && !map.IsFound(attributeNamespace, candidatePrefix) && HasAttributeInAnotherNamespace(element, attributeNamespace, element.GetAttributeLocalName(i)))
                {
                    // (except when another attribute could be written with the same name)
                    candidatePrefix = map.RetrievePreferredPrefix(attributeNamespace, preferredPrefix: null);
                }

                if (attributeNamespace == Namespaces.Xmlns)
                {
                    // (a declaration that repeats the one of an ancestor is not written, also when the element already declares the
                    // prefix for another namespace: its own, or the one of a previous attribute)
                    if (value == Namespaces.Xml ||
                        (prefix is null && ignoreNamespaceDefinitionAttribute) ||
                        (prefix is not null && (localPrefixes is not null && localPrefixes.TryGetValue(localName, out var localValue) ? localValue != value : map.IsFound(value.Length == 0 ? null : value, localName))))
                    {
                        continue;
                    }

                    if (RequireWellFormed && value == Namespaces.Xmlns)
                        Fail("The XMLNS namespace cannot be declared");

                    if (RequireWellFormed && value.Length == 0)
                        Fail("Namespace prefix declarations cannot be empty");

                    if (prefix == "xmlns")
                    {
                        candidatePrefix = "xmlns";
                    }
                }
                else if (candidatePrefix is null)
                {
                    candidatePrefix = prefix is not null && (localPrefixes is null || !localPrefixes.ContainsKey(prefix)) && writtenPrefixes?.Contains(prefix) != true && !IsUsedForAnotherNamespace(element, qualifiedName, prefix, attributeNamespace)
                        ? prefix
                        : GeneratePrefix(ref map, parentMap, attributeNamespace);
                    Own(ref map, parentMap).Add(attributeNamespace, candidatePrefix);
                    (localPrefixes ??= new(StringComparer.Ordinal))[candidatePrefix] = attributeNamespace;
                    Output.Write(" xmlns:");
                    Output.Write(candidatePrefix);
                    WriteAttributeValue(attributeNamespace);
                }
                else if (prefix is null)
                {
                    // (written with a prefix declared by an ancestor: the next attributes cannot declare it again)
                    (writtenPrefixes ??= new(StringComparer.Ordinal)).Add(candidatePrefix);
                }
            }

            Output.Write(' ');
            if (candidatePrefix is not null)
            {
                Output.Write(candidatePrefix);
                Output.Write(':');
            }

            if (RequireWellFormed && (localName.Contains(':', StringComparison.Ordinal) || !XmlNames.IsName(localName) || (localName == "xmlns" && attributeNamespace is null)))
                Fail("The attribute name is not well-formed");

            Output.Write(localName);
            WriteAttributeValue(value);
        }
    }

    /// <summary>Whether the element has an attribute with a local name in a namespace other than <paramref name="ns"/>.</summary>
    private static bool HasAttributeInAnotherNamespace(Element element, string ns, string localName)
    {
        for (var i = 0; i < element.AttributeCount; i++)
        {
            if (element.GetAttributeNamespace(i) is { } attributeNamespace && attributeNamespace != ns && element.GetAttributeLocalName(i) == localName)
                return true;
        }

        return false;
    }

    /// <summary>Whether the name of the element, or of another of its attributes, has the prefix for another namespace, as declared by an ancestor: the element cannot declare it again.</summary>
    private static bool IsUsedForAnotherNamespace(Element element, string qualifiedName, string prefix, string ns)
    {
        if (qualifiedName.Length > prefix.Length && qualifiedName[prefix.Length] == ':' && qualifiedName.StartsWith(prefix, StringComparison.Ordinal))
            return true;

        for (var i = 0; i < element.AttributeCount; i++)
        {
            if (element.GetAttributePrefix(i) == prefix && element.GetAttributeNamespace(i) != ns)
                return true;
        }

        return false;
    }

    /// <summary>
    /// https://w3c.github.io/DOM-Parsing/#dfn-generating-a-prefix. The specification does not check that the generated prefix is not
    /// declared (https://github.com/w3c/DOM-Parsing/issues/44): as in Chromium, the prefixes declared by the element or its ancestors are
    /// skipped, else the element has the same declaration twice (e.g. in a serialized document parsed, changed and serialized again).
    /// </summary>
    private string GeneratePrefix(ref NamespacePrefixMap map, NamespacePrefixMap parentMap, string? newNamespace)
    {
        string generated;
        do
        {
            generated = "ns" + _prefixIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _prefixIndex++;
        } while (map.IsDeclared(generated));

        Own(ref map, parentMap).Add(newNamespace, generated);
        return generated;
    }

    private static bool IsPubidChar(char c) => c is ' ' or '\r' or '\n' || char.IsAsciiLetterOrDigit(c) || "-'()+,./:=?;!*#@$_%".Contains(c, StringComparison.Ordinal);

    private static bool IsXmlChars(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            // Lone surrogates are enumerated as U+FFFD by EnumerateRunes: check them explicitly
            if (!XmlNames.IsXmlChar(rune.Value))
                return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Thrown when the serialization would not be well-formed; converted to an "InvalidStateError" DOMException by the callers.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal control-flow exception")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "Internal control-flow exception")]
    internal sealed class NotWellFormedException(string message) : Exception(message);

    // A struct in a list used as a stack (the frame of the top of the stack is updated in place): there is no allocation per element
    [StructLayout(LayoutKind.Auto)]
    private struct Frame(Node? next, bool isSingleNode, Element? endElement, string? qualifiedName, string? @namespace, NamespacePrefixMap map)
    {
        public Node? Next = next;

        public readonly bool IsSingleNode = isSingleNode;

        /// <summary>The element whose end tag is written after the children.</summary>
        public readonly Element? EndElement = endElement;

        /// <summary>The qualified name written in the end tag of <see cref="EndElement"/>.</summary>
        public readonly string? QualifiedName = qualifiedName;

        /// <summary>The inherited namespace of the children.</summary>
        public readonly string? Namespace = @namespace;

        /// <summary>The namespace prefix map of the children.</summary>
        public readonly NamespacePrefixMap Map = map;
    }

    /// <summary>
    /// https://w3c.github.io/DOM-Parsing/#dfn-namespace-prefix-map. The map of an element adds its prefixes to the map of its
    /// parent: the candidate prefixes of a namespace are the ones of the parent followed by the ones added by the element. As in
    /// Chromium, a prefix that the element (or an element between them) binds to another namespace is not a candidate anymore:
    /// the names written with it would be in the other namespace.
    /// </summary>
    private sealed class NamespacePrefixMap(NamespacePrefixMap? parent)
    {
        private readonly NamespacePrefixMap? _parent = parent;
        private Dictionary<string, List<string>>? _map;

        /// <summary>The key of the namespace of the prefixes that the element adds.</summary>
        private Dictionary<string, string>? _namespaces;

        // The null namespace is represented by a key that is not a valid namespace
        private static string Key(string? ns) => ns ?? "\0";

        /// <summary>https://w3c.github.io/DOM-Parsing/#dfn-retrieving-a-preferred-prefix-string</summary>
        /// <param name="ns">The namespace.</param>
        /// <param name="preferredPrefix">The prefix returned when it is bound to the namespace.</param>
        /// <param name="includeRebound">Whether a prefix that is bound to another namespace by an inner declaration is returned.</param>
        public string? RetrievePreferredPrefix(string? ns, string? preferredPrefix, bool includeRebound = false)
        {
            if (preferredPrefix is not null && IsFound(ns, preferredPrefix))
                return preferredPrefix;

            // The last candidate is the last one added: the one of the innermost map that has candidates
            var key = Key(ns);
            for (var map = this; map is not null; map = map._parent)
            {
                if (map._map is null || !map._map.TryGetValue(key, out var candidates))
                    continue;

                for (var i = candidates.Count - 1; i >= 0; i--)
                {
                    if (includeRebound || IsFound(ns, candidates[i]))
                        return candidates[i];
                }
            }

            return null;
        }

        /// <summary>Whether the prefix is bound to the namespace (https://w3c.github.io/DOM-Parsing/#dfn-found): the innermost declaration of the prefix applies.</summary>
        public bool IsFound(string? ns, string prefix)
        {
            for (var map = this; map is not null; map = map._parent)
            {
                if (map._namespaces is not null && map._namespaces.TryGetValue(prefix, out var key))
                    return key == Key(ns);
            }

            return false;
        }

        /// <summary>Whether the prefix is bound to a namespace.</summary>
        public bool IsDeclared(string prefix)
        {
            for (var map = this; map is not null; map = map._parent)
            {
                if (map._namespaces is not null && map._namespaces.ContainsKey(prefix))
                    return true;
            }

            return false;
        }

        public void Add(string? ns, string prefix)
        {
            (_namespaces ??= new(StringComparer.Ordinal))[prefix] = Key(ns);
            _map ??= new(StringComparer.Ordinal);
            if (_map.TryGetValue(Key(ns), out var candidates))
            {
                candidates.Add(prefix);
            }
            else
            {
                _map[Key(ns)] = [prefix];
            }
        }
    }
}
