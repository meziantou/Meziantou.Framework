using System.Buffers;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.CodeOwners;

/// <summary>Parses a CODEOWNERS file with the syntax of GitHub, stopping at the first error.</summary>
[StructLayout(LayoutKind.Auto)]
internal ref struct GitHubParser
{
    private static readonly SearchValues<char> PatternSeparatorSearchValues = SearchValues.Create(" \t\r\n\\");
    private static readonly SearchValues<char> MemberSeparatorSearchValues = SearchValues.Create(" \t\r\n");

    // The users, organizations and teams only use some of these characters
    private static readonly SearchValues<char> NameSearchValues = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-./");

    private readonly List<CodeOwnersEntry> _entries = [];
    private readonly ReadOnlySpan<char> _content;
    private (CodeOwnersParseErrorKind Kind, int Index)? _error;
    private int _index;

    public GitHubParser(ReadOnlySpan<char> content)
    {
        _content = content;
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

        // Parse pattern
        var (pattern, escapedPattern) = ParsePattern();
        if (pattern.Length is 0)
            return;

        ParseEntry(pattern, escapedPattern);
    }

    private void ParseEntry(string pattern, string escapedPattern)
    {
        // The pattern is explicitly left unowned when no owner follows it
        _entries.Add(new CodeOwnersEntry(pattern, escapedPattern, AsReadOnly(ParseOwners()), section: null, CodeOwnersDialect.GitHub));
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

    /// <summary>Parses the owners declared on the current line, or returns <see langword="null"/> when there are none.</summary>
    private List<CodeOwner>? ParseOwners()
    {
        List<CodeOwner>? owners = null;

        while (!EndOfFile)
        {
            ConsumeSpaces();
            if (TryConsumeEndOfLineOrEndOfFile())
                break;

            var c = Consume();

            // Inline comment
            if (c == '#')
            {
                ConsumeUntilEndOfLineOrEndOfFile();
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

    /// <summary>Parses a word that must be an owner, or returns null when it identifies nobody.</summary>
    private static CodeOwner? ParseOwner(ReadOnlySpan<char> token)
    {
        var atIndex = token.IndexOf('@');
        if (atIndex is 0)
        {
            // No user or team has these names, such as "user,", "org/" or "-user"
            var name = token[1..];
            if (name.ContainsAnyExcept(NameSearchValues) || name[0] is '/' or '-' || name[^1] is '/' || name.Contains("//", StringComparison.Ordinal) || name.Contains("/-", StringComparison.Ordinal))
                return null;

            return CodeOwner.Username(name.ToString());
        }

        // The other characters of an email address are not checked
        if (atIndex < 0 || atIndex == token.Length - 1 || token[atIndex + 1] is '@')
            return null;

        return CodeOwner.EmailAddress(token.ToString());
    }

    /// <summary>Returns a view that callers cannot cast back to a mutable list.</summary>
    private static ReadOnlyCollection<T> AsReadOnly<T>(List<T>? list)
        => list is null || list.Count is 0 ? ReadOnlyCollection<T>.Empty : new ReadOnlyCollection<T>(list);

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
