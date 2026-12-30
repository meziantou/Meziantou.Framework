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
| [MaxDepth](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxDepth) | `64` | Limits the nesting of mappings and sequences, when reading and writing. In the [document object model](05-DocumentObjectModel.md), the limit includes the copies that aliases create. `0` means the default. |
| [MaxInputLength](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxInputLength) | `0` (no limit) | Limits the length of the input, in UTF-8 bytes. A stream is not read past the limit, so its length does not have to be known. |
| [MaxNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxNodeCount) | `0` (no limit) | Limits the number of scalars, aliases, mappings and sequences of the input, the keys included. |
| [MaxTagLength](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxTagLength) | `1024` | Limits the length of a tag, in UTF-8 bytes, once its `%TAG` prefix is added and its URI escapes (`%21`) are decoded, and of such a prefix. `0` means the default. |
| [AllowAnchors](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.AllowAnchors) | `true` | `false` rejects any document that declares an anchor. |
| [AllowAliases](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.AllowAliases) | `true` | `false` rejects any document that uses an alias, which prevents alias expansion attacks. |
| [MaxAliasExpansionNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxAliasExpansionNodeCount) | `100000` | Limits the number of nodes that aliases create in the [document object model](05-DocumentObjectModel.md). A long text counts for several nodes. `0` means the default. |
| [DuplicateKeyHandling](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.DuplicateKeyHandling) | [Error](cref:Meziantou.Framework.Yaml.YamlDuplicateKeyHandling.Error) | Rejects mappings with duplicate keys. |
| [UnmappedMemberHandling](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.UnmappedMemberHandling) | [Skip](cref:Meziantou.Framework.Yaml.YamlUnmappedMemberHandling.Skip) | [Disallow](cref:Meziantou.Framework.Yaml.YamlUnmappedMemberHandling.Disallow) rejects keys that match no member. |
| [UnsafeAllowDeserializeFromTagTypeName](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.UnsafeAllowDeserializeFromTagTypeName) | `false` | Lets a YAML tag name a .NET type to create. |

A rejected document throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException): see [Handling errors](08-ErrorHandling.md).

## Size of the input

[MaxInputLength](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxInputLength) and [MaxNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxNodeCount) have no default limit, because the size of a valid document depends on the application. Set both when the YAML is untrusted: a node takes more memory than its text, so a short input such as `[a,a,a]` creates many objects.

The limits apply to every method that takes the options: [YamlSerializer](cref:Meziantou.Framework.Yaml.YamlSerializer), [YamlReader.Create](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.Create) and [YamlStream.Load](cref:Meziantou.Framework.Yaml.Nodes.YamlStream.Load). They count all the documents of the input that are read. [Utf8YamlReaderOptions](cref:Meziantou.Framework.Yaml.Utf8YamlReaderOptions) has the same limits for the [UTF-8 reader](10-Utf8Reader.md) and the [read-only document](11-ReadOnlyDocument.md).

## Dictionaries and sets of numbers

The dictionaries and the sets that the serializer creates use the default comparer of .NET. The hash code of a number is easy to compute, so a document can have many different keys with the same hash code: 40,000 keys of a `Dictionary<long, int>` then take seconds instead of milliseconds. `System.Text.Json` behaves the same way. The strings, and the mappings read as `object`, do not have this problem.

When the YAML is untrusted, limit the number of nodes with [MaxNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxNodeCount), or give the member a collection that has its own comparer and let the serializer [fill it](03-Serialization/06-ReadingBehavior.md#fill-existing-collections): a populated collection keeps its comparer.

## Document object model

The document object model expands each alias into a copy of the node of its anchor. An anchor that contains aliases to another anchor, repeated a few times, makes the number of nodes grow exponentially while the text grows linearly. [MaxAliasExpansionNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxAliasExpansionNodeCount) limits it: it counts only the nodes created by aliases, so documents without aliases are never affected. A node counts for one more node for each 256 characters of its text, so that many aliases to a long text do not create a very large document. The limit applies to the whole input: all the documents of a stream, or all the [YamlNode](cref:Meziantou.Framework.Yaml.Nodes.YamlNode) values that the serializer reads in an object or a collection.

A chain of anchors can also make the tree much deeper than the text, as each alias inserts a copy that can itself be nested. [MaxDepth](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxDepth) limits this depth: an alias is rejected when the depth of its position and the depth of the copied node exceed the limit together.

The serializer gives the same instance for each alias, but it reads the anchored node again for a merge key (`<<: *defaults`), for an alias to a value that was skipped, and for an alias that populates a read-only member. It applies [MaxAliasExpansionNodeCount](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxAliasExpansionNodeCount) to the nodes it reads again. It can keep the entries of a mapping that several merge keys use instead of reading them each time, but each merge key counts as if it read them. An alias to a scalar converts its text again, so it counts too, but only when the text has 256 characters or more: one node for each 256 characters. The serializer also applies [MaxDepth](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.MaxDepth) to their depth in the node that contains the alias, so a long chain of aliases is rejected.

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
