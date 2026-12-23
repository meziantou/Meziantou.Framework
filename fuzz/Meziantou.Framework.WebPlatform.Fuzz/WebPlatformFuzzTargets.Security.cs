using System.Security.Cryptography;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The parsers of the security features of the fetches: the integrity metadata of Subresource Integrity, the
// Unencoded-Digest header, the Integrity-Policy header, and the dangling markup flag of the URL parser
public static partial class WebPlatformFuzzTargets
{
    private static readonly byte[] IntegrityBody = "window.ran = true;"u8.ToArray();

    /// <summary>
    /// The tokens of the integrity target: the algorithms, the structured field syntax and the keys of the headers.
    /// </summary>
    private static string[] IntegrityTokens =>
    [
        "sha256-", "sha384-", "sha512-", "ed25519-", "sha-256=", "sha-512=", "?", "=", ":", "(", ")", ",", ";", "\"", "*", "\n", "\t", "<",
        "blocked-destinations", "sources", "endpoints", "script", "style", "inline",
    ];

    /// <summary>
    /// Parses integrity metadata, an <c>Unencoded-Digest</c> header and an <c>Integrity-Policy</c> header, and checks the
    /// properties of their results: the metadata without hash matches any body, the metadata of the digest of a body
    /// matches it, the policy only has the defined sources and destinations, and the URL parser flags the dangling markup
    /// of its input.
    /// </summary>
    [FuzzTarget("webplatform-integrity")]
    [FuzzSeedSource(nameof(GetIntegritySeeds))]
    [FuzzDictionary(nameof(IntegrityTokens))]
    public static void Integrity(string input)
    {
        var parsed = SubresourceIntegrity.Parse(input);
        foreach (var item in parsed)
        {
            FuzzAssert.True(item.StartsWith("sha256-", StringComparison.Ordinal) || item.StartsWith("sha384-", StringComparison.Ordinal) || item.StartsWith("sha512-", StringComparison.Ordinal) || item.StartsWith("ed25519-", StringComparison.Ordinal), $"The integrity metadata {FuzzAssert.Format(input)} has the hash expression {FuzzAssert.Format(item)}");
        }

        var matches = SubresourceIntegrity.Matches(IntegrityBody, opaque: false, input);
        if (parsed.Count == 0)
        {
            FuzzAssert.True(matches, $"The integrity metadata {FuzzAssert.Format(input)} has no hash, but does not match the body");
            FuzzAssert.True(SubresourceIntegrity.Matches(IntegrityBody, opaque: true, input), $"The integrity metadata {FuzzAssert.Format(input)} has no hash, but does not match an opaque response");
        }
        else
        {
            FuzzAssert.False(SubresourceIntegrity.Matches(IntegrityBody, opaque: true, input), $"The integrity metadata {FuzzAssert.Format(input)} matches an opaque response");
        }

        // The metadata of the digest of the body (the strongest algorithm) matches it, whatever the other expressions, unless
        // they have public keys (https://wicg.github.io/signature-based-sri/): the response then needs a valid signature
        var digest = "sha512-" + Convert.ToBase64String(SHA512.HashData(IntegrityBody));
        var publicKeys = SubresourceIntegrity.ParsePublicKeys(input);
        FuzzAssert.Equal(publicKeys.Count, publicKeys.Distinct(StringComparer.Ordinal).Count(), $"The integrity metadata {FuzzAssert.Format(input)} has the same public key twice");
        FuzzAssert.Equal(publicKeys.Count == 0, SubresourceIntegrity.Matches(IntegrityBody, opaque: false, input + " " + digest), $"The integrity metadata {FuzzAssert.Format(input)} followed by the digest of the body");
        FuzzAssert.Equal(publicKeys.Count, IntegritySignatures.GetAcceptSignature(input)?.Split(", ").Length ?? 0, $"The number of signatures of the Accept-Signature header of the integrity metadata {FuzzAssert.Format(input)}");

        _ = SubresourceIntegrity.MatchesUnencodedDigest([new("Unencoded-Digest", input)], IntegrityBody);
        var unencodedDigest = "sha-256=:" + Convert.ToBase64String(SHA256.HashData(IntegrityBody)) + ":";
        FuzzAssert.True(SubresourceIntegrity.MatchesUnencodedDigest([new("Unencoded-Digest", unencodedDigest)], IntegrityBody), "The Unencoded-Digest header of the digest of the body does not match it");

        var policy = IntegrityPolicy.Parse(input);
        FuzzAssert.True(policy.Sources.All(source => source == "inline") && policy.Sources.Count <= 1, $"The integrity policy {FuzzAssert.Format(input)} has the sources {FuzzAssert.Format(string.Join(' ', policy.Sources))}");
        FuzzAssert.True(policy.BlockedDestinations.All(destination => destination is RequestDestination.Script or RequestDestination.Style) && policy.BlockedDestinations.Distinct().Count() == policy.BlockedDestinations.Count, $"The integrity policy {FuzzAssert.Format(input)} has unexpected blocked destinations");
        if (policy.Applies(RequestDestination.Script))
        {
            FuzzAssert.True(policy.Sources.Contains("inline") && policy.BlockedDestinations.Contains(RequestDestination.Script), $"The integrity policy {FuzzAssert.Format(input)} applies to the scripts without blocking them");
        }

        // The dangling markup flag of a URL is the one of its input
        foreach (var baseUrl in new[] { "https://example.com/a/b", "data:text/plain,a" })
        {
            if (UrlParser.Parse(input, UrlParser.Parse(baseUrl, baseUrl: null)) is { } url)
            {
                FuzzAssert.Equal(UrlParser.IsPotentiallyDanglingMarkup(input), url.PotentiallyDanglingMarkup, $"The dangling markup flag of the URL {FuzzAssert.Format(input)}");
                FuzzAssert.Equal(url.PotentiallyDanglingMarkup, url.Clone().PotentiallyDanglingMarkup, $"The dangling markup flag of the clone of the URL {FuzzAssert.Format(input)}");
                FuzzAssert.True(!url.Clone().FromScript().PotentiallyDanglingMarkup, "The URL given by a script is made of dangling markup");
            }
        }

        // A URL resolved against a base URL made of dangling markup keeps the flag when it depends on the base: a URL without
        // the flag is the one of the input alone, and an input that is not a URL alone and gives the base URL itself (e.g. an
        // empty input) has it (an absolute URL equal to the base does not depend on it)
        var danglingBase = UrlParser.Parse("https://example.com/a/b?x=\n<secret>", baseUrl: null)!;
        FuzzAssert.True(danglingBase.PotentiallyDanglingMarkup, "The base URL made of dangling markup is not flagged");
        if (UrlParser.Parse(input, danglingBase) is { } relative)
        {
            FuzzAssert.Equal(relative.InheritsDanglingMarkup, relative.Clone().FromScript().PotentiallyDanglingMarkup, "The URL given by a script must only keep the flag of its base URL");
            if (UrlParser.IsPotentiallyDanglingMarkup(input))
            {
                FuzzAssert.True(relative.PotentiallyDanglingMarkup, $"The URL {FuzzAssert.Format(input)} made of dangling markup is not flagged");
            }

            if (!relative.PotentiallyDanglingMarkup)
            {
                FuzzAssert.Equal(UrlParser.Parse(input, baseUrl: null)?.Serialize(), relative.Serialize(), $"The URL {FuzzAssert.Format(input)} depends on the dangling base URL but is not flagged");
            }

            if (UrlParser.Parse(input, baseUrl: null) is null && relative.Serialize(excludeFragment: true) == danglingBase.Serialize(excludeFragment: true))
            {
                FuzzAssert.True(relative.PotentiallyDanglingMarkup, $"The URL {FuzzAssert.Format(input)} is the dangling base URL but is not flagged");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIntegritySeeds()
    {
        string[] inputs =
        [
            "",
            "sha256-Bu681KMnQ15RYHFvsYdWumweeFAw0hJDTFt9seErghA=",
            "sha384-cINXh+nCzEHPWzXS7eoT+vYMBpyqczOybRLNU3XAButFWCRhHT5hLByIbPRqIm2f",
            "sha512-KZdenhzBd7X7Q/vmaOSyvFz1CGdoVt26xzCZjlkU9lfBEK+V/ougGys7iYDi0+tOHIQSQa87bIqx95R7GU7I9Q==",
            "sha256-... sha384-?foo",
            "?-=",
            "-hash",
            "sha256-",
            "https:",
            "#bg",
            "?q",
            "https://evil.example/absolute",
            "https://example.com/a/b?x=%3Csecret%3E",
            "foobar-AAAAAAAAAAAAAAAAAAAa",
            "sha256-Bu681KMnQ15RYHFvsYdWumweeFAw0hJDTFt9seErghA=?foo=bar sha512-deadbeef",
            "sha-256=:uU0nuZNNPgilLlLX2n2r+sSE7+N6U4DukIj3rOLvzek=:",
            "sha-256=:uU0nuZNNPgilLlLX2n2r+sSE7+N6U4DukIj3rOLvzek=:,sha-512=:AAAA:",
            "blocked-destinations=(script)",
            "blocked-destinations=(script), sources=(inline)",
            "blocked-destinations=(script style), endpoints=(integrity-endpoint-1 integrity-endpoint-2)",
            "blocked-destinations=script",
            "blocked-destinations=(\"script\")",
            "blocked-destinations=(script",
            "blocked-destinations=(script,style)",
            "blocked-destinations=(script), sources=(telepathy)",
            "/images/gre\nen-1x1.png?img=<",
            "/images/green-1x1.png?<\t=block",
            "\n /images/green-1x1.png?img=< \n",
            "data:text/html,\n<img src=x>",
        ];
        return inputs.Select((input, index) => FuzzSeed.FromText($"integrity-{index}", input));
    }
}
