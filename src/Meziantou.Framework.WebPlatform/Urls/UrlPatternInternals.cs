using System.Buffers;
using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Urls;

/// <summary>A mutable URLPatternInit (https://urlpattern.spec.whatwg.org/#dictdef-urlpatterninit): a null member does not exist.</summary>
internal sealed class UrlPatternInitRecord
{
    public string? Protocol { get; set; }

    public string? Username { get; set; }

    public string? Password { get; set; }

    public string? Hostname { get; set; }

    public string? Port { get; set; }

    public string? Pathname { get; set; }

    public string? Search { get; set; }

    public string? Hash { get; set; }

    public string? BaseUrl { get; set; }

    public static UrlPatternInitRecord From(UrlPatternInit init) => new()
    {
        Protocol = ToScalarValueString(init.Protocol),
        Username = ToScalarValueString(init.Username),
        Password = ToScalarValueString(init.Password),
        Hostname = ToScalarValueString(init.Hostname),
        Port = ToScalarValueString(init.Port),
        Pathname = ToScalarValueString(init.Pathname),
        Search = ToScalarValueString(init.Search),
        Hash = ToScalarValueString(init.Hash),
        BaseUrl = ToScalarValueString(init.BaseUrl),
    };

    private static string? ToScalarValueString(string? value) => value is null ? null : InfraString.ToScalarValueString(value);

    public string? this[UrlPatternComponentName name]
    {
        get => name switch
        {
            UrlPatternComponentName.Protocol => Protocol,
            UrlPatternComponentName.Username => Username,
            UrlPatternComponentName.Password => Password,
            UrlPatternComponentName.Hostname => Hostname,
            UrlPatternComponentName.Port => Port,
            UrlPatternComponentName.Pathname => Pathname,
            UrlPatternComponentName.Search => Search,
            _ => Hash,
        };
        set
        {
            switch (name)
            {
                case UrlPatternComponentName.Protocol:
                    Protocol = value;
                    break;
                case UrlPatternComponentName.Username:
                    Username = value;
                    break;
                case UrlPatternComponentName.Password:
                    Password = value;
                    break;
                case UrlPatternComponentName.Hostname:
                    Hostname = value;
                    break;
                case UrlPatternComponentName.Port:
                    Port = value;
                    break;
                case UrlPatternComponentName.Pathname:
                    Pathname = value;
                    break;
                case UrlPatternComponentName.Search:
                    Search = value;
                    break;
                default:
                    Hash = value;
                    break;
            }
        }
    }
}

internal enum UrlPatternComponentName
{
    Protocol,
    Username,
    Password,
    Hostname,
    Port,
    Pathname,
    Search,
    Hash,
}

/// <summary>The values of the components of a URL, or of a URLPatternInit, to match against a <see cref="UrlPattern"/>.</summary>
internal readonly record struct UrlPatternMatchInput(string Protocol, string Username, string Password, string Hostname, string Port, string Pathname, string Search, string Hash)
{
    public static UrlPatternMatchInput FromUrl(UrlRecord url) =>
        new(url.Scheme, url.Username, url.Password, url.Host?.Serialized ?? "", url.Port < 0 ? "" : url.Port.ToString(CultureInfo.InvariantCulture), url.SerializePath(), url.Query ?? "", url.Fragment ?? "");
}

/// <summary>https://urlpattern.spec.whatwg.org/#component</summary>
/// <remarks>
/// Most components of real patterns are a lone wildcard (<c>^(.*)$</c>) or a fixed text: they are matched with string
/// comparisons instead of their regular expression, which is still compiled for <see cref="Generate"/> and
/// <see cref="MatchesSpecialScheme"/>.
/// The other components first match the input with the non-backtracking engine of .NET, in linear time, when their regular
/// expression has no construct that needs backtracking (a regexp group with a lookaround or a backreference) and the input has
/// no surrogate (the inputs are URLs, which are ASCII): the regular expression of the specification backtracks polynomially, or
/// exponentially for a repeated group with a prefix or a suffix, on an input that does not match (e.g. "/:a-:b-:c" or
/// "/tags{-:tag}+"). This engine only rejects the inputs: the backtracking regular expression confirms the other ones (an
/// input that matches is usually found quickly) and gives their groups. In the backtracking regular expression, a repeated
/// segment wildcard whose separator can occur inside a segment is written without nested quantifiers, so that it tries each
/// end of the group once, in the order of the specification (e.g. "/tags{-:tag}+-b*" on a URL that matches). A match that
/// takes more than <see cref="MatchTimeout"/> throws a <see cref="RegexMatchTimeoutException"/>, and the URL pattern does not match the input.
/// </remarks>
internal sealed class UrlPatternComponent
{
    // The regular expression of a component that matches anything: "*", "(.*)", ":name(.*)" or "**"
    private const string AnyRegularExpression = "^(" + UrlPatternParser.FullWildcardRegexpValue + ")$";

    // The time a match of the backtracking regular expression can take: once it is spent, the URL pattern does not match the input
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    // The code points that "." does not match without the s flag (LF, CR, LINE SEPARATOR and PARAGRAPH SEPARATOR, https://tc39.es/ecma262/#sec-compiletocharset)
    private static readonly SearchValues<char> LineTerminators = SearchValues.Create(['\n', '\r', (char)0x2028, (char)0x2029]);

    private readonly ComponentMatchKind _matchKind;
    private readonly string? _literal;
    private readonly string _regularExpressionString;

    // Created when the component matches an input for the first time: most patterns are created to match a few URLs at most
    private Regex? _nonBacktrackingRegularExpression;
    private bool _nonBacktrackingRegularExpressionCreated;

    private UrlPatternComponent(ComponentMatchKind matchKind, string? literal, string regularExpressionString)
    {
        _matchKind = matchKind;
        _literal = literal;
        _regularExpressionString = regularExpressionString;
    }

    /// <summary>How a component decides whether an input matches.</summary>
    private enum ComponentMatchKind
    {
        /// <summary>Only the regular expression can tell.</summary>
        RegularExpression,

        /// <summary>The regular expression is <c>^(.*)$</c>: it matches any input without a line terminator, and its group captures the whole input.</summary>
        AnyWithoutLineTerminator,

        /// <summary>The regular expression matches one string only, compared ordinally. It has no group.</summary>
        Literal,
    }

    public required string PatternString { get; init; }

    public required Regex RegularExpression { get; init; }

    public required string[] GroupNameList { get; init; }

    public required List<UrlPatternPart> Parts { get; init; }

    public required Func<string, string> EncodingCallback { get; init; }

    public required bool HasRegExpGroups { get; init; }

    public required UrlPatternCompileOptions Options { get; init; }

    /// <summary>https://urlpattern.spec.whatwg.org/#compile-a-component</summary>
    public static UrlPatternComponent Compile(string input, Func<string, string> encodingCallback, UrlPatternCompileOptions options)
    {
        var partList = UrlPatternParser.ParsePatternString(input, options, encodingCallback);
        var (regularExpressionString, nameList) = UrlPatternParser.GenerateRegularExpressionAndNameList(partList, options);
        var (backtrackingRegularExpressionString, _) = UrlPatternParser.GenerateRegularExpressionAndNameList(partList, options, forBacktrackingEngine: true);
        var regularExpression = EcmaScriptRegex.Create(backtrackingRegularExpressionString, options.IgnoreCase, MatchTimeout, preferNonBacktracking: false)
            ?? throw new TypeErrorException($"Invalid URL pattern '{input}': the regular expression is not valid");

        var (matchKind, literal) = GetMatchKind(regularExpressionString, partList, options);
        return new UrlPatternComponent(matchKind, literal, regularExpressionString)
        {
            PatternString = UrlPatternParser.GeneratePatternString(partList, options),
            RegularExpression = regularExpression,
            GroupNameList = [.. nameList],
            Parts = partList,
            EncodingCallback = encodingCallback,
            HasRegExpGroups = partList.Exists(part => part.Type == UrlPatternPartType.Regexp),
            Options = options,
        };
    }

    /// <summary>Recognizes the components whose regular expression can be replaced with a string comparison.</summary>
    private static (ComponentMatchKind MatchKind, string? Literal) GetMatchKind(string regularExpressionString, List<UrlPatternPart> partList, UrlPatternCompileOptions options)
    {
        // "." is translated to a class of code points that excludes only the line terminators, which have no other case, and
        // "^" and "$" are the bounds of the input (no m flag): the regular expression matches any input without a line terminator
        if (regularExpressionString == AnyRegularExpression)
            return (ComponentMatchKind.AnyWithoutLineTerminator, null);

        // Each fixed-text part without modifier is escaped as is between "^" and "$", so the regular expression matches only their concatenation
        var literal = new StringBuilder();
        foreach (var part in partList)
        {
            if (part.Type != UrlPatternPartType.FixedText || part.Modifier != UrlPatternPartModifier.None)
                return (ComponentMatchKind.RegularExpression, null);

            literal.Append(part.Value);
        }

        // Ignoring the case, a non-empty literal matches other strings, but the empty string still matches only itself
        if (options.IgnoreCase && literal.Length > 0)
            return (ComponentMatchKind.RegularExpression, null);

        return (ComponentMatchKind.Literal, literal.ToString());
    }

    /// <summary>Gets whether <see cref="CanMatch"/> decides without running the regular expression.</summary>
    public bool IsTrivial => _matchKind is not ComponentMatchKind.RegularExpression;

    /// <summary>Gets whether the input can match the component, without running the regular expression.</summary>
    /// <returns>
    /// <see langword="false"/> if the input does not match; <see langword="true"/> if it matches, or if only
    /// <see cref="ConfirmMatch"/> or <see cref="TryMatch"/> can tell.
    /// </returns>
    public bool CanMatch(string input)
    {
        return _matchKind switch
        {
            ComponentMatchKind.AnyWithoutLineTerminator => !input.AsSpan().ContainsAny(LineTerminators),
            ComponentMatchKind.Literal => string.Equals(input, _literal, StringComparison.Ordinal),
            _ => true,
        };
    }

    /// <summary>Gets whether an input that <see cref="CanMatch"/> accepted matches the component.</summary>
    /// <exception cref="RegexMatchTimeoutException">The backtracking regular expression takes more than <see cref="MatchTimeout"/>.</exception>
    public bool ConfirmMatch(string input) => _matchKind is not ComponentMatchKind.RegularExpression || IsRegularExpressionMatch(input);

    /// <summary>Gets whether the input matches the component.</summary>
    /// <exception cref="RegexMatchTimeoutException">The backtracking regular expression takes more than <see cref="MatchTimeout"/>.</exception>
    public bool IsMatch(string input) => CanMatch(input) && ConfirmMatch(input);

    /// <summary>Matches an input that <see cref="CanMatch"/> accepted.</summary>
    /// <param name="input">The component value.</param>
    /// <param name="execResult">The match of the regular expression, or <see langword="null"/> when the component is trivial.</param>
    /// <returns><see langword="true"/> if the input matches; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="RegexMatchTimeoutException">The backtracking regular expression takes more than <see cref="MatchTimeout"/>.</exception>
    public bool TryMatch(string input, out Match? execResult)
    {
        execResult = null;
        if (IsTrivial)
            return true;

        if (IsRejectedInLinearTime(input))
            return false;

        execResult = RegularExpression.Match(input);
        return execResult.Success;
    }

    private bool IsRegularExpressionMatch(string input) => !IsRejectedInLinearTime(input) && RegularExpression.IsMatch(input);

    /// <summary>Gets whether the non-backtracking regular expression tells that the input does not match.</summary>
    private bool IsRejectedInLinearTime(string input) => GetNonBacktrackingRegularExpression(input) is { } nonBacktrackingRegularExpression && !nonBacktrackingRegularExpression.IsMatch(input);

    /// <summary>Gets the regular expression that tells in linear time whether the input matches, or null if the pattern or the input needs backtracking.</summary>
    private Regex? GetNonBacktrackingRegularExpression(string input)
    {
        if (input.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
            return null;

        if (!Volatile.Read(ref _nonBacktrackingRegularExpressionCreated))
        {
            _nonBacktrackingRegularExpression = EcmaScriptRegex.CreateNonBacktrackingForInputWithoutSurrogates(_regularExpressionString, Options.IgnoreCase);
            Volatile.Write(ref _nonBacktrackingRegularExpressionCreated, value: true);
        }

        return _nonBacktrackingRegularExpression;
    }

    public string Generate(IReadOnlyDictionary<string, string> groups)
    {
        var result = new StringBuilder();
        var generatedGroups = new List<string>(GroupNameList.Length);
        foreach (var part in Parts)
        {
            if (part.Modifier != UrlPatternPartModifier.None)
                throw new TypeErrorException("URLPattern.generate() does not support modifiers");

            switch (part.Type)
            {
                case UrlPatternPartType.FixedText:
                    result.Append(part.Value);
                    break;

                case UrlPatternPartType.SegmentWildcard when part.Name.Length > 0:
                    if (!groups.TryGetValue(part.Name, out var groupValue))
                        throw new TypeErrorException($"The group '{part.Name}' is required");

                    var encodedGroupValue = EncodingCallback(groupValue);
                    result.Append(part.Prefix).Append(encodedGroupValue).Append(part.Suffix);
                    generatedGroups.Add(encodedGroupValue);
                    break;

                default:
                    throw new TypeErrorException("URLPattern.generate() does not support wildcards or regular expressions");
            }
        }

        var generatedValue = result.ToString();
        Match match;
        try
        {
            match = RegularExpression.Match(generatedValue);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new TypeErrorException("The generated value does not match the URLPattern component", ex);
        }

        if (!match.Success || generatedGroups.Count != GroupNameList.Length)
            throw new TypeErrorException("The generated value does not match the URLPattern component");

        for (var index = 0; index < generatedGroups.Count; index++)
        {
            if (!match.Groups[index + 1].Success || match.Groups[index + 1].Value != generatedGroups[index])
                throw new TypeErrorException("The generated value does not match the URLPattern component");
        }

        return generatedValue;
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#protocol-component-matches-a-special-scheme</summary>
    /// <remarks>
    /// Without regexp groups, the parts are matched one at a time: the regular expression of the component backtracks through
    /// every way to split the scheme between its groups before it fails, which is polynomial in the number of adjacent groups
    /// that can be empty (e.g. "*:a*:b*:c*x"), while the code units of the scheme that the parts can reach are a few bits. The
    /// regular expression of a part has no lookaround that crosses its bounds on the schemes (which are ASCII), so the parts
    /// match the scheme when the regular expression of the component matches it. The regexp groups are regular expressions
    /// that can refer to the other groups (backreferences), so they are matched with the regular expression of the component: a
    /// scheme whose match takes more than <see cref="MatchTimeout"/> does not match.
    /// </remarks>
    public bool MatchesSpecialScheme()
    {
        ReadOnlySpan<string> schemes = ["ftp", "file", "http", "https", "ws", "wss"];
        if (HasRegExpGroups)
        {
            foreach (var scheme in schemes)
            {
                try
                {
                    if (RegularExpression.IsMatch(scheme))
                        return true;
                }
                catch (RegexMatchTimeoutException)
                {
                    // As when matching an input, a scheme whose match takes too long does not match
                }
            }

            return false;
        }

        // Bit i of reachable[s] is set when the parts matched so far match the first i code units of schemes[s]
        Span<int> reachable = stackalloc int[schemes.Length];
        reachable.Fill(1);
        var partRegularExpressions = new Dictionary<string, Regex>(StringComparer.Ordinal);
        foreach (var part in Parts)
        {
            var (partRegularExpressionString, _) = UrlPatternParser.GenerateRegularExpressionAndNameList([part], Options);
            if (!partRegularExpressions.TryGetValue(partRegularExpressionString, out var partRegularExpression))
            {
                partRegularExpression = EcmaScriptRegex.Create(partRegularExpressionString, Options.IgnoreCase)
                    ?? throw new InvalidOperationException($"The regular expression '{partRegularExpressionString}' of a part is not valid");
                partRegularExpressions.Add(partRegularExpressionString, partRegularExpression);
            }

            var anyReachable = false;
            for (var index = 0; index < schemes.Length; index++)
            {
                var scheme = schemes[index];
                var next = 0;
                for (var start = 0; start <= scheme.Length; start++)
                {
                    if ((reachable[index] & (1 << start)) == 0)
                        continue;

                    for (var end = start; end <= scheme.Length; end++)
                    {
                        if ((next & (1 << end)) == 0 && partRegularExpression.IsMatch(scheme.AsSpan(start, end - start)))
                        {
                            next |= 1 << end;
                        }
                    }
                }

                reachable[index] = next;
                anyReachable |= next != 0;
            }

            if (!anyReachable)
                return false;
        }

        for (var index = 0; index < schemes.Length; index++)
        {
            if ((reachable[index] & (1 << schemes[index].Length)) != 0)
                return true;
        }

        return false;
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#create-a-component-match-result</summary>
    /// <param name="input">The component value.</param>
    /// <param name="execResult">The match of the regular expression, or <see langword="null"/> for a trivial component (see <see cref="TryMatch"/>).</param>
    public UrlPatternComponentResult CreateMatchResult(string input, Match? execResult)
    {
        var groups = new Dictionary<string, string?>(GroupNameList.Length, StringComparer.Ordinal);
        if (execResult is null)
        {
            // The group of "^(.*)$" captures the whole input, and a literal has no group
            if (_matchKind is ComponentMatchKind.AnyWithoutLineTerminator)
            {
                groups[GroupNameList[0]] = input;
            }

            return new UrlPatternComponentResult { Input = input, Groups = groups };
        }

        for (var index = 1; index <= GroupNameList.Length; index++)
        {
            var group = execResult.Groups[index];
            groups[GroupNameList[index - 1]] = group.Success ? group.Value : null;
        }

        return new UrlPatternComponentResult { Input = input, Groups = groups };
    }
}

/// <summary>The constructor string parser (https://urlpattern.spec.whatwg.org/#constructor-string-parsing).</summary>
internal sealed class UrlPatternConstructorStringParser
{
    private enum State
    {
        Init,
        Protocol,
        Authority,
        Username,
        Password,
        Hostname,
        Port,
        Pathname,
        Search,
        Hash,
        Done,
    }

    private readonly CodePointString _input;
    private readonly List<UrlPatternToken> _tokenList;
    private readonly UrlPatternInitRecord _result = new();
    private int _componentStart;
    private int _tokenIndex;
    private int _tokenIncrement = 1;
    private int _groupDepth;
    private int _hostnameIPv6BracketDepth;
    private bool _protocolMatchesSpecialSchemeFlag;
    private State _state = State.Init;

    private UrlPatternConstructorStringParser(string input)
    {
        _input = new CodePointString(input);
        _tokenList = UrlPatternParser.Tokenize(input, lenient: true);
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#parse-a-constructor-string</summary>
    public static UrlPatternInitRecord Parse(string input) => new UrlPatternConstructorStringParser(input).Parse();

    private UrlPatternInitRecord Parse()
    {
        while (_tokenIndex < _tokenList.Count)
        {
            _tokenIncrement = 1;
            if (_tokenList[_tokenIndex].Type == UrlPatternTokenType.End)
            {
                if (_state == State.Init)
                {
                    // A relative constructor string
                    Rewind();
                    if (IsHashPrefix())
                    {
                        ChangeState(State.Hash, 1);
                    }
                    else if (IsSearchPrefix())
                    {
                        ChangeState(State.Search, 1);
                    }
                    else
                    {
                        ChangeState(State.Pathname, 0);
                    }

                    _tokenIndex += _tokenIncrement;
                    continue;
                }

                if (_state == State.Authority)
                {
                    // No "@": there is no username or password
                    RewindAndSetState(State.Hostname);
                    _tokenIndex += _tokenIncrement;
                    continue;
                }

                ChangeState(State.Done, 0);
                break;
            }

            if (IsGroupOpen())
            {
                _groupDepth++;
                _tokenIndex += _tokenIncrement;
                continue;
            }

            if (_groupDepth > 0)
            {
                if (IsGroupClose())
                {
                    _groupDepth--;
                }
                else
                {
                    _tokenIndex += _tokenIncrement;
                    continue;
                }
            }

            switch (_state)
            {
                case State.Init:
                    if (IsProtocolSuffix())
                    {
                        RewindAndSetState(State.Protocol);
                    }

                    break;

                case State.Protocol:
                    if (IsProtocolSuffix())
                    {
                        ComputeProtocolMatchesSpecialSchemeFlag();
                        var nextState = State.Pathname;
                        var skip = 1;
                        if (NextIsAuthoritySlashes())
                        {
                            nextState = State.Authority;
                            skip = 3;
                        }
                        else if (_protocolMatchesSpecialSchemeFlag)
                        {
                            nextState = State.Authority;
                        }

                        ChangeState(nextState, skip);
                    }

                    break;

                case State.Authority:
                    if (IsIdentityTerminator())
                    {
                        RewindAndSetState(State.Username);
                    }
                    else if (IsPathnameStart() || IsSearchPrefix() || IsHashPrefix())
                    {
                        RewindAndSetState(State.Hostname);
                    }

                    break;

                case State.Username:
                    if (IsPasswordPrefix())
                    {
                        ChangeState(State.Password, 1);
                    }
                    else if (IsIdentityTerminator())
                    {
                        ChangeState(State.Hostname, 1);
                    }

                    break;

                case State.Password:
                    if (IsIdentityTerminator())
                    {
                        ChangeState(State.Hostname, 1);
                    }

                    break;

                case State.Hostname:
                    if (IsIPv6Open())
                    {
                        _hostnameIPv6BracketDepth++;
                    }
                    else if (IsIPv6Close())
                    {
                        _hostnameIPv6BracketDepth--;
                    }
                    else if (IsPortPrefix() && _hostnameIPv6BracketDepth == 0)
                    {
                        ChangeState(State.Port, 1);
                    }
                    else if (IsPathnameStart())
                    {
                        ChangeState(State.Pathname, 0);
                    }
                    else if (IsSearchPrefix())
                    {
                        ChangeState(State.Search, 1);
                    }
                    else if (IsHashPrefix())
                    {
                        ChangeState(State.Hash, 1);
                    }

                    break;

                case State.Port:
                    if (IsPathnameStart())
                    {
                        ChangeState(State.Pathname, 0);
                    }
                    else if (IsSearchPrefix())
                    {
                        ChangeState(State.Search, 1);
                    }
                    else if (IsHashPrefix())
                    {
                        ChangeState(State.Hash, 1);
                    }

                    break;

                case State.Pathname:
                    if (IsSearchPrefix())
                    {
                        ChangeState(State.Search, 1);
                    }
                    else if (IsHashPrefix())
                    {
                        ChangeState(State.Hash, 1);
                    }

                    break;

                case State.Search:
                    if (IsHashPrefix())
                    {
                        ChangeState(State.Hash, 1);
                    }

                    break;
            }

            _tokenIndex += _tokenIncrement;
        }

        // A hostname without port: the default port
        if (_result.Hostname is not null && _result.Port is null)
        {
            _result.Port = "";
        }

        return _result;
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#change-state</summary>
    private void ChangeState(State newState, int skip)
    {
        if (_state is not State.Init and not State.Authority and not State.Done)
        {
            _result[ToComponentName(_state)] = MakeComponentString();
        }

        if (_state != State.Init && newState != State.Done)
        {
            if (_state is State.Protocol or State.Authority or State.Username or State.Password
                && newState is State.Port or State.Pathname or State.Search or State.Hash
                && _result.Hostname is null)
            {
                _result.Hostname = "";
            }

            if (_state is State.Protocol or State.Authority or State.Username or State.Password or State.Hostname or State.Port
                && newState is State.Search or State.Hash
                && _result.Pathname is null)
            {
                _result.Pathname = _protocolMatchesSpecialSchemeFlag ? "/" : "";
            }

            if (_state is State.Protocol or State.Authority or State.Username or State.Password or State.Hostname or State.Port or State.Pathname
                && newState == State.Hash
                && _result.Search is null)
            {
                _result.Search = "";
            }
        }

        _state = newState;
        _tokenIndex += skip;
        _componentStart = _tokenIndex;
        _tokenIncrement = 0;
    }

    private static UrlPatternComponentName ToComponentName(State state) => state switch
    {
        State.Protocol => UrlPatternComponentName.Protocol,
        State.Username => UrlPatternComponentName.Username,
        State.Password => UrlPatternComponentName.Password,
        State.Hostname => UrlPatternComponentName.Hostname,
        State.Port => UrlPatternComponentName.Port,
        State.Pathname => UrlPatternComponentName.Pathname,
        State.Search => UrlPatternComponentName.Search,
        State.Hash => UrlPatternComponentName.Hash,
        _ => throw new InvalidOperationException("The state has no component"),
    };

    private void Rewind()
    {
        _tokenIndex = _componentStart;
        _tokenIncrement = 0;
    }

    private void RewindAndSetState(State state)
    {
        Rewind();
        _state = state;
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#get-a-safe-token</summary>
    private UrlPatternToken GetSafeToken(int index) => index < _tokenList.Count ? _tokenList[index] : _tokenList[^1];

    /// <summary>https://urlpattern.spec.whatwg.org/#is-a-non-special-pattern-char</summary>
    private bool IsNonSpecialPatternChar(int index, string value)
    {
        var token = GetSafeToken(index);
        if (token.Value != value)
            return false;

        return token.Type is UrlPatternTokenType.Char or UrlPatternTokenType.EscapedChar or UrlPatternTokenType.InvalidChar;
    }

    private bool IsProtocolSuffix() => IsNonSpecialPatternChar(_tokenIndex, ":");

    private bool NextIsAuthoritySlashes() => IsNonSpecialPatternChar(_tokenIndex + 1, "/") && IsNonSpecialPatternChar(_tokenIndex + 2, "/");

    private bool IsIdentityTerminator() => IsNonSpecialPatternChar(_tokenIndex, "@");

    private bool IsPasswordPrefix() => IsNonSpecialPatternChar(_tokenIndex, ":");

    private bool IsPortPrefix() => IsNonSpecialPatternChar(_tokenIndex, ":");

    private bool IsPathnameStart() => IsNonSpecialPatternChar(_tokenIndex, "/");

    /// <summary>https://urlpattern.spec.whatwg.org/#is-a-search-prefix</summary>
    private bool IsSearchPrefix()
    {
        if (IsNonSpecialPatternChar(_tokenIndex, "?"))
            return true;

        if (_tokenList[_tokenIndex].Value != "?")
            return false;

        var previousIndex = _tokenIndex - 1;
        if (previousIndex < 0)
            return true;

        var previousToken = GetSafeToken(previousIndex);
        return previousToken.Type is not (UrlPatternTokenType.Name or UrlPatternTokenType.Regexp or UrlPatternTokenType.Close or UrlPatternTokenType.Asterisk);
    }

    private bool IsHashPrefix() => IsNonSpecialPatternChar(_tokenIndex, "#");

    private bool IsGroupOpen() => _tokenList[_tokenIndex].Type == UrlPatternTokenType.Open;

    private bool IsGroupClose() => _tokenList[_tokenIndex].Type == UrlPatternTokenType.Close;

    private bool IsIPv6Open() => IsNonSpecialPatternChar(_tokenIndex, "[");

    private bool IsIPv6Close() => IsNonSpecialPatternChar(_tokenIndex, "]");

    /// <summary>https://urlpattern.spec.whatwg.org/#make-a-component-string</summary>
    private string MakeComponentString()
    {
        var token = _tokenList[_tokenIndex];
        var componentStartToken = GetSafeToken(_componentStart);
        var componentStartInputIndex = componentStartToken.Index;
        var endIndex = token.Index;
        return _input.Substring(componentStartInputIndex, endIndex - componentStartInputIndex);
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#compute-protocol-matches-a-special-scheme-flag</summary>
    private void ComputeProtocolMatchesSpecialSchemeFlag()
    {
        var protocolString = MakeComponentString();
        var protocolComponent = UrlPatternComponent.Compile(protocolString, UrlPatternCanonicalization.CanonicalizeProtocol, UrlPatternCompileOptions.Default);
        if (protocolComponent.MatchesSpecialScheme())
        {
            _protocolMatchesSpecialSchemeFlag = true;
        }
    }
}

/// <summary>The encoding callbacks (https://urlpattern.spec.whatwg.org/#canon-encoding-callbacks) and URLPatternInit processing.</summary>
internal static class UrlPatternCanonicalization
{
    /// <summary>https://urlpattern.spec.whatwg.org/#create-a-dummy-url</summary>
    private static UrlRecord CreateDummyUrl() => UrlParser.Parse("https://dummy.invalid/", baseUrl: null)!;

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-protocol</summary>
    public static string CanonicalizeProtocol(string value)
    {
        if (value.Length == 0)
            return value;

        var parseResult = UrlParser.Parse(value + "://dummy.invalid/", baseUrl: null) ?? throw new TypeErrorException($"Invalid protocol '{value}'");
        return parseResult.Scheme;
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-username</summary>
    public static string CanonicalizeUsername(string value)
    {
        if (value.Length == 0)
            return value;

        // https://url.spec.whatwg.org/#set-the-username
        return PercentEncoding.Utf8PercentEncode(value, PercentEncodeSet.Userinfo);
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-password</summary>
    public static string CanonicalizePassword(string value)
    {
        if (value.Length == 0)
            return value;

        // https://url.spec.whatwg.org/#set-the-password
        return PercentEncoding.Utf8PercentEncode(value, PercentEncodeSet.Userinfo);
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-hostname</summary>
    public static string CanonicalizeHostname(string value)
    {
        if (value.Length == 0)
            return value;

        var dummyUrl = CreateDummyUrl();
        if (!UrlParser.ParseWithStateOverride(value, dummyUrl, UrlParserState.Hostname))
            throw new TypeErrorException($"Invalid hostname '{value}'");

        return dummyUrl.Host?.Serialized ?? "";
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-an-ipv6-hostname</summary>
    public static string CanonicalizeIPv6Hostname(string value)
    {
        var result = new System.Text.StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c) && c is not '[' and not ']' and not ':')
                throw new TypeErrorException($"Invalid IPv6 hostname '{value}'");

            result.Append(char.ToLowerInvariant(c));
        }

        return result.ToString();
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-port</summary>
    public static string CanonicalizePort(string portValue) => CanonicalizePort(portValue, protocolValue: null);

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-port</summary>
    public static string CanonicalizePort(string portValue, string? protocolValue)
    {
        if (portValue.Length == 0)
            return portValue;

        var dummyUrl = CreateDummyUrl();
        dummyUrl.Scheme = protocolValue ?? "";
        if (!UrlParser.ParseWithStateOverride(portValue, dummyUrl, UrlParserState.Port))
            throw new TypeErrorException($"Invalid port '{portValue}'");

        return dummyUrl.Port < 0 ? "" : dummyUrl.Port.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-pathname</summary>
    public static string CanonicalizePathname(string value)
    {
        if (value.Length == 0)
            return value;

        var leadingSlash = value[0] == '/';
        var modifiedValue = (leadingSlash ? "" : "/-") + value;
        var dummyUrl = CreateDummyUrl();
        dummyUrl.Path.Clear();
        UrlParser.ParseWithStateOverride(modifiedValue, dummyUrl, UrlParserState.PathStart);
        var result = dummyUrl.SerializePath();
        if (!leadingSlash)
        {
            // A ".." segment may remove the "-" segment of the prefix (e.g. "a/../.." is "/"): the substring from 2 is empty
            result = result.Length > 2 ? result[2..] : "";
        }

        return result;
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-an-opaque-pathname</summary>
    public static string CanonicalizeOpaquePathname(string value)
    {
        if (value.Length == 0)
            return value;

        var dummyUrl = CreateDummyUrl();
        dummyUrl.OpaquePath = "";
        if (!UrlParser.ParseWithStateOverride(value, dummyUrl, UrlParserState.OpaquePath))
            throw new TypeErrorException($"Invalid pathname '{value}'");

        return dummyUrl.SerializePath();
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-search</summary>
    public static string CanonicalizeSearch(string value)
    {
        if (value.Length == 0)
            return value;

        var dummyUrl = CreateDummyUrl();
        dummyUrl.Query = "";
        UrlParser.ParseWithStateOverride(value, dummyUrl, UrlParserState.Query);
        return dummyUrl.Query ?? "";
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#canonicalize-a-hash</summary>
    public static string CanonicalizeHash(string value)
    {
        if (value.Length == 0)
            return value;

        var dummyUrl = CreateDummyUrl();
        dummyUrl.Fragment = "";
        UrlParser.ParseWithStateOverride(value, dummyUrl, UrlParserState.Fragment);
        return dummyUrl.Fragment ?? "";
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#process-a-urlpatterninit</summary>
    public static UrlPatternInitRecord ProcessInit(UrlPatternInitRecord init, bool isPattern, string? protocol, string? username, string? password, string? hostname, string? port, string? pathname, string? search, string? hash)
    {
        var result = new UrlPatternInitRecord
        {
            Protocol = protocol,
            Username = username,
            Password = password,
            Hostname = hostname,
            Port = port,
            Pathname = pathname,
            Search = search,
            Hash = hash,
        };

        UrlRecord? baseUrl = null;
        if (init.BaseUrl is not null)
        {
            baseUrl = UrlParser.Parse(init.BaseUrl, baseUrl: null) ?? throw new TypeErrorException($"Invalid base URL '{init.BaseUrl}'");
            if (init.Protocol is null)
            {
                result.Protocol = ProcessBaseUrlString(baseUrl.Scheme, isPattern);
            }

            if (!isPattern && init.Protocol is null && init.Hostname is null && init.Port is null && init.Username is null)
            {
                result.Username = ProcessBaseUrlString(baseUrl.Username, isPattern);
            }

            if (!isPattern && init.Protocol is null && init.Hostname is null && init.Port is null && init.Username is null && init.Password is null)
            {
                result.Password = ProcessBaseUrlString(baseUrl.Password, isPattern);
            }

            if (init.Protocol is null && init.Hostname is null)
            {
                result.Hostname = ProcessBaseUrlString(baseUrl.Host?.Serialized ?? "", isPattern);
            }

            if (init.Protocol is null && init.Hostname is null && init.Port is null)
            {
                result.Port = baseUrl.Port < 0 ? "" : baseUrl.Port.ToString(CultureInfo.InvariantCulture);
            }

            if (init.Protocol is null && init.Hostname is null && init.Port is null && init.Pathname is null)
            {
                result.Pathname = ProcessBaseUrlString(baseUrl.SerializePath(), isPattern);
            }

            if (init.Protocol is null && init.Hostname is null && init.Port is null && init.Pathname is null && init.Search is null)
            {
                result.Search = ProcessBaseUrlString(baseUrl.Query ?? "", isPattern);
            }

            if (init.Protocol is null && init.Hostname is null && init.Port is null && init.Pathname is null && init.Search is null && init.Hash is null)
            {
                result.Hash = ProcessBaseUrlString(baseUrl.Fragment ?? "", isPattern);
            }
        }

        if (init.Protocol is not null)
        {
            // https://urlpattern.spec.whatwg.org/#process-protocol-for-init
            var strippedValue = init.Protocol.EndsWith(':', StringComparison.Ordinal) ? init.Protocol[..^1] : init.Protocol;
            result.Protocol = isPattern ? strippedValue : CanonicalizeProtocol(strippedValue);
        }

        if (init.Username is not null)
        {
            result.Username = isPattern ? init.Username : CanonicalizeUsername(init.Username);
        }

        if (init.Password is not null)
        {
            result.Password = isPattern ? init.Password : CanonicalizePassword(init.Password);
        }

        if (init.Hostname is not null)
        {
            result.Hostname = isPattern ? init.Hostname : CanonicalizeHostname(init.Hostname);
        }

        var resultProtocolString = result.Protocol ?? "";
        if (init.Port is not null)
        {
            result.Port = isPattern ? init.Port : CanonicalizePort(init.Port, resultProtocolString);
        }

        if (init.Pathname is not null)
        {
            result.Pathname = init.Pathname;
            if (baseUrl is not null && !baseUrl.HasOpaquePath && !IsAbsolutePathname(result.Pathname, isPattern))
            {
                var baseUrlPath = ProcessBaseUrlString(baseUrl.SerializePath(), isPattern);
                var slashIndex = baseUrlPath.LastIndexOf('/', StringComparison.Ordinal);
                if (slashIndex >= 0)
                {
                    result.Pathname = baseUrlPath[..(slashIndex + 1)] + result.Pathname;
                }
            }

            // https://urlpattern.spec.whatwg.org/#process-pathname-for-init
            if (!isPattern)
            {
                result.Pathname = resultProtocolString.Length == 0 || UrlSchemes.IsSpecial(resultProtocolString)
                    ? CanonicalizePathname(result.Pathname)
                    : CanonicalizeOpaquePathname(result.Pathname);
            }
        }

        if (init.Search is not null)
        {
            // https://urlpattern.spec.whatwg.org/#process-search-for-init
            var strippedValue = init.Search.StartsWith('?', StringComparison.Ordinal) ? init.Search[1..] : init.Search;
            result.Search = isPattern ? strippedValue : CanonicalizeSearch(strippedValue);
        }

        if (init.Hash is not null)
        {
            // https://urlpattern.spec.whatwg.org/#process-hash-for-init
            var strippedValue = init.Hash.StartsWith('#', StringComparison.Ordinal) ? init.Hash[1..] : init.Hash;
            result.Hash = isPattern ? strippedValue : CanonicalizeHash(strippedValue);
        }

        return result;
    }

    /// <summary>https://urlpattern.spec.whatwg.org/#process-a-base-url-string</summary>
    private static string ProcessBaseUrlString(string input, bool isPattern) => isPattern ? UrlPatternParser.EscapePatternString(input) : input;

    /// <summary>https://urlpattern.spec.whatwg.org/#is-an-absolute-pathname</summary>
    private static bool IsAbsolutePathname(string input, bool isPattern)
    {
        if (input.Length == 0)
            return false;

        if (input[0] == '/')
            return true;

        if (!isPattern)
            return false;

        if (input.Length < 2)
            return false;

        return input[0] is '\\' or '{' && input[1] == '/';
    }
}
