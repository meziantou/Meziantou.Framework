using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    /// <summary>
    /// The tokens of the headers of the HTTP cache target.
    /// </summary>
    private static string[] HttpCacheTokens =>
    [
        "Cache-Control: ", "Expires: ", "Date: ", "Last-Modified: ", "Age: ", "Pragma: no-cache", "\n", "\n\n", ",", "=", "\"",
        "max-age=", "s-maxage=", "stale-while-revalidate=", "stale-if-error=", "max-stale", "max-stale=", "min-fresh=", "no-cache",
        "no-store", "must-revalidate", "immutable", "public", "private", "only-if-cached", "Thu, 01 Jan 2026 00:00:00 GMT",
    ];

    /// <summary>The times after the response at which the HTTP cache target computes the freshness of the response, in seconds.</summary>
    private static readonly double[] HttpCacheAges = [0, 0.5, 1, 30, 59, 61, 3600, 86400, 31536000];

    /// <summary>
    /// Computes the freshness of a stored response (the headers before the first empty line) for a request (the headers
    /// after it) over time: it never increases (fresh, then usable while it is revalidated, then stale), a request with
    /// <c>Cache-Control: no-cache</c> always validates it, and <see cref="HttpCache.IsFresh"/> agrees with
    /// <see cref="HttpCache.GetFreshness"/>.
    /// </summary>
    [FuzzTarget("webplatform-http-cache")]
    [FuzzSeedSource(nameof(GetHttpCacheSeeds))]
    [FuzzDictionary(nameof(HttpCacheTokens))]
    public static void CacheFreshness(string input)
    {
        var separator = input.IndexOf("\n\n", StringComparison.Ordinal);
        var responseHeaders = ParseHeaders(separator < 0 ? input : input[..separator]);
        var requestHeaders = ParseHeaders(separator < 0 ? "" : input[(separator + 2)..]);
        var responseTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var entry = new HttpCacheEntry(IncludeCredentials: false, requestHeaders, 200, "OK", responseHeaders, HttpCacheEntryBody.Empty, responseTime.AddSeconds(-1), responseTime);
        var noCache = new List<KeyValuePair<string, string>>(requestHeaders) { new("Cache-Control", "no-cache") };
        var previous = HttpCacheFreshnessRank(HttpCacheFreshness.Fresh);
        foreach (var age in HttpCacheAges)
        {
            var now = responseTime.AddSeconds(age);
            var freshness = HttpCache.GetFreshness(entry, requestHeaders, now);
            FuzzAssert.Equal(freshness == HttpCacheFreshness.Fresh, HttpCache.IsFresh(entry, requestHeaders, now), $"IsFresh disagrees with GetFreshness ({freshness}) after {age} s");
            FuzzAssert.True(HttpCacheFreshnessRank(freshness) <= previous, $"The response is {freshness} after {age} s, but it was less fresh before");
            FuzzAssert.Equal(HttpCacheFreshness.Stale, HttpCache.GetFreshness(entry, noCache, now), $"The response is used without validation by a no-cache request after {age} s");
            previous = HttpCacheFreshnessRank(freshness);
        }

        static List<KeyValuePair<string, string>> ParseHeaders(string text)
        {
            var headers = new List<KeyValuePair<string, string>>();
            foreach (var line in text.Split('\n').Take(32))
            {
                var colon = line.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0)
                {
                    headers.Add(new(line[..colon], line[(colon + 1)..].Trim()));
                }
            }

            return headers;
        }
    }

    /// <summary>The tokens of the byte ranges of the HTTP cache range target.</summary>
    private static string[] HttpCacheRangeTokens => ["bytes ", "bytes=", "-", "/", "*", "\n", "0", "1", "9", "10", "999999999999999999", ",", " "];

    /// <summary>
    /// Stores a response whose <c>Content-Range</c> header is the first line of the input and whose body is the second line
    /// (a <c>206</c> response, then the same body as a complete <c>200</c> response), and answers the <c>Range</c> header of
    /// the third line with it: the parsed <c>Content-Range</c> round-trips through <see cref="HttpCache.FormatContentRange"/>,
    /// the stored range is within the body and the complete length, and a <c>206</c> response given from the stored response
    /// has a range within the stored range and the bytes of the stored body at that range.
    /// </summary>
    [FuzzTarget("webplatform-http-cache-ranges")]
    [FuzzSeedSource(nameof(GetHttpCacheRangesSeeds))]
    [FuzzDictionary(nameof(HttpCacheRangeTokens))]
    public static void CacheRanges(string input)
    {
        var lines = input.Split('\n', 3);
        var contentRange = lines[0];
        var body = System.Text.Encoding.UTF8.GetBytes(lines.Length > 1 ? lines[1] : "");
        var range = lines.Length > 2 ? lines[2] : "bytes=0-";
        var time = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        List<KeyValuePair<string, string>> headers = [new("Content-Range", contentRange)];
        if (HttpCache.ParseContentRange(headers) is var (first, last, completeLength))
        {
            FuzzAssert.True(first <= last && last < completeLength, $"The range {first}-{last}/{completeLength} of '{contentRange}' is not valid");
            FuzzAssert.True(HttpCache.ParseContentRange([new("Content-Range", HttpCache.FormatContentRange(first, last, completeLength))]) == (first, last, completeLength), $"The range of '{contentRange}' does not round-trip");
        }

        // The body is stored as the loader gives it: an array, a part of a larger array, or the decoded text (encoded as UTF-8
        // when the stored response is used). The three bodies are the same bytes, and give the same responses
        var paddedBody = new byte[body.Length + 2];
        body.CopyTo(paddedBody.AsSpan(1));
        HttpCacheEntryBody[] bodies = [body, HttpCacheEntryBody.FromBytes(paddedBody.AsMemory(1, body.Length)), HttpCacheEntryBody.FromText(lines.Length > 1 ? lines[1] : "")];
        foreach (var storedBody in bodies)
        {
            FuzzAssert.Equal(body.Length, storedBody.Length, "The length of a stored body is not the length of its bytes");
            FuzzAssert.True(storedBody.Span.SequenceEqual(body) && storedBody.GetArray().AsSpan().SequenceEqual(body), "A stored body is not the bytes it was created from");
            FuzzAssert.True(ReferenceEquals(storedBody.GetArray(), storedBody.GetArray()), "The array of a stored body is created again");
            var partial = Check(new HttpCacheEntry(IncludeCredentials: false, [], 206, "Partial Content", headers, storedBody, time, time));
            var complete = Check(new HttpCacheEntry(IncludeCredentials: false, [], 200, "OK", [], storedBody, time, time));
            FuzzAssert.True(partial.AsSpan().SequenceEqual(Check(new HttpCacheEntry(IncludeCredentials: false, [], 206, "Partial Content", headers, body, time, time)))
                && complete.AsSpan().SequenceEqual(Check(new HttpCacheEntry(IncludeCredentials: false, [], 200, "OK", [], body, time, time))), $"The response of '{range}' depends on how the body is stored");
        }

        // The body of the response of the range, or null
        byte[]? Check(HttpCacheEntry entry)
        {
            if (HttpCache.GetStoredRange(entry) is not var (storedFirst, storedLast, storedLength))
            {
                FuzzAssert.True(HttpCache.GetRangeEntry(entry, range) is null, "A response without stored range answers a range request");
                return null;
            }

            FuzzAssert.True(storedFirst <= storedLast && storedLast < storedLength && storedLast - storedFirst < entry.Body.Length, $"The stored range {storedFirst}-{storedLast}/{storedLength} is not within the body of {entry.Body.Length} bytes");
            if (HttpCache.GetRangeEntry(entry, range) is not { } rangeEntry)
                return null;

            FuzzAssert.Equal(206, rangeEntry.Status, "The response of a range is not a 206 response");
            FuzzAssert.True(HttpCache.ParseContentRange(rangeEntry.Headers) is var (rangeFirst, rangeLast, rangeLength)
                && rangeLength == storedLength && rangeFirst >= storedFirst && rangeLast <= storedLast && rangeEntry.Body.Length == rangeLast - rangeFirst + 1
                && rangeEntry.Body.Span.SequenceEqual(entry.Body.Span.Slice((int)(rangeFirst - storedFirst), rangeEntry.Body.Length)), $"The response of '{range}' is not the bytes of the stored range {storedFirst}-{storedLast}/{storedLength}");
            return rangeEntry.Body.GetArray();
        }
    }

    private static int HttpCacheFreshnessRank(HttpCacheFreshness freshness) => freshness switch
    {
        HttpCacheFreshness.Fresh => 2,
        HttpCacheFreshness.StaleWhileRevalidate => 1,
        _ => 0,
    };

    /// <summary>The tokens of the search variance target.</summary>
    private static string[] HttpCacheNoVarySearchTokens => ["params", "params=", "except=", "key-order", "?1", "?0", "(", ")", "\"a\"", "\"b\"", ", ", "\n", "a=1", "b=2", "&", "=", "+", "%20", "%", "é"];

    /// <summary>
    /// Stores the response of a URL whose query is the second line of the input and whose <c>No-Vary-Search</c> header is the
    /// first line, and selects the stored response for a URL whose query is the third line: the equivalence of the URLs is
    /// symmetric and reflexive, the response is selected when the URLs are equivalent, and it is not once it is invalidated (the cache is then empty).
    /// </summary>
    [FuzzTarget("webplatform-http-cache-no-vary-search")]
    [FuzzSeedSource(nameof(GetHttpCacheNoVarySearchSeeds))]
    [FuzzDictionary(nameof(HttpCacheNoVarySearchTokens))]
    public static void CacheNoVarySearch(string input)
    {
        var lines = input.Split('\n', 3);
        var storedUrl = Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/?" + (lines.Length > 1 ? lines[1] : ""), baseUrl: null);
        var requestedUrl = Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/?" + (lines.Length > 2 ? lines[2] : ""), baseUrl: null);
        if (storedUrl is null || requestedUrl is null)
            return;

        List<KeyValuePair<string, string>> headers = [new("No-Vary-Search", lines[0])];
        var variance = Meziantou.Framework.WebPlatform.Html.UrlSearchVariance.Obtain(headers);
        var equivalent = variance.AreEquivalent(storedUrl, requestedUrl);
        FuzzAssert.Equal(equivalent, variance.AreEquivalent(requestedUrl, storedUrl), "The equivalence of the URLs is not symmetric");
        FuzzAssert.True(variance.AreEquivalent(storedUrl, storedUrl), "The URL is not equivalent to itself");

        var cache = new HttpCache();
        var storedKey = HttpCache.GetKey("https://example.com", crossSite: false, storedUrl)!;
        var requestedKey = HttpCache.GetKey("https://example.com", crossSite: false, requestedUrl)!;
        var time = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var entry = new HttpCacheEntry(IncludeCredentials: false, [], 200, "OK", headers, HttpCacheEntryBody.Empty, time, time);
        cache.Store(storedKey, entry);
        FuzzAssert.Equal(equivalent || storedKey == requestedKey, cache.Select(requestedKey, includeCredentials: false, []) is not null, "The selection of the stored response disagrees with the equivalence of the URLs");
        cache.Invalidate(storedKey);
        FuzzAssert.True(cache.Select(requestedKey, includeCredentials: false, []) is null, "The invalidated response is selected");
        FuzzAssert.Equal(0L, cache.Size, "The invalidated response is still counted in the size of the cache");
    }

    /// <summary>The tokens of the opaque response blocking target.</summary>
    private static string[] OpaqueResponseTokens => ["text/html", "text/plain", "application/json", "text/xml", "image/png", "text/css", "text/javascript", "\n", ")]}'", "{}&&", "{\"a\":", "[", "<!--", "-->", "<html>", "<?xml", "ID3", "OggS", "RIFF"];

    /// <summary>
    /// Checks a response whose <c>Content-Type</c> is the first line of the input and whose body is the rest of it: a
    /// response blocked with any content is blocked with <c>nosniff</c> too, and the style sheets and the responses of
    /// <c>fetch()</c> are never blocked.
    /// </summary>
    [FuzzTarget("webplatform-opaque-response-blocking")]
    [FuzzSeedSource(nameof(GetOpaqueResponseBlockingSeeds))]
    [FuzzDictionary(nameof(OpaqueResponseTokens))]
    public static void OpaqueResponses(ReadOnlySpan<byte> data)
    {
        var separator = data.IndexOf((byte)'\n');
        var contentType = FuzzText.Decode(separator < 0 ? data : data[..separator]);
        var content = separator < 0 ? [] : data[(separator + 1)..];
        List<KeyValuePair<string, string>> headers = [new("Content-Type", contentType)];
        List<KeyValuePair<string, string>> nosniffHeaders = [.. headers, new("X-Content-Type-Options", "nosniff")];
        foreach (var destination in (ReadOnlySpan<RequestDestination>)[RequestDestination.Image, RequestDestination.Audio, RequestDestination.Video, RequestDestination.Script])
        {
            var blocked = OpaqueResponseBlocking.IsBlocked(destination, 200, headers, content);
            FuzzAssert.True(!blocked || OpaqueResponseBlocking.IsBlocked(destination, 200, nosniffHeaders, content), "The response is blocked without nosniff, but not with it");
            FuzzAssert.True(!OpaqueResponseBlocking.IsBlocked(destination, 200, [new("Content-Type", "text/css")], content), "A style sheet is blocked");
        }

        FuzzAssert.True(!OpaqueResponseBlocking.IsBlocked(RequestDestination.Empty, 200, nosniffHeaders, content), "The response of fetch() is blocked");
    }
}
