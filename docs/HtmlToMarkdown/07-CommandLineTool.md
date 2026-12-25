---
title: Command-line tool
description: Convert an HTML file or the standard input to Markdown from the command line, with the options of the library.
---

`Meziantou.Framework.HtmlToMarkdown.Tool` converts HTML to Markdown without writing code: use it in scripts, or to convert pages saved from a browser.

The [command reference](09-CommandReference.md) lists every option of the tool.

## Install the tool

Install it as a global tool:

<InstallDotnetTool Id="Meziantou.Framework.HtmlToMarkdown.Tool" />

## Convert a file

`--input` is the HTML file, and `--output` the Markdown file to write. The folder of the output file is created if needed:

```bash
Meziantou.Framework.HtmlToMarkdown.Tool --input page.html --output page.md
```

The input can be a complete page: the tool converts the content of its `body`, and ignores the `head`. This page:

<!-- ref:../../tests/Meziantou.Framework.HtmlToMarkdown.Tool.Tests/Examples/page.html;format=md-fenced-code-block;language=html -->
```html
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <title>Getting started</title>
  <style>body { font-family: sans-serif; }</style>
</head>
<body>
  <h1>Getting started</h1>
  <p>Install the package, then call <code>Convert</code>:</p>
  <pre><code class="language-bash">dotnet add package MyLibrary</code></pre>
  <ul>
    <li><a href="install.html">Installation</a></li>
    <li><a href="usage.html">Usage</a></li>
  </ul>
</body>
</html>
```
<!-- endref -->

gives this Markdown:

<!-- ref:../../tests/Meziantou.Framework.HtmlToMarkdown.Tool.Tests/Examples/page.md;format=md-fenced-code-block;language=markdown -->
````markdown
# Getting started

Install the package, then call `Convert`:

```bash
dotnet add package MyLibrary
```

- [Installation](install.html)
- [Usage](usage.html)
````
<!-- endref -->

The encoding of the input is detected as a browser does: from its byte order mark, then from its `<meta charset>` element. Without them, the input is read as UTF-8.

The output file is written in UTF-8, without byte order mark, and ends with a line break. A fragment, without `html` or `body` elements, is converted the same way.

## Use the standard input and output

Without `--output`, the Markdown is written to the standard output. Without `--input`, the HTML is read from the standard input, so the tool can be part of a pipeline:

```bash
echo "<h1>Title</h1>" | Meziantou.Framework.HtmlToMarkdown.Tool
```

With `--input`, the standard input is not read.

## Set the formatting options

Each option of [HtmlToMarkdownOptions](cref:Meziantou.Framework.HtmlToMarkdownOptions) has a command-line option, with the same values and the same defaults:

```bash
Meziantou.Framework.HtmlToMarkdown.Tool --input page.html --heading-style Setext --emphasis-marker Underscore --emoji-shortcode-mode GitHub
```

| Option | Values | Library option |
| --- | --- | --- |
| `--emphasis-marker` | `Asterisk` (default), `Underscore` | [EmphasisMarker](cref:Meziantou.Framework.EmphasisMarker) |
| `--heading-style` | `Atx` (default), `Setext` | [HeadingStyle](cref:Meziantou.Framework.HeadingStyle) |
| `--code-block-style` | `Fenced` (default), `Indented` | [CodeBlockStyle](cref:Meziantou.Framework.CodeBlockStyle) |
| `--code-block-fence-character` | `` ` `` (default), `~` | [CodeBlockFenceCharacter](cref:Meziantou.Framework.HtmlToMarkdownOptions.CodeBlockFenceCharacter) |
| `--unordered-list-marker` | `-` (default), `*`, `+` | [UnorderedListMarker](cref:Meziantou.Framework.HtmlToMarkdownOptions.UnorderedListMarker) |
| `--thematic-break` | The text of a horizontal rule, `---` by default | [ThematicBreak](cref:Meziantou.Framework.HtmlToMarkdownOptions.ThematicBreak) |
| `--line-break-style` | `TrailingSpaces` (default), `Backslash` | [LineBreakStyle](cref:Meziantou.Framework.LineBreakStyle) |
| `--simple-punctuation` | A flag: replaces the typographic punctuation with ASCII characters | [UseSimplePunctuation](cref:Meziantou.Framework.HtmlToMarkdownOptions.UseSimplePunctuation) |
| `--emoji-shortcode-mode` | `None` (default), `GitHub`, `Unicode` | [EmojiShortcodeMode](cref:Meziantou.Framework.EmojiShortcodeMode) |
| `--unknown-element-handling` | `PassThrough` (default), `Strip`, `StripKeepContent` | [UnknownElementHandling](cref:Meziantou.Framework.UnknownElementHandling) |
| `--subscript-style` | `UnknownElement` (default), `Html`, `Tilde`, `Text` | [SubscriptStyle](cref:Meziantou.Framework.SubscriptStyle) |
| `--superscript-style` | `UnknownElement` (default), `Html`, `Caret`, `Text` | [SuperscriptStyle](cref:Meziantou.Framework.SuperscriptStyle) |
| `--underline-style` | `UnknownElement` (default), `Html`, `PlusSigns`, `Text` | [UnderlineStyle](cref:Meziantou.Framework.UnderlineStyle) |
| `--keyboard-style` | `UnknownElement` (default), `Html`, `CodeSpan`, `Text` | [KeyboardStyle](cref:Meziantou.Framework.KeyboardStyle) |
| `--embedded-content-style` | `UnknownElement` (default), `Html`, `Link`, `Remove` | [EmbeddedContentStyle](cref:Meziantou.Framework.EmbeddedContentStyle) |
| `--ignore-css-white-space` | A flag: collapses the whitespace even when a style preserves it | [UseCssWhiteSpace](cref:Meziantou.Framework.HtmlToMarkdownOptions.UseCssWhiteSpace) |
| `--table-span-handling` | `Ignore` (default), `EmptyCells`, `Duplicate` | [TableSpanHandling](cref:Meziantou.Framework.TableSpanHandling) |
| `--complex-table-handling` | `Flatten` (default), `Html` | [ComplexTableHandling](cref:Meziantou.Framework.ComplexTableHandling) |
[MaxInputLength](cref:Meziantou.Framework.HtmlToMarkdownOptions.MaxInputLength) and [MaxElementCount](cref:Meziantou.Framework.HtmlToMarkdownOptions.MaxElementCount) have no command-line option: the tool converts a file whatever its size. The names of the values are not case-sensitive.

[Formatting options](04-FormattingOptions.md), [Converted elements](03-ConvertedElements.md) and [Unknown elements](05-UnknownElementsAndUntrustedHtml.md) describe what they do. Quote the characters that your shell reads, such as `` ` `` and `*`: `--unordered-list-marker "*"`.

## Other options

| Option | Description |
| --- | --- |
| `--input <path>` | The HTML file to convert. When omitted, the standard input. |
| `--output <path>` | The Markdown file to write. When omitted, the standard output. |
| `-?`, `-h`, `--help` | Shows the help. |
| `--version` | Shows the version of the tool. |

## Errors

The tool exits with code 0 when it succeeds. An input file that is missing or cannot be read, and an output file that cannot be written, give exit code 1 and a message on the standard error. A value that is not valid for an option, such as `--unordered-list-marker ab` or `--heading-style 5`, gives a message that lists the valid values, and a non-zero exit code.
