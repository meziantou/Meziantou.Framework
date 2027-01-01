---
title: Viewport and devices
description: Set the size of the viewport and the device pixel ratio, emulate a phone, the print media and the preferences of the user.
---

The viewport is the window of a browser in which the page is laid out. Its size is in CSS pixels, 800x600 by default. The media queries, the viewport units (`vw`, `vh`), the layout and the screenshots use it.

## Set the viewport

Set [BrowsingContextOptions.Viewport](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Viewport) when you create the browsing context, or [BrowsingContext.Viewport](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.Viewport) later: the styles and the layout follow the new viewport.

| [ViewportOptions](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions) | Effect |
| --- | --- |
| [Width](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.Width), [Height](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.Height) | The size of the viewport, in CSS pixels |
| [DevicePixelRatio](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.DevicePixelRatio) | The number of device pixels per CSS pixel: the `resolution` media feature and the size of the screenshots |
| [ScreenWidth](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.ScreenWidth), [ScreenHeight](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.ScreenHeight) | The size of the screen (`device-width`, and `screen.width` without [Screens](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Screens)): the viewport by default |
| [IsMobile](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.IsMobile), [HasTouch](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.HasTouch) | A mobile device: the `viewport` meta element sets the layout viewport; a touch screen: `pointer: coarse`, `hover: none` |
| [MaxTouchPoints](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.MaxTouchPoints) | The value of `navigator.maxTouchPoints` (by default, 1 with a touch screen, 0 otherwise) |
| [MediaType](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.MediaType) | `screen` (default) or `print` |
| [PreferredColorScheme](cref:Meziantou.Framework.WebPlatform.Dom.PreferredColorScheme), [PreferredContrast](cref:Meziantou.Framework.WebPlatform.Dom.PreferredContrast) | `prefers-color-scheme`, `prefers-contrast` |
| [PrefersReducedMotion](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.PrefersReducedMotion), [PrefersReducedTransparency](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.PrefersReducedTransparency) | `prefers-reduced-motion`, `prefers-reduced-transparency` |
| [ForcedColors](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.ForcedColors), [ForcedColorsTheme](cref:Meziantou.Framework.WebPlatform.Dom.ForcedColorsTheme) | The forced colors mode (`forced-colors: active`) and its palette |
| [ScrollbarsVisible](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.ScrollbarsVisible), [ScrollbarThickness](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.ScrollbarThickness) | Classic scrollbars, which take space in the layout, or overlay scrollbars |

[BrowsingContextOptions.UserAgent](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.UserAgent) sets `navigator.userAgent` and the `User-Agent` header of the requests.

[BrowsingContextOptions.Languages](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Languages) sets the preferred languages of the user: `navigator.languages`, the `Accept-Language` header of the requests, and the languages that the `systemLanguage` attribute of the SVG elements matches. With `["fr-FR"]`, an SVG `<switch>` element, which renders only its first child whose conditions match, renders the child with `systemLanguage="fr"`. An `<svg>` element of an HTML page whose conditions do not match generates no box: it is not painted and takes no space.

## Emulate a device

[DeviceDescriptor](cref:Meziantou.Framework.WebPlatform.Dom.DeviceDescriptor) describes a device with the names of the device descriptors of Playwright, and creates its viewport. The library has no list of devices: copy the values of the device you need.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Dom/CssomViewTests.cs;region=DeviceDescriptor_Example;format=md-fenced-code-block;dedent=true -->
```csharp
// The values of the "iPhone 13" device of Playwright
var iPhone13 = new DeviceDescriptor
{
    Width = 390,
    Height = 664,
    ScreenWidth = 390,
    ScreenHeight = 844,
    DevicePixelRatio = 3,
    IsMobile = true,
    HasTouch = true,
    UserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 15_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/15.0 Mobile/15E148 Safari/604.1",
};

using var context = new BrowsingContext(new BrowsingContextOptions
{
    Viewport = iPhone13.CreateViewport(),
    UserAgent = iPhone13.UserAgent,
});
var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><p>Hello</p>");

Assert.True(document.DefaultView!.MatchMedia("(pointer: coarse) and (max-device-width: 500px)").Matches);
Assert.Equal(iPhone13.UserAgent, document.DefaultView.Navigator.UserAgent);
```
<!-- endref -->

On a mobile device, the `<meta name="viewport">` element of the page sets the width of the layout viewport and the scale of the page, as in the mobile emulation of Chromium. The scale is `initial-scale`, or the scale that fits the contents in the device, clamped by `minimum-scale` and `maximum-scale`. With `user-scalable=no`, the page is not scaled down to fit wide contents. The user can zoom in further with a pinch, up to `maximum-scale`, unless `user-scalable=no` is set (see [Pinch zoom](06-UserInput.md#pinch-zoom)).

## Emulate the preferences of the user

The color scheme, the contrast and the reduced motion are preferences of the user that the pages read with media queries. Here, the same page in dark mode:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Imaging.Tests/DocumentationImageTests.cs;region=WebPlatformImaging_DarkColorScheme;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    Viewport = new ViewportOptions { Width = 360, Height = 140, PreferredColorScheme = PreferredColorScheme.Dark },
    RenderingBackend = new ImagingRenderingBackend(),
});

var document = context.Navigate("https://example.com/", _ => """
    <!DOCTYPE html>
    <meta name="color-scheme" content="light dark">
    <style>
      body { font-family: sans-serif }
      .notice { padding: 12px 16px; border-radius: 8px; background: #fef3c7; color: #78350f }
      @media (prefers-color-scheme: dark) {
        .notice { background: #422006; color: #fde68a }
      }
    </style>
    <p>The page follows the color scheme of the viewport.</p>
    <div class="notice">Maintenance on Sunday at 2 AM.</div>
    """);
context.EventLoop.RunUntilIdle();

Assert.True(context.Window.MatchMedia("(prefers-color-scheme: dark)").Matches);
using var screenshot = context.TakeScreenshot();
```
<!-- endref -->

![A dark page with light text and a dark amber notice about a maintenance on Sunday](images/DarkColorScheme.png)

The `color-scheme` meta element lets the browser colors (the canvas, the text, the form controls, the scrollbars) follow the dark scheme, as in a browser.

When the `color-scheme` meta element supports a single scheme (`dark`, `light`, `only dark`), `prefers-color-scheme` matches that scheme instead of the preference of the user, as in Firefox ([csswg-drafts#13377](https://github.com/w3c/csswg-drafts/issues/13377)). A page that supports both schemes follows the preference. When printing, only a scheme with `only` applies, and in the forced colors mode the palette decides:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Dom/BrowsingContextTests.cs;region=PreferredColorScheme_PageColorScheme;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    Viewport = new ViewportOptions { PreferredColorScheme = PreferredColorScheme.Light },
});
var document = context.Navigate("https://example.com/", _ => """
    <!DOCTYPE html>
    <meta name="color-scheme" content="dark">
    """);
var window = document.DefaultView!;

// The page only supports the dark color scheme
Assert.True(window.MatchMedia("(prefers-color-scheme: dark)").Matches);

// The page supports both color schemes: the preference of the user applies
document.QuerySelector("meta")!.SetAttribute("content", "light dark");
Assert.True(window.MatchMedia("(prefers-color-scheme: light)").Matches);
```
<!-- endref -->

## Print media

`MediaType = "print"` applies the print styles (`@media print`) to the page in the viewport. To print the pages themselves (the `@page` rules, the page breaks, one image or one PDF page per page), see [Printing pages](../07-Rendering/03-PrintingPages.md).
