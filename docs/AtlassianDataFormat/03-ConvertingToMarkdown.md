---
title: Converting to Markdown
description: Choose how panels, collapsible sections, tables, media, mentions and unknown nodes are written, resolve media URLs and display names, and convert untrusted documents.
---

[AdfToMarkdown.Convert](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdown.Convert) accepts the JSON as a `string`, a `JsonElement` or a `JsonNode`, or an [AdfDocument](cref:Meziantou.Framework.AtlassianDataFormat.AdfDocument), and an optional [AdfToMarkdownOptions](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions). [AdfDocument.ToMarkdown](cref:Meziantou.Framework.AtlassianDataFormat.AdfDocument.ToMarkdown) does the same for a parsed document.

## Options

Every option has a default that produces plain Markdown. Set the ones you need:

<!-- ref:../../tests/Meziantou.Framework.AtlassianDataFormat.Tests/AdfToMarkdownTests.cs;region=AdfToMarkdown_Options;format=md-fenced-code-block;dedent=true -->
```csharp
var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions
{
    PanelStyle = AdfPanelStyle.GitHubAlert,      // > [!WARNING]
    ExpandStyle = AdfExpandStyle.HtmlDetails,    // <details><summary>…</summary>
    TableStyle = AdfTableStyle.Auto,             // pipe table, or HTML when cells span rows/columns
    MediaRendering = AdfMediaRendering.Link,
    EmojiRendering = AdfEmojiRendering.ShortName,
    TaskListStyle = AdfTaskListStyle.Checkbox,
    DecisionListStyle = AdfDecisionListStyle.BulletList,
    UnknownNodeHandling = AdfUnknownNodeHandling.KeepContent,
    MentionFormat = "@{text}",
    StatusFormat = "**[{text}]**",
    DateFormat = "yyyy-MM-dd",
    HeadingStyle = AdfHeadingStyle.Atx,
    EmphasisMarker = AdfEmphasisMarker.Asterisk,
    CodeBlockStyle = AdfCodeBlockStyle.Fenced,
    LineBreakStyle = AdfLineBreakStyle.Backslash,
});
```
<!-- endref -->

| Option | Default | Other values |
| --- | --- | --- |
| [HeadingStyle](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.HeadingStyle) | [Atx](cref:Meziantou.Framework.AtlassianDataFormat.AdfHeadingStyle.Atx): `#` prefixes. | [Setext](cref:Meziantou.Framework.AtlassianDataFormat.AdfHeadingStyle.Setext): underlined headings, for levels 1 and 2 only; deeper levels stay ATX. |
| [EmphasisMarker](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.EmphasisMarker) | [Asterisk](cref:Meziantou.Framework.AtlassianDataFormat.AdfEmphasisMarker.Asterisk): `*` and `**`. | [Underscore](cref:Meziantou.Framework.AtlassianDataFormat.AdfEmphasisMarker.Underscore): `_` and `__`. |
| [CodeBlockStyle](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.CodeBlockStyle) | [Fenced](cref:Meziantou.Framework.AtlassianDataFormat.AdfCodeBlockStyle.Fenced), with the language of the block. | [Indented](cref:Meziantou.Framework.AtlassianDataFormat.AdfCodeBlockStyle.Indented): four spaces, without the language. |
| [CodeBlockFenceCharacter](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.CodeBlockFenceCharacter) | `` ` `` | Any character, such as `~`. |
| [UnorderedListMarker](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.UnorderedListMarker) | `-` | Any character, such as `*`. |
| [ThematicBreak](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.ThematicBreak) | `---` | Any text, written for a `rule`. |
| [LineBreakStyle](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.LineBreakStyle) | [TrailingSpaces](cref:Meziantou.Framework.AtlassianDataFormat.AdfLineBreakStyle.TrailingSpaces): two spaces before the line feed. | [Backslash](cref:Meziantou.Framework.AtlassianDataFormat.AdfLineBreakStyle.Backslash): a `\` before the line feed. |
| [PanelStyle](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.PanelStyle) | `Blockquote`: a quote that starts with an emoji for the panel type. | [GitHubAlert](cref:Meziantou.Framework.AtlassianDataFormat.AdfPanelStyle.GitHubAlert), `PlainText`, `Html`. |
| [ExpandStyle](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.ExpandStyle) | `Blockquote`: a quote whose first line is the bold title. | [HtmlDetails](cref:Meziantou.Framework.AtlassianDataFormat.AdfExpandStyle.HtmlDetails): `<details>`; [Heading](cref:Meziantou.Framework.AtlassianDataFormat.AdfExpandStyle.Heading): a level 3 heading. |
| [TableStyle](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.TableStyle) | [PipeTable](cref:Meziantou.Framework.AtlassianDataFormat.AdfTableStyle.PipeTable) | `Html`, [Auto](cref:Meziantou.Framework.AtlassianDataFormat.AdfTableStyle.Auto). |
| [MediaRendering](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MediaRendering) | [Image](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Image) | [Link](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Link), [AltText](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.AltText), [Skip](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Skip). |
| [EmojiRendering](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.EmojiRendering) | [Text](cref:Meziantou.Framework.AtlassianDataFormat.AdfEmojiRendering.Text): the emoji characters. | [ShortName](cref:Meziantou.Framework.AtlassianDataFormat.AdfEmojiRendering.ShortName), such as `:smile:`. |
| [TaskListStyle](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.TaskListStyle) | [Checkbox](cref:Meziantou.Framework.AtlassianDataFormat.AdfTaskListStyle.Checkbox): `- [ ]` and `- [x]`. | `PlainText`: a bullet list. |
| [DecisionListStyle](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.DecisionListStyle) | [BulletList](cref:Meziantou.Framework.AtlassianDataFormat.AdfDecisionListStyle.BulletList) | `PlainText`: a paragraph per decision. |
| [UnknownNodeHandling](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.UnknownNodeHandling) | [Skip](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Skip) | [KeepContent](cref:Meziantou.Framework.AtlassianDataFormat.AdfUnknownNodeHandling.KeepContent), [Throw](cref:Meziantou.Framework.AtlassianDataFormat.AdfUnknownNodeHandling.Throw). |
| [SkippedNodeCallback](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.SkippedNodeCallback) | None. | See [Unknown nodes](#unknown-nodes). |
| [AllowedUrlSchemes](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.AllowedUrlSchemes) | `null`: every scheme is allowed. | See [Untrusted documents](#untrusted-documents). |
| [MentionFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MentionFormat) | `@{text}` | See [Mentions, statuses and dates](#mentions-statuses-and-dates). |
| [StatusFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.StatusFormat) | `` `{text}` `` | |
| [DateFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.DateFormat) | `yyyy-MM-dd` | |
| [MediaUrlResolver](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MediaUrlResolver), [MentionResolver](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MentionResolver) | None. | See [Media and mentions](#media-and-mentions). |

## Panels

A panel is an info, note, tip, success, warning or error box. By default it becomes a quote that starts with an emoji. [GitHubAlert](cref:Meziantou.Framework.AtlassianDataFormat.AdfPanelStyle.GitHubAlert) writes the alerts that GitHub renders as colored boxes:

<!-- ref:../../tests/Meziantou.Framework.AtlassianDataFormat.Tests/AdfToMarkdownTests.cs;region=AdfToMarkdown_Panels;format=md-fenced-code-block;dedent=true -->
```csharp
var json = """
    {
      "version": 1,
      "type": "doc",
      "content": [
        {
          "type": "panel",
          "attrs": { "panelType": "warning" },
          "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Back up first." } ] } ]
        }
      ]
    }
    """;

Assert.Equal("> ⚠️ Back up first.", AdfToMarkdown.Convert(json));

var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { PanelStyle = AdfPanelStyle.GitHubAlert });
Assert.Equal("> [!WARNING]\n> Back up first.", markdown);
```
<!-- endref -->

[GitHubAlert](cref:Meziantou.Framework.AtlassianDataFormat.AdfPanelStyle.GitHubAlert) maps info and note panels to `[!NOTE]`, tip and success to `[!TIP]`, warning to `[!WARNING]` and error to `[!CAUTION]`. A panel of another type, such as a custom panel, falls back to `Blockquote`. [PlainText](cref:Meziantou.Framework.AtlassianDataFormat.AdfPanelStyle.PlainText) writes a quote without a marker, and `Html` a `<div>` that carries the panel type.

## Collapsible sections

An expand is a section with a title that the reader opens. `Blockquote`, the default, writes the title in bold at the top of a quote. [HtmlDetails](cref:Meziantou.Framework.AtlassianDataFormat.AdfExpandStyle.HtmlDetails) writes a `<details>` element that most Markdown viewers render as a collapsible section, and [Heading](cref:Meziantou.Framework.AtlassianDataFormat.AdfExpandStyle.Heading) writes the title as a level 3 heading followed by the content.

The title is one line: its line endings become spaces. In the `<summary>` element of [HtmlDetails](cref:Meziantou.Framework.AtlassianDataFormat.AdfExpandStyle.HtmlDetails), Markdown escapes do not apply, so the title is HTML-encoded instead, and the characters that Markdown reads as syntax, such as the backticks, are written as character references.

## Tables

[PipeTable](cref:Meziantou.Framework.AtlassianDataFormat.AdfTableStyle.PipeTable), the default, writes a GitHub table:

<!-- ref:../../tests/Meziantou.Framework.AtlassianDataFormat.Tests/AdfToMarkdownTests.cs;region=AdfToMarkdown_Tables;format=md-fenced-code-block;dedent=true -->
```csharp
var json = """
    {
      "version": 1,
      "type": "doc",
      "content": [
        {
          "type": "table",
          "content": [
            {
              "type": "tableRow",
              "content": [
                { "type": "tableHeader", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Name" } ] } ] },
                { "type": "tableHeader", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Role" } ] } ] }
              ]
            },
            {
              "type": "tableRow",
              "content": [
                { "type": "tableCell", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Alex" } ] } ] },
                { "type": "tableCell", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Developer" } ] } ] }
              ]
            }
          ]
        }
      ]
    }
    """;

Assert.Equal("| Name | Role |\n| --- | --- |\n| Alex | Developer |", AdfToMarkdown.Convert(json));
```
<!-- endref -->

- A pipe table needs a header row: when the first row of the table is not one, an empty header row is written so no row is lost.
- A pipe table cell holds one line. A cell with several paragraphs, a list or other blocks is flattened, its blocks separated by `<br>`. A code block there becomes a code span per line, separated by `<br>`: its fence and its indentation would be lost, and its code read as Markdown. Its empty lines and its language are dropped.
- A pipe ends a cell, even in a code span or a link destination: the pipes of a cell are escaped, and the table removes the backslash before it reads the cell.
- A pipe table has no spans: a cell that spans several rows or columns takes one cell. A row that is shorter than the widest one is written with the cells it has: the parsers of GitHub Flavored Markdown complete it with empty cells.
- `Html` writes an HTML table, which keeps the spans and the blocks of the cells. [Auto](cref:Meziantou.Framework.AtlassianDataFormat.AdfTableStyle.Auto) writes a pipe table when every cell holds only inline content and no cell spans, and an HTML table otherwise.
- A node of a row that is not a cell, such as a paragraph, is written as the content of its own cell.

## Mentions, statuses and dates

Mentions, status lozenges and dates are inline nodes with their own format:

<!-- ref:../../tests/Meziantou.Framework.AtlassianDataFormat.Tests/AdfToMarkdownTests.cs;region=AdfToMarkdown_InlineNodes;format=md-fenced-code-block;dedent=true -->
```csharp
var json = """
    {
      "version": 1,
      "type": "doc",
      "content": [
        {
          "type": "paragraph",
          "content": [
            { "type": "mention", "attrs": { "id": "557058:1", "text": "@Alex" } },
            { "type": "text", "text": " moved it to " },
            { "type": "status", "attrs": { "text": "In progress", "color": "blue" } },
            { "type": "text", "text": " on " },
            { "type": "date", "attrs": { "timestamp": "1767225600000" } }
          ]
        }
      ]
    }
    """;

Assert.Equal("@Alex moved it to `In progress` on 2026-01-01", AdfToMarkdown.Convert(json));

var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions
{
    MentionFormat = "[{text}](https://example.atlassian.net/people/{id})",
    StatusFormat = "**{text}** ({color})",
    DateFormat = "MMMM d, yyyy",
});
Assert.Equal("[Alex](https://example.atlassian.net/people/557058:1) moved it to **In progress** (blue) on January 1, 2026", markdown);
```
<!-- endref -->

- In [MentionFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MentionFormat), `{text}` is the display name of the user, without its leading `@`, and `{id}` the account identifier.
- In [StatusFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.StatusFormat), `{text}` is the text of the lozenge and `{color}` its color. The default format, `` `{text}` ``, writes the text in a code span, delimited by more backticks than the text holds in a row, so a backtick of the text cannot end it. An empty status is written as nothing, and a space separates two code spans that follow each other, such as two statuses: their backticks would join into one run, which ends neither. A code span whose text ends with a backslash is padded with a space on each side, which the parser removes, so that its closing fence is not taken for an escaped backtick. In any other format, both values are escaped like the text of the document: put them outside a code span, where the backslashes would show. In both cases, their line endings become spaces.
- [DateFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.DateFormat) is a `DateTimeOffset` format string, applied with the invariant culture to the date in UTC. When the timestamp is not a number, or is outside the range of `DateTimeOffset`, the timestamp is written as it is. A timestamp is a number of milliseconds since January 1, 1970; to accept the documents that give it in seconds, a value between -10,000,000,000 and 10,000,000,000 is read as seconds.

## Media and mentions

A media item is an attachment or an image. By default it becomes an image, or a link when it is not an image, and its alternative text when no URL is known. [Link](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Link) always writes a link, [AltText](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.AltText) the alternative text, and [Skip](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Skip) nothing.

Only media of type `external` carries a URL in the document: the files stored by Atlassian only carry an identifier and a collection, and getting their URL needs an authenticated call to the media API. Documents returned by the APIs also often omit the display name of a mention. Give both with a callback:

<!-- ref:../../tests/Meziantou.Framework.AtlassianDataFormat.Tests/AdfToMarkdownTests.cs;region=AdfToMarkdown_Resolvers;format=md-fenced-code-block;dedent=true -->
```csharp
var json = """
    {
      "version": 1,
      "type": "doc",
      "content": [
        { "type": "paragraph", "content": [ { "type": "mention", "attrs": { "id": "123" } } ] },
        {
          "type": "mediaSingle",
          "content": [ { "type": "media", "attrs": { "type": "file", "id": "abc", "collection": "files", "alt": "diagram.png" } } ]
        }
      ]
    }
    """;

var displayNames = new Dictionary<string, string> { ["123"] = "Alex" };
var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions
{
    MediaUrlResolver = media => $"https://media.example.com/{media.Collection}/{media.Id}",
    MentionResolver = mention => displayNames.GetValueOrDefault(mention.Id),
});

Assert.Equal("@Alex\n\n![diagram.png](https://media.example.com/files/abc)", markdown);
```
<!-- endref -->

A resolver returns `null` when it does not know the answer: the converter then uses the URL or the text stored in the document, and for a mention without a text, its identifier.

The link of a media item, or of the `mediaSingle` that holds it, is written around its image. Markdown has no links in links: when the media is written as a link, the link that the author set replaces the link to the media, whose URL is then not in the result. The text is the alternative text, or the URL of the media when it has none. When [AllowedUrlSchemes](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.AllowedUrlSchemes) does not allow the link that the author set, the link to the media is kept.

## Unknown nodes

A node whose type the library does not know, such as `unsupportedBlock` or a type added after this version, is dropped by default. [KeepContent](cref:Meziantou.Framework.AtlassianDataFormat.AdfUnknownNodeHandling.KeepContent) drops the node but converts its content, and [Throw](cref:Meziantou.Framework.AtlassianDataFormat.AdfUnknownNodeHandling.Throw) throws an [AdfException](cref:Meziantou.Framework.AtlassianDataFormat.AdfException):

<!-- ref:../../tests/Meziantou.Framework.AtlassianDataFormat.Tests/AdfToMarkdownTests.cs;region=AdfToMarkdown_UnknownNodes;format=md-fenced-code-block;dedent=true -->
```csharp
var json = """
    {
      "version": 1,
      "type": "doc",
      "content": [
        { "type": "paragraph", "content": [ { "type": "text", "text": "Before" } ] },
        { "type": "somethingNew", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Inside" } ] } ] }
      ]
    }
    """;

// By default, the node and its content are dropped
Assert.Equal("Before", AdfToMarkdown.Convert(json));

var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { UnknownNodeHandling = AdfUnknownNodeHandling.KeepContent });
Assert.Equal("Before\n\nInside", markdown);

Assert.Throws<AdfException>(() => AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { UnknownNodeHandling = AdfUnknownNodeHandling.Throw }));
```
<!-- endref -->

Set [SkippedNodeCallback](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.SkippedNodeCallback) to know what the conversion drops, for instance to log it or to tell the reader that the Markdown is incomplete. It is called with each unknown node that is dropped, and with each `syncBlock`: such a node refers to a block of another document, and does not hold its content.

<!-- ref:../../tests/Meziantou.Framework.AtlassianDataFormat.Tests/AdfToMarkdownTests.cs;region=AdfToMarkdown_SkippedNodes;format=md-fenced-code-block;dedent=true -->
```csharp
var json = """
    {
      "version": 1,
      "type": "doc",
      "content": [
        { "type": "paragraph", "content": [ { "type": "text", "text": "Before" } ] },
        { "type": "somethingNew", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Inside" } ] } ] }
      ]
    }
    """;

var skippedNodes = new List<AdfNode>();
var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { SkippedNodeCallback = skippedNodes.Add });

Assert.Equal("Before", markdown);
Assert.Equal("somethingNew", ((AdfUnknownNode)skippedNodes[0]).TypeName);
```
<!-- endref -->

Use [Throw](cref:Meziantou.Framework.AtlassianDataFormat.AdfUnknownNodeHandling.Throw) in a test to learn which node types your documents contain.

## Untrusted documents

The text of a document cannot add Markdown syntax or HTML to the result: it is escaped (see [Other nodes and marks](#other-nodes-and-marks)). The URLs are different: the links, the cards and the media keep the URL of the document, whatever its scheme. A link to `javascript:alert(1)` is written as a link to `javascript:alert(1)`, and a Markdown renderer that does not filter the URLs makes it a link that runs a script.

Set [AllowedUrlSchemes](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.AllowedUrlSchemes) to choose the schemes that a link or an image can have:

<!-- ref:../../tests/Meziantou.Framework.AtlassianDataFormat.Tests/AdfToMarkdownTests.cs;region=AdfToMarkdown_AllowedUrlSchemes;format=md-fenced-code-block;dedent=true -->
```csharp
var json = """
    {
      "version": 1,
      "type": "doc",
      "content": [
        {
          "type": "paragraph",
          "content": [
            { "type": "text", "text": "safe", "marks": [ { "type": "link", "attrs": { "href": "https://example.com" } } ] },
            { "type": "text", "text": " and " },
            { "type": "text", "text": "unsafe", "marks": [ { "type": "link", "attrs": { "href": "javascript:alert(1)" } } ] }
          ]
        }
      ]
    }
    """;

var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { AllowedUrlSchemes = ["https", "http", "mailto"] });
Assert.Equal("[safe](https://example.com) and unsafe", markdown);
```
<!-- endref -->

- A link with another scheme is replaced with its text, a card with its name or its URL as text, and a media item with its alternative text. The URLs that [MediaUrlResolver](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MediaUrlResolver) returns are checked too.
- The case of the schemes is ignored. A URL without a scheme, such as `/browse/ABC-1`, is allowed.
- The Markdown that you write in [MentionFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MentionFormat) and [StatusFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.StatusFormat) is not checked.

When you render the Markdown of an untrusted document as HTML, sanitize the HTML before you show it, with or without this option: the result also depends on the Markdown renderer and on its extensions. The images of the document are loaded from the servers it chooses, which then know who reads it: use [Link](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Link) or [AltText](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.AltText) to avoid it.

## Other nodes and marks

- **Text** is escaped, so characters such as `*`, `~`, `<` or the `&` of `&amp;` read as text, and so does an exclamation mark before a link, which would make it an image. What starts a block only at the start of a line, such as `#`, `+ `, `1.` or `===`, is escaped where a line starts: at the start of a paragraph or a list item, and after a hard break. The spaces and the tabs that start a line are removed: Markdown ignores them, and four of them would start a code block. The text of a code mark is written as it is, inside a code span, where a line ending becomes a space.
- **Bold, italic and strikethrough** text is written between delimiters, such as `**`. Markdown does not read them everywhere: in `**Name:**value`, the second `**` does not end the bold text, because it is between a punctuation character and a letter. Where a delimiter would not be read, the HTML element is written instead: `<strong>Name:</strong>value`. With [Underscore](cref:Meziantou.Framework.AtlassianDataFormat.AdfEmphasisMarker.Underscore), the emphasis of a part of a word is written with `*`. The spaces at the edges of the formatted text are moved out of it.
- **Headings** are written on one line: a hard break becomes `<br>`, and a line ending of the text a space.
- **Hard breaks** at the start and at the end of a block are dropped: they have nothing to break.
- **Lists** that follow each other stay separate lists: the second one is written with another marker, `*` instead of `-` or `1)` instead of `1.`, because Markdown would read the same marker as the rest of the first list. The number of an item is at most 999999999, the limit of Markdown.
- **Task lists** become check boxes. The content of a `blockTaskItem`, which holds blocks, is aligned with the text of its item.
- **URLs in the text**, such as `https://example.com`, `www.example.com` or `mailto:`, stay text: the colon or the dot that starts them is escaped (`https\://example.com`, `www\.example.com`). GitHub Flavored Markdown and Markdig link such a URL up to the next whitespace or `<`, through the backtick that starts a code span after it, and the code would be read as Markdown or raw HTML. The text of a link is not escaped: these URLs do not become links there.
- **Cards** (`inlineCard`, `blockCard`, `embedCard`) become a link, named after the card when the document gives its name, or an autolink (`<https://example.com>`) otherwise. A URL that is not an absolute URI, such as `example.com`, becomes a link whose text is the URL: between angle brackets, it would be read as raw HTML. A card with a link mark becomes its name, or its URL, in the link of the mark.
- **Links** keep their destination and title. The whitespace, the control characters, `<`, `>` and the backticks of the destination are percent-encoded, as browsers encode them, and the line endings, `<`, `>` and the backticks of the title are written as character references. The parentheses of the destination are escaped when they are unbalanced or nested more than 32 times, where CommonMark parsers such as cmark stop reading it. An `&` that starts a character reference, such as the one of `&copy;`, is escaped.
- **Code blocks** are fenced when they follow a list or another indented code block, even with [Indented](cref:Meziantou.Framework.AtlassianDataFormat.AdfCodeBlockStyle.Indented): Markdown would read their lines as the rest of the block before. They keep their language when it holds only letters, digits and `-`, `+`, `_`, `.` or `#`, such as `csharp` or `objective-c`. Any other language is dropped: it is written after the opening fence, where a line ending or a backtick would end the code block. A carriage return in the code is written as a line feed, because Markdown reads it as a line ending: the next line gets the indentation of the block and the prefixes of the quotes and lists around it. A code block among inline nodes, such as in a paragraph, is written as code spans, as in a pipe table cell.
- **Emoji** are escaped like text, whether written as their characters or as their short name.
- **Extensions** become their text; a `bodiedExtension` and a `bodiedSyncBlock` become their content.
- **Layouts** are flattened: the columns are written one after the other.
- **Marks without a Markdown equivalent** (`underline`, `textColor`, `backgroundColor`, `annotation`, `border`, `alignment`, `indentation`, `breakout`, `fontSize`, `dataConsumer`, `fragment`) are dropped, and their text is kept, joined to the text around it. `subsup` becomes `<sub>` or `<sup>`.
