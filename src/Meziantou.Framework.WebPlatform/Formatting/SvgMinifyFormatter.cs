using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Formatting;

/// <summary>
/// Writes a minified SVG document: the comments, the metadata, the data of the editors, the whitespace that is not rendered
/// and the attributes whose value is the default one are removed, and the path data, the transforms, the numbers and the
/// colors are written with fewer characters. The document is not modified.
/// </summary>
/// <remarks>
/// <para>
/// The minification is lossless by default: the output is rendered as the document. No number is rounded (the path data is
/// rewritten with exact decimal arithmetic), and the identifiers, the titles and the descriptions are kept. The elements of the
/// other namespaces, such as the HTML content of a <c>foreignObject</c> element, are written as is, but for the comments.
/// </para>
/// <para>
/// The options that are not set by default give a smaller output, but they change more than the text of the document:
/// <see cref="Precision"/> and <see cref="TransformPrecision"/> round the numbers, <see cref="ConvertShapesToPaths"/> and
/// <see cref="MergePaths"/> change the elements, <see cref="ShortenIdentifiers"/> changes the identifiers that other documents
/// may reference, and <see cref="RemoveTitles"/> and <see cref="RemoveDescriptions"/> remove the text that the assistive
/// technologies read.
/// </para>
/// <para>
/// The output is XML: write it in UTF-8 (or UTF-16 with a byte order mark), as there is no XML declaration. The content of the
/// <c>style</c> elements and the value of the <c>style</c> attributes are written as is, unless
/// <see cref="StyleElementFormatter"/> or <see cref="StyleAttributeFormatter"/> is set (e.g. to a
/// <see cref="CssMinifyFormatter"/>). The scripts are not considered: an attribute that a script reads may be removed.
/// </para>
/// <para>
/// The style sheets of the document are considered: the value of an attribute that an attribute selector tests is written
/// as is, as the selector compares its text, and the values of all the attributes are written as is when the document has an
/// external style sheet or a style sheet that uses <c>attr()</c>. When a style sheet may match the elements by their
/// siblings or their children (<c>:nth-child()</c>, <c>+</c>, <c>~</c>, <c>:empty</c>, <c>:has()</c>...), or when the
/// document has an external style sheet, the elements are all kept, and so is the whitespace of the elements without
/// element children. A node that is not in a document is written with the style sheets and the animations of its own tree
/// and of its document.
/// </para>
/// <para>
/// To minify the SVG content of an HTML document, set <see cref="HtmlMinifyFormatter.SvgElementFormatter"/> to a
/// <see cref="SvgMinifyFormatter"/>: the SVG elements are minified with its options, and written in the HTML syntax.
/// </para>
/// </remarks>
public sealed partial class SvgMinifyFormatter : XmlFormatter
{
    /// <summary>Whether the comments are removed. The default is true.</summary>
    public bool RemoveComments { get; init; } = true;

    /// <summary>Whether the document type declaration (<c>&lt;!DOCTYPE svg ...&gt;</c>) is removed. The default is true.</summary>
    public bool RemoveDocumentType { get; init; } = true;

    /// <summary>
    /// Whether the <c>metadata</c> elements are removed: they are not rendered, but they may contain the license or the author
    /// of the document (e.g. in RDF). A <c>metadata</c> element that contains a <c>style</c>, <c>script</c> or animation
    /// element is kept, as they apply wherever they are, and so are all the <c>metadata</c> elements when a style sheet may
    /// match the elements by their siblings. The default is true.
    /// </summary>
    public bool RemoveMetadata { get; init; } = true;

    /// <summary>
    /// Whether the elements, the attributes and the namespace declarations of the namespaces of the editors (Inkscape, Sodipodi,
    /// Adobe Illustrator, Sketch, Figma, CorelDRAW...) and of the metadata vocabularies (RDF, Dublin Core, Creative Commons) are
    /// removed. The renderers ignore them. An element that contains a <c>style</c>, <c>script</c> or animation element is
    /// kept, and so are all the elements when a style sheet may match the elements by their siblings. The default is true.
    /// </summary>
    public bool RemoveEditorData { get; init; } = true;

    /// <summary>
    /// Whether the text nodes that contain only whitespace are removed from the elements that do not render text (e.g.
    /// between the children of a <c>g</c> element), and the whitespace of the <c>class</c> attributes is collapsed. The text
    /// of the text content elements (<c>text</c>, <c>tspan</c>, <c>textPath</c>), of the <c>title</c>, <c>desc</c>,
    /// <c>style</c>, <c>script</c> and <c>foreignObject</c> elements is not modified. The whitespace of an element without
    /// element children is kept when a style sheet may match the elements by their children (<c>:empty</c>). The default is
    /// true.
    /// </summary>
    public bool CollapseWhitespace { get; init; } = true;

    /// <summary>
    /// Whether the declarations of the namespace prefixes that no element or attribute of the output uses are removed (e.g. an
    /// <c>xmlns:xlink</c> declaration when there is no <c>xlink:</c> attribute). The default is true.
    /// </summary>
    public bool RemoveUnusedNamespaces { get; init; } = true;

    /// <summary>
    /// Whether the attributes that do not change the rendering are removed: the presentation attributes whose value is the
    /// value the property has without them (e.g. <c>opacity="1"</c>, or <c>x="0"</c> on a <c>rect</c>), the attributes
    /// whose value is their default value (e.g. <c>gradientUnits="objectBoundingBox"</c>), and the <c>xml:space</c>
    /// attributes of a document that has no text, no <c>foreignObject</c> element and no HTML content (such as the content of a
    /// <c>desc</c> element in an HTML document). The default is true.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The computed values are compared with the style sheets of the document removed, and an attribute is not removed when a
    /// selector of a style sheet tests it, or when the document has a style sheet that is not known (an external style sheet).
    /// The content of a <c>template</c> element has no computed values: only the attributes whose value is the default value
    /// of the attribute are removed from it.
    /// </para>
    /// <para>
    /// The attribute of an inherited property (such as <c>fill</c> or <c>fill-opacity</c>) is removed only when an ancestor
    /// sets the same value, as the SVG may inherit other values from where it is used: an HTML page that inlines it may set
    /// <c>svg { fill: currentColor }</c>, and the elements that a <c>use</c> element references inherit from it. So it is not
    /// removed either when the element, or an element between it and the ancestor, has an identifier, when a style sheet
    /// sets the property, or when the document has animations. When an element is written without its ancestors, the
    /// ancestor must be the written element or one of its descendants.
    /// </para>
    /// </remarks>
    public bool RemoveDefaultAttributes { get; init; } = true;

    /// <summary>
    /// Whether the <c>g</c> and <c>defs</c> elements that have no attributes and no children (once the other nodes are
    /// removed) are removed, unless they are children of a <c>switch</c> element, a style sheet has a structural selector
    /// (such as <c>:nth-child()</c> or a sibling combinator), or the document has an external style sheet. The default is
    /// true.
    /// </summary>
    public bool RemoveEmptyContainers { get; init; } = true;

    /// <summary>
    /// Whether the path data (the <c>d</c> attribute of the <c>path</c> elements, the <c>path</c> attribute of the
    /// <c>animateMotion</c> and <c>textPath</c> elements) is rewritten: each segment is written with the absolute or relative
    /// command that is the shortest, with <c>H</c>, <c>V</c>, <c>S</c> or <c>T</c> when it is equivalent, without the repeated
    /// command letters and with the separators only where they are needed. The coordinates are computed exactly. The path
    /// data that contains an error is written as is. The default is true.
    /// </summary>
    /// <remarks>
    /// The path data is written as is when it may be interpolated with other path data, as the segments of both must match: an
    /// animation targets the attribute, a style sheet declares the <c>d</c> property, or the document has an external style
    /// sheet.
    /// </remarks>
    public bool ShortenPathData { get; init; } = true;

    /// <summary>
    /// Whether the segments of the path data are simplified when the geometry is the same: a curve that is a straight line
    /// is written as a line, a cubic Bézier curve that is a quadratic one as a quadratic curve, an arc whose radius is zero
    /// as a line, and the vertices that do not change the geometry are removed (the segments of zero length, the vertex
    /// between two lines in the same direction, the line to the start of the subpath before a closepath, and the moveto
    /// commands that start no rendered subpath). The tests are exact: no tolerance is used. It has no effect when
    /// <see cref="ShortenPathData"/> is false. The default is true.
    /// </summary>
    /// <remarks>
    /// The markers are drawn at the vertices, and a motion animation that is not paced spends the same time on each segment:
    /// the vertices are kept when the document has a <c>marker</c> element or sets a marker property, or when it has an
    /// <c>animateMotion</c> element. The length of each subpath, its start and its direction are kept, so the dashes and
    /// the text on a path are the same.
    /// </remarks>
    public bool SimplifyPathData { get; init; } = true;

    /// <summary>
    /// Whether the transform lists (<c>transform</c>, <c>gradientTransform</c>, <c>patternTransform</c>) are rewritten: the
    /// separators that are not needed are removed, the numbers are shortened, a <c>matrix()</c> that is a translation or a
    /// scale is written <c>translate()</c> or <c>scale()</c>, and the arguments that have their default value are removed.
    /// The default is true.
    /// </summary>
    public bool ShortenTransforms { get; init; } = true;

    /// <summary>
    /// Whether the numbers of the numeric attributes (the lengths, the opacities, <c>viewBox</c>, <c>points</c>, the attributes
    /// of the filter primitives...) are written in their shortest form: <c>0.50</c> is written <c>.5</c>, <c>1000</c> is
    /// written <c>1e3</c>. The units are kept. The default is true.
    /// </summary>
    public bool ShortenNumbers { get; init; } = true;

    /// <summary>
    /// Whether the colors of the color attributes (<c>fill</c>, <c>stroke</c>, <c>stop-color</c>, <c>flood-color</c>,
    /// <c>lighting-color</c>, <c>color</c>) are written in their shortest notation: <c>#ff0000</c> is written <c>red</c>,
    /// <c>white</c> is written <c>#fff</c>. The default is true.
    /// </summary>
    public bool ShortenColors { get; init; } = true;

    /// <summary>
    /// The maximum number of digits after the decimal point of the coordinates and the sizes; null (the default) to not round
    /// them. The path data, the attributes of the shapes, the positions of the texts, the widths of the strokes and the gradients
    /// in the user space are rounded.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The numbers are rounded as they are written, before the transforms and the <c>viewBox</c> of the document are applied: an
    /// icon whose <c>viewBox</c> is <c>0 0 1 1</c> needs more digits than one whose <c>viewBox</c> is <c>0 0 1000 1000</c>.
    /// The absolute coordinates of the path data are rounded, so the errors of the relative segments are not added, and the ends
    /// of an arc have more digits when the arc would move by more than about one unit of the last digit. A size that is not zero
    /// is not rounded to zero.
    /// </para>
    /// <para>
    /// The numbers whose error could be larger are not rounded: the ones with a unit other than the pixel, the fractions (the
    /// opacities, the coordinates in <c>objectBoundingBox</c> units), the ones that are added or repeated (the dashes, the
    /// offsets of the glyphs, the tiles of the patterns), the ones that scale the content (<c>viewBox</c>, the size of the
    /// <c>svg</c> elements, <c>font-size</c>) and the parameters of the filters. The numbers of the style sheets and of the
    /// animations are not rounded. The option has no effect on the path data when <see cref="ShortenPathData"/> is false, nor
    /// on the other attributes when <see cref="ShortenNumbers"/> is false.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int? Precision
    {
        get;
        init => field = ValidatePrecision(value);
    }

    /// <summary>
    /// The maximum number of digits after the decimal point of the arguments of the transforms (<c>transform</c>,
    /// <c>gradientTransform</c>, <c>patternTransform</c>); null (the default) to not round them.
    /// </summary>
    /// <remarks>
    /// The error of a scale or of a rotation is multiplied by the coordinates it applies to: use more digits than for
    /// <see cref="Precision"/>. A <c>matrix()</c> or a <c>scale()</c> is not rounded when the content would be flattened. The
    /// option has no effect when <see cref="ShortenTransforms"/> is false.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int? TransformPrecision
    {
        get;
        init => field = ValidatePrecision(value);
    }

    /// <summary>
    /// Whether the <c>rect</c> elements without rounded corners and the <c>line</c>, <c>polyline</c> and <c>polygon</c> elements
    /// are converted to <c>path</c> elements when the markup is shorter. The rendering is the same, but the type of the elements
    /// changes. The default is false.
    /// </summary>
    /// <remarks>
    /// A shape is kept when one of its attributes has an error or a unit other than the pixel, and when the conversion would
    /// change the rendering: a style sheet or an animation uses the type of the element or its geometry attributes, a style
    /// sheet matches the elements by their siblings, the document has an external style sheet, or the document has markers (for a
    /// <c>rect</c>, as the browsers only draw them on the other shapes). A shape that has an identifier is also kept when the
    /// document has scripts, or a <c>textPath</c> or <c>mpath</c> element (the browsers only support the paths). A <c>rect</c>
    /// is also kept when its opposite sides would be at the same coordinate in the path, once rounded or in single precision
    /// (a small rectangle far from the origin).
    /// </remarks>
    public bool ConvertShapesToPaths { get; init; }

    /// <summary>
    /// Whether the consecutive <c>path</c> elements that have the same attributes are merged into one, when they do not overlap.
    /// With <see cref="ConvertShapesToPaths"/>, the converted shapes are merged too. The default is false.
    /// </summary>
    /// <remarks>
    /// The boxes of the paths are compared, with the width of their stroke: the paths whose boxes overlap are kept, as the fill of
    /// the merged path could be different where they overlap. A path is also kept when it has children, an identifier or an
    /// attribute other than <c>class</c>, <c>style</c>, <c>transform</c> and the presentation attributes, when its paint is a
    /// gradient or a pattern, when it has a filter, a mask, a clipping path or markers, and when a <c>use</c> element of the
    /// document also draws it, as it can give it another paint or a wider stroke. The paths are all kept when a style
    /// sheet sets one of these properties or animates the elements, or matches the elements by their siblings or by the pointer
    /// (<c>:hover</c>), when a style sheet sets the stroke and has conditional rules (<c>@media</c>), and when the document has
    /// an external style sheet. The content of a <c>template</c> element, and the elements that are not in a document, have no
    /// computed values: their paths are kept. The scripts, and the <c>use</c> elements of the other documents, are not taken
    /// into account.
    /// </remarks>
    public bool MergePaths { get; init; }

    /// <summary>
    /// Whether the identifiers of the SVG elements that the document references are renamed with the shortest names (<c>a</c>,
    /// <c>b</c>...), and the other ones are removed. The default is false.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The references of the SVG elements are renamed too: the <c>href</c> attributes, the <c>url()</c> of the attributes, the
    /// ARIA attributes, and the <c>begin</c> and <c>end</c> attributes of the animations. An identifier is kept when it is
    /// referenced from somewhere else: a style sheet, an HTML element, or an element that is not written. The identifiers are
    /// all kept when the document has a script, an event handler attribute, an external style sheet, or a style sheet that
    /// tests the <c>id</c> attribute or uses <c>attr()</c>.
    /// </para>
    /// <para>
    /// The references from the other documents are not known: do not set this option for a document whose elements are used by
    /// their identifier, such as a sprite (<c>icons.svg#home</c>). When several minified documents are inlined in the same HTML
    /// page, their identifiers are the same: minify the page instead (see <see cref="HtmlMinifyFormatter.SvgElementFormatter"/>).
    /// </para>
    /// </remarks>
    public bool ShortenIdentifiers { get; init; }

    /// <summary>
    /// Whether the <c>title</c> elements are removed: they are the accessible name of the document and of its elements, and the
    /// browsers show them as tooltips. They are kept when a style sheet may match the elements by their siblings. The default is
    /// false.
    /// </summary>
    public bool RemoveTitles { get; init; }

    /// <summary>
    /// Whether the <c>desc</c> elements are removed: they are the accessible description of the document and of its elements. An
    /// element that contains a <c>style</c>, <c>script</c> or animation element is kept, and so are all the elements when a style
    /// sheet may match the elements by their siblings. The default is false.
    /// </summary>
    public bool RemoveDescriptions { get; init; }

    /// <summary>
    /// The formatter of the CSS text of the <c>style</c> elements whose type is CSS, e.g. a <see cref="CssMinifyFormatter"/>;
    /// null (the default) to write their text as is.
    /// </summary>
    /// <remarks>
    /// The text is parsed and the resulting style sheet is formatted: as in the browsers, the comments, the invalid rules and
    /// the declarations of unsupported properties are not written (see <see cref="CssFormatter"/>). The text is written as is
    /// when the element has children other than text nodes (and comments, when they are removed).
    /// </remarks>
    public CssFormatter? StyleElementFormatter { get; init; }

    /// <summary>
    /// The formatter of the declarations of the <c>style</c> attributes, e.g. a <see cref="CssMinifyFormatter"/>; null (the
    /// default) to write their value as is.
    /// </summary>
    /// <remarks>
    /// The value is parsed as a declaration block and the resulting declarations are formatted: as in the browsers, the invalid
    /// declarations and the declarations of unsupported properties are not written (see <see cref="CssFormatter"/>).
    /// </remarks>
    public CssFormatter? StyleAttributeFormatter { get; init; }

    private static int? ValidatePrecision(int? value, [CallerMemberName] string? propertyName = null)
    {
        if (value is { } digits)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(digits, propertyName);
        }

        return value;
    }

    /// <summary>Creates a writer that emits a minified SVG document to the given output.</summary>
    private protected override XmlMarkupWriter CreateWriter(TextWriter output) => new MinifyWriter(this, output);
}
