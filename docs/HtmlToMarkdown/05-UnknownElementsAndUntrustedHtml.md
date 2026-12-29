---
title: Unknown elements and untrusted HTML
description: Keep, remove or unwrap the elements that Markdown cannot write, and convert HTML from untrusted sources safely.
---

## Choose what happens to unknown elements

An element that the converter does not know, such as `mark`, `abbr` or a custom element, has no Markdown syntax. `sub`, `sup`, `u`, `kbd`, `video`, `audio` and `iframe` are unknown elements too, unless [their option](03-ConvertedElements.md#subscript-superscript-underline-and-keyboard) chooses a syntax. [UnknownElementHandling](cref:Meziantou.Framework.UnknownElementHandling) chooses what an unknown element becomes:

<!-- ref:../../tests/Meziantou.Framework.HtmlToMarkdown.Tests/HtmlToMarkdownConverterTests.cs;region=HtmlToMarkdown_UnknownElements;format=md-fenced-code-block;dedent=true -->
```csharp
var html = "<p>Water is H<sub>2</sub>O</p>";

var passThrough = HtmlToMarkdown.Convert(html);
Assert.Equal("Water is H<sub>2</sub>O", passThrough);

var strip = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { UnknownElementHandling = UnknownElementHandling.Strip });
Assert.Equal("Water is HO", strip);

var keepContent = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { UnknownElementHandling = UnknownElementHandling.StripKeepContent });
Assert.Equal("Water is H2O", keepContent);
```
<!-- endref -->

| Value | Result |
| --- | --- |
| [PassThrough](cref:Meziantou.Framework.UnknownElementHandling.PassThrough) (default) | The element is written as raw HTML, with its attributes and its content. Markdown allows raw HTML, so a renderer that allows it displays the element. |
| [Strip](cref:Meziantou.Framework.UnknownElementHandling.Strip) | The element and its content are removed. |
| [StripKeepContent](cref:Meziantou.Framework.UnknownElementHandling.StripKeepContent) | The element is removed, and its content is converted. |

[Converted elements](03-ConvertedElements.md) lists the known elements. Whatever the option, `script`, `style` and `noscript` are removed with their content, also inside an element written as raw HTML.

A line that starts with an element written as raw HTML, such as `<address>` or a tag alone on its line, would start an HTML block: the renderer would read the rest of the block as raw HTML, code spans and link titles included. When other Markdown follows the element in the paragraph, the line starts with `&#32;`, a space that renders as the whitespace at the start of the line, and the element stays inline HTML. A paragraph that holds only the element stays an HTML block.

The text between the tags of inline HTML is read as Markdown. The characters of the text that Markdown would read as syntax are written as character references, which render the same in inline HTML and in an HTML block, where a backslash is not an escape: `<u>[a](b)</u>` becomes `<u>&#91;a&#93;(b)</u>`. The text does not become a link, an image, an emphasis or a code span, and the elements inside the element, such as `<a href="x">`, stay as they are. The syntax of the extensions of Markdig is covered too: `==`, `++`, `^`, `""`, `::`, the generic attributes (`{...}`), the abbreviations, the footnotes and the alphabetic lists. The characters that start nothing are not changed: `2 * 3`, `snake_case`, `a == b`. The extensions that replace characters by others, such as emojis and typographic quotes, still apply to this text when the renderer enables them. An email address is not changed either: as in the rest of the document, GitHub Flavored Markdown turns it into a link.

A browser does not decode the character references of the raw text elements, so their text cannot be escaped. `xmp` and `plaintext` are written as a `pre` element, which displays the same text. The content of `iframe`, `noembed` and `noframes`, which browsers do not display, is removed when it holds characters that Markdown or HTML could read as syntax.

HTML accepts names that Markdown does not read in a tag: `<o:p>` would be text, and `<st1:place>` a link. The tag of an element with such a name is removed, and its content is converted. An attribute whose name Markdown does not read, such as `@click`, is removed too. A name of an element holds letters, digits and `-`; a name of an attribute also holds `_`, `.` and `:`, and does not start with a digit, a `-` or a `.`.

## Convert untrusted HTML

The converter is not a sanitizer. With [PassThrough](cref:Meziantou.Framework.UnknownElementHandling.PassThrough), an unknown element keeps its attributes: event handlers such as `onclick` or `onerror`, and `javascript:` URLs, reach the Markdown. If the Markdown is rendered with raw HTML enabled, they run in the page that shows it.

Sanitize the HTML before you convert it. [Document.ParseHtml](cref:Meziantou.Framework.WebPlatform.Dom.Document.ParseHtml) of [Meziantou.Framework.WebPlatform](../WebPlatform/03-HtmlAndDom/06-SanitizingHtml.md), a dependency of the package, parses the HTML and removes what can run scripts:

<!-- ref:../../tests/Meziantou.Framework.HtmlToMarkdown.Tests/HtmlToMarkdownConverterTests.cs;region=HtmlToMarkdown_UntrustedHtml;format=md-fenced-code-block;dedent=true -->
```csharp
var untrustedHtml = """<p>Hello <u onclick="steal()">world</u></p>""";

// With the default options, the unknown element is copied with its attributes
var unsafeMarkdown = HtmlToMarkdown.Convert(untrustedHtml);
Assert.Equal("""Hello <u onclick="steal()">world</u>""", unsafeMarkdown);

// Sanitize the HTML first: the event handlers, scripts and javascript: URLs are removed
var sanitizedDocument = Document.ParseHtml(untrustedHtml);
var markdown = HtmlToMarkdown.Convert(sanitizedDocument);
Assert.Equal("Hello <u>world</u>", markdown);
```
<!-- endref -->

The rendered Markdown then holds only the elements of the sanitized HTML and those of the Markdown syntax: the text is written with `&lt;` and `&gt;`, no line starts an HTML block that would hold the code spans or the link titles written after an element passed through (see [above](#choose-what-happens-to-unknown-elements)), and the URLs of the text are [escaped](03-ConvertedElements.md#escaped-text), so that the autolinks of GitHub Flavored Markdown and Markdig do not read the code span that follows them. The formulas of the mathematics extensions are escaped for the same reason.

[Document](cref:Meziantou.Framework.WebPlatform.Dom.Document) is in the [Meziantou.Framework.WebPlatform.Dom](cref:Meziantou.Framework.WebPlatform.Dom) namespace. The other options are:

- Convert with [Strip](cref:Meziantou.Framework.UnknownElementHandling.Strip) or [StripKeepContent](cref:Meziantou.Framework.UnknownElementHandling.StripKeepContent): the Markdown holds no element and no attribute of the input. The text, the code, the titles and the `alt` texts are written so that the renderer cannot read them as raw HTML, with CommonMark, with the extended autolinks of GitHub Flavored Markdown and Markdig and with the formulas, and the only raw HTML is the one that the converter writes without attributes: the `<br>` of the table cells, the `strong`, `em`, `del` and `code` tags written [where Markdown does not read the markers](03-ConvertedElements.md#inline-elements), and the `sub`, `sup`, `u` and `kbd` tags of their [options](03-ConvertedElements.md#subscript-superscript-underline-and-keyboard). These tags are written around the content without its leading and trailing line breaks, so that a tag is never alone on its line. [EmbeddedContentStyle.Html](cref:Meziantou.Framework.EmbeddedContentStyle.Html) and [ComplexTableHandling.Html](cref:Meziantou.Framework.ComplexTableHandling.Html) copy the HTML of the input, with its attributes: do not use them with untrusted HTML. The links and the images are still written with their URLs as they are, `javascript:` included: the renderer must check their scheme.
- Sanitize the HTML with [Meziantou.Framework.HtmlSanitizer](../HtmlSanitizer/01-Introduction.md).
- Disable raw HTML, or sanitize the output, when you render the Markdown: see [Security](../Markdown/07-Security.md) for Meziantou.Framework.Markdown.

## Limit the size of the input

A small HTML document can create many elements: the parser writes the open formatting elements again in each paragraph, so a few kilobytes can become a document of hundreds of megabytes. Two options limit what [Convert](cref:Meziantou.Framework.HtmlToMarkdown.Convert) accepts:

| Option | Default | Description |
| --- | --- | --- |
| [MaxInputLength](cref:Meziantou.Framework.HtmlToMarkdownOptions.MaxInputLength) | 1,000,000 | The number of characters of the HTML |
| [MaxElementCount](cref:Meziantou.Framework.HtmlToMarkdownOptions.MaxElementCount) | 100,000 | The number of elements that the parser creates |

An input over a limit throws an `ArgumentException`. Lower the limits for untrusted HTML when you know the size of your documents, and raise them to convert larger documents that you trust.

The conversion of a string does not copy the selected option of a `select` element into its `selectedcontent` elements, so its text is converted once.

The limits apply to the conversion of a string. A document that you parse yourself is converted whatever its size: set [HtmlParserOptions.MaxElementCount](cref:Meziantou.Framework.WebPlatform.HtmlParserOptions.MaxElementCount) when you parse untrusted HTML.

The time and the memory of the conversion grow with the size of the document, not with the depth of its elements. For that, at most 64 block quotes, lists and definitions are nested in the Markdown: the content of the deeper ones is written in the last level.

The size of the Markdown is limited too, because a few characters of HTML can repeat others on many lines:

- Each line starts with the markers or the indentation of the block quotes, lists and definitions that hold it. When they would be longer than about 1,000,000 characters and than 4 times the text of the document, fewer of them are nested: the content of the deeper ones is written in the last level that fits.
- The tables of a document have at most 500,000 empty cells for the [short rows](03-ConvertedElements.md#tables) and the [spans](03-ConvertedElements.md#spanned-cells), and the copies of the spanned cells at most 1,000,000 characters.
