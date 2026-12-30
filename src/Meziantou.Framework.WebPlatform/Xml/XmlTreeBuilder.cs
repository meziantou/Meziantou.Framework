using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Xml;

/// <summary>
/// Builds a DOM tree from an XML document (https://html.spec.whatwg.org/multipage/xhtml.html#parsing-xhtml-documents),
/// using <see cref="XmlReader"/> for the XML 1.0 and Namespaces in XML well-formedness rules.
/// </summary>
internal sealed partial class XmlTreeBuilder
{
    // The number of nodes and attributes created between two checks of the limits of the running script
    private const int InterruptInterval = 256;

    // The name that hides the xml:space attributes from the reader (see HideSpaceAttributes). It has the same length, for the positions of the errors
    private const string HiddenSpaceAttribute = "xml:spac\u01BF";

    private readonly Document _document;
    private readonly StringBuilder _text = new();
    private readonly Stack<Node> _openNodes = new();
    private readonly bool _fragment;
    private Node _current;

    // The nodes copied in the selectedcontent elements, created with the first select element
    private SelectedContentCopyBudget? _selectedContentCopyBudget;

    private int _defaultAttributeCount;
    private bool _hasHiddenSpaceAttributes;
    private int _workBeforeInterruptCheck = InterruptInterval;

    private XmlTreeBuilder(Document document, Node root, bool fragment)
    {
        _document = document;
        _current = root;
        _fragment = fragment;
    }

    private static XmlReaderSettings CreateSettings(string input) => new()
    {
        DtdProcessing = DtdProcessing.Parse,
        XmlResolver = new XhtmlEntityResolver(input),

        // Protection against entity expansion attacks ("billion laughs")
        MaxCharactersFromEntities = 10_000_000,
        IgnoreComments = false,
        IgnoreProcessingInstructions = false,
        IgnoreWhitespace = false,
        CheckCharacters = true,
        ValidationType = ValidationType.None,
        ConformanceLevel = ConformanceLevel.Document,
    };

    /// <summary>Parses <paramref name="input"/> into <paramref name="root"/>. Returns the well-formedness error, if any.</summary>
    /// <param name="fragment">Whether the parser is created by the XML fragment parsing algorithm: the scripts never run.</param>
    public static XmlException? Parse(Document document, Node root, string input, bool fragment = false)
    {
        var builder = new XmlTreeBuilder(document, root, fragment);
        try
        {
            using var reader = CreateReader(input, out builder._hasHiddenSpaceAttributes, fragment);
            builder.Run(reader);
            return null;
        }
        catch (XmlException ex)
        {
            return ex;
        }
    }

    /// <summary>
    /// Creates the reader of an XML document. Lone surrogates cannot be encoded: they are replaced with U+FFFD, as when the
    /// string is converted to bytes. A byte order mark at the start of the text is ignored, and the XML declaration accepts
    /// the versions 1.x (https://www.w3.org/TR/xml/#sec-prolog-dtd: an XML 1.0 processor processes them as XML 1.0
    /// documents), as in the browsers. A fragment (the markup of <c>innerHTML</c>) is not converted: a lone surrogate is a
    /// character that XML does not allow (https://www.w3.org/TR/xml/#NT-Char), so the markup is not well-formed.
    /// </summary>
    private static XmlReader CreateReader(string input, out bool hasHiddenSpaceAttributes, bool fragment = false)
    {
        if (!fragment)
        {
            input = Infra.InfraString.ToScalarValueString(input);
            if (input.Length > 0 && input[0] == '\uFEFF')
            {
                input = input[1..];
            }

            input = NormalizeXmlDeclarationVersion(input);
        }

        hasHiddenSpaceAttributes = InvalidSpaceAttributeRegex.IsMatch(input) && !input.Contains(HiddenSpaceAttribute, StringComparison.Ordinal);
        if (hasHiddenSpaceAttributes)
        {
            input = HideSpaceAttributes(input);
        }

        return XmlReader.Create(new StringReader(input), CreateSettings(input));
    }

    /// <summary>
    /// Renames the <c>xml:space</c> attributes of a document in which one of them has another value than <c>default</c> and
    /// <c>preserve</c>: it is an error, but not a fatal one (https://www.w3.org/TR/xml/#sec-white-space), and the browsers ignore it,
    /// whereas <see cref="XmlReader"/> rejects the document. <see cref="GetValue"/> and <see cref="OnElement"/> restore the names,
    /// also in the text that looks like such an attribute (the names of the elements and the longer names are kept).
    /// </summary>
    private static string HideSpaceAttributes(string input) => SpaceAttributeRegex.Replace(input, HiddenSpaceAttribute);

    [SuppressMessage("Security", "MA0009:Regular expressions should not be vulnerable to Denial of Service attacks", Justification = "The regex matches in linear time")]
    [GeneratedRegex("(?<![\\w.:-]|</?)xml:space(?=[ \\t\\r\\n=])", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceAttributeRegex { get; }

    [SuppressMessage("Security", "MA0009:Regular expressions should not be vulnerable to Denial of Service attacks", Justification = "The regex matches in linear time")]
    [GeneratedRegex("""xml:space[ \t\r\n]*=[ \t\r\n]*(?:"(?![ \t\r\n]*(?:default|preserve)[ \t\r\n]*")|'(?![ \t\r\n]*(?:default|preserve)[ \t\r\n]*'))""", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidSpaceAttributeRegex { get; }

    private string GetValue(XmlReader reader) => _hasHiddenSpaceAttributes ? reader.Value.Replace(HiddenSpaceAttribute, "xml:space", StringComparison.Ordinal) : reader.Value;

    /// <summary>Replaces the version 1.x of the XML declaration at the start of a document with 1.0, the version <see cref="XmlReader"/> accepts.</summary>
    private static string NormalizeXmlDeclarationVersion(string input)
    {
        if (!input.StartsWith("<?xml", StringComparison.Ordinal) || input.Length < 6 || !IsXmlWhitespace(input[5]))
            return input;

        var index = 5;
        while (index < input.Length && IsXmlWhitespace(input[index]))
        {
            index++;
        }

        if (!input.AsSpan(index).StartsWith("version", StringComparison.Ordinal))
            return input;

        index += "version".Length;
        while (index < input.Length && IsXmlWhitespace(input[index]))
        {
            index++;
        }

        if (index >= input.Length || input[index] != '=')
            return input;

        index++;
        while (index < input.Length && IsXmlWhitespace(input[index]))
        {
            index++;
        }

        if (index >= input.Length || input[index] is not ('"' or '\''))
            return input;

        var quote = input[index];
        var start = index + 1;
        var end = input.AsSpan(start).IndexOf(quote);
        if (end < 0)
            return input;

        end += start;

        // VersionNum ::= '1.' [0-9]+
        var version = input.AsSpan(start, end - start);
        if (version.Length < 3 || !version.StartsWith("1.", StringComparison.Ordinal) || version is "1.0" || !IsAsciiDigits(version[2..]))
            return input;

        return string.Concat(input.AsSpan(0, start), "1.0", input.AsSpan(end));

        static bool IsXmlWhitespace(char c) => c is ' ' or '\t' or '\n' or '\r';

        static bool IsAsciiDigits(ReadOnlySpan<char> value)
        {
            foreach (var c in value)
            {
                if (!char.IsAsciiDigit(c))
                    return false;
            }

            return true;
        }
    }

    /// <summary>Creates a tree builder whose parsing can pause at a parser-blocking script (see <see cref="Html.Parsing.XmlScriptingParser"/>).</summary>
    /// <param name="document">The document.</param>
    /// <param name="input">The markup.</param>
    /// <param name="cancellationToken">The token that stops the tree construction: <see cref="RunUntilPause"/> throws an <see cref="OperationCanceledException"/>, and the builder cannot be used anymore.</param>
    public static XmlTreeBuilder CreateResumable(Document document, string input, CancellationToken cancellationToken)
    {
        var builder = new XmlTreeBuilder(document, document, fragment: false) { _cancellationToken = cancellationToken };
        builder._reader = CreateReader(input, out builder._hasHiddenSpaceAttributes);
        return builder;
    }

    private XmlReader? _reader;
    private CancellationToken _cancellationToken;
    private bool _pausedForScript;

    // The script element whose end tag was read, and that is not prepared yet (see IsInterrupted)
    private Element? _interruptedScript;

    // Whether the last run stopped before it read the next node (see IsInterrupted)
    private bool _isInterruptedBetweenNodes;

    /// <summary>
    /// Gets whether the last run stopped, at the end tag of a script or between two nodes, as the host canceled the call that
    /// runs the parser (see <see cref="DomEventLoop.IsRunCanceled"/>): the next run prepares the script, if any, and continues.
    /// </summary>
    public bool IsInterrupted => _interruptedScript is not null || _isInterruptedBetweenNodes;

    /// <summary>
    /// Runs the tree construction of a builder created by <see cref="CreateResumable"/> until the end of the input, or until a
    /// parser-blocking script is pending, or until it is interrupted (see <see cref="IsInterrupted"/>). Returns true when the
    /// input is consumed.
    /// </summary>
    /// <exception cref="XmlException">The document is not well-formed.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public bool RunUntilPause()
    {
        _isInterruptedBetweenNodes = false;
        var reader = _reader!;
        try
        {
            if (Run(reader))
            {
                reader.Dispose();
                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is XmlException || _cancellationToken.IsCancellationRequested)
        {
            reader.Dispose();
            throw;
        }
    }

    /// <summary>Returns true when the input is consumed, false when the parser pauses for a parser-blocking script or is interrupted.</summary>
    private bool Run(XmlReader reader)
    {
        if (_interruptedScript is { } interruptedScript)
        {
            _interruptedScript = null;
            ProcessScriptEndTag(interruptedScript);
            if (IsPaused())
                return false;
        }

        var checkInterrupt = RunningScript.InterruptCheck;
        var interruptingEventLoop = !_fragment && _document.BrowsingContext?.EventLoop is { IsScriptRunning: false } eventLoop ? eventLoop : null;
        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (interruptingEventLoop is { IsRunCanceled: true })
            {
                _isInterruptedBetweenNodes = true;
                return false;
            }

            if (!reader.Read())
                break;

            if (--_workBeforeInterruptCheck <= 0)
            {
                _workBeforeInterruptCheck = InterruptInterval;
                checkInterrupt?.Invoke();
            }

            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    FlushText();
                    OnElement(reader);
                    break;

                case XmlNodeType.EndElement:
                    FlushText();
                    OnEndElement();
                    break;

                case XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    // Text outside of the document element (only whitespace is allowed there) is not represented
                    if (_current is not Document)
                    {
                        _text.Append(GetValue(reader));
                    }

                    break;

                case XmlNodeType.CDATA:
                    FlushText();
                    Append(new CDataSection(_document, GetValue(reader)));
                    break;

                case XmlNodeType.Comment:
                    FlushText();
                    Append(new Comment(_document, GetValue(reader)));
                    break;

                case XmlNodeType.ProcessingInstruction:
                    FlushText();
                    Append(new ProcessingInstruction(_document, reader.Name, GetValue(reader), validate: false) { CreatedByParser = !_fragment });
                    break;

                case XmlNodeType.DocumentType:
                    FlushText();
                    XmlDefaultAttributes.CheckInternalSubset(reader);
                    Append(new DocumentType(_document, reader.Name, reader.GetAttribute("PUBLIC") ?? "", reader.GetAttribute("SYSTEM") ?? ""));
                    break;
            }

            if (IsPaused())
                return false;
        }

        FlushText();
        return true;

        bool IsPaused()
        {
            var isPaused = _pausedForScript || IsInterrupted;
            _pausedForScript = false;
            return isPaused;
        }
    }

    private void OnElement(XmlReader reader)
    {
        var ns = Namespaces.Intern(reader.NamespaceURI.Length == 0 ? null : reader.NamespaceURI);
        var prefix = reader.Prefix.Length == 0 ? null : reader.Prefix;
        var localName = reader.LocalName;
        var isEmpty = reader.IsEmptyElement;

        // https://html.spec.whatwg.org/multipage/parsing.html#create-an-element-for-the-token
        string? isValue = null;
        var nullRegistry = false;
        var attributes = new List<(string LocalName, string? Namespace, string? Prefix, string Value)>();
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (reader.IsDefault && ++_defaultAttributeCount > XmlDefaultAttributes.MaxCountPerDocument)
                    throw XmlDefaultAttributes.CreateException(reader);

                var attributeNamespace = Namespaces.Intern(reader.NamespaceURI.Length == 0 ? null : reader.NamespaceURI);
                var attributePrefix = reader.Prefix.Length == 0 ? null : reader.Prefix;
                var attributeName = _hasHiddenSpaceAttributes && attributePrefix == "xml" && reader.LocalName == HiddenSpaceAttribute["xml:".Length..] ? "space" : reader.LocalName;
                attributes.Add((attributeName, attributeNamespace, attributePrefix, GetValue(reader)));
                if (attributeNamespace is null && reader.LocalName == "is")
                {
                    isValue = GetValue(reader);
                }
                else if (attributeNamespace is null && reader.LocalName == "customelementregistry" && ReferenceEquals(ns, Namespaces.Html))
                {
                    nullRegistry = true;
                }
            }
            while (reader.MoveToNextAttribute());

            reader.MoveToElement();
            _workBeforeInterruptCheck -= attributes.Count;
        }

        // Custom element constructors run synchronously, except for fragments
        // An element with the customelementregistry attribute has the null registry, and so have its descendants (see HtmlTreeBuilder.CreateElementForToken)
        var registry = nullRegistry ? null : CustomElementRegistry.LookUp(_current);
        var willExecuteScript = !_fragment && CustomElementRegistry.LookUpDefinition(registry, ns, localName, isValue) is not null;
        var scope = default(Html.CEReactionsScope);
        if (willExecuteScript)
        {
            _current.NodeDocument.EventLoop?.PerformMicrotaskCheckpointBeforeCustomElementConstruction();
            scope = Html.CEReactionsScope.EnterAndPush();
        }

        Element element;
        try
        {
            element = Html.ElementFactory.CreateElement(_document, localName, ns, prefix, isValue, willExecuteScript, registry);
            element.EnsureAttributeCapacity(attributes.Count);
            foreach (var (attributeLocalName, attributeNamespace, attributePrefix, value) in attributes)
            {
                element.AppendAttribute(attributeLocalName, attributeNamespace, attributePrefix, value);
            }
        }
        finally
        {
            scope.Dispose();
        }

        if (nullRegistry && element.CustomElementRegistry is null)
        {
            element.KeepCustomElementRegistryNull();
        }

        // https://html.spec.whatwg.org/multipage/xhtml.html#parsing-xhtml-documents: the script elements are parser-inserted
        // and not force-async. The scripts of a fragment never run.
        if (Html.Parsing.HtmlTreeBuilder.GetScriptCore(element) is { } script)
        {
            script.ParserDocument = _document;
            script.ForceAsync = false;
            script.AlreadyStarted = _fragment;
        }
        else if (element is HtmlLinkElement link)
        {
            // https://html.spec.whatwg.org/multipage/semantics.html#contributes-a-script-blocking-style-sheet: the style sheets of
            // the style and link elements created by the parser of a document block its scripts
            link.CreatedByParser = !_fragment;
        }
        else if (element is HtmlStyleElement style)
        {
            style.CreatedByParser = !_fragment;
        }

        // The style block of a style element is updated when it is popped (see Element.OnStyleElementStackOfOpenElementsChanged)
        if (element is HtmlStyleElement or SvgStyleElement)
        {
            element.OnStyleElementStackOfOpenElementsChanged(onStack: true);
        }

        // https://html.spec.whatwg.org/multipage/media.html#blocked-on-parser
        (element as HtmlMediaElement)?.OnCreatedByParser();
        Append(element);
        if (isEmpty)
        {
            OnElementPopped(element);
        }
        else
        {
            if (element is HtmlObjectElement obj)
            {
                obj.IsOnStackOfOpenElements = true;
            }
            else if (element is HtmlSelectElement select)
            {
                select.OnPushedOntoStackOfOpenElements(_selectedContentCopyBudget ??= new(parser: null));
            }

            _openNodes.Push(_current);
            _current = element;
        }
    }

    private void OnEndElement()
    {
        // The stack of open elements is used rather than the parent of the element, which a script may have removed
        var element = (Element)_current;
        _current = _openNodes.Pop();
        OnElementPopped(element);
    }

    private void OnElementPopped(Element element)
    {
        // https://html.spec.whatwg.org/multipage/iframe-embed-object.html#the-object-element: what an object element represents
        // is determined when it is popped off the stack of open elements
        if (element is HtmlObjectElement obj)
        {
            obj.OnPoppedOffStackOfOpenElements();
        }
        else if (element is HtmlMediaElement media)
        {
            media.OnPoppedOffStackOfOpenElements();
        }
        else if (element is HtmlStyleElement or SvgStyleElement)
        {
            element.OnStyleElementStackOfOpenElementsChanged(onStack: false);
        }
        else if (element is HtmlSelectElement select)
        {
            // https://html.spec.whatwg.org/multipage/form-elements.html#the-select-element: the children parsed steps
            select.OnPoppedOffStackOfOpenElements();
        }

        if (element.LocalName == "script" && (element.IsHtmlNamespace || ReferenceEquals(element.NamespaceUri, Namespaces.Svg)))
        {
            ProcessScriptEndTag(element);
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/xhtml.html#parsing-xhtml-documents: when the end tag of a script element is
    /// parsed, a microtask checkpoint is performed and the script is prepared. It runs when the browsing context of the
    /// document has a script engine. As in the browsers, an SVG script element is prepared as an HTML one.
    /// </summary>
    private void ProcessScriptEndTag(Element element)
    {
        if (!_fragment && _document.BrowsingContext is { Options.ScriptEngine: not null } browsingContext && !browsingContext.EventLoop.IsScriptRunning)
        {
            browsingContext.EventLoop.PerformMicrotaskCheckpoint();
            if (browsingContext.EventLoop.IsRunCanceled)
            {
                _interruptedScript = element;
                return;
            }
        }

        if (Html.Parsing.HtmlTreeBuilder.GetScriptCore(element) is { } script)
        {
            // https://w3c.github.io/trusted-types/dist/spec/#setting-slot-values-from-parser
            script.ScriptText = element.GetChildTextContent();
            script.Prepare();

            // The parser pauses until the pending parsing-blocking script is executed (see XmlScriptingParser)
            _pausedForScript = _document.PendingParsingBlockingScript is not null;
        }
    }

    /// <summary>Appends a node to the current node, or to the template contents when the current node is a template.</summary>
    private void Append(Node node)
    {
        var parent = _current is HtmlTemplateElement template ? template.Content : _current;
        parent.AppendNode(node);
    }

    private void FlushText()
    {
        if (_text.Length == 0)
            return;

        Append(new Text(_document, _text.ToString()));
        _text.Clear();
    }
}
