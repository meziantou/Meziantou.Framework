---
title: Handling errors
description: Catch YAML errors, report the position of the problem, name the file in the messages, and read without exceptions.
---

## Catch YAML errors

Every error of the content, from invalid YAML to a value that does not match its type, throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException) or a
derived class. [Start](cref:Meziantou.Framework.Yaml.YamlException.Start) and [End](cref:Meziantou.Framework.Yaml.YamlException.End) give the position of the node at fault:

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerApiTests.cs;region=YamlException_Location;format=md-fenced-code-block;dedent=true -->
```csharp
static string? Validate(string yaml)
{
    try
    {
        YamlSerializer.Deserialize<Product>(yaml);
        return null;
    }
    catch (YamlException exception)
    {
        // Line and Column are zero-based
        return $"line {exception.Start.Line + 1}, column {exception.Start.Column + 1}";
    }
}

Assert.Null(Validate("Id: 1"));
Assert.Equal("line 2, column 7", Validate("Id: 1\nTags: 3"));
Assert.Equal("line 1, column 5", Validate("Id: [1"));
```
<!-- endref -->

- [Line](cref:Meziantou.Framework.Yaml.Mark.Line) and [Column](cref:Meziantou.Framework.Yaml.Mark.Column) start at `0`: add `1` to show them to a user. [Index](cref:Meziantou.Framework.Yaml.Mark.Index) is the position of the character in the
  text.
- [SyntaxErrorException](cref:Meziantou.Framework.Yaml.SyntaxErrorException) and [SemanticErrorException](cref:Meziantou.Framework.Yaml.SemanticErrorException) derive from [YamlException](cref:Meziantou.Framework.Yaml.YamlException) and report YAML that is not valid,
  such as an unclosed `[` or an unsupported `%YAML` version. Catch [YamlException](cref:Meziantou.Framework.Yaml.YamlException) to handle every error of the content.
- An exception thrown while a value is read, by the `Read` method of a [custom converter](03-Serialization/07-CustomConverters.md),
  a [callback](03-Serialization/06-ReadingBehavior.md#run-code-around-serialization) or a setter, is wrapped in a
  [YamlException](cref:Meziantou.Framework.Yaml.YamlException) at the position of the value, whether the value is a member, an element of a collection or the
  root value, with reflection and with the source generator alike. The original exception is the
  [InnerException](cref:System.Exception.InnerException), and [TryDeserialize](#read-without-exceptions) returns `false`. A converter can throw a
  [YamlException](cref:Meziantou.Framework.Yaml.YamlException) itself to choose the message and the position.

Other exceptions report a problem in your code rather than in the YAML, and are not meant to be caught: a
`NotSupportedException` for a type that cannot be serialized, an `InvalidOperationException` for an invalid
configuration of your types, such as two members with the same key. A `NotSupportedException` and an `IOException`,
a failure of the `TextReader` or `Stream` you read from, propagate unchanged even when a converter throws them. An
invalid configuration found while a value is read, such as a value type member without a setter marked to be
populated, is wrapped like the other exceptions thrown while reading: catch the
[YamlException](cref:Meziantou.Framework.Yaml.YamlException) and look at its [InnerException](cref:System.Exception.InnerException).

## Name the file in the messages

Set [SourceName](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.SourceName), typically to the path of the file, to start the messages with it:

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerApiTests.cs;region=YamlSerializerOptions_SourceName;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new YamlSerializerOptions { SourceName = "config.yaml" };

var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Product>("Id: [1, 2]", options));
Assert.Equal("config.yaml: (Lin: 0, Col: 4, Chr: 4) - (Lin: 0, Col: 5, Chr: 5): Expected a Scalar token but found 'StartSequence'.", exception.Message);
```
<!-- endref -->

The message gives the start and end positions as `(Lin, Col, Chr)`, from `0`. [YamlException.SourceName](cref:Meziantou.Framework.Yaml.YamlException.SourceName) returns the
name. The name changes nothing else: invalid YAML still throws a [SyntaxErrorException](cref:Meziantou.Framework.Yaml.SyntaxErrorException) or a
[SemanticErrorException](cref:Meziantou.Framework.Yaml.SemanticErrorException), at the same position. An input that cannot be decoded has no line and column:
its message is the name followed by the description of the error, which tells where the invalid data is. For a string or a
`TextReader` with an unpaired surrogate, it is the index of that character from the start of the text. For a UTF-16 or
UTF-32 stream, it is the offset of the first byte of the invalid sequence from the start of the stream, byte order mark
included.

## Read without exceptions

[TryDeserialize](cref:Meziantou.Framework.Yaml.YamlSerializer.TryDeserialize) returns `false` instead of throwing a [YamlException](cref:Meziantou.Framework.Yaml.YamlException):

<!-- ref:../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerApiTests.cs;region=YamlSerializer_TryDeserialize;format=md-fenced-code-block;dedent=true -->
```csharp
if (YamlSerializer.TryDeserialize<Product>("Id: 1", out var value))
{
    Assert.Equal(1, value!.Id);
}

Assert.False(YamlSerializer.TryDeserialize<Product>("Id: not a number", out _));
```
<!-- endref -->

It does not tell what is wrong: use it when invalid input is expected and its cause does not matter, and catch the
exception when you report the error.
