using System.Buffers;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Http.Recording.Fuzz;

/// <summary>
/// <see cref="DefaultHttpRequestMatcher"/> accepts any request, and returns the fingerprint a reference implementation
/// returns, with and without the request body. The targets of the stores, of the sanitizer and of the handler are in the
/// other file of this class.
/// </summary>
public static partial class HttpRecordingFuzzTargets
{
    private static readonly string[] Methods = ["GET", "post", "Put"];

    // The URIs are absolute when the input is a query string, so that most of the inputs reach the sort
    private static readonly string[] UriPrefixes = ["https://example.com/api?", "", "http://user:password@Example.com:8080/a b?", "file:///a?"];

    private static readonly string[] Tokens =
    [
        "&", "=", "?", "#", "%", "%26", "%3D", "%41", "+", "a", "A", "b", "B", "_", "[", "é", "É", "ı", "ſ", "\U0001F600", "\U00010400", "\U00010428", "\uD800", "\uDC00",
        "https://", "http://", "file:///", "example.com", ":443", ":8443", "user:password@", "/../", "\\",
        "A=1&a=1", "a=1&", "&&", "==", "\0--boundary\r\n", "\r\n--boundary--", "--",
    ];

    private static readonly string[] Queries =
    [
        "", "&", "=", "a", "a=1", "a=1&b=2", "b=2&a=1", "a=2&a=1", "A=1&a=1", "a=1&A=1", "b=1&A=2&a=1", "a=1&", "&a=1", "b=1&&a=1",
        "b&a", "b=&a==1=2&=3", "é=1&É=1&e=1", "%C3%A9=1&%c3%a9=1", "%7b=%5e&%7B=%5E", "%%5e=%255e&%5", "a=%5e&a=%5F&a=%5E&é=1", "a=1#b=2&a=1", "\U00010428=1&\U00010400=1", "a\uD800=1&a\uDC00=1",
        // More than 16 parameters: the sort is not an insertion sort anymore, and the order of the equal parameters changes
        string.Join('&', Enumerable.Range(0, 40).Select(i => (i % 2 is 0 ? "a" : "A") + "=" + (i % 3).ToString(CultureInfo.InvariantCulture))),
    ];

    /// <summary>
    /// The first byte selects the method and the start of the URI. The rest of the URI is read up to a NUL byte, and the
    /// body follows. The body is also the one of a multipart request, whose boundary is the text before its first line end.
    /// </summary>
    [FuzzTarget("http-recording-fingerprint")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Fingerprint(byte options, ReadOnlySpan<byte> data)
    {
        var uri = FuzzReader.Pick(UriPrefixes, (byte)(options & 0x0F)) + FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var entry = new HttpRecordingEntry
        {
            Method = FuzzReader.Pick(Methods, (byte)(options >> 4)),
            RequestUri = uri,
            RequestBody = data.ToArray(),
            StatusCode = 200,
        };

        FuzzAssert.Equal(ReferenceFingerprint.Compute(entry, matchRequestBody: true), DefaultHttpRequestMatcher.Instance.ComputeFingerprint(entry), "The fingerprint is not the one of the reference implementation");
        FuzzAssert.Equal(ReferenceFingerprint.Compute(entry, matchRequestBody: false), DefaultHttpRequestMatcher.IgnoringRequestBody.ComputeFingerprint(entry), "The fingerprint without the body is not the one of the reference implementation");

        var lineLength = data.IndexOfAny((byte)'\r', (byte)'\n');
        var boundary = lineLength > 2 && data.StartsWith("--"u8) ? FuzzText.Decode(data[2..lineLength]) : "boundary";
        if (boundary.AsSpan().ContainsAnyExcept(BoundaryCharacters))
        {
            boundary = "boundary";
        }

        // Another boundary that has the same length gives the same fingerprint, unless the body already contains it
        var otherBoundary = new string(boundary[0] is 'x' ? 'y' : 'x', boundary.Length);
        entry.RequestHeaders = new(StringComparer.Ordinal) { ["content-type"] = [$"multipart/form-data; boundary=\"{boundary}\""] };
        var fingerprint = DefaultHttpRequestMatcher.Instance.ComputeFingerprint(entry);
        FuzzAssert.Equal(ReferenceFingerprint.Compute(entry, matchRequestBody: true, boundary), fingerprint, "The fingerprint of the multipart request is not the one of the reference implementation");
        if (!Encoding.Latin1.GetString(entry.RequestBody).Contains(otherBoundary, StringComparison.Ordinal))
        {
            entry.RequestHeaders = new(StringComparer.Ordinal) { ["Content-Type"] = ["multipart/form-data; boundary=" + otherBoundary] };
            entry.RequestBody = Encoding.Latin1.GetBytes(ReferenceFingerprint.ReplaceBoundary(Encoding.Latin1.GetString(entry.RequestBody), boundary, "--" + otherBoundary));
            FuzzAssert.Equal(fingerprint, DefaultHttpRequestMatcher.Instance.ComputeFingerprint(entry), "The fingerprint depends on the multipart boundary");
        }
    }

    private static readonly SearchValues<char> BoundaryCharacters = SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_.");

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Queries.Length; i++)
        {
            var name = i.ToString(CultureInfo.InvariantCulture);
            yield return FuzzSeed.FromText("query-" + name, [0], Queries[i]);
            yield return FuzzSeed.FromText("query-body-" + name, [0x12], Queries[i] + "\0payload");
        }

        yield return FuzzSeed.FromText("multipart", [0], "a=1\0--abc-123\r\nContent-Disposition: form-data; name=a\r\n\r\nvalue --abc-123\r\n--abc-123--\r\n");
        yield return FuzzSeed.FromText("multipart-short-boundary", [0], "\0--a\n--a\n--ab\n---a\n--a--");
        yield return FuzzSeed.FromText("absolute", [1], "https://user:password@Example.com:8443/a/../b?b=2&a=1#fragment");
        yield return FuzzSeed.FromText("no-query", [1], "https://example.com/api");
        yield return FuzzSeed.FromText("relative", [1], "relative?b=1&a=1\0payload");
        yield return FuzzSeed.FromText("file", [3], "b=1&a=1");
    }
}
