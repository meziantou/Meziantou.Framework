---
title: Configuration
description: Bind secrets from the configuration to SensitiveData properties, and convert strings with the type converter.
---

[SensitiveData\<char\>](cref:Meziantou.Framework.SensitiveData{T}) has a type converter that creates it from a string. The configuration binder of `Microsoft.Extensions.Configuration` uses it, so a secret read from `appsettings.json`, an environment variable or a vault binds directly to a [SensitiveData\<char\>](cref:Meziantou.Framework.SensitiveData{T}) property. The [source generator of the binder](#use-the-binding-source-generator) does not use the converter and needs a few more lines.

## Bind an options class

Declare the secret as a [SensitiveData\<char\>](cref:Meziantou.Framework.SensitiveData{T}) property:

<!-- ref:../../tests/Meziantou.Framework.SensitiveData.Tests/SensitiveDataTests.cs;region=SensitiveData_ConfigurationOptions;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class PaymentOptions
{
    public SensitiveData<char>? ApiKey { get; set; }
}
```
<!-- endref -->

Then bind the section as usual. This example uses an in-memory configuration; `Bind`, `Get<T>` and the options pattern (`services.Configure<PaymentOptions>(section)`) work the same with any configuration source:

<!-- ref:../../tests/Meziantou.Framework.SensitiveData.Tests/SensitiveDataTests.cs;region=SensitiveData_Configuration;format=md-fenced-code-block;dedent=true -->
```csharp
var configuration = new ConfigurationBuilder()
    .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Payment:ApiKey"] = "my-api-key",
    })
    .Build();

var options = configuration.GetSection("Payment").Get<PaymentOptions>();
Assert.NotNull(options);
Assert.NotNull(options.ApiKey);
Assert.Equal("my-api-key", options.ApiKey.RevealToString());
```
<!-- endref -->

Logging or serializing the options object no longer shows the key. The configuration providers still hold the original string: [SensitiveData\<char\>](cref:Meziantou.Framework.SensitiveData{T}) protects the copy your application passes around, not the configuration source.

The options object owns the [SensitiveData\<char\>](cref:Meziantou.Framework.SensitiveData{T}) instances it holds. With the options pattern, the options usually live as long as the application, and so do the secrets they hold.

## Use the binding source generator

The source generator of the configuration binder does not use type converters, so it does not support [SensitiveData\<char\>](cref:Meziantou.Framework.SensitiveData{T}). A project uses this generator when it sets `EnableConfigurationBindingGenerator`, which is the default when it sets `PublishTrimmed` or `PublishAot`. The generator skips the property: the build reports the warnings `SYSLIB1100` and `SYSLIB1101`, and at run time the property is `null`, without an exception. The generator has no extension point to support other types: [dotnet/runtime#83599](https://github.com/dotnet/runtime/issues/83599) tracks this feature.

Exclude the property from the binding with `[ConfigurationIgnore]`, and let the binder set a `string` property that creates the secret:

<!-- ref:../../samples/Meziantou.Framework.SensitiveData.Samples/ApiOptions.cs;region=SensitiveData_ConfigurationSourceGeneratorStringProperty;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class ApiOptions
{
    [ConfigurationIgnore]
    public SensitiveData<char>? ApiKey { get; set; }

    // The binder sets this property. It never returns the secret.
    [ConfigurationKeyName("ApiKey")]
    public string? ApiKeyValue
    {
        get => null;
        set => ApiKey = value is null ? null : SensitiveData.Create(value);
    }
}
```
<!-- endref -->

The options class then binds as usual, with `Get<T>`, `Bind` or the options pattern:

<!-- ref:../../samples/Meziantou.Framework.SensitiveData.Samples/ConfigurationExamples.cs;region=SensitiveData_ConfigurationSourceGeneratorGet;format=md-fenced-code-block;dedent=true -->
```csharp
var options = configuration.GetSection("Api").Get<ApiOptions>();
```
<!-- endref -->

The getter of the `string` property always returns `null`, so logging or serializing the options object still does not show the key.

If you do not want an additional property and use the options pattern, only exclude the secret:

<!-- ref:../../samples/Meziantou.Framework.SensitiveData.Samples/PaymentOptions.cs;region=SensitiveData_ConfigurationSourceGeneratorOptions;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class PaymentOptions
{
    public string? MerchantId { get; set; }

    [ConfigurationIgnore]
    public SensitiveData<char>? ApiKey { get; set; }
}
```
<!-- endref -->

Then set it by hand:

<!-- ref:../../samples/Meziantou.Framework.SensitiveData.Samples/ConfigurationExamples.cs;region=SensitiveData_ConfigurationSourceGenerator;format=md-fenced-code-block;dedent=true -->
```csharp
var section = configuration.GetSection("Payment");

// Bind the other properties
services.Configure<PaymentOptions>(section);

// Set the secret by hand
services.Configure<PaymentOptions>(options =>
{
    if (section["ApiKey"] is { } apiKey)
    {
        options.ApiKey = SensitiveData.Create(apiKey);
    }
});
```
<!-- endref -->

The attribute removes the warnings for this property, so you can report them as errors to find the properties that you forget:

```xml
<PropertyGroup>
  <WarningsAsErrors>$(WarningsAsErrors);SYSLIB1100;SYSLIB1101</WarningsAsErrors>
</PropertyGroup>
```

`[ConfigurationIgnore]` requires version 11 of `Microsoft.Extensions.Configuration.Binder`: an earlier version of the binder ignores the attribute. With such a version, both solutions also work, but the warnings remain, so do not report them as errors.

## Use the type converter

The converter only converts in one direction:

<!-- ref:../../tests/Meziantou.Framework.SensitiveData.Tests/SensitiveDataTests.cs;region=SensitiveData_TypeConverter;format=md-fenced-code-block;dedent=true -->
```csharp
var converter = TypeDescriptor.GetConverter(typeof(SensitiveData<char>));

// A string converts to SensitiveData<char>...
using var secret = (SensitiveData<char>)converter.ConvertFromInvariantString("my-password")!;
Assert.Equal("my-password", secret.RevealToString());

// ...but SensitiveData<char> never converts back to a string
Assert.Throws<NotSupportedException>(() => converter.ConvertToInvariantString(secret));
```
<!-- endref -->

- A string converts to a [SensitiveData\<char\>](cref:Meziantou.Framework.SensitiveData{T}).
- Converting a [SensitiveData\<T\>](cref:Meziantou.Framework.SensitiveData{T}) to a string throws a `NotSupportedException`, so a component that converts values to strings for display cannot reveal the contents by accident.
- Only [SensitiveData\<char\>](cref:Meziantou.Framework.SensitiveData{T}) converts from a string. The converter of another element type, such as [SensitiveData\<byte\>](cref:Meziantou.Framework.SensitiveData{T}), reports that it cannot convert from a string.
