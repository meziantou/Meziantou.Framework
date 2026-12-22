---
title: Custom converters
description: Read and write a type your own way with a converter, register it, and create converters for families of types.
---

A converter reads and writes the YAML of one type. Write one when a type must have another representation than the mapping of its members, such as a value written as a single scalar, or when the serializer does not support the type.

## Write a converter

Derive from [YamlConverter\<T\>](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter{T}) and implement [Read](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter{T}.Read) and [Write](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter{T}.Write). This converter writes a temperature as `21.5C`:

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlConverterAttributeTests.cs;region=YamlConverter_Scalar;format=md-fenced-code-block;dedent=true -->
```csharp
[YamlConverter(typeof(TemperatureConverter))]
internal readonly record struct Temperature(double Celsius);

internal sealed class TemperatureConverter : YamlConverter<Temperature>
{
    public override Temperature Read(YamlReader reader)
    {
        var text = reader.GetScalarValue(); // Throws when the value is not a scalar
        if (!text.EndsWith('C', StringComparison.Ordinal) || !double.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var celsius))
            throw new YamlException(reader.SourceName, reader.Start, reader.End, $"'{text}' is not a temperature.");

        reader.Read(); // Move past the value
        return new Temperature(celsius);
    }

    public override void Write(YamlWriter writer, Temperature value)
    {
        writer.WriteString(value.Celsius.ToString(CultureInfo.InvariantCulture) + "C");
    }
}

internal sealed class Room
{
    public string? Name { get; set; }

    public Temperature Target { get; set; }
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlConverterAttributeTests.cs;region=YamlConverter_ScalarUsage;format=md-fenced-code-block;dedent=true -->
```csharp
var room = YamlSerializer.Deserialize<Room>("Name: Office\nTarget: 21.5C\n");
Assert.Equal(21.5, room!.Target.Celsius);

Assert.Equal("Name: Office\nTarget: 21.5C\n", YamlSerializer.Serialize(room));
Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Room>("Target: warm"));
```
<!-- endref -->

- [Read](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter{T}.Read) starts on the first token of the value and must move past the whole value: call `reader.Read()` after a scalar, or `reader.Skip()` to skip a value and its children. A converter that stays on its value breaks the reading of the next key.
- [GetScalarValue](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.GetScalarValue) returns the text of the current scalar and throws when the current token is not a scalar. `TokenType` tells which token the reader is on ([Scalar](cref:Meziantou.Framework.Yaml.Serialization.YamlTokenType.Scalar), [StartMapping](cref:Meziantou.Framework.Yaml.Serialization.YamlTokenType.StartMapping), [StartSequence](cref:Meziantou.Framework.Yaml.Serialization.YamlTokenType.StartSequence), …), and [Tag](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.Tag), [Anchor](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.Anchor) and [Alias](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.Alias) give its properties.
- Report invalid content with a [YamlException](cref:Meziantou.Framework.Yaml.YamlException), built with `reader.SourceName`, `reader.Start` and `reader.End`, so that the message gives the [position of the error](../08-ErrorHandling.md). Another exception thrown by `Read`, such as the `FormatException` of a parser, reaches the caller as a [YamlException](cref:Meziantou.Framework.Yaml.YamlException) at the position of the value, which wraps it, except a `NotSupportedException` or an `IOException`.
- [Write](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter{T}.Write) uses the [YamlWriter](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter): [WriteString](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteString), [WriteScalar](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteScalar) (with an overload for each built-in type), [WriteNullValue](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteNullValue), [WriteStartMapping](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteStartMapping), [WritePropertyName](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WritePropertyName), [WriteEndMapping](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteEndMapping), [WriteStartSequence](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteStartSequence), [WriteEndSequence](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteEndSequence), [WriteTag](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteTag), [WriteAnchor](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteAnchor) and [WriteAlias](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteAlias). The last three throw an [ArgumentException](cref:System.ArgumentException) when the name or the tag is not valid YAML, so a converter can pass a value it does not control. A tag is written as in the document, such as `!dog`, `!!str` or `!<tag:example.com,2000:dog>`, with its special characters escaped (`%20`).
- A converter of a dictionary writes its string keys with [WriteDictionaryPropertyName](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteDictionaryPropertyName), like the built-in converters: it applies [DictionaryKeyPolicy](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.DictionaryKeyPolicy) and writes the key as [WritePropertyName](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WritePropertyName) does, faster for keys that are other strings each time.
- A collection started where the writer expects a key, with [WriteStartMapping](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteStartMapping) or [WriteStartSequence](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteStartSequence), is that key: it is written as an explicit key (`? key`), and the node written after its end is its value.
- A converter of an array reads it with [CreateAnchoredArray](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.CreateAnchoredArray), called on the start of the sequence, and [CompleteArray](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.CompleteArray), called once the elements are read, so that the elements can refer to the array that contains them. A converter of another collection creates it and calls [RegisterAnchor](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.RegisterAnchor) before it reads the elements.
- A converter that writes the same keys again and again creates a [YamlEncodedName](cref:Meziantou.Framework.Yaml.Serialization.YamlEncodedName) for each of them once, like `JsonEncodedText` in System.Text.Json, and writes it with [WritePropertyName](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WritePropertyName), or with its value with [WriteString](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteString) or [WriteScalar](cref:Meziantou.Framework.Yaml.Serialization.YamlWriter.WriteScalar) (an `int`, a `long` or a `bool`): the writer does not analyze the key again, and writes a plain key and a plain value in one copy. The generated serializers write the names of the members this way.

The static class [YamlScalar](cref:Meziantou.Framework.Yaml.Serialization.YamlScalar) exposes the parsers of the built-in converters, such as [TryParseInt64](cref:Meziantou.Framework.Yaml.Serialization.YamlScalar.TryParseInt64), [TryParseDouble](cref:Meziantou.Framework.Yaml.Serialization.YamlScalar.TryParseDouble) and [IsNull](cref:Meziantou.Framework.Yaml.Serialization.YamlScalar.IsNull), to read scalars the same way.

A converter also receives the null scalars (`~`, `null`) of its type: when `null` is valid for the type, check [YamlScalar.IsNull](cref:Meziantou.Framework.Yaml.Serialization.YamlScalar.IsNull) in [Read](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter{T}.Read), as in the [generic example below](#generic-types). In the same way, a converter of a reference type receives the `null` values in [Write](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter{T}.Write).

## Read a mapping

A converter that reads a mapping goes through its keys until [EndMapping](cref:Meziantou.Framework.Yaml.Serialization.YamlTokenType.EndMapping). The reader has members that keep this loop from allocating, the same ones the built-in converters and the source generator use:

- [GetScalarValue](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.GetScalarValue) with `knownValues` returns the string of `knownValues` that is equal to the key, instead of a new string. A key that is not one of them is decoded as usual.
- [CurrentLocation](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.CurrentLocation) keeps the location of a key for an error reported later. Its line and column are computed only when [Start](cref:Meziantou.Framework.Yaml.Serialization.YamlLocation.Start) or [End](cref:Meziantou.Framework.Yaml.Serialization.YamlLocation.End) is read, while [YamlReader.Start](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.Start) computes them for every key.
- [RentKeySet](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.RentKeySet) gives a set to find the duplicate keys, and [ReturnKeySet](cref:Meziantou.Framework.Yaml.Serialization.YamlReader.ReturnKeySet) gives it back for the next mapping. The sets are reused when their comparer is the one of the property names: `StringComparer.Ordinal`, or `StringComparer.OrdinalIgnoreCase` with [PropertyNameCaseInsensitive](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.PropertyNameCaseInsensitive).
- [YamlScalar.TryParseDateTime](cref:Meziantou.Framework.Yaml.Serialization.YamlScalar.TryParseDateTime) and [TryParseDateTimeOffset](cref:Meziantou.Framework.Yaml.Serialization.YamlScalar.TryParseDateTimeOffset), like the number parsers, read the scalar without decoding it to a string.

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlConverterAttributeTests.cs;region=YamlConverter_Mapping;format=md-fenced-code-block;dedent=true -->
```csharp
[YamlConverter(typeof(DateRangeConverter))]
internal readonly record struct DateRange(DateTime Start, DateTime End);

internal sealed class DateRangeConverter : YamlConverter<DateRange>
{
    private static readonly string[] Keys = ["start", "end"];

    public override DateRange Read(YamlReader reader)
    {
        if (reader.TokenType is not YamlTokenType.StartMapping)
            throw new YamlException(reader.SourceName, reader.Start, reader.End, "Expected a mapping.");

        var seenKeys = reader.RentKeySet(StringComparer.Ordinal);
        DateTime start = default, end = default;
        reader.Read();
        while (reader.TokenType is not YamlTokenType.EndMapping)
        {
            var key = reader.GetScalarValue(Keys); // The string of Keys when the key is one of them
            var keyLocation = reader.CurrentLocation; // The line and column are only computed if they are used
            reader.Read();
            if (!seenKeys.Add(key))
                throw new YamlException(reader.SourceName, keyLocation.Start, keyLocation.End, $"Duplicate key '{key}'.");

            if (!YamlScalar.TryParseDateTime(reader, out var value))
                throw new YamlException(reader.SourceName, reader.Start, reader.End, "Expected a date.");

            reader.Read();
            if (ReferenceEquals(key, Keys[0]))
            {
                start = value;
            }
            else if (ReferenceEquals(key, Keys[1]))
            {
                end = value;
            }
        }

        reader.Read();
        reader.ReturnKeySet(seenKeys);
        return new DateRange(start, end);
    }

    public override void Write(YamlWriter writer, DateRange value)
    {
        writer.WriteStartMapping();
        writer.WritePropertyName("start");
        writer.WriteScalar(value.Start);
        writer.WritePropertyName("end");
        writer.WriteScalar(value.End);
        writer.WriteEndMapping();
    }
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlConverterAttributeTests.cs;region=YamlConverter_MappingUsage;format=md-fenced-code-block;dedent=true -->
```csharp
var range = YamlSerializer.Deserialize<DateRange>("start: 2024-01-01T00:00:00Z\nend: 2024-12-31T00:00:00Z\n");
Assert.Equal(2024, range.End.Year);

var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<DateRange>("start: 2024-01-01\nstart: 2024-02-01\n"));
Assert.Equal(1, exception.Start.Line);
```
<!-- endref -->

## Register a converter

A converter applies where it is registered:

- `[YamlConverter(typeof(TemperatureConverter))]` on the type, as above: everywhere the type is used.
- [\[YamlConverter\]](cref:Meziantou.Framework.Yaml.Serialization.YamlConverterAttribute) on a property or a field: that member only.
- [YamlSerializerOptions.Converters](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.Converters), for instance `Converters = [new TemperatureConverter()]`: every serialization that uses these options. The converters are tried in order, before the built-in ones, so they can also replace how a built-in type is written.
- [YamlSourceGenerationOptionsAttribute.Converters](cref:Meziantou.Framework.Yaml.Serialization.YamlSourceGenerationOptionsAttribute.Converters) for a [generated context](../04-SourceGeneration.md).

A converter registered for a type that is also used as a dictionary key converts the values of the dictionary, not its keys: keys of the [supported key types](03-SupportedTypes.md#collections-and-dictionaries) are always written as scalars. The keys of any other type are written and read by the converter of that type, which must write a scalar.

## Generic types

[\[YamlConverter\]](cref:Meziantou.Framework.Yaml.Serialization.YamlConverterAttribute) accepts an open generic converter on a generic type with the same number of type parameters. The converter is closed with the type arguments of each use:

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlConverterAttributeTests.cs;region=YamlConverterAttribute_OpenGeneric;format=md-fenced-code-block;dedent=true -->
```csharp
[YamlConverter(typeof(BoxConverter<>))]
private sealed class Box<T>
{
    public Box(T? value) => Value = value;

    public T? Value { get; }
}

private sealed class BoxConverter<T> : YamlConverter<Box<T>?> // used for Box<int>, Box<string>, ...
{
    public override Box<T>? Read(YamlReader reader)
    {
        if (reader.TokenType is YamlTokenType.Scalar && YamlScalar.IsNull(reader.ScalarValue.AsSpan()))
        {
            reader.Read();
            return null;
        }

        var scalar = reader.GetScalarValue();
        reader.Read();
        return new Box<T>((T)Convert.ChangeType(scalar, typeof(T), CultureInfo.InvariantCulture));
    }

    public override void Write(YamlWriter writer, Box<T>? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteScalar(Convert.ToString(value.Value, CultureInfo.InvariantCulture));
    }
}
```
<!-- endref -->

## Converter factories

To handle a family of types with a converter created for each type, derive from [YamlConverterFactory](cref:Meziantou.Framework.Yaml.Serialization.YamlConverterFactory): [CanConvert](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter.CanConvert) tells whether the factory handles a type, and [CreateConverter](cref:Meziantou.Framework.Yaml.Serialization.YamlConverterFactory.CreateConverter) returns the converter for it. Add the factory to [YamlSerializerOptions.Converters](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.Converters).

When several converters of the options handle a type, the first one of the list is used, factories included, with reflection and with source generation.

A source-generated context creates the converters of its factories when it is created, or when its metadata is first used. [CreateConverter](cref:Meziantou.Framework.Yaml.Serialization.YamlConverterFactory.CreateConverter) can still ask the [TypeInfoResolver](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.TypeInfoResolver) of the options it receives for the metadata of a type, including a type of that context.

## Populate existing values

Override [CanPopulate](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter.CanPopulate) and [Populate](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter.Populate) to support [`YamlObjectCreationHandling.Populate`](06-ReadingBehavior.md#fill-existing-collections): [Populate](cref:Meziantou.Framework.Yaml.Serialization.YamlConverter.Populate) receives the value that the member already holds and reads the YAML into it. Metadata written by hand, a class derived from [YamlTypeInfo\<T\>](cref:Meziantou.Framework.Yaml.YamlTypeInfo{T}), supports it the same way by overriding [CanPopulate](cref:Meziantou.Framework.Yaml.YamlTypeInfo.CanPopulate) and [Populate](cref:Meziantou.Framework.Yaml.YamlTypeInfo{T}.Populate).
