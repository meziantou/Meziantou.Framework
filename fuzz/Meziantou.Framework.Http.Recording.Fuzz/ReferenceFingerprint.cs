using System.Security.Cryptography;

namespace Meziantou.Framework.Http.Recording.Fuzz;

/// <summary>
/// A reference implementation of <see cref="DefaultHttpRequestMatcher.ComputeFingerprint"/> that splits the query string
/// into strings and sorts them in a list. Fingerprints are only compared with each other, but the order of the parameters
/// that compare equal ("A=1&amp;a=1") depends on the sort algorithm, so the list must be sorted with the same one.
/// </summary>
internal static class ReferenceFingerprint
{
    public static string Compute(HttpRecordingEntry entry, bool matchRequestBody)
    {
        var fingerprint = entry.Method.ToUpperInvariant() + " ";
        if (Uri.TryCreate(entry.RequestUri, UriKind.Absolute, out var uri))
        {
            fingerprint += uri.Scheme.ToLowerInvariant() + "://" + uri.Host.ToLowerInvariant();
            if (!uri.IsDefaultPort)
            {
                fingerprint += ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
            }

            fingerprint += uri.AbsolutePath;
            if (uri.Query.Length > 1)
            {
                fingerprint += "?" + string.Join('&', ParseAndSort(uri.Query[1..]).Select(parameter => parameter.Key + "=" + parameter.Value));
            }
        }
        else
        {
            fingerprint += entry.RequestUri;
        }

        if (matchRequestBody && entry.RequestBody is { Length: > 0 } body)
        {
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
