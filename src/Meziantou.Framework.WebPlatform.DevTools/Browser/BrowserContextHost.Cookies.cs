using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.DevTools.Browser;

// The cookies of the context (the Storage domain and the cookie commands of the Network domain), on the thread of the context
internal sealed partial class BrowserContextHost
{
    /// <summary>Returns the cookies of the URLs (all the cookies when <paramref name="urls"/> is null), as the protocol serializes them.</summary>
    public JsonArray GetCookies(IReadOnlyList<string>? urls)
    {
        IEnumerable<StoredCookie> cookies;
        if (urls is null)
        {
            cookies = Cookies.GetCookies();
        }
        else
        {
            var set = new HashSet<StoredCookie>();
            foreach (var url in urls)
            {
                set.UnionWith(Cookies.GetCookies(url));
            }

            cookies = Cookies.GetCookies().Where(set.Contains);
        }

        var result = new JsonArray();
        foreach (var cookie in cookies)
        {
            result.Add((JsonNode)SerializeCookie(cookie));
        }

        return result;
    }

    /// <summary>The texts of the cookies are bytes (one per character), as in the HTTP headers.</summary>
    private static string Decode(string value) => Ascii.IsValid(value) ? value : Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(value));

    private static JsonObject SerializeCookie(StoredCookie cookie)
    {
        var result = new JsonObject
        {
            ["name"] = Decode(cookie.Name),
            ["value"] = Decode(cookie.Value),
            ["domain"] = cookie.HostOnly ? cookie.Domain : "." + cookie.Domain,
            ["path"] = Decode(cookie.Path),
            ["expires"] = cookie.Expires is { } expires ? expires.ToUnixTimeMilliseconds() / 1000d : -1,
            ["size"] = cookie.Name.Length + cookie.Value.Length,
            ["httpOnly"] = cookie.HttpOnly,
            ["secure"] = cookie.Secure,
            ["session"] = cookie.Expires is null,
            ["priority"] = "Medium",
            ["sameParty"] = false,
            ["sourceScheme"] = cookie.Secure ? "Secure" : "NonSecure",
            ["sourcePort"] = cookie.Secure ? 443 : 80,
        };
        switch (cookie.SameSite)
        {
            case CookieSameSite.Strict:
                result["sameSite"] = "Strict";
                break;

            case CookieSameSite.Lax:
                result["sameSite"] = "Lax";
                break;

            case CookieSameSite.None:
                result["sameSite"] = "None";
                break;
        }

        return result;
    }

    /// <summary>
    /// Sets cookies (<c>Storage.setCookies</c>, <c>Network.setCookies</c>): each cookie has a URL, or a domain. No cookie is set
    /// when one of them is not valid.
    /// </summary>
    public void SetCookies(JsonElement cookies)
    {
        if (cookies.ValueKind != JsonValueKind.Array)
            return;

        var parsedCookies = new List<CookieToSet>();
        foreach (var cookie in cookies.EnumerateArray())
        {
            try
            {
                parsedCookies.Add(ParseCookie(cookie));
            }
            catch (ProtocolException)
            {
                throw new ProtocolException("Invalid cookie fields", ProtocolException.InvalidParams);
            }
        }

        foreach (var cookie in parsedCookies)
        {
            Cookies.ReceiveCookie(cookie.Context, cookie.Name, cookie.Value, cookie.Attributes);
        }
    }

    /// <summary>Sets a cookie (<c>Network.setCookie</c>), and returns whether it was stored.</summary>
    public bool SetCookie(JsonElement cookie)
    {
        var parsed = ParseCookie(cookie);

        // A cookie that is already expired is only removed
        return Cookies.ReceiveCookie(parsed.Context, parsed.Name, parsed.Value, parsed.Attributes) || parsed.Attributes.Expires <= DateTimeOffset.UtcNow;
    }

    private CookieToSet ParseCookie(JsonElement cookie)
    {
        var name = InfraString.Utf8EncodeToIsomorphic(cookie.GetRequiredString("name"));
        var value = InfraString.Utf8EncodeToIsomorphic(cookie.GetRequiredString("value"));
        var url = cookie.GetString("url");
        var domain = cookie.GetString("domain");
        var path = cookie.GetString("path") is { Length: > 0 } cookiePath ? InfraString.Utf8EncodeToIsomorphic(cookiePath) : null;
        var isSecure = cookie.GetBoolean("secure", defaultValue: false) || url?.StartsWith("https:", StringComparison.OrdinalIgnoreCase) == true;
        if ((name.Length == 0 && value.Length == 0) || name.Contains('=', StringComparison.Ordinal) || !IsValidPart(name) || !IsValidPart(value) || !IsValidPart(domain ?? "") || !IsValidPart(path ?? "") || path is not (null or ['/', ..]))
            throw new ProtocolException("Sanitizing cookie failed", ProtocolException.InvalidParams);

        if (url is null)
        {
            if (domain is null)
                throw new ProtocolException("At least one of the url or domain needs to be specified", ProtocolException.InvalidParams);

            url = "http://" + domain.TrimStart('.') + "/";
        }

        if (UrlParser.Parse(url, baseUrl: null) is not { Scheme: "http" or "https", Host: { } host } parsedUrl)
            throw new ProtocolException("Invalid cookie fields", ProtocolException.InvalidParams);

        var attributes = new CookieAttributes
        {
            Secure = isSecure,
            HttpOnly = cookie.GetBoolean("httpOnly", defaultValue: false),
            Path = path ?? "/",
            ExplicitPath = true,
            SameSite = cookie.GetString("sameSite") switch
            {
                "Strict" => CookieSameSite.Strict,
                "Lax" => CookieSameSite.Lax,
                "None" => CookieSameSite.None,
                _ => null,
            },
        };

        // A secure cookie is set by a secure URL of the host
        if (isSecure && parsedUrl.Scheme == "http")
        {
            parsedUrl = UrlParser.Parse("https://" + host.Serialized + "/", baseUrl: null)!;
        }

        // A domain without a leading dot is the host of a host-only cookie (as the protocol and Playwright serialize them): the
        // cookie is set for that host, without Domain attribute (e.g. the __Host- cookies must be host-only)
        if (domain is ['.', ..])
        {
            attributes.Domain = cookie.GetString("url") is null ? host.Serialized : domain.TrimStart('.').ToLowerInvariant();
        }

        // The time is limited by the cookie jar (400 days); a negative time is the one of a session cookie
        if (cookie.GetDouble("expires") is { } expires && expires >= 0)
        {
            var maxExpires = DateTimeOffset.MaxValue.ToUnixTimeSeconds();
            attributes.Expires = Cookies.LimitExpiryTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(Math.Min(expires, maxExpires) * 1000)));
        }

        var context = new CookieRequestContext(parsedUrl, IsHttp: true, SameSite: CookieSameSiteStatus.Strict, TopLevelOrigin: OriginRecord.FromUrl(parsedUrl));
        return new CookieToSet(context, name, value, attributes);

        // The parts that a Set-Cookie header cannot contain
        static bool IsValidPart(string value)
        {
            if (value is [' ' or '\t', ..] or [.., ' ' or '\t'])
                return false;

            foreach (var c in value)
            {
                if (c is ';' or < ' ' or '\x7F')
                    return false;
            }

            return true;
        }
    }

    private readonly record struct CookieToSet(CookieRequestContext Context, string Name, string Value, CookieAttributes Attributes);

    /// <summary>Removes the cookies of a name that match a URL, a domain and a path (<c>Network.deleteCookies</c>).</summary>
    public void DeleteCookies(JsonElement parameters)
    {
        // The jar stores the bytes of the name and of the path, as a Set-Cookie header does (see SetCookie)
        var name = InfraString.Utf8EncodeToIsomorphic(parameters.GetRequiredString("name"));
        var url = parameters.GetString("url");
        var domain = parameters.GetString("domain");
        var path = parameters.GetString("path") is { } pathParameter ? InfraString.Utf8EncodeToIsomorphic(pathParameter) : null;
        var candidates = url is not null ? Cookies.GetCookies(url) : Cookies.GetCookies();
        foreach (var cookie in candidates.ToArray())
        {
            if (cookie.Name != name)
                continue;

            if (domain is not null && !string.Equals(cookie.Domain, domain.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
                continue;

            if (path is not null && cookie.Path != path)
                continue;

            Cookies.Remove(cookie);
        }
    }
}
