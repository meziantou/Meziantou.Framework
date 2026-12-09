using System.Text.RegularExpressions;
using Meziantou.Framework.UrlPatternInternal;

namespace Meziantou.Framework;

/// <summary>Represents a URL pattern that can match URLs based on a convenient pattern syntax.</summary>
/// <remarks>
/// <para>The URL Pattern API provides a web platform primitive for matching URLs based on a convenient pattern syntax.</para>
/// <para>A URL pattern consists of several components (protocol, hostname, pathname, etc.), each of which represents a pattern that can be matched against the corresponding component of a URL.</para>
/// <see href="https://urlpattern.spec.whatwg.org/">WHATWG URL Pattern Spec</see>
/// <see href="https://developer.mozilla.org/en-US/docs/Web/API/URL_Pattern_API">MDN - URL Pattern API</see>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Uri.Tests/UrlPatternTests.cs" ref:region="UrlPattern_Example" ref:dedent="true">
/// // Create a pattern and test if a URL matches
/// var pattern = UrlPattern.Create("https://example.com/users/:id");
/// Assert.True(pattern.IsMatch("https://example.com/users/123"));
///
/// // Extract captured groups from a URL
/// var result = pattern.Match("https://example.com/users/456");
/// Assert.NotNull(result);
/// Assert.Equal("456", result.Pathname.Groups["id"]);
///
/// // Use wildcards to match any value
/// var wildcardPattern = UrlPattern.Create("https://*.example.com/*");
/// Assert.True(wildcardPattern.IsMatch("https://api.example.com/data"));
/// </code>
/// </example>
public sealed class UrlPattern
{
    private readonly UrlPatternComponent _protocolComponent;
    private readonly UrlPatternComponent _usernameComponent;
    private readonly UrlPatternComponent _passwordComponent;
    private readonly UrlPatternComponent _hostnameComponent;
    private readonly UrlPatternComponent _portComponent;
    private readonly UrlPatternComponent _pathnameComponent;
    private readonly UrlPatternComponent _searchComponent;
    private readonly UrlPatternComponent _hashComponent;

    private UrlPattern(
        UrlPatternComponent protocolComponent,
        UrlPatternComponent usernameComponent,
        UrlPatternComponent passwordComponent,
        UrlPatternComponent hostnameComponent,
        UrlPatternComponent portComponent,
        UrlPatternComponent pathnameComponent,
        UrlPatternComponent searchComponent,
        UrlPatternComponent hashComponent)
    {
        _protocolComponent = protocolComponent;
        _usernameComponent = usernameComponent;
        _passwordComponent = passwordComponent;
        _hostnameComponent = hostnameComponent;
        _portComponent = portComponent;
        _pathnameComponent = pathnameComponent;
        _searchComponent = searchComponent;
        _hashComponent = hashComponent;
    }

    /// <summary>Gets the normalized protocol pattern string.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-protocol">WHATWG URL Pattern Spec - protocol getter</see>
    /// </remarks>
    public string Protocol => _protocolComponent.PatternString;

    /// <summary>Gets the normalized username pattern string.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-username">WHATWG URL Pattern Spec - username getter</see>
    /// </remarks>
    public string Username => _usernameComponent.PatternString;

    /// <summary>Gets the normalized password pattern string.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-password">WHATWG URL Pattern Spec - password getter</see>
    /// </remarks>
    public string Password => _passwordComponent.PatternString;

    /// <summary>Gets the normalized hostname pattern string.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-hostname">WHATWG URL Pattern Spec - hostname getter</see>
    /// </remarks>
    public string Hostname => _hostnameComponent.PatternString;

    /// <summary>Gets the normalized port pattern string.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-port">WHATWG URL Pattern Spec - port getter</see>
    /// </remarks>
    public string Port => _portComponent.PatternString;

    /// <summary>Gets the normalized pathname pattern string.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-pathname">WHATWG URL Pattern Spec - pathname getter</see>
    /// </remarks>
    public string Pathname => _pathnameComponent.PatternString;

    /// <summary>Gets the normalized search pattern string.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-search">WHATWG URL Pattern Spec - search getter</see>
    /// </remarks>
    public string Search => _searchComponent.PatternString;

    /// <summary>Gets the normalized hash pattern string.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-hash">WHATWG URL Pattern Spec - hash getter</see>
    /// </remarks>
    public string Hash => _hashComponent.PatternString;

    /// <summary>Gets whether this pattern contains one or more groups which use regular expression matching.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-hasregexpgroups">WHATWG URL Pattern Spec - hasRegExpGroups getter</see>
    /// </remarks>
    public bool HasRegExpGroups =>
        _protocolComponent.HasRegexpGroups ||
        _usernameComponent.HasRegexpGroups ||
        _passwordComponent.HasRegexpGroups ||
        _hostnameComponent.HasRegexpGroups ||
        _portComponent.HasRegexpGroups ||
        _pathnameComponent.HasRegexpGroups ||
        _searchComponent.HasRegexpGroups ||
        _hashComponent.HasRegexpGroups;

    /// <summary>Creates a new URLPattern from a pattern string.</summary>
    /// <param name="pattern">A pattern string using the URL pattern syntax.</param>
    /// <returns>A new URLPattern.</returns>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-urlpattern">WHATWG URL Pattern Spec - URLPattern constructor</see>
    /// <see href="https://developer.mozilla.org/en-US/docs/Web/API/URLPattern/URLPattern">MDN - URLPattern constructor</see>
    /// </remarks>
    public static UrlPattern Create(string pattern)
    {
        return Create(pattern, baseUrl: null, options: null);
    }

    /// <summary>Creates a new URLPattern from a pattern string with options.</summary>
    /// <param name="pattern">A pattern string using the URL pattern syntax.</param>
    /// <param name="options">Options for pattern matching.</param>
    /// <returns>A new URLPattern.</returns>
    public static UrlPattern Create(string pattern, UrlPatternOptions? options)
    {
        return Create(pattern, baseUrl: null, options);
    }

    /// <summary>Creates a new URLPattern from a pattern string and base URL.</summary>
    /// <param name="pattern">A pattern string using the URL pattern syntax.</param>
    /// <param name="baseUrl">The base URL to use for relative patterns.</param>
    /// <returns>A new URLPattern.</returns>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public static UrlPattern Create(string pattern, string? baseUrl)
    {
        return Create(pattern, baseUrl, options: null);
    }

    /// <summary>Creates a new URLPattern from a pattern string, base URL, and options.</summary>
    /// <param name="pattern">A pattern string using the URL pattern syntax.</param>
    /// <param name="baseUrl">The base URL to use for relative patterns.</param>
    /// <param name="options">Options for pattern matching.</param>
    /// <returns>A new URLPattern.</returns>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-urlpattern">WHATWG URL Pattern Spec - URLPattern constructor</see>
    /// </remarks>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public static UrlPattern Create(string pattern, string? baseUrl, UrlPatternOptions? options)
    {
        ArgumentNullException.ThrowIfNull(pattern);

        // Parse the constructor string
        var parser = new ConstructorStringParser(pattern);
        var init = parser.Parse();

        if (baseUrl is null && init.Protocol is null)
        {
            throw new UrlPatternException("A base URL must be provided when the pattern does not specify a protocol.");
        }

        if (baseUrl is not null)
        {
            init.BaseUrl = baseUrl;
        }

        return Create(init, options);
    }

    /// <summary>Creates a new URLPattern from a URLPatternInit dictionary.</summary>
    /// <param name="init">A dictionary containing patterns for each URL component.</param>
    /// <returns>A new URLPattern.</returns>
    public static UrlPattern Create(UrlPatternInit init)
    {
        return Create(init, options: null);
    }

    /// <summary>Creates a new URLPattern from a URLPatternInit dictionary and options.</summary>
    /// <param name="init">A dictionary containing patterns for each URL component.</param>
    /// <param name="options">Options for pattern matching.</param>
    /// <returns>A new URLPattern.</returns>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#create">WHATWG URL Pattern Spec - Create</see>
    /// </remarks>
    public static UrlPattern Create(UrlPatternInit init, UrlPatternOptions? options)
    {
        ArgumentNullException.ThrowIfNull(init);
        options ??= new UrlPatternOptions();

        var processedInit = ProcessUrlPatternInit(init, isPattern: true);

        // Default missing components to wildcard
        processedInit.Protocol ??= "*";
        processedInit.Username ??= "*";
        processedInit.Password ??= "*";
        processedInit.Hostname ??= "*";
        processedInit.Port ??= "*";
        processedInit.Pathname ??= "*";
        processedInit.Search ??= "*";
        processedInit.Hash ??= "*";

        // A pattern is not canonicalized as a whole, so the port is compared to the default port as written
        if (SpecialSchemes.TryGetDefaultPort(processedInit.Protocol, out var defaultPort) &&
            processedInit.Port == defaultPort)
        {
            processedInit.Port = "";
        }

        var ignoreCase = options.IgnoreCase;

        // Compile components. Each callback canonicalizes the fixed-text parts of the pattern, so that the
        // pattern and the values it is matched against are in the same form
        var protocolComponent = UrlPatternComponent.Compile(processedInit.Protocol, UrlCanonicalizer.CanonicalizeProtocol, PatternOptions.Default);
        var usernameComponent = UrlPatternComponent.Compile(processedInit.Username, UrlCanonicalizer.CanonicalizeUsername, PatternOptions.Default);
        var passwordComponent = UrlPatternComponent.Compile(processedInit.Password, UrlCanonicalizer.CanonicalizePassword, PatternOptions.Default);

        UrlPatternComponent hostnameComponent;
        if (IsIPv6Hostname(processedInit.Hostname))
        {
            hostnameComponent = UrlPatternComponent.Compile(processedInit.Hostname, UrlCanonicalizer.CanonicalizeIPv6Hostname, PatternOptions.Hostname);
        }
        else
        {
            hostnameComponent = UrlPatternComponent.Compile(processedInit.Hostname, UrlCanonicalizer.CanonicalizeHostname, PatternOptions.Hostname);
        }

        // The single-argument overload leaves the dummy URL record without a scheme, so a value that happens
        // to be a default port is kept rather than dropped
        var portComponent = UrlPatternComponent.Compile(processedInit.Port, value => UrlCanonicalizer.CanonicalizePort(value), PatternOptions.Default);

        var compileOptions = PatternOptions.Default.WithIgnoreCase(ignoreCase);
        var pathCompileOptions = PatternOptions.Pathname.WithIgnoreCase(ignoreCase);

        // A pathname is canonicalized differently, and matched with different options, depending on whether
        // the protocol can be a special scheme: only a special scheme has a "/"-separated path
        var pathnameComponent = ProtocolMatchesSpecialScheme(protocolComponent)
            ? UrlPatternComponent.Compile(processedInit.Pathname, UrlCanonicalizer.CanonicalizePathname, pathCompileOptions)
            : UrlPatternComponent.Compile(processedInit.Pathname, UrlCanonicalizer.CanonicalizeOpaquePathname, compileOptions);

        var searchComponent = UrlPatternComponent.Compile(processedInit.Search, UrlCanonicalizer.CanonicalizeSearch, compileOptions);
        var hashComponent = UrlPatternComponent.Compile(processedInit.Hash, UrlCanonicalizer.CanonicalizeHash, compileOptions);

        return new UrlPattern(
            protocolComponent,
            usernameComponent,
            passwordComponent,
            hostnameComponent,
            portComponent,
            pathnameComponent,
            searchComponent,
            hashComponent);
    }

    /// <summary>Indicates whether the pattern finds a match in the specified URL.</summary>
    /// <param name="url">The URL string to test.</param>
    /// <returns><see langword="true"/> if the pattern matches the URL; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-test">WHATWG URL Pattern Spec - test method</see>
    /// <see href="https://developer.mozilla.org/en-US/docs/Web/API/URLPattern/test">MDN - URLPattern.test()</see>
    /// </remarks>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public bool IsMatch(string url)
    {
        return IsMatch(url, baseUrl: null);
    }

    /// <summary>Indicates whether the pattern finds a match in the specified URL with a base URL.</summary>
    /// <param name="url">The URL string to test.</param>
    /// <param name="baseUrl">The base URL to use for resolving relative URLs.</param>
    /// <returns><see langword="true"/> if the pattern matches the URL; otherwise, <see langword="false"/>.</returns>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public bool IsMatch(string url, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(url);

        return UrlPatternMatchInput.TryCreate(url, baseUrl, out var input) && IsMatch(in input);
    }

    /// <summary>Indicates whether the pattern finds a match in the specified URL.</summary>
    /// <param name="url">The URL to test.</param>
    /// <returns><see langword="true"/> if the pattern matches the URL; otherwise, <see langword="false"/>.</returns>
    /// <remarks>A relative URL never matches.</remarks>
    public bool IsMatch(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);

        return UrlPatternMatchInput.TryCreate(url, out var input) && IsMatch(in input);
    }

    /// <summary>Indicates whether the pattern finds a match in the specified URL input.</summary>
    /// <param name="input">The URL input dictionary to test.</param>
    /// <returns><see langword="true"/> if the pattern matches the input; otherwise, <see langword="false"/>.</returns>
    public bool IsMatch(UrlPatternInit input)
    {
        ArgumentNullException.ThrowIfNull(input);

        return UrlPatternMatchInput.TryCreate(input, out var matchInput) && IsMatch(in matchInput);
    }

    /// <summary>Searches the specified URL for the first occurrence of the pattern and returns the match result with captured groups.</summary>
    /// <param name="url">The URL string to match.</param>
    /// <returns>A <see cref="UrlPatternResult"/> containing the match result, or <see langword="null"/> if no match.</returns>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-exec">WHATWG URL Pattern Spec - exec method</see>
    /// <see href="https://developer.mozilla.org/en-US/docs/Web/API/URLPattern/exec">MDN - URLPattern.exec()</see>
    /// </remarks>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public UrlPatternResult? Match(string url)
    {
        return Match(url, baseUrl: null);
    }

    /// <summary>Searches the specified URL with a base URL for the first occurrence of the pattern and returns the match result with captured groups.</summary>
    /// <param name="url">The URL string to match.</param>
    /// <param name="baseUrl">The base URL to use for resolving relative URLs.</param>
    /// <returns>A <see cref="UrlPatternResult"/> containing the match result, or <see langword="null"/> if no match.</returns>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public UrlPatternResult? Match(string url, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(url);

        return UrlPatternMatchInput.TryCreate(url, baseUrl, out var input) ? Match(in input) : null;
    }

    /// <summary>Searches the specified URL for the first occurrence of the pattern and returns the match result with captured groups.</summary>
    /// <param name="url">The URL to match.</param>
    /// <returns>A <see cref="UrlPatternResult"/> containing the match result, or <see langword="null"/> if no match.</returns>
    /// <remarks>A relative URL never matches.</remarks>
    public UrlPatternResult? Match(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);

        return UrlPatternMatchInput.TryCreate(url, out var input) ? Match(in input) : null;
    }

    /// <summary>Searches the specified URL input for the first occurrence of the pattern and returns the match result with captured groups.</summary>
    /// <param name="input">The URL input dictionary to match.</param>
    /// <returns>A <see cref="UrlPatternResult"/> containing the match result, or <see langword="null"/> if no match.</returns>
    public UrlPatternResult? Match(UrlPatternInit input)
    {
        ArgumentNullException.ThrowIfNull(input);

        return UrlPatternMatchInput.TryCreate(input, out var matchInput) ? Match(in matchInput) : null;
    }

    /// <summary>Splits the URL into the eight component values that are matched against the pattern.</summary>
    /// <remarks>
    /// The URL parser already leaves each component in its canonical form, which is the form the fixed-text
    /// parts of the pattern were canonicalized to.
    /// <see href="https://urlpattern.spec.whatwg.org/#url-pattern-match">WHATWG URL Pattern Spec - Match</see>
    /// </remarks>
    internal static (string Protocol, string Username, string Password, string Hostname, string Port, string Pathname, string Search, string Hash) GetUrlComponents(UrlRecord url)
    {
        return (
            url.Scheme,
            url.Username,
            url.Password,
            url.Host ?? "",
            url.Port ?? "",
            url.SerializePath(),
            url.Query ?? "",
            url.Fragment ?? "");
    }

    internal UrlPatternResult? Match(in UrlPatternMatchInput input)
    {
        // The checks of the trivial components reject most inputs before any regular expression runs
        if (!CanMatch(in input))
            return null;

        if (!_protocolComponent.TryMatch(input.Protocol, out var protocolMatch))
            return null;

        if (!_usernameComponent.TryMatch(input.Username, out var usernameMatch))
            return null;

        if (!_passwordComponent.TryMatch(input.Password, out var passwordMatch))
            return null;

        if (!_hostnameComponent.TryMatch(input.Hostname, out var hostnameMatch))
            return null;

        if (!_portComponent.TryMatch(input.Port, out var portMatch))
            return null;

        if (!_pathnameComponent.TryMatch(input.Pathname, out var pathnameMatch))
            return null;

        if (!_searchComponent.TryMatch(input.Search, out var searchMatch))
            return null;

        if (!_hashComponent.TryMatch(input.Hash, out var hashMatch))
            return null;

        return new UrlPatternResult(
            [input.ToUrlPatternInput()],
            CreateComponentResult(input.Protocol, protocolMatch, _protocolComponent),
            CreateComponentResult(input.Username, usernameMatch, _usernameComponent),
            CreateComponentResult(input.Password, passwordMatch, _passwordComponent),
            CreateComponentResult(input.Hostname, hostnameMatch, _hostnameComponent),
            CreateComponentResult(input.Port, portMatch, _portComponent),
            CreateComponentResult(input.Pathname, pathnameMatch, _pathnameComponent),
            CreateComponentResult(input.Search, searchMatch, _searchComponent),
            CreateComponentResult(input.Hash, hashMatch, _hashComponent));
    }

    private static UrlPatternComponentResult CreateComponentResult(string input, Match? match, UrlPatternComponent component)
    {
        var groupNameList = component.GroupNameList;
        var groups = new Dictionary<string, string?>(StringComparer.Ordinal);

        // The GroupNameList contains the names in order, and they correspond to
        // positional groups in the regex (1-indexed, since group 0 is the full match).
        // There is no match only for a component without group.
        for (var i = 0; i < groupNameList.Count; i++)
        {
            var groupName = groupNameList[i];
            // Groups are 1-indexed in regex (group 0 is the full match)
            var groupIndex = i + 1;
            if (match is not null && groupIndex < match.Groups.Count)
            {
                var group = match.Groups[groupIndex];
                groups[groupName] = group.Success && (group.Length > 0 || !component.EmptyGroupIsUnmatchedList[i]) ? group.Value : null;
            }
            else
            {
                groups[groupName] = null;
            }
        }

        return new UrlPatternComponentResult(input, groups);
    }

    internal bool IsMatch(in UrlPatternMatchInput input)
    {
        // The checks of the trivial components reject most inputs before any regular expression runs
        return CanMatch(in input) &&
            _protocolComponent.ConfirmMatch(input.Protocol) &&
            _usernameComponent.ConfirmMatch(input.Username) &&
            _passwordComponent.ConfirmMatch(input.Password) &&
            _hostnameComponent.ConfirmMatch(input.Hostname) &&
            _portComponent.ConfirmMatch(input.Port) &&
            _pathnameComponent.ConfirmMatch(input.Pathname) &&
            _searchComponent.ConfirmMatch(input.Search) &&
            _hashComponent.ConfirmMatch(input.Hash);
    }

    private bool CanMatch(in UrlPatternMatchInput input)
    {
        return _protocolComponent.CanMatch(input.Protocol) &&
            _usernameComponent.CanMatch(input.Username) &&
            _passwordComponent.CanMatch(input.Password) &&
            _hostnameComponent.CanMatch(input.Hostname) &&
            _portComponent.CanMatch(input.Port) &&
            _pathnameComponent.CanMatch(input.Pathname) &&
            _searchComponent.CanMatch(input.Search) &&
            _hashComponent.CanMatch(input.Hash);
    }

    /// <summary>Gets the components, in the order of the URL: protocol, username, password, hostname, port, pathname, search and hash.</summary>
    internal UrlPatternComponent[] GetComponents() =>
        [_protocolComponent, _usernameComponent, _passwordComponent, _hostnameComponent, _portComponent, _pathnameComponent, _searchComponent, _hashComponent];

    /// <summary>Processes a URLPatternInit to resolve base URL and fill in defaults.</summary>
    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#canon-processing-for-init">WHATWG URL Pattern Spec - URLPatternInit processing</see>
    /// </remarks>
    internal static UrlPatternInit ProcessUrlPatternInit(UrlPatternInit init, bool isPattern)
    {
        // A component the init does not specify stays null for a pattern, so that it can be defaulted to a
        // wildcard, and is the empty string for a match input
        var result = isPattern
            ? new UrlPatternInit()
            : new UrlPatternInit { Protocol = "", Username = "", Password = "", Hostname = "", Port = "", Pathname = "", Search = "", Hash = "" };

        string? basePathname = null;
        if (init.BaseUrl is not null)
        {
            if (!UrlRecord.TryParse(init.BaseUrl, baseUrl: null, out var baseRecord))
            {
                throw new UrlPatternException($"Invalid base URL: {init.BaseUrl}");
            }

            var baseComponents = GetUrlComponents(baseRecord);

            // A relative pathname is only resolved against a base URL whose path is made of segments
            basePathname = baseRecord.HasOpaquePath ? null : baseComponents.Pathname;

            // A component is inherited only when the init specifies nothing at least as specific as it,
            // following the two orders of the spec:
            //   protocol, hostname, port, pathname, search, hash
            //   protocol, hostname, port, username, password
            var hasProtocol = init.Protocol is not null;
            var hasHostname = hasProtocol || init.Hostname is not null;
            var hasPort = hasHostname || init.Port is not null;
            var hasPathname = hasPort || init.Pathname is not null;
            var hasSearch = hasPathname || init.Search is not null;
            var hasHash = hasSearch || init.Hash is not null;

            if (!hasProtocol)
            {
                result.Protocol = ProcessBaseUrlString(baseComponents.Protocol, isPattern);
            }

            // The username and password are never inherited when building a pattern
            if (!isPattern && !hasPort && init.Username is null)
            {
                result.Username = baseComponents.Username;

                if (init.Password is null)
                {
                    result.Password = baseComponents.Password;
                }
            }

            if (!hasHostname)
            {
                result.Hostname = ProcessBaseUrlString(baseComponents.Hostname, isPattern);
            }

            if (!hasPort)
            {
                result.Port = baseComponents.Port;
            }

            if (!hasPathname)
            {
                result.Pathname = ProcessBaseUrlString(baseComponents.Pathname, isPattern);
            }

            if (!hasSearch)
            {
                result.Search = ProcessBaseUrlString(baseComponents.Search, isPattern);
            }

            if (!hasHash)
            {
                result.Hash = ProcessBaseUrlString(baseComponents.Hash, isPattern);
            }
        }

        // Each component the init does specify replaces what the base URL supplied, canonicalized unless a
        // pattern is being built: a pattern is canonicalized one fixed-text part at a time when it compiles
        if (init.Protocol is not null)
        {
            result.Protocol = ProcessProtocolForInit(init.Protocol, isPattern);
        }

        if (init.Username is not null)
        {
            result.Username = isPattern ? init.Username : UrlCanonicalizer.CanonicalizeUsername(init.Username);
        }

        if (init.Password is not null)
        {
            result.Password = isPattern ? init.Password : UrlCanonicalizer.CanonicalizePassword(init.Password);
        }

        if (init.Hostname is not null)
        {
            result.Hostname = isPattern ? init.Hostname : UrlCanonicalizer.CanonicalizeHostname(init.Hostname);
        }

        // The protocol decides both the default port and the shape of the pathname, so it has to be the
        // value the init ended up with rather than the one it came in with
        var resultProtocol = result.Protocol ?? "";

        if (init.Port is not null)
        {
            result.Port = isPattern ? init.Port : UrlCanonicalizer.CanonicalizePort(init.Port, resultProtocol);
        }

        if (init.Pathname is not null)
        {
            var pathname = init.Pathname;

            // Resolve a relative pathname against the directory of the base URL
            if (basePathname is not null && !IsAbsolutePathname(pathname, isPattern))
            {
                var basePath = ProcessBaseUrlString(basePathname, isPattern);
                var slashIndex = basePath.LastIndexOf('/', StringComparison.Ordinal);
                if (slashIndex >= 0)
                {
                    pathname = basePath[..(slashIndex + 1)] + pathname;
                }
            }

            result.Pathname = ProcessPathnameForInit(pathname, resultProtocol, isPattern);
        }

        if (init.Search is not null)
        {
            var strippedValue = init.Search.StartsWith('?', StringComparison.Ordinal) ? init.Search[1..] : init.Search;
            result.Search = isPattern ? strippedValue : UrlCanonicalizer.CanonicalizeSearch(strippedValue);
        }

        if (init.Hash is not null)
        {
            var strippedValue = init.Hash.StartsWith('#', StringComparison.Ordinal) ? init.Hash[1..] : init.Hash;
            result.Hash = isPattern ? strippedValue : UrlCanonicalizer.CanonicalizeHash(strippedValue);
        }

        return result;
    }

    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#process-protocol-for-init">WHATWG URL Pattern Spec - Process protocol for init</see>
    /// </remarks>
    private static string ProcessProtocolForInit(string value, bool isPattern)
    {
        var strippedValue = value.EndsWith(':', StringComparison.Ordinal) ? value[..^1] : value;

        return isPattern ? strippedValue : UrlCanonicalizer.CanonicalizeProtocol(strippedValue);
    }

    /// <remarks>
    /// <see href="https://urlpattern.spec.whatwg.org/#process-pathname-for-init">WHATWG URL Pattern Spec - Process pathname for init</see>
    /// </remarks>
    private static string ProcessPathnameForInit(string value, string protocolValue, bool isPattern)
    {
        if (isPattern)
            return value;

        // An init that says nothing about the protocol is treated as a special scheme, which is the more
        // common of the two canonicalizations
        return protocolValue.Length == 0 || SpecialSchemes.Contains(protocolValue)
            ? UrlCanonicalizer.CanonicalizePathname(value)
            : UrlCanonicalizer.CanonicalizeOpaquePathname(value);
    }

    /// <summary>Prepares a value taken from the base URL for use as a component value.</summary>
    /// <remarks>
    /// A base URL supplies literal text, so when it feeds a pattern it must be escaped: without this,
    /// a ':', '*', '{' or '(' in the base URL would be read as pattern syntax.
    /// <see href="https://urlpattern.spec.whatwg.org/#process-a-base-url-string">WHATWG URL Pattern Spec - Process a base URL string</see>
    /// </remarks>
    private static string ProcessBaseUrlString(string input, bool isPattern)
    {
        return isPattern ? PatternParser.EscapePatternString(input) : input;
    }

    private static bool IsAbsolutePathname(string pathname, bool isPattern)
    {
        if (string.IsNullOrEmpty(pathname))
            return false;

        if (pathname[0] == '/')
            return true;

        // The '\\/' and '{/' forms are pattern syntax, so they only make a pathname absolute in a pattern
        if (isPattern && pathname.Length >= 2)
        {
            if (pathname[0] == '\\' && pathname[1] == '/')
                return true;
            if (pathname[0] == '{' && pathname[1] == '/')
                return true;
        }

        return false;
    }

    private static bool IsIPv6Hostname(string hostname)
    {
        if (hostname.Length < 2)
            return false;

        if (hostname[0] == '[')
            return true;

        if (hostname[0] == '{' && hostname.Length > 1 && hostname[1] == '[')
            return true;

        if (hostname[0] == '\\' && hostname.Length > 1 && hostname[1] == '[')
            return true;

        return false;
    }

    private static bool ProtocolMatchesSpecialScheme(UrlPatternComponent protocolComponent)
    {
        foreach (var scheme in SpecialSchemes.All)
        {
            if (protocolComponent.RegularExpression.IsMatch(scheme))
            {
                return true;
            }
        }

        return false;
    }
}
