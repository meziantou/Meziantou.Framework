using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Internals;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;

namespace Meziantou.Framework.HttpClientMockFuzz;

public static class HttpClientMockFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "http://", "https://", "HTTPS://", "example.com", "[::1]", ":80", ":443", ":5000", "user@", "/", "\\", "//", "/../", "/./", ".", "..",
        "{", "}", "{{", "}}", "{id}", "{id?}", "{id:int}", "{**path}", "{id=1}", "{id:regex(^\\d{{4}}$)}",
        "?", "?a=b", "&", "=", "#", " ", "%", "%20", "%2E", "%2F", "%3F", "%5C", "%7B", "%7D", "%25", "%00", "%C3%A9", "%EE%80%80", "é", "\uE000",
    ];

    /// <summary>An absolute URL without a route parameter matches the requests to the same URL.</summary>
    [FuzzTarget("http-client-mock-absolute-url", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetUrlSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void AbsoluteUrl(string url)
    {
        if (!TryParse(url, out var mockUrl))
            return;

        if (mockUrl.Origin is null)
        {
            FuzzAssert.True(mockUrl.RouteTemplate + mockUrl.Query == url, $"The parts of the relative URL are not the URL: {mockUrl}");
            return;
        }

        if (url.AsSpan().ContainsAny('{', '}'))
            return;

        // The test server reads the request from the Uri with these methods
        var uri = new Uri(url);
        var path = PathString.FromUriComponent(uri);
        var request = new DefaultHttpContext().Request;
        request.Scheme = uri.Scheme;
        try
        {
            request.Host = HostString.FromUriComponent(uri);
        }
        catch (ArgumentException)
        {
            // Uri accepts host names that are not valid IDN names: no request can be sent to them
            return;
        }

        FuzzAssert.True(mockUrl.Origin.IsMatch(request), $"The origin does not match {request.Host}: {mockUrl}");

        var literal = mockUrl.RouteTemplate.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal);
        FuzzAssert.True(literal == path.Value, $"The route template is not the path '{path.Value}': {mockUrl}");

        var queryIndex = uri.PathAndQuery.IndexOf('?', StringComparison.Ordinal);
        FuzzAssert.True((mockUrl.Query ?? "") == (queryIndex < 0 ? "" : uri.PathAndQuery[queryIndex..]), $"The query is not the one of '{uri.PathAndQuery}': {mockUrl}");

        RouteTemplate template;
        try
        {
            template = TemplateParser.Parse(mockUrl.RouteTemplate);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // ASP.NET Core does not support every path, such as "//", a path that contains '?', or one of more than 28 segments
            return;
        }

        FuzzAssert.True(template.Parameters.Count == 0, $"The route template has a parameter: {mockUrl}");
        FuzzAssert.True(new TemplateMatcher(template, []).TryMatch(path, []), $"The route template does not match the path '{path.Value}': {mockUrl}");
    }

    /// <summary>The route parameters are the same in an absolute URL and in a relative one.</summary>
    [FuzzTarget("http-client-mock-route-template", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetTemplateSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void RouteTemplate(string template)
    {
        template = "/" + template;
        if (!TryParse(template, out var relative))
            return;

        if (!TryParse("https://example.com" + template, out var absolute))
        {
            // A null character, or an escaped brace after a route parameter
            FuzzAssert.True(template.AsSpan().ContainsAny('%', '\0'), $"The absolute URL is invalid: {template}");
            return;
        }

        FuzzAssert.True(absolute.Origin is { Scheme: "https", Host: "example.com", Port: 443 }, $"The origin is not the one of the URL: {absolute}");
        FuzzAssert.True(absolute.Query is null == relative.Query is null, $"The query is not at the same position: {absolute} {relative}");

        // The other characters are decoded or normalized in an absolute URL only
        if (relative.RouteTemplate.All(c => c is > ' ' and < '\u007F' and not ('%' or '\\' or '.')))
        {
            FuzzAssert.True(absolute.RouteTemplate == relative.RouteTemplate, $"The route templates are different: {absolute} {relative}");
        }
    }

    private static bool TryParse(string url, [NotNullWhen(true)] out MockUrl? result)
    {
        try
        {
            result = MockUrl.Parse(url);
            return true;
        }
        catch (ArgumentException)
        {
            result = null;
            return false;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetUrlSeeds()
    {
        yield return FuzzSeed.FromText("relative", "/todos?status=open&sort=date");
        yield return FuzzSeed.FromText("no-path", "https://example.com");
        yield return FuzzSeed.FromText("no-path-query", "https://example.com?a=b");
        yield return FuzzSeed.FromText("non-ascii", "https://example.com/café?q=é");
        yield return FuzzSeed.FromText("space", "https://example.com/a b?c=d e");
        yield return FuzzSeed.FromText("escaped", "https://example.com/a%20b%2Fc%25%C3%A9");
        yield return FuzzSeed.FromText("escaped-braces", "https://example.com/%7Bid%7D");
        yield return FuzzSeed.FromText("escaped-question-mark", "https://example.com/a%3Fb");
        yield return FuzzSeed.FromText("null-character", "https://example.com/a%00b");
        yield return FuzzSeed.FromText("dot-segments", "https://example.com/a/../b/./c/%2E%2E/d");
        yield return FuzzSeed.FromText("backslashes", "https://example.com/a\\b");
        yield return FuzzSeed.FromText("ipv6", "http://[::1]:5000/a");
        yield return FuzzSeed.FromText("ipv6-long", "http://[0:0:0:0:0:0:0:1]/a");
        yield return FuzzSeed.FromText("default-port", "HTTP://EXAMPLE.com:80/a");
        yield return FuzzSeed.FromText("idn", "https://café.com/a");
        yield return FuzzSeed.FromText("user", "https://user:password@example.com/a");
        yield return FuzzSeed.FromText("private-use", "https://example.com/\uE000%EE%80%81");
        yield return FuzzSeed.FromText("white-spaces", " https://example.com/a ");
        yield return FuzzSeed.FromText("fragment", "https://example.com/a#b");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTemplateSeeds()
    {
        yield return FuzzSeed.FromText("parameter", "users/{id}");
        yield return FuzzSeed.FromText("optional", "users/{id?}?a=b");
        yield return FuzzSeed.FromText("constraint", "users/{id:regex(^\\d{{4}}/?$)}");
        yield return FuzzSeed.FromText("catch-all", "files/{**path}");
        yield return FuzzSeed.FromText("extension", "files/{name}.{ext?}");
        yield return FuzzSeed.FromText("escaped-braces", "{{id}}/{{{id}}}");
        yield return FuzzSeed.FromText("dot-segments", "{id}/../a%20b/{name}");
        yield return FuzzSeed.FromText("private-use", "\uE000/{id}/%EE%80%81/{name}");
        yield return FuzzSeed.FromText("parameter-and-escaped-brace", "%7B{id}%7D");
        yield return FuzzSeed.FromText("unclosed", "a{b?c=d");
    }
}
