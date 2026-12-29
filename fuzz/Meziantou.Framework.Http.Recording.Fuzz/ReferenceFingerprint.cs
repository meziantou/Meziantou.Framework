using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.Http.Recording.Fuzz;

/// <summary>
/// A reference implementation of <see cref="DefaultHttpRequestMatcher.ComputeFingerprint"/> that splits the query string
/// into strings and sorts them in a list. Fingerprints are only compared with each other, but the order of the parameters
/// that compare equal ("A=1&amp;a=1") depends on the sort algorithm, so the list must be sorted with the same one.
/// </summary>
internal static class ReferenceFingerprint
{
    /// <summary>Replaces the delimiters of a multipart body, which start a line.</summary>
    public static string ReplaceBoundary(string body, string boundary, string replacement)
        => Regex.Replace(body, "(?<![^\n])--" + Regex.Escape(boundary), _ => replacement, RegexOptions.None, Regex.InfiniteMatchTimeout);

    /// <summary>Converts the percent-encodings to upper case. The ones that differ only by their case are equivalent (RFC 3986, section 6.2.2.1).</summary>
    public static string UppercasePercentEncodings(string value)
        => Regex.Replace(value, "%[0-9A-Fa-f]{2}", match => match.Value.ToUpperInvariant(), RegexOptions.None, Regex.InfiniteMatchTimeout);

    public static string Compute(HttpRecordingEntry entry, bool matchRequestBody, string? multipartBoundary = null)
    {
        var fingerprint = entry.Method.ToUpperInvariant() + " ";
        if (Uri.TryCreate(entry.RequestUri, UriKind.Absolute, out var uri))
        {
            fingerprint += uri.Scheme.ToLowerInvariant() + "://" + uri.Host.ToLowerInvariant();
            if (!uri.IsDefaultPort)
            {
                fingerprint += ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
            }

            fingerprint += UppercasePercentEncodings(uri.AbsolutePath);
            if (uri.Query.Length > 1)
            {
                fingerprint += "?" + string.Join('&', ParseAndSort(UppercasePercentEncodings(uri.Query[1..])).Select(parameter => parameter.Key + "=" + parameter.Value));
            }
        }
        else
        {
            fingerprint += entry.RequestUri;
        }

        if (matchRequestBody && entry.RequestBody is { Length: > 0 } body)
        {
            if (multipartBoundary is not null)
            {
                // Latin-1 converts each byte to the character that has the same value
                body = Encoding.Latin1.GetBytes(ReplaceBoundary(Encoding.Latin1.GetString(body), multipartBoundary, "--\0"));
            }

            fingerprint += " body:" + Convert.ToHexString(SHA256.HashData(body));
        }

        return fingerprint;
    }

    private static List<KeyValuePair<string, string>> ParseAndSort(string query)
    {
        var parameters = new List<KeyValuePair<string, string>>();
        foreach (var part in query.Split('&'))
        {
            var index = part.IndexOf('=', StringComparison.Ordinal);
            parameters.Add(index < 0 ? new(part, "") : new(part[..index], part[(index + 1)..]));
        }

        parameters.Sort(static (a, b) =>
        {
            var result = StringComparer.OrdinalIgnoreCase.Compare(a.Key, b.Key);
            return result != 0 ? result : StringComparer.Ordinal.Compare(a.Value, b.Value);
        });

        return parameters;
    }
}
