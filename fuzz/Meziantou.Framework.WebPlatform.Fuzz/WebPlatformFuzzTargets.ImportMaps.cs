using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The parser and the merge of the import maps (https://html.spec.whatwg.org/multipage/webappapis.html#import-maps)
public static partial class WebPlatformFuzzTargets
{
    private const int ImportMapsMaxLines = 32;

    /// <summary>The tokens of the import maps target: the JSON syntax, the keys, and specifiers that are prefixes of each other.</summary>
    private static string[] ImportMapsTokens =>
    [
        "{", "}", ":", ",", "\"", "\n", " ", "null", "\"imports\"", "\"scopes\"", "\"integrity\"", "\"a\"", "\"a/\"", "\"a/b\"", "\"a/b/\"", "\"a0\"", "\"/a/\"", "\"/a\"",
        "\"./\"", "\"../a\"", "\"https://example.com/\"", "\"https://example.com/a/\"", "\"https://example.com/a0\"", "\"data:a/\"", "\\uD800", "\\/",
        "https://example.com/a/page ", "https://example.com/a0 ", "data:a/b",
    ];

    /// <summary>
    /// Registers the lines of the input in the same global object: a line that starts with <c>{</c> is an import map, another line
    /// is a base URL and a specifier that a script resolved. An invalid import map is rejected with the documented exceptions, and
    /// the result of the merges is the one of a direct implementation of the specification, with the entries in the same order.
    /// </summary>
    [FuzzTarget("webplatform-import-maps")]
    [FuzzSeedSource(nameof(GetImportMapsSeeds))]
    [FuzzDictionary(nameof(ImportMapsTokens))]
    public static void ImportMaps(string input)
    {
        var baseUrl = UrlParser.Parse("https://example.com/a/page", baseUrl: null)!;
        var merged = new ImportMap();
        var expectedImports = new Dictionary<string, string?>(StringComparer.Ordinal);
        var expectedScopes = new Dictionary<string, Dictionary<string, string?>>(StringComparer.Ordinal);
        var records = new List<(string BaseUrl, string Specifier, bool IsUrlLikeAndNotSpecial)>();
        foreach (var line in input.Split('\n').Take(ImportMapsMaxLines))
        {
            if (!line.StartsWith('{'))
            {
                if (line.Split(' ', 2) is [var recordBaseUrl, var specifier] && UrlParser.Parse(recordBaseUrl, baseUrl) is { } parsedBaseUrl)
                {
                    var url = UrlParser.Parse(specifier, baseUrl: null);
                    var record = (parsedBaseUrl.Serialize(), url?.Serialize() ?? specifier, url is { IsSpecial: false });
                    merged.ResolvedModuleSet.Add(record.Item1, record.Item2, record.Item3);
                    records.Add(record);
                }

                continue;
            }

            ImportMap map;
            try
            {
                map = ModuleSpecifierResolution.Parse(line, baseUrl);
            }
            catch (JsonException)
            {
                continue;
            }
            catch (TypeErrorException)
            {
                continue;
            }

            foreach (var (scopePrefix, scopeImports) in map.Scopes)
            {
                if (!expectedScopes.TryGetValue(scopePrefix, out var scope))
                {
                    expectedScopes.Add(scopePrefix, scope = new(StringComparer.Ordinal));
                }

                foreach (var (key, address) in scopeImports)
                {
                    if (!records.Exists(record => IsMatch(scopePrefix, record.BaseUrl, allowsPrefix: true) && IsMatch(key, record.Specifier, !record.IsUrlLikeAndNotSpecial)))
                    {
                        scope.TryAdd(key, address);
                    }
                }
            }

            foreach (var (key, address) in map.Imports)
            {
                if (!records.Exists(record => IsMatch(key, record.Specifier, !record.IsUrlLikeAndNotSpecial)))
                {
                    expectedImports.TryAdd(key, address);
                }
            }

            ModuleSpecifierResolution.Merge(merged, map);
        }

        AssertEntries(expectedImports, merged.Imports, "imports");
        FuzzAssert.True(expectedScopes.Keys.OrderDescending(StringComparer.Ordinal).SequenceEqual(merged.Scopes.Select(scope => scope.Key)), $"The scopes of {FuzzAssert.Format(input)} are wrong");
        foreach (var (scopePrefix, scopeImports) in merged.Scopes)
        {
            AssertEntries(expectedScopes[scopePrefix], scopeImports, "scope " + scopePrefix);
        }

        void AssertEntries(Dictionary<string, string?> expected, ImportMapEntries<string?> actual, string name)
            => FuzzAssert.True(expected.OrderByDescending(entry => entry.Key, StringComparer.Ordinal).SequenceEqual(actual), $"The {name} of {FuzzAssert.Format(input)} are wrong");

        static bool IsMatch(string key, string value, bool allowsPrefix) => key == value || (allowsPrefix && key.EndsWith('/') && value.StartsWith(key, StringComparison.Ordinal));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetImportMapsSeeds()
    {
        string[] inputs =
        [
            """{ "imports": { "lib": "/vendor/lib.js", "pkg/": "/vendor/", "a": null, "": "/b.js", "https://example.com/a/": "/c/" } }""",
            """{ "im\uD800ports": 1, "imports": { "a": "/a.js", "\uD800": "/b.js", "c": "/\uD800.js" } }""",
            """{ "scopes": { "/a/": { "a": "/1.js" }, "/a/b": { "a": "/2.js" }, "https://example.com/a/": { "b": "/3.js" }, "https://[": {} }, "integrity": { "./a.js": "sha384-A" } }""",
            "https://example.com/a/page a/b\nhttps://example.com/a0 a0\n{ \"imports\": { \"a/\": \"/a/\", \"a0\": \"/a0\", \"a/b\": \"/ab\", \"a/c\": \"/ac\" }, \"scopes\": { \"/a/\": { \"a/\": \"/a/\", \"a0\": \"/a0\" }, \"/a0\": { \"a0\": \"/a0\", \"a/\": \"/a/\" } } }",
            "https://example.com/ data:a/b\n{ \"imports\": { \"data:a/\": \"/a/\", \"data:a/b\": \"/b\" } }",
            "{ \"imports\": { \"a\": \"/1\" }, \"scopes\": { \"/\": { \"a\": \"/2\" } } }\n{ \"imports\": { \"a\": \"/3\", \"b\": \"/4\" }, \"scopes\": { \"/\": { \"a\": \"/5\", \"b\": \"/6\" }, \"/c\": {} } }",
            "[]\n{ \"imports\": [] }\n{ \"scopes\": 1 }\n{ \"scopes\": { \"a\": 1 } }\n{",
        ];
        return inputs.Select((input, index) => ($"import-maps-{index}", Encoding.UTF8.GetBytes(input)));
    }
}
