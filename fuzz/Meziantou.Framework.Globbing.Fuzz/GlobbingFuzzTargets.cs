using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globbing.Fuzz;

/// <summary>
/// An invalid pattern must only throw <see cref="ArgumentException"/>, and matching never throws. <see cref="Glob.ToString"/>
/// parses back into a glob that matches the same paths, ignoring the case or allowing a leading dot only adds matches, and a
/// directory holding a match is a partial match. A collection built from globs matches a path when one of its include globs
/// matches it and none of its exclude globs does, whatever their order, and recurses into a directory when one of its include
/// globs does. gitignore content never fails to load, an excluded directory excludes its content, the line endings or a byte
/// order mark do not change what the content matches, and loading it from a reader or from a stream (UTF-8, or any encoding
/// with a byte order mark) gives the same globs as parsing the text. A pattern made of literals, '?', '*' and '**' matches as
/// a reference matcher does, whether the case is ignored or not, long inputs are matched in a reasonable time, and enumerating a directory returns the entries
/// that <c>IsMatch</c> accepts.
/// </summary>
/// <remarks>
/// <c>\</c> is a path separator on Windows only, and the seeds are replayed on every platform: the properties that depend on
/// how a path splits into segments skip the paths holding a <c>\</c>.
/// </remarks>
public static class GlobbingFuzzTargets
{
    // The cost of matching is polynomial in the length of the pattern and of the path (documented on Glob). Most targets
    // evaluate each path many times, so these limits keep an input fast. The glob-long-input target uses longer inputs.
    private const int MaxWildcards = 24;
    private const int MaxPathLength = 128;
    private const int MaxPaths = 8;

    private const byte GitIgnoreSeparator = 0;
    private const byte CollectionSeparator = 0;
    private const int MaxCollectionGlobs = 12;

    private const int MaxLongPatternLength = 4096;
    private const int MaxLongPathLength = 2048;

    // The files of the directory that the glob-enumerate target enumerates
    private static readonly string[] TreeFiles =
    [
        "a.txt", "b.log", ".hidden", "Readme.md", "src/a.cs", "src/a.txt", "src/App/b.cs", "src/App/bin/b.dll", "src/App/.vs/x.txt", "src/bin/a.dll",
        "bin/a.txt", ".git/config", "docs/a/b/c.md", "docs/a/b.txt", "docs/[a]/x.txt", "node_modules/x/index.js", "a/b/c", "a/b.c/d",
    ];

    private static readonly Lazy<DirectoryInfo> Tree = new(CreateTree);

    private static readonly GlobDialect[] Dialects = Enum.GetValues<GlobDialect>();

    private static readonly string[] Tokens =
    [
        "*", "**", "**/", "/**", "/**/", "?", "[", "]", "[!", "[^", "[a-z]", "[!a-z]", "[]]", "[!]]", "[a-]", "[[:alpha:]]", "[[:upper:]]", "[[:digit:]]", "[[:space:]]", "[[:foo:]]", "[[=a=]]", "[[.-.]]",
        "{", "}", "{a,b}", ",", "!", "\\", "\\*", "/", "//", ".", "..", "./", "../", ".hidden", "%2A", "%2F", "%25", "*.*", "*.cs", "[Dd]", "*.[Cc]ache", "_ReSharper*/", "#", " ", "\t", "\r", "\n", "\uFEFF", "a", "A", "\u00E9", "\u00C9", "\u03A3", "\u03C3", "\u03C2", "\u017F", "\u212A",
    ];

    [FuzzTarget("glob-parse-match")]
    [FuzzSeedSource(nameof(GetParseAndMatchSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ParseAndMatch(byte flags, ReadOnlySpan<byte> data)
    {
        var dialect = Dialects[flags % Dialects.Length];
        var options = (GlobOptions)((flags / Dialects.Length) % 4);
        var pattern = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var paths = ReadPaths(data);

        var glob = Parse(pattern, dialect, options);
        if (glob is null)
            return;

        var text = glob.ToString();
        FuzzAssert.True(Glob.TryParse(text, dialect, options, out var roundTripped), $"ToString gives a pattern that does not parse: {FuzzAssert.Format(text)}");
        FuzzAssert.Equal(text, roundTripped.ToString(), "ToString of the parsed ToString differs");

        if (CountWildcards(pattern) > MaxWildcards || CountWildcards(text) > MaxWildcards)
            return;

        var pathSeparatorAware = dialect is not GlobDialect.Posix;
        Glob? caseSensitive = null;
        if (options.HasFlag(GlobOptions.IgnoreCase) && !pattern.Contains('[', StringComparison.Ordinal))
        {
            _ = Glob.TryParse(pattern, dialect, options & ~GlobOptions.IgnoreCase, out caseSensitive);
        }

        Glob? withoutLeadingDot = null;
        if (dialect is GlobDialect.Standard && options.HasFlag(GlobOptions.MatchLeadingDot))
        {
            _ = Glob.TryParse(pattern, dialect, options & ~GlobOptions.MatchLeadingDot, out withoutLeadingDot);
        }

        foreach (var path in paths)
        {
            var isMatch = glob.IsMatch(path);
            FuzzAssert.Equal(isMatch, roundTripped.IsMatch(path), $"The glob and its ToString {FuzzAssert.Format(text)} disagree on {FuzzAssert.Format(path)}");
            _ = glob.IsPartialMatch(path);

            // A path given alone is compared as a whole when the pattern is simple, the other overload reads its segments
            FuzzAssert.Equal(isMatch, glob.IsMatch(path, [], itemType: null), $"Matching the whole path and its segments disagree on {FuzzAssert.Format(path)}");

            // The bracket expressions are excluded: '[!a-z]' matches 'A' only when the case is significant
            if (caseSensitive is not null && caseSensitive.IsMatch(path))
            {
                FuzzAssert.True(isMatch, $"{FuzzAssert.Format(path)} matches the case-sensitive glob, but not the one that ignores the case");
            }

            if (withoutLeadingDot is not null && withoutLeadingDot.IsMatch(path))
            {
                FuzzAssert.True(isMatch, $"{FuzzAssert.Format(path)} matches without {nameof(GlobOptions.MatchLeadingDot)}, but not with it");
            }

            // The CODEOWNERS dialects match the paths of a git repository, where a '\' is an ordinary character, on every OS
            if (!pathSeparatorAware || !IsSimpleRelativePath(path, allowBackslash: dialect is GlobDialect.GitHubCodeOwners or GlobDialect.GitLabCodeOwners))
                continue;

            FuzzAssert.Equal(isMatch, glob.IsMatch(path.AsSpan(), [], PathItemType.File), $"The item type File changes the match of {FuzzAssert.Format(path)}");
            FuzzAssert.Equal(glob.IsMatch(path + "/"), glob.IsMatch(path.AsSpan(), [], PathItemType.Directory), $"A trailing '/' and the item type Directory disagree on {FuzzAssert.Format(path)}");

            var index = path.LastIndexOf('/', StringComparison.Ordinal);
            if (index > 0)
            {
                FuzzAssert.Equal(isMatch, glob.IsMatch(path[..index], path[(index + 1)..]), $"Splitting {FuzzAssert.Format(path)} into a directory and a file name changes the match");
            }

            // The enumeration only recurses into the directories that are partial matches
            if (isMatch)
            {
                for (var separator = path.IndexOf('/', StringComparison.Ordinal); separator > 0; separator = path.IndexOf('/', separator + 1, StringComparison.Ordinal))
                {
                    FuzzAssert.True(glob.IsPartialMatch(path[..separator]), $"{FuzzAssert.Format(path)} matches, but its directory {FuzzAssert.Format(path[..separator])} is not a partial match");
                }
            }
        }
    }

    // flags (dialect and options, as glob-parse-match), structure (bits 0-5: the first globs moved into a nested collection, bit 6:
    // each glob uses the next dialect), the patterns, one per line, a 0 byte, then the paths
    [FuzzTarget("glob-collection")]
    [FuzzSeedSource(nameof(GetCollectionSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Collection(byte flags, byte structure, ReadOnlySpan<byte> data)
    {
        var dialectIndex = flags % Dialects.Length;
        var options = (GlobOptions)((flags / Dialects.Length) % 4);
        var patterns = FuzzText.Decode(FuzzReader.ReadUntil(ref data, CollectionSeparator)).Split('\n');
        var paths = ReadPaths(data);

        var globs = new List<Glob>();
        foreach (var pattern in patterns)
        {
            if (globs.Count >= MaxCollectionGlobs)
                break;

            if (CountWildcards(pattern) > MaxWildcards)
                return;

            var dialect = (structure & 0x40) is 0 ? Dialects[dialectIndex] : Dialects[(dialectIndex + globs.Count) % Dialects.Length];
            if (Glob.TryParse(pattern, dialect, options, out var glob))
            {
                globs.Add(glob);
            }
        }

        var nested = new List<IGlobEvaluatable>();
        var items = new List<IGlobEvaluatable>();
        for (var i = 0; i < globs.Count; i++)
        {
            (i > 5 || (structure & (1 << i)) is 0 ? items : nested).Add(globs[i]);
        }

        if (nested.Count > 0)
        {
            items.Insert(0, new GlobCollection([.. nested]));
        }

        var collection = new GlobCollection([.. items]);
        GlobCollection fromBuilder = [.. items];
        GlobCollection reversed = [.. Enumerable.Reverse(items)];
        FuzzAssert.Equal(items.Count, collection.Count, "The collection does not hold the globs it was built from");
        for (var i = 0; i < items.Count; i++)
        {
            FuzzAssert.True(ReferenceEquals(items[i], collection[i]), $"The glob at index {i} is not the one the collection was built from");
        }

        FuzzAssert.True(items.SequenceEqual(collection), "Enumerating the collection does not give the globs it was built from");
        FuzzAssert.Equal(GetExpectedMode(collection), ((IGlobEvaluatable)collection).Mode, "The mode of the collection is not the one of its globs");

        foreach (var path in paths)
        {
            CheckCollectionMatch(collection, fromBuilder, reversed, path, "", itemType: null);
            CheckCollectionMatch(collection, fromBuilder, reversed, path, "", PathItemType.File);
            CheckCollectionMatch(collection, fromBuilder, reversed, path, "", PathItemType.Directory);

            // A directory can only be a partial match when one of the include globs is. It may be rejected when an
            // exclude glob matches its whole content, so check that no path below it matches.
            var isPartialMatch = collection.IsPartialMatch(path);
            if (isPartialMatch)
            {
                FuzzAssert.True(GetExpectedPartialMatch(collection, path), $"The collection is a partial match of {FuzzAssert.Format(path)} although none of its include globs is");
            }
            else
            {
                foreach (var other in paths)
                {
                    if (other.Length > path.Length + 1 && other.StartsWith(path, StringComparison.Ordinal) && other[path.Length] is '/' && IsSimpleRelativePath(other))
                    {
                        FuzzAssert.False(collection.IsMatch(other, [], PathItemType.File), $"{FuzzAssert.Format(other)} matches as a file, but its directory {FuzzAssert.Format(path)} is not a partial match");
                        FuzzAssert.False(collection.IsMatch(other, [], PathItemType.Directory), $"{FuzzAssert.Format(other)} matches as a directory, but its directory {FuzzAssert.Format(path)} is not a partial match");
                    }
                }
            }

            FuzzAssert.Equal(isPartialMatch, fromBuilder.IsPartialMatch(path), $"The collection expression and the constructor disagree on the partial match of {FuzzAssert.Format(path)}");
            FuzzAssert.Equal(isPartialMatch, reversed.IsPartialMatch(path), $"The order of the globs changes the partial match of {FuzzAssert.Format(path)}");

            if (!IsSimpleRelativePath(path))
                continue;

            var index = path.LastIndexOf('/', StringComparison.Ordinal);
            if (index > 0)
            {
                CheckCollectionMatch(collection, fromBuilder, reversed, path[..index], path[(index + 1)..], itemType: null);
                CheckCollectionMatch(collection, fromBuilder, reversed, path[..index], path[(index + 1)..], PathItemType.File);
                CheckCollectionMatch(collection, fromBuilder, reversed, path[..index], path[(index + 1)..], PathItemType.Directory);
            }

            // The enumeration only recurses into the directories that are partial matches
            if (collection.IsMatch(path))
            {
                for (var separator = path.IndexOf('/', StringComparison.Ordinal); separator > 0; separator = path.IndexOf('/', separator + 1, StringComparison.Ordinal))
                {
                    FuzzAssert.True(collection.IsPartialMatch(path[..separator]), $"{FuzzAssert.Format(path)} matches, but its directory {FuzzAssert.Format(path[..separator])} is not a partial match");
                }
            }
        }
    }

    private static void CheckCollectionMatch(GlobCollection collection, GlobCollection fromBuilder, GlobCollection reversed, string directory, string filename, PathItemType? itemType)
    {
        var isMatch = collection.IsMatch(directory, filename, itemType);
        var description = $"{FuzzAssert.Format(directory)} {FuzzAssert.Format(filename)} ({FuzzAssert.Format(itemType)})";
        FuzzAssert.Equal(GetExpectedMatch(collection, directory, filename, itemType), isMatch, $"The collection does not match {description} exactly when an include glob matches it and no exclude glob does");
        FuzzAssert.Equal(isMatch, fromBuilder.IsMatch(directory, filename, itemType), $"The collection expression and the constructor disagree on {description}");
        FuzzAssert.Equal(isMatch, reversed.IsMatch(directory, filename, itemType), $"The order of the globs changes the match of {description}");
    }

    // The documented rule of a collection built from globs, applied to the results of its globs (and to a nested collection
    // by the same rule): a path matches when an include glob matches it and no exclude glob does. A nested collection that only
    // holds exclude globs excludes the paths that one of them matches.
    private static bool GetExpectedMatch(GlobCollection collection, string directory, string filename, PathItemType? itemType)
    {
        var included = false;
        foreach (var item in collection)
        {
            if (GetExpectedMode(item) is GlobMode.Exclude)
            {
                if (IsExcluded(item, directory, filename, itemType))
                    return false;
            }
            else
            {
                included |= item is GlobCollection nested ? GetExpectedMatch(nested, directory, filename, itemType) : item.IsMatch(directory, filename, itemType);
            }
        }

        return included;

        static bool IsExcluded(IGlobEvaluatable item, string directory, string filename, PathItemType? itemType)
        {
            return item is GlobCollection nested ? nested.Any(glob => IsExcluded(glob, directory, filename, itemType)) : item.IsMatch(directory, filename, itemType);
        }
    }

    private static bool GetExpectedPartialMatch(GlobCollection collection, string path)
    {
        foreach (var item in collection)
        {
            if (GetExpectedMode(item) is GlobMode.Exclude)
                continue;

            if (item is GlobCollection nested ? GetExpectedPartialMatch(nested, path) : item.IsPartialMatch(path))
                return true;
        }

        return false;
    }

    // A collection includes unless all its globs exclude
    private static GlobMode GetExpectedMode(IGlobEvaluatable item) => item switch
    {
        GlobCollection collection => collection.Count is 0 || collection.Any(glob => GetExpectedMode(glob) is GlobMode.Include) ? GlobMode.Include : GlobMode.Exclude,
        _ => item.Mode,
    };

    [FuzzTarget("glob-gitignore")]
    [FuzzSeedSource(nameof(GetGitIgnoreSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void GitIgnore(ReadOnlySpan<byte> data)
    {
        var contentBytes = FuzzReader.ReadUntil(ref data, GitIgnoreSeparator);
        var content = FuzzText.Decode(contentBytes);
        var paths = ReadPaths(data);

        var globs = GlobCollection.ParseGitIgnore(content);
        CheckGitIgnoreLoaders(globs, content, contentBytes);
        if (content.Split('\n').Any(line => CountWildcards(line) > MaxWildcards))
            return;

        var withCrLf = content.Contains('\r', StringComparison.Ordinal) ? null : GlobCollection.ParseGitIgnore(content.Replace("\n", "\r\n", StringComparison.Ordinal));
        var withBom = content.StartsWith('\uFEFF', StringComparison.Ordinal) ? null : GlobCollection.ParseGitIgnore("\uFEFF" + content);
        foreach (var path in paths)
        {
            _ = globs.IsMatch(path);
            _ = globs.IsPartialMatch(path);
            var isDirectory = path.EndsWith('/', StringComparison.Ordinal);
            var itemPath = isDirectory ? path[..^1] : path;
            if (!IsSimpleRelativePath(itemPath))
                continue;

            var itemType = isDirectory ? PathItemType.Directory : PathItemType.File;
            var index = itemPath.LastIndexOf('/', StringComparison.Ordinal);
            var directory = index < 0 ? "" : itemPath[..index];
            var name = itemPath[(index + 1)..];
            var isIgnored = globs.IsMatch(directory, name, itemType);
            FuzzAssert.Equal(isIgnored, globs.IsMatch(itemPath.AsSpan(), [], itemType), $"Splitting {FuzzAssert.Format(itemPath)} into a directory and a file name changes the match");

            if (withCrLf is not null)
            {
                FuzzAssert.Equal(isIgnored, withCrLf.IsMatch(directory, name, itemType), $"CRLF line endings change the match of {FuzzAssert.Format(path)}");
            }

            if (withBom is not null)
            {
                FuzzAssert.Equal(isIgnored, withBom.IsMatch(directory, name, itemType), $"A byte order mark changes the match of {FuzzAssert.Format(path)}");
            }

            // git cannot re-include a path whose parent directory is excluded
            if (!isIgnored)
            {
                for (var separator = itemPath.IndexOf('/', StringComparison.Ordinal); separator > 0; separator = itemPath.IndexOf('/', separator + 1, StringComparison.Ordinal))
                {
                    var ancestor = itemPath[..separator];
                    FuzzAssert.False(globs.IsMatch(ancestor.AsSpan(), [], PathItemType.Directory), $"{FuzzAssert.Format(path)} is not ignored, but its directory {FuzzAssert.Format(ancestor)} is");
                }
            }
        }
    }

    // flags (bit 0: ignore the case), the base directory, a line feed, the gitignore content, a 0 byte, then the paths, which are
    // relative to the base directory
    [FuzzTarget("glob-gitignore-base-directory")]
    [FuzzSeedSource(nameof(GetGitIgnoreBaseDirectorySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void GitIgnoreBaseDirectory(byte flags, ReadOnlySpan<byte> data)
    {
        var options = (flags & 1) is 0 ? GlobOptions.None : GlobOptions.IgnoreCase;
        var baseDirectory = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var content = FuzzText.Decode(FuzzReader.ReadUntil(ref data, GitIgnoreSeparator));
        var paths = ReadPaths(data);
        if (content.Split('\n').Any(line => CountWildcards(line) > MaxWildcards))
            return;

        var atRoot = GlobCollection.ParseGitIgnore(content, baseDirectory: null, options);
        var globs = GlobCollection.ParseGitIgnore(content, baseDirectory, options);
        AssertSameGlobs(atRoot, globs, "A base directory");
        foreach (var path in paths)
        {
            _ = globs.IsMatch(path);
            _ = globs.IsPartialMatch(path);
            var itemType = path.EndsWith('/', StringComparison.Ordinal) ? PathItemType.Directory : PathItemType.File;
            var itemPath = itemType is PathItemType.Directory ? path[..^1] : path;
            if (!IsSimpleRelativePath(itemPath))
                continue;

            // The last rule that matches the path decides, unless one of its directories is excluded
            var isIgnored = false;
            for (var separator = itemPath.IndexOf('/', StringComparison.Ordinal); separator > 0 && !isIgnored; separator = itemPath.IndexOf('/', separator + 1, StringComparison.Ordinal))
            {
                isIgnored = IsLastMatchInclude(atRoot, itemPath[..separator], PathItemType.Directory);
            }

            isIgnored = isIgnored || IsLastMatchInclude(atRoot, itemPath, itemType);
            FuzzAssert.Equal(isIgnored, atRoot.IsMatch(itemPath, [], itemType), $"The content does not match {FuzzAssert.Format(path)} as its last matching rule does");

            if (IsSimpleRelativePath(baseDirectory))
            {
                FuzzAssert.Equal(isIgnored, globs.IsMatch(baseDirectory + "/" + itemPath, [], itemType), $"The base directory changes the match of {FuzzAssert.Format(path)}");
                var otherCase = baseDirectory.ToUpperInvariant();
                if (options is GlobOptions.IgnoreCase && otherCase.Equals(baseDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    FuzzAssert.Equal(isIgnored, globs.IsMatch(otherCase + "/" + itemPath, [], itemType), $"The case of the base directory changes the match of {FuzzAssert.Format(path)}");
                }

                if (isIgnored)
                {
                    FuzzAssert.True(globs.IsPartialMatch(baseDirectory), $"{FuzzAssert.Format(path)} is ignored, but the base directory is not a partial match");
                }
            }
        }

        static bool IsLastMatchInclude(GlobCollection globs, string path, PathItemType itemType)
        {
            for (var i = globs.Count - 1; i >= 0; i--)
            {
                if (globs[i].IsMatch(path, [], itemType))
                    return globs[i].Mode is GlobMode.Include;
            }

            return false;
        }
    }

    // Walking the directories of a path and evaluating the whole path must agree. The input is the .gitignore file of the
    // root, a 0 byte, the .gitignore file of the "src" directory, a 0 byte, then the paths.
    [FuzzTarget("glob-gitignore-directory")]
    [FuzzSeedSource(nameof(GetGitIgnoreDirectorySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void GitIgnoreDirectories(ReadOnlySpan<byte> data)
    {
        var rootContent = FuzzReader.ReadUntil(ref data, GitIgnoreSeparator).ToArray();
        var nestedContent = FuzzReader.ReadUntil(ref data, GitIgnoreSeparator).ToArray();
        var paths = ReadPaths(data);
        if (FuzzText.Decode(rootContent).Split('\n').Concat(FuzzText.Decode(nestedContent).Split('\n')).Any(line => CountWildcards(line) > MaxWildcards))
            return;

        var rootDirectory = Directory.CreateTempSubdirectory("mfw-globbing-fuzz-");
        try
        {
            File.WriteAllBytes(Path.Combine(rootDirectory.FullName, ".gitignore"), rootContent);
            rootDirectory.CreateSubdirectory("src");
            File.WriteAllBytes(Path.Combine(rootDirectory.FullName, "src", ".gitignore"), nestedContent);

            var matcher = new GitIgnoreMatcher(rootDirectory.FullName);
            foreach (var path in paths)
            {
                var isDirectory = path.EndsWith('/', StringComparison.Ordinal);
                var itemPath = isDirectory ? path[..^1] : path;
                if (!IsSimpleRelativePath(itemPath))
                    continue;

                // On Windows, 'c:a' is relative to the current directory of a drive, and the matcher rejects it
                var itemType = isDirectory ? PathItemType.Directory : PathItemType.File;
                var segments = itemPath.Split('/');
                if (segments.Any(Path.IsPathRooted))
                    continue;

                var directory = matcher.GetDirectory([]);
                var isIgnored = false;
                for (var i = 0; i < segments.Length - 1 && !isIgnored; i++)
                {
                    isIgnored = directory.IsIgnored(segments[i], PathItemType.Directory);
                    directory = directory.GetSubdirectory(segments[i]);
                }

                if (!isIgnored)
                {
                    isIgnored = directory.IsIgnored(segments[^1], itemType);
                    var fromPath = matcher.GetDirectory(string.Join('/', segments[..^1]));
                    FuzzAssert.Equal(isIgnored, fromPath.IsIgnored(segments[^1], itemType), $"The directory of {FuzzAssert.Format(path)} and the directory reached from the root disagree");
                }

                FuzzAssert.Equal(matcher.IsIgnored(itemPath.AsSpan(), itemType), isIgnored, $"Walking the directories changes whether {FuzzAssert.Format(path)} is ignored");
            }
        }
        finally
        {
            rootDirectory.Delete(recursive: true);
        }
    }

    // The config file of the repository. A setting written after the content must be read whatever the content is, once a blank
    // line ended the value that the content may leave open.
    [FuzzTarget("glob-git-config")]
    [FuzzSeedSource(nameof(GetGitConfigSeeds))]
    [FuzzDictionary(nameof(GitConfigTokens))]
    internal static void GitConfig(ReadOnlySpan<byte> data)
    {
        var content = data.ToArray();
        var rootDirectory = Directory.CreateTempSubdirectory("mfw-globbing-fuzz-");
        try
        {
            File.WriteAllText(Path.Combine(rootDirectory.FullName, ".gitignore"), "a");
            rootDirectory.CreateSubdirectory(".git");

            var isIgnoreCase = IsIgnoreCase(content);
            FuzzAssert.Equal(isIgnoreCase, IsIgnoreCase([.. content, .. "\n\n[other]\n\tignorecase = true\n[core \"name\"]\n\tignorecase\n"u8]), "The settings of the other sections change the result");
            FuzzAssert.True(IsIgnoreCase([.. content, .. "\n\n[core]\n\tignorecase = true\n"u8]), "The last setting is true, but the case is not ignored");
            FuzzAssert.True(IsIgnoreCase([.. content, .. "\n\n[core]\n\tignorecase = false\n\tignorecase = t\\\nr\\\r\nue # comment\\\n"u8]), "The last setting is true on several lines, but the case is not ignored");
            FuzzAssert.False(IsIgnoreCase([.. content, .. "\n\n[core]\n\tignorecase = false\n"u8]), "The last setting is false, but the case is ignored");
        }
        finally
        {
            rootDirectory.Delete(recursive: true);
        }

        bool IsIgnoreCase(byte[] config)
        {
            File.WriteAllBytes(Path.Combine(rootDirectory.FullName, ".git", "config"), config);
            var matcher = new GitIgnoreMatcher(rootDirectory.FullName);
            FuzzAssert.True(matcher.IsIgnored("a", PathItemType.File), "The setting changes a match with the same case");
            return matcher.IsIgnored("A", PathItemType.File);
        }
    }

    // flags (dialect and options, as glob-parse-match), the number of times the units are repeated, the unit and the end of the
    // pattern, then the unit and the end of the path, one per line. The fuzzer reports an input that takes too long.
    [FuzzTarget("glob-long-input")]
    [FuzzSeedSource(nameof(GetLongInputSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void LongInput(byte flags, byte patternCount, byte pathCount, ReadOnlySpan<byte> data)
    {
        var dialect = Dialects[flags % Dialects.Length];
        var options = (GlobOptions)((flags / Dialects.Length) % 4);
        var pattern = Repeat(FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n')), patternCount, MaxLongPatternLength) + FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var path = Repeat(FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n')), pathCount, MaxLongPathLength) + FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        if (pattern.Length > MaxLongPatternLength || path.Length > MaxLongPathLength)
            return;

        var glob = Parse(pattern, dialect, options);
        if (glob is null)
            return;

        var isMatch = glob.IsMatch(path);
        _ = glob.IsPartialMatch(path);
        if (glob.Mode is GlobMode.Exclude)
        {
            var collection = new GlobCollection(Glob.Parse("**/*", GlobDialect.Standard, GlobOptions.MatchLeadingDot), glob);
            _ = collection.IsPartialMatch(path);
            FuzzAssert.False(isMatch && collection.IsMatch(path), "The collection matches a path that its exclude pattern matches");
        }

        var separator = path.LastIndexOf('/', StringComparison.Ordinal);
        if (separator > 0 && dialect is not GlobDialect.Posix && IsSimpleRelativePath(path))
        {
            FuzzAssert.Equal(isMatch, glob.IsMatch(path[..separator], path[(separator + 1)..]), "Splitting the path into a directory and a file name changes the match");
            if (isMatch)
            {
                FuzzAssert.True(glob.IsPartialMatch(path[..separator]), "The path matches, but its directory is not a partial match");
            }
        }

        static string Repeat(string unit, int count, int maxLength)
        {
            return unit.Length is 0 ? "" : string.Concat(Enumerable.Repeat(unit, Math.Min(count, maxLength / unit.Length)));
        }
    }

    // flags (bit 0: allow a leading dot), the pattern, a line feed, then the paths. The reference matcher tries every position of
    // the pattern at the same time, segment by segment then character by character, so it does not need to backtrack.
    [FuzzTarget("glob-reference")]
    [FuzzSeedSource(nameof(GetReferenceSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Reference(byte flags, ReadOnlySpan<byte> data)
    {
        var matchLeadingDot = (flags & 1) is not 0;
        var pattern = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var paths = ReadPaths(data);
        if (!pattern.All(c => char.IsAsciiLetterOrDigit(c) || c is '*' or '?' or '.' or '/' or '{' or '}' or ',') || !IsSimpleRelativePath(pattern))
            return;

        // The reference only knows a '**' that is a whole segment
        var patternSegments = pattern.Split('/');
        if (patternSegments.Any(segment => segment is not "**" && segment.Contains("**", StringComparison.Ordinal)))
            return;

        // and braces that make a whole segment, such as '{.a,b*}'
        if (patternSegments.Any(segment => segment.AsSpan().ContainsAny("{},") && !IsAlternation(segment)))
            return;

        if (!Glob.TryParse(pattern, GlobDialect.Standard, matchLeadingDot ? GlobOptions.MatchLeadingDot : GlobOptions.None, out var glob))
            return;

        var exclude = Glob.Parse("!" + pattern, GlobDialect.Standard, matchLeadingDot ? GlobOptions.MatchLeadingDot : GlobOptions.None);
        var collection = new GlobCollection(Glob.Parse("**", GlobDialect.Standard, GlobOptions.MatchLeadingDot), exclude);
        var ignoreCase = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase | (matchLeadingDot ? GlobOptions.MatchLeadingDot : GlobOptions.None));
        var lowerPatternSegments = ToAsciiLower(pattern).Split('/');
        foreach (var path in paths)
        {
            if (!IsSimpleRelativePath(path))
                continue;

            // The pattern only holds ASCII characters, which are only equal to ASCII ones when the case is ignored
            var expectedIgnoreCase = GetReferenceStates(lowerPatternSegments, ToAsciiLower(path).Split('/'), matchLeadingDot)[^1];
            FuzzAssert.Equal(expectedIgnoreCase, ignoreCase.IsMatch(path, [], PathItemType.File), $"The glob that ignores the case and the reference disagree on {FuzzAssert.Format(path)}");
            FuzzAssert.Equal(expectedIgnoreCase, ignoreCase.IsMatch(path), $"The glob that ignores the case and the reference disagree on the whole path {FuzzAssert.Format(path)}");

            var segments = path.Split('/');
            var expected = GetReferenceStates(patternSegments, segments, matchLeadingDot)[^1];
            FuzzAssert.Equal(expected, glob.IsMatch(path, [], PathItemType.File), $"The glob and the reference disagree on {FuzzAssert.Format(path)}");
            FuzzAssert.Equal(expected, glob.IsMatch(path), $"The glob and the reference disagree on the whole path {FuzzAssert.Format(path)}");
            FuzzAssert.Equal(!expected, collection.IsMatch(path, [], PathItemType.File), $"The exclude glob and the reference disagree on {FuzzAssert.Format(path)}");
            for (var length = 1; length < segments.Length; length++)
            {
                var directory = string.Join('/', segments[..length]);
                if (GetReferenceStates(patternSegments, segments[..length], matchLeadingDot).AsSpan()[..^1].Contains(true))
                {
                    FuzzAssert.True(glob.IsPartialMatch(directory), $"The rest of the pattern can match below {FuzzAssert.Format(directory)}, which is not a partial match");
                }

                if (!collection.IsPartialMatch(directory))
                {
                    FuzzAssert.True(expected, $"{FuzzAssert.Format(directory)} is skipped, but {FuzzAssert.Format(path)} is not excluded");
                }
            }
        }
    }

    // Whether the segment is made of several alternatives that are not empty and do not hold other braces
    private static bool IsAlternation(string segment)
    {
        return segment is ['{', .. var alternatives, '}']
            && !alternatives.AsSpan().ContainsAny("{}")
            && alternatives.Contains(',', StringComparison.Ordinal)
            && !alternatives.Split(',').Contains("");
    }

    private static string ToAsciiLower(string value) => string.Concat(value.Select(c => char.IsAscii(c) ? char.ToLowerInvariant(c) : c));

    // Whether the segments are matched by the first segments of the pattern, for each number of segments of the pattern
    private static bool[] GetReferenceStates(string[] patternSegments, string[] segments, bool matchLeadingDot)
    {
        var states = new bool[patternSegments.Length + 1];
        states[0] = true;
        SkipRecursiveWildcards(states);
        foreach (var segment in segments)
        {
            var next = new bool[states.Length];
            for (var i = 0; i < patternSegments.Length; i++)
            {
                if (!states[i])
                    continue;

                if (patternSegments[i] is "**")
                {
                    if (matchLeadingDot || segment[0] is not '.')
                    {
                        // A trailing '**' consumes at least one segment, so the pattern only ends after one
                        next[i] = true;
                        next[i + 1] |= i == patternSegments.Length - 1;
                    }
                }
                else if (IsSegmentMatch(patternSegments[i], segment, matchLeadingDot))
                {
                    next[i + 1] = true;
                }
            }

            states = next;
            SkipRecursiveWildcards(states);
        }

        return states;

        void SkipRecursiveWildcards(bool[] states)
        {
            for (var i = 0; i < patternSegments.Length - 1; i++)
            {
                states[i + 1] |= states[i] && patternSegments[i] is "**";
            }
        }

        static bool IsSegmentMatch(string pattern, string segment, bool matchLeadingDot)
        {
            if (pattern is ['{', .. var alternatives, '}'])
                return alternatives.Split(',').Any(alternative => IsSegmentMatch(alternative, segment, matchLeadingDot));

            if (!matchLeadingDot && segment[0] is '.' && pattern[0] is not '.')
                return false;

            var states = new bool[pattern.Length + 1];
            states[0] = true;
            SkipWildcards(states);
            foreach (var c in segment)
            {
                var next = new bool[states.Length];
                for (var i = 0; i < pattern.Length; i++)
                {
                    if (states[i])
                    {
                        next[i] |= pattern[i] is '*';
                        next[i + 1] |= pattern[i] is '?' || pattern[i] == c;
                    }
                }

                states = next;
                SkipWildcards(states);
            }

            return states[^1];

            void SkipWildcards(bool[] states)
            {
                for (var i = 0; i < pattern.Length; i++)
                {
                    states[i + 1] |= states[i] && pattern[i] is '*';
                }
            }
        }
    }

    // flags (dialect and options, as glob-parse-match), kind (0: one collection of the patterns, 1: the first pattern, 2: gitignore
    // content), the base directory of the gitignore content, a line feed, then the patterns, one per line
    [FuzzTarget("glob-enumerate")]
    [FuzzSeedSource(nameof(GetEnumerateSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Enumerate(byte flags, byte kind, ReadOnlySpan<byte> data)
    {
        var dialect = Dialects[flags % Dialects.Length];
        var options = (GlobOptions)((flags / Dialects.Length) % 4);
        var baseDirectory = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var content = FuzzText.Decode(data);
        var patterns = content.Split('\n');
        if (patterns.Any(pattern => CountWildcards(pattern) > MaxWildcards))
            return;

        IGlobEvaluatable glob;
        if (kind % 3 is 2)
        {
            glob = GlobCollection.ParseGitIgnore(content, baseDirectory, options & GlobOptions.IgnoreCase);
        }
        else
        {
            var globs = new List<IGlobEvaluatable>();
            foreach (var pattern in patterns.Take(MaxCollectionGlobs))
            {
                if (Glob.TryParse(pattern, dialect, options, out var item))
                {
                    globs.Add(item);
                }
            }

            if (globs.Count is 0)
                return;

            glob = kind % 3 is 0 ? new GlobCollection([.. globs]) : globs[0];
        }

        // An absolute pattern can lead anywhere on the computer
        var root = Tree.Value.FullName;
        var enumerationOptions = new GlobEnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None, StayInDirectory = true };
        var entries = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(path => (Path: Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'), Type: Directory.Exists(path) ? PathItemType.Directory : PathItemType.File))
            .ToArray();

        // A pattern that excludes, on its own, matches the paths it excludes
        var expected = entries
            .Where(entry => entry.Type is PathItemType.Directory ? glob.CanMatchDirectories : glob.CanMatchFiles)
            .Where(entry => glob.IsMatch(entry.Path, [], entry.Type))
            .ToArray();
        AssertSamePaths(expected.Select(entry => entry.Path), glob.EnumerateFileSystemEntries(root, GlobPathFormat.RelativePath, enumerationOptions), nameof(GlobExtensions.EnumerateFileSystemEntries));
        AssertSamePaths(expected.Where(entry => entry.Type is PathItemType.File).Select(entry => entry.Path), glob.EnumerateFiles(root, GlobPathFormat.RelativePath, enumerationOptions), nameof(GlobExtensions.EnumerateFiles));

        static void AssertSamePaths(IEnumerable<string> expected, IEnumerable<string> actual, string method)
        {
            FuzzAssert.Equal(
                string.Join('\n', expected.Order(StringComparer.Ordinal)),
                string.Join('\n', actual.Select(path => path.Replace(Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal)),
                $"{method} does not return the entries that IsMatch accepts");
        }
    }

    // The targets only read the tree, so it is created once
    private static DirectoryInfo CreateTree()
    {
        var root = Directory.CreateTempSubdirectory("mfw-globbing-fuzz-tree-");
        foreach (var file in TreeFiles)
        {
            var path = Path.Combine(root.FullName, file);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => root.Delete(recursive: true);
        return root;
    }

    private static void CheckGitIgnoreLoaders(GlobCollection globs, string content, ReadOnlySpan<byte> contentBytes)
    {
        AssertSameGlobs(globs, GlobCollection.LoadGitIgnoreAsync(new StringReader(content)).GetAwaiter().GetResult(), "Loading the content from a TextReader");
        if (!Utf8.IsValid(contentBytes))
            return;

        AssertSameGlobs(globs, LoadFromStream([.. contentBytes]), "Loading the UTF-8 content from a Stream");

        // The byte order mark of the encoding is the one git skips, so a U+FEFF that follows it belongs to the first entry
        var withBom = GlobCollection.ParseGitIgnore("\uFEFF" + content);
        foreach (var encoding in (Encoding[])[Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32])
        {
            AssertSameGlobs(withBom, LoadFromStream([.. encoding.GetPreamble(), .. encoding.GetBytes(content)]), $"Loading the content from a Stream encoded as {encoding.WebName} with a byte order mark");
        }

        static GlobCollection LoadFromStream(byte[] bytes) => LoadFromStreamAsync(bytes).GetAwaiter().GetResult();

        static async Task<GlobCollection> LoadFromStreamAsync(byte[] bytes)
        {
            await using var stream = new MemoryStream(bytes);
            return await GlobCollection.LoadGitIgnoreAsync(stream).ConfigureAwait(false);
        }
    }

    private static void AssertSameGlobs(GlobCollection expected, GlobCollection actual, string description)
    {
        FuzzAssert.Equal(expected.Count, actual.Count, $"{description} gives a different number of globs");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.Equal(expected[i].ToString(), actual[i].ToString(), $"{description} gives a different glob at index {i}");
            FuzzAssert.Equal(expected[i].Mode, actual[i].Mode, $"{description} gives a glob of a different mode at index {i}");
        }
    }

    private static Glob? Parse(string pattern, GlobDialect dialect, GlobOptions options)
    {
        Glob? glob;
        try
        {
            glob = Glob.Parse(pattern, dialect, options);
        }
        catch (ArgumentException)
        {
            glob = null;
        }

        FuzzAssert.Equal(glob is not null, Glob.TryParse(pattern, dialect, options, out var tryParsed), "Parse and TryParse disagree");
        FuzzAssert.Equal(glob is not null, Glob.TryParse(pattern.AsSpan(), dialect, options, out _), "Parse and TryParse(ReadOnlySpan<char>) disagree");
        if (glob is not null)
        {
            FuzzAssert.Equal(glob.ToString(), tryParsed!.ToString(), "Parse and TryParse give different globs");
        }

        return glob;
    }

    private static List<string> ReadPaths(ReadOnlySpan<byte> data)
    {
        var paths = new List<string>();
        while (!data.IsEmpty && paths.Count < MaxPaths)
        {
            var path = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
            if (path.Length <= MaxPathLength)
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    private static int CountWildcards(string pattern) => pattern.Count(c => c is '*');

    // A path the file system enumeration can produce: relative, without empty, '.' or '..' segments, and without '\'
    // unless the dialect reads it as an ordinary character
    private static bool IsSimpleRelativePath(string path, bool allowBackslash = false)
    {
        if (path.Length == 0 || (!allowBackslash && path.Contains('\\', StringComparison.Ordinal)))
            return false;

        foreach (var segment in path.Split('/'))
        {
            if (segment is "" or "." or "..")
                return false;
        }

        return true;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetParseAndMatchSeeds()
    {
        string[] standardPatterns = ["src/**/*.txt", "**/*.cs", "*.{cs,vb}", "{a,b}/**/c?", "!**/bin/", "a/**/", "[a-c]*.md", "[!a]*", "a\\*b", "\\{a,b\\}", ".*", "**/.git/**", "a/b/c", "**", "*"];
        string[] standardPaths = ["src/a/b.txt", "a.cs", "a/b/c.cs", "a.vb", "b/x/c1", "bin/", "x/bin/", "a/b/", "b.md", ".hidden", "a*b", "{a,b}", ".git/config", "a/b/c"];
        foreach (var pattern in standardPatterns)
        {
            yield return CreateSeed("standard " + pattern, GlobDialect.Standard, GlobOptions.None, pattern, standardPaths);
            yield return CreateSeed("standard ignore-case leading-dot " + pattern, GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot, pattern, standardPaths);
        }

        // A '**' followed by the last segment checks the leading dots of every segment of the path at once
        string[] trailingRecursivePatterns = ["**/[Bb]in", "**/*.{cs,csproj}", "**/Glob*[A-Z]*.cs", "a/**/b", "**/*.txt"];
        string[] dotPaths = [".hidden/a.cs", "a/.b/c.cs", "a.b/Bin", "x/.txt", "a/x/b", "a/.x/b", "src/GlobX.cs", "y/bin/"];
        foreach (var pattern in trailingRecursivePatterns)
        {
            yield return CreateSeed("standard dots " + pattern, GlobDialect.Standard, GlobOptions.None, pattern, dotPaths);
            yield return CreateSeed("standard dots ignore-case " + pattern, GlobDialect.Standard, GlobOptions.IgnoreCase, pattern, dotPaths);
        }

        // fnmatch-conformance.txt rows are "pattern<TAB>text<TAB>Posix result<TAB>PosixPath result"
        var fnmatch = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using (var reader = new StringReader(FuzzResources.ReadText(typeof(GlobbingFuzzTargets).Assembly, "fnmatch-conformance.txt")))
        {
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split('\t');
                if (!fnmatch.TryGetValue(parts[0], out var texts))
                {
                    texts = [];
                    fnmatch.Add(parts[0], texts);
                }

                texts.Add(parts[1]);
            }
        }

        var index = 0;
        foreach (var (pattern, texts) in fnmatch)
        {
            // The same pattern in another dialect still exercises the parser and the matcher
            var dialect = (index++ % 3) switch
            {
                0 => GlobDialect.Posix,
                1 => GlobDialect.PosixPath,
                _ => GlobDialect.Standard,
            };

            yield return CreateSeed("fnmatch " + pattern, dialect, GlobOptions.None, pattern, texts);
        }

        using var msbuild = FuzzResources.ReadJson(typeof(GlobbingFuzzTargets).Assembly, "msbuild-conformance.json");
        var files = msbuild.RootElement.GetProperty("files").EnumerateArray().Select(file => file.GetString()!).ToArray();
        foreach (var testCase in msbuild.RootElement.GetProperty("cases").EnumerateArray())
        {
            var pattern = testCase.GetProperty("pattern").GetString()!;
            var matches = testCase.GetProperty("matches").EnumerateArray().Select(item => files[item.GetInt32()]);
            yield return CreateSeed("msbuild " + pattern, GlobDialect.MSBuild, GlobOptions.IgnoreCase, pattern, [.. matches.Concat(files.Take(3)).Distinct(StringComparer.Ordinal).Take(MaxPaths)]);
        }

        using var gitLab = FuzzResources.ReadJson(typeof(GlobbingFuzzTargets).Assembly, "gitlab-codeowners-conformance.json");
        var gitLabPaths = gitLab.RootElement.GetProperty("paths").EnumerateArray().Select(path => path.GetString()!).ToArray();
        foreach (var testCase in gitLab.RootElement.GetProperty("cases").EnumerateArray())
        {
            var pattern = testCase.GetProperty("pattern").GetString()!;
            var matches = testCase.GetProperty("matches").EnumerateArray().Select(item => gitLabPaths[item.GetInt32()]);
            yield return CreateSeed("gitlab-codeowners " + pattern, GlobDialect.GitLabCodeOwners, GlobOptions.None, pattern, [.. matches.Concat(gitLabPaths.Take(3)).Distinct(StringComparer.Ordinal).Take(MaxPaths)]);
        }

        // The examples of the GitHub documentation
        string[] gitHubPatterns = ["*", "*.js", "*.go", "/build/logs/", "docs/*", "apps/", "/docs/", "/scripts/", "**/logs", "/apps/", "/apps/github", "[abc].txt", "!a", "\\#a", "a/**/b", "***"];
        string[] gitHubPaths = ["README.md", "src/app.js", "build/logs/a/b.log", "docs/getting-started.md", "docs/build-app/troubleshooting.md", "src/apps/a.js", "deeply/nested/logs/a", "apps/github/a.js", "[abc].txt", "a.txt"];
        foreach (var pattern in gitHubPatterns)
        {
            yield return CreateSeed("github-codeowners " + pattern, GlobDialect.GitHubCodeOwners, GlobOptions.None, pattern, gitHubPaths);
            yield return CreateSeed("github-codeowners ignore-case " + pattern, GlobDialect.GitHubCodeOwners, GlobOptions.IgnoreCase, pattern, gitHubPaths);
        }

        // A '\' is an ordinary character of the paths of a git repository, on every OS
        string[] backslashPatterns = ["docs/*", "/a/", "*x.md", "a?b.md", "a\\\\b.md", "/a\\\\b/"];
        string[] backslashPaths = ["docs/a\\b.md", "a\\b.md", "a\\bx.md", "a\\b/c.md", "a/b.md"];
        foreach (var pattern in backslashPatterns)
        {
            yield return CreateSeed("github-codeowners backslash " + pattern, GlobDialect.GitHubCodeOwners, GlobOptions.None, pattern, backslashPaths);
            yield return CreateSeed("gitlab-codeowners backslash " + pattern, GlobDialect.GitLabCodeOwners, GlobOptions.None, pattern, backslashPaths);
        }
    }

    private static (string Name, byte[] Data) CreateSeed(string name, GlobDialect dialect, GlobOptions options, string pattern, IEnumerable<string> paths)
    {
        var flags = (byte)((int)dialect + (Dialects.Length * (int)options));
        return FuzzSeed.FromText(name, [flags], pattern + "\n" + string.Join('\n', paths.Take(MaxPaths)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCollectionSeeds()
    {
        string[] patterns = ["**/*.txt", "!temp/**/*", "src/**/*.cs", "!**/bin/", "*.{cs,vb}", "!*.g.cs", "a/**/", "[a-c]*.md", "!b*", "**/.git/**", ".*", "a/b/c", "**", "!**/obj/**"];
        string[] paths = ["a.txt", "temp/a.txt", "src/a/b.cs", "src/a.g.cs", "bin/", "x/bin/a.cs", "a/b/c", "b.md"];
        var index = 0;
        for (var start = 0; start < patterns.Length; start++)
        {
            var group = Enumerable.Range(start, 2 + (start % 4)).Select(i => patterns[i % patterns.Length]);
            foreach (var dialect in (GlobDialect[])[GlobDialect.Standard, GlobDialect.Git, GlobDialect.MSBuild, GlobDialect.PosixPath])
            {
                var options = (GlobOptions)(index % 4);

                // No nesting, the first and third globs nested, the second glob nested with a dialect per glob
                var structure = (index % 3) switch
                {
                    0 => 0,
                    1 => 0b101,
                    _ => 0x40 | 0b10,
                };

                var flags = (byte)((int)dialect + (Dialects.Length * (int)options));
                var text = new StringBuilder().AppendJoin('\n', group).Append('\0').AppendJoin('\n', paths).ToString();
                yield return FuzzSeed.FromText(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"collection-{index:D3}"), [flags, (byte)structure], text);
                index++;
            }
        }

        // A collection is indexed when it holds enough patterns of a mode
        string[] indexedPatterns = ["**/*", "!**/bin/**", "!**/obj/**", "!**/*.g.cs", "!**/[Tt]emp/**", "!**/_*", "!src/a.cs", "!.git/", "*.txt", "src/**", "**/a.b", "**/[bx]*"];
        foreach (var options in (GlobOptions[])[GlobOptions.None, GlobOptions.IgnoreCase, GlobOptions.MatchLeadingDot])
        {
            var text = new StringBuilder().AppendJoin('\n', indexedPatterns).Append('\0').AppendJoin('\n', (string[])["src/BIN/a.cs", "a/obj/b", "src/a.g.cs", "_x", "Src/a.cs", ".git/config", "x/temp/y", "a/b/a.b"]).ToString();
            yield return FuzzSeed.FromText("collection-indexed-" + options, [(byte)((int)GlobDialect.Standard + (Dialects.Length * (int)options)), 0b10], text);
        }

        // The patterns of the MSBuild conformance cases, a few at a time
        using var msbuild = FuzzResources.ReadJson(typeof(GlobbingFuzzTargets).Assembly, "msbuild-conformance.json");
        var files = msbuild.RootElement.GetProperty("files").EnumerateArray().Select(file => file.GetString()).ToArray();
        var cases = msbuild.RootElement.GetProperty("cases").EnumerateArray().Select(testCase => testCase.GetProperty("pattern").GetString()).ToArray();
        var msbuildFlags = (byte)((int)GlobDialect.MSBuild + (Dialects.Length * (int)GlobOptions.IgnoreCase));
        for (var start = 0; start < cases.Length; start += 3)
        {
            var text = new StringBuilder().AppendJoin('\n', cases.Skip(start).Take(3)).Append('\0').AppendJoin('\n', files.Skip(start % files.Length).Take(MaxPaths)).ToString();
            yield return FuzzSeed.FromText(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"collection-msbuild-{start:D3}"), [msbuildFlags, (byte)(start % 8)], text);
        }
    }

    private static IEnumerable<string> GitConfigTokens() => ["[core]", "[core \"", "[other]", "ignorecase", "=", "true", "false", "yes", "no", "on", "off", "1", "0", "#", ";", "\"", "\\", "\\\n", "\r\n", "\n"];

    private static IEnumerable<(string Name, byte[] Data)> GetGitConfigSeeds()
    {
        string[] configs =
        [
            "",
            "[core]\n\trepositoryformatversion = 0\n\tfilemode = false\n\tbare = false\n\tignorecase = true\n[remote \"origin\"]\n\turl = https://example.com/a.git\n",
            "[core]\r\n\tignorecase = false\r\n",
            "[core]\n\tIgnoreCase = \"yes\" ; comment\n",
            "[CORE] ignorecase = on # comment",
            "[core]\n\tignorecase # comment = false\n",
            "[core]\n\teditor = a \\\nignorecase = true\n",
            "[core]\n\teditor = \"a#\\\n\" \\\nignorecase = 1\n",
            "[core]\n\t# C:\\src\\\n\tignorecase = true\n",
            "[core]\n\teditor = \"a \\",
            "[core \"a]\n\tignorecase = true",
        ];
        for (var i = 0; i < configs.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"git-config-{i:D2}"), configs[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLongInputSeeds()
    {
        (string Name, GlobDialect Dialect, string Unit, string End, string PathUnit, string PathEnd)[] inputs =
        [
            ("recursive-wildcards", GlobDialect.Standard, "**/a/", "b", "a/", "b"),
            ("excluded-recursive-wildcards", GlobDialect.Standard, "", "!**/a/**/a/**/a/**/a/**/a/**/b/**", "a/", "a"),
            ("wildcards", GlobDialect.Standard, "*a", "b", "a", ""),
            ("wildcards-character-sets", GlobDialect.Standard, "*[a]b", "[c]", "ab", "c"),
            ("character-sets", GlobDialect.Standard, "[a]b", "*", "ab", "c"),
            ("wildcards-unknown-end", GlobDialect.Standard, "*a", "[bc]", "a", ""),
            ("recursive-wildcards-unknown-end", GlobDialect.Standard, "**/a/", "[bc]", "a/", "d"),
            ("alternations", GlobDialect.Standard, "{a,b}", "", "a", ""),
            ("alternation-wildcards", GlobDialect.Standard, "*{a,aa}", "c", "a", "b"),
            ("nested-braces", GlobDialect.Standard, "{a,", "", "a", ""),
            ("expanded-braces", GlobDialect.Standard, "{a/}", "b", "a/", "b"),
            ("expanded-braces-shared-name", GlobDialect.Standard, "x?*", "{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}", "xy", "b/b"),
            ("expanded-braces-shared-segments", GlobDialect.Standard, "a?/", "{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}**/./.b/../*", "ab/", "a/bbbbbb/c"),
            ("posix-unterminated-brackets", GlobDialect.Posix, "[a", "", "[a", ""),
            ("posix-unterminated-classes", GlobDialect.PosixPath, "[[:alpha:]", "", "[a", ""),
            ("git-unterminated-classes", GlobDialect.Git, "[:", "", "[:", ""),
            ("git-classes-before-a-bracket", GlobDialect.Git, "[[:", "a]", "[:", "a"),
            ("git-recursive-wildcards", GlobDialect.Git, "**/a/", "", "a/", ""),
            ("msbuild-recursive-wildcards", GlobDialect.MSBuild, "**\\a\\", "*.cs", "a/", "a.cs"),
            ("recursive-wildcards-leading-dot", GlobDialect.Standard, "", "**/a/**/*.cs", "a/", ".b/a.cs"),
            ("trailing-recursive-wildcard-leading-dot", GlobDialect.Standard, "", "**/a/**", "a/", ".b"),
            ("posix-wildcards", GlobDialect.Posix, "", "*/a/*.b/*", "/a", ""),
            ("codeowners-two-recursive-wildcards", GlobDialect.GitHubCodeOwners, "", "**/a/**/b", "a/", "x"),
            ("codeowners-recursive-wildcards", GlobDialect.GitHubCodeOwners, "a/**/", "a", "a/", "b"),
        ];
        foreach (var (name, dialect, unit, end, pathUnit, pathEnd) in inputs)
        {
            foreach (var (count, countName) in ((byte, string)[])[(3, "short"), (100, "long"), (255, "longest")])
            {
                yield return FuzzSeed.FromText(name + "-" + countName, [(byte)dialect, count, count], $"{unit}\n{end}\n{pathUnit}\n{pathEnd}");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetReferenceSeeds()
    {
        string[] patterns = ["**/*.cs", "**/a/**/b/**/c", "a/**/*b*/**", "*a*b*", "**/.git/config", "a/**/.b/*", "?/**/??", "**", "**/a*b/*.?", "a/*/b", "*.*.*", "src/project?/file?.cs", "src/project7/file7.cs", "**/?t?-?.txt", "SRC/**/*.CS", "?bcd*efg?", "src/project?/*.cs", "src/**/f*e7*.c*", "src/**/file?.cs", "*bb*b", "**/x/{.b,x}/**/c", "**/{.b,x}/**/{.b,x}/**/*.c", "**/{.b,x}/**/c?", "**/a/**/a/**", "**/{.b,*}/x/**/a/**/b"];
        string[] paths = ["src/project7/file7.cs", "a.cs", "a/.b/c.cs", "x/a/y/b/c", "a/b/c", ".git/config", "a/.git/config", "a/xby/z", "aabb", "abcdefgh", "SRC/\u00C9/File.CS", "x/x/.b/c", "x/.b/x/x/.b/a.c", "a/a/a/.b/a", "x/x/a/.b/x/a/b"];
        foreach (var pattern in patterns)
        {
            yield return FuzzSeed.FromText("reference " + pattern, [0], pattern + "\n" + string.Join('\n', paths));
            yield return FuzzSeed.FromText("reference leading-dot " + pattern, [1], pattern + "\n" + string.Join('\n', paths));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEnumerateSeeds()
    {
        (GlobDialect Dialect, byte Kind, string BaseDirectory, string Patterns)[] inputs =
        [
            (GlobDialect.Standard, 0, "", "**/*.txt\n!src/**"),
            (GlobDialect.Standard, 0, "", "src/App/*\nsrc/*.txt\ndocs/a/**\n!**/bin/**"),
            (GlobDialect.Standard, 0, "", "**/*\n!**/bin/**\n!**/.git/**\n!**/*.log\n!**/node_modules/**\n!docs/**"),
            (GlobDialect.Standard, 1, "", "src/**/*.cs"),
            (GlobDialect.Standard, 1, "", "SRC/*.cs"),
            (GlobDialect.Standard, 1, "", "/etc/*"),
            (GlobDialect.Standard, 1, "", "docs/\\[a]/*"),
            (GlobDialect.Standard, 1, "", "**/bin/"),
            (GlobDialect.Standard, 1, "", "{src,docs}/**/*.{cs,md}"),
            (GlobDialect.MSBuild, 1, "", "../src/*.cs"),
            (GlobDialect.MSBuild, 0, "", "src\\**\\*.cs\nsrc\\..\\a.txt"),
            (GlobDialect.Git, 1, "", "/src/App/"),
            (GlobDialect.Git, 1, "", "/C:/Windows/*.ini"),
            (GlobDialect.GitHubCodeOwners, 1, "", "/src/"),
            (GlobDialect.GitLabCodeOwners, 1, "", "//etc/hostn*"),
            (GlobDialect.Posix, 1, "", "src*"),
            (GlobDialect.PosixPath, 1, "", "src/*"),
            (GlobDialect.Git, 2, "", "bin/\n*.txt\n!src/a.txt"),
            (GlobDialect.Git, 2, "src", "/App/bin/\n/a.*"),
            (GlobDialect.Git, 2, "docs/a", "/b/*\n!/b/c.md"),
            (GlobDialect.Git, 2, "docs", "a\n!a/b.txt"),
        ];
        for (var i = 0; i < inputs.Length; i++)
        {
            for (var options = 0; options < 4; options++)
            {
                var (dialect, kind, baseDirectory, patterns) = inputs[i];
                yield return FuzzSeed.FromText(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"enumerate-{i:D2}-{options}"), [(byte)((int)dialect + (Dialects.Length * options)), kind], baseDirectory + "\n" + patterns);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGitIgnoreBaseDirectorySeeds()
    {
        string[] contents =
        [
            "*.log\nlogs/\n/bin\n!important.log",
            "[Dd]ebug/\n*.[Cc]ache\n!keep.cache\n_ReSharper*/\n*.sln.docstates\n[a-c]x",
            "/build/out/\nsrc/*\n!src/App/\n**/generated",
            "\u00C9*\n[\u03A3]\n[[:upper:]]b\n*[!a-z]",
        ];
        for (var i = 0; i < contents.Length; i++)
        {
            foreach (var baseDirectory in (string[])["", "src", "src/App", "./a/", "..", "SRC\\App", "\U00010428/src"])
            {
                foreach (byte flags in (byte[])[0, 1])
                {
                    var text = baseDirectory + "\n" + contents[i] + "\0a.LOG\nBIN/a\nsrc/DEBUG/\nKeep.Cache\nbuild/out/a.txt\nsrc/app/Generated/x\n\u00E9a\nAb";
                    yield return FuzzSeed.FromText(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"gitignore-base-directory-{i}-{baseDirectory.Length}-{flags}"), [flags], text);
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGitIgnoreDirectorySeeds()
    {
        foreach (var (root, nested) in ((string, string)[])[("", ""), ("*.log\nlogs/\n/bin\n", "!important.log\n/local.txt\n*.tmp\n"), ("src/*\n!src/App/\n", "App/bin/\n"), ("/src/\n", "!*\n"), ("**/generated\n!/docs/**\n", "!generated/\n[Dd]ebug/\n")])
        {
            var text = root + '\0' + nested + '\0' + "a.log\nsrc/important.log\nsrc/local.txt\nsrc/App/bin/a.dll\nsrc/App/local.txt\nlogs/\nsrc/generated/Debug/\ndocs/generated";
            yield return FuzzSeed.FromText(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"gitignore-directory-{root.Length:D2}-{nested.Length:D2}"), text);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGitIgnoreSeeds()
    {
        using var document = FuzzResources.ReadJson(typeof(GlobbingFuzzTargets).Assembly, "gitignore-conformance.json");
        var entries = document.RootElement.GetProperty("entries").EnumerateArray()
            .Select(entry => entry.GetProperty("path").GetString() + (entry.GetProperty("directory").GetBoolean() ? "/" : ""))
            .ToArray();

        var index = 0;
        foreach (var testCase in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var content = testCase.GetProperty("gitignore").GetString();

            // The ignored entries, then a few others, within the number of paths a target reads
            var ignored = testCase.GetProperty("ignored").EnumerateArray().Select(item => entries[item.GetInt32()]);
            var others = Enumerable.Range(0, 4).Select(i => entries[(index + (i * 17)) % entries.Length]);
            var paths = ignored.Concat(others).Distinct(StringComparer.Ordinal).Take(MaxPaths);
            var text = new StringBuilder(content).Append('\0').AppendJoin('\n', paths).ToString();
            yield return FuzzSeed.FromText(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"gitignore-{index:D3}"), text);
            index++;
        }

        // The kinds of rules that the rule index groups by name, by extension, by first character or by path suffix
        yield return FuzzSeed.FromText("gitignore-indexed-rules-1", "[Dd]ebug/\n*.[Cc]ache\n!keep.cache\n_ReSharper*/\n*.sln.docstates\n[a-c]x\0src/Debug/\na/b.Cache\nkeep.cache\na/_ReSharper.x/b.txt\nb.sln.docstates\nDebug\nbx/\nd.docstates");
        yield return FuzzSeed.FromText("gitignore-indexed-rules-2", "[Tt]est[Rr]esult*/\nUpgradeLog*.XML\n**/Properties/launchSettings.json\n!**/*.[Cc]ache/\n*_i.c\n**/*~\n*.\0TestResults/\na/UpgradeLog1.XML\nProperties/launchSettings.json\nx.cache/\nc_i.c\nd~\ne.\nf.c");
    }
}
