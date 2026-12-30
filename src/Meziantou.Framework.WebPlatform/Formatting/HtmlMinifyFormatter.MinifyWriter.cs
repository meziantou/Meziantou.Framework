using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html.Parsing;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Formatting;

public sealed partial class HtmlMinifyFormatter
{
    private sealed class MinifyWriter(HtmlMinifyFormatter formatter, TextWriter output) : HtmlMarkupWriter(output)
    {
        private readonly HtmlMinifyFormatter _formatter = formatter;

        /// <summary>The minified value of the text nodes whose value changes (an empty value removes the node).</summary>
        private readonly Dictionary<Text, string> _texts = new(ReferenceEqualityComparer.Instance);

        /// <summary>The minification of the SVG content, or null when it is written as is.</summary>
        private SvgMinifyFormatter.Minifier? _svg;

        /// <summary>Whether the last attribute written is an unquoted value that ends with a solidus.</summary>
        private bool _lastAttributeEndsWithSolidus;

        /// <summary>Whether the last attribute written is an unquoted value: a solidus that follows it is part of the value.</summary>
        private bool _lastAttributeIsUnquoted;

        /// <summary>Whether the last attribute written has no value: an equals sign that follows it starts its value.</summary>
        private bool _lastAttributeHasNoValue;

        /// <summary>For each element being written, from the root, the elements that can be left open at the end of its content.</summary>
        private readonly Stack<(OpenAtEnd OpenAtEnd, Element? ClosedElement)> _openAtEnd = new();

        /// <summary>The number of <c>template</c> elements being written.</summary>
        private int _templateDepth;

        /// <summary>
        /// The elements that can be left open at the end of the content being written: the next tag, or the end of the
        /// document, closes them as their end tag would.
        /// </summary>
        private OpenAtEnd _currentOpenAtEnd;

        /// <summary>
        /// The ancestor whose end tag closes the elements left open at the end of the content being written, or null when a start
        /// tag or the end of the document closes them. The end tag closes the last open element of its name: an element with the
        /// same name cannot be left open.
        /// </summary>
        private Element? _currentClosedElement;

        /// <summary>Whether the parser closes a paragraph before a table: it does not in the documents in quirks mode.</summary>
        private bool _tableClosesParagraph;

        /// <summary>
        /// The elements that the parser closes with one of their ancestors: when this ancestor is closed by its end tag, by the
        /// start tag that follows it, or by the end of the document.
        /// </summary>
        private enum OpenAtEnd
        {
            /// <summary>No element.</summary>
            None,

            /// <summary>
            /// The elements that are not special (https://html.spec.whatwg.org/multipage/parsing.html#special): an end tag
            /// without specific rules, and the end tag of a formatting element, close them, but are ignored (or move the
            /// nodes) in the special elements.
            /// </summary>
            NotSpecial,

            /// <summary>
            /// The elements that are not special, and the paragraphs: the start tags of <c>li</c>, <c>dd</c> and <c>dt</c> look
            /// for the element to close through them only.
            /// </summary>
            NotSpecialOrParagraph,

            /// <summary>All the elements whose end tag is optional.</summary>
            All,
        }

        public override void Write(Node node)
        {
            ArgumentNullException.ThrowIfNull(node);
            if (_formatter.CollapseWhitespace || _formatter.TrimTrailingWhitespaceInPreformattedText)
            {
                var document = node as Document ?? node.NodeDocument;
                new WhitespaceAnalyzer(_formatter, document, _texts).Analyze(node);
            }

            if (_formatter.SvgElementFormatter is { } svgFormatter && SvgMinifyFormatter.ContainsSvgElements(node))
            {
                _svg = new SvgMinifyFormatter.Minifier(svgFormatter, node, html: true, _formatter.RemoveComments,
                    svgFormatter.StyleElementFormatter ?? StyleElementFormatter, svgFormatter.StyleAttributeFormatter ?? StyleAttributeFormatter);
            }

            if (node is Document rootDocument)
            {
                // The mode of the document that is parsed depends on the document type that is written, not on the mode of the
                // document (e.g. a document created by a script without document type is in no-quirks mode)
                (_currentOpenAtEnd, _currentClosedElement) = (OpenAtEnd.All, null);
                _tableClosesParagraph = rootDocument.Doctype is { } doctype && !QuirksMode.IsQuirks(forceQuirks: false, doctype.Name, GetIdentifier(doctype.PublicId), GetIdentifier(doctype.SystemId));
            }
            else
            {
                // The content that follows the node is unknown
                (_currentOpenAtEnd, _currentClosedElement) = (OpenAtEnd.None, null);
                _tableClosesParagraph = node.NodeDocument.Mode != DocumentMode.Quirks;
            }

            base.Write(node);
        }

        protected override bool ShouldWrite(Node node) => !IsRemoved(node);

        protected override void WriteStartTag(Element element)
        {
            if (!CanOmitStartTag(element))
            {
                WriteStartTagCore(element);
                if (IsFollowedByIgnoredNewLine(element) && GetFirstChild(element) is Text text && GetText(text) is ['\n', ..])
                {
                    Output.Write('\n');
                }
            }

            if (!IsVoidElement(element))
            {
                var (openAtEnd, closedElement) = GetOpenAtEnd(element);
                _openAtEnd.Push((_currentOpenAtEnd, _currentClosedElement));
                (_currentOpenAtEnd, _currentClosedElement) = (openAtEnd, closedElement);
                if (element is HtmlTemplateElement)
                {
                    _templateDepth++;
                }
            }
        }

        private void WriteStartTagCore(Element element)
        {
            Output.Write('<');
            Output.Write(GetTagName(element));
            _lastAttributeEndsWithSolidus = false;
            _lastAttributeIsUnquoted = false;
            _lastAttributeHasNoValue = false;
            if (_svg is { } svg && element.IsSvgNamespace)
            {
                WriteSvgAttributes(element, svg);
            }
            else
            {
                WriteAttributes(element);
            }

            if (IsSelfClosing(element))
            {
                // The solidus that follows an unquoted value is part of the value
                if (_lastAttributeIsUnquoted)
                {
                    Output.Write(' ');
                }

                Output.Write("/>");
                return;
            }

            // Not needed by the HTML parser (the solidus is part of the value), but a few tools read "/>" as a self-closing tag
            if (_lastAttributeEndsWithSolidus)
            {
                Output.Write(' ');
            }

            Output.Write('>');
        }

        /// <summary>
        /// The identifiers of a document type are not written, as they only matter to select the mode of the document: they
        /// are written when the parser would select another mode without them.
        /// </summary>
        protected override void WriteDocumentType(DocumentType documentType)
        {
            ArgumentNullException.ThrowIfNull(documentType);
            var publicId = GetIdentifier(documentType.PublicId);
            var systemId = GetIdentifier(documentType.SystemId);
            if (documentType.Name != "html" ||
                (!QuirksMode.IsQuirks(forceQuirks: false, documentType.Name, publicId, systemId) && !QuirksMode.IsLimitedQuirks(publicId, systemId)) ||
                !TryGetQuote(publicId, out var publicIdQuote) || !TryGetQuote(systemId, out var systemIdQuote))
            {
                base.WriteDocumentType(documentType);
                return;
            }

            Output.Write("<!DOCTYPE html ");
            if (publicId is not null)
            {
                Output.Write("PUBLIC ");
                WriteIdentifier(publicId, publicIdQuote);
                if (systemId is not null)
                {
                    Output.Write(' ');
                }
            }
            else
            {
                Output.Write("SYSTEM ");
            }

            if (systemId is not null)
            {
                WriteIdentifier(systemId, systemIdQuote);
            }

            Output.Write('>');

            void WriteIdentifier(string identifier, char quote)
            {
                Output.Write(quote);
                Output.Write(identifier);
                Output.Write(quote);
            }

            static bool TryGetQuote(string? identifier, out char quote)
            {
                quote = identifier is not null && identifier.Contains('"', StringComparison.Ordinal) ? '\'' : '"';
                return identifier is null || !(identifier.Contains(quote, StringComparison.Ordinal) || identifier.Contains('>', StringComparison.Ordinal));
            }
        }

        /// <summary>Returns the identifier of a document type, null when it has none.</summary>
        private static string? GetIdentifier(string identifier) => identifier.Length == 0 ? null : identifier;

        protected override void WriteEndTag(Element element)
        {
            (_currentOpenAtEnd, _currentClosedElement) = _openAtEnd.Pop();
            if (element is HtmlTemplateElement)
            {
                _templateDepth--;
            }

            if (CanOmitEndTag(element) || IsSelfClosing(element))
                return;

            Output.Write("</");
            Output.Write(GetTagName(element));
            Output.Write('>');
        }

        /// <summary>Returns the name of the tags of an element: the minified SVG content can have other elements than the document.</summary>
        private string GetTagName(Element element) => _svg is { } svg && element.IsSvgNamespace ? svg.GetElementLocalName(element) : GetSerializedTagName(element);

        /// <summary>
        /// Writes the attributes of an SVG element that are written, with their minified value. The <c>is</c> and
        /// <c>customelementregistry</c> attributes that <see cref="HtmlMarkupWriter.WriteAttributes"/> adds are only written
        /// for the HTML elements.
        /// </summary>
        private void WriteSvgAttributes(Element element, SvgMinifyFormatter.Minifier svg)
        {
            for (var i = 0; i < element.AttributeCount; i++)
            {
                if (svg.GetAttributeValue(element, i) is { } value)
                {
                    WriteAttribute(element, element.GetAttributeNamespace(i) is null ? svg.GetAttributeLocalName(element, i) : GetSerializedAttributeName(element, i), value);
                }
            }
        }

        /// <summary>
        /// Whether an SVG element of the minified SVG content is written as a self-closing tag: it has no content, and the HTML
        /// parser reads the self-closing flag of its start tag. The parser reads it in the SVG content, except in the children
        /// of the HTML integration points (<c>foreignObject</c>, <c>desc</c> and <c>title</c>): their start tags are read as
        /// HTML, where only the <c>svg</c> and <c>math</c> elements can be self-closing.
        /// </summary>
        private bool IsSelfClosing(Element element)
        {
            if (_svg is null || !element.IsSvgNamespace)
                return false;

            if (element.LocalName != "svg" && !(element.ParentNode is Element { IsSvgNamespace: true } parent && parent.LocalName is not ("foreignObject" or "desc" or "title")))
                return false;

            return GetFirstChild(element) is null;
        }

        protected override void WriteAttribute(Element element, string serializedName, string value)
        {
            _lastAttributeEndsWithSolidus = false;
            _lastAttributeIsUnquoted = false;
            if (_formatter.RemoveScriptTypeAttribute && serializedName == "type" && element.IsHtml(TagId.Script) && IsClassicScriptType(element, value))
                return;

            var lastAttributeHasNoValue = _lastAttributeHasNoValue;
            _lastAttributeHasNoValue = false;

            if (_formatter.CollapseWhitespace && serializedName == "class")
            {
                value = InfraString.StripAndCollapseAsciiWhitespace(value);
            }

            if (!_formatter.RemoveAttributeQuotes)
            {
                base.WriteAttribute(element, serializedName, value);
                return;
            }

            // The name of an attribute can start with an equals sign: after an attribute without value, it would start its value
            if (lastAttributeHasNoValue && serializedName is ['=', ..])
            {
                Output.Write("=\"\"");
            }

            Output.Write(' ');
            Output.Write(serializedName);
            if (value.Length == 0)
            {
                _lastAttributeHasNoValue = true;
                return;
            }

            Output.Write('=');
            if (CanBeUnquoted(value))
            {
                WriteMinimallyEscaped(value, quote: null, isText: false);
                _lastAttributeEndsWithSolidus = value[^1] == '/';
                _lastAttributeIsUnquoted = true;
                return;
            }

            // Prefer the quote that does not need to be escaped
            var quote = value.Contains('"', StringComparison.Ordinal) && !value.Contains('\'', StringComparison.Ordinal) ? '\'' : '"';
            Output.Write(quote);
            WriteMinimallyEscaped(value, quote, isText: false);
            Output.Write(quote);
        }

        protected override void WriteText(Text text)
        {
            if (text.ParentNode is Element parent && HasRawTextContent(parent))
            {
                WriteRawText(text);
                return;
            }

            WriteMinimallyEscaped(GetText(text), quote: null, isText: true);
        }

        /// <summary>
        /// Whether removing the type attribute keeps the script a classic script
        /// (https://html.spec.whatwg.org/multipage/scripting.html#prepare-the-script-element): the type is empty or a
        /// JavaScript MIME type, and there is no language attribute that would be used instead.
        /// </summary>
        private static bool IsClassicScriptType(Element element, string type)
        {
            if (element.GetAttribute("language") is { Length: > 0 })
                return false;

            return type.Length == 0 || HtmlScriptElement.IsJavaScriptMimeTypeEssenceMatch(InfraAscii.StripLeadingAndTrailingAsciiWhitespace(type).ToString());
        }

        /// <summary>https://html.spec.whatwg.org/multipage/syntax.html#unquoted</summary>
        private static bool CanBeUnquoted(string value)
        {
            foreach (var c in value)
            {
                if (InfraAscii.IsAsciiWhitespace(c) || c is '"' or '\'' or '=' or '<' or '>' or '`')
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Writes the value with only the escaping needed to parse it back: <c>&lt;</c> in text, the quote of an attribute
        /// value, and <c>&amp;</c> when it could start a character reference (followed by an alphanumeric or a number sign,
        /// or at the end of a text, which may be followed by another text node). Like the HTML serialization algorithm
        /// (https://html.spec.whatwg.org/multipage/parsing.html#escapingString), an attribute value also has its
        /// <c>&lt;</c> and <c>&gt;</c> escaped.
        /// </summary>
        private void WriteMinimallyEscaped(string value, char? quote, bool isText)
        {
            var span = value.AsSpan();
            var start = 0;
            for (var i = 0; i < span.Length; i++)
            {
                var c = span[i];
                string? replacement;
                if (c == '&')
                {
                    var mustEscape = i + 1 < span.Length ? char.IsAsciiLetterOrDigit(span[i + 1]) || span[i + 1] == '#' : isText;
                    replacement = mustEscape ? "&amp;" : null;
                }
                else if (c == '<')
                {
                    replacement = "&lt;";
                }
                else if (c == '>' && !isText)
                {
                    replacement = "&gt;";
                }
                else if (c == '"' && quote == '"')
                {
                    replacement = "&quot;";
                }
                else if (c == '\r')
                {
                    // The parser normalizes the newlines of the markup
                    replacement = "&#13;";
                }
                else
                {
                    replacement = null;
                }

                if (replacement is not null)
                {
                    Output.Write(span[start..i]);
                    Output.Write(replacement);
                    start = i + 1;
                }
            }

            Output.Write(span[start..]);
        }

        private string GetText(Text text)
        {
            if (_texts.TryGetValue(text, out var value))
                return value;

            // The formatted style sheet of an SVG style element is written in place of its first text node
            if (_svg is { } svg && text.ParentNode is Element { IsSvgNamespace: true } parent && svg.GetFormattedStyleSheet(parent) is { } css)
                return css;

            return text.Data;
        }

        private bool IsRemoved(Node node) => node switch
        {
            Comment comment => _formatter.RemoveComments && !(ContainsNoScriptEndTag(comment.Data) && IsInNoScript(comment)),
            Text text => _svg is { } svg && text.ParentNode is Element { IsSvgNamespace: true } ? !svg.ShouldWriteText(text) : GetText(text).Length == 0,
            Element element => _svg is { } svg && svg.IsElementRemoved(element),
            _ => false,
        };

        /// <summary>
        /// Whether the node is in a <c>noscript</c> element. With scripting, a comment of this element that contains its end tag
        /// ends it: without the comment, the element would end at another place, and the text that follows would be read as markup.
        /// </summary>
        private static bool IsInNoScript(Node node)
        {
            for (var ancestor = node.ParentNode; ancestor is not null; ancestor = ancestor is DocumentFragment { Host: { } host } ? host : ancestor.ParentNode)
            {
                if (IsHtmlElement(ancestor, TagId.Noscript))
                    return true;
            }

            return false;
        }

        private Node? GetFirstChild(Node node)
        {
            for (var child = node.FirstChild; child is not null; child = child.NextSibling)
            {
                if (!IsRemoved(child))
                    return child;
            }

            return null;
        }

        private Node? GetNextSibling(Node node)
        {
            for (var sibling = node.NextSibling; sibling is not null; sibling = sibling.NextSibling)
            {
                if (!IsRemoved(sibling))
                    return sibling;
            }

            return null;
        }

        private Node? GetPreviousSibling(Node node)
        {
            for (var sibling = node.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
            {
                if (!IsRemoved(sibling))
                    return sibling;
            }

            return null;
        }

        private bool StartsWithAsciiWhitespace(Node? node) => node is Text text && GetText(text) is { Length: > 0 } value && InfraAscii.IsAsciiWhitespace(value[0]);

        /// <summary>
        /// Whether the parser inserts the node in the current element, whatever it is: a comment (or a processing instruction)
        /// closes no element.
        /// </summary>
        private static bool IsComment(Node? node) => node is Comment or ProcessingInstruction;

        private static bool IsHtmlElement(Node? node, TagId tagId) => node is Element element && element.IsHtml(tagId);

        private static bool IsHtmlElement(Node? node, TagId tagId1, TagId tagId2) => node is Element { IsHtmlNamespace: true } element && (element.TagId == tagId1 || element.TagId == tagId2);

        private static bool IsHtmlElement(Node? node, TagId tagId1, TagId tagId2, TagId tagId3) => node is Element { IsHtmlNamespace: true } element && (element.TagId == tagId1 || element.TagId == tagId2 || element.TagId == tagId3);

        /// <summary>https://html.spec.whatwg.org/multipage/syntax.html#optional-tags</summary>
        private bool CanOmitStartTag(Element element)
        {
            // A start tag must never be omitted if it has any attributes. The root is written as is: the content around it
            // is not written.
            if (!_formatter.OmitOptionalTags || ReferenceEquals(element, Root) || !element.IsHtmlNamespace || element.AttributeCount > 0 || element.IsValue is not null)
                return false;

            if (element.TagId is not (TagId.Html or TagId.Head or TagId.Body or TagId.Colgroup or TagId.Tbody) || _formatter.IsPreservedStartTag(element.LocalName))
                return false;

            var first = GetFirstChild(element);
            switch (element.TagId)
            {
                case TagId.Html:
                    // An html element's start tag may be omitted if the first thing inside the html element is not a comment.
                    return !IsComment(first);

                case TagId.Head:
                    // A head element's start tag may be omitted if the element is empty, or if the first thing inside the
                    // head element is an element.
                    return first is null or Element;

                case TagId.Body:
                    // A body element's start tag may be omitted if the element is empty, or if the first thing inside the
                    // body element is not ASCII whitespace or a comment, except if the first thing inside the body element
                    // is a meta, noscript, link, script, style, or template element. The parser inserts the other metadata
                    // elements in the head too.
                    if (first is null)
                        return true;

                    if (IsComment(first) || StartsWithAsciiWhitespace(first))
                        return false;

                    return first is not Element
                    {
                        IsHtmlNamespace: true,
                        TagId: TagId.Meta or TagId.Noscript or TagId.Link or TagId.Script or TagId.Style or TagId.Template or
                            TagId.Base or TagId.Basefont or TagId.Bgsound or TagId.Noframes or TagId.Title,
                    };

                case TagId.Colgroup:
                    // A colgroup element's start tag may be omitted if the first thing inside the colgroup element is a col
                    // element, and if the element is not immediately preceded by another colgroup element whose end tag has
                    // been omitted. (It can't be omitted if the element is empty.) The parser only creates it in a table.
                    return IsHtmlElement(element.ParentNode, TagId.Table) && IsHtmlElement(first, TagId.Col) &&
                        !(GetPreviousSibling(element) is Element previousColgroup && previousColgroup.IsHtml(TagId.Colgroup) && CanOmitEndTag(previousColgroup));

                case TagId.Tbody:
                    // A tbody element's start tag may be omitted if the first thing inside the tbody element is a tr element,
                    // and if the element is not immediately preceded by a tbody, thead, or tfoot element whose end tag has
                    // been omitted. (It can't be omitted if the element is empty.) The parser only creates it in a table.
                    return IsHtmlElement(element.ParentNode, TagId.Table) && IsHtmlElement(first, TagId.Tr) &&
                        !(GetPreviousSibling(element) is Element previous && IsHtmlElement(previous, TagId.Tbody, TagId.Thead, TagId.Tfoot) && CanOmitEndTag(previous));

                default:
                    return false;
            }
        }

        /// <summary>
        /// Whether the end tag of the element can be omitted
        /// (https://html.spec.whatwg.org/multipage/syntax.html#optional-tags). The rules of the specification are written for
        /// the valid documents: the parser must also close the element where its end tag would, whatever its parent is.
        /// </summary>
        private bool CanOmitEndTag(Element element)
        {
            if (!_formatter.OmitOptionalTags || ReferenceEquals(element, Root) || !element.IsHtmlNamespace)
                return false;

            // The usual elements: their siblings are not searched
            if (element.TagId is not (TagId.Html or TagId.Head or TagId.Body or TagId.Li or TagId.Dt or TagId.Dd or TagId.P or TagId.Rt or TagId.Rp or
                TagId.Optgroup or TagId.Option or TagId.Colgroup or TagId.Caption or TagId.Thead or TagId.Tbody or TagId.Tfoot or TagId.Tr or TagId.Td or TagId.Th))
                return false;

            var next = GetNextSibling(element);
            if (next is null)
                return CanBeOpenAtEndOfParent(element);

            return element.TagId switch
            {
                // An html element's end tag may be omitted if the html element is not immediately followed by a comment.
                // A body element's end tag may be omitted if the body element is not immediately followed by a comment.
                TagId.Html or TagId.Body => !IsComment(next),

                // A head element's end tag may be omitted if the head element is not immediately followed by ASCII whitespace or a comment.
                TagId.Head => !IsComment(next) && !StartsWithAsciiWhitespace(next),

                // An li element's end tag may be omitted if the li element is immediately followed by another li element or
                // if there is no more content in the parent element.
                TagId.Li => IsHtmlElement(next, TagId.Li),

                // A dt element's end tag may be omitted if the dt element is immediately followed by another dt element or a dd element.
                // A dd element's end tag may be omitted if the dd element is immediately followed by another dd element or
                // a dt element, or if there is no more content in the parent element.
                TagId.Dt or TagId.Dd => IsHtmlElement(next, TagId.Dt, TagId.Dd),

                // A p element's end tag may be omitted if the p element is immediately followed by an address, article, aside,
                // blockquote, details, dialog, div, dl, fieldset, figcaption, figure, footer, form, h1, h2, h3, h4, h5, h6, header,
                // hgroup, hr, main, menu, nav, ol, p, pre, search, section, table, or ul element, or if there is no more content in
                // the parent element and the parent element is an HTML element that is not an a, audio, del, ins, map, noscript, or
                // video element, or an autonomous custom element.
                TagId.P => next is Element { IsHtmlNamespace: true } nextElement && (nextElement.TagId is
                    TagId.Address or TagId.Article or TagId.Aside or TagId.Blockquote or TagId.Details or TagId.Dialog or TagId.Div or
                    TagId.Dl or TagId.Fieldset or TagId.Figcaption or TagId.Figure or TagId.Footer or TagId.H1 or TagId.H2 or
                    TagId.H3 or TagId.H4 or TagId.H5 or TagId.H6 or TagId.Header or TagId.Hgroup or TagId.Hr or TagId.Main or TagId.Menu or
                    TagId.Nav or TagId.Ol or TagId.P or TagId.Pre or TagId.Search or TagId.Section or TagId.Ul ||
                    // After a row of a template, the parser inserts a form as in a table, which does not close the paragraph
                    (nextElement.TagId is TagId.Form && _templateDepth == 0) ||
                    (nextElement.TagId is TagId.Table && _tableClosesParagraph)),

                // An rt/rp element's end tag may be omitted if the element is immediately followed by an rt or rp element,
                // or if there is no more content in the parent element. The parser only closes them in a ruby element.
                TagId.Rt or TagId.Rp => IsHtmlElement(next, TagId.Rt, TagId.Rp) && IsInRuby(element),

                // An optgroup element's end tag may be omitted if the optgroup element is immediately followed by another
                // optgroup element, if it is immediately followed by an hr element, or if there is no more content in the
                // parent element. The parser only closes it in a select element.
                TagId.Optgroup => IsHtmlElement(next, TagId.Optgroup, TagId.Hr) && IsInSelect(element),

                // An option element's end tag may be omitted if the option element is immediately followed by another option
                // element, if it is immediately followed by an optgroup element, if it is immediately followed by an hr
                // element, or if there is no more content in the parent element. Out of a select element (e.g. in a datalist
                // element), the parser does not close it before an hr element.
                TagId.Option => IsHtmlElement(next, TagId.Option, TagId.Optgroup) || (IsHtmlElement(next, TagId.Hr) && IsInSelect(element)),

                // A caption element's end tag may be omitted if the element is not immediately followed by ASCII whitespace or
                // a comment. The parser inserts the script-supporting elements in the caption.
                TagId.Caption => next is Element { IsHtmlNamespace: true, TagId: TagId.Colgroup or TagId.Thead or TagId.Tbody or TagId.Tfoot },

                // A colgroup element's end tag may be omitted if the element is not immediately followed by ASCII whitespace or
                // a comment. The parser inserts the template elements in the colgroup.
                TagId.Colgroup => next is Element { IsHtmlNamespace: true, TagId: not (TagId.Template or TagId.Col) },

                // A thead element's end tag may be omitted if the thead element is immediately followed by a tbody or tfoot element.
                // A tbody element's end tag may be omitted if the tbody element is immediately followed by a tbody or tfoot
                // element, or if there is no more content in the parent element.
                TagId.Thead or TagId.Tbody => IsHtmlElement(next, TagId.Tbody, TagId.Tfoot),

                // A tr element's end tag may be omitted if the tr element is immediately followed by another tr element, or
                // if there is no more content in the parent element.
                TagId.Tr => IsHtmlElement(next, TagId.Tr),

                // A td/th element's end tag may be omitted if the element is immediately followed by a td or th element, or
                // if there is no more content in the parent element.
                TagId.Td or TagId.Th => IsHtmlElement(next, TagId.Td, TagId.Th),

                // A tfoot element's end tag may be omitted if there is no more content in the parent element.
                _ => false,
            };
        }

        /// <summary>Whether what follows the content of the parent closes the last child of the parent as its end tag would.</summary>
        private bool CanBeOpenAtEndOfParent(Element element) => _currentClosedElement?.TagId != element.TagId && element.TagId switch
        {
            TagId.Rt or TagId.Rp or TagId.Optgroup or TagId.Option => _currentOpenAtEnd >= OpenAtEnd.NotSpecial,
            TagId.P => _currentOpenAtEnd >= OpenAtEnd.NotSpecialOrParagraph,

            // The end tag of these elements can only be omitted when another element follows them
            TagId.Dt or TagId.Thead => false,

            // Their end tags also clear the list of active formatting elements up to the marker of their start tag. The end tag of
            // a template clears it up to one marker: the formatting elements before the cell would be reconstructed after the template
            TagId.Td or TagId.Th or TagId.Caption when _currentClosedElement?.TagId is TagId.Template => false,
            _ => _currentOpenAtEnd == OpenAtEnd.All,
        };

        /// <summary>
        /// Returns the elements that can be left open at the end of the content of an element whose parent is being written, and
        /// the element whose end tag closes them.
        /// </summary>
        private (OpenAtEnd OpenAtEnd, Element? ClosedElement) GetOpenAtEnd(Element element)
        {
            if (!element.IsHtmlNamespace)
                return (OpenAtEnd.None, element);

            if (!CanOmitEndTag(element))
            {
                // https://html.spec.whatwg.org/multipage/parsing.html#parsing-main-inbody: the end tags of these elements close
                // all the elements they contain
                var openAtEnd = element.TagId is TagId.Html or TagId.Head or TagId.Body or
                    TagId.Address or TagId.Article or TagId.Aside or TagId.Blockquote or TagId.Button or TagId.Center or TagId.Details or TagId.Dialog or
                    TagId.Dir or TagId.Div or TagId.Dl or TagId.Fieldset or TagId.Figcaption or TagId.Figure or TagId.Footer or TagId.Header or TagId.Hgroup or
                    TagId.Listing or TagId.Main or TagId.Menu or TagId.Nav or TagId.Ol or TagId.Pre or TagId.Search or TagId.Section or TagId.Select or
                    TagId.Summary or TagId.Ul or TagId.Form or TagId.P or TagId.Li or TagId.Dd or TagId.Dt or
                    TagId.H1 or TagId.H2 or TagId.H3 or TagId.H4 or TagId.H5 or TagId.H6 or TagId.Applet or TagId.Marquee or TagId.Object or TagId.Template or
                    TagId.Table or TagId.Caption or TagId.Colgroup or TagId.Thead or TagId.Tbody or TagId.Tfoot or TagId.Tr or TagId.Td or TagId.Th
                    ? OpenAtEnd.All : OpenAtEnd.NotSpecial;
                return (openAtEnd, element);
            }

            // The element is closed with its parent
            if (GetNextSibling(element) is null)
                return (_currentOpenAtEnd, _currentClosedElement);

            // The element is closed by the start tag of the next element
            return element.TagId switch
            {
                TagId.Li or TagId.Dd or TagId.Dt => (OpenAtEnd.NotSpecialOrParagraph, null),

                // Out of a select element, the start tag only closes the option when it is the current node
                TagId.Option when !IsInSelect(element) => (OpenAtEnd.None, null),
                _ => (OpenAtEnd.All, null),
            };
        }

        /// <summary>Whether an <c>rt</c> or <c>rp</c> element is in a <c>ruby</c> element, as a valid one.</summary>
        private static bool IsInRuby(Element element)
        {
            var parent = element.ParentNode;
            return IsHtmlElement(IsHtmlElement(parent, TagId.Rtc) ? parent!.ParentNode : parent, TagId.Ruby);
        }

        /// <summary>Whether an <c>option</c> or <c>optgroup</c> element is in a <c>select</c> element, as a valid one without other elements between them.</summary>
        private static bool IsInSelect(Element element)
        {
            var parent = element.ParentNode;
            return IsHtmlElement(IsHtmlElement(parent, TagId.Optgroup) ? parent!.ParentNode : parent, TagId.Select);
        }
    }
}
