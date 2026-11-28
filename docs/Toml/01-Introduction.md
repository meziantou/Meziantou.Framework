---
title: Introduction
description: Read and write TOML 1.1 in .NET, as typed objects, with a mutable document model, or with a fast UTF-8 reader, read-only document and writer.
---

`Meziantou.Framework.Toml` reads and writes [TOML](https://toml.io) documents in .NET. Its design follows
`System.Text.Json`: a serializer that maps documents to your own classes and records, a UTF-8 reader and writer, a
read-only document, and a mutable document model. Every API reads and writes UTF-8 directly, and the reader and the
read-only document do not allocate per value.

## What you can do with it

- **Serialize and deserialize objects**: classes, records and structs, collections, dictionaries, dates and times,
  enums, with naming policies, attributes, custom converters and polymorphism. See
  [Serialization](04-Serialization/01-Overview.md).
- **Generate the serialization code at build time** with the source generator that ships in the package, for NativeAOT,
  trimmed applications and errors reported when you build. See [Source generation](05-SourceGeneration.md).
- **Read, build and edit documents without a model** with [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable),
  [TomlArray](cref:Meziantou.Framework.Toml.Nodes.TomlArray) and [TomlValue](cref:Meziantou.Framework.Toml.Nodes.TomlValue),
  and keep the comments of a file you edit. See [Document model](07-DocumentModel.md).
- **Read the tokens of a document** with [Utf8TomlReader](cref:Meziantou.Framework.Toml.Utf8TomlReader), without
  allocating. See [UTF-8 reader](08-Utf8Reader.md).
- **Read a document quickly** with [TomlDocument](cref:Meziantou.Framework.Toml.TomlDocument), which validates it and
  reads the values when you ask for them. See [Read-only document](09-ReadOnlyDocument.md).
- **Write a document** with [Utf8TomlWriter](cref:Meziantou.Framework.Toml.Utf8TomlWriter). See
  [UTF-8 writer](10-Utf8Writer.md).

For a lossless syntax tree that keeps every character of a file, for formatters, linters and editors, use the
`Meziantou.Framework.Language.Toml` package. See [TOML syntax tree](../Language/07-Toml.md).

## TOML versions

The library reads TOML 1.1, which accepts every TOML 1.0 document, and writes documents that TOML 1.0 readers can read
too. See [TOML 1.0 and 1.1](03-TomlVersions.md).

## Choose an API

| You want to | Use |
| --- | --- |
| Load a configuration file into your own types, or save them | [TomlSerializer](cref:Meziantou.Framework.Toml.TomlSerializer) with your types. See [Getting started](02-GettingStarted.md). |
| Do the same in a NativeAOT or trimmed application | [TomlSerializer](cref:Meziantou.Framework.Toml.TomlSerializer) with a [TomlSerializerContext](cref:Meziantou.Framework.Toml.Serialization.TomlSerializerContext). See [Source generation](05-SourceGeneration.md). |
| Read a few values of a document whose shape you don't know | [TomlDocument](cref:Meziantou.Framework.Toml.TomlDocument). See [Read-only document](09-ReadOnlyDocument.md). |
| Build a document by code, or change it | [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable). See [Document model](07-DocumentModel.md). |
| Change a few values of a file and keep its comments | [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable) with a [TomlMetadataStore](cref:Meziantou.Framework.Toml.Serialization.TomlMetadataStore). See [Document model](07-DocumentModel.md#edit-a-file-and-keep-its-comments). |
| Process a document token by token, or validate it | [Utf8TomlReader](cref:Meziantou.Framework.Toml.Utf8TomlReader). See [UTF-8 reader](08-Utf8Reader.md). |
| Write a document token by token | [Utf8TomlWriter](cref:Meziantou.Framework.Toml.Utf8TomlWriter). See [UTF-8 writer](10-Utf8Writer.md). |

## Namespaces

| Namespace | Contains |
| --- | --- |
| [Meziantou.Framework.Toml](cref:Meziantou.Framework.Toml) | [TomlSerializer](cref:Meziantou.Framework.Toml.TomlSerializer), [TomlSerializerOptions](cref:Meziantou.Framework.Toml.TomlSerializerOptions), [TomlTypeInfo\<T\>](cref:Meziantou.Framework.Toml.TomlTypeInfo{T}), [Utf8TomlReader](cref:Meziantou.Framework.Toml.Utf8TomlReader), [Utf8TomlWriter](cref:Meziantou.Framework.Toml.Utf8TomlWriter), [TomlDocument](cref:Meziantou.Framework.Toml.TomlDocument), [TomlElement](cref:Meziantou.Framework.Toml.TomlElement), [TomlDateTime](cref:Meziantou.Framework.Toml.TomlDateTime), [TomlException](cref:Meziantou.Framework.Toml.TomlException), the naming policies |
| [Meziantou.Framework.Toml.Nodes](cref:Meziantou.Framework.Toml.Nodes) | The mutable document model: [TomlNode](cref:Meziantou.Framework.Toml.Nodes.TomlNode), [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable), [TomlArray](cref:Meziantou.Framework.Toml.Nodes.TomlArray), [TomlTableArray](cref:Meziantou.Framework.Toml.Nodes.TomlTableArray), [TomlValue](cref:Meziantou.Framework.Toml.Nodes.TomlValue) |
| [Meziantou.Framework.Toml.Serialization](cref:Meziantou.Framework.Toml.Serialization) | The attributes, [TomlSerializerContext](cref:Meziantou.Framework.Toml.Serialization.TomlSerializerContext), the converters, [TomlReader](cref:Meziantou.Framework.Toml.Serialization.TomlReader), [TomlWriter](cref:Meziantou.Framework.Toml.Serialization.TomlWriter), [TomlMetadataStore](cref:Meziantou.Framework.Toml.Serialization.TomlMetadataStore) |

The serializer has its own attributes: the `System.Text.Json.Serialization` attributes, such as `[JsonPropertyName]`,
are not recognized.

## Next steps

- [Getting started](02-GettingStarted.md): install the package and read your first file.
- [Serialization](04-Serialization/01-Overview.md): map your types, configure the output, handle errors.
- [Source generation](05-SourceGeneration.md): when and how to generate the serialization code.
