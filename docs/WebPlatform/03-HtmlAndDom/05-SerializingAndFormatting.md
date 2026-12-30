---
title: Serializing and formatting
description: Write a document or a node back as HTML, minified, indented, with formatted CSS or with your own rules, or as XML.
---

## Write a node as HTML

[InnerHtml](cref:Meziantou.Framework.WebPlatform.Dom.Element.InnerHtml) and [OuterHtml](cref:Meziantou.Framework.WebPlatform.Dom.Element.OuterHtml) return the markup of an element, and [Document.GetHtml()](cref:Meziantou.Framework.WebPlatform.Dom.Document.GetHtml) the markup of a whole document, as a browser serializes them. `ToHtml(formatter)` writes a node with a formatter of the [Meziantou.Framework.WebPlatform.Formatting](cref:Meziantou.Framework.WebPlatform.Formatting) namespace, and `ToHtml(TextWriter, formatter)` writes it to a `TextWriter` without building a string:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Dom/BrowsingContextTests.cs;region=WebPlatform_UpdateDom;format=md-fenced-code-block;dedent=true -->
```csharp
var document = HtmlDocumentParser.ParseDocument("""
    <ul>
      <li><a href="/a">A</a>
      <li><a href="/b">B</a>
    </ul>
    """);
var list = document.QuerySelector("ul")!;

// Create elements
var item = document.CreateElement<HtmlLIElement>();
var link = document.CreateElement<HtmlAnchorElement>();
link.Href = "/c";
link.TextContent = "C";
link.ClassList.Add("important");
link.SetAttribute("data-id", "3");
item.Append(link);
list.Append(item);

// Parse markup into an element, edit the styles, remove nodes
list.InsertAdjacentHtml("beforeend", "<li><a href=/d>D</a>");
link.Style.SetProperty("text-decoration", "underline");
document.QuerySelector("a[href='/b']")?.Remove();

// Serialize the document
var html = document.GetHtml();
var indented = document.ToHtml(new HtmlPrettyFormatter());
var minified = document.ToHtml(new HtmlMinifyFormatter());
Assert.StartsWith("<html><head></head><body><ul>", html, StringComparison.Ordinal);
Assert.Equal("""
    <html>
      <head></head>
      <body>
        <ul>
          <li>
            <a href="/a">A</a>
          </li>
          <li></li>
          <li>
            <a href="/c" class="important" data-id="3" style="text-decoration: underline;">C</a>
          </li>
          <li>
            <a href="/d">D</a>
          </li>
        </ul>
      </body>
    </html>
    """, indented);
Assert.Equal("""<ul><li><a href=/a>A</a><li><li><a href=/c class=important data-id=3 style="text-decoration: underline;">C</a><li><a href=/d>D</a></ul>""", minified);
```
<!-- endref -->

| Formatter | Output |
| --- | --- |
| [HtmlFormatter.Default](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.Default) (no formatter) | The serialization of the browsers: the same markup as [OuterHtml](cref:Meziantou.Framework.WebPlatform.Dom.Element.OuterHtml) and [GetHtml()](cref:Meziantou.Framework.WebPlatform.Dom.Element.GetHtml) |
| [HtmlMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter) | A smaller markup that is parsed to the same document and rendered the same way |
| [HtmlPrettyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlPrettyFormatter) | An indented markup, to read or compare documents |

An element is written with its tags; a document or a fragment is written as its children. The formatters are immutable: create them once and share them between threads. They never change the document.

## Minify

[HtmlMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter) removes the comments, collapses the whitespace, omits the optional tags (`<html>`, `<head>`, `</p>`, `</li>`...) and removes the quotes of the attributes that do not need them. Each transformation has an option: [RemoveComments](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.RemoveComments), [CollapseWhitespace](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.CollapseWhitespace), [TrimTrailingWhitespaceInPreformattedText](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.TrimTrailingWhitespaceInPreformattedText), [OmitOptionalTags](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.OmitOptionalTags), [RemoveAttributeQuotes](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.RemoveAttributeQuotes) and [RemoveScriptTypeAttribute](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.RemoveScriptTypeAttribute) (all true by default), and [PreservedStartTags](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.PreservedStartTags) keeps the start tags that some tools expect (`["html", "head"]`).

An optional end tag is only omitted when the parser closes the element at the same place: `</p>` is written at the end of a `span` or a `label`, whose end tag does not close a paragraph, and before a table in quirks mode. The identifiers of the `<!DOCTYPE>` are only written when they select the quirks mode or the limited-quirks mode, so that the minified page has the same mode. A `textarea` or a `pre` whose text starts with a newline is written with one more newline, because the parser drops the first one.

The whitespace that matters depends on the styles: a space between two inline elements is rendered, a space between two blocks is not. A floated or absolutely positioned element does not end the line that contains it, so a space is kept between the words around it. The minifier computes the `display` and `white-space` of the elements from the style sheets of the document, and keeps the whitespace that is significant for any media query. The content of `pre`, `textarea`, `script` and `style`, and of the SVG and MathML elements, is not modified. To minify the SVG elements too, set [SvgElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMinifyFormatter.SvgElementFormatter): see [Minify the SVG of an HTML page](10-MinifyingSvg.md#minify-the-svg-of-an-html-page).

### The noscript elements

A browser that runs scripts reads the content of a `noscript` element as a text that ends at the first `</noscript`, even in a comment, an attribute or a style sheet. The parser reads this content as elements by default. So that the element ends at the same place in the minified page, a comment of a `noscript` element that contains `</noscript` is kept, and a style sheet is written as it is when it contains `</noscript`, before or after its minification.

An attribute whose value contains `</noscript` is always written escaped (`&lt;/noscript`), as in the browsers, which can move the end of the element. To write the content of the `noscript` elements without any change, parse the page with [ScriptingEnabled](cref:Meziantou.Framework.WebPlatform.HtmlParserOptions.ScriptingEnabled) set to `true`: it is then a text. No script runs.

## Indent

[HtmlPrettyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlPrettyFormatter) writes each node on its own line, indented by its depth ([Indentation](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlPrettyFormatter.Indentation), two spaces by default; [NewLine](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlPrettyFormatter.NewLine), `"\n"` by default). An element whose only content is a text is written on one line, and the content of `pre`, `textarea`, `script` and `style` is written as it is. Two documents that differ only by their whitespace have the same indented output: use it to compare HTML in tests, not to write the pages you serve.

## Format the CSS of the page

By default, the content of the `style` elements and the `style` attributes is written as it is. Set [StyleElementFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.StyleElementFormatter) and [StyleAttributeFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.StyleAttributeFormatter) to format them with a [CSS formatter](../04-Css/05-FormattingCss.md):

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Formatting/HtmlStyleFormattingTests.cs;region=WebPlatform_FormatStyles;format=md-fenced-code-block;dedent=true -->
```csharp
var document = HtmlDocumentParser.ParseDocument("""
    <style>
      /* The title */
      h1 { color: #ff0000; margin: 0px 0px 0px 0px }
    </style>
    <h1 style="font-weight : bold ;">Title</h1>
    """);

var minified = document.ToHtml(new HtmlMinifyFormatter
{
    StyleElementFormatter = new CssMinifyFormatter(),
    StyleAttributeFormatter = new CssMinifyFormatter(),
});
Assert.Equal("<style>h1{color:#f00;margin:0px}</style><h1 style=font-weight:bold>Title</h1>", minified);
```
<!-- endref -->

The CSS is parsed then written back, so what a browser drops is dropped: the comments, the invalid rules and the declarations of unsupported properties. This is why the two options are off by default.

The escapes of the strings are decoded: `"\3c/style>"` is written `"</style>"`. A style sheet whose formatted text would end its `style` element, or a `noscript` element around it, is written as it is.

## Write a node as XML

[ToXml](cref:Meziantou.Framework.WebPlatform.Dom.Node.ToXml) writes a node as XML, the markup of `XMLSerializer.serializeToString()` in the browsers: the elements without content are written `<body/>`, and the namespace declarations that the elements and attributes need are added. Use it for the XML and SVG documents, which are not HTML:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Formatting/SvgMinifyFormatterTests.cs;region=WebPlatform_WriteXml;format=md-fenced-code-block;dedent=true -->
```csharp
var document = new DomParser().ParseFromString("<note xmlns='urn:notes'><to>Alice &amp; Bob</to><body/></note>", DomParserSupportedType.ApplicationXml);

var xml = document.ToXml();
Assert.Equal("""<note xmlns="urn:notes"><to>Alice &amp; Bob</to><body/></note>""", xml);

using var writer = new StringWriter();
document.DocumentElement!.FirstElementChild!.ToXml(writer);
Assert.Equal("""<to xmlns="urn:notes">Alice &amp; Bob</to>""", writer.ToString());
```
<!-- endref -->

To write an SVG document with fewer characters, use a [SvgMinifyFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.SvgMinifyFormatter): see [Minifying SVG](10-MinifyingSvg.md).

## Write your own formatter

Derive from [HtmlFormatter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter) and [HtmlMarkupWriter](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMarkupWriter). The writer calls a virtual method for each node, whose default is the serialization of the browsers; override the ones you need. [ShouldWrite](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMarkupWriter.ShouldWrite) skips a node and its descendants:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Formatting/HtmlFormatterTests.cs;region=WebPlatform_CustomHtmlFormatter;format=md-fenced-code-block;dedent=true -->
```csharp
/// <summary>Writes the markup of the nodes without their comments.</summary>
private sealed class NoCommentFormatter : HtmlFormatter
{
    protected override HtmlMarkupWriter CreateWriter(TextWriter output) => new Writer(output);

    private sealed class Writer(TextWriter output) : HtmlMarkupWriter(output)
    {
        protected override bool ShouldWrite(Node node) => node is not Comment;
    }
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Formatting/HtmlFormatterTests.cs;region=WebPlatform_UseCustomHtmlFormatter;format=md-fenced-code-block;dedent=true -->
```csharp
var document = HtmlDocumentParser.ParseDocument("<!-- build 42 --><p>Hello <!-- todo -->world</p>");
var html = document.Body!.ToHtml(new NoCommentFormatter());
Assert.Equal("<body><p>Hello world</p></body>", html);
```
<!-- endref -->

The writer walks the tree without recursion, so deep documents do not overflow the stack. [WriteAttribute](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMarkupWriter.WriteAttribute), [WriteRawText](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMarkupWriter.WriteRawText) and the other methods change how each part is written, and [Depth](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlMarkupWriter.Depth) is the depth of the current node. [HtmlFormatter.IsVoidElement](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.IsVoidElement), [HasRawTextContent](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.HasRawTextContent), [GetSerializedTagName](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.GetSerializedTagName), [GetSerializedAttributeName](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.GetSerializedAttributeName) and [WriteEscaped](cref:Meziantou.Framework.WebPlatform.Formatting.HtmlFormatter.WriteEscaped) are the building blocks of the serialization.
