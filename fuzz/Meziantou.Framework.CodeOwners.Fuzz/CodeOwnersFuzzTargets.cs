using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CodeOwners.Fuzz;

/// <summary>
/// For each <see cref="CodeOwnersDialect"/>, <c>Parse</c> and <c>TryParse</c> (string and span, with and without the error)
/// agree, and <c>Parse</c> only throws <see cref="CodeOwnersParseException"/>. An error points at a character of the input
/// that can start the construct it reports, and the lines before it parse. A valid file is made of lines: every prefix
/// that ends a line parses into a prefix of its entries, and an entry is a non-empty pattern without a line break and
/// well-formed owners. Both dialects read a simple file the same way, and the GitLab dialect finds the entries, the owners and the errors that a port of the code of GitLab finds. Writing the entries back
/// (<see cref="CodeOwnersSection.ToString"/>, <see cref="CodeOwnersEntry.ToString"/>) gives a file that
/// parses into equal entries whatever its line endings, and writing is a fixed point. <see cref="CodeOwnersFile.FindEntries"/>
/// agrees with a search of the entries from the end (the last match of the file for GitHub, of each section without a
/// matching exclusion for GitLab, with the sections and the entries that a port of the code of GitLab keeps),
/// <see cref="CodeOwnersEntry.IsOptional"/> is the one of the merged section,
/// <see cref="CodeOwnersFile.GetOwners"/> is the union of their owners, ignoring case, a leading '/' does not change a match, and the written entries match the same paths. Two entries are equal when they are written the same
/// way, with equal sections and the same dialect, and equal entries match the same paths.
/// </summary>
public static partial class CodeOwnersFuzzTargets
{
    private const int MaxPrefixChecks = 32;
    private const int MaxEqualityChecks = 16;
    private const int MaxMatchPaths = 16;

    private static readonly char[] GitLabWhitespace = [' ', '\t', '\r', '\n', '\v', '\f'];

    private static readonly string[] DefaultPaths = ["README.md", "src/Program.cs", "docs/a/b.md", ".github/CODEOWNERS", "apps/github/app.js", "a"];

    private static readonly CodeOwnersDialect[] Dialects = Enum.GetValues<CodeOwnersDialect>();

    private static readonly string[] Tokens =
    [
        "*", "**", "/", "/**/", "*.js", "docs/", "/apps/github", "[abc]", "?", "!", "#", "# comment\n", " ", "  ", "\t", "\n", "\r\n", "\r", "\\", "\\ ", "\\#", "\\[",
        "@", "@@", "@user1", "@org/team-name", "user@example.com", "a@b", "@a@b", "@@developer", "@@developers", "@@maintainer", "@@Maintainers", "@@owner", "@@owners", "@@guest",
        "[", "]", "^", "^[", "[Section]", "^[Optional Section]", "[Test][2]", "[2]", "[0]", "[-1]", "[+3]", "[ 2]", "[abc]", "[2147483648]", "] ", "[Docs] @docs-team\n",
        "[Docs]@docs-team\n", "[Docs][2]@docs-team\n", "@a.", "@-a", "a@b.com,", "a@@", "(@a-", "@a.git", "@a.atom/b", "\v", "\f", "\u00A0", "**\\/", "\\\n", "\\\\ ", "[ 2 ]", "[ß]\n[ss]\n", "[codeowners]\n", "^[codeowners]\n", "[CodeOwners]\n", "^[Docs]\n", "!*.js\n*.js ", "@a,", "@User1", "org/", " # @user1", " #@user1, ", " # ask (user@example.com)",
    ];

    private static readonly string[] RealWorldFiles =
    [
        // A GitLab file: sections with default owners, optional sections, reviewer counts and roles
        "# Required for all files\n* @gitlab-org/maintainers\n\n[Documentation][2] @docs-team\ndocs/\n*.md @tech-writer docs@example.com\n/doc/api/ @@maintainers\n\n^[Frontend] @frontend\n*.vue\napp/assets/javascripts/ @fe-lead @@developer\n\n[Database]\ndb/ @dba\n/db/migrate/with\\ space/ @dba # inline comment\n",

        // The same file with CRLF line endings
        "# Required for all files\r\n* @gitlab-org/maintainers\r\n\r\n[Documentation][2] @docs-team\r\ndocs/\r\n*.md @tech-writer docs@example.com\r\n\r\n^[Frontend] @frontend\r\n*.vue\r\n",

        // A GitHub file: character classes, escapes, teams, globstars and an unowned path
        "[abc].txt @user1\n\\#file_with_pound.js @owner\n/build/logs/ @org/team-name\n**/logs @octocat\ndocs/**  docs@example.com\n*.js    @js-owner  # inline\n/apps/ @octocat\n/apps/github\n",

        // Leading whitespace, tabs and escaped spaces
        "  *.cs\t@user1\t@user2\n\t/src/My\\ Project/ @user3\nfoo\\\\bar @user4\n",

        // Patterns that only differ by their escapes, and equal entries
        "foo*bar @team\nfoo\\*bar @team\nfoo*bar @team\n!docs.md @team\n\\!docs.md @team\n!docs.md @team # comment\n",

        // Owners followed by punctuation, which GitLab ignores
        "* docs@example.com, @alice.\n*.md docs@example.com. @docs/team.\n[Docs] @docs. docs@example.com.\n*.txt\n",

        // GitLab sections with the same name, optional or not, exclusions replaced by the same pattern, and the name of the default section
        "* @Maintainers @maintainers\n!*.md\n[Docs]@docs-team\n!*.md\n*.md\n/docs/ # nobody\n^[docs][2]@writers\n/**/*.md # ask @alice, @@owner or docs@example.com.\n^[Ruby]\n*.rb @ruby\n[codeowners]\n*.md @default\n",
    ];

    /// <summary>The input is a dialect byte, then a CODEOWNERS file.</summary>
    [FuzzTarget("codeowners-parse")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte dialectIndex, string content)
    {
        var dialect = FuzzReader.Pick(Dialects, dialectIndex);

        var (file, error) = ParseEveryWay(content, dialect);
        if (file is not null)
        {
            CheckFile(file, content, dialect);
        }
        else
        {
            CheckError(error, content, dialect);
        }

        CheckLinePrefixes(content, dialect, file, error);

        if (dialect is CodeOwnersDialect.GitLab)
        {
            CheckGitLab(content, file, error);
        }

        // The dialects read the files made of patterns without escapes and of ordinary owners the same way
        if (SplitLines(content, CodeOwnersDialect.GitHub).All(line => SimpleLineRegex().IsMatch(line)) && SplitLines(content, CodeOwnersDialect.GitLab).All(line => !line.TrimEnd('\r').Contains('\r', StringComparison.Ordinal)))
        {
            var otherDialect = dialect is CodeOwnersDialect.GitHub ? CodeOwnersDialect.GitLab : CodeOwnersDialect.GitHub;
            var (otherFile, otherError) = ParseEveryWay(content, otherDialect);
            FuzzAssert.Equal(Describe(file, error), Describe(otherFile, otherError), $"{dialect} and {otherDialect} disagree on a simple file");

            // The dialect is part of the value of an entry: it changes the paths the pattern matches
            if (file is not null && otherFile is not null)
            {
                foreach (var (entry, otherEntry) in file.Entries.Zip(otherFile.Entries))
                {
                    FuzzAssert.False(entry.Equals(otherEntry), $"The {dialect} entry {entry} equals the {otherDialect} entry");
                }
            }
        }
    }

    /// <summary>The input is a dialect byte, then a CODEOWNERS file. A valid file is written back and parsed again.</summary>
    [FuzzTarget("codeowners-round-trip")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void RoundTrip(byte dialectIndex, string content)
    {
        var dialect = FuzzReader.Pick(Dialects, dialectIndex);
        if (!CodeOwnersFile.TryParse(content, dialect, out var file))
            return;

        var description = Describe(file.Entries);
        var written = Write(file);
        // For GitLab, a '\r' does not end a line
        foreach (var lineEnding in dialect is CodeOwnersDialect.GitLab ? (string[])["\n", "\r\n"] : ["\n", "\r\n", "\r"])
        {
            var text = written.Replace("\n", lineEnding, StringComparison.Ordinal);
            FuzzAssert.True(CodeOwnersFile.TryParse(text, dialect, out var reparsed, out var error), $"The written file does not parse ({error}): {FuzzAssert.Format(text)}");
            FuzzAssert.Equal(description, Describe(reparsed.Entries), $"The written file {FuzzAssert.Format(text)} has other entries");
            FuzzAssert.True(file.Entries.SequenceEqual(reparsed.Entries), "The entries of the written file are not equal to the parsed entries");
            FuzzAssert.Equal(written, Write(reparsed), "Writing the entries is not a fixed point");
        }
    }

    /// <summary>
    /// The input is a dialect byte, a CODEOWNERS file, then paths, each after a NUL character. Without paths, the paths
    /// are made of the patterns of the file.
    /// </summary>
    [FuzzTarget("codeowners-match")]
    [FuzzSeedSource(nameof(GetMatchSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Match(ReadOnlySpan<byte> data)
    {
        var dialect = FuzzReader.Pick(Dialects, FuzzReader.ReadByte(ref data));
        var content = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        if (!CodeOwnersFile.TryParse(content, dialect, out var file))
            return;

        var paths = new List<string>();
        while (!data.IsEmpty && paths.Count < MaxMatchPaths)
        {
            paths.Add(FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0)));
        }

        if (paths.Count is 0)
        {
            paths.AddRange(GetPaths(file).Distinct(StringComparer.Ordinal).Take(MaxMatchPaths));
        }

        var written = Write(file);
        FuzzAssert.True(CodeOwnersFile.TryParse(written, dialect, out var reparsed, out var error), $"The written file does not parse ({error}): {FuzzAssert.Format(written)}");
        FuzzAssert.Equal(file.Entries.Count, reparsed.Entries.Count, "The written file has another number of entries");

        var gitLabSections = dialect is CodeOwnersDialect.GitLab ? ReadGitLab(content).Sections : [];

        // The port does not have the Unicode case folding
        if (gitLabSections.Any(section => !section.Name.All(char.IsAscii)))
            return;

        if (dialect is CodeOwnersDialect.GitLab)
        {
            CheckIsOptional(file, gitLabSections);
        }

        foreach (var path in paths)
        {
            CheckMatch(file, reparsed, dialect, gitLabSections, path);
        }
    }

    /// <summary>A merged section is optional when all the entries that GitLab keeps are optional.</summary>
    private static void CheckIsOptional(CodeOwnersFile file, List<GitLabSection> sections)
    {
        FuzzAssert.Equal(sections.Sum(section => section.EntryIndices.Count), file.Entries.Count, "The file has another number of entries than with GitLab");
        foreach (var section in sections)
        {
            var isOptional = section.KeptEntries.Values.All(index => file.Entries[index].Section is { IsOptional: true });
            foreach (var index in section.EntryIndices)
            {
                var entry = file.Entries[index];
                FuzzAssert.Equal(isOptional && entry.Section is { IsOptional: true }, entry.IsOptional, $"IsOptional of the entry {entry} is not the one of the merged section {FuzzAssert.Format(section.Name)}");
            }
        }
    }

    private static void CheckMatch(CodeOwnersFile file, CodeOwnersFile reparsed, CodeOwnersDialect dialect, List<GitLabSection> gitLabSections, string path)
    {
        var entries = file.Entries;
        var matches = new bool[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            matches[i] = entry.IsMatch(path);
            if (!path.StartsWith('/', StringComparison.Ordinal))
            {
                FuzzAssert.Equal(matches[i], entry.IsMatch("/" + path), $"A leading '/' changes the match of {entry} with {FuzzAssert.Format(path)}");
            }

            FuzzAssert.Equal(matches[i], reparsed.Entries[i].IsMatch(path), $"The written entry {reparsed.Entries[i]} and the entry do not match {FuzzAssert.Format(path)} the same way");
            FuzzAssert.True(path.Length > 0 || !matches[i], $"The entry {entry} matches an empty path");
            FuzzAssert.True(dialect is CodeOwnersDialect.GitLab || !entry.IsExclusion, $"The {dialect} entry {entry} is an exclusion");
        }

        for (var i = 0; i < Math.Min(entries.Count, MaxEqualityChecks); i++)
        {
            for (var j = i + 1; j < Math.Min(entries.Count, MaxEqualityChecks); j++)
            {
                if (entries[i] == entries[j])
                {
                    FuzzAssert.Equal(matches[i], matches[j], $"The equal entries {entries[i]} and {entries[j]} do not match {FuzzAssert.Format(path)} the same way");
                    FuzzAssert.Equal(entries[i].IsExclusion, entries[j].IsExclusion, $"Only one of the equal entries {entries[i]} and {entries[j]} is an exclusion");
                }
            }
        }

        // Search from the end: GitHub stops at the last match, GitLab looks for the last match of each section
        var expected = new List<CodeOwnersEntry>();
        if (dialect is CodeOwnersDialect.GitHub)
        {
            var index = Array.LastIndexOf(matches, true);
            if (index >= 0)
            {
                expected.Add(entries[index]);
            }
        }
        else
        {
            foreach (var section in gitLabSections)
            {
                var indices = section.KeptEntries.Values.Order().ToArray();
                if (indices.Any(i => matches[i] && entries[i].IsExclusion))
                    continue;

                var last = indices.LastOrDefault(i => matches[i], -1);
                if (last >= 0)
                {
                    expected.Add(entries[last]);
                }
            }
        }

        var found = file.FindEntries(path);
        FuzzAssert.True(found.SequenceEqual(expected, ReferenceEqualityComparer.Instance), $"FindEntries({FuzzAssert.Format(path)}) returns [{string.Join(", ", found)}] instead of [{string.Join(", ", expected)}]");

        var owners = file.GetOwners(path);
        var expectedOwners = expected.SelectMany(entry => entry.Owners).DistinctBy(owner => (owner.Type, owner.Type is CodeOwnerType.Role && owner.Name[^1] is 's' or 'S' ? owner.Name[..^1].ToUpperInvariant() : owner.Name.ToUpperInvariant())).ToArray();
        FuzzAssert.Equal(Describe(expectedOwners), Describe(owners), $"GetOwners({FuzzAssert.Format(path)}) is not the union of the owners of the entries");
    }

    /// <summary>Gets paths that the patterns of the file are likely to match, or nearly match.</summary>
    private static IEnumerable<string> GetPaths(CodeOwnersFile file)
    {
        foreach (var entry in file.Entries)
        {
            var path = entry.Pattern.TrimStart('!').TrimStart('/');
            if (path.EndsWith('/', StringComparison.Ordinal))
            {
                path += "file.txt";
            }

            yield return path;
            yield return path.Replace("**", "a/b", StringComparison.Ordinal).Replace('*', 'c').Replace('?', 'd');
            yield return "src/" + path + "/file.txt";
        }

        foreach (var path in DefaultPaths)
        {
            yield return path;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMatchSeeds()
    {
        foreach (var seed in GetSeeds())
        {
            yield return seed;
        }

        // The patterns and the paths of the unit tests
        var source = FuzzResources.ReadText(typeof(CodeOwnersFuzzTargets).Assembly, "CodeOwnersParserTests.cs");
        var index = 0;
        foreach (Match match in PatternMatchingRegex().Matches(source))
        {
            var pattern = Regex.Unescape(match.Groups["pattern"].Value);
            var path = Regex.Unescape(match.Groups["path"].Value);
            foreach (var dialect in Dialects)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"match-{index}-{dialect}"), [(byte)dialect], pattern + " @owner\0" + path);
            }

            index++;
        }
    }

    /// <summary>Reads a file as <c>File#get_parsed_data</c> does in the code of GitLab, until the first error that the library reports.</summary>
    private static GitLabFile ReadGitLab(string content)
    {
        var sections = new List<GitLabSection> { new("codeowners") };
        var entries = new List<GitLabEntry>();
        var currentSection = sections[0];
        string? currentName = null;
        var defaultOwners = "";
        var lineNumber = 0;
        foreach (var rawLine in SplitLines(content, CodeOwnersDialect.GitLab))
        {
            lineNumber++;
            var line = rawLine.Trim(GitLabWhitespace);
            if (string.IsNullOrWhiteSpace(line) || line[0] is '#')
                continue;

            var header = SectionHeaderRegex().Match(line);
            if (header.Success)
            {
                // The text that follows the default owners is an error for GitLab, but the library only reports the text that is not a comment or a count
                currentName = header.Groups["name"].Value;
                defaultOwners = header.Groups["owners"].Value;
                var nextText = line[header.Length..];
                var isNextTextIgnored = nextText is "" || (nextText[0] is '[' or '#' && (defaultOwners is "" || GitLabWhitespace.Contains(defaultOwners[^1])));
                var count = header.Groups["count"];
                if (!isNextTextIgnored || (defaultOwners is "" && !count.Success && nextText.StartsWith('[', StringComparison.Ordinal)) || (count.Success && !SingleNumberRegex().IsMatch(count.Value)) || HasInvalidOwner(defaultOwners, ignoreComment: false))
                    return new GitLabFile(sections, entries, lineNumber);

                // The first header is compared with the default section with case, and the next ones without case
                var name = header.Groups["name"].Value;
                var comparison = sections.Count is 1 ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var section = sections.Find(section => string.Equals(section.Name, name, comparison));
                if (section is null)
                {
                    section = new GitLabSection(name);
                    sections.Add(section);
                }

                currentSection = section;
                continue;
            }

            if (line[0] is '[' || line.StartsWith("^[", StringComparison.Ordinal))
                return new GitLabFile(sections, entries, lineNumber);

            var pattern = EscapedPatternRegex().Match(line).Value;
            var owners = line[pattern.Length..];
            var isExclusion = pattern[0] is '!';
            if (!isExclusion && HasInvalidOwner(owners, ignoreComment: true))
                return new GitLabFile(sections, entries, lineNumber);

            currentSection.EntryIndices.Add(entries.Count);
            currentSection.KeptEntries[NormalizeGitLabPattern(pattern)] = entries.Count;
            entries.Add(new GitLabEntry(isExclusion, currentName, ExtractReferences(isExclusion ? "" : owners is "" ? defaultOwners : owners)));
        }

        return new GitLabFile(sections, entries, ErrorLineNumber: 0);
    }

    /// <summary>The <c>File#normalize_pattern</c> of GitLab, after it removes the '!' of an exclusion.</summary>
    private static string NormalizeGitLabPattern(string pattern)
    {
        pattern = Regex.Replace(pattern, @"\A!", "", RegexOptions.None, TimeSpan.FromSeconds(10));
        if (pattern is "*")
            return "/**/*";

        pattern = Regex.Replace(pattern, @"\A\\#", "#", RegexOptions.None, TimeSpan.FromSeconds(10));
        pattern = Regex.Replace(pattern, @"\\[ \t\r\n\v\f]+", " ", RegexOptions.None, TimeSpan.FromSeconds(10));
        pattern = pattern.StartsWith('/', StringComparison.Ordinal) ? pattern : "/**/" + pattern;
        return pattern.EndsWith('/', StringComparison.Ordinal) ? pattern + "**/*" : pattern;
    }

    /// <summary>The entries have the owners that GitLab finds, and the first error is on the first line that GitLab reports with an error that it cannot ignore.</summary>
    private static void CheckGitLab(string content, CodeOwnersFile? file, CodeOwnersParseError error)
    {
        var expected = ReadGitLab(content);
        FuzzAssert.Equal(expected.ErrorLineNumber, error.LineNumber, "The first error is not on the line where the port of GitLab finds it");
        if (file is null)
            return;

        FuzzAssert.Equal(expected.Entries.Count, file.Entries.Count, "The file has another number of entries than with GitLab");
        foreach (var (entry, expectedEntry) in file.Entries.Zip(expected.Entries))
        {
            FuzzAssert.Equal(expectedEntry.IsExclusion, entry.IsExclusion, $"IsExclusion of the entry {entry}");
            FuzzAssert.Equal(expectedEntry.SectionName, entry.Section?.Name, $"The section of the entry {entry}");
            foreach (var (type, names) in expectedEntry.Owners)
            {
                FuzzAssert.Equal(string.Join(' ', names), string.Join(' ', entry.Owners.Where(owner => owner.Type == type).Select(owner => owner.Name)), $"The owners of type {type} of the entry {entry}");
            }
        }
    }

    /// <summary>The <c>ReferenceExtractor</c> of GitLab.</summary>
    private static Dictionary<CodeOwnerType, string[]> ExtractReferences(string text)
    {
        return new()
        {
            [CodeOwnerType.EmailAddress] = [.. GitLabEmailRegex().Matches(text).Select(match => match.Value).Distinct(StringComparer.Ordinal)],
            [CodeOwnerType.Username] = [.. GitLabNameRegex().Matches(text).Select(match => match.Groups["name"].Value).Distinct(StringComparer.Ordinal)],
            [CodeOwnerType.Role] = [.. GitLabRoleRegex().Matches(text).Select(match => match.Groups["role"].Value).Distinct(StringComparer.Ordinal)],
        };
    }

    /// <summary>Determines whether a word is not an owner. The words that follow a '#' are errors for GitLab, but not for the library.</summary>
    private static bool HasInvalidOwner(string text, bool ignoreComment)
    {
        foreach (var word in text.Split(GitLabWhitespace, StringSplitOptions.RemoveEmptyEntries))
        {
            if (ignoreComment && word[0] is '#')
                return false;

            if (ExtractReferences(word).Values.All(names => names.Length is 0))
                return true;
        }

        return false;
    }

    private sealed record GitLabFile(List<GitLabSection> Sections, List<GitLabEntry> Entries, int ErrorLineNumber);

    private sealed record GitLabEntry(bool IsExclusion, string? SectionName, Dictionary<CodeOwnerType, string[]> Owners);

    /// <summary>A section as GitLab merges it.</summary>
    private sealed class GitLabSection(string name)
    {
        public string Name { get; } = name;

        /// <summary>Gets the index in the file of every entry of the section.</summary>
        public List<int> EntryIndices { get; } = [];

        /// <summary>Gets the index in the file of the last entry of each normalized pattern: GitLab drops the other ones.</summary>
        public Dictionary<string, int> KeptEntries { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Parses with every overload, checks they agree, and returns the file or the error.</summary>
    private static (CodeOwnersFile? File, CodeOwnersParseError Error) ParseEveryWay(string content, CodeOwnersDialect dialect)
    {
        var isValid = CodeOwnersFile.TryParse(content, dialect, out var file, out var error);
        FuzzAssert.Equal(isValid, file is not null, "TryParse returns a file exactly when it succeeds");
        FuzzAssert.Equal(isValid, error.Kind is CodeOwnersParseErrorKind.None, $"TryParse returns an error exactly when it fails: {error}");
        if (isValid)
        {
            FuzzAssert.Equal(default, error, "A successful TryParse returns the default error");
        }

        var description = Describe(file, error);
        FuzzAssert.Equal(isValid, CodeOwnersFile.TryParse(content, dialect, out var other), "TryParse with and without the error disagree");
        FuzzAssert.Equal(description, Describe(other, error), "TryParse with and without the error disagree");

        FuzzAssert.Equal(isValid, CodeOwnersFile.TryParse(content.AsSpan(), dialect, out other, out var otherError), "TryParse(ReadOnlySpan<char>) and TryParse(string) disagree");
        FuzzAssert.Equal(description, Describe(other, otherError), "TryParse(ReadOnlySpan<char>) and TryParse(string) disagree");

        FuzzAssert.Equal(isValid, CodeOwnersFile.TryParse(content.AsSpan(), dialect, out other), "TryParse(ReadOnlySpan<char>) with and without the error disagree");
        FuzzAssert.Equal(description, Describe(other, error), "TryParse(ReadOnlySpan<char>) with and without the error disagree");

        CheckParse(isValid, description, error, () => CodeOwnersFile.Parse(content, dialect), "Parse(string)");
        CheckParse(isValid, description, error, () => CodeOwnersFile.Parse(content.AsSpan(), dialect), "Parse(ReadOnlySpan<char>)");
        return (file, error);
    }

    private static void CheckParse(bool isValid, string description, CodeOwnersParseError error, Func<CodeOwnersFile> parse, string method)
    {
        CodeOwnersFile file;
        try
        {
            file = parse();
        }
        catch (CodeOwnersParseException ex)
        {
            FuzzAssert.False(isValid, $"{method} throws, but TryParse succeeds: {ex.Message}");
            FuzzAssert.Equal(error, ex.Error, $"{method} and TryParse report different errors");
            FuzzAssert.True(ex.Message.Contains(error.ToString(), StringComparison.Ordinal), $"The message of the exception does not describe the error: {ex.Message}");
            return;
        }

        FuzzAssert.True(isValid, $"{method} succeeds, but TryParse reports {error}");
        FuzzAssert.Equal(description, Describe(file, default), $"{method} and TryParse disagree");
    }

    private static void CheckFile(CodeOwnersFile file, string content, CodeOwnersDialect dialect)
    {
        var lines = SplitLines(content, dialect);
        FuzzAssert.True(file.Entries.Count <= lines.Count, $"{file.Entries.Count} entries come from {lines.Count} lines");

        CodeOwnersSection? previousSection = null;
        foreach (var entry in file.Entries)
        {
            var pattern = entry.Pattern;
            FuzzAssert.True(pattern.Length > 0 || (dialect is CodeOwnersDialect.GitLab && entry.ToString() is "\\"), "An entry has an empty pattern");
            FuzzAssert.False(pattern.AsSpan().ContainsAny('\r', '\n'), $"The pattern {FuzzAssert.Format(pattern)} spans several lines");

            // Without escapes, a pattern is text of a line
            if (!content.Contains('\\', StringComparison.Ordinal))
            {
                FuzzAssert.True(lines.Any(line => line.Contains(pattern, StringComparison.Ordinal)), $"The pattern {FuzzAssert.Format(pattern)} is not text of a line");
            }

            foreach (var owner in entry.Owners)
            {
                CheckOwner(owner, dialect);
            }

            var section = entry.Section;
            FuzzAssert.True(!entry.IsOptional || section is { IsOptional: true }, "The entry is optional, but the header of its section is not");
            FuzzAssert.True(section is not null || previousSection is null, "An entry that follows a section has no section");
            if (section is not null)
            {
                FuzzAssert.True(dialect is CodeOwnersDialect.GitLab, $"The {dialect} dialect has no section, but an entry belongs to {section}");
                FuzzAssert.True(section.RequiredReviewerCount >= 1, $"The section {section} requires {section.RequiredReviewerCount} reviewers");
                FuzzAssert.Equal(!section.IsOptional, section.IsMandatory, "IsMandatory is not the opposite of IsOptional");
                FuzzAssert.Equal(section.DefaultOwners.Count > 0, section.HasDefaultOwners, "HasDefaultOwners does not reflect DefaultOwners");
                FuzzAssert.False(section.Name.AsSpan().ContainsAny(']', '\n'), $"The section name {FuzzAssert.Format(section.Name)} holds a ']' or a line break");
                foreach (var owner in section.DefaultOwners)
                {
                    CheckOwner(owner, dialect);
                }

                // An entry without owners inherits the default owners of its section, unless a comment follows its pattern
                FuzzAssert.True(entry.Owners.Count > 0 || entry.IsExclusion || !section.HasDefaultOwners || (entry.ToString().EndsWith(" #", StringComparison.Ordinal) && content.Contains('#', StringComparison.Ordinal)), $"The entry {entry} has no owner, but its section {section} has default owners");
                FuzzAssert.True(section.Equals(section), "A section is not equal to itself");
            }

            previousSection = section;
            CheckEntryToString(entry, dialect);
            FuzzAssert.True(entry.Equals(entry), $"The entry {entry} is not equal to itself");
            FuzzAssert.False(entry.Equals(null), "An entry equals null");
        }

        // Equal values have equal hash codes
        var entries = file.Entries.Take(MaxEqualityChecks).ToArray();
        foreach (var left in entries)
        {
            foreach (var right in entries)
            {
                FuzzAssert.True(left.Equals(right) || Describe([left]) != Describe([right]), $"{left} and {right} have the same values, but are not equal");
                if (left == right)
                {
                    FuzzAssert.Equal(left.Pattern, right.Pattern, "The equal entries have different patterns");
                    FuzzAssert.Equal(Describe(left.Owners), Describe(right.Owners), "The equal entries have different owners");
                    FuzzAssert.Equal(left.Section?.Name, right.Section?.Name, "The equal entries have different sections");
                    FuzzAssert.Equal(left.GetHashCode(), right.GetHashCode(), $"The equal entries {left} and {right} have different hash codes");
                }

                if (left.Section is not null && right.Section is not null && left.Section == right.Section)
                {
                    FuzzAssert.Equal(left.Section.GetHashCode(), right.Section.GetHashCode(), $"The equal sections {left.Section} and {right.Section} have different hash codes");
                }
            }
        }
    }

    /// <summary><see cref="CodeOwnersEntry.ToString"/>, after the header of its section, parses back into the entry.</summary>
    private static void CheckEntryToString(CodeOwnersEntry entry, CodeOwnersDialect dialect)
    {
        var line = entry.ToString();
        FuzzAssert.False(line.Contains('\n', StringComparison.Ordinal) || (dialect is CodeOwnersDialect.GitHub && line.Contains('\r', StringComparison.Ordinal)), $"The entry is written on several lines: {FuzzAssert.Format(line)}");
        FuzzAssert.False(line[0] is ' ' or '\t', $"The entry is written with leading whitespace: {FuzzAssert.Format(line)}");
        var text = entry.Section is { } section ? section.ToString() + "\n" + line : line;
        FuzzAssert.True(CodeOwnersFile.TryParse(text, dialect, out var reparsed, out var error), $"The written entry does not parse ({error}): {FuzzAssert.Format(text)}");
        FuzzAssert.Equal(Describe([entry]), Describe(reparsed.Entries), $"The written entry {FuzzAssert.Format(text)} is another entry");
        FuzzAssert.True(entry.Equals(reparsed.Entries[0]), $"The written entry {FuzzAssert.Format(text)} is not equal to the entry");
        FuzzAssert.Equal(line, reparsed.Entries[0].ToString(), "Writing an entry is not a fixed point");
    }

    private static void CheckOwner(CodeOwner owner, CodeOwnersDialect dialect)
    {
        var name = owner.Name;
        FuzzAssert.True(name.Length > 0, $"An owner of type {owner.Type} has an empty name");
        FuzzAssert.False(name.AsSpan().ContainsAny(" \t\r\n"), $"The owner {FuzzAssert.Format(name)} holds a separator");
        switch (owner.Type)
        {
            case CodeOwnerType.Username:
                FuzzAssert.True(name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '/'), $"The username {FuzzAssert.Format(name)} has a character that no host allows");
                FuzzAssert.True(name.Split('/').All(segment => segment.Length > 0), $"The username {FuzzAssert.Format(name)} has an empty segment");
                FuzzAssert.False(name.Split('/').Any(segment => segment.StartsWith('-', StringComparison.Ordinal)), $"A segment of the username {FuzzAssert.Format(name)} starts with a '-'");
                FuzzAssert.False(dialect is CodeOwnersDialect.GitLab && name.Split('/').Any(segment => segment.EndsWith('.', StringComparison.Ordinal)), $"A segment of the username {FuzzAssert.Format(name)} ends with a '.'");
                FuzzAssert.Equal("@" + name, owner.ToString(), "A username is not written with a leading '@'");
                break;

            case CodeOwnerType.EmailAddress:
                var index = name.IndexOf('@', StringComparison.Ordinal);
                FuzzAssert.True(index > 0 && index < name.Length - 1, $"The email address {FuzzAssert.Format(name)} has no local part or no domain");
                FuzzAssert.False(name[index + 1] is '@', $"The email address {FuzzAssert.Format(name)} has no domain");
                FuzzAssert.True(dialect is CodeOwnersDialect.GitHub || (GitLabEmailRegex().Match(name) is { Success: true } match && match.Length == name.Length), $"The email address {FuzzAssert.Format(name)} is not the one that GitLab reads");
                FuzzAssert.Equal(name, owner.ToString(), "An email address is not written as is");
                break;

            case CodeOwnerType.Role:
                FuzzAssert.True(dialect is CodeOwnersDialect.GitLab, $"The {dialect} dialect has no roles, but the owner is the role {FuzzAssert.Format(name)}");
                var singular = name[^1] is 's' or 'S' ? name[..^1] : name;
                FuzzAssert.True(IsAsciiCaseInsensitiveEqual(singular, "developer") || IsAsciiCaseInsensitiveEqual(singular, "maintainer") || IsAsciiCaseInsensitiveEqual(singular, "owner"), $"{FuzzAssert.Format(name)} is not a GitLab role");
                FuzzAssert.Equal("@@" + name, owner.ToString(), "A role is not written with a leading '@@'");
                break;

            default:
                FuzzAssert.Fail($"Unknown owner type {owner.Type}");
                break;
        }

        FuzzAssert.True(owner.Equals(owner), "An owner is not equal to itself");
    }

    private static void CheckError(CodeOwnersParseError error, string content, CodeOwnersDialect dialect)
    {
        FuzzAssert.True(Enum.IsDefined(error.Kind) && error.Kind is not CodeOwnersParseErrorKind.None, $"Unexpected error kind {error.Kind}");
        if (dialect is CodeOwnersDialect.GitHub)
        {
            FuzzAssert.True(error.Kind is CodeOwnersParseErrorKind.EmptyOwner or CodeOwnersParseErrorKind.InvalidOwner, $"The {dialect} dialect has no section, but reports {error}");
        }

        var lines = SplitLines(content, dialect);
        FuzzAssert.True(error.LineNumber >= 1 && error.LineNumber <= lines.Count, $"The error {error} is not on a line of the input ({lines.Count} lines)");
        var line = lines[error.LineNumber - 1];
        FuzzAssert.True(error.LinePosition >= 1 && error.LinePosition <= line.Length, $"The error {error} is not in its line {FuzzAssert.Format(line)}");
        _ = error.ToString();

        // The position is the start of the construct the error reports
        var c = line[error.LinePosition - 1];
        switch (error.Kind)
        {
            case CodeOwnersParseErrorKind.UnterminatedSectionHeader or CodeOwnersParseErrorKind.UnterminatedRequiredReviewerCount or CodeOwnersParseErrorKind.InvalidRequiredReviewerCount:
                FuzzAssert.Equal('[', c, $"The error {error} does not point at a '['");
                break;

            case CodeOwnersParseErrorKind.EmptyOwner:
                FuzzAssert.Equal('@', c, $"The error {error} does not point at a '@'");
                break;

            default:
                FuzzAssert.False(c is ' ' or '\t' or '#', $"The error {error} points at a separator");
                break;
        }
    }

    /// <summary>The lines before the first error parse, and every prefix of a valid file that ends a line parses into a prefix of its entries.</summary>
    private static void CheckLinePrefixes(string content, CodeOwnersDialect dialect, CodeOwnersFile? file, CodeOwnersParseError error)
    {
        var lineCount = 0;
        var checks = 0;
        for (var i = 0; i < content.Length && checks < MaxPrefixChecks; i++)
        {
            if (content[i] is '\r' && i + 1 < content.Length && content[i + 1] is '\n')
            {
                i++;
            }
            else if (content[i] is not '\n' && (content[i] is not '\r' || dialect is CodeOwnersDialect.GitLab))
            {
                continue;
            }

            lineCount++;
            if (file is null && lineCount >= error.LineNumber)
                return;

            checks++;
            var prefix = content[..(i + 1)];
            FuzzAssert.True(CodeOwnersFile.TryParse(prefix, dialect, out var prefixFile, out var prefixError), $"The first {lineCount} lines are invalid ({prefixError}), but the first error of the file is {(file is null ? error.ToString() : "none")}");
            if (file is not null)
            {
                FuzzAssert.True(prefixFile.Entries.Count <= file.Entries.Count && prefixFile.Entries.SequenceEqual(file.Entries.Take(prefixFile.Entries.Count)), $"The entries of the first {lineCount} lines are not a prefix of the entries of the file:{Environment.NewLine}{Describe(prefixFile.Entries)}");
            }
        }
    }

    /// <summary>Writes entries as a CODEOWNERS file: a section header when the section changes, then the entry.</summary>
    private static string Write(CodeOwnersFile file)
    {
        var sb = new StringBuilder();
        CodeOwnersSection? section = null;
        foreach (var entry in file.Entries)
        {
            if (entry.Section is not null && !ReferenceEquals(entry.Section, section))
            {
                sb.Append(entry.Section.ToString()).Append('\n');
                section = entry.Section;
            }

            sb.Append(entry.ToString()).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Splits the text at CR, LF and CRLF, or only at LF for GitLab, keeping the empty line that follows a final line break.</summary>
    private static List<string> SplitLines(string content, CodeOwnersDialect dialect)
    {
        if (dialect is CodeOwnersDialect.GitLab)
            return [.. content.Split('\n')];

        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] is not ('\r' or '\n'))
                continue;

            lines.Add(content[start..i]);
            if (content[i] is '\r' && i + 1 < content.Length && content[i + 1] is '\n')
            {
                i++;
            }

            start = i + 1;
        }

        lines.Add(content[start..]);
        return lines;
    }

    private static bool IsAsciiCaseInsensitiveEqual(string value, string lowercase)
    {
        if (value.Length != lowercase.Length)
            return false;

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i] is >= 'A' and <= 'Z' ? (char)(value[i] + ('a' - 'A')) : value[i];
            if (c != lowercase[i])
                return false;
        }

        return true;
    }

    private static string Describe(CodeOwnersFile? file, CodeOwnersParseError error) => file is null ? "error: " + error.ToString() : Describe(file.Entries);

    private static string Describe(IEnumerable<CodeOwnersEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var entry in entries)
        {
            // The written entry holds the escape characters of the pattern, which Pattern does not
            sb.Append(FuzzAssert.Format(entry.Pattern)).Append(" written=").Append(FuzzAssert.Format(entry.ToString())).Append(" owners=").Append(Describe(entry.Owners));
            if (entry.Section is { } section)
            {
                sb.Append(CultureInfo.InvariantCulture, $" section={FuzzAssert.Format(section.Name)} optional={section.IsOptional} count={section.RequiredReviewerCount} defaults={Describe(section.DefaultOwners)}");
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string Describe(IEnumerable<CodeOwner> owners) => "[" + string.Join(", ", owners.Select(owner => $"{owner.Type}:{FuzzAssert.Format(owner.Name)}")) + "]";

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var index = 0;
        foreach (var content in GetFiles().Distinct(StringComparer.Ordinal))
        {
            foreach (var dialect in Dialects)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{index}-{dialect}"), [(byte)dialect], content);
            }

            index++;
        }
    }

    /// <summary>Gets the files of the unit tests and real-world files.</summary>
    private static IEnumerable<string> GetFiles()
    {
        var source = FuzzResources.ReadText(typeof(CodeOwnersFuzzTargets).Assembly, "CodeOwnersParserTests.cs");
        foreach (Match match in ConcatenationRegex().Matches(source))
        {
            yield return string.Concat(StringLiteralRegex().Matches(match.Groups["parts"].Value).Select(literal => Regex.Unescape(literal.Groups["value"].Value)));
        }

        foreach (Match match in ArgumentRegex().Matches(source))
        {
            yield return Regex.Unescape(match.Groups["value"].Value);
        }

        foreach (var file in RealWorldFiles)
        {
            yield return file;
        }
    }

    [GeneratedRegex(@"Content = (?<parts>(?:""(?:[^""\\]|\\.)*""\s*\+\s*)*""(?:[^""\\]|\\.)*"");", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex ConcatenationRegex();

    // The regular expressions of GitLab, with the \s and the \w of Ruby, which only match ASCII characters
    [GeneratedRegex(@"[^@ \t\r\n\v\f]{1,100}@[^@ \t\r\n\v\f]{1,255}(?<![^A-Za-z0-9_])", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex GitLabEmailRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_@])@(?<name>(([a-zA-Z0-9_.][a-zA-Z0-9_\-.]{0,254}[a-zA-Z0-9_\-]|[a-zA-Z0-9_])(?<!\.git|\.atom)/){0,20}([a-zA-Z0-9_.][a-zA-Z0-9_\-.]{0,254}[a-zA-Z0-9_\-]|[a-zA-Z0-9_])(?<!\.git|\.atom))", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex GitLabNameRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_@])@@(?<role>([Dd][Ee][Vv][Ee][Ll][Oo][Pp][Ee][Rr]|[Mm][Aa][Ii][Nn][Tt][Aa][Ii][Nn][Ee][Rr]|[Oo][Ww][Nn][Ee][Rr])[Ss]?)(?=[ \t\r\n\v\f]|\z)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex GitLabRoleRegex();

    [GeneratedRegex(@"\A[ \t\r\n\v\f]*[0-9]+[ \t\r\n\v\f]*\z", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex SingleNumberRegex();

    // A blank line, a comment, or a pattern without escapes, sections and exclusions, followed by distinct owners, shorter than the limits of GitLab, that both hosts read as written
    [GeneratedRegex(@"\A[ \t]*(#.*|[A-Za-z0-9*?./][A-Za-z0-9*?./_-]*([ \t]+(?<owner>@[A-Za-z0-9]{1,39}(/[A-Za-z0-9]{1,39})?|[A-Za-z0-9]{1,39}@[A-Za-z0-9]{1,39})(?![^ \t])(?!.*[ \t]\k<owner>([ \t]|\z)))*[ \t]*([ \t]#[^@]*)?)?\z", RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex SimpleLineRegex();

    [GeneratedRegex(@"\A\^?\[(?<name>[^\]]*)\](\[(?<count>[0-9 \t\r\n\v\f]*)\])?(?<owners>[A-Za-z0-9_@.\-/ \t\r\n\v\f]*)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex SectionHeaderRegex();

    // The '\' that precedes a whitespace can be escaped
    [GeneratedRegex(@"\A.*?(?=(?<!\\)[ \t\r\n\v\f]|\z)", RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex EscapedPatternRegex();

    [GeneratedRegex(@"""(?<value>(?:[^""\\]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringLiteralRegex();

    [GeneratedRegex(@"InlineData\(""(?<pattern>(?:[^""\\]|\\.)*)"", ""(?<path>(?:[^""\\]|\\.)*)"", (?:true|false)\)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex PatternMatchingRegex();

    [GeneratedRegex(@"(?:Parse|InlineData)\(""(?<value>(?:[^""\\]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex ArgumentRegex();
}
