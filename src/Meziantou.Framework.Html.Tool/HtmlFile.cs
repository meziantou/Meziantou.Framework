using Meziantou.Framework.WebPlatform;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Encodings;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Html.Parsing;

namespace Meziantou.Framework.Html.Tool;

/// <summary>The content of an HTML file: a document, or a fragment.</summary>
internal sealed class HtmlFile
{
    private readonly HtmlFileFormatter _formatter;

    // The error of a fragment that the parser cannot read without a loss, or null
    private readonly HtmlParseError? _ignoredContentError;

    // Whether the source starts as an XML declaration
    private readonly bool _startsWithXmlDeclaration;

    private HtmlFile(Node root, HtmlFileEncoding encoding, HtmlFileFormatter formatter, HtmlParseError? ignoredContentError, bool startsWithXmlDeclaration)
    {
        Root = root;
        Encoding = encoding;
        _formatter = formatter;
        _ignoredContentError = ignoredContentError;
        _startsWithXmlDeclaration = startsWithXmlDeclaration;
    }

    /// <summary>The document, or the document fragment.</summary>
    public Node Root { get; }

    public HtmlFileEncoding Encoding { get; }

    public static HtmlFile Parse(ReadOnlySpan<byte> bytes)
    {
        var document = new HtmlDocumentParser().Parse(bytes);
        var encoding = new HtmlFileEncoding(document.Encoding, hasByteOrderMark: WebEncodingRegistry.SniffBom(bytes, out _) > 0);
        var text = encoding.Decode(bytes);
        Node root = document;
        HtmlParseError? ignoredContentError = null;
        if (!HasDocumentMarkup(text, out var hasEmptySystemId))
        {
            // The parser ignores what follows a col element at the top level of a template
            var parser = new HtmlDocumentParser(new HtmlParserOptions
            {
                ParseErrorHandler = error =>
                {
                    if (error.Code is "unexpected-token-in-column-group")
                    {
                        ignoredContentError ??= error;
                    }
                },
            });

            // The file does not contain the markup of a whole document, so it is parsed as a fragment to not add the missing html,
            // head, and body elements. The parser accepts the parts of a table, such as a row, at the top level of a template.
            var context = HtmlDocumentParser.ParseDocument("").CreateElement("template");
            root = parser.ParseFragment(text, context);
        }

        // The parser reads the XML declaration of an XHTML page as a comment, like the comment that contains the same text
        var startsWithXmlDeclaration = StartsWithXmlDeclaration(text);
        var xmlDeclaration = startsWithXmlDeclaration && text.Contains('>', StringComparison.Ordinal) ? root.FirstChild as Comment : null;
        return new HtmlFile(root, encoding, new HtmlFileFormatter(encoding, xmlDeclaration, hasEmptySystemId), ignoredContentError, startsWithXmlDeclaration);
    }

    /// <summary>Returns the bytes of the file.</summary>
    /// <exception cref="HtmlToolException">The encoding of the file cannot represent a character, or the parser ignored a part of the file.</exception>
    public byte[] ToBytes()
    {
        if (_ignoredContentError is { } error)
            throw new HtmlToolException(string.Create(CultureInfo.InvariantCulture, $"The content at line {error.Line}, column {error.Column} would be removed: the HTML parser ignores the content that follows a col element which is not in a table"));

        var content = _formatter.Format(Root);
        if (!_startsWithXmlDeclaration && StartsWithXmlDeclaration(content))
        {
            // The parser ignored what precedes a processing instruction such as <?xmlfoo?>, which must not become the declaration of
            // the encoding of the file
            content = "\n" + content;
        }

        return Encoding.Encode(content);
    }

    /// <summary>
    /// Returns whether the browsers search the encoding of the file in its first markup. They only compare the first characters, so
    /// it can also be a processing instruction whose name starts with <c>xml</c>.
    /// </summary>
    private static bool StartsWithXmlDeclaration(string text) => text.StartsWith("<?xml", StringComparison.Ordinal);

    public IEnumerable<Node> SelectNodes(XPathExpression expression)
    {
        var result = expression.Evaluate(Root, XPathResult.OrderedNodeSnapshotType);
        for (var i = 0u; i < result.SnapshotLength; i++)
        {
            yield return result.SnapshotItem(i)!;
        }
    }

    /// <summary>Returns whether the text has a doctype, or a html, head or body tag, outside of the comments and of the raw text elements.</summary>
    /// <param name="text">The text of the file.</param>
    /// <param name="hasEmptySystemId">Whether the doctype has a system identifier that is empty. The DOM does not distinguish it from a missing one.</param>
    internal static bool HasDocumentMarkup(string text, out bool hasEmptySystemId)
    {
        hasEmptySystemId = false;
        var tokenizer = new HtmlTokenizer(text, errorHandler: null, new NameTable());
        var foreignElementDepth = 0;
        while (true)
        {
            switch (tokenizer.NextToken())
            {
                case HtmlTokenType.EndOfFile:
                    return false;

                case HtmlTokenType.Doctype:
                    hasEmptySystemId = tokenizer.DoctypeSystemId is "";
                    return true;

                case HtmlTokenType.StartTag:
                    var tag = tokenizer.Tag!;
                    if (tag.TagId is TagId.Html or TagId.Head or TagId.Body)
                        return true;

                    // A self-closing tag has no content in SVG and in MathML. In HTML, its slash is ignored.
                    var isForeignElement = tag.TagId is TagId.Svg or TagId.Math;
                    if (tag.SelfClosing && (isForeignElement || foreignElementDepth > 0))
                        break;

                    if (isForeignElement)
                    {
                        foreignElementDepth++;
                    }

                    // The state that the tree builder sets for the content of the element
                    tokenizer.State = tag.TagId switch
                    {
                        TagId.Title or TagId.Textarea => TokenizerState.Rcdata,
                        TagId.Style or TagId.Xmp or TagId.Iframe or TagId.Noembed or TagId.Noframes => TokenizerState.Rawtext,
                        TagId.Script => TokenizerState.ScriptData,
                        TagId.Plaintext => TokenizerState.Plaintext,
                        _ => tokenizer.State,
                    };
                    break;

                case HtmlTokenType.EndTag when tokenizer.Tag!.TagId is TagId.Svg or TagId.Math && foreignElementDepth > 0:
                    foreignElementDepth--;
                    break;
            }
        }
    }
}
