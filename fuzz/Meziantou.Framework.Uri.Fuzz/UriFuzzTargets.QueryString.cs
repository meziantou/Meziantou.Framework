using System.Globalization;
using System.Text.Encodings.Web;
using Meziantou.Framework;
using Meziantou.Framework.Fuzzing;
using Microsoft.Extensions.Primitives;

namespace UriFuzz;

public static partial class UriFuzzTargets
{
    private const int MaxQueryStringParameters = 8;
    private const int MaxQueryStringCollectionOperations = 64;

    /// <summary>
    /// Parses the query string of a URI, and adds, sets, replaces and removes parameters. Nothing throws, and
    /// <c>ParseQuery</c> agrees with <c>ParseNullableQuery</c>. Writing the parsed parameters and parsing them back gives the
    /// same parameters. Each operation gives the parameters it describes, leaves the part before the query and the fragment
    /// unchanged, and keeps the other parameters. Replacing and removing a parameter keeps the other ones as they are written,
    /// character for character. The parameters are encoded as <see cref="System.Text.Encodings.Web.UrlEncoder"/>
    /// encodes each name and each value.
    /// </summary>
    /// <remarks>
    /// The parameters are written with <see cref="System.Text.Encodings.Web.UrlEncoder"/>, which replaces an unpaired
    /// surrogate with U+FFFD, so the expected parameters that are written get the same replacement.
    /// </remarks>
    [FuzzTarget("uri-query-string")]
    [FuzzSeedSource(nameof(GetQueryStringSeeds))]
    [FuzzDictionary(nameof(QueryStringTokens))]
    internal static void QueryStringTarget(ReadOnlySpan<byte> data)
    {
        var texts = ReadTexts(data, 1 + (2 * MaxQueryStringParameters));
        var uri = texts.Count > 0 ? texts[0] : "";
        var parameters = new List<(string Name, string Value)>();
        for (var i = 1; i + 1 < texts.Count; i += 2)
        {
            parameters.Add((texts[i], texts[i + 1]));
        }

        var (prefix, query, fragment) = SplitUri(uri);
        // With its '?', as System.Uri.Query has it: a second '?' is a part of the first name
        var parsed = QueryStringUtilities.ParseQuery("?" + query);
        var nullable = QueryStringUtilities.ParseNullableQuery("?" + query);
        FuzzAssert.Equal(parsed.IsEmpty, nullable is null, "ParseNullableQuery does not return null for a query without parameters");
        FuzzAssert.Equal(Format(parsed), Format(nullable ?? parsed), "ParseQuery and ParseNullableQuery disagree");
        FuzzAssert.Equal(parsed.Count, parsed.Select(parameter => parameter.Key).Distinct(StringComparer.Ordinal).Count(), "A name is listed twice");
        if (query is not null && !query.StartsWith('?', StringComparison.Ordinal))
        {
            FuzzAssert.Equal(Format(parsed), Format(QueryStringUtilities.ParseQuery(query)), "A leading '?' changes the parameters");
        }

        // AddQueryString keeps the query of the URI as it is, and the other operations write all the parameters
        var original = Flatten(parsed);
        var written = Scalar(original);
        CheckUri(QueryStringUtilities.SetQueryString(uri, parsed), prefix, fragment, Group(written), "Writing the parsed parameters");
        CheckUri(QueryStringUtilities.AddQueryString(uri, parameters.Select(parameter => (parameter.Name, (string?)parameter.Value))), prefix, fragment, Group([.. original, .. Scalar(parameters)]), "AddQueryString");
        CheckUri(QueryStringUtilities.SetQueryString(uri, parameters.Select(parameter => KeyValuePair.Create(parameter.Name, (string?)parameter.Value))), prefix, fragment, Group(Scalar(parameters)), "SetQueryString");

        // The parameters are encoded the same way as encoding each name and value in a separate string
        var encoded = parameters.Select(parameter => UrlEncoder.Default.Encode(parameter.Name) + "=" + UrlEncoder.Default.Encode(parameter.Value)).ToList();
        var pairs = parameters.Select(parameter => KeyValuePair.Create(parameter.Name, (string?)parameter.Value)).ToList();
        var valuesPairs = parameters.Select(parameter => KeyValuePair.Create(parameter.Name, new StringValues(parameter.Value))).ToList();
        var added = prefix + (query is null ? "" : "?" + query) + (encoded.Count is 0 ? "" : (query is null ? "?" : "&") + string.Join('&', encoded)) + fragment;
        var set = prefix + (encoded.Count is 0 ? "" : "?" + string.Join('&', encoded)) + fragment;
        FuzzAssert.Equal(added, QueryStringUtilities.AddQueryString(uri, pairs), "AddQueryString(string pairs) gives another URI");
        FuzzAssert.Equal(added, QueryStringUtilities.AddQueryString(uri, valuesPairs), "AddQueryString(StringValues pairs) gives another URI");
        FuzzAssert.Equal(set, QueryStringUtilities.SetQueryString(uri, pairs), "SetQueryString(string pairs) gives another URI");
        FuzzAssert.Equal(set, QueryStringUtilities.SetQueryString(uri, valuesPairs), "SetQueryString(StringValues pairs) gives another URI");

        // The supplied values of a name replace the ones of the URI, whatever the overload
        var supplied = new QueryStringParameterCollection();
        foreach (var (name, value) in parameters)
        {
            supplied.Append(name, value);
        }

        var replaced = Replace(uri, supplied);
        FuzzAssert.Equal(replaced, QueryStringUtilities.AddOrReplaceQueryString(uri, parameters.Select(parameter => (parameter.Name, (string?)parameter.Value))), "AddOrReplaceQueryString(string tuples) gives another URI");
        FuzzAssert.Equal(replaced, QueryStringUtilities.AddOrReplaceQueryString(uri, parameters.Select(parameter => (parameter.Name, new StringValues(parameter.Value)))), "AddOrReplaceQueryString(StringValues tuples) gives another URI");
        FuzzAssert.Equal(replaced, QueryStringUtilities.AddOrReplaceQueryString(uri, pairs), "AddOrReplaceQueryString(string pairs) gives another URI");
        FuzzAssert.Equal(replaced, QueryStringUtilities.AddOrReplaceQueryString(uri, valuesPairs), "AddOrReplaceQueryString(StringValues pairs) gives another URI");

        // A name is decoded the same way with and without '='
        foreach (var (name, _) in parameters)
        {
            if (name.Length is 0)
                continue;

            var encodedName = UrlEncoder.Default.Encode(name);
            FuzzAssert.Equal(Format(QueryStringUtilities.ParseQuery(encodedName + "=")), Format(QueryStringUtilities.ParseQuery(encodedName)), "A name without '=' is decoded differently");
        }

        if (parameters.Count > 0)
        {
            var (name, value) = parameters[0];
            CheckUri(QueryStringUtilities.AddQueryString(uri, name, value), prefix, fragment, Group([.. original, .. Scalar([(name, value)])]), "AddQueryString(name, value)");

            FuzzAssert.Equal(Replace(uri, new QueryStringParameterCollection { [name] = StringValues.Empty }), QueryStringUtilities.RemoveQueryString(uri, name), "RemoveQueryString gives another URI");
            FuzzAssert.Equal(Replace(uri, new QueryStringParameterCollection { [name] = value }), QueryStringUtilities.AddOrReplaceQueryString(uri, name, value), "AddOrReplaceQueryString gives another URI");
        }
    }

    /// <summary>
    /// Runs a sequence of operations on a <see cref="QueryStringParameterCollection"/> and on a list that is always scanned.
    /// Every operation gives the same result, whatever the number of parameters, and both hold the same parameters in the
    /// same order. Each operation is a byte (its kind, and the number of consecutive names it applies to) and a name.
    /// </summary>
    [FuzzTarget("uri-query-string-collection")]
    [FuzzSeedSource(nameof(GetQueryStringCollectionSeeds))]
    internal static void QueryStringCollectionTarget(ReadOnlySpan<byte> data)
    {
        var collection = new QueryStringParameterCollection();
        var model = new List<(string Name, List<string> Values)>();
        for (var step = 0; step < MaxQueryStringCollectionOperations && !data.IsEmpty; step++)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var first = FuzzReader.ReadByte(ref data);
            for (var i = 0; i <= operation >> 3; i++)
            {
                var name = "k" + (first + i).ToString(CultureInfo.InvariantCulture);
                var value = "v" + step.ToString(CultureInfo.InvariantCulture);
                var index = model.FindIndex(parameter => parameter.Name == name);
                switch (operation & 7)
                {
                    case 0 or 1 or 2:
                        collection.Append(name, value);
                        if (index < 0)
                        {
                            model.Add((name, [value]));
                        }
                        else
                        {
                            model[index].Values.Add(value);
                        }

                        break;
                    case 3:
                        collection.Set(name, value);
                        if (index < 0)
                        {
                            model.Add((name, [value]));
                        }
                        else
                        {
                            model[index] = (name, [value]);
                        }

                        break;
                    case 4 or 5:
                        FuzzAssert.Equal(index >= 0, collection.Remove(name), $"Remove({name}) gives another result");
                        if (index >= 0)
                        {
                            model.RemoveAt(index);
                        }

                        break;
                    case 6:
                        FuzzAssert.Equal(index < 0 ? "" : string.Join(",", model[index].Values), string.Join(",", collection.Get(name).ToArray()), $"Get({name}) gives other values");
                        break;
                    default:
                        // Clearing the collection on every value would keep it small
                        if (i is 0 && first is 0)
                        {
                            collection.Clear();
                            model.Clear();
                        }

                        break;
                }
            }

            FuzzAssert.Equal(model.Count, collection.Count, "The number of parameters is different");
        }

        FuzzAssert.Equal(FormatParameters(model), FormatParameters(collection.Select(parameter => (parameter.Key, parameter.Value.Select(value => value!).ToList()))), "The parameters are different");
        foreach (var (name, values) in model)
        {
            FuzzAssert.Equal(string.Join(",", values), string.Join(",", collection[name].ToArray()), $"The values of {name} are different");
        }

        static string FormatParameters(IEnumerable<(string Name, List<string> Values)> parameters)
            => string.Join("&", parameters.Select(parameter => parameter.Name + "=" + string.Join(",", parameter.Values)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetQueryStringCollectionSeeds()
    {
        const byte Append = 0;
        const byte Set = 3;
        const byte Remove = 4;
        const byte Get = 6;
        const byte Clear = 7;
        const byte ManyNames = 31 << 3;

        yield return ("empty", Array.Empty<byte>());
        yield return ("few", [Append, 0, Append, 1, Append, 0, Set, 1, Get, 0, Remove, 0, Remove, 0, Clear, 0, Append, 0]);

        // Each operation applies to 32 names
        yield return ("threshold", [Append | ManyNames, 0, Get | ManyNames, 0, Append, 32, Get | ManyNames, 1, Append | ManyNames, 0]);
        yield return ("many", [Append | ManyNames, 0, Append | ManyNames, 32, Set | ManyNames, 16, Remove | ManyNames, 8, Append | ManyNames, 0, Get | ManyNames, 0, Remove | ManyNames, 0, Remove | ManyNames, 32, Append | ManyNames, 0]);
        yield return ("clear", [Append | ManyNames, 0, Append | ManyNames, 32, Clear, 0, Get | ManyNames, 0, Append | ManyNames, 32, Append | ManyNames, 0]);
    }

    private static void CheckUri(string uri, string prefix, string fragment, string expected, string operation)
    {
        var (actualPrefix, query, actualFragment) = SplitUri(uri);
        FuzzAssert.Equal(prefix, actualPrefix, $"{operation} changes the part before the query");
        FuzzAssert.Equal(fragment, actualFragment, $"{operation} changes the fragment");
        FuzzAssert.Equal(expected, Format(QueryStringUtilities.ParseQuery("?" + query)), $"{operation} gives other parameters ({FuzzAssert.Format(uri)})");
    }

    /// <summary>Replaces the parameters of a URI with a model of the library that works on the list of the parameters as they are written.</summary>
    private static string Replace(string uri, QueryStringParameterCollection supplied)
    {
        var (prefix, query, fragment) = SplitUri(uri);
        var written = (query ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries).Select(parameter => (Text: parameter, IsSupplied: false)).ToList();
        if (written.Count is 0 && query is not null)
        {
            // An empty query is kept, as AddQueryString does
            written.Add((query, IsSupplied: true));
        }

        foreach (var (name, values) in supplied)
        {
            var encoded = values.Select(value => UrlEncoder.Default.Encode(name) + "=" + UrlEncoder.Default.Encode(value!)).Select(parameter => (Text: parameter, IsSupplied: true)).ToList();
            var index = written.FindIndex(parameter => IsNamed(parameter, name));
            written.RemoveAll(parameter => IsNamed(parameter, name));
            written.InsertRange(index < 0 ? written.Count : index, encoded);
        }

        return prefix + (written.Count is 0 ? "" : "?" + string.Join('&', written.Select(parameter => parameter.Text))) + fragment;

        static bool IsNamed((string Text, bool IsSupplied) parameter, string name)
            => !parameter.IsSupplied && QueryStringUtilities.ParseQuery("?" + parameter.Text).Select(item => item.Key).SequenceEqual([name], StringComparer.Ordinal);
    }

    // Same split as QueryStringUtilities: the fragment starts at the first '#', and the query at the first '?' before it
    private static (string Prefix, string? Query, string Fragment) SplitUri(string uri)
    {
        var anchorIndex = uri.IndexOf('#', StringComparison.Ordinal);
        var fragment = anchorIndex < 0 ? "" : uri[anchorIndex..];
        var beforeFragment = anchorIndex < 0 ? uri : uri[..anchorIndex];
        var queryIndex = beforeFragment.IndexOf('?', StringComparison.Ordinal);
        return queryIndex < 0 ? (beforeFragment, null, fragment) : (beforeFragment[..queryIndex], beforeFragment[(queryIndex + 1)..], fragment);
    }

    private static List<(string Name, string Value)> Flatten(IEnumerable<KeyValuePair<string, StringValues>> parameters)
        => [.. parameters.SelectMany(parameter => parameter.Value, (parameter, value) => (parameter.Key, value!))];

    private static List<(string Name, string Value)> Scalar(IEnumerable<(string Name, string Value)> parameters)
        => [.. parameters.Select(parameter => (ToScalarValueString(parameter.Name), ToScalarValueString(parameter.Value)))];

    /// <summary>Groups the values by name, in the order of the first occurrence of each name, as parsing does.</summary>
    private static string Group(IEnumerable<(string Name, string Value)> parameters)
    {
        var collection = new QueryStringParameterCollection();
        foreach (var (name, value) in parameters)
        {
            collection.Append(name, value);
        }

        return Format(collection);
    }

    private static string Format(QueryStringParameterCollection parameters)
        => string.Join(", ", parameters.Select(parameter => FuzzAssert.Format(parameter.Key) + ": [" + string.Join(", ", parameter.Value.Select(FuzzAssert.Format)) + "]"));

    private static IEnumerable<(string Name, byte[] Data)> GetQueryStringSeeds()
    {
        yield return ("empty", Array.Empty<byte>());
        yield return ("parse", Encode([], "http://www.example.com/?a=1&b=2&a=3&c&=d&+e+=f+g&%41=%42#hash"));
        yield return ("add", Encode([], "http://www.example.com/?a=old&extra=b#hash", "a", "1", "b", "2", "b", "3"));
        yield return ("names-without-equals", Encode([], "http://www.example.com/?a%20b&c+d&%41", "a b", "1", "A", "2", "a b", "3"));
        yield return ("repeated-names", Encode([], "http://www.example.com/?existing=1&x=0", "x", "1", "y", "2", "x", "3"));
        yield return ("repeated-names-without-query", Encode([], "http://www.example.com/", "x", "1", "y", "2", "x", "3"));
        yield return ("fragment", Encode([], "http://www.example.com/#/search?x=1", "x", "1"));
        yield return ("special", Encode([], "?a b=c d&%=%&\u00E9=\u00E9", " a&b=", "=?#%+"));

        yield return ("empty-query", Encode([], "http://www.example.com/?#hash", "a", "1"));
        yield return ("unpaired-surrogates", Encode([], "http://www.example.com/", "\uD83D", "a\uDE00", "b\uD83D", "\uDE00c"));

        // Not valid UTF-8, and several ways to write the same parameter
        yield return ("invalid-utf8", Encode([], "http://www.example.com/?x=%FF&p=1&y=%E9t%E9&%FF&%25FF=2#hash", "p", "%FF", "%FF", "1"));
        yield return ("written-as-is", Encode([], "http://www.example.com/?q=a+b&debug&p&&e=%c3%a9%7E&?p&%70=2", "p", "1"));
        yield return ("two-question-marks", Encode([], "http://www.example.com/??p=1&p=2", "p", "3", "?p", "4"));

        // Longer than the initial buffer, and longer once encoded
        yield return ("long-value", Encode([], "http://www.example.com/", new string('a', 300), new string('\u00E9', 300), "b", string.Concat(Enumerable.Repeat("\U0001F600", 100))));

        // More names than the number from which the collection indexes them
        yield return ("many-names", Encode([], "?" + string.Join('&', Enumerable.Range(0, 40).Select(i => string.Create(CultureInfo.InvariantCulture, $"k{i}={i}"))) + "&k0=b&k39=c", "k20", "1", "new", "2"));

        var literals = GetStringLiterals("QueryStringUtilitiesTests.cs").ToList();
        foreach (var literal in literals)
        {
            yield return ("literal", Encode([], literal, "a", "1"));
        }
    }
}
