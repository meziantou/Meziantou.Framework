---
title: Getting started
description: Install the package, convert an HTML fragment, set the options and convert a complete document.
---

## Install the package

Add the `Meziantou.Framework.HtmlToMarkdown` package to a project:

<InstallNuGetPackage Id="Meziantou.Framework.HtmlToMarkdown" />

The examples of this documentation need `using Meziantou.Framework;`.

## Convert a fragment

[HtmlToMarkdown.Convert](cref:Meziantou.Framework.HtmlToMarkdown.Convert) converts an HTML fragment and returns the Markdown:

<!-- ref:../../tests/Meziantou.Framework.HtmlToMarkdown.Tests/HtmlToMarkdownConverterTests.cs;region=HtmlToMarkdown_Convert;format=md-fenced-code-block;dedent=true -->
```csharp
var html = "<h1>Title</h1><p>Hello <strong>world</strong></p>";
var markdown = HtmlToMarkdown.Convert(html);
Assert.Equal("""
    # Title

    Hello **world**
    """, markdown);
```
<!-- endref -->

The blocks are separated by an empty line, and the result has no leading or trailing line break. An empty fragment, or one that holds only whitespace, gives an empty string.

## Set the options

Pass an [HtmlToMarkdownOptions](cref:Meziantou.Framework.HtmlToMarkdownOptions) to choose the Markdown syntax of each element:

<!-- ref:../../tests/Meziantou.Framework.HtmlToMarkdown.Tests/HtmlToMarkdownConverterTests.cs;region=HtmlToMarkdown_Options;format=md-fenced-code-block;dedent=true -->
```csharp
var html = "<h1>Title</h1><p>Line 1<br>Line 2</p>";

var markdown = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions
{
    HeadingStyle = HeadingStyle.Setext,
    EmphasisMarker = EmphasisMarker.Underscore,
    CodeBlockStyle = CodeBlockStyle.Fenced,
    CodeBlockFenceCharacter = '~',
    UnorderedListMarker = '*',
    ThematicBreak = "***",
    LineBreakStyle = LineBreakStyle.Backslash,
    UseSimplePunctuation = true,
    EmojiShortcodeMode = EmojiShortcodeMode.GitHub,
    UnknownElementHandling = UnknownElementHandling.StripKeepContent,
});
Assert.Equal("""
    Title
    =====

    Line 1\
    Line 2
    """, markdown);
```
<!-- endref -->

The defaults are the most common syntax: ATX headings (`#`), `*` emphasis, fenced code blocks with backticks, `-` list items and `---` horizontal rules. [Formatting options](04-FormattingOptions.md) describes each option.

## Convert a complete document

[Convert](cref:Meziantou.Framework.HtmlToMarkdown.Convert) takes a fragment: the content of a `body` element. Given a complete page, it writes the elements of the `head`, such as `title` and `meta`, as raw HTML. To convert a complete page, parse it with [Meziantou.Framework.WebPlatform](../WebPlatform/03-HtmlAndDom/02-ParsingDocuments.md) (a dependency of the package) and convert the document. The content of its body is converted, and the `head` of the page is ignored:

<!-- ref:../../tests/Meziantou.Framework.HtmlToMarkdown.Tests/HtmlToMarkdownConverterTests.cs;region=HtmlToMarkdown_CompleteDocument;format=md-fenced-code-block;dedent=true -->
```csharp
var html = """
    <!DOCTYPE html>
    <html>
    <head><title>Page title</title></head>
    <body><h1>Title</h1><p>Content</p></body>
    </html>
    """;

// The content of the body is converted, and the head is ignored
var document = HtmlDocumentParser.ParseDocument(html);
var markdown = HtmlToMarkdown.Convert(document);
Assert.Equal("""
    # Title

    Content
    """, markdown);
```
<!-- endref -->

[HtmlDocumentParser](cref:Meziantou.Framework.WebPlatform.HtmlDocumentParser) is in the [Meziantou.Framework.WebPlatform](cref:Meziantou.Framework.WebPlatform) namespace. The [command-line tool](07-CommandLineTool.md) does this for you.

## Convert a part of a document

[Convert](cref:Meziantou.Framework.HtmlToMarkdown.Convert) also takes an element: its content is converted, without the element itself. Use it to convert the main content of a page, without its menus:

<!-- ref:../../tests/Meziantou.Framework.HtmlToMarkdown.Tests/HtmlToMarkdownConverterTests.cs;region=HtmlToMarkdown_Node;format=md-fenced-code-block;dedent=true -->
```csharp
var document = HtmlDocumentParser.ParseDocument("""
    <html>
    <head><title>My page</title></head>
    <body><nav>Menu</nav><main><h1>Title</h1><p>Text</p></main></body>
    </html>
    """);

// The content of the body: the head is ignored
Assert.Equal("Menu\n\n# Title\n\nText", HtmlToMarkdown.Convert(document));

// The content of an element
Assert.Equal("# Title\n\nText", HtmlToMarkdown.Convert(document.QuerySelector("main")!));
```
<!-- endref -->

The conversion does not change the document. When you already have a document, convert it instead of its `InnerHtml`: the HTML is not written and parsed again. The [limits](05-UnknownElementsAndUntrustedHtml.md#limit-the-size-of-the-input) of the options do not apply to a parsed document.

## Next steps

- [Converted elements](03-ConvertedElements.md): the Markdown each element produces.
- [Unknown elements and untrusted HTML](05-UnknownElementsAndUntrustedHtml.md): read it before you convert HTML that your users wrote.
