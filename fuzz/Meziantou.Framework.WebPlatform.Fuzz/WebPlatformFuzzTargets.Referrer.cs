using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    private static readonly string[] ReferrerPolicyNames =
    [
        "", "no-referrer", "no-referrer-when-downgrade", "same-origin", "origin", "strict-origin", "origin-when-cross-origin", "strict-origin-when-cross-origin", "unsafe-url",
    ];

    /// <summary>The seeds: the URL of the document and the URL of the request.</summary>
    private static IEnumerable<string> GetReferrerSeeds() =>
    [
        "https://user:password@example.com/a/b?q#fragment\nhttps://example.com/c",
        "https://example.com:8443/a\nhttps://example.com/c",
        "https://example.com/a\nhttp://example.com/c",
        "http://localhost/a#b\nhttp://127.0.0.1/",
        "http://[::1]:80/\nws://[::1]/",
        "file:///c:/a#b\nfile:///d",
        "about:blank\nhttps://example.com/",
        "blob:https://example.com/id\nblob:https://example.com/id",
        "custom:opaque#f\ncustom://host/path",
        "https://example.com/" + new string('a', 4096) + "\nhttps://example.com/",
    ];

    /// <summary>The referrer of a request is the one of the algorithm of the specification, which strips copies of the URL of the document.</summary>
    [FuzzTarget("webplatform-referrer", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetReferrerSeeds))]
    public static void Referrer(string data)
    {
        var separator = data.IndexOf('\n', StringComparison.Ordinal);
        if (separator < 0 || UrlParser.Parse(data[..separator], baseUrl: null) is not { } source || UrlParser.Parse(data[(separator + 1)..], baseUrl: null) is not { } url)
            return;

        var serializedSource = source.Serialize();
        foreach (var policy in ReferrerPolicyNames)
        {
            FuzzAssert.Equal(GetExpectedReferrer(source, url, policy), ReferrerPolicies.DetermineReferrer(source, url, policy), $"The referrer with the policy '{policy}'");
        }

        FuzzAssert.Equal(serializedSource, source.Serialize(), "The URL of the document after the computation of the referrer");
    }

    // https://w3c.github.io/webappsec-referrer-policy/#determine-requests-referrer
    private static string? GetExpectedReferrer(UrlRecord source, UrlRecord url, string policy)
    {
        if (source.Scheme is "about" or "blob" or "data")
            return null;

        var strippedUrl = source.Clone();
        strippedUrl.Username = "";
        strippedUrl.Password = "";
        strippedUrl.Fragment = null;
        var strippedOrigin = strippedUrl.Clone();
        strippedOrigin.Path = strippedOrigin.IsSpecial ? [""] : [];
        strippedOrigin.OpaquePath = strippedOrigin.HasOpaquePath ? "" : null;
        strippedOrigin.Query = null;

        var referrerOrigin = strippedOrigin.Serialize();
        var referrerUrl = strippedUrl.Serialize();
        if (referrerUrl.Length > 4096)
        {
            referrerUrl = referrerOrigin;
        }

        var isDowngrade = ReferrerPolicies.IsPotentiallyTrustworthy(strippedUrl) && !ReferrerPolicies.IsPotentiallyTrustworthy(url);
        var isSameOrigin = strippedUrl.SerializeOrigin() is var origin && origin != "null" && origin == url.SerializeOrigin();
        return policy switch
        {
            "no-referrer" => null,
            "origin" => referrerOrigin,
            "unsafe-url" => referrerUrl,
            "strict-origin" => isDowngrade ? null : referrerOrigin,
            "same-origin" => isSameOrigin ? referrerUrl : null,
            "origin-when-cross-origin" => isSameOrigin ? referrerUrl : referrerOrigin,
            "no-referrer-when-downgrade" => isDowngrade ? null : referrerUrl,
            _ => isSameOrigin ? referrerUrl : isDowngrade ? null : referrerOrigin,
        };
    }
}
