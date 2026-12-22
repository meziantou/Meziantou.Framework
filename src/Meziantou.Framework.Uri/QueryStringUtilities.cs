#pragma warning disable CA1054 // URI-like parameters should not be strings
using System.Buffers;
using System.Text.Encodings.Web;
using Microsoft.Extensions.Primitives;

namespace Meziantou.Framework;

/// <summary>Provides methods for parsing and manipulating query strings.</summary>
public static class QueryStringUtilities
{
    private const int StackBufferLength = 256;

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

        if (value is null)
            return uri;

        var sb = new ValueStringBuilder(stackalloc char[StackBufferLength]);
        StartUri(ref sb, uri, keepQuery: true, out var hasQuery, out var anchorIndex);
        AppendParameter(ref sb, name, value, ref hasQuery);
        return FinishUri(ref sb, uri, anchorIndex);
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

        return WriteQueryString(uri, queryString, keepQuery: true);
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

        return WriteQueryString(uri, queryString, keepQuery: true);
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

        return WriteQueryString(uri, queryString, keepQuery: false);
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

        return WriteQueryString(uri, queryString, keepQuery: false);
    }

    /// <summary>Adds or replaces the given query keys and values in the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to set.</param>
    /// <returns>The combined result.</returns>
    /// <remarks>The other parameters are kept as they are written in <paramref name="uri"/>.</remarks>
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
    /// <remarks>The other parameters are kept as they are written in <paramref name="uri"/>.</remarks>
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
    /// <remarks>The other parameters are kept as they are written in <paramref name="uri"/>.</remarks>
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
    /// <remarks>The other parameters are kept as they are written in <paramref name="uri"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static string AddOrReplaceQueryString(string uri, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(name);

        return AddOrReplaceQueryStringCore(uri, [KeyValuePair.Create(name, new StringValues(value))]);
    }

    /// <summary>Adds or replaces the given query keys and values in the URI.</summary>
    /// <param name="uri">The base URI.</param>
    /// <param name="queryString">A collection of name value query pairs to set.</param>
    /// <returns>The combined result.</returns>
    /// <remarks>The other parameters are kept as they are written in <paramref name="uri"/>.</remarks>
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
    /// <remarks>The other parameters are kept as they are written in <paramref name="uri"/>.</remarks>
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
    /// <remarks>
    /// An escape sequence that is not valid UTF-8, such as <c>%FF</c>, is kept as it is written. The collection cannot tell it from
    /// the text <c>%FF</c>, so writing the collection back with <see cref="SetQueryString(string, IEnumerable{KeyValuePair{string, StringValues}})"/>
    /// gives <c>%25FF</c>. <see cref="AddOrReplaceQueryString(string, string, string?)"/> and <see cref="RemoveQueryString"/> keep such parameters.
    /// </remarks>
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
        var remaining = queryString.AsSpan();
        if (remaining.StartsWith('?'))
        {
            remaining = remaining[1..];
        }

        // The collection is only created when there is a parameter
        QueryStringParameterCollection? result = null;
        while (TryReadParameter(ref remaining, out var parameter))
        {
            result ??= new QueryStringParameterCollection();
            var equalIndex = parameter.IndexOf('=');
            result.Append(DecodeName(parameter, equalIndex), equalIndex < 0 ? "" : DecodeComponent(parameter[(equalIndex + 1)..]));
        }

        return result;
    }

    /// <summary>Reads the next parameter that is not empty, as it is written in the query string.</summary>
    private static bool TryReadParameter(ref ReadOnlySpan<char> queryString, out ReadOnlySpan<char> parameter)
    {
        while (!queryString.IsEmpty)
        {
            var delimiterIndex = queryString.IndexOf('&');
            parameter = delimiterIndex < 0 ? queryString : queryString[..delimiterIndex];
            queryString = delimiterIndex < 0 ? [] : queryString[(delimiterIndex + 1)..];
            if (!parameter.IsEmpty)
                return true;
        }

        parameter = default;
        return false;
    }

    private static string DecodeName(ReadOnlySpan<char> parameter, int equalIndex)
        => DecodeComponent(equalIndex < 0 ? parameter : parameter[..equalIndex].TrimStart());

    private static string AddOrReplaceQueryStringCore(string uri, IEnumerable<KeyValuePair<string, StringValues>> queryString)
    {
        // A name can be supplied several times, so its values are grouped before they replace the ones of the URI
        var supplied = new QueryStringParameterCollection();
        foreach (var (name, values) in queryString)
        {
            supplied.Append(name, values);
        }

        var query = GetQueryString(uri);
        if (query.Trim('&').IsEmpty)
            return AddQueryString(uri, supplied);

        var sb = new ValueStringBuilder(stackalloc char[StackBufferLength]);
        try
        {
            StartUri(ref sb, uri, keepQuery: false, out var hasQuery, out var anchorIndex);

            // The parameters that do not change are copied as they are written: decoding a parameter and encoding it again would
            // change the ones that are not valid UTF-8
            HashSet<string>? replacedNames = null;
            while (TryReadParameter(ref query, out var parameter))
            {
                var name = DecodeName(parameter, parameter.IndexOf('='));
                if (!supplied.Contains(name))
                {
                    sb.Append(hasQuery ? '&' : '?');
                    sb.Append(parameter);
                    hasQuery = true;
                }
                else if ((replacedNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(name))
                {
                    // The supplied values take the place of the first occurrence of the name
                    AppendParameters(ref sb, name, supplied[name], ref hasQuery);
                }
            }

            foreach (var (name, values) in supplied)
            {
                if (replacedNames?.Contains(name) is not true)
                {
                    AppendParameters(ref sb, name, values, ref hasQuery);
                }
            }

            return FinishUri(ref sb, uri, anchorIndex);
        }
        finally
        {
            // A null name can throw before the buffer is returned to the pool
            sb.Dispose();
        }
    }

    private static string DecodeComponent(ReadOnlySpan<char> value)
    {
        if (value.Contains('+'))
            return Uri.UnescapeDataString(value.ToString().Replace('+', ' '));

        if (value.Contains('%'))
            return Uri.UnescapeDataString(value);

        return value.ToString();
    }

    private static string WriteQueryString(string uri, IEnumerable<KeyValuePair<string, string?>> queryString, bool keepQuery)
    {
        var sb = new ValueStringBuilder(stackalloc char[StackBufferLength]);
        try
        {
            StartUri(ref sb, uri, keepQuery, out var hasQuery, out var anchorIndex);
            foreach (var (name, value) in queryString)
            {
                if (value is not null)
                {
                    AppendParameter(ref sb, name, value, ref hasQuery);
                }
            }

            return FinishUri(ref sb, uri, anchorIndex);
        }
        finally
        {
            // A null name or the enumeration of the parameters can throw before the buffer is returned to the pool
            sb.Dispose();
        }
    }

    private static string WriteQueryString(string uri, IEnumerable<KeyValuePair<string, StringValues>> queryString, bool keepQuery)
    {
        var sb = new ValueStringBuilder(stackalloc char[StackBufferLength]);
        try
        {
            StartUri(ref sb, uri, keepQuery, out var hasQuery, out var anchorIndex);
            foreach (var (name, values) in queryString)
            {
                AppendParameters(ref sb, name, values, ref hasQuery);
            }

            return FinishUri(ref sb, uri, anchorIndex);
        }
        finally
        {
            // A null name or the enumeration of the parameters can throw before the buffer is returned to the pool
            sb.Dispose();
        }
    }

    /// <summary>Appends the part of the URI before the parameters to write: up to the fragment, or up to the query when it is replaced.</summary>
    private static void StartUri(ref ValueStringBuilder sb, string uri, bool keepQuery, out bool hasQuery, out int anchorIndex)
    {
        (var queryIndex, anchorIndex) = FindQuery(uri);

        // An empty query counts as a query: "http://example.com/?" becomes "http://example.com/?&a=1"
        hasQuery = keepQuery && queryIndex >= 0;
        sb.Append(uri.AsSpan(0, keepQuery || queryIndex < 0 ? anchorIndex : queryIndex));
    }

    /// <summary>Appends the fragment, and returns the URI.</summary>
    private static string FinishUri(ref ValueStringBuilder sb, string uri, int anchorIndex)
    {
        sb.Append(uri.AsSpan(anchorIndex));
        return sb.ToString();
    }

    private static void AppendParameters(ref ValueStringBuilder sb, string name, StringValues values, ref bool hasQuery)
    {
        foreach (var value in values)
        {
            if (value is not null)
            {
                AppendParameter(ref sb, name, value, ref hasQuery);
            }
        }
    }

    private static void AppendParameter(ref ValueStringBuilder sb, string name, string value, ref bool hasQuery)
    {
        sb.Append(hasQuery ? '&' : '?');
        AppendEncoded(ref sb, name);
        sb.Append('=');
        AppendEncoded(ref sb, value);
        hasQuery = true;
    }

    private static void AppendEncoded(ref ValueStringBuilder sb, string value)
    {
        // The annotations do not prevent a collection from containing a null name
        ArgumentNullException.ThrowIfNull(value);

        var remaining = value.AsSpan();
        OperationStatus status;
        do
        {
            // The encoder writes at most 12 characters for a code point, so each iteration makes progress
            var start = sb.Length;
            var destination = sb.AppendSpan(remaining.Length + 16);
            status = UrlEncoder.Default.Encode(remaining, destination, out var consumed, out var written, isFinalBlock: true);
            sb.Length = start + written;
            remaining = remaining[consumed..];
        }
        while (status is OperationStatus.DestinationTooSmall);
    }

    /// <summary>Gets the query of the URI without its leading '?', or an empty span when the URI has no query.</summary>
    private static ReadOnlySpan<char> GetQueryString(string uri)
    {
        var (queryIndex, anchorIndex) = FindQuery(uri);
        return queryIndex < 0 ? [] : uri.AsSpan()[(queryIndex + 1)..anchorIndex];
    }

    /// <summary>Finds the query and the fragment of the URI.</summary>
    /// <param name="uri">The URI to split.</param>
    /// <returns>
    /// The index of the '?' that starts the query (-1 when the URI has no query), and the index of the '#' that starts
    /// the fragment (the length of the URI when it has no fragment).
    /// </returns>
    /// <remarks>
    /// The fragment starts at the first '#', so a '?' after that point is fragment content rather than
    /// the query delimiter. "http://example.com/#a?b" has a fragment of "#a?b" and no query.
    /// </remarks>
    private static (int QueryIndex, int AnchorIndex) FindQuery(string uri)
    {
        var anchorIndex = uri.IndexOf('#', StringComparison.Ordinal);
        if (anchorIndex < 0)
        {
            anchorIndex = uri.Length;
        }

        return (uri.AsSpan(0, anchorIndex).IndexOf('?'), anchorIndex);
    }
}
