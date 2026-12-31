using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.Json;
using Meziantou.Framework.Json.Internals;
using Meziantou.Framework.ExternalJsonNavigatorTests;

namespace Meziantou.Framework.JsonPathTests;

public sealed class JsonPathEvaluateTests
{
    [Theory]
    [InlineData("$[*]", "[null,1]", null)]
    [InlineData("$[2,0,2]", "[0,1,2]", "2")]
    [InlineData("$[*].wanted", "[{}, {\"wanted\":42}, {\"wanted\":43}]", "42")]
    [InlineData("$..wanted", "{\"a\":{\"wanted\":1},\"b\":{\"wanted\":2}}", "1")]
    [InlineData("$[1::-1]", "[0,1,2]", "1")]
    [InlineData("$.missing", "{}", null)]
    public void EvaluateValue_PreservesFirstMatch(string query, string json, string? expected)
    {
        var path = JsonPath.Parse(query);
        var node = JsonNode.Parse(json);
        Assert.Equal(expected, path.EvaluateValue(node)?.ToJsonString());
        Assert.Equal(expected, path.EvaluateValue(node, JsonNodeNavigator.Instance)?.ToJsonString());
        using var document = JsonDocument.Parse(json);
        var first = path.Evaluate(document);
        Assert.Equal(first.Count > 0 ? first[0].Value : (JsonElement?)null, path.EvaluateValue(document));
        Assert.Equal(first.Count > 0 ? first[0].Value : (JsonElement?)null, path.EvaluateValue(document.RootElement));
    }

    [Theory]
    [InlineData("$[*].wanted", "[{\"wanted\":1},{}]")]
    [InlineData("$[0,99]", "[1]")]
    [InlineData("$[*].wanted.more", "[{\"wanted\":{\"more\":1}},{}]")]
    public void EvaluateValue_StrictValidatesLaterBranches(string query, string json)
    {
        var path = JsonPath.Parse(query);
        var node = JsonNode.Parse(json);
        Assert.NotNull(path.EvaluateValue(node));
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(node, JsonPathEvaluationMode.Strict));
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(node, JsonNodeNavigator.Instance, JsonPathEvaluationMode.Strict));
        using var document = JsonDocument.Parse(json);
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(document, JsonPathEvaluationMode.Strict));
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(document.RootElement, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void EvaluateValue_PropagatesDemandThroughChildren()
    {
        var navigator = new EvaluationProbeNavigator();
        var node = JsonNode.Parse("[{}, {\"wanted\":42}, {\"wanted\":43}]");
        Assert.Equal(42, JsonPath.Parse("$[*].wanted").EvaluateValue(node, navigator)!.GetValue<int>());
        Assert.Equal(2, navigator.ElementsRead);
    }

    [Theory]
    [InlineData("$", "[1]")]
    [InlineData("$.a.b", "{\"a\":{\"b\":null}}")]
    [InlineData("$.a[-1]['b c']", "{\"a\":[1,{\"b c\":2}]}")]
    [InlineData("$.a[5]", "{\"a\":[1]}")]
    [InlineData("$.a.b", "{\"a\":1}")]
    [InlineData("$[0]", "{\"0\":1}")]
    [InlineData("$[*].a", "[{},{\"a\":1},{\"a\":2}]")]
    [InlineData("$[?@.a > 1].a", "[{},{\"a\":1},{\"a\":2}]")]
    [InlineData("$..b", "{\"a\":[{\"b\":1},{\"b\":2}]}")]
    [InlineData("$..a..b", "{\"a\":[{\"b\":1},{\"b\":2}]}")]
    [InlineData("$[::-1]", "[1,2,3]")]
    [InlineData("$[*]", "[]")]
    public void TryEvaluateFirst_ReturnsTheFirstMatchOfEvaluate(string query, string json)
    {
        var path = JsonPath.Parse(query);
        var node = JsonNode.Parse(json);
        using var document = JsonDocument.Parse(json);
        var expected = path.Evaluate(node).Select(match => (match.Path, match.Value?.ToJsonString())).FirstOrDefault();
        var options = new JsonPathEvaluationOptions { MaximumWork = 1_000 };
        var countingOptions = new JsonPathEvaluationOptions { MaximumResults = 10, MaximumIntermediateResults = 10 };

        Assert.Equal(expected, Check(path.TryEvaluateFirst(node, out var match), match));
        Assert.Equal(expected, Check(path.TryEvaluateFirst(node, options, JsonPathEvaluationMode.Lax, out match), match));
        Assert.Equal(expected, Check(path.TryEvaluateFirst(node, countingOptions, JsonPathEvaluationMode.Lax, out match), match));
        Assert.Equal(expected, CheckElement(path.TryEvaluateFirst(document, out var elementMatch), elementMatch));
        Assert.Equal(expected, CheckElement(path.TryEvaluateFirst(document, options, JsonPathEvaluationMode.Lax, out elementMatch), elementMatch));
        Assert.Equal(expected, CheckElement(path.TryEvaluateFirst(document.RootElement, out elementMatch), elementMatch));
        Assert.Equal(expected, CheckElement(path.TryEvaluateFirst(document.RootElement, options, JsonPathEvaluationMode.Lax, out elementMatch), elementMatch));
        Assert.Equal(expected, CheckElement(path.TryEvaluateFirst(document.RootElement, JsonElementNavigator.Instance, out elementMatch), elementMatch));
        Assert.Equal(expected, CheckElement(path.TryEvaluateFirst(document.RootElement, JsonElementNavigator.Instance, options, JsonPathEvaluationMode.Lax, out elementMatch), elementMatch));

        (string, string?) Check(bool found, JsonPathMatch actual)
        {
            Assert.Equal(expected.Path is not null, found);
            return found ? (actual.Path, actual.Value?.ToJsonString()) : default;
        }

        (string, string?) CheckElement(bool found, JsonPathMatch<JsonElement> actual)
        {
            Assert.Equal(expected.Path is not null, found);
            return found ? (actual.Path, actual.Value.ValueKind is JsonValueKind.Null ? null : JsonNode.Parse(actual.Value.GetRawText())!.ToJsonString()) : default;
        }
    }

    [Fact]
    public void TryEvaluateFirst_StrictModeAndLimits()
    {
        var node = JsonNode.Parse("""[{"a":1},{"a":2},{}]""");
        var path = JsonPath.Parse("$[*].a");
        Assert.True(path.TryEvaluateFirst(node, out var match));
        Assert.Equal("$[0]['a']", match.Path);
        Assert.Throws<JsonPathEvaluationException>(() => path.TryEvaluateFirst(node, JsonPathEvaluationMode.Strict, out _));
        Assert.Throws<JsonPathEvaluationException>(() => path.TryEvaluateFirst(node, new JsonPathEvaluationOptions { MaximumWork = 2 }, JsonPathEvaluationMode.Lax, out _));
        Assert.Throws<ArgumentNullException>(() => path.TryEvaluateFirst(node, options: null!, JsonPathEvaluationMode.Lax, out _));

        Assert.True(JsonPath.Parse("$[0:2].a").TryEvaluateFirst(node, JsonPathEvaluationMode.Strict, out match));
        Assert.Equal("$[0]['a']", match.Path);
    }

    [Fact]
    public void TryEvaluateFirst_StopsAtTheFirstMatch()
    {
        var navigator = new EvaluationProbeNavigator();
        var node = JsonNode.Parse("""[{}, {"wanted":null}, {"wanted":43}]""");
        Assert.True(JsonPath.Parse("$[*].wanted").TryEvaluateFirst(node, navigator, out var match));
        Assert.Null(match.Value);
        Assert.Equal("$[1]['wanted']", match.Path);
        Assert.Equal(2, navigator.ElementsRead);
    }

    [Fact]
    public void DocumentationExample_TryEvaluateFirst()
    {
        #region JsonPath_TryEvaluateFirst
        var document = JsonNode.Parse("""{"users":[{"name":"Alice"},{"name":"Bob","email":null}]}""");

        // Stops at the first match, and returns its path
        if (JsonPath.Parse("$.users[*].email").TryEvaluateFirst(document, out var match))
        {
            Assert.Equal("$['users'][1]['email']", match.Path);

            // There is a match, whose value is JSON null
            Assert.Null(match.Value);
        }

        Assert.False(JsonPath.Parse("$.users[*].phone").TryEvaluateFirst(document, out _));
        #endregion
        Assert.NotNull(match.Path);
    }

    [Theory]
    [InlineData("$")]
    [InlineData("$[?@]")]
    public void Evaluate_NullJsonDocumentIsJsonNull(string query)
    {
        JsonDocument? document = null;
        var path = JsonPath.Parse(query);
        var options = new JsonPathEvaluationOptions { MaximumWork = 100 };
        var expectedCount = query is "$" ? 1 : 0;
        Assert.HasCount(expectedCount, path.Evaluate(document));
        Assert.All(path.Evaluate(document), match => Assert.Equal("null", match.Value.GetRawText()));
        Assert.All(path.Evaluate(document, options), match => Assert.Equal("null", match.Value.GetRawText()));
        Assert.Equal(expectedCount is 1 ? "null" : null, path.EvaluateValue(document)?.GetRawText());
        Assert.Equal(expectedCount is 1 ? "null" : null, path.EvaluateValue(document, options)?.GetRawText());
        Assert.Equal(expectedCount is 1, path.TryEvaluateFirst(document, out _));
    }

    [Theory]
    [InlineData("$..[?@.k && {0}]", 60, 62)]
    [InlineData("$..[?{0} && @.k]", 60, 62)]
    [InlineData("$..[?!{0}]", 40, 200)]
    [InlineData("$..[?count({0}) > 0]", 30, 200)]
    public void Evaluate_NestedAbsoluteQueriesDoNotOverflowTheStack(string filter, int nesting, int documentDepth)
    {
        var query = "$..[?@.k]";
        for (var i = 1; i < nesting; i++)
        {
            query = filter.Replace("{0}", query, StringComparison.Ordinal);
        }

        // "k" only exists at the deepest level, so each query descends fully before the next one starts
        var json = string.Concat(Enumerable.Repeat("{\"a\":", documentDepth)) + "{\"x\":{\"k\":1}}" + new string('}', documentDepth);
        var documentOptions = new JsonDocumentOptions { MaxDepth = 1000 };
        var path = JsonPath.Parse(query);
        using var document = JsonDocument.Parse(json, documentOptions);
        var node = JsonNode.Parse(json, documentOptions: documentOptions);

        // The work is limited because a few of these queries take an exponential time when the stack is large enough
        var options = new JsonPathEvaluationOptions { MaximumWork = 5_000_000 };
        var thread = new Thread(() =>
        {
            EvaluateOrThrow(() => path.Evaluate(document, options));
            EvaluateOrThrow(() => path.Evaluate(node, options));
            EvaluateOrThrow(() => _ = path.EvaluateStream(new MemoryStream(Encoding.UTF8.GetBytes(json)), new JsonReaderOptions { MaxDepth = 1000 }, options).ToList());
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();

        static void EvaluateOrThrow(Action action)
        {
            try
            {
                action();
            }
            catch (JsonPathEvaluationException)
            {
            }
        }
    }

    [Theory]
    [InlineData("$.role")]
    [InlineData("$.*")]
    [InlineData("$..role")]
    [InlineData("$[?@ == 'admin']")]
    [InlineData("$..[?@ == 'admin']")]
    [InlineData("$[?$.role]")]
    public void Evaluate_DuplicateNames(string query)
    {
        const string Json = """{"role":"user","\u0072ole":"admin"}""";
        var path = JsonPath.Parse(query);
        var nodeException = Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(JsonNode.Parse(Json)));
        Assert.IsType<ArgumentException>(nodeException.InnerException);
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(JsonNode.Parse(Json)));
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateStream(new MemoryStream(Encoding.UTF8.GetBytes(Json))).ToList());
        Assert.Throws<JsonPathEvaluationException>(() =>
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(Json));
            return path.Evaluate(ref reader);
        });

        // A lookup in a JsonElement returns the last member, and an enumeration returns all of them
        using var document = JsonDocument.Parse(Json);
        Assert.Equal("admin", path.Evaluate(document)[^1].Value.GetString());
    }

    [Fact]
    public void Evaluate_DuplicateNames_ModifiersThrow()
    {
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$.a").Set(JsonNode.Parse("""{"a":1,"a":2}"""), 3));
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$.a.b").Set(JsonNode.Parse("""{"a":1,"a":2}"""), 3));
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$.a").Add(JsonNode.Parse("""{"a":1,"a":2}"""), 3));
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$.a").Remove(JsonNode.Parse("""{"a":1,"a":2}""")));
    }

    [Fact]
    public void EvaluateStream_DuplicateNames_OnlyInTheSameObject()
    {
        // The same names in other objects, and the duplicates that the query does not select, are accepted
        const string Json = """[{"a":1,"b":2,"b":3},{"a":4,"c":{"a":5}},{"a":6}]""";
        Assert.Equal(["1", "4", "6"], JsonPath.Parse("$[*].a").EvaluateStream(new MemoryStream(Encoding.UTF8.GetBytes(Json))).Select(match => match.Value!.ToJsonString()));
    }

    [Fact]
    public void EvaluateStream_DepthLimitIsTheOneOfEvaluate()
    {
        const int Depth = 300;
        var json = string.Concat(Enumerable.Repeat("{\"a\":", Depth)) + "[1]" + new string('}', Depth);
        var bytes = Encoding.UTF8.GetBytes(json);
        var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 1000 });
        var readerOptions = new JsonReaderOptions { MaxDepth = 1000 };

        // A path to a deep value has no limit
        var path = JsonPath.Parse("$" + string.Concat(Enumerable.Repeat(".a", Depth)) + "[?$.a]");
        Assert.Single(path.Evaluate(node));
        Assert.Single(path.EvaluateStream(new MemoryStream(bytes), readerOptions));

        // A descendant segment has one, from the value it starts from
        var descendantPath = JsonPath.Parse("$..[?$.a]");
        Assert.Throws<JsonPathEvaluationException>(() => descendantPath.Evaluate(node));
        Assert.Throws<JsonPathEvaluationException>(() => descendantPath.EvaluateStream(new MemoryStream(bytes), readerOptions).Count());

        var lateDescendantPath = JsonPath.Parse("$" + string.Concat(Enumerable.Repeat(".a", 100)) + "..[?$.a]");
        Assert.HasCount(lateDescendantPath.Evaluate(node).Count, lateDescendantPath.EvaluateStream(new MemoryStream(bytes), readerOptions));
    }

    [Theory]
    [InlineData("$.a", "{\"blob\":\"{0}\",\"a\":1}", "1")]
    [InlineData("$.a", "{\"{0}\":2   ,\"a\":1}", "1")]
    [InlineData("$.a", "{\"b\":[\"{0}\"],\"a\":[\"\\\\\",\"\\\"\"]}", "[\"\\\\\",\"\\u0022\"]")]
    [InlineData("$.a.b", "{\"a\":{\"c\":\"{0}\",\"b\":\"\\\\\"}}", "\"\\\\\"")]
    [InlineData("$[-1]", "[\"{0}\",2]", "2")]
    [InlineData("$[?@ == 2]", "[\"{0}\",2]", "2")]
    public void EvaluateStream_LongStringsReadInSmallChunks(string query, string jsonFormat, string expected)
    {
        // Reading the string again from its start after each one-byte read would take hours
        var json = Encoding.UTF8.GetBytes(jsonFormat.Replace("{0}", string.Concat(Enumerable.Repeat(@"xxxxxxx\\\""", 200_000)), StringComparison.Ordinal));
        using var stream = OneByteStream.Create(json);
        Assert.Equal(expected, Assert.Single(JsonPath.Parse(query).EvaluateStream(stream)).Value!.ToJsonString());
    }

    [Fact]
    public void EvaluateStream_LongNumbersAndSpacesReadInSmallChunks()
    {
        var json = Encoding.UTF8.GetBytes("[" + new string('1', 1_000_000) + "," + new string(' ', 1_000_000) + "2]");
        using var stream = OneByteStream.Create(json);
        Assert.Equal("2", Assert.Single(JsonPath.Parse("$[1]").EvaluateStream(stream)).Value!.ToJsonString());
    }

    [Fact]
    public void EvaluateStream_ReportsAnInvalidStringBeforeItsEnd()
    {
        using var stream = new ChunkStream(["[\"a", "b\nc"]);
        Assert.ThrowsAny<JsonException>(() => JsonPath.Parse("$[*]").EvaluateStream(stream).ToList());
    }

    [Theory]
    [InlineData("$[-1]", "[1,{\"a\":2}]]", "{\"a\":2}")]
    [InlineData("$", "1 2", "1")]
    [InlineData("$.a", "{\"a\":1}}", "1")]
    public void EvaluateStream_ReturnsTheMatchesBeforeInvalidTrailingData(string query, string json, string expected)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        using var smallReads = OneByteStream.Create(bytes);
        foreach (var stream in new Stream[] { new MemoryStream(bytes), smallReads })
        {
            using var enumerator = JsonPath.Parse(query).EvaluateStream(stream).GetEnumerator();
            Assert.True(enumerator.MoveNext());
            Assert.Equal(expected, enumerator.Current.Value!.ToJsonString());
            Assert.ThrowsAny<JsonException>(() => enumerator.MoveNext());
        }
    }

    [Fact]
    public async Task EvaluationOptions_Streaming()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('[', 60) + new string(']', 60));
        var path = JsonPath.Parse("$..*..*..*..*..*");
        Test(new JsonPathEvaluationOptions { MaximumResults = 1000 });
        Test(new JsonPathEvaluationOptions { MaximumWork = 10_000 });
        await Assert.ThrowsAsync<JsonPathEvaluationException>(async () =>
        {
            await foreach (var match in path.EvaluateStreamAsync(new MemoryStream(bytes), default, new JsonPathEvaluationOptions { MaximumResults = 1000 }))
            {
                _ = match;
            }
        });

        // The options are checked before the enumeration
        var invalidOptions = new JsonPathEvaluationOptions { MaximumWork = -1 };
        Assert.Throws<ArgumentOutOfRangeException>(() => path.EvaluateStream(new MemoryStream(bytes), default, invalidOptions));
        Assert.Throws<ArgumentOutOfRangeException>(() => path.EvaluateStreamAsync(new MemoryStream(bytes), default, invalidOptions));

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        Assert.ThrowsAny<OperationCanceledException>(() => path.EvaluateStream(new MemoryStream(bytes), default, new JsonPathEvaluationOptions { CancellationToken = cts.Token }).Count());

        // The matches found before a limit is exceeded are returned, and a limit that is reached is not exceeded
        var elements = JsonPath.Parse("$[*]");
        using (var enumerator = elements.EvaluateStream(new MemoryStream("[1,2]"u8.ToArray()), default, new JsonPathEvaluationOptions { MaximumResults = 1 }).GetEnumerator())
        {
            Assert.True(enumerator.MoveNext());
            Assert.Throws<JsonPathEvaluationException>(() => enumerator.MoveNext());
        }

        Assert.HasCount(2, elements.EvaluateStream(new MemoryStream("[1,2]"u8.ToArray()), default, new JsonPathEvaluationOptions { MaximumResults = 2, MaximumWork = 1000 }));

        void Test(JsonPathEvaluationOptions options)
        {
            Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateStream(new MemoryStream(bytes), default, options).ToList());
            Assert.Throws<JsonPathEvaluationException>(() =>
            {
                var reader = new Utf8JsonReader(bytes);
                return path.Evaluate(ref reader, options);
            });
        }
    }

    [Theory]
    [InlineData("$[*]", 1)]
    [InlineData("$[*][0]", 1)]
    [InlineData("$[*].a", 0)]
    [InlineData("$[0]", 0)]
    public void EvaluationOptions_ModifiersChangeNothingWhenALimitIsExceeded(string query, int maximumResults)
    {
        const string Json = """[[1],[2],[3]]""";
        var path = JsonPath.Parse(query);
        var root = JsonNode.Parse(Json);
        var resultOptions = new JsonPathEvaluationOptions { MaximumResults = maximumResults };
        var workOptions = new JsonPathEvaluationOptions { MaximumWork = 1 };
        if (query is not "$[*].a")
        {
            Assert.Throws<JsonPathEvaluationException>(() => path.Set(root, 0, resultOptions));
            Assert.Throws<JsonPathEvaluationException>(() => path.Add(root, 0, resultOptions));
            Assert.Throws<JsonPathEvaluationException>(() => path.Remove(root, resultOptions));
        }

        Assert.Throws<JsonPathEvaluationException>(() => path.Set(root, 0, workOptions));
        Assert.Throws<JsonPathEvaluationException>(() => path.Add(root, 0, workOptions));
        Assert.Throws<JsonPathEvaluationException>(() => path.Remove(root, workOptions));
        Assert.Equal(Json, root!.ToJsonString());
        Assert.Throws<ArgumentNullException>(() => path.Remove(root, options: null!));

        var largeOptions = new JsonPathEvaluationOptions { MaximumResults = 10, MaximumWork = 10_000 };
        var expected = JsonNode.Parse(Json);
        Assert.Equal(path.Set(expected, 0), path.Set(root, 0, largeOptions));
        Assert.Equal(path.Add(expected, 0), path.Add(root, 0, largeOptions));
        Assert.Equal(path.Remove(expected), path.Remove(root, largeOptions));
        Assert.Equal(expected!.ToJsonString(), root.ToJsonString());
    }

    [Theory]
    [InlineData("$.a.b", """{"a":{"b":1}}""")]
    [InlineData("$.a.b", "{}")]
    [InlineData("$[0][0]", "[[1]]")]
    [InlineData("$[*].a", """[{"a":1},{}]""")]
    [InlineData("$[*][0]", "[[1],[2]]")]
    public void Set_ChangesNothingWhenTheIntermediateLimitIsExceeded(string query, string json)
    {
        var path = JsonPath.Parse(query);
        var root = JsonNode.Parse(json);
        var exception = Assert.Throws<JsonPathEvaluationException>(() => path.Set(root, 0, new JsonPathEvaluationOptions { MaximumIntermediateResults = 0 }));
        Assert.Equal("The maximum intermediate result count was exceeded.", exception.Message);
        Assert.Equal(json, root!.ToJsonString());
        Assert.True(path.Set(root, 0, new JsonPathEvaluationOptions { MaximumIntermediateResults = 2 }) > 0);
    }

    [Theory]
    [InlineData("$[3]", "[1]")]
    [InlineData("$.a", "[1]")]
    [InlineData("$.a.b", """{"a":1}""")]
    [InlineData("$.a[0]", "{}")]
    [InlineData("$[*].a", "[1,2]")]
    [InlineData("$[?@ == 3]", "[1,2]")]
    public void Set_NothingToSetDoesNotExceedTheResultLimit(string query, string json)
    {
        var root = JsonNode.Parse(json);
        Assert.Equal(0, JsonPath.Parse(query).Set(root, 0, new JsonPathEvaluationOptions { MaximumResults = 0 }));
        Assert.Equal(json, root!.ToJsonString());
    }

    [Theory]
    [InlineData("$.a", "{}", 0)]
    [InlineData("$.a.b", "{}", 0)]
    [InlineData("$[*].a", """[1,{"a":1},{}]""", 1)]
    [InlineData("$[1,1].a", """[1,{"a":1},{}]""", 1)]
    public void Set_CountsTheLocationsAsResults(string query, string json, int maximumResults)
    {
        var path = JsonPath.Parse(query);
        var root = JsonNode.Parse(json);
        Assert.Throws<JsonPathEvaluationException>(() => path.Set(root, 0, new JsonPathEvaluationOptions { MaximumResults = maximumResults }));
        Assert.Equal(json, root!.ToJsonString());
        Assert.True(path.Set(root, 0, new JsonPathEvaluationOptions { MaximumResults = maximumResults + 1 }) > 0);
    }

    [Theory]
    [InlineData("$[-2:]", "[1,2]", 1, "1")]
    [InlineData("$[-3:]", "[1,2,3]", 2, "1,2")]
    [InlineData("$[0,0]", "[1]", 1, "1")]
    [InlineData("$[?@ == $[0]]", "[1,1]", 1, "1")]
    [InlineData("$[-2:].*", """[{"a":1},{"b":2,"b":3}]""", null, "1")]
    public async Task EvaluateStream_ReturnsTheMatchesOfAParsedValueBeforeTheError(string query, string json, int? maximumResults, string expected)
    {
        var path = JsonPath.Parse(query);
        var options = new JsonPathEvaluationOptions { MaximumResults = maximumResults };
        var bytes = Encoding.UTF8.GetBytes(json);
        var values = new List<string>();
        Assert.Throws<JsonPathEvaluationException>(() =>
        {
            foreach (var match in path.EvaluateStream(new MemoryStream(bytes), default, options))
            {
                values.Add(match.Value!.ToJsonString());
            }
        });
        Assert.Equal(expected, string.Join(',', values));

        values.Clear();
        await Assert.ThrowsAsync<JsonPathEvaluationException>(async () =>
        {
            await foreach (var match in path.EvaluateStreamAsync(new MemoryStream(bytes), default, options))
            {
                values.Add(match.Value!.ToJsonString());
            }
        });
        Assert.Equal(expected, string.Join(',', values));
    }

    [Theory]
    [InlineData("$.a", "{\"blob\":\"", "x")]
    [InlineData("$[-1]", "[1", ",1")]
    [InlineData("$", "1", " ")]
    public async Task EvaluateStream_CancellationStopsTheReads(string query, string start, string next)
    {
        var path = JsonPath.Parse(query);
        using (var cts = new CancellationTokenSource())
        using (var stream = new CancelingStream(start, next, cts))
        {
            Assert.ThrowsAny<OperationCanceledException>(() => path.EvaluateStream(stream, default, new JsonPathEvaluationOptions { CancellationToken = cts.Token }).Count());
            Assert.Equal(CancelingStream.ReadsBeforeCancellation, stream.ReadCount);
        }

        using (var cts = new CancellationTokenSource())
        using (var stream = new CancelingStream(start, next, cts))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var match in path.EvaluateStreamAsync(stream, default, new JsonPathEvaluationOptions { CancellationToken = cts.Token }))
                {
                    _ = match;
                }
            });
            Assert.Equal(CancelingStream.ReadsBeforeCancellation, stream.ReadCount);
        }
    }

    [Theory]
    [InlineData("a{2147483648")]
    [InlineData("a{2147483648}(")]
    [InlineData("a{99999999999,5}")]
    [InlineData("a{99999999999,99999999998}")]
    [InlineData("a{0099999999999,99999999998}")]
    public void Evaluate_Function_Match_InvalidPatternBeyondALimit(string pattern)
    {
        AssertInvalidPattern(pattern);
    }

    [Fact]
    public void Evaluate_Function_Match_InvalidPatternWithDeepGroups()
    {
        AssertInvalidPattern(new string('(', 100));
        AssertInvalidPattern(new string('(', 100) + new string(')', 101));
        AssertInvalidPattern(new string('(', 60_000));
    }

    private static void AssertInvalidPattern(string pattern)
    {
        foreach (var function in new[] { "match", "search" })
        {
            var query = $"$[?{function}(@, '{pattern}')]";
            Assert.Empty(JsonPath.Parse(query).Evaluate(new JsonArray { "a" }));
            Assert.False(JsonPath.TryParse(query, new JsonPathParseOptions { ValidatePatterns = true }, out _));
        }
    }

    [Theory]
    [InlineData("a{99999999998,99999999999}")]
    [InlineData("a{2147483648,}")]
    [InlineData("a{2147483648}")]
    public void Evaluate_Function_Match_ValidPatternBeyondALimit(string pattern)
    {
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse($"$[?match(@, '{pattern}')]").Evaluate(new JsonArray { "a" }));
    }

    [Theory]
    [InlineData("a{002}", "aa")]
    [InlineData("a{0,002}", "aa")]
    [InlineData("a{000}", "")]
    [InlineData("((a|b)+|c){2}d", "abcd")]
    public void Evaluate_Function_Match_QuantifiersAndGroups(string pattern, string value)
    {
        Assert.Single(JsonPath.Parse($"$[?match(@, '{pattern}')]").Evaluate(new JsonArray { value }));
    }

    /// <summary>Data that never ends, one small part per read. A read cancels the evaluation.</summary>
    private sealed class CancelingStream(string start, string next, CancellationTokenSource cancellation) : MemoryStream
    {
        public const int ReadsBeforeCancellation = 5;

        public int ReadCount { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ReadCount++;
            if (ReadCount == ReadsBeforeCancellation)
            {
                cancellation.Cancel();
            }

            // A bound, so that the test fails instead of never ending
            return ReadCount > 1000 ? 0 : Encoding.UTF8.GetBytes(ReadCount is 1 ? start : next, buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(Read(buffer.Span));
    }

    [Theory]
    [InlineData("$[::2]")]
    [InlineData("$[1::2]")]
    [InlineData("$[:50]")]
    [InlineData("$[-3:]")]
    [InlineData("$[*]")]
    [InlineData("$[7,3,3,99]")]
    [InlineData("$[?@.keep == false]")]
    public void Remove_KeepsTheOrderOfTheOtherValues(string query)
    {
        var path = JsonPath.Parse(query);
        var values = Enumerable.Range(0, 100).Select(index => $$"""{"id":{{index}},"keep":{{(index % 7 is 0 ? "true" : "false")}}}""").ToArray();
        var array = JsonNode.Parse("[" + string.Join(',', values) + "]")!.AsArray();
        var removed = path.Evaluate(array).Select(match => match.Value!.ToJsonString()).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(removed.Count, path.Remove(array));
        Assert.Equal(values.Where(value => !removed.Contains(value)), array.Select(value => value!.ToJsonString()));
        Assert.All(array, value => Assert.Same(array, value!.Parent));
    }

    [Theory]
    [InlineData("$.*")]
    [InlineData("$[?@.keep == false]")]
    [InlineData("$[?@.keep == true]")]
    [InlineData("$['m99','m0','m50']")]
    public void Remove_KeepsTheOrderOfTheOtherMembers(string query)
    {
        var path = JsonPath.Parse(query);
        var root = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        for (var i = 0; i < 100; i++)
        {
            root.Add("m" + i.ToString(CultureInfo.InvariantCulture), new JsonObject { ["keep"] = i % 7 is 0 });
        }

        var names = root.Select(property => property.Key).ToArray();
        var removed = path.Evaluate(root).Select(match => match.Value!.GetPropertyName()).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(removed.Count, path.Remove(root));
        Assert.Equal(names.Where(name => !removed.Contains(name)), root.Select(property => property.Key));
        Assert.All(root, property => Assert.Same(root, property.Value!.Parent));
        Assert.Equal(root.Count > 0 && root.ContainsKey("m7"), root.ContainsKey("M7"));
    }

    [Theory]
    [InlineData("1e-{0}", "0", 1)]
    [InlineData("-1e-{0}", "0", -1)]
    [InlineData("1e{0}", "1e-{0}", 1)]
    [InlineData("10e{0}", "1e{0}", 1)]
    [InlineData("0.1e{0}", "1e{0}", -1)]
    [InlineData("100e{0}", "0.1e3{0}", -1)]
    [InlineData("1e000{0}", "1e{0}", 0)]
    [InlineData("1.0e+{0}", "1e{0}", 0)]
    [InlineData("-10e{0}", "-1e{0}", -1)]
    [InlineData("1e-{0}0", "1e-{0}", -1)]
    public void Evaluate_NumbersWithLongExponents(string left, string right, int expected)
    {
        var exponent = new string('9', 500_000);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(JsonNumberComparer.TryCompare(ToUtf8(left), ToUtf8(right), out var result));
        Assert.Equal(expected, result);
        Assert.True(JsonNumberComparer.TryCompare(ToUtf8(right), ToUtf8(left), out result));
        Assert.Equal(-expected, result);
        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;
        Assert.True(allocatedBytes < 50_000_000, $"{allocatedBytes} bytes allocated");

        byte[] ToUtf8(string format) => Encoding.UTF8.GetBytes(format.Replace("{0}", exponent, StringComparison.Ordinal));
    }

    [Theory]
    // The difference of the exponents is compensated by the position of the first digit
    [InlineData("10e999999999999999999", "1e1000000000000000000", 0)]
    [InlineData("0.01e1000000000000000001", "1e999999999999999999", 0)]
    [InlineData("0.01e1000000000000000001", "1.1e999999999999999999", -1)]
    [InlineData("100e-1000000000000000000", "1e-999999999999999998", 0)]
    [InlineData("100e-1", "1e1", 0)]
    [InlineData("0.001e2", "1e-1", 0)]
    [InlineData("1000e-2", "9.99", 1)]
    public void CompareNumbers_ExponentsThatAreClose(string left, string right, int expected)
    {
        Assert.True(JsonNumberComparer.TryCompare(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right), out var result));
        Assert.Equal(expected, result);
        Assert.True(JsonNumberComparer.TryCompare(Encoding.UTF8.GetBytes(right), Encoding.UTF8.GetBytes(left), out result));
        Assert.Equal(-expected, result);
    }

    [Fact]
    public void MaximumWork_CountsTheLengthOfNumbers()
    {
        using var document = JsonDocument.Parse("[{\"price\":1e-" + new string('9', 400_000) + "}]");
        var path = JsonPath.Parse("$[?@.price > 0]");
        Assert.Single(path.Evaluate(document));
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(document, new JsonPathEvaluationOptions { MaximumWork = 1000 }));
    }

    [Fact]
    public void Evaluate_RootSingularQueriesInComparisonsAreEvaluatedOnce()
    {
        var json = "{\"items\":[" + string.Join(',', Enumerable.Range(0, 1000).Select(id => $$"""{"id":{{id}}}""")) + "]}";
        using var document = JsonDocument.Parse(json);
        var options = new JsonPathEvaluationOptions { MaximumWork = 20_000 };
        Assert.Equal("$['items'][999]", Assert.Single(JsonPath.Parse("$.items[?@.id == $.items[-1].id]").Evaluate(document, options)).Path);
        Assert.HasCount(1000, JsonPath.Parse("$.items[?@.id != $.items[-1].missing]").Evaluate(document, options));

        // A value is equal to itself without being compared in full
        Assert.HasCount(1000, JsonPath.Parse("$.items[?$ == $]").Evaluate(document, options));
        Assert.HasCount(1000, JsonPath.Parse("$.items[?$ == $]").Evaluate(JsonNode.Parse(json), options));
    }

    [Theory]
    [InlineData("$[*]")]
    [InlineData("$[?@ != 3]")]
    [InlineData("$..*")]
    [InlineData("$..[1:]")]
    [InlineData("$[1:]")]
    [InlineData("$[1:9:3]")]
    [InlineData("$[::-1]")]
    [InlineData("$[8:2:-2]")]
    [InlineData("$[?@ == $[2]]")]
    [InlineData("$[?length(@) == 2]")]
    [InlineData("$[?count(@.*) == 2]")]
    [InlineData("$[?@[?@ == 1]]")]
    public void Evaluate_JsonElement_WalksLikeJsonNode(string query)
    {
        const string Json = """[0,{"a":1,"b":[1,2]},[1,[2,{"c":3}]],3,[],{},"ab",[1,[2,{"c":3}]],null,{"b":1,"a":1}]""";
        var path = JsonPath.Parse(query);
        using var document = JsonDocument.Parse(Json);
        var node = JsonNode.Parse(Json);
        var expected = path.Evaluate(node).Select(match => (match.Path, match.Value?.ToJsonString() ?? "null")).ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, path.Evaluate(document).Select(match => (match.Path, match.Value.GetRawText())));
        Assert.Equal(expected, path.Evaluate(document, new JsonPathEvaluationOptions { MaximumWork = 10_000 }).Select(match => (match.Path, match.Value.GetRawText())));
        Assert.Equal(expected[0].Item2, path.EvaluateValue(document)?.GetRawText());
    }

    [Theory]
    [InlineData("""{"Name":1}""", "$.name", 0)]
    [InlineData("""{"Name":1}""", "$.Name", 1)]
    [InlineData("""{"Name":1}""", "$[?$ == $]", 1)]
    public void Evaluate_CaseInsensitiveObject(string json, string query, int count)
    {
        var node = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        Assert.HasCount(count, JsonPath.Parse(query).Evaluate(node));
    }

    [Theory]
    [InlineData(@"$[?match(@.code, '\\d+')]", "'\\d' is not an I-Regexp escape")]
    [InlineData(@"$[?search(@.code, 'a\\p{Xx}')]", "'Xx' is not a Unicode category")]
    [InlineData(@"$[?@.a && !match(@.code, '[a')]", "position 2")]
    [InlineData(@"$.a[?length(@.b[?match(@, '(')]) == 1]", null)]
    [InlineData(@"$[?count(@[?match(@, '(')]) == 1]", "position 1")]
    [InlineData(@"$[?match(@, 'a{1000000}')]", "too large")]
    public void Parse_ValidatePatterns(string expression, string? expectedMessage)
    {
        var options = new JsonPathParseOptions { ValidatePatterns = true };
        var exception = Assert.Throws<FormatException>(() => JsonPath.Parse(expression, options));
        Assert.Throws<FormatException>(() => JsonPath.Parse(expression.AsSpan(), options));
        Assert.False(JsonPath.TryParse(expression, options, out _));
        Assert.False(JsonPath.TryParse(expression.AsSpan(), options, out _));
        if (expectedMessage is not null)
        {
            Assert.Contains(expectedMessage, exception.Message);
            Assert.Contains("The pattern of function", exception.Message);

            // The default does not change: the query is valid for RFC 9535
            Assert.NotNull(JsonPath.Parse(expression));
            Assert.NotNull(JsonPath.Parse(expression, new JsonPathParseOptions()));
        }
    }

    [Fact]
    public void Parse_ValidatePatterns_AcceptsOtherQueries()
    {
        var options = new JsonPathParseOptions { ValidatePatterns = true, Functions = CreateTestFunctions() };
        Assert.Single(JsonPath.Parse("$[?match(@, '[0-9]+')]", options).Evaluate(JsonNode.Parse("""["12","a"]""")));

        // The patterns that are not in the query, and the arguments that are not patterns, are not checked
        Assert.Empty(JsonPath.Parse("$[?match(@, $[0])]", options).Evaluate(JsonNode.Parse("""["(","a"]""")));
        Assert.NotNull(JsonPath.Parse("$[?match('(', @) || match(@, 1) || identity('(') == 1]", options));
        Assert.False(JsonPath.TryParse((string?)null, options, out _));
        Assert.Throws<ArgumentNullException>(() => options.Functions = null!);
    }

    [Fact]
    public void DocumentationExample_ValidatePatterns()
    {
        #region JsonPath_ValidatePatterns
        // \d is not part of I-Regexp: the query is valid, but its filter selects nothing
        var expression = @"$[?match(@.code, '\\d+')]";
        Assert.Empty(JsonPath.Parse(expression).Evaluate(JsonNode.Parse("""[{"code":"12"}]""")));

        // With ValidatePatterns, Parse reports the pattern
        var options = new JsonPathParseOptions { ValidatePatterns = true };
        var exception = Assert.Throws<FormatException>(() => JsonPath.Parse(expression, options));
        Assert.Equal(@"The pattern of function 'match' at position 17 cannot be used. The I-Regexp is not valid at position 2: '\d' is not an I-Regexp escape.", exception.Message);
        #endregion
    }

    [Fact]
    public void EvaluateValue_AllocationDoesNotScaleWithFinalMatches()
    {
        var root = new JsonArray();
        for (var i = 0; i < 10_000; i++)
            root.Add(i);

        var path = JsonPath.Parse("$[*]");
        for (var i = 0; i < 10; i++)
            _ = path.EvaluateValue(root);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var first = path.EvaluateValue(root);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, first!.GetValue<int>());
        Assert.InRange(allocated, 0, 4_096);
        using var document = JsonDocument.Parse(root.ToJsonString());
        _ = path.EvaluateValue(document);
        before = GC.GetAllocatedBytesForCurrentThread();
        var element = path.EvaluateValue(document);
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, element!.Value.GetInt32());
        Assert.InRange(allocated, 0, 4_096);
    }

    [Fact]
    public void Count_RootInvariantAllocationIsLinear()
    {
        var root = new JsonArray();
        for (var i = 0; i < 1_000; i++)
            root.Add(i);

        var path = JsonPath.Parse("$[?count($[*]) > 0]");
        _ = path.Evaluate(root);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var matches = path.Evaluate(root);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.HasCount(1_000, matches);
        Assert.InRange(allocated, 0, 1_000_000);
    }

    [Fact]
    public void EvaluationOptions_Documentation()
    {
        #region JsonPath_EvaluationOptions
        using var cancellation = new CancellationTokenSource();
        var options = new JsonPathEvaluationOptions
        {
            CancellationToken = cancellation.Token,
            MaximumWork = 10_000,
            MaximumResults = 2,
            MaximumIntermediateResults = 100,
        };
        var path = JsonPath.Parse("$[*]");
        using var document = JsonDocument.Parse("[1,2]");
        Assert.HasCount(2, document.Evaluate(path, options));
        using var larger = JsonDocument.Parse("[1,2,3]");
        Assert.Throws<JsonPathEvaluationException>(() => larger.Evaluate(path, options));
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => document.Evaluate(path, options));
        #endregion
    }

    [Fact]
    public void EvaluationOptions_PreCanceledAllSurfaces()
    {
        var options = new JsonPathEvaluationOptions { CancellationToken = new CancellationToken(canceled: true) };
        var path = JsonPath.Parse("$");
        var node = JsonNode.Parse("null");
        using var document = JsonDocument.Parse("null");
        Assert.Throws<OperationCanceledException>(() => path.Evaluate(node, options));
        Assert.Throws<OperationCanceledException>(() => path.Evaluate(document, options));
        Assert.Throws<OperationCanceledException>(() => path.Evaluate(document.RootElement, options));
        Assert.Throws<OperationCanceledException>(() => path.Evaluate(node, JsonNodeNavigator.Instance, options));
        Assert.Throws<OperationCanceledException>(() => node.EvaluateValue(path, options));
        Assert.Throws<OperationCanceledException>(() => document.EvaluateValue(path, options));
        Assert.Throws<OperationCanceledException>(() => document.RootElement.EvaluateValue(path, options));
        Assert.Throws<OperationCanceledException>(() => path.EvaluateValue(node, JsonNodeNavigator.Instance, options));
    }

    [Fact]
    public void EvaluationOptions_CancellationDuringTraversal()
    {
        using var cancellation = new CancellationTokenSource();
        var navigator = new EvaluationProbeNavigator { OnElement = cancellation.Cancel };
        var node = JsonNode.Parse("[1,2,3]");
        var exception = Assert.Throws<OperationCanceledException>(() => JsonPath.Parse("$[*]").Evaluate(node, navigator,
            new JsonPathEvaluationOptions { CancellationToken = cancellation.Token }));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(1, navigator.ElementsRead);
    }

    [Fact]
    public void EvaluationOptions_CancellationReturnsRentedBuffer()
    {
        using var cancellation = new CancellationTokenSource();
        var navigator = new EvaluationProbeNavigator { Copy = true, OnCopy = cancellation.Cancel };
        var root = JsonNode.Parse("[1,2,3]");
        Assert.Throws<OperationCanceledException>(() => JsonPath.Parse("$[*]").Evaluate(root, navigator,
            new JsonPathEvaluationOptions { CancellationToken = cancellation.Token }));
        Assert.NotNull(navigator.CopiedBuffer);
        Assert.Null(navigator.CopiedBuffer[0]);
        Assert.HasCount(3, JsonPath.Parse("$[*]").Evaluate(root, navigator));
    }

    [Fact]
    public void EvaluateValue_LongPathsUseBoundedStack()
    {
        var root = JsonNode.Parse("1");
        for (var i = 0; i < 100; i++)
            root = new JsonObject { ["a"] = root };

        var path = JsonPath.Parse("$" + string.Concat(Enumerable.Repeat(".a", 100)));
        Assert.Equal(1, path.EvaluateValue(root)!.GetValue<int>());
    }

    [Theory]
    [InlineData("$[*]", 2, true)]
    [InlineData("$[0,0,0]", 2, false)]
    [InlineData("$", 0, false)]
    public void EvaluationOptions_FinalCount(string query, int maximum, bool succeeds)
    {
        var path = JsonPath.Parse(query);
        var root = JsonNode.Parse("[1,2]");
        var options = new JsonPathEvaluationOptions { MaximumResults = maximum };
        if (succeeds)
        {
            Assert.HasCount(maximum, path.Evaluate(root, options));
            Assert.Equal(1, path.EvaluateValue(root, options)!.GetValue<int>());
        }
        else
        {
            Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(root, options));
            Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(root, options));
        }
    }

    [Theory]
    [InlineData("$[*].wanted")]
    [InlineData("$[?count($[*]) > 0]")]
    [InlineData("$[?count($) > 0]")]
    [InlineData("$[?@.wanted]")]
    [InlineData("$[?count(@.wanted) == 1]")]
    [InlineData("$[?value(@.wanted) == 1]")]
    [InlineData("$[?length($[0]) == 1]")]
    public void EvaluationOptions_IntermediateLimits(string query)
    {
        var path = JsonPath.Parse(query);
        var root = JsonNode.Parse("[{\"wanted\":1},{\"wanted\":2}]");
        var options = new JsonPathEvaluationOptions { MaximumIntermediateResults = 0 };
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(root, options));
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(root, options));
    }

    [Theory]
    [InlineData("$..*")]
    [InlineData("$[?count($[*]) > 0]")]
    [InlineData("$[?@.a == @.b]")]
    public void EvaluationOptions_WorkBudgetIncludesNestedWalks(string query)
    {
        var root = JsonNode.Parse("[{\"a\":[1,2,3],\"b\":[1,2,3]},{\"a\":1,\"b\":1}]");
        var path = JsonPath.Parse(query);
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(root, new JsonPathEvaluationOptions { MaximumWork = 5 }));
        Assert.NotEmpty(path.Evaluate(root));
    }

    [Fact]
    public void EvaluationOptions_RejectNegativeLimits()
    {
        var path = JsonPath.Parse("$");
        Assert.Throws<ArgumentOutOfRangeException>(() => path.Evaluate((JsonNode?)null, new JsonPathEvaluationOptions { MaximumWork = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => path.Evaluate((JsonNode?)null, new JsonPathEvaluationOptions { MaximumResults = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => path.Evaluate((JsonNode?)null, new JsonPathEvaluationOptions { MaximumIntermediateResults = -1 }));
    }

    [Theory]
    [InlineData(true, 8)]
    [InlineData(false, 20)]
    public void Count_RootInvariantRequiresPureNavigator(bool pure, int expectedReads)
    {
        var navigator = new EvaluationProbeNavigator { Pure = pure };
        var root = JsonNode.Parse("[0,1,2,3]");
        Assert.HasCount(4, JsonPath.Parse("$[?count($[*]) > 0]").Evaluate(root, navigator));
        Assert.Equal(expectedReads, navigator.ElementsRead);
    }

    [Theory]
    [InlineData("$[?value($[1:2]) == 1]", true, 4, 5)]
    [InlineData("$[?value($[1:2]) == 1]", false, 4, 8)]
    [InlineData("$[?$[?@ == 9]]", true, 0, 8)]
    [InlineData("$[?$[?@ == 9]]", false, 0, 20)]
    [InlineData("$[?$[?@ == 3]]", true, 4, 8)]
    public void ValueAndExistence_RootInvariantRequiresPureNavigator(string query, bool pure, int expectedMatches, int expectedReads)
    {
        var navigator = new EvaluationProbeNavigator { Pure = pure };
        var root = JsonNode.Parse("[0,1,2,3]");
        Assert.HasCount(expectedMatches, JsonPath.Parse(query).Evaluate(root, navigator));
        Assert.Equal(expectedReads, navigator.ElementsRead);
    }

    [Theory]
    [InlineData(1, true, 89)]
    [InlineData(1, false, 89)]
    [InlineData(2, true, 161)]
    [InlineData(2, false, 857)]
    [InlineData(3, true, 233)]
    [InlineData(3, false, 7769)]
    public void MaximumWork_CountsTheRootQueriesThatANavigatorThatIsNotPureEvaluatesAgain(int depth, bool pure, long expectedWork)
    {
        // A navigator that is not pure evaluates a query from the root again for each node a filter tests, so the work of
        // nested filters such as $..[?$..[?$..[0]]] is multiplied by the size of the document at each level, rather than
        // increased by it: the work budget bounds both
        var expression = "$..[?@ == 9]";
        for (var i = 1; i < depth; i++)
        {
            expression = $"$..[?{expression}]";
        }

        var path = JsonPath.Parse(expression);
        var root = JsonNode.Parse("[[0,1],[2,3],[4,5]]");
        var navigator = new EvaluationProbeNavigator { Pure = pure };
        Assert.Empty(path.Evaluate(root, navigator, new JsonPathEvaluationOptions { MaximumWork = expectedWork }));
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(root, navigator, new JsonPathEvaluationOptions { MaximumWork = expectedWork - 1 }));
    }

    [Fact]
    public void ValueAndExistence_CacheIsEvaluationScoped()
    {
        var root = JsonNode.Parse("""{"items":[{"ok":true},{"ok":false}],"flag":[1]}""")!;
        var value = JsonPath.Parse("$.items[?value($.flag[*]) == 1]");
        var existence = JsonPath.Parse("$.items[?$.flag[?@ == 1]]");
        Assert.HasCount(2, value.Evaluate(root));
        Assert.HasCount(2, existence.Evaluate(root));
        root["flag"]![0] = 2;
        Assert.Empty(value.Evaluate(root));
        Assert.Empty(existence.Evaluate(root));
    }

    [Fact]
    public void Count_CacheIsEvaluationScopedAndNestedFiltersKeepTheirOwnCandidate()
    {
        var root = JsonNode.Parse("""{"items":[{"ok":true},{"ok":false}]}""")!;
        var path = JsonPath.Parse("$.items[?count($.items[?@.ok == true]) == 1]");
        Assert.HasCount(2, path.Evaluate(root));
        root["items"]![1]!["ok"] = true;
        Assert.Empty(path.Evaluate(root));
    }

    [Theory]
    [InlineData("$[?count(@.a[*]) == 2]", "[{\"a\":[1,2]},{\"a\":[1]}]", 1)]
    [InlineData("$[?count(@.a[0,0]) == 2]", "[{\"a\":[1]},{\"a\":[]}]", 1)]
    [InlineData("$[?count(@.a[*].x) == 2]", "[{\"a\":[{\"x\":1},{\"x\":2}]},{\"a\":[{}]}]", 1)]
    [InlineData("$[?count(@.a) == 1]", "[{\"a\":null},{\"b\":1},{\"a\":[]}]", 2)]
    [InlineData("$[?count(@.a[1].b) == 0]", "[{\"a\":[1,{\"b\":1}]},{\"a\":[1]},{\"a\":[1,{}]}]", 2)]
    [InlineData("$[?count(@.a[-1]) == 1]", "[{\"a\":[1]},{\"a\":[]},{\"a\":{\"-1\":1}}]", 1)]
    public void Count_RelativeQueriesAndDuplicates(string query, string json, int count)
    {
        Assert.HasCount(count, JsonPath.Parse(query).Evaluate(JsonNode.Parse(json)));
    }

    private sealed class EvaluationProbeNavigator : JsonPathNavigator<JsonNode>
    {
        public int ElementsRead { get; private set; }
        public bool Pure { get; init; }
        public Action? OnElement { get; init; }
        public Action? OnCopy { get; init; }
        public bool Copy { get; init; }
        public JsonNode?[]? CopiedBuffer { get; private set; }
        public override bool IsPure => Pure;
        public override bool HasConstantTimeElementAccess => !Copy;
        public override void CopyElements(JsonNode? value, JsonNode?[] destination)
        {
            CopiedBuffer = destination;
            JsonNodeNavigator.Instance.CopyElements(value, destination);
            OnCopy?.Invoke();
        }
        public override JsonPathNodeKind GetKind(JsonNode? value) => JsonNodeNavigator.Instance.GetKind(value);
        public override bool TryGetPropertyValue(JsonNode? value, string name, out JsonNode? result) => JsonNodeNavigator.Instance.TryGetPropertyValue(value, name, out result);
        public override IEnumerable<JsonPathProperty<JsonNode>> GetProperties(JsonNode? value) => JsonNodeNavigator.Instance.GetProperties(value);
        public override int GetArrayLength(JsonNode? value) => JsonNodeNavigator.Instance.GetArrayLength(value);
        public override bool TryGetElement(JsonNode? value, int index, out JsonNode? result)
        {
            ElementsRead++;
            OnElement?.Invoke();
            return JsonNodeNavigator.Instance.TryGetElement(value, index, out result);
        }
        public override bool TryGetString(JsonNode? value, out string? result) => JsonNodeNavigator.Instance.TryGetString(value, out result);
        public override bool TryGetNumber(JsonNode? value, out double result) => JsonNodeNavigator.Instance.TryGetNumber(value, out result);
        public override bool TryGetBoolean(JsonNode? value, out bool result) => JsonNodeNavigator.Instance.TryGetBoolean(value, out result);
    }

    [Fact]
    public void CustomFunctions_Usage()
    {
        #region JsonPath_CustomFunctions
        var functions = JsonPathFunctionRegistry.Default.WithFunction(new IsValidFunction());
        var path = JsonPath.Parse("$[?isvalid(@.code)].code", functions);
        var document = JsonNode.Parse("""[{"code":"valid"},{"code":"invalid"},{},{"code":null}]""");
        Assert.Equal("""["valid"]""", path.Evaluate(document).ToJsonArray().ToJsonString());
        #endregion
    }

    #region JsonPath_IsValidFunction
    internal sealed class IsValidFunction() : JsonPathFunction("isvalid", JsonPathFunctionType.Logical, JsonPathFunctionType.Value)
    {
        public override JsonPathFunctionArgument<TValue> Invoke<TValue>(
            IReadOnlyList<JsonPathFunctionArgument<TValue>> arguments, JsonPathNavigator<TValue> navigator)
        {
            var valid = arguments[0].TryGetString(navigator, out var code) && code is "valid";
            return JsonPathFunctionArgument<TValue>.FromLogical(valid);
        }
    }
    #endregion

    [Fact]
    public void CustomFunctions_RegistryAndSignatureAreImmutable()
    {
        var parameters = new[] { JsonPathFunctionType.Value };
        var function = new TestFunction("identity", JsonPathFunctionType.Value, parameters);
        var registry = JsonPathFunctionRegistry.Default.WithFunction(function);
        parameters[0] = JsonPathFunctionType.Logical;
        Assert.Equal(JsonPathFunctionType.Value, function.ParameterTypes[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<JsonPathFunctionType>)function.ParameterTypes)[0] = JsonPathFunctionType.Nodes);
        Assert.Throws<ArgumentException>(() => registry.WithFunction(function));
        Assert.Throws<ArgumentException>(() => registry.WithFunction(new TestFunction("length", JsonPathFunctionType.Value)));
        Assert.Throws<FormatException>(() => JsonPath.Parse("$[?identity(@) == 1]"));
        Assert.False(JsonPath.TryParse("$[?identity(@) == 1]", out _));
        Assert.True(JsonPath.TryParse("$[?identity(@) == 1]", registry, out var path));
        Assert.True(JsonPath.TryParse("$[?identity(@) == 1]".AsSpan(), registry, out _));
        Assert.Equal("[1]", path.Evaluate(JsonNode.Parse("[1,2]")).ToJsonArray().ToJsonString());
        Assert.Equal("[1]", JsonPath.Parse("$[?identity(@) == 1]".AsSpan(), registry).Evaluate(JsonNode.Parse("[1,2]")).ToJsonArray().ToJsonString());
        Assert.False(JsonPath.TryParse((string?)null, registry, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Bad")]
    [InlineData("_bad")]
    [InlineData("a-b")]
    [InlineData("aB")]
    [InlineData("a b")]
    public void CustomFunctions_InvalidNames(string name)
    {
        Assert.Throws<ArgumentException>(() => new TestFunction(name, JsonPathFunctionType.Value));
    }

    [Fact]
    public void CustomFunctions_InvalidSignatures()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TestFunction("invalid", (JsonPathFunctionType)42));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TestFunction("invalid", JsonPathFunctionType.Value, (JsonPathFunctionType)42));
    }

    [Theory]
    [InlineData("$[?identity()]")]
    [InlineData("$[?identity(@,@)]")]
    [InlineData("$[?identity(@.*) == 1]")]
    [InlineData("$[?identity(@)]")]
    [InlineData("$[?identity(nodes(@)) == 1]")]
    [InlineData("$[?count(identity(@)) > 0]")]
    [InlineData("$[?isvalid(@) == true]")]
    [InlineData("$[?isvalid(isvalid(@))]")]
    public void CustomFunctions_InvalidCalls(string query)
    {
        var functions = CreateTestFunctions().WithFunction(new IsValidFunction());
        Assert.Throws<FormatException>(() => JsonPath.Parse(query, functions));
        Assert.False(JsonPath.TryParse(query, functions, out _));
    }

    [Theory]
    [InlineData("$[?identity(identity(@)) == 1]", "[1,null]", "[1]")]
    [InlineData("$[?identity(@.missing) == @.othermissing]", "[{}]", "[{}]")]
    [InlineData("$[?identity(@.missing) == null]", "[{}]", "[]")]
    [InlineData("$[?identity(@.present) == null]", """[{"present":null},{}]""", """[{"present":null}]""")]
    [InlineData("$[?identity(null) == null]", "[1]", "[1]")]
    [InlineData("$[?identity(true) == true]", "[1]", "[1]")]
    [InlineData("$[?identity(false) == false]", "[1]", "[1]")]
    [InlineData("$[?identity('a') == 'a']", "[1]", "[1]")]
    [InlineData("$[?identity(2.5) == 2.5]", "[1]", "[1]")]
    [InlineData("$[?identity(1e400) == 1e500]", "[1]", "[1]")]
    [InlineData("$[?identity(@) == @]", "[[],{},null,true,1]", "[[],{},null,true,1]")]
    [InlineData("$[?length(identity(@)) == 2]", """["ab",[1,2],{"a":1,"b":2},null]""", """["ab",[1,2],{"a":1,"b":2}]""")]
    [InlineData("$[?logical(match(identity(@), 'ab'))]", """["ab","abc",null]""", """["ab"]""")]
    [InlineData("$[?count(nodes(@.*)) == 2]", "[[1,2],[3]]", "[[1,2]]")]
    [InlineData("$[?count(nodes(nodes(@.*))) == 2]", "[[1,2],[3]]", "[[1,2]]")]
    [InlineData("$[?value(nodes(@.*)) == 3]", "[[1,2],[3]]", "[[3]]")]
    [InlineData("$[?value(nodes(@.*)) == null]", "[[],[null],[null,null]]", "[[null]]")]
    [InlineData("$[?nodes(@.*)]", "[[],[null]]", "[[null]]")]
    [InlineData("$[?logical(nodes(@.*))]", "[[],[null]]", "[[null]]")]
    [InlineData("$[?logical(@.*)]", "[[],[null]]", "[[null]]")]
    [InlineData("$[?logical(@.x == 1 || @.y == 2)]", """[{"x":1},{"y":2},{}]""", """[{"x":1},{"y":2}]""")]
    public void CustomFunctions_TypesAndNesting(string query, string json, string expected)
    {
        var path = JsonPath.Parse(query, CreateTestFunctions());
        Assert.Equal(expected, path.Evaluate(JsonNode.Parse(json)).ToJsonArray().ToJsonString());
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, JsonSerializer.Serialize(path.Evaluate(document).Select(match => match.Value)));
        Assert.Equal(expected, JsonSerializer.Serialize(path.Evaluate(document.RootElement).Select(match => match.Value)));
    }

    [Fact]
    public void CustomFunctions_CustomNavigatorAndNativeValues()
    {
        var root = MyNode.Array(MyNode.String("valid"), MyNode.String("invalid"));
        var path = JsonPath.Parse("$[?isvalid(identity(@))]", CreateTestFunctions().WithFunction(new IsValidFunction()));
        var result = path.Evaluate(root, MyNodeNavigator.Instance);
        Assert.Single(result);
        Assert.True(MyNodeNavigator.Instance.TryGetElement(root, 0, out var first));
        Assert.Same(first, result[0].Value);
    }

    [Fact]
    public void CustomFunctions_NodeListsPreserveNullDuplicatesAndSnapshot()
    {
        var values = new List<JsonNode?> { null, JsonValue.Create(1), null };
        var result = JsonPathFunctionArgument<JsonNode>.FromNodes(values);
        values.Clear();
        Assert.Equal(3, result.Nodes.Count);
        Assert.Null(result.Nodes[0]);
        Assert.Null(result.Nodes[2]);
        Assert.Throws<NotSupportedException>(() => ((IList<JsonNode?>)result.Nodes).Clear());
        Assert.Throws<InvalidOperationException>(() => result.Node);
        Assert.Throws<InvalidOperationException>(() => result.Logical);
        Assert.Throws<InvalidOperationException>(() => result.GetValueKind(JsonNodeNavigator.Instance));
        Assert.Throws<InvalidOperationException>(() => JsonPathFunctionArgument<JsonNode>.Null.Nodes);
        Assert.True(JsonPathFunctionArgument<JsonNode>.FromNumber(double.PositiveInfinity).TryGetNumber(JsonNodeNavigator.Instance, out var number));
        Assert.Equal(double.PositiveInfinity, number);
        Assert.Null(JsonPathFunctionArgument<JsonNode>.Nothing.GetValueKind(JsonNodeNavigator.Instance));
        Assert.Equal(JsonPathNodeKind.Null, JsonPathFunctionArgument<JsonNode>.Null.GetValueKind(JsonNodeNavigator.Instance));
        var path = JsonPath.Parse("$[?count(nodes(@[0,0])) == 2]", CreateTestFunctions());
        Assert.Single(path.Evaluate(JsonNode.Parse("[[null]]")));
    }

    [Fact]
    public void CustomFunctions_ExceptionsAndIncorrectResults()
    {
        var functions = JsonPathFunctionRegistry.Default
            .WithFunction(new TestFunction("throws", JsonPathFunctionType.Value))
            .WithFunction(new TestFunction("wrong", JsonPathFunctionType.Logical));
        var document = JsonNode.Parse("[1]");
        Assert.Throws<InvalidOperationException>(() => JsonPath.Parse("$[?throws() == 1]", functions).Evaluate(document));
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$[?wrong()]", functions).Evaluate(document));
        Assert.Throws<InvalidOperationException>(() => JsonPath.Parse("$[?throws() == 1]", functions).Evaluate(document, JsonPathEvaluationMode.Strict));
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$[?wrong()]", functions).Evaluate(document, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void CustomFunctions_AreNotCachedAndShortCircuit()
    {
        var counter = new CounterFunction();
        var functions = JsonPathFunctionRegistry.Default.WithFunction(counter);
        var document = JsonNode.Parse("[1,2,3]");
        Assert.Equal(3, JsonPath.Parse("$[?counter()]", functions).Evaluate(document).Count);
        Assert.Equal(3, counter.Count);
        Assert.Empty(JsonPath.Parse("$[?@ == 0 && counter()]", functions).Evaluate(document));
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public void CustomFunctions_InsideRootCountAreNotCached()
    {
        var counter = new CounterFunction();
        var functions = JsonPathFunctionRegistry.Default.WithFunction(counter);
        var path = JsonPath.Parse("$[?count($[?counter()]) > 0]", functions);
        Assert.HasCount(3, path.Evaluate(JsonNode.Parse("[1,2,3]")));
        Assert.Equal(9, counter.Count);
    }

    [Fact]
    public void CustomFunctions_CancellationAfterCallback()
    {
        using var cancellation = new CancellationTokenSource();
        var counter = new CounterFunction { OnInvoke = cancellation.Cancel };
        var path = JsonPath.Parse("$[?counter()]", JsonPathFunctionRegistry.Default.WithFunction(counter));
        var exception = Assert.Throws<OperationCanceledException>(() => path.Evaluate(JsonNode.Parse("[1,2,3]"),
            new JsonPathEvaluationOptions { CancellationToken = cancellation.Token }));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public void CustomFunctions_ShareNavigatorWorkBudget()
    {
        var functions = JsonPathFunctionRegistry.Default.WithFunction(new NavigatorWorkFunction());
        var path = JsonPath.Parse("$[?work(@)]", functions);
        var document = JsonNode.Parse("[1]");
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(document, new JsonPathEvaluationOptions { MaximumWork = 100 }));
        Assert.Single(path.Evaluate(document));
    }

    [Fact]
    public void CustomFunctions_NodeResultsShareIntermediateLimits()
    {
        var path = JsonPath.Parse("$[?count(nodes(@.*)) > 0]", CreateTestFunctions());
        var document = JsonNode.Parse("[[1,2,3]]");
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(document,
            new JsonPathEvaluationOptions { MaximumIntermediateResults = 2 }));
        Assert.Single(path.Evaluate(document));
    }

    [Fact]
    public void CustomFunctions_ExplicitEvaluationHasIndependentBudget()
    {
        var functions = JsonPathFunctionRegistry.Default.WithFunction(new IndependentEvaluationFunction());
        var path = JsonPath.Parse("$[?independent(@)]", functions);
        Assert.Single(path.Evaluate(JsonNode.Parse("[[1,2,3,4,5]]"), new JsonPathEvaluationOptions { MaximumWork = 20 }));
    }

    [Theory]
    [InlineData("$.*", 15)]
    [InlineData("$..*", 141)]
    [InlineData("$..a", 73)]
    [InlineData("$[?@.a]", 24)]
    [InlineData("$[?@.b == $.x.b]", 68)]
    [InlineData("$[?length(@) == 2]", 28)]
    public void MaximumWork_CountsEveryPropertyOfAnObject(string expression, long expectedWork)
    {
        // Pins the work that walking the members of objects consumes, so that a faster walk keeps the same budget
        var path = JsonPath.Parse(expression);
        var document = JsonNode.Parse("""{"x":{"a":1,"b":{"c":[1,2]}},"y":{"a":1,"b":{"c":[1,2]}},"z":[{"a":{"b":2}},3]}""");
        var minimumWork = 0L;
        while (true)
        {
            try
            {
                _ = path.Evaluate(document, new JsonPathEvaluationOptions { MaximumWork = minimumWork });
                break;
            }
            catch (JsonPathEvaluationException)
            {
                minimumWork++;
            }
        }

        Assert.Equal(expectedWork, minimumWork);
    }

    [Fact]
    public async Task CustomFunctions_ReuseAcrossThreadsAndDocuments()
    {
        var path = JsonPath.Parse("$[?identity(@) == 1]", CreateTestFunctions());
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
        {
            var document = JsonNode.Parse("[1,2]");
            var result = path.Evaluate(document);
            Assert.Single(result);
            Assert.Same(document![0], result[0].Value);
        })));
    }

    private static JsonPathFunctionRegistry CreateTestFunctions() => JsonPathFunctionRegistry.Default
        .WithFunction(new TestFunction("identity", JsonPathFunctionType.Value, JsonPathFunctionType.Value))
        .WithFunction(new TestFunction("nodes", JsonPathFunctionType.Nodes, JsonPathFunctionType.Nodes))
        .WithFunction(new TestFunction("logical", JsonPathFunctionType.Logical, JsonPathFunctionType.Logical));

    private sealed class TestFunction(string name, JsonPathFunctionType resultType, params JsonPathFunctionType[] parameterTypes)
        : JsonPathFunction(name, resultType, parameterTypes)
    {
        public override JsonPathFunctionArgument<TValue> Invoke<TValue>(IReadOnlyList<JsonPathFunctionArgument<TValue>> arguments, JsonPathNavigator<TValue> navigator)
        {
            if (Name is "throws")
                throw new InvalidOperationException("Custom failure.");
            if (Name is "wrong")
                return JsonPathFunctionArgument<TValue>.Null;

            return arguments.Count is 0 ? JsonPathFunctionArgument<TValue>.Null : arguments[0];
        }
    }

    private sealed class CounterFunction() : JsonPathFunction("counter", JsonPathFunctionType.Logical)
    {
        public int Count { get; private set; }

        public Action? OnInvoke { get; init; }

        public override JsonPathFunctionArgument<TValue> Invoke<TValue>(IReadOnlyList<JsonPathFunctionArgument<TValue>> arguments, JsonPathNavigator<TValue> navigator)
        {
            Count++;
            OnInvoke?.Invoke();
            return JsonPathFunctionArgument<TValue>.FromLogical(true);
        }
    }

    private sealed class NavigatorWorkFunction() : JsonPathFunction("work", JsonPathFunctionType.Logical, JsonPathFunctionType.Value)
    {
        public override JsonPathFunctionArgument<TValue> Invoke<TValue>(IReadOnlyList<JsonPathFunctionArgument<TValue>> arguments, JsonPathNavigator<TValue> navigator)
        {
            for (var i = 0; i < 1_000; i++)
                _ = navigator.GetKind(arguments[0].Node);

            return JsonPathFunctionArgument<TValue>.FromLogical(true);
        }
    }

    private sealed class IndependentEvaluationFunction() : JsonPathFunction("independent", JsonPathFunctionType.Logical, JsonPathFunctionType.Value)
    {
        private readonly JsonPath _path = JsonPath.Parse("$[*]");

        public override JsonPathFunctionArgument<TValue> Invoke<TValue>(IReadOnlyList<JsonPathFunctionArgument<TValue>> arguments, JsonPathNavigator<TValue> navigator)
        {
            var nodes = _path.Evaluate(arguments[0].Node, navigator);
            return JsonPathFunctionArgument<TValue>.FromLogical(nodes.Count is 5);
        }
    }

    [Fact]
    public void ReadmeExample_Usage()
    {
        #region JsonPath_Usage
        var document = JsonNode.Parse("""{"store":{"book":[{"title":"A"},{"title":"B"}]}}""");

        // Parse a JSONPath expression (can be reused)
        var path = JsonPath.Parse("$.store.book[*].title");

        // Evaluate against a document
        var result = path.Evaluate(document);
        var matches = new List<string>();
        foreach (var match in result)
        {
            matches.Add($"{match.Path}: {match.Value}");
        }

        Assert.Equal(["$['store']['book'][0]['title']: A", "$['store']['book'][1]['title']: B"], matches);
        #endregion
    }

    [Fact]
    public void ReadmeExample_EvaluationModes()
    {
        #region JsonPath_EvaluationModes
        var doc = JsonNode.Parse("""{"a": 1}""");
        var path = JsonPath.Parse("$.name");

        var laxValue = path.EvaluateValue(doc, JsonPathEvaluationMode.Lax);
        Assert.Null(laxValue);

        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(doc, JsonPathEvaluationMode.Strict));
        #endregion
    }

    [Fact]
    public void ReadmeExample_CustomNavigator()
    {
        #region JsonPath_CustomNavigator
        var myRoot = MyNode.Object(new()
        {
            ["items"] = MyNode.Array(
                MyNode.Object(new() { ["name"] = MyNode.String("a"), ["enabled"] = MyNode.Boolean(true) }),
                MyNode.Object(new() { ["name"] = MyNode.String("b"), ["enabled"] = MyNode.Boolean(false) })),
        });

        var path = JsonPath.Parse("$.items[?@.enabled == true]");
        var result = path.Evaluate(root: myRoot, navigator: MyNodeNavigator.Instance);

        var matches = new List<string>();
        foreach (var match in result)
        {
            MyNode? node = match.Value;
            matches.Add($"{match.Path}: {node?.Properties["name"]?.Value}");
        }

        Assert.Equal(["$['items'][0]: a"], matches);
        #endregion
    }

    [Fact]
    public void DocumentationExample_ParseAndTryParse()
    {
        #region JsonPath_ParseAndTryParse
        // Parse throws a FormatException when the query is not valid
        var path = JsonPath.Parse("$.store.book[?@.price < 10].title");
        Assert.Equal("$.store.book[?@.price < 10].title", path.ToString());
        Assert.Throws<FormatException>(() => JsonPath.Parse("store.book"));

        // TryParse returns false instead, for queries that come from users or configuration files
        Assert.True(JsonPath.TryParse("$.store.book[0]", out var first));
        Assert.NotNull(first);
        Assert.False(JsonPath.TryParse("$.store.book[", out _));
        #endregion
    }

    [Fact]
    public void DocumentationExample_EvaluateJsonDocument()
    {
        #region JsonPath_EvaluateJsonDocument
        using var document = JsonDocument.Parse("""{"store":{"book":[{"title":"A","price":8},{"title":"B","price":12}]}}""");
        var path = JsonPath.Parse("$.store.book[?@.price < 10].title");

        // Evaluate works on a JsonDocument and on any JsonElement, as an instance or an extension method
        JsonPathResult<JsonElement> result = path.Evaluate(document);
        Assert.Single(result);
        Assert.Equal("A", result[0].Value.GetString());
        Assert.Equal("$['store']['book'][0]['title']", result[0].Path);

        JsonElement? title = document.RootElement.EvaluateValue(path);
        Assert.Equal("A", title?.GetString());
        #endregion
    }

    [Fact]
    public void DocumentationExample_EvaluateValue()
    {
        #region JsonPath_EvaluateValue
        var document = JsonNode.Parse("""{"users":[{"name":"Alice"},{"name":"Bob"}]}""");

        // EvaluateValue returns the first match, or null when nothing matches
        JsonNode? firstName = document.EvaluateValue(JsonPath.Parse("$.users[*].name"));
        Assert.Equal("Alice", firstName?.GetValue<string>());

        JsonNode? missing = document.EvaluateValue(JsonPath.Parse("$.groups[0]"));
        Assert.Null(missing);
        #endregion
    }

    [Fact]
    public void DocumentationExample_MissingVersusNull()
    {
        #region JsonPath_MissingVersusNull
        var path = JsonPath.Parse("$.manager");

        // With JsonNode, JSON null is a null value: TryEvaluateFirst tells it apart from a missing member
        var node = JsonNode.Parse("""{"manager":null}""");
        Assert.Null(node.EvaluateValue(path));
        Assert.True(path.TryEvaluateFirst(node, out var match));
        Assert.Null(match.Value);
        Assert.False(path.TryEvaluateFirst(JsonNode.Parse("{}"), out _));

        // With JsonElement, JSON null is an element of kind Null, and a missing member is null
        using var document = JsonDocument.Parse("""{"manager":null}""");
        Assert.Equal(JsonValueKind.Null, document.EvaluateValue(path)?.ValueKind);

        using var emptyDocument = JsonDocument.Parse("{}");
        Assert.Null(emptyDocument.EvaluateValue(path));
        #endregion
    }

    [Theory]
    [InlineData("$[?@ == 9007199254740993]", "[9007199254740992,9007199254740993]", "[9007199254740993]")]
    [InlineData("$[?@ != 9007199254740993]", "[9007199254740992,9007199254740993]", "[9007199254740992]")]
    [InlineData("$[?@ > 9007199254740992]", "[9007199254740992,9007199254740993]", "[9007199254740993]")]
    [InlineData("$[?@ >= 9007199254740993]", "[9007199254740992,9007199254740993]", "[9007199254740993]")]
    [InlineData("$[?@ < 9007199254740993]", "[9007199254740992,9007199254740993]", "[9007199254740992]")]
    [InlineData("$[?@ <= 9007199254740992]", "[9007199254740992,9007199254740993]", "[9007199254740992]")]
    [InlineData("$[?@ == 0.1]", "[0.1,0.10000000000000001,1e-1,0.10,100e-3]", "[0.1,1e-1,0.10,100e-3]")]
    [InlineData("$[?@ == 1e400]", "[1e400,1e500,10e399,1E+400]", "[1e400,10e399,1E+400]")]
    [InlineData("$[?@ > 1e400]", "[1e400,1e500,-1e500]", "[1e500]")]
    [InlineData("$[?@ < 0]", "[-1e-400,0,-0,1e-400,-0.0e5]", "[-1e-400]")]
    [InlineData("$[?@ == 0]", "[-1e-400,0,-0,0.0,0e99,1e-400]", "[0,-0,0.0,0e99]")]
    [InlineData("$[?@ == 1]", "[1,1.0,10e-1,1.0000000000000000001,0.1e1]", "[1,1.0,10e-1,0.1e1]")]
    [InlineData("$[?@ == 1e99999999999999999999]", "[1e99999999999999999999,1e99999999999999999998,10e99999999999999999998]", "[1e99999999999999999999,10e99999999999999999998]")]
    [InlineData("$[?@.a == @.b]", """[{"a":9007199254740993,"b":9007199254740992},{"a":1.0,"b":1}]""", """[{"a":1.0,"b":1}]""")]
    [InlineData("$[?@.a < @.b]", """[{"a":9007199254740992,"b":9007199254740993},{"a":0.30000000000000001,"b":0.3}]""", """[{"a":9007199254740992,"b":9007199254740993}]""")]
    [InlineData("$[?@.a == @.b]", """[{"a":9007199254740993,"b":9007199254740993.000000000000000000}]""", """[{"a":9007199254740993,"b":9007199254740993.000000000000000000}]""")]
    [InlineData("$[?@ == 9007199254740993]", "[9007199254740993.000000000000000000,9007199254740994.0]", "[9007199254740993.000000000000000000]")]
    [InlineData("$[?@ <= 9007199254740993]", "[9007199254740993.000000000000000000]", "[9007199254740993.000000000000000000]")]
    [InlineData("$[?@ > 9007199254740993.000000000000000000]", "[9007199254740993,9007199254740994]", "[9007199254740994]")]
    [InlineData("$[?@ == $[0]]", "[[1e400],[1e500],[10e399]]", "[[1e400],[10e399]]")]
    [InlineData("$[?@ == $[0]]", """[{"a":9007199254740993},{"a":9007199254740992},{"a":9007199254740993.0}]""", """[{"a":9007199254740993},{"a":9007199254740993.0}]""")]
    [InlineData("$[?length(@) == 2.0000000000000000001]", "[[1,2]]", "[]")]
    [InlineData("$[?length(@) == 2.0]", "[[1,2]]", "[[1,2]]")]
    [InlineData("$[?count(@.*) == 20e-1]", "[[1,2]]", "[[1,2]]")]
    public void Filter_ComparesNumbersExactly(string query, string json, string expected)
    {
        var path = JsonPath.Parse(query);
        Assert.Equal(expected, path.Evaluate(JsonNode.Parse(json)).ToJsonArray().ToJsonString());
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, JsonSerializer.Serialize(path.Evaluate(document).Select(match => match.Value)));
    }

    [Fact]
    public void Filter_ComparesNumbersOfClrValuesExactly()
    {
        var root = new JsonArray(
            JsonValue.Create(9007199254740992L),
            JsonValue.Create(9007199254740993L),
            JsonValue.Create(9007199254740993UL),
            JsonValue.Create((Int128)9007199254740993L),
            JsonValue.Create(0.1m),
            JsonValue.Create(0.10000000000000001m),
            JsonValue.Create(0.1d),
            JsonValue.Create(0.1f));

        Assert.Equal(["$[1]", "$[2]", "$[3]"], JsonPath.Parse("$[?@ == 9007199254740993]").Evaluate(root).Select(match => match.Path));
        Assert.Equal(["$[4]", "$[6]"], JsonPath.Parse("$[?@ == 0.1]").Evaluate(root).Select(match => match.Path));
        Assert.Equal(["$[5]"], JsonPath.Parse("$[?@ == 0.10000000000000001]").Evaluate(root).Select(match => match.Path));

        // A float compares as the double it converts to, like its double value
        Assert.Equal(["$[7]"], JsonPath.Parse("$[?@ == 0.10000000149011612]").Evaluate(root).Select(match => match.Path));
    }

    [Fact]
    public void Filter_CustomNavigatorWithoutNumberTextComparesDoubles()
    {
        var root = MyNode.Array(MyNode.Number(9007199254740992), MyNode.Number(9007199254740993));
        Assert.Equal(2, JsonPath.Parse("$[?@ == 9007199254740993]").Evaluate(root, MyNodeNavigator.Instance).Count);

        // Adjacent doubles compare as doubles when the texts are unknown
        Assert.Equal(2, JsonPath.Parse("$[?@ > 9007199254740991]").Evaluate(root, MyNodeNavigator.Instance).Count);
    }

    [Fact]
    public void Filter_CustomNavigatorWithNumberTextComparesExactly()
    {
        var root = TextNumberNode.Array(new TextNumberNode("9007199254740992"), new TextNumberNode("9007199254740993"), new TextNumberNode("not a number"));
        var matches = JsonPath.Parse("$[?@ == 9007199254740993]").Evaluate(root, TextNumberNavigator.Instance);

        // The text of the last value is not a number, so it compares as its double
        Assert.Equal(["$[1]", "$[2]"], matches.Select(match => match.Path));
    }

    [Theory]
    [InlineData("1", "1", 0)]
    [InlineData("1", "1.0", 0)]
    [InlineData("1", "10e-1", 0)]
    [InlineData("1", "0.1E+1", 0)]
    [InlineData("100", "1e2", 0)]
    [InlineData("0", "-0", 0)]
    [InlineData("0", "0e-99999999999999999999999", 0)]
    [InlineData("-0.0", "0e5", 0)]
    [InlineData("007", "7", 0)]
    [InlineData("9007199254740992", "9007199254740993", -1)]
    [InlineData("0.1", "0.10000000000000001", -1)]
    [InlineData("12", "125e-1", -1)]
    [InlineData("12.5", "12", 1)]
    [InlineData("-1", "1", -1)]
    [InlineData("-1", "0", -1)]
    [InlineData("1e-400", "0", 1)]
    [InlineData("-1e-400", "0", -1)]
    [InlineData("-2", "-1", -1)]
    [InlineData("-1.5", "-1.25", -1)]
    [InlineData("1e400", "1e500", -1)]
    [InlineData("1e99999999999999999999", "1e99999999999999999998", 1)]
    [InlineData("1e-99999999999999999999", "1e-99999999999999999998", -1)]
    [InlineData("123456789012345678901234567890", "123456789012345678901234567891", -1)]
    public void JsonNumberComparer_Compare(string left, string right, int expected)
    {
        Assert.True(JsonNumberComparer.TryCompare(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right), out var result));
        Assert.Equal(expected, Math.Sign(result));
        Assert.True(JsonNumberComparer.TryCompare(Encoding.UTF8.GetBytes(right), Encoding.UTF8.GetBytes(left), out result));
        Assert.Equal(-expected, Math.Sign(result));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("+1")]
    [InlineData("1.")]
    [InlineData(".5")]
    [InlineData("1e")]
    [InlineData("1e+")]
    [InlineData("1 ")]
    [InlineData("0x10")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("∞")]
    public void JsonNumberComparer_RejectsInvalidText(string text)
    {
        Assert.False(JsonNumberComparer.TryCompare(Encoding.UTF8.GetBytes(text), "1"u8, out _));
        Assert.False(JsonNumberComparer.TryCompare("1"u8, Encoding.UTF8.GetBytes(text), out _));
        Assert.False(JsonNumberComparer.TryCompare(Encoding.UTF8.GetBytes(text), Encoding.UTF8.GetBytes(text), out _));
    }

    [Fact]
    public void DocumentationExample_ExactNumbers()
    {
        #region JsonPath_ExactNumbers
        var document = JsonNode.Parse("""{"ids":[9007199254740992,9007199254740993],"amounts":[0.1,0.10000000000000001]}""");

        // Numbers that round to the same double still compare by their exact value
        Assert.Equal("[9007199254740993]", JsonPath.Parse("$.ids[?@ == 9007199254740993]").Evaluate(document).ToJsonArray().ToJsonString());
        Assert.Equal("[0.10000000000000001]", JsonPath.Parse("$.amounts[?@ > 0.1]").Evaluate(document).ToJsonArray().ToJsonString());
        #endregion
    }

    [Theory]
    [InlineData("$.a", """{"a":1}""", 1, """{"a":true}""")]
    [InlineData("$.b", """{"a":1}""", 1, """{"a":1,"b":true}""")]
    [InlineData("$.x.y.z", """{"a":1}""", 1, """{"a":1,"x":{"y":{"z":true}}}""")]
    [InlineData("$.a.y", """{"a":{"x":1}}""", 1, """{"a":{"x":1,"y":true}}""")]
    [InlineData("$.a.y", """{"a":1}""", 0, """{"a":1}""")]
    [InlineData("$.a.y", """{"a":null}""", 0, """{"a":null}""")]
    [InlineData("$.a.y", """[1]""", 0, """[1]""")]
    [InlineData("$.x[0]", """{}""", 0, """{}""")]
    [InlineData("$.x.y[0]", """{}""", 0, """{}""")]
    [InlineData("$[1]", """[1,2]""", 1, """[1,true]""")]
    [InlineData("$[-1]", """[1,2]""", 1, """[1,true]""")]
    [InlineData("$[2]", """[1,2]""", 0, """[1,2]""")]
    [InlineData("$[-3]", """[1,2]""", 0, """[1,2]""")]
    [InlineData("$[0].a", """[{}]""", 1, """[{"a":true}]""")]
    [InlineData("$[0]['b c']['d']", """[{}]""", 1, """[{"b c":{"d":true}}]""")]
    [InlineData("$.users[*].active", """{"users":[{"name":"a"},{"name":"b","active":false},1]}""", 2, """{"users":[{"name":"a","active":true},{"name":"b","active":true},1]}""")]
    [InlineData("$.users[0,0].active", """{"users":[{}]}""", 1, """{"users":[{"active":true}]}""")]
    [InlineData("$..price", """{"a":{"price":1},"b":[{"price":2}],"price":3}""", 3, """{"a":{"price":true},"b":[{"price":true}],"price":true}""")]
    [InlineData("$.items[?@.price > 10]", """{"items":[{"price":8},{"price":12}]}""", 1, """{"items":[{"price":8},true]}""")]
    [InlineData("$.items[*]", """{"items":[1,2,3]}""", 3, """{"items":[true,true,true]}""")]
    [InlineData("$.items[0,0]", """{"items":[1,2]}""", 1, """{"items":[true,2]}""")]
    [InlineData("$.*[*]", """{"a":[1],"b":{"c":2}}""", 2, """{"a":[true],"b":{"c":true}}""")]
    [InlineData("$..*", """{"a":{"b":1}}""", 2, """{"a":true}""")]
    [InlineData("$.missing[*]", """{}""", 0, """{}""")]
    public void Set(string query, string json, int expectedCount, string expected)
    {
        var document = JsonNode.Parse(json);
        var value = JsonValue.Create(true);
        Assert.Equal(expectedCount, JsonPath.Parse(query).Set(document, value));
        Assert.Equal(expected, document!.ToJsonString());
        Assert.Null(value.Parent);
    }

    [Fact]
    public void Set_CopiesTheValueForEachLocation()
    {
        var document = JsonNode.Parse("""{"a":[{},{}]}""")!;
        var value = new JsonObject { ["x"] = 1 };
        Assert.Equal(2, JsonPath.Parse("$.a[*]").Set(document, value));
        Assert.Null(value.Parent);
        Assert.NotSame(document["a"]![0], document["a"]![1]);

        value["x"] = 2;
        Assert.Equal("""{"a":[{"x":1},{"x":1}]}""", document.ToJsonString());
    }

    [Fact]
    public void Set_ValueThatIsPartOfTheDocument()
    {
        // The value is copied before the first change, so the copies do not include the changes made before them
        var document = JsonNode.Parse("""{"a":1,"b":2}""")!;
        Assert.Equal(2, JsonPath.Parse("$.*").Set(document, document));
        Assert.Equal("""{"a":{"a":1,"b":2},"b":{"a":1,"b":2}}""", document.ToJsonString());

        var singular = JsonNode.Parse("""{"a":1}""")!;
        Assert.Equal(1, JsonPath.Parse("$.x.y").Set(singular, singular));
        Assert.Equal("""{"a":1,"x":{"y":{"a":1}}}""", singular.ToJsonString());

        var arrays = JsonNode.Parse("""{"a":[1],"b":[2]}""")!;
        Assert.Equal(2, JsonPath.Parse("$.*").Add(arrays, arrays));
        Assert.Equal("""{"a":[1,{"a":[1],"b":[2]}],"b":[2,{"a":[1],"b":[2]}]}""", arrays.ToJsonString());
    }

    [Theory]
    [InlineData("$.name")]
    [InlineData("$.name.x")]
    [InlineData("$[?@.NAME == 2].name")]
    [InlineData("$.*.name")]
    public void Set_CaseInsensitiveObjectRejectsNamesInAnotherCase(string query)
    {
        var document = JsonNode.Parse("""{"Name":1,"o":{"NAME":2}}""", new JsonNodeOptions { PropertyNameCaseInsensitive = true })!;
        var exception = Assert.Throws<InvalidOperationException>(() => JsonPath.Parse(query).Set(document, JsonValue.Create(3)));
        Assert.Contains("case", exception.Message, StringComparison.Ordinal);
        Assert.Equal("""{"Name":1,"o":{"NAME":2}}""", document.ToJsonString());
    }

    [Fact]
    public void Set_Null()
    {
        var document = JsonNode.Parse("""{"a":1,"b":[1]}""")!;
        Assert.Equal(1, JsonPath.Parse("$.a").Set(document, value: null));
        Assert.Equal(1, JsonPath.Parse("$.b[0]").Set(document, value: null));
        Assert.Equal("""{"a":null,"b":[null]}""", document.ToJsonString());
    }

    [Fact]
    public void Set_NullRoot()
    {
        Assert.Equal(0, JsonPath.Parse("$.a").Set(root: null, JsonValue.Create(1)));
        Assert.Equal(0, JsonPath.Parse("$[*]").Set(root: null, JsonValue.Create(1)));
    }

    [Theory]
    [InlineData("$")]
    [InlineData("$[?@ == 1]..*")]
    public void Set_RootThrows(string query)
    {
        var document = JsonNode.Parse("[1]");
        if (query is "$")
        {
            Assert.Throws<InvalidOperationException>(() => JsonPath.Parse(query).Set(document, JsonValue.Create(1)));
            Assert.Throws<InvalidOperationException>(() => JsonPath.Parse(query).Remove(document));
        }
        else
        {
            Assert.Equal(0, JsonPath.Parse(query).Set(document, JsonValue.Create(1)));
        }
    }

    [Fact]
    public void Set_ValueWrappingAnObjectThrows()
    {
        var document = new JsonObject { ["a"] = JsonValue.Create(new Dictionary<string, int>(StringComparer.Ordinal) { ["b"] = 1 }) };
        Assert.Throws<InvalidOperationException>(() => JsonPath.Parse("$.a.b").Set(document, JsonValue.Create(2)));
        Assert.Throws<InvalidOperationException>(() => JsonPath.Parse("$.a.*").Set(document, JsonValue.Create(2)));
        Assert.Throws<InvalidOperationException>(() => JsonPath.Parse("$.*.c").Set(document, JsonValue.Create(2)));
        Assert.Throws<InvalidOperationException>(() => JsonPath.Parse("$.a.*").Remove(document));
        Assert.Equal("""{"a":{"b":1}}""", document.ToJsonString());

        // The value as a whole can be replaced
        Assert.Equal(1, JsonPath.Parse("$.a").Set(document, JsonValue.Create(2)));
        Assert.Equal(1, JsonPath.Parse("$[?@ == 2]").Set(document, JsonValue.Create(3)));
        Assert.Equal("""{"a":3}""", document.ToJsonString());
    }

    [Fact]
    public void Set_CaseInsensitiveObjectUsesExactNames()
    {
        var document = JsonNode.Parse("""{"Name":1}""", new JsonNodeOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(1, JsonPath.Parse("$.Name").Set(document, JsonValue.Create(2)));
        Assert.Equal("""{"Name":2}""", document.ToJsonString());
    }

    [Theory]
    [InlineData("$.a", """{"a":1,"b":2}""", 1, """{"b":2}""")]
    [InlineData("$.missing", """{"a":1}""", 0, """{"a":1}""")]
    [InlineData("$[0,2]", """[0,1,2,3]""", 2, """[1,3]""")]
    [InlineData("$[2,0,2]", """[0,1,2,3]""", 2, """[1,3]""")]
    [InlineData("$[-1]", """[0,1,2]""", 1, """[0,1]""")]
    [InlineData("$[::2]", """[0,1,2,3,4]""", 3, """[1,3]""")]
    [InlineData("$[?@ > 1]", """[3,0,2,1]""", 2, """[0,1]""")]
    [InlineData("$..password", """{"password":"a","users":[{"name":"b","password":"c"},{"name":"d"}]}""", 2, """{"users":[{"name":"b"},{"name":"d"}]}""")]
    [InlineData("$..*", """{"a":{"b":[1,2]},"c":3}""", 5, """{}""")]
    [InlineData("$.a[*].b", """{"a":[{"b":1},{"b":2},{"c":3}]}""", 2, """{"a":[{},{},{"c":3}]}""")]
    [InlineData("$[*][0]", """[[1,2],[3],[]]""", 2, """[[2],[],[]]""")]
    public void Remove(string query, string json, int expectedCount, string expected)
    {
        var document = JsonNode.Parse(json);
        Assert.Equal(expectedCount, JsonPath.Parse(query).Remove(document));
        Assert.Equal(expected, document!.ToJsonString());
    }

    [Theory]
    [InlineData("$", """[1]""", 1, """[1,true]""")]
    [InlineData("$.a", """{"a":[]}""", 1, """{"a":[true]}""")]
    [InlineData("$.*", """{"a":[],"b":{},"c":[1],"d":1}""", 2, """{"a":[true],"b":{},"c":[1,true],"d":1}""")]
    [InlineData("$[0,0]", """[[]]""", 1, """[[true]]""")]
    [InlineData("$..tags", """{"tags":[],"x":{"tags":["a"]}}""", 2, """{"tags":[true],"x":{"tags":["a",true]}}""")]
    [InlineData("$.missing", """{}""", 0, """{}""")]
    public void Add(string query, string json, int expectedCount, string expected)
    {
        var document = JsonNode.Parse(json);
        var value = JsonValue.Create(true);
        Assert.Equal(expectedCount, JsonPath.Parse(query).Add(document, value));
        Assert.Equal(expected, document!.ToJsonString());
        Assert.Null(value.Parent);
    }

    [Fact]
    public void Add_ValueWrappingAnArrayThrows()
    {
        var document = new JsonObject { ["a"] = JsonValue.Create(new[] { 1 }) };
        Assert.Throws<InvalidOperationException>(() => JsonPath.Parse("$.a").Add(document, JsonValue.Create(2)));
    }

    [Fact]
    public void DocumentationExample_ChangeValuesByPath()
    {
        #region JsonPath_ChangeValuesByPath
        var document = JsonNode.Parse("""
            {
              "logging": { "level": "info" },
              "users": [
                { "name": "Alice", "password": "secret", "roles": [] },
                { "name": "Bob", "password": "hunter2", "roles": ["admin"] }
              ]
            }
            """);

        // Set replaces the selected values. The objects missing on a path of names are created.
        JsonPath.Parse("$.logging.level").Set(document, "debug");
        JsonPath.Parse("$.logging.file.path").Set(document, "app.log");

        // A query that ends with a name sets the member on every selected object
        JsonPath.Parse("$.users[*].active").Set(document, true);

        // Add appends a value to the selected arrays
        JsonPath.Parse("$.users[?@.name == 'Alice'].roles").Add(document, "reader");

        // Remove deletes the selected values, and returns how many it removed
        int removed = JsonPath.Parse("$..password").Remove(document);
        Assert.Equal(2, removed);

        Assert.Equal(
            """{"logging":{"level":"debug","file":{"path":"app.log"}},"users":[{"name":"Alice","roles":["reader"],"active":true},{"name":"Bob","roles":["admin"],"active":true}]}""",
            document!.ToJsonString());
        #endregion
    }

    [Theory]
    [InlineData("$..[*]", "[[1],[2]]", "$[0]=[1] $[0][0]=1 $[1]=[2] $[1][0]=2")]
    [InlineData("$['b','a']", """{"a":1,"b":2}""", "$['a']=1 $['b']=2")]
    [InlineData("$[1,0,1]", "[1,2]", "$[0]=1 $[1]=2 $[1]=2")]
    [InlineData("$", "[1]", "$=[1]")]
    [InlineData("$", "1", "$=1")]
    [InlineData("$.a", "1", "")]
    [InlineData("$[-1]", "[1,2,3]", "$[2]=3")]
    [InlineData("$[::-2]", "[0,1,2,3,4]", "$[0]=0 $[2]=2 $[4]=4")]
    [InlineData("$[1:]", "[0,1,2]", "$[1]=1 $[2]=2")]
    [InlineData("$[?@ > $[0]]", "[1,0,2,3]", "$[2]=2 $[3]=3")]
    [InlineData("$.a[?@.b == 1].c", """{"x":[1,2],"a":[{"b":1,"c":"x"},{"b":2,"c":"y"}]}""", "$['a'][0]['c']=\"x\"")]
    [InlineData("$..b", """{"a":{"b":{"b":1}}}""", "$['a']['b']={\"b\":1} $['a']['b']['b']=1")]
    [InlineData("$['a\\nb']", """{"a\u000ab":2}""", "$['a\\nb']=2")]
    public void Evaluate_Reader(string query, string json, string expected)
    {
        var path = JsonPath.Parse(query);
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        Assert.Equal(expected, string.Join(' ', path.Evaluate(ref reader).Select(match => match.Path + "=" + (match.Value?.ToJsonString() ?? "null"))));
        Assert.True(reader.IsFinalBlock);
        Assert.False(reader.Read());
    }

    [Theory]
    [InlineData("$[?@ == 'fiction']", """["fiction","fic\u0074ion","fictio","fictions","Fiction",1,null,["fiction"]]""", "$[0] $[1]")]
    [InlineData("$[?@ != 'fiction']", """["fiction","fic\u0074ion","fictio","fictions"]""", "$[2] $[3]")]
    [InlineData("$[?'fiction' == @]", """["fiction","fic\u0074ion","fictio"]""", "$[0] $[1]")]
    [InlineData("$[?@ == 'é😀']", """["é😀","\u00e9\ud83d\ude00","e😀","é"]""", "$[0] $[1]")]
    [InlineData("$[?@ == '']", """["","\u0000",""]""", "$[0] $[2]")]
    [InlineData("""$[?@ == "a'b"]""", """["a'b","a'bc","a\u0027b"]""", "$[0] $[2]")]
    [InlineData("$[?@.a == 'x' || @.a == 'y']", """[{"a":"x"},{"a":"y"},{"a":"z"},{"b":"x"}]""", "$[0] $[1]")]
    public void Evaluate_StringEquality(string query, string json, string expected)
    {
        var path = JsonPath.Parse(query);
        Assert.Equal(expected, string.Join(' ', path.Evaluate(JsonNode.Parse(json)).Select(match => match.Path)));
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, string.Join(' ', path.Evaluate(document).Select(match => match.Path)));
        Assert.Equal(expected, string.Join(' ', path.Evaluate(JsonNode.Parse(json), JsonNodeNavigator.Instance).Select(match => match.Path)));
    }

    [Fact]
    public void Evaluate_StringEqualityInvalidUtf8()
    {
        byte[] json = [(byte)'[', (byte)'"', 0xFF, (byte)'"', (byte)',', (byte)'"', (byte)'a', (byte)'"', (byte)']'];
        using var document = JsonDocument.Parse(json);
        var exception = Record.Exception(() => document.RootElement[0].GetString());
        if (exception is null)
        {
            Assert.Equal("$[1]", Assert.Single(JsonPath.Parse("$[?@ == 'a']").Evaluate(document)).Path);
        }
        else
        {
            Assert.Throws(exception.GetType(), () => JsonPath.Parse("$[?@ == 'a']").Evaluate(document));
        }
    }

    [Fact]
    public void Evaluate_NormalizedPathEscapesNames()
    {
        var names = new List<string> { "", "a", "it's", "back\\slash", "é", "😀", "\u007f", "a'\\b\u0001\u001f'" };
        for (var c = 0; c < 0x20; c++)
        {
            names.Add(((char)c).ToString());
            names.Add("x" + (char)c + "y");
        }

        var root = new JsonObject();
        var expected = new List<string>();
        foreach (var name in names)
        {
            root[name] = new JsonArray([.. Enumerable.Range(0, 12).Select(i => (JsonNode?)i)]);
            for (var i = 0; i < 12; i++)
            {
                expected.Add("$['" + Escape(name) + "'][" + i.ToString(CultureInfo.InvariantCulture) + "]");
            }
        }

        var path = JsonPath.Parse("$.*.*");
        Assert.Equal(expected, path.Evaluate(root).Select(match => match.Path));
        using var document = JsonDocument.Parse(root.ToJsonString());
        Assert.Equal(expected, path.Evaluate(document).Select(match => match.Path));

        var array = new JsonArray([.. Enumerable.Range(0, 1001).Select(i => (JsonNode?)i)]);
        Assert.Equal(["$[1000]", "$[999]", "$[100]", "$[99]", "$[10]", "$[9]", "$[0]"], JsonPath.Parse("$[1000,999,100,99,10,9,0]").Evaluate(array).Select(match => match.Path));

        static string Escape(string name)
        {
            var result = new StringBuilder();
            foreach (var c in name)
            {
                result.Append(c switch
                {
                    '\'' => "\\'",
                    '\\' => "\\\\",
                    '\b' => "\\b",
                    '\f' => "\\f",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    < '\x20' => "\\u00" + ((int)c).ToString("x2", CultureInfo.InvariantCulture),
                    _ => c.ToString(),
                });
            }

            return result.ToString();
        }
    }

    [Fact]
    public void Evaluate_ReaderPositionedOnValue()
    {
        var reader = new Utf8JsonReader("""{"skip":{"a":1},"value":{"a":2},"after":{"a":3}}"""u8);
        reader.Read();
        reader.Read();
        reader.Skip();
        reader.Read();
        Assert.Equal(JsonTokenType.PropertyName, reader.TokenType);

        // On a property name, the value that follows is evaluated
        var matches = JsonPath.Parse("$.a").Evaluate(ref reader);
        Assert.Equal("2", Assert.Single(matches).Value!.ToJsonString());
        Assert.Equal(JsonTokenType.EndObject, reader.TokenType);

        reader.Read();
        reader.Read();
        Assert.Equal(JsonTokenType.StartObject, reader.TokenType);
        Assert.Equal("3", Assert.Single(JsonPath.Parse("$.a").Evaluate(ref reader)).Value!.ToJsonString());
    }

    [Fact]
    public void Evaluate_ReaderWithComments()
    {
        var json = "/* a */ { /* b */ \"a\": /* c */ [ /* d */ 1, {\"b\": /* e */ 2} ] /* f */ } // g"u8;
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
        var matches = JsonPath.Parse("$..*").Evaluate(ref reader);
        Assert.Equal(["$['a']=[1,{\"b\":2}]", "$['a'][0]=1", "$['a'][1]={\"b\":2}", "$['a'][1]['b']=2"], matches.Select(match => match.Path + "=" + match.Value!.ToJsonString()));

        // A JsonNode cannot be parsed from a reader that returns comments, as JsonNode.Parse(ref Utf8JsonReader) reports
        var allowReader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow });
        try
        {
            JsonPath.Parse("$..*").Evaluate(ref allowReader);
            Assert.Fail("The evaluation must fail");
        }
        catch (ArgumentException ex)
        {
            Assert.Equal("reader", ex.ParamName);
        }
    }

    [Fact]
    public void Evaluate_ReaderWithIncompleteValueThrows()
    {
        var reader = new Utf8JsonReader("""{"a":[1,2"""u8, isFinalBlock: false, state: default);
        try
        {
            JsonPath.Parse("$.a").Evaluate(ref reader);
            Assert.Fail("The evaluation must fail");
        }
        catch (JsonException)
        {
        }

        var endReader = new Utf8JsonReader("[]"u8);
        endReader.Read();
        endReader.Read();
        try
        {
            JsonPath.Parse("$").Evaluate(ref endReader);
            Assert.Fail("The evaluation must fail");
        }
        catch (JsonException)
        {
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[1,2")]
    [InlineData("[1] 2")]
    [InlineData("[1] x")]
    [InlineData("[1,]")]
    [InlineData("{\"a\":1,}")]
    public void EvaluateStream_InvalidJsonThrows(string json)
    {
        var path = JsonPath.Parse("$..*");
        Assert.ThrowsAny<JsonException>(() => path.EvaluateStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).ToList());
        using var stream = OneByteStream.Create(Encoding.UTF8.GetBytes(json));
        Assert.ThrowsAny<JsonException>(() => path.EvaluateStream(stream).ToList());
        using var asyncStream = OneByteStream.Create(Encoding.UTF8.GetBytes(json));
        Assert.ThrowsAny<JsonException>(() => path.EvaluateStreamAsync(asyncStream).ToBlockingEnumerable().ToList());
    }

    [Theory]
    [InlineData("\uFEFF[1]")]
    [InlineData("  [1]  \n")]
    [InlineData("[ /* comment */ 1 // comment\n]")]
    [InlineData("[1,] ")]
    public void EvaluateStream_ReaderOptions(string json)
    {
        var options = new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true };
        var bytes = Encoding.UTF8.GetBytes(json);
        using var stream = OneByteStream.Create(bytes);
        Assert.Equal(["1"], JsonPath.Parse("$[*]").EvaluateStream(new MemoryStream(bytes), options).Select(match => match.Value!.ToJsonString()));
        Assert.Equal(["1"], JsonPath.Parse("$[*]").EvaluateStream(stream, options).Select(match => match.Value!.ToJsonString()));
    }

    [Fact]
    public void EvaluateStream_MultipleValues()
    {
        var options = new JsonReaderOptions { AllowMultipleValues = true };
        Assert.Equal(["1"], JsonPath.Parse("$[*]").EvaluateStream(new MemoryStream("[1] [2] {"u8.ToArray()), options).Select(match => match.Value!.ToJsonString()));
    }

    [Fact]
    public void EvaluateStream_ReturnsMatchesAsTheyAreRead()
    {
        // The data after the first match is invalid, but it is not read when the enumeration stops before it
        var json = Encoding.UTF8.GetBytes("""[{"id":1},{"id":2},""" + new string(' ', 100_000) + "invalid");
        Assert.Equal("1", JsonPath.Parse("$[*].id").EvaluateStream(new MemoryStream(json)).First().Value!.ToJsonString());
        Assert.ThrowsAny<JsonException>(() => JsonPath.Parse("$[*].id").EvaluateStream(new MemoryStream(json)).ToList());
    }

    [Fact]
    public async Task EvaluateStream_StopsAtTheFirstMatch()
    {
        // The data after the first match is in the same read, but it is not processed before the next match is requested
        var json = "[1,invalid]"u8.ToArray();
        Assert.Equal("1", JsonPath.Parse("$[*]").EvaluateStream(new MemoryStream(json)).First().Value!.ToJsonString());
        await foreach (var match in JsonPath.Parse("$[*]").EvaluateStreamAsync(new MemoryStream(json)))
        {
            Assert.Equal("1", match.Value!.ToJsonString());
            break;
        }

        Assert.ThrowsAny<JsonException>(() => JsonPath.Parse("$[*]").EvaluateStream(new MemoryStream(json)).ToList());
    }

    [Fact]
    public async Task EvaluateStream_ReturnsAMatchOnceItsValueIsComplete()
    {
        // The producer waits for the consumer after sending the first element: the match must come without another read
        string[] chunks = ["""[{"id":""", "1},"];
        using var stream = new ChunkStream(chunks);
        Assert.Equal("""{"id":1}""", JsonPath.Parse("$[*]").EvaluateStream(stream).First().Value!.ToJsonString());

        using var asyncStream = new ChunkStream(chunks);
        await foreach (var match in JsonPath.Parse("$[*]").EvaluateStreamAsync(asyncStream))
        {
            Assert.Equal("""{"id":1}""", match.Value!.ToJsonString());
            break;
        }
    }

    [Fact]
    public void EvaluateStream_LargeSelectedValueReadInSmallChunks()
    {
        // A selected value is only checked for completeness once the buffer is full, not after each read: checking it
        // after each one-byte read would scan it once per byte
        var json = Encoding.UTF8.GetBytes("{\"a\":[" + string.Join(',', Enumerable.Range(0, 100_000)) + "]}");
        using var stream = OneByteStream.Create(json);
        var match = Assert.Single(JsonPath.Parse("$.a").EvaluateStream(stream));
        Assert.HasCount(100_000, match.Value!.AsArray());

        using var lastStream = OneByteStream.Create(json);
        Assert.Equal("99999", Assert.Single(JsonPath.Parse("$.a[-1]").EvaluateStream(lastStream)).Value!.ToJsonString());
    }

    [Fact]
    public void EvaluateStream_LargeDocument()
    {
        using var stream = new GeneratedArrayStream(count: 200_000);
        var matches = new List<string>();
        foreach (var match in JsonPath.Parse("$[?@.id == 3 || @.id == 199999].name").EvaluateStream(stream))
        {
            matches.Add(match.Value!.GetValue<string>());
        }

        Assert.Equal(["item3", "item199999"], matches);
        Assert.True(stream.Position > 5_000_000, "The document is large");
    }

    [Fact]
    public async Task EvaluateStreamAsync_Cancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var stream = new MemoryStream("[1,2]"u8.ToArray());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var match in JsonPath.Parse("$[*]").EvaluateStreamAsync(stream, cancellationToken: cts.Token))
            {
                _ = match;
            }
        });
    }

    [Fact]
    public void EvaluateStream_NullStreamThrows()
    {
        Assert.Throws<ArgumentNullException>(() => JsonPath.Parse("$").EvaluateStream(null!));
        Assert.Throws<ArgumentNullException>(() => JsonPath.Parse("$").EvaluateStreamAsync(null!));
    }

    [Fact]
    public void DocumentationExample_EvaluateStream()
    {
        #region JsonPath_EvaluateStream
        // Any stream, such as a file or the body of an HTTP response
        using var stream = new MemoryStream("""{"orders":[{"id":1,"total":8},{"id":2,"total":120},{"id":3,"total":40}]}"""u8.ToArray());

        // Only the selected values, and the values a filter tests, are parsed: the document is never loaded in memory
        var ids = new List<int>();
        foreach (var match in JsonPath.Parse("$.orders[?@.total > 10].id").EvaluateStream(stream))
        {
            ids.Add(match.Value!.GetValue<int>());
        }

        Assert.Equal([2, 3], ids);
        #endregion
    }

    [Fact]
    public void DocumentationExample_EvaluateReader()
    {
        #region JsonPath_EvaluateReader
        var reader = new Utf8JsonReader("""{"store":{"book":[{"title":"A"},{"title":"B"}]}}"""u8);

        JsonPathResult result = JsonPath.Parse("$.store.book[*].title").Evaluate(ref reader);
        Assert.Equal(["$['store']['book'][0]['title']", "$['store']['book'][1]['title']"], result.Select(match => match.Path));
        #endregion
    }

    [Fact]
    public void DocumentationExample_ToJsonArray()
    {
        #region JsonPath_ToJsonArray
        var document = JsonNode.Parse("""{"items":[{"id":1,"tags":["a"]},{"id":2,"tags":["b","c"]}]}""");

        // ToJsonArray copies the matched values into a new array
        JsonArray tags = JsonPath.Parse("$.items[*].tags[*]").Evaluate(document).ToJsonArray();
        Assert.Equal("""["a","b","c"]""", tags.ToJsonString());
        #endregion
    }

    [Fact]
    public void DocumentationExample_ModifyMatches()
    {
        #region JsonPath_ModifyMatches
        var document = JsonNode.Parse("""{"items":[{"price":8},{"price":12}]}""");

        // With JsonNode, the matched values are the nodes of the document, not copies
        foreach (var match in JsonPath.Parse("$.items[?@.price > 10]").Evaluate(document))
        {
            match.Value!["discounted"] = true;
        }

        Assert.Equal("""{"items":[{"price":8},{"price":12,"discounted":true}]}""", document!.ToJsonString());
        #endregion
    }

    [Fact]
    public void DocumentationExample_NormalizedPaths()
    {
        #region JsonPath_NormalizedPaths
        var document = JsonNode.Parse("""{"teams":{"red team":{"members":["Alice","Bob"]}}}""");

        // Path is the normalized path of the match: names in brackets and quotes, non-negative indexes
        var match = JsonPath.Parse("$.teams.*.members[-1]").Evaluate(document)[0];
        Assert.Equal("$['teams']['red team']['members'][1]", match.Path);

        // A normalized path is itself a query that selects the same node
        Assert.Equal("Bob", JsonPath.Parse(match.Path).EvaluateValue(document)?.GetValue<string>());
        #endregion
    }

    [Fact]
    public void DocumentationExample_NameSelectors()
    {
        #region JsonPath_NameSelectors
        var document = JsonNode.Parse("""{"name":"Alice","first name":"Al","address":{"city":"Paris"}}""");
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        Assert.Equal("""["Alice"]""", Select("$.name"));
        Assert.Equal("""["Paris"]""", Select("$.address.city"));

        // Bracket notation accepts any member name, in single or double quotes
        Assert.Equal("""["Al"]""", Select("$['first name']"));
        Assert.Equal("""["Paris"]""", Select("""$["address"]["city"]"""));

        // A missing member selects nothing
        Assert.Equal("[]", Select("$.phone"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_WildcardSelector()
    {
        #region JsonPath_WildcardSelector
        var document = JsonNode.Parse("""{"sizes":{"small":1,"large":3},"tags":["a","b"],"count":2}""");
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // The values of the members of an object, or the elements of an array
        Assert.Equal("[1,3]", Select("$.sizes.*"));
        Assert.Equal("""["a","b"]""", Select("$.tags[*]"));

        // A number, a string, a Boolean or null has no children
        Assert.Equal("[]", Select("$.count.*"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_IndexSelectors()
    {
        #region JsonPath_IndexSelectors
        var document = JsonNode.Parse("""["a","b","c","d"]""");
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        Assert.Equal("""["a"]""", Select("$[0]"));

        // A negative index counts from the end of the array
        Assert.Equal("""["d"]""", Select("$[-1]"));

        // An index outside the array selects nothing
        Assert.Equal("[]", Select("$[10]"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_SliceSelectors()
    {
        #region JsonPath_SliceSelectors
        var document = JsonNode.Parse("""[0,1,2,3,4,5]""");
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // [start:end:step]; start is included, end is excluded
        Assert.Equal("[1,2]", Select("$[1:3]"));
        Assert.Equal("[0,1]", Select("$[:2]"));
        Assert.Equal("[4,5]", Select("$[-2:]"));
        Assert.Equal("[0,2,4]", Select("$[::2]"));

        // A negative step walks the array backward
        Assert.Equal("[5,4,3,2,1,0]", Select("$[::-1]"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_MultipleSelectors()
    {
        #region JsonPath_MultipleSelectors
        var document = JsonNode.Parse("""{"id":7,"name":"Alice","tags":["a","b","c","d"]}""");
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // The results follow the order of the selectors
        Assert.Equal("""["Alice",7]""", Select("$['name','id']"));
        Assert.Equal("""["d","a","b"]""", Select("$.tags[-1, 0:2]"));

        // A node selected twice is returned twice
        Assert.Equal("""["a","a"]""", Select("$.tags[0, 0]"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_DescendantSegment()
    {
        #region JsonPath_DescendantSegment
        var document = JsonNode.Parse("""
            {
              "price": 1,
              "books": [{ "price": 8 }, { "price": 12, "parts": [{ "price": 5 }] }]
            }
            """);
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // The member, at any depth
        Assert.Equal("[1,8,12,5]", Select("$..price"));

        // Any selector works after .., here the first element of every array
        Assert.Equal("""[{"price":8},{"price":5}]""", Select("$..[0]"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_FilterComparisons()
    {
        #region JsonPath_FilterComparisons
        var document = JsonNode.Parse("""
            {
              "books": [
                { "title": "A", "price": 8, "category": "fiction" },
                { "title": "B", "price": 12, "category": "science" },
                { "title": "C", "price": 25, "category": "fiction" }
              ]
            }
            """);
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // @ is the node being tested: here, each book
        Assert.Equal("""["A","B"]""", Select("$.books[?@.price < 20].title"));
        Assert.Equal("""["A","C"]""", Select("$.books[?@.category == 'fiction'].title"));

        // && (and), || (or), ! (not) and parentheses combine the tests
        Assert.Equal("""["A"]""", Select("$.books[?@.category == 'fiction' && @.price < 20].title"));
        Assert.Equal("""["B"]""", Select("$.books[?!(@.category == 'fiction')].title"));

        // Parentheses around the whole test are allowed, as in other JSONPath dialects
        Assert.Equal("""["A","B"]""", Select("$.books[?(@.price < 20)].title"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_FilterExistence()
    {
        #region JsonPath_FilterExistence
        var document = JsonNode.Parse("""
            [
              { "name": "A", "enabled": true },
              { "name": "B", "enabled": false },
              { "name": "C" }
            ]
            """);
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // A query alone tests whether the member exists, whatever its value
        Assert.Equal("""["A","B"]""", Select("$[?@.enabled].name"));
        Assert.Equal("""["C"]""", Select("$[?!@.enabled].name"));

        // Compare with true to test the value
        Assert.Equal("""["A"]""", Select("$[?@.enabled == true].name"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_FilterRootAndNested()
    {
        #region JsonPath_FilterRootAndNested
        var document = JsonNode.Parse("""
            {
              "maxPrice": 10,
              "orders": [
                { "id": 1, "lines": [{ "price": 4 }, { "price": 15 }] },
                { "id": 2, "lines": [{ "price": 9 }] }
              ]
            }
            """);
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // $ refers to the root of the document from inside a filter
        Assert.Equal("[4,9]", Select("$.orders[*].lines[?@.price <= $.maxPrice].price"));

        // A filter inside a filter: the orders that have at least one line above 10
        Assert.Equal("[1]", Select("$.orders[?@.lines[?@.price > 10]].id"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_FilterObjectMembers()
    {
        #region JsonPath_FilterObjectMembers
        var document = JsonNode.Parse("""{"users":{"alice":{"age":31},"bob":{"age":25}}}""");

        // On an object, a filter tests the value of every member
        var result = JsonPath.Parse("$.users[?@.age > 30]").Evaluate(document);
        Assert.Equal(["$['users']['alice']"], result.Select(match => match.Path));
        #endregion
    }

    [Fact]
    public void DocumentationExample_ComparisonRules()
    {
        #region JsonPath_ComparisonRules
        var document = JsonNode.Parse("""
            [
              { "id": 1, "value": 1 },
              { "id": 2, "value": 1.0 },
              { "id": 3, "value": "1" },
              { "id": 4, "value": [1, 2] },
              { "id": 5 }
            ]
            """);
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // Numbers compare by value; values of different types are never equal
        Assert.Equal("[1,2]", Select("$[?@.value == 1].id"));

        // Arrays and objects compare deeply: here, with the value of the fourth element
        Assert.Equal("[4]", Select("$[?@.value == $[3].value].id"));

        // A missing member is only equal to another missing member, and is not less or greater than anything
        Assert.Equal("[5]", Select("$[?@.value == @.missing].id"));
        Assert.Equal("[]", Select("$[?@.value < @.missing || @.value > @.missing].id"));
        #endregion
    }

    [Fact]
    public void Evaluate_JsonElement_ObjectEquality_UsesMemberNamesAndNestedValues()
    {
        using var document = JsonDocument.Parse("""
            [
              {"a":1,"nested":{"x":[1,2]}},
              {"nested":{"x":[1.0,2]},"a":1},
              {"a":1,"nested":{"x":[1,3]}},
              {"a":1},
              {"A":1,"nested":{"x":[1,2]}}
            ]
            """);

        var result = JsonPath.Parse("$[?@ == $[0]]").Evaluate(document);

        Assert.Equal(2, result.Count);
    }

    [Theory]
    [InlineData("""["ab", "a\u0062", "\u0061b"]""")]
    [InlineData("""["a\\b", "a\\\\b", "a/b", "a\/b", "\"", "'", "\t", "\u0000"]""")]
    [InlineData("""["", "a", "ab", "abc", "abcd", "abcde", "abcdefg", "abcdefgh", "abcdefghi", "abcdefghabcdefgh", "abcdefghabcdefghi"]""")]
    [InlineData("""["é", "\u00e9", "e\u0301", "名前", "名", "😀", "\uD83D\uDE00"]""")]
    [InlineData("""["a", "a", "b", "a"]""")]
    public void Evaluate_JsonElement_RepeatedPropertyNames(string names)
    {
        // The names are written as they are in the JSON text, so that their escape sequences are kept
        using var namesDocument = JsonDocument.Parse(names);
        AssertPropertyNames(namesDocument.RootElement.EnumerateArray().Select(name => name.GetRawText()), objectCount: 30);
    }

    [Fact]
    public void Evaluate_JsonElement_LongPropertyNames()
    {
        var names = Enumerable.Range(60, 10).SelectMany(length => new[] { new string('a', length), new string('é', length / 2), new string('名', length / 3), new string('a', length - 1) + "b" });
        AssertPropertyNames(names.Select(name => $"\"{name}\""), objectCount: 5);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5000)]
    public void Evaluate_JsonElement_ManyDistinctPropertyNames(int repeatedNameCount)
    {
        // The evaluation stops sharing the names when they do not repeat, so the repeated ones come first
        var repeated = Enumerable.Repeat("\"repeated\"", repeatedNameCount);
        var distinct = Enumerable.Range(0, 3000).Select(i => string.Create(CultureInfo.InvariantCulture, $"\"name{i}\""));
        AssertPropertyNames([.. repeated, .. distinct], objectCount: 2);
    }

    private static void AssertPropertyNames(IEnumerable<string> jsonNames, int objectCount)
    {
        var obj = "{" + string.Join(',', jsonNames.Select(name => name + ":0")) + "}";
        using var document = JsonDocument.Parse("[" + string.Join(',', Enumerable.Repeat(obj, objectCount)) + "]");

        var expected = document.RootElement.EnumerateArray().SelectMany(item => item.EnumerateObject().Select(property => property.Name)).ToArray();
        var matches = JsonPath.Parse("$[*][*]").Evaluate(document);
        Assert.Equal(expected.Length, matches.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            // The path selects the property by its name, which is the only name selector of the path
            var path = matches[i].Path;
            Assert.Equal($"$[{(i / (expected.Length / objectCount)).ToString(CultureInfo.InvariantCulture)}]{GetNormalizedName(expected[i])}", path);
        }

        // The paths of the last object, which are the ones made of shared names, select one node
        foreach (var match in matches.Skip(Math.Max(0, matches.Count - 50)))
        {
            Assert.Equal(match.Path, Assert.Single(JsonPath.Parse(match.Path).Evaluate(document)).Path);
        }

        // The path the library writes for a name that does not come from a document
        static string GetNormalizedName(string name) => Assert.Single(JsonPath.Parse("$.*").Evaluate(new JsonObject { [name] = 0 })).Path[1..];
    }

    [Fact]
    public void PropertyNameCache_SharesRepeatedNames()
    {
        using var document = JsonDocument.Parse("""[{"name":0,"名前":0,"a\u0062":0},{"name":0,"名前":0,"a\u0062":0}]""");
        var first = document.RootElement[0].EnumerateObject().ToArray();
        var second = document.RootElement[1].EnumerateObject().ToArray();
        var cache = new PropertyNameCache();
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal("name", cache.GetName(first[0]));
        }

        Assert.Same(cache.GetName(first[0]), cache.GetName(second[0]));
        Assert.Same(cache.GetName(first[1]), cache.GetName(second[1]));
        Assert.Equal("名前", cache.GetName(second[1]));
        Assert.Equal("ab", cache.GetName(first[2]));
        Assert.Equal("ab", cache.GetName(second[2]));
    }

    [Fact]
    public void PropertyNameCache_InvalidUtf8Throws()
    {
        using var document = JsonDocument.Parse((byte[])[.. "{\"a\":0,\""u8, 0xFF, .. "\":0}"u8]);
        var properties = document.RootElement.EnumerateObject().ToArray();
        var cache = new PropertyNameCache();
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal("a", cache.GetName(properties[0]));
            Assert.Throws<InvalidOperationException>(() => cache.GetName(properties[1]));
        }
    }

    [Fact]
    public void Evaluate_JsonElement_ObjectEquality_DuplicateNamesUseLastValue()
    {
        using var document = JsonDocument.Parse("""[{"a":1,"a":2},{"a":2}]""");

        var result = JsonPath.Parse("$[?@ == $[0]]").Evaluate(document);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void DocumentationExample_FunctionLengthAndCount()
    {
        #region JsonPath_FunctionLengthAndCount
        var document = JsonNode.Parse("""
            [
              { "name": "Al", "tags": ["a", "b", "c"], "address": { "city": "Paris", "zip": "75001" } },
              { "name": "Alice", "tags": ["a"], "address": { "city": "Lyon" } }
            ]
            """);
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // length(): the number of characters of a string, of elements of an array, of members of an object
        Assert.Equal("""["Alice"]""", Select("$[?length(@.name) > 3].name"));
        Assert.Equal("""["Al"]""", Select("$[?length(@.tags) >= 2].name"));
        Assert.Equal("""["Al"]""", Select("$[?length(@.address) == 2].name"));

        // count(): the number of nodes a query selects
        Assert.Equal("""["Al"]""", Select("$[?count(@.tags[?@ == 'a' || @ == 'b']) == 2].name"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_FunctionMatchAndSearch()
    {
        #region JsonPath_FunctionMatchAndSearch
        var document = JsonNode.Parse("""[{ "code": "AB-12" }, { "code": "AB-123" }, { "code": "XAB-1" }]""");
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // match(): the whole string matches the pattern
        Assert.Equal("""["AB-12"]""", Select("$[?match(@.code, 'AB-[0-9]{2}')].code"));

        // search(): the pattern matches a part of the string
        Assert.Equal("""["AB-12","AB-123","XAB-1"]""", Select("$[?search(@.code, 'AB-[0-9]')].code"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_FunctionValue()
    {
        #region JsonPath_FunctionValue
        var document = JsonNode.Parse("""
            [
              { "name": "A", "labels": [{ "key": "env", "value": "prod" }] },
              { "name": "B", "labels": [{ "key": "env", "value": "test" }, { "key": "team", "value": "web" }] }
            ]
            """);
        string Select(string query) => JsonPath.Parse(query).Evaluate(document).ToJsonArray().ToJsonString();

        // value() turns a query that selects one node into a value that can be compared
        Assert.Equal("""["A"]""", Select("$[?value(@.labels[?@.key == 'env'].value) == 'prod'].name"));

        // When the query selects no node or several nodes, value() has no value: B has two labels
        Assert.Equal("""["A"]""", Select("$[?value(@.labels[*].key) == 'env'].name"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_InvalidQueries()
    {
        #region JsonPath_InvalidQueries
        // Well-formed and valid queries only: these look plausible but are rejected
        Assert.False(JsonPath.TryParse("$.store.book[(@.length-1)]", out _)); // script expressions are not JSONPath
        Assert.False(JsonPath.TryParse("$[?@.price = 10]", out _));            // the equality operator is ==
        Assert.False(JsonPath.TryParse("$[?!@.a == 1]", out _));               // write !(@.a == 1)
        Assert.False(JsonPath.TryParse("$[?length(@.*) > 1]", out _));         // length() takes a single value
        Assert.False(JsonPath.TryParse("$[?count(@.*)]", out _));              // count() returns a number, not a test
        Assert.False(JsonPath.TryParse("$[?upper(@.name) == 'A']", out _));    // unknown function
        Assert.False(JsonPath.TryParse("$[?@.name =~ /^A/]", out _));          // use match() or search()
        #endregion
    }

    [Fact]
    public void DocumentationExample_LengthIsAMemberName()
    {
        #region JsonPath_LengthIsAMemberName
        var document = JsonNode.Parse("""{"books":[{"title":"A"},{"title":"B"}]}""");

        // .length selects a member named "length", not the length of the array
        Assert.Empty(JsonPath.Parse("$.books.length").Evaluate(document));

        // Count the matches instead
        Assert.HasCount(2, JsonPath.Parse("$.books[*]").Evaluate(document));
        #endregion
    }

    [Fact]
    public void DocumentationExample_StrictModeScope()
    {
        #region JsonPath_StrictModeScope
        var document = JsonNode.Parse("""{"items":[{"id":1},{"id":2,"tag":"new"}]}""");

        // Filters and descendant segments test nodes: a missing member is not an error, even in strict mode
        var tagged = JsonPath.Parse("$.items[?@.tag == 'new'].id").Evaluate(document, JsonPathEvaluationMode.Strict);
        Assert.Single(tagged);
        var tags = JsonPath.Parse("$..tag").Evaluate(document, JsonPathEvaluationMode.Strict);
        Assert.Single(tags);

        // A name, index, wildcard, slice or filter selector that does not apply to the node throws
        var exception = Assert.Throws<JsonPathEvaluationException>(
            () => JsonPath.Parse("$.items[*].tag").Evaluate(document, JsonPathEvaluationMode.Strict));
        Assert.Equal("Path error at $['items'][0]: Object member 'tag' does not exist", exception.Message);
        #endregion
    }

    [Fact]
    public void Evaluate_RootOnly()
    {
        var doc = JsonNode.Parse("""{"a": 1}""");
        var path = JsonPath.Parse("$");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("$", result[0].Path);
    }

    [Fact]
    public void Evaluate_NameSelector_DotNotation()
    {
        var doc = JsonNode.Parse("""{"a": "hello"}""");
        var path = JsonPath.Parse("$.a");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("hello", result[0].Value!.GetValue<string>());
        Assert.Equal("$['a']", result[0].Path);
    }

    [Fact]
    public void Evaluate_JsonNode_CanEvaluateFromRoot()
    {
        var doc = JsonNode.Parse("""{"a": {"b": "hello"}}""");
        var path = JsonPath.Parse("$.a.b");

        var result = doc.Evaluate(path);
        var value = doc.EvaluateValue(path);

        Assert.Single(result);
        Assert.Equal("$['a']['b']", result[0].Path);
        Assert.Equal("hello", result[0].Value!.GetValue<string>());
        Assert.Equal("hello", value!.GetValue<string>());
        Assert.Throws<JsonPathEvaluationException>(() => doc.Evaluate(JsonPath.Parse("$.missing"), JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void Evaluate_JsonDocument_CanEvaluateFromRoot()
    {
        using var doc = JsonDocument.Parse("""{"a": ["x", "y"]}""");
        var path = JsonPath.Parse("$.a[1]");

        var result = doc.Evaluate(path);
        var value = doc.EvaluateValue(path);

        Assert.Single(result);
        Assert.Equal("$['a'][1]", result[0].Path);
        Assert.Equal("y", result[0].Value.GetString());
        Assert.Equal("y", value?.GetString());
    }

    [Fact]
    public void Evaluate_JsonElement_CanEvaluateFromPathAndRoot()
    {
        using var doc = JsonDocument.Parse("""{"a": [{"b": "x"}, {"b": "y"}]}""");
        var root = doc.RootElement;
        var path = JsonPath.Parse("$.a[1].b");

        var pathResult = path.Evaluate(root);
        var rootResult = root.Evaluate(path);
        var pathValue = path.EvaluateValue(root);
        var rootValue = root.EvaluateValue(path);

        Assert.Single(pathResult);
        Assert.Single(rootResult);
        Assert.Equal("$['a'][1]['b']", pathResult[0].Path);
        Assert.Equal("$['a'][1]['b']", rootResult[0].Path);
        Assert.Equal("y", pathResult[0].Value.GetString());
        Assert.Equal("y", rootResult[0].Value.GetString());
        Assert.Equal("y", pathValue?.GetString());
        Assert.Equal("y", rootValue?.GetString());
        Assert.Throws<JsonPathEvaluationException>(() => root.Evaluate(JsonPath.Parse("$.missing"), JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void Evaluate_JsonElement_NullValueReturnsJsonNullElement()
    {
        using var doc = JsonDocument.Parse("""{"a": null}""");
        var path = JsonPath.Parse("$.a");

        var value = doc.RootElement.EvaluateValue(path);

        Assert.NotNull(value);
        Assert.Equal(JsonValueKind.Null, value.Value.ValueKind);
    }

    [Fact]
    public void Evaluate_JsonElement_SelectorsFiltersAndFunctions()
    {
        using var doc = JsonDocument.Parse("""
            {
              "items": [
                { "name": "foo", "price": 8, "tags": ["a", "b"] },
                { "name": "bar", "price": 12, "tags": ["c"] },
                { "name": "foobar", "price": 7, "tags": ["d"] }
              ],
              "metadata": { "title": "Catalog" }
            }
            """);

        var root = doc.RootElement;

        var wildcardResult = JsonPath.Parse("$.items[*].name").Evaluate(root);
        Assert.Equal(3, wildcardResult.Count);
        Assert.Equal("foo", wildcardResult[0].Value.GetString());
        Assert.Equal("bar", wildcardResult[1].Value.GetString());
        Assert.Equal("foobar", wildcardResult[2].Value.GetString());

        var descendantValue = root.EvaluateValue(JsonPath.Parse("$..title"));
        Assert.Equal("Catalog", descendantValue?.GetString());

        var sliceResult = JsonPath.Parse("$.items[0:3:2].name").Evaluate(root);
        Assert.Equal(2, sliceResult.Count);
        Assert.Equal("foo", sliceResult[0].Value.GetString());
        Assert.Equal("foobar", sliceResult[1].Value.GetString());

        var filterResult = JsonPath.Parse("$.items[?@.price < 10].name").Evaluate(root);
        Assert.Equal(2, filterResult.Count);
        Assert.Equal("foo", filterResult[0].Value.GetString());
        Assert.Equal("foobar", filterResult[1].Value.GetString());

        var functionResult = JsonPath.Parse("$.items[?length(@.tags) > 1].name").Evaluate(root);
        Assert.Single(functionResult);
        Assert.Equal("foo", functionResult[0].Value.GetString());
    }

    [Fact]
    public void Evaluate_NameSelector_BracketNotation()
    {
        var doc = JsonNode.Parse("""{"a": {"b": 42}}""");
        var path = JsonPath.Parse("$['a']['b']");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal(42, result[0].Value!.GetValue<int>());
    }

    [Fact]
    public void Evaluate_NameSelector_MissingMember()
    {
        var doc = JsonNode.Parse("""{"a": 1}""");
        var path = JsonPath.Parse("$.b");
        var result = path.Evaluate(doc);
        Assert.Empty(result);
    }

    [Fact]
    public void Evaluate_NameSelector_MissingMember_LaxMode()
    {
        var doc = JsonNode.Parse("""{"a": 1}""");
        var path = JsonPath.Parse("$.b");
        var result = path.Evaluate(doc, JsonPathEvaluationMode.Lax);
        Assert.Empty(result);
    }

    [Fact]
    public void Evaluate_NameSelector_MissingMember_StrictMode()
    {
        var doc = JsonNode.Parse("""{"a": 1}""");
        var path = JsonPath.Parse("$.b");
        var exception = Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(doc, JsonPathEvaluationMode.Strict));
        Assert.Contains("$", exception.Message);
    }

    [Fact]
    public void Evaluate_NameSelector_CaseInsensitiveObject_UsesOrdinalMatching()
    {
        var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        var doc = new JsonObject(options)
        {
            ["Name"] = 1,
        };

        Assert.Empty(JsonPath.Parse("$.name").Evaluate(doc));
        Assert.Equal("$['Name']", JsonPath.Parse("$.*").Evaluate(doc)[0].Path);
        Assert.Equal("$['Name']", JsonPath.Parse("$.Name").Evaluate(doc)[0].Path);
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$.name").Evaluate(doc, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void Evaluate_NameSelector_CaseInsensitiveInheritedOptions_UsesOrdinalMatching()
    {
        var doc = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true })
        {
            ["child"] = new JsonObject
            {
                ["Name"] = 1,
            },
        };

        Assert.Empty(JsonPath.Parse("$.child.name").Evaluate(doc));
        Assert.Equal("$['child']['Name']", JsonPath.Parse("$.child.Name").Evaluate(doc)[0].Path);
    }

    [Fact]
    public void Evaluate_FilterSelector_CaseInsensitiveObject_UsesOrdinalMatching()
    {
        var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        var doc = new JsonArray(options)
        {
            new JsonObject(options)
            {
                ["Name"] = 1,
            },
        };

        Assert.Empty(JsonPath.Parse("$[?@.name == 1]").Evaluate(doc));
        Assert.Single(JsonPath.Parse("$[?@.Name == 1]").Evaluate(doc));
    }

    [Fact]
    public void Evaluate_ObjectEquality_CaseInsensitiveObject_UsesOrdinalMatching()
    {
        var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        var doc = new JsonArray(options)
        {
            new JsonObject(options)
            {
                ["Name"] = 1,
            },
            new JsonObject(options)
            {
                ["name"] = 1,
            },
        };

        Assert.Single(JsonPath.Parse("$[?@ == $[0]]").Evaluate(doc));
    }

    [Fact]
    public void Evaluate_WrappedJsonValueDictionary_UsesFreshSnapshotPerEvaluation()
    {
        var data = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["a"] = 1,
        };
        JsonNode root = JsonValue.Create(data)!;
        var path = JsonPath.Parse("$.a");

        Assert.Equal(1, path.EvaluateValue(root)!.GetValue<int>());

        data["a"] = 2;
        data["b"] = 3;
        Assert.Equal(2, path.EvaluateValue(root)!.GetValue<int>());
        Assert.Equal(3, JsonPath.Parse("$.b").EvaluateValue(root)!.GetValue<int>());

        data.Remove("a");
        Assert.Null(path.EvaluateValue(root));
    }

    [Fact]
    public void Evaluate_ReusedJsonNodeNavigatorGetsFreshSnapshots()
    {
        var data = new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 };
        JsonNode root = JsonValue.Create(data)!;
        var navigator = JsonNodeNavigator.Instance;
        var path = JsonPath.Parse("$.a");
        Assert.Equal(1, path.EvaluateValue(root, navigator)!.GetValue<int>());
        data["a"] = 2;
        Assert.Equal(2, path.EvaluateValue(root, navigator)!.GetValue<int>());
        Assert.Equal(2, path.Evaluate(root, navigator)[0].Value!.GetValue<int>());
    }

    [Fact]
    public void Evaluate_WrappedJsonValueList_UsesFreshSnapshotPerEvaluation()
    {
        var data = new List<int> { 1 };
        JsonNode root = JsonValue.Create(data)!;
        var path = JsonPath.Parse("$[*]");

        Assert.Equal([1], path.Evaluate(root).Select(match => match.Value!.GetValue<int>()));

        data.Add(2);
        Assert.Equal([1, 2], path.Evaluate(root).Select(match => match.Value!.GetValue<int>()));

        data.RemoveAt(0);
        Assert.Equal([2], path.Evaluate(root).Select(match => match.Value!.GetValue<int>()));
    }

    [Fact]
    public void Evaluate_WrappedJsonValue_DetachedMatchMutationDoesNotAffectNextEvaluation()
    {
        var data = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["a"] = 2,
        };
        JsonNode root = JsonValue.Create(data)!;
        var path = JsonPath.Parse("$.a");

        var result = path.EvaluateValue(root)!;
        ((JsonObject)result.Parent!)["a"] = 99;

        Assert.Equal(2, path.EvaluateValue(root)!.GetValue<int>());
        Assert.Equal(2, data["a"]);
    }

    [Fact]
    public void Evaluate_WildcardSelector_Array()
    {
        var doc = JsonNode.Parse("""[1, 2, 3]""");
        var path = JsonPath.Parse("$[*]");
        var result = path.Evaluate(doc);
        Assert.Equal(3, result.Count);
        Assert.Equal(1, result[0].Value!.GetValue<int>());
        Assert.Equal(2, result[1].Value!.GetValue<int>());
        Assert.Equal(3, result[2].Value!.GetValue<int>());
    }

    [Fact]
    public void Evaluate_IndexSelector_Positive()
    {
        var doc = JsonNode.Parse("""["a", "b", "c"]""");
        var path = JsonPath.Parse("$[1]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("b", result[0].Value!.GetValue<string>());
        Assert.Equal("$[1]", result[0].Path);
    }

    [Fact]
    public void Evaluate_IndexSelector_Negative()
    {
        var doc = JsonNode.Parse("""["a", "b", "c"]""");
        var path = JsonPath.Parse("$[-1]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("c", result[0].Value!.GetValue<string>());
        Assert.Equal("$[2]", result[0].Path);
    }

    [Fact]
    public void Evaluate_IndexSelector_OutOfRange()
    {
        var doc = JsonNode.Parse("""["a"]""");
        var path = JsonPath.Parse("$[5]");
        var result = path.Evaluate(doc);
        Assert.Empty(result);
    }

    [Fact]
    public void Evaluate_IndexSelector_OutOfRange_StrictMode()
    {
        var doc = JsonNode.Parse("""["a"]""");
        var path = JsonPath.Parse("$[5]");
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(doc, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void Evaluate_NameSelector_RequiresObject_StrictMode()
    {
        var doc = JsonNode.Parse("""["a"]""");
        var path = JsonPath.Parse("$.a");
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(doc, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void EvaluateValue_NameSelector_MissingMember_LaxMode()
    {
        var doc = JsonNode.Parse("""{"a": 1}""");
        var path = JsonPath.Parse("$.b");
        var result = path.EvaluateValue(doc, JsonPathEvaluationMode.Lax);
        Assert.Null(result);
    }

    [Fact]
    public void EvaluateValue_NameSelector_MissingMember_StrictMode()
    {
        var doc = JsonNode.Parse("""{"a": 1}""");
        var path = JsonPath.Parse("$.b");
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(doc, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void Evaluate_SliceSelector_Default()
    {
        var doc = JsonNode.Parse("""["a", "b", "c", "d", "e"]""");
        var path = JsonPath.Parse("$[1:3]");
        var result = path.Evaluate(doc);
        Assert.Equal(2, result.Count);
        Assert.Equal("b", result[0].Value!.GetValue<string>());
        Assert.Equal("c", result[1].Value!.GetValue<string>());
    }

    [Fact]
    public void Evaluate_SliceSelector_WithStep()
    {
        var doc = JsonNode.Parse("""["a", "b", "c", "d", "e"]""");
        var path = JsonPath.Parse("$[0:5:2]");
        var result = path.Evaluate(doc);
        Assert.Equal(3, result.Count);
        Assert.Equal("a", result[0].Value!.GetValue<string>());
        Assert.Equal("c", result[1].Value!.GetValue<string>());
        Assert.Equal("e", result[2].Value!.GetValue<string>());
    }

    [Fact]
    public void Evaluate_SliceSelector_Reverse()
    {
        var doc = JsonNode.Parse("""["a", "b", "c"]""");
        var path = JsonPath.Parse("$[::-1]");
        var result = path.Evaluate(doc);
        Assert.Equal(3, result.Count);
        Assert.Equal("c", result[0].Value!.GetValue<string>());
        Assert.Equal("b", result[1].Value!.GetValue<string>());
        Assert.Equal("a", result[2].Value!.GetValue<string>());
    }

    [Fact]
    public void Evaluate_FilterSelector_Existence()
    {
        var doc = JsonNode.Parse("""[{"a": 1}, {"b": 2}, {"a": 3}]""");
        var path = JsonPath.Parse("$[?@.a]");
        var result = path.Evaluate(doc);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Evaluate_FilterSelector_Comparison()
    {
        var doc = JsonNode.Parse("""[{"a": 1}, {"a": 5}, {"a": 3}]""");
        var path = JsonPath.Parse("$[?@.a > 2]");
        var result = path.Evaluate(doc);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Evaluate_FilterSelector_LogicalAnd()
    {
        var doc = JsonNode.Parse("""[{"a": 1, "b": 2}, {"a": 5}, {"a": 3, "b": 4}]""");
        var path = JsonPath.Parse("$[?@.a > 2 && @.b]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_FilterSelector_LogicalOr()
    {
        var doc = JsonNode.Parse("""[{"a": 1}, {"b": 2}, {"c": 3}]""");
        var path = JsonPath.Parse("$[?@.a || @.b]");
        var result = path.Evaluate(doc);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Evaluate_FilterSelector_Not()
    {
        var doc = JsonNode.Parse("""[{"a": 1}, {"b": 2}]""");
        var path = JsonPath.Parse("$[?!@.a]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_DescendantSegment_Name()
    {
        var doc = JsonNode.Parse("""{"a": {"b": {"c": 1}}, "c": 2}""");
        var path = JsonPath.Parse("$..c");
        var result = path.Evaluate(doc);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Evaluate_DescendantSegment_Wildcard()
    {
        var doc = JsonNode.Parse("""{"a": [1, 2]}""");
        var path = JsonPath.Parse("$..*");
        var result = path.Evaluate(doc);
        Assert.Equal(3, result.Count); // [1,2], 1, 2
    }

    [Theory]
    // The selectors apply in their order at each node, whatever the order of the properties
    [InlineData("$..['b','a']", """{"a":1,"b":2,"c":{"b":3,"a":4}}""", "$['b']=2 $['a']=1 $['c']['b']=3 $['c']['a']=4")]
    [InlineData("$..['a','a']", """{"a":1,"x":{"a":2}}""", "$['a']=1 $['a']=1 $['x']['a']=2 $['x']['a']=2")]
    [InlineData("$..['missing','a']", """{"a":{"a":1}}""", "$['a']={\"a\":1} $['a']['a']=1")]
    [InlineData("$..['a','b']", """{"a":{"b":{"a":1}},"b":[{"a":2},{"b":3}]}""", "$['a']={\"b\":{\"a\":1}} $['b']=[{\"a\":2},{\"b\":3}] $['a']['b']={\"a\":1} $['a']['b']['a']=1 $['b'][0]['a']=2 $['b'][1]['b']=3")]
    [InlineData("$..['b',*,'a',0]", """{"a":[10,20],"b":{"a":1}}""", "$['b']={\"a\":1} $['a']=[10,20] $['b']={\"a\":1} $['a']=[10,20] $['a'][0]=10 $['a'][1]=20 $['a'][0]=10 $['b']['a']=1 $['b']['a']=1")]
    [InlineData("$..['a',?@ == 1]", """{"x":1,"a":{"a":1}}""", "$['a']={\"a\":1} $['x']=1 $['a']['a']=1 $['a']['a']=1")]
    [InlineData("$..['it\\'s','a b','\\u00e9']", """{"\u00e9":1,"a b":2,"it's":{"a b":3}}""", "$['it\\'s']={\"a b\":3} $['a b']=2 $['\u00e9']=1 $['it\\'s']['a b']=3")]
    [InlineData("$..['a','b'].c", """{"a":{"c":1},"b":{"c":2},"d":[{"b":{"c":3}}]}""", "$['a']['c']=1 $['b']['c']=2 $['d'][0]['b']['c']=3")]
    [InlineData("$..['a','b']", """[1,"a",{"b":null,"a":true}]""", "$[2]['a']=true $[2]['b']=null")]
    public void Evaluate_DescendantSegment_NameSelectors(string query, string json, string expected)
    {
        var path = JsonPath.Parse(query);
        static string Format(string? path, string? value) => path + "=" + (value ?? "null");

        Assert.Equal(expected, string.Join(' ', path.Evaluate(JsonNode.Parse(json)).Select(match => Format(match.Path, match.Value?.ToJsonString()))));
        Assert.Equal(expected, string.Join(' ', path.Evaluate(JsonNode.Parse(json), new EvaluationProbeNavigator()).Select(match => Format(match.Path, match.Value?.ToJsonString()))));
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, string.Join(' ', path.Evaluate(document).Select(match => Format(match.Path, match.Value.GetRawText()))));
        Assert.Equal(expected, string.Join(' ', path.Evaluate(document, JsonPathEvaluationMode.Strict).Select(match => Format(match.Path, match.Value.GetRawText()))));
        Assert.Equal(expected, string.Join(' ', path.Evaluate(JsonNode.Parse(json), JsonPathEvaluationMode.Strict).Select(match => Format(match.Path, match.Value?.ToJsonString()))));

        Assert.Equal(path.Evaluate(document)[0].Value.GetRawText(), path.EvaluateValue(document)?.GetRawText());
    }

    [Fact]
    public void Evaluate_DescendantSegment_NameSelectors_JsonElementDuplicateNamesUseLastValue()
    {
        // A name selector selects the last of duplicate members, while the walk visits all of them
        using var document = JsonDocument.Parse("""{"a":{"a":1},"b":0,"a":{"a":2},"x":[{"a":3,"a":4}]}""");

        foreach (var query in (string[])["$..a", "$..['a','a']", "$..['b','a']", "$..['b','a',*]"])
        {
            var path = JsonPath.Parse(query);
            var actual = path.Evaluate(document).Select(match => match.Path + "=" + match.Value.GetRawText()).ToArray();
            Assert.Equal(ExpectedDuplicateNameMatches(query), actual);
        }

        static string[] ExpectedDuplicateNameMatches(string query) => query switch
        {
            "$..a" => ["$['a']={\"a\":2}", "$['a']['a']=1", "$['a']['a']=2", "$['x'][0]['a']=4"],
            "$..['a','a']" => ["$['a']={\"a\":2}", "$['a']={\"a\":2}", "$['a']['a']=1", "$['a']['a']=1", "$['a']['a']=2", "$['a']['a']=2", "$['x'][0]['a']=4", "$['x'][0]['a']=4"],
            "$..['b','a']" => ["$['b']=0", "$['a']={\"a\":2}", "$['a']['a']=1", "$['a']['a']=2", "$['x'][0]['a']=4"],
            _ => ["$['b']=0", "$['a']={\"a\":2}", "$['a']={\"a\":1}", "$['b']=0", "$['a']={\"a\":2}", "$['x']=[{\"a\":3,\"a\":4}]",
                "$['a']['a']=1", "$['a']['a']=1", "$['a']['a']=2", "$['a']['a']=2", "$['x'][0]={\"a\":3,\"a\":4}", "$['x'][0]['a']=4", "$['x'][0]['a']=3", "$['x'][0]['a']=4"],
        };
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(40)]
    public void Evaluate_DescendantSegment_ManyNameSelectors_MatchesOneSelectorAtATime(int nameCount)
    {
        // Enough names to search them linearly, in a dictionary, and with matches that do not fit on the stack
        var names = Enumerable.Range(0, nameCount).Select(i => "p" + ((i * 7) % nameCount).ToString(CultureInfo.InvariantCulture)).ToArray();
        var root = new JsonArray();
        for (var record = 0; record < 3; record++)
        {
            var item = new JsonObject();
            for (var i = nameCount + 2; i >= 0; i--)
            {
                item["p" + i.ToString(CultureInfo.InvariantCulture)] = i % 5 is 0 ? new JsonObject { ["p0"] = i, ["q"] = new JsonArray(i) } : i;
            }

            root.Add(item);
        }

        var json = root.ToJsonString();
        var path = JsonPath.Parse("$..[" + string.Join(',', names.Select(name => "'" + name + "'")) + "]");
        var expected = path.Evaluate(JsonNode.Parse(json), new EvaluationProbeNavigator()).Select(match => match.Path + "=" + match.Value?.ToJsonString()).ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, path.Evaluate(JsonNode.Parse(json)).Select(match => match.Path + "=" + match.Value?.ToJsonString()));
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, path.Evaluate(document).Select(match => match.Path + "=" + match.Value.GetRawText()));
        var modified = JsonNode.Parse(json);
        Assert.InRange(path.Remove(modified), 1, expected.Length);
        Assert.Empty(path.Evaluate(modified));
    }

    [Fact]
    public void Evaluate_DescendantSegment_NameSelectors_Limits()
    {
        const string Json = """{"a":{"b":1,"a":2},"b":[{"b":3}]}""";
        var path = JsonPath.Parse("$..['b','a']");
        using var document = JsonDocument.Parse(Json);

        Assert.Equal(5, path.Evaluate(document, new JsonPathEvaluationOptions { MaximumResults = 5 }).Count);
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(document, new JsonPathEvaluationOptions { MaximumResults = 4 }));
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(JsonNode.Parse(Json), new JsonPathEvaluationOptions { MaximumResults = 4 }));
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(document, new JsonPathEvaluationOptions { MaximumWork = 5 }));
        Assert.Equal("[{\"b\":3}]", path.EvaluateValue(document)?.GetRawText());
        Assert.Equal("[{\"b\":3}]", path.EvaluateValue(JsonNode.Parse(Json))?.ToJsonString());

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => path.Evaluate(document, new JsonPathEvaluationOptions { CancellationToken = cancellation.Token }));
    }

    [Theory]
    [InlineData("$..x")]
    [InlineData("$..['x','y']")]
    [InlineData("$..*")]
    public void Evaluate_DescendantSegment_PrimitiveBeyondTheDepthLimit_Throws(string query)
    {
        // The deepest value is a primitive one level beyond the limit: it is still visited, so the limit applies
        static JsonNode Build(int depth)
        {
            JsonNode node = JsonValue.Create(1);
            for (var i = 0; i < depth; i++)
            {
                node = new JsonObject { ["a"] = node };
            }

            return node;
        }

        var path = JsonPath.Parse(query);
        _ = path.Evaluate(Build(JsonPathEvaluator.MaxRecursionDepth));
        var exception = Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(Build(JsonPathEvaluator.MaxRecursionDepth + 1)));
        Assert.Contains("$" + string.Concat(Enumerable.Repeat("['a']", JsonPathEvaluator.MaxRecursionDepth + 1)) + ".", exception.Message, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(Build(JsonPathEvaluator.MaxRecursionDepth + 1).ToJsonString(), new JsonDocumentOptions { MaxDepth = 1_000 });
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(document));
    }

    [Fact]
    public void Evaluate_MultipleSelectors()
    {
        var doc = JsonNode.Parse("""[0, 1, 2, 3, 4]""");
        var path = JsonPath.Parse("$[0, 2, 4]");
        var result = path.Evaluate(doc);
        Assert.Equal(3, result.Count);
        Assert.Equal(0, result[0].Value!.GetValue<int>());
        Assert.Equal(2, result[1].Value!.GetValue<int>());
        Assert.Equal(4, result[2].Value!.GetValue<int>());
    }

    [Fact]
    public void Evaluate_NullDocument()
    {
        var path = JsonPath.Parse("$");
        var result = path.Evaluate(default(JsonNode));
        Assert.Single(result);
        Assert.Null(result[0].Value);
        Assert.Equal("$", result[0].Path);
    }

    [Fact]
    public void Evaluate_NullMemberValue()
    {
        var doc = JsonNode.Parse("""{"a": null}""");
        var path = JsonPath.Parse("$.a");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Null(result[0].Value);
    }

    [Fact]
    public void Evaluate_FilterSelector_NullComparison()
    {
        var doc = JsonNode.Parse("""[{"a": null}, {"a": 1}]""");
        var path = JsonPath.Parse("$[?@.a == null]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_Function_Length()
    {
        var doc = JsonNode.Parse("""["a", "bb", "ccc"]""");
        var path = JsonPath.Parse("$[?length(@) > 1]");
        var result = path.Evaluate(doc);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Evaluate_Function_Count()
    {
        var doc = JsonNode.Parse("""[{"a": 1, "b": 2}, {"a": 1}]""");
        var path = JsonPath.Parse("$[?count(@.*) == 2]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_Function_Match()
    {
        var doc = JsonNode.Parse("""[{"a": "foo"}, {"a": "bar"}, {"a": "foobar"}]""");
        var path = JsonPath.Parse("""$[?match(@.a, "foo")]""");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("foo", result[0].Value!.AsObject()["a"]!.GetValue<string>());
    }

    [Fact]
    public void Evaluate_Function_Search()
    {
        var doc = JsonNode.Parse("""[{"a": "foo"}, {"a": "bar"}, {"a": "foobar"}]""");
        var path = JsonPath.Parse("""$[?search(@.a, "foo")]""");
        var result = path.Evaluate(doc);
        Assert.Equal(2, result.Count);
    }

    [Theory]
    [InlineData("match")]
    [InlineData("search")]
    public void Evaluate_Function_CatastrophicBacktrackingPattern_DoesNotThrow(string function)
    {
        // '(a|aa)+$' against a non-matching string is the classic exponential-backtracking case. Before
        // NonBacktracking it spun for the full timeout and then threw RegexMatchTimeoutException straight
        // out of Evaluate -- including in Lax mode, which documents that errors produce no match.
        var doc = JsonNode.Parse($$"""[{"s": "{{new string('a', 40)}}b"}]""");
        var path = JsonPath.Parse($"$[?{function}(@.s, '(a|aa)+$')]");

        var lax = path.Evaluate(doc, JsonPathEvaluationMode.Lax);
        var strict = path.Evaluate(doc, JsonPathEvaluationMode.Strict);

        Assert.Empty(lax);
        Assert.Empty(strict);
    }

    [Fact]
    public void Evaluate_Function_CatastrophicBacktrackingPattern_CompletesQuickly()
    {
        var array = new JsonArray();
        for (var i = 0; i < 50; i++)
        {
            array.Add(new JsonObject { ["s"] = new string('a', 40) + "b" });
        }

        var path = JsonPath.Parse("$[?match(@.s, '(a|aa)+$')]");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = path.Evaluate(array);
        stopwatch.Stop();

        Assert.Empty(result);

        // The old backtracking engine took ~5s per element, so 50 elements would have needed ~250s.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Evaluation took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void Evaluate_Function_Match_NonLiteralPattern_IsEvaluatedPerNode()
    {
        // The pattern comes from the document and differs per node, so the cached regex of one node must not be
        // used for the next.
        var doc = JsonNode.Parse("""[{"s": "foo", "p": "f.o"}, {"s": "bar", "p": "z.z"}, {"s": "baz", "p": "b.z"}]""");
        var path = JsonPath.Parse("$[?match(@.s, @.p)]");

        var result = path.Evaluate(doc);

        Assert.Equal(2, result.Count);
        Assert.Equal("foo", result[0].Value!.AsObject()["s"]!.GetValue<string>());
        Assert.Equal("baz", result[1].Value!.AsObject()["s"]!.GetValue<string>());
    }

    [Fact]
    public void Evaluate_Function_Match_NonLiteralPattern_AlternatingAcrossNodes()
    {
        // The cache keeps one pattern, so the nodes below alternate between hits and replacements, including
        // replacing a valid pattern with an invalid one and back.
        var doc = JsonNode.Parse("""
            [
              {"id": 0, "s": "foo", "p": "f.o"},
              {"id": 1, "s": "foo", "p": "f.o"},
              {"id": 2, "s": "bar", "p": "f.o"},
              {"id": 3, "s": "bar", "p": "b.r"},
              {"id": 4, "s": "foo", "p": "("},
              {"id": 5, "s": "foo", "p": "f.o"},
              {"id": 6, "s": "foo", "p": "b.r"},
              {"id": 7, "s": "bar", "p": "b.r"},
              {"id": 8, "s": "(", "p": "("}
            ]
            """);
        var path = JsonPath.Parse("$[?match(@.s, @.p)]");
        int[] expected = [0, 1, 3, 5, 7];

        var ids = path.Evaluate(doc).Select(match => match.Value!["id"]!.GetValue<int>()).ToArray();

        Assert.Equal(expected, ids);
    }

    [Fact]
    public void Evaluate_Function_Match_DocumentPattern_IsStableAcrossDocumentsAndThreads()
    {
        // The pattern is shared by every node of a document but differs between documents, so an entry cached
        // while evaluating one document must not answer for the other, even when both are evaluated at once.
        var items = string.Join(", ", Enumerable.Range(0, 50).Select(i => i % 2 is 0 ? "\"abc\"" : "\"xyz\""));
        var abc = JsonNode.Parse($$"""{"pattern": "a.c", "items": [{{items}}]}""");
        var xyz = JsonNode.Parse($$"""{"pattern": "x.z", "items": [{{items}}]}""");
        var path = JsonPath.Parse("$.items[?match(@, $.pattern)]");

        var results = new JsonPathResult[64];
        results[0] = path.Evaluate(abc);
        results[1] = path.Evaluate(xyz);
        Parallel.For(2, results.Length, i => results[i] = path.Evaluate(i % 2 is 0 ? abc : xyz));

        for (var i = 0; i < results.Length; i++)
        {
            var expected = i % 2 is 0 ? "abc" : "xyz";
            Assert.Equal(25, results[i].Count);
            Assert.All(results[i], match => Assert.Equal(expected, match.Value!.GetValue<string>()));
        }
    }

    [Fact]
    public void Evaluate_Function_Match_RegexCache_ReusesTheEntryForAnEqualPattern()
    {
        // A pattern read from the document is usually a new string instance for every node, so the cache must
        // compare patterns by value to ever hit.
        var func = new FunctionCallExpression("match", [], FunctionExpressionType.LogicalType);
        var pattern = "a.c";
        var equalPattern = new string(pattern.AsSpan());
        var built = new List<string>();
        string[] expectedBuilt = ["a.c", "x.z"];

        var first = func.GetOrCreateRegex(pattern, anchored: true, Factory);
        var second = func.GetOrCreateRegex(equalPattern, anchored: true, Factory);
        var other = func.GetOrCreateRegex("x.z", anchored: true, Factory);

        Assert.NotSame(pattern, equalPattern);
        Assert.Same(first, second);
        Assert.NotSame(first, other);
        Assert.Equal(expectedBuilt, built);

        FunctionCallExpression.RegexCacheEntry Factory(string p, bool _)
        {
            built.Add(p);
            return new FunctionCallExpression.RegexCacheEntry(regex: null);
        }
    }

    [Fact]
    public void Evaluate_Function_Match_RegexCache_KeepsSeveralPatternsAndEvictsTheOldest()
    {
        // Nodes whose patterns alternate between a few values must not recompile on every switch, yet a document
        // with many patterns must not grow the cache without bound.
        var func = new FunctionCallExpression("match", [], FunctionExpressionType.LogicalType);
        var built = new List<string>();
        var patterns = Enumerable.Range(0, FunctionCallExpression.RegexCacheCapacity).Select(i => "p" + i).ToArray();

        for (var round = 0; round < 3; round++)
        {
            foreach (var pattern in patterns)
            {
                func.GetOrCreateRegex(pattern, anchored: true, Factory);
            }
        }

        Assert.Equal(patterns, built);

        func.GetOrCreateRegex("new", anchored: true, Factory);
        func.GetOrCreateRegex(patterns[^1], anchored: true, Factory);
        func.GetOrCreateRegex(patterns[0], anchored: true, Factory);

        Assert.Equal([.. patterns, "new", patterns[0]], built);

        FunctionCallExpression.RegexCacheEntry Factory(string p, bool _)
        {
            built.Add(p);
            return new FunctionCallExpression.RegexCacheEntry(regex: null);
        }
    }

    [Fact]
    public void Evaluate_Function_Match_CachedRegex_IsStableAcrossReuseAndThreads()
    {
        // A parsed JsonPath is documented as reusable and thread-safe, and the regex cache is populated lazily.
        var doc = JsonNode.Parse("""[{"a": "foo"}, {"a": "bar"}, {"a": "foobar"}]""");
        var path = JsonPath.Parse("""$[?search(@.a, "foo")]""");

        Assert.Equal(2, path.Evaluate(doc).Count);
        Assert.Equal(2, path.Evaluate(doc).Count);

        var counts = new int[32];
        Parallel.For(0, counts.Length, i => counts[i] = path.Evaluate(doc).Count);
        Assert.All(counts, count => Assert.Equal(2, count));
    }

    [Fact]
    public void Evaluate_Function_Match_UnusablePatternIsCachedToo()
    {
        var doc = JsonNode.Parse("""[{"s": "aa"}, {"s": "bb"}]""");
        var path = JsonPath.Parse("$[?match(@.s, '(')]");

        Assert.Empty(path.Evaluate(doc));
        Assert.Empty(path.Evaluate(doc));
    }

    [Theory]
    // The pattern is written as it appears inside the JSONPath string literal, so a backslash intended for
    // the regex engine has to be escaped for the JSONPath lexer first.
    [InlineData("(")]                  // not a valid pattern at all
    [InlineData("a{2,1}")]             // invalid quantifier range
    [InlineData(@"(a)\\1")]            // backreference: not part of I-Regexp, unsupported by NonBacktracking
    [InlineData("(?=a)b")]             // lookahead: likewise
    public void Evaluate_Function_UnusablePattern_YieldsNoMatch(string pattern)
    {
        var doc = JsonNode.Parse("""[{"s": "aa"}]""");
        var path = JsonPath.Parse($"$[?match(@.s, '{pattern}')]");

        Assert.Empty(path.Evaluate(doc, JsonPathEvaluationMode.Lax));
        Assert.Empty(path.Evaluate(doc, JsonPathEvaluationMode.Strict));
    }

    [Theory]
    // RFC 9535 §2.4.6 has match() match the whole string. '$' would also match just before a final line feed,
    // so the anchors have to be \A and \z.
    [InlineData("a\n")]
    [InlineData("a\r\n")]
    [InlineData("a\r")]
    public void Evaluate_Function_Match_DoesNotAcceptAnUnmatchedTrailingNewLine(string value)
    {
        var doc = new JsonArray { value };

        Assert.Empty(JsonPath.Parse("$[?match(@, 'a')]").Evaluate(doc));
    }

    [Theory]
    // A supplementary character is one Unicode scalar value, not the two UTF-16 code units .NET stores it as.
    [InlineData(".", true)]
    [InlineData("..", false)]
    [InlineData("[\U0001F600]", true)]
    [InlineData("[\U0001F5FF-\U0001F601]", true)]
    [InlineData("[\U0001F601-\U0001F602]", false)]
    [InlineData("[^a]", true)]
    [InlineData("[^\U0001F600]", false)]
    [InlineData(@"\\p{So}", true)]
    [InlineData(@"\\P{So}", false)]
    [InlineData(@"\\p{Lu}", false)]
    public void Evaluate_Function_Match_TreatsASupplementaryCharacterAsOneScalarValue(string pattern, bool matches)
    {
        var doc = new JsonArray { "\U0001F600" };

        var result = JsonPath.Parse($"$[?match(@, '{pattern}')]").Evaluate(doc);

        Assert.Equal(matches ? 1 : 0, result.Count);
    }

    [Theory]
    // RFC 9485 §3 lists '^', '$' and the other characters .NET reads as metacharacters among the NormalChars,
    // and §4 gives an I-Regexp the semantics of an XSD regexp, where they stand for themselves.
    [InlineData("^a$", "^a$", true)]
    [InlineData("^a$", "a", false)]
    [InlineData("a$", "a$", true)]
    [InlineData("a$", "a", false)]
    public void Evaluate_Function_Match_TreatsCaretAndDollarAsLiterals(string pattern, string value, bool matches)
    {
        var doc = new JsonArray { value };

        var result = JsonPath.Parse($"$[?match(@, '{pattern}')]").Evaluate(doc);

        Assert.Equal(matches ? 1 : 0, result.Count);
    }

    [Theory]
    // Constructs .NET understands but that are no part of I-Regexp (RFC 9485 §3). Accepting them would let a
    // pattern mean one thing here and another in every other RFC 9535 implementation.
    [InlineData("(?i)a", "A")]
    [InlineData("(?:a)", "a")]
    [InlineData(@"\\d", "1")]
    [InlineData(@"\\w", "a")]
    [InlineData(@"\\s", " ")]
    [InlineData(@"\\p{IsBasicLatin}", "a")]
    [InlineData(@"\\x41", "A")]
    [InlineData("a**", "aa")]
    [InlineData("*a", "a")]
    [InlineData("[a", "a")]
    [InlineData("a]", "a]")]
    [InlineData("a)", "a")]
    [InlineData("[]", "")]
    [InlineData("[b-a]", "a")]
    [InlineData("a{2,1}", "aa")]
    [InlineData("[!--]", "-")]             // CCchar leaves out "-": unescaped, it cannot end a range
    [InlineData("[!--]", "!")]
    [InlineData("[---]", "-")]
    [InlineData("[a-z-[aeiou]]", "b")]     // character class subtraction
    [InlineData(@"[a-\\p{L}]", "a")]       // a category escape cannot end a range...
    [InlineData(@"[\\p{L}-a]", "a")]       // ...or start one
    [InlineData("[^]", "^")]               // ruled out by RFC 9485 §3 even though the grammar reads it as "[\^]"
    [InlineData(@"\\p{Cs}", "a")]          // not an IsCategory
    [InlineData(@"\\p{Lx}", "a")]
    [InlineData(@"\\p{IsGreek}", "\u03B1")]     // Unicode blocks
    [InlineData(@"\\p{L", "a")]
    [InlineData(@"\\pL", "a")]
    [InlineData(@"\\u0041", "A")]          // no code point escapes
    [InlineData(@"\\$", "$")]              // "$" is a NormalChar, so escaping it is not allowed
    [InlineData(@"\\i", "a")]              // XSD multi-character escapes
    [InlineData(@"[\\d]", "1")]
    [InlineData("a{,2}", "a")]             // the minimum of a range quantifier is mandatory
    [InlineData("a*?", "a")]               // no lazy quantifiers
    [InlineData("a{2}{3}", "aaaaaa")]
    [InlineData("a|*", "a")]
    [InlineData("{", "{")]
    [InlineData("}", "}")]
    [InlineData("a{1", "a")]
    [InlineData(@"\\", @"\")]
    [InlineData(@"[\\]", @"\")]
    public void Evaluate_Function_PatternOutsideIRegexp_YieldsNoMatch(string pattern, string value)
    {
        var doc = new JsonArray { value };

        Assert.Empty(JsonPath.Parse($"$[?match(@, '{pattern}')]").Evaluate(doc));
        Assert.Empty(JsonPath.Parse($"$[?search(@, '{pattern}')]").Evaluate(doc));
    }

    [Theory]
    // Valid I-Regexps that .NET cannot build an automaton for, or that the translation limits. The result of the
    // function is not known, so the evaluation reports it instead of selecting nothing.
    [InlineData("a{1000000}")]
    [InlineData("(a{100000}){100000}")]
    [InlineData("a{99999999999}")]
    public void Evaluate_Function_PatternBeyondTheLimits_Throws(string pattern)
    {
        var doc = new JsonArray { "aa" };
        var path = JsonPath.Parse($"$[?match(@, '{pattern}')]");

        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(doc, JsonPathEvaluationMode.Lax));
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(doc, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void Evaluate_Function_PatternWithTooManyAlternatives_Throws()
    {
        // .NET merges the alternatives into one character class, and reads this one out of its bounds
        var doc = new JsonArray { new JsonObject { ["value"] = "a", ["pattern"] = string.Concat(Enumerable.Repeat(@"|\P{Nd}", 3000)) } };
        foreach (var function in new[] { "match", "search" })
        {
            var path = JsonPath.Parse($"$[?{function}(@.value, @.pattern)]");
            var exception = Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(doc));
            Assert.Contains("too large", exception.Message);
        }

        // The class is smaller
        doc[0]!["pattern"] = string.Concat(Enumerable.Repeat(@"|\p{Nd}", 3000));
        Assert.Empty(JsonPath.Parse("$[?match(@.value, @.pattern)]").Evaluate(doc));
        doc[0]!["value"] = "1";
        Assert.Single(JsonPath.Parse("$[?match(@.value, @.pattern)]").Evaluate(doc));
    }

    [Theory]
    // The translation recurses once per group, so the depth has to be capped rather than left to the stack.
    [InlineData(8, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    [InlineData(100_000, false)]
    public void Evaluate_Function_Match_DeeplyNestedGroups_AreCappedInsteadOfOverflowingTheStack(int depth, bool isSupported)
    {
        var pattern = new string('(', depth) + "a" + new string(')', depth);
        var doc = new JsonArray { "a" };
        var path = JsonPath.Parse($"$[?match(@, '{pattern}')]");

        if (isSupported)
        {
            Assert.Single(path.Evaluate(doc));
        }
        else
        {
            Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(doc));
        }
    }

    [Theory]
    [InlineData(@"\\p{L}{1,50}")]
    [InlineData(@"\\p{L}{1,1000}")]
    [InlineData(@".{1,1000}")]
    [InlineData(@"[^0]{1,1000}")]
    [InlineData(@"[\\p{L}\\p{S}]{1,1000}")]
    public void Evaluate_Function_Match_LongQuantifierOnASet(string pattern)
    {
        // U+10400 is a letter and U+1F600 is a symbol
        var doc = new JsonArray { "aa", "a\U00010400b", new string('a', 1001), "" };
        var path = JsonPath.Parse($"$[?match(@, '{pattern}')]");

        Assert.Equal(["$[0]", "$[1]"], path.Evaluate(doc).Select(match => match.Path));
    }

    [Theory]
    [InlineData("[\U0001F600-\U0001F64F]", "\U0001F600", true)]
    [InlineData("[\U0001F600-\U0001F64F]", "\U0001F64F", true)]
    [InlineData("[\U0001F600-\U0001F64F]", "\U0001F650", false)]
    [InlineData("[^\U0001F600-\U0001F64F]", "\U0001F600", false)]
    [InlineData("[^\U0001F600-\U0001F64F]", "\U0001F650", true)]
    [InlineData("[^\U0001F600-\U0001F64F]", "a", true)]
    [InlineData("[^a]", "\U0001F600", true)]
    [InlineData("\U0001F600+", "\U0001F600\U0001F600", true)]
    [InlineData("\U0001F600+", "\U0001F600\U0001F601", false)]
    [InlineData("\U0001F600|\U0001F601", "\U0001F601", true)]
    [InlineData("[a\U00010000\U0010FFFF]{3}", "\U00010000a\U0010FFFF", true)]
    [InlineData(@"\\p{So}", "\U0001F600", true)]
    [InlineData(@"\\P{So}", "\U0001F600", false)]
    [InlineData(@"\\P{L}", "\U0001F600", true)]
    [InlineData(@"\\p{Lu}", "\U00010400", true)]
    [InlineData(@"\\p{Lu}", "\U00010428", false)]
    [InlineData(@"\\p{Lu}\\p{Ll}", "\U00010400\U00010428", true)]
    [InlineData(@"[^\\p{Lu}]", "\U00010428", true)]
    [InlineData(@"[^\\p{Lu}]", "\U00010400", false)]
    [InlineData(@"[\\P{Lu}\\p{Lu}]", "\U00010400", true)]
    [InlineData("[\\\\p{Lu}\U00010428]", "\U00010428", true)]
    [InlineData(@"\\p{Co}", "\U0010FFFD", true)]
    [InlineData(@"\\p{Cn}", "\U0010FFFF", true)]
    public void Evaluate_Function_Match_SupplementaryCharacters(string pattern, string value, bool expected)
    {
        Assert.Equal(expected ? 1 : 0, JsonPath.Parse($"$[?match(@, '{pattern}')]").Evaluate(new JsonArray { value }).Count);
    }

    [Theory]
    // .NET does not match an empty string with "(?:a+|){2}"
    [InlineData("(a+|){2}", "", true)]
    [InlineData("(a+|){2,4}", "aa", true)]
    [InlineData("a(b+|){2}", "a", true)]
    [InlineData("(()+(b+||)+)", "", true)]
    [InlineData("(a+|){2}", "b", false)]
    public void Evaluate_Function_Match_RepeatedGroupWithAnEmptyBranch(string pattern, string value, bool expected)
    {
        Assert.Equal(expected ? 1 : 0, JsonPath.Parse($"$[?match(@, '{pattern}')]").Evaluate(new JsonArray { value }).Count);
        Assert.Single(JsonPath.Parse($"$[?search(@, '{pattern}')]").Evaluate(new JsonArray { "a" + value }));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("[^a]")]
    [InlineData(@"\\p{C}")]
    [InlineData(@"\\P{L}")]
    [InlineData("[\uD000-\uE000]")]
    public void Evaluate_Function_Match_UnpairedSurrogateIsNotACharacter(string pattern)
    {
        var path = JsonPath.Parse($"$[?match(@, '{pattern}')]");
        Assert.Empty(path.Evaluate(new JsonArray { "\uD83D", "\uDFFF", "\uD800", "\uDC00\uD800" }));
    }

    [Fact]
    public void MaximumWork_CountsTheCompilationOfPatterns()
    {
        var document = new JsonArray();
        for (var i = 0; i < 100; i++)
        {
            document.Add(new JsonObject { ["s"] = "a", ["p"] = "[a-z]+" + i.ToString(CultureInfo.InvariantCulture) });
        }

        var options = new JsonPathEvaluationOptions { MaximumWork = 50_000 };
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$[?match(@.s, @.p)]").Evaluate(document, options));
        Assert.HasCount(100, JsonPath.Parse("$[?match(@.s, '[a-z]+')]").Evaluate(document, options));
    }

    [Theory]
    // The rest of the grammar still has to work as it did.
    [InlineData("a|b", "b", true)]
    [InlineData("a|", "", true)]
    [InlineData("(ab)+", "abab", true)]
    [InlineData("a{2,3}", "aa", true)]
    [InlineData("a{2,3}", "a", false)]
    [InlineData("a{2,}", "aaaa", true)]
    [InlineData("a{2}", "aa", true)]
    [InlineData("[-a]", "-", true)]
    [InlineData("[a-]", "-", true)]
    [InlineData("[^a]", "b", true)]
    [InlineData(@"\\n", "\n", true)]
    [InlineData(".", "\n", false)]
    [InlineData(".", "\r", false)]
    [InlineData(@"a\\.c", "a.c", true)]
    [InlineData(@"a\\.c", "abc", false)]
    [InlineData("[--]", "-", true)]                     // "-" first, then "-" last
    [InlineData(@"[#-\\-]", "$", true)]                 // an escaped "-" can end a range
    [InlineData(@"[#-\\-]", "-", true)]
    [InlineData(@"[#-\\-]", ".", false)]
    [InlineData(@"[\\--/]", ".", true)]                 // and start one
    [InlineData(@"[\\p{Lu}-]", "-", true)]
    [InlineData(@"[\\p{Lu}-]", "A", true)]
    [InlineData("[^-a]", "-", false)]
    [InlineData("[^-a]", "b", true)]
    [InlineData("[^^]", "^", false)]
    [InlineData("[a^]", "^", true)]
    [InlineData("[.]", ".", true)]                      // metacharacters stand for themselves in a class
    [InlineData("[.]", "a", false)]
    [InlineData("[$(*+?{|}]", "|", true)]
    [InlineData("a{0}", "", true)]
    [InlineData("a{0,0}b", "b", true)]
    [InlineData("a{01}", "a", true)]
    [InlineData("(a|b)*c", "abbac", true)]
    [InlineData("a||b", "", true)]                      // an empty branch
    [InlineData("()", "", true)]
    [InlineData(@"\\^\\{\\}\\|\\-\\[\\]\\(\\)\\*\\+\\?", "^{}|-[]()*+?", true)]
    [InlineData(@"\\t\\r", "\t\r", true)]
    [InlineData(".", "\u2028", true)]                   // "." leaves out LF and CR only
    [InlineData(".", "\u0085", true)]
    [InlineData("[^a]", "\n", true)]                    // and a negated class leaves out neither
    [InlineData(@"\\p{Nd}", "\u0663", true)]            // ARABIC-INDIC DIGIT THREE
    [InlineData(@"\\p{Nd}", "\U0001D7CE", true)]        // MATHEMATICAL BOLD DIGIT ZERO
    [InlineData(@"\\p{Lu}", "\U0001D400", true)]        // MATHEMATICAL BOLD CAPITAL A
    [InlineData(@"\\p{Zs}", "\u00A0", true)]            // NO-BREAK SPACE
    [InlineData(@"\\p{L}\\p{M}", "e\u0301", true)]      // COMBINING ACUTE ACCENT
    [InlineData(@"\\p{Co}", "\U0010FFFD", true)]
    [InlineData(@"[^\\p{L}]", "1", true)]
    [InlineData(@"[^\\p{L}]", "a", false)]
    [InlineData(@"[\\P{L}a]", "a", true)]
    [InlineData(@"[^\\P{L}]", "a", true)]
    [InlineData("\U0001F600+", "\U0001F600\U0001F600", true)] // a quantifier repeats the whole scalar value
    public void Evaluate_Function_Match_SupportsTheIRegexpGrammar(string pattern, string value, bool matches)
    {
        var doc = new JsonArray { value };

        var result = JsonPath.Parse($"$[?match(@, '{pattern}')]").Evaluate(doc);

        Assert.Equal(matches ? 1 : 0, result.Count);
    }

    [Theory]
    // search() looks for the I-Regexp anywhere in the string (RFC 9535 §2.4.7).
    [InlineData("b", "abc", true)]
    [InlineData("^b", "abc", false)]                    // "^" and "$" are literals, not anchors
    [InlineData("^b", "a^bc", true)]
    [InlineData("c$", "abc", false)]
    [InlineData("c$", "abc$d", true)]
    [InlineData("", "abc", true)]
    [InlineData("x*", "abc", true)]
    [InlineData("[^a]", "a", false)]
    [InlineData(".", "\r\n", false)]
    [InlineData("a.b", "xa\U0001F600by", true)]
    [InlineData("a..b", "xa\U0001F600by", false)]
    public void Evaluate_Function_Search_FindsTheIRegexpAnywhereInTheString(string pattern, string value, bool matches)
    {
        var doc = new JsonArray { value };

        var result = JsonPath.Parse($"$[?search(@, '{pattern}')]").Evaluate(doc);

        Assert.Equal(matches ? 1 : 0, result.Count);
    }

    [Theory]
    [InlineData("||")]
    [InlineData("&&")]
    public void Evaluate_LongBooleanChain_DoesNotOverflowTheStack(string op)
    {
        // A flat chain does not count towards the parser's nesting limit, so the evaluator cannot afford a frame
        // per operand: it used to walk a pairwise tree and take the whole process down with it.
        var expression = "$[?" + string.Join($" {op} ", Enumerable.Repeat("@", 100_000)) + "]";
        var path = JsonPath.Parse(expression);

        Assert.Single(path.Evaluate(JsonNode.Parse("[1]")));
    }

    [Fact]
    public void Evaluate_StringComparison_OrdersByUnicodeScalarValue()
    {
        // RFC 9535 §2.3.5.2.2 orders strings by their scalar values. U+1F600 is above U+FFFF, even though the
        // surrogate pair UTF-16 writes it as sorts below it.
        var doc = new JsonArray { "\uFFFF", "\U0001F600" };

        var below = JsonPath.Parse("$[?@ < '\U0001F600']").Evaluate(doc);
        Assert.Single(below);
        Assert.Equal("\uFFFF", below[0].Value!.GetValue<string>());

        var above = JsonPath.Parse("$[?@ > '\\uFFFF']").Evaluate(doc);
        Assert.Single(above);
        Assert.Equal("\U0001F600", above[0].Value!.GetValue<string>());
    }

    [Fact]
    public void Evaluate_Comparison_ReadsEveryNumericRepresentationAJsonValueCanHold()
    {
        // JsonValue can wrap any CLR numeric type. One the navigator does not know has to compare as no match,
        // not as a stand-in 0 that silently makes the value equal to 0.
        var doc = new JsonArray
        {
            JsonValue.Create((Half)42),
            JsonValue.Create((Int128)42),
            JsonValue.Create((UInt128)42),
        };

        Assert.Empty(JsonPath.Parse("$[?@ == 0]").Evaluate(doc));
        Assert.Equal(3, JsonPath.Parse("$[?@ == 42]").Evaluate(doc).Count);
        Assert.Equal(3, JsonPath.Parse("$[?@ > 41]").Evaluate(doc).Count);
        Assert.Equal(3, JsonPath.Parse("$[?@ < 43]").Evaluate(doc).Count);
    }

    [Fact]
    public void Evaluate_Path_IsCorrectForNodesSelectedByAFilter()
    {
        // Filter subqueries evaluate without tracking paths. The paths of the nodes the filter *selects*
        // are still tracked, so this guards against the untracked placeholder leaking into a result.
        var doc = JsonNode.Parse("""
            {"items": [{"a": {"b": 1}}, {"a": {"c": 2}}, {"a": {"b": 3}}]}
            """);

        var existence = JsonPath.Parse("$.items[?@.a.b]").Evaluate(doc);
        Assert.Equal(2, existence.Count);
        Assert.Equal("$['items'][0]", existence[0].Path);
        Assert.Equal("$['items'][2]", existence[1].Path);

        var comparison = JsonPath.Parse("$.items[?@.a.b > 1].a.b").Evaluate(doc);
        Assert.Single(comparison);
        Assert.Equal("$['items'][2]['a']['b']", comparison[0].Path);

        var nested = JsonPath.Parse("$..items[?@.a.b == 1]").Evaluate(doc);
        Assert.Single(nested);
        Assert.Equal("$['items'][0]", nested[0].Path);

        var absolute = JsonPath.Parse("$.items[?$.items[0].a.b == 1]").Evaluate(doc);
        Assert.Equal(3, absolute.Count);
        Assert.Equal("$['items'][0]", absolute[0].Path);
        Assert.Equal("$['items'][1]", absolute[1].Path);
        Assert.Equal("$['items'][2]", absolute[2].Path);
    }

    [Fact]
    public void Evaluate_Path_IsRenderedLazilyAndCached()
    {
        var doc = JsonNode.Parse("""{"store": {"book": [{"title": "A"}, {"title": "B"}]}}""");
        var result = JsonPath.Parse("$.store.book[*].title").Evaluate(doc);

        Assert.Equal(2, result.Count);
        Assert.Equal("$['store']['book'][0]['title']", result[0].Path);
        Assert.Equal("$['store']['book'][1]['title']", result[1].Path);

        // Reading twice must return the identical instance, not re-render.
        Assert.Same(result[0].Path, result[0].Path);
    }

    [Theory]
    [InlineData("$.a[*].id", 1_000)]
    [InlineData("$.a[::-1].id", 1_000)]
    [InlineData("$.a[10:100:7].id", 13)]
    [InlineData("$.a[*]['clé é']", 1_000)]
    [InlineData("$.a[*]['id','clé é','missing']", 2_000)]
    [InlineData("$.a[*]['l\\n\\'\\\\'].x", 10)]
    [InlineData("$.a[*].rare[*][*]", 10)]
    [InlineData("$..rare..deep", 10)]
    [InlineData("$..['rare','id']", 1_010)]
    [InlineData("$.a[*].*", 2_020)]
    [InlineData("$.a[?@.rare].rare[0].deep", 10)]
    [InlineData("$.a[*].missing", 0)]
    [InlineData("$.a[*].id.missing", 0)]
    [InlineData("$..missing", 0)]
    [InlineData("$.missing[*].id", 0)]
    [InlineData("$.empty[*]", 0)]
    [InlineData("$.a[2000:]", 0)]
    [InlineData("$.a", 1)]
    [InlineData("$", 1)]
    public void Evaluate_ManyMatches_PathsAndValuesAreTheOnesOfTheirPath(string query, int expectedCount)
    {
        var array = new JsonArray();
        for (var i = 0; i < 1_000; i++)
        {
            var item = new JsonObject { ["id"] = i, ["clé é"] = i + 1 };
            if (i % 100 is 42)
            {
                item["rare"] = new JsonArray(new JsonObject { ["deep"] = i });
                item["l\n'\\"] = new JsonObject { ["x"] = i };
            }

            array.Add(item);
        }

        var root = new JsonObject { ["a"] = array, ["empty"] = new JsonArray() };
        using var document = JsonDocument.Parse(root.ToJsonString());
        var path = JsonPath.Parse(query);

        // The options use the general evaluation for every segment
        var options = new JsonPathEvaluationOptions { MaximumWork = 10_000_000, MaximumResults = expectedCount };
        var matches = path.Evaluate(root);
        Assert.HasCount(expectedCount, matches);
        Assert.HasCount(expectedCount, matches.Select(match => match.Path).ToHashSet(StringComparer.Ordinal));
        foreach (var match in matches)
        {
            Assert.Same(match.Value, Assert.Single(JsonPath.Parse(match.Path).Evaluate(root)).Value);
        }

        var expected = matches.Select(match => (match.Path, match.Value!.ToJsonString())).ToArray();
        Assert.Equal(expected, path.Evaluate(root, options).Select(match => (match.Path, match.Value!.ToJsonString())));
        Assert.Equal(expected, path.Evaluate(root, JsonPathEvaluationMode.Lax).Select(match => (match.Path, match.Value!.ToJsonString())));
        Assert.Equal(expected, path.Evaluate(document).Select(match => (match.Path, JsonNode.Parse(match.Value.GetRawText())!.ToJsonString())));
        Assert.Equal(expected, path.Evaluate(document, options).Select(match => (match.Path, JsonNode.Parse(match.Value.GetRawText())!.ToJsonString())));
        Assert.Equal(expected.Length > 0, path.TryEvaluateFirst(root, out var first));
        Assert.Equal(expected.Length > 0 ? expected[0].Path : "$", first.Path);
    }

    [Theory]
    [InlineData("$.a[*].x")]
    [InlineData("$.a[*].x.y")]
    [InlineData("$.a[*].x.y.z")]
    [InlineData("$.a[*]['l\\n\\'\\\\'].é")]
    [InlineData("$.a[*]")]
    [InlineData("$['a'][:]")]
    [InlineData("$.a[2:9:3].x")]
    [InlineData("$.a[-3:].x")]
    [InlineData("$.a[::-1].x.y")]
    [InlineData("$.a[8:1:-3].x")]
    [InlineData("$.a[::0].x")]
    [InlineData("$.a[5:2].x")]
    [InlineData("$.a[::9007199254740991].x")]
    [InlineData("$.a[::-9007199254740991].x")]
    [InlineData("$.a[-9007199254740991:9007199254740991]")]
    [InlineData("$.a[6][*].x")]
    [InlineData("$.a[-3][*].x")]
    [InlineData("$.a[100][*].x")]
    [InlineData("$.a[0][*]")]
    [InlineData("$.a[0][*].x")]
    [InlineData("$.a.x[*]")]
    [InlineData("$.wrapped[*].x")]
    [InlineData("$.wrapped[*].x.y")]
    [InlineData("$.wrapped")]
    [InlineData("$.wrappedInArray[*].x")]
    [InlineData("$.wrappedInArray[*].x.y")]
    [InlineData("$.null[*].x")]
    [InlineData("$.number[*]")]
    [InlineData("$.number.x[*]")]
    [InlineData("$.empty[*].x")]
    [InlineData("$[*].x")]
    [InlineData("$.a[*][*].x")]
    [InlineData("$.a[*].x[*]")]
    [InlineData("$.a[*][0]")]
    public void Evaluate_ElementsOfAnArray_SameMatchesAsTheEvaluationWithOptions(string query)
    {
        var ignoreCase = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true }) { ["X"] = new JsonObject { ["y"] = 5 } };
        var root = new JsonObject
        {
            ["a"] = new JsonArray(
                new JsonObject { ["x"] = 1, ["l\n'\\"] = new JsonObject { ["é"] = 2 } },
                new JsonObject { ["x"] = null },
                null,
                3,
                new JsonObject { ["x"] = new JsonObject { ["y"] = new JsonObject { ["z"] = 4 } } },
                new JsonObject { ["y"] = 1 },
                new JsonArray(new JsonObject { ["x"] = 6 }, 7),
                ignoreCase,
                JsonValue.Create(new { x = new { y = 8 } }),
                "text"),
            ["wrapped"] = JsonValue.Create(new[] { new { x = new { y = 9 } } }),
            ["wrappedInArray"] = new JsonArray(JsonValue.Create(new { x = new { y = 10 } }), JsonValue.Create(new[] { 1 })),
            ["null"] = null,
            ["number"] = 1,
            ["empty"] = new JsonArray(),
        };

        // The options use the general evaluation for every segment
        var path = JsonPath.Parse(query);
        var expected = path.Evaluate(root, new JsonPathEvaluationOptions());
        var actual = path.Evaluate(root);
        Assert.Equal(expected.Select(match => (match.Path, match.Value?.ToJsonString())), actual.Select(match => (match.Path, match.Value?.ToJsonString())));
        foreach (var (expectedMatch, actualMatch) in expected.Zip(actual))
        {
            // The values inside a wrapped object are copies
            if (actualMatch.Value is not null && ReferenceEquals(actualMatch.Value.Root, root))
            {
                Assert.Same(expectedMatch.Value, actualMatch.Value);
            }
        }
    }

    [Theory]
    [InlineData("$[*].x.y", "second")]
    [InlineData("$[::-1].x.y", "second")]
    [InlineData("$[0:1].x.y", "first")]
    public void Evaluate_ElementsOfAnArray_ReportsTheErrorOfTheFirstSegment(string query, string duplicateName)
    {
        // The first element fails on the second name, and the second one on the first name, which is applied to every element before
        var root = JsonNode.Parse("""[{"x":{"first":1,"first":2}},{"second":1,"second":2}]""");
        var exception = Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse(query).Evaluate(root));
        Assert.Contains(duplicateName, exception.InnerException!.Message);

        root = JsonNode.Parse("""[{"x":{"first":1,"first":2}},{"second":1,"second":2}]""");
        var exceptionWithOptions = Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse(query).Evaluate(root, new JsonPathEvaluationOptions()));
        Assert.Equal(exceptionWithOptions.Message, exception.Message);
        Assert.Equal(exceptionWithOptions.InnerException!.Message, exception.InnerException!.Message);
    }

    [Fact]
    public void Evaluate_PathsOfDistantElements_AllocateLittlePerMatch()
    {
        var root = new JsonArray([.. Enumerable.Range(0, 30_000).Select(i => i % 300 is 0 ? (JsonNode)new JsonObject { ["a"] = i } : null)]);
        var matches = JsonPath.Parse("$[*].a").Evaluate(root);
        Assert.HasCount(100, matches);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < matches.Count; i++)
        {
            _ = matches[i].Path;
        }

        // The cache of the paths must not have an entry for each element between two matches
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100 * 800);
        Assert.Equal("$[29700]['a']", matches[^1].Path);
        Assert.Same(matches[^1].Path, matches[^1].Path);
    }

    [Fact]
    public void Evaluate_Path_DoesNotDependOnTheChangesOfTheDocument()
    {
        var root = JsonNode.Parse("""{"a":[{"é":1},{"é":2},{"é":3}]}""")!;
        var matches = JsonPath.Parse("$.a[*]['é']").Evaluate(root);
        var second = matches[1].Value;
        var enumerator = matches.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        root["a"]!.AsArray().RemoveAt(0);
        root["a"]![0]!.AsObject().Remove("é");
        root.AsObject().Remove("a");

        Assert.Equal(["$['a'][0]['é']", "$['a'][1]['é']", "$['a'][2]['é']"], matches.Select(match => match.Path));
        Assert.Same(second, matches[1].Value);
        Assert.True(enumerator.MoveNext());
        Assert.Equal("$['a'][1]['é']", enumerator.Current.Path);
    }

    [Theory]
    [InlineData("$.a[*]")]
    [InlineData("$.a")]
    [InlineData("$.missing")]
    [InlineData("$.a[*].missing")]
    public void Evaluate_ResultIsAList(string query)
    {
        var root = JsonNode.Parse("""{"a":[1,2,3]}""");
        using var document = JsonDocument.Parse("""{"a":[1,2,3]}""");
        Test(JsonPath.Parse(query).Evaluate(root), match => match.Path);
        Test(JsonPath.Parse(query).Evaluate(document), match => match.Path);

        static void Test<T>(IReadOnlyList<T> matches, Func<T, string> getPath)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => matches[-1]);
            Assert.Throws<ArgumentOutOfRangeException>(() => matches[matches.Count]);

            var enumerator = (System.Collections.IEnumerator)matches.GetEnumerator();
            Assert.Throws<InvalidOperationException>(() => enumerator.Current);
            for (var pass = 0; pass < 2; pass++)
            {
                for (var i = 0; i < matches.Count; i++)
                {
                    Assert.True(enumerator.MoveNext());
                    Assert.Equal(getPath(matches[i]), getPath((T)enumerator.Current!));
                }

                Assert.False(enumerator.MoveNext());
                Assert.False(enumerator.MoveNext());
                Assert.Throws<InvalidOperationException>(() => enumerator.Current);
                enumerator.Reset();
            }
        }
    }

    [Fact]
    public async Task Evaluate_Path_CanBeReadFromSeveralThreads()
    {
        var root = new JsonArray([.. Enumerable.Range(0, 2_000).Select(i => (JsonNode)new JsonObject { ["a"] = i })]);
        var matches = JsonPath.Parse("$[*].a").Evaluate(root);
        var expected = Enumerable.Range(0, 2_000).Select(i => string.Create(CultureInfo.InvariantCulture, $"$[{i}]['a']")).ToArray();
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => matches.Select(match => match.Path).ToArray())));
        foreach (var paths in results)
        {
            Assert.Equal(expected, paths);
        }
    }

    [Theory]
    [InlineData("$.a[*].id", 18_000)]
    [InlineData("$.a[*]", 18_000)]
    [InlineData("$.a[10:100:7].id", 600)]
    [InlineData("$..id", 60_000)]
    [InlineData("$.a[*].missing", 4_000)]
    [InlineData("$..missing", 4_000)]
    public void Evaluate_AllocatesLittlePerMatch(string query, int maximumAllocatedBytes)
    {
        var root = new JsonObject { ["a"] = new JsonArray([.. Enumerable.Range(0, 1_000).Select(i => (JsonNode)new JsonObject { ["id"] = i })]) };
        var path = JsonPath.Parse(query);

        // The buffers come from a pool, that a garbage collection can empty at any time, so the smallest value counts
        var allocated = long.MaxValue;
        for (var i = 0; i < 20; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            _ = path.Evaluate(root);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.InRange(allocated, 0, maximumAllocatedBytes);
    }

    [Fact]
    public void Evaluate_Path_IsCorrectForCustomNavigatorAndEscapedNames()
    {
        var doc = JsonNode.Parse("""{"a'b": {"c\\d": [1]}}""");
        var result = JsonPath.Parse("$..*").Evaluate(doc);

        Assert.Contains(result, m => m.Path == @"$['a\'b']");
        Assert.Contains(result, m => m.Path == @"$['a\'b']['c\\d']");
        Assert.Contains(result, m => m.Path == @"$['a\'b']['c\\d'][0]");
    }

    [Fact]
    public void Evaluate_Path_EscapesMemberNamesAsTheNormalizedPathGrammarRequires()
    {
        // RFC 9535 §2.7: BS, HT, LF, FF and CR have a short escape and every other control character a lower case
        // \u00XX one. "'" and "\" are escaped too; anything else, DEL and supplementary characters included, is not.
        var doc = new JsonObject();
        for (var c = 0; c < 0x20; c++)
        {
            doc[((char)c).ToString()] = c;
        }

        doc["'"] = 0x27;
        doc["\\"] = 0x5C;
        doc["\""] = 0x22;
        doc["\u007F"] = 0x7F;
        doc["\u00E9"] = 0xE9;
        doc["\U0001F600"] = 0x1F600;

        var paths = JsonPath.Parse("$.*").Evaluate(doc).ToDictionary(match => match.Value!.GetValue<int>(), match => match.Path);

        for (var c = 0; c < 0x20; c++)
        {
            var escaped = c switch
            {
                0x08 => @"\b",
                0x09 => @"\t",
                0x0A => @"\n",
                0x0C => @"\f",
                0x0D => @"\r",
                _ => $@"\u{c:x4}",
            };

            Assert.Equal($"$['{escaped}']", paths[c]);
        }

        Assert.Equal(@"$['\'']", paths[0x27]);
        Assert.Equal(@"$['\\']", paths[0x5C]);
        Assert.Equal("$['\"']", paths[0x22]);
        Assert.Equal("$['\u007F']", paths[0x7F]);
        Assert.Equal("$['\u00E9']", paths[0xE9]);
        Assert.Equal("$['\U0001F600']", paths[0x1F600]);
    }

    [Fact]
    public void Evaluate_Path_IsAQuerySelectingTheNodeItNames()
    {
        // A normalized path is itself a JSONPath query, one that selects exactly the node it identifies.
        var doc = JsonNode.Parse("""
            {"a": [1, {"b\u0000'\\\"": [true, null, {}]}], "": {"\ud83d\ude00": "x", "c d": [[]]}, "\u007f\n": -0}
            """);

        var matches = JsonPath.Parse("$..*").Evaluate(doc);

        Assert.HasCount(12, matches);
        foreach (var match in matches)
        {
            var selected = JsonPath.Parse(match.Path).Evaluate(doc);

            Assert.Single(selected);
            Assert.Equal(match.Path, selected[0].Path);
            Assert.Same(match.Value, selected[0].Value);
        }
    }

    [Theory]
    // RFC 9535 §2.3.5.2.2. An empty nodelist is only equal to another one, values of different types are never
    // equal, arrays and objects compare deeply, only numbers and strings are ordered, and "<=" and ">=" are
    // "< or ==" and "> or ==": two empty nodelists satisfy both without either being less than the other.
    [InlineData("$[?@.x == @.y]", "$[0]", "$[2]", "$[5]", "$[6]", "$[7]", "$[9]")]
    [InlineData("$[?@.x != @.y]", "$[1]", "$[3]", "$[4]", "$[8]")]
    [InlineData("$[?@.x < @.y]", "$[3]")]
    [InlineData("$[?@.x <= @.y]", "$[0]", "$[2]", "$[3]", "$[5]", "$[6]", "$[7]", "$[9]")]
    [InlineData("$[?@.x > @.y]")]
    [InlineData("$[?@.x >= @.y]", "$[0]", "$[2]", "$[5]", "$[6]", "$[7]", "$[9]")]
    [InlineData("$[?@.x < 'b']", "$[4]")]
    [InlineData("$[?@.x <= null]", "$[5]")]
    [InlineData("$[?@.x < true]")]
    [InlineData("$[?@.x == 1]", "$[1]", "$[2]", "$[3]", "$[9]")]
    public void Evaluate_Comparison_FollowsTheRfc9535Semantics(string query, params string[] expectedPaths)
    {
        var doc = JsonNode.Parse("""
            [
              {},
              {"x": 1},
              {"x": 1, "y": 1.0},
              {"x": 1, "y": 2},
              {"x": "a", "y": 1},
              {"x": null, "y": null},
              {"x": [1, {"a": null}], "y": [1, {"a": null}]},
              {"x": {"a": [1], "b": {}}, "y": {"b": {}, "a": [1]}},
              {"x": [1, 2], "y": [2, 1]},
              {"x": 1e0, "y": 10e-1}
            ]
            """);

        var result = JsonPath.Parse(query).Evaluate(doc);

        Assert.Equal(expectedPaths, result.Select(match => match.Path));
    }

    [Fact]
    public void Evaluate_DescendantSegment_CyclicNavigator_ThrowsInsteadOfOverflowingTheStack()
    {
        var root = CyclicNode.CreateCycle();
        var path = JsonPath.Parse("$..name");

        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(root, CyclicNavigator.Instance));
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(root, CyclicNavigator.Instance, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void Evaluate_DescendantSegment_VeryDeepDocument_ThrowsInsteadOfOverflowingTheStack()
    {
        JsonNode node = JsonValue.Create(1);
        for (var i = 0; i < 20_000; i++)
        {
            node = new JsonObject { ["a"] = node };
        }

        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$..a").Evaluate(node));
    }

    [Fact]
    public void Evaluate_DescendantSegment_DocumentAtTheSystemTextJsonDepthLimit_Succeeds()
    {
        // System.Text.Json's own parsers cap documents at MaxDepth 64, so anything they can produce must
        // still evaluate. The evaluator's own limit is well above that.
        JsonNode node = JsonValue.Create(1);
        for (var i = 0; i < 60; i++)
        {
            node = new JsonObject { ["a"] = node };
        }

        Assert.HasCount(60, JsonPath.Parse("$..a").Evaluate(node));
    }

    [Fact]
    public void Evaluate_DeepEquality_VeryDeepDocument_ThrowsInsteadOfOverflowingTheStack()
    {
        static JsonNode Build()
        {
            JsonNode node = JsonValue.Create(1);
            for (var i = 0; i < 20_000; i++)
            {
                node = new JsonObject { ["a"] = node };
            }

            return node;
        }

        var doc = new JsonObject { ["x"] = Build(), ["arr"] = new JsonArray { Build() } };

        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$.arr[?@ == $.x]").Evaluate(doc));
    }

    [Fact]
    public void Evaluate_Function_Value()
    {
        var doc = JsonNode.Parse("""[{"a": {"b": 1}}, {"a": {"b": 2}}]""");
        var path = JsonPath.Parse("$[?value(@.a.b) == 2]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_Path_Object()
    {
        var doc = JsonNode.Parse("""{"a": {"b": 1}}""");
        var path = JsonPath.Parse("$.a.b");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("$['a']['b']", result[0].Path);
    }

    [Fact]
    public void Evaluate_Path_Array()
    {
        var doc = JsonNode.Parse("""[0, 1, 2]""");
        var path = JsonPath.Parse("$[1]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("$[1]", result[0].Path);
    }

    [Fact]
    public void Evaluate_ComparisonTypeMismatch()
    {
        var doc = JsonNode.Parse("""[{"a": "1"}, {"a": 1}]""");
        var path = JsonPath.Parse("$[?@.a == 1]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal(1, result[0].Value!.AsObject()["a"]!.GetValue<int>());
    }

    [Fact]
    public void Evaluate_AbsoluteQueryInFilter()
    {
        var doc = JsonNode.Parse("""{"threshold": 10, "items": [{"value": 5}, {"value": 15}]}""");
        var path = JsonPath.Parse("$.items[?@.value > $.threshold]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal(15, result[0].Value!.AsObject()["value"]!.GetValue<int>());
    }

    [Fact]
    public void Evaluate_BookstoreExample()
    {
        var doc = JsonNode.Parse("""
        {
            "store": {
                "book": [
                    {"category": "reference", "author": "Nigel Rees", "title": "Sayings of the Century", "price": 8.95},
                    {"category": "fiction", "author": "Evelyn Waugh", "title": "Sword of Honour", "price": 12.99},
                    {"category": "fiction", "author": "Herman Melville", "title": "Moby Dick", "isbn": "0-553-21311-3", "price": 8.99},
                    {"category": "fiction", "author": "J. R. R. Tolkien", "title": "The Lord of the Rings", "isbn": "0-395-19395-8", "price": 22.99}
                ],
                "bicycle": {"color": "red", "price": 399}
            }
        }
        """);

        // All authors
        var result = JsonPath.Parse("$.store.book[*].author").Evaluate(doc);
        Assert.Equal(4, result.Count);

        // Books cheaper than 10
        result = JsonPath.Parse("$.store.book[?@.price < 10]").Evaluate(doc);
        Assert.Equal(2, result.Count);

        // Books with ISBN
        result = JsonPath.Parse("$.store.book[?@.isbn]").Evaluate(doc);
        Assert.Equal(2, result.Count);

        // Third book
        result = JsonPath.Parse("$..book[2]").Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("Moby Dick", result[0].Value!.AsObject()["title"]!.GetValue<string>());

        // Last book
        result = JsonPath.Parse("$..book[-1]").Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("The Lord of the Rings", result[0].Value!.AsObject()["title"]!.GetValue<string>());
    }

    [Fact]
    public void Evaluate_SliceSelector_StepZero()
    {
        var doc = JsonNode.Parse("""[1, 2, 3]""");
        var path = JsonPath.Parse("$[0:3:0]");
        var result = path.Evaluate(doc);
        Assert.Empty(result);
    }

    [Fact]
    public void Evaluate_Path_SpecialChars()
    {
        var doc = JsonNode.Parse("""{"a'b": 1}""");
        var path = JsonPath.Parse("$[\"a'b\"]");
        var result = path.Evaluate(doc);
        Assert.Single(result);
        Assert.Equal("$['a\\'b']", result[0].Path);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_Byte()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create((byte)42) });
        var result = JsonPath.Parse("$[?@.a > 41]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_SByte()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create((sbyte)42) });
        var result = JsonPath.Parse("$[?@.a > 41]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_Short()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create((short)42) });
        var result = JsonPath.Parse("$[?@.a > 41]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_UShort()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create((ushort)42) });
        var result = JsonPath.Parse("$[?@.a > 41]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_Int()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create(42) });
        var result = JsonPath.Parse("$[?@.a > 41]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_UInt()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create(42u) });
        var result = JsonPath.Parse("$[?@.a > 41]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_Long()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create(42L) });
        var result = JsonPath.Parse("$[?@.a > 41]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_ULong()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create(42UL) });
        var result = JsonPath.Parse("$[?@.a > 41]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_Float()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create(42.5f) });
        var result = JsonPath.Parse("$[?@.a > 42]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_Double()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create(42.5d) });
        var result = JsonPath.Parse("$[?@.a > 42]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_CompareNumericTypes_Decimal()
    {
        var json = new JsonArray(new JsonObject { ["a"] = JsonValue.Create(42.5m) });
        var result = JsonPath.Parse("$[?@.a > 42]").Evaluate(json);
        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_JsonValueWrappingNonStringClrType_ReadsTheStringValue()
    {
        // These CLR types serialize as JSON strings, but their JsonValue.ToString() is quoted and escaped JSON text.
        var json = new JsonArray(new JsonObject
        {
            ["date"] = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            ["offset"] = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.FromHours(1)),
            ["guid"] = Guid.Empty,
            ["char"] = 'x',
        });

        Assert.Single(JsonPath.Parse("$[?@.date == '2020-01-02T03:04:05Z']").Evaluate(json));
        Assert.Single(JsonPath.Parse("$[?@.offset == '2020-01-02T03:04:05+01:00']").Evaluate(json));
        Assert.Single(JsonPath.Parse("$[?@.guid == '00000000-0000-0000-0000-000000000000']").Evaluate(json));
        Assert.Single(JsonPath.Parse("$[?@.char == 'x']").Evaluate(json));
        Assert.Single(JsonPath.Parse("$[?length(@.char) == 1]").Evaluate(json));
        Assert.Single(JsonPath.Parse("$[?match(@.date, '2020-.*Z')]").Evaluate(json));
        Assert.Single(JsonPath.Parse("$[?@.date < '2021']").Evaluate(json));
    }

    [Fact]
    public void Evaluate_JsonValueWrappingEnum_ReadsTheNumberValue()
    {
        var json = new JsonArray(new JsonObject { ["day"] = JsonValue.Create(DayOfWeek.Monday) });

        Assert.Single(JsonPath.Parse("$[?@.day == 1]").Evaluate(json));
        Assert.Empty(JsonPath.Parse("$[?@.day == 0]").Evaluate(json));
    }

    [Fact]
    public void Evaluate_JsonValueWrappingClrObject_IsNavigatedAsAnObject()
    {
        var json = new JsonObject
        {
            ["dictionary"] = JsonValue.Create(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 }),
            ["list"] = JsonValue.Create(new List<int> { 10, 20, 30 }),
        };

        Assert.Empty(JsonPath.Parse("$[?@ == null]").Evaluate(json));
        Assert.Equal(2, JsonPath.Parse("$.dictionary.b").EvaluateValue(json)!.GetValue<int>());
        Assert.Equal(30, JsonPath.Parse("$.list[-1]").EvaluateValue(json)!.GetValue<int>());
        Assert.Equal(["$['dictionary']['a']", "$['dictionary']['b']"], JsonPath.Parse("$.dictionary.*").Evaluate(json).Select(match => match.Path));
        Assert.Single(JsonPath.Parse("$[?length(@) == 3]").Evaluate(json));
        Assert.Equal(5, JsonPath.Parse("$..*").Evaluate(json).Count(match => match.Value is JsonValue value && value.GetValueKind() is JsonValueKind.Number));
    }

    [Theory]
    // JsonElement's indexer walks an array of objects or arrays from its start, so the evaluator copies such an
    // array before walking it. Every way of walking one must still see each element at its own index.
    [InlineData("$.items[*]")]
    [InlineData("$.items[?@.id > 1]")]
    [InlineData("$.items[1:4]")]
    [InlineData("$.items[::2]")]
    [InlineData("$.items[::-1]")]
    [InlineData("$.items[-2:0:-1]")]
    [InlineData("$.items[3]")]
    [InlineData("$..id")]
    [InlineData("$..[1]")]
    [InlineData("$.items[?@.tags == $.items[2].tags]")]
    [InlineData("$.items[?@ == $.items[4]]")]
    [InlineData("$.nested[?@[1][0] == 'b']")]
    [InlineData("$.scalars[1:]")]
    public void Evaluate_JsonElement_ArrayWalks_MatchJsonNode(string query)
    {
        const string Json = """
            {
              "items": [
                {"id": 0, "tags": ["a"]},
                {"id": 1, "tags": ["a", "b"]},
                {"id": 2, "tags": ["c"]},
                {"id": 3, "tags": ["a", "b"]},
                {"id": 4, "tags": []}
              ],
              "nested": [[["a"], ["b"]], [["c"]], [[], ["b"]]],
              "scalars": [1, 2, 3]
            }
            """;
        using var document = JsonDocument.Parse(Json);
        var path = JsonPath.Parse(query);

        var expected = path.Evaluate(JsonNode.Parse(Json)).Select(match => (match.Path, match.Value!.ToJsonString())).ToArray();
        var actual = path.Evaluate(document).Select(match => (match.Path, match.Value.GetRawText().Replace(" ", "", StringComparison.Ordinal))).ToArray();

        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Evaluate_ExistenceTest_StopsAtTheFirstNode()
    {
        // '@..name' on the child finds its parent's name before it would follow the cycle any further, and an
        // existence test needs no more than that. count() needs every node, so it still hits the depth limit.
        var root = CyclicNode.CreateCycle();

        var result = JsonPath.Parse("$[?@..name]").Evaluate(root, CyclicNavigator.Instance);

        Assert.Single(result);
        Assert.Equal("$['child']", result[0].Path);
        Assert.Throws<JsonPathEvaluationException>(() => JsonPath.Parse("$[?count(@..name) > 0]").Evaluate(root, CyclicNavigator.Instance));
    }

    [Theory]
    // Stopping a subquery early must not change what it answers: existence needs one node, value() exactly one.
    [InlineData("$[?@.*]", "$[1]", "$[2]", "$[3]")]
    [InlineData("$[?@..x]", "$[2]", "$[3]")]
    [InlineData("$[?@.*.x]", "$[2]", "$[3]")]
    [InlineData("$[?!@.*]", "$[0]", "$[4]")]
    [InlineData("$[?value(@.*) == 1]", "$[1]")]
    [InlineData("$[?value(@..x) == 1]", "$[2]")]
    [InlineData("$[?count(@..*) == 4]", "$[3]")]
    public void Evaluate_FilterSubqueries_KeepTheirResultsWhenStoppedEarly(string query, params string[] expectedPaths)
    {
        var doc = JsonNode.Parse("""
            [
              {},
              {"a": 1},
              {"a": 1, "b": {"x": 1}},
              {"a": {"x": 2}, "b": {"x": 3}},
              5
            ]
            """);

        Assert.Equal(expectedPaths, JsonPath.Parse(query).Evaluate(doc).Select(match => match.Path));
    }

    [Fact]
    public void Evaluate_CustomNavigator_ReturnsTypedMatches()
    {
        var document = CreateCustomDocument();
        var path = JsonPath.Parse("$.items[1].name");
        var result = path.Evaluate(document, TestValueNavigator.Instance);

        Assert.Single(result);
        Assert.Equal("$['items'][1]['name']", result[0].Path);
        Assert.Equal("bar", result[0].Value!.StringValue);
    }

    [Fact]
    public void EvaluateValue_CustomNavigator_ReturnsTypedValue()
    {
        var document = CreateCustomDocument();
        var path = JsonPath.Parse("$.items[-1].name");
        var result = path.EvaluateValue(document, TestValueNavigator.Instance);

        Assert.NotNull(result);
        Assert.Equal("foobar", result.StringValue);
    }

    [Fact]
    public void Evaluate_CustomNavigator_Selectors()
    {
        var document = CreateCustomDocument();

        AssertNames(JsonPath.Parse("$.items[*]").Evaluate(document, TestValueNavigator.Instance), "foo", "bar", "foobar");
        AssertNames(JsonPath.Parse("$.items[0:3:2]").Evaluate(document, TestValueNavigator.Instance), "foo", "foobar");

        var descendantResult = JsonPath.Parse("$..title").Evaluate(document, TestValueNavigator.Instance);
        Assert.Single(descendantResult);
        Assert.Equal("$['metadata']['title']", descendantResult[0].Path);
        Assert.Equal("Catalog", descendantResult[0].Value!.StringValue);
    }

    [Fact]
    public void Evaluate_ExternalNavigator_SlicesAvoidUnneededCopies()
    {
        var root = ExternalJsonNode.CreateArray(Enumerable.Range(0, 20)
            .Select(index => ExternalJsonNode.CreateObject(("value", ExternalJsonNode.CreateNumber(index))))
            .ToArray());
        var navigator = new ExternalJsonNavigator();

        Assert.Empty(JsonPath.Parse("$[10:10]").Evaluate(root, navigator));
        Assert.Equal(0, navigator.CopyElementsCount);
        Assert.Equal(0, navigator.ElementAccessCount);

        navigator.ResetCounters();
        var single = JsonPath.Parse("$[10:11]").Evaluate(root, navigator);
        Assert.Single(single);
        Assert.Equal(10, single[0].Value!.Properties["value"]!.NumberValue);
        Assert.Equal(0, navigator.CopyElementsCount);
        Assert.Equal(1, navigator.ElementAccessCount);

        navigator.ResetCounters();
        var small = JsonPath.Parse("$[0:4]").Evaluate(root, navigator);
        Assert.Equal(4, small.Count);
        Assert.Equal(0, navigator.CopyElementsCount);
        Assert.Equal(4, navigator.ElementAccessCount);

        navigator.ResetCounters();
        var tail = JsonPath.Parse("$[18:20]").Evaluate(root, navigator);
        Assert.Equal(2, tail.Count);
        Assert.Equal(1, navigator.CopyElementsCount);
        Assert.Equal(0, navigator.ElementAccessCount);

        navigator.ResetCounters();
        var larger = JsonPath.Parse("$[0:5]").Evaluate(root, navigator);
        Assert.Equal(5, larger.Count);
        Assert.Equal(1, navigator.CopyElementsCount);
        Assert.Equal(20, navigator.CopiedElementCount);
        Assert.Equal(0, navigator.ElementAccessCount);

        navigator.ResetCounters();
        var reversed = JsonPath.Parse("$[::-1]").Evaluate(root, navigator);
        Assert.Equal(20, reversed.Count);
        Assert.Equal(19, reversed[0].Value!.Properties["value"]!.NumberValue);
        Assert.Equal(1, navigator.CopyElementsCount);
    }

    [Fact]
    public void Evaluate_ExternalNavigator_UsesBulkAccessForTraversalsAndEquality()
    {
        var root = ExternalJsonNode.CreateArray(
            ExternalJsonNode.CreateObject(
                ("value", ExternalJsonNode.CreateNumber(1)),
                ("items", ExternalJsonNode.CreateArray(ExternalJsonNode.CreateNumber(10), ExternalJsonNode.CreateNumber(20)))),
            ExternalJsonNode.CreateObject(
                ("value", ExternalJsonNode.CreateNumber(1)),
                ("items", ExternalJsonNode.CreateArray(ExternalJsonNode.CreateNumber(10), ExternalJsonNode.CreateNumber(20)))),
            ExternalJsonNode.CreateObject(
                ("value", ExternalJsonNode.CreateNumber(2)),
                ("items", ExternalJsonNode.CreateArray(ExternalJsonNode.CreateNumber(30), ExternalJsonNode.CreateNumber(40)))));
        var navigator = new ExternalJsonNavigator();

        Assert.Equal(3, JsonPath.Parse("$[*]").Evaluate(root, navigator).Count);
        Assert.Equal(1, navigator.CopyElementsCount);
        Assert.Equal(0, navigator.ElementAccessCount);

        navigator.ResetCounters();
        Assert.Equal(2, JsonPath.Parse("$[?@.value == 1]").Evaluate(root, navigator).Count);
        Assert.Equal(1, navigator.CopyElementsCount);
        Assert.Equal(0, navigator.ElementAccessCount);

        navigator.ResetCounters();
        Assert.Equal(3, JsonPath.Parse("$..value").Evaluate(root, navigator).Count);
        Assert.Equal(4, navigator.CopyElementsCount);
        Assert.Equal(0, navigator.ElementAccessCount);

        navigator.ResetCounters();
        Assert.Equal(2, JsonPath.Parse("$[?@.items == $[0].items]").Evaluate(root, navigator).Count);
        Assert.True(navigator.CopyElementsCount >= 5);
        Assert.Equal(3, navigator.ElementAccessCount);
        Assert.Equal(3, navigator.ElementVisitCount);
    }

    [Fact]
    public void Evaluate_CustomNavigator_NullValue()
    {
        var document = CreateCustomDocument();
        var result = JsonPath.Parse("$.none").Evaluate(document, TestValueNavigator.Instance);

        Assert.Single(result);
        Assert.Null(result[0].Value);
        Assert.Equal("$['none']", result[0].Path);
    }

    [Fact]
    public void Evaluate_CustomNavigator_MissingMember_StrictMode()
    {
        var document = CreateCustomDocument();
        var path = JsonPath.Parse("$.missing");

        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(document, TestValueNavigator.Instance, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void Evaluate_CustomNavigator_FiltersAndFunctions()
    {
        var document = CreateCustomDocument();
        var navigator = TestValueNavigator.Instance;

        AssertNames(JsonPath.Parse("$.items[?@.price < $.limit]").Evaluate(document, navigator), "foo", "foobar");
        AssertNames(JsonPath.Parse("$.items[?@.available == true]").Evaluate(document, navigator), "foo", "foobar");
        AssertNames(JsonPath.Parse("$.items[?length(@.tags) > 1]").Evaluate(document, navigator), "foo");
        AssertNames(JsonPath.Parse("$.items[?count(@.*) == 6]").Evaluate(document, navigator), "bar");
        AssertNames(JsonPath.Parse("$.items[?value(@.id) == 2]").Evaluate(document, navigator), "bar");
        AssertNames(JsonPath.Parse("""$.items[?match(@.name, "foo")]""").Evaluate(document, navigator), "foo");
        AssertNames(JsonPath.Parse("""$.items[?search(@.name, "foo")]""").Evaluate(document, navigator), "foo", "foobar");
    }

    private static TestValue CreateCustomDocument()
    {
        return Object(
            Property("limit", Number(10)),
            Property("items", Array(
                Object(
                    Property("id", Number(1)),
                    Property("name", String("foo")),
                    Property("price", Number(8)),
                    Property("available", Boolean(value: true)),
                    Property("tags", Array(String("a"), String("b")))),
                Object(
                    Property("id", Number(2)),
                    Property("name", String("bar")),
                    Property("price", Number(12)),
                    Property("available", Boolean(value: false)),
                    Property("tags", Array(String("c"))),
                    Property("isbn", String("123"))),
                Object(
                    Property("id", Number(3)),
                    Property("name", String("foobar")),
                    Property("price", Number(7)),
                    Property("available", Boolean(value: true)),
                    Property("tags", Array(String("d")))))),
            Property("metadata", Object(Property("title", String("Catalog")))),
            Property("none", null));
    }

    private static void AssertNames(JsonPathResult<TestValue> result, params string[] expectedNames)
    {
        Assert.Equal(expectedNames.Length, result.Count);
        for (var i = 0; i < expectedNames.Length; i++)
        {
            Assert.True(TestValueNavigator.Instance.TryGetPropertyValue(result[i].Value, "name", out var name));
            Assert.Equal(JsonPathNodeKind.String, name!.Kind);
            Assert.Equal(expectedNames[i], name.StringValue);
        }
    }

    private static JsonPathProperty<TestValue> Property(string name, TestValue? value) => new(name, value);

    private static TestValue Object(params JsonPathProperty<TestValue>[] properties) => TestValue.Object(properties);

    private static TestValue Array(params TestValue?[] items) => TestValue.Array(items);

    private static TestValue String(string value) => TestValue.String(value);

    private static TestValue Number(double value) => TestValue.Number(value);

    private static TestValue Boolean(bool value) => TestValue.Boolean(value);

    private sealed class TestValue
    {
        private TestValue(
            JsonPathNodeKind kind,
            IReadOnlyList<JsonPathProperty<TestValue>>? properties = null,
            IReadOnlyList<TestValue?>? items = null,
            string? stringValue = null,
            double numberValue = 0,
            bool booleanValue = false)
        {
            Kind = kind;
            Properties = properties ?? [];
            Items = items ?? [];
            StringValue = stringValue;
            NumberValue = numberValue;
            BooleanValue = booleanValue;
        }

        public JsonPathNodeKind Kind { get; }

        public IReadOnlyList<JsonPathProperty<TestValue>> Properties { get; }

        public IReadOnlyList<TestValue?> Items { get; }

        public string? StringValue { get; }

        public double NumberValue { get; }

        public bool BooleanValue { get; }

        public static TestValue Object(params JsonPathProperty<TestValue>[] properties)
        {
            return new TestValue(JsonPathNodeKind.Object, properties: properties);
        }

        public static TestValue Array(params TestValue?[] items)
        {
            return new TestValue(JsonPathNodeKind.Array, items: items);
        }

        public static TestValue String(string value)
        {
            return new TestValue(JsonPathNodeKind.String, stringValue: value);
        }

        public static TestValue Number(double value)
        {
            return new TestValue(JsonPathNodeKind.Number, numberValue: value);
        }

        public static TestValue Boolean(bool value)
        {
            return new TestValue(JsonPathNodeKind.Boolean, booleanValue: value);
        }
    }

    private sealed class TestValueNavigator : JsonPathNavigator<TestValue>
    {
        public static TestValueNavigator Instance { get; } = new();

        private TestValueNavigator()
        {
        }

        public override JsonPathNodeKind GetKind(TestValue? value)
        {
            return value?.Kind ?? JsonPathNodeKind.Null;
        }

        public override bool TryGetPropertyValue(TestValue? value, string name, out TestValue? result)
        {
            if (value?.Kind is JsonPathNodeKind.Object)
            {
                foreach (var property in value.Properties)
                {
                    if (property.Name == name)
                    {
                        result = property.Value;
                        return true;
                    }
                }
            }

            result = null;
            return false;
        }

        public override IEnumerable<JsonPathProperty<TestValue>> GetProperties(TestValue? value)
        {
            return value?.Kind is JsonPathNodeKind.Object ? value.Properties : [];
        }

        public override int GetArrayLength(TestValue? value)
        {
            return value?.Kind is JsonPathNodeKind.Array ? value.Items.Count : 0;
        }

        public override bool TryGetElement(TestValue? value, int index, out TestValue? result)
        {
            if (value?.Kind is JsonPathNodeKind.Array && index >= 0 && index < value.Items.Count)
            {
                result = value.Items[index];
                return true;
            }

            result = null;
            return false;
        }

        public override bool TryGetString(TestValue? value, out string? result)
        {
            if (value?.Kind is JsonPathNodeKind.String)
            {
                result = value.StringValue;
                return true;
            }

            result = null;
            return false;
        }

        public override bool TryGetNumber(TestValue? value, out double result)
        {
            if (value?.Kind is JsonPathNodeKind.Number)
            {
                result = value.NumberValue;
                return true;
            }

            result = 0;
            return false;
        }

        public override bool TryGetBoolean(TestValue? value, out bool result)
        {
            if (value?.Kind is JsonPathNodeKind.Boolean)
            {
                result = value.BooleanValue;
                return true;
            }

            result = false;
            return false;
        }
    }

    private sealed class CyclicNode
    {
        public Dictionary<string, CyclicNode?> Properties { get; } = new(StringComparer.Ordinal);

        public string? Text { get; init; }

        /// <summary>Builds a two-node graph where the child points back at its parent.</summary>
        public static CyclicNode CreateCycle()
        {
            var parent = new CyclicNode();
            var child = new CyclicNode();
            parent.Properties["child"] = child;
            parent.Properties["name"] = new CyclicNode { Text = "root" };
            child.Properties["parent"] = parent;
            return parent;
        }
    }

    private sealed class CyclicNavigator : JsonPathNavigator<CyclicNode>
    {
        public static CyclicNavigator Instance { get; } = new();

        public override JsonPathNodeKind GetKind(CyclicNode? value)
        {
            if (value is null)
                return JsonPathNodeKind.Null;

            return value.Text is null ? JsonPathNodeKind.Object : JsonPathNodeKind.String;
        }

        public override bool TryGetPropertyValue(CyclicNode? value, string name, out CyclicNode? result)
        {
            result = null;
            return value is not null && value.Properties.TryGetValue(name, out result);
        }

        public override IEnumerable<JsonPathProperty<CyclicNode>> GetProperties(CyclicNode? value)
        {
            if (value is null)
                yield break;

            foreach (var property in value.Properties)
            {
                yield return new JsonPathProperty<CyclicNode>(property.Key, property.Value);
            }
        }

        public override int GetArrayLength(CyclicNode? value) => 0;

        public override bool TryGetElement(CyclicNode? value, int index, out CyclicNode? result)
        {
            result = null;
            return false;
        }

        public override bool TryGetString(CyclicNode? value, out string? result)
        {
            result = value?.Text;
            return result is not null;
        }

        public override bool TryGetNumber(CyclicNode? value, out double result)
        {
            result = 0;
            return false;
        }

        public override bool TryGetBoolean(CyclicNode? value, out bool result)
        {
            result = false;
            return false;
        }
    }
}

#pragma warning disable MA0048 // File name must match type name
#region JsonPath_CustomNavigatorTypes
internal sealed class MyNode
{
    private MyNode(JsonPathNodeKind kind) => Kind = kind;

    public JsonPathNodeKind Kind { get; }
    public object? Value { get; private init; } // string, double or bool
    public Dictionary<string, MyNode?> Properties { get; private init; } = [];
    public List<MyNode?> Items { get; private init; } = [];

    public static MyNode Object(Dictionary<string, MyNode?> properties) => new(JsonPathNodeKind.Object) { Properties = properties };
    public static MyNode Array(params MyNode?[] items) => new(JsonPathNodeKind.Array) { Items = [.. items] };
    public static MyNode String(string value) => new(JsonPathNodeKind.String) { Value = value };
    public static MyNode Number(double value) => new(JsonPathNodeKind.Number) { Value = value };
    public static MyNode Boolean(bool value) => new(JsonPathNodeKind.Boolean) { Value = value };
}

internal sealed class MyNodeNavigator : JsonPathNavigator<MyNode>
{
    public static MyNodeNavigator Instance { get; } = new();

    // A null node is JSON null
    public override JsonPathNodeKind GetKind(MyNode? value) => value?.Kind ?? JsonPathNodeKind.Null;

    public override IEnumerable<JsonPathProperty<MyNode>> GetProperties(MyNode? value)
        => value?.Properties.Select(property => new JsonPathProperty<MyNode>(property.Key, property.Value)) ?? [];

    public override bool TryGetPropertyValue(MyNode? value, string name, out MyNode? result)
    {
        result = null;
        return value is not null && value.Properties.TryGetValue(name, out result);
    }

    public override int GetArrayLength(MyNode? value) => value?.Items.Count ?? 0;

    public override bool TryGetElement(MyNode? value, int index, out MyNode? result)
    {
        if (value is not null && index >= 0 && index < value.Items.Count)
        {
            result = value.Items[index];
            return true;
        }

        result = null;
        return false;
    }

    public override bool TryGetString(MyNode? value, out string? result)
    {
        result = value?.Value as string;
        return result is not null;
    }

    public override bool TryGetNumber(MyNode? value, out double result)
    {
        if (value?.Value is double number)
        {
            result = number;
            return true;
        }

        result = 0;
        return false;
    }

    public override bool TryGetBoolean(MyNode? value, out bool result)
    {
        if (value?.Value is bool boolean)
        {
            result = boolean;
            return true;
        }

        result = false;
        return false;
    }
}
#endregion

internal sealed class TextNumberNode
{
    public TextNumberNode(string text)
    {
        Text = text;
    }

    private TextNumberNode(TextNumberNode[] items)
    {
        Items = items;
    }

    public string? Text { get; }

    public TextNumberNode[]? Items { get; }

    public static TextNumberNode Array(params TextNumberNode[] items) => new(items);
}

/// <summary>A navigator over numbers known by their text only, such as values read from a CSV file.</summary>
internal sealed class TextNumberNavigator : JsonPathNavigator<TextNumberNode>
{
    public static TextNumberNavigator Instance { get; } = new();

    public override JsonPathNodeKind GetKind(TextNumberNode? value) => value?.Items is not null ? JsonPathNodeKind.Array : JsonPathNodeKind.Number;

    public override bool TryGetPropertyValue(TextNumberNode? value, string name, out TextNumberNode? result)
    {
        result = null;
        return false;
    }

    public override IEnumerable<JsonPathProperty<TextNumberNode>> GetProperties(TextNumberNode? value) => [];

    public override int GetArrayLength(TextNumberNode? value) => value?.Items?.Length ?? 0;

    public override bool TryGetElement(TextNumberNode? value, int index, out TextNumberNode? result)
    {
        result = value?.Items?[index];
        return result is not null;
    }

    public override bool TryGetString(TextNumberNode? value, out string? result)
    {
        result = null;
        return false;
    }

    // Every value rounds to the same double, as the numbers of the test do
    public override bool TryGetNumber(TextNumberNode? value, out double result)
    {
        result = 9007199254740992;
        return value?.Text is not null;
    }

    public override bool TryGetNumberText(TextNumberNode? value, [NotNullWhen(true)] out string? result)
    {
        result = value?.Text;
        return result is not null;
    }

    public override bool TryGetBoolean(TextNumberNode? value, out bool result)
    {
        result = false;
        return false;
    }
}

/// <summary>A stream of <c>[{"id":0,"name":"item0"},...]</c>, generated as it is read.</summary>
internal sealed class GeneratedArrayStream(int count) : Stream
{
    private readonly byte[] _item = new byte[64];
    private int _index = -1;
    private int _itemLength;
    private int _itemPosition;
    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_itemPosition == _itemLength)
        {
            if (_index > count)
                return 0;

            _index++;
            var text = _index switch
            {
                0 => "[",
                _ when _index == count + 1 => "]",
                _ => (_index > 1 ? "," : "") + "{\"id\":" + (_index - 1).ToString(CultureInfo.InvariantCulture) + ",\"name\":\"item" + (_index - 1).ToString(CultureInfo.InvariantCulture) + "\"}",
            };
            _itemLength = Encoding.UTF8.GetBytes(text, _item);
            _itemPosition = 0;
        }

        var length = Math.Min(buffer.Length, _itemLength - _itemPosition);
        _item.AsSpan(_itemPosition, length).CopyTo(buffer);
        _itemPosition += length;
        _position += length;
        return length;
    }

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A stream that returns one chunk per read, and fails when it is read past them, as a stream that waits would block.</summary>
internal sealed class ChunkStream(string[] chunks) : Stream
{
    private int _index;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_index == chunks.Length)
            throw new InvalidOperationException("The stream is read past the data it has received.");

        var bytes = Encoding.UTF8.GetBytes(chunks[_index++]);
        bytes.CopyTo(buffer);
        return bytes.Length;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(Read(buffer, offset, count));

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
#pragma warning restore MA0048
