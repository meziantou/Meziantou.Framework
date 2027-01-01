---
title: Read-only document
description: Parse a TOML document into a TomlDocument and read its tables, arrays and values without allocating per value.
---

[TomlDocument](cref:Meziantou.Framework.Toml.TomlDocument) is a read-only view of a TOML document, like `JsonDocument` for JSON. It validates the whole document, then reads the values from the UTF-8 text when you ask for them, so parsing allocates no object per value. Use it to read a document you don't map to your own types, or to check a document.

## Parse a document

[Parse](cref:Meziantou.Framework.Toml.TomlDocument.Parse) accepts a `string`, UTF-8 bytes or a `Stream`. [RootElement](cref:Meziantou.Framework.Toml.TomlDocument.RootElement) is the root table, a [TomlElement](cref:Meziantou.Framework.Toml.TomlElement):

<!-- ref:../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlDocument_Parse;format=md-fenced-code-block;dedent=true -->
```csharp
using var document = TomlDocument.Parse("""
    title = "My App"

    [server]
    host = "localhost"
    port = 8080

    [[products]]
    name = "Hammer"

    [[products]]
    name = "Nail"
    """);

var root = document.RootElement;
Assert.True(root.TryGetProperty("server", out var server));
Assert.Equal("localhost", server.GetProperty("host").GetString());
Assert.Equal(8080, server.GetProperty("port").GetInt64());
Assert.False(server.TryGetProperty("timeout", out _));

var keys = new List<string>();
foreach (var property in root.EnumerateTable())
{
    keys.Add($"{property.Name}: {property.Value.ValueKind}");
}

Assert.Equal(["title: String", "server: Table", "products: Array"], keys);

var products = root.GetProperty("products");
Assert.True(products.IsArrayOfTables);
var names = new List<string>();
foreach (var product in products.EnumerateArray())
{
    names.Add(product.GetProperty("name").GetString());
}

Assert.Equal(["Hammer", "Nail"], names);
```
<!-- endref -->

- A table defined in several places, such as `[a]`, then `[b]`, then `[a.c]`, is one table, and so is a table created by dotted keys.
- An array of tables (`[[fruit]]`) is an array whose elements are tables: [IsArrayOfTables](cref:Meziantou.Framework.Toml.TomlElement.IsArrayOfTables) tells it from a static array.
- [ValueKind](cref:Meziantou.Framework.Toml.TomlElement.ValueKind) is the kind of the element.
- [TryGetProperty](cref:Meziantou.Framework.Toml.TomlElement.TryGetProperty) finds a key with a hash table when the table has many keys, and compares the keys of a small table. It takes the key as a `string`, UTF-16 or UTF-8 text.
- [EnumerateTable](cref:Meziantou.Framework.Toml.TomlElement.EnumerateTable) and [EnumerateArray](cref:Meziantou.Framework.Toml.TomlElement.EnumerateArray) return struct enumerators, in the order of the document. The indexer of an array walks its elements, so prefer the enumerator to read all of them.
- [GetString](cref:Meziantou.Framework.Toml.TomlElement.GetString), [GetInt64](cref:Meziantou.Framework.Toml.TomlElement.GetInt64), [GetDouble](cref:Meziantou.Framework.Toml.TomlElement.GetDouble), [GetBoolean](cref:Meziantou.Framework.Toml.TomlElement.GetBoolean) and [GetTomlDateTime](cref:Meziantou.Framework.Toml.TomlElement.GetTomlDateTime) read the values, with `TryGet` variants that return `false` for another kind of value.

## Dispose the document

The document uses pooled memory: dispose it when you no longer read its elements. An element of a disposed document throws an `ObjectDisposedException`. [Clone](cref:Meziantou.Framework.Toml.TomlElement.Clone) returns an element that does not depend on the document, to keep it after that. The text of the document is cleared before its memory goes back to the pool, so a secret of a configuration file does not stay in it.

[Parse](cref:Meziantou.Framework.Toml.TomlDocument.Parse) with `ReadOnlyMemory<byte>` does not copy the bytes: they must not change while the document is used.

## Errors and options

An invalid document throws a [TomlException](cref:Meziantou.Framework.Toml.TomlException) with the line and the column of the first error. [TomlDocumentOptions](cref:Meziantou.Framework.Toml.TomlDocumentOptions) sets:

- [MaxDepth](cref:Meziantou.Framework.Toml.TomlDocumentOptions.MaxDepth): the maximum nesting of the tables and arrays, 64 by default. The root table is one level, and an array of tables and its elements are one level each.
- [DuplicateKeyHandling](cref:Meziantou.Framework.Toml.TomlDocumentOptions.DuplicateKeyHandling): `LastWins` keeps the last value of a key defined twice. A table defined twice is always an error.
- [SourceName](cref:Meziantou.Framework.Toml.TomlDocumentOptions.SourceName): the name shown in the errors, such as a file path.
- [MaxInputLength](cref:Meziantou.Framework.Toml.TomlDocumentOptions.MaxInputLength): the maximum length of the document, in characters for a `string` and in bytes for UTF-8 bytes or a `Stream`. A longer document throws a `TomlException` before it is parsed, and a `Stream` is not read further. There is no limit by default: set it when the document comes from a user. The document takes pooled memory for each key and value, in addition to its text: about 10 times the length of a usual document, but up to 100 times for an array of very short values, such as `[1,1,1]`, and 200 times for very short dotted keys, such as `a.a.a = 1`. Choose the limit accordingly.

[GetSourceSpan](cref:Meziantou.Framework.Toml.TomlElement.GetSourceSpan) returns where an element is in the document, and [GetRawText](cref:Meziantou.Framework.Toml.TomlElement.GetRawText) its text as written. The offsets and columns of the span count UTF-16 code units, and its end is the last code unit of the element: the low surrogate when the element ends with a character outside the BMP, such as an emoji in the comment of a table header. So the span covers the raw text.

## Text of an element

[ToString](cref:Meziantou.Framework.Toml.TomlElement.ToString) returns the text of an element, and [GetRawText](cref:Meziantou.Framework.Toml.TomlElement.GetRawText) its text as written in the document:

| Element | `ToString` | `GetRawText` |
| --- | --- | --- |
| String | The value of the string, without quotes | The string as written, with its quotes |
| Other value, array or inline table | The text as written | The text as written |
| Table | The keys of the table, then its sub-tables, without the header of the table | The line of the header. It is empty for the root table and for a table created by dotted keys. |
| Array of tables | An array of inline tables, such as `[{name = "Hammer"}, {name = "Nail"}]` | The line of the first header, such as `[[products]]` |

The text of a table or an array of tables is written as [WriteTo](#write-the-document) does, so it has no comments and only uses the TOML 1.0 syntax.

## Write the document

[WriteTo](cref:Meziantou.Framework.Toml.TomlDocument.WriteTo) writes the document with a [Utf8TomlWriter](10-Utf8Writer.md). The values are copied as written, and the syntax that TOML 1.1 added is written as TOML 1.0, so TOML 1.0 readers can read the output: the keys of a table defined by dotted keys get a header, and the strings with a `\e` or `\x` escape are encoded again. The comments are not written.

## Deserialize a document

[TomlSerializer.Deserialize](cref:Meziantou.Framework.Toml.TomlSerializer.Deserialize) accepts a [TomlDocument](cref:Meziantou.Framework.Toml.TomlDocument), to read it into your own types without parsing it again. To change the document, read it into the [mutable document model](07-DocumentModel.md) with [TomlNode.Create](cref:Meziantou.Framework.Toml.Nodes.TomlNode.Create).
