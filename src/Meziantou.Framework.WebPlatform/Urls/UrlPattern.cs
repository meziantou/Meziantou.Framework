using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// A URL pattern (https://urlpattern.spec.whatwg.org/#urlpattern): matches URLs, or the components of URLs, against patterns
/// using the syntax of path-to-regexp (e.g. <c>/books/:id(\\d+)</c>, <c>https://*.example.com/*</c>).
/// </summary>
/// <seealso href="https://urlpattern.spec.whatwg.org/#urlpattern"/>
[IdlInterface("URLPattern", "https://urlpattern.spec.whatwg.org/#urlpattern")]
public sealed class UrlPattern
{
    private static readonly UrlPatternOptions DefaultOptions = new();

    private readonly UrlPatternComponent _protocol;
    private readonly UrlPatternComponent _username;
    private readonly UrlPatternComponent _password;
    private readonly UrlPatternComponent _hostname;
    private readonly UrlPatternComponent _port;
    private readonly UrlPatternComponent _pathname;
    private readonly UrlPatternComponent _search;
    private readonly UrlPatternComponent _hash;

    /// <summary>Whether the pattern was created with the <c>ignoreCase</c> option (https://urlpattern.spec.whatwg.org/#dom-urlpatternoptions-ignorecase).</summary>
    internal bool IgnoreCase { get; }

    /// <summary>Creates a pattern from a pattern string, relative to a base URL, or from a <see cref="UrlPatternInit"/> (then <paramref name="baseUrl"/> must not be given).</summary>
    /// <exception cref="TypeErrorException">The pattern is not valid.</exception>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-urlpattern"/>
    [IdlMember("constructor", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-urlpattern")]
    public UrlPattern(UrlPatternInput input, string baseUrl, UrlPatternOptions? options = null)
        : this(input, baseUrl ?? throw new ArgumentNullException(nameof(baseUrl)), options, hasBaseUrl: true)
    {
    }

    /// <summary>Creates a pattern from a pattern string (an absolute URL pattern) or from a <see cref="UrlPatternInit"/> (the missing components match anything).</summary>
    /// <exception cref="TypeErrorException">The pattern is not valid.</exception>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-urlpattern-input-options"/>
    [IdlMember("constructor", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-urlpattern-input-options")]
    public UrlPattern(UrlPatternInput input = default, UrlPatternOptions? options = null)
        : this(input, baseUrl: null, options, hasBaseUrl: false)
    {
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#url-pattern-create</summary>
    [SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "Disambiguates the constructors")]
    private UrlPattern(UrlPatternInput input, string? baseUrl, UrlPatternOptions? options, bool hasBaseUrl)
    {
        options ??= DefaultOptions;
        IgnoreCase = options.IgnoreCase;
        UrlPatternInitRecord init;
        if (input.Value is string inputString)
        {
            init = UrlPatternConstructorStringParser.Parse(InfraString.ToScalarValueString(inputString));
            if (baseUrl is null && init.Protocol is null)
                throw new TypeErrorException("A relative URL pattern requires a base URL");

            if (baseUrl is not null)
            {
                init.BaseUrl = InfraString.ToScalarValueString(baseUrl);
            }
        }
        else
        {
            if (baseUrl is not null)
                throw new TypeErrorException("The base URL must be given in the URLPatternInit");

            init = UrlPatternInitRecord.From(input.Init!);
        }

        var processedInit = UrlPatternCanonicalization.ProcessInit(init, isPattern: true, null, null, null, null, null, null, null, null);
        processedInit.Protocol ??= "*";
        processedInit.Username ??= "*";
        processedInit.Password ??= "*";
        processedInit.Hostname ??= "*";
        processedInit.Port ??= "*";
        processedInit.Pathname ??= "*";
        processedInit.Search ??= "*";
        processedInit.Hash ??= "*";

        if (UrlSchemes.GetDefaultPort(processedInit.Protocol) is >= 0 and var defaultPort && processedInit.Port == defaultPort.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            processedInit.Port = "";
        }

        _protocol = UrlPatternComponent.Compile(processedInit.Protocol, UrlPatternCanonicalization.CanonicalizeProtocol, UrlPatternCompileOptions.Default);
        _username = UrlPatternComponent.Compile(processedInit.Username, UrlPatternCanonicalization.CanonicalizeUsername, UrlPatternCompileOptions.Default);
        _password = UrlPatternComponent.Compile(processedInit.Password, UrlPatternCanonicalization.CanonicalizePassword, UrlPatternCompileOptions.Default);
        _hostname = IsIPv6HostnamePattern(processedInit.Hostname)
            ? UrlPatternComponent.Compile(processedInit.Hostname, UrlPatternCanonicalization.CanonicalizeIPv6Hostname, UrlPatternCompileOptions.Hostname)
            : UrlPatternComponent.Compile(processedInit.Hostname, UrlPatternCanonicalization.CanonicalizeHostname, UrlPatternCompileOptions.Hostname);
        _port = UrlPatternComponent.Compile(processedInit.Port, UrlPatternCanonicalization.CanonicalizePort, UrlPatternCompileOptions.Default);

        var compileOptions = UrlPatternCompileOptions.Default with { IgnoreCase = options.IgnoreCase };
        _pathname = _protocol.MatchesSpecialScheme()
            ? UrlPatternComponent.Compile(processedInit.Pathname, UrlPatternCanonicalization.CanonicalizePathname, UrlPatternCompileOptions.Pathname with { IgnoreCase = options.IgnoreCase })
            : UrlPatternComponent.Compile(processedInit.Pathname, UrlPatternCanonicalization.CanonicalizeOpaquePathname, compileOptions);
        _search = UrlPatternComponent.Compile(processedInit.Search, UrlPatternCanonicalization.CanonicalizeSearch, compileOptions);
        _hash = UrlPatternComponent.Compile(processedInit.Hash, UrlPatternCanonicalization.CanonicalizeHash, compileOptions);
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#hostname-pattern-is-an-ipv6-address</summary>
    private static bool IsIPv6HostnamePattern(string input)
    {
        if (input.Length < 2)
            return false;

        return input[0] == '[' || (input[0] is '{' or '\\' && input[1] == '[');
    }

    /// <summary>The normalized protocol pattern string.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-protocol"/>
    [IdlMember("protocol", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-protocol")]
    public string Protocol => _protocol.PatternString;

    /// <summary>The normalized username pattern string.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-username"/>
    [IdlMember("username", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-username")]
    public string Username => _username.PatternString;

    /// <summary>The normalized password pattern string.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-password"/>
    [IdlMember("password", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-password")]
    public string Password => _password.PatternString;

    /// <summary>The normalized hostname pattern string.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-hostname"/>
    [IdlMember("hostname", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-hostname")]
    public string Hostname => _hostname.PatternString;

    /// <summary>The normalized port pattern string.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-port"/>
    [IdlMember("port", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-port")]
    public string Port => _port.PatternString;

    /// <summary>The normalized pathname pattern string.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-pathname"/>
    [IdlMember("pathname", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-pathname")]
    public string Pathname => _pathname.PatternString;

    /// <summary>The normalized search pattern string.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-search"/>
    [IdlMember("search", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-search")]
    public string Search => _search.PatternString;

    /// <summary>The normalized hash pattern string.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-hash"/>
    [IdlMember("hash", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-hash")]
    public string Hash => _hash.PatternString;

    /// <summary>Whether a component of the pattern uses a custom regular expression (e.g. <c>:id(\\d+)</c>).</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-hasregexpgroups"/>
    [IdlMember("hasRegExpGroups", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-hasregexpgroups")]
    public bool HasRegExpGroups => _protocol.HasRegExpGroups || _username.HasRegExpGroups || _password.HasRegExpGroups || _hostname.HasRegExpGroups
        || _port.HasRegExpGroups || _pathname.HasRegExpGroups || _search.HasRegExpGroups || _hash.HasRegExpGroups;

    /// <summary>Returns whether the pattern matches a URL (resolved against <paramref name="baseUrl"/>) or the components of a <see cref="UrlPatternInit"/>.</summary>
    /// <exception cref="TypeErrorException"><paramref name="baseUrl"/> is given with a <see cref="UrlPatternInit"/>.</exception>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-test"/>
    [IdlMember("test", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-test")]
    public bool Test(UrlPatternInput input = default, string? baseUrl = null) => TryGetMatchInput(input, baseUrl, out var matchInput) && IsMatch(in matchInput);

    /// <summary>Compares the specificity of one component of two URL patterns.</summary>
    /// <param name="component">The URL component to compare.</param>
    /// <param name="left">The first pattern.</param>
    /// <param name="right">The second pattern.</param>
    /// <returns>A negative number when <paramref name="left"/> sorts before <paramref name="right"/>, zero when they are equivalent, or a positive number otherwise.</returns>
    /// <exception cref="TypeErrorException"><paramref name="component"/> is not a URLPattern component.</exception>
    /// <seealso href="https://github.com/web-platform-tests/wpt/blob/3d98b9b722ca38685e04dea4e5208d45ce7fd55f/urlpattern/resources/urlpattern-compare-tests.tentative.js#L1"/>
    [Experimental(ExperimentalApis.UrlPatternTentativeMethods, UrlFormat = ExperimentalApis.UrlFormat)]
    [IdlMember("compareComponent", "https://github.com/web-platform-tests/wpt/blob/3d98b9b722ca38685e04dea4e5208d45ce7fd55f/urlpattern/resources/urlpattern-compare-tests.tentative.js#L1")]
    public static int CompareComponent(string component, UrlPattern left, UrlPattern right)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        var componentName = ParseComponentName(component);
        return UrlPatternParser.CompareComponents(left.GetComponent(componentName), right.GetComponent(componentName));
    }

    /// <summary>Generates the string for one URL component from the pattern and the values of its named groups.</summary>
    /// <param name="component">The URL component to generate.</param>
    /// <param name="groups">The group names and values.</param>
    /// <returns>The generated component value.</returns>
    /// <exception cref="TypeErrorException">The component is invalid, a required group is missing, or the component uses unsupported pattern syntax.</exception>
    /// <seealso href="https://github.com/web-platform-tests/wpt/blob/3d98b9b722ca38685e04dea4e5208d45ce7fd55f/urlpattern/urlpattern-generate.tentative.any.js#L1"/>
    [Experimental(ExperimentalApis.UrlPatternTentativeMethods, UrlFormat = ExperimentalApis.UrlFormat)]
    [IdlMember("generate", "https://github.com/web-platform-tests/wpt/blob/3d98b9b722ca38685e04dea4e5208d45ce7fd55f/urlpattern/urlpattern-generate.tentative.any.js#L1")]
    public string Generate(string component, IEnumerable<KeyValuePair<string, string>> groups)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(groups);

        var groupMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in groups)
        {
            groupMap.Add(name, value);
        }

        return GetComponent(ParseComponentName(component)).Generate(groupMap);
    }

    /// <summary>Returns whether the pattern matches a URL.</summary>
    [NotInIdl]
    public bool Test(Url url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return IsMatch(UrlPatternMatchInput.FromUrl(url.Record));
    }

    /// <summary>Returns whether the pattern matches a URL record (https://urlpattern.spec.whatwg.org/#url-pattern-match).</summary>
    internal bool Test(UrlRecord url) => IsMatch(UrlPatternMatchInput.FromUrl(url));

    /// <summary>
    /// https://urlpattern.spec.whatwg.org/#build-a-url-pattern-from-a-web-idl-value: a <see cref="UrlPattern"/> is returned
    /// as is, a pattern string is resolved against <paramref name="baseUrl"/>, and <paramref name="baseUrl"/> is the base URL
    /// of a <see cref="UrlPatternInit"/> that has none.
    /// </summary>
    /// <exception cref="TypeErrorException">The pattern is not valid.</exception>
    internal static UrlPattern FromWebIdlValue(UrlPatternCompatible input, UrlRecord baseUrl)
    {
        return input.Value switch
        {
            UrlPattern pattern => pattern,
            UrlPatternInit init => new UrlPattern(init.BaseUrl is null ? init.WithBaseUrl(baseUrl.Serialize()) : init),
            string value => new UrlPattern(value, baseUrl.Serialize()),
            _ => throw new UnreachableException(),
        };
    }

    internal UrlPatternComponent GetComponent(UrlPatternComponentName component)
    {
        return component switch
        {
            UrlPatternComponentName.Protocol => _protocol,
            UrlPatternComponentName.Username => _username,
            UrlPatternComponentName.Password => _password,
            UrlPatternComponentName.Hostname => _hostname,
            UrlPatternComponentName.Port => _port,
            UrlPatternComponentName.Pathname => _pathname,
            UrlPatternComponentName.Search => _search,
            UrlPatternComponentName.Hash => _hash,
            _ => throw new UnreachableException(),
        };
    }

    private static UrlPatternComponentName ParseComponentName(string component)
    {
        return component switch
        {
            "protocol" => UrlPatternComponentName.Protocol,
            "username" => UrlPatternComponentName.Username,
            "password" => UrlPatternComponentName.Password,
            "hostname" => UrlPatternComponentName.Hostname,
            "port" => UrlPatternComponentName.Port,
            "pathname" => UrlPatternComponentName.Pathname,
            "search" => UrlPatternComponentName.Search,
            "hash" => UrlPatternComponentName.Hash,
            _ => throw new TypeErrorException($"Invalid URLPattern component '{component}'"),
        };
    }

    /// <summary>Matches a URL (resolved against <paramref name="baseUrl"/>) or the components of a <see cref="UrlPatternInit"/>, and returns the matched groups, or null if the pattern does not match.</summary>
    /// <exception cref="TypeErrorException"><paramref name="baseUrl"/> is given with a <see cref="UrlPatternInit"/>.</exception>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpattern-exec"/>
    [IdlMember("exec", "https://urlpattern.spec.whatwg.org/#dom-urlpattern-exec")]
    public UrlPatternResult? Exec(UrlPatternInput input = default, string? baseUrl = null) => Match(input, baseUrl);

    /// <summary>Matches a URL and returns the matched groups, or null if the pattern does not match.</summary>
    [NotInIdl]
    public UrlPatternResult? Exec(Url url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Match([url.Href], UrlPatternMatchInput.FromUrl(url.Record));
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#url-pattern-match</summary>
    private UrlPatternResult? Match(UrlPatternInput input, string? baseUrlString)
    {
        if (!TryGetMatchInput(input, baseUrlString, out var matchInput))
            return null;

        List<UrlPatternInput> inputs = baseUrlString is null ? [input] : [input, baseUrlString];
        return Match(inputs, in matchInput);
    }

    /// <summary>
    /// The steps of https://urlpattern.spec.whatwg.org/#url-pattern-match that get the values of the components: returns
    /// <see langword="false"/> when the URL cannot be parsed or the <see cref="UrlPatternInit"/> is not valid.
    /// </summary>
    private static bool TryGetMatchInput(UrlPatternInput input, string? baseUrlString, out UrlPatternMatchInput matchInput)
    {
        matchInput = default;
        if (input.Value is string inputString)
        {
            UrlRecord? baseUrl = null;
            if (baseUrlString is not null)
            {
                baseUrl = UrlParser.Parse(InfraString.ToScalarValueString(baseUrlString), baseUrl: null);
                if (baseUrl is null)
                    return false;
            }

            var url = UrlParser.Parse(InfraString.ToScalarValueString(inputString), baseUrl);
            if (url is null)
                return false;

            matchInput = UrlPatternMatchInput.FromUrl(url);
            return true;
        }

        if (baseUrlString is not null)
            throw new TypeErrorException("The base URL must be given in the URLPatternInit");

        UrlPatternInitRecord applyResult;
        try
        {
            applyResult = UrlPatternCanonicalization.ProcessInit(UrlPatternInitRecord.From(input.Init!), isPattern: false, "", "", "", "", "", "", "", "");
        }
        catch (TypeErrorException)
        {
            return false;
        }

        matchInput = new UrlPatternMatchInput(applyResult.Protocol!, applyResult.Username!, applyResult.Password!, applyResult.Hostname!, applyResult.Port!, applyResult.Pathname!, applyResult.Search!, applyResult.Hash!);
        return true;
    }

    /// <summary>
    /// Matches the components: the trivial components (a lone wildcard, a fixed text) reject most inputs with string
    /// comparisons before any regular expression runs. The matching has no side effects, so the order does not matter. A
    /// component whose backtracking regular expression takes too long does not match (see <see cref="UrlPatternComponent"/>).
    /// </summary>
    private UrlPatternResult? Match(List<UrlPatternInput> inputs, in UrlPatternMatchInput input)
    {
        try
        {
            return MatchComponents(inputs, in input);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private UrlPatternResult? MatchComponents(List<UrlPatternInput> inputs, in UrlPatternMatchInput input)
    {
        if (!CanMatch(in input)
            || !_protocol.TryMatch(input.Protocol, out var protocolExecResult)
            || !_username.TryMatch(input.Username, out var usernameExecResult)
            || !_password.TryMatch(input.Password, out var passwordExecResult)
            || !_hostname.TryMatch(input.Hostname, out var hostnameExecResult)
            || !_port.TryMatch(input.Port, out var portExecResult)
            || !_pathname.TryMatch(input.Pathname, out var pathnameExecResult)
            || !_search.TryMatch(input.Search, out var searchExecResult)
            || !_hash.TryMatch(input.Hash, out var hashExecResult))
        {
            return null;
        }

        return new UrlPatternResult
        {
            Inputs = inputs,
            Protocol = _protocol.CreateMatchResult(input.Protocol, protocolExecResult),
            Username = _username.CreateMatchResult(input.Username, usernameExecResult),
            Password = _password.CreateMatchResult(input.Password, passwordExecResult),
            Hostname = _hostname.CreateMatchResult(input.Hostname, hostnameExecResult),
            Port = _port.CreateMatchResult(input.Port, portExecResult),
            Pathname = _pathname.CreateMatchResult(input.Pathname, pathnameExecResult),
            Search = _search.CreateMatchResult(input.Search, searchExecResult),
            Hash = _hash.CreateMatchResult(input.Hash, hashExecResult),
        };
    }

    /// <summary>Returns whether the components match, without creating the result (see <see cref="Match(List{UrlPatternInput}, in UrlPatternMatchInput)"/>).</summary>
    private bool IsMatch(in UrlPatternMatchInput input)
    {
        try
        {
            return CanMatch(in input)
                && _protocol.ConfirmMatch(input.Protocol)
                && _username.ConfirmMatch(input.Username)
                && _password.ConfirmMatch(input.Password)
                && _hostname.ConfirmMatch(input.Hostname)
                && _port.ConfirmMatch(input.Port)
                && _pathname.ConfirmMatch(input.Pathname)
                && _search.ConfirmMatch(input.Search)
                && _hash.ConfirmMatch(input.Hash);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private bool CanMatch(in UrlPatternMatchInput input)
    {
        return _protocol.CanMatch(input.Protocol)
            && _username.CanMatch(input.Username)
            && _password.CanMatch(input.Password)
            && _hostname.CanMatch(input.Hostname)
            && _port.CanMatch(input.Port)
            && _pathname.CanMatch(input.Pathname)
            && _search.CanMatch(input.Search)
            && _hash.CanMatch(input.Hash);
    }
}

/// <summary>The <c>(USVString or URLPatternInit)</c> union (https://urlpattern.spec.whatwg.org/#typedefdef-urlpatterninput).</summary>
public readonly struct UrlPatternInput : IUnionValue, IEquatable<UrlPatternInput>
{
    private readonly object? _value;

    private UrlPatternInput(object value) => _value = value;

    /// <summary>Gets the value: a <see cref="string"/> or a <see cref="UrlPatternInit"/> (an empty <see cref="UrlPatternInit"/> for the default value).</summary>
    [NotInIdl]
    public object Value => _value ?? UrlPatternInit.Empty;

    /// <summary>Gets the URL or pattern string, or null.</summary>
    [NotInIdl]
    public string? StringValue => _value as string;

    /// <summary>Gets the components, or null if the value is a string.</summary>
    [NotInIdl]
    public UrlPatternInit? Init => _value is null ? UrlPatternInit.Empty : _value as UrlPatternInit;

    /// <summary>Converts a string to an input.</summary>
    [NotInIdl]
    public static implicit operator UrlPatternInput(string value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Converts the components of a URL pattern to an input.</summary>
    [NotInIdl]
    public static implicit operator UrlPatternInput(UrlPatternInit value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates an input from a URL or pattern string.</summary>
    [NotInIdl]
    public static UrlPatternInput FromString(string value) => value;

    /// <summary>Creates an input from the components of a URL pattern or of a URL.</summary>
    [NotInIdl]
    public static UrlPatternInput FromUrlPatternInit(UrlPatternInit value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(UrlPatternInput other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is UrlPatternInput other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value.GetHashCode();

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value.ToString();

    /// <summary>Returns whether the two inputs hold the same value.</summary>
    [NotInIdl]
    public static bool operator ==(UrlPatternInput left, UrlPatternInput right) => left.Equals(right);

    /// <summary>Returns whether the two inputs hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(UrlPatternInput left, UrlPatternInput right) => !left.Equals(right);
}

/// <summary>
/// The <c>(USVString or URLPatternInit or URLPattern)</c> union (https://urlpattern.spec.whatwg.org/#typedefdef-urlpatterncompatible):
/// a URL pattern given to another API (e.g. the <c>urlPattern</c> condition of a service worker router rule).
/// </summary>
public readonly struct UrlPatternCompatible : IUnionValue, IEquatable<UrlPatternCompatible>
{
    private readonly object? _value;

    private UrlPatternCompatible(object value) => _value = value;

    /// <summary>Gets the value: a <see cref="string"/>, a <see cref="UrlPatternInit"/> or a <see cref="UrlPattern"/> (an empty <see cref="UrlPatternInit"/> for the default value).</summary>
    [NotInIdl]
    public object Value => _value ?? UrlPatternInit.Empty;

    /// <summary>Converts a pattern string to the union.</summary>
    [NotInIdl]
    public static implicit operator UrlPatternCompatible(string value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Converts the components of a URL pattern to the union.</summary>
    [NotInIdl]
    public static implicit operator UrlPatternCompatible(UrlPatternInit value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Converts a URL pattern to the union.</summary>
    [NotInIdl]
    public static implicit operator UrlPatternCompatible(UrlPattern value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates the union from a pattern string.</summary>
    [NotInIdl]
    public static UrlPatternCompatible FromString(string value) => value;

    /// <summary>Creates the union from the components of a URL pattern.</summary>
    [NotInIdl]
    public static UrlPatternCompatible FromUrlPatternInit(UrlPatternInit value) => value;

    /// <summary>Creates the union from a URL pattern.</summary>
    [NotInIdl]
    public static UrlPatternCompatible FromUrlPattern(UrlPattern value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(UrlPatternCompatible other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is UrlPatternCompatible other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value.GetHashCode();

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value.ToString();

    /// <summary>Returns whether the two unions hold the same value.</summary>
    [NotInIdl]
    public static bool operator ==(UrlPatternCompatible left, UrlPatternCompatible right) => left.Equals(right);

    /// <summary>Returns whether the two unions hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(UrlPatternCompatible left, UrlPatternCompatible right) => !left.Equals(right);
}

/// <summary>The components of a URL pattern or of a URL (https://urlpattern.spec.whatwg.org/#dictdef-urlpatterninit). A null member is not present.</summary>
/// <seealso href="https://urlpattern.spec.whatwg.org/#dictdef-urlpatterninit"/>
[IdlInterface("URLPatternInit", "https://urlpattern.spec.whatwg.org/#dictdef-urlpatterninit")]
public sealed class UrlPatternInit
{
    internal static UrlPatternInit Empty { get; } = new();

    /// <summary>Returns a copy of the components whose base URL is <paramref name="baseUrl"/>.</summary>
    internal UrlPatternInit WithBaseUrl(string baseUrl) => new()
    {
        Protocol = Protocol,
        Username = Username,
        Password = Password,
        Hostname = Hostname,
        Port = Port,
        Pathname = Pathname,
        Search = Search,
        Hash = Hash,
        BaseUrl = baseUrl,
    };

    /// <summary>Gets the <c>protocol</c> pattern or value, or null when it is not present.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-protocol"/>
    [IdlMember("protocol", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-protocol")]
    public string? Protocol { get; init; }

    /// <summary>Gets the <c>username</c> pattern or value, or null when it is not present.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-username"/>
    [IdlMember("username", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-username")]
    public string? Username { get; init; }

    /// <summary>Gets the <c>password</c> pattern or value, or null when it is not present.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-password"/>
    [IdlMember("password", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-password")]
    public string? Password { get; init; }

    /// <summary>Gets the <c>hostname</c> pattern or value, or null when it is not present.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-hostname"/>
    [IdlMember("hostname", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-hostname")]
    public string? Hostname { get; init; }

    /// <summary>Gets the <c>port</c> pattern or value, or null when it is not present.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-port"/>
    [IdlMember("port", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-port")]
    public string? Port { get; init; }

    /// <summary>Gets the <c>pathname</c> pattern or value, or null when it is not present.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-pathname"/>
    [IdlMember("pathname", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-pathname")]
    public string? Pathname { get; init; }

    /// <summary>Gets the <c>search</c> pattern or value, or null when it is not present.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-search"/>
    [IdlMember("search", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-search")]
    public string? Search { get; init; }

    /// <summary>Gets the <c>hash</c> pattern or value, or null when it is not present.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-hash"/>
    [IdlMember("hash", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-hash")]
    public string? Hash { get; init; }

    /// <summary>
    /// Gets the base URL against which the relative components are resolved, or null when it is not present.
    /// </summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-baseurl"/>
    [IdlMember("baseURL", "https://urlpattern.spec.whatwg.org/#dom-urlpatterninit-baseurl")]
    public string? BaseUrl { get; init; }
}

/// <summary>https://urlpattern.spec.whatwg.org/#dictdef-urlpatternoptions</summary>
/// <seealso href="https://urlpattern.spec.whatwg.org/#dictdef-urlpatternoptions"/>
[IdlInterface("URLPatternOptions", "https://urlpattern.spec.whatwg.org/#dictdef-urlpatternoptions")]
public sealed class UrlPatternOptions
{
    /// <summary>Whether the pathname, search and hash are matched case-insensitively.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternoptions-ignorecase"/>
    [IdlMember("ignoreCase", "https://urlpattern.spec.whatwg.org/#dom-urlpatternoptions-ignorecase")]
    public bool IgnoreCase { get; init; }
}

/// <summary>The result of <see cref="UrlPattern.Exec(UrlPatternInput, string?)"/> (https://urlpattern.spec.whatwg.org/#dictdef-urlpatternresult).</summary>
/// <seealso href="https://urlpattern.spec.whatwg.org/#dictdef-urlpatternresult"/>
[IdlInterface("URLPatternResult", "https://urlpattern.spec.whatwg.org/#dictdef-urlpatternresult")]
public sealed class UrlPatternResult
{
    /// <summary>The inputs of the match: the URL or <see cref="UrlPatternInit"/>, followed by the base URL if any.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-inputs"/>
    [IdlMember("inputs", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-inputs")]
    public required IReadOnlyList<UrlPatternInput> Inputs { get; init; }

    /// <summary>Gets the match of the <c>protocol</c> component.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-protocol"/>
    [IdlMember("protocol", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-protocol")]
    public required UrlPatternComponentResult Protocol { get; init; }

    /// <summary>Gets the match of the <c>username</c> component.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-username"/>
    [IdlMember("username", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-username")]
    public required UrlPatternComponentResult Username { get; init; }

    /// <summary>Gets the match of the <c>password</c> component.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-password"/>
    [IdlMember("password", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-password")]
    public required UrlPatternComponentResult Password { get; init; }

    /// <summary>Gets the match of the <c>hostname</c> component.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-hostname"/>
    [IdlMember("hostname", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-hostname")]
    public required UrlPatternComponentResult Hostname { get; init; }

    /// <summary>Gets the match of the <c>port</c> component.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-port"/>
    [IdlMember("port", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-port")]
    public required UrlPatternComponentResult Port { get; init; }

    /// <summary>Gets the match of the <c>pathname</c> component.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-pathname"/>
    [IdlMember("pathname", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-pathname")]
    public required UrlPatternComponentResult Pathname { get; init; }

    /// <summary>Gets the match of the <c>search</c> component.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-search"/>
    [IdlMember("search", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-search")]
    public required UrlPatternComponentResult Search { get; init; }

    /// <summary>Gets the match of the <c>hash</c> component.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-hash"/>
    [IdlMember("hash", "https://urlpattern.spec.whatwg.org/#dom-urlpatternresult-hash")]
    public required UrlPatternComponentResult Hash { get; init; }
}

/// <summary>The match of a component (https://urlpattern.spec.whatwg.org/#dictdef-urlpatterncomponentresult).</summary>
/// <seealso href="https://urlpattern.spec.whatwg.org/#dictdef-urlpatterncomponentresult"/>
[IdlInterface("URLPatternComponentResult", "https://urlpattern.spec.whatwg.org/#dictdef-urlpatterncomponentresult")]
public sealed class UrlPatternComponentResult
{
    /// <summary>The value of the component that was matched.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterncomponentresult-input"/>
    [IdlMember("input", "https://urlpattern.spec.whatwg.org/#dom-urlpatterncomponentresult-input")]
    public required string Input { get; init; }

    /// <summary>The values of the groups by name (the unnamed groups are named "0", "1", ...). The value of an optional group that did not match is null.</summary>
    /// <seealso href="https://urlpattern.spec.whatwg.org/#dom-urlpatterncomponentresult-groups"/>
    [IdlMember("groups", "https://urlpattern.spec.whatwg.org/#dom-urlpatterncomponentresult-groups")]
    public required IReadOnlyDictionary<string, string?> Groups { get; init; }
}
