---
title: UTF-8 reader
description: Read the tokens of a UTF-8 TOML document with Utf8TomlReader, without allocating, in one buffer or in several.
---

[Utf8TomlReader](cref:Meziantou.Framework.Toml.Utf8TomlReader) reads a TOML document encoded in UTF-8 one token at a time, like `Utf8JsonReader` does for JSON. It allocates nothing, decodes a value only when you ask for it, and is the parser that [TomlDocument](09-ReadOnlyDocument.md) and the [serializer](04-Serialization/01-Overview.md) use.

## Read the tokens of a document

Create the reader over the UTF-8 bytes and call [Read](cref:Meziantou.Framework.Toml.Utf8TomlReader.Read) until it returns `false`:

<!-- ref:../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=Utf8TomlReader_Read;format=md-fenced-code-block;dedent=true -->
```csharp
var reader = new Utf8TomlReader("""
    # config
    [server]
    host = "localhost"
    ports = [8080, 8081]
    """u8, new Utf8TomlReaderOptions { CommentHandling = TomlCommentHandling.Allow });

var tokens = new List<string>();
while (reader.Read())
{
    var text = reader.TokenType switch
    {
        Utf8TomlTokenType.PropertyName or Utf8TomlTokenType.String or Utf8TomlTokenType.Comment => reader.GetString(),
        Utf8TomlTokenType.Integer => reader.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => null,
    };

    tokens.Add(text is null ? reader.TokenType.ToString() : $"{reader.TokenType} {text}");
}

Assert.Equal(
[
    "Comment  config",
    "TableHeader",
    "PropertyName server",
    "PropertyName host",
    "String localhost",
    "PropertyName ports",
    "StartArray",
    "Integer 8080",
    "Integer 8081",
    "EndArray",
], tokens);
```
<!-- endref -->

- A key/value pair is the segments of its key, then the value. A dotted key (`a.b.c = 1`) is one [PropertyName](cref:Meziantou.Framework.Toml.Utf8TomlTokenType.PropertyName) token per segment, and the last one has [IsLastKeySegment](cref:Meziantou.Framework.Toml.Utf8TomlReader.IsLastKeySegment).
- A table header is a [TableHeader](cref:Meziantou.Framework.Toml.Utf8TomlTokenType.TableHeader) or an [ArrayOfTablesHeader](cref:Meziantou.Framework.Toml.Utf8TomlTokenType.ArrayOfTablesHeader) token, followed by the segments of its key.
- Arrays and inline tables are [StartArray](cref:Meziantou.Framework.Toml.Utf8TomlTokenType.StartArray) and [EndArray](cref:Meziantou.Framework.Toml.Utf8TomlTokenType.EndArray), or [StartInlineTable](cref:Meziantou.Framework.Toml.Utf8TomlTokenType.StartInlineTable) and [EndInlineTable](cref:Meziantou.Framework.Toml.Utf8TomlTokenType.EndInlineTable), with their content between them.
- The comments are skipped. Set [CommentHandling](cref:Meziantou.Framework.Toml.Utf8TomlReaderOptions.CommentHandling) to [Allow](cref:Meziantou.Framework.Toml.TomlCommentHandling.Allow) to read them as [Comment](cref:Meziantou.Framework.Toml.Utf8TomlTokenType.Comment) tokens.

## Read the values

[ValueSpan](cref:Meziantou.Framework.Toml.Utf8TomlReader.ValueSpan) returns the bytes of the current value as written: the content of a string without its quotes, or the text of a number or a date. The other members decode it:

| Token | Members |
| --- | --- |
| String, key segment, comment | [GetString](cref:Meziantou.Framework.Toml.Utf8TomlReader.GetString), [CopyString](cref:Meziantou.Framework.Toml.Utf8TomlReader.CopyString), [ValueTextEquals](cref:Meziantou.Framework.Toml.Utf8TomlReader.ValueTextEquals) |
| Integer | [GetInt64](cref:Meziantou.Framework.Toml.Utf8TomlReader.GetInt64), [TryGetInt64](cref:Meziantou.Framework.Toml.Utf8TomlReader.TryGetInt64) |
| Integer, float | [GetDouble](cref:Meziantou.Framework.Toml.Utf8TomlReader.GetDouble), [TryGetDecimal](cref:Meziantou.Framework.Toml.Utf8TomlReader.TryGetDecimal) |
| Boolean | [GetBoolean](cref:Meziantou.Framework.Toml.Utf8TomlReader.GetBoolean) |
| Date, time, date-time | [GetTomlDateTime](cref:Meziantou.Framework.Toml.Utf8TomlReader.GetTomlDateTime), [TryGetDateTimeOffset](cref:Meziantou.Framework.Toml.Utf8TomlReader.TryGetDateTimeOffset), [TryGetDateOnly](cref:Meziantou.Framework.Toml.Utf8TomlReader.TryGetDateOnly), [TryGetTimeOnly](cref:Meziantou.Framework.Toml.Utf8TomlReader.TryGetTimeOnly) |

[ValueTextEquals](cref:Meziantou.Framework.Toml.Utf8TomlReader.ValueTextEquals) compares a key or a string with a UTF-8 or UTF-16 text without allocating: use it to find the keys you are looking for. [TokenFlags](cref:Meziantou.Framework.Toml.Utf8TomlReader.TokenFlags) tells how the value is written, such as a literal string or a hexadecimal integer, and [ValueIsEscaped](cref:Meziantou.Framework.Toml.Utf8TomlReader.ValueIsEscaped) whether a string contains escape sequences.

[Skip](cref:Meziantou.Framework.Toml.Utf8TomlReader.Skip) skips the value of a key, or the content of an array or an inline table.

The reader is a `ref struct`: copy it to look ahead. Reading the copy does not change the original.

## What the reader checks

The reader checks the syntax of TOML 1.1: the keys, the strings and their escape sequences, the numbers, the dates, the structure of the arrays and inline tables, and that the strings and comments are valid UTF-8. It throws a [TomlException](cref:Meziantou.Framework.Toml.TomlException) with the line and the column of the error.

It does not check the rules that need the whole document, such as a key defined twice or a table defined by two headers: [TomlDocument](09-ReadOnlyDocument.md) and the serializer check them. A UTF-8 byte order mark at the start of the input is skipped.

[MaxDepth](cref:Meziantou.Framework.Toml.Utf8TomlReaderOptions.MaxDepth) limits the nesting of arrays and inline tables, 64 by default, the root table being one level.

## Read a document in several buffers

To read a document as it arrives, such as from a network stream, pass `isFinalBlock: false` and a state: the reader returns `false` when the buffer has no complete token left. Keep the bytes it did not consume, append the next ones, and continue with a new reader created from [CurrentState](cref:Meziantou.Framework.Toml.Utf8TomlReader.CurrentState):

- [BytesConsumed](cref:Meziantou.Framework.Toml.Utf8TomlReader.BytesConsumed) is the number of bytes of the buffer the reader is done with.
- [TokenStartIndex](cref:Meziantou.Framework.Toml.Utf8TomlReader.TokenStartIndex) is relative to the current buffer, and [BufferOffset](cref:Meziantou.Framework.Toml.Utf8TomlReader.BufferOffset) is the offset of that buffer in the document.
- Pass `isFinalBlock: true` with the last buffer, so the reader reads the last token and checks that the document is complete.

A TOML document can define a table in several places, so reading it into a model needs the whole document anyway: [TomlDocument](09-ReadOnlyDocument.md) and the serializer read the whole input first.
