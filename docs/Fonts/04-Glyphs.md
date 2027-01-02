---
title: Glyphs
description: Map characters to glyphs, read the metrics of a font and of its glyphs, decode outlines, and find color glyphs.
---

## Map characters to glyphs

A font draws glyphs, not characters. [MapCodePoint](cref:Meziantou.Framework.Fonts.FontFace.MapCodePoint) gives the glyph of a character from the character map of the font, or 0, the missing glyph. [MapVariation](cref:Meziantou.Framework.Fonts.FontFace.MapVariation) gives the glyph of a variation sequence, a character followed by a variation selector.

Mapping characters one by one is enough for simple scripts and monospaced text. For most text, shape it instead: the font can replace, merge and move glyphs, which the character map does not say. See [Shaping](06-Shaping.md).

## Read the metrics

The metrics are in font units: divide them by [UnitsPerEm](cref:Meziantou.Framework.Fonts.FontFace.UnitsPerEm) and multiply them by the size of the text.

| Metrics | Members of [FontFace](cref:Meziantou.Framework.Fonts.FontFace) |
| --- | --- |
| Lines | [GetLineMetrics](cref:Meziantou.Framework.Fonts.FontFace.GetLineMetrics), [HorizontalAscender](cref:Meziantou.Framework.Fonts.FontFace.HorizontalAscender), [HorizontalDescender](cref:Meziantou.Framework.Fonts.FontFace.HorizontalDescender), [HorizontalLineGap](cref:Meziantou.Framework.Fonts.FontFace.HorizontalLineGap), [TypoAscender](cref:Meziantou.Framework.Fonts.FontFace.TypoAscender), [TypoDescender](cref:Meziantou.Framework.Fonts.FontFace.TypoDescender), [TypoLineGap](cref:Meziantou.Framework.Fonts.FontFace.TypoLineGap), [UseTypoMetrics](cref:Meziantou.Framework.Fonts.FontFace.UseTypoMetrics), [WinAscent](cref:Meziantou.Framework.Fonts.FontFace.WinAscent), [WinDescent](cref:Meziantou.Framework.Fonts.FontFace.WinDescent) |
| Letters | [CapHeight](cref:Meziantou.Framework.Fonts.FontFace.CapHeight), [XHeight](cref:Meziantou.Framework.Fonts.FontFace.XHeight), [AverageCharWidth](cref:Meziantou.Framework.Fonts.FontFace.AverageCharWidth) |
| Decorations | [UnderlinePosition](cref:Meziantou.Framework.Fonts.FontFace.UnderlinePosition), [UnderlineThickness](cref:Meziantou.Framework.Fonts.FontFace.UnderlineThickness), [StrikeoutPosition](cref:Meziantou.Framework.Fonts.FontFace.StrikeoutPosition), [StrikeoutSize](cref:Meziantou.Framework.Fonts.FontFace.StrikeoutSize), [SubscriptYOffset](cref:Meziantou.Framework.Fonts.FontFace.SubscriptYOffset), [SuperscriptYOffset](cref:Meziantou.Framework.Fonts.FontFace.SuperscriptYOffset) |
| Style | [Weight](cref:Meziantou.Framework.Fonts.FontFace.Weight), [WidthClass](cref:Meziantou.Framework.Fonts.FontFace.WidthClass), [IsItalic](cref:Meziantou.Framework.Fonts.FontFace.IsItalic), [ItalicAngle](cref:Meziantou.Framework.Fonts.FontFace.ItalicAngle), [IsMonospaced](cref:Meziantou.Framework.Fonts.FontFace.IsMonospaced) |
| Glyphs | [GetAdvanceWidth](cref:Meziantou.Framework.Fonts.FontFace.GetAdvanceWidth), [GetLeftSideBearing](cref:Meziantou.Framework.Fonts.FontFace.GetLeftSideBearing), [GetAdvanceHeight](cref:Meziantou.Framework.Fonts.FontFace.GetAdvanceHeight), [GetTopSideBearing](cref:Meziantou.Framework.Fonts.FontFace.GetTopSideBearing), [GetVerticalOrigin](cref:Meziantou.Framework.Fonts.FontFace.GetVerticalOrigin), [TryGetGlyphBounds](cref:Meziantou.Framework.Fonts.FontFace.TryGetGlyphBounds) |
| Vertical text | [HasVerticalMetrics](cref:Meziantou.Framework.Fonts.FontFace.HasVerticalMetrics), [VerticalAscender](cref:Meziantou.Framework.Fonts.FontFace.VerticalAscender), [VerticalDescender](cref:Meziantou.Framework.Fonts.FontFace.VerticalDescender), [VerticalLineGap](cref:Meziantou.Framework.Fonts.FontFace.VerticalLineGap) |
| Baselines | [TryGetBaseline](cref:Meziantou.Framework.Fonts.FontFace.TryGetBaseline), [TryGetIdeographicCenter](cref:Meziantou.Framework.Fonts.FontFace.TryGetIdeographicCenter) |
| Names | [FamilyName](cref:Meziantou.Framework.Fonts.FontFace.FamilyName), [SubfamilyName](cref:Meziantou.Framework.Fonts.FontFace.SubfamilyName), [PostScriptName](cref:Meziantou.Framework.Fonts.FontFace.PostScriptName), [GetName](cref:Meziantou.Framework.Fonts.FontFace.GetName), [GetNames](cref:Meziantou.Framework.Fonts.FontFace.GetNames) |

[GetLineMetrics](cref:Meziantou.Framework.Fonts.FontFace.GetLineMetrics) gives the ascender, the descender and the line gap of a line of text from the table the font designates: the typographic metrics of `OS/2` when [UseTypoMetrics](cref:Meziantou.Framework.Fonts.FontFace.UseTypoMetrics) is set, else the metrics of `hhea`, else the typographic metrics, else the Windows metrics. Use it to measure and place lines the way the renderers of the framework do.

[TableTags](cref:Meziantou.Framework.Fonts.FontFace.TableTags) lists the tables of the font, and [TryGetTable](cref:Meziantou.Framework.Fonts.FontFace.TryGetTable) gives the bytes of any table, to read what the API does not expose.

## Decode an outline

[DecodeOutline](cref:Meziantou.Framework.Fonts.FontFace.DecodeOutline) sends the outline of a glyph to an [OutlineSink](cref:Meziantou.Framework.Fonts.OutlineSink): a sequence of contours made of lines and quadratic or cubic curves, in font units, with the y axis going up. Write a sink for your renderer. This one writes the data of an SVG path:

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/FontTests.cs;region=Fonts_SvgPathSink;format=md-fenced-code-block;dedent=true -->
```csharp
// Writes an outline as the data of an SVG path, in font units. The y axis of a font goes up, the one of SVG down.
private sealed class SvgPathSink : OutlineSink
{
    private readonly StringBuilder _path = new();

    public override void MoveTo(double x, double y) => Append('M', x, y);

    public override void LineTo(double x, double y) => Append('L', x, y);

    public override void QuadraticTo(double controlX, double controlY, double x, double y) => Append('Q', controlX, controlY, x, y);

    public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => Append('C', control1X, control1Y, control2X, control2Y, x, y);

    public override void Close() => _path.Append('Z');

    public override string ToString() => _path.ToString();

    private void Append(char command, params ReadOnlySpan<double> coordinates)
    {
        _path.Append(command);
        for (var i = 0; i < coordinates.Length; i += 2)
        {
            _path.Append(CultureInfo.InvariantCulture, $"{(i > 0 ? " " : "")}{coordinates[i]} {0 - coordinates[i + 1]}");
        }
    }
}
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/FontTests.cs;region=Fonts_DecodeOutline;format=md-fenced-code-block;dedent=true -->
```csharp
static (string Path, GlyphBox Bounds) GetOutline(FontFace face, char character)
{
    var glyph = face.MapCodePoint(character);

    // The working storage of the outline, rented from the environment of the font, and the budget of the glyph
    using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("outline"));
    var budget = new GlyphBudget(face.Data.Limits);

    var sink = new SvgPathSink();
    face.DecodeOutline(glyph, sink, scratch, ref budget);

    face.TryGetGlyphBounds(glyph, scratch, out var bounds); // false for a glyph without outline, such as a space
    return (sink.ToString(), bounds);
}
```
<!-- endref -->

For the letter `l` of Noto Sans, the path is `M173 0L85 0L85 -760L173 -760L173 0Z`, and the bounds go from (85, 0) to (173, 760).

- A [GlyphScratch](cref:Meziantou.Framework.Fonts.GlyphScratch) is the working storage of the outlines, rented from an allocator of the environment. Keep one per thread and reuse it: decoding the same glyphs again allocates nothing. Dispose it to return its storage.
- A [GlyphBudget](cref:Meziantou.Framework.Fonts.GlyphBudget) counts the work of one glyph against [MaxGlyphComplexity](cref:Meziantou.Framework.Fonts.FontResourceLimits.MaxGlyphComplexity): create one per glyph.
- A glyph without outline, such as a space, emits nothing.
- [GlyphBoundsSink](cref:Meziantou.Framework.Fonts.GlyphBoundsSink) is a sink that measures an outline: the smallest rectangle that contains its points and the control points of its curves.
- [TryGetGlyphBounds](cref:Meziantou.Framework.Fonts.FontFace.TryGetGlyphBounds) gives, in font units and in the coordinates of the outline:
  - for TrueType outlines that do not vary (a font without `gvar` table, or the default instance of a variable font), the box the `glyf` table declares for the glyph. A declared box whose sides are swapped is put back in order, as HarfBuzz does. The box is moved like the outline, whose left is at the left side bearing of the glyph;
  - for the TrueType outlines of the other instances of a variable font, and for CFF and CFF2 outlines, the box of the points of the outline, rounded outward;
  - for a font without outlines, the box of the bitmap that [TryGetAnyBitmapGlyph](cref:Meziantou.Framework.Fonts.FontFace.TryGetAnyBitmapGlyph) finds for the glyph at the largest size (see [Bitmap glyphs](#bitmap-glyphs)), when that bitmap gives its size. The JPEG and TIFF images of `sbix` do not: their glyphs have no box.
- The [DecodeOutline](cref:Meziantou.Framework.Fonts.FontFace.DecodeOutline) overload that takes a size uses the bitmaps of one bit per pixel of the font (`EBDT`, `bdat`): a rectangle per run of pixels of a row. A font loaded with `useEmbeddedBitmaps` uses the strike made for exactly that size; a font without outlines uses the strike that suits any size (see [Bitmap glyphs](#bitmap-glyphs)).

## Hint outlines

At small sizes, an outline scaled exactly puts its edges across pixels. [GlyphHinter](cref:Meziantou.Framework.Fonts.GlyphHinter) decodes outlines fitted to the pixel grid of a size:

- [GlyphHinting.Light](cref:Meziantou.Framework.Fonts.GlyphHinting.Light) aligns the outlines along the vertical axis, without the instructions of the font, for any outline format.
- [GlyphHinting.Full](cref:Meziantou.Framework.Fonts.GlyphHinting.Full) uses the hints of the font, and makes the advances whole pixels:
  - TrueType outlines: the instructions of the font, along both axes. An instance of a variable font is hinted with its own outlines and control values (the `cvar` table). Instructions that break a rule of the specification leave the glyph, or the font when they are in its programs, unhinted.
  - CFF and CFF2 outlines: the horizontal stem hints of each glyph (with the hint masks that replace them along the outline) and the alignment zones of the font (`BlueValues`, `OtherBlues`, `BlueScale`, `BlueShift`, `BlueFuzz`), along the vertical axis. The edges of the stems in a zone go to the zone, the other stems are a whole number of pixels thick, and the overshoots of the zones are suppressed at small sizes. A glyph without stem hints is not changed.

  [Hinting](cref:Meziantou.Framework.Fonts.GlyphHinter.Hinting) gives the mode that is used: [Light](cref:Meziantou.Framework.Fonts.GlyphHinting.Light) for TrueType outlines without instructions, whose programs cannot be run, or drawn at more than 256 pixels per font unit.

[GlyphHinter.Create](cref:Meziantou.Framework.Fonts.GlyphHinter.Create) prepares a font at a size, and [DecodeOutline](cref:Meziantou.Framework.Fonts.GlyphHinter.DecodeOutline) gives the hinted outline of a glyph and its advance in pixels. A hinter keeps the state of the programs of the font: use it for one operation at a time, and dispose it.

## Color glyphs

Some fonts have glyphs with their own colors, such as emoji. [HasColorGlyphs](cref:Meziantou.Framework.Fonts.FontFace.HasColorGlyphs) tells whether a font has some, and [IsColorGlyph](cref:Meziantou.Framework.Fonts.FontFace.IsColorGlyph) whether a glyph is one.

- [BuildColorGlyph](cref:Meziantou.Framework.Fonts.FontFace.BuildColorGlyph) gives the display list of a glyph of a `COLR` table, with the colors of a palette: layers, paints, gradients and compositions to draw. [PaletteCount](cref:Meziantou.Framework.Fonts.FontFace.PaletteCount), [TryGetPaletteColor](cref:Meziantou.Framework.Fonts.FontFace.TryGetPaletteColor) and [GetPaletteType](cref:Meziantou.Framework.Fonts.FontFace.GetPaletteType) read the palettes of the `CPAL` table. A table whose palettes have more colors than its color records is left out, and the palettes after the first 2^20 colors (1,048,576) of all the palettes together are ignored: palettes can share their colors, and a small table could otherwise declare billions.
- The glyphs of the `sbix` and `CBDT` tables are images: see [Bitmap glyphs](#bitmap-glyphs).
- [TryGetSvgGlyph](cref:Meziantou.Framework.Fonts.FontFace.TryGetSvgGlyph) finds the SVG document that describes a glyph of an `SVG ` table, and [GetSvgDocument](cref:Meziantou.Framework.Fonts.FontFace.GetSvgDocument) gives its text, expanded when the font compresses it with gzip. [HasSvgGlyphs](cref:Meziantou.Framework.Fonts.FontFace.HasSvgGlyphs) tells whether a font has such glyphs.

A document can describe several glyphs: the element of a glyph has the identifier `glyph` followed by the glyph identifier, and the glyph is drawn as a `use` element that refers to it would draw it, in font units with the y axis going down from the baseline. Drawing the document is up to you:

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/FontTests.cs;region=Fonts_SvgDocument;format=md-fenced-code-block;dedent=true -->
```csharp
static string? GetSvgDocument(FontFace face, char character)
{
    var glyph = face.MapCodePoint(character);
    if (!face.TryGetSvgGlyph(glyph, out var svgGlyph))
        return null; // no SVG description: the glyph is drawn from its outline, or from another color table

    // The text of the document, expanded when the font compresses it. The document can describe several glyphs
    // (FirstGlyphId to LastGlyphId): the element of this one has the identifier "glyph" + GlyphId.
    return Encoding.UTF8.GetString(face.GetSvgDocument(svgGlyph).Span);
}
```
<!-- endref -->

A font that has a malformed list of documents is read without its `SVG ` table: its glyphs are then outlines. A compressed document that is malformed throws an [InvalidFontException](cref:Meziantou.Framework.Fonts.InvalidFontException) when it is read. The font keeps nothing: a compressed document is expanded at each call, and is bounded as the work of a glyph is. A document whose text, or compressed form, is larger than 16 bytes per operation of [MaxGlyphComplexity](cref:Meziantou.Framework.Fonts.FontResourceLimits.MaxGlyphComplexity) (16 MiB by default) throws a [FontResourceLimitException](cref:Meziantou.Framework.Fonts.FontResourceLimitException) before it is expanded.

To draw color glyphs without writing a renderer, use [the text API of Meziantou.Framework.Imaging](../Imaging/08-Text/02-Fonts.md#color-glyphs).

## Bitmap glyphs

Some fonts give glyphs as images, in strikes made for a number of pixels per em: images in color (`sbix`, `CBDT`) and bitmaps without colors (`EBDT`, `bdat` in the fonts of Apple). A font can have no outlines at all: its [Outlines](cref:Meziantou.Framework.Fonts.FontFace.Outlines) is [None](cref:Meziantou.Framework.Fonts.FontOutlineKind.None), and [IsBitmapOnly](cref:Meziantou.Framework.Fonts.FontFace.IsBitmapOnly) tells that its glyphs are bitmaps. Its metrics, character map and layout tables are read like those of any font; a font of Apple without outlines can have a `bhed` table instead of `head`.

- [TryGetBitmapGlyph](cref:Meziantou.Framework.Fonts.FontFace.TryGetBitmapGlyph) finds the image of a glyph a renderer draws as an image, in the strike that suits a size (the smallest one that is at least as large, else the largest one; for `sbix`, among the strikes that have the glyph): the images of `sbix` and `CBDT`, and the bitmaps of several bits per pixel of `EBDT` when the font uses them. [HasBitmapGlyphs](cref:Meziantou.Framework.Fonts.FontFace.HasBitmapGlyphs) tells whether a font has some.
- [TryGetAnyBitmapGlyph](cref:Meziantou.Framework.Fonts.FontFace.TryGetAnyBitmapGlyph) finds the image of a glyph in any of these tables, the bitmaps of one bit per pixel included. Both count the records of the tables they search against [MaxGlyphComplexity](cref:Meziantou.Framework.Fonts.FontResourceLimits.MaxGlyphComplexity), and throw [FontResourceLimitException](cref:Meziantou.Framework.Fonts.FontResourceLimitException) beyond it.
- A [BitmapGlyph](cref:Meziantou.Framework.Fonts.BitmapGlyph) gives the strike, the placement of the image and its format ([BitmapGlyph.Format](cref:Meziantou.Framework.Fonts.BitmapGlyph.Format)). The PNG, JPEG and TIFF images are encoded data in the font, at [Offset](cref:Meziantou.Framework.Fonts.BitmapGlyph.Offset): decoding them is up to you ([Font.DecodeBitmapGlyph](../Imaging/08-Text/02-Fonts.md#bitmap-glyphs) of Meziantou.Framework.Imaging does it). When [IsMirrored](cref:Meziantou.Framework.Fonts.BitmapGlyph.IsMirrored) is `true`, swap the left and the right of the decoded image: the color emoji font of macOS draws some people who face right as the mirror image of another glyph.
- The pixels that are not encoded, [Mask](cref:Meziantou.Framework.Fonts.BitmapGlyphFormat.Mask) (a coverage of 1, 2, 4 or 8 bits, drawn with the color of the text) and [Bgra](cref:Meziantou.Framework.Fonts.BitmapGlyphFormat.Bgra) (colors of 32 bits), are decoded by [DecodeBitmap](cref:Meziantou.Framework.Fonts.FontFace.DecodeBitmap), with the glyphs a glyph is made of (image formats 8 and 9): an image of [Width](cref:Meziantou.Framework.Fonts.BitmapGlyph.Width) by [Height](cref:Meziantou.Framework.Fonts.BitmapGlyph.Height) pixels.
- [ColorGlyph.FromImage](cref:Meziantou.Framework.Fonts.ColorGlyph.FromImage) and [ColorGlyph.FromMask](cref:Meziantou.Framework.Fonts.ColorGlyph.FromMask) make the display list that draws a decoded image, in its colors or in the color of the text.
