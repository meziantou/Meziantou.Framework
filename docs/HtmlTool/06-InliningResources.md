---
title: Inlining resources
description: Replace the references to local scripts, style sheets and images with their content, to get a single-file page.
---

`inline-resources` copies the local files that a page references into the page itself. The result is one file that works without its folder: a report to send by email, a page to archive, or an offline page.

## Inline the resources of a page

This page references a style sheet, a script and an image that exist next to it:

<!-- ref:../../tests/Meziantou.Framework.Html.Tool.Tests/Examples/InlineResources/index.html;format=md-fenced-code-block;language=html -->
```html
<link rel="stylesheet" href="site.css">
<script src="app.js"></script>
<img src="logo.svg" alt="Logo">
```
<!-- endref -->

```bash
meziantou.html inline-resources --single-file index.html --resource-patterns "*.css"
```

The tool writes `Updated 3 nodes in 'index.html'`, and the page becomes:

<!-- ref:../../tests/Meziantou.Framework.Html.Tool.Tests/Examples/InlineResources/index.expected.html;format=md-fenced-code-block;language=html -->
```html
<style>body { margin: 0; }
</style>
<script>console.log("Hello");
</script>
<img src="data:image/svg+xml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHdpZHRoPSIxNiIgaGVpZ2h0PSIxNiI+PGNpcmNsZSBjeD0iOCIgY3k9IjgiIHI9IjgiLz48L3N2Zz4K" alt="Logo">
```
<!-- endref -->

- A `script` element loses its `src` attribute (`href` in an SVG) and gets the content of the file as its text. When this would change how the script runs, it gets a `data:` URL instead: see [Scripts](#scripts).
- A `link` element is replaced by a `style` element that holds the content of the file. Its other attributes, such as `media`, are not kept.
- Any other element gets a `data:` URL, with the content of the file encoded in base64 and the media type of its extension (`application/octet-stream` for an unknown extension). The fragment of the URL is kept: `sprite.svg#icon` becomes `data:image/svg+xml;base64,…#icon`.

The final line break of the script and of the style sheet is kept.

## Options

| Option | Description |
| --- | --- |
| `--resource-patterns <patterns>` | Required. Its value is not used by the current version: see below. |
| `--single-file`, `--file-pattern`, `--root-directory` | The files to update: see [Selecting files](03-SelectingFiles.md). |

`--resource-patterns` is required, and takes one or more values, but the command does not read them: every local file that the page references is inlined, whatever its name. In the example, the script and the image are inlined although the pattern is `*.css`.

## Which references are inlined

As for [appending versions](05-AppendingVersions.md#which-urls-get-a-version), the tool reads the `src`, `href` and `poster` attributes of all the elements, and inlines the files that exist in the [folder of the resources](03-SelectingFiles.md#the-folder-of-the-resources). External URLs, anchors and missing files are not changed. A file is written only when at least one reference was inlined.

The SVG `use` elements (`<use href="sprite.svg#icon">`) are not changed either: browsers do not display a `use` element that references a `data:` URL.

## Scripts

A script keeps its `src` attribute, with a `data:` URL that holds the content of the file, when it cannot be the text of the element:

- it has a `defer` or an `async` attribute, which browsers ignore on a script without `src`: the script would run before the page is parsed. A module (`type="module"`) is always deferred, so its text is inlined;
- it contains `</script`, or `<!--` followed by `<script`, which change where the element ends;
- it contains a character that the [encoding of the page](07-OutputFormatAndEncoding.md#encoding) cannot represent.

## Style sheets

In a style sheet, `</style` is written `<\/style`, and a character that the encoding of the page cannot represent is written as a CSS escape, such as `\65E5`. Both have the same meaning in the strings, URLs and comments of CSS.

## Pitfalls

- Every `link` element that references a local file becomes a `style` element, whatever its `rel`: a `<link rel="icon" href="favicon.ico">` is replaced by a `style` element that holds the content of the icon, read as text. Add such links after you run the command.
- A link to another local page (`<a href="about.html">`) gets a `data:` URL with the content of that page.
- The URLs inside the inlined files are not changed: a style sheet that references `../fonts/font.woff2` resolves it from the page, not from the folder of the style sheet.
- A large image makes a large page: base64 is a third larger than the file.
- A module that is inlined as a `data:` URL cannot import another module with a relative URL.
- A content security policy that does not allow the `data:` URLs or the inline scripts blocks the inlined resources.
