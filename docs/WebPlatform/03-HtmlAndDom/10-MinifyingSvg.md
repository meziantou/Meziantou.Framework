---
title: Minifying SVG
description: Write an SVG document, or the SVG of an HTML page, with fewer characters and the same rendering, without its comments, metadata and editor data, and with shorter path data, numbers and colors.
---

Parse the SVG document, then write it with [ToXml](cref:Meziantou.Framework.WebPlatform.Dom.Node.ToXml) and a [SvgMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter):

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Formatting/SvgMinifyFormatterTests.cs;region=WebPlatform_MinifySvg;format=md-fenced-code-block;dedent=true -->
```csharp
var document = new DomParser().ParseFromString("""
    <?xml version="1.0" encoding="UTF-8"?>
    <!-- Created with Inkscape -->
    <svg xmlns="http://www.w3.org/2000/svg" xmlns:inkscape="http://www.inkscape.org/namespaces/inkscape"
         width="24" height="24" viewBox="0 0 24.0 24.0" inkscape:version="1.3">
      <metadata>Icon</metadata>
      <g fill="#FF0000" inkscape:label="Layer 1">
        <path d="M 2.0 2.0 L 22.0 2.0 L 22.0 22.0 Z" fill="#ff0000" opacity="1" />
      </g>
    </svg>
    """, DomParserSupportedType.ImageSvgXml);

var minified = document.ToXml(new SvgMinifyFormatter());
Assert.Equal("""<svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24"><g fill="red"><path d="M2 2H22V22z"/></g></svg>""", minified);
```
<!-- endref -->

The output is rendered as the document: the minifier never rounds a number, and it keeps the identifiers, the titles and
the descriptions. The formatter is immutable: create it once and share it between threads. It never changes the
document.

## What the minifier does

Each transformation has an option, true by default:

| Option | Effect |
| --- | --- |
| [RemoveComments](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveComments) | Removes the comments |
| [RemoveDocumentType](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveDocumentType) | Removes `<!DOCTYPE svg ...>` |
| [RemoveMetadata](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveMetadata) | Removes the `metadata` elements, which may hold the license or the author |
| [RemoveEditorData](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveEditorData) | Removes the elements, attributes and namespace declarations of Inkscape, Sodipodi, Adobe Illustrator, Sketch, Figma, CorelDRAW and the RDF, Dublin Core and Creative Commons vocabularies |
| [CollapseWhitespace](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.CollapseWhitespace) | Removes the whitespace between the elements, and collapses the whitespace of the `class` attributes |
| [RemoveUnusedNamespaces](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveUnusedNamespaces) | Removes the namespace declarations that nothing uses, such as `xmlns:xlink` without `xlink:` attributes |
| [RemoveDefaultAttributes](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveDefaultAttributes) | Removes the attributes that do not change the rendering: `opacity="1"`, `x="0"` on a `rect`, `gradientUnits="objectBoundingBox"`... |
| [RemoveEmptyContainers](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveEmptyContainers) | Removes the `g` and `defs` elements that have no attributes and no children |
| [ShortenPathData](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.ShortenPathData) | Rewrites the path data with the shortest commands: absolute or relative, `H`, `V`, `S` and `T` when they are equivalent, without the repeated command letters and the separators that are not needed |
| [SimplifyPathData](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.SimplifyPathData) | Replaces or removes the segments of the path data that do not change its geometry: `C 2 0 8 0 10 0` from `0 0` is written `H10`, `L 5 0 L 10 0` is written `H10`. See [Simplify the path data](#simplify-the-path-data) |
| [ShortenTransforms](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.ShortenTransforms) | Rewrites the transforms: `matrix(1 0 0 1 10 20)` is written `translate(10 20)`, `scale(2, 2)` is written `scale(2)` |
| [ShortenNumbers](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.ShortenNumbers) | Writes the numbers in their shortest form: `0.50` is written `.5`, `1000` is written `1e3` |
| [ShortenColors](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.ShortenColors) | Writes the colors in their shortest notation: `#ff0000` is written `red`, `white` is written `#fff` |

A value is rewritten only when the result is shorter, so minifying the output again gives the same output. A value
that a renderer does not read to the end (path data with an error, an invalid transform) is written as it is. An
attribute selector compares the text of the attribute, not its meaning, so the value of an attribute that a selector
tests (`[fill="#ff0000"]`) is written as it is. So are the values of all the attributes when the document has an
external style sheet or a style sheet that uses `attr()`.

A `metadata` element or an editor element that contains a `style`, `script` or animation element is kept: a style
sheet applies wherever it is in the document, and an animation can target another element.

Removing an element changes the position of its siblings, and removing the whitespace of an element without element
children makes it match `:empty`. So when a style sheet has a selector that depends on the siblings or the children of
the elements (`:nth-child()`, `:first-child`, `+`, `~`, `:empty`, `:has()`...), or when the document has an external
style sheet, the `metadata` elements, the editor elements and the empty containers are kept, and so is the whitespace
of the elements without element children.

The text of `text`, `tspan`, `textPath`, `title`, `desc`, `style` and `script`, and the content of `foreignObject`, keep
their whitespace. The output is XML without an XML declaration: save it in UTF-8.

## The removed attributes

An attribute is removed when the computed value of its property is the same without it. The style sheets of the
document are taken into account: an attribute that a selector tests (`[opacity]`) is kept, and the attributes are all
kept when the document has an external style sheet or a style sheet that uses `attr()`.

An SVG inherits the values of the inherited properties (`fill`, `stroke`, `fill-opacity`, `font-size`...) from where it
is used: an HTML page that inlines it may set `svg { fill: currentColor }`, and the elements that a `use` element
references inherit from that `use` element. So the attribute of an inherited property is removed only when an ancestor
sets the same value: `fill="black"` on a `path` whose parent has no `fill` is kept. It is also kept when the element or
an element between it and the ancestor has an `id`, when a style sheet sets the property, and when the document has
animations. When an element is written without its ancestors (`element.ToXml(new SvgMinifyFormatter())`), the
ancestor must be the written element or one of its descendants.

An element that is not in a document (a detached element, an element of a document fragment) is written with the
style sheets and the animations of its own tree and of its document. The content of a `template` element has no
computed values: only the attributes whose value is the default value of the attribute
(`gradientUnits="objectBoundingBox"`) are removed from it. The scripts are not taken into account: a script that reads
an attribute may not find it.

## Path data

The coordinates are computed with decimal arithmetic, so a relative coordinate is the exact difference of two absolute
ones. The renderers compute the coordinates in single-precision floats, so a point of the minified path can move by the
rounding error of a float, far below a pixel. When a number of the path data has more than 40 significant digits or
an exponent beyond 100, the segments of the path keep their commands, and only the numbers and the separators are
shortened.

The path data is written as it is when it may be interpolated with other path data: an animation targets the `d`
attribute, a style sheet declares the `d` property (a transition or an animation from `path()` to another `path()`), or
the document has an external style sheet. The browsers only interpolate two path data whose segments have the same
commands.

### Simplify the path data

[SimplifyPathData](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.SimplifyPathData) replaces or removes the segments that do not change the geometry of the path. The tests
are exact: a curve is a line when its control points are on the line, not when they are close to it.

| Segments | Written as |
| --- | --- |
| A curve whose control points are on the segment between its end points, in order | A line |
| A cubic curve that is a quadratic curve (its control points are at 2/3 of the way to the control point of the quadratic curve) | A quadratic curve, when it is shorter |
| An arc whose `rx` or `ry` is 0 | A line |
| A segment of zero length, in a subpath that has a length | Removed |
| Two lines in the same direction | One line |
| A line to the start of the subpath before `Z` | Removed: `Z` draws the same line |
| A moveto followed by a moveto or at the end of the path data | Removed: it starts no rendered subpath |
| A moveto to the start of the subpath after `Z` | Removed: the next subpath starts there |

Each subpath keeps its start, its direction and its length, so the dashes, the line joins and the caps are the same, and
so is the text along a `textPath`. A subpath of zero length is kept: it is drawn as a dot when the caps are round or
square. The simplified path data is written only when it is shorter than the shortened one.

The markers are drawn at the vertices, and an `animateMotion` element whose `calcMode` is not `paced` spends the same time
on each segment. When the document has a `marker` element, sets a marker property or has an external style sheet, or
when it has an `animateMotion` element, only the first three rules apply: they replace a segment by another one with
the same end points and the same directions.

## Format the CSS

By default, the content of the `style` elements and the `style` attributes is written as it is. Set
[StyleElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.StyleElementFormatter) and [StyleAttributeFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.StyleAttributeFormatter) to a [CssMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.CssMinifyFormatter) to minify them too. As for
[HTML](05-SerializingAndFormatting.md#format-the-css-of-the-page), the CSS is parsed then written back, so the comments,
the invalid rules and the declarations of unsupported properties are dropped.

## Minify the SVG of an HTML page

[HtmlMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter) writes the SVG elements of an HTML page as they are. Set its
[SvgElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.SvgElementFormatter) to a [SvgMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter) to minify them with its options:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Formatting/SvgMinifyFormatterTests.cs;region=WebPlatform_MinifyInlineSvg;format=md-fenced-code-block;dedent=true -->
```csharp
var document = HtmlDocumentParser.ParseDocument("""
    <p>
      Icon:
      <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24.0 24.0">
        <!-- Layer 1 -->
        <path d="M 2.0 2.0 L 22.0 2.0 L 22.0 22.0 Z" fill="#ff0000"></path>
      </svg>
    </p>
    """);

var minified = document.ToHtml(new HtmlMinifyFormatter { SvgElementFormatter = new SvgMinifyFormatter() });
Assert.Equal("""<p>Icon: <svg viewBox="0 0 24 24"><path d="M2 2H22V22z" fill=red /></svg>""", minified);
```
<!-- endref -->

The SVG is written in the HTML syntax. The elements without content are written as self-closing tags (`<path .../>`),
which the HTML parser reads in the SVG content. The namespace declarations (`xmlns`, `xmlns:xlink`...) are removed, as
the HTML parser does not read them. The HTML parser keeps the prefix of the editor attributes (`inkscape:label`), so they
are removed when an `xmlns:` attribute binds their prefix to the namespace of an editor.

The options of the HTML formatter apply to the whole page: [RemoveComments](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.RemoveComments) removes the comments of the SVG content too,
and when the SVG formatter has no CSS formatter, the [StyleElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.StyleElementFormatter) and [StyleAttributeFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.StyleAttributeFormatter) of the HTML
formatter format its `style` elements and attributes.

The style sheets of the page apply to its SVG content, and they are taken into account as the ones of an SVG document.
A page with an external style sheet (`<link rel="stylesheet">`) gets much less minification: the minifier cannot read
that style sheet, so it writes the values of the attributes and the path data as they are, and keeps the `metadata`
elements and the empty containers.

## What the minifier does not do

The minifier only applies the transformations that keep the rendering exact. It does not round the numbers, simplify
the paths with a tolerance (removing the points that are close to a line, or replacing the curves that are close to an
arc), convert the shapes to paths, merge the paths, shorten the identifiers or remove the `title` and `desc` elements.
