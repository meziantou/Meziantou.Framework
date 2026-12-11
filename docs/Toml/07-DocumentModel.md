---
title: Document model
description: Read a TOML document without declaring a type with the mutable TomlTable model, build one by code, and edit a file while keeping its comments.
---

The document model represents a TOML document with mutable tables, arrays and values, without a type of your own, like
`JsonNode` does for JSON. Use it to read a document whose shape you don't know, to build one by code, or to change a few
values of a file. Its types are in the [Meziantou.Framework.Toml.Nodes](cref:Meziantou.Framework.Toml.Nodes) namespace. To
only read a document, the [read-only document](09-ReadOnlyDocument.md) is faster and allocates less.

## Read a document

Deserialize to [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable), or call [TomlTable.Parse](cref:Meziantou.Framework.Toml.Nodes.TomlTable.Parse), then read the values by key:

<!-- ref:../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlTable_Read;format=md-fenced-code-block;dedent=true -->
```csharp
var table = TomlSerializer.Deserialize<TomlTable>("""
    title = "My App"

    [database]
    host = "localhost"
    ports = [8000, 8001]
    """)!;

var title = (string?)table["title"];
var database = (TomlTable)table["database"]!;
var firstPort = (long)((TomlArray)database["ports"]!)[0];

Assert.Equal("My App", title);
Assert.Equal(8000L, firstPort);
```
<!-- endref -->

| TOML | .NET |
| --- | --- |
| Table, inline table | [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable), which implements `IDictionary<string, TomlNode>` |
| Array | [TomlArray](cref:Meziantou.Framework.Toml.Nodes.TomlArray), which implements `IList<TomlNode>` |
| Array of tables | [TomlTableArray](cref:Meziantou.Framework.Toml.Nodes.TomlTableArray), a list of [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable) |
| String, integer, float, boolean, date, time | [TomlValue](cref:Meziantou.Framework.Toml.Nodes.TomlValue), which holds a `string`, a `long`, a `double`, a `bool` or a [TomlDateTime](cref:Meziantou.Framework.Toml.TomlDateTime) |

All of them derive from [TomlNode](cref:Meziantou.Framework.Toml.Nodes.TomlNode):

- The indexer of a table returns `null` for a missing key, so `table["a"]?["b"]` reads a nested value.
- [GetValue\<T\>](cref:Meziantou.Framework.Toml.Nodes.TomlNode.GetValue) converts a value, such as an integer to an `int`,
  and explicit conversions do the same: `(long)table["port"]!`.
- `string`, `long`, `int`, `double`, `bool`, [TomlDateTime](cref:Meziantou.Framework.Toml.TomlDateTime) and the .NET date
  types convert implicitly to a node, so `table["port"] = 443` sets a value.
- Two values are equal when they hold the same TOML value: `1` stored as an `int` equals `1` stored as a `long`.
  Floats are compared by the `double` their TOML text reads back to: `0.1` stored as a `float`, a `double` or a `decimal` are
  equal, and so are two `decimal` values that read back to the same `double`.
  [DeepEquals](cref:Meziantou.Framework.Toml.Nodes.TomlNode.DeepEquals) compares tables and arrays.
- A node has one [Parent](cref:Meziantou.Framework.Toml.Nodes.TomlNode.Parent): add a
  [DeepClone](cref:Meziantou.Framework.Toml.Nodes.TomlNode.DeepClone) of a node to put it in another place.
- [WriteTo](cref:Meziantou.Framework.Toml.Nodes.TomlNode.WriteTo) writes a node with a [Utf8TomlWriter](10-Utf8Writer.md),
  and [ToTomlString](cref:Meziantou.Framework.Toml.Nodes.TomlNode.ToTomlString) returns its text: a document for a
  table, even an inline one, and a value for the other nodes. They write the built-in scalar types, such as `Guid`, `TimeSpan`,
  `Half`, `Int128` and the enums (as integers), but do not use converters: call
  [TomlSerializer](cref:Meziantou.Framework.Toml.TomlSerializer) for a value that needs one, such as an enum with a
  `[TomlConverter]` attribute.
- [GetPath](cref:Meziantou.Framework.Toml.Nodes.TomlNode.GetPath) returns the path of a node from its root, such as
  `$.servers[0].name`. A key that is not a bare key is quoted and escaped like a TOML basic string: `$["a\\b"]`.

A member of your own types typed as [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable), [TomlNode](cref:Meziantou.Framework.Toml.Nodes.TomlNode)
or `object` receives this model (an `object` receives a `string`, a `long`, a `double`, a `bool` or a
[TomlDateTime](cref:Meziantou.Framework.Toml.TomlDateTime) for a scalar); see [Serializing objects](04-Serialization/02-SerializingObjects.md#dictionaries).

## Build a document

Create the tables and the arrays, then serialize the root table:

<!-- ref:../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlTable_Build;format=md-fenced-code-block;dedent=true -->
```csharp
var document = new TomlTable
{
    ["title"] = "My App",
    ["owner"] = new TomlTable(inline: true) { ["name"] = "Ada" },
    ["database"] = new TomlTable
    {
        ["ports"] = new TomlArray { 8000L, 8001L },
    },
    ["servers"] = new TomlTableArray
    {
        new TomlTable { ["name"] = "alpha" },
        new TomlTable { ["name"] = "beta" },
    },
};

var toml = TomlSerializer.Serialize(document);
Assert.Equal("""
    title = "My App"
    owner = {name = "Ada"}
    [database]
    ports = [8000, 8001]
    [[servers]]
    name = "alpha"

    [[servers]]
    name = "beta"

    """, toml);
```
<!-- endref -->

- `new TomlTable(inline: true)` is written as an inline table (`{name = "Ada"}`); other tables get a `[header]`.
- A table that has no key of its own, only other tables or arrays of tables, gets no header: theirs define it, so
  `[a.b]` is written instead of `[a]` followed by `[a.b]`. An empty table and each element of an array of tables keep
  their header, and so does a header with comments recorded by a metadata store. [ToTomlString](cref:Meziantou.Framework.Toml.Nodes.TomlNode.ToTomlString)
  and [WriteTo](cref:Meziantou.Framework.Toml.Nodes.TomlNode.WriteTo) write the same headers.
- The keys of a [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable) are written as they are: a key that contains a dot is quoted, never expanded into nested
  tables.

## Dates and times

[TomlDateTime](cref:Meziantou.Framework.Toml.TomlDateTime) keeps what the document says: the kind of value ([OffsetDateTimeByZ](cref:Meziantou.Framework.Toml.TomlDateTimeKind.OffsetDateTimeByZ), [OffsetDateTimeByNumber](cref:Meziantou.Framework.Toml.TomlDateTimeKind.OffsetDateTimeByNumber),
[LocalDateTime](cref:Meziantou.Framework.Toml.TomlDateTimeKind.LocalDateTime), [LocalDate](cref:Meziantou.Framework.Toml.TomlDateTimeKind.LocalDate) or [LocalTime](cref:Meziantou.Framework.Toml.TomlDateTimeKind.LocalTime)) and the number of digits of the fractional seconds:

<!-- ref:../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlDateTime_Kind;format=md-fenced-code-block;dedent=true -->
```csharp
var table = TomlSerializer.Deserialize<TomlTable>("""
    released = 1979-05-27
    updated = 1979-05-27T07:32:00.50-07:00
    """)!;

var released = (TomlDateTime)table["released"]!;
Assert.Equal(TomlDateTimeKind.LocalDate, released.Kind);
Assert.Equal("1979-05-27", released.ToString());

var updated = (TomlDateTime)table["updated"]!;
Assert.Equal(TomlDateTimeKind.OffsetDateTimeByNumber, updated.Kind);
Assert.Equal(TimeSpan.FromHours(-7), updated.DateTime.Offset);
Assert.Equal("1979-05-27T07:32:00.50-07:00", updated.ToString()); // The precision of the seconds is kept
```
<!-- endref -->

[DateTime](cref:Meziantou.Framework.Toml.TomlDateTime.DateTime) returns the value as a `DateTimeOffset`. A local value has no offset: two [TomlDateTime](cref:Meziantou.Framework.Toml.TomlDateTime) values are equal when
they have the same kind and the same date, time or instant, whatever their precision.

## Edit a file and keep its comments

Reading a document into the model drops its comments and its layout. To keep them, read and write with the same
[TomlMetadataStore](cref:Meziantou.Framework.Toml.Serialization.TomlMetadataStore): it records the comments, the blank lines and the style of each value, and the writer puts them back:

<!-- ref:../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlTable_EditAndKeepComments;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };
var document = TomlSerializer.Deserialize<TomlTable>("""
    # Server settings
    [server]
    host = "localhost" # the public name
    port = 8080
    """, options)!;

var server = (TomlTable)document["server"]!;
server["port"] = 443L;

var toml = TomlSerializer.Serialize(document, options);
Assert.Equal("""
    # Server settings
    [server]
    host = "localhost" # the public name
    port = 443

    """, toml);
```
<!-- endref -->

The blank lines before a key or a table header are kept, and every line ends with the line ending of
[NewLine](cref:Meziantou.Framework.Toml.TomlSerializerOptions.NewLine). The blank lines inside a multi-line array are not
kept, nor those before the header of a later element of an array of tables: the writer always separates the elements
with one blank line. The indentation of the keys and of the headers is kept too, except with
[WriteIndented](cref:Meziantou.Framework.Toml.TomlSerializerOptions.WriteIndented), which indents them itself.

The store also works with your own types. When the output must keep every character of the input, including spacing,
work on the lossless syntax tree of `Meziantou.Framework.Language.Toml` instead.

## Comments and source locations

The store keeps the comments, the source location and the way each value was written. Read them with
[TryGetProperties](cref:Meziantou.Framework.Toml.Serialization.TomlMetadataStore.TryGetProperties):

<!-- ref:../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlMetadataStore_Read;format=md-fenced-code-block;dedent=true -->
```csharp
var toml = """
    # The name of the application
    title = 'My App' # shown in the title bar
    """;

var store = new TomlMetadataStore();
var options = new TomlSerializerOptions { MetadataStore = store };
var model = TomlSerializer.Deserialize<TomlTable>(toml, options)!;

Assert.True(store.TryGetProperties(model, out var metadata));
Assert.True(metadata.TryGetProperty("title", out var property));
Assert.Equal("# The name of the application", property.LeadingTrivia![0].Text);
Assert.Equal("# shown in the title bar", property.TrailingTrivia![1].Text);
Assert.Equal(TomlPropertyDisplayKind.StringLiteral, property.DisplayKind);
```
<!-- endref -->

[LeadingTrivia](cref:Meziantou.Framework.Toml.Serialization.TomlPropertyMetadata.LeadingTrivia) holds the comments, the
spaces and the blank lines before the key, or before the header of a table: a blank line is a
[NewLine](cref:Meziantou.Framework.Toml.Serialization.TomlTriviaKind.NewLine) entry that does not end a comment.

[DisplayKind](cref:Meziantou.Framework.Toml.Serialization.TomlPropertyMetadata.DisplayKind) says how the value was written, for example a literal string or a hexadecimal integer: the writer uses it
to write the value the same way.
