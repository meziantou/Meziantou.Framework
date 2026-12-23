#pragma warning disable RS0030 // Newtonsoft.Json is banned -- its converter is under test
using System.ComponentModel;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.StronglyTypedId.FuzzIds;
using Meziantou.Framework.Toml;
using Meziantou.Framework.Yaml;
using Newtonsoft.Json;
using JsonException = System.Text.Json.JsonException;
using JsonSerializer = System.Text.Json.JsonSerializer;
using JsonSerializerOptions = System.Text.Json.JsonSerializerOptions;

namespace Meziantou.Framework.StronglyTypedId.Fuzz;

internal class IdChecks<T> : IdChecks
    where T : notnull, IStronglyTypedId, IEquatable<T>, IParsable<T>, IUtf8SpanParsable<T>, ISpanFormattable, IUtf8SpanFormattable
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Buffers smaller than most values, so that the converter reads values that are split
    private static readonly JsonSerializerOptions SmallBufferOptions = new() { DefaultBufferSize = 1, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    private static readonly TomlSerializerOptions TomlOptions = new() { RootValueHandling = TomlRootValueHandling.WrapInRootKey };

    // TypeDescriptor finds the converter by the name of its type, which does not work in the fuzzer: it loads the instrumented assemblies in their own context
    private static readonly TypeConverter Converter = (TypeConverter)Activator.CreateInstance(typeof(T).GetNestedType(typeof(T).Name + "TypeConverter")!)!;

    private static readonly System.Text.Json.Serialization.JsonConverter<T> SystemTextJsonConverter = (System.Text.Json.Serialization.JsonConverter<T>)Activator.CreateInstance(typeof(T).GetNestedType(typeof(T).Name + "JsonConverter")!)!;

    // The settings that the documentation recommends, which keep the text of the values. A double out of the range of
    // decimal cannot be read with FloatParseHandling.Decimal.
    private static readonly JsonSerializerSettings LosslessNewtonsoftSettings = new()
    {
        DateParseHandling = DateParseHandling.None,
        FloatParseHandling = typeof(T) == typeof(DoubleId) || typeof(T) == typeof(SingleId) || typeof(T) == typeof(HalfId) ? FloatParseHandling.Double : FloatParseHandling.Decimal,
    };

    public override string Name => typeof(T).Name;

    public override void Parse(string text)
    {
        var succeeded = T.TryParse(text, provider: null, out var id);
        CheckParse(text, succeeded, id, () => T.Parse(text, provider: null), "Parse(string)");
        CheckParse(text, succeeded, id, () => (T)Converter.ConvertFrom(text)!, "TypeConverter");
        if (TryGetUtf8(text, out var utf8))
        {
            var utf8Succeeded = T.TryParse(utf8, provider: null, out var utf8Id);
            FuzzAssert.Equal(succeeded, utf8Succeeded, $"The UTF-8 TryParse of {Name} disagrees on {FuzzAssert.Format(text)}");
            FuzzAssert.Equal(id, utf8Id, $"The UTF-8 TryParse of {Name} returns another value for {FuzzAssert.Format(text)}");
            CheckParse(text, succeeded, id, () => T.Parse(utf8, provider: null), "The UTF-8 Parse");
        }

        CheckSpanParse(text, succeeded, id);
        if (!succeeded)
            return;

        FuzzAssert.True(id!.Equals(id), $"The {Name} of {FuzzAssert.Format(text)} is not equal to itself");
        FuzzAssert.True(T.TryParse(id.ValueAsString, provider: null, out var roundTripped), $"{FuzzAssert.Format(id.ValueAsString)}, the text of a {Name}, does not parse");
        FuzzAssert.Equal(id, roundTripped, $"{FuzzAssert.Format(id.ValueAsString)} does not parse back to the {Name} it was formatted from");
        FuzzAssert.Equal(id.GetHashCode(), roundTripped!.GetHashCode(), $"Two equal {Name} have different hash codes");
        CheckFormat(id);
    }

    /// <summary>Checks the overload that takes a span of characters, when the ID has one.</summary>
    protected virtual void CheckSpanParse(string text, bool expectedSucceeded, T? expected)
    {
    }

    protected void CheckParse(string text, bool expectedSucceeded, T? expected, Func<T> parse, string method)
    {
        T actual;
        try
        {
            actual = parse();
        }
        catch (FormatException)
        {
            FuzzAssert.False(expectedSucceeded, $"{method} of {Name} rejects {FuzzAssert.Format(text)}, which TryParse accepts");
            return;
        }

        FuzzAssert.True(expectedSucceeded, $"{method} of {Name} accepts {FuzzAssert.Format(text)}, which TryParse rejects");
        FuzzAssert.Equal(expected, actual, $"{method} of {Name} returns another value for {FuzzAssert.Format(text)}");
    }

    private void CheckFormat(T id)
    {
        var expected = id.ToString()!;
        FuzzAssert.Equal(expected, id.ToString(format: null, formatProvider: null), $"IFormattable.ToString of {Name} differs from ToString");

        var destination = new char[expected.Length];
        FuzzAssert.True(id.TryFormat(destination, out var charsWritten, format: default, provider: null), $"TryFormat of {Name} fails with a destination that has the length of {FuzzAssert.Format(expected)}");
        FuzzAssert.Equal(expected, new string(destination, 0, charsWritten), $"TryFormat of {Name} differs from ToString");

        var expectedUtf8 = Encoding.UTF8.GetBytes(expected);
        var utf8Destination = new byte[expectedUtf8.Length];
        FuzzAssert.True(id.TryFormat(utf8Destination, out var bytesWritten, format: default, provider: null), $"The UTF-8 TryFormat of {Name} fails with a destination that has the length of {FuzzAssert.Format(expected)}");
        FuzzAssert.True(expectedUtf8.AsSpan().SequenceEqual(utf8Destination.AsSpan(0, bytesWritten)), $"The UTF-8 TryFormat of {Name} differs from ToString for {FuzzAssert.Format(expected)}");
    }

    public override void SystemTextJson(string json)
    {
        // The serializer skips a byte order mark in a stream, but not in a buffer
        var utf8 = Encoding.UTF8.GetBytes(json.TrimStart('\uFEFF'));
        CheckDictionary(utf8);
        CheckIncompleteReader(utf8);

        var succeeded = TryDeserialize(() => JsonSerializer.Deserialize<T>(utf8), out var id);
        var streamSucceeded = TryDeserialize(() =>
        {
            using var stream = new MemoryStream(utf8);
            return JsonSerializer.Deserialize<T>(stream, SmallBufferOptions);
        }, out var streamId);
        FuzzAssert.Equal(succeeded, streamSucceeded, $"A {Name} is not read in the same way from a stream: {FuzzAssert.Format(json)}");
        FuzzAssert.Equal(id, streamId, $"A {Name} has another value when it is read from a stream: {FuzzAssert.Format(json)}");

        // An ID of a class type whose value is null is written as null, which is read as a null ID
        if (!succeeded || !IsFinite(id) || id?.ValueAsString is null)
            return;

        var serialized = JsonSerializer.Serialize(id);
        FuzzAssert.Equal(id, JsonSerializer.Deserialize<T>(serialized), $"A {Name} does not round-trip through {FuzzAssert.Format(serialized)}");

        static bool TryDeserialize(Func<T?> deserialize, out T? result)
        {
            try
            {
                result = deserialize();
                return true;
            }
            catch (JsonException)
            {
                result = default;
                return false;
            }
        }
    }

    private static void CheckDictionary(byte[] utf8)
    {
        try
        {
            _ = JsonSerializer.Deserialize<Dictionary<T, System.Text.Json.JsonElement>>(utf8);
        }
        catch (JsonException)
        {
        }
    }

    // The serializer gives a whole value to the converter, but another caller can give a reader that ends before the value
    private static void CheckIncompleteReader(byte[] utf8)
    {
        try
        {
            var reader = new System.Text.Json.Utf8JsonReader(utf8, isFinalBlock: false, state: default);
            if (reader.Read())
            {
                _ = SystemTextJsonConverter.Read(ref reader, typeof(T), JsonSerializerOptions.Default);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            // Utf8JsonReader throws the last two exceptions for a value of another type, and the serializer converts them to a JsonException
        }
    }

    public override void NewtonsoftJson(string json)
    {
        var succeeded = TryDeserialize(LosslessNewtonsoftSettings, out var id);
        var defaultSucceeded = TryDeserialize(settings: null, out var defaultId);

        // Without the settings, a string ID has the same text, or it is not read.
        // Some JSON is only read without the settings: NaN and 1e400 are not decimal values.
        if (id is StringId or ClassStringId && succeeded && defaultSucceeded)
        {
            FuzzAssert.Equal(id, defaultId, $"The default settings change the text of a {Name}: {FuzzAssert.Format(json)}");
        }

        // An ID of a class type whose value is null is written as null, which is read as a null ID
        if (!succeeded || id?.ValueAsString is null)
            return;

        var serialized = JsonConvert.SerializeObject(id);
        FuzzAssert.Equal(id, JsonConvert.DeserializeObject<T>(serialized, LosslessNewtonsoftSettings), $"A {Name} does not round-trip through {FuzzAssert.Format(serialized)}");

        bool TryDeserialize(JsonSerializerSettings? settings, out T? result)
        {
            try
            {
                result = JsonConvert.DeserializeObject<T>(json, settings);
                return true;
            }
            catch (Newtonsoft.Json.JsonException)
            {
                result = default;
                return false;
            }
            catch (Exception ex) when (settings is not null && ex is OverflowException or ArgumentOutOfRangeException && ex.StackTrace?.Contains("ConvertUtils.DecimalTryParse", StringComparison.Ordinal) is true)
            {
                // With FloatParseHandling.Decimal, the reader of Newtonsoft.Json does not handle some of the numbers that are out of the range
                // of a decimal, such as 1e2147483647400, and it reads the first token before it calls the converter
                result = default;
                return false;
            }
        }
    }

    public override void Yaml(string yaml)
    {
        T? id;
        try
        {
            id = YamlSerializer.Deserialize<T>(yaml);
        }
        catch (YamlException)
        {
            return;
        }

        var serialized = YamlSerializer.Serialize(id);
        FuzzAssert.Equal(id, YamlSerializer.Deserialize<T>(serialized), $"A {Name} does not round-trip through {FuzzAssert.Format(serialized)}");
    }

    public override void Toml(string toml)
    {
        T? id;
        try
        {
            id = TomlSerializer.Deserialize<T>(toml, TomlOptions);
        }
        catch (TomlException)
        {
            return;
        }

        // TOML has no null value
        if (id?.ValueAsString is null)
            return;

        var serialized = TomlSerializer.Serialize(id, TomlOptions);
        FuzzAssert.Equal(id, TomlSerializer.Deserialize<T>(serialized, TomlOptions), $"A {Name} does not round-trip through {FuzzAssert.Format(serialized)}");
    }

    // JSON has no NaN nor infinity
    private static bool IsFinite(T? id) => id switch
    {
        DoubleId value => double.IsFinite(value.Value),
        SingleId value => float.IsFinite(value.Value),
        HalfId value => Half.IsFinite(value.Value),
        _ => true,
    };

    private static bool TryGetUtf8(string text, out byte[] utf8)
    {
        try
        {
            utf8 = StrictUtf8.GetBytes(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            // An unpaired surrogate has no UTF-8 representation
            utf8 = [];
            return false;
        }
    }
}
