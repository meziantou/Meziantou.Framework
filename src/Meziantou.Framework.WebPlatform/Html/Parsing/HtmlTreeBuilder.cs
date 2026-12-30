using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Html.Parsing;

internal enum InsertionMode : byte
{
    Initial,
    BeforeHtml,
    BeforeHead,
    InHead,
    InHeadNoscript,
    AfterHead,
    InBody,
    Text,
    InTable,
    InTableText,
    InCaption,
    InColumnGroup,
    InTableBody,
    InRow,
    InCell,
    InTemplate,
    AfterBody,
    InFrameset,
    AfterFrameset,
    AfterAfterBody,
    AfterAfterFrameset,
}

/// <summary>https://html.spec.whatwg.org/multipage/parsing.html#parser-scripting-mode</summary>
internal enum ParserScriptingMode : byte
{
    Normal,
    Disabled,
    Inert,
    Fragment,
}

internal enum TokenKind : byte
{
    Characters,
    Comment,
    ProcessingInstruction,
    Doctype,
    StartTag,
    EndTag,
    EndOfFile,
}

/// <summary>A token as processed by the tree builder. Character tokens can be partially consumed by the insertion modes.</summary>
internal ref struct Token
{
    public TokenKind Kind;
    public ReadOnlySpan<char> Characters;
    public HtmlTagToken Tag;
    public string Data;
    public string? PiTarget;
    public string? DoctypeName;
    public string? DoctypePublicId;
    public string? DoctypeSystemId;
    public bool DoctypeForceQuirks;

    public readonly bool IsStartTag(TagId id) => Kind == TokenKind.StartTag && Tag.TagId == id;

    public readonly bool IsEndTag(TagId id) => Kind == TokenKind.EndTag && Tag.TagId == id;
}

internal enum ProcessResult : byte
{
    Done,
    Reprocess,
}

/// <summary>
/// The tree construction stage of the HTML parser (https://html.spec.whatwg.org/multipage/parsing.html#tree-construction).
/// </summary>
internal sealed partial class HtmlTreeBuilder
{
    private readonly Document _document;
    private readonly HtmlTokenizer _tokenizer;
    private readonly Action<HtmlParseErrorInfo>? _errorHandler;

    private InsertionMode _mode = InsertionMode.Initial;
    private InsertionMode _originalMode;
    private readonly OpenElementStack _openElements = new();

    private readonly List<InsertionMode> _templateModes = [];

    private readonly ActiveFormattingElements _activeFormatting = new();

    private Element? _headElement;
    private Element? _formElement;

    // Whether nodes are descendants of _formDescendantsForm (see IsInFormElement)
    private Dictionary<Node, bool>? _formDescendants;
    private Element? _formDescendantsForm;
    private int _formDescendantsVersion;
    private bool _framesetOk = true;
    private bool _fosterParenting;
    private bool _ignoreNextLineFeed;
    private bool _stopped;
    private bool _pausedForScript;

    // The number of elements created, checked against MaxElementCount
    private int _createdElementCount;

    // The length of the attributes of the elements created, checked against MaxTotalAttributeLength
    private long _createdAttributeLength;

    // The nodes copied in the selectedcontent elements, created with the first select element
    private SelectedContentCopyBudget? _selectedContentCopyBudget;

    // Pending table character tokens (in table text insertion mode)
    private System.Text.StringBuilder? _pendingTableCharacters;
    private bool _pendingTableCharactersContainNonWhitespace;

    // Created when the parser first enters the in table text insertion mode (most fragments have no table)
    private System.Text.StringBuilder PendingTableCharacters => _pendingTableCharacters ??= new();

    public HtmlTreeBuilder(Document document, HtmlTokenizer tokenizer, Action<HtmlParseErrorInfo>? errorHandler, ParserScriptingMode scriptingMode)
    {
        _document = document;
        _tokenizer = tokenizer;
        _errorHandler = errorHandler;
        ScriptingMode = scriptingMode;
        _tokenizer.IsAdjustedCurrentNodeInForeignContent = () => AdjustedCurrentNode is { IsHtmlNamespace: false };
    }

    /// <summary>The maximum number of elements the parser creates (see <see cref="HtmlParserOptions.MaxElementCount"/>), or null for no limit.</summary>
    public int? MaxElementCount { get; set; }

    /// <summary>The maximum number of open elements, without the root element (see <see cref="HtmlParserOptions.MaxDepth"/>), or null for no limit.</summary>
    public int? MaxDepth { get; set; }

    /// <summary>The maximum total length of the attributes of the elements the parser creates (see <see cref="HtmlParserOptions.MaxTotalAttributeLength"/>), or null for no limit.</summary>
    public int? MaxTotalAttributeLength { get; set; }

    /// <summary>
    /// The token that stops the tree construction: <see cref="Run"/> throws an <see cref="OperationCanceledException"/> before the
    /// next token of the markup, and the parser cannot be used anymore.
    /// </summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>
    /// Whether only the parser changes the tree until it returns: the parsed document or fragment has no browsing context, and
    /// the caller gets it once the whole input is parsed. The custom elements are the only ones whose code runs while parsing.
    /// </summary>
    public bool OwnsTree { get; set; }

    // Whether the parser created an element that has a custom element definition, whose reactions can change the tree
    private bool _hasCustomElements;

    /// <summary>Whether <paramref name="element"/>, which has no parent, contains <paramref name="parent"/>: it cannot when only the parser changed the tree.</summary>
    private bool WouldCreateCycle(Node element, Node parent) => (!OwnsTree || _hasCustomElements) && element.IsHostIncludingInclusiveAncestorOf(parent);

    /// <summary>Whether the <c>selectedcontent</c> elements are updated while parsing (see <see cref="HtmlParserOptions.UpdatesSelectedContent"/>).</summary>
    public bool UpdatesSelectedContent { get; set; } = true;

    /// <summary>Called when the whole input is parsed: the next updates of the <c>selectedcontent</c> elements do not count toward the limits of the parser.</summary>
    public void CompleteSelectedContentCopies() => _selectedContentCopyBudget?.Complete();

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#fragment-context-element</summary>
    public Element? ContextElement { get; private set; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/parsing.html#root-insertion-target: the node into which the children of the root
    /// html element are inserted, the DocumentFragment of the fragment parsing algorithm, or the element or shadow root into
    /// which HTML is streamed (https://whatpr.org/html/12758/dynamic-markup-insertion.html#stream-html).
    /// </summary>
    public Node? RootInsertionTarget { get; private set; }

    /// <summary>The child of <see cref="RootInsertionTarget"/> before which the nodes are inserted (the end when it is null).</summary>
    public Node? RootInsertionReferenceChild { get; private set; }

    /// <summary>
    /// Gets whether the parser streams HTML into <see cref="RootInsertionTarget"/> (https://whatpr.org/html/12758/dynamic-markup-insertion.html#stream-html):
    /// the elements of the root are created in its node document, and the custom element constructors run synchronously.
    /// </summary>
    public bool IsStreaming { get; private set; }

    /// <summary>
    /// The document against which the streamed scripts run: the node document of <see cref="RootInsertionTarget"/> when the
    /// stream starts. A streamed script whose node document is another one when its end tag is parsed (it was moved to
    /// another document, or the target was adopted into another document) does not run.
    /// </summary>
    private Document? _streamingScriptDocument;

    public bool AllowDeclarativeShadowRoots { get; set; }

    public ParserScriptingMode ScriptingMode { get; set; }

    /// <summary>
    /// Called when the parser inserts a <c>meta</c> element in the head (in the "in head" insertion mode, outside of a
    /// template), which may declare the encoding (https://html.spec.whatwg.org/multipage/parsing.html#parsing-main-inhead).
    /// The other <c>meta</c> elements do not change the encoding, as in Blink and WebKit and as proposed by
    /// https://github.com/whatwg/html/issues/6962 (see <see cref="EncodingSniffer.Sniff"/>).
    /// </summary>
    public Action<Element>? MetaElementInsertedInHead { get; set; }

    // ----------------------------------------------------------------------------------------------------------------
    // Setup
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Sets up the parser for the HTML fragment parsing algorithm (https://html.spec.whatwg.org/multipage/parsing.html#html-fragment-parsing-algorithm).</summary>
    /// <param name="context">The context element.</param>
    /// <param name="rootInsertionTarget">The node into which the children of the root are inserted (see <see cref="RootInsertionTarget"/>).</param>
    /// <param name="referenceChild">The child of <paramref name="rootInsertionTarget"/> before which the nodes are inserted, or null.</param>
    /// <param name="registry">The custom element registry of the root html element.</param>
    /// <param name="streaming">Whether the parser streams HTML into <paramref name="rootInsertionTarget"/> (see <see cref="IsStreaming"/>).</param>
    public void SetupFragmentCase(Element context, Node rootInsertionTarget, Node? referenceChild, CustomElementRegistry? registry, bool streaming = false)
    {
        ContextElement = context;
        var root = ElementFactory.CreateElement(_document, "html", Namespaces.Html, prefix: null, isValue: null, synchronousCustomElements: false, registry);
        _document.AppendChildCore(root);
        PushOpenElement(root);
        RootInsertionTarget = rootInsertionTarget;
        RootInsertionReferenceChild = referenceChild;
        IsStreaming = streaming;
        _streamingScriptDocument = streaming ? rootInsertionTarget.NodeDocument : null;
        if (context.IsHtml(TagId.Template))
        {
            _templateModes.Add(InsertionMode.InTemplate);
        }

        ResetInsertionModeAppropriately();
        for (Node? node = context; node is not null; node = node.ParentNode)
        {
            if (node is Element element && element.IsHtml(TagId.Form))
            {
                _formElement = element;
                break;
            }
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Main loop
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#script-nesting-level</summary>
    public int ScriptNestingLevel { get; set; }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#parser-pause-flag</summary>
    public bool ParserPauseFlag { get; set; }

    /// <summary>
    /// Gets or sets the insertion point (https://html.spec.whatwg.org/multipage/parsing.html#insertion-point), as a position
    /// from the end of the input, or null when it is undefined.
    /// </summary>
    public int? InsertionPoint { get; set; }

    /// <summary>Gets whether the last run stopped because the tokenizer reached its limit (the insertion point, or the end of the input of a script-created parser).</summary>
    public bool IsWaitingForInput => _tokenizer.IsWaitingForInput;

    /// <summary>
    /// Gets whether the last run stopped because the host canceled the call that runs the parser (see
    /// <see cref="DomEventLoop.IsRunCanceled"/>), at the end tag of a script or between two tokens (see
    /// <see cref="RunUntilInterrupted"/>). The next run continues.
    /// </summary>
    public bool IsInterrupted => _isInterruptedAtScriptEndTag || _isInterruptedBetweenTokens;

    // The tokenizer consumed the end tag of a script, but the script element is still the current node: the next run processes
    // the end tag before the next token
    private bool _isInterruptedAtScriptEndTag;
    private bool _isInterruptedBetweenTokens;

    /// <summary>Gets the tokenizer (its input stream receives the characters of <c>document.write()</c>).</summary>
    internal HtmlTokenizer Tokenizer => _tokenizer;

    /// <summary>Gets whether the parser has stopped (https://html.spec.whatwg.org/multipage/parsing.html#stop-parsing).</summary>
    public bool IsStopped => _stopped;

    /// <summary>Gets whether the parser was aborted (https://html.spec.whatwg.org/multipage/parsing.html#abort-a-parser), or an abort is requested while it runs.</summary>
    public bool IsAborted => _aborted || _abortRequested;

    /// <summary>Gets the document of the parser (the document of a fragment parser is not the document into which the nodes are inserted).</summary>
    internal Document Document => _document;

    /// <summary>Gets the node document of the target of the streamed HTML when the stream started (the intended document of the streamed scripts).</summary>
    internal Document? StreamingScriptDocument => _streamingScriptDocument;

    /// <summary>
    /// https://whatpr.org/html/12758/parsing.html#invalid-reference-child-steps: called with the reference child of the root
    /// insertion location when the parser detects that it is no longer a child of the target.
    /// </summary>
    internal Action<Node>? InvalidReferenceChildSteps { get; set; }

    /// <summary>
    /// Processes the characters inserted before the insertion point, stopping when the tokenizer reaches the insertion
    /// point or when the tree construction aborts the processing (https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#document-write-steps, step 11).
    /// </summary>
    public void ProcessInsertedCharacters()
    {
        if (_stopped || InsertionPoint is not { } insertionPoint)
            return;

        var previousStop = _tokenizer.StopFromEnd;
        _tokenizer.StopFromEnd = insertionPoint;
        try
        {
            Run();
        }
        finally
        {
            _tokenizer.StopFromEnd = previousStop;
        }
    }

    /// <summary>
    /// Runs the tree construction as <see cref="Run"/>, and also stops between two tokens when the host cancels the call of the
    /// event loop that runs the parser (see <see cref="IsInterrupted"/>): the caller must run the parser again later. A parser
    /// that runs in a script is not interrupted.
    /// </summary>
    public bool RunUntilInterrupted()
    {
        _isInterruptedBetweenTokens = false;
        return RunCore(_document.BrowsingContext?.EventLoop is { IsScriptRunning: false } eventLoop ? eventLoop : null);
    }

    /// <summary>
    /// Runs the tree construction until the end of the input, or until a parser-blocking script is pending (see
    /// <see cref="ScriptingParser"/>). Returns true when the parser stopped.
    /// </summary>
    /// <exception cref="OperationCanceledException">The <see cref="CancellationToken"/> was canceled.</exception>
    public bool Run() => RunCore(interruptingEventLoop: null);

    private bool RunCore(DomEventLoop? interruptingEventLoop)
    {
        _runDepth++;
        try
        {
            return ProcessTokens(interruptingEventLoop);
        }
        finally
        {
            _runDepth--;
            FlushBufferedTexts();
            if (_abortRequested && _runDepth == 0)
            {
                _abortRequested = false;
                Abort();
            }
        }
    }

    // The number of nested Run() calls (document.write() in a script run by the tree construction), and whether Abort() was
    // called while the tree construction was running
    private int _runDepth;
    private bool _abortRequested;

    private bool ProcessTokens(DomEventLoop? interruptingEventLoop)
    {
        var cancellationToken = CancellationToken;
        while (!_stopped && !_abortRequested)
        {
            // The time to process a token is not bounded (e.g. it can recreate many formatting elements), and the checks are cheap
            cancellationToken.ThrowIfCancellationRequested();
            // https://html.spec.whatwg.org/multipage/parsing.html#tokenization: the tokenizer does not proceed while the
            // parser is paused (e.g. document.write() while a parsing-blocking script is pending)
            if (ParserPauseFlag && ScriptNestingLevel > 0)
                return false;

            if (_isInterruptedAtScriptEndTag)
            {
                ProcessInterruptedScriptEndTag();
                if (_isInterruptedAtScriptEndTag)
                    return false;

                if (_pausedForScript)
                {
                    _pausedForScript = false;
                    return false;
                }

                continue;
            }

            if (interruptingEventLoop is { IsRunCanceled: true })
            {
                _isInterruptedBetweenTokens = true;
                return false;
            }

            var type = _tokenizer.NextToken();
            var token = default(Token);
            switch (type)
            {
                case HtmlTokenType.None:
                    // The tokenizer reached the insertion point, or the end of the input of a script-created parser
                    return false;
                case HtmlTokenType.Characters:
                    token.Kind = TokenKind.Characters;
                    token.Characters = _tokenizer.Characters;
                    if (_ignoreNextLineFeed)
                    {
                        _ignoreNextLineFeed = false;
                        if (token.Characters.Length > 0 && token.Characters[0] == '\n')
                        {
                            token.Characters = token.Characters[1..];
                            if (token.Characters.IsEmpty)
                                continue;
                        }
                    }

                    break;
                case HtmlTokenType.StartTag:
                    token.Kind = TokenKind.StartTag;
                    token.Tag = _tokenizer.Tag!;
                    break;
                case HtmlTokenType.EndTag:
                    token.Kind = TokenKind.EndTag;
                    token.Tag = _tokenizer.Tag!;
                    break;
                case HtmlTokenType.Comment:
                    token.Kind = TokenKind.Comment;
                    token.Data = _tokenizer.CommentData;
                    break;
                case HtmlTokenType.ProcessingInstruction:
                    token.Kind = TokenKind.ProcessingInstruction;
                    token.PiTarget = _tokenizer.ProcessingInstructionTarget;
                    token.Data = _tokenizer.ProcessingInstructionData;
                    break;
                case HtmlTokenType.Doctype:
                    token.Kind = TokenKind.Doctype;
                    token.DoctypeName = _tokenizer.DoctypeName;
                    token.DoctypePublicId = _tokenizer.DoctypePublicId;
                    token.DoctypeSystemId = _tokenizer.DoctypeSystemId;
                    token.DoctypeForceQuirks = _tokenizer.DoctypeForceQuirks;
                    break;
                case HtmlTokenType.EndOfFile:
                    token.Kind = TokenKind.EndOfFile;
                    break;
                default:
                    throw new InvalidOperationException("Unexpected token");
            }

            if (type != HtmlTokenType.Characters)
            {
                _ignoreNextLineFeed = false;
            }

            // (the template is the one of the parser that runs: a parser can run in the script of another one)
            var outerTemplate = ActiveTemplate.Current;
            AttributeMutationsToActiveTemplate();
            try
            {
                Dispatch(ref token);
            }
            finally
            {
                ActiveTemplate.Current = outerTemplate;
            }

            if (token.Kind == TokenKind.StartTag && token.Tag.SelfClosing && !token.Tag.SelfClosingAcknowledged)
            {
                ParseError("non-void-html-element-start-tag-with-trailing-solidus");
            }

            if (type is HtmlTokenType.StartTag or HtmlTokenType.EndTag && token.Kind is TokenKind.StartTag or TokenKind.EndTag && !token.Tag.Retained)
            {
                _tokenizer.ReleaseTag(token.Tag);
            }

            if (type == HtmlTokenType.EndOfFile)
                break;

            if (_isInterruptedAtScriptEndTag)
                return false;

            if (_pausedForScript)
            {
                _pausedForScript = false;
                return false;
            }
        }

        // The parser is aborted when the outermost Run() returns
        if (_abortRequested)
            return true;

        StopParsing();
        return true;
    }

    /// <summary>Processes the end tag of the script at which the parser stopped (see <see cref="_isInterruptedAtScriptEndTag"/>).</summary>
    private void ProcessInterruptedScriptEndTag()
    {
        _isInterruptedAtScriptEndTag = false;
        var outerTemplate = ActiveTemplate.Current;
        AttributeMutationsToActiveTemplate();
        try
        {
            if (CurrentNode is SvgScriptElement)
            {
                ProcessSvgScriptEndTag();
            }
            else
            {
                ProcessTextEndTag();
            }
        }
        finally
        {
            ActiveTemplate.Current = outerTemplate;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#tree-construction-dispatcher</summary>
    private void Dispatch(ref Token token)
    {
        while (true)
        {
            ProcessResult result;
            if (ShouldUseHtmlContentRules(in token))
            {
                result = ProcessUsingRulesFor(_mode, ref token);
            }
            else
            {
                result = ProcessInForeignContent(ref token);
            }

            if (result == ProcessResult.Done)
                return;

            if (token.Kind == TokenKind.Characters && token.Characters.IsEmpty)
                return;
        }
    }

    private bool ShouldUseHtmlContentRules(in Token token)
    {
        if (_openElements.Count == 0)
            return true;

        var node = AdjustedCurrentNode!;
        if (node.IsHtmlNamespace)
            return true;

        if (IsMathMLTextIntegrationPoint(node))
        {
            if (token.Kind == TokenKind.StartTag && token.Tag.Name is not ("mglyph" or "malignmark"))
                return true;

            if (token.Kind == TokenKind.Characters)
                return true;
        }

        if (token.Kind == TokenKind.StartTag && token.Tag.Name == "svg" && IsMathML(node, TagId.AnnotationXml))
            return true;

        if (IsHtmlIntegrationPoint(node) && token.Kind is TokenKind.StartTag or TokenKind.Characters)
            return true;

        return token.Kind == TokenKind.EndOfFile;
    }

    private ProcessResult ProcessUsingRulesFor(InsertionMode mode, ref Token token)
    {
        return mode switch
        {
            InsertionMode.Initial => ProcessInitial(ref token),
            InsertionMode.BeforeHtml => ProcessBeforeHtml(ref token),
            InsertionMode.BeforeHead => ProcessBeforeHead(ref token),
            InsertionMode.InHead => ProcessInHead(ref token),
            InsertionMode.InHeadNoscript => ProcessInHeadNoscript(ref token),
            InsertionMode.AfterHead => ProcessAfterHead(ref token),
            InsertionMode.InBody => ProcessInBody(ref token),
            InsertionMode.Text => ProcessText(ref token),
            InsertionMode.InTable => ProcessInTable(ref token),
            InsertionMode.InTableText => ProcessInTableText(ref token),
            InsertionMode.InCaption => ProcessInCaption(ref token),
            InsertionMode.InColumnGroup => ProcessInColumnGroup(ref token),
            InsertionMode.InTableBody => ProcessInTableBody(ref token),
            InsertionMode.InRow => ProcessInRow(ref token),
            InsertionMode.InCell => ProcessInCell(ref token),
            InsertionMode.InTemplate => ProcessInTemplate(ref token),
            InsertionMode.AfterBody => ProcessAfterBody(ref token),
            InsertionMode.InFrameset => ProcessInFrameset(ref token),
            InsertionMode.AfterFrameset => ProcessAfterFrameset(ref token),
            InsertionMode.AfterAfterBody => ProcessAfterAfterBody(ref token),
            InsertionMode.AfterAfterFrameset => ProcessAfterAfterFrameset(ref token),
            _ => throw new InvalidOperationException("Unknown insertion mode"),
        };
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/parsing.html#abort-a-parser of a fragment parser (https://whatpr.org/html/12758/parsing.html#abort-a-parser):
    /// the script elements that are still open never run, and the open elements are popped.
    /// </summary>
    public void Abort()
    {
        if (_stopped)
            return;

        // The script elements that are open never run, even the one whose end tag is being processed
        // (https://whatpr.org/html/12758/parsing.html#abort-a-fragment-parser)
        foreach (var element in _openElements)
        {
            if (GetScriptCore(element) is { } script)
            {
                script.AlreadyStarted = true;
                script.ParserDocument = null;
                script.IntendedDocument = null;
            }
        }

        // A script run by the tree construction (e.g. window.stop()) aborts the parser once the current token is processed
        if (_runDepth > 0)
        {
            _abortRequested = true;
            return;
        }

        _aborted = true;

        // The streamed scripts that have not run yet (the pending parsing-blocking script and the scripts that will execute when
        // the stream is closed) never run, and they no longer block the rendering
        if (_streamedScripts is not null)
        {
            if (_document.PendingParsingBlockingScript is { } pendingScript)
            {
                _document.PendingParsingBlockingScript = null;
                pendingScript.DiscardScriptOfAbortedParser();
            }

            foreach (var script in _document.ScriptsToExecuteWhenParsingFinished)
            {
                script.DiscardScriptOfAbortedParser();
            }

            _document.ScriptsToExecuteWhenParsingFinished.Clear();
            _streamedScripts = null;
        }

        StopParsing();
    }

    private bool _aborted;

    /// <summary>The script elements streamed by the parser with runScripts (see <see cref="Abort"/>).</summary>
    private List<ScriptElementCore>? _streamedScripts;

    /// <summary>The state of an HTML or SVG script element, or null when the element is not a script element.</summary>
    internal static ScriptElementCore? GetScriptCore(Element element) => element switch
    {
        HtmlScriptElement script => script.Core,
        SvgScriptElement script => script.Core,
        _ => null,
    };

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#stop-parsing</summary>
    private void StopParsing()
    {
        _stopped = true;
        while (_openElements.Count > 0)
        {
            PopCurrentNode();
        }

        _contentPatchingMarkers?.Close();
        _contentPatchingMarkers = null;
    }

    private void ParseError(string code)
    {
        _errorHandler?.Invoke(_tokenizer.CreateTokenError(code));
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Character helpers
    // ----------------------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhitespace(char c) => c is '\t' or '\n' or '\f' or '\r' or ' ';

    private static int CountLeadingWhitespace(ReadOnlySpan<char> value)
    {
        var i = 0;
        while (i < value.Length && IsWhitespace(value[i]))
        {
            i++;
        }

        return i;
    }

    private static bool ContainsNonWhitespace(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!IsWhitespace(c))
                return true;
        }

        return false;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Stack of open elements
    // ----------------------------------------------------------------------------------------------------------------

    private Element CurrentNode => _openElements[^1];

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#adjusted-current-node</summary>
    private Element? AdjustedCurrentNode
    {
        get
        {
            if (_openElements.Count == 0)
                return null;

            if (ContextElement is not null && _openElements.Count == 1)
                return ContextElement;

            return _openElements[^1];
        }
    }

    private void PushOpenElement(Element element)
    {
        // The first element is the root element, which is not counted
        CheckDepth(_openElements.Count);
        _openElements.Push(element);
        OnElementPushed(element);
    }

    private void PopCurrentNode()
    {
        OnElementPopped(_openElements.Pop());
    }

    /// <summary>Removes an element from the stack of open elements (not necessarily the current node).</summary>
    private void RemoveFromOpenElements(Element element)
    {
        var index = _openElements.IndexOf(element);
        if (index >= 0)
        {
            RemoveFromOpenElementsAt(index);
        }
    }

    private void RemoveFromOpenElementsAt(int index) => OnElementPopped(_openElements.RemoveAt(index));

    /// <summary>Called when an element is pushed onto (or inserted into) the stack of open elements.</summary>
    private void OnElementPushed(Element element)
    {
        if (element is HtmlObjectElement obj)
        {
            obj.IsOnStackOfOpenElements = true;
        }
        else if (element is HtmlSelectElement select)
        {
            select.OnPushedOntoStackOfOpenElements(_selectedContentCopyBudget ??= UpdatesSelectedContent ? new(this) : SelectedContentCopyBudget.Disabled);
        }
    }

    /// <summary>Called when an element is popped off the stack of open elements.</summary>
    private void OnElementPopped(Element element)
    {
        // https://html.spec.whatwg.org/multipage/form-elements.html#the-option-element: when an option element is popped off
        // the stack of open elements, update descendant selectedcontent elements for the option.
        if (element is HtmlOptionElement option)
        {
            option.UpdateDescendantSelectedContentElements();
        }
        else if (element is HtmlSelectElement select)
        {
            // https://html.spec.whatwg.org/multipage/form-elements.html#the-select-element: the children parsed steps
            select.OnPoppedOffStackOfOpenElements();
        }

        // A template that patches content and is popped without its end tag (e.g. at the end of the input) removes its
        // markers too, as in Chromium (the specification only removes them at the end tag)
        if (element is HtmlTemplateElement template)
        {
            RemovePatchMarkers(template, closed: false);
        }

        // https://html.spec.whatwg.org/multipage/iframe-embed-object.html#the-object-element: what an object element represents
        // is determined when it is popped off the stack of open elements
        if (element is HtmlObjectElement obj)
        {
            obj.OnPoppedOffStackOfOpenElements();
        }
        else if (element is HtmlAudioElement or HtmlVideoElement)
        {
            // https://html.spec.whatwg.org/multipage/media.html#blocked-on-parser: the automatic text track selection is
            // performed when a media element is popped off the stack of open elements (the media elements are the audio and
            // video elements: the type tests of their sealed classes are cheaper than the one of HtmlMediaElement)
            ((HtmlMediaElement)element).OnPoppedOffStackOfOpenElements();
        }
        else if (element is HtmlStyleElement or SvgStyleElement)
        {
            element.OnStyleElementStackOfOpenElementsChanged(onStack: false);
        }

        // https://html.spec.whatwg.org/multipage/parsing.html#the-stack-of-open-elements: "When the current node is removed from
        // the stack of open elements, process internal resource links given the current node's node document": the link
        // rel=expect elements that wait for this element no longer block the rendering
        if (element.NodeDocument.HasRenderBlockingElements)
        {
            element.NodeDocument.ProcessInternalResourceLinks(element);
        }
    }

    private void PopUntil(TagId tagId)
    {
        while (_openElements.Count > 0)
        {
            var element = CurrentNode;
            PopCurrentNode();
            if (element.IsHtml(tagId))
                return;
        }
    }

    private void PopUntil(Element element)
    {
        while (_openElements.Count > 0)
        {
            var current = CurrentNode;
            PopCurrentNode();
            if (ReferenceEquals(current, element))
                return;
        }
    }

    private void PopUntilOneOf(TagId a, TagId b)
    {
        while (_openElements.Count > 0)
        {
            var element = CurrentNode;
            PopCurrentNode();
            if (element.IsHtml(a) || element.IsHtml(b))
                return;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#parsing-template-contents</summary>
    private bool IsParsingTemplateContents => HasTemplateInOpenElements() || (ContextElement is not null && ContextElement.IsHtml(TagId.Template));

    private bool HasTemplateInOpenElements() => _openElements.GetLast(TagId.Template) >= 0;

    private enum Scope : byte
    {
        Default,
        ListItem,
        Button,
        Table,
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#has-an-element-in-the-specific-scope</summary>
    private bool HasInScope(TagId tagId, Scope scope = Scope.Default) => IsInScope(_openElements.GetLast(tagId), scope);

    private bool HasInScope(Element target, Scope scope = Scope.Default) => target.IsOnParserStack && IsInScope(_openElements.IndexOf(target), scope);

    private bool HasAnyInScope(ReadOnlySpan<TagId> tagIds, Scope scope) => IsInScope(_openElements.GetLast(tagIds), scope);

    /// <summary>Whether the element at the index of the stack of open elements is in the scope: no element above it ends the search.</summary>
    private bool IsInScope(int index, Scope scope)
    {
        if (index < 0)
            return false;

        var boundary = scope switch
        {
            Scope.Table => _openElements.GetLast(TagId.Html, TagId.Table, TagId.Template),
            Scope.ListItem => Math.Max(_openElements.GetLastScopeBoundary(), _openElements.GetLast(TagId.Ol, TagId.Ul)),
            Scope.Button => Math.Max(_openElements.GetLastScopeBoundary(), _openElements.GetLast(TagId.Button)),
            _ => _openElements.GetLastScopeBoundary(),
        };

        return index >= boundary;
    }

    private static bool IsMathML(Element node, TagId tagId) => node.TagId == tagId && ReferenceEquals(node.NamespaceUri, Namespaces.MathML);

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#mathml-text-integration-point</summary>
    private static bool IsMathMLTextIntegrationPoint(Element node) =>
        ReferenceEquals(node.NamespaceUri, Namespaces.MathML) && node.TagId is TagId.Mi or TagId.Mo or TagId.Mn or TagId.Ms or TagId.Mtext;

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#html-integration-point</summary>
    private bool IsHtmlIntegrationPoint(Element node)
    {
        if (ReferenceEquals(node.NamespaceUri, Namespaces.MathML))
        {
            if (node.TagId != TagId.AnnotationXml)
                return false;

            // The start tag token of the context element of the fragment parsing algorithm has the attributes of the element
            if (ReferenceEquals(node, ContextElement))
                return IsHtmlEncoding(node.GetAttribute("encoding"));

            return node is MathMLElement { IsHtmlIntegrationPoint: true };
        }

        if (ReferenceEquals(node.NamespaceUri, Namespaces.Svg))
            return node.LocalName is "foreignObject" or "desc" or "title";

        return false;
    }

    // The encoding attribute of the annotation-xml elements that are HTML integration points
    private static bool IsHtmlEncoding(string? encoding) =>
        encoding is not null && (InfraAscii.EqualsIgnoreAsciiCase(encoding, "text/html") || InfraAscii.EqualsIgnoreAsciiCase(encoding, "application/xhtml+xml"));

    // ----------------------------------------------------------------------------------------------------------------
    // Implied end tags
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#generate-implied-end-tags</summary>
    private void GenerateImpliedEndTags(TagId except = TagId.Unknown)
    {
        while (_openElements.Count > 0)
        {
            var node = CurrentNode;
            if (!node.IsHtmlNamespace || node.TagId == except)
                return;

            if (node.TagId is not (TagId.Dd or TagId.Dt or TagId.Li or TagId.Optgroup or TagId.Option or TagId.P or TagId.Rb or TagId.Rp or TagId.Rt or TagId.Rtc))
                return;

            PopCurrentNode();
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#generate-all-implied-end-tags-thoroughly</summary>
    private void GenerateAllImpliedEndTagsThoroughly()
    {
        while (_openElements.Count > 0)
        {
            var node = CurrentNode;
            if (!node.IsHtmlNamespace)
                return;

            if (node.TagId is not (TagId.Caption or TagId.Colgroup or TagId.Dd or TagId.Dt or TagId.Li or TagId.Optgroup or TagId.Option or
                TagId.P or TagId.Rb or TagId.Rp or TagId.Rt or TagId.Rtc or TagId.Tbody or TagId.Td or TagId.Tfoot or TagId.Th or TagId.Thead or TagId.Tr))
                return;

            PopCurrentNode();
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Insertion
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#appropriate-place-for-inserting-a-node</summary>
    private (Node Parent, Node? Before) GetAppropriatePlaceForInsertingANode(Node? overrideTarget = null)
    {
        var targetParent = overrideTarget ?? CurrentNode;
        Node? referenceChild = null;
        if (_fosterParenting && targetParent is Element fosterTarget && fosterTarget.IsHtmlNamespace && fosterTarget.TagId is TagId.Table or TagId.Tbody or TagId.Tfoot or TagId.Thead or TagId.Tr)
        {
            var lastTemplateOrTableIndex = _openElements.GetLast(TagId.Template, TagId.Table);
            if (lastTemplateOrTableIndex < 0)
                return (_openElements[0], null);

            var lastTemplateOrTable = _openElements[lastTemplateOrTableIndex];
            if (lastTemplateOrTable.IsHtml(TagId.Template))
            {
                targetParent = lastTemplateOrTable;
            }
            else if (lastTemplateOrTable.ParentNode is not null)
            {
                targetParent = lastTemplateOrTable.ParentNode;
                referenceChild = lastTemplateOrTable;
            }
            else
            {
                targetParent = _openElements[lastTemplateOrTableIndex - 1];
            }
        }

        // The children of an element replaced by its children are inserted where the element would be inserted (the parent
        // of a foster-parented element is its table's parent, which is never replaced)
        if (_sanitizerActions is not null && referenceChild is null)
        {
            (targetParent, referenceChild) = GetChildInsertionLocation(targetParent);
        }

        if (targetParent is not HtmlTemplateElement template)
            return (targetParent, referenceChild);

        var patchInsertionTarget = template.InsertionTarget;
        if (patchInsertionTarget is null)
            return (template.TemplateContents, null);

        if (template.InsertionEndMarker is { } endMarker && ReferenceEquals(endMarker.ParentNode, patchInsertionTarget))
            return (patchInsertionTarget, endMarker);

        return (patchInsertionTarget, null);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#adjusted-insertion-location</summary>
    private (Node Parent, Node? Before) GetAdjustedInsertionLocation(Node? overrideTarget = null)
    {
        return AdjustInsertionLocation(GetAppropriatePlaceForInsertingANode(overrideTarget));
    }

    /// <summary>
    /// https://whatpr.org/html/12758/parsing.html#adjusted-insertion-location: the children of the root are inserted in the
    /// root insertion target.
    /// </summary>
    private (Node Parent, Node? Before) AdjustInsertionLocation((Node Parent, Node? Before) location)
    {
        if (RootInsertionTarget is not null && ReferenceEquals(location.Parent, _openElements[0]))
        {
            // The reference child was moved or removed (e.g. by a script or a custom element reaction run by the parser): the
            // stream is errored and the parser is aborted (the node is not inserted)
            if (RootInsertionReferenceChild is { } referenceChild && !ReferenceEquals(referenceChild.ParentNode, RootInsertionTarget) && InvalidReferenceChildSteps is { } invalidReferenceChildSteps)
            {
                invalidReferenceChildSteps(referenceChild);
            }

            return (RootInsertionTarget, RootInsertionReferenceChild);
        }

        return location;
    }

    private void CountCreatedElement()
    {
        if (MaxElementCount is { } maxElementCount && ++_createdElementCount > maxElementCount)
            throw new HtmlParserLimitExceededException($"The markup creates more than {maxElementCount.ToString(CultureInfo.InvariantCulture)} elements") { LimitName = nameof(HtmlParserOptions.MaxElementCount) };
    }

    private void CountCreatedAttributes(long length)
    {
        _createdAttributeLength += length;
        if (MaxTotalAttributeLength is { } maxTotalAttributeLength && _createdAttributeLength > maxTotalAttributeLength)
            throw new HtmlParserLimitExceededException($"The markup creates elements whose attributes are longer than {maxTotalAttributeLength.ToString(CultureInfo.InvariantCulture)} characters") { LimitName = nameof(HtmlParserOptions.MaxTotalAttributeLength) };
    }

    private void CheckDepth(int depth)
    {
        if (MaxDepth is { } maxDepth && depth > maxDepth)
            throw new HtmlParserLimitExceededException($"The markup nests more than {maxDepth.ToString(CultureInfo.InvariantCulture)} elements") { LimitName = nameof(HtmlParserOptions.MaxDepth) };
    }

    /// <summary>Counts an element that is about to be copied in a <c>selectedcontent</c> element: the limits apply to it as to the elements of the markup.</summary>
    /// <param name="attributeLength">The length of the names and values of the attributes of the element.</param>
    /// <param name="depth">The number of elements that contain the copy, and the copy, without the root html element.</param>
    public void OnElementCopied(long attributeLength, int depth)
    {
        CountCreatedElement();
        CountCreatedAttributes(attributeLength);
        CheckDepth(depth);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#create-an-element-for-the-token</summary>
    private Element CreateElementForToken(HtmlTagToken token, string @namespace, Node intendedParent)
    {
        CountCreatedElement();
        if (MaxTotalAttributeLength is not null)
        {
            var attributeLength = 0L;
            foreach (ref var attribute in token.Attributes)
            {
                attributeLength += attribute.Name.Length + attribute.Value.Length;
            }

            CountCreatedAttributes(attributeLength);
        }

        // When streaming, an element that will not be inserted (the reference child is no longer a child of the target, or the
        // parser is being aborted) is dropped: it is created in an inert document without custom element registry, so that it
        // has no side effect (https://whatpr.org/html/12758/parsing.html#create-an-element-for-the-token)
        var isDropped = false;
        if (IsStreaming)
        {
            var location = _sanitizerActions is null ? (intendedParent, null) : GetChildInsertionLocation(intendedParent);
            location = AdjustInsertionLocation(location);
            isDropped = _abortRequested || IsDisplaced(location.Parent, location.Before);
        }

        // When streaming, the elements of the root are created in the node document of the node into which they are inserted,
        // as their descendants (https://whatpr.org/html/12758/parsing.html#create-an-element-for-the-token)
        if (IsStreaming && ReferenceEquals(intendedParent, _openElements[0]))
        {
            intendedParent = RootInsertionTarget!;
        }

        var document = intendedParent.NodeDocument;
        var sanitizerElementName = new SanitizerName(token.Name, @namespace);
        var sanitizerAction = Sanitizer?.GetElementAction(sanitizerElementName) ?? SanitizerElementAction.Keep;
        var sanitizerElement = Sanitizer?.FindElement(sanitizerElementName);

        // The elements removed or replaced by the sanitizer are created in an inert document, so their descendants (created in
        // their node document) have no side effect, e.g. an image fetch (https://whatpr.org/html/12758/parsing.html#create-an-element-for-the-token)
        if (sanitizerAction != SanitizerElementAction.Keep || isDropped)
        {
            document = document.GetAppropriateTemplateContentsOwnerDocument();
        }

        string? isValue = null;
        CustomElementRegistry? registry = null;
        var hasRegistryAttribute = false;

        // The elements removed or replaced by their children by the sanitizer are never inserted: they are not custom elements
        // and have no attributes. So are their descendants created in a removed element. A dropped element keeps its
        // attributes, but has no custom element registry.
        if (sanitizerAction == SanitizerElementAction.Keep)
        {
            // A single pass over the attributes finds the is and customelementregistry attributes
            foreach (ref var attribute in token.Attributes)
            {
                switch (attribute.Name)
                {
                    case "is":
                        isValue ??= attribute.Value;
                        break;
                    case "customelementregistry" when ReferenceEquals(@namespace, Namespaces.Html):
                        hasRegistryAttribute = true;
                        break;
                }
            }

            if (isValue is not null && Sanitizer is not null && Sanitizer.RemovesAttribute(sanitizerElementName, sanitizerElement, "is", namespaceUri: null, isValue))
            {
                isValue = null;
            }

            // The fragment parser inserts the children of the root (e.g. the foster-parented elements) in the fragment, which has
            // no registry: the intended parent of the specification is the root
            var registryParent = !IsStreaming && RootInsertionTarget is not null && ReferenceEquals(intendedParent, RootInsertionTarget) ? _openElements[0] : intendedParent;

            // An element parsed with the customelementregistry attribute has the null registry, and so have its descendants (the
            // registry of their intended parent), as in the browsers (the attribute is not specified yet). Setting the attribute
            // later has no effect.
            registry = hasRegistryAttribute || isDropped ? null : CustomElementRegistry.LookUp(registryParent);
        }


        // Custom element constructors run synchronously, except for the fragment parsing algorithm: the elements are upgraded by
        // the custom element reactions
        var isCustomElement = registry is { HasAnyDefinition: true } && CustomElementRegistry.LookUpDefinition(registry, @namespace, token.Name, isValue) is not null;
        _hasCustomElements |= isCustomElement;
        var willExecuteScript = ContextElement is null && isCustomElement;
        var scope = default(CEReactionsScope);
        // The parser's Document differs from the document of the element when the intended parent was moved to another document
        var otherParserDocument = ReferenceEquals(_document, document) ? null : _document;
        if (willExecuteScript)
        {
            // document.open()/write()/close() throw while the custom element constructor runs, on the document of the element and
            // on the parser's Document (https://html.spec.whatwg.org/multipage/parsing.html#create-an-element-for-the-token)
            document.ThrowOnDynamicMarkupInsertionCounter++;
            if (otherParserDocument is not null)
            {
                otherParserDocument.ThrowOnDynamicMarkupInsertionCounter++;
            }

            document.EventLoop?.PerformMicrotaskCheckpointBeforeCustomElementConstruction();
            scope = CEReactionsScope.EnterAndPush();
        }

        Element element;
        try
        {
            element = ElementFactory.CreateElement(document, token.Name, @namespace, prefix: null, isValue, willExecuteScript, registry, ReferenceEquals(@namespace, Namespaces.Html) ? token.TagId : null);
            if (sanitizerAction == SanitizerElementAction.Keep)
            {
                element.EnsureAttributeCapacity(token.Attributes.Length);
                foreach (ref var attribute in token.Attributes)
                {
                    if (Sanitizer is null || !Sanitizer.RemovesAttribute(sanitizerElementName, sanitizerElement, attribute.LocalName, attribute.Namespace, attribute.Value))
                    {
                        element.AppendParsedAttribute(attribute.LocalName, attribute.Namespace, attribute.Prefix, attribute.Value);
                    }
                }

                element.EndParsedAttributes();
            }
            else
            {
                _sanitizerActions![element] = sanitizerAction;
            }
        }
        finally
        {
            scope.Dispose();
            if (willExecuteScript)
            {
                if (otherParserDocument is not null)
                {
                    otherParserDocument.ThrowOnDynamicMarkupInsertionCounter--;
                }

                document.ThrowOnDynamicMarkupInsertionCounter--;
            }
        }

        if (hasRegistryAttribute && element.CustomElementRegistry is null)
        {
            element.KeepCustomElementRegistryNull();
        }

        // https://w3c.github.io/webappsec-csp/#is-element-nonceable
        if (token.HadDuplicateAttribute)
        {
            element.ElementRareData.HadDuplicateAttributeParseError = true;
        }

        // A style element is pushed onto the stack of open elements after it is inserted: its style block is updated when it is
        // popped (see Element.OnStyleElementStackOfOpenElementsChanged)
        if (element is HtmlStyleElement or SvgStyleElement)
        {
            element.OnStyleElementStackOfOpenElementsChanged(onStack: true);
        }

        // The position of the inline style sheet or script in the document, for the source location of the violations of the
        // content security policies (the line, and the column after the start tag)
        if (element is HtmlStyleElement or SvgStyleElement or SvgScriptElement && _document.ContentSecurityPoliciesOrNull is not null && ScriptingMode != ParserScriptingMode.Fragment)
        {
            element.ElementRareData.InlineSourcePosition = _tokenizer.GetCurrentLineAndColumn();
        }

        // (the tag is tested first: a type test that fails on a class that is not sealed walks the whole class hierarchy)
        if (element.TagId == TagId.AnnotationXml && element is MathMLElement mathElement)
        {
            mathElement.IsHtmlIntegrationPoint = IsHtmlEncoding(token.GetAttribute("encoding"));
        }

        // https://html.spec.whatwg.org/multipage/semantics.html#contributes-a-script-blocking-style-sheet: the style sheets of
        // the style and link elements created by the parser of a document block its scripts
        if (ScriptingMode == ParserScriptingMode.Normal)
        {
            if (element is HtmlLinkElement link)
            {
                link.CreatedByParser = true;
            }
            else if (element is HtmlStyleElement style)
            {
                style.CreatedByParser = true;
            }
        }

        // https://html.spec.whatwg.org/multipage/media.html#blocked-on-parser: the flag of a media element created by a parser
        // is set until the element is popped off the stack of open elements
        // (the media elements are the audio and video elements, whose classes are sealed: their type tests are cheap)
        if (element is HtmlAudioElement or HtmlVideoElement)
        {
            ((HtmlMediaElement)element).OnCreatedByParser();
        }

        if (element is HtmlElement htmlElement && !htmlElement.IsFormAssociatedCustomElement)
        {
            // https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#concept-form-reset-control
            htmlElement.ResetFromParser();

            if (_formElement is not null && !IsParsingTemplateContents && ContextElement is null && htmlElement.IsFormAssociated &&
                !(htmlElement.IsListed && htmlElement.HasAttribute("form")) && ReferenceEquals(intendedParent.GetRoot(), _formElement.GetRoot()))
            {
                htmlElement.AssociateWithFormFromParser(_formElement, isContained: IsInFormElement(intendedParent));
            }
        }

        return element;
    }

    /// <summary>
    /// Whether a node is an inclusive descendant of the form element pointer. The results are kept until a node is
    /// removed from the document, so that the ancestors of each form control are not visited again in deeply nested elements.
    /// </summary>
    private bool IsInFormElement(Node node)
    {
        // Most of the controls are near their form
        const int MaxVisitedAncestors = 32;
        var form = _formElement!;
        var ancestor = node;
        for (var i = 0; i < MaxVisitedAncestors; i++)
        {
            if (ancestor is null || ReferenceEquals(ancestor, form))
                return ancestor is not null;

            ancestor = ancestor.ParentNode;
        }

        var version = form.NodeDocument.RemovalVersion;
        if (_formDescendants is null || !ReferenceEquals(_formDescendantsForm, form) || _formDescendantsVersion != version)
        {
            _formDescendants?.Clear();
            _formDescendants ??= new(ReferenceEqualityComparer.Instance);
            _formDescendantsForm = form;
            _formDescendantsVersion = version;
        }

        bool isInForm;
        ancestor = node;
        while (!_formDescendants.TryGetValue(ancestor, out isInForm))
        {
            if (ReferenceEquals(ancestor, form))
            {
                isInForm = true;
                break;
            }

            if (ancestor.ParentNode is not { } parent)
            {
                // The root of another tree can be inserted in the form, which removes no node
                if (ancestor is not Dom.Document)
                    return false;

                break;
            }

            ancestor = parent;
        }

        for (var current = node; !ReferenceEquals(current, ancestor); current = current.ParentNode!)
        {
            _formDescendants.Add(current, isInForm);
        }

        Debug.Assert(_formDescendants.Count > 256 || isInForm == form.Contains(node));
        return isInForm;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#insert-an-element-at-the-adjusted-insertion-location</summary>
    private void InsertElementAtAdjustedInsertionLocation(Element element, Node? insertionLocationParent = null)
    {
        if (GetSanitizerAction(element) != SanitizerElementAction.Keep)
        {
            InsertElementAt(element, GetAdjustedInsertionLocation(insertionLocationParent));
            return;
        }

        var (targetParent, referenceChild) = GetAdjustedInsertionLocation(insertionLocationParent);
        if (element.ParentNode is not null || WouldCreateCycle(element, targetParent) || (targetParent is Document document && document.DocumentElement is not null) || IsDisplaced(targetParent, referenceChild))
            return;

        // https://html.spec.whatwg.org/multipage/parsing.html#insert-an-element-at-the-adjusted-insertion-location: the parser
        // that is not created by the fragment parsing algorithm pushes an element queue around the insertion, so the
        // reactions (e.g. connectedCallback) run before the children are appended, also when document.write() runs the parser
        if ((ContextElement is null || IsStreaming) && CustomElementRegistry.HasDefinitions)
        {
            using var scope = CEReactionsScope.EnterAndPush();
            targetParent.InsertBeforeCore(element, referenceChild);
            return;
        }

        // The fragment parser creates the children of the root in its own document, and their insertion in the fragment adopts
        // them, which gives an element whose registry is null the global registry of the document. As in the browsers, the
        // element keeps the registry of its intended parent (custom-elements/registries/Element-innerHTML.html)
        if (ContextElement is not null && !ReferenceEquals(element.NodeDocument, targetParent.NodeDocument))
        {
            var registry = element.CustomElementRegistry;
            targetParent.InsertBeforeCore(element, referenceChild);
            if (registry is null && element.CustomElementRegistry is not null)
            {
                element.CustomElementRegistry = null;
            }

            return;
        }

        targetParent.InsertBeforeCore(element, referenceChild);
    }

    /// <summary>
    /// Whether the reference child of an insertion location is no longer a child of its parent (e.g. a script or a custom
    /// element reaction moved it while HTML is streamed), or the streaming parser is being aborted (an abort requested by a
    /// script or a custom element reaction that the parser runs): the node is not inserted (https://whatpr.org/html/12758/parsing.html#insert-a-character).
    /// </summary>
    private bool IsDisplaced(Node targetParent, Node? referenceChild) => (IsStreaming && _abortRequested) || (referenceChild is not null && !ReferenceEquals(referenceChild.ParentNode, targetParent));

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#insert-a-foreign-element</summary>
    private Element InsertForeignElement(HtmlTagToken token, string @namespace, bool onlyAddToElementStack)
    {
        var adjustedInsertionLocation = GetAppropriatePlaceForInsertingANode();
        var element = CreateElementForToken(token, @namespace, adjustedInsertionLocation.Parent);

        // The SVG script elements are prepared when the parser reaches their end tag, as the HTML script elements
        // (https://html.spec.whatwg.org/multipage/parsing.html#scriptTag): the scripts of the Fragment scripting mode are not
        // parser-inserted (except the streamed ones, until their end tag), and the scripts of the Inert scripting mode never run.
        if (element is SvgScriptElement svgScript)
        {
            if (ScriptingMode != ParserScriptingMode.Fragment || IsStreaming)
            {
                svgScript.Core.ParserDocument = _document;
                svgScript.Core.SourceTextPosition = _tokenizer.GetCurrentLineAndColumn();
                svgScript.Core.ForceAsync = false;
            }

            if (ScriptingMode == ParserScriptingMode.Inert)
            {
                svgScript.Core.AlreadyStarted = true;
            }

            BeginParsedScriptText(svgScript);
        }

        if (!onlyAddToElementStack)
        {
            // The element is pushed onto the stack of open elements once it is inserted: its insertion steps consider that it
            // is on the stack already (see IsOnStackOfOpenElements)
            _elementBeingInserted = element;
            InsertElementAtAdjustedInsertionLocation(element);
            _elementBeingInserted = null;
            _speculativeElementInserted?.Invoke(element);
        }

        PushOpenElement(element);
        return element;
    }

    private Element? _elementBeingInserted;

    // The script element whose content the parser is inserting, and the characters inserted in it (see TakeParsedScriptText)
    private Element? _parsedScript;
    private System.Text.StringBuilder? _parsedScriptText;

    private System.Text.StringBuilder ParsedScriptText => _parsedScriptText ??= new();

    /// <summary>
    /// Whether the element is on the stack of open elements, or is being inserted by the parser, which then pushes it onto the
    /// stack: a <c>link rel=expect</c> element waits until the element it expects is popped off the stack
    /// (https://html.spec.whatwg.org/multipage/links.html#process-internal-resource-link), so the start tag of the element
    /// must not unblock the rendering (the insertion steps of the specification run before the element is pushed).
    /// </summary>
    internal bool IsOnStackOfOpenElements(Element element) => ReferenceEquals(_elementBeingInserted, element) || (element.IsOnParserStack && _openElements.IndexOf(element) >= 0);

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#insert-an-html-element</summary>
    private Element InsertHtmlElement(HtmlTagToken token) => InsertForeignElement(token, Namespaces.Html, onlyAddToElementStack: false);

    private Element InsertHtmlElement(TagId tagId) => InsertHtmlElement(new HtmlTagToken(TagNames.GetName(tagId), tagId, [], selfClosing: false));

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#insert-a-character</summary>
    private void InsertCharacters(ReadOnlySpan<char> data)
    {
        if (data.IsEmpty)
            return;

        var (targetParent, referenceChild) = GetAdjustedInsertionLocation();
        // (the type tests are skipped for the elements, the usual parent and previous sibling: see Node.IsElement)
        if ((!targetParent.IsElement && targetParent is Document) || IsDisplaced(targetParent, referenceChild))
            return;

        if (_parsedScript is not null && ReferenceEquals(targetParent, _parsedScript))
        {
            ParsedScriptText.Append(data);
        }

        var previousSibling = referenceChild is not null ? referenceChild.PreviousSibling : targetParent.LastChild;
        if (previousSibling is { IsElement: false } and Text text)
        {
            AppendCharacters(text, data);

            // As for a change of the data by the DOM (https://dom.spec.whatwg.org/#concept-cd-replace): the child text content
            // change steps of the parent run (e.g. the style sheet of a style element, written by several document.write()
            // calls or streamed into an element that already has text, is updated), and the styles are invalidated
            targetParent.ChildTextContentChanged();
            text.NodeDocument.OnCharacterDataChangedForStyles(text);
            return;
        }

        targetParent.InsertBeforeCore(new Text(targetParent.NodeDocument, _tokenizer.NameTable.GetText(data)), referenceChild);
    }

    // The text node to which the last characters were appended, and the text nodes whose data is buffered (see
    // CharacterData.AppendParsedData): their data is a string when the parser stops
    private Text? _lastAppendedText;
    private List<Text>? _bufferedTexts;

    /// <summary>
    /// Appends characters to a text node. The first characters appended to a text node are concatenated to its data, as most
    /// text nodes are created by a single character token; the next ones are buffered, so that a text node to which many
    /// character tokens are appended (e.g. text interleaved with ignored tags or NULL characters) is built in linear time.
    /// </summary>
    private void AppendCharacters(Text text, ReadOnlySpan<char> data)
    {
        if (IsStreaming && text.NodeDocument.HasMutationObservers)
        {
            MutationObserver.QueueMutationRecord("characterData", text, null, null, text.Data, [], [], null, null);
        }

        if (!ReferenceEquals(text, _lastAppendedText))
        {
            _lastAppendedText = text;
            text.SetDataCore(string.Concat(text.Data, data));
            return;
        }

        if (text.AppendParsedData(data))
        {
            (_bufferedTexts ??= []).Add(text);
        }
    }

    /// <summary>
    /// Copies the buffered characters to the data of the text nodes (see <see cref="AppendCharacters"/>). When the parser waits
    /// for more characters, the buffer of the last text node is kept: copying a long text for each chunk of a document, or for
    /// each call of <c>document.write()</c>, is quadratic. The characters are copied when the data is read.
    /// </summary>
    private void FlushBufferedTexts()
    {
        if (_bufferedTexts is not { Count: > 0 } texts)
            return;

        var keepLast = !_stopped && !_abortRequested && ReferenceEquals(texts[^1], _lastAppendedText);
        for (var i = 0; i < texts.Count - (keepLast ? 1 : 0); i++)
        {
            texts[i].FlushParsedData();
        }

        texts.RemoveRange(0, keepLast ? texts.Count - 1 : texts.Count);
    }

    /// <summary>Starts recording the characters that the parser inserts in a script element (see <see cref="TakeParsedScriptText"/>).</summary>
    private void BeginParsedScriptText(Element script)
    {
        _parsedScript = script;
        ParsedScriptText.Clear();
    }

    /// <summary>
    /// The script text set by the parser at the end tag of a script element
    /// (https://w3c.github.io/trusted-types/dist/spec/#setting-slot-values-from-parser): the characters that the parser
    /// inserted in it, so that a change of its children by the DOM while it is parsed (which the specification does not
    /// account for) does not make the modified text trusted: the text then differs from its child text content.
    /// </summary>
    private string TakeParsedScriptText(Element script)
    {
        if (!ReferenceEquals(script, _parsedScript))
            return script.GetChildTextContent();

        _parsedScript = null;

        // Usually, the characters are the data of the only child of the script: the string is not copied
        var text = script.FirstChild is Text { NextSibling: null } child && ParsedScriptText.Equals(child.Data) ? child.Data : ParsedScriptText.ToString();
        ParsedScriptText.Clear();
        return text;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#insert-a-comment</summary>
    private void InsertComment(string data, Node? insertionLocationParent = null)
    {
        if (Sanitizer is { KeepsComments: false })
            return;

        var (targetParent, referenceChild) = GetAdjustedInsertionLocation(insertionLocationParent);
        if (IsDisplaced(targetParent, referenceChild))
            return;

        targetParent.InsertBeforeCore(new Comment(targetParent.NodeDocument, data), referenceChild);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#insert-a-processing-instruction</summary>
    private void InsertProcessingInstruction(string target, string data, Node? insertionLocationParent = null)
    {
        if (Sanitizer is not null && !Sanitizer.KeepsProcessingInstruction(target))
            return;

        var (targetParent, referenceChild) = GetAdjustedInsertionLocation(insertionLocationParent);
        if (IsDisplaced(targetParent, referenceChild))
            return;

        targetParent.InsertBeforeCore(new ProcessingInstruction(targetParent.NodeDocument, target, data, validate: false), referenceChild);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // List of active formatting elements
    // ----------------------------------------------------------------------------------------------------------------

    private void InsertMarker() => _activeFormatting.AddMarker();

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#push-onto-the-list-of-active-formatting-elements</summary>
    private void PushActiveFormattingElement(Element element, HtmlTagToken token)
    {
        token.Retained = true;
        if (_activeFormatting.HasFewerThan(3, element, token))
        {
            _activeFormatting.Add(element, token);
            return;
        }

        var count = 0;
        var earliest = -1;
        for (var i = _activeFormatting.Count - 1; i >= 0 && count < 3; i--)
        {
            var entry = _activeFormatting[i];
            if (entry.IsMarker)
                break;

            if (entry.Element!.LocalName == element.LocalName && ReferenceEquals(entry.Element.NamespaceUri, element.NamespaceUri) && HaveSameAttributes(entry.Token!, token))
            {
                count++;
                earliest = i;
            }
        }

        if (count >= 3)
        {
            _activeFormatting.RemoveAt(earliest);
        }

        _activeFormatting.Add(element, token);
    }

    // The Noah's Ark clause compares the new element with each entry of the list up to the last marker: the entries are
    // rejected by the number of attributes or by their hash code, and the attributes are not compared pairwise (quadratic
    // in their number)
    internal static bool HaveSameAttributes(HtmlTagToken a, HtmlTagToken b)
    {
        var attributes = a.Attributes;
        var others = b.Attributes;
        if (attributes.Length != others.Length || a.GetAttributeSetHashCode() != b.GetAttributeSetHashCode())
            return false;

        // The attributes of identical tags are usually in the same order
        var start = 0;
        while (start < attributes.Length && IsSameAttribute(attributes[start], others[start]))
        {
            start++;
        }

        attributes = attributes[start..];
        others = others[start..];
        if (attributes.Length <= 16)
        {
            foreach (ref var attribute in attributes)
            {
                var found = false;
                foreach (ref var other in others)
                {
                    if (IsSameAttribute(attribute, other))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                    return false;
            }

            return true;
        }

        // The tokenizer removes the duplicate attributes: the names are unique in each token
        var values = new Dictionary<(string LocalName, string? Namespace), string>(others.Length);
        foreach (ref var other in others)
        {
            values.TryAdd((other.LocalName, other.Namespace), other.Value);
        }

        foreach (ref var attribute in attributes)
        {
            if (!values.TryGetValue((attribute.LocalName, attribute.Namespace), out var value) || attribute.Value != value)
                return false;
        }

        return true;

        static bool IsSameAttribute(in HtmlTokenAttribute attribute, in HtmlTokenAttribute other) => attribute.LocalName == other.LocalName && attribute.Namespace == other.Namespace && attribute.Value == other.Value;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#reconstruct-the-active-formatting-elements</summary>
    private void ReconstructActiveFormattingElements()
    {
        if (_activeFormatting.Count == 0)
            return;

        var last = _activeFormatting[^1];
        if (last.IsMarker || last.Element!.IsOnParserStack)
            return;

        var entryIndex = _activeFormatting.Count - 1;

        // Rewind
        while (entryIndex > 0)
        {
            var previous = _activeFormatting[entryIndex - 1];
            if (previous.IsMarker || previous.Element!.IsOnParserStack)
                break;

            entryIndex--;
        }

        // Advance and create
        for (; entryIndex < _activeFormatting.Count; entryIndex++)
        {
            var token = _activeFormatting[entryIndex].Token!;
            var newElement = InsertHtmlElement(token);
            _activeFormatting.Replace(entryIndex, newElement);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#clear-the-list-of-active-formatting-elements-up-to-the-last-marker</summary>
    private void ClearActiveFormattingElementsUpToLastMarker() => _activeFormatting.ClearUpToLastMarker();

    // ----------------------------------------------------------------------------------------------------------------
    // Insertion mode
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#reset-the-insertion-mode-appropriately</summary>
    private void ResetInsertionModeAppropriately()
    {
        // The other elements do not change the insertion mode, except the first one, which can be the context element
        var last = false;
        for (var i = Math.Max(_openElements.GetLastInsertionMode(), 0); i >= 0; i--)
        {
            var node = _openElements[i];
            if (i == 0)
            {
                last = true;
                if (ContextElement is not null)
                {
                    node = ContextElement;
                }
            }

            if (node.IsHtmlNamespace)
            {
                switch (node.TagId)
                {
                    case TagId.Td or TagId.Th when !last:
                        _mode = InsertionMode.InCell;
                        return;
                    case TagId.Tr:
                        _mode = InsertionMode.InRow;
                        return;
                    case TagId.Tbody or TagId.Thead or TagId.Tfoot:
                        _mode = InsertionMode.InTableBody;
                        return;
                    case TagId.Caption:
                        _mode = InsertionMode.InCaption;
                        return;
                    case TagId.Colgroup:
                        _mode = InsertionMode.InColumnGroup;
                        return;
                    case TagId.Table:
                        _mode = InsertionMode.InTable;
                        return;
                    case TagId.Template:
                        _mode = _templateModes[^1];
                        return;
                    case TagId.Head when !last:
                        _mode = InsertionMode.InHead;
                        return;
                    case TagId.Body:
                        _mode = InsertionMode.InBody;
                        return;
                    case TagId.Frameset:
                        _mode = InsertionMode.InFrameset;
                        return;
                    case TagId.Html:
                        _mode = _headElement is null ? InsertionMode.BeforeHead : InsertionMode.AfterHead;
                        return;
                }
            }

            if (last)
            {
                _mode = InsertionMode.InBody;
                return;
            }
        }
    }
}
