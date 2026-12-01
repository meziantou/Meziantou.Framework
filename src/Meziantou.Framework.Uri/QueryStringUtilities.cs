#pragma warning disable CA1054 // URI-like parameters should not be strings
using System.Text.Encodings.Web;
using Microsoft.Extensions.Primitives;

namespace Meziantou.Framework;

/// <summary>Provides methods for parsing and manipulating query strings.</summary>
public static class QueryStringUtilities
{
    /// <summary>Append the given query key and value to the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="name">The name of the query key.</param>
    /// <param name="value">The query value.</param>
    /// <returns>The combined result.</returns>
    /// <remarks>A <see langword="null"/> <paramref name="value"/> appends nothing, which is how <see cref="RemoveQueryString"/> drops a parameter.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static string AddQueryString(string uri, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(name);

        return AddQueryString(uri, [new KeyValuePair<string, string?>(name, value)]);
    }

    /// <summary>Append the given query keys and values to the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A dictionary of query keys and values to append.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string AddQueryString(string uri, IDictionary<string, string?> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        return AddQueryString(uri, (IEnumerable<KeyValuePair<string, string?>>)queryString);
    }

    /// <summary>Append the given query keys and values to the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of query names and values to append, or <see langword="null"/>.</param>
    /// <returns>The combined result.</returns>
    /// <remarks>Unlike the other overloads, a <see langword="null"/> <paramref name="queryString"/> returns <paramref name="uri"/> unchanged.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    public static string AddQueryString(string uri, IEnumerable<(string Name, string? Value)>? queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (queryString is null)
            return uri;

        return AddQueryString(uri, queryString.Select(tuple => KeyValuePair.Create(tuple.Name, tuple.Value)));
    }

    /// <summary>Append the given query keys and values to the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of query names and values to append.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string AddQueryString(string uri, IEnumerable<(string Name, StringValues Value)> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        return AddQueryString(uri, queryString.Select(tuple => KeyValuePair.Create(tuple.Name, tuple.Value)));
    }

    /// <summary>Append the given query keys and values to the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of query names and values to append.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string AddQueryString(string uri, IEnumerable<KeyValuePair<string, StringValues>> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        return AddQueryString(uri, queryString.SelectMany(kvp => kvp.Value, (kvp, v) => KeyValuePair.Create(kvp.Key, v)));
    }

    /// <summary>Append the given query keys and values to the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to append.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string AddQueryString(string uri, IEnumerable<KeyValuePair<string, string?>> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        // The query string must be inserted before the first occurrence of the anchor.
        var (beforeQuery, query, anchorText) = SplitUri(uri);

        var hasQuery = query is not null;

        var sb = new StringBuilder();
        sb.Append(beforeQuery);
        if (query is not null)
        {
            sb.Append('?').Append(query);
        }

        foreach (var parameter in queryString)
        {
            if (parameter.Value is null)
            {
                continue;
            }

            sb.Append(hasQuery ? '&' : '?');
            sb.Append(UrlEncoder.Default.Encode(parameter.Key));
            sb.Append('=');
            sb.Append(UrlEncoder.Default.Encode(parameter.Value));
            hasQuery = true;
        }

        sb.Append(anchorText);
        return sb.ToString();
    }

    /// <summary>Replace the query string with the given query key and value.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to set.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string SetQueryString(string uri, IEnumerable<KeyValuePair<string, StringValues>> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        return SetQueryString(uri, queryString.SelectMany(kvp => kvp.Value, (kvp, v) => KeyValuePair.Create(kvp.Key, v)));
    }

    /// <summary>Replace the query string with the given query key and value.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to set.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string SetQueryString(string uri, IEnumerable<KeyValuePair<string, string?>> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        var (beforeQuery, _, anchorText) = SplitUri(uri);

        var sb = new StringBuilder();
        sb.Append(beforeQuery);

        var hasQuery = false;
        foreach (var parameter in queryString)
        {
            if (parameter.Value is null)
            {
                continue;
            }

            sb.Append(hasQuery ? '&' : '?');
            sb.Append(UrlEncoder.Default.Encode(parameter.Key));
            sb.Append('=');
            sb.Append(UrlEncoder.Default.Encode(parameter.Value));
            hasQuery = true;
        }

        sb.Append(anchorText);
        return sb.ToString();
    }

    /// <summary>Adds or replaces the given query keys and values in the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to set.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string AddOrReplaceQueryString(string uri, IEnumerable<(string Name, string? Value)> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        return AddOrReplaceQueryStringCore(uri, queryString.Select(tuple => KeyValuePair.Create(tuple.Name, new StringValues(tuple.Value))));
    }

    /// <summary>Adds or replaces the given query keys and values in the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to set.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string AddOrReplaceQueryString(string uri, IEnumerable<(string Name, StringValues Value)> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        return AddOrReplaceQueryStringCore(uri, queryString.Select(tuple => KeyValuePair.Create(tuple.Name, tuple.Value)));
    }

    /// <summary>Adds or replaces the given query keys and values in the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to set.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string AddOrReplaceQueryString(string uri, IEnumerable<KeyValuePair<string, StringValues>> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        return AddOrReplaceQueryStringCore(uri, queryString);
    }

    /// <summary>Adds or replaces the given query key and value in the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="name">The name of the query key.</param>
    /// <param name="value">The query value.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static string AddOrReplaceQueryString(string uri, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(name);

        var parsed = ParseNullableQuery(GetQueryString(uri));
        if (parsed is null)
            return AddQueryString(uri, name, value);

        parsed[name] = value;
        return SetQueryString(uri, parsed);
    }

    /// <summary>Adds or replaces the given query keys and values in the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to set.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="queryString"/> is <see langword="null"/>.</exception>
    public static string AddOrReplaceQueryString(string uri, IEnumerable<KeyValuePair<string, string?>> queryString)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(queryString);

        return AddOrReplaceQueryStringCore(uri, queryString.Select(parameter => KeyValuePair.Create(parameter.Key, new StringValues(parameter.Value))));
    }

    /// <summary>Removes the specified query parameter from the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="name">The name of the query key.</param>
    /// <returns>The combined result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static string RemoveQueryString(string uri, string name)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(name);

        return AddOrReplaceQueryString(uri, name, value: null);
    }

    /// <summary>Parse a query string into its component key and value parts.</summary>
    /// <param name="queryString">The raw query string value, with or without the leading '?'.</param>
    /// <returns>A collection of parsed keys and values.</returns>
    public static QueryStringParameterCollection ParseQuery(string? queryString)
    {
        var result = ParseNullableQuery(queryString);

        if (result is null)
            return new QueryStringParameterCollection();

        return result;
    }

    /// <summary>Parse a query string into its component key and value parts.</summary>
    /// <param name="queryString">The raw query string value, with or without the leading '?'.</param>
    /// <returns>A collection of parsed keys and values, null if there are no entries.</returns>
    public static QueryStringParameterCollection? ParseNullableQuery(string? queryString)
    {
        var result = new QueryStringParameterCollection();

        if (string.IsNullOrEmpty(queryString) || queryString == "?")
        {
            return null;
        }

        var scanIndex = 0;
        if (queryString[0] == '?')
        {
            scanIndex = 1;
        }

        var textLength = queryString.Length;
        var equalIndex = queryString.IndexOf('=', StringComparison.Ordinal);
        if (equalIndex == -1)
        {
            equalIndex = textLength;
        }

        while (scanIndex < textLength)
        {
            var delimiterIndex = queryString.IndexOf('&', scanIndex, StringComparison.Ordinal);
            if (delimiterIndex == -1)
            {
                delimiterIndex = textLength;
            }

            if (equalIndex < delimiterIndex)
            {
                while (scanIndex != equalIndex && char.IsWhiteSpace(queryString[scanIndex]))
                {
                    ++scanIndex;
                }

                var name = queryString[scanIndex..equalIndex];
                var value = queryString.Substring(equalIndex + 1, delimiterIndex - equalIndex - 1);
                result.Append(DecodeComponent(name), DecodeComponent(value));
                equalIndex = queryString.IndexOf('=', delimiterIndex, StringComparison.Ordinal);
                if (equalIndex == -1)
                {
                    equalIndex = textLength;
                }
            }
            else
            {
                if (delimiterIndex > scanIndex)
                {
                    result.Append(DecodeComponent(queryString[scanIndex..delimiterIndex]), "");
                }
            }

            scanIndex = delimiterIndex + 1;
        }

        if (result.IsEmpty)
        {
            return null;
        }

        return result;
    }

    private static string AddOrReplaceQueryStringCore(string uri, IEnumerable<KeyValuePair<string, StringValues>> queryString)
    {
        // A name can be supplied several times, so its values are grouped before they replace the ones of the URI
        var supplied = new QueryStringParameterCollection();
        foreach (var (name, values) in queryString)
        {
            supplied.Append(name, values);
        }

        var parsed = ParseNullableQuery(GetQueryString(uri));
        if (parsed is null)
            return AddQueryString(uri, supplied);

        foreach (var (name, values) in supplied)
        {
            parsed[name] = values;
        }

        return SetQueryString(uri, parsed);
    }

    private static string DecodeComponent(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

    private static string? GetQueryString(string uri)
    {
        return SplitUri(uri).Query;
    }

    /// <summary>Splits the URI around its query string.</summary>
    /// <param name="uri">The URI to split.</param>
    /// <returns>
    /// The part before the query, the query without its leading '?' (<see langword="null"/> when the URI has no query),
    /// and the fragment including its leading '#' (empty when the URI has no fragment).
    /// </returns>
    /// <remarks>
    /// The fragment starts at the first '#', so a '?' after that point is fragment content rather than
    /// the query delimiter. "http://example.com/#a?b" has a fragment of "#a?b" and no query.
    /// </remarks>
    private static (string BeforeQuery, string? Query, string Anchor) SplitUri(string uri)
    {
        var anchorIndex = uri.IndexOf('#', StringComparison.Ordinal);
        var anchor = anchorIndex == -1 ? "" : uri[anchorIndex..];
        var beforeAnchor = anchorIndex == -1 ? uri : uri[..anchorIndex];

        var queryIndex = beforeAnchor.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex == -1)
            return (beforeAnchor, null, anchor);

        return (beforeAnchor[..queryIndex], beforeAnchor[(queryIndex + 1)..], anchor);
    }
}
