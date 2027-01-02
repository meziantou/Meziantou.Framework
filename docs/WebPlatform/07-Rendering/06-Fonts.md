---
title: Fonts
description: The fonts bundled with the library, the web fonts of the pages, and the fonts installed on the machine.
---

The fonts decide the size of the text, so they change the layout as well as the pixels. By default, a page only uses the fonts bundled with the library and its own web fonts: the same page gives the same layout and the same screenshots on every machine.

## Bundled fonts

| Family | Font | Metric-compatible with |
| --- | --- | --- |
| `serif` (the default) | Tinos | Times New Roman |
| `sans-serif` | Arimo | Arial |
| `monospace` | Cousine | Courier New |
| `math` | STIX Two Math | |

The bundled fonts cover the Latin, Greek and Cyrillic scripts, in regular, bold, italic and bold italic. A page that names `Arial`, `Helvetica`, `Times New Roman`, `Times`, `Courier New` or `Courier` gets the metric-compatible bundled font: its text has the same size as with the original font. `cursive` and `fantasy` use the serif font, as on a system that has no such font. `emoji` has no bundled font.

By default, the characters that no font of the page and no bundled font has are not drawn: the emoji and the text of the other scripts (Chinese, Japanese, Korean, Arabic, Hebrew, Devanagari, Thai...) leave empty space. Give the page a web font that has them, or use the fonts of the machine.

## Web fonts

The `@font-face` rules of the pages load their fonts through the [DocumentLoader](cref:Meziantou.Framework.WebPlatform.Dom.DocumentLoader) (TrueType, OpenType, WOFF and WOFF2), and `document.fonts` (the CSS Font Loading API) loads them from scripts. A font face can also come from data (`new FontFace(name, bytes)`).

The font faces of a family are chosen by the [font matching algorithm](https://drafts.csswg.org/css-fonts-4/#font-matching-algorithm) of CSS Fonts 4: the width first, then the style, then the weight. An oblique style, `oblique 0deg` included, prefers an oblique face of any angle to an italic face, as the [CSS Working Group resolved](https://github.com/w3c/csswg-drafts/issues/9389). `normal` prefers an italic face to an oblique face of a negative angle. `oblique 0deg` still serializes as `normal`, as in browsers.

## Fonts of the machine

[BrowsingContextOptions.UseSystemFonts](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.UseSystemFonts) lets `font-family` and `local()` name the fonts installed on the machine:

<!-- ref:../../../samples/Meziantou.Framework.WebPlatform.Samples/ReadmeExamples.cs;region=WebPlatform_SystemFonts;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    UseSystemFonts = true, // font-family and local() can name the fonts installed on the machine
    RenderingBackend = new ImagingRenderingBackend(),
});

context.Navigate("https://example.com/", _ => """<p style="font-family: 'Segoe UI', sans-serif">Hello</p>""");
using var screenshot = context.TakeScreenshot(); // the pixels depend on the fonts of the machine
```
<!-- endref -->

- The bundled fonts keep their names and the generic families: only the families that the bundled fonts do not have come from the machine, and the default font does not change.
- The characters that neither the fonts of the page nor the bundled fonts have are drawn with a font of the machine that has them, as browsers do: the fonts that browsers use for emoji and for the scripts on macOS, Windows and Linux first (such as PingFang SC, Microsoft YaHei, Noto Sans CJK, Geeza Pro, Nirmala UI), then any other installed font. The first emoji drawn on macOS loads its color emoji font, which stays in memory (about 190 MB) until the process ends. A font of the machine larger than 256 MB is skipped.
- A font whose file cannot be read when a page needs it, for example because another process locks it, is skipped for that page. The pages loaded later use it once its file can be read.
- The layout and the screenshots then depend on the machine. Keep it off when you compare screenshots, or when the pages are untrusted.
