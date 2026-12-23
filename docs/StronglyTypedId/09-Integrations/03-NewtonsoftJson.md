---
title: Newtonsoft.Json
description: Serialize IDs as their values with Newtonsoft.Json.
---

## Serialize an ID

When the project references Newtonsoft.Json, the generator adds a Newtonsoft.Json converter to each ID. It writes the value of the ID, like the [System.Text.Json converter](02-SystemTextJson.md):

<!-- ref:../../../tests/Meziantou.Framework.StronglyTypedId.GeneratorTests/StronglyTypedIdTests.cs;region=StronglyTypedId_JsonModel;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed record OrderLine(ProductId ProductId, ProjectId ProjectId, int Quantity);
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.StronglyTypedId.GeneratorTests/StronglyTypedIdTests.cs;region=StronglyTypedId_NewtonsoftJson;format=md-fenced-code-block;dedent=true -->
```csharp
var line = new OrderLine(ProductId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")), ProjectId.FromInt32(42), Quantity: 3);

var json = Newtonsoft.Json.JsonConvert.SerializeObject(line);
Assert.Equal("""{"ProductId":"0f8fad5b-d9cb-469f-a165-70867728950e","ProjectId":42,"Quantity":3}""", json);

var deserialized = Newtonsoft.Json.JsonConvert.DeserializeObject<OrderLine>(json);
Assert.Equal(line, deserialized);
```
<!-- endref -->

The converter is registered with `[Newtonsoft.Json.JsonConverter]` on the ID: there is nothing to add to the `JsonSerializerSettings`.

## Null values and the object form

- A `null` ID of a class type, and a `null` nullable struct (`ProjectId?`), are written and read as `null`. Reading `null` into a non-nullable struct ID throws a `JsonSerializationException`.
- An object that has a `Value` property is read as the ID, and its other properties are ignored. An object without a `Value` property gives an ID with the default value.
- `Int128` and `UInt128` are written as numbers with all their digits, and read from numbers or strings.
- The converters of the `JsonSerializerSettings` apply when an ID is read, such as `UnixDateTimeConverter` for a `DateTimeOffset` ID, but not when it is written.

## Settings that change the values

With its default settings, the reader of Newtonsoft.Json converts some values before it calls the converter of the ID, and the original text is lost. Set `DateParseHandling` to `DateParseHandling.None` when a `string` ID can look like a date:

<!-- ref:../../../tests/Meziantou.Framework.StronglyTypedId.GeneratorTests/StronglyTypedIdTests.cs;region=StronglyTypedId_NewtonsoftJsonStringSettings;format=md-fenced-code-block;dedent=true -->
```csharp
var json = "\"2024-01-02T03:04:05\"";

// By default, Newtonsoft.Json converts the strings that look like dates before the converter reads them
Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<Sku>(json));

var settings = new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None };
var sku = Newtonsoft.Json.JsonConvert.DeserializeObject<Sku>(json, settings);
Assert.Equal("2024-01-02T03:04:05", sku!.Value);
```
<!-- endref -->

| Underlying type | Value | With the default settings | Setting |
| --- | --- | --- | --- |
| `string` | A string that looks like a date | Throws a `JsonSerializationException` | `DateParseHandling.None` |
| `string` | A number with a decimal point or an exponent | Throws a `JsonSerializationException` | `FloatParseHandling.Decimal`, or write the value as a string |
| `decimal` | A number with more than 15 digits | The value is rounded | `FloatParseHandling.Decimal` |
| `DateTimeOffset` | A date with an offset | The offset is replaced by the local one (the instant is the same) | `DateParseHandling.None` or `DateParseHandling.DateTimeOffset` |
