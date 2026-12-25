namespace Meziantou.Framework.Http.Recording;

/// <summary>Helpers to rewrite recorded request URIs so credentials do not reach recordings or diagnostics.</summary>
internal static class HttpRecordingUri
{
    public const string RedactedValue = "***";

    /// <summary>Removes the parts of an absolute URI that are not sent in the URL of the request and can hold a secret: the userinfo component (<c>https://user:password@host/</c>) and the fragment.</summary>
    public static string RemoveUserInfoAndFragment(string requestUri)
    {
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var uri) || (string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment)))
            return requestUri;

        return uri.GetComponents(UriComponents.AbsoluteUri & ~(UriComponents.UserInfo | UriComponents.Fragment), UriFormat.UriEscaped);
    }

    /// <summary>Replaces the value of every query parameter whose name is in <paramref name="parameterNames"/> with <see cref="RedactedValue"/>.</summary>
    public static string MaskQueryParameters(string requestUri, HashSet<string> parameterNames)
    {
        return RewriteQuery(requestUri, maskPartsWithoutValue: false, name =>
        {
            // The forms encode a space as '+', but nothing tells whether the query comes from a form
            return parameterNames.Contains(Uri.UnescapeDataString(name)) ||
                   (name.Contains('+', StringComparison.Ordinal) && parameterNames.Contains(Uri.UnescapeDataString(name.Replace('+', ' '))));
        });
    }

    /// <summary>Produces a form of the URI that is safe to put in an exception message or a log: no userinfo, no fragment and no query values. A part of the query without a value is replaced too, as the whole query can be a token.</summary>
    public static string Redact(string requestUri)
    {
        return RewriteQuery(RemoveUserInfoAndFragment(requestUri), maskPartsWithoutValue: true, static _ => true);
    }

    private static string RewriteQuery(string requestUri, bool maskPartsWithoutValue, Func<string, bool> shouldMaskValue)
    {
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var uri))
            return requestUri;

        var query = uri.Query;
        if (query.Length <= 1)
            return requestUri;

        var masked = false;
        var parts = query[1..].Split('&');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];

            // The '=' at the end can be the padding of a base64 token
            if (maskPartsWithoutValue && part.Length > 0 && !part.AsSpan().TrimEnd('=').Contains('='))
            {
                parts[i] = RedactedValue;
                masked = true;
                continue;
            }

            var separatorIndex = part.IndexOf('=', StringComparison.Ordinal);
            if (separatorIndex < 0)
                continue;

            var name = part[..separatorIndex];
            if (!shouldMaskValue(name))
                continue;

            parts[i] = name + "=" + RedactedValue;
            masked = true;
        }

        if (!masked)
            return requestUri;

        // AbsoluteUri is made of escaped components, so the first '?' starts the query
        var absoluteUri = uri.AbsoluteUri;
        return string.Concat(absoluteUri.AsSpan(0, absoluteUri.IndexOf('?', StringComparison.Ordinal) + 1), string.Join('&', parts), uri.Fragment);
    }
}
