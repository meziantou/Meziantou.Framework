---
title: Reading and writing
description: The parts of Mermaid every diagram shares, the configuration, the errors, the warnings, and writing Mermaid text.
---

## Shared syntax

Every type of diagram reads the parts of Mermaid they share:

- The YAML front matter between two `---` lines: its `title` is the title of the diagram, and its `config` the configuration. The front matter can be indented, as in a list of a Markdown document, when its two `---` lines have the same indent. A front matter that is not a mapping is ignored.
- The `%%{init: ...}%%` directives, which also set the configuration. They are read after the front matter: a directive in the title of the front matter is part of the title. As in Mermaid, they are read everywhere else, also inside the labels.
- The `%%` comments, on their own line. As in Mermaid, a `%%` inside a text is part of the text for most of the types of diagrams (`A --> B : 50%% done`).
- The accessibility statements `accTitle:` and `accDescr:` (or `accDescr { ... }` on several lines), which become the title and the description of the SVG.
- The entity codes, such as `#quot;` for a quote and `#35;` for a `#`, in the texts of the diagram and in the accessibility statements. The `title` of the front matter is written as it is.

The configuration sets the theme (`theme`, `themeVariables`, see [themes](../Diagrams/05-Theming.md)), `fontFamily`, `fontSize`, and the options of the diagram, such as `flowchart.curve`, `flowchart.nodeSpacing`, `flowchart.rankSpacing`, `flowchart.wrappingWidth` and `flowchart.diagramPadding`.

## Errors

A text that is not valid Mermaid throws a [MermaidParseException](cref:Meziantou.Framework.Mermaid.MermaidParseException), whose [Error](cref:Meziantou.Framework.Mermaid.MermaidParseException.Error) gives the line and the column of the problem. [TryParse](cref:Meziantou.Framework.Mermaid.MermaidDocument.TryParse) returns it instead:

<!-- ref:../../tests/Meziantou.Framework.Mermaid.Tests/MermaidDocumentTests.cs;region=Mermaid_Errors;format=md-fenced-code-block;dedent=true -->
```csharp
var text = """
    flowchart TD
        A --> B
        B --> [oops]
    """;

// TryParse returns the position of the first error instead of throwing a MermaidParseException
Assert.False(MermaidDocument.TryParse(text, options: null, out _, out var error));
Assert.Equal((3, 11), (error.Line, error.Column));
```
<!-- endref -->

[MermaidParseOptions](cref:Meziantou.Framework.Mermaid.MermaidParseOptions) limits the size of the text, the number of nodes and edges and the depth of the nesting, as Mermaid does: keep the limits when the text comes from users. The depth also bounds the expressions of a railroad diagram: each group, and each operator such as `*`, `?`, `+` or the `-` of an EBNF exception, nests the expression one level deeper. `(b*)*` has the same depth as `b**`. In a packet diagram, a field counts as one node for each of its rows. The classes given to the elements (`class A,B x,y` gives two classes to two elements) are limited to 20 times the number of nodes, and so are the values of a radar chart.

A text within these limits can still describe a diagram that is [too large to draw](../Diagrams/04-DiagramTypes/01-Overview.md): drawing it throws an `InvalidOperationException`.

## Warnings

Some valid Mermaid has no equivalent in the diagrams: the JavaScript callbacks of `click`, the hand-drawn look, the icons, the animations of the edges, and the style properties or values that are not supported. The parser ignores them and reports them in [Warnings](cref:Meziantou.Framework.Mermaid.MermaidDocument.Warnings), with their position. A link whose address could run a script (`javascript:`) is ignored too: only `http`, `https`, `mailto` and relative addresses are kept.

## Write a diagram

[MermaidWriter.Write](cref:Meziantou.Framework.Mermaid.MermaidWriter.Write) writes a diagram as Mermaid text, which Mermaid and the parser read back. Use it to put a diagram built in C# in a Markdown page that renders Mermaid:

<!-- ref:../../tests/Meziantou.Framework.Mermaid.Tests/MermaidDocumentTests.cs;region=Mermaid_Write;format=md-fenced-code-block;dedent=true -->
```csharp
var flowchart = new FlowchartDiagram { Direction = DiagramDirection.LeftToRight };
var start = flowchart.AddNode("start", "Start", FlowchartNodeShape.Stadium);
var end = flowchart.AddNode("end_node", "End", FlowchartNodeShape.DoubleCircle);
flowchart.AddEdge(start, end, "done").LineStyle = FlowchartLineStyle.Dotted;

var text = MermaidWriter.Write(flowchart);
```
<!-- endref -->

The writer throws an `ArgumentException` for what Mermaid cannot express, such as an identifier with spaces or a keyword (`end`, `style`...). The other cases are the elements that would be lost or read as something else: several nodes with the same identifier, a lollipop interface without relation, a label where the syntax has none, an empty label where Mermaid would show the identifier instead (states, participants, Kanban items), a cycle of links in a sankey chart, a setting out of the range that the parser reads... A text never becomes a directive: the writer encodes `%%`, or throws when the syntax has no way to write it. It writes the theme when it is one of the themes of Mermaid; a modified theme is not written. An empty or blank accessible title or description is not written, so reading the text back gives no title or description. As in Mermaid, only a line feed or a carriage return ends an accessible title: the writer writes them as entity codes (`#10;`, `#13;`), while the other Unicode line breaks (U+0085, U+2028, U+2029) are written as they are.

The parser limits the sizes, so that a text cannot ask for a huge drawing: the padding (`diagramPadding`) is at most 1000 pixels, `nodeSpacing` and `rankSpacing` at most 10,000, `flowchart.wrappingWidth` at most 100,000, and the size of a Venn diagram is between 1 and 100,000. The parser ignores a value out of these limits, with a warning for the padding. A diagram built in C# accepts larger values, but writing it throws an `ArgumentException`.

## Supported diagrams

[SupportedDiagramTypes](cref:Meziantou.Framework.Mermaid.MermaidDocument.SupportedDiagramTypes) lists the keywords the parser reads. A text of another type of Mermaid diagram throws an error that says the type is not supported yet. See the [diagram types](../Diagrams/04-DiagramTypes/01-Overview.md) and the [charts](04-Charts/01-Overview.md).
