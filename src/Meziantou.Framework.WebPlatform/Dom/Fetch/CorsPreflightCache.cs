namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The CORS-preflight cache (https://fetch.spec.whatwg.org/#concept-cache): the methods and the header names that the responses of
/// the CORS-preflight requests allow, by origin, URL and credentials mode. It is a cache, so the oldest names are dropped when it is full:
/// their next request sends another CORS-preflight request.
/// </summary>
internal sealed class CorsPreflightCache
{
    /// <summary>The maximum number of methods and of header names, for all the URLs.</summary>
    internal const int MaxNames = 10_000;

    /// <summary>The maximum number of methods and of header names of a URL: the next ones are not cached.</summary>
    internal const int MaxNamesPerUrl = 1_000;

    private readonly Lock _lock = new();

    // The oldest entry is the first one
    private readonly OrderedDictionary<Key, Entry> _entries = [];
    private int _nameCount;

    private readonly record struct Key(string Origin, string Url, bool Credentials);

    /// <summary>The names with their expiration.</summary>
    private sealed class Entry
    {
        public Dictionary<string, DateTimeOffset> Methods { get; } = new(StringComparer.Ordinal);

        // (the names are tokens: they only contain ASCII characters)
        public Dictionary<string, DateTimeOffset> HeaderNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int Count => Methods.Count + HeaderNames.Count;
    }

    /// <summary>Gets the number of methods and of header names (for the tests).</summary>
    internal int NameCount
    {
        get
        {
            lock (_lock)
            {
                return _nameCount;
            }
        }
    }

    /// <summary>https://fetch.spec.whatwg.org/#concept-cache-match-method</summary>
    public bool HasMethod(FetchRequest request, string method, DateTimeOffset now)
    {
        var key = GetKey(request);
        lock (_lock)
        {
            return _entries.TryGetValue(key, out var entry) && (IsValid(entry.Methods, method, now) || (!key.Credentials && IsValid(entry.Methods, "*", now)));
        }
    }

    /// <summary>https://fetch.spec.whatwg.org/#concept-cache-match-header</summary>
    public bool HasHeaderNames(FetchRequest request, IEnumerable<string> headerNames, DateTimeOffset now)
    {
        var key = GetKey(request);
        lock (_lock)
        {
            _entries.TryGetValue(key, out var entry);
            foreach (var name in headerNames)
            {
                if (entry is null || (!IsValid(entry.HeaderNames, name, now) && (key.Credentials || FetchHeaders.IsCorsNonWildcardRequestHeaderName(name) || !IsValid(entry.HeaderNames, "*", now))))
                    return false;
            }

            return true;
        }
    }

    /// <summary>https://fetch.spec.whatwg.org/#cors-preflight-fetch (the steps that create the cache entries)</summary>
    public void Add(FetchRequest request, IReadOnlyCollection<string> methods, IReadOnlyCollection<string> headerNames, DateTimeOffset expires)
    {
        if (methods.Count == 0 && headerNames.Count == 0)
            return;

        var key = GetKey(request);
        lock (_lock)
        {
            // The entry becomes the most recent one
            if (_entries.Remove(key, out var entry))
            {
                _nameCount -= entry.Count;
            }
            else
            {
                entry = new Entry();
            }

            AddNames(entry, entry.Methods, methods, expires);
            AddNames(entry, entry.HeaderNames, headerNames, expires);
            _entries.Add(key, entry);
            _nameCount += entry.Count;
            while (_nameCount > MaxNames)
            {
                _nameCount -= _entries.GetAt(0).Value.Count;
                _entries.RemoveAt(0);
            }
        }

        static void AddNames(Entry entry, Dictionary<string, DateTimeOffset> cachedNames, IReadOnlyCollection<string> names, DateTimeOffset expires)
        {
            foreach (var name in names)
            {
                if (entry.Count < MaxNamesPerUrl || cachedNames.ContainsKey(name))
                {
                    cachedNames[name] = expires;
                }
            }
        }
    }

    /// <summary>https://fetch.spec.whatwg.org/#concept-cache-clear</summary>
    public void Clear(FetchRequest request)
    {
        var key = GetKey(request);
        lock (_lock)
        {
            Remove(key with { Credentials = false });
            Remove(key with { Credentials = true });
        }

        void Remove(Key key)
        {
            if (_entries.Remove(key, out var entry))
            {
                _nameCount -= entry.Count;
            }
        }
    }

    private static Key GetKey(FetchRequest request) => new(request.TaintedOrigin ? "null" : request.Origin, request.CurrentUrl.Serialize(), request.CredentialsMode == FetchCredentialsMode.Include);

    private static bool IsValid(Dictionary<string, DateTimeOffset> names, string name, DateTimeOffset now)
    {
        if (!names.TryGetValue(name, out var expires))
            return false;

        return expires > now;
    }
}
