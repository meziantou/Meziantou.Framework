namespace Meziantou.Framework.Http.Caching;

/// <summary>Compares the stored entries of a key with a request.</summary>
/// <remarks>
/// A key can have many entries: one for each query with <c>No-Vary-Search</c>, or for each value of the headers that
/// <c>Vary</c> lists. What is computed from the request is computed once, not for each of them.
/// </remarks>
internal sealed class CacheEntryMatcher(Uri uri, HttpRequestMessage request)
{
    /// <summary>The query of the request, normalized with each <c>No-Vary-Search</c> value of the entries.</summary>
    private Dictionary<string, string>? _normalizedQueries;

    /// <summary>The key of the request, which has the headers that the entries vary on.</summary>
    private readonly CacheEntrySecondaryKey _requestKey = new();

    /// <summary>Indicates whether the request has the header values the entry was stored for (RFC 9111 Section 4.1).</summary>
    public bool MatchesSecondaryKey(HttpCachePersistenceEntry entry)
    {
        // MatchNone never matches (Vary: *)
        if (entry.SecondaryKeyMatchNone)
            return false;

        // An entry without any header matches every request. The headers come from a store, whose dictionary can hold several
        // names that only differ by case: the request has a single value for them, so different values do not match.
        if (entry.SecondaryKeyHeaders is not null)
        {
            foreach (var (name, value) in entry.SecondaryKeyHeaders)
            {
                if (!_requestKey.Headers!.TryGetValue(name, out var requestValue))
                {
                    _requestKey.AddFromRequest(name, request);
                    if (!_requestKey.Headers.TryGetValue(name, out requestValue))
                        return false;
                }

                if (!string.Equals(value, requestValue, StringComparison.Ordinal))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Indicates whether the query of the request is equivalent to the one of the entry, with the config of the entry.</summary>
    public bool MatchesQuery(HttpCachePersistenceEntry entry)
    {
        // An entry whose config is the default one does not belong to the query-independent key, and never
        // matches. Only the queries remain to be compared: the rest of the URL is part of the storage key.
        if (entry.NoVarySearch is null)
            return false;

        _normalizedQueries ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (!_normalizedQueries.TryGetValue(entry.NoVarySearch, out var query))
        {
            query = UrlVariationConfig.Parse(entry.NoVarySearch).NormalizeQuery(uri.Query);
            _normalizedQueries.Add(entry.NoVarySearch, query);
        }

        return string.Equals(query, entry.NormalizedQuery, StringComparison.Ordinal);
    }
}
