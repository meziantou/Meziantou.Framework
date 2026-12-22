---
title: Layout and geometry
description: Read the positions and the sizes of the elements, find the element at a point, scroll, and observe the changes of size and visibility.
---

The library lays the pages out as a browser does: blocks and inline text, floats, flexbox, grid, tables, positioning, multi-column, writing modes, SVG and MathML. It also supports features that the browsers do not have, such as the text that [wraps around positioned boxes](#text-around-positioned-boxes). The layout is internal: it runs when a web API needs the geometry, and its results are read through the APIs of the browsers.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Dom/CssomViewTests.cs;region=WebPlatform_Geometry;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    Viewport = new ViewportOptions { Width = 800, Height = 600 },
});

var document = context.Navigate("https://example.com/", _ => """
    <!DOCTYPE html>
    <style>
      body { margin: 0 }
      header { height: 60px }
      .sidebar { position: absolute; top: 60px; width: 25%; height: 300px }
    </style>
    <header>Title</header>
    <div class="sidebar">Menu</div>
    """);

// The layout runs when the geometry is read
var sidebar = document.QuerySelector(".sidebar")!;
var rect = sidebar.GetBoundingClientRect();
Assert.Equal((0, 60, 200, 300), (rect.X, rect.Y, rect.Width, rect.Height));
Assert.Same(sidebar, document.ElementFromPoint(100, 100));

// A new viewport size lays the document out again
context.Viewport = new ViewportOptions { Width = 1200, Height = 600 };
Assert.Equal(300, sidebar.GetBoundingClientRect().Width);
```
<!-- endref -->

## Formulas

The `math` elements are laid out with MathML Core, as in the browsers, and with these features of MathML that the browsers do not all have:

- `menclose` draws its notations: `box`, `roundedbox`, `circle`, `longdiv`, `actuarial`, the sides, the strikes and the arrows.
- `columnalign`, `rowalign` and `align` align the contents of an `mtable`.
- `overflow="linebreak"` on a `math` element breaks a formula that is too wide before its operators (after them with `linebreakstyle="after"`). `linebreak="newline"` on an `mo` or an `mspace` always starts a new line. Without these attributes, a wide formula overflows its container.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Css/Layout/MathLayoutTests.cs;region=WebPlatform_MathLineBreaking;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext();
var document = context.Navigate("https://example.com/", _ => """
    <!DOCTYPE html>
    <div style="width: 100px">
      <math display="block" overflow="linebreak">
        <mtext>first term</mtext><mo>+</mo><mtext id="second">second term</mtext>
      </math>
    </div>
    """);

// The formula is too wide: the operator and the second term are on the next line
var first = document.QuerySelector("mtext")!.GetBoundingClientRect();
var second = document.GetElementById("second")!.GetBoundingClientRect();
Assert.True(second.Top >= first.Bottom);
```
<!-- endref -->

## The geometry APIs

| API | Returns |
| --- | --- |
| [GetBoundingClientRect()](cref:Meziantou.Framework.WebPlatform.Dom.Element.GetBoundingClientRect), [GetClientRects()](cref:Meziantou.Framework.WebPlatform.Dom.Element.GetClientRects) | The border box of an element in the viewport, transforms included, or the boxes of each fragment (the lines of an inline element) |
| [OffsetLeft](cref:Meziantou.Framework.WebPlatform.Dom.HtmlElement.OffsetLeft), [OffsetTop](cref:Meziantou.Framework.WebPlatform.Dom.HtmlElement.OffsetTop), [OffsetWidth](cref:Meziantou.Framework.WebPlatform.Dom.HtmlElement.OffsetWidth), [OffsetHeight](cref:Meziantou.Framework.WebPlatform.Dom.HtmlElement.OffsetHeight), [OffsetParent](cref:Meziantou.Framework.WebPlatform.Dom.HtmlElement.OffsetParent) | The position and the size of an element relative to its offset parent |
| [ClientWidth](cref:Meziantou.Framework.WebPlatform.Dom.Element.ClientWidth), [ClientHeight](cref:Meziantou.Framework.WebPlatform.Dom.Element.ClientHeight), [ScrollWidth](cref:Meziantou.Framework.WebPlatform.Dom.Element.ScrollWidth), [ScrollHeight](cref:Meziantou.Framework.WebPlatform.Dom.Element.ScrollHeight) | The size of the padding box and of the scrollable area |
| `ElementFromPoint(x, y)`, `ElementsFromPoint(x, y)` | The element at a point of the viewport, found by the hit testing of the browsers |
| `Window.GetComputedStyle(element)` | The used values: `width: 50%` reads as a length in pixels |
| [CheckVisibility()](cref:Meziantou.Framework.WebPlatform.Dom.Element.CheckVisibility) | Whether the element is rendered and visible |
| [InnerText](cref:Meziantou.Framework.WebPlatform.Dom.HtmlElement.InnerText) | The text as rendered, with the line breaks |

The hit testing follows the painting: a point where an element is clipped does not hit it. The `clip` and `clip-path` properties of an ancestor clip all its descendants, including the absolutely and fixed positioned ones whose containing block is outside of this ancestor. `overflow` only clips the descendants whose containing block is the ancestor or is in it.

The geometry is in CSS pixels. Changing the document, its styles or the viewport invalidates the layout, which runs again the next time a geometry API is called: read the geometry after a batch of changes, not between each change.

An `iframe` keeps its default size (300x150) whatever its document contains, unless both documents opt into [responsive sizing](https://drafts.csswg.org/css-sizing-4/#responsive-iframes): the `iframe` has `frame-sizing: content-height` (or another `content-*` value), and the embedded document has `<meta name="responsive-embedded-sizing" content="allow-origins=*">` in its `head` (the list of the origins allowed to embed it). The `iframe` then takes the size of the contents of its document once the document is loaded, and again when its scripts call `window.requestResize()`.

## Sizing values

The sizing properties (`width`, `height`, their `min-*` and `max-*` limits, the logical `inline-size` and `block-size` properties, and `flex-basis`) accept the values of [CSS Sizing 4](https://drafts.csswg.org/css-sizing-4/#sizing-values): lengths and percentages, `auto`, `min-content`, `max-content`, `fit-content`, `fit-content(<length-percentage>)`, `stretch` (and its prefixed names `-webkit-fill-available` and `-moz-available`), `stretch(<length-percentage>)`, `contain` and `calc-size()`.

`stretch(<length-percentage>)` sizes the margin box: the margins (`auto` margins count as zero) are taken off the argument, whatever the `box-sizing`, and the border box is never smaller than the borders and the paddings. With `width: stretch(200px); margin-right: 20px`, the border box is 180px wide. A percentage argument resolves against the containing block; when that size is not known, the value behaves as `auto` (as `none` for a maximum size). The margins do not apply to the table cells: the border box of a cell is the argument. `stretch()` values are interpolated by their argument in the animations and the transitions, and are not interpolated with the other sizing values.

## Scrolling

[Window.ScrollTo](cref:Meziantou.Framework.WebPlatform.Dom.Window.ScrollTo), [Element.ScrollTo](cref:Meziantou.Framework.WebPlatform.Dom.Element.ScrollTo), [Element.ScrollIntoView](cref:Meziantou.Framework.WebPlatform.Dom.Element.ScrollIntoView), [ScrollTop](cref:Meziantou.Framework.WebPlatform.Dom.Element.ScrollTop) and [ScrollLeft](cref:Meziantou.Framework.WebPlatform.Dom.Element.ScrollLeft) scroll the viewport and the scroll containers, with the `scroll` events, the scroll snapping and the scroll anchoring. The user input scrolls too: the wheel, a panning touch and the keys (see [User input](06-UserInput.md)).

## Observers

[ResizeObserver](cref:Meziantou.Framework.WebPlatform.Dom.ResizeObserver) and [IntersectionObserver](cref:Meziantou.Framework.WebPlatform.Dom.IntersectionObserver) report the changes of size and of visibility of the elements, and the lazy loading of the images and frames (`loading="lazy"`) follows the viewport. They are run by the rendering updates of the event loop: run the event loop to get their callbacks (see [Time and the event loop](07-TimeAndTheEventLoop.md)).

An observer created with `TrackVisibility` (Intersection Observer v2) also reports whether the target is visible (`IsVisible`): it is not when the target or an ancestor is transparent, filtered or transformed by more than a translation or an upscaling, or when content painted over the target covers a part of its intersection. The occluding content is what the page paints after the target: other boxes, text, images, the content of `svg` elements, the filtered backdrop of an element with a `backdrop-filter`, and the parts of an element painted outside of its box, such as shadows (`box-shadow`, `text-shadow`), filters (`blur()`, `drop-shadow()`, SVG filters) and outlines. The content of the SVG elements can be observed as well.

## Fonts and text

The text is measured with the fonts bundled with the library (Tinos for `serif`, Arimo for `sans-serif`, Cousine for `monospace`, metric-compatible with Times New Roman, Arial and Courier New), the web fonts of the page (`@font-face`), and, when you allow it, the fonts installed on the machine: see [Fonts](../07-Rendering/06-Fonts.md). The positions of the text are the same on every machine with the bundled fonts.

The hyphenation (`hyphens`) follows the typographic conventions of the content language (the `lang` attribute), which the browsers do not apply:

- The spelling changes at a hyphenation break: Dutch (`cafeetje` is `café-` `tje`, and the trema is removed at the start of the next line: `zeeën` is `zee-` `en`), Hungarian (`Összeg` is `Ösz-` `szeg`), Pinyin (`tú’àn` is `tú-` `àn`), Catalan (`col·lecció` is `col-` `lecció`), and the 1901 German orthography (`Zucker` is `Zuk-` `ker`).
- The hyphen of a compound word broken at its hyphen is repeated at the start of the next line in Pinyin and, with `hyphens: auto` or a soft hyphen before the hyphen, in Bosnian, Croatian, Czech, Polish, Portuguese, Serbian, Slovak, Slovenian, Sorbian and Spanish (`biało-czerwony` is `biało-` `-czerwony`).

By default, a line can break between any two Hangul syllables. With `word-break: keep-hangul`, Korean text only breaks where Latin text does, such as at the spaces, while the ideographs and the kana still break between any two characters. With `word-break: keep-all`, the words of all these scripts are kept together.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Css/Layout/TextLayoutTests.cs;region=WebPlatform_KeepHangul;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext();
var document = context.Navigate("https://example.com/", _ => """
    <div style="width: min-content"><span id="normal">한국어 텍스트</span></div>
    <div style="width: min-content; word-break: keep-hangul"><span id="keep">한국어 텍스트</span></div>
    """);

// A line per syllable with normal, a line per word with keep-hangul
Assert.Equal(6, document.GetElementById("normal")!.GetClientRects().Count);
Assert.Equal(2, document.GetElementById("keep")!.GetClientRects().Count);
```
<!-- endref -->

## SVG text in shapes

An SVG `text` element is laid out on one line, unless it is auto-wrapped: with `inline-size`, its lines are broken in a block of that width; with `shape-inside`, they are broken in shapes. The shapes are basic shapes (`circle()`, `ellipse()`, `polygon()`, `path()`...) or references to SVG shape elements (`url(#id)`), in the coordinates of the text. The text fills the first shape, then flows into the next ones:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Imaging.Tests/DocumentationImageTests.cs;region=WebPlatformImaging_SvgTextInShapes;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    Viewport = new ViewportOptions { Width = 360, Height = 200 },
    RenderingBackend = new ImagingRenderingBackend(),
});
var document = context.Navigate("https://example.com/", _ => """
    <style>body { margin: 0 }</style>
    <svg width="360" height="200" style="font: 13px sans-serif">
      <circle id="circle" cx="100" cy="100" r="90" fill="#e0f2fe" />
      <rect id="photo" x="20" y="70" width="70" height="60" fill="#94a3b8" style="shape-margin: 6px" />
      <rect id="box" x="200" y="10" width="150" height="180" fill="#fef3c7" />
      <!-- The text fills the circle around the photo, then overflows into the box -->
      <text style="shape-inside: url(#circle) url(#box); shape-subtract: url(#photo); shape-padding: 8px; text-align: center">
        The text of an SVG text element with shape-inside is wrapped in the shapes: the lines are broken where
        they fit, around the shapes of shape-subtract, and aligned by text-align. When the first shape is full,
        the text flows into the next one, and the text that does not fit in the last shape is not rendered.
      </text>
    </svg>
    """);
context.EventLoop.RunUntilIdle();

using var screenshot = context.TakeScreenshot();
```
<!-- endref -->

![Text wrapped in a circle around a gray rectangle, which continues in a yellow box](images/SvgTextInShapes.png)

- A line box is placed where it fits in the shape, from its top: the edges of the shapes are sampled every pixel, and a line is broken into several segments when a shape or `shape-subtract` cuts it.
- `shape-padding` insets the shapes, and `shape-subtract` removes shapes from them, each expanded by its own `shape-margin` (the one of the text element for a basic shape). Each property uses its first 64 values: the next ones are ignored.
- The segments are aligned by `text-align` (`justify` widens the spaces); `text-anchor` and the `x`, `y`, `dx`, `dy` and `rotate` attributes do not apply. The text that does not fit in the last shape is not rendered.

## Text around positioned boxes

The [CSS Exclusions](https://drafts.csswg.org/css-exclusions/) let the text flow around an absolutely positioned box, as it flows around a float, which the browsers do not support. `wrap-flow` on the absolutely positioned box makes it an exclusion: the lines of the text in its containing block (the nearest positioned ancestor, or the initial containing block) are shortened, or split in two around it:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Css/Layout/PositionedLayoutTests.cs;region=WebPlatform_WrapFlow;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    Viewport = new ViewportOptions { Width = 800, Height = 600 },
});

// The text of the article wraps around the absolutely positioned figure, on both of its sides
var document = context.Navigate("https://example.com/", _ => """
    <!DOCTYPE html>
    <style>
      body { margin: 0; font: 10px/1 Ahem }
      article { position: relative; width: 300px }
      figure { position: absolute; wrap-flow: both; left: 100px; top: 0; width: 100px; height: 30px; margin: 0 }
    </style>
    <article>
      <figure></figure>
      <span id="before">XXXXXXX</span> <span id="after">XXXXX</span>
    </article>
    """);

var before = document.GetElementById("before")!.GetBoundingClientRect();
var after = document.GetElementById("after")!.GetBoundingClientRect();
Assert.Equal((0, 0), (before.X, before.Y));
Assert.Equal((200, 0), (after.X, after.Y));
```
<!-- endref -->

- `wrap-flow` sets the sides of the box the text flows on: `both`, `start`, `end`, `minimum` (the side with the least space), `maximum` (the side with the most space), or `clear` (above and below the box only). The default, `auto`, does not make the box an exclusion.
- `wrap-through: none` on an element keeps its text from wrapping around the exclusions of its ancestors.
- The text of the elements that establish an independent formatting context (an inline block, a flex or grid item, a scroll container...) does not wrap around the exclusions of their ancestors.
