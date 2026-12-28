using System.Collections.Frozen;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Formatting;

public sealed partial class SvgMinifyFormatter
{
    /// <summary>The namespaces of the editors and of the metadata vocabularies, which the renderers ignore.</summary>
    internal static readonly FrozenSet<string> EditorNamespaces = FrozenSet.Create(StringComparer.Ordinal,
        "http://inkscape.sourceforge.net/DTD/sodipodi-0.dtd",
        "http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd",
        "http://www.inkscape.org/namespaces/inkscape",
        "http://www.bohemiancoding.com/sketch/ns",
        "http://ns.adobe.com/AdobeIllustrator/10.0/",
        "http://ns.adobe.com/Graphs/1.0/",
        "http://ns.adobe.com/AdobeSVGViewerExtensions/3.0/",
        "http://ns.adobe.com/Variables/1.0/",
        "http://ns.adobe.com/SaveForWeb/1.0/",
        "http://ns.adobe.com/Extensibility/1.0/",
        "http://ns.adobe.com/Flows/1.0/",
        "http://ns.adobe.com/ImageReplacement/1.0/",
        "http://ns.adobe.com/GenericCustomNamespace/1.0/",
        "http://ns.adobe.com/XPath/1.0/",
        "http://schemas.microsoft.com/visio/2003/SVGExtensions/",
        "http://taptrix.com/vectorillustrator/svg_extensions",
        "http://www.figma.com/figma/ns",
        "http://purl.org/dc/elements/1.1/",
        "http://creativecommons.org/ns#",
        "http://www.w3.org/1999/02/22-rdf-syntax-ns#",
        "http://www.serif.com/",
        "http://www.vector.evaxdesign.sk",
        "http://www.corel.com/coreldraw/odm/2003",
        "https://boxy-svg.com");

    /// <summary>The text content elements: their text is rendered, and its whitespace is significant.</summary>
    private static readonly FrozenSet<string> TextContentElements = FrozenSet.Create(StringComparer.Ordinal, "text", "tspan", "textPath", "tref", "altGlyph");

    /// <summary>The elements whose text is significant: the text content elements, and the elements whose text is read (titles, style sheets, scripts, HTML content).</summary>
    private static readonly FrozenSet<string> TextElements = FrozenSet.Create(StringComparer.Ordinal,
        "text", "tspan", "textPath", "tref", "altGlyph", "title", "desc", "style", "script", "foreignObject", "metadata");

    /// <summary>The SMIL animation elements.</summary>
    private static readonly FrozenSet<string> AnimationElements = FrozenSet.Create(StringComparer.Ordinal, "animate", "set", "animateColor", "animateMotion", "animateTransform", "discard");

    /// <summary>The CSS-wide keywords that do not set a value: the property keeps the inherited value, or the one of another origin.</summary>
    private static readonly FrozenSet<string> NonPinningKeywords = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "inherit", "unset", "revert", "revert-layer");

    /// <summary>The nodes and the attributes that are not written, determined before the document is written.</summary>
    /// <param name="formatter">The options of the minification.</param>
    /// <param name="html">Whether the node is written as HTML (see <see cref="Minifier"/>).</param>
    private sealed class Analysis(SvgMinifyFormatter formatter, bool html)
    {
        public HashSet<Element> RemovedElements { get; } = new(ReferenceEqualityComparer.Instance);

        public HashSet<(Element Element, int Index)> RemovedAttributes { get; } = [];

        /// <summary>The new names of the identifiers that are renamed.</summary>
        public Dictionary<string, string> Identifiers { get; } = new(StringComparer.Ordinal);

        /// <summary>The values of the attributes whose numbers are rounded (but for the path data and the transforms).</summary>
        public Dictionary<(Element Element, int Index), string> RoundedValues { get; } = [];

        /// <summary>The namespaces of the elements and attributes that are written, or null when the namespace declarations are all written.</summary>
        public HashSet<string?>? UsedNamespaces { get; set; }

        /// <summary>
        /// The path data attributes (<c>d</c>, <c>path</c>) that are written as is: an animation or a style sheet may
        /// interpolate them with other path data, which requires the same segments.
        /// </summary>
        public HashSet<string> InterpolatedPathDataAttributes { get; } = new(StringComparer.Ordinal);

        /// <summary>The segments of the path data that can be replaced or removed.</summary>
        public PathSimplification PathSimplification { get; set; }

        /// <summary>The elements that are not removed by the options that remove subtrees, in tree order (in HTML, only the SVG elements).</summary>
        public required List<Element> Elements { get; init; }

        public required DocumentFacts Facts { get; init; }

        /// <summary>Whether the value of every attribute is written as is: an external style sheet or <c>attr()</c> may read any of them.</summary>
        public bool KeepAttributeValues { get; set; }

        /// <summary>The names of the attributes that the attribute selectors test: their value is written as is, so the selectors match the same elements.</summary>
        public HashSet<string>? SelectedAttributes { get; set; }

        /// <summary>
        /// Whether a style sheet may match the elements by their siblings or their children (<c>:nth-child()</c>, <c>+</c>,
        /// <c>:empty</c>...): the elements and the whitespace whose removal could change the matching are kept.
        /// </summary>
        public bool KeepStructure { get; set; }

        /// <summary>Whether the value of an attribute is written as is because a style sheet may test or read it.</summary>
        public bool IsAttributeValueKept(string localName) => KeepAttributeValues || (SelectedAttributes is { } selected && selected.Contains(localName));

        /// <summary>Returns the value of an attribute, with its numbers rounded.</summary>
        public string GetValue(Element element, int index) => RoundedValues.Count > 0 && RoundedValues.TryGetValue((element, index), out var value) ? value : element.GetAttributeValue(index);

        /// <summary>Whether the attribute is not written: it is in the namespace of an editor, or it has no effect.</summary>
        public bool IsAttributeRemoved(Element element, int index)
        {
            var ns = element.GetAttributeNamespace(index);
            if (formatter.RemoveEditorData && ns is not null && EditorNamespaces.Contains(ns))
                return true;

            if (html && element.IsSvgNamespace && IsRemovedInHtml(element, index, ns))
                return true;

            return RemovedAttributes.Count > 0 && RemovedAttributes.Contains((element, index));
        }

        /// <summary>
        /// Whether an attribute of an SVG element written as HTML is a namespace declaration, which the HTML parser does not
        /// read, or an attribute of an editor. The HTML parser puts the prefixed attributes in no namespace (but the
        /// <c>xlink:</c>, <c>xml:</c> and <c>xmlns:xlink</c> ones): their prefix is resolved with the <c>xmlns:</c> attributes.
        /// </summary>
        private bool IsRemovedInHtml(Element element, int index, string? ns)
        {
            if (ns == Namespaces.Xmlns)
                return IsNamespaceDeclarationRemoved(element.GetAttributeValue(index));

            if (ns is not null)
                return false;

            // An attribute selector can test the attributes of no namespace
            var name = element.GetAttributeLocalName(index);
            var colon = name.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || (SelectedAttributes is { } selected && selected.Contains(name)))
                return false;

            var prefix = name.AsSpan(0, colon);
            if (prefix is "xmlns")
                return IsNamespaceDeclarationRemoved(element.GetAttributeValue(index));

            return formatter.RemoveEditorData && IsEditorPrefix(element, prefix);

            bool IsNamespaceDeclarationRemoved(string value) => formatter.RemoveUnusedNamespaces || (formatter.RemoveEditorData && EditorNamespaces.Contains(value));
        }

        /// <summary>
        /// Whether markers may be drawn on the vertices of the paths that are written: a style sheet declares a marker property,
        /// or a <c>marker</c> element or an attribute that may draw markers is written. The ones of the subtrees that are removed
        /// (such as a metadata element) are not in the minified markup, so they do not change it when it is minified again.
        /// </summary>
        public bool HasMarkers { get; set; }

        /// <summary>Whether the coordinates of an element may be fractions of a bounding box: they are not rounded.</summary>
        public bool IsInBoundingBoxUnits(Element element) => Facts.HasBoundingBoxReferences || (Facts.HasBoundingBoxContent && DocumentFacts.IsInBoundingBoxUnits(element));

        /// <summary>Whether a text node is not written because it is empty, or because it is whitespace that is not rendered.</summary>
        public bool IsTextRemoved(Text text)
        {
            if (text.Data.Length == 0)
                return true;

            // Whitespace makes an element without element children not match :empty
            return formatter.CollapseWhitespace && text.ParentNode is Element parent && IsWhitespace(text.Data) && IsWhitespaceInsignificant(parent) &&
                !(KeepStructure && parent.FirstElementChild is null);
        }

        private static bool IsWhitespace(string value)
        {
            foreach (var c in value)
            {
                if (!InfraAscii.IsAsciiWhitespace(c))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Whether the whitespace of the children of an element is not rendered: the element is an SVG element, and neither it
        /// nor its SVG ancestors render or read their text (the SVG elements of an HTML content are checked up to it).
        /// </summary>
        private static bool IsWhitespaceInsignificant(Element element)
        {
            if (!element.IsSvgNamespace)
                return false;

            for (Node? node = element; node is Element { IsSvgNamespace: true } ancestor; node = node.ParentNode)
            {
                if (TextElements.Contains(ancestor.LocalName))
                    return false;
            }

            return true;
        }
    }

    /// <summary>The features of the document that determine which attributes can be removed.</summary>
    private sealed class DocumentFacts
    {
        private readonly HashSet<string> _identifiers = new(StringComparer.Ordinal);

        /// <summary>Whether the document has a style sheet that is not read (an external style sheet, an @import rule): the attributes are not removed.</summary>
        public bool HasUnknownStyleSheets { get; set; }

        /// <summary>Whether a style sheet uses <c>revert</c>, <c>revert-layer</c> or <c>attr()</c>, which could read the attributes: the attributes are not removed.</summary>
        public bool HasAttributeDependentValues { get; set; }

        /// <summary>Whether a style sheet uses <c>attr()</c>, which reads the text of an attribute: the attribute values are written as is.</summary>
        public bool ReadsAttributeValues { get; set; }

        /// <summary>Whether a style sheet has a selector that depends on the siblings or the children of the elements.</summary>
        public bool HasStructuralSelectors { get; set; }

        /// <summary>Whether a style sheet declares the <c>all</c> property or a custom property, which can change any property.</summary>
        public bool DeclaresAnyProperty { get; set; }

        public HashSet<string> DeclaredProperties { get; } = new(StringComparer.Ordinal);

        /// <summary>The names of the attributes tested by the attribute selectors (in lowercase).</summary>
        public HashSet<string> SelectedAttributes { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The names of the attributes animated by the SMIL animations.</summary>
        public HashSet<string> AnimatedAttributes { get; } = new(StringComparer.Ordinal);

        public bool HasAnimations { get; set; }

        /// <summary>Whether a style sheet may draw markers on the vertices of the paths: it declares a marker property, or it is an external style sheet.</summary>
        public bool HasMarkerProperties { get; set; }

        /// <summary>
        /// The <c>marker</c> elements (with the index -1) and the attributes that may draw markers on the vertices of the paths.
        /// The ones that are not written do not draw markers (see <see cref="Analysis.HasMarkers"/>).
        /// </summary>
        public List<(Element Element, int Index)> MarkerNodes { get; } = [];

        /// <summary>Whether the document has an <c>animateMotion</c> element, which may move an element along the vertices of a path.</summary>
        public bool HasMotionAnimations { get; set; }

        /// <summary>The scripts, and the elements that have an event handler attribute.</summary>
        private List<Element> ScriptElements { get; } = [];

        /// <summary>The elements that use the geometry of a <c>path</c> element, and of no other shape (<c>textPath</c>, <c>mpath</c>).</summary>
        private List<Element> PathReferenceElements { get; } = [];

        /// <summary>The <c>clipPath</c>, <c>mask</c> and <c>pattern</c> elements whose content is in fractions of a bounding box.</summary>
        private List<Element> BoundingBoxContentElements { get; } = [];

        /// <summary>The <c>use</c> elements in these elements.</summary>
        private List<Element> BoundingBoxReferenceElements { get; } = [];

        /// <summary>Whether the document has a script or an event handler attribute (see <see cref="Update"/>).</summary>
        public bool HasScripts { get; private set; }

        /// <summary>Whether the document has an element that uses the geometry of a <c>path</c> element, and of no other shape (see <see cref="Update"/>).</summary>
        public bool HasPathReferences { get; private set; }

        /// <summary>Whether the document has a <c>clipPath</c>, <c>mask</c> or <c>pattern</c> element whose content is in fractions of a bounding box (see <see cref="Update"/>).</summary>
        public bool HasBoundingBoxContent { get; private set; }

        /// <summary>Whether the content of these elements has a <c>use</c> element: any element may be in fractions of a bounding box (see <see cref="Update"/>).</summary>
        public bool HasBoundingBoxReferences { get; private set; }

        /// <summary>
        /// Updates the facts that only depend on the elements that are written: the ones of a removed subtree (such as a
        /// metadata element) are not in the minified markup, so they do not change it when it is minified again.
        /// </summary>
        public void Update(Predicate<Element> isWritten)
        {
            HasScripts = ScriptElements.Exists(isWritten);
            HasPathReferences = PathReferenceElements.Exists(isWritten);
            HasBoundingBoxContent = BoundingBoxContentElements.Exists(isWritten);
            HasBoundingBoxReferences = BoundingBoxReferenceElements.Exists(isWritten);
        }

        /// <summary>Whether a style sheet has rules that only apply under a condition (<c>@media</c>, <c>@container</c>, <c>@supports</c>): the computed values can be different where the document is rendered.</summary>
        public bool HasConditionalRules { get; set; }

        /// <summary>Whether a style sheet has a URL with a fragment, such as the one of a gradient.</summary>
        public bool HasStyleSheetFragments { get; set; }

        /// <summary>The identifiers that several elements have: they reference the first one, so removing it changes the references.</summary>
        public HashSet<string> DuplicateIdentifiers { get; } = new(StringComparer.Ordinal);

        /// <summary>The identifiers that the style sheets contain: the names of the elements in the selectors, the pseudo-classes, the properties, the keywords...</summary>
        public HashSet<string> StyleSheetKeywords { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The identifiers of elements that the style sheets may reference: the <c>#id</c> selectors (and the hexadecimal colors), and the fragments of the URLs.</summary>
        public HashSet<string> StyleSheetReferences { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Collects the facts of a document, and of the tree of the written node when it is not in the document (a detached
        /// element, a document fragment, a shadow tree): the style sheets of both may apply to the written node.
        /// </summary>
        public static DocumentFacts Collect(Document document, Node treeRoot)
        {
            var facts = new DocumentFacts();
            if (document.AdoptedStyleSheets.Count > 0)
            {
                facts.HasUnknownStyleSheets = true;
            }

            for (var child = document.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is ProcessingInstruction { Target: "xml-stylesheet" })
                {
                    facts.HasUnknownStyleSheets = true;
                }
            }

            foreach (var element in EnumerateElements(document))
            {
                facts.AddElement(element);
            }

            if (!ReferenceEquals(treeRoot, document))
            {
                foreach (var element in EnumerateElements(treeRoot))
                {
                    facts.AddElement(element);
                }
            }

            if (facts.HasUnknownStyleSheets || facts.DeclaredProperties.Overlaps(["marker", "marker-start", "marker-mid", "marker-end"]))
            {
                facts.HasMarkerProperties = true;
            }

            return facts;
        }

        private void AddElement(Element element)
        {
            for (var i = 0; i < element.AttributeCount; i++)
            {
                var attributeName = element.GetAttributeLocalName(i);
                if (attributeName == "id" && !_identifiers.Add(element.GetAttributeValue(i)))
                {
                    DuplicateIdentifiers.Add(element.GetAttributeValue(i));
                }

                // (xmlns:marker declares a namespace)
                if (element.GetAttributeNamespace(i) is null &&
                    (attributeName.StartsWith("marker", StringComparison.Ordinal) ||
                    (attributeName == "style" && element.GetAttributeValue(i).Contains("marker", StringComparison.OrdinalIgnoreCase))))
                {
                    MarkerNodes.Add((element, i));
                }

                if ((attributeName.Length > 2 && attributeName.StartsWith("on", StringComparison.Ordinal)) ||
                    (attributeName == "href" && InfraAscii.StripLeadingAndTrailingAsciiWhitespace(element.GetAttributeValue(i)).StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)))
                {
                    ScriptElements.Add(element);
                }
            }

            if (element.LocalName == "script" && (element.IsSvgNamespace || element.IsHtmlNamespace))
            {
                ScriptElements.Add(element);
            }

            if (element.IsSvgNamespace)
            {
                var localName = element.LocalName;
                if (HasBoundingBoxUnits(element))
                {
                    BoundingBoxContentElements.Add(element);
                }
                else if (localName == "use" && BoundingBoxContentElements.Count > 0 && IsInBoundingBoxUnits(element))
                {
                    BoundingBoxReferenceElements.Add(element);
                }
                else if (localName is "textPath" or "mpath")
                {
                    PathReferenceElements.Add(element);
                }

                if (localName == "style")
                {
                    AddStyleSheet(element.GetChildTextContent());
                }
                else if (localName == "marker")
                {
                    MarkerNodes.Add((element, -1));
                }
                else if (AnimationElements.Contains(localName))
                {
                    HasAnimations = true;
                    if (localName == "animateMotion")
                    {
                        HasMotionAnimations = true;
                    }

                    if (element.GetAttributeValue("attributeName") is { } attributeName)
                    {
                        AnimatedAttributes.Add(InfraAscii.StripLeadingAndTrailingAsciiWhitespace(attributeName).ToString());
                    }
                }
            }
            else if (element.IsHtmlNamespace)
            {
                if (element.LocalName == "style")
                {
                    AddStyleSheet(element.GetChildTextContent());
                }
                else if (element.LocalName == "link" && IsStyleSheetLink(element.GetAttributeValue("rel")))
                {
                    HasUnknownStyleSheets = true;
                }
            }
        }

        /// <summary>Whether the content of an element is in fractions of the bounding box of the element that references it.</summary>
        public static bool HasBoundingBoxUnits(Element element)
        {
            var attribute = element.LocalName switch
            {
                "clipPath" => "clipPathUnits",
                "mask" => "maskContentUnits",
                "pattern" => "patternContentUnits",
                _ => null,
            };

            return attribute is not null && element.GetAttributeValue(attribute) is { } units && InfraAscii.StripLeadingAndTrailingAsciiWhitespace(units) is "objectBoundingBox";
        }

        /// <summary>Whether an ancestor of an element has its content in fractions of a bounding box.</summary>
        public static bool IsInBoundingBoxUnits(Element element)
        {
            for (var node = element.ParentNode; node is Element ancestor; node = node.ParentNode)
            {
                if (ancestor.IsSvgNamespace && HasBoundingBoxUnits(ancestor))
                    return true;
            }

            return false;
        }

        /// <summary>Returns whether a declaration block declares one of the properties.</summary>
        public static bool DeclaresProperty(string declarations, FrozenSet<string> properties)
        {
            var tokenizer = new CssTokenizer(declarations);
            string? identifier = null;
            while (tokenizer.ConsumeToken() is { Type: not CssTokenType.EndOfFile } token)
            {
                if (token.Type == CssTokenType.Whitespace)
                    continue;

                if (token.Type == CssTokenType.Colon && identifier is not null && properties.Contains(InfraAscii.ToAsciiLowercase(identifier)))
                    return true;

                identifier = token.Type == CssTokenType.Ident ? token.Value : null;
            }

            return false;
        }

        private static bool IsStyleSheetLink(string? rel)
        {
            if (rel is null)
                return false;

            foreach (var range in rel.AsSpan().SplitAny(" \t\n\f\r"))
            {
                if (InfraAscii.EqualsIgnoreAsciiCase(rel.AsSpan()[range], "stylesheet"))
                    return true;
            }

            return false;
        }

        /// <summary>Reads the tokens of a style sheet: the declared properties, the attribute selectors and the structural selectors.</summary>
        private void AddStyleSheet(string text)
        {
            var tokenizer = new CssTokenizer(text);
            var bracketDepth = 0;
            string? identifier = null;
            while (tokenizer.ConsumeToken() is { Type: not CssTokenType.EndOfFile } token)
            {
                switch (token.Type)
                {
                    case CssTokenType.Whitespace:
                        // An identifier followed by whitespace and a colon is a property
                        continue;

                    case CssTokenType.AtKeyword when InfraAscii.EqualsIgnoreAsciiCase(token.Value, "import"):
                        HasUnknownStyleSheets = true;
                        break;

                    case CssTokenType.AtKeyword when InfraAscii.EqualsIgnoreAsciiCase(token.Value, "media") || InfraAscii.EqualsIgnoreAsciiCase(token.Value, "container") || InfraAscii.EqualsIgnoreAsciiCase(token.Value, "supports"):
                        HasConditionalRules = true;
                        break;

                    case CssTokenType.LeftSquareBracket:
                        bracketDepth++;
                        break;

                    case CssTokenType.RightSquareBracket:
                        bracketDepth = Math.Max(0, bracketDepth - 1);
                        break;

                    case CssTokenType.Colon when identifier is not null:
                        AddDeclaredProperty(identifier);
                        break;

                    case CssTokenType.Hash:
                        StyleSheetReferences.Add(token.Value);
                        break;

                    case CssTokenType.Url or CssTokenType.String when token.Value.Contains('#', StringComparison.Ordinal):
                        HasStyleSheetFragments = true;
                        ReplaceUrlFragment(token.Value, canReplace: false, (id, _) =>
                        {
                            StyleSheetReferences.Add(id);
                            return null;
                        });
                        break;

                    case CssTokenType.Ident:
                        StyleSheetKeywords.Add(token.Value);
                        if (bracketDepth > 0)
                        {
                            SelectedAttributes.Add(token.Value);
                        }

                        if (InfraAscii.EqualsIgnoreAsciiCase(token.Value, "revert") || InfraAscii.EqualsIgnoreAsciiCase(token.Value, "revert-layer"))
                        {
                            HasAttributeDependentValues = true;
                        }

                        if (IsStructuralPseudoClass(token.Value))
                        {
                            HasStructuralSelectors = true;
                        }

                        break;

                    case CssTokenType.Function:
                        if (InfraAscii.EqualsIgnoreAsciiCase(token.Value, "attr"))
                        {
                            HasAttributeDependentValues = true;
                            ReadsAttributeValues = true;
                        }

                        if (token.Value.StartsWith("nth-", StringComparison.OrdinalIgnoreCase) || InfraAscii.EqualsIgnoreAsciiCase(token.Value, "has"))
                        {
                            HasStructuralSelectors = true;
                        }

                        break;

                    case CssTokenType.Delim when token.IsDelim('+') || token.IsDelim('~'):
                        HasStructuralSelectors = true;
                        break;
                }

                identifier = token.Type == CssTokenType.Ident ? token.Value : null;
            }

            static bool IsStructuralPseudoClass(string name) =>
                InfraAscii.EqualsIgnoreAsciiCase(name, "first-child") || InfraAscii.EqualsIgnoreAsciiCase(name, "last-child") || InfraAscii.EqualsIgnoreAsciiCase(name, "only-child") ||
                InfraAscii.EqualsIgnoreAsciiCase(name, "first-of-type") || InfraAscii.EqualsIgnoreAsciiCase(name, "last-of-type") || InfraAscii.EqualsIgnoreAsciiCase(name, "only-of-type") ||
                InfraAscii.EqualsIgnoreAsciiCase(name, "empty");
        }

        private void AddDeclaredProperty(string name)
        {
            if (CssPropertyRegistry.IsCustomProperty(name) || InfraAscii.EqualsIgnoreAsciiCase(name, "all"))
            {
                DeclaresAnyProperty = true;
                return;
            }

            name = InfraAscii.ToAsciiLowercase(name);
            DeclaredProperties.Add(name);
            if (CssPropertyRegistry.Get(name) is { } definition)
            {
                if (definition.AliasOf is { } alias)
                {
                    DeclaredProperties.Add(alias);
                    definition = CssPropertyRegistry.Get(alias) ?? definition;
                }

                if (definition.IsShorthand)
                {
                    DeclaredProperties.UnionWith(CssPropertyRegistry.GetLonghandsRecursive(definition));
                }
            }
        }
    }

    /// <summary>
    /// Whether a prefix is bound to the namespace of an editor by an <c>xmlns:</c> attribute of no namespace of the element or
    /// of its closest ancestor that declares it: the HTML parser keeps the prefixed attributes and elements of the SVG content
    /// with their prefix, and their declarations as attributes.
    /// </summary>
    private static bool IsEditorPrefix(Element element, ReadOnlySpan<char> prefix)
    {
        for (Node? node = element; node is Element current; node = node.ParentNode)
        {
            for (var i = 0; i < current.AttributeCount; i++)
            {
                var name = current.GetAttributeLocalName(i);
                if (name.Length == prefix.Length + 6 && name.StartsWith("xmlns:", StringComparison.Ordinal) && name.AsSpan(6).SequenceEqual(prefix) && current.GetAttributeNamespace(i) is null)
                    return EditorNamespaces.Contains(current.GetAttributeValue(i));
            }
        }

        return false;
    }

    /// <summary>Enumerates the elements of a subtree in tree order, with the content of the template elements.</summary>
    private static IEnumerable<Element> EnumerateElements(Node root, Func<Element, bool>? skipSubtree = null)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is Element element)
            {
                // The subtree is skipped before the element is returned, so the caller sees what skipSubtree marked
                var skip = skipSubtree is not null && skipSubtree(element);
                yield return element;
                if (skip)
                    continue;
            }

            if (node is HtmlTemplateElement template)
            {
                stack.Push(template.Content);
            }

            for (var child = node.LastChild; child is not null; child = child.PreviousSibling)
            {
                if (child is Element or DocumentFragment)
                {
                    stack.Push(child);
                }
            }
        }
    }

    /// <summary>Determines the nodes and attributes that are not written.</summary>
    /// <param name="formatter">The options of the minification.</param>
    /// <param name="root">The node that is written.</param>
    /// <param name="html">Whether the node is written as HTML (see <see cref="Minifier"/>).</param>
    /// <param name="removeComments">Whether the comments are removed.</param>
    private sealed partial class Analyzer(SvgMinifyFormatter formatter, Node root, bool html, bool removeComments)
    {
        private readonly Analysis _analysis = new(formatter, html)
        {
            Elements = [],
            Facts = DocumentFacts.Collect(root as Document ?? root.NodeDocument, root.GetRootNode()),
        };

        /// <summary>The elements that are only kept because of their identifiers (see <see cref="IsReferenceable"/>).</summary>
        private readonly List<Element> _referenceableElements = [];

        /// <summary>Whether the nodes are written (see <see cref="IsWritten"/>), since the last <see cref="UpdateFacts"/>.</summary>
        private readonly Dictionary<Node, bool> _writtenNodes = new(ReferenceEqualityComparer.Instance);

        /// <summary>The nodes of the current walk of <see cref="IsWritten"/>.</summary>
        private readonly List<Node> _writtenWalk = [];

        /// <summary>The elements that are written, in tree order (before the empty containers are removed).</summary>
        private List<Element> Elements => _analysis.Elements;

        private DocumentFacts Facts => _analysis.Facts;

        public Analysis Analyze()
        {
            var facts = Facts;
            _analysis.KeepAttributeValues = facts.HasUnknownStyleSheets || facts.ReadsAttributeValues;
            _analysis.SelectedAttributes = facts.SelectedAttributes;
            _analysis.KeepStructure = facts.HasStructuralSelectors || facts.HasUnknownStyleSheets;
            // In HTML, only the SVG elements are minified
            foreach (var element in EnumerateElements(root, IsRemovedSubtree))
            {
                if (!_analysis.RemovedElements.Contains(element) && (!html || element.IsSvgNamespace))
                {
                    Elements.Add(element);
                }
            }

            // The identifiers and the rounded values are determined first, as they change the attributes that can be removed
            UpdateFacts();
            if (formatter.ShortenIdentifiers)
            {
                RemoveUnreferencedIdentifiers();
            }

            RoundValues();

            // A removed attribute can be the last reference to an element (fill="url(#a)" style="fill:red"), and more attributes
            // can be removed when an element has no identifier anymore. The number of passes is limited, as each one computes the
            // styles of the document.
            var pass = 0;
            do
            {
                if (formatter.RemoveDefaultAttributes)
                {
                    RemoveDefaultAttributes();
                }

                pass++;
            }
            while (formatter.ShortenIdentifiers && pass <= MaxIdentifierPasses && RemoveUnreferencedIdentifiers());

            // A removed container has no attributes, so it references no element
            if (formatter.RemoveEmptyContainers)
            {
                RemoveEmptyContainers();
            }

            if (formatter.ShortenIdentifiers)
            {
                RenameIdentifiers();
            }

            // The HTML parser does not read the namespace declarations: they are all removed (see Analysis.IsAttributeRemoved)
            if (formatter.RemoveUnusedNamespaces && !html)
            {
                CollectUsedNamespaces();
            }

            AnalyzePathData();
            return _analysis;
        }

        /// <summary>Updates the facts that depend on the elements that are written, once some of them are removed.</summary>
        private void UpdateFacts()
        {
            _writtenNodes.Clear();
            Facts.Update(IsWritten);
        }

        /// <summary>Rounds the coordinates and the sizes of the elements, but for the path data.</summary>
        private void RoundValues()
        {
            if (formatter.Precision is not { } precision || !formatter.ShortenNumbers)
                return;

            foreach (var element in Elements)
            {
                if (!element.IsSvgNamespace || _analysis.IsInBoundingBoxUnits(element))
                    continue;

                for (var i = 0; i < element.AttributeCount; i++)
                {
                    var name = element.GetAttributeLocalName(i);
                    if (element.GetAttributeNamespace(i) is not null || !IsRoundedAttribute(element, name) || _analysis.IsAttributeValueKept(name) || _analysis.IsAttributeRemoved(element, i))
                        continue;

                    // An element whose size is zero is not rendered
                    var isSize = name is "width" or "height" or "r" or "rx" or "ry" or "stroke-width";
                    var value = element.GetAttributeValue(i);
                    var rounded = name == "points" ? SvgValueMinifier.MinifyNumberList(value, precision) : SvgValueMinifier.MinifyLengths(value, precision, keepNonZero: isSize);
                    if (rounded is not null)
                    {
                        _analysis.RoundedValues[(element, i)] = rounded;
                    }
                }
            }
        }

        /// <summary>
        /// Whether an attribute is a coordinate or a size in the user space whose error does not depend on the rest of the
        /// document: not the numbers that are repeated or added (the dashes, the offsets of the glyphs, the tiles of the
        /// patterns), the ones that scale the content (<c>viewBox</c>, <c>font-size</c>), nor the fractions (the opacities, the
        /// gradients in bounding box units).
        /// </summary>
        private static bool IsRoundedAttribute(Element element, string name) => (element.LocalName, name) switch
        {
            (_, "stroke-width") => true,
            ("rect", "x" or "y" or "width" or "height" or "rx" or "ry") => true,
            ("circle", "cx" or "cy" or "r") => true,
            ("ellipse", "cx" or "cy" or "rx" or "ry") => true,
            ("line", "x1" or "y1" or "x2" or "y2") => true,
            ("polyline" or "polygon", "points") => true,
            ("image" or "use", "x" or "y" or "width" or "height") => true,
            ("text" or "tspan", "x" or "y") => true,
            ("linearGradient", "x1" or "y1" or "x2" or "y2") or ("radialGradient", "cx" or "cy" or "r" or "fx" or "fy" or "fr") =>
                element.GetAttributeValue("gradientUnits") is { } units && InfraAscii.StripLeadingAndTrailingAsciiWhitespace(units) is "userSpaceOnUse",
            _ => false,
        };

        /// <summary>Determines the path data that is written as is, and the segments that can be simplified.</summary>
        private void AnalyzePathData()
        {
            var facts = Facts;
            foreach (var name in (ReadOnlySpan<string>)["d", "path"])
            {
                if (facts.AnimatedAttributes.Contains(name))
                {
                    _analysis.InterpolatedPathDataAttributes.Add(name);
                }
            }

            // The d property can be animated or transitioned by a style sheet
            if (facts.DeclaredProperties.Contains("d") || facts.HasUnknownStyleSheets)
            {
                _analysis.InterpolatedPathDataAttributes.Add("d");
            }

            UpdateFacts();
            _analysis.HasMarkers = facts.HasMarkerProperties || facts.MarkerNodes.Exists(node => IsWritten(node.Element) && (node.Index < 0 || !_analysis.IsAttributeRemoved(node.Element, node.Index)));
            _analysis.PathSimplification = !formatter.ShortenPathData || !formatter.SimplifyPathData ? PathSimplification.None
                : _analysis.HasMarkers || facts.HasMotionAnimations ? PathSimplification.KeepVertices
                : PathSimplification.All;
        }

        /// <summary>
        /// Whether an element is written: neither it nor one of its ancestors is removed (the descendants of a removed subtree are
        /// not all marked as removed). The ancestors of the content of a template are the ones of the template element. The
        /// result of each node of the walk is cached, so that the markers of a large removed subtree do not walk the same
        /// ancestors again.
        /// </summary>
        private bool IsWritten(Element element)
        {
            var result = true;
            _writtenWalk.Clear();
            for (Node? node = element; node is not null; node = node.ParentNode ?? (node as DocumentFragment)?.Host)
            {
                if (_writtenNodes.TryGetValue(node, out var cached))
                {
                    result = cached;
                    break;
                }

                _writtenWalk.Add(node);
                if (node is Element ancestor && _analysis.RemovedElements.Contains(ancestor))
                {
                    result = false;
                    break;
                }
            }

            foreach (var node in _writtenWalk)
            {
                _writtenNodes[node] = result;
            }

            return result;
        }

        /// <summary>
        /// Marks the metadata, the titles, the descriptions and the elements of the editors as removed: their subtree is not
        /// written. They are kept when a style sheet may match the elements by their siblings or their children, as removing them
        /// would change the matching.
        /// </summary>
        private bool IsRemovedSubtree(Element element)
        {
            if (IsWrittenRoot(element) || _analysis.KeepStructure || !IsRemovableElement(element) || HasActiveDescendants(element))
                return false;

            if (IsReferenceable(element))
            {
                _referenceableElements.Add(element);
                return false;
            }

            _analysis.RemovedElements.Add(element);
            return true;
        }

        /// <summary>
        /// Whether the element is the written element or the document element: it is never removed, as a document without
        /// document element is not well-formed (e.g. the root element is in the namespace of an editor).
        /// </summary>
        private bool IsWrittenRoot(Element element) => ReferenceEquals(element, root) || element.ParentNode is Document;

        /// <summary>Whether the options remove an element of this type: the metadata, the titles, the descriptions and the elements of the editors.</summary>
        private bool IsRemovableElement(Element element) => (element.IsSvgNamespace && element.LocalName switch
        {
            "metadata" => formatter.RemoveMetadata,
            "title" => formatter.RemoveTitles,
            "desc" => formatter.RemoveDescriptions,
            _ => false,
        }) || (formatter.RemoveEditorData && IsEditorElement(element));

        /// <summary>
        /// Whether removing a subtree that is not rendered can change the element that a reference resolves to: the subtree has
        /// an identifier that another element has, or an element with an identifier, such as a gradient, or an HTML element that
        /// labels another one (the content of a title is HTML in an HTML document). The identifier of a removable element does
        /// not keep the subtree: the element is removed from it anyway.
        /// </summary>
        private bool IsReferenceable(Element element)
        {
            foreach (var descendant in EnumerateElements(element))
            {
                var index = descendant.FindAttribute(@namespace: null, "id");
                if (index < 0 || _analysis.IsAttributeRemoved(descendant, index))
                    continue;

                if (Facts.DuplicateIdentifiers.Contains(descendant.GetAttributeValue(index)) || ((descendant.IsSvgNamespace || descendant.IsHtmlNamespace) && !IsRemovableElement(descendant) && !IsEditorElement(descendant)))
                    return true;
            }

            return false;
        }

        /// <summary>Removes the subtrees that were kept because of their identifiers (see <see cref="IsReferenceable"/>), once these identifiers are removed. Returns whether a subtree is removed.</summary>
        private bool RemoveUnreferenceableElements()
        {
            var result = false;
            foreach (var element in _referenceableElements)
            {
                if (!_analysis.RemovedElements.Contains(element) && !IsReferenceable(element))
                {
                    _analysis.RemovedElements.UnionWith(EnumerateElements(element));
                    result = true;
                }
            }

            return result;
        }

        /// <summary>
        /// Whether the element is in the namespace of an editor. In HTML, the prefixed elements of the SVG content are SVG
        /// elements whose local name has the prefix (<c>sodipodi:namedview</c>).
        /// </summary>
        private bool IsEditorElement(Element element)
        {
            if (element.NamespaceUri is { } ns && EditorNamespaces.Contains(ns))
                return true;

            return html && element.IsSvgNamespace && element.LocalName.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 &&
                IsEditorPrefix(element, element.LocalName.AsSpan(0, colon));
        }

        /// <summary>
        /// Whether a subtree has elements that apply wherever they are in the document: the style sheets, the scripts and the
        /// animations (which can reference an element with <c>href</c>).
        /// </summary>
        private static bool HasActiveDescendants(Element element)
        {
            foreach (var descendant in EnumerateElements(element))
            {
                if ((descendant.IsSvgNamespace || descendant.IsHtmlNamespace) && descendant.LocalName is "style" or "script" or "link")
                    return true;

                if (descendant.IsSvgNamespace && AnimationElements.Contains(descendant.LocalName))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Removes the <c>g</c> and <c>defs</c> elements that have no attributes and whose children are not written. The
        /// elements are visited in reverse tree order, so the children are visited before their parent.
        /// </summary>
        private void RemoveEmptyContainers()
        {
            if (_analysis.KeepStructure)
                return;

            for (var i = Elements.Count - 1; i >= 0; i--)
            {
                var element = Elements[i];
                if (IsWrittenRoot(element) || !element.IsSvgNamespace || element.LocalName is not ("g" or "defs") ||
                    element.ParentNode is Element { IsSvgNamespace: true, LocalName: "switch" })
                {
                    continue;
                }

                if (HasWrittenAttributes(element) || HasWrittenChildren(element))
                    continue;

                _analysis.RemovedElements.Add(element);
            }

            bool HasWrittenAttributes(Element element)
            {
                for (var i = 0; i < element.AttributeCount; i++)
                {
                    // The namespace declarations of an empty element are not used
                    if (element.GetAttributeNamespace(i) != Namespaces.Xmlns && !_analysis.IsAttributeRemoved(element, i))
                        return true;
                }

                return false;
            }

            bool HasWrittenChildren(Element element)
            {
                for (var child = element.FirstChild; child is not null; child = child.NextSibling)
                {
                    var removed = child switch
                    {
                        Element childElement => _analysis.RemovedElements.Contains(childElement),
                        Text text => _analysis.IsTextRemoved(text),
                        Comment => removeComments,
                        _ => false,
                    };

                    if (!removed)
                        return true;
                }

                return false;
            }
        }

        /// <summary>Collects the namespaces of the elements and attributes that are written.</summary>
        private void CollectUsedNamespaces()
        {
            var namespaces = new HashSet<string?>(StringComparer.Ordinal);
            foreach (var element in Elements)
            {
                // The descendants of a removed element are removed, or not enumerated
                if (_analysis.RemovedElements.Contains(element))
                    continue;

                namespaces.Add(element.NamespaceUri);
                for (var i = 0; i < element.AttributeCount; i++)
                {
                    var ns = element.GetAttributeNamespace(i);
                    if (ns is not null && ns != Namespaces.Xmlns && !_analysis.IsAttributeRemoved(element, i))
                    {
                        namespaces.Add(ns);
                    }
                }
            }

            _analysis.UsedNamespaces = namespaces;
        }

        /// <summary>
        /// Removes the attributes whose value is the default one, and the presentation attributes that do not change the computed
        /// value of their property. The computed values are compared in a copy of the document without its style sheets: an
        /// attribute is not removed when a style sheet could make it matter.
        /// </summary>
        private void RemoveDefaultAttributes()
        {
            // The computed values are only known for the nodes of a document
            var document = root as Document ?? root.NodeDocument;
            if (!(root is Document || root.IsConnected))
                return;

            var facts = Facts;
            if (facts.HasUnknownStyleSheets || facts.HasAttributeDependentValues)
                return;

            // The elements that render text and are written (the ones of the metadata are not): the text content elements, and
            // the foreignObject elements and the HTML elements (e.g. in a desc element of an HTML document), whose content inherits
            // the white-space-collapse property that xml:space sets, and whose whitespace the HTML minifier keeps accordingly
            var hasTextContent = Elements.Exists(element => element.IsSvgNamespace && !_analysis.RemovedElements.Contains(element) &&
                (TextContentElements.Contains(element.LocalName) || element.LocalName == "foreignObject" || element.ChildNodes.Any(child => child is Element { IsHtmlNamespace: true })));
            var candidates = new List<(Element Element, int Index, string Property)>();
            foreach (var element in Elements)
            {
                if (!element.IsSvgNamespace || _analysis.RemovedElements.Contains(element))
                    continue;

                // The computed values are only known for the elements of the document, not for the content of a template
                var isConnected = element.IsConnected;
                for (var i = 0; i < element.AttributeCount; i++)
                {
                    if (_analysis.IsAttributeRemoved(element, i))
                        continue;

                    var ns = element.GetAttributeNamespace(i);
                    var localName = element.GetAttributeLocalName(i);
                    if (facts.SelectedAttributes.Contains(localName))
                        continue;

                    if (ns == Namespaces.Xml)
                    {
                        // https://svgwg.org/svg2-draft/text.html#WhiteSpace: xml:space only changes the whitespace of the rendered text
                        if (localName == "space" && !hasTextContent)
                        {
                            _analysis.RemovedAttributes.Add((element, i));
                        }

                        continue;
                    }

                    if (ns is not null)
                        continue;

                    var value = _analysis.GetValue(element, i);
                    if (CssSubstitution.MayContainSubstitution(value))
                        continue;

                    if (IsDefaultAttributeValue(element, localName, value))
                    {
                        _analysis.RemovedAttributes.Add((element, i));
                    }
                    else if (isConnected && IsPresentationAttribute(element, localName) && !facts.AnimatedAttributes.Contains(localName))
                    {
                        candidates.Add((element, i, localName));
                    }
                }
            }

            if (candidates.Count == 0)
                return;

            // The copy of the document has no style sheets: the computed values only depend on the attributes, the style
            // attributes and the user agent style sheet
            var copy = (Document)document.CloneNode(subtree: true);
            var copies = new Dictionary<Element, Element>(ReferenceEqualityComparer.Instance);
            MapElements(document, copy, copies);
            foreach (var element in EnumerateElements(copy).Where(element => element.LocalName == "style" && (element.IsSvgNamespace || element.IsHtmlNamespace)).ToList())
            {
                element.Remove();
            }

            // The attributes of the copy are the ones that are written: the rounded values, without the attributes that are removed
            foreach (var ((element, index), value) in _analysis.RoundedValues)
            {
                copies.GetValueOrDefault(element)?.SetAttributeNS(null, element.GetAttributeLocalName(index), value);
            }

            foreach (var (element, index) in _analysis.RemovedAttributes)
            {
                copies.GetValueOrDefault(element)?.RemoveAttributeNS(element.GetAttributeNamespace(index), element.GetAttributeLocalName(index));
            }

            // The ancestors of the written element are not written: an inherited value must be set by the written element or one of its descendants
            var writtenRoot = root is Element rootElement ? copies.GetValueOrDefault(rootElement) : null;
            var engine = copy.GetStyleEngine();

            // The removed attributes stay in the copy, as their element has the same computed values without them: a change of an
            // element computes the styles of all its descendants again. The style of an element without an attribute is the one of
            // an element without children at the same place in the tree. All these elements are inserted before their styles are
            // read, for the first candidate of each element, then for the second one...: a change of the tree between two styles
            // reads the ancestors again.
            var removedAttributes = new Dictionary<Element, List<string>>(ReferenceEqualityComparer.Instance);
            var remaining = new List<AttributeCandidate>();
            foreach (var (element, index, property) in candidates)
            {
                if (!copies.TryGetValue(element, out var copyElement) || CssPropertyRegistry.Get(property) is not { } definition)
                    continue;

                if (definition.AliasOf is { } alias)
                {
                    definition = CssPropertyRegistry.Get(alias);
                    if (definition is null)
                        continue;
                }

                List<string> longhands = definition.IsShorthand ? CssPropertyRegistry.GetLonghandsRecursive(definition) : [definition.Name];
                if (longhands.Count == 0)
                    continue;

                remaining.Add(new(element, index, property, copyElement, longhands, longhands.Exists(name => CssPropertyRegistry.Get(name)?.Inherited == true)));
            }

            // The document has a single root element: it is replaced
            foreach (var candidate in remaining.Where(candidate => candidate.CopyElement.ParentNode is Document))
            {
                var clone = CloneWithout(candidate.CopyElement, candidate.Property);
                var values = GetComputedValues(engine, candidate.CopyElement, candidate.Longhands);
                var canRemove = CanRemove(candidate.CopyElement, candidate.Longhands, candidate.Inherited);
                candidate.CopyElement.ReplaceWith(clone);
                if (canRemove && GetComputedValues(engine, clone, candidate.Longhands) == values)
                {
                    Remove(candidate.Element, candidate.Index, candidate.Property, candidate.CopyElement);
                }

                clone.ReplaceWith(candidate.CopyElement);
            }

            remaining.RemoveAll(candidate => candidate.CopyElement.ParentNode is Document);
            var clones = new Dictionary<Element, Element>(ReferenceEqualityComparer.Instance);
            while (remaining.Count > 0)
            {
                clones.Clear();
                var next = new List<AttributeCandidate>();
                var current = new List<AttributeCandidate>();
                foreach (var candidate in remaining)
                {
                    if (clones.ContainsKey(candidate.CopyElement))
                    {
                        next.Add(candidate);
                        continue;
                    }

                    var clone = CloneWithout(candidate.CopyElement, candidate.Property);
                    clones.Add(candidate.CopyElement, clone);

                    // (the style elements were removed from the copy: they have no parent)
                    candidate.CopyElement.ParentNode?.InsertBefore(clone, candidate.CopyElement.NextSibling);
                    current.Add(candidate);
                }

                foreach (var candidate in current)
                {
                    if (CanRemove(candidate.CopyElement, candidate.Longhands, candidate.Inherited)
                        && GetComputedValues(engine, candidate.CopyElement, candidate.Longhands) == GetComputedValues(engine, clones[candidate.CopyElement], candidate.Longhands))
                    {
                        Remove(candidate.Element, candidate.Index, candidate.Property, candidate.CopyElement);
                    }
                }

                foreach (var clone in clones.Values)
                {
                    clone.Remove();
                }

                remaining = next;
            }

            bool CanRemove(Element element, List<string> longhands, bool inherited) => !inherited || CanRemoveInheritedProperty(facts, element, writtenRoot, longhands, engine);

            void Remove(Element element, int index, string property, Element copyElement)
            {
                _analysis.RemovedAttributes.Add((element, index));
                if (!removedAttributes.TryGetValue(copyElement, out var names))
                {
                    names = [];
                    removedAttributes.Add(copyElement, names);
                }

                names.Add(property);
            }

            Element CloneWithout(Element element, string property)
            {
                var clone = (Element)element.CloneNode(subtree: false);
                clone.RemoveAttributeNS(null, property);
                foreach (var name in removedAttributes.GetValueOrDefault(element) ?? [])
                {
                    clone.RemoveAttributeNS(null, name);
                }

                return clone;
            }

            static string GetComputedValues(StyleEngine engine, Element element, List<string> properties)
            {
                var style = engine.GetStyle(element);
                return properties.Count == 1 ? style.GetComputedValue(properties[0]) : string.Join('\n', properties.Select(style.GetComputedValue));
            }
        }

        /// <summary>A presentation attribute that may be removed, with its element in the copy of the document and the longhands that it sets.</summary>
        private sealed record AttributeCandidate(Element Element, int Index, string Property, Element CopyElement, List<string> Longhands, bool Inherited);

        /// <summary>
        /// Whether the attribute of an inherited property can be removed: no style sheet nor animation changes the property,
        /// and an ancestor sets it (a presentation attribute or a style attribute), so the value that the element inherits
        /// without the attribute does not depend on where the document is used (e.g. a <c>use</c> element of another document,
        /// or an HTML document that inlines the SVG). The elements between them have no identifier, so a <c>use</c> element
        /// cannot reference them. When an element is written without its ancestors, the ancestor must be the written element or
        /// one of its descendants (<paramref name="writtenRoot"/>).
        /// The attributes that are removed are still set on the ancestors: another ancestor sets the same property.
        /// </summary>
        private static bool CanRemoveInheritedProperty(DocumentFacts facts, Element element, Element? writtenRoot, List<string> properties, StyleEngine engine)
        {
            if (facts.HasAnimations || facts.DeclaresAnyProperty || properties.Exists(facts.DeclaredProperties.Contains))
                return false;

            for (var node = (Node)element; node is Element current; node = node.ParentNode)
            {
                if (!ReferenceEquals(current, element) && properties.TrueForAll(property => IsSet(current, property)))
                    return true;

                if (ReferenceEquals(current, writtenRoot) || current.HasAttribute("id"))
                    return false;
            }

            return false;

            bool IsSet(Element ancestor, string property)
            {
                if (!engine.GetStyle(ancestor).TryGetCascadedValue(property, out var cascaded))
                    return false;

                var text = cascaded.Value.ComputationValue ?? cascaded.Value.Value;
                return text is not null && !CssSubstitution.MayContainSubstitution(text) && !NonPinningKeywords.Contains(text.Trim());
            }
        }

        /// <summary>Whether the attribute is a presentation attribute of the element (https://svgwg.org/svg2-draft/styling.html#PresentationAttributes).</summary>
        private static bool IsPresentationAttribute(Element element, string name)
        {
            if (name is "d" or "transform" or "pathLength" || !PresentationalHints.IsSvgPresentationAttribute(element, name))
                return false;

            // The fill attribute of the animation elements and the width and height attributes of a nested svg element are not
            // presentation attributes (https://github.com/w3c/svgwg/issues/1057): the ones of the outermost svg element are not
            // removed either, as they are also its natural size
            return !(name == "fill" && AnimationElements.Contains(element.LocalName)) && !(name is "width" or "height" && element.LocalName == "svg");
        }

        /// <summary>
        /// Whether the attribute has the value it has when it is not specified. The attributes of the gradients, patterns and
        /// filters that reference another one (with <c>href</c>) are not removed: they would be inherited from it.
        /// </summary>
        private static bool IsDefaultAttributeValue(Element element, string name, string value)
        {
            var localName = element.LocalName;
            if (localName is "linearGradient" or "radialGradient" or "pattern" or "filter" && (element.HasAttribute("href") || element.HasAttributeNS(Namespaces.XLink, "href")))
                return false;

            var trimmed = InfraAscii.StripLeadingAndTrailingAsciiWhitespace(value);
            return (localName, name) switch
            {
                ("svg" or "symbol" or "image" or "marker" or "pattern" or "view" or "feImage", "preserveAspectRatio") => IsDefaultPreserveAspectRatio(trimmed),
                ("linearGradient" or "radialGradient", "gradientUnits") => trimmed.SequenceEqual("objectBoundingBox"),
                ("linearGradient" or "radialGradient", "spreadMethod") => trimmed.SequenceEqual("pad"),
                ("linearGradient", "x1" or "y1" or "y2") => IsZeroLength(trimmed),
                ("linearGradient", "x2") => IsLength(trimmed, 100, "%"),
                ("radialGradient", "cx" or "cy" or "r") => IsLength(trimmed, 50, "%"),
                ("radialGradient", "fr") => IsZeroLength(trimmed),
                ("pattern", "patternUnits") => trimmed.SequenceEqual("objectBoundingBox"),
                ("pattern", "patternContentUnits") => trimmed.SequenceEqual("userSpaceOnUse"),
                ("pattern", "x" or "y") => IsZeroLength(trimmed),
                ("clipPath", "clipPathUnits") => trimmed.SequenceEqual("userSpaceOnUse"),
                ("mask", "maskUnits") => trimmed.SequenceEqual("objectBoundingBox"),
                ("mask", "maskContentUnits") => trimmed.SequenceEqual("userSpaceOnUse"),
                ("mask" or "filter", "x" or "y") => IsLength(trimmed, -10, "%"),
                ("mask" or "filter", "width" or "height") => IsLength(trimmed, 120, "%"),
                ("filter", "filterUnits") => trimmed.SequenceEqual("objectBoundingBox"),
                ("filter", "primitiveUnits") => trimmed.SequenceEqual("userSpaceOnUse"),
                ("marker", "markerUnits") => trimmed.SequenceEqual("strokeWidth"),
                ("marker", "refX" or "refY") => IsZeroLength(trimmed),
                ("marker", "markerWidth" or "markerHeight") => IsLength(trimmed, 3, ""),
                ("line", "x1" or "y1" or "x2" or "y2") => IsZeroLength(trimmed),
                _ => false,
            };

            static bool IsDefaultPreserveAspectRatio(ReadOnlySpan<char> value)
            {
                var position = 0;
                var tokens = 0;
                while (position < value.Length)
                {
                    var start = position;
                    while (position < value.Length && !InfraAscii.IsAsciiWhitespace(value[position]))
                    {
                        position++;
                    }

                    var token = value[start..position];
                    var expected = tokens == 0 ? "xMidYMid" : "meet";
                    if (tokens > 1 || !token.SequenceEqual(expected))
                        return false;

                    tokens++;
                    while (position < value.Length && InfraAscii.IsAsciiWhitespace(value[position]))
                    {
                        position++;
                    }
                }

                return tokens > 0;
            }
        }

        /// <summary>Whether the value is a single number of value 0, with or without unit (all the zero lengths are equal).</summary>
        private static bool IsZeroLength(ReadOnlySpan<char> value) => TryReadLength(value, out var number, out _) && number.IsZero;

        private static bool IsLength(ReadOnlySpan<char> value, int expected, string unit)
        {
            if (!TryReadLength(value, out var number, out var actualUnit) || !actualUnit.SequenceEqual(unit))
                return false;

            var text = expected.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var position = 0;
            return SvgDecimal.TryRead(text, ref position, out var expectedNumber) && number == expectedNumber;
        }

        public static bool TryReadLength(ReadOnlySpan<char> value, out SvgDecimal number, out ReadOnlySpan<char> unit)
        {
            unit = default;
            var position = 0;
            if (!SvgDecimal.TryRead(value, ref position, out number))
                return false;

            unit = value[position..];
            if (unit is "%")
                return true;

            foreach (var c in unit)
            {
                if (!char.IsAsciiLetter(c))
                    return false;
            }

            return true;
        }

        /// <summary>Maps the elements of a document to the elements of its copy (the trees have the same shape).</summary>
        private static void MapElements(Node original, Node copy, Dictionary<Element, Element> map)
        {
            var stack = new Stack<(Node Original, Node Copy)>();
            stack.Push((original, copy));
            while (stack.Count > 0)
            {
                var (node, nodeCopy) = stack.Pop();
                if (node is Element element && nodeCopy is Element elementCopy)
                {
                    map[element] = elementCopy;
                }

                if (node is HtmlTemplateElement template && nodeCopy is HtmlTemplateElement templateCopy)
                {
                    stack.Push((template.Content, templateCopy.Content));
                }

                var child = node.FirstChild;
                var childCopy = nodeCopy.FirstChild;
                while (child is not null && childCopy is not null)
                {
                    stack.Push((child, childCopy));
                    child = child.NextSibling;
                    childCopy = childCopy.NextSibling;
                }
            }
        }
    }
}
