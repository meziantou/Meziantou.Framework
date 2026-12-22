using System.Buffers;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.RobotsTxt;

/// <summary>
/// Represents a parsed <c>robots.txt</c> file.
/// </summary>
/// <remarks>
/// <para>
/// The parser is lenient: unknown directives and malformed lines are skipped rather than throwing,
/// matching the behaviour of most web crawlers. Each skipped line is recorded in
/// <see cref="ParseErrors"/> so callers can audit file quality.
/// </para>
/// <para>
/// Supported directives: <c>User-agent</c>, <c>Allow</c>, <c>Disallow</c>,
/// <c>Crawl-delay</c>, and <c>Sitemap</c>.
/// </para>
/// <para>
/// Path patterns in <c>Allow</c> and <c>Disallow</c> directives support Google's wildcard
/// extensions: <c>*</c> matches any sequence of characters, and a trailing <c>$</c>
/// anchors the pattern to the end of the path.
/// </para>
/// <para>
/// The content usually comes from a site that is not trusted, so the parser reads a limited number of characters
/// and keeps a limited number of errors. Use <see cref="RobotsParseOptions"/> to change the limits.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.RobotsTxt.Tests/RobotsFileTests.cs" ref:region="RobotsFile_Example" ref:dedent="true">
/// var robots = RobotsFile.Parse("""
///     User-agent: *
///     Disallow: /private/
///     Allow: /public/
///
///     Sitemap: https://example.com/sitemap.xml
///     """);
///
/// Assert.True(robots.IsAllowed("Googlebot", "/public/page"));
/// Assert.False(robots.IsAllowed("Googlebot", "/private/page"));
/// Assert.Equal(["https://example.com/sitemap.xml"], robots.Sitemaps);
///
/// // Invalid lines are reported instead of throwing
/// Assert.Empty(robots.ParseErrors);
/// </code>
/// </example>
public sealed class RobotsFile
{
    private const int InitialBufferLength = 4096;

    // Matches the paths that are equivalent to /robots.txt
    private static readonly RobotsRule RobotsTxtRule = new(RobotsRuleKind.Allow, "/robots.txt$");

    private readonly Dictionary<string, AgentGroups> _groupsByAgent;

    private RobotsFile(IReadOnlyList<RobotsGroup> groups, IReadOnlyList<string> sitemaps, IReadOnlyList<RobotsParseError> parseErrors, bool isTruncated)
    {
        Groups = groups;
        Sitemaps = sitemaps;
        ParseErrors = parseErrors;
        IsTruncated = isTruncated;
        _groupsByAgent = GetGroupsByAgent(groups);
    }

    /// <summary>Gets the groups of directives defined in the file, in the order they appear.</summary>
    public IReadOnlyList<RobotsGroup> Groups { get; }

    /// <summary>
    /// Gets the sitemap URLs declared by <c>Sitemap:</c> directives, in the order they appear.
    /// </summary>
    public IReadOnlyList<string> Sitemaps { get; }

    /// <summary>
    /// Gets the non-fatal parse errors encountered while reading the file.
    /// </summary>
    /// <remarks>
    /// The list is empty when the file is fully valid. Each entry records the 1-based
    /// <see cref="RobotsParseError.LineNumber"/>, the raw <see cref="RobotsParseError.Line"/> text,
    /// and the <see cref="RobotsParseError.Kind"/> of problem. The list holds the first
    /// <see cref="RobotsParseOptions.MaxParseErrors"/> errors of the file.
    /// </remarks>
    public IReadOnlyList<RobotsParseError> ParseErrors { get; }

    /// <summary>
    /// Gets a value indicating whether the content is longer than <see cref="RobotsParseOptions.MaxContentLength"/>,
    /// so the end of the file was ignored.
    /// </summary>
    public bool IsTruncated { get; }

    /// <summary>Parses a <c>robots.txt</c> file from a string.</summary>
    /// <param name="content">The full text content of the <c>robots.txt</c> file.</param>
    public static RobotsFile Parse(string content) => Parse(content, options: null);

    /// <summary>Parses a <c>robots.txt</c> file from a string.</summary>
    /// <param name="content">The full text content of the <c>robots.txt</c> file.</param>
    /// <param name="options">The limits of the parser, or <see langword="null"/> to use the default ones.</param>
    public static RobotsFile Parse(string content, RobotsParseOptions? options)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Parse(content.AsSpan(), options);
    }

    /// <summary>Parses a <c>robots.txt</c> file from a <see cref="ReadOnlySpan{T}"/> of characters.</summary>
    /// <param name="content">The full text content of the <c>robots.txt</c> file.</param>
    public static RobotsFile Parse(ReadOnlySpan<char> content) => Parse(content, options: null);

    /// <summary>Parses a <c>robots.txt</c> file from a <see cref="ReadOnlySpan{T}"/> of characters.</summary>
    /// <param name="content">The full text content of the <c>robots.txt</c> file.</param>
    /// <param name="options">The limits of the parser, or <see langword="null"/> to use the default ones.</param>
    public static RobotsFile Parse(ReadOnlySpan<char> content, RobotsParseOptions? options)
    {
        options ??= RobotsParseOptions.Default;

        var isTruncated = content.Length > options.MaxContentLength;
        if (isTruncated)
            content = TruncateToCompleteLines(content, options.MaxContentLength);

        var parser = new Parser(options.MaxParseErrors);
        parser.Feed(content);
        return parser.Build(isTruncated);
    }

    // The start of a rule has another meaning than the rule ("Disallow: /" instead of "Disallow: /private"), so the line that
    // crosses the limit is ignored as a whole.
    private static ReadOnlySpan<char> TruncateToCompleteLines(ReadOnlySpan<char> content, int maxLength)
    {
        if (content[maxLength] is '\r' or '\n')
            return content[..maxLength];

        return content[..(content[..maxLength].LastIndexOfAny('\r', '\n') + 1)];
    }

    /// <summary>
    /// Asynchronously parses a <c>robots.txt</c> file from a <see cref="Stream"/>.
    /// </summary>
    /// <remarks>The reading stops after <see cref="RobotsParseOptions.MaxContentLength"/> characters, so the end of a longer file is not read.</remarks>
    /// <param name="stream">The stream to read from.</param>
    /// <param name="encoding">
    /// The text encoding to use. Defaults to <see cref="Encoding.UTF8"/> when <see langword="null"/>.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    public static Task<RobotsFile> ParseAsync(Stream stream, Encoding? encoding = null, CancellationToken cancellationToken = default)
        => ParseAsync(stream, encoding, options: null, cancellationToken);

    /// <summary>
    /// Asynchronously parses a <c>robots.txt</c> file from a <see cref="Stream"/>.
    /// </summary>
    /// <remarks>The reading stops after <see cref="RobotsParseOptions.MaxContentLength"/> characters, so the end of a longer file is not read.</remarks>
    /// <param name="stream">The stream to read from.</param>
    /// <param name="encoding">
    /// The text encoding to use. Defaults to <see cref="Encoding.UTF8"/> when <see langword="null"/>.
    /// </param>
    /// <param name="options">The limits of the parser, or <see langword="null"/> to use the default ones.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    public static async Task<RobotsFile> ParseAsync(Stream stream, Encoding? encoding, RobotsParseOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, encoding ?? Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return await ParseAsync(reader, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously parses a <c>robots.txt</c> file from a <see cref="TextReader"/>.</summary>
    /// <remarks>The reading stops after <see cref="RobotsParseOptions.MaxContentLength"/> characters, so the end of a longer file is not read.</remarks>
    /// <param name="reader">The text reader to read from.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    public static Task<RobotsFile> ParseAsync(TextReader reader, CancellationToken cancellationToken = default)
        => ParseAsync(reader, options: null, cancellationToken);

    /// <summary>Asynchronously parses a <c>robots.txt</c> file from a <see cref="TextReader"/>.</summary>
    /// <remarks>The reading stops after <see cref="RobotsParseOptions.MaxContentLength"/> characters, so the end of a longer file is not read.</remarks>
    /// <param name="reader">The text reader to read from.</param>
    /// <param name="options">The limits of the parser, or <see langword="null"/> to use the default ones.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    public static async Task<RobotsFile> ParseAsync(TextReader reader, RobotsParseOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        options ??= RobotsParseOptions.Default;

        // One character after the limit tells that the content is truncated, and whether the last line is complete
        var maxLength = (int)Math.Min(options.MaxContentLength + 1L, Array.MaxLength);
        var buffer = ArrayPool<char>.Shared.Rent(Math.Min(maxLength, InitialBufferLength));
        try
        {
            var length = 0;
            while (length < maxLength)
            {
                if (length == buffer.Length)
                {
                    var newBuffer = ArrayPool<char>.Shared.Rent((int)Math.Min(buffer.Length * 2L, maxLength));
                    buffer.AsSpan(0, length).CopyTo(newBuffer);
                    ArrayPool<char>.Shared.Return(buffer);
                    buffer = newBuffer;
                }

                var count = Math.Min(buffer.Length, maxLength) - length;
                var read = await reader.ReadAsync(buffer.AsMemory(length, count), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                length += read;
            }

            return Parse(buffer.AsSpan(0, length), options);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Returns the <see cref="RobotsGroup"/> that best matches the given <paramref name="userAgent"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An exact (case-insensitive) match takes precedence over a catch-all (<c>*</c>) group.
    /// Returns <see langword="null"/> when no group matches.
    /// </para>
    /// <para>
    /// When several groups declare the selected user-agent token, their rules are merged into a
    /// single group, as required by RFC 9309 section 2.2.1. The merged group is not one of the
    /// instances in <see cref="Groups"/>: it lists the union of the declared tokens, the rules of
    /// every contributing group in file order, and the first <c>Crawl-delay</c> that was specified.
    /// When exactly one group matches, that instance is returned as-is. The merged group is created once:
    /// the next calls for the same agent return the same instance.
    /// </para>
    /// </remarks>
    public RobotsGroup? GetGroup(string userAgent)
    {
        ArgumentNullException.ThrowIfNull(userAgent);

        // An exact product token match wins over the catch-all, so look for one first and only
        // fall back to '*' when no group names the agent.
        if (_groupsByAgent.TryGetValue(userAgent, out var groups) || _groupsByAgent.TryGetValue("*", out groups))
            return groups.GetGroup();

        return null;
    }

    private static Dictionary<string, AgentGroups> GetGroupsByAgent(IReadOnlyList<RobotsGroup> groups)
    {
        var result = new Dictionary<string, AgentGroups>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            foreach (var agent in group.UserAgents)
            {
                ref var agentGroups = ref CollectionsMarshal.GetValueRefOrAddDefault(result, agent, out _);
                agentGroups ??= new AgentGroups();
                agentGroups.Add(group);
            }
        }

        // The agents that are named by the same groups share them, so these groups are merged and kept only once
        var sharedGroups = new HashSet<AgentGroups>();
        foreach (var (agent, agentGroups) in result)
        {
            if (agentGroups.Count > 1 && !sharedGroups.Add(agentGroups) && sharedGroups.TryGetValue(agentGroups, out var shared))
                result[agent] = shared;
        }

        return result;
    }

    /// <summary>
    /// Determines whether the given <paramref name="userAgent"/> is allowed to access <paramref name="path"/>.
    /// </summary>
    /// <remarks>
    /// When no group matches the user-agent, access is allowed by default. <c>/robots.txt</c> is always allowed,
    /// as required by RFC 9309 section 2.2.2.
    /// </remarks>
    /// <param name="userAgent">The name of the crawling agent (e.g. <c>"Googlebot"</c>).</param>
    /// <param name="path">The URL path (and optional query string) to check.</param>
    public bool IsAllowed(string userAgent, string path)
    {
        ArgumentNullException.ThrowIfNull(userAgent);
        ArgumentNullException.ThrowIfNull(path);

        var group = GetGroup(userAgent);
        return group is null || group.IsAllowed(path) || RobotsTxtRule.Matches(path);
    }

    /// <summary>
    /// Determines whether the given <paramref name="userAgent"/> is allowed to access the URL represented by <paramref name="uri"/>.
    /// </summary>
    /// <remarks>
    /// Only the path and query components of <paramref name="uri"/> are evaluated against the rules.
    /// When no group matches the user-agent, access is allowed by default. <c>/robots.txt</c> is always allowed,
    /// as required by RFC 9309 section 2.2.2.
    /// </remarks>
    public bool IsAllowed(string userAgent, Uri uri)
    {
        ArgumentNullException.ThrowIfNull(userAgent);
        ArgumentNullException.ThrowIfNull(uri);

        return IsAllowed(userAgent, uri.IsAbsoluteUri ? uri.PathAndQuery : RemoveFragment(uri.OriginalString));

        // A relative Uri does not parse its components
        static string RemoveFragment(string value)
        {
            var index = value.IndexOf('#', StringComparison.Ordinal);
            return index < 0 ? value : value[..index];
        }
    }

    /// <summary>
    /// Returns the crawl delay for the given <paramref name="userAgent"/>,
    /// or <see langword="null"/> when none is specified.
    /// </summary>
    public TimeSpan? GetCrawlDelay(string userAgent)
    {
        ArgumentNullException.ThrowIfNull(userAgent);
        return GetGroup(userAgent)?.CrawlDelay;
    }

    /// <summary>The groups that name an agent, in file order. Two instances with the same groups are equal.</summary>
    private sealed class AgentGroups : IEquatable<AgentGroups>
    {
        private readonly List<RobotsGroup> _groups = [];
        private RobotsGroup? _mergedGroup;

        public int Count => _groups.Count;

        public void Add(RobotsGroup group)
        {
            // The groups are added in file order, so a group that names the agent several times is the last one
            if (_groups.Count == 0 || _groups[^1] != group)
                _groups.Add(group);
        }

        public RobotsGroup GetGroup()
        {
            // No duplicates: hand back the parsed instance without merging anything.
            if (_groups.Count == 1)
                return _groups[0];

            // Concurrent calls can merge the groups several times, but all of them return the same instance
            return _mergedGroup ?? Interlocked.CompareExchange(ref _mergedGroup, Merge(), comparand: null) ?? _mergedGroup;
        }

        public bool Equals([NotNullWhen(true)] AgentGroups? other) => other is not null && _groups.SequenceEqual(other._groups);

        public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as AgentGroups);

        public override int GetHashCode()
        {
            var hashCode = new HashCode();
            foreach (var group in _groups)
            {
                hashCode.Add(group);
            }

            return hashCode.ToHashCode();
        }

        private RobotsGroup Merge()
        {
            var agents = new OrderedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var rules = new List<RobotsRule>();
            TimeSpan? crawlDelay = null;

            foreach (var group in _groups)
            {
                foreach (var agent in group.UserAgents)
                {
                    agents.TryAdd(agent, value: true);
                }

                rules.AddRange(group.Rules);
                crawlDelay ??= group.CrawlDelay;
            }

            return new RobotsGroup([.. agents.Keys], rules, crawlDelay);
        }
    }

    // -------------------------------------------------------------------------
    // Internal line-by-line parser
    // -------------------------------------------------------------------------

    [StructLayout(LayoutKind.Auto)]
    private struct Parser(int maxErrors)
    {
        // State for the group currently being accumulated.
        private List<string>? _currentAgents;
        private List<RobotsRule>? _currentRules;
        private TimeSpan? _currentCrawlDelay;

        // Whether the current group has moved past its User-agent lines into its body. Crawl-delay
        // is part of the body but is not stored in _currentRules, so the count of rules alone
        // cannot tell a continued group from a new one.
        private bool _currentGroupHasBody;

        // Completed data.
        private List<RobotsGroup>? _groups;
        private List<string>? _sitemaps;
        private List<RobotsParseError>? _errors;

        // Line counter (1-based).
        private int _lineNumber;

        public void Feed(ReadOnlySpan<char> content)
        {
            // RFC 9309 ends a line at CR, LF or CRLF only, so the other Unicode line breaks stay
            // part of the value they appear in.
            foreach (ReadOnlySpan<char> line in content.SplitLines(LineBreakMode.Standard))
            {
                FeedLine(line);
            }
        }

        private void FeedLine(ReadOnlySpan<char> rawLine)
        {
            _lineNumber++;

            var line = rawLine;

            // A UTF-8 BOM that was decoded rather than consumed shows up as U+FEFF at the very
            // start of the file. It is a format character, not whitespace, so Trim() leaves it
            // glued to the first directive and the whole file parses as unknown directives.
            // Only the first character of the first line can be a BOM; U+FEFF anywhere else is
            // a zero-width no-break space and is left alone.
            if (_lineNumber == 1 && !line.IsEmpty && line[0] == '\uFEFF')
                line = line[1..];

            // Strip inline comments and trim whitespace.
            var trimmed = StripComment(line).Trim();

            // RFC 9309 section 2.2 allows blank lines and comments anywhere in a group, so they do not end it.
            if (trimmed.IsEmpty)
                return;

            // Split "directive: value"
            var colon = trimmed.IndexOf(':');
            if (colon < 0)
            {
                AddError(rawLine, RobotsParseErrorKind.MalformedLine);
                return;
            }

            var directive = trimmed[..colon].Trim();
            var value = trimmed[(colon + 1)..].Trim();

            if (directive.Equals("User-agent", StringComparison.OrdinalIgnoreCase))
            {
                // Consecutive User-agent lines share one group; a User-agent line that follows the
                // group's body starts a new one.
                if (_currentGroupHasBody)
                    FlushGroup();

                _currentAgents ??= [];
                _currentAgents.Add(value.ToString());
            }
            else if (directive.Equals("Allow", StringComparison.OrdinalIgnoreCase))
            {
                _currentGroupHasBody = true;
                _currentRules ??= [];
                _currentRules.Add(new RobotsRule(RobotsRuleKind.Allow, value.ToString()));
            }
            else if (directive.Equals("Disallow", StringComparison.OrdinalIgnoreCase))
            {
                _currentGroupHasBody = true;
                _currentRules ??= [];
                _currentRules.Add(new RobotsRule(RobotsRuleKind.Disallow, value.ToString()));
            }
            else if (directive.Equals("Crawl-delay", StringComparison.OrdinalIgnoreCase))
            {
                // The line belongs to the group body whether or not its value parses, so grouping
                // does not depend on the validity of the delay.
                _currentGroupHasBody = true;

                if (TryParseCrawlDelay(value, out var crawlDelay))
                {
                    _currentCrawlDelay = crawlDelay;
                }
                else
                {
                    AddError(rawLine, RobotsParseErrorKind.InvalidCrawlDelay);
                }
            }
            else if (directive.Equals("Sitemap", StringComparison.OrdinalIgnoreCase))
            {
                _sitemaps ??= [];
                _sitemaps.Add(value.ToString());
            }
            else
            {
                AddError(rawLine, RobotsParseErrorKind.UnknownDirective);
            }
        }

        public RobotsFile Build(bool isTruncated)
        {
            FlushGroup();

            return new RobotsFile(
                (IReadOnlyList<RobotsGroup>?)_groups ?? [],
                (IReadOnlyList<string>?)_sitemaps ?? [],
                (IReadOnlyList<RobotsParseError>?)_errors ?? [],
                isTruncated);
        }

        private void AddError(ReadOnlySpan<char> rawLine, RobotsParseErrorKind kind)
        {
            _errors ??= [];
            if (_errors.Count < maxErrors)
                _errors.Add(new RobotsParseError(_lineNumber, rawLine.ToString(), kind));
        }

        private void FlushGroup()
        {
            if (_currentAgents is null or { Count: 0 })
            {
                ResetGroup();
                return;
            }

            _groups ??= [];
            _groups.Add(new RobotsGroup(
                _currentAgents,
                (IReadOnlyList<RobotsRule>?)_currentRules ?? [],
                _currentCrawlDelay));

            ResetGroup();
        }

        private void ResetGroup()
        {
            _currentAgents = null;
            _currentRules = null;
            _currentCrawlDelay = null;
            _currentGroupHasBody = false;
        }

        private static ReadOnlySpan<char> StripComment(ReadOnlySpan<char> line)
        {
            var hash = line.IndexOf('#');
            return hash < 0 ? line : line[..hash];
        }

        // TimeSpan.MaxValue is a little over 922_337_203_685.47 seconds. Rounded down to a whole
        // second it is still ~29_227 years, which is far beyond any meaningful crawl delay, and it
        // keeps TimeSpan.FromSeconds safely inside Int64 ticks.
        private const double MaxCrawlDelaySeconds = 922_337_203_685d;

        private static bool TryParseCrawlDelay(ReadOnlySpan<char> value, out TimeSpan crawlDelay)
        {
            // NumberStyles.Float rather than NumberStyles.Any: a duration has no thousands
            // separator, no currency symbol and no accounting parentheses, so "1,000" and "(5)"
            // are malformed rather than 1000 seconds and -5 seconds.
            // The upper bound also rejects NaN and infinity, which fail every comparison and would
            // otherwise make TimeSpan.FromSeconds throw out of this deliberately lenient parser.
            if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                && seconds >= 0
                && seconds <= MaxCrawlDelaySeconds)
            {
                crawlDelay = TimeSpan.FromSeconds(seconds);
                return true;
            }

            crawlDelay = default;
            return false;
        }
    }
}
