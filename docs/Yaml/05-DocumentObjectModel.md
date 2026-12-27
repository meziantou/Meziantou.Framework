---
title: Document object model
description: Load YAML documents as a tree of nodes, navigate and change them, create documents, and convert nodes to objects.
---

The document object model represents YAML as a tree of nodes, without a .NET type for its content. Use it to read a few values of a document, to process documents whose shape varies, or to change a document and write it back. Its types are in the [Meziantou.Framework.Yaml.Nodes](cref:Meziantou.Framework.Yaml.Nodes) namespace.

| Type | Represents |
| --- | --- |
| [YamlStream](cref:Meziantou.Framework.Yaml.Nodes.YamlStream) | The whole text: a list of [YamlStreamDocument](cref:Meziantou.Framework.Yaml.Nodes.YamlStreamDocument) |
| [YamlStreamDocument](cref:Meziantou.Framework.Yaml.Nodes.YamlStreamDocument) | One document; [Contents](cref:Meziantou.Framework.Yaml.Nodes.YamlStreamDocument.Contents) is its root node |
| [YamlMapping](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping) | A mapping: an ordered list of key and value pairs, also usable as a dictionary |
| [YamlSequence](cref:Meziantou.Framework.Yaml.Nodes.YamlSequence) | A sequence: a list of nodes |
| [YamlValue](cref:Meziantou.Framework.Yaml.Nodes.YamlValue) | A scalar; [Value](cref:Meziantou.Framework.Yaml.Nodes.YamlValue.Value) is its text |

[YamlMapping](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping), [YamlSequence](cref:Meziantou.Framework.Yaml.Nodes.YamlSequence) and [YamlValue](cref:Meziantou.Framework.Yaml.Nodes.YamlValue) derive from [YamlNode](cref:Meziantou.Framework.Yaml.Nodes.YamlNode), which has an [Anchor](cref:Meziantou.Framework.Yaml.Nodes.YamlNode.Anchor) and a [Tag](cref:Meziantou.Framework.Yaml.Nodes.YamlNode.Tag), like `JsonNode` in System.Text.Json. A stream and a document are not nodes: a document cannot be the value of a mapping. To read a document without creating an object per node, use the [read-only document](11-ReadOnlyDocument.md) instead.

## Load a document

[YamlStream.Load](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.Load) reads a `TextReader`, such as a `StringReader` or a `StreamReader` over a file. Cast each node to its type to read it:

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/YamlNodeTest.cs;region=YamlStream_Load;format=md-fenced-code-block;dedent=true -->
```csharp
var stream = YamlStream.Load(new StringReader("""
    product:
      id: 1
      name: Sample product
    """));

var document = stream[0];
var root = (YamlMapping)document.Contents!;
var product = (YamlMapping)root["product"]!;
var name = ((YamlValue)product["name"]!).Value;
Assert.Equal("Sample product", name);
```
<!-- endref -->

The model expands each alias into a copy of the node of its anchor: the last node before the alias, in the same document, that has this anchor. An alias to a node that contains it, such as `&a [*a]`, would be a copy of itself: the model does not support these recursive aliases, and loading them throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException). A [YamlDocument](11-ReadOnlyDocument.md) can read them. When the YAML comes from an untrusted source, pass the options that limit this expansion: see [Reading untrusted YAML](09-UntrustedInput.md#document-object-model).

Code can also build a mapping or a sequence that contains itself. Such a node has no YAML text: writing it, copying it or enumerating its events throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException).

## Read several documents

A [YamlStream](cref:Meziantou.Framework.Yaml.Nodes.YamlStream) holds every document of the text, in order:

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/YamlNodeTest.cs;region=YamlStream_MultipleDocuments;format=md-fenced-code-block;dedent=true -->
```csharp
var stream = YamlStream.Load(new StringReader("""
    name: first
    ---
    name: second
    """));

var names = new List<string>();
foreach (var document in stream)
{
    var root = (YamlMapping)document.Contents!;
    names.Add(((YamlValue)root["name"]!).Value);
}

Assert.Equal(["first", "second"], names);
```
<!-- endref -->

## Navigate a document

A [YamlMapping](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping) enumerates its entries in document order, as key and value pairs. Its indexer, [TryGetValue](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping.TryGetValue), [ContainsKey](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping.ContainsKey) and [Remove](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping.Remove) accept a `string` key, and a [YamlNode](cref:Meziantou.Framework.Yaml.Nodes.YamlNode) key for keys that are not plain strings:

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/YamlNodeTest.cs;region=YamlMapping_Navigate;format=md-fenced-code-block;dedent=true -->
```csharp
var stream = YamlStream.Load(new StringReader("""
    services:
      web:
        image: nginx
        ports: [80, 443]
      cache:
        image: redis
    """));

var services = (YamlMapping)((YamlMapping)stream[0].Contents!)["services"]!;

var images = new List<string>();
foreach (var (name, service) in services)
{
    var image = ((YamlMapping)service!)["image"] as YamlValue;
    images.Add($"{((YamlValue)name).Value}={image?.Value}");
}

Assert.Equal(["web=nginx", "cache=redis"], images);

var web = (YamlMapping)services["web"]!;
Assert.True(web.TryGetValue("ports", out var ports));
Assert.Equal(YamlStyle.Flow, ((YamlSequence)ports).Style);
Assert.Equal(["80", "443"], ((YamlSequence)ports).Select(port => ((YamlValue)port).Value));
```
<!-- endref -->

A `string` key finds the first scalar key whose current text is this one, even when the text of the key was changed. The keys are nodes, compared by reference: a mapping can have two keys with the same text, such as `a` and `!!str a`, and a [YamlNode](cref:Meziantou.Framework.Yaml.Nodes.YamlNode) key finds each of them. [Keys](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping.Keys) and [Values](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping.Values) are read-only views of the mapping: they show its changes, and their enumerators throw when the mapping changes.

A [YamlValue](cref:Meziantou.Framework.Yaml.Nodes.YamlValue) holds the text of the scalar: `80` is the string `"80"`. To get a typed value, convert the node with [`ToObject<T>`](#convert-between-nodes-and-objects). [YamlMapping](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping) and [YamlSequence](cref:Meziantou.Framework.Yaml.Nodes.YamlSequence) have a `Style`, [Block](cref:Meziantou.Framework.Yaml.YamlStyle.Block) or [Flow](cref:Meziantou.Framework.Yaml.YamlStyle.Flow), and [YamlValue](cref:Meziantou.Framework.Yaml.Nodes.YamlValue) has a `Style` among the scalar styles (plain, quoted, literal, folded).

## Change a document and write it

The collections are mutable: set, add, insert and remove entries, then write the stream with [WriteTo](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.WriteTo):

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/YamlNodeTest.cs;region=YamlMapping_Edit;format=md-fenced-code-block;dedent=true -->
```csharp
var stream = YamlStream.Load(new StringReader("""
    name: api
    replicas: 2
    ports:
      - 80
    """));

var root = (YamlMapping)stream[0].Contents!;
root["replicas"] = new YamlValue(3);
((YamlSequence)root["ports"]!).Add(new YamlValue(443));
root.Remove("name");
root["image"] = new YamlValue("nginx");

using var writer = new StringWriter { NewLine = "\n" };
stream.WriteTo(writer);
Assert.Equal("""
    replicas: 3
    ports:
      - 80
      - 443
    image: nginx

    """, writer.ToString());
```
<!-- endref -->

- `new YamlValue(value)` accepts a string, a number, a boolean, an enum or any other value, and writes it with the invariant culture. The dates and times are written in the round-trip format, like the serializer writes them.
- [YamlMapping](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping) is also a list: [Insert](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping.Insert) adds an entry at a given position.
- [WriteTo](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.WriteTo) writes a stream to a `TextWriter`, or to an [emitter](07-ParserAndEmitter.md), and a document and a node have the same methods. `ToString` returns their YAML without its final line break, unless the text ends with a "keep" block scalar (`|+` or `>+`) whose empty lines are part of the value. The emitter of the library writes the nodes directly, which is faster; another implementation of `IEmitter` receives their parsing events. Both write the same text.
- [YamlNode](cref:Meziantou.Framework.Yaml.Nodes.YamlNode) and [YamlContainer](cref:Meziantou.Framework.Yaml.Nodes.YamlContainer) cannot be derived from outside the library: a node is a mapping, a sequence or a value.
- [WriteTo](cref:Meziantou.Framework.Yaml.Nodes.YamlNode.WriteTo) writes the nodes again, without the comments and the layout of the text. To keep them, see [Keep the formatting](#keep-the-formatting).
- A tag that is neither a local tag nor a URI, such as the `tag.com,2000:app/foo` of `%TAG !e! tag.com,2000:app/`, has no verbatim form: it is written with the handle of a `%TAG` directive. The directive of the document whose prefix starts the tag is written, even when `suppressDocumentTags` is `true`. Without one, such as for a node written alone, a new directive is written, with the handle `!t!`. A tag of one character, such as `a`, cannot be written: a directive needs a prefix and a suffix. Writing it throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException).
- [YamlSerializer.Serialize](cref:Meziantou.Framework.Yaml.YamlSerializer.Serialize) does not write `%TAG` directives. Serializing a node with a tag that needs one, alone or as a member of an object, throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException): write the node with [WriteTo](cref:Meziantou.Framework.Yaml.Nodes.YamlNode.WriteTo) or `ToString` instead.
- [DeepClone](cref:Meziantou.Framework.Yaml.Nodes.YamlNode.DeepClone) copies a node and all its children; a stream and a document have their own.

## Keep the formatting

A stream loaded from a text remembers it. [ToStringPreservingFormatting](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.ToStringPreservingFormatting) and [WritePreservingFormatting](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.WritePreservingFormatting) write that text with only the nodes that changed rewritten: the comments, the blank lines, the quotes and the indentation of the rest are copied as they were.

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/Nodes/YamlStreamPreservingFormattingTests.cs;region=YamlStream_PreservingFormatting;format=md-fenced-code-block;dedent=true -->
```csharp
var stream = YamlStream.Load(new StringReader("""
    # Deployment settings
    image: nginx:1.25   # pinned version
    replicas: 2
    env:
      LEVEL: info
    """));

var root = (YamlMapping)stream[0].Contents!;
root["image"] = new YamlValue("nginx:1.27");
((YamlMapping)root["env"]!).Add(new YamlValue("MODE"), new YamlValue("fast"));

// The comments and the formatting of the nodes that did not change are kept
Assert.Equal("""
    # Deployment settings
    image: nginx:1.27   # pinned version
    replicas: 2
    env:
      LEVEL: info
      MODE: fast
    """, stream.ToStringPreservingFormatting());
```
<!-- endref -->

- A changed scalar replaces the text of the scalar; the comment after it stays. When the new text ends with a block scalar, the comment moves to the first line of the new text, such as the `|` line, or to its own line after it.
- A block mapping or sequence that replaces the value of a sequence item is written after the `-`. When a tab separates the `-` from the value, the separation becomes a space: a tab cannot be a part of the indentation of a block collection.
- A block mapping or sequence that replaces the value of a mapping entry starts on the line after the key, two columns to the right of it. Its anchor and its tag stay on the line of the key when the replaced value was there.
- A collection whose last entry or item is removed is written as `{}` or `[]`: without any line, it would be read as a null.
- A key that needs several lines, such as a literal scalar, or that has more than 1,024 characters, is written as an explicit key (`? `).
- An entry added to a block mapping, or an item added to a block sequence, is written on new lines at the indentation of the others. At the end of the collection, it follows the comments that are more indented than the entries. A removed entry or item removes its lines. When the removed entries were between an explicit key (`?`) and an entry whose key is empty (a line that starts with `:`), a `?` line is added before that entry, so that its `:` is not read as the value indicator of the explicit key.
- The lines after a change that would become part of the block scalar before them, such as the ones after a removed item, are adjusted: the empty lines are removed and the comments are moved left, without the tabs that indent them. A block scalar that starts with a space or a line break is written in double quotes when it is written again by itself.
- A change the text cannot take in place, such as entries in a new order or a change in a flow collection, rewrites the smallest node that contains it, in the style of [WriteTo](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.WriteTo).
- A node written again uses the `%TAG` handles of its document. A new tag that needs a directive the document does not declare writes the stream again, with the directive.
- A change of the end marker or of the directives of a document writes the stream again, like [WriteTo](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.WriteTo).
- The model copies the node of an anchor for each of its aliases. When a copy or the anchored node changes, the alias is replaced by the content of the copy. So is an alias that would refer to another node: its anchored node is removed or moved after it, or another node with the same anchor is added between them.
- A stream that was not loaded from a text, or whose list of documents changed, is written like [WriteTo](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.WriteTo), without its comments and layout. So is a stream whose changes would rewrite ranges of the text that overlap, which the editor cannot apply one after the other.

The [syntax tree](06-SyntaxTree.md#edit-a-file-without-changing-its-layout) is the other way to edit a file without changing its layout: it gives the tokens and the trivia, and you replace text yourself.

## Create a document

Create the nodes, put the root in a [YamlStreamDocument](cref:Meziantou.Framework.Yaml.Nodes.YamlStreamDocument), and the document in a [YamlStream](cref:Meziantou.Framework.Yaml.Nodes.YamlStream):

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/YamlNodeTest.cs;region=YamlMapping_Create;format=md-fenced-code-block;dedent=true -->
```csharp
var ports = new YamlSequence { new YamlValue(80), new YamlValue(443) };
ports.Style = YamlStyle.Flow;

var root = new YamlMapping
{
    { new YamlValue("name"), new YamlValue("api") },
    { new YamlValue("ports"), ports },
    { new YamlValue("debug"), new YamlValue(false) },
};

var stream = new YamlStream { new YamlStreamDocument { Contents = root } };

using var writer = new StringWriter { NewLine = "\n" };
stream.WriteTo(writer);
Assert.Equal("""
    name: api
    ports: [80, 443]
    debug: false

    """, writer.ToString());
```
<!-- endref -->

The `Style` of a collection selects the block or the flow style (`[80, 443]`).

## Convert between nodes and objects

[YamlNode.FromObject](cref:Meziantou.Framework.Yaml.Nodes.YamlNode.FromObject) serializes an object to a node, and [ToObject\<T\>](cref:Meziantou.Framework.Yaml.Nodes.YamlNode.ToObject) deserializes a node, with the same rules and options as the [serializer](03-Serialization/01-Overview.md):

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerApiTests.cs;region=YamlNode_FromObject;format=md-fenced-code-block;dedent=true -->
```csharp
var product = new Product { Id = 1, DisplayName = "Sample product" };

var node = YamlNode.FromObject(product);
var back = node.ToObject<Product>();
Assert.Equal("Sample product", back!.DisplayName);
```
<!-- endref -->

A node can also be the type of a member of a serialized class: a [YamlMapping](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping) member keeps a part of the document as it is, while the rest is bound to typed members. [Extension data](03-Serialization/06-ReadingBehavior.md#extra-keys) uses this to keep the unknown keys.
