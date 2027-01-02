---
title: XML
description: Parse XML into a lossless tree, find nodes with XPath, edit attributes and elements, format a document, and read its diagnostics.
---

`Meziantou.Framework.Language.Xml` parses XML into a tree that keeps every character, attribute quotes included, so you can change a version in a `.csproj` or a `.nuspec` and keep the rest of the file as it is. It finds nodes with XPath, and formats a document on request.

<InstallNuGetPackage Id="Meziantou.Framework.Language.Xml" />

## Parse, find and edit

[XmlSyntaxTree.ParseText](cref:Meziantou.Framework.Language.Xml.XmlSyntaxTree.ParseText) reads a string. [ReplaceNode](cref:Meziantou.Framework.Language.Xml.XmlDocumentSyntax.ReplaceNode) with an XPath expression finds a node and replaces it with what your function returns:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_Overview;format=md-fenced-code-block;dedent=true -->
```csharp
const string Xml = "<root><item version='1.0.0' /></root>";

var tree = XmlSyntaxTree.ParseText(Xml);

// The text comes back exactly as it went in.
Assert.Equal(tree.GetText().Text, tree.GetRoot().ToFullString());

// Find a node with XPath, and edit it without touching anything else.
var updated = tree.GetRoot().ReplaceNode("//item/@version", node => ((XmlAttributeSyntax)node).WithValue("2.0.0"));

Assert.Equal("<root><item version='2.0.0' /></root>", updated.ToFullString());
```
<!-- endref -->

[ReplaceNode](cref:Meziantou.Framework.Language.Xml.XmlDocumentSyntax.ReplaceNode) throws an `InvalidOperationException` when the expression matches nothing.

## The shape of a tree

An [XmlDocumentSyntax](cref:Meziantou.Framework.Language.Xml.XmlDocumentSyntax) holds its top-level nodes in [Nodes](cref:Meziantou.Framework.Language.Xml.XmlDocumentSyntax.Nodes). A node of a document or of the content of an element is one of:

| Node | Is |
| --- | --- |
| [XmlElementSyntax](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax) | `<item>…</item>`: [StartTag](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.StartTag), [Content](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.Content), [EndTag](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.EndTag) |
| [XmlEmptyElementSyntax](cref:Meziantou.Framework.Language.Xml.XmlEmptyElementSyntax) | `<item />`: attributes, but no content and no end tag |
| [XmlTextSyntax](cref:Meziantou.Framework.Language.Xml.XmlTextSyntax) | Character data, whitespace between tags included |
| [XmlCommentSyntax](cref:Meziantou.Framework.Language.Xml.XmlCommentSyntax), [XmlCDataSectionSyntax](cref:Meziantou.Framework.Language.Xml.XmlCDataSectionSyntax), [XmlProcessingInstructionSyntax](cref:Meziantou.Framework.Language.Xml.XmlProcessingInstructionSyntax) | `<!-- -->`, `<![CDATA[ ]]>`, `<?target data?>` |
| [XmlDeclarationSyntax](cref:Meziantou.Framework.Language.Xml.XmlDeclarationSyntax), [XmlDocumentTypeSyntax](cref:Meziantou.Framework.Language.Xml.XmlDocumentTypeSyntax) | `<?xml … ?>`, `<!DOCTYPE …>` |
| [XmlSkippedTextSyntax](cref:Meziantou.Framework.Language.Xml.XmlSkippedTextSyntax) | Text the parser could not use |

`<item/>` and `<item></item>` are different node types. Both have `Name`, `Attributes` and `GetAttribute(name)`. Every character is a token, including `<`, `/>`, `=` and the quotes of an attribute value:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_Tokens;format=md-fenced-code-block;dedent=true -->
```csharp
var attribute = (XmlAttributeSyntax)tree.GetRoot().SelectSingleSyntaxNode("//item/@version")!;

Assert.Equal("version", attribute.NameToken.Text);
Assert.Equal("'", attribute.StartQuoteToken.Text);
Assert.Equal("1.0.0", attribute.ValueToken.Text);
Assert.Equal("1.0.0", attribute.Value);
```
<!-- endref -->

## Whitespace and text

Inside a tag, whitespace is trivia. Between tags, it is text: an [XmlTextSyntax](cref:Meziantou.Framework.Language.Xml.XmlTextSyntax) in the content of the element, because it is character data an application may read:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_Trivia;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = XmlSyntaxTree.ParseText("<root>\n  <book id = '1' />\n</root>");
var book = (XmlEmptyElementSyntax)tree.GetRoot().SelectSingleSyntaxNode("//book")!;

Assert.Equal(" ", book.Attributes[0].NameToken.LeadingTrivia.ToFullString());
Assert.Equal(" ", book.Attributes[0].EqualsToken.LeadingTrivia.ToFullString());

var root = (XmlElementSyntax)tree.GetRoot().Nodes[0];
Assert.Equal("\n  ", ((XmlTextSyntax)root.Content[0]).Text);
```
<!-- endref -->

## Values

The tree keeps the text as written, references included. [XmlAttributeSyntax.Value](cref:Meziantou.Framework.Language.Xml.XmlAttributeSyntax.Value) and [XmlTextSyntax.Value](cref:Meziantou.Framework.Language.Xml.XmlTextSyntax.Value) are what an XML processor reads: character references and the five predefined entities are resolved, line breaks become `\n`, and an attribute value turns each tab and line break into a space. Other entities are left as written, since resolving them means reading the DTD.

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_Values;format=md-fenced-code-block;dedent=true -->
```csharp
var root = XmlSyntaxTree.ParseText("<note title='Tom &amp; Jerry'>1 &lt; 2</note>").GetRoot();
var note = (XmlElementSyntax)root.Nodes[0];
var title = note.GetAttribute("title")!;

// The text as written, and the value an XML processor reads
Assert.Equal("Tom &amp; Jerry", title.ValueToken.Text);
Assert.Equal("Tom & Jerry", title.Value);
Assert.Equal("1 < 2", ((XmlTextSyntax)note.Content[0]).Value);

// WithValue escapes what it has to
var updated = root.ReplaceNode(title, title.WithValue("Tom & Jerry's"));
Assert.Equal("<note title='Tom &amp; Jerry&apos;s'>1 &lt; 2</note>", updated.ToFullString());
```
<!-- endref -->

[WithValue](cref:Meziantou.Framework.Language.Xml.XmlAttributeSyntax.WithValue) escapes what XML requires, and writes a tab or a line break as a character reference, so the value it sets is the value read back. When a malformed document left out the `=` or the quotes, as in `<a b=c>`, it writes them.

## Find nodes with XPath

[SelectSyntaxNodes](cref:Meziantou.Framework.Language.Xml.XmlSyntaxNode.SelectSyntaxNodes) and [SelectSingleSyntaxNode](cref:Meziantou.Framework.Language.Xml.XmlSyntaxNode.SelectSingleSyntaxNode) return the nodes an XPath expression selects:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_SelectSyntaxNodes;format=md-fenced-code-block;dedent=true -->
```csharp
var root = XmlSyntaxTree.ParseText("""
    <Project>
      <ItemGroup>
        <PackageReference Include="Meziantou.Framework.Language.Xml" Version="4.0.0" />
        <PackageReference Include="Meziantou.Framework.Language.Json" Version="4.0.0" />
      </ItemGroup>
    </Project>
    """).GetRoot();

var packages = new List<string>();
foreach (var node in root.SelectSyntaxNodes("//PackageReference/@Include"))
{
    packages.Add(((XmlAttributeSyntax)node).Value);
}

Assert.Equal(["Meziantou.Framework.Language.Xml", "Meziantou.Framework.Language.Json"], packages);
```
<!-- endref -->

Pass an `XmlNamespaceManager` to use prefixes:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_XPathWithNamespaces;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = XmlSyntaxTree.ParseText("<root xmlns:pkg='urn:test'><pkg:item pkg:version='1.0.0' /></root>");
var namespaces = new XmlNamespaceManager(new NameTable());
namespaces.AddNamespace("pkg", "urn:test");

var item = tree.GetRoot().SelectSingleSyntaxNode("//pkg:item", namespaces);
var version = tree.GetRoot().SelectSingleSyntaxNode("//pkg:item/@pkg:version", namespaces);

Assert.IsType<XmlEmptyElementSyntax>(item);
Assert.Equal("1.0.0", ((XmlAttributeSyntax)version!).Value);
```
<!-- endref -->

An expression starts from the node you call the method on: `element.SelectSyntaxNodes("item")` returns the children of `element`, and `//item` searches the whole document. On a node that is not in a document, it searches the nodes above and below that node.

[SelectNodes](cref:Meziantou.Framework.Language.Xml.XmlSyntaxNode.SelectNodes) and [SelectSingleNode](cref:Meziantou.Framework.Language.Xml.XmlSyntaxNode.SelectSingleNode) return `XPathNavigator`s instead, and [CreateNavigator()](cref:Meziantou.Framework.Language.Xml.XmlSyntaxNode.CreateNavigator) returns a navigator positioned on a node. An [XmlDocumentSyntax](cref:Meziantou.Framework.Language.Xml.XmlDocumentSyntax) is an `IXPathNavigable`, so it can be passed to the .NET APIs that take one, such as `XslCompiledTransform`.

The first query on a document reads all of it, and the next ones reuse the result. An edit creates another document, whose first query reads it again.

### What XPath sees

XPath has its own view of a document, which is not the syntax tree:

- A namespace declaration is a namespace node, not an attribute: `//@*` does not return `xmlns:p="…"`. `//namespace::p` returns the [XmlAttributeSyntax](cref:Meziantou.Framework.Language.Xml.XmlAttributeSyntax) that declares it.
- Text and CDATA sections next to each other are a single text node. [SelectSyntaxNodes](cref:Meziantou.Framework.Language.Xml.XmlSyntaxNode.SelectSyntaxNodes) returns every node it is made of.
- The XML declaration, the document type declaration, and the whitespace around the root element are not nodes. To reach them, use [Nodes](cref:Meziantou.Framework.Language.Xml.XmlDocumentSyntax.Nodes).
- Whitespace between tags is a text node, as in an `XmlDocument` that preserves it.
- The document type declaration is not applied: an entity reference is seen as the text `&name;`, default attributes are not added, and `id()` returns nothing.

## Edit a document

Every node has a `With…` method for each of its parts: [XmlAttributeSyntax.WithValue](cref:Meziantou.Framework.Language.Xml.XmlAttributeSyntax.WithValue) and [WithName](cref:Meziantou.Framework.Language.Xml.XmlAttributeSyntax.WithName), [XmlElementSyntax.WithValue](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.WithValue), [WithInnerText](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.WithInnerText), [WithName](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.WithName) and [WithContent](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.WithContent), and so on. `SyntaxFactory` builds new nodes:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=SyntaxFactory_XmlDocument;format=md-fenced-code-block;dedent=true -->
```csharp
var node = SyntaxFactory.XmlEmptyElement("package", [SyntaxFactory.XmlAttribute("version", "1.0.0")]);
var document = SyntaxFactory.XmlDocument(node);
Assert.Equal("<package version=\"1.0.0\" />", document.ToFullString());
```
<!-- endref -->

A replacement does not take the trivia of the node it replaces: use [WithTriviaFrom](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.WithTriviaFrom) to keep it. See [Editing trees](03-Concepts/06-EditingTrees.md).

### Text and markup

[XmlElementSyntax.WithValue](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.WithValue), [XmlTextSyntax.WithValue](cref:Meziantou.Framework.Language.Xml.XmlTextSyntax.WithValue) and [SyntaxFactory.XmlTextValue](cref:Meziantou.Framework.Language.Xml.SyntaxFactory.XmlTextValue) take a text and escape it. [WithInnerText](cref:Meziantou.Framework.Language.Xml.XmlElementSyntax.WithInnerText), [XmlTextSyntax.WithText](cref:Meziantou.Framework.Language.Xml.XmlTextSyntax.WithText) and [SyntaxFactory.XmlText](cref:Meziantou.Framework.Language.Xml.SyntaxFactory.XmlText) take markup and write it as it is, so do not give them a text you do not control:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_TextValue;format=md-fenced-code-block;dedent=true -->
```csharp
var root = XmlSyntaxTree.ParseText("<note>draft</note>").GetRoot();
var note = (XmlElementSyntax)root.Nodes[0];

// WithValue escapes the text, and WithInnerText writes markup as it is
Assert.Equal("<note>1 &lt; 2</note>", note.WithValue("1 < 2").ToFullString());
Assert.Equal("<note>1 &lt; <b>2</b></note>", note.WithInnerText("1 &lt; <b>2</b>").ToFullString());

// The same for a new node
Assert.Equal("1 &lt; 2", SyntaxFactory.XmlTextValue("1 < 2").ToFullString());
```
<!-- endref -->

What XML cannot represent throws an `ArgumentException`: a name that is not valid, `--` in a comment, `]]>` in a CDATA section, `?>` in a processing instruction, whitespace at the start of the data of a processing instruction, or a character such as U+0001. The methods that take tokens do not check them.

## Format a document

[Formatter.Format](cref:Meziantou.Framework.Language.Xml.Formatter.Format) lays a document out again: each element whose content is only elements, comments and processing instructions gets each child on its own line, indented one level deeper. It is the only API of these packages that reformats, and it never changes text: an element that contains text or CDATA, and the elements under `xml:space="preserve"`, keep their whitespace.

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=Formatter_Format;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = XmlSyntaxTree.ParseText("<root><item/></root>");
var formatted = Formatter.Format(tree);
Assert.Equal("<root>\n  <item />\n</root>", formatted.ToFullString());
```
<!-- endref -->

Besides the whitespace between tags, it changes only how the tags and the line breaks are written:

- An attribute value is written between double quotes, with a double quote it contains written as `&quot;`, and a single space separates the attributes.
- Each line break of the document (`\r\n`, `\r` or `\n`) becomes `\n`, which is how an XML processor reads it.

Everything else stays as you wrote it: the prefixes, the character and entity references, `<a></a>` rather than `<a />`, the encoding of the XML declaration, and the document type declaration.

A document that has a [diagnostic](#diagnostics) is returned as it is, as the same instance: fix it first. The annotations of the nodes are kept, and the line breaks and indentation the formatter writes have [Formatter.Annotation](cref:Meziantou.Framework.Language.Xml.Formatter.Annotation).

[XmlFormattingOptions](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions) sets the layout:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlFormattingOptions_Format;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = XmlSyntaxTree.ParseText("<root><item id=\"1\"/></root>");
var options = new XmlFormattingOptions { IndentationSize = 4, NewLine = "\r\n", SpaceAroundEquals = true };
var formatted = Formatter.Format(tree.GetRoot(), options);
Assert.Equal("<root>\r\n    <item id = \"1\" />\r\n</root>", formatted.ToFullString());
```
<!-- endref -->

| Option | Default | Sets |
| --- | --- | --- |
| [IndentationSize](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.IndentationSize) | 2 | The number of spaces per level |
| [UseTabs](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.UseTabs) | `false` | Whether each level is a tab |
| [NewLine](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.NewLine) | `"\n"` | The line break between the nodes the formatter puts on their own line |
| [PreserveSingleLineElements](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.PreserveSingleLineElements) | `false` | Whether an element written on one line is kept as it is |
| [AttributeWrapping](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.AttributeWrapping) | `false` | Whether each attribute of an element that has more than one goes on its own line |
| [SpaceAroundEquals](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.SpaceAroundEquals) | `false` | Whether `=` has a space on both sides |
| [SpaceBeforeSelfClosingSlash](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.SpaceBeforeSelfClosingSlash) | `true` | Whether a self-closing tag ends with ` />` rather than `/>` |
| [MaxDepth](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.MaxDepth) | 64 | The number of nested element levels laid out |

The root element is at depth 1. An element deeper than [MaxDepth](cref:Meziantou.Framework.Language.Xml.XmlFormattingOptions.MaxDepth) still starts on its own line, but its whitespace is kept as it is, like the content of an element that contains text. The limit bounds the indentation, so a deeply nested document does not produce an output much larger than itself. A value less than 1 throws an `ArgumentOutOfRangeException`.

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlFormattingOptions_MaxDepth;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = XmlSyntaxTree.ParseText("<root><a><b><c/></b></a><d>  <e/></d></root>");
var formatted = Formatter.Format(tree.GetRoot(), new XmlFormattingOptions { MaxDepth = 2 });
Assert.Equal("<root>\n  <a>\n    <b><c /></b>\n  </a>\n  <d>\n    <e />\n  </d>\n</root>", formatted.ToFullString());
```
<!-- endref -->

[XmlDocumentSyntax.NormalizeWhitespace()](cref:Meziantou.Framework.Language.Xml.XmlDocumentSyntax.NormalizeWhitespace) formats a document with the default options.

## Compare two documents

[XmlSyntaxTree.IsEquivalentTo](cref:Meziantou.Framework.Language.Xml.XmlSyntaxTree.IsEquivalentTo) tells whether two trees differ only by their layout. It ignores the whitespace the formatter can change (never the one inside an element that contains text or has `xml:space="preserve"`, at any depth), the quotes around the values, the way a character is escaped, and the XML declaration. Anything else is a difference: the prefix of a name, the order of the attributes, an entity reference and the text it stands for, a CDATA section and text, `<a/>` and `<a></a>`. When a document has a diagnostic, the texts are compared, and only the length of each run of whitespace is ignored.

## Diagnostics

The checks are those of a non-validating XML processor: the well-formedness constraints of XML 1.0 (Fifth Edition) and of Namespaces in XML 1.0. Any `1.x` version is accepted, and a value of `xml:space` other than `default` and `preserve` is ignored. The parser does not validate a document against a DTD or a schema.

In a document type declaration, the parser checks the name, the external identifier, and that the internal subset holds only declarations, comments, processing instructions and parameter entity references. It does not check:

- the content of the `<!ENTITY>`, `<!ELEMENT>`, `<!ATTLIST>` and `<!NOTATION>` declarations;
- the replacement text of the entities: an entity that refers to itself, whose text is not well-formed, or that is external and used in an attribute value.

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_Diagnostics;format=md-fenced-code-block;dedent=true -->
```csharp
var messages = new List<string>();
foreach (var diagnostic in XmlSyntaxTree.ParseText("<root>\n  <item>\n</root>").GetDiagnostics())
{
    var line = diagnostic.Location.GetLineSpan().Start;
    messages.Add($"{diagnostic.Id} ({line.Line},{line.Character}): {diagnostic.Message}");
}

Assert.Equal(["XML0001 (1,2): Missing end tag for 'item'."], messages);
```
<!-- endref -->

| Id | Reported for |
| --- | --- |
| `XML0001` | An element with no end tag |
| `XML0002` | An unexpected, mismatched, or malformed end tag |
| `XML0003` | A character XML does not allow, such as U+0001, U+FFFE, or a lone surrogate |
| `XML0004` | A malformed or invalid character reference, an `&` that starts no reference, or an undeclared entity |
| `XML0005` | A `<` in an attribute value, or `]]>` in character data |
| `XML0006` | A duplicate attribute, including two that differ only by a prefix bound to the same namespace |
| `XML0007` | An unterminated XML declaration |
| `XML0008` | An unterminated comment |
| `XML0009` | An unterminated CDATA section |
| `XML0010` | An invalid start tag or attribute: text a tag cannot use, a missing `>`, a missing or unquoted value, or attributes not separated by whitespace |
| `XML0011` | An unterminated document type declaration, or an internal subset without its `]` |
| `XML0012` | An unterminated processing instruction |
| `XML0013` | An invalid or misplaced XML declaration |
| `XML0014` | A document that does not have exactly one root element, or holds text, a CDATA section, or a document type declaration where it cannot |
| `XML0015` | A comment containing `--` |
| `XML0016` | A processing instruction with no target, the reserved target `xml`, or no whitespace after its target |
| `XML0017` | A namespace error: an undeclared prefix, a name that is not a qualified name, or a reserved prefix misused |
| `XML0018` | A malformed document type declaration: an invalid name or external identifier, or text where a declaration is expected |

An entity reference counts as declared when the internal subset declares it, or when the document has an external subset or a parameter entity reference, which could declare it where the parser cannot see.

### Mistakes

The parser keeps the shape the author most likely meant, so one mistake gives one diagnostic:

- An end tag that matches an element further up closes the elements left open in between, each reported as missing its end tag. An end tag that matches no open element is kept as [XmlSkippedTextSyntax](cref:Meziantou.Framework.Language.Xml.XmlSkippedTextSyntax).
- A start tag without its `>` still opens its element, with a missing [GreaterThanToken](cref:Meziantou.Framework.Language.Xml.XmlElementStartTagSyntax.GreaterThanToken).
- Text a tag cannot use, as in `<a @ b="1">`, is kept as skipped text trivia, and the rest of the attributes are read as usual.
- An attribute value that meets what looks like the next tag before its closing quote stops there.
- A `<` that starts no markup, as in `a < b`, is skipped on its own.
- An unterminated XML declaration, document type declaration, or end tag stops at the next `<`. In an internal subset, which holds declarations, it stops at the next tag.

## Walk a tree

[XmlSyntaxWalker](cref:Meziantou.Framework.Language.Xml.XmlSyntaxWalker), [XmlSyntaxVisitor](cref:Meziantou.Framework.Language.Xml.XmlSyntaxVisitor) and [XmlSyntaxRewriter](cref:Meziantou.Framework.Language.Xml.XmlSyntaxRewriter) have a method per node type, such as `VisitElement` and `VisitAttribute`. `VisitElement` is not called for an [XmlEmptyElementSyntax](cref:Meziantou.Framework.Language.Xml.XmlEmptyElementSyntax), which has `VisitEmptyElement`:

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxVisitor_ElementCounter;format=md-fenced-code-block;dedent=true -->
```csharp
private sealed class ElementCounter : XmlSyntaxWalker
{
    public int Count { get; private set; }

    public override void VisitElement(XmlElementSyntax node)
    {
        Count++;
        base.VisitElement(node);
    }
}
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_WalkerUsage;format=md-fenced-code-block;dedent=true -->
```csharp
var counter = new ElementCounter();
counter.Visit(XmlSyntaxTree.ParseText("<root><a><b></b></a><c /></root>").GetRoot());

// <c /> is an XmlEmptyElementSyntax, so VisitElement does not count it
Assert.Equal(3, counter.Count);
```
<!-- endref -->

The parser reads elements nested to any depth. [XmlSyntaxWalker](cref:Meziantou.Framework.Language.Xml.XmlSyntaxWalker) and [XmlSyntaxRewriter](cref:Meziantou.Framework.Language.Xml.XmlSyntaxRewriter) go one call deeper for each level, so on a document nested deeper than the stack can hold they throw an `InsufficientExecutionStackException`, which can be caught, rather than end the process with a stack overflow. XPath keeps its own stack: [SelectSyntaxNodes](cref:Meziantou.Framework.Language.Xml.XmlSyntaxNode.SelectSyntaxNodes) and [ReplaceNode](cref:Meziantou.Framework.Language.Xml.XmlDocumentSyntax.ReplaceNode) work at any depth.
