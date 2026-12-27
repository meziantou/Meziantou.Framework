using System.Buffers;
using System.Net.Http.Headers;

namespace Meziantou.Framework.Http.Caching;

/// <summary>The directives of a <c>Cache-Control</c> header (RFC 9111 Section 5.2).</summary>
/// <remarks>
/// <see cref="CacheControlHeaderValue"/> rejects the whole header when a single directive is invalid, which loses a valid
/// <c>no-store</c> or <c>private</c> next to it. This parser reads the raw values one directive at a time, so that an invalid
/// directive only affects itself. The restrictions that an invalid directive names apply: <c>no-store;</c> prevents storing the
/// response. When a directive is repeated, the most restrictive value applies.
/// </remarks>
internal sealed class CacheControlDirectives
{
    /// <summary>RFC 9111 Section 1.2.2: a value that is too large is considered to be 2^31.</summary>
    private const long MaximumDeltaSeconds = 2147483648;

    private static readonly SearchValues<char> TokenCharacters = SearchValues.Create("!#$%&'*+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    private List<string>? _privateHeaders;
    private bool _hasUnqualifiedPrivate;
    private bool _hasElement;
    private bool _hasReadableDirective;
    private bool _hasReadableMustRevalidate;

    private CacheControlDirectives()
    {
    }

    public bool NoStore { get; private set; }
    public bool NoCache { get; private set; }
    public bool NoTransform { get; private set; }
    public bool Public { get; private set; }
    public bool Private { get; private set; }
    public bool MustRevalidate { get; private set; }
    public bool ProxyRevalidate { get; private set; }
    public bool OnlyIfCached { get; private set; }

    /// <summary>RFC 8246: the <c>immutable</c> directive.</summary>
    public bool Immutable { get; private set; }

    /// <summary>Gets the <c>max-age</c> directive. An invalid value is zero: RFC 9111 Section 4.2.1 considers the response stale.</summary>
    public TimeSpan? MaxAge { get; private set; }

    /// <summary>Gets the <c>s-maxage</c> directive. An invalid value is zero, as for <see cref="MaxAge"/>.</summary>
    public TimeSpan? SharedMaxAge { get; private set; }

    /// <summary>RFC 5861: the <c>stale-if-error</c> directive.</summary>
    public TimeSpan? StaleIfError { get; private set; }

    public TimeSpan? MinFresh { get; private set; }

    public bool MaxStale { get; private set; }

    /// <summary>Gets the argument of <c>max-stale</c>, or <see langword="null"/> when any staleness is accepted.</summary>
    public TimeSpan? MaxStaleLimit { get; private set; }

    /// <summary>Gets the fields listed by the qualified form of the <c>private</c> directive.</summary>
    public IReadOnlyCollection<string> PrivateHeaders => _privateHeaders ?? (IReadOnlyCollection<string>)[];

    /// <summary>Gets a value indicating whether the whole response is private, and not only some of its fields.</summary>
    public bool IsUnqualifiedPrivate => Private && (_hasUnqualifiedPrivate || _privateHeaders is null);

    /// <summary>Gets a value indicating whether the header has directives, but none that can be read: what the sender asked for is unknown.</summary>
    public bool IsUnreadable => !_hasReadableDirective;

    /// <summary>
    /// Gets a value indicating whether a shared cache can store the response to a request with an <c>Authorization</c> header (RFC
    /// 9111 Section 3.5).
    /// </summary>
    public bool AllowsStoringAuthorizedResponse => Public || SharedMaxAge is not null || _hasReadableMustRevalidate;

    /// <summary>Reads the <c>Cache-Control</c> header, or returns <see langword="null"/> when it is missing or empty.</summary>
    public static CacheControlDirectives? Parse(HttpHeaders headers)
    {
        if (!headers.NonValidated.TryGetValues("Cache-Control", out var values))
            return null;

        var result = new CacheControlDirectives();
        foreach (var value in values)
        {
            result.ParseFieldLine(value);
        }

        return result._hasElement ? result : null;
    }

    /// <summary>RFC 9111 Section 1.2.2: parses a number of seconds, or returns <see langword="null"/> when it is not one.</summary>
    internal static TimeSpan? ParseDeltaSeconds(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty || value.ContainsAnyExceptInRange('0', '9'))
            return null;

        long seconds = 0;
        foreach (var c in value)
        {
            seconds = (seconds * 10) + (c - '0');
            if (seconds >= MaximumDeltaSeconds)
                return TimeSpan.FromSeconds(MaximumDeltaSeconds);
        }

        return TimeSpan.FromSeconds(seconds);
    }

    private void ParseFieldLine(ReadOnlySpan<char> line)
    {
        // A quote that is never closed is an ordinary character, so that it does not hide the directives that follow it
        var hasUnclosedQuote = false;
        var start = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] is ',')
            {
                ParseDirective(TrimWhitespace(line[start..i]));
                start = i + 1;
            }
            else if (line[i] is '"' && !hasUnclosedQuote)
            {
                var length = GetQuotedStringLength(line[i..]);
                if (length < 0)
                {
                    hasUnclosedQuote = true;
                }
                else
                {
                    i += length - 1;
                }
            }
        }

        ParseDirective(TrimWhitespace(line[start..]));
    }

    private void ParseDirective(ReadOnlySpan<char> directive)
    {
        // RFC 9110 Section 5.6.1.2: a recipient ignores the empty elements of a list
        if (directive.IsEmpty)
            return;

        _hasElement = true;

        var separator = directive.IndexOf('=');
        var name = separator < 0 ? directive : TrimWhitespace(directive[..separator]);
        if (!IsToken(name))
        {
            ApplyRestrictions(directive);
            return;
        }

        // The argument is null when the directive has none, and invalid when it is neither a token nor a quoted string.
        // RFC 9111 Section 5.2: both forms ought to be accepted, whatever the one the directive is documented with.
        string? argument = null;
        var hasValidArgument = true;
        if (separator >= 0)
        {
            var rawArgument = TrimWhitespace(directive[(separator + 1)..]);
            if (rawArgument.IsEmpty || IsToken(rawArgument))
            {
                argument = rawArgument.ToString();
            }
            else if (rawArgument[0] is '"' && GetQuotedStringLength(rawArgument) == rawArgument.Length)
            {
                argument = Unescape(rawArgument[1..^1]);
            }
            else
            {
                hasValidArgument = false;
            }
        }

        _hasReadableDirective |= hasValidArgument;
        ApplyDirective(name, argument, hasArgument: separator >= 0);
        if (!hasValidArgument)
        {
            ApplyRestrictions(directive[separator..]);
        }
    }

    /// <summary>
    /// Applies the directives that restrict the cache and that a text that is not a directive names, such as <c>private;</c>,
    /// <c>max-age=60; no-store</c> or <c>max-age=60 no-store</c>.
    /// </summary>
    private void ApplyRestrictions(ReadOnlySpan<char> value)
    {
        while (!value.IsEmpty)
        {
            var length = value.IndexOfAnyExcept(TokenCharacters);
            var token = length < 0 ? value : value[..length];
            if (Is(token, "no-store"))
            {
                NoStore = true;
            }
            else if (Is(token, "no-cache"))
            {
                NoCache = true;
            }
            else if (Is(token, "private"))
            {
                Private = true;
                _hasUnqualifiedPrivate = true;
            }
            else if (Is(token, "must-revalidate"))
            {
                MustRevalidate = true;
            }
            else if (Is(token, "proxy-revalidate"))
            {
                ProxyRevalidate = true;
            }

            value = length < 0 ? [] : value[(length + 1)..];
        }
    }

    // The directives that restrict the cache apply whatever their argument, even when none is defined for them. The ones that
    // give it more freedom only do when they are valid.
    private void ApplyDirective(ReadOnlySpan<char> name, string? argument, bool hasArgument)
    {
        if (Is(name, "no-store"))
        {
            NoStore = true;
        }
        else if (Is(name, "no-cache"))
        {
            // The qualified form only applies to some fields. RFC 9111 Section 5.2.2.4 allows handling it as the unqualified one.
            NoCache = true;
        }
        else if (Is(name, "max-age"))
        {
            MaxAge = Min(MaxAge, ParseDeltaSeconds(argument) ?? TimeSpan.Zero);
        }
        else if (Is(name, "s-maxage"))
        {
            SharedMaxAge = Min(SharedMaxAge, ParseDeltaSeconds(argument) ?? TimeSpan.Zero);
        }
        else if (Is(name, "private"))
        {
            Private = true;
            AddPrivateHeaders(argument);
        }
        else if (Is(name, "must-revalidate"))
        {
            MustRevalidate = true;
            _hasReadableMustRevalidate = true;
        }
        else if (Is(name, "proxy-revalidate"))
        {
            ProxyRevalidate = true;
        }
        else if (Is(name, "no-transform"))
        {
            NoTransform = true;
        }
        else if (Is(name, "only-if-cached"))
        {
            OnlyIfCached = true;
        }
        else if (Is(name, "public"))
        {
            Public |= !hasArgument;
        }
        else if (Is(name, "immutable"))
        {
            // RFC 8246 Section 2: an argument is ignored
            Immutable = true;
        }
        else if (Is(name, "stale-if-error"))
        {
            if (ParseDeltaSeconds(argument) is { } staleIfError)
            {
                StaleIfError = Min(StaleIfError, staleIfError);
            }
        }
        else if (Is(name, "min-fresh"))
        {
            if (ParseDeltaSeconds(argument) is { } minFresh && (MinFresh is null || minFresh > MinFresh))
            {
                MinFresh = minFresh;
            }
        }
        else if (Is(name, "max-stale"))
        {
            if (!hasArgument)
            {
                MaxStale = true;
            }
            else if (ParseDeltaSeconds(argument) is { } maxStale)
            {
                MaxStale = true;
                MaxStaleLimit = Min(MaxStaleLimit, maxStale);
            }
        }
    }

    private void AddPrivateHeaders(string? argument)
    {
        var hasHeader = false;
        foreach (var range in argument.AsSpan().Split(','))
        {
            var header = TrimWhitespace(argument.AsSpan(range));
            if (header.IsEmpty)
                continue;

            if (!IsToken(header))
            {
                // The list cannot be read, so which fields are private is unknown
                hasHeader = false;
                break;
            }

            hasHeader = true;
            _privateHeaders ??= [];
            _privateHeaders.Add(header.ToString());
        }

        _hasUnqualifiedPrivate |= !hasHeader;
    }

    private static bool Is(ReadOnlySpan<char> name, string directive) => name.Equals(directive, StringComparison.OrdinalIgnoreCase);

    private static TimeSpan Min(TimeSpan? current, TimeSpan value) => current is { } other && other < value ? other : value;

    private static bool IsToken(ReadOnlySpan<char> value) => !value.IsEmpty && !value.ContainsAnyExcept(TokenCharacters);

    private static ReadOnlySpan<char> TrimWhitespace(ReadOnlySpan<char> value) => value.Trim(" \t");

    /// <summary>Gets the length of the quoted string at the start of <paramref name="value"/>, quotes included, or -1 when it is not closed.</summary>
    private static int GetQuotedStringLength(ReadOnlySpan<char> value)
    {
        for (var i = 1; i < value.Length; i++)
        {
            if (value[i] is '\\')
            {
                i++;
            }
            else if (value[i] is '"')
            {
                return i + 1;
            }
        }

        return -1;
    }

    private static string Unescape(ReadOnlySpan<char> value)
    {
        if (!value.Contains('\\'))
            return value.ToString();

        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] is '\\' && i + 1 < value.Length)
            {
                i++;
            }

            result.Append(value[i]);
        }

        return result.ToString();
    }
}
