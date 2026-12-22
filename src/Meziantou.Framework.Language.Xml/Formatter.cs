using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using Green = Meziantou.Framework.Language.Xml.Syntax.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Xml;

/// <summary>
/// Formats XML syntax trees/documents using <see cref="XmlFormattingOptions"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each element whose content is only elements, comments and processing instructions gets each child on its own line,
/// indented one level deeper. Text is never changed: an element that contains text or CDATA, its descendants, and
/// elements under <c>xml:space="preserve"</c> keep their whitespace.
/// </para>
/// <para>
/// Tags are written with double quotes and a single space between attributes, and line breaks as <c>\n</c>, which is what
/// an XML processor reads them as. Everything else stays as it was written: names and prefixes, character and entity
/// references, the XML declaration, and the document type declaration.
/// </para>
/// <para>
/// A document that has a diagnostic is returned as it is, as its layout cannot be told from its content.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs" ref:region="Formatter_Format" ref:dedent="true">
/// var tree = XmlSyntaxTree.ParseText("&lt;root&gt;&lt;item/&gt;&lt;/root&gt;");
/// var formatted = Formatter.Format(tree);
/// Assert.Equal("&lt;root&gt;\n  &lt;item /&gt;\n&lt;/root&gt;", formatted.ToFullString());
/// </code>
/// </example>
public static class Formatter
{
    private static readonly GreenNode Space = Green.SyntaxFactory.Trivia(SyntaxKind.WhitespaceTrivia, " ");

    /// <summary>Marks the text nodes that hold the line breaks and the indentation this formatter wrote, so a later pass can find them again.</summary>
    public static SyntaxAnnotation Annotation { get; } = new("Formatter");

    /// <summary>Returns the document of <paramref name="syntaxTree"/> laid out with the default options, or the same document when it has a diagnostic.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="syntaxTree"/> is <see langword="null"/>.</exception>
    public static XmlDocumentSyntax Format(XmlSyntaxTree syntaxTree)
    {
        ArgumentNullException.ThrowIfNull(syntaxTree);
        return Format(syntaxTree.GetRoot(), XmlFormattingOptions.Default);
    }

    /// <summary>Returns <paramref name="document"/> laid out with the default options, or <paramref name="document"/> itself when it has a diagnostic.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public static XmlDocumentSyntax Format(XmlDocumentSyntax document)
    {
        return Format(document, XmlFormattingOptions.Default);
    }

    /// <summary>Returns <paramref name="document"/> laid out with <paramref name="options"/>, or <paramref name="document"/> itself when it has a diagnostic.</summary>
    /// <remarks>
    /// The annotations of the nodes and tokens are kept. An edited document whose nodes are not those its text reads as, such
    /// as one with two text nodes in a row, is read again first, and loses them.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public static XmlDocumentSyntax Format(XmlDocumentSyntax document, XmlFormattingOptions? options)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= XmlFormattingOptions.Default;

        var source = GetFormattableDocument(document);
        if (source is null)
            return document;

        var formatted = new DocumentFormatter(options, source).Format();

        return XmlSyntaxTree.Create(formatted).GetRoot();
    }

    /// <summary>
    /// Returns the document to format, whose nodes are those its text reads as, or <see langword="null"/> when that text is malformed.
    /// </summary>
    private static Green.XmlDocumentSyntax? GetFormattableDocument(XmlDocumentSyntax document)
    {
        var green = (Green.XmlDocumentSyntax)document.Green;

        // The root of a tree is always what the parser read from its text. An edited document can hold anything.
        if (document.SyntaxTree is XmlSyntaxTree)
            return green.ContainsDiagnostics ? null : green;

        var text = document.ToFullString();
        var parsed = new Green.LanguageParser(SourceText.From(text)).ParseDocument();
        if (parsed.ContainsDiagnostics)
            return null;

        return !green.ContainsDiagnostics && green.IsEquivalentTo(parsed) ? green : parsed;
    }

    private sealed class DocumentFormatter
    {
        private readonly XmlFormattingOptions _options;
        private readonly Green.XmlDocumentSyntax _document;
        private readonly GreenNode? _equalsTrivia;
        private readonly List<string> _indentations = [string.Empty];
        private readonly Dictionary<int, GreenNode?> _lineBreaks = [];
        private readonly Dictionary<int, GreenNode?> _attributeTrivia = [];

        /// <summary>The position of each line break of the source, when the elements written on a single line have to be found.</summary>
        private readonly List<int>? _lineBreakPositions;

        public DocumentFormatter(XmlFormattingOptions options, Green.XmlDocumentSyntax document)
        {
            _options = options;
            _document = document;
            _equalsTrivia = options.SpaceAroundEquals ? Space : null;
            if (options.PreserveSingleLineElements)
            {
                _lineBreakPositions = GetLineBreakPositions(document.ToFullString());
            }
        }

        public Green.XmlDocumentSyntax Format()
        {
            var nodes = _document.GetSlot(0);
            var count = XmlLayout.GetCount(nodes);
            var content = new List<GreenNode?>((count * 2) + 1);
            var isFirst = true;
            var endsWithLineBreak = false;
            var position = 0;
            for (var i = 0; i < count; i++)
            {
                var node = XmlLayout.GetItem(nodes, i);
                if (IsKind(node, SyntaxKind.XmlText))
                {
                    // Only whitespace can stand there, and a byte order mark before anything else
                    var text = XmlLayout.GetText(node, 0);
                    if (text is ['\uFEFF', ..])
                    {
                        content.Add(new Green.XmlTextSyntax(Green.SyntaxFactory.Token(leading: null, SyntaxKind.TextToken, "\uFEFF")));
                    }

                    endsWithLineBreak = i == count - 1 && text.AsSpan().ContainsAny('\r', '\n');
                }
                else
                {
                    if (!isFirst)
                    {
                        content.Add(GetLineBreak(depth: 0));
                    }

                    isFirst = false;
                    content.Add(FormatNode(node, position));
                }

                position += node.FullWidth;
            }

            if (endsWithLineBreak)
            {
                content.Add(GetLineBreak(depth: 0));
            }

            return WithAnnotationsOf(_document, new Green.XmlDocumentSyntax(Green.SyntaxFactory.List(CollectionsMarshal.AsSpan(content)), _document.GetRequiredSlot(1)));
        }

        /// <summary>Formats a top-level node and everything below it.</summary>
        private GreenNode FormatNode(GreenNode root, int position)
        {
            if (!IsKind(root, SyntaxKind.XmlElement))
                return FormatLeaf(root, depth: 0);

            // A stack rather than recursion, so a deep document cannot overflow the call stack.
            var pending = new Stack<ElementFrame>();
            var frame = CreateFrame(root, position, depth: 0);
            while (true)
            {
                if (frame.NextChild < frame.ChildCount)
                {
                    var child = XmlLayout.GetItem(frame.Source.GetSlot(1), frame.NextChild);
                    var childPosition = frame.NextChildPosition;
                    frame.NextChild++;
                    frame.NextChildPosition += child.FullWidth;

                    if (frame.IsLaidOut)
                    {
                        if (IsKind(child, SyntaxKind.XmlText))
                            continue;

                        frame.Content.Add(GetLineBreak(frame.Depth + 1));
                    }

                    var childDepth = frame.IsLaidOut ? frame.Depth + 1 : NotLaidOut;
                    if (IsKind(child, SyntaxKind.XmlElement))
                    {
                        pending.Push(frame);
                        frame = CreateFrame(child, childPosition, childDepth);
                    }
                    else
                    {
                        frame.Content.Add(FormatLeaf(child, childDepth));
                    }

                    continue;
                }

                if (frame.IsLaidOut)
                {
                    frame.Content.Add(GetLineBreak(frame.Depth));
                }

                var element = WithAnnotationsOf(frame.Source, new Green.XmlElementSyntax(
                    frame.StartTag,
                    Green.SyntaxFactory.List(CollectionsMarshal.AsSpan(frame.Content)),
                    FormatEndTag(frame.Source.GetRequiredSlot(2))));
                if (!pending.TryPop(out var parent))
                    return element;

                parent.Content.Add(element);
                frame = parent;
            }
        }

        private ElementFrame CreateFrame(GreenNode element, int position, int depth)
        {
            var startTag = element.GetRequiredSlot(0);
            var canLayOut = depth != NotLaidOut && depth < _options.MaxDepth && !IsSingleLine(position, element.FullWidth);

            return new ElementFrame
            {
                Source = element,
                StartTag = FormatTag(startTag, canLayOut ? depth : NotLaidOut),
                Depth = depth,
                IsLaidOut = canLayOut && XmlLayout.HasLayoutWhitespace(element),
                ChildCount = XmlLayout.GetCount(element.GetSlot(1)),
                NextChildPosition = position + startTag.FullWidth,
            };
        }

        private GreenNode FormatLeaf(GreenNode node, int depth)
        {
            switch ((SyntaxKind)node.RawKind)
            {
                case SyntaxKind.XmlEmptyElement:
                    return FormatTag(node, depth < _options.MaxDepth ? depth : NotLaidOut);

                case SyntaxKind.XmlDeclaration:
                    var attributes = FormatAttributes(node.GetSlot(1), Space, equalsTrivia: null);
                    return WithAnnotationsOf(node, new Green.XmlDeclarationSyntax(WithTrivia(node.GetSlot(0), leading: null), attributes, WithTrivia(node.GetSlot(2), leading: null)));

                case SyntaxKind.XmlProcessingInstruction:
                    var data = node.GetRequiredSlot(2);
                    return WithAnnotationsOf(node, new Green.XmlProcessingInstructionSyntax(
                        WithTrivia(node.GetSlot(0), leading: null),
                        WithTrivia(node.GetSlot(1), leading: null),
                        WithTrivia(NormalizeLineBreaks(data), leading: data.Width == 0 ? null : Space),
                        WithTrivia(node.GetSlot(3), leading: null)));

                case SyntaxKind.XmlText:
                    return WithAnnotationsOf(node, new Green.XmlTextSyntax(NormalizeLineBreaks(node.GetRequiredSlot(0))));

                case SyntaxKind.XmlComment:
                    return WithAnnotationsOf(node, new Green.XmlCommentSyntax(node.GetRequiredSlot(0), NormalizeLineBreaks(node.GetRequiredSlot(1)), node.GetRequiredSlot(2)));

                case SyntaxKind.XmlCDataSection:
                    return WithAnnotationsOf(node, new Green.XmlCDataSectionSyntax(node.GetRequiredSlot(0), NormalizeLineBreaks(node.GetRequiredSlot(1)), node.GetRequiredSlot(2)));

                case SyntaxKind.XmlDocumentType:
                    return WithAnnotationsOf(node, new Green.XmlDocumentTypeSyntax(
                        NormalizeLineBreaks(node.GetRequiredSlot(0)),
                        NormalizeLineBreaks(node.GetRequiredSlot(1)),
                        NormalizeLineBreaks(node.GetRequiredSlot(2)),
                        NormalizeLineBreaks(node.GetRequiredSlot(3))));

                default:
                    return node;
            }
        }

        /// <summary>Formats a start tag or a self-closing tag.</summary>
        /// <param name="tag">The tag, both kinds of which hold the same four parts.</param>
        /// <param name="depth">The depth of the element when its attributes may go on their own line, or <see cref="NotLaidOut"/>.</param>
        private GreenNode FormatTag(GreenNode tag, int depth)
        {
            var lessThanToken = WithTrivia(tag.GetSlot(0), leading: null);
            var nameToken = WithTrivia(tag.GetSlot(1), leading: null);
            var isWrapped = _options.AttributeWrapping && depth != NotLaidOut && XmlLayout.GetCount(tag.GetSlot(2)) > 1;
            var attributes = FormatAttributes(tag.GetSlot(2), isWrapped ? GetAttributeTrivia(depth + 1) : Space, _equalsTrivia);
            if (IsKind(tag, SyntaxKind.XmlElementStartTag))
                return WithAnnotationsOf(tag, new Green.XmlElementStartTagSyntax(lessThanToken, nameToken, attributes, WithTrivia(tag.GetSlot(3), leading: null)));

            var slashGreaterThanToken = WithTrivia(tag.GetSlot(3), _options.SpaceBeforeSelfClosingSlash ? Space : null);

            return WithAnnotationsOf(tag, new Green.XmlEmptyElementSyntax(lessThanToken, nameToken, attributes, slashGreaterThanToken));
        }

        private static Green.XmlElementEndTagSyntax FormatEndTag(GreenNode tag)
        {
            return WithAnnotationsOf(tag, new Green.XmlElementEndTagSyntax(
                WithTrivia(tag.GetSlot(0), leading: null),
                WithTrivia(tag.GetSlot(1), leading: null),
                skippedTokens: null,
                WithTrivia(tag.GetSlot(3), leading: null)));
        }

        private static GreenNode? FormatAttributes(GreenNode? attributes, GreenNode? leading, GreenNode? equalsTrivia)
        {
            var count = XmlLayout.GetCount(attributes);
            if (count == 0)
                return null;

            var result = new GreenNode?[count];
            for (var i = 0; i < count; i++)
            {
                var attribute = XmlLayout.GetItem(attributes, i);
                result[i] = WithAnnotationsOf(attribute, new Green.XmlAttributeSyntax(
                    WithTrivia(attribute.GetSlot(0), leading),
                    WithTrivia(attribute.GetSlot(1), equalsTrivia),
                    FormatQuote(attribute.GetRequiredSlot(2), equalsTrivia),
                    FormatAttributeValue(attribute.GetRequiredSlot(3)),
                    FormatQuote(attribute.GetRequiredSlot(4), leading: null)));
            }

            return Green.SyntaxFactory.List(result);
        }

        private static GreenToken FormatQuote(GreenNode quote, GreenNode? leading)
        {
            var token = IsKind(quote, SyntaxKind.DoubleQuoteToken) ? quote : WithAnnotationsOf(quote, Green.SyntaxFactory.Token(SyntaxKind.DoubleQuoteToken));

            return WithTrivia(token, leading);
        }

        /// <summary>Returns the value as it was written, with a double quote escaped as double quotes surround it.</summary>
        private static GreenToken FormatAttributeValue(GreenNode value)
        {
            var token = NormalizeLineBreaks(value);
            if (token.Text.Contains('"', StringComparison.Ordinal))
            {
                var text = token.Text.Replace("\"", "&quot;", StringComparison.Ordinal);
                token = WithAnnotationsOf(token, Green.SyntaxFactory.TokenWithValue(leading: null, SyntaxKind.AttributeValueToken, text, token.ValueText));
            }

            return WithTrivia(token, leading: null);
        }

        private GreenNode? GetLineBreak(int depth)
        {
            if (!_lineBreaks.TryGetValue(depth, out var result))
            {
                var text = _options.NewLine + GetIndentation(depth);
                if (text.Length > 0)
                {
                    result = new Green.XmlTextSyntax(CreateTextToken(text)).WithAdditionalAnnotations(Annotation);
                }

                _lineBreaks.Add(depth, result);
            }

            return result;
        }

        private GreenNode? GetAttributeTrivia(int depth)
        {
            if (!_attributeTrivia.TryGetValue(depth, out var result))
            {
                // Something has to separate the attributes, even when neither the line break nor the indentation is written
                result = Green.SyntaxFactory.WhitespaceTrivia(_options.NewLine + GetIndentation(depth)) ?? Space;
                _attributeTrivia.Add(depth, result);
            }

            return result;
        }

        private string GetIndentation(int depth)
        {
            while (_indentations.Count <= depth)
            {
                _indentations.Add(_options.UseTabs
                    ? new string('\t', _indentations.Count)
                    : new string(' ', Math.Max(0, _options.IndentationSize) * _indentations.Count));
            }

            return _indentations[depth];
        }

        private bool IsSingleLine(int position, int length)
        {
            if (_lineBreakPositions is null)
                return false;

            var index = _lineBreakPositions.BinarySearch(position);
            if (index < 0)
            {
                index = ~index;
            }

            return index == _lineBreakPositions.Count || _lineBreakPositions[index] >= position + length;
        }

        private static List<int> GetLineBreakPositions(string text)
        {
            var result = new List<int>();
            var position = 0;
            while (true)
            {
                var offset = text.AsSpan(position).IndexOfAny('\r', '\n');
                if (offset < 0)
                    return result;

                result.Add(position + offset);
                position += offset + 1;
            }
        }

        private static GreenToken CreateTextToken(string text)
            => Green.SyntaxFactory.TokenWithValue(leading: null, SyntaxKind.TextToken, text, Green.CharacterData.NormalizeLineBreaks(text));

        /// <summary>Returns a token with its line breaks written as an XML processor reads them (XML 1.0, section 2.11), which leaves its value as it is.</summary>
        private static GreenToken NormalizeLineBreaks(GreenNode node)
        {
            var token = (GreenToken)node;
            var leading = token.LeadingTrivia;
            if (leading is not null && leading.ToFullString() is var trivia && trivia.Contains('\r', StringComparison.Ordinal))
            {
                token = token.WithTrivia(Green.SyntaxFactory.WhitespaceTrivia(Green.CharacterData.NormalizeLineBreaks(trivia)), trailingTrivia: null);
            }

            if (!token.Text.Contains('\r', StringComparison.Ordinal))
                return token;

            var text = Green.CharacterData.NormalizeLineBreaks(token.Text);
            var kind = (SyntaxKind)token.RawKind;
            var result = kind is SyntaxKind.TextToken or SyntaxKind.AttributeValueToken
                ? Green.SyntaxFactory.TokenWithValue(token.LeadingTrivia, kind, text, token.ValueText)
                : Green.SyntaxFactory.Token(token.LeadingTrivia, kind, text);

            return WithAnnotationsOf(token, result);
        }

        private static GreenToken WithTrivia(GreenNode? node, GreenNode? leading)
        {
            var token = (GreenToken)node!;
            if (ReferenceEquals(token.LeadingTrivia, leading) && token.TrailingTrivia is null)
                return token;

            return token.WithTrivia(leading, trailingTrivia: null);
        }

        private static TNode WithAnnotationsOf<TNode>(GreenNode source, TNode node)
            where TNode : GreenNode
        {
            var annotations = source.GetAnnotations();

            return annotations.Length == 0 ? node : (TNode)node.SetAnnotations(annotations);
        }

        private static bool IsKind(GreenNode node, SyntaxKind kind) => node.RawKind == (int)kind;
    }

    /// <summary>The depth of an element whose whitespace is part of the content of one of its ancestors.</summary>
    private const int NotLaidOut = -1;

    /// <summary>An element whose content is being formatted.</summary>
    private sealed class ElementFrame
    {
        public required GreenNode Source { get; init; }

        public required GreenNode StartTag { get; init; }

        /// <summary>Gets the indentation level of the element, which is its depth minus one, or <see cref="NotLaidOut"/>.</summary>
        public required int Depth { get; init; }

        /// <summary>Gets a value indicating whether each child goes on its own line.</summary>
        public required bool IsLaidOut { get; init; }

        public required int ChildCount { get; init; }

        public int NextChild { get; set; }

        /// <summary>Gets or sets the position of the next child in the source.</summary>
        public required int NextChildPosition { get; set; }

        public List<GreenNode?> Content { get; } = [];
    }
}
