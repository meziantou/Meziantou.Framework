---
title: Serialization
description: Read and write FullPath values in JSON with System.Text.Json, including with the source generator and NativeAOT, and bind them from a configuration.
---

## JSON

[FullPath](cref:Meziantou.Framework.FullPath) is serialized as a JSON string by [FullPathJsonConverter](cref:Meziantou.Framework.FullPathJsonConverter). The converter is declared on the type, so there is nothing to register:

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=FullPath_Json;format=md-fenced-code-block;dedent=true -->
```csharp
FullPath output = FullPath.GetTempPath() / "output";

// A FullPath is written as a JSON string
string json = JsonSerializer.Serialize(output);
Assert.Equal(JsonSerializer.Serialize(output.Value), json);
Assert.Equal(output, JsonSerializer.Deserialize<FullPath>(json));

// A relative path is resolved against the current directory, and an empty string gives the empty path
Assert.Equal(FullPath.CurrentDirectory() / "output", JsonSerializer.Deserialize<FullPath>("\"output\""));
Assert.True(JsonSerializer.Deserialize<FullPath>("\"\"").IsEmpty);
```
<!-- endref -->

- `null` and an empty string give the empty path, and the empty path is written as an empty string.
- A relative path is resolved against the current directory when the document is read. To resolve the paths of a configuration file against its own folder, read them as strings and combine them with the folder of the file.
- A string that is not a valid path throws a `JsonException`. The original exception is its `InnerException`; the message does not contain the path.

### Dictionary keys

A [FullPath](cref:Meziantou.Framework.FullPath) can also be the key of a dictionary:

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=FullPath_JsonDictionary;format=md-fenced-code-block;dedent=true -->
```csharp
FullPath output = FullPath.GetTempPath() / "output";
var sizes = new Dictionary<FullPath, int> { [output] = 42 };

string json = JsonSerializer.Serialize(sizes);
Dictionary<FullPath, int>? deserialized = JsonSerializer.Deserialize<Dictionary<FullPath, int>>(json);
Assert.Equal(42, deserialized![output]);
```
<!-- endref -->

The keys follow the same rules as the values. Two keys that give the same path, such as `a` and `a/../a`, are one entry of the dictionary: the last one wins.

## Source generator, trimming and NativeAOT

The converter works with the `System.Text.Json` source generator. Declare a [FullPath](cref:Meziantou.Framework.FullPath) property like any other:

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=FullPath_JsonSourceGenerator;format=md-fenced-code-block;dedent=true -->
```csharp
[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Configuration))]
internal sealed partial class AppJsonContext : JsonSerializerContext;

internal sealed record Configuration(FullPath OutputPath);
```
<!-- endref -->

The package is trimmable and compatible with NativeAOT: it does not use reflection, and its native interop is generated at compile time.

## Configuration and type converters

[FullPath](cref:Meziantou.Framework.FullPath) has a `TypeConverter`, [FullPathTypeConverter](cref:Meziantou.Framework.FullPathTypeConverter), which converts it from and to a string. `Microsoft.Extensions.Configuration` uses it to bind a value to a [FullPath](cref:Meziantou.Framework.FullPath) property:

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=FullPath_ConfigurationOptions;format=md-fenced-code-block;dedent=true -->
```csharp
internal sealed class ApplicationOptions
{
    public FullPath Output { get; set; }
}
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs;region=FullPath_Configuration;format=md-fenced-code-block;dedent=true -->
```csharp
FullPath output = FullPath.GetTempPath() / "output";
IConfiguration configuration = new ConfigurationBuilder()
    .AddInMemoryCollection(new Dictionary<string, string?> { ["Output"] = output })
    .Build();

ApplicationOptions? options = configuration.Get<ApplicationOptions>();
Assert.Equal(output, options!.Output);
Assert.Equal(output, configuration.GetValue<FullPath>("Output"));
```
<!-- endref -->

- A relative path is resolved against the current directory, not against the folder of the configuration file.
- A value that is not a valid path throws, and an empty value gives the empty path.

[FullPath](cref:Meziantou.Framework.FullPath) also implements `IParsable<FullPath>`, for the libraries that parse the values with this interface. `Parse` is [FullPath.FromPath](cref:Meziantou.Framework.FullPath.FromPath), and `TryParse` returns `false` for `null` and for an invalid path.
