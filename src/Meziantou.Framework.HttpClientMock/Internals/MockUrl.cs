using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;

namespace Meziantou.Framework.Internals;

/// <summary>The parts of the URL given to a <c>Map*</c> method.</summary>
/// <param name="Origin">The scheme, the host and the port, or <see langword="null"/> when the URL is relative.</param>
/// <param name="RouteTemplate">The ASP.NET Core route template that matches the path.</param>
/// <param name="Query">The query string, including the leading <c>?</c>, or <see langword="null"/>.</param>
internal sealed record MockUrl(OriginMetadata? Origin, string RouteTemplate, string? Query)
{
    private const char FirstPrivateUseCharacter = '\uE000';

    public static MockUrl Parse(string url)
    {
        if (url.Contains('#', StringComparison.Ordinal))
            throw new ArgumentException("Fragment ('#') is not supported", nameof(url));

        if (HasHttpScheme(url))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                throw new ArgumentException($"The URL '{url}' is invalid", nameof(url));

            return ParseAbsolute(url, uri);
        }

        var queryIndex = IndexOfQuery(url);
        return queryIndex < 0
            ? new(Origin: null, url, Query: null)
            : new(Origin: null, url[..queryIndex], url[queryIndex..]);
    }

    private static bool HasHttpScheme(string url)
    {
        // The Uri class ignores the leading white spaces
        var trimmedUrl = url.AsSpan().TrimStart(" \t\r\n");
        return trimmedUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmedUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    private static MockUrl ParseAbsolute(string url, Uri uri)
    {
        if (!IsValidHost(uri))
            throw new ArgumentException($"The host of the URL '{url}' is invalid", nameof(url));

        // The Uri class escapes the braces, so the route parameters must be read from the original text
        var (pathAndQuery, routeParts) = ReplaceBraces(GetPathAndQuery(url));

        // The path must be the one the server gets for a request to this URL, so it is normalized (dot segments,
        // escaped characters) by the Uri class, then decoded by the method the test server uses. The result of .NET 10 also
        // depends on the characters of the authority, so the URL is only parsed again when it has route parameters.
        var normalizedUri = routeParts.Count is 0 ? uri : new Uri("http://localhost" + pathAndQuery);

        PathString path;
        try
        {
            path = PathString.FromUriComponent(normalizedUri);
        }
        catch (InvalidOperationException ex)
        {
            throw new ArgumentException("The path of the URL is invalid: " + ex.Message, nameof(url), ex);
        }

        var template = new StringBuilder();
        var isAfterRouteParameter = false;
        foreach (var c in path.Value!)
        {
            if (routeParts.TryGetValue(c, out var routePart))
            {
                template.Append(routePart);
                isAfterRouteParameter = routePart is not ("{{" or "}}");
                continue;
            }

            if (c is '{' or '}')
            {
                // "{id}}}" is a parameter whose name is "id}", not a parameter followed by a brace
                if (c is '}' && isAfterRouteParameter)
                    throw new ArgumentException("A route parameter cannot be followed by a closing brace ('%7D')", nameof(url));

                // The brace was escaped ("%7B"), so it is not the start of a route parameter
                template.Append(c, repeatCount: 2);
            }
            else
            {
                template.Append(c);
            }

            isAfterRouteParameter = false;
        }

        var queryIndex = normalizedUri.PathAndQuery.IndexOf('?', StringComparison.Ordinal);
        return new(OriginMetadata.Create(uri), template.ToString(), queryIndex < 0 ? null : normalizedUri.PathAndQuery[queryIndex..]);
    }

    [SuppressMessage("Globalization", "MFGS0001:The code depends on ICU", Justification = "Without ICU, the Uri class does not map the character to a bracket for the requests either")]
    private static bool IsValidHost(Uri uri)
    {
        if (uri.HostNameType is UriHostNameType.IPv6)
            return true;

        try
        {
            // The Uri class normalizes some characters of a host to a bracket, which is only valid around an IPv6 address
            if (uri.IdnHost.Contains(']', StringComparison.Ordinal))
                return false;

            // The test server cannot read the requests to a host that does not decode, such as "xn--a"
            _ = OriginMetadata.Create(uri);
            return true;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            // Some of the hosts that the Uri class accepts are not valid IDN names
            return false;
        }
    }

    /// <summary>Gets the original text of the path and of the query string. It starts with <c>/</c>, even when the URL has no path.</summary>
    private static string GetPathAndQuery(string url)
    {
        var authorityIndex = url.IndexOf("//", StringComparison.Ordinal) + 2;
        var length = url.AsSpan(authorityIndex).IndexOfAny('/', '?');
        var authority = length < 0 ? url.AsSpan(authorityIndex) : url.AsSpan(authorityIndex, length);

        // The Uri class of .NET 10 reads "http://[::1]a" as "http://[::1]/a", and "http://@[::1]@b" as "http://@[::1]/@b"
        if (HasTextAfterBrackets(authority))
            throw new ArgumentException($"The host of the URL '{url}' is invalid", nameof(url));

        if (length < 0)
            return "/";

        var pathIndex = authorityIndex + length;
        return "/" + (url[pathIndex] is '?' ? url[pathIndex..] : url[(pathIndex + 1)..]);

        static bool HasTextAfterBrackets(ReadOnlySpan<char> value)
        {
            while (true)
            {
                if (value.StartsWith('[') && value[(value.IndexOf(']') + 1)..] is [not ':', ..])
                    return true;

                var separatorIndex = value.IndexOf('@');
                if (separatorIndex < 0)
                    return false;

                value = value[(separatorIndex + 1)..];
            }
        }
    }

    /// <summary>
    /// Replaces each route parameter and each brace of the path with a character that the URL does not contain, so they
    /// go through the normalization of the URL unchanged.
    /// </summary>
    private static (string PathAndQuery, Dictionary<char, string> RouteParts) ReplaceBraces(string pathAndQuery)
    {
        var routeParts = new Dictionary<char, string>();
        var queryIndex = IndexOfQuery(pathAndQuery);
        var path = queryIndex < 0 ? pathAndQuery : pathAndQuery[..queryIndex];
        if (!path.AsSpan().ContainsAny('{', '}'))
            return (pathAndQuery, routeParts);

        var usedCharacters = new HashSet<char>(Uri.UnescapeDataString(path));
        var placeholder = FirstPrivateUseCharacter;
        var result = new StringBuilder();
        for (var i = 0; i < path.Length;)
        {
            if (path[i] is not ('{' or '}'))
            {
                result.Append(path[i]);
                i++;
                continue;
            }

            while (usedCharacters.Contains(placeholder))
            {
                placeholder++;
            }

            var end = GetEndOfBraces(path, i);
            routeParts.Add(placeholder, path[i..end]);
            result.Append(placeholder);
            placeholder++;
            i = end;
        }

        result.Append(pathAndQuery, path.Length, pathAndQuery.Length - path.Length);
        return (result.ToString(), routeParts);
    }

    /// <summary>Finds the start of the query string. The <c>?</c> of a route parameter (<c>{id?}</c>) does not start it.</summary>
    private static int IndexOfQuery(string url)
    {
        for (var i = 0; i < url.Length;)
        {
            if (url[i] is '?')
                return i;

            i = url[i] is '{' or '}' ? GetEndOfBraces(url, i) : i + 1;
        }

        return -1;
    }

    /// <summary>Finds the end of the escaped brace (<c>{{</c>), or of the route parameter, that starts at the index.</summary>
    private static int GetEndOfBraces(string text, int index)
    {
        if (index + 1 < text.Length && text[index + 1] == text[index])
            return index + 2;

        if (text[index] is '}')
            return index + 1;

        for (var i = index + 1; i < text.Length; i++)
        {
            if (text[i] is not '}')
                continue;

            // A constraint can contain escaped braces: {id:regex(^\d{{4}}$)}
            if (i + 1 < text.Length && text[i + 1] is '}')
            {
                i++;
                continue;
            }

            return i + 1;
        }

        // The parameter is not closed: ASP.NET Core reports the error
        return text.Length;
    }
}
