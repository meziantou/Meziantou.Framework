---
title: Reading untrusted YAML
description: Limit the depth, anchors, aliases and alias expansion of documents from untrusted sources, and never create types named by the input.
---

YAML from an untrusted source, such as an upload or a request body, can be built to use a lot of memory or time: deep nesting, or aliases that repeat large parts of the document, or simply many nodes. Configure the options to reject such documents:

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerApiTests.cs;region=YamlSerializerOptions_Hardening;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new YamlSerializerOptions
{
    MaxDepth = 32,
    MaxInputLength = 1_000_000,
    MaxNodeCount = 50_000,
    AllowAnchors = false,
    AllowAliases = false,
    UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow,
};

Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Product>("Id: &id 1", options));
Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Product>("Price: 10", options));
```
<!-- endref -->

| Option | Default | Effect |
| --- | --- | --- |
| [MaxDepth](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxDepth) | `64` | Limits the nesting of mappings and sequences, when reading and writing. `0` means the default. |
| [MaxInputLength](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxInputLength) | `0` (no limit) | Limits the length of the input, in UTF-8 bytes. A stream is not read past the limit, so its length does not have to be known. |
| [MaxNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxNodeCount) | `0` (no limit) | Limits the number of scalars, aliases, mappings and sequences of the input, the keys included. |
| [MaxTagLength](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxTagLength) | `1024` | Limits the length of a tag, in UTF-8 bytes, once its `%TAG` prefix is added, and of such a prefix. `0` means the default. |
| [AllowAnchors](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.AllowAnchors) | `true` | `false` rejects any document that declares an anchor. |
| [AllowAliases](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.AllowAliases) | `true` | `false` rejects any document that uses an alias, which prevents alias expansion attacks. |
| [MaxAliasExpansionNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxAliasExpansionNodeCount) | `100000` | Limits the number of nodes that aliases create in the [document object model](05-DocumentObjectModel.md). `0` means the default. |
| [DuplicateKeyHandling](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.DuplicateKeyHandling) | [Error](cref:Meziantou.Framework.Yaml.YamlDuplicateKeyHandling.Error) | Rejects mappings with duplicate keys. |
| [UnmappedMemberHandling](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.UnmappedMemberHandling) | [Skip](cref:Meziantou.Framework.Yaml.YamlUnmappedMemberHandling.Skip) | [Disallow](cref:Meziantou.Framework.Yaml.YamlUnmappedMemberHandling.Disallow) rejects keys that match no member. |
| [UnsafeAllowDeserializeFromTagTypeName](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.UnsafeAllowDeserializeFromTagTypeName) | `false` | Lets a YAML tag name a .NET type to create. |

A rejected document throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException): see [Handling errors](08-ErrorHandling.md).

## Size of the input

[MaxInputLength](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxInputLength) and [MaxNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxNodeCount) have no default limit, because the size of a valid document depends on the application. Set both when the YAML is untrusted: a node takes more memory than its text, so a short input such as `[a,a,a]` creates many objects.

The limits apply to every method that takes the options: [YamlSerializer](cref:Meziantou.Framework.Yaml.YamlSerializer), [YamlReader.Create](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.Create) and [YamlStream.Load](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.Load). They count all the documents of the input that are read. [Utf8YamlReaderOptions](cref:Meziantou.Framework.Yaml.Utf8YamlReaderOptions) has the same limits for the [UTF-8 reader](10-Utf8Reader.md) and the [read-only document](11-ReadOnlyDocument.md).

## Document object model

The document object model expands each alias into a copy of the node of its anchor. An anchor that contains aliases to another anchor, repeated a few times, makes the number of nodes grow exponentially while the text grows linearly. [MaxDepth](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxDepth) does not prevent this, because the tree grows in breadth. [MaxAliasExpansionNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxAliasExpansionNodeCount) limits it: it counts only the nodes created by aliases, so documents without aliases are never affected. The serializer applies the same limit to the nodes that a merge key copies from an alias (`<<: *defaults`).

[YamlStream.Load](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.Load) without options uses [YamlSerializerOptions.Default](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.Default). Pass your options when the YAML is untrusted:

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/YamlNodeTest.cs;region=YamlStream_LoadWithOptions;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new YamlSerializerOptions { MaxAliasExpansionNodeCount = 1_000 };

using var reader = new StringReader("""
    base: &base { name: default }
    copy: *base
    """);

var stream = YamlStream.Load(reader, options);
```
<!-- endref -->

## Never create types named by the input

[UnsafeAllowDeserializeFromTagTypeName](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.UnsafeAllowDeserializeFromTagTypeName) lets a tag of the document choose the .NET type that the serializer creates. With untrusted input, this lets the author of the document create types of your application that were never meant to be created from YAML. Keep it disabled, and use [polymorphism](03-Serialization/08-Polymorphism.md) with registered derived types instead: only the types you list can be created.
