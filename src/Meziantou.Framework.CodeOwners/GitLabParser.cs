using System.Buffers;
using System.Collections.ObjectModel;
using System.Text;
using Meziantou.Framework.Markdown.Parsing;

namespace Meziantou.Framework.CodeOwners;

/// <summary>
/// Parses a CODEOWNERS file as the code of GitLab does (<c>Gitlab::CodeOwners::File</c> and <c>Gitlab::CodeOwners::SectionParser</c>), stopping at the first error.
/// GitLab reports an error for each line this parser rejects, and gives the same entries, sections and owners for the other ones.
/// </summary>
internal static class GitLabParser
{
    /// <summary>The <c>\s</c> of the regular expressions of Ruby. Only a '\n' ends a line: a '\r' is a whitespace.</summary>
    private const string Whitespace = " \t\r\n\v\f";

    /// <summary>The name GitLab gives to the section of the entries written before the first section header.</summary>
    private const string DefaultSectionName = "codeowners";

    private static readonly SearchValues<char> WhitespaceSearchValues = SearchValues.Create(Whitespace);

    // The characters that GitLab reads in the default owners of a section
    private static readonly SearchValues<char> DefaultOwnersSearchValues = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-./@");

    public static bool TryParse(ReadOnlySpan<char> content, out ReadOnlyCollection<CodeOwnersEntry> entries, [NotNullWhen(true)] out GitLabSections? sections, out CodeOwnersParseError error)
    {
        var parsedEntries = new List<CodeOwnersEntry>();
        var entrySectionIndices = new List<int>();
        var sectionIndices = new SectionIndices();
        CodeOwnersSection? currentSection = null;
        var currentSectionIndex = 0;
        var lineNumber = 0;
        foreach (var range in content.Split('\n'))
        {
            lineNumber++;
            var rawLine = content[range];
            var line = rawLine.TrimStart(Whitespace);
            var lineIndex = rawLine.Length - line.Length;
            line = line.TrimEnd(Whitespace);

            // GitLab also skips the lines made of the other whitespaces, such as a no-break space
            if (line.IsWhiteSpace() || line[0] is '#')
                continue;

            (CodeOwnersParseErrorKind Kind, int Index) lineError = default;
            if (line[0] is '[' || line.StartsWith("^[", StringComparison.Ordinal))
            {
                currentSection = ParseSection(line, ref lineError);
                currentSectionIndex = sectionIndices.GetOrAdd(currentSection.Name);
            }
            else
            {
                parsedEntries.Add(ParseEntry(line, currentSection, ref lineError));
                entrySectionIndices.Add(currentSectionIndex);
            }

            if (lineError.Kind is not CodeOwnersParseErrorKind.None)
            {
                entries = ReadOnlyCollection<CodeOwnersEntry>.Empty;
                sections = null;
                error = new CodeOwnersParseError(lineError.Kind, lineNumber, lineIndex + lineError.Index + 1);
                return false;
            }
        }

        entries = parsedEntries.AsReadOnly();
        sections = GitLabSections.Create(parsedEntries, entrySectionIndices, sectionIndices.Count);
        error = default;
        return true;
    }

    private static CodeOwnersSection ParseSection(ReadOnlySpan<char> line, ref (CodeOwnersParseErrorKind Kind, int Index) error)
    {
        var isOptional = line[0] is '^';
        var nameIndex = isOptional ? 2 : 1;
        var nameLength = line[nameIndex..].IndexOf(']');
        if (nameLength < 0)
        {
            error = (CodeOwnersParseErrorKind.UnterminatedSectionHeader, nameIndex - 1);
            return new CodeOwnersSection("");
        }

        var name = line.Slice(nameIndex, nameLength).ToString();
        var index = nameIndex + nameLength + 1;

        var requiredReviewerCount = 1;
        if (index < line.Length && line[index] is '[')
        {
            var countLength = line[(index + 1)..].IndexOf(']');
            if (countLength < 0)
            {
                error = (CodeOwnersParseErrorKind.UnterminatedRequiredReviewerCount, index);
            }
            else if (!TryParseRequiredReviewerCount(line.Slice(index + 1, countLength), out requiredReviewerCount))
            {
                error = (CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, index);
            }

            index += countLength + 2;
        }

        // GitLab does not require a space before the default owners
        var defaultOwners = error.Kind is CodeOwnersParseErrorKind.None ? ParseOwners(line, index, isSectionHeader: true, ref error) : default;

        // An optional section keeps the count written in the file: '^' says no approval is
        // required, not that the header declared no count.
        return new CodeOwnersSection(name, isOptional, requiredReviewerCount, defaultOwners.Owners, defaultOwners.Text);
    }

    private static bool TryParseRequiredReviewerCount(ReadOnlySpan<char> text, out int count)
    {
        text = text.Trim(Whitespace);
        if (text.IsEmpty || text.ContainsAnyExceptInRange('0', '9'))
        {
            count = 1;
            return false;
        }

        // GitLab has no maximum. The minimum number of approvals of a section is 1, even when the header declares 0.
        count = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? Math.Max(value, 1) : int.MaxValue;
        return true;
    }

    private static CodeOwnersEntry ParseEntry(ReadOnlySpan<char> line, CodeOwnersSection? section, ref (CodeOwnersParseErrorKind Kind, int Index) error)
    {
        // The pattern ends at the first whitespace that does not follow a '\', even when this '\' is escaped
        var patternLength = 0;
        while (patternLength < line.Length)
        {
            var whitespaceIndex = line[patternLength..].IndexOfAny(WhitespaceSearchValues);
            if (whitespaceIndex < 0)
            {
                patternLength = line.Length;
                break;
            }

            patternLength += whitespaceIndex;
            if (line[patternLength - 1] is not '\\')
                break;

            patternLength++;
        }

        var escapedPattern = line[..patternLength].ToString();
        (IReadOnlyList<CodeOwner>? Owners, string? Text) owners = default;

        // GitLab ignores the text that follows an exclusion
        if (!CodeOwnersPatternMatcher.IsExclusion(escapedPattern, CodeOwnersDialect.GitLab))
        {
            // A pattern that nothing follows inherits the owners declared on the section header
            owners = patternLength < line.Length ? ParseOwners(line, patternLength, isSectionHeader: false, ref error) : (section?.DefaultOwners, section?.DefaultOwnersText);
        }

        return new CodeOwnersEntry(Unescape(escapedPattern), escapedPattern, owners.Owners ?? ReadOnlyCollection<CodeOwner>.Empty, section, CodeOwnersDialect.GitLab, owners.Text);
    }

    /// <summary>Removes the escape characters of a pattern. A '\' at the end of the pattern has no effect, and an escaped whitespace is a space.</summary>
    private static string Unescape(string pattern)
    {
        if (!pattern.Contains('\\', StringComparison.Ordinal))
            return pattern;

        pattern = CodeOwnersPatternMatcher.ReplaceEscapedWhitespace(pattern);
        var sb = new StringBuilder(pattern.Length);
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c is '\\')
            {
                i++;
                if (i == pattern.Length)
                    break;

                c = pattern[i];
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>Parses the owners written at the end of a line.</summary>
    /// <returns>The owners, and the text to write to get the same ones when it is not the list of owners.</returns>
    private static (IReadOnlyList<CodeOwner>? Owners, string? Text) ParseOwners(ReadOnlySpan<char> line, int index, bool isSectionHeader, ref (CodeOwnersParseErrorKind Kind, int Index) error)
    {
        var owners = new GitLabOwnerCollection();
        StringBuilder? text = null;
        var isComment = false;
        foreach (var range in line[index..].SplitAny(WhitespaceSearchValues))
        {
            var word = line[index..][range];
            if (word.IsEmpty)
                continue;

            if (word[0] is '[' or '#')
            {
                // GitLab stops reading the default owners at a character that they cannot have
                if (isSectionHeader)
                    break;

                // GitLab has no inline comments: it reads the owners in the rest of the line. The other words are errors for GitLab,
                // but not for this parser when they follow a '#', as GitHub has inline comments.
                isComment |= word[0] is '#';
            }

            if ((isSectionHeader && word.ContainsAnyExcept(DefaultOwnersSearchValues)) || !owners.AddReferences(word))
            {
                if (isComment)
                    continue;

                error = (word is "@" ? CodeOwnersParseErrorKind.EmptyOwner : CodeOwnersParseErrorKind.InvalidOwner, index + range.Start.GetOffset(line.Length - index));
                return default;
            }

            text ??= new StringBuilder();
            if (text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(word);
        }

        return (owners.Owners.AsReadOnly(), owners.IsAmbiguous ? text?.ToString() : null);
    }

    /// <summary>The indices of the sections, as GitLab merges them: the sections with the same name, ignoring case, are one section.</summary>
    private struct SectionIndices
    {
        private Dictionary<string, int>? _indices;
        private int _addedCount;

        public readonly int Count => _addedCount + 1;

        public int GetOrAdd(string name)
        {
            var foldedName = Fold(name);
            if (_indices is null)
            {
                // GitLab compares the name of the first section with the one of the default section with case, and the next ones without case
                if (name is DefaultSectionName)
                    return 0;

                _indices = new Dictionary<string, int>(StringComparer.Ordinal) { [DefaultSectionName] = 0 };
                _ = _indices.TryAdd(foldedName, ++_addedCount);
                return _addedCount;
            }

            if (!_indices.TryGetValue(foldedName, out var index))
            {
                index = ++_addedCount;
                _indices.Add(foldedName, index);
            }

            return index;
        }

        private static string Fold(string name)
        {
            using var sb = new PooledStringBuilder(name.Length);
            CaseFolding.AppendFolded(sb, name);
            return sb.ToString();
        }
    }
}
