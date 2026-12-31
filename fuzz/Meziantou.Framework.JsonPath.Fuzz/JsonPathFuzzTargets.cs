using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Json;
using JsonPathQuery = Meziantou.Framework.Json.JsonPath;

namespace Meziantou.Framework.JsonPath.Fuzz;

/// <summary>
/// An invalid JSONPath expression must only throw <see cref="FormatException"/>, and the four parsing overloads must agree.
/// A valid one never throws in <see cref="JsonPathEvaluationMode.Lax"/> mode on a document of System.Text.Json (whose depth
/// is far below the evaluation limit) unless a pattern is too large, gives the same matches over <see cref="JsonNode"/> and <see cref="JsonDocument"/>, and
/// the normalized path of every match selects exactly that value (RFC 9535 section 2.7). Strict mode either throws
/// <see cref="JsonPathEvaluationException"/> or gives the matches of Lax mode, and it reports an error on a
/// <see cref="JsonDocument"/> exactly when it does on a <see cref="JsonNode"/>. A custom <see cref="JsonPathNavigator{TValue}"/>
/// over another object model gives the matches of the <see cref="JsonNode"/> navigator in both modes.
/// </summary>
public static class JsonPathFuzzTargets
{
    // Separates the expression from the document: neither JSON nor JSONPath accepts a raw NUL, so both may hold line breaks
    private const byte Separator = 0;

    // Only the first matches go through the normalized-path check, which evaluates one query per match
    private const int MaxCheckedNormalizedPaths = 16;

    // The checks evaluate a query about twenty times, so they only run on the queries one evaluation completes within this
    // work budget. A result can grow exponentially with the length of a query, as each segment applies to every node of the
    // previous one and a union keeps its duplicates: "$.*[0,:,1:][0,:,1:]..." multiplies the nodes at each segment.
    private const long MaximumWork = 1_000_000;

    private const string WorkBudgetExceededMessage = "The maximum evaluation work budget was exceeded.";

    private const string PatternTooLargeMessage = "A regular expression of the query or of the document is too large to be evaluated.";

    internal static readonly string[] Tokens =
    [
        "$", "@", ".", "..", "*", "[", "]", "[*]", "[0]", "[-1]", "[1:3]", "[::-1]", "[::2]", ":", ",", "?", "[?", "(", ")", "'", "\"", "\\", "\\'", "\\u0041", "\\uD83D\\uDE00", "\\b", "\\f", "\\n", "\\r", "\\t", "\\/",
        "==", "!=", "<", "<=", ">", ">=", "&&", "||", "!", "true", "false", "null", "length(", "count(", "match(", "search(", "value(", "1e3", "-0", "0.5", "9007199254740991", "-9007199254740991",
        "\\p{L}", "\\P{Nd}", "[^a]", ".*", "a{2,3}", "|", "+", "?", " ", "\t", "\n", "\r",
        "{", "}", "\":", "{\"a\":1}", "[1,2]", "\"a\"", "1.5", "[]", "{}",
    ];

    private static readonly string[] NumberTokens = ["-", "0", "1", "9", ".", "e", "E", "e+", "e-", "00", "99999999999999999999", "100000000000000000000", "e-9999999999", "e10000000000", "9007199254740993", "1e400", "1e-400", "0.1", "0.10000000000000001"];

    private static readonly string[] NameTokens = ["\0", "\\", "\\\\", "\\\"", "\\/", "\\n", "\\u0061", "\\u00e9", "\\uD83D\\uDE00", "\\uD83D", "'", "id", "name", "category", "a", "é", "名前", "😀", "e\u0301", "abcdefgh"];

    // The comparison operators, and whether each one holds for two numbers whose difference has the given sign
    private static readonly (string Operator, Func<int, bool> Holds)[] ComparisonOperators =
    [
        ("==", sign => sign is 0),
        ("!=", sign => sign is not 0),
        ("<", sign => sign < 0),
        ("<=", sign => sign <= 0),
        (">", sign => sign > 0),
        (">=", sign => sign >= 0),
    ];

    // The value that Set and Add write, which no document of the corpus is likely to hold already
    private static readonly JsonObject Marker = new() { ["\u0001marker"] = true };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        // A JsonObject rejects duplicate names, whereas a JsonDocument keeps them: only compare documents both accept
        AllowDuplicateProperties = false,
    };

    // The document that the parse target evaluates each valid expression against
    private const string SampleDocument = """
        {"a":[1,2.5,"b",true,false,null,{"c":"d","e":[3,4]},[5,[6]]],"o":{"a":{"b":0},"":-1,"k\u00e9":"v","x y":[{"p":1},{"p":"1"},{"q":null}]},"n":-0.0,"s":"ab\ncd","e":[],"m":{}}
        """;

    private static readonly byte[] SampleDocumentUtf8 = Encoding.UTF8.GetBytes(SampleDocument);

    [FuzzTarget("jsonpath-parse")]
    [FuzzSeedSource(nameof(GetParseSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(string expression)
    {
        if (ParseExpression(expression) is { } path)
        {
            EvaluateAndCheck(path, SampleDocumentUtf8);
        }
    }

    [FuzzTarget("jsonpath-evaluate")]
    [FuzzSeedSource(nameof(GetEvaluateSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Evaluate(ReadOnlySpan<byte> data)
    {
        var expression = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        if (ParseExpression(expression) is { } path)
        {
            // The document is parsed from its UTF-8 bytes: a string holding an unpaired surrogate makes System.Text.Json
            // throw an ArgumentException before parsing starts
            EvaluateAndCheck(path, data.ToArray());
        }
    }

    private static JsonPathQuery? ParseExpression(string expression)
    {
        JsonPathQuery? path;
        try
        {
            path = JsonPathQuery.Parse(expression);
        }
        catch (FormatException)
        {
            path = null;
        }

        FuzzAssert.Equal(path is not null, JsonPathQuery.TryParse(expression, out var tryParsed), "Parse and TryParse disagree");
        FuzzAssert.Equal(path is not null, JsonPathQuery.TryParse(expression.AsSpan(), out var tryParsedSpan), "Parse and TryParse(ReadOnlySpan<char>) disagree");

        bool spanParsed;
        try
        {
            _ = JsonPathQuery.Parse(expression.AsSpan());
            spanParsed = true;
        }
        catch (FormatException)
        {
            spanParsed = false;
        }

        FuzzAssert.Equal(path is not null, spanParsed, "Parse and Parse(ReadOnlySpan<char>) disagree");
        if (path is not null)
        {
            FuzzAssert.Equal(expression, path.ToString(), "ToString does not return the expression");
            FuzzAssert.Equal(expression, tryParsed!.ToString(), "ToString does not return the expression (TryParse)");
            FuzzAssert.Equal(expression, tryParsedSpan!.ToString(), "ToString does not return the expression (TryParse span)");
        }

        return path;
    }

    private static void EvaluateAndCheck(JsonPathQuery path, byte[] json)
    {
        // System.Text.Json only validates the UTF-8 of a string when it reads it, so a JsonDocument and a JsonNode built
        // from invalid UTF-8 throw an InvalidOperationException later, from their own accessors
        if (!Utf8.IsValid(json))
            return;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            // The duplicate property check reads the property names, and an unpaired surrogate in one throws
            return;
        }

        using (document)
        {
            if (!HasValidStrings(document.RootElement))
                return;

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(json, documentOptions: DocumentOptions);
            }
            catch (JsonException)
            {
                return;
            }

            if (!CompletesWithinWorkBudget(options => path.Evaluate(node, options)))
                return;

            var nodeMatches = path.Evaluate(node);
            var elementMatches = path.Evaluate(document);
            FuzzAssert.Equal(nodeMatches.Count, elementMatches.Count, "The JsonNode and JsonDocument navigators give a different number of matches");
            for (var i = 0; i < nodeMatches.Count; i++)
            {
                FuzzAssert.Equal(nodeMatches[i].Path, elementMatches[i].Path, $"The JsonNode and JsonDocument navigators give different paths for match {i}");
                FuzzAssert.True(DeepEquals(nodeMatches[i].Value, elementMatches[i].Value), $"The JsonNode and JsonDocument navigators give different values at {nodeMatches[i].Path}");
            }

            var firstValue = path.EvaluateValue(node);
            FuzzAssert.True(ReferenceEquals(firstValue, nodeMatches.Count > 0 ? nodeMatches[0].Value : null), "EvaluateValue does not return the first match");

            var firstElement = path.EvaluateValue(document);
            FuzzAssert.Equal(elementMatches.Count > 0, firstElement.HasValue, "EvaluateValue(JsonDocument) does not return the first match");

            CheckFirstMatch(path, node, document, nodeMatches);
            CheckToJsonArray(nodeMatches);
            var strictFails = CheckStrictMode(path, node, nodeMatches);
            CheckStrictModeOnDocument(path, document, elementMatches, strictFails);
            CheckCustomNavigator(path, node, nodeMatches, strictFails);
            CheckNormalizedPaths(node, nodeMatches);

            var locations = GetLocations(node);
            CheckStreaming(path, json, locations, nodeMatches);
            CheckModifications(path, json, locations, nodeMatches);
        }
    }

    // TryEvaluateFirst gives the first match of Evaluate, with or without options, which take other code paths
    private static void CheckFirstMatch(JsonPathQuery path, JsonNode? node, JsonDocument document, JsonPathResult nodeMatches)
    {
        var options = new JsonPathEvaluationOptions { MaximumWork = 2 * MaximumWork, MaximumResults = nodeMatches.Count, MaximumIntermediateResults = int.MaxValue };
        CheckNode("TryEvaluateFirst(JsonNode)", path.TryEvaluateFirst(node, out var match), match);
        CheckNode("TryEvaluateFirst(JsonNode, options)", path.TryEvaluateFirst(node, options, JsonPathEvaluationMode.Lax, out match), match);
        CheckElement("TryEvaluateFirst(JsonDocument)", path.TryEvaluateFirst(document, out var elementMatch), elementMatch);
        CheckElement("TryEvaluateFirst(JsonDocument, options)", path.TryEvaluateFirst(document, options, JsonPathEvaluationMode.Lax, out elementMatch), elementMatch);
        FuzzAssert.Equal(Format(nodeMatches), Format(path.Evaluate(node, options)), "The options change the matches of the JsonNode navigator");
        FuzzAssert.Equal(nodeMatches.Count, path.Evaluate(document, options).Count, "The options change the matches of the JsonDocument navigator");

        void CheckNode(string method, bool found, JsonPathMatch actual)
        {
            FuzzAssert.Equal(nodeMatches.Count > 0, found, $"{method} and Evaluate disagree on whether there is a match");
            if (found)
            {
                FuzzAssert.Equal(nodeMatches[0].Path, actual.Path, $"{method} does not return the path of the first match");
                FuzzAssert.True(ReferenceEquals(nodeMatches[0].Value, actual.Value), $"{method} does not return the first match");
            }
        }

        void CheckElement(string method, bool found, JsonPathMatch<JsonElement> actual)
        {
            FuzzAssert.Equal(nodeMatches.Count > 0, found, $"{method} and Evaluate disagree on whether there is a match");
            if (found)
            {
                FuzzAssert.Equal(nodeMatches[0].Path, actual.Path, $"{method} does not return the path of the first match");
                FuzzAssert.True(DeepEquals(nodeMatches[0].Value, actual.Value), $"{method} does not return the first match");
            }
        }
    }

    // The streaming evaluation selects the values of the JsonNode navigator, in document order. The streams return a few
    // bytes per read, so that the tokens are split across reads.
    private static void CheckStreaming(JsonPathQuery path, byte[] json, Dictionary<string, Location> locations, JsonPathResult nodeMatches)
    {
        var expected = Format(nodeMatches.OrderBy(match => locations[match.Path].Order));

        // A JsonDocument skips the byte order mark, and a Utf8JsonReader does not
        var data = json.AsSpan();
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            data = data[3..];
        }

        var reader = new Utf8JsonReader(data);
        FuzzAssert.Equal(expected, Format(path.Evaluate(ref reader)), "Evaluate(ref Utf8JsonReader) does not give the matches of the JsonNode navigator in document order");

        using var stream = new ChunkedStream(json);
        FuzzAssert.Equal(expected, Format(path.EvaluateStream(stream)), "EvaluateStream does not give the matches of the JsonNode navigator in document order");

        using var asyncStream = new ChunkedStream(json);
        FuzzAssert.Equal(expected, Format(path.EvaluateStreamAsync(asyncStream).ToBlockingEnumerable()), "EvaluateStreamAsync does not give the matches of the JsonNode navigator in document order");
    }

    // Set, Remove and Add change the locations that the query selects, and only throw when it selects the root
    private static void CheckModifications(JsonPathQuery path, byte[] json, Dictionary<string, Location> locations, JsonPathResult nodeMatches)
    {
        var selectsRoot = nodeMatches.Any(match => match.Path is "$");
        var paths = nodeMatches.Select(match => match.Path).Distinct(StringComparer.Ordinal).ToArray();

        // The changes of the locations inside another selected value are lost with it, so only the outer ones are checked
        var matched = paths.ToHashSet(StringComparer.Ordinal);
        var outerPaths = paths.Where(path => !HasMatchedAncestor(path)).ToArray();

        CheckSet();
        CheckRemove();
        CheckAdd();

        bool HasMatchedAncestor(string path)
        {
            for (var parent = locations[path].ParentPath; parent is not null; parent = locations[parent].ParentPath)
            {
                if (matched.Contains(parent))
                    return true;
            }

            return false;
        }

        void CheckSet()
        {
            var document = JsonNode.Parse(json, documentOptions: DocumentOptions);
            var documentLocations = GetLocations(document);
            int count;
            try
            {
                count = path.Set(document, Marker);
            }
            catch (InvalidOperationException)
            {
                FuzzAssert.True(selectsRoot, "Set throws although the query does not select the root");
                return;
            }

            FuzzAssert.False(selectsRoot, "Set does not throw although the query selects the root");
            FuzzAssert.True(Marker.Parent is null, "Set attaches the value to the document");
            FuzzAssert.True(count >= outerPaths.Length, $"Set returns {count} but the query selects {outerPaths.Length} locations");
            foreach (var outerPath in outerPaths)
            {
                FuzzAssert.True(AreEqual(documentLocations[outerPath].GetValue(), Marker), $"Set does not set the value at {outerPath}");
            }
        }

        void CheckRemove()
        {
            var document = JsonNode.Parse(json, documentOptions: DocumentOptions);
            var documentLocations = GetLocations(document);
            var removed = outerPaths.Select(path => documentLocations[path]).Where(location => location.Parent is not null).GroupBy(location => location.Parent!, ReferenceEqualityComparer.Instance).ToArray();
            var kept = removed.Select(group => GetKeptValues(group.Key, group)).ToArray();
            int count;
            try
            {
                count = path.Remove(document);
            }
            catch (InvalidOperationException)
            {
                FuzzAssert.True(selectsRoot, "Remove throws although the query does not select the root");
                return;
            }

            FuzzAssert.False(selectsRoot, "Remove does not throw although the query selects the root");
            FuzzAssert.Equal(paths.Length, count, "Remove does not return the number of selected locations");
            for (var i = 0; i < removed.Length; i++)
            {
                var remaining = GetKeptValues(removed[i].Key, []);
                FuzzAssert.True(kept[i].SequenceEqual(remaining), "Remove does not keep the other values of an array or of an object, in the same order");
                FuzzAssert.True(remaining.All(item => item.Value is null || ReferenceEquals(item.Value.Parent, removed[i].Key)), "Remove detaches a value that the query does not select");
            }

            // The names and the values of an object or of an array, without the ones of some locations
            static List<(string? Name, JsonNode? Value)> GetKeptValues(object? container, IEnumerable<Location> except)
            {
                if (container is JsonObject obj)
                {
                    var names = except.Select(location => location.Name!).ToHashSet(StringComparer.Ordinal);
                    return [.. obj.Where(property => !names.Contains(property.Key)).Select(property => ((string?)property.Key, property.Value))];
                }

                var indexes = except.Select(location => location.Index).ToHashSet();
                return [.. ((JsonArray)container!).Where((_, index) => !indexes.Contains(index)).Select(value => ((string?)null, value))];
            }
        }

        void CheckAdd()
        {
            var document = JsonNode.Parse(json, documentOptions: DocumentOptions);
            var arrays = path.Evaluate(document).Select(match => match.Value).OfType<JsonArray>().Distinct(ReferenceEqualityComparer.Instance).Cast<JsonArray>().ToArray();
            var counts = arrays.Select(array => array.Count).ToArray();
            var count = path.Add(document, Marker);
            FuzzAssert.Equal(arrays.Length, count, "Add does not return the number of selected arrays");
            FuzzAssert.True(Marker.Parent is null, "Add attaches the value to the document");
            for (var i = 0; i < arrays.Length; i++)
            {
                FuzzAssert.Equal(counts[i] + 1, arrays[i].Count, "Add does not append one value to a selected array");
                FuzzAssert.True(AreEqual(arrays[i][^1], Marker), "Add does not append the value");
            }
        }
    }

    /// <summary>
    /// Filters compare numbers exactly. The two numbers of the input are compared by every operator, as values of the
    /// document with the three navigators, and as a value of the document and a literal. An exact comparison of the
    /// numbers as integers scaled by a power of ten gives the expected answer.
    /// </summary>
    [FuzzTarget("jsonpath-number-comparison")]
    [FuzzSeedSource(nameof(GetNumberComparisonSeeds))]
    [FuzzDictionary(nameof(NumberTokens))]
    internal static void CompareNumbers(ReadOnlySpan<byte> data)
    {
        var left = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var right = FuzzText.Decode(data);
        if (!ExactNumber.TryParse(left, out var leftNumber) || !ExactNumber.TryParse(right, out var rightNumber))
            return;

        var expected = ExactNumber.Compare(leftNumber, rightNumber);
        var json = $$"""[{"a":{{left}},"b":{{right}}}]""";
        var node = JsonNode.Parse(json);
        using var document = JsonDocument.Parse(json);
        var tree = TreeValue.Create(node);
        foreach (var (op, holds) in ComparisonOperators)
        {
            var expectedCount = holds(expected) ? 1 : 0;
            foreach (var query in new[] { $"$[?@.a {op} @.b]", $"$[?@.a {op} {right}]", $"$[?{left} {op} @.b]" })
            {
                var path = JsonPathQuery.Parse(query);
                FuzzAssert.Equal(expectedCount, path.Evaluate(node).Count, $"{query} on {json} (JsonNode)");
                FuzzAssert.Equal(expectedCount, path.Evaluate(document).Count, $"{query} on {json} (JsonDocument)");
                FuzzAssert.Equal(expectedCount, path.Evaluate(tree, TreeNavigator.Instance).Count, $"{query} on {json} (custom navigator)");
            }
        }

        // Arrays and objects compare their numbers the same way
        var deep = JsonPathQuery.Parse("$[?@[0] == @[1]]");
        FuzzAssert.Equal(expected is 0 ? 1 : 0, deep.Evaluate(JsonNode.Parse($$"""[[[{{left}}],[{{right}}]]]""")).Count, $"Arrays holding {left} and {right}");
        FuzzAssert.Equal(expected is 0 ? 1 : 0, deep.Evaluate(JsonNode.Parse($$"""[[{"a":{{left}}},{"a":{{right}}}]]""")).Count, $"Objects holding {left} and {right}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumberComparisonSeeds()
    {
        (string Left, string Right)[] pairs =
        [
            ("1", "1.0"), ("1", "10e-1"), ("100", "1e2"), ("0", "-0"), ("-0.0", "0e5"), ("9007199254740992", "9007199254740993"),
            ("0.1", "0.10000000000000001"), ("12", "125e-1"), ("-1", "1"), ("1e-400", "0"), ("-1e-400", "0"), ("-1.5", "-1.25"),
            ("1e400", "1e500"), ("1e400", "10e399"), ("123456789012345678901234567890", "123456789012345678901234567891"),
            ("1e-2147483648", "1"), ("1e2147483647", "1"), ("0.5e-2000", "0"),
            ("10e999999999999999999", "1e1000000000000000000"), ("0.01e1000000000000000001", "1.1e999999999999999999"),
            ("100e-1000000000000000000", "1e-999999999999999998"), ("-1e99999999999999999999", "-1e-99999999999999999999"),
            ("1e00000000000000000000000000001", "10"), ("0e99999999999999999999", "-0e-99999999999999999999"),
            ("9007199254740993", "9007199254740993.000000000000000000"),
        ];

        foreach (var (left, right) in pairs)
        {
            yield return ($"{left} vs {right}", [.. FuzzText.Encode(left), Separator, .. FuzzText.Encode(right)]);
        }
    }

    /// <summary>
    /// An evaluation over a <see cref="JsonDocument"/> shares the strings of the names that repeat. The input is a list of
    /// names, as a JSON document writes them. The path of each property of a document that repeats them must have the name
    /// that System.Text.Json reads.
    /// </summary>
    [FuzzTarget("jsonpath-property-names", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetPropertyNamesSeeds))]
    [FuzzDictionary(nameof(NameTokens))]
    internal static void EvaluatePropertyNames(ReadOnlySpan<byte> data)
    {
        if (!Utf8.IsValid(data))
            return;

        var obj = new StringBuilder("{");
        var nameCount = 0;
        while (!data.IsEmpty)
        {
            // A name with an unescaped quote would add other tokens to the document
            var name = "\"" + FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator)) + "\"";
            if (!IsJsonString(name))
                return;

            obj.Append(nameCount is 0 ? "" : ",").Append(name).Append(":0");
            nameCount++;
        }

        obj.Append('}');

        // An evaluation only starts sharing the names after a few of them
        var objectCount = 3 + (50 / Math.Max(1, nameCount));
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse("[" + string.Join(',', Enumerable.Repeat(obj.ToString(), objectCount)) + "]");
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            if (!HasValidStrings(document.RootElement))
                return;

            var matches = JsonPathQuery.Parse("$[*][*]").Evaluate(document);
            var index = 0;
            for (var i = 0; i < objectCount; i++)
            {
                foreach (var property in document.RootElement[i].EnumerateObject())
                {
                    FuzzAssert.True(index < matches.Count, "A property is not selected");
                    FuzzAssert.Equal("$[" + i.ToString(CultureInfo.InvariantCulture) + "]['" + EscapeName(property.Name) + "']", matches[index].Path, $"Another name is read for property {index}");
                    index++;
                }
            }

            FuzzAssert.Equal(index, matches.Count, "Too many properties are selected");
        }
    }

    private static bool IsJsonString(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind is JsonValueKind.String;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPropertyNamesSeeds()
    {
        (string Name, string[] Names)[] seeds =
        [
            ("records", ["id", "name", "category", "price", "available"]),
            ("escaped", ["ab", "a\\u0062", "a\\\\b", "a\\/b", "\\\"", "'", "\\t"]),
            ("non-ASCII", ["é", "\\u00e9", "e\u0301", "名前", "😀", "\\uD83D\\uDE00"]),
            ("lengths", [.. Enumerable.Range(0, 70).Select(length => new string('a', length))]),
            ("non-ASCII lengths", [.. Enumerable.Range(0, 35).Select(length => new string('é', length))]),
            ("duplicates", ["a", "b", "a", "a"]),
            ("distinct", [.. Enumerable.Range(0, 1500).Select(i => "n" + i.ToString(CultureInfo.InvariantCulture))]),
        ];

        foreach (var (name, names) in seeds)
        {
            yield return FuzzSeed.FromText(name, string.Join('\0', names));
        }
    }

    /// <summary>The location of a value: its position in a depth-first walk of the document, and its parent.</summary>
    private sealed record Location(int Order, JsonNode? Parent, string? Name, int Index, string? ParentPath)
    {
        public JsonNode? GetValue() => Parent is JsonObject obj ? obj[Name!] : Parent![Index];
    }

    // Maps the normalized path of every value to its location, writing the paths as RFC 9535 section 2.7 does
    private static Dictionary<string, Location> GetLocations(JsonNode? root)
    {
        var locations = new Dictionary<string, Location>(StringComparer.Ordinal);
        Visit(root, "$", parent: null, name: null, index: -1, parentPath: null);
        return locations;

        void Visit(JsonNode? node, string path, JsonNode? parent, string? name, int index, string? parentPath)
        {
            locations.Add(path, new Location(locations.Count, parent, name, index, parentPath));
            switch (node)
            {
                case JsonObject obj:
                    foreach (var property in obj)
                    {
                        Visit(property.Value, path + "['" + EscapeName(property.Key) + "']", obj, property.Key, -1, path);
                    }

                    break;

                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        Visit(array[i], path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", array, name: null, i, path);
                    }

                    break;
            }
        }
    }

    private static string EscapeName(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name)
        {
            builder.Append(c switch
            {
                '\'' => @"\'",
                '\\' => @"\\",
                '\b' => @"\b",
                '\f' => @"\f",
                '\n' => @"\n",
                '\r' => @"\r",
                '\t' => @"\t",
                < ' ' => @"\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        }

        return builder.ToString();
    }

    // Apart from the patterns that are too large, Lax mode never throws on a document of System.Text.Json, so any other
    // error still fails the target
    private static bool CompletesWithinWorkBudget(Action<JsonPathEvaluationOptions> evaluate)
    {
        try
        {
            evaluate(new JsonPathEvaluationOptions { MaximumWork = MaximumWork });
            return true;
        }
        catch (JsonPathEvaluationException ex) when (ex.Message is WorkBudgetExceededMessage || ex.Message.StartsWith(PatternTooLargeMessage, StringComparison.Ordinal))
        {
            return false;
        }
    }

    private static void CheckToJsonArray(JsonPathResult matches)
    {
        var array = matches.ToJsonArray();
        FuzzAssert.Equal(matches.Count, array.Count, "ToJsonArray does not hold one value per match");
        for (var i = 0; i < matches.Count; i++)
        {
            FuzzAssert.True(AreEqual(matches[i].Value, array[i]), $"ToJsonArray gives another value for {matches[i].Path}");
            FuzzAssert.True(array[i] is null || !ReferenceEquals(matches[i].Value, array[i]), $"ToJsonArray does not copy the value of {matches[i].Path}");
        }
    }

    // Returns whether Strict mode reports an error
    private static bool CheckStrictMode(JsonPathQuery path, JsonNode? node, JsonPathResult laxMatches)
    {
        if (!TryEvaluateStrict(() => path.Evaluate(node, JsonPathEvaluationMode.Strict), out var strictMatches))
        {
            FuzzAssert.False(TryEvaluateStrict(() => path.EvaluateValue(node, JsonPathEvaluationMode.Strict), out _), "EvaluateValue(JsonNode, Strict) does not report the error of Evaluate");
            return true;
        }

        FuzzAssert.Equal(Format(laxMatches), Format(strictMatches), "Strict mode gives different matches than Lax mode without reporting an error");
        FuzzAssert.True(TryEvaluateStrict(() => path.EvaluateValue(node, JsonPathEvaluationMode.Strict), out var firstValue), "EvaluateValue(JsonNode, Strict) reports an error that Evaluate does not");
        FuzzAssert.True(ReferenceEquals(firstValue, laxMatches.Count > 0 ? laxMatches[0].Value : null), "EvaluateValue(JsonNode, Strict) does not return the first match");
        return false;
    }

    // Strict mode on a JsonDocument or a JsonElement reports an error exactly when it does on a JsonNode, and otherwise
    // gives the matches of Lax mode
    private static void CheckStrictModeOnDocument(JsonPathQuery path, JsonDocument document, JsonPathResult<JsonElement> laxMatches, bool strictFails)
    {
        var root = document.RootElement;
        CheckStrictElementMatches("Evaluate(JsonDocument, Strict)", () => path.Evaluate(document, JsonPathEvaluationMode.Strict));
        CheckStrictElementMatches("Evaluate(JsonElement, Strict)", () => path.Evaluate(root, JsonPathEvaluationMode.Strict));
        CheckStrictElementMatches("JsonElement.Evaluate(path, Strict)", () => root.Evaluate(path, JsonPathEvaluationMode.Strict));
        CheckStrictElementValue("EvaluateValue(JsonDocument, Strict)", () => path.EvaluateValue(document, JsonPathEvaluationMode.Strict));
        CheckStrictElementValue("EvaluateValue(JsonElement, Strict)", () => path.EvaluateValue(root, JsonPathEvaluationMode.Strict));

        void CheckStrictElementMatches(string method, Func<JsonPathResult<JsonElement>> evaluate)
        {
            var succeeded = TryEvaluateStrict(evaluate, out var strictMatches);
            FuzzAssert.Equal(strictFails, !succeeded, $"{method} and Evaluate(JsonNode, Strict) disagree on reporting an error");
            if (!succeeded)
                return;

            FuzzAssert.Equal(laxMatches.Count, strictMatches!.Count, $"{method} gives a different number of matches than Lax mode");
            for (var i = 0; i < laxMatches.Count; i++)
            {
                FuzzAssert.Equal(laxMatches[i].Path, strictMatches[i].Path, $"{method} gives a different path than Lax mode for match {i}");
                FuzzAssert.True(AreEqual(laxMatches[i].Value, strictMatches[i].Value), $"{method} gives a different value than Lax mode at {laxMatches[i].Path}");
            }
        }

        void CheckStrictElementValue(string method, Func<JsonElement?> evaluate)
        {
            var succeeded = TryEvaluateStrict(evaluate, out var value);
            FuzzAssert.Equal(strictFails, !succeeded, $"{method} and Evaluate(JsonNode, Strict) disagree on reporting an error");
            if (!succeeded)
                return;

            FuzzAssert.Equal(laxMatches.Count > 0, value.HasValue, $"{method} does not return the first match");
            if (value is { } element)
            {
                FuzzAssert.True(AreEqual(laxMatches[0].Value, element), $"{method} does not return the first match");
            }
        }
    }

    // A navigator over another object model gives the matches of the JsonNode navigator, in both modes
    private static void CheckCustomNavigator(JsonPathQuery path, JsonNode? node, JsonPathResult nodeMatches, bool strictFails)
    {
        var tree = TreeValue.Create(node);

        // This navigator is not pure, so a query from the root is evaluated again for each node a filter tests instead of
        // once per evaluation: nested filters such as "$..[?$..[?$..[0]]]" cost the size of the document to the power of
        // their depth, far more than the evaluation with the JsonNode navigator that the work budget checked
        if (!CompletesWithinWorkBudget(options => path.Evaluate(tree, TreeNavigator.Instance, options)))
            return;

        CheckMatches("Lax", path.Evaluate(tree, TreeNavigator.Instance));
        CheckMatches("Lax", path.Evaluate(tree, TreeNavigator.Instance, JsonPathEvaluationMode.Lax));
        CheckFirstValue("Lax", path.EvaluateValue(tree, TreeNavigator.Instance));

        var succeeded = TryEvaluateStrict(() => path.Evaluate(tree, TreeNavigator.Instance, JsonPathEvaluationMode.Strict), out var strictMatches);
        FuzzAssert.Equal(strictFails, !succeeded, "The custom navigator and the JsonNode navigator disagree on reporting an error in Strict mode");
        var valueSucceeded = TryEvaluateStrict(() => path.EvaluateValue(tree, TreeNavigator.Instance, JsonPathEvaluationMode.Strict), out var strictValue);
        FuzzAssert.Equal(succeeded, valueSucceeded, "EvaluateValue(custom navigator, Strict) and Evaluate disagree on reporting an error");
        if (succeeded)
        {
            CheckMatches("Strict", strictMatches!);
            CheckFirstValue("Strict", strictValue);
        }

        void CheckMatches(string mode, JsonPathResult<TreeValue> matches)
        {
            FuzzAssert.Equal(nodeMatches.Count, matches.Count, $"The custom and JsonNode navigators give a different number of matches ({mode})");
            for (var i = 0; i < nodeMatches.Count; i++)
            {
                FuzzAssert.Equal(nodeMatches[i].Path, matches[i].Path, $"The custom and JsonNode navigators give different paths for match {i} ({mode})");
                FuzzAssert.True(matches[i].Value is { } value && ReferenceEquals(nodeMatches[i].Value, value.Source), $"The custom and JsonNode navigators give different values at {nodeMatches[i].Path} ({mode})");
            }
        }

        void CheckFirstValue(string mode, TreeValue? value)
        {
            FuzzAssert.Equal(nodeMatches.Count > 0, value is not null, $"EvaluateValue(custom navigator) does not return the first match ({mode})");
            if (value is not null)
            {
                FuzzAssert.True(ReferenceEquals(nodeMatches[0].Value, value.Source), $"EvaluateValue(custom navigator) does not return the first match ({mode})");
            }
        }
    }

    private static bool TryEvaluateStrict<T>(Func<T> evaluate, [MaybeNullWhen(false)] out T result)
    {
        try
        {
            result = evaluate();
            return true;
        }
        catch (JsonPathEvaluationException)
        {
            result = default;
            return false;
        }
    }

    private static void CheckNormalizedPaths(JsonNode? root, JsonPathResult matches)
    {
        var count = Math.Min(matches.Count, MaxCheckedNormalizedPaths);
        for (var i = 0; i < count; i++)
        {
            var match = matches[i];
            FuzzAssert.True(JsonPathQuery.TryParse(match.Path, out var normalizedPath), $"The normalized path {FuzzAssert.Format(match.Path)} is not a valid query");

            var result = normalizedPath.Evaluate(root);
            FuzzAssert.Equal(1, result.Count, $"The normalized path {FuzzAssert.Format(match.Path)} does not select exactly one node");
            FuzzAssert.Equal(match.Path, result[0].Path, "The normalized path of a normalized path differs");
            FuzzAssert.True(ReferenceEquals(match.Value, result[0].Value), $"The normalized path {FuzzAssert.Format(match.Path)} selects another node");
        }
    }

    // System.Text.Json accepts an escaped unpaired surrogate ("\uD800") when it parses a document, and throws an
    // InvalidOperationException when the string is read, so the navigators cannot read such a document
    private static bool HasValidStrings(JsonElement element)
    {
        try
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    _ = element.GetString();
                    return true;
                case JsonValueKind.Array:
                    return element.EnumerateArray().All(HasValidStrings);
                case JsonValueKind.Object:
                    return element.EnumerateObject().All(property => property.Name is not null && HasValidStrings(property.Value));
                default:
                    return true;
            }
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool DeepEquals(JsonNode? node, JsonElement element)
    {
        if (node is null)
            return element.ValueKind is JsonValueKind.Null;

        return AreEqual(node, JsonNode.Parse(element.GetRawText(), documentOptions: DocumentOptions));
    }

    // JsonNode.DeepEquals and JsonElement.DeepEquals throw ArgumentOutOfRangeException for a number whose exponent does not
    // fit in an int (0.1e01234567890123456789). The compared values are read from the same text, so their compact JSON is
    // the same when they are.
    private static bool AreEqual(JsonNode? left, JsonNode? right)
    {
        try
        {
            return JsonNode.DeepEquals(left, right);
        }
        catch (ArgumentOutOfRangeException)
        {
            return string.Equals(left?.ToJsonString(), right?.ToJsonString(), StringComparison.Ordinal);
        }
    }

    private static bool AreEqual(JsonElement left, JsonElement right)
    {
        try
        {
            return JsonElement.DeepEquals(left, right);
        }
        catch (ArgumentOutOfRangeException)
        {
            return AreEqual(JsonNode.Parse(left.GetRawText(), documentOptions: DocumentOptions), JsonNode.Parse(right.GetRawText(), documentOptions: DocumentOptions));
        }
    }

    private static string Format(IEnumerable<JsonPathMatch> result)
    {
        var builder = new StringBuilder();
        foreach (var match in result)
        {
            builder.Append(match.Path).Append(" = ").Append(match.Value?.ToJsonString() ?? "null").Append('\n');
        }

        return builder.ToString();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetParseSeeds()
    {
        using var document = FuzzResources.ReadJson(typeof(JsonPathFuzzTargets).Assembly, "cts.json");
        foreach (var test in document.RootElement.GetProperty("tests").EnumerateArray())
        {
            yield return FuzzSeed.FromText(test.GetProperty("name").GetString()!, test.GetProperty("selector").GetString()!);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEvaluateSeeds()
    {
        using var document = FuzzResources.ReadJson(typeof(JsonPathFuzzTargets).Assembly, "cts.json");
        foreach (var test in document.RootElement.GetProperty("tests").EnumerateArray())
        {
            var json = test.TryGetProperty("document", out var value) ? value.GetRawText() : SampleDocument;
            yield return (test.GetProperty("name").GetString()!, [.. FuzzText.Encode(test.GetProperty("selector").GetString()!), Separator, .. FuzzText.Encode(json)]);
        }

        // The buffers of the results grow, and the locations that no match uses are removed, only when there are many of them
        var items = string.Join(',', Enumerable.Range(0, 100).Select(i => i % 25 is 7 ? $$"""{"i":{{i}},"é'\\":[{{i}},{ }] }""" : $$"""{"i":{{i}},"o":{"p":[{ }] } }"""));
        foreach (var expression in (string[])["$.a[*].i", """$.a[*]['é\'\\'][0]""", "$.a[::-1]['i','o'].p", "$..i", """$..['é\'\\',0]""", "$.a[?@.i > 90]..p", "$.a[*].missing", "$.a[*].o.p", "$.a[90:3:-7].o", "$.a[*]", "$.a[7][*].x"])
        {
            yield return ("many " + expression, [.. FuzzText.Encode(expression), Separator, .. FuzzText.Encode($$"""{"a":[{{items}}]}""")]);
        }
    }

    /// <summary>A minimal object model, built from a <see cref="JsonNode"/>, that the custom navigator walks.</summary>
    private sealed class TreeValue
    {
        private TreeValue(JsonPathNodeKind kind, JsonNode? source)
        {
            Kind = kind;
            Source = source;
        }

        public JsonPathNodeKind Kind { get; }

        // The node this value was built from, to compare the matches with the ones of the JsonNode navigator
        public JsonNode? Source { get; }

        public bool Boolean { get; private init; }

        // Null when the number cannot be represented as a double, like the JsonNode navigator
        public double? Number { get; private init; }

        public string? NumberText { get; private init; }

        public string? String { get; private init; }

        public TreeValue[] Elements { get; private init; } = [];

        public KeyValuePair<string, TreeValue>[] Properties { get; private init; } = [];

        public Dictionary<string, TreeValue> PropertiesByName { get; private init; } = [];

        // JSON null is a value of kind Null rather than a null reference, which the navigator also accepts
        public static TreeValue Create(JsonNode? node)
        {
            switch (node)
            {
                case null:
                    return new TreeValue(JsonPathNodeKind.Null, source: null);

                case JsonArray array:
                    return new TreeValue(JsonPathNodeKind.Array, node) { Elements = [.. array.Select(Create)] };

                case JsonObject obj:
                    KeyValuePair<string, TreeValue>[] properties = [.. obj.Select(property => KeyValuePair.Create(property.Key, Create(property.Value)))];
                    return new TreeValue(JsonPathNodeKind.Object, node)
                    {
                        Properties = properties,
                        PropertiesByName = properties.ToDictionary(StringComparer.Ordinal),
                    };

                default:
                    var element = node.GetValue<JsonElement>();
                    return element.ValueKind switch
                    {
                        JsonValueKind.True or JsonValueKind.False => new TreeValue(JsonPathNodeKind.Boolean, node) { Boolean = element.GetBoolean() },
                        JsonValueKind.Number => new TreeValue(JsonPathNodeKind.Number, node) { Number = element.TryGetDouble(out var number) ? number : null, NumberText = element.GetRawText() },
                        JsonValueKind.String => new TreeValue(JsonPathNodeKind.String, node) { String = element.GetString() },
                        _ => throw new FuzzAssertionException($"Unexpected value kind {element.ValueKind}"),
                    };
            }
        }
    }

    private sealed class TreeNavigator : JsonPathNavigator<TreeValue>
    {
        public static TreeNavigator Instance { get; } = new();

        public override JsonPathNodeKind GetKind(TreeValue? value) => value?.Kind ?? JsonPathNodeKind.Null;

        public override bool TryGetPropertyValue(TreeValue? value, string name, out TreeValue? result)
        {
            result = null;
            return value is { Kind: JsonPathNodeKind.Object } && value.PropertiesByName.TryGetValue(name, out result);
        }

        public override IEnumerable<JsonPathProperty<TreeValue>> GetProperties(TreeValue? value)
        {
            if (value is not { Kind: JsonPathNodeKind.Object })
                return [];

            return value.Properties.Select(property => new JsonPathProperty<TreeValue>(property.Key, property.Value));
        }

        public override int GetArrayLength(TreeValue? value) => value is { Kind: JsonPathNodeKind.Array } ? value.Elements.Length : 0;

        public override bool TryGetElement(TreeValue? value, int index, out TreeValue? result)
        {
            if (value is { Kind: JsonPathNodeKind.Array } && (uint)index < (uint)value.Elements.Length)
            {
                result = value.Elements[index];
                return true;
            }

            result = null;
            return false;
        }

        public override bool TryGetString(TreeValue? value, out string? result)
        {
            result = value?.String;
            return value is { Kind: JsonPathNodeKind.String };
        }

        public override bool TryGetNumber(TreeValue? value, out double result)
        {
            if (value is { Kind: JsonPathNodeKind.Number, Number: { } number })
            {
                result = number;
                return true;
            }

            result = 0;
            return false;
        }

        public override bool TryGetNumberText(TreeValue? value, [NotNullWhen(true)] out string? result)
        {
            result = value?.NumberText;
            return result is not null;
        }

        public override bool TryGetBoolean(TreeValue? value, out bool result)
        {
            result = value?.Boolean ?? false;
            return value is { Kind: JsonPathNodeKind.Boolean };
        }
    }

    /// <summary>A stream that returns at most 3 bytes per read, so that most tokens are split across reads.</summary>
    private sealed class ChunkedStream(byte[] data) : MemoryStream(data)
    {
        private const int ChunkSize = 3;

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, ChunkSize));

        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, ChunkSize)]);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, ChunkSize)], cancellationToken);
    }

    /// <summary>A JSON number as an integer significand and a power of ten: an oracle independent of the library.</summary>
    private readonly record struct ExactNumber(BigInteger Significand, BigInteger Exponent)
    {
        public static bool TryParse(string text, out ExactNumber result)
        {
            result = default;
            if (text.Length is 0 or > 200 || !IsJsonNumber(text))
                return false;

            var exponentIndex = text.IndexOfAny(['e', 'E']);
            var exponent = exponentIndex >= 0 ? BigInteger.Parse(text.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : BigInteger.Zero;
            var mantissa = exponentIndex >= 0 ? text[..exponentIndex] : text;
            var dot = mantissa.IndexOf('.', StringComparison.Ordinal);
            if (dot >= 0)
            {
                exponent -= mantissa.Length - dot - 1;
                mantissa = mantissa.Remove(dot, 1);
            }

            result = new ExactNumber(BigInteger.Parse(mantissa, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), exponent);
            return true;
        }

        public static int Compare(ExactNumber left, ExactNumber right)
        {
            if (left.Significand.Sign != right.Significand.Sign || left.Significand.IsZero)
                return left.Significand.Sign.CompareTo(right.Significand.Sign);

            // The significands have at most 200 digits, so the number with the larger exponent is the larger one when the
            // exponents differ more than that. This bounds the power of ten that aligns the other ones.
            var difference = left.Exponent - right.Exponent;
            if (BigInteger.Abs(difference) > 200)
                return difference.Sign * left.Significand.Sign;

            var leftValue = left.Significand * BigInteger.Pow(10, Math.Max(0, (int)difference));
            var rightValue = right.Significand * BigInteger.Pow(10, Math.Max(0, -(int)difference));
            return leftValue.CompareTo(rightValue);
        }

        // The grammar of a JSON number: -?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?
        private static bool IsJsonNumber(string text)
        {
            var i = 0;
            if (text[i] is '-')
            {
                i++;
            }

            if (i >= text.Length || !char.IsAsciiDigit(text[i]))
                return false;

            if (text[i] is '0')
            {
                i++;
            }
            else
            {
                SkipDigits(text, ref i);
            }

            if (i < text.Length && text[i] is '.')
            {
                i++;
                if (!SkipDigits(text, ref i))
                    return false;
            }

            if (i < text.Length && text[i] is 'e' or 'E')
            {
                i++;
                if (i < text.Length && text[i] is '+' or '-')
                {
                    i++;
                }

                if (!SkipDigits(text, ref i))
                    return false;
            }

            return i == text.Length;
        }

        private static bool SkipDigits(string text, ref int index)
        {
            var start = index;
            while (index < text.Length && char.IsAsciiDigit(text[index]))
            {
                index++;
            }

            return index > start;
        }
    }
}
