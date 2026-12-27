using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Http.Caching.Fuzz;

public static partial class HttpCachingFuzzTargets
{
    private static readonly string[] CacheControlTokens =
    [
        "no-store", "no-cache", "private", "public", "max-age", "s-maxage", "must-revalidate", "proxy-revalidate", "no-transform", "immutable", "only-if-cached", "stale-if-error", "min-fresh", "max-stale",
        "=", ",", ", ", "\"", "\\\"", "\\\\", " ", "\t", "0", "1", "60", "-1", "0.5", "2147483647", "2147483648", "99999999999999999999", "=\"Set-Cookie, X-User\"", "\n",
    ];

    /// <summary>
    /// The input is the lines of a <c>Cache-Control</c> header. Parsing never throws; the directives that restrict the cache are
    /// found whatever the other ones are, as a search by regular expression finds them, malformed ones included; adding <c>no-store</c> to any header is
    /// seen; and a header without a repeated directive or an unclosed quote that .NET can parse has the same directives as
    /// <see cref="CacheControlHeaderValue"/>.
    /// </summary>
    [FuzzTarget("http-caching-cache-control")]
    [FuzzSeedSource(nameof(GetCacheControlSeeds))]
    [FuzzDictionary(nameof(CacheControlTokens))]
    internal static void CacheControl(string text)
    {
        var lines = text.Replace("\r", "", StringComparison.Ordinal).Replace("\0", "", StringComparison.Ordinal).Split('\n');
        var directives = ParseCacheControl(lines);
        CheckRestriction(lines, "no-store", directives?.NoStore is true);
        CheckRestriction(lines, "no-cache", directives?.NoCache is true);
        CheckRestriction(lines, "private", directives?.Private is true);
        CheckRestriction(lines, "must-revalidate", directives?.MustRevalidate is true);
        FuzzAssert.Equal(HasCacheControlDirective(lines, "max-age"), directives?.MaxAge is not null, "max-age");
        if (directives is not null)
        {
            FuzzAssert.True(!directives.IsUnqualifiedPrivate || directives.Private, "The unqualified private directive is not a private one");
            foreach (var duration in (ReadOnlySpan<TimeSpan?>)[directives.MaxAge, directives.SharedMaxAge, directives.StaleIfError, directives.MinFresh, directives.MaxStaleLimit])
            {
                FuzzAssert.True(duration is null || (duration >= TimeSpan.Zero && duration <= TimeSpan.FromSeconds(2147483648)), $"The duration {duration} is out of range");
            }
        }

        FuzzAssert.True(ParseCacheControl([.. lines, "no-store;"])?.NoStore is true, "A malformed no-store directive is not found");
        FuzzAssert.True(ParseCacheControl([.. lines, "max-age=60; private"]) is { Private: true, IsUnqualifiedPrivate: true }, "A private directive in a malformed one is not found");
        FuzzAssert.True(ParseCacheControl([lines[0] + ", no-store"])?.NoStore is true, "A no-store directive added at the end of the line is not found");
        FuzzAssert.True(ParseCacheControl([.. lines, "no-store"])?.NoStore is true, "A no-store directive added on another line is not found");

        // .NET reads an escaped quote at the end of the line as a closing one, which hides the directives before it
        if (lines.Length is 1 && CacheControlHeaderValue.TryParse(lines[0], out var expected) && !HasRepeatedDirective(lines[0]) && !HasUnclosedQuote(lines[0]))
        {
            FuzzAssert.Equal(expected.NoStore, directives?.NoStore is true, "no-store differs from .NET");
            FuzzAssert.Equal(expected.NoCache, directives?.NoCache is true, "no-cache differs from .NET");
            FuzzAssert.Equal(expected.NoTransform, directives?.NoTransform is true, "no-transform differs from .NET");
            FuzzAssert.Equal(expected.Public, directives?.Public is true, "public differs from .NET");
            FuzzAssert.Equal(expected.Private, directives?.Private is true, "private differs from .NET");
            FuzzAssert.Equal(expected.MustRevalidate, directives?.MustRevalidate is true, "must-revalidate differs from .NET");
            FuzzAssert.Equal(expected.ProxyRevalidate, directives?.ProxyRevalidate is true, "proxy-revalidate differs from .NET");
            FuzzAssert.Equal(expected.OnlyIfCached, directives?.OnlyIfCached is true, "only-if-cached differs from .NET");
            FuzzAssert.Equal(expected.MaxAge, directives?.MaxAge, "max-age differs from .NET");
            FuzzAssert.Equal(expected.SharedMaxAge, directives?.SharedMaxAge, "s-maxage differs from .NET");
            FuzzAssert.Equal(expected.MinFresh, directives?.MinFresh, "min-fresh differs from .NET");
            FuzzAssert.Equal(expected.MaxStale, directives?.MaxStale is true, "max-stale differs from .NET");
            FuzzAssert.Equal(expected.MaxStaleLimit, directives?.MaxStaleLimit, "The argument of max-stale differs from .NET");

            // .NET also accepts fields that are only separated by spaces. That list is invalid, so the whole response is private.
            if (HasPrivateFieldsWithoutComma(lines[0]))
            {
                FuzzAssert.True(directives?.IsUnqualifiedPrivate is true, "The private directive has an invalid list of fields, but the whole response is not private");
            }
            else
            {
                FuzzAssert.Equal(string.Join(',', expected.PrivateHeaders), string.Join(',', directives?.PrivateHeaders ?? []), "The fields of private differ from .NET");
            }
        }
    }

    /// <summary>Checks a directive that restricts the cache: it applies when it is in the list, and only when the header has its name.</summary>
    private static void CheckRestriction(string[] lines, string name, bool actual)
    {
        FuzzAssert.True(actual || !HasCacheControlDirective(lines, name), $"The directive {name} is not found");
        FuzzAssert.True(!actual || lines.Any(line => Regex.IsMatch(line, $@"(?<![!#$%&'*+\-.^_`|~0-9A-Za-z]){Regex.Escape(name)}(?![!#$%&'*+\-.^_`|~0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan)), $"The directive {name} is not in the header");
    }

    private static CacheControlDirectives? ParseCacheControl(string[] lines)
    {
        using var message = new HttpRequestMessage();
        foreach (var line in lines)
        {
            message.Headers.TryAddWithoutValidation("Cache-Control", line);
        }

        return CacheControlDirectives.Parse(message.Headers);
    }

    /// <summary>Finds a directive, whatever its argument and the other directives, apart from <see cref="CacheControlDirectives"/>.</summary>
    private static bool HasCacheControlDirective(IEnumerable<string> lines, string name)
    {
        return lines.Any(line => Regex.IsMatch(ClosedQuotedString().Replace(line, "\"\""), $@"(?:^|,)[ \t]*{Regex.Escape(name)}[ \t]*(?:=|,|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan));
    }

    private static bool HasRepeatedDirective(string line)
    {
        var names = ClosedQuotedString().Replace(line, "").Split(',').Select(static directive => directive.Split('=')[0].Trim()).Where(static name => name.Length > 0).ToList();
        return names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count;
    }

    private static bool HasUnclosedQuote(string line) => ClosedQuotedString().Replace(line, "").Contains('"', StringComparison.Ordinal);

    private static bool HasPrivateFieldsWithoutComma(string line)
    {
        // Directive by directive: the argument of another one can contain what looks like a private directive
        return Directives().Matches(line)
            .Select(static directive => PrivateFields().Match(directive.Value))
            .Any(static list => list.Success && list.Groups["fields"].Value.Split(',').Any(static field => field.Trim(' ', '\t').AsSpan().ContainsAny(' ', '\t')));
    }

    [GeneratedRegex(@"(?:[^"",]|""(?:\\.|[^""\\])*"")+", RegexOptions.CultureInvariant | RegexOptions.Singleline, matchTimeoutMilliseconds: -1)]
    private static partial Regex Directives();

    [GeneratedRegex(@"^[ \t]*private[ \t]*=[ \t]*""(?<fields>(?:\\.|[^""\\])*)""", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: -1)]
    private static partial Regex PrivateFields();

    [GeneratedRegex(@"""(?:\\.|[^""\\])*""", RegexOptions.CultureInvariant | RegexOptions.Singleline, matchTimeoutMilliseconds: -1)]
    private static partial Regex ClosedQuotedString();

    private static IEnumerable<(string Name, byte[] Data)> GetCacheControlSeeds()
    {
        string[] seeds =
        [
            "max-age=60", "no-store, max-age=-1", "no-store, max-age=", "no-store, max-age=0.5", "no-store, max-age=\"0\"", "private, no-store, max-age=99999999999", "no-store, private=x-user",
            "max-age=2147483648", "private=\"Set-Cookie, X-User\", max-age=60", "public, s-maxage=10, must-revalidate, proxy-revalidate, no-transform", "max-age=60, immutable, stale-if-error=600",
            "max-stale, min-fresh=5, only-if-cached", "max-stale=60, no-cache", "no-cache=\"Set-Cookie\"", "private=\"a, no-store", "x=\"a, no-store\\\"", "x=\"\\\", no-store\", no-cache", "max-age=60\nno-store", "max-age=60, max-age=5", ",, ,no-store,", "?", "",
            "public, max-age=60, no-store;", "max-age=60; private", "max-age=60 no-store", "max-age=60, \"no-store\"", "max-age=60, x=\"no-store, private\"", "must-revalidate;",
        ];
        for (var i = 0; i < seeds.Length; i++)
        {
            yield return FuzzSeed.FromText("cache-control-" + i.ToString(CultureInfo.InvariantCulture), [], seeds[i]);
        }
    }
}
