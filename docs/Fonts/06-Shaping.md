---
title: Shaping
description: Turn a run of text into the glyphs of a font and their positions, with the features of the font, in any script and direction.
---

Shaping turns characters into positioned glyphs: the font chooses the forms of the letters that join, makes ligatures, places the marks and kerns the pairs. A renderer draws the glyphs of shaping, not the glyphs of the character map.

## Shape a run

[TextShaper.AddText](cref:Meziantou.Framework.Fonts.TextShaper.AddText) puts the characters of a text in a [GlyphBuffer](cref:Meziantou.Framework.Fonts.GlyphBuffer), and [TextShaper.Shape](cref:Meziantou.Framework.Fonts.TextShaper.Shape) replaces them with the glyphs of the font and their positions:

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/TextShaperTests.cs;region=Fonts_Shape;format=md-fenced-code-block;dedent=true -->
```csharp
static string Shape(FontFace face, string text, params ReadOnlySpan<ShapingFeature> features)
{
    var buffer = new GlyphBuffer(face.Data.Limits);
    TextShaper.AddText(buffer, text);
    TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft: false, features);

    // Each glyph: its identifier, the index of the first character of its cluster, and its advance in font units
    var glyphs = new List<string>();
    for (var i = 0; i < buffer.Length; i++)
    {
        glyphs.Add(string.Create(CultureInfo.InvariantCulture, $"{buffer.Info[i].Glyph}@{buffer.Info[i].Cluster}+{buffer.Positions[i].XAdvance}"));
    }

    return string.Join(' ', glyphs);
}

// The pair "AV" is kerned: the advance of A is reduced
Assert.Equal("34@0+599 55@1+600", Shape(face, "AV"));

// The features to turn on or off, besides the default ones
Assert.Equal("34@0+639 55@1+600", Shape(face, "AV", new ShapingFeature("kern", 0)));
```
<!-- endref -->

For each glyph, the buffer has:

- `Info[i].Glyph`, the glyph to draw, and `Info[i].Cluster`, the index of the first character of its cluster in the text. The glyphs that shaping ties together (a ligature, a letter and its marks) share a cluster: a caret, a selection or a line break never separates them. A cluster always starts at a character of its own: when shaping moves a character into the cluster before it (an Indic syllable that draws a joiner before its anusvara), the glyphs of the characters that followed it in its cluster join that cluster too.
- `Positions[i].XAdvance` and [YAdvance](cref:Meziantou.Framework.Fonts.GlyphPosition.YAdvance), how far the pen moves after the glyph, and [XOffset](cref:Meziantou.Framework.Fonts.GlyphPosition.XOffset) and [YOffset](cref:Meziantou.Framework.Fonts.GlyphPosition.YOffset), where the glyph is drawn from the pen. They are in font units.

`Info[i].IsUnsafeToBreak` marks the glyphs before which the text cannot be broken without shaping both parts again: what the font did there depends on the characters on both sides, such as joined letters, a kerned pair, a mark placed on the glyph before it, the digits of a fraction or the forms of a syllable. Where a line can end before the first glyph of a cluster that is not marked, shaping the text before it and the text from it apart gives the same glyphs and positions: a layout can cut the glyphs there instead of shaping the two parts again.

## Draw the glyphs

Draw each glyph at the pen position plus its offset, then move the pen by its advance. This example shapes Arabic text, and draws its glyphs with the drawing API of [Meziantou.Framework.Imaging](../Imaging/07-Drawing/01-Overview.md), through an [OutlineSink](cref:Meziantou.Framework.Fonts.OutlineSink) that adds the outlines to a path (see [Glyphs](04-Glyphs.md#decode-an-outline)):

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/Documentation/DocumentationImageTests.cs;region=Fonts_PathSink;format=md-fenced-code-block;dedent=true -->
```csharp
// Adds the outline of a glyph to a path, scaled from font units: the y axis of a font goes up, the one of an image down
private sealed class PathSink(VectorPathBuilder builder, double originX, double originY, double scale) : OutlineSink
{
    public override void MoveTo(double x, double y) => builder.MoveTo(X(x), Y(y));

    public override void LineTo(double x, double y) => builder.LineTo(X(x), Y(y));

    public override void QuadraticTo(double controlX, double controlY, double x, double y) => builder.QuadraticBezierTo(X(controlX), Y(controlY), X(x), Y(y));

    public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => builder.CubicBezierTo(X(control1X), Y(control1Y), X(control2X), Y(control2Y), X(x), Y(y));

    public override void Close() => builder.Close();

    private double X(double x) => originX + (x * scale);

    private double Y(double y) => originY - (y * scale);
}
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/Documentation/DocumentationImageTests.cs;region=Fonts_DrawShapedText;format=md-fenced-code-block;dedent=true -->
```csharp
static VectorPath ShapeToPath(FontFace face, string text, double size, PointD origin)
{
    // Arabic is written from right to left, with joined letters: shaping chooses the form of each letter
    var buffer = new GlyphBuffer(face.Data.Limits);
    TextShaper.AddText(buffer, text);
    TextShaper.Shape(buffer, face, UnicodeScript.Arabic, OpenTypeLanguage.GetTags("ar"), isRightToLeft: true, features: []);

    // The glyphs are in the order they are drawn, from the left; positions are in font units
    var scale = size / face.UnitsPerEm;
    var builder = new VectorPathBuilder();
    using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("outline"));
    var penX = 0;
    for (var i = 0; i < buffer.Length; i++)
    {
        var position = buffer.Positions[i];
        var x = origin.X + ((penX + position.XOffset) * scale);
        var y = origin.Y - (position.YOffset * scale);
        var budget = new GlyphBudget(face.Data.Limits);
        face.DecodeOutline(buffer.Info[i].Glyph, new PathSink(builder, x, y, scale), scratch, ref budget);
        penX += position.XAdvance;
    }

    return builder.Build();
}

// "Hello, world" in Arabic, drawn with the drawing API of Meziantou.Framework.Imaging
var text = "\u0645\u0631\u062D\u0628\u0627 \u0628\u0627\u0644\u0639\u0627\u0644\u0645";
using var image = new Image<Rgba32>(220, 80, Colors.White);
image.Draw(canvas => canvas.Fill(Colors.Black, ShapeToPath(face, text, size: 40, origin: new PointD(16, 52))));
```
<!-- endref -->

![The words "Hello, world" in Arabic, with joined letters, written from right to left](images/DrawShapedText.png)

The glyphs of a right-to-left run are given in the order they are drawn, from the left; their clusters decrease.

## Runs

A run has one font, one script, one language and one direction. [TextShaper.SplitRuns](cref:Meziantou.Framework.Fonts.TextShaper.SplitRuns) splits a line of text into [ShapingRun](cref:Meziantou.Framework.Fonts.ShapingRun) values of one script and one level of the bidirectional algorithm, in the order they are displayed from left to right:

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/TextShaperTests.cs;region=Fonts_SplitRuns;format=md-fenced-code-block;dedent=true -->
```csharp
// English, then Hebrew with a number: the runs are given from left to right
var text = "Hi \u05E9\u05DC\u05D5\u05DD 42";
var runs = TextShaper.SplitRuns(text);

Assert.Equal(
[
    new ShapingRun(Index: 0, Length: 3, UnicodeScript.Latin, BidiLevel: 0),
    new ShapingRun(Index: 8, Length: 2, UnicodeScript.Hebrew, BidiLevel: 2),
    new ShapingRun(Index: 3, Length: 5, UnicodeScript.Hebrew, BidiLevel: 1),
], runs);

// Each run is shaped on its own, with its script and its direction
Assert.True(runs[2].IsRightToLeft);
```
<!-- endref -->

It combines:

- the script runs of [Unicode.EnumerateScriptRuns](cref:Meziantou.Framework.Unicode.EnumerateScriptRuns) (see [Scripts](../Unicode/04-Scripts.md#split-a-text-into-runs-of-one-script));
- the levels of [UnicodeBidi](cref:Meziantou.Framework.UnicodeBidi), a run having one level (see [Bidirectional text](../Unicode/11-BidirectionalText.md)).

Split the runs further by the characters the font has: give the others to another font.

| Parameter of [Shape](cref:Meziantou.Framework.Fonts.TextShaper.Shape) | Description |
| --- | --- |
| `script` | The [UnicodeScript](cref:Meziantou.Framework.UnicodeScript) of the run: it selects the shaping model and the script of the layout tables |
| `languages` | The OpenType tags of the language, by order of preference: `OpenTypeLanguage.GetTags("ar")`; empty for the default language system |
| `isRightToLeft` | The run is laid out from right to left |
| `features` | The features to turn on or off, besides the default ones |
| `isVertical` | The run is laid out from top to bottom, its glyphs upright, with the vertical forms of the font |
| `scratch` | The working storage that measures the outlines of a font without vertical origins, for a vertical run |
| `cache` | A [ShapingCache](cref:Meziantou.Framework.Fonts.ShapingCache) the runs of a layout share; [Trim](cref:Meziantou.Framework.Fonts.ShapingCache.Trim) it before keeping it for the next layout |
| `areCharactersMirrored` | The characters of a right-to-left run are already replaced by their mirrored forms |

When a run is a part of a longer text, give the characters around it with [GlyphBuffer.SetContext](cref:Meziantou.Framework.Fonts.GlyphBuffer.SetContext): the letters of a joining script take the forms they have in the whole text.

## Reuse what shaping computes

Give the same [ShapingCache](cref:Meziantou.Framework.Fonts.ShapingCache) to every call to [Shape](cref:Meziantou.Framework.Fonts.TextShaper.Shape). Without a cache, each call reads the features and the lookups of the font again to know which ones apply to the run, which often takes longer than shaping a word. With one, this is done once for each font and settings.

- Use a cache for one shaping at a time: give each thread its own.
- Call [Trim](cref:Meziantou.Framework.Fonts.ShapingCache.Trim) at the end of a layout when you keep the cache for the next one.
- The glyphs and the positions are the same with and without a cache.
- What a cache keeps is bounded: see [Limits](#limits).

## Features

The features applied to every horizontal run are the ones the OpenType specification asks for by default: `ccmp`, `locl`, `rlig`, `calt`, `clig`, `liga`, `rclt`, the direction features, the fractions around a fraction slash, and `abvm`, `blwm`, `mark`, `mkmk`, `curs`, `dist` and `kern` for positioning. Complex scripts add the features of their shaping model.

A [ShapingFeature](cref:Meziantou.Framework.Fonts.ShapingFeature) turns a feature on (1) or off (0), or selects an alternate (a larger value), for the whole run or for the clusters between [Start](cref:Meziantou.Framework.Fonts.ShapingFeature.Start) and [End](cref:Meziantou.Framework.Fonts.ShapingFeature.End):

- `new ShapingFeature("liga", 0)` turns the ligatures off;
- `new ShapingFeature("smcp")` turns the small capitals on;
- `new ShapingFeature(ShapingFeature.ToTag("salt"), 2, start, end)` selects the second stylistic alternate of a range.

Outside of the range, a feature has the value it has when it is not set: the default features and the ones of the shaping model of the script stay on, and the others stay off.

The values are limited to 255: a larger value is 255. When several features of a font share a lookup of alternates, the largest value of these features at a glyph selects the alternate. The glyphs have a limited room for the features that differ along a run or select an alternate: 27 bits, or 20 in the scripts whose letters join or form syllables. A value of 1 takes one bit, and a value of 255 takes eight. A feature that does not fit, in the order they are given, is applied as if it was not set. The features that are on or off for the whole run take no room.

## Fonts of Apple systems

The fonts made for macOS and iOS often shape text with the tables of Apple Advanced Typography instead of `GSUB` and `GPOS`. [Shape](cref:Meziantou.Framework.Fonts.TextShaper.Shape) uses them without any setting:

- `morx`: the substitutions, ligatures, insertions and reorderings of the font. A font that has this table is shaped with it, whatever its `GSUB` table has; the shaping models of the scripts are not applied, as the table does their work. The marks keep the advances the font gives them; without positioning table, they are placed from the shapes of the glyphs, as for any font, unless the font places them itself. A mark placed this way has no advance: the text after it does not move.
- `kerx`: the kerning of pairs, in context, and the placement of a glyph by an anchor point (`ankr`). It is used instead of `GPOS` when the font has no `GSUB` table or is shaped with `morx`.
- `feat`: the features the font has. An OpenType feature you give to [Shape](cref:Meziantou.Framework.Fonts.TextShaper.Shape) selects the matching setting of the font (`liga` the common ligatures, `smcp` the small capitals, `ss01` the first stylistic set, `-liga` turns them off), when the font lists that feature. The features applied by default select nothing: what the font does by default is what it was made to do.
- `trak`: the spacing of the size of the text. Give the size in points with the `pointSize` argument of [Shape](cref:Meziantou.Framework.Fonts.TextShaper.Shape): every glyph that takes room gets the space the font asks for at that size. Without size, the text has no tracking.

## Limits

The glyphs of a shaped text are bounded by [FontResourceLimits.MaxTextGlyphs](cref:Meziantou.Framework.Fonts.FontResourceLimits.MaxTextGlyphs), and the work of the lookups of the font is in proportion with the text: a font cannot make shaping run without end. [Shape](cref:Meziantou.Framework.Fonts.TextShaper.Shape) throws [InvalidFontException](cref:Meziantou.Framework.Fonts.InvalidFontException) for a malformed layout table, or for one that asks for far more work than a font can need (lookups, conditions, comparisons of glyphs). A valid font with contextual rules can also reach this limit with an unusual text, such as a thousand joined letters without a space: handle the exception when you shape a text that you do not control. It also throws [FontResourceLimitException](cref:Meziantou.Framework.Fonts.FontResourceLimitException) when the glyphs exceed the limit.

A [ShapingCache](cref:Meziantou.Framework.Fonts.ShapingCache) is bounded too, even when it is never trimmed: what it computes from each layout table of a font takes a work in proportion with the size of the table and at most 8 MiB, and it keeps at most 256 plans of a font (one per settings of its runs). Beyond them, the lookups are tried at more glyphs, with the same results. It keeps the 512 faces used last, or fewer of them when they take more than about 64 MiB together: each instance of a variable font is a face. A face that comes back after it was dropped is computed again. A cache keeps the data of the fonts it refers to in memory: drop the cache to release them.
