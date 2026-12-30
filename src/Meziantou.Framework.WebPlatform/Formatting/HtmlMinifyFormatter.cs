using System.Collections.Frozen;

namespace Meziantou.Framework.WebPlatform.Formatting;

/// <summary>
/// Writes a minified HTML markup: the comments, the collapsible whitespace, the optional tags and the unneeded attribute
/// quotes are removed, and only the characters that must be escaped are escaped. The document is not modified.
/// </summary>
/// <remarks>
/// <para>
/// Only the HTML is minified: the content of the <c>script</c> elements is written as is, and so are the content of the
/// <c>style</c> elements and the value of the <c>style</c> attributes, unless <see cref="HtmlFormatter.StyleElementFormatter"/>
/// or <see cref="HtmlFormatter.StyleAttributeFormatter"/> is set (e.g. to a <see cref="CssMinifyFormatter"/>), and the SVG
/// content, unless <see cref="SvgElementFormatter"/> is set.
/// </para>
/// <para>
/// The whitespace that is removed is determined from the computed styles of the elements (<c>display</c>,
/// <c>white-space-collapse</c> and the <c>content</c> of the <c>::before</c> and <c>::after</c> pseudo-elements), computed
/// from the user agent style sheet and the style sheets of the document. Every media query is considered to match, so the
/// whitespace that is significant in any environment (screen size, print, color scheme...) is kept.
/// </para>
/// </remarks>
public sealed partial class HtmlMinifyFormatter : HtmlFormatter
{
    private readonly FrozenSet<string> _preservedStartTags = FrozenSet<string>.Empty.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the comments are removed, but the ones of a <c>noscript</c> element that contain <c>&lt;/noscript</c>: they end
    /// the element when scripting is enabled. The default is true.
    /// </summary>
    public bool RemoveComments { get; init; } = true;

    /// <summary>
    /// Whether the collapsible whitespace is collapsed: a sequence of ASCII whitespace is replaced by a single space, and
    /// the spaces that are not rendered (at the start or the end of a line, or following another space) are removed. The
    /// text whose whitespace is preserved (e.g. in <c>pre</c> or <c>textarea</c>) is not modified, and the whitespace of
    /// the <c>class</c> attributes is collapsed. The default is true.
    /// </summary>
    public bool CollapseWhitespace { get; init; } = true;

    /// <summary>
    /// Whether the spaces and tabs at the end of the lines of the preformatted text (<c>white-space-collapse: preserve</c>,
    /// e.g. in <c>pre</c>) are removed, as well as the trailing whitespace of the preformatted elements. The default is true.
    /// </summary>
    public bool TrimTrailingWhitespaceInPreformattedText { get; init; } = true;

    /// <summary>
    /// Whether the start and end tags that can be omitted without changing the document are omitted
    /// (https://html.spec.whatwg.org/multipage/syntax.html#optional-tags). The default is true.
    /// </summary>
    public bool OmitOptionalTags { get; init; } = true;

    /// <summary>
    /// The local names of the HTML elements whose start tag is always written, even when it can be omitted (e.g. <c>html</c>
    /// and <c>head</c>, for the tools that expect them). The names are compared ASCII case-insensitively. Empty by default.
    /// </summary>
    public IReadOnlyCollection<string> PreservedStartTags
    {
        get => _preservedStartTags;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _preservedStartTags = value.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Whether the quotes of the attribute values are removed when the value does not need them, a single quote is used
    /// when it avoids escaping double quotes, and the empty values are omitted (<c>&lt;script defer&gt;</c>). The default is true.
    /// </summary>
    public bool RemoveAttributeQuotes { get; init; } = true;

    /// <summary>
    /// Whether the <c>type</c> attribute of the <c>script</c> elements is removed when it denotes a classic script (an empty
    /// value or a JavaScript MIME type such as <c>text/javascript</c>). The default is true.
    /// </summary>
    public bool RemoveScriptTypeAttribute { get; init; } = true;

    /// <summary>
    /// The formatter whose options minify the SVG content of the document (the <c>svg</c> elements and their descendants), e.g.
    /// a <see cref="SvgMinifyFormatter"/>; null (the default) to write it as is, but the comments.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The SVG content is minified as by <see cref="SvgMinifyFormatter"/>, and written in the HTML syntax: an SVG element
    /// without content is written as a self-closing tag (<c>&lt;path d="M0 0H9"/&gt;</c>), and the namespace declarations
    /// (<c>xmlns</c>, <c>xmlns:xlink</c>...) are removed when <see cref="SvgMinifyFormatter.RemoveUnusedNamespaces"/> is
    /// true, as the HTML parser does not read them. The HTML parser keeps the prefix of the attributes and elements of the
    /// editors (<c>inkscape:label</c>): they are removed when an <c>xmlns:</c> attribute binds their prefix to the namespace
    /// of an editor. The comments are removed when <see cref="RemoveComments"/> is true, and the <c>style</c> elements and
    /// attributes of the SVG content are formatted by the formatters of the SVG formatter, or by
    /// <see cref="HtmlFormatter.StyleElementFormatter"/> and <see cref="HtmlFormatter.StyleAttributeFormatter"/> when they are null.
    /// </para>
    /// <para>
    /// The style sheets of the page are considered as the ones of an SVG document (see <see cref="SvgMinifyFormatter"/>): when
    /// the page has an external style sheet (<c>&lt;link rel="stylesheet"&gt;</c>), which may test any attribute or match
    /// the elements by their siblings, the values of the attributes, the elements and the path data are written as is.
    /// </para>
    /// </remarks>
    public SvgMinifyFormatter? SvgElementFormatter { get; init; }

    /// <summary>Creates a writer that emits minified HTML to the given output.</summary>
    protected override HtmlMarkupWriter CreateWriter(TextWriter output) => new MinifyWriter(this, output);

    private bool IsPreservedStartTag(string localName) => _preservedStartTags.Count > 0 && _preservedStartTags.Contains(localName);
}
