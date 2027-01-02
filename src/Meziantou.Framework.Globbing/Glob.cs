using Meziantou.Framework.Globbing.Internals;

using System.Buffers;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Globbing;

/// <summary>
///     Glob patterns specify sets of filenames with wildcard characters. Supported syntaxes:
///     <list type="table">
///         <listheader>
///             <term>Wildcard</term>
///             <description>Description</description>
///         </listheader>
///         <item>
///             <term>*</term>
///             <description>matches any number of characters including none, excluding directory separator</description>
///         </item>
///         <item>
///             <term>?</term>
///             <description>matches a single character</description>
///         </item>
///         <item>
///             <term>[abc]</term>
///             <description>matches one character in the brackets</description>
///         </item>
///         <item>
///             <term>[!abc]</term>
///             <description>matches any character not in the brackets. <see cref="GlobDialect.Git"/>, <see cref="GlobDialect.Posix"/> and <see cref="GlobDialect.PosixPath"/> also accept <c>[^abc]</c>.</description>
///         </item>
///         <item>
///             <term>[a-z]</term>
///             <description>matches one character from the range given in the brackets. With <c>GlobOptions.IgnoreCase</c>, a character matches when it, its lowercase form or its uppercase form is in the range.</description>
///         </item>
///         <item>
///             <term>[!a-z]</term>
///             <description>matches one character that is not from the range given in the brackets, using the same rule as <c>[a-z]</c> for <c>GlobOptions.IgnoreCase</c>.</description>
///         </item>
///         <item>
///             <term>[[:alpha:]]</term>
///             <description>matches one character of a POSIX character class. Only supported by <see cref="GlobDialect.Git"/>, <see cref="GlobDialect.Posix"/> and <see cref="GlobDialect.PosixPath"/>. The supported classes are <c>alnum</c>, <c>alpha</c>, <c>blank</c>, <c>cntrl</c>, <c>digit</c>, <c>graph</c>, <c>lower</c>, <c>print</c>, <c>punct</c>, <c>space</c>, <c>upper</c> and <c>xdigit</c>. With <c>GlobOptions.IgnoreCase</c>, <c>upper</c> and <c>lower</c> match a letter of either case.</description>
///         </item>
///         <item>
///             <term>[[=a=]] [[.a.]]</term>
///             <description>an equivalence class and a collating symbol, which both stand for the character they hold. Only supported by <see cref="GlobDialect.Posix"/> and <see cref="GlobDialect.PosixPath"/>. A collating symbol can be a range bound: <c>[[.-.]-0]</c>.</description>
///         </item>
///         <item>
///             <term>{abc,*.cs}</term>
///             <description>comma-delimited alternatives, matches 'abc' or a name ending with '.cs'. An alternative can hold wildcards, bracket expressions and other braces, and a '/' or a '**', as in <c>{src/**,tests}/*.cs</c>. Only supported by <see cref="GlobDialect.Standard"/>; the other dialects read the braces as ordinary characters.</description>
///         </item>
///         <item>
///             <term>**</term>
///             <description>matches zero or more directories when it makes a whole path segment. A trailing <c>**</c> matches at least one segment. The POSIX dialects read it as a <c>*</c>.</description>
///         </item>
///         <item>
///             <term>!pattern</term>
///             <description>leading '!' negates the pattern. Only supported by <see cref="GlobDialect.Standard"/> and <see cref="GlobDialect.Git"/>.</description>
///         </item>
///         <item>
///             <term>\x</term>
///             <description>escapes the following character. For instance, '\*' matches the literal character '*' instead of being a wildcard. <see cref="GlobDialect.Git"/> and the POSIX dialects also read an escape in a bracket expression. <see cref="GlobDialect.MSBuild"/> reads '\' as a path separator and escapes a character with <c>%XX</c> instead.</description>
///         </item>
///     </list>
///     <para>
///         If the pattern ends with a <c>/</c>, only directories are matched. Otherwise, only files are matched.
///         A <see cref="GlobDialect.Git"/> pattern matches both a file and a directory, and one ending with a
///         <c>/</c> matches the directory itself as well as everything below it. A <see cref="GlobDialect.Posix"/>
///         pattern matches a plain string, whatever the kind of item.
///     </para>
///     <para>
///         <see cref="GlobDialect.Git"/>, <see cref="GlobDialect.MSBuild"/>, <see cref="GlobDialect.Posix"/> and
///         <see cref="GlobDialect.PosixPath"/> follow the behavior of git, MSBuild and fnmatch(3), which the tests
///         check against corpora produced by those implementations. The exceptions are deliberate: characters are
///         compared as UTF-16 code units (git compares the bytes of their UTF-8 encoding), a path ending with a
///         <c>/</c> is a directory (fnmatch compares strings), and a pattern that can never match anything, such as
///         one holding an unknown character class, is rejected.
///     </para>
///     <para>
///         The cost of a single <see cref="IsMatch(ReadOnlySpan{char}, ReadOnlySpan{char}, PathItemType?)"/> call is
///         polynomial in the length of the pattern and of the path, whatever the number of wildcards.
///     </para>
/// </summary>
/// <example>
/// Parse a glob pattern and check if a path matches:
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globbing.Tests/GlobTests.cs" ref:region="Glob_IsMatch" ref:dedent="true">
/// var glob = Glob.Parse("src/**/*.txt", GlobDialect.Standard);
/// Assert.True(glob.IsMatch("src/folder/file.txt"));
/// Assert.False(glob.IsMatch("docs/file.txt"));
/// </code>
/// Enumerate files that match a glob pattern:
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/Meziantou.Framework.Globbing.Samples/Examples.cs" ref:region="Glob_EnumerateFiles" ref:dedent="true">
/// var glob = Glob.Parse("**/*.cs", GlobDialect.Standard, GlobOptions.IgnoreCase);
/// foreach (var file in glob.EnumerateFiles("C:/MyProject"))
/// {
///     Console.WriteLine(file);
/// }
/// </code>
/// </example>
/// <seealso href="https://en.wikipedia.org/wiki/Glob_(programming)"/>
/// <seealso href="https://www.meziantou.net/enumerating-files-using-globbing-and-system-io-enumeration.htm"/>
public sealed partial class Glob : IGlobEvaluatable
{
    // Paths up to this length are joined on the stack when a pattern that is not path-separator aware is matched
    private const int StackPathLength = 256;

    private readonly GlobMatchType _matchType;
    private readonly GlobDialect _dialect;
    internal readonly Segment[] _segments;
    private readonly bool[] _matchLeadingDot;
    private readonly bool _pathSeparatorAware;

    // The paths of a git repository are only separated by a '/', on every OS
    private readonly bool _slashSeparatorOnly;

    private readonly PathPrefilter _prefilter;

    // Whether the prefilter alone can reject a path: the other patterns have no prefilter, or need the type of the item
    private readonly bool _canPrefilterPath;

    // Created by the first path that the prefilter accepts: many patterns never match any path. Several threads can
    // create it, and they all get an equivalent one.
    private PathMatcher? _pathMatcher;

    // Whether several segments of the pattern can each be tried at many positions of the path, so the matcher records how
    // far they were tried. With a single one, each position is tried once.
    private readonly bool _requiresWildcardProgress;

    // A brace expression whose alternatives hold a '/', such as '{src/**,tests}/*.cs', is expanded into one glob per
    // alternative. The glob then matches a path that one of them matches, and keeps the pattern to write it back.
    private readonly Glob[]? _alternatives;
    private readonly string? _pattern;

    // Anchors are precomputed once per pattern. Only segments that immediately follow a
    // RecursiveMatchAllSegment ('**') can be tested as an anchor during matching, so we only
    // build (and allocate) anchors for those to avoid per-path allocations in the hot loop.
    private readonly SegmentAnchor?[] _segmentAnchors;

    /// <summary>Gets the glob mode indicating whether this pattern includes or excludes matches.</summary>
    public GlobMode Mode { get; }

    /// <summary>Whether the pattern was parsed with <see cref="GlobOptions.IgnoreCase"/>.</summary>
    internal bool IgnoreCase { get; init; }

    /// <summary>
    ///     Whether the pattern describes the paths of a repository: a leading '/' stands for the root of the repository,
    ///     never for the root of the file system.
    /// </summary>
    internal bool IsRepositoryPattern => _dialect is GlobDialect.Git or GlobDialect.GitHubCodeOwners or GlobDialect.GitLabCodeOwners;

    /// <summary>Whether the pattern splits a path into segments with the separators of the operating system.</summary>
    internal bool UsesPlatformSeparators => _pathSeparatorAware && (!_slashSeparatorOnly || Path.DirectorySeparatorChar == '/');

    /// <summary>
    ///     Whether the directories that the operating system gives must be written with a '/' to be matched: a pattern of a
    ///     repository or a POSIX pattern reads a '\' as an ordinary character on every OS.
    /// </summary>
    internal bool RequiresSlashSeparators => Path.DirectorySeparatorChar != '/' && !UsesPlatformSeparators;

    internal bool MatchLeadingDot => _alternatives is null ? _matchLeadingDot.Contains(true) : Array.Exists(_alternatives, alternative => alternative.MatchLeadingDot);

    bool IGlobEvaluatable.CanMatchFiles => _alternatives is null ? _matchType is GlobMatchType.File or GlobMatchType.Any : Array.Exists(_alternatives, alternative => ((IGlobEvaluatable)alternative).CanMatchFiles);
    bool IGlobEvaluatable.CanMatchDirectories => _alternatives is null ? _matchType is GlobMatchType.Directory or GlobMatchType.Any : Array.Exists(_alternatives, alternative => ((IGlobEvaluatable)alternative).CanMatchDirectories);
    bool IGlobEvaluatable.TraverseDirectories => _alternatives is null ? !_pathSeparatorAware || _segments.Length > 1 || ShouldRecurse(_segments[0]) : Array.Exists(_alternatives, alternative => ((IGlobEvaluatable)alternative).TraverseDirectories);

    internal Glob(Segment[] segments, bool[] matchLeadingDot, bool pathSeparatorAware, GlobMode mode, GlobMatchType matchType, GlobDialect dialect)
    {
        _segments = segments;
        _matchLeadingDot = matchLeadingDot;
        _pathSeparatorAware = pathSeparatorAware;
        _matchType = matchType;
        _dialect = dialect;
        _slashSeparatorOnly = PathReader.UsesSlashSeparatorOnly(dialect);
        Mode = mode;

        if (pathSeparatorAware)
        {
            _prefilter = new PathPrefilter(segments);
            _canPrefilterPath = matchType is not GlobMatchType.Directory;
        }

        var recursiveMatchAllCount = segments.Count(segment => segment is RecursiveMatchAllSegment);

        // Only the '**' reads this array
        if (recursiveMatchAllCount == 0)
        {
            _segmentAnchors = [];
            return;
        }

        _requiresWildcardProgress = recursiveMatchAllCount > 1 || ReadsRestOfPath(segments[^1]);
        _segmentAnchors = new SegmentAnchor?[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            if (segments[i] is not RecursiveMatchAllSegment)
                continue;

            if (i + 1 < segments.Length && TryGetSegmentAnchor(segments[i + 1], out var anchor))
            {
                _segmentAnchors[i + 1] = anchor;
            }
        }
    }

    /// <param name="alternatives">The globs of the expanded alternatives.</param>
    /// <param name="pattern">The pattern the alternatives were expanded from, which <see cref="ToString"/> returns.</param>
    internal Glob(Glob[] alternatives, string pattern, GlobMode mode, GlobDialect dialect)
    {
        _alternatives = alternatives;
        _pattern = pattern;
        _dialect = dialect;
        _slashSeparatorOnly = PathReader.UsesSlashSeparatorOnly(dialect);
        _segments = [];
        _matchLeadingDot = [];
        _pathSeparatorAware = true;
        _segmentAnchors = [];
        Mode = mode;
    }

    /// <summary>Creates a glob that matches the paths one of <paramref name="alternatives"/> matches.</summary>
    internal static Glob CreateUnion(List<Glob> alternatives, string pattern, GlobMode mode, GlobDialect dialect)
    {
        var flattened = new List<Glob>(alternatives.Count);
        foreach (var alternative in alternatives)
        {
            if (alternative._alternatives is not null)
            {
                flattened.AddRange(alternative._alternatives);
            }
            else
            {
                flattened.Add(alternative);
            }
        }

        return new Glob([.. flattened], pattern, mode, dialect);
    }

    /// <summary>Parses a glob pattern string.</summary>
    /// <param name="pattern">The glob pattern to parse.</param>
    /// <param name="dialect">The glob pattern dialect to use.</param>
    /// <param name="options">Options for controlling pattern parsing behavior.</param>
    /// <returns>A <see cref="Glob"/> object representing the parsed pattern.</returns>
    /// <exception cref="ArgumentException">The pattern is invalid.</exception>
    public static Glob Parse(string pattern, GlobDialect dialect, GlobOptions options = GlobOptions.None)
    {
        return Parse(pattern.AsSpan(), dialect, options);
    }

    /// <summary>Parses a glob pattern string.</summary>
    /// <param name="pattern">The glob pattern to parse.</param>
    /// <param name="dialect">The glob pattern dialect to use.</param>
    /// <param name="options">Options for controlling pattern parsing behavior.</param>
    /// <returns>A <see cref="Glob"/> object representing the parsed pattern.</returns>
    /// <exception cref="ArgumentException">The pattern is invalid.</exception>
    public static Glob Parse(ReadOnlySpan<char> pattern, GlobDialect dialect, GlobOptions options = GlobOptions.None)
    {
        if (TryParse(pattern, dialect, options, out var result, out var errorMessage))
            return result;

        throw new ArgumentException($"The pattern '{pattern.ToString()}' is invalid: {errorMessage}", nameof(pattern));
    }

    /// <summary>Attempts to parse a glob pattern string.</summary>
    /// <param name="pattern">The glob pattern to parse.</param>
    /// <param name="dialect">The glob pattern dialect to use.</param>
    /// <param name="options">Options for controlling pattern parsing behavior.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="Glob"/> if parsing succeeded, or <see langword="null"/> if parsing failed.</param>
    /// <returns><see langword="true"/> if the pattern was parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string pattern, GlobDialect dialect, GlobOptions options, [NotNullWhen(true)] out Glob? result)
    {
        return TryParse(pattern.AsSpan(), dialect, options, out result);
    }

    /// <summary>Attempts to parse a glob pattern string.</summary>
    /// <param name="pattern">The glob pattern to parse.</param>
    /// <param name="dialect">The glob pattern dialect to use.</param>
    /// <param name="options">Options for controlling pattern parsing behavior.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="Glob"/> if parsing succeeded, or <see langword="null"/> if parsing failed.</param>
    /// <returns><see langword="true"/> if the pattern was parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> pattern, GlobDialect dialect, GlobOptions options, [NotNullWhen(true)] out Glob? result)
    {
        return TryParse(pattern, dialect, options, out result, out _);
    }

    private static bool TryParse(ReadOnlySpan<char> pattern, GlobDialect dialect, GlobOptions options, [NotNullWhen(true)] out Glob? result, [NotNullWhen(false)] out string? errorMessage)
    {
        return GlobParser.TryParse(pattern, dialect, options, out result, out errorMessage);
    }

    /// <summary>Escapes text so that it can be used as a pattern, or as a part of a pattern, that matches exactly this text.</summary>
    /// <param name="text">The text to escape, such as a file name or a relative path.</param>
    /// <param name="dialect">The dialect of the pattern.</param>
    /// <returns>A pattern that matches <paramref name="text"/>.</returns>
    /// <remarks>
    ///     <para>
    ///         Every character that <paramref name="dialect"/> reads as syntax is escaped, as well as a leading <c>!</c>
    ///         (and <c>#</c> for <see cref="GlobDialect.Git"/>) and a trailing space for <see cref="GlobDialect.Git"/>.
    ///         <see cref="GlobDialect.MSBuild"/> also escapes the characters that have a meaning in a project file
    ///         (<c>;</c>, <c>$</c>, <c>@</c>, <c>'</c>, <c>(</c> and <c>)</c>).
    ///     </para>
    ///     <para>
    ///         A path separator stays a separator: <c>/</c>, <c>\</c> on Windows, and both for
    ///         <see cref="GlobDialect.MSBuild"/>. <see cref="GlobDialect.Posix"/> matches a plain string, so it has no
    ///         separator. As for any <see cref="GlobDialect.Git"/> pattern, a result without a <c>/</c> matches the
    ///         name at any depth; prepend a <c>/</c> to anchor it to the root.
    ///     </para>
    /// </remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globbing.Tests/GlobTests.cs" ref:region="Glob_EscapeText" ref:dedent="true">
    /// // Build a pattern from a folder name that holds special characters
    /// var pattern = Glob.Escape("Reports [2024]", GlobDialect.Standard) + "/**/*.pdf";
    /// Assert.Equal(@"Reports \[2024]/**/*.pdf", pattern);
    ///
    /// var glob = Glob.Parse(pattern, GlobDialect.Standard);
    /// Assert.True(glob.IsMatch("Reports [2024]/Q1/summary.pdf"));
    /// Assert.False(glob.IsMatch("Reports 2/Q1/summary.pdf"));
    ///
    /// // Each dialect has its own escaping rules
    /// Assert.Equal("100%25 done.txt", Glob.Escape("100% done.txt", GlobDialect.MSBuild));
    /// Assert.Equal(@"\#notes.txt", Glob.Escape("#notes.txt", GlobDialect.Git));
    /// </code>
    /// </example>
    public static string Escape(string text, GlobDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);

        return Escape(text.AsSpan(), dialect);
    }

    /// <summary>Escapes text so that it can be used as a pattern, or as a part of a pattern, that matches exactly this text.</summary>
    /// <param name="text">The text to escape, such as a file name or a relative path.</param>
    /// <param name="dialect">The dialect of the pattern.</param>
    /// <returns>A pattern that matches <paramref name="text"/>.</returns>
    /// <remarks>See <see cref="Escape(string, GlobDialect)"/>.</remarks>
    public static string Escape(ReadOnlySpan<char> text, GlobDialect dialect)
    {
        var sb = new ValueStringBuilder(stackalloc char[128]);
        GlobPatternWriter.AppendEscapedText(ref sb, text, dialect);
        return sb.ToString();
    }

    /// <summary>
    ///     Splits the pattern into its base path, the leading directories that do not hold any wildcard, and a pattern
    ///     that matches the rest of the path relative to that base path.
    /// </summary>
    /// <param name="basePath">
    ///     When this method returns <see langword="true"/>, the base path, with <c>/</c> as the separator. It starts
    ///     with a <c>/</c> for an absolute pattern, and with <c>..</c> for an <see cref="GlobDialect.MSBuild"/> pattern
    ///     that goes up from the directory.
    /// </param>
    /// <param name="relativeGlob">
    ///     When this method returns <see langword="true"/>, a glob with the same dialect, options and mode that matches
    ///     a path relative to <paramref name="basePath"/>: a path <c>basePath/path</c> matches this glob when
    ///     <c>path</c> matches <paramref name="relativeGlob"/>.
    /// </param>
    /// <returns><see langword="true"/> if the pattern starts with at least one literal directory; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    ///     The last segment of the pattern, which matches the name of the item, is never part of the base path. A
    ///     directory is not part of the base path when it does not have a single spelling: one holding a letter when
    ///     <see cref="GlobOptions.IgnoreCase"/> is set, a <c>.</c> or <c>..</c> directory (except a leading <c>..</c>
    ///     for <see cref="GlobDialect.MSBuild"/>), or one holding a path separator of the current platform.
    ///     A <see cref="GlobDialect.Posix"/> pattern never has a base path, and a <see cref="GlobDialect.Git"/>
    ///     pattern has one only when it is anchored.
    /// </remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globbing.Tests/GlobTests.cs" ref:region="Glob_TrySplitBasePath" ref:dedent="true">
    /// var glob = Glob.Parse("src/app/**/*.cs", GlobDialect.Standard);
    /// Assert.True(glob.TrySplitBasePath(out var basePath, out var relativeGlob));
    /// Assert.Equal("src/app", basePath);
    /// Assert.Equal("**/*.cs", relativeGlob.ToString());
    /// Assert.True(relativeGlob.IsMatch("Models/User.cs"));
    ///
    /// // MSBuild resolves a leading '..' against the directory
    /// Assert.True(Glob.Parse("../shared/*.cs", GlobDialect.MSBuild).TrySplitBasePath(out basePath, out _));
    /// Assert.Equal("../shared", basePath);
    ///
    /// // The pattern starts with a wildcard
    /// Assert.False(Glob.Parse("**/*.cs", GlobDialect.Standard).TrySplitBasePath(out _, out _));
    /// </code>
    /// </example>
    public bool TrySplitBasePath([NotNullWhen(true)] out string? basePath, [NotNullWhen(true)] out Glob? relativeGlob)
    {
        var count = GetBasePathSegmentCount();
        if (count == 0)
        {
            basePath = null;
            relativeGlob = null;
            return false;
        }

        var sb = new ValueStringBuilder(stackalloc char[128]);
        var hasName = false;
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sb.Append('/');
            }

            if (_segments[i] is LiteralSegment literal)
            {
                sb.Append(literal.Value);
                hasName = true;
            }
        }

        // The pattern only starts with separators, such as "/*.txt": the base path is the root
        if (!hasName)
        {
            sb.Append('/');
        }

        basePath = sb.ToString();
        relativeGlob = new Glob(_segments[count..], _matchLeadingDot[count..], _pathSeparatorAware, Mode, _matchType, _dialect) { IgnoreCase = IgnoreCase };
        return true;
    }

    private int GetBasePathSegmentCount()
    {
        if (!_pathSeparatorAware)
            return 0;

        // The rest of the pattern must still match a name, so the base path stops before the last segment that
        // cannot match an empty path. For a gitignore entry such as "/a/b/", it is "b", as the entry matches the
        // directory "a/b" itself.
        var limit = _segments.Length - 1;
        while (limit > 0 && _segments[limit].CanMatchEmptyPath)
        {
            limit--;
        }

        var count = 0;
        var hasName = false;
        var hasOnlyParentDirectories = true;
        while (count < limit)
        {
            switch (_segments[count])
            {
                // Only the leading separators of an absolute path; two consecutive separators elsewhere stop the base path
                case EmptySegment when !hasName:
                    break;

                case LiteralSegment literal when IsBasePathLiteral(literal, canBeParentDirectory: hasOnlyParentDirectories):
                    hasName = true;
                    hasOnlyParentDirectories &= literal.Value is "..";
                    break;

                default:
                    return count;
            }

            count++;
        }

        return count;
    }

    private bool IsBasePathLiteral(LiteralSegment literal, bool canBeParentDirectory)
    {
        var value = literal.Value;
        if (value.Length == 0 || value is ".")
            return false;

        // MSBuild resolves a leading '..' against the directory. The other dialects only have a '..' directory when
        // it is escaped, which no file system holds.
        if (value is "..")
            return _dialect is GlobDialect.MSBuild && canBeParentDirectory;

        if (value.AsSpan().IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) >= 0)
            return false;

        if (literal.IgnoreCase)
        {
            foreach (var c in value)
            {
                if (char.ToUpperInvariant(c) != c || char.ToLowerInvariant(c) != c)
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     Parses one line of gitignore content on behalf of <see cref="GlobCollection"/>, which excludes the whole
    ///     content of an excluded directory itself. An entry ending with a '/' therefore only has to match the
    ///     directory here, unlike the same pattern parsed on its own.
    /// </summary>
    internal static bool TryParseGitIgnoreEntry(ReadOnlySpan<char> pattern, GlobOptions options, [NotNullWhen(true)] out Glob? result)
    {
        return GlobParser.TryParse(pattern, GlobDialect.Git, options, matchGitDirectoryContent: false, out result, out _);
    }

    /// <summary>Determines whether the specified path matches this glob pattern.</summary>
    /// <param name="directory">The directory part of the path to match.</param>
    /// <param name="filename">The filename part of the path to match.</param>
    /// <param name="itemType">The type of the path item (file or directory), or <see langword="null"/> if unknown.</param>
    /// <returns><see langword="true"/> if the path matches the pattern; otherwise, <see langword="false"/>.</returns>
    public bool IsMatch(ReadOnlySpan<char> directory, ReadOnlySpan<char> filename, PathItemType? itemType)
    {
        return IsMatchCore(directory, filename, itemType);
    }

    /// <summary>Matches a whole path. It returns the same result as <see cref="IsMatchCore(ReadOnlySpan{char}, ReadOnlySpan{char}, PathItemType?)"/> without a file name and an item type.</summary>
    internal bool IsPathMatch(ReadOnlySpan<char> path)
    {
        // A trailing separator is not part of the last segment, and tells that the path is a directory
        if (!_canPrefilterPath || path.Length < PathPrefilter.CharacterCount || PathReader.IsSeparator(path[^1], _slashSeparatorOnly))
            return IsMatchCore(path, [], itemType: null);

        return _prefilter.CanMatchPath(path) && IsPrefilteredPathMatch(path);
    }

    private bool IsPrefilteredPathMatch(ReadOnlySpan<char> path)
    {
        var pathMatcher = _pathMatcher ??= PathMatcher.Create(_segments, _matchLeadingDot, _slashSeparatorOnly);
        if (pathMatcher != PathMatcher.Unsupported)
            return pathMatcher.IsMatch(path);

        return IsSegmentsMatch(new PathReader(path, [], itemType: null, _pathSeparatorAware, _slashSeparatorOnly));
    }

    internal bool IsMatchCore(ReadOnlySpan<char> directory, ReadOnlySpan<char> filename, PathItemType? itemType)
    {
        if (_alternatives is not null)
            return IsAlternativeMatch(_alternatives, directory, filename, itemType);

        if (!_pathSeparatorAware && !filename.IsEmpty)
            return IsTextMatch(directory, filename, itemType);

        var pathReader = new PathReader(directory, filename, itemType, _pathSeparatorAware, _slashSeparatorOnly);
        return IsMatchCore(ref pathReader);
    }

    private static bool IsAlternativeMatch(Glob[] alternatives, ReadOnlySpan<char> directory, ReadOnlySpan<char> filename, PathItemType? itemType)
    {
        foreach (var alternative in alternatives)
        {
            if (alternative.IsMatchCore(directory, filename, itemType))
                return true;
        }

        return false;
    }

    /// <summary>Matches a pattern that is not path-separator aware against a directory and a file name.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)] // The buffer on the stack has a cost for every call of the method that holds it
    private bool IsTextMatch(ReadOnlySpan<char> directory, ReadOnlySpan<char> filename, PathItemType? itemType)
    {
        Debug.Assert(!_pathSeparatorAware);

        if (directory.IsEmpty)
        {
            var filenameReader = new PathReader(filename, [], itemType, _pathSeparatorAware);
            return IsMatchCore(ref filenameReader);
        }

        // A pattern that is not path-separator aware matches the whole path as one string, so the directory
        // and the file name are joined in a buffer.
        var needsSeparator = !PathReader.IsPathSeparator(directory[^1]);
        var length = directory.Length + (needsSeparator ? 1 : 0) + filename.Length;

        char[]? rented = null;
        var buffer = length <= StackPathLength ? stackalloc char[StackPathLength] : (rented = ArrayPool<char>.Shared.Rent(length));
        try
        {
            directory.CopyTo(buffer);
            var index = directory.Length;
            if (needsSeparator)
            {
                buffer[index] = '/';
                index++;
            }

            filename.CopyTo(buffer[index..]);
            var pathReader = new PathReader(buffer[..length], [], itemType, _pathSeparatorAware);
            return IsMatchCore(ref pathReader);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    private bool IsMatchCore(scoped ref PathReader pathReader)
    {
        if (_matchType is not GlobMatchType.Any)
        {
            if (_matchType is GlobMatchType.File && pathReader.IsDirectory)
                return false;

            if (_matchType is GlobMatchType.Directory && !pathReader.IsDirectory)
                return false;
        }

        if (!_pathSeparatorAware)
        {
            // A pattern that is not path-separator aware matches a plain string, which may be empty, and it always
            // holds a single segment as no character separates segments. The path-oriented matcher below rejects an
            // empty path before reaching the segment, so match the segments directly. That dialect always allows
            // leading dots, so there is no per-segment check to run.
            foreach (var segment in _segments)
            {
                if (!segment.IsMatch(ref pathReader))
                    return false;
            }

            return pathReader.IsEndOfPath;
        }

        if (!_prefilter.CanMatch(in pathReader))
            return false;

        return IsSegmentsMatch(in pathReader);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsSegmentsMatch(scoped in PathReader pathReader)
    {
        if (!_requiresWildcardProgress)
            return IsMatchCore(pathReader, 0, default(WildcardProgress));

        return IsMatchWithProgress(in pathReader);
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // The buffer on the stack has a cost for every call of the method that holds it
    private bool IsMatchWithProgress(scoped in PathReader pathReader)
    {
        using var progress = new WildcardProgress(_segments.Length, stackalloc int[WildcardProgress.StackSegmentCount]);
        return IsMatchCore(pathReader, 0, in progress);
    }

    private bool IsMatchCore(PathReader pathReader, int start, scoped in WildcardProgress progress)
    {
        var patternSegments = _segments;
        for (var i = start; i < patternSegments.Length; i++)
        {
            var patternSegment = patternSegments[i];
            if (patternSegment is RecursiveMatchAllSegment)
            {
                // This '**' already tried this position and, from it, every following one
                if (progress.IsTried(i, pathReader.RemainingLength))
                    return false;

                if (i == patternSegments.Length - 1)
                {
                    // A trailing '**' matches the rest of the path. It must consume at least one segment, so 'a/**'
                    // matches the content of 'a' but not 'a' itself.
                    if (pathReader.IsEndOfPath)
                        return false;

                    while (!pathReader.IsEndOfPath)
                    {
                        if (!CanMatchLeadingDot(pathReader, _matchLeadingDot[i]))
                        {
                            progress.SetTried(i, pathReader.RemainingLength);
                            return false;
                        }

                        pathReader.ConsumeSegment();
                    }

                    return true;
                }

                // A gitignore entry such as 'abc/**/' ends with a '**' once its trailing '/' is set aside, and a
                // trailing '**' consumes at least one segment: the entry matches the directories inside 'abc'.
                if (i == patternSegments.Length - 2 && patternSegments[i + 1] is DirectoryContentSegment)
                {
                    if (pathReader.IsEndOfPath)
                        return false;
                }
                else if (IsMatchCore(pathReader, i + 1, in progress))
                {
                    return true;
                }

                var segmentAnchor = _segmentAnchors[i + 1];
                if (CanMatchLeadingDot(pathReader, _matchLeadingDot[i]))
                {
                    pathReader.ConsumeSegment();
                    while (!pathReader.IsEndOfPath)
                    {
                        if (!segmentAnchor.HasValue || segmentAnchor.GetValueOrDefault().Contains(pathReader.CurrentText))
                        {
                            if (IsMatchCore(pathReader, i + 1, in progress))
                                return true;
                        }

                        if (!CanMatchLeadingDot(pathReader, _matchLeadingDot[i]))
                            break;

                        pathReader.ConsumeSegment();
                    }

                    // The path is exhausted. Only a segment that can match an empty path is still worth trying: a
                    // gitignore entry ending with a '/' matches the directory the path stops at.
                    if (pathReader.IsEndOfPath && IsMatchCore(pathReader, i + 1, in progress))
                        return true;
                }

                progress.SetTried(i, pathReader.RemainingLength);
                return false;
            }

            if (pathReader.IsEndOfPath && !patternSegment.CanMatchEmptyPath)
                return false;

            if (!CanMatchLeadingDot(pathReader, _matchLeadingDot[i]))
                return false;

            if (progress.IsEnabled && i == patternSegments.Length - 1 && ReadsRestOfPath(patternSegment))
                return IsRestOfPathMatch(pathReader, i, in progress);

            if (!patternSegment.IsMatch(ref pathReader))
                return false;

            if (!pathReader.IsEndOfCurrentSegment)
                return false;

            pathReader.ConsumeEndOfSegment();
        }

        // Ensure the path is fully parsed
        return pathReader.IsEndOfPath;
    }

    /// <summary>Whether the segment, which is the last one of the pattern, compares the end of the path and may search the whole path for a leading dot.</summary>
    private static bool ReadsRestOfPath(Segment segment) => segment is LastSegment or MatchAllEndsWithSegment or PathSuffixSegment;

    /// <summary>Matches the last segment of the pattern, for which <see cref="ReadsRestOfPath"/> is <see langword="true"/>.</summary>
    private bool IsRestOfPathMatch(PathReader pathReader, int segmentIndex, scoped in WildcardProgress progress)
    {
        if (progress.IsTried(segmentIndex, pathReader.RemainingLength))
            return false;

        var start = pathReader;
        if (_segments[segmentIndex].IsMatch(ref pathReader) && pathReader.IsEndOfCurrentSegment)
        {
            pathReader.ConsumeEndOfSegment();
            if (pathReader.IsEndOfPath)
                return true;
        }

        // Starting further does not change the end of the path: it can only avoid a name that starts with a dot
        progress.SetTried(segmentIndex, start.RemainingLengthAtLastSegmentStartingWithDot);
        return false;
    }

    /// <summary>Determines whether a directory should be recursed into when enumerating files.</summary>
    /// <param name="folderPath">The folder path to check.</param>
    /// <param name="filename">The filename part of the path to check.</param>
    /// <returns><see langword="true"/> if the directory could contain matches; otherwise, <see langword="false"/>.</returns>
    public bool IsPartialMatch(ReadOnlySpan<char> folderPath, ReadOnlySpan<char> filename)
    {
        return IsPartialMatchCore(folderPath, filename);
    }

    internal bool IsPartialMatchCore(ReadOnlySpan<char> folderPath, ReadOnlySpan<char> filename)
    {
        if (_alternatives is not null)
        {
            foreach (var alternative in _alternatives)
            {
                if (alternative.IsPartialMatchCore(folderPath, filename))
                    return true;
            }

            return false;
        }

        if (!_pathSeparatorAware)
            return true;

        var pathReader = new PathReader(folderPath, filename, itemType: null, slashSeparatorOnly: _slashSeparatorOnly);
        if (!_requiresWildcardProgress)
            return IsPartialMatchCore(pathReader, 0, default(WildcardProgress));

        using var progress = new WildcardProgress(_segments.Length, stackalloc int[WildcardProgress.StackSegmentCount]);
        return IsPartialMatchCore(pathReader, 0, in progress);
    }

    private bool IsPartialMatchCore(PathReader pathReader, int start, scoped in WildcardProgress progress)
    {
        var patternSegments = _segments;
        for (var i = start; i < patternSegments.Length; i++)
        {
            var patternSegment = patternSegments[i];
            if (ShouldRecurse(patternSegment))
            {
                // This segment already tried this position and, from it, every following one
                if (progress.IsTried(i, pathReader.RemainingLength))
                    return false;

                // The segment can consume every directory that is left, and the rest of the pattern can match below them
                if (_matchLeadingDot[i] || !pathReader.HasSegmentStartingWithDot())
                    return true;

                // The segment cannot consume a directory that starts with a dot, so the rest of the pattern has to
                if (i == patternSegments.Length - 1)
                {
                    progress.SetTried(i, pathReader.RemainingLengthAtLastSegmentStartingWithDot);
                    return false;
                }

                while (true)
                {
                    if (IsPartialMatchCore(pathReader, i + 1, in progress))
                        return true;

                    if (pathReader.IsEndOfPath)
                        return true;

                    if (!CanMatchLeadingDot(pathReader, matchLeadingDot: false))
                    {
                        progress.SetTried(i, pathReader.RemainingLength);
                        return false;
                    }

                    pathReader.ConsumeSegment();
                }
            }

            if (pathReader.IsEndOfPath)
                return true;

            if (!CanMatchLeadingDot(pathReader, _matchLeadingDot[i]))
                return false;

            if (!patternSegment.IsMatch(ref pathReader))
                return false;

            // The segment must match the folder name as a whole: 'src' does not match the folder 'src2'.
            if (!pathReader.IsEndOfCurrentSegment)
                return false;

            pathReader.ConsumeEndOfSegment();
        }

        // The folder consumed every pattern segment, including the one that matches the file name, so no file below
        // it can match.
        return false;
    }

    private static bool CanMatchLeadingDot(scoped in PathReader pathReader, bool matchLeadingDot)
    {
        // The current segment starts with the current text, and it is empty when the text is empty or starts with a
        // separator, which is not a dot. So the text tells it without searching for the end of the segment.
        var text = pathReader.CurrentText;
        return matchLeadingDot || text.IsEmpty || text[0] != '.';
    }

    private static bool ShouldRecurse(Segment patternSegment)
    {
        return patternSegment.IsRecursiveMatchAll;
    }

    private static bool TryGetSegmentAnchor(Segment segment, out SegmentAnchor anchor)
    {
        var characters = GetAnchorCharacters(segment);
        if (characters is not null)
        {
            anchor = new SegmentAnchor(SearchValues.Create(characters));
            return true;
        }

        anchor = default;
        return false;

        // The anchor rejects a path segment before it is matched, so it must list every character the segment can
        // start with. Anything that cannot be enumerated exactly returns null and runs without an anchor.
        static char[]? GetAnchorCharacters(Segment segment)
        {
            return segment switch
            {
                LiteralSegment literal when literal.Value.Length > 0 => CreateCharacterSet([literal.Value[0]], literal.IgnoreCase),
                StartsWithSegment startsWith when startsWith.Value.Length > 0 => CreateCharacterSet([startsWith.Value[0]], startsWith.IgnoreCase),
                CharacterSetSegment set => CreateCharacterSet(set.Set.AsSpan(), set.IgnoreCase),
                CharacterRangeSegment range when range.Range.Length <= 8 => range.Range.EnumerateCharacters(),
                RaggedSegment ragged => ragged.FirstRequiredCharacters,
                _ => null,
            };
        }

        static char[]? CreateCharacterSet(ReadOnlySpan<char> characters, bool ignoreCase)
        {
            return IgnoreCaseExpansion.TryExpand(characters, ignoreCase, out var result) ? result : null;
        }
    }

    private readonly struct SegmentAnchor
    {
        private readonly SearchValues<char> _characters;

        public SegmentAnchor(SearchValues<char> characters)
        {
            _characters = characters;
        }

        public bool Contains(ReadOnlySpan<char> currentText)
        {
            return !currentText.IsEmpty && _characters.Contains(currentText[0]);
        }
    }

    /// <summary>Returns a pattern that parses back, with the same dialect and options, into a glob that matches the same paths.</summary>
    /// <returns>The pattern of this glob.</returns>
    public override string ToString()
    {
        if (_pattern is not null)
            return _pattern;

        var sb = new ValueStringBuilder(stackalloc char[128]);
        if (Mode is GlobMode.Exclude)
        {
            sb.Append('!');
        }

        var patternStart = sb.Length;
        for (var i = 0; i < _segments.Length; i++)
        {
            // A GitHub CODEOWNERS pattern implies this segment, which matches the paths below a directory
            if (_segments[i] is PathOrContentSegment)
                continue;

            if (i > 0)
            {
                sb.Append('/');
            }

            if (_segments[i] is LiteralSegment literal)
            {
                GlobPatternWriter.AppendPathSegmentLiteral(ref sb, literal.Value, _dialect);
            }
            else
            {
                _segments[i].AppendPattern(ref sb, _dialect);
            }
        }

        // A DirectoryContentSegment is written as an empty segment, which already ends the pattern with a '/'
        if (_matchType is GlobMatchType.Directory)
        {
            sb.Append('/');
        }

        if (_dialect is GlobDialect.Git or GlobDialect.GitHubCodeOwners && _segments[0] is not RecursiveMatchAllSegment && !ContainsSeparator(sb.AsSpan(patternStart), _segments[^1] is DirectoryContentSegment))
        {
            // gitignore matches an entry without a '/' at any depth, whereas this one is anchored to the root
            sb.Insert(patternStart, "/");
        }
        else if (_dialect is GlobDialect.GitLabCodeOwners)
        {
            // GitLab matches a pattern that does not start with a '/' at any depth
            if (_segments[0] is not RecursiveMatchAllSegment)
            {
                sb.Insert(patternStart, "/");
            }

            // A trailing '/' would match the content of the directory. An empty last segment comes from a trailing '\'.
            if (_segments[^1] is EmptySegment or LastSegment { InnerSegment: EmptySegment })
            {
                sb.Append('\\');
            }
        }
        else if (_dialect is GlobDialect.Standard or GlobDialect.Git && Mode is GlobMode.Include && sb.Length > patternStart && sb[patternStart] == '!')
        {
            // A leading '!' would negate the pattern
            sb.Insert(patternStart, "\\");
        }

        return sb.ToString();

        static bool ContainsSeparator(ReadOnlySpan<char> pattern, bool endsWithDirectorySeparator)
        {
            if (endsWithDirectorySeparator)
            {
                pattern = pattern[..^1];
            }

            return pattern.Contains('/');
        }
    }

    /// <summary>Returns the directory of the entry relative to the root directory of the enumeration.</summary>
    internal static ReadOnlySpan<char> GetRelativeDirectory(ref FileSystemEntry entry)
    {
        var rootDirectory = entry.RootDirectory;
        if (entry.Directory.Length == rootDirectory.Length)
            return [];

        // The root of a file system, such as 'C:\' or '/', already ends with the separator
        return entry.Directory[(rootDirectory.Length + (Path.EndsInDirectorySeparator(rootDirectory) ? 0 : 1))..];
    }
}
