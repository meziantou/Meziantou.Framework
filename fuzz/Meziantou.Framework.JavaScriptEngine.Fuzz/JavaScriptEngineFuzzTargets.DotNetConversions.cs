using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The conversions between the .NET values and the JavaScript values: a JSON document gives the value of <c>JSON.parse</c>,
/// whether it is an element, a parsed node or a node created by .NET code, and the .NET value of this value (dictionaries
/// and lists) gives the same value again. A number keeps its value in the types that can represent it, and is rejected with
/// a RangeError or a TypeError by the other ones.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    [FuzzTarget("javascript-dotnet-json")]
    [FuzzSeedSource(nameof(GetDotNetJsonSeeds))]
    [FuzzDictionary(nameof(DotNetJsonTokens))]
    internal static void DotNetJson(ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(data);
        JsonElement element;
        JsonNode? node;
        JsonNode? createdNode;
        try
        {
            using var document = JsonDocument.Parse(text);
            element = document.RootElement.Clone();
            node = JsonNode.Parse(text);
            createdNode = CreateNode(element);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            // Invalid JSON, a property that appears twice (JsonNode rejects it) or a lone surrogate (JsonElement rejects it)
            return;
        }

        using var engine = CreateEngine(loader: null);
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("text", text);
            realm.GlobalObject.SetProperty("fromElement", realm.FromDotNet(element));
            realm.GlobalObject.SetProperty("fromNode", realm.FromDotNet(node));
            realm.GlobalObject.SetProperty("fromCreatedNode", realm.FromDotNet(createdNode));
        }

        var parsed = realm.Execute("const parsed = JSON.parse(text); parsed");
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("roundTrip", realm.FromDotNet(engine.ToDotNet(parsed)));
        }

        var expected = realm.Execute("JSON.stringify(parsed)").AsString();
        foreach (var name in new[] { "fromElement", "fromNode", "fromCreatedNode", "roundTrip" })
        {
            FuzzAssert.Equal(expected, realm.Execute($"JSON.stringify({name})").AsString(), $"{name} is not the value of JSON.parse for {FuzzAssert.Format(text)}");
        }

        CheckCollections(engine, parsed);
    }

    // The typed collections have the elements that the conversion of each element gives
    private static void CheckCollections(JsEngine engine, JsValue value)
    {
        if (value.Kind is not JsValueKind.Object)
            return;

        List<double>? list;
        double[]? array;
        try
        {
            list = engine.ToDotNet<List<double>>(value);
            array = engine.ToDotNet<double[]>(value);
        }
        catch (JsException)
        {
            return;
        }

        using var scope = engine.Enter();
        FuzzAssert.True(list.SequenceEqual(array), "The list and the array have different elements");
        FuzzAssert.Equal((double)list.Count, engine.ToDotNet<JsObject>(value).GetProperty("length").AsNumber(), "The list does not have the length of the array");
    }

    // The nodes contain .NET values, not the elements of a document
    private static JsonNode? CreateNode(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new JsonObject();
                foreach (var property in element.EnumerateObject())
                {
                    obj.Add(property.Name, CreateNode(property.Value));
                }

                return obj;
            case JsonValueKind.Array:
                var array = new JsonArray();
                foreach (var item in element.EnumerateArray())
                {
                    array.Add(CreateNode(item));
                }

                return array;
            case JsonValueKind.String:
                return JsonValue.Create(element.GetString());
            case JsonValueKind.Number:
                if (element.TryGetInt32(out var int32))
                    return JsonValue.Create(int32);
                if (element.TryGetInt64(out var int64))
                    return JsonValue.Create(int64);

                // JSON has no text for the infinities, which JSON.parse gives for the numbers out of range
                var number = double.Parse(element.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);
                return double.IsFinite(number) && !double.IsNegative(number) ? JsonValue.Create(number) : JsonValue.Create(element);
            case JsonValueKind.True:
                return JsonValue.Create(true);
            case JsonValueKind.False:
                return JsonValue.Create(false);
            default:
                return null;
        }
    }

    private static readonly string[] DotNetJsonTokens = ["{", "}", "[", "]", ":", ",", "null", "true", "false", "\"a\"", "\"__proto__\"", "\"0\"", "\"length\"", "-0", "1e400", "1e-400", "9007199254740993", "0.1", "\\u00e9", "\\ud83d\\ude00", "\\n"];

    private static IEnumerable<(string Name, byte[] Data)> GetDotNetJsonSeeds()
    {
        foreach (var seed in GetJsonSeeds())
        {
            yield return seed;
        }

        yield return ("nested", FuzzText.Encode("""{ "a": [1, "two", true, null, { "b": 2.5 }], "c": 9007199254740992, "d": 19.99 }"""));
        yield return ("numbers", FuzzText.Encode("[1, 2.5, -0, 1e400, 1e-7]"));
        yield return ("proto", FuzzText.Encode("""{ "__proto__": { "a": 1 }, "1": "b", "0": "a" }"""));
    }

    [FuzzTarget("javascript-dotnet-numbers")]
    [FuzzSeedSource(nameof(GetDotNetNumberSeeds))]
    internal static void DotNetNumbers(double number, long integer)
    {
        using var engine = CreateEngine(loader: null);
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();

        // A decimal has 28 digits after the decimal point: the numbers above 1e-10 keep their 17 digits
        if (TryConvert<decimal>(number, out var decimalNumber))
        {
            if (number == 0 || Math.Abs(number) > 1e-10)
                FuzzAssert.Equal(number, realm.FromDotNet(decimalNumber).AsNumber(), "The decimal of the number is another number");
        }
        else
        {
            FuzzAssert.True(!(Math.Abs(number) < 7.9e28), $"The number {number.ToString("R", CultureInfo.InvariantCulture)} is not converted to a decimal");
        }

        CheckInteger<int>(int.MinValue, int.MaxValue);
        CheckInteger<uint>(uint.MinValue, uint.MaxValue);
        CheckInteger<short>(short.MinValue, short.MaxValue);
        CheckInteger<byte>(byte.MinValue, byte.MaxValue);
        CheckInteger<long>(-9007199254740991, 9007199254740991);
        CheckInteger<ulong>(0, 9007199254740991);

        // The 64-bit integers round-trip as BigInts
        var bigInt = realm.FromDotNet(new BigInteger(integer));
        FuzzAssert.Equal(integer, engine.ToDotNet<long>(bigInt), "The BigInt of a long is another long");
        FuzzAssert.Equal(integer >= 0, TryConvert<ulong>(bigInt, out var unsigned), "A ulong takes the BigInts that are not negative");
        FuzzAssert.True(integer < 0 || (ulong)integer == unsigned, "The BigInt of a long is another ulong");

        void CheckInteger<T>(double min, double max)
            where T : struct, INumber<T>
        {
            var isInteger = Math.Truncate(number) == number && number >= min && number <= max;
            FuzzAssert.Equal(isInteger, TryConvert<T>(number, out var result), $"{typeof(T)} takes the integers in its range");
            if (isInteger)
                FuzzAssert.Equal(number, realm.FromDotNet(result).AsNumber(), $"The {typeof(T)} of the number is another number");
        }

        bool TryConvert<T>(JsValue value, out T result)
            where T : struct
        {
            try
            {
                result = engine.ToDotNet<T>(value);
                return true;
            }
            catch (JsException)
            {
                result = default;
                return false;
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDotNetNumberSeeds()
    {
        foreach (var number in new[] { 0.1, 19.99, 0.1 + 0.2, 1.0 / 3, -0.0, 1e-7, 1e-28, 1e-30, 1e21, 9007199254740991, 9007199254740992, 79228162514264337593543950336.0, 7.9e28, double.NaN, double.PositiveInfinity, double.Epsilon, 255, 256, int.MaxValue, uint.MaxValue })
        {
            foreach (var integer in new[] { 0, long.MinValue, long.MaxValue, 1234567890123456789 })
            {
                yield return ($"{number.ToString("R", CultureInfo.InvariantCulture)} {integer.ToString(CultureInfo.InvariantCulture)}", [.. BitConverter.GetBytes(number), .. BitConverter.GetBytes(integer)]);
            }
        }
    }
}
