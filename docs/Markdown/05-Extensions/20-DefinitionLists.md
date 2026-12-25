---
title: Definition lists
description: Write glossaries and lists of terms with their definitions, rendered as <dl>.
---

[DefinitionLists](cref:Meziantou.Framework.Markdown.MarkdownExtensions.DefinitionLists) writes glossaries, lists of options or FAQs, where each term has a definition: the lines of a paragraph are terms when the next line starts with `:` or `~`, and the definition follows the marker. They are rendered as `<dl>`, `<dt>` and `<dd>`.

<!-- ref:../../../tests/Meziantou.Framework.Markdown.Tests/MarkdownSyntaxTreeTests.cs;region=MarkdownSyntaxTree_DefinitionLists;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists };
var tree = MarkdownSyntaxTree.ParseText("Apple\nPear\n:   A fruit.\n:   A tree.\n", options);

// The lines of the paragraph before the marker are the terms, and a marker after a definition starts another one
var list = Assert.IsType<MarkdownDefinitionListSyntax>(tree.GetRoot().Blocks.Single());
Assert.Equal(["Apple", "Pear"], list.Items[0].Terms.Select(term => term.GetPlainText()).ToArray());
Assert.Empty(list.Items[1].Terms);
Assert.Equal("<dl>\n<dt>Apple</dt>\n<dt>Pear</dt>\n<dd>A fruit.</dd>\n<dd>A tree.</dd>\n</dl>\n", MarkdownHtmlRenderer.ToHtml(tree));
```
<!-- endref -->

## Syntax

- The marker is followed by at least one space or tab, such as `: definition`: `:definition` is not a definition. The content starts after this whitespace, at most four columns from the start of the line.
- The next lines of a definition are indented by four columns, so that a definition can have several blocks.
- A blank line in a definition ends the blocks that are open in it, such as a list: a list item after the blank line starts another list, which is in the definition when the line is indented, and after the definition list when it is not.
- Another marker starts the next definition of the same terms.
- The only paragraph of a definition is rendered without `<p>`. The paragraphs of a definition that has several blocks or a blank line are rendered with `<p>`, also in a tight list. A blank line in the definition makes the list around it loose, unless the definition list ends the last item.

## Syntax tree

A [MarkdownDefinitionListSyntax](cref:Meziantou.Framework.Markdown.MarkdownDefinitionListSyntax) has [MarkdownDefinitionItemSyntax](cref:Meziantou.Framework.Markdown.MarkdownDefinitionItemSyntax) definitions, each with its terms and its blocks.
