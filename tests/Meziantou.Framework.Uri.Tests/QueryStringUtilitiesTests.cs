using Microsoft.Extensions.Primitives;

namespace Meziantou.Framework.Uri.Tests;

public sealed class QueryStringUtilitiesTests
{
    [Fact]
    public void ReadmeExample_Usage()
    {
        #region QueryStringUtilities_Usage
        var query = QueryStringUtilities.ParseQuery("?author=meziantou&tag=dotnet&tag=csharp");
        Assert.Equal("meziantou", query["author"].ToString());
        Assert.Equal(["dotnet", "csharp"], query["tag"].ToArray());

        var uri = "https://www.meziantou.net/?author=meziantou";
        Assert.Equal("https://www.meziantou.net/?author=meziantou&name=value", QueryStringUtilities.AddQueryString(uri, "name", "value"));
        Assert.Equal("https://www.meziantou.net/?author=john", QueryStringUtilities.AddOrReplaceQueryString(uri, "author", "john"));

        // Replace the whole query string
        Assert.Equal("https://www.meziantou.net/?name=value", QueryStringUtilities.SetQueryString(uri, [KeyValuePair.Create("name", (string?)"value")]));

        // Remove a query string parameter
        Assert.Equal("https://www.meziantou.net/", QueryStringUtilities.RemoveQueryString(uri, "author"));
        #endregion
    }

    [Fact]
    public void SetQueryString_Append()
    {
        var uri = "http://www.example.com/";
        var actual = QueryStringUtilities.SetQueryString(uri, [KeyValuePair.Create("a", new StringValues("1")), KeyValuePair.Create("b", new StringValues(["2", "3"]))]);
        Assert.Equal("http://www.example.com/?a=1&b=2&b=3", actual);
    }

    [Fact]
    public void SetQueryString_PreserveHash()
    {
        var uri = "http://www.example.com/#hash";
        var actual = QueryStringUtilities.SetQueryString(uri, [KeyValuePair.Create("a", new StringValues("1")), KeyValuePair.Create("b", new StringValues(["2", "3"]))]);
        Assert.Equal("http://www.example.com/?a=1&b=2&b=3#hash", actual);
    }

    [Fact]
    public void SetQueryString_OverrideExtraParameters()
    {
        var uri = "http://www.example.com/?a=old&extra#hash";
        var actual = QueryStringUtilities.SetQueryString(uri, [KeyValuePair.Create("a", new StringValues("1")), KeyValuePair.Create("b", new StringValues(["2", "3"]))]);
        Assert.Equal("http://www.example.com/?a=1&b=2&b=3#hash", actual);
    }

    [Fact]
    public void AddOrReplaceQueryString()
    {
        var uri = "http://www.example.com/?a=old&extra=b#hash";
        var actual = QueryStringUtilities.AddOrReplaceQueryString(uri, [KeyValuePair.Create("a", new StringValues("1")), KeyValuePair.Create("b", new StringValues(["2", "3"]))]);
        Assert.Equal("http://www.example.com/?a=1&extra=b&b=2&b=3#hash", actual);
    }

    [Fact]
    public void RemoveQueryString()
    {
        var uri = "http://www.example.com/?a=1&b=2&a=3#hash";
        var actual = QueryStringUtilities.RemoveQueryString(uri, "a");
        Assert.Equal("http://www.example.com/?b=2#hash", actual);
    }

    [Fact]
    public void RemoveQueryString_QuestionMarkInFragment_DoesNotThrow()
    {
        var uri = "http://www.example.com/#/search?x=1";
        var actual = QueryStringUtilities.RemoveQueryString(uri, "x");
        Assert.Equal("http://www.example.com/#/search?x=1", actual);
    }

    [Fact]
    public void AddOrReplaceQueryString_QuestionMarkInFragment_AddsARealQuery()
    {
        var uri = "http://www.example.com/#/search?x=1";
        var actual = QueryStringUtilities.AddOrReplaceQueryString(uri, "a", "1");
        Assert.Equal("http://www.example.com/?a=1#/search?x=1", actual);
    }

    [Fact]
    public void SetQueryString_QuestionMarkInFragment_DoesNotDuplicateTheFragment()
    {
        var uri = "http://www.example.com/#/search?x=1";
        var actual = QueryStringUtilities.SetQueryString(uri, [KeyValuePair.Create<string, string?>("a", "1")]);
        Assert.Equal("http://www.example.com/?a=1#/search?x=1", actual);
    }

    [Fact]
    public void SetQueryString_QueryAndFragmentContainingAQuestionMark()
    {
        var uri = "http://www.example.com/?old=1#/search?x=1";
        var actual = QueryStringUtilities.SetQueryString(uri, [KeyValuePair.Create<string, string?>("a", "1")]);
        Assert.Equal("http://www.example.com/?a=1#/search?x=1", actual);
    }

    [Fact]
    public void AddQueryString_QuestionMarkInFragment_AddsARealQuery()
    {
        var uri = "http://www.example.com/#/search?x=1";
        var actual = QueryStringUtilities.AddQueryString(uri, "a", "1");
        Assert.Equal("http://www.example.com/?a=1#/search?x=1", actual);
    }

    [Fact]
    public void AddQueryString_ExistingQueryAndFragmentContainingAQuestionMark()
    {
        var uri = "http://www.example.com/?old=1#/search?x=1";
        var actual = QueryStringUtilities.AddQueryString(uri, "a", "1");
        Assert.Equal("http://www.example.com/?old=1&a=1#/search?x=1", actual);
    }

    [Fact]
    public void ParameterCollection_AppendAccumulatesValuesInOrder()
    {
        var collection = new QueryStringParameterCollection();
        collection.Append("a", "1");
        collection.Append("b", "2");
        collection.Append("a", "3");
        collection.Append("a", new StringValues(["4", "5"]));

        Assert.Equal(2, collection.Count);
        Assert.Equal<string?>(["1", "3", "4", "5"], collection["a"].ToArray());
        Assert.Equal<string?>(["2"], collection["b"].ToArray());
        Assert.Equal<string>(["a", "b"], collection.Select(kvp => kvp.Key).ToArray());
    }

    [Fact]
    public void ParameterCollection_ReadingBetweenAppendsKeepsAccumulating()
    {
        var collection = new QueryStringParameterCollection();
        collection.Append("a", "1");
        Assert.Equal<string?>(["1"], collection["a"].ToArray());

        collection.Append("a", "2");
        Assert.Equal<string?>(["1", "2"], collection["a"].ToArray());

        collection.Append("a", "3");
        Assert.Equal<string?>(["1", "2", "3"], collection["a"].ToArray());
    }

    [Fact]
    public void ParameterCollection_SetReplacesEveryAppendedValue()
    {
        var collection = new QueryStringParameterCollection();
        collection.Append("a", "1");
        collection.Append("a", "2");
        collection.Set("a", new StringValues("3"));

        Assert.Equal<string?>(["3"], collection["a"].ToArray());
        Assert.Equal(1, collection.Count);
    }

    [Fact]
    public void ParameterCollection_RemoveAndClear()
    {
        var collection = new QueryStringParameterCollection();
        collection.Append("a", "1");
        collection.Append("b", "2");

        Assert.True(collection.Remove("a"));
        Assert.False(collection.Remove("a"));
        Assert.Empty(collection["a"].ToArray());
        Assert.Equal(1, collection.Count);

        collection.Clear();
        Assert.True(collection.IsEmpty);
    }

    [Fact]
    public void ParseQuery_ManyValuesForTheSameName()
    {
        const int Count = 20_000;
        var query = string.Join("&", Enumerable.Range(0, Count).Select(i => "a=" + i.ToString(CultureInfo.InvariantCulture)));

        var result = QueryStringUtilities.ParseQuery(query);

        Assert.Equal(1, result.Count);
        Assert.HasCount(Count, result["a"].ToArray());
        Assert.Equal("0", result["a"][0]);
        Assert.Equal((Count - 1).ToString(CultureInfo.InvariantCulture), result["a"][Count - 1]);
    }

    [Fact]
    public void ParseQuery_ManyDistinctNames()
    {
        const int Count = 200_000;
        var query = string.Join("&", Enumerable.Range(0, Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"key{i}={i}")));

        var result = QueryStringUtilities.ParseQuery(query + "&key0=last&KEY0=upper");

        Assert.Equal(Count + 1, result.Count);
        Assert.Equal<string?>(["0", "last"], result["key0"].ToArray());
        Assert.Equal<string?>(["upper"], result["KEY0"].ToArray());
        Assert.Empty(result["missing"].ToArray());
        var index = 0;
        foreach (var parameter in result.Take(Count))
        {
            if (parameter.Key != "key" + index.ToString(CultureInfo.InvariantCulture))
            {
                Assert.Fail($"Unexpected parameter '{parameter.Key}' at index {index}");
            }

            index++;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(100)]
    public void ParameterCollection_OperationsDoNotDependOnTheNumberOfParameters(int count)
    {
        var collection = new QueryStringParameterCollection();
        for (var i = 0; i < count; i++)
        {
            collection.Append("key" + i.ToString(CultureInfo.InvariantCulture), "a");
        }

        // A removed parameter can be added again, at the end
        Assert.True(collection.Remove("key0"));
        Assert.False(collection.Remove("key0"));
        Assert.Empty(collection["key0"].ToArray());
        collection.Append("key0", "b");
        collection.Append("key0", "c");
        Assert.Equal(count, collection.Count);
        Assert.Equal("key0", collection.Last().Key);
        Assert.Equal<string?>(["b", "c"], collection["key0"].ToArray());

        collection["key0"] = "d";
        collection["new"] = "e";
        Assert.Equal(count + 1, collection.Count);
        Assert.Equal<string?>(["d"], collection["key0"].ToArray());
        Assert.Equal<string?>(["e"], collection["new"].ToArray());

        // Not valid according to the annotations, but accepted
        Assert.False(collection.Remove(null!));
        collection.Append(null!, "f");
        collection.Append("after", "g");
        Assert.Equal<string?>(["f"], collection[null!].ToArray());
        Assert.True(collection.Remove(null!));
        Assert.Empty(collection[null!].ToArray());

        collection.Clear();
        Assert.True(collection.IsEmpty);
        Assert.Empty(collection["key0"].ToArray());
        collection.Append("key0", "h");
        Assert.Equal<string?>(["h"], collection["key0"].ToArray());
    }

    [Fact]
    public void AddQueryString_NullValue_AppendsNothing()
    {
        Assert.Equal("http://www.example.com/", QueryStringUtilities.AddQueryString("http://www.example.com/", "a", value: null));
    }

    [Fact]
    public void AddQueryString_NullTupleCollection_ReturnsTheUriUnchanged()
    {
        Assert.Equal("http://www.example.com/", QueryStringUtilities.AddQueryString("http://www.example.com/", (IEnumerable<(string Name, string? Value)>?)null));
    }

    [Fact]
    public void AddQueryString_NullCollection_ThrowsForTheDocumentedParameter()
    {
        var exception = Assert.Throws<ArgumentNullException>(
            () => QueryStringUtilities.AddQueryString("http://www.example.com/", (IEnumerable<(string Name, StringValues Value)>)null!));

        Assert.Equal("queryString", exception.ParamName);
    }

    [Theory]
    [InlineData("?a%20b&c+d", "a b", "c d")]
    [InlineData("a%20b=1&c+d", "a b", "c d")]
    [InlineData("a%20b&c+d=1", "a b", "c d")]
    [InlineData("a%2Bb&%26%3D", "a+b", "&=")]
    public void ParseQuery_NameWithoutEqualsSign_IsDecoded(string query, string name1, string name2)
    {
        Assert.Equal<string>([name1, name2], QueryStringUtilities.ParseQuery(query).Select(parameter => parameter.Key).ToArray());
    }

    [Fact]
    public void ParseQuery_NameWithAndWithoutEqualsSign_IsTheSameParameter()
    {
        var query = QueryStringUtilities.ParseQuery("?a%20b&a+b=1");

        Assert.Equal(1, query.Count);
        Assert.Equal<string?>(["", "1"], query["a b"].ToArray());
    }

    [Theory]
    [InlineData("https://example.com/?a%20b", "https://example.com/")]
    [InlineData("https://example.com/?a+b", "https://example.com/")]
    [InlineData("https://example.com/?a%20b&c%20d", "https://example.com/?c%20d")]
    public void RemoveQueryString_NameWithoutEqualsSign(string uri, string expected)
    {
        Assert.Equal(expected, QueryStringUtilities.RemoveQueryString(uri, "a b"));
    }

    [Theory]
    [InlineData("https://example.com/?a%20b", "https://example.com/?a%20b=1")]
    [InlineData("https://example.com/?a+b&c+d", "https://example.com/?a%20b=1&c+d")]
    public void AddOrReplaceQueryString_NameWithoutEqualsSign(string uri, string expected)
    {
        Assert.Equal(expected, QueryStringUtilities.AddOrReplaceQueryString(uri, "a b", "1"));
    }

    [Theory]
    // Not valid UTF-8: the bytes of another encoding, or a binary value
    [InlineData("?x=%FF&p=1", "?x=%FF")]
    [InlineData("?x=%FF&p=1&y=%E9t%E9", "?x=%FF&y=%E9t%E9")]
    [InlineData("?%FF&p=1&%E9=%25FF", "?%FF&%E9=%25FF")]
    [InlineData("?%25FF=%25FF&p", "?%25FF=%25FF")]
    // Other ways to write the same parameters
    [InlineData("?q=a+b&debug&p=1&u=http://a/?b&e=%c3%a9%7E&f=\u00E9 '", "?q=a+b&debug&u=http://a/?b&e=%c3%a9%7E&f=\u00E9 '")]
    [InlineData("?a=1&b=2&p=1&a=3&p=2&=4", "?a=1&b=2&a=3&=4")]
    [InlineData("?a=1=2&%70=1&b==", "?a=1=2&b==")]
    [InlineData("?p=1&a=1&&b=2&", "?a=1&b=2")]
    // The first '?' starts the query, and the next one is a part of the name
    [InlineData("?p=1&?p=2", "??p=2")]
    [InlineData("??p=2&p=1", "??p=2")]
    [InlineData("?a=%FF", "?a=%FF")]
    [InlineData("?p=1", "")]
    [InlineData("?&", "?&")]
    public void AddOrReplaceAndRemoveQueryString_KeepTheOtherParametersAsTheyAreWritten(string query, string expected)
    {
        Assert.Equal("https://example.com/" + expected + "#%FF", QueryStringUtilities.RemoveQueryString("https://example.com/" + query + "#%FF", "p"));
        Assert.Equal("https://example.com/" + expected + "#%FF", QueryStringUtilities.AddOrReplaceQueryString("https://example.com/" + query + "#%FF", [("p", (string?)null)]));

        // The new parameter is written after the other ones
        Assert.Equal(expected + (expected is "" ? "?" : "&") + "new=%25FF", QueryStringUtilities.AddOrReplaceQueryString(query, [("p", (string?)null), ("new", "%FF")]));
    }

    [Theory]
    [InlineData("?x=%FF&y=%E9t%E9", "?x=%FF&y=%E9t%E9&p=1&p=2")]
    [InlineData("?p=%FF&y=%E9&p=3", "?p=1&p=2&y=%E9")]
    [InlineData("?y=%E9&%70&z+", "?y=%E9&p=1&p=2&z+")]
    public void AddOrReplaceQueryString_ReplacesTheFirstOccurrence(string uri, string expected)
    {
        Assert.Equal(expected, QueryStringUtilities.AddOrReplaceQueryString(uri, [("p", new StringValues(["1", "2"]))]));
    }

    [Fact]
    public void AddOrReplaceQueryString_ManyParameters()
    {
        const int Count = 50_000;
        static string Write(string prefix, int start, int end) => string.Join('&', Enumerable.Range(start, end - start).Select(i => string.Create(CultureInfo.InvariantCulture, $"{prefix}{i}=%FF")));

        var uri = "?" + Write("a", 0, Count);
        var supplied = Enumerable.Range(Count / 2, Count).Select(i => KeyValuePair.Create("a" + i.ToString(CultureInfo.InvariantCulture), (string?)(i < Count ? null : "\u00FF")));
        var expected = "?" + Write("a", 0, Count / 2) + "&" + Write("a", Count, Count + (Count / 2)).Replace("%FF", "%C3%BF", StringComparison.Ordinal);
        Assert.Equal(expected, QueryStringUtilities.AddOrReplaceQueryString(uri, supplied));
    }

    [Fact]
    public void SetQueryString_ParsedInvalidUtf8_IsEncodedAsText()
    {
        Assert.Equal("?x=%25FF", QueryStringUtilities.SetQueryString("", QueryStringUtilities.ParseQuery("?x=%FF")));
    }

    [Theory]
    [InlineData("https://example.com/", "https://example.com/?x=1&x=2&y=3")]
    [InlineData("https://example.com/?existing=1", "https://example.com/?existing=1&x=1&x=2&y=3")]
    [InlineData("https://example.com/?x=0&existing=1&x=9#hash", "https://example.com/?x=1&x=2&existing=1&y=3#hash")]
    [InlineData("https://example.com/?z=0", "https://example.com/?x=1&x=2&y=3")]
    [InlineData("https://example.com/?z=0&existing=1", "https://example.com/?existing=1&x=1&x=2&y=3")]
    public void AddOrReplaceQueryString_RepeatedName_KeepsAllTheSuppliedValues(string uri, string expected)
    {
        // The null values remove "z", and do not discard the values of "x"
        (string Name, string? Value)[] values = [("x", "1"), ("y", "3"), ("z", null), ("x", "2"), ("x", null)];

        Assert.Equal(expected, QueryStringUtilities.AddOrReplaceQueryString(uri, values));
        Assert.Equal(expected, QueryStringUtilities.AddOrReplaceQueryString(uri, values.Select(value => (value.Name, new StringValues(value.Value)))));
        Assert.Equal(expected, QueryStringUtilities.AddOrReplaceQueryString(uri, values.Select(value => KeyValuePair.Create(value.Name, value.Value))));
        Assert.Equal(expected, QueryStringUtilities.AddOrReplaceQueryString(uri, values.Select(value => KeyValuePair.Create(value.Name, new StringValues(value.Value)))));
    }

    [Theory]
    [InlineData("http://www.example.com/?", "http://www.example.com/?&a=1", "http://www.example.com/?a=1")]
    [InlineData("http://www.example.com/?#hash", "http://www.example.com/?&a=1#hash", "http://www.example.com/?a=1#hash")]
    [InlineData("http://www.example.com/#", "http://www.example.com/?a=1#", "http://www.example.com/?a=1#")]
    [InlineData("", "?a=1", "?a=1")]
    public void EmptyQuery(string uri, string expectedAdd, string expectedSet)
    {
        Assert.Equal(expectedAdd, QueryStringUtilities.AddQueryString(uri, "a", "1"));
        Assert.Equal(expectedAdd, QueryStringUtilities.AddQueryString(uri, [KeyValuePair.Create("a", new StringValues("1"))]));
        Assert.Equal(expectedSet, QueryStringUtilities.SetQueryString(uri, [KeyValuePair.Create("a", new StringValues("1"))]));
        Assert.Equal(uri, QueryStringUtilities.AddQueryString(uri, "a", value: null));
    }

    [Theory]
    [InlineData("a", "a", 1000)]
    [InlineData(" ", "%20", 1000)]
    [InlineData("\u00E9", "%C3%A9", 1000)]
    [InlineData("\U0001F600", "%F0%9F%98%80", 1000)]
    [InlineData("a&\u20AC", "a%26%E2%82%AC", 100)]
    public void LongNameAndValue_AreEncoded(string text, string encodedText, int count)
    {
        var value = string.Concat(Enumerable.Repeat(text, count));
        var encoded = string.Concat(Enumerable.Repeat(encodedText, count));

        Assert.Equal($"http://www.example.com/?{encoded}={encoded}#hash", QueryStringUtilities.AddQueryString("http://www.example.com/#hash", value, value));
        Assert.Equal($"http://www.example.com/?{encoded}={encoded}#hash", QueryStringUtilities.SetQueryString("http://www.example.com/?b=1#hash", [KeyValuePair.Create(value, (string?)value)]));
    }

    [Theory]
    [InlineData('\uD83D')]
    [InlineData('\uDE00')]
    public void UnpairedSurrogate_IsReplaced(char surrogate)
    {
        Assert.Equal("http://www.example.com/?a=b%EF%BF%BD", QueryStringUtilities.AddQueryString("http://www.example.com/", "a", "b" + surrogate));
        Assert.Equal("http://www.example.com/?a=%EF%BF%BDb", QueryStringUtilities.AddQueryString("http://www.example.com/", "a", surrogate + "b"));
    }

    [Fact]
    public void NullName_ThrowsOnlyWhenThereIsAValue()
    {
        const string Uri = "http://www.example.com/";
        Assert.Throws<ArgumentNullException>(() => QueryStringUtilities.AddQueryString(Uri, [KeyValuePair.Create((string)null!, (string?)"1")]));
        Assert.Throws<ArgumentNullException>(() => QueryStringUtilities.AddQueryString(Uri, [KeyValuePair.Create((string)null!, new StringValues("1"))]));
        Assert.Throws<ArgumentNullException>(() => QueryStringUtilities.SetQueryString(Uri, [KeyValuePair.Create((string)null!, (string?)"1")]));
        Assert.Throws<ArgumentNullException>(() => QueryStringUtilities.SetQueryString(Uri, [KeyValuePair.Create((string)null!, new StringValues("1"))]));

        Assert.Equal(Uri, QueryStringUtilities.AddQueryString(Uri, [KeyValuePair.Create((string)null!, (string?)null)]));
        Assert.Equal(Uri, QueryStringUtilities.AddQueryString(Uri, [KeyValuePair.Create((string)null!, StringValues.Empty)]));

        Assert.Throws<ArgumentNullException>(() => QueryStringUtilities.AddOrReplaceQueryString(Uri + "?a=1", [KeyValuePair.Create((string)null!, (string?)"1")]));
        Assert.Equal(Uri + "?a=1", QueryStringUtilities.AddOrReplaceQueryString(Uri + "?a=1", [KeyValuePair.Create((string)null!, (string?)null)]));
    }

    [Fact]
    public void ParseQuery_SeparatorsAndWhiteSpaces()
    {
        // The white spaces before a name are only skipped when the parameter has a '='
        var query = QueryStringUtilities.ParseQuery("?&& a=1=2& b&==&+c=+d%2B&?e");

        Assert.Equal<string>(["a", " b", "", " c", "?e"], query.Select(parameter => parameter.Key).ToArray());
        Assert.Equal("1=2", query["a"].ToString());
        Assert.Equal("=", query[""].ToString());
        Assert.Equal(" d+", query[" c"].ToString());
        Assert.Null(QueryStringUtilities.ParseNullableQuery("?&&"));
    }

    [Fact]
    public void Documentation_ParseQuery()
    {
        #region QueryStringUtilities_ParseQuery
        // The leading "?" is optional, names and values are decoded
        var query = QueryStringUtilities.ParseQuery("q=hello+world&path=%2Fdocs&tag=a&tag=b&debug");

        Assert.Equal("hello world", query["q"].ToString());
        Assert.Equal("/docs", query["path"].ToString());
        Assert.Equal(["a", "b"], query["tag"].ToArray());

        // A parameter without "=" has an empty value
        Assert.Equal("", query["debug"].ToString());

        // A missing parameter has no value
        Assert.True(StringValues.IsNullOrEmpty(query["missing"]));

        // Parameters are enumerated in the order of the query string
        Assert.Equal(["q", "path", "tag", "debug"], query.Select(parameter => parameter.Key));

        // ParseNullableQuery returns null instead of an empty collection
        Assert.Null(QueryStringUtilities.ParseNullableQuery("?"));
        Assert.True(QueryStringUtilities.ParseQuery("?").IsEmpty);
        #endregion
    }

    [Fact]
    public void Documentation_EditQuery()
    {
        #region QueryStringUtilities_EditQuery
        var uri = "https://example.com/search?q=books#results";

        // Values are encoded, and the fragment stays at the end
        Assert.Equal(
            "https://example.com/search?q=books&author=Jane%20Doe#results",
            QueryStringUtilities.AddQueryString(uri, "author", "Jane Doe"));

        // Several parameters at once, a name with several values
        Assert.Equal(
            "https://example.com/search?q=books&tag=a&tag=b&page=2#results",
            QueryStringUtilities.AddQueryString(uri, [("tag", new StringValues(["a", "b"])), ("page", new StringValues("2"))]));

        // A null value adds nothing
        Assert.Equal(uri, QueryStringUtilities.AddQueryString(uri, "author", null));

        // AddOrReplaceQueryString replaces every value of the name, and a null value removes it
        Assert.Equal("https://example.com/search?q=novels#results", QueryStringUtilities.AddOrReplaceQueryString(uri, "q", "novels"));
        Assert.Equal("https://example.com/search#results", QueryStringUtilities.AddOrReplaceQueryString(uri, "q", null));

        // The other parameters stay as they are
        Assert.Equal("https://example.com/?q=a+b&debug&page=2", QueryStringUtilities.AddOrReplaceQueryString("https://example.com/?q=a+b&debug", "page", "2"));
        #endregion
    }

    [Fact]
    public void Documentation_ParameterCollection()
    {
        #region QueryStringParameterCollection_Edit
        var uri = "https://example.com/search?q=books&page=3&utm_source=newsletter";

        var query = QueryStringUtilities.ParseQuery(new System.Uri(uri).Query);
        query.Remove("utm_source");
        query.Set("page", "1");
        query.Append("tag", "fiction");
        query.Append("tag", "history");

        Assert.Equal(
            "https://example.com/search?q=books&page=1&tag=fiction&tag=history",
            QueryStringUtilities.SetQueryString(uri, query));
        #endregion
    }
}
