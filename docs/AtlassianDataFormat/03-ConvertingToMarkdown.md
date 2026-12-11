---
title: Converting to Markdown
description: Choose how panels, collapsible sections, tables, media, mentions and unknown nodes are written, and resolve media URLs and display names.
---

[AdfToMarkdown.Convert](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdown.Convert) accepts the JSON as a `string`, a `JsonElement` or a `JsonNode`, or an [AdfDocument](cref:Meziantou.Framework.AtlassianDataFormat.AdfDocument), and an
optional [AdfToMarkdownOptions](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions). [AdfDocument.ToMarkdown](cref:Meziantou.Framework.AtlassianDataFormat.AdfDocument.ToMarkdown) does the same for a parsed document.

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
| [MentionFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MentionFormat) | `@{text}` | See [Mentions, statuses and dates](#mentions-statuses-and-dates). |
| [StatusFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.StatusFormat) | `` `{text}` `` | |
| [DateFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.DateFormat) | `yyyy-MM-dd` | |
| [MediaUrlResolver](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MediaUrlResolver), [MentionResolver](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MentionResolver) | None. | See [Media and mentions](#media-and-mentions). |

## Panels

A panel is an info, note, tip, success, warning or error box. By default it becomes a quote that starts with an emoji.
[GitHubAlert](cref:Meziantou.Framework.AtlassianDataFormat.AdfPanelStyle.GitHubAlert) writes the alerts that GitHub renders as colored boxes:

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

[GitHubAlert](cref:Meziantou.Framework.AtlassianDataFormat.AdfPanelStyle.GitHubAlert) maps info and note panels to `[!NOTE]`, tip and success to `[!TIP]`, warning to `[!WARNING]` and error
to `[!CAUTION]`. A panel of another type, such as a custom panel, falls back to `Blockquote`. [PlainText](cref:Meziantou.Framework.AtlassianDataFormat.AdfPanelStyle.PlainText) writes a
quote without a marker, and `Html` a `<div>` that carries the panel type.

## Collapsible sections

An expand is a section with a title that the reader opens. `Blockquote`, the default, writes the title in bold at the
top of a quote. [HtmlDetails](cref:Meziantou.Framework.AtlassianDataFormat.AdfExpandStyle.HtmlDetails) writes a `<details>` element that most Markdown viewers render as a collapsible section,
and [Heading](cref:Meziantou.Framework.AtlassianDataFormat.AdfExpandStyle.Heading) writes the title as a level 3 heading followed by the content.

The title is one line: its line endings become spaces. In the `<summary>` element of [HtmlDetails](cref:Meziantou.Framework.AtlassianDataFormat.AdfExpandStyle.HtmlDetails), Markdown
escapes do not apply, so the title is HTML-encoded instead, and the characters that Markdown reads as syntax, such as
the backticks, are written as character references.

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

- A pipe table needs a header row: when the first row of the table is not one, an empty header row is written so no
  row is lost.
- A pipe table cell holds one line. A cell with several paragraphs, a list or other blocks is flattened, its blocks
  separated by `<br>`. A code block there becomes a code span per line, separated by `<br>`: its fence and its
  indentation would be lost, and its code read as Markdown. Its empty lines and its language are dropped.
- A pipe ends a cell, even in a code span or a link destination: the pipes of a cell are escaped, and the table removes
  the backslash before it reads the cell.
- A pipe table has no spans: a cell that spans several rows or columns takes one cell, and short rows are padded with
  empty cells.
- `Html` writes an HTML table, which keeps the spans and the blocks of the cells. [Auto](cref:Meziantou.Framework.AtlassianDataFormat.AdfTableStyle.Auto) writes a pipe table when every
  cell holds only inline content and no cell spans, and an HTML table otherwise.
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

- In [MentionFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.MentionFormat), `{text}` is the display name of the user, without its leading `@`, and `{id}` the account
  identifier.
- In [StatusFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.StatusFormat), `{text}` is the text of the lozenge and `{color}` its color. The default format, `` `{text}` ``,
  writes the text in a code span, delimited by more backticks than the text holds in a row, so a backtick of the text
  cannot end it. An empty status is written as nothing, and a space separates two code spans that follow each other,
  such as two statuses: their backticks would join into one run, which ends neither. A code span whose text ends with a
  backslash is padded with a space on each side, which the parser removes, so that its closing fence is not taken for an
  escaped backtick. In any other format, both values
  are escaped like the text of the document: put them outside a code span, where the backslashes would show. In both
  cases, their line endings become spaces.
- [DateFormat](cref:Meziantou.Framework.AtlassianDataFormat.AdfToMarkdownOptions.DateFormat) is a `DateTimeOffset` format string, applied with the invariant culture to the date in UTC. When the timestamp is not a number, or is outside the range of `DateTimeOffset`, the
  timestamp is written as it is.

## Media and mentions

A media item is an attachment or an image. By default it becomes an image, or a link when it is not an image, and its
alternative text when no URL is known. [Link](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Link) always writes a link, [AltText](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.AltText) the alternative text, and [Skip](cref:Meziantou.Framework.AtlassianDataFormat.AdfMediaRendering.Skip) nothing.

Only media of type `external` carries a URL in the document: the files stored by Atlassian only carry an identifier
and a collection, and getting their URL needs an authenticated call to the media API. Documents returned by the APIs
also often omit the display name of a mention. Give both with a callback:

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

A resolver returns `null` when it does not know the answer: the converter then uses the URL or the text stored in the
document, and for a mention without a text, its identifier.

## Unknown nodes

A node whose type the library does not know, such as `unsupportedBlock` or a type added after this version, is dropped
by default. [KeepContent](cref:Meziantou.Framework.AtlassianDataFormat.AdfUnknownNodeHandling.KeepContent) drops the node but converts its content, and [Throw](cref:Meziantou.Framework.AtlassianDataFormat.AdfUnknownNodeHandling.Throw) throws an [AdfException](cref:Meziantou.Framework.AtlassianDataFormat.AdfException):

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

Use [Throw](cref:Meziantou.Framework.AtlassianDataFormat.AdfUnknownNodeHandling.Throw) in a test to learn which node types your documents contain.

## Other nodes and marks

- **Text** is escaped, so characters such as `*`, `<` or the `&` of `&amp;` read as text. What starts a block only at
  the start of a line, such as `#`, `+ `, `1.` or `===`, is escaped where a line starts: at the start of a paragraph or
  a list item, and after a hard break. The spaces and the tabs that start a line are removed: Markdown ignores them,
  and four of them would start a code block. The text of a code mark is written as it is, inside a code span, where a
  line ending becomes a space.
- **URLs in the text**, such as `https://example.com`, `www.example.com` or `mailto:`, stay text: the colon or the dot
  that starts them is escaped (`https\://example.com`, `www\.example.com`). GitHub Flavored Markdown and Markdig link
  such a URL up to the next whitespace or `<`, through the backtick that starts a code span after it, and the code
  would be read as Markdown or raw HTML. The text of a link is not escaped: these URLs do not become links there.
- **Cards** (`inlineCard`, `blockCard`, `embedCard`) become a link, named after the card when the document gives its
  name, or an autolink (`<https://example.com>`) otherwise. A URL that is not an absolute URI, such as `example.com`,
  becomes a link whose text is the URL: between angle brackets, it would be read as raw HTML.
- **Links** keep their destination and title. The whitespace, the control characters, `<`, `>` and the backticks of
  the destination are percent-encoded, as browsers encode them, and the line endings, `<`, `>` and the backticks of the
  title are written as character references. The parentheses of the destination are escaped when they are unbalanced or
  nested more than 32 times, where CommonMark parsers such as cmark stop reading it.
- **Code blocks** keep their language when it holds only letters, digits and `-`, `+`, `_`, `.` or `#`, such as
  `csharp` or `objective-c`. Any other language is dropped: it is written after the opening fence, where a line ending
  or a backtick would end the code block. A carriage return in the code is written as a line feed, because Markdown
  reads it as a line ending: the next line gets the indentation of the block and the prefixes of the quotes and lists
  around it. A code block among inline nodes, such as in a paragraph, is written as code spans, as in a pipe table cell.
- **Emoji** are escaped like text, whether written as their characters or as their short name.
- **Extensions** become their text; a `bodiedExtension` becomes its content.
- **Layouts** are flattened: the columns are written one after the other.
- **Marks without a Markdown equivalent** (`underline`, `textColor`, `backgroundColor`, `annotation`, `border`,
  `alignment`, `indentation`, `breakout`) are dropped, and their text is kept, joined to the text around it. `subsup`
  becomes `<sub>` or `<sup>`.
