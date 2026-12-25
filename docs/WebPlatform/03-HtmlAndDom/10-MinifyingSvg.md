---
title: Minifying SVG
description: Write an SVG document, or the SVG of an HTML page, with fewer characters and the same rendering, without its comments, metadata and editor data, and with shorter path data, numbers and colors. Round the numbers, merge the paths and rename the identifiers for a smaller output.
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

By default, the output is rendered as the document: the minifier rounds no number, and it keeps the identifiers, the titles and the descriptions. Set the [options that are off by default](#get-a-smaller-output) to get a smaller output. The formatter is immutable: create it once and share it between threads. It never changes the document.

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

A value is rewritten only when the result is shorter, so minifying the output again gives the same output. A value that a renderer does not read to the end (path data with an error, an invalid transform) is written as it is. An attribute selector compares the text of the attribute, not its meaning, so the value of an attribute that a selector tests (`[fill="#ff0000"]`) is written as it is. So are the values of all the attributes when the document has an external style sheet or a style sheet that uses `attr()`.

A `metadata` element or an editor element that contains a `style`, `script` or animation element is kept: a style sheet applies wherever it is in the document, and an animation can target another element. It is also kept when removing it could change the element that a reference finds: it contains an element with an `id`, such as a gradient, or it has the same `id` as another element. The document element is always kept, even when it is in the namespace of an editor, so that the output is still a well-formed document.

Removing an element changes the position of its siblings, and removing the whitespace of an element without element children makes it match `:empty`. So when a style sheet has a selector that depends on the siblings or the children of the elements (`:nth-child()`, `:first-child`, `+`, `~`, `:empty`, `:has()`...), or when the document has an external style sheet, the `metadata` elements, the editor elements and the empty containers are kept, and so is the whitespace of the elements without element children.

The text of `text`, `tspan`, `textPath`, `title`, `desc`, `style` and `script`, and the content of `foreignObject`, keep their whitespace. The output is XML without an XML declaration: save it in UTF-8.

## The removed attributes

An attribute is removed when the computed value of its property is the same without it. The style sheets of the document are taken into account: an attribute that a selector tests (`[opacity]`) is kept, and the attributes are all kept when the document has an external style sheet or a style sheet that uses `attr()`.

An SVG inherits the values of the inherited properties (`fill`, `stroke`, `fill-opacity`, `font-size`...) from where it is used: an HTML page that inlines it may set `svg { fill: currentColor }`, and the elements that a `use` element references inherit from that `use` element. So the attribute of an inherited property is removed only when an ancestor sets the same value: `fill="black"` on a `path` whose parent has no `fill` is kept. It is also kept when the element or an element between it and the ancestor has an `id`, when a style sheet sets the property, and when the document has animations. When an element is written without its ancestors (`element.ToXml(new SvgMinifyFormatter())`), the ancestor must be the written element or one of its descendants.

An element that is not in a document (a detached element, an element of a document fragment) is written with the style sheets and the animations of its own tree and of its document. The content of a `template` element has no computed values: only the attributes whose value is the default value of the attribute (`gradientUnits="objectBoundingBox"`) are removed from it. The scripts are not taken into account: a script that reads an attribute may not find it.

## Path data

The coordinates are computed with decimal arithmetic, so a relative coordinate is the exact difference of two absolute ones. The renderers compute the coordinates in single-precision floats, so a point of the minified path can move by the rounding error of a float, far below a pixel. When a number of the path data has more than 40 significant digits or an exponent beyond 100, the segments of the path keep their commands, and only the numbers and the separators are shortened.

The path data is written as it is when it may be interpolated with other path data: an animation targets the `d` attribute, a style sheet declares the `d` property (a transition or an animation from `path()` to another `path()`), or the document has an external style sheet. The browsers only interpolate two path data whose segments have the same commands.

### Simplify the path data

[SimplifyPathData](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.SimplifyPathData) replaces or removes the segments that do not change the geometry of the path. The tests are exact: a curve is a line when its control points are on the line, not when they are close to it.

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

Each subpath keeps its start, its direction and its length, so the dashes, the line joins and the caps are the same, and so is the text along a `textPath`. A subpath of zero length is kept: it is drawn as a dot when the caps are round or square. The simplified path data is written only when it is shorter than the shortened one.

The markers are drawn at the vertices, and an `animateMotion` element whose `calcMode` is not `paced` spends the same time on each segment. When the document has a `marker` element, sets a marker property or has an external style sheet, or when it has an `animateMotion` element, only the first three rules apply: they replace a segment by another one with the same end points and the same directions.

## Format the CSS

By default, the content of the `style` elements and the `style` attributes is written as it is. Set [StyleElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.StyleElementFormatter) and [StyleAttributeFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.StyleAttributeFormatter) to a [CssMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.CssMinifyFormatter) to minify them too. As for [HTML](05-SerializingAndFormatting.md#format-the-css-of-the-page), the CSS is parsed then written back, so the comments, the invalid rules and the declarations of unsupported properties are dropped.

## Minify the SVG of an HTML page

[HtmlMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter) writes the SVG elements of an HTML page as they are. Set its [SvgElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.SvgElementFormatter) to a [SvgMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter) to minify them with its options:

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

The SVG is written in the HTML syntax. The elements without content are written as self-closing tags (`<path .../>`), which the HTML parser reads in the SVG content. The namespace declarations (`xmlns`, `xmlns:xlink`...) are removed, as the HTML parser does not read them. The HTML parser keeps the prefix of the editor attributes (`inkscape:label`), so they are removed when an `xmlns:` attribute binds their prefix to the namespace of an editor.

The options of the HTML formatter apply to the whole page: [RemoveComments](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.RemoveComments) removes the comments of the SVG content too, and when the SVG formatter has no CSS formatter, the [StyleElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.StyleElementFormatter) and [StyleAttributeFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.StyleAttributeFormatter) of the HTML formatter format its `style` elements and attributes.

The style sheets of the page apply to its SVG content, and they are taken into account as the ones of an SVG document. A page with an external style sheet (`<link rel="stylesheet">`) gets much less minification: the minifier cannot read that style sheet, so it writes the values of the attributes and the path data as they are, and keeps the `metadata` elements and the empty containers.

## Get a smaller output

These options are off by default, as they change more than the text of the document:

| Option | Effect | What to check |
| --- | --- | --- |
| [Precision](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.Precision) | Rounds the coordinates and the sizes to a number of digits after the decimal point | The size of the `viewBox` |
| [TransformPrecision](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.TransformPrecision) | Rounds the arguments of the transforms | Use more digits than for the coordinates |
| [ConvertShapesToPaths](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.ConvertShapesToPaths) | Writes the `rect` without rounded corners, `line`, `polyline` and `polygon` elements as `path` elements when they are shorter | The scripts, and the style sheets of the page that uses the document, that look for these elements |
| [MergePaths](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.MergePaths) | Merges the consecutive paths that have the same attributes and do not overlap | The scripts, and the style sheets of the page that uses the document, that look for the paths; the other files that draw its elements with `use` |
| [ShortenIdentifiers](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.ShortenIdentifiers) | Renames the identifiers `a`, `b`... and removes the ones that nothing references | The other files that reference the identifiers |
| [RemoveTitles](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveTitles) | Removes the `title` elements | The accessible name and the tooltips |
| [RemoveDescriptions](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.RemoveDescriptions) | Removes the `desc` elements | The accessible description |

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Formatting/SvgMinifyFormatterTests.cs;region=WebPlatform_MinifySvgLossy;format=md-fenced-code-block;dedent=true -->
```csharp
var document = new DomParser().ParseFromString("""
    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
      <title>Menu</title>
      <linearGradient id="background-gradient"><stop stop-color="#336699"/></linearGradient>
      <circle id="background" cx="12" cy="12" r="11.98765" fill="url(#background-gradient)"/>
      <rect x="6" y="7" width="12.0001" height="2"/>
      <rect x="6" y="11" width="12.0001" height="2"/>
      <rect x="6" y="15" width="12.0001" height="2"/>
    </svg>
    """, DomParserSupportedType.ImageSvgXml);

var formatter = new SvgMinifyFormatter
{
    Precision = 2,
    TransformPrecision = 5,
    ConvertShapesToPaths = true,
    MergePaths = true,
    ShortenIdentifiers = true,
    RemoveTitles = true,
    RemoveDescriptions = true,
};

var minified = document.ToXml(formatter);
Assert.Equal("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><linearGradient id="a"><stop stop-color="#369"/></linearGradient><circle cx="12" cy="12" r="11.99" fill="url(#a)"/><path d="M6 7h12v2H6zm0 4h12v2H6zm0 4h12v2H6z"/></svg>""", minified);
```
<!-- endref -->

### Round the numbers

[Precision](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.Precision) applies to the numbers as they are written, before the transforms and the `viewBox` scale them. Two digits are enough for an icon whose `viewBox` is `0 0 24 24`. A drawing whose `viewBox` is `0 0 1 1`, or whose content has a `scale(100)` transform, needs more.

The path data, the attributes of the shapes, the positions of the texts, `stroke-width`, and the gradients in `userSpaceOnUse` units are rounded:

- The absolute coordinates of a path are rounded, so the errors of the relative segments are not added. A point moves by about half a unit of the last digit at most along each axis.
- A small change can move an arc a lot when it is almost half an ellipse or almost a full one. The minifier compares the rounded arc with the original one, and keeps more digits for the ends of an arc that would move too much.
- A width, a height, a radius or a `stroke-width` that is not zero is not rounded to zero, as the element would not be drawn.

The other numbers are exact: the ones with a unit other than `px`, the opacities, the `viewBox`, the size of the `svg` elements, the dashes, `font-size`, the parameters of the filters, the content in `objectBoundingBox` units, and the numbers of the style sheets and of the animations.

### Change the elements

A shape is converted only when the document does not depend on its type or its attributes. It is kept when a style sheet has a selector such as `rect` or `[width]`, when an animation targets its attributes, when it has an `id` and the document has a script, a `textPath` or an `mpath` element (outside of the elements that are removed), and when one of its attributes has an error or a unit other than `px`. A `rect` is also kept when the document has markers, as the browsers do not draw them on a rectangle: a `marker` element or a marker attribute that is written, a marker property in a style sheet, or an external style sheet. The markers of a subtree that is removed, such as the content of a `metadata` element, do not count.

Two paths are merged only when their boxes do not overlap, with the width of their stroke: where two paths overlap, the fill of the merged path could be different. A path is kept when it has an `id`, children, or an attribute other than `class`, `style`, `transform` and the presentation attributes, when its paint is a gradient or a pattern, and when it has a filter, a mask, a clipping path or markers. The paths that a `use` element also draws are kept too: they inherit its properties, so it can fill each of them with a gradient, or give them a wider stroke.

Both options do nothing when the document has an external style sheet or a style sheet that matches the elements by their siblings. [MergePaths](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.MergePaths) does nothing either when a style sheet uses `:hover` or another pseudo-class that depends on the user, as it would match all the merged paths, nor when a style sheet that has conditional rules (`@media`) sets the stroke, as the stroke may be wider where the document is rendered.

### Rename the identifiers

The references of the SVG elements are renamed with the identifiers: `href`, `url(#...)`, the ARIA attributes, and the `begin` and `end` attributes of the animations. The attributes of the HTML elements that reference identifiers (`for`, `form`, `list`, `headers`, `itemref`, `popovertarget`, `commandfor`, `interestfor` and `anchor`) are lists of identifiers only on the HTML elements: on an SVG element, they are unknown attributes, whose `url(#...)` references are renamed. An identifier keeps its name when a style sheet, an HTML element or an element that is not written references it. All the identifiers are kept when the document has a script, an event handler attribute (`onclick`), an external style sheet, or a style sheet that tests the `id` attribute or uses `attr()`.

The minifier does not know the references of the other files. Do not set [ShortenIdentifiers](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter.ShortenIdentifiers) for a sprite, whose elements are used with `icons.svg#home`. Two minified documents have the same identifiers, so they conflict when they are inlined in the same HTML page. To avoid that, minify the page with [SvgElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.SvgElementFormatter): the identifiers are then unique in the page.

## What the minifier does not do

The minifier does not simplify the paths with a tolerance: it does not remove the points that are close to a line, nor replace the curves that are close to an arc. It does not convert the `circle` and `ellipse` elements to paths, which would be longer, and it does not apply the transforms to the coordinates.
