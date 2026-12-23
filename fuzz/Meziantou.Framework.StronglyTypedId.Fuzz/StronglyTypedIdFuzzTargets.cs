using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.StronglyTypedId.FuzzIds;

namespace Meziantou.Framework.StronglyTypedId.Fuzz;

/// <summary>
/// The generated members of an ID of each underlying type. The parsing methods agree with each other, and the text of an ID
/// parses back to the same ID. The converters only throw the exception of their serializer, and round-trip the values they read.
/// In all the targets, the first byte selects the ID and the rest is the text to read.
/// </summary>
public static partial class StronglyTypedIdFuzzTargets
{
    private static readonly IdChecks[] Ids =
    [
        new SpanIdChecks<BooleanId>(),
        new SpanIdChecks<ByteId>(),
        new SpanIdChecks<SByteId>(),
        new SpanIdChecks<Int16Id>(),
        new SpanIdChecks<UInt16Id>(),
        new SpanIdChecks<Int32Id>(),
        new SpanIdChecks<UInt32Id>(),
        new SpanIdChecks<Int64Id>(),
        new SpanIdChecks<UInt64Id>(),
        new SpanIdChecks<Int128Id>(),
        new SpanIdChecks<UInt128Id>(),
        new SpanIdChecks<BigIntegerId>(),
        new SpanIdChecks<HalfId>(),
        new SpanIdChecks<SingleId>(),
        new SpanIdChecks<DoubleId>(),
        new SpanIdChecks<DecimalId>(),
        new SpanIdChecks<GuidId>(),
        new SpanIdChecks<DateTimeId>(),
        new SpanIdChecks<DateTimeOffsetId>(),
        new SpanIdChecks<StringId>(),
        new SpanIdChecks<ClassStringId>(),
        new IdChecks<BsonObjectId>(),
    ];

    private static readonly string[] Values =
    [
        "", " ", "0", "-0", "1", "-1", "42", "+42", " 42 ", "(42)", "1,234", "1.0", "1.5", "1.10", "1e3", "1E-3", "1e400", "1e100000000",
        "127", "128", "255", "256", "32767", "65535", "2147483647", "2147483648", "9223372036854775807", "18446744073709551615",
        "170141183460469231731687303715884105727", "340282366920938463463374607431768211455", "340282366920938463463374607431768211456",
        "79228162514264337593543950335", "12345678901234.5678", "1234567890123456789.12345678", "NaN", "Infinity", "-Infinity", "\u221E",
        "true", "false", "True", "null", "abc", "\u00E9\uD83D\uDE00",
        "0f8fad5b-d9cb-469f-a165-70867728950e", "0f8fad5bd9cb469fa16570867728950e", "{0f8fad5b-d9cb-469f-a165-70867728950e}", "507f1f77bcf86cd799439011",
        "2024-01-01", "2024-01-01T00:00:00", "2024-01-01T00:00:00Z", "2024-01-01T01:02:03+02:00", "2024-01-01T01:02:03.1234567Z",
        "0001-01-01T00:00:00Z", "9999-12-31T23:59:59.9999999Z", "01/02/2024",
    ];

    private static readonly string[] JsonTokens = ["{\"Value\":", "\"Value\"", "\"", "\\u0031", "\\\"", "{", "}", "[", "]", ":", ",", "/*", "*/", "//"];

    private static readonly string[] YamlTokens = ["'", "\"", "~", "!!str ", "!!int ", "!!float ", "&a ", "*a", "- ", ": ", "|\n ", ">\n ", "---\n", "...", "#", ".nan", ".inf", "0x1F", "0o17"];

    private static readonly string[] TomlTokens = ["value = ", "\"", "'", "\"\"\"", "'''", "0x1F", "0b1", "1_000", "nan", "inf", "[", "]", "{", "}", "#", "\n"];

    [FuzzTarget("strongly-typed-id-parse")]
    [FuzzSeedSource(nameof(GetParseSeeds))]
    [FuzzDictionary(nameof(Values))]
    internal static void Parse(byte id, string text) => GetId(id).Parse(text);

    [FuzzTarget("strongly-typed-id-system-text-json")]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(Values))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void SystemTextJson(byte id, string json) => GetId(id).SystemTextJson(json);

    [FuzzTarget("strongly-typed-id-newtonsoft-json")]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(Values))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void NewtonsoftJson(byte id, string json) => GetId(id).NewtonsoftJson(json);

    [FuzzTarget("strongly-typed-id-yaml")]
    [FuzzSeedSource(nameof(GetYamlSeeds))]
    [FuzzDictionary(nameof(Values))]
    [FuzzDictionary(nameof(YamlTokens))]
    internal static void Yaml(byte id, string yaml) => GetId(id).Yaml(yaml);

    [FuzzTarget("strongly-typed-id-toml")]
    [FuzzSeedSource(nameof(GetTomlSeeds))]
    [FuzzDictionary(nameof(Values))]
    [FuzzDictionary(nameof(TomlTokens))]
    internal static void Toml(byte id, string toml) => GetId(id).Toml(toml);

    private static IdChecks GetId(byte id) => Ids[id % Ids.Length];

    private static IEnumerable<(string Name, byte[] Data)> GetParseSeeds() => GetSeeds(value => [value]);

    private static IEnumerable<(string Name, byte[] Data)> GetJsonSeeds() => GetSeeds(value =>
    [
        value,
        "\"" + value + "\"",
        "{\"Value\":" + value + "}",
        "{\"a\":[{}],\"Value\":\"" + value + "\",\"b\":1}",
        "{\"" + value + "\":1}",
        "{\"Value\":" + value,
    ]);

    private static IEnumerable<(string Name, byte[] Data)> GetYamlSeeds() => GetSeeds(value => [value, "'" + value + "'"]);

    private static IEnumerable<(string Name, byte[] Data)> GetTomlSeeds() => GetSeeds(value => ["value = " + value, "value = \"" + value + "\""]);

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(Func<string, string[]> getTexts)
    {
        // Every value for every ID
        for (var id = 0; id < Ids.Length; id++)
        {
            var index = 0;
            foreach (var text in Values.SelectMany(getTexts).Distinct(StringComparer.Ordinal))
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{Ids[id].Name}-{index++:D4}"), [(byte)id], text);
            }
        }

        // The texts of the unit tests have no information about the ID they are for
        var testIndex = 0;
        foreach (var text in GetTestStrings())
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"test-{testIndex:D4}"), [(byte)(testIndex % Ids.Length)], text);
            testIndex++;
        }
    }

    private static IEnumerable<string> GetTestStrings()
    {
        var source = FuzzResources.ReadText(typeof(StronglyTypedIdFuzzTargets).Assembly, "StronglyTypedIdTests.cs");
        return StringLiteralRegex().Matches(source)
            .Select(match => match.Groups["raw"].Success ? match.Groups["raw"].Value : Regex.Unescape(match.Groups["value"].Value))
            .Distinct(StringComparer.Ordinal);
    }

    [GeneratedRegex(""""(?<![@$"])(?:"""(?<raw>.*?)"""|"(?<value>(?:[^"\\\r\n]|\\["\\nrtu])*)")(?!")"""", RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringLiteralRegex();
}
