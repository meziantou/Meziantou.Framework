using System.Buffers;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.CodeOwners;

/// <summary>Parses a CODEOWNERS file, stopping at the first error.</summary>
[StructLayout(LayoutKind.Auto)]
internal ref struct CodeOwnersParserContext
{
    private static readonly SearchValues<char> PatternSeparatorSearchValues = SearchValues.Create(" \t\r\n\\");
    private static readonly SearchValues<char> MemberSeparatorSearchValues = SearchValues.Create(" \t\r\n");

    // The characters of the users and groups of GitLab. The users, organizations and teams of GitHub only use some of them.
    private static readonly SearchValues<char> NameSearchValues = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-./");

    // The characters that GitLab reads in the default owners of a section
    private static readonly SearchValues<char> SectionOwnerSearchValues = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-./@");

    /// <summary>The name GitLab gives to the section of the entries written before the first section header.</summary>
    private const string GitLabDefaultSectionName = "codeowners";

    private readonly List<CodeOwnersEntry> _entries = [];
    private readonly List<int> _entrySectionIndices = [];
    private readonly ReadOnlySpan<char> _content;
    private readonly CodeOwnersDialect _dialect;
    private (CodeOwnersParseErrorKind Kind, int Index)? _error;
    private CodeOwnersSection? _currentSection;
    private Dictionary<string, int>? _sectionIndices;
    private int _currentSectionIndex;
    private int _sectionCount = 1;
    private int _index;

    public CodeOwnersParserContext(ReadOnlySpan<char> content, CodeOwnersDialect dialect)
    {
        _content = content;
        _dialect = dialect;
    }

    public IReadOnlyList<CodeOwnersEntry> Parse()
    {
        while (!EndOfFile && _error is null)
        {
            ParseLine();
        }

        return AsReadOnly(_entries);
    }

    public readonly bool HasError => _error is not null;

    /// <summary>Gets the sections of the parsed entries, as GitLab merges them.</summary>
    public readonly GitLabSections CreateGitLabSections() => GitLabSections.Create(_entries, _entrySectionIndices, _sectionCount);

    /// <summary>Records the first error found. Parsing stops as soon as one is set.</summary>
    private void SetError(CodeOwnersParseErrorKind kind, int index)
    {
        _error ??= (kind, index);
    }

    public readonly CodeOwnersParseError CreateError()
    {
        var (kind, errorIndex) = _error.GetValueOrDefault();

        // The character offset is only turned into a line and a position when the file is actually invalid.
        var lineNumber = 1;
        var lineStartIndex = 0;
        var index = 0;
        while (index < errorIndex)
        {
            var c = _content[index];
            if (c is '\r')
            {
                index++;
                if (index < _content.Length && _content[index] is '\n')
                {
                    index++;
                }
            }
            else if (c is '\n')
            {
                index++;
            }
            else
            {
                index++;
                continue;
            }

            lineNumber++;
            lineStartIndex = index;
        }

        return new CodeOwnersParseError(kind, lineNumber, Math.Max(1, errorIndex - lineStartIndex + 1));
    }

    private void ParseLine()
    {
        if (TryConsumeEndOfLineOrEndOfFile())
            return;

        var c = Peek();

        // Comment
        if (c == '#')
        {
            ConsumeUntilEndOfLineOrEndOfFile();
            return;
        }

        // Section. Sections are a GitLab extension: in the GitHub syntax a line starting with '[' is a
        // pattern, because '[' opens a character class.
        if (_dialect is CodeOwnersDialect.GitLab && TryParseSection(out var section))
        {
            _currentSection = section;
            _currentSectionIndex = GetGitLabSectionIndex(section.Name);
            return;
        }

        // Parse pattern
        var (pattern, escapedPattern) = ParsePattern();
        if (pattern.Length is 0)
            return;

        ParseEntry(pattern, escapedPattern);
    }

    private void ParseEntry(string pattern, string escapedPattern)
    {
        var owners = ParseOwners();
        IReadOnlyList<CodeOwner> entryOwners;
        if (owners is not null)
        {
            entryOwners = AsReadOnly(owners);
        }
        else if (_currentSection is { HasDefaultOwners: true })
        {
            // A pattern that declares no owner inherits the ones declared on the section header.
            // The list is shared: it is never mutated once the section is parsed.
            entryOwners = _currentSection.DefaultOwners;
        }
        else
        {
            // The pattern is explicitly left unowned
            entryOwners = [];
        }

        _entries.Add(new CodeOwnersEntry(pattern, escapedPattern, entryOwners, _currentSection, _dialect));
        if (_dialect is CodeOwnersDialect.GitLab)
        {
            _entrySectionIndices.Add(_currentSectionIndex);
        }
    }

    /// <summary>Gets the index of the section GitLab adds the entries that follow a header to: the sections with the same name, ignoring case, are one section.</summary>
    private int GetGitLabSectionIndex(string name)
    {
        if (_sectionIndices is null)
        {
            // GitLab compares the name of the first section with the one of the default section with case, and the next ones without case
            if (name is GitLabDefaultSectionName)
                return 0;

            _sectionIndices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [GitLabDefaultSectionName] = 0 };
            _ = _sectionIndices.TryAdd(name, _sectionCount);
            return _sectionCount++;
        }

        if (!_sectionIndices.TryGetValue(name, out var index))
        {
            index = _sectionCount++;
            _sectionIndices.Add(name, index);
        }

        return index;
    }

    private bool TryParseSection([NotNullWhen(true)] out CodeOwnersSection? section)
    {
        // The line may not be a section after all, in which case everything consumed here must be restored
        // so the line can be parsed as a pattern.
        var startIndex = _index;

        var isOptional = false;
        if (Peek() == '^')
        {
            isOptional = true;
            _ = Consume();
        }

        if (Peek() == '[' && TryParseSectionName(out var name))
        {
            var requiredReviewerCount = 1;
            if (Peek() == '[')
            {
                requiredReviewerCount = ParseSectionRequiredReviewerCount();
            }

            // GitLab does not require a space before the default owners
            var defaultOwners = ParseSectionDefaultOwners();

            // An optional section keeps the count written in the file: '^' says no approval is
            // required, not that the header declared no count.
            section = new CodeOwnersSection(name, isOptional, requiredReviewerCount, AsReadOnly(defaultOwners));
            return true;
        }

        _index = startIndex;
        section = null;
        return false;
    }

    private bool TryParseSectionName(out string name)
    {
        var startIndex = _index;
        _ = Consume();

        // A section header cannot span multiple lines. Without this bound, an unclosed '[' would consume
        // the remaining lines of the file and silently discard them.
        var remaining = _content[_index..];
        var separatorIndex = remaining.IndexOfAny(']', '\r', '\n');
        if (separatorIndex < 0 || remaining[separatorIndex] is not ']')
        {
            SetError(CodeOwnersParseErrorKind.UnterminatedSectionHeader, startIndex);
            _index = startIndex;
            name = string.Empty;
            return false;
        }

        name = remaining[..separatorIndex].ToString();
        _index += separatorIndex + 1;
        return true;
    }

    private int ParseSectionRequiredReviewerCount()
    {
        var startIndex = _index;
        _ = Consume();

        var remaining = _content[_index..];
        var separatorIndex = remaining.IndexOfAny(']', '\r', '\n');
        if (separatorIndex < 0 || remaining[separatorIndex] is not ']')
        {
            SetError(CodeOwnersParseErrorKind.UnterminatedRequiredReviewerCount, startIndex);
            _index = startIndex;
            return 1;
        }

        var requiredReviewerCountText = remaining[..separatorIndex];
        _index += separatorIndex + 1;

        // A count of 0 is how an optional section is represented, so it cannot be allowed here: it would make
        // a section that is not prefixed by '^' report itself as optional.
        if (!int.TryParse(requiredReviewerCountText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var requiredReviewerCount) || requiredReviewerCount < 1)
        {
            SetError(CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, startIndex);
            return 1;
        }

        return requiredReviewerCount;
    }

    private List<CodeOwner> ParseSectionDefaultOwners()
    {
        var lineStartIndex = _index;
        var line = ConsumeLine();

        var defaultOwners = new List<CodeOwner>();
        var offset = 0;
        while (offset < line.Length)
        {
            var tokenStart = line[offset..].IndexOfAnyExcept(' ', '\t');
            if (tokenStart < 0)
                break;

            offset += tokenStart;
            var remaining = line[offset..];
            var tokenEnd = remaining.IndexOfAny(' ', '\t');
            var token = tokenEnd < 0 ? remaining : remaining[..tokenEnd];

            // GitLab stops parsing default owners when encountering an unexpected token
            // but keeps the default owners already parsed as valid.
            if (token[0] is '[' or '#')
                break;

            if (token is "@")
            {
                SetError(CodeOwnersParseErrorKind.EmptyOwner, lineStartIndex + offset);
            }
            else if (!token.ContainsAnyExcept(SectionOwnerSearchValues) && ParseOwner(token) is { } defaultOwner)
            {
                defaultOwners.Add(defaultOwner);
            }
            else
            {
                SetError(CodeOwnersParseErrorKind.InvalidOwner, lineStartIndex + offset);
            }

            offset += token.Length;
        }

        return defaultOwners;
    }

    /// <summary>Parses the pattern of the current line, without its escape characters and as written in the file.</summary>
    private (string Pattern, string EscapedPattern) ParsePattern()
    {
        var remaining = _content[_index..];
        var separatorIndex = remaining.IndexOfAny(PatternSeparatorSearchValues);
        if (separatorIndex < 0)
        {
            _index = _content.Length;
            var text = remaining.ToString();
            return (text, text);
        }

        var separator = remaining[separatorIndex];
        if (separator is not '\\')
        {
            var pattern = remaining[..separatorIndex].ToString();
            _index += separatorIndex;
            if (separator is ' ' or '\t')
            {
                _index++;
            }

            return (pattern, pattern);
        }

        var startIndex = _index;
        Span<char> initialBuffer = stackalloc char[128];
        using var sb = new ValueStringBuilder(initialBuffer);
        while (!EndOfFile)
        {
            var c = Peek();
            if (c is null or '\r' or '\n')
                break;

            _ = Consume();
            switch (c)
            {
                // The next character is escaped, unless the line ends: an entry never spans several lines.
                // The dangling backslash is not part of the pattern as written.
                case '\\':
                    if (Peek() is not { } escaped || escaped is '\r' or '\n')
                        return (sb.ToString(), _content[startIndex..(_index - 1)].ToString());

                    _ = Consume();
                    sb.Append(escaped);
                    break;

                case ' ':
                case '\t':
                    return (sb.ToString(), _content[startIndex..(_index - 1)].ToString());

                default:
                    sb.Append(c.GetValueOrDefault());
                    break;
            }
        }

        return (sb.ToString(), _content[startIndex.._index].ToString());
    }

    /// <summary>
    /// Parses the owners declared on the current line, or returns <see langword="null"/> when nothing follows the pattern.
    /// The list is empty when only a comment without owners follows the pattern.
    /// </summary>
    private List<CodeOwner>? ParseOwners()
    {
        List<CodeOwner>? owners = null;

        while (!EndOfFile)
        {
            ConsumeSpaces();
            if (TryConsumeEndOfLineOrEndOfFile())
                break;

            var c = Consume();

            // Inline comment. GitLab has none: it reads the owners in the rest of the line, and ignores the other words.
            // As the text after the pattern is not empty, it does not use the default owners of the section either.
            if (c == '#')
            {
                owners ??= [];
                _index--;
                var comment = ConsumeLine();
                if (_dialect is CodeOwnersDialect.GitLab)
                {
                    ParseCommentOwners(comment, owners);
                }

                break;
            }

            var tokenStartIndex = _index - 1;
            var remaining = _content[_index..];
            var separatorIndex = remaining.IndexOfAny(MemberSeparatorSearchValues);
            char? separator;
            if (separatorIndex < 0)
            {
                _index = _content.Length;
                separator = null;
            }
            else
            {
                separator = remaining[separatorIndex];
                _index += separatorIndex;
            }

            var token = _content[tokenStartIndex.._index];
            if (token is "@")
            {
                // A lone '@' does not identify anybody
                SetError(CodeOwnersParseErrorKind.EmptyOwner, tokenStartIndex);
            }
            else if (ParseOwner(token) is { } owner)
            {
                owners ??= [];
                owners.Add(owner);
            }
            else
            {
                SetError(CodeOwnersParseErrorKind.InvalidOwner, tokenStartIndex);
            }

            if (separator is null)
                break;

            if (separator is '\r' or '\n')
            {
                _ = TryConsumeEndOfLineOrEndOfFile();
                break;
            }

            _index++;
        }

        return owners;
    }

    /// <summary>Adds the owners that GitLab finds in the text of an inline comment. The other words are not errors.</summary>
    private static void ParseCommentOwners(ReadOnlySpan<char> comment, List<CodeOwner> owners)
    {
        foreach (var range in comment.SplitAny(' ', '\t'))
        {
            ParseCommentWordOwners(comment[range], owners);
        }
    }

    /// <summary>Adds the owners found in a word of an inline comment, such as <c>(@user),</c>, as the <c>ReferenceExtractor</c> of GitLab does.</summary>
    private static void ParseCommentWordOwners(ReadOnlySpan<char> word, List<CodeOwner> owners)
    {
        // The local part of an email address cannot start before this index
        var startIndex = 0;
        while (true)
        {
            var atIndex = word[startIndex..].IndexOf('@');
            if (atIndex < 0)
                return;

            atIndex += startIndex;
            var afterAt = word[(atIndex + 1)..];
            if (atIndex > startIndex && IsWordCharacter(word[atIndex - 1]))
            {
                var domainLength = GetGitLabEmailDomainLength(afterAt);
                if (domainLength > 0)
                {
                    var endIndex = atIndex + 1 + domainLength;
                    owners.Add(CodeOwner.EmailAddress(word[startIndex..endIndex].ToString()));
                    startIndex = endIndex;
                    continue;
                }
            }
            else if (atIndex is 0 || !(word[atIndex - 1] is '@' || IsWordCharacter(word[atIndex - 1])))
            {
                if (afterAt.StartsWith('@'))
                {
                    // A role must be the end of the word
                    var role = afterAt[1..];
                    if (IsKnownRole(role))
                    {
                        owners.Add(CodeOwner.Role(role.ToString()));
                        return;
                    }
                }
                else
                {
                    var nameLength = GetNameLength(afterAt);
                    if (nameLength > 0)
                    {
                        owners.Add(CodeOwner.Username(afterAt[..nameLength].ToString()));
                    }
                }
            }

            startIndex = atIndex + 1;
        }
    }

    /// <summary>
    /// Gets the length of the user or group at the start of a text, or 0. The segments of the path of a group are separated by a '/'.
    /// A segment does not start with a '-', and does not end with a '.', which ends a sentence.
    /// </summary>
    private static int GetNameLength(ReadOnlySpan<char> text)
    {
        var length = 0;
        var segmentIndex = 0;
        while (segmentIndex < text.Length && text[segmentIndex] is not '-')
        {
            var endIndex = segmentIndex;
            while (endIndex < text.Length && (IsWordCharacter(text[endIndex]) || text[endIndex] is '-' or '.'))
            {
                endIndex++;
            }

            var segmentLength = text[segmentIndex..endIndex].TrimEnd('.').Length;
            if (segmentLength is 0)
                break;

            length = segmentIndex + segmentLength;
            if (length != endIndex || endIndex >= text.Length || text[endIndex] is not '/')
                break;

            segmentIndex = endIndex + 1;
        }

        return length;
    }

    /// <summary>
    /// Gets the length of the domain of an email address at the start of a text, or 0, as GitLab reads it.
    /// It ends with a letter, a digit or a '_', so it does not include the punctuation that follows it.
    /// </summary>
    private static int GetGitLabEmailDomainLength(ReadOnlySpan<char> text)
    {
        var nextAtIndex = text.IndexOf('@');
        var length = nextAtIndex < 0 ? text.Length : nextAtIndex;
        while (length > 0 && !IsWordCharacter(text[length - 1]))
        {
            length--;
        }

        return length;
    }

    /// <summary>The <c>\w</c> of the regular expressions of Ruby, which only matches ASCII characters.</summary>
    private static bool IsWordCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_';

    /// <summary>Parses a word that must be an owner, or returns null when it identifies nobody.</summary>
    private readonly CodeOwner? ParseOwner(ReadOnlySpan<char> token)
    {
        return token[0] is '@' ? ParseUsernameOrRole(token[1..]) : ParseEmailAddress(token);
    }

    /// <summary>Classifies the text following a leading '@', or returns null when it identifies nobody.</summary>
    private readonly CodeOwner? ParseUsernameOrRole(ReadOnlySpan<char> name)
    {
        if (name.Length is 0)
            return null;

        if (name[0] is '@')
        {
            // Roles are a GitLab extension, and only Developer, Maintainer and Owner exist
            var role = name[1..];
            if (_dialect is CodeOwnersDialect.GitLab && IsKnownRole(role))
                return CodeOwner.Role(role.ToString());

            return null;
        }

        // GitLab ignores the '.' that follow a name, and no part of the path of a group ends with a '.'
        if (_dialect is CodeOwnersDialect.GitLab)
        {
            name = name.TrimEnd('.');
            return name.Length > 0 && GetNameLength(name) == name.Length ? CodeOwner.Username(name.ToString()) : null;
        }

        // No user or team has these names, such as "user,", "org/" or "-user"
        if (name.ContainsAnyExcept(NameSearchValues) || name[0] is '/' or '-' || name[^1] is '/' || name.Contains("//", StringComparison.Ordinal) || name.Contains("/-", StringComparison.Ordinal))
            return null;

        return CodeOwner.Username(name.ToString());
    }

    private static bool IsKnownRole(ReadOnlySpan<char> role)
    {
        var singular = role.Length > 0 && role[^1] is 's' or 'S' ? role[..^1] : role;
        return singular.Equals("developer", StringComparison.OrdinalIgnoreCase)
            || singular.Equals("maintainer", StringComparison.OrdinalIgnoreCase)
            || singular.Equals("owner", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns a view that callers cannot cast back to a mutable list.</summary>
    private static ReadOnlyCollection<T> AsReadOnly<T>(List<T>? list)
        => list is null || list.Count is 0 ? ReadOnlyCollection<T>.Empty : new ReadOnlyCollection<T>(list);

    private readonly CodeOwner? ParseEmailAddress(ReadOnlySpan<char> value)
    {
        var index = value.IndexOf('@');
        if (index <= 0)
            return null;

        var domain = value[(index + 1)..];
        if (_dialect is CodeOwnersDialect.GitLab)
        {
            // GitLab ignores the punctuation that follows an address, such as "user@example.com,"
            var domainLength = GetGitLabEmailDomainLength(domain);
            return domainLength > 0 ? CodeOwner.EmailAddress(value[..(index + 1 + domainLength)].ToString()) : null;
        }

        return domain.IsEmpty || domain[0] is '@' ? null : CodeOwner.EmailAddress(value.ToString());
    }

    private readonly bool EndOfFile => _index >= _content.Length;

    private readonly char? Peek()
    {
        if (_index >= _content.Length)
            return null;

        return _content[_index];
    }

    private char? Consume()
    {
        if (_index >= _content.Length)
        {
            return null;
        }

        return _content[_index++];
    }

    private bool TryConsumeEndOfLineOrEndOfFile()
    {
        if (_index >= _content.Length)
        {
            return true;
        }

        var c = _content[_index];
        if (c == '\r')
        {
            _index++;
            if (_index < _content.Length && _content[_index] == '\n')
            {
                _index++;
            }

            return true;
        }

        if (c == '\n')
        {
            _index++;
            return true;
        }

        return false;
    }

    /// <summary>Consumes the current line, including its line ending, and returns it without its line ending.</summary>
    private ReadOnlySpan<char> ConsumeLine()
    {
        var remaining = _content[_index..];
        var endOfLineIndex = remaining.IndexOfAny('\r', '\n');
        if (endOfLineIndex < 0)
        {
            _index = _content.Length;
            return remaining;
        }

        _index += endOfLineIndex;
        _ = TryConsumeEndOfLineOrEndOfFile();
        return remaining[..endOfLineIndex];
    }

    private void ConsumeUntilEndOfLineOrEndOfFile()
    {
        if (EndOfFile)
            return;

        var endOfLineIndex = _content[_index..].IndexOfAny('\r', '\n');
        if (endOfLineIndex < 0)
        {
            _index = _content.Length;
            return;
        }

        _index += endOfLineIndex;
        _ = TryConsumeEndOfLineOrEndOfFile();
    }

    private void ConsumeSpaces()
    {
        if (EndOfFile)
            return;

        var nextNonWhitespaceIndex = _content[_index..].IndexOfAnyExcept(' ', '\t');
        if (nextNonWhitespaceIndex < 0)
        {
            _index = _content.Length;
            return;
        }

        _index += nextNonWhitespaceIndex;
    }
}
