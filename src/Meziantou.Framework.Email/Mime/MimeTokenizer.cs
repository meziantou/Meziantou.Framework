using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Reads the lexical tokens of structured header fields ([RFC 5322] 3.2): comments, quoted strings, atoms.</summary>
internal ref struct MimeTokenizer
{
    private readonly ReadOnlySpan<char> _text;

    public MimeTokenizer(ReadOnlySpan<char> text)
    {
        _text = text;
    }

    public int Position { get; set; }

    public readonly bool IsAtEnd => Position >= _text.Length;

    public readonly char Current => _text[Position];

    public readonly ReadOnlySpan<char> Remaining => _text[Position..];

    /// <summary>Skips whitespace and comments (nested parentheses, with quoted pairs).</summary>
    public void SkipCfws()
    {
        while (Position < _text.Length)
        {
            var c = _text[Position];
            if (char.IsWhiteSpace(c))
            {
                Position++;
            }
            else if (c == '(')
            {
                TrySkipComment();
            }
            else
            {
                break;
            }
        }
    }

    /// <summary>Skips a comment, or the rest of the text when it does not end. The tokenizer is on the opening parenthesis.</summary>
    /// <returns><see langword="true"/> when the comment ends.</returns>
    public bool TrySkipComment()
    {
        var depth = 0;
        while (Position < _text.Length)
        {
            var c = _text[Position++];
            if (c == '\\' && Position < _text.Length)
            {
                Position++;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && --depth == 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads an address ([RFC 5322] 3.4.1): atoms and quoted strings separated by dots, <c>@</c>, then atoms separated by dots or
    /// a literal between brackets. The whitespace and the comments around the tokens are skipped, and the tokens are kept as they
    /// are written, with the quotes. Moves the position only when an address is read.
    /// </summary>
    /// <param name="inAngleBrackets"><see langword="true"/> to read an address that ends with <c>&gt;</c>, which is consumed, and that an obsolete route can precede; <see langword="false"/> to read an address that ends with <c>,</c>, <c>;</c> or the text.</param>
    /// <param name="address">The address.</param>
    /// <returns><see langword="true"/> when an address is read.</returns>
    public bool TryReadAddress(bool inAngleBrackets, out string address)
    {
        address = "";
        var tokenizer = new MimeTokenizer(Remaining);
        if (inAngleBrackets && !tokenizer.TrySkipRoute())
        {
            return false;
        }

        var builder = new SliceBuilder();
        if (!tokenizer.TryReadDotted(ref builder, allowQuotedStrings: true) || !tokenizer.TryConsume('@'))
        {
            return false;
        }

        builder.Append(tokenizer._text, tokenizer.Position - 1, tokenizer.Position);
        if (!tokenizer.TryReadDomain(ref builder))
        {
            return false;
        }

        tokenizer.SkipCfws();
        if (inAngleBrackets ? !tokenizer.TryConsume('>') : !tokenizer.IsAtEnd && tokenizer.Current is not (',' or ';'))
        {
            return false;
        }

        Position += tokenizer.Position;
        address = builder.ToString(tokenizer._text);
        return true;
    }

    /// <summary>
    /// Reads the text until the closing angle bracket, which is consumed. The brackets of the quoted strings and of the comments
    /// do not count, and a quoted string or a comment that does not end contains the rest of the text. It reads at least what
    /// <see cref="TryReadAddress"/> read before it failed, so the time to read a list of invalid addresses is linear.
    /// </summary>
    public ReadOnlySpan<char> ReadUntilClosingAngleBracket()
    {
        var start = Position;
        while (Position < _text.Length)
        {
            switch (_text[Position])
            {
                case '>':
                    Position++;
                    return _text[start..(Position - 1)];

                case '"':
                    ReadQuotedString();
                    break;

                case '(':
                    TrySkipComment();
                    break;

                default:
                    Position++;
                    break;
            }
        }

        return _text[start..];
    }

    /// <summary>Skips an obsolete route before an address: <c>@a,@b:</c>.</summary>
    private bool TrySkipRoute()
    {
        SkipCfws();
        if (IsAtEnd || Current is not ('@' or ','))
        {
            return true;
        }

        while (!TryConsume(':'))
        {
            if (TryConsume(','))
            {
                continue;
            }

            var domain = new SliceBuilder();
            if (!TryConsume('@') || !TryReadDomain(ref domain))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryReadDomain(ref SliceBuilder builder)
    {
        SkipCfws();
        if (IsAtEnd || Current != '[')
        {
            return TryReadDotted(ref builder, allowQuotedStrings: false);
        }

        var start = Position++;
        while (Position < _text.Length)
        {
            var c = _text[Position++];
            if (c == ']')
            {
                builder.Append(_text, start, Position);
                return true;
            }

            if (c is '[' or '\\' or '(' or ')' or '<' or '>' || char.IsWhiteSpace(c) || char.IsControl(c))
            {
                break;
            }
        }

        return false;
    }

    private bool TryReadDotted(ref SliceBuilder builder, bool allowQuotedStrings)
    {
        while (true)
        {
            SkipCfws();
            var start = Position;
            if (allowQuotedStrings && !IsAtEnd && Current == '"')
            {
                if (!TrySkipQuotedString())
                {
                    return false;
                }
            }
            else
            {
                while (!IsAtEnd && IsAtomCharacter(Current))
                {
                    Position++;
                }
            }

            if (Position == start)
            {
                return false;
            }

            builder.Append(_text, start, Position);
            if (!TryConsume('.'))
            {
                return true;
            }

            builder.Append(_text, Position - 1, Position);
        }
    }

    /// <summary>Skips a quoted string, or the text until a character that it cannot contain. The tokenizer is on the opening quote.</summary>
    /// <returns><see langword="true"/> when the quoted string is valid and ends.</returns>
    public bool TrySkipQuotedString()
    {
        Position++;
        while (Position < _text.Length)
        {
            var c = _text[Position++];
            if (c == '"')
            {
                return true;
            }

            if (c == '\\' && Position < _text.Length)
            {
                c = _text[Position++];
            }

            // The line and paragraph separators are line breaks for the writer
            if ((char.IsControl(c) && c != '\t') || c is '\u2028' or '\u2029')
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Returns whether a character can be in an atom ([RFC 5322] 3.2.3), or in an internationalized one ([RFC 6532] 3.2).</summary>
    public static bool IsAtomCharacter(char c) => !char.IsWhiteSpace(c) && !char.IsControl(c) && c is not ('(' or ')' or '<' or '>' or '[' or ']' or ':' or ';' or '@' or '\\' or ',' or '.' or '"');

    /// <summary>Returns the last comment of a text, without its parentheses and with its quoted pairs resolved, or <see langword="null"/> when it has none. The parentheses of the quoted strings and of the nested comments are part of them.</summary>
    public static string? GetLastComment(ReadOnlySpan<char> text)
    {
        if (!text.Contains('('))
        {
            return null;
        }

        var start = -1;
        var end = -1;
        var tokenizer = new MimeTokenizer(text);
        while (!tokenizer.IsAtEnd)
        {
            if (tokenizer.Current == '"')
            {
                tokenizer.ReadQuotedString();
            }
            else if (tokenizer.Current == '(')
            {
                var position = tokenizer.Position;
                if (tokenizer.TrySkipComment())
                {
                    start = position + 1;
                    end = tokenizer.Position - 1;
                }
            }
            else
            {
                tokenizer.Position++;
            }
        }

        if (start < 0)
        {
            return null;
        }

        var builder = new StringBuilder(end - start);
        for (var i = start; i < end; i++)
        {
            if (text[i] == '\\' && i + 1 < end)
            {
                i++;
            }

            builder.Append(text[i]);
        }

        return builder.ToString();
    }

    public bool TryConsume(char c)
    {
        SkipCfws();
        if (Position < _text.Length && _text[Position] == c)
        {
            Position++;
            return true;
        }

        return false;
    }

    /// <summary>Reads a quoted string, without its quotes and with its quoted pairs resolved. The tokenizer is on the opening quote.</summary>
    public string ReadQuotedString()
    {
        if (TryReadPlainQuotedString(out var start, out var end))
        {
            return GetTokenString(_text[start..end]);
        }

        var builder = new StringBuilder();
        Position++;
        while (Position < _text.Length)
        {
            var c = _text[Position++];
            if (c == '"')
            {
                break;
            }

            if (c == '\\' && Position < _text.Length)
            {
                c = _text[Position++];
            }
            else if (c is '\r' or '\n')
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>Reads a quoted string whose value is a slice of the text: it has no quoted pair and no line break. Otherwise, the position does not move.</summary>
    private bool TryReadPlainQuotedString(out int start, out int end)
    {
        start = Position + 1;
        var length = _text[start..].IndexOfAny("\"\\\r\n");
        if (length < 0)
        {
            // The string does not end: it contains the rest of the text
            end = _text.Length;
            Position = end;
            return true;
        }

        end = start + length;
        if (_text[end] != '"')
        {
            return false;
        }

        Position = end + 1;
        return true;
    }

    /// <summary>Reads characters until one of the delimiters or whitespace, after skipping whitespace and comments.</summary>
    public string ReadToken(ReadOnlySpan<char> delimiters) => GetTokenString(ReadTokenSpan(delimiters));

    /// <inheritdoc cref="ReadToken" />
    public ReadOnlySpan<char> ReadTokenSpan(ReadOnlySpan<char> delimiters)
    {
        SkipCfws();
        var start = Position;
        var position = start;
        while (position < _text.Length && !char.IsWhiteSpace(_text[position]) && _text[position] != '(' && !IsDelimiter(_text[position], delimiters))
        {
            position++;
        }

        Position = position;
        return _text[start..position];
    }

    /// <summary>Returns whether a character is one of a few delimiters: a loop is faster than a vectorized search, called for each character.</summary>
    private static bool IsDelimiter(char c, ReadOnlySpan<char> delimiters)
    {
        foreach (var delimiter in delimiters)
        {
            if (c == delimiter)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns a token as a string, without allocating the most common ones.</summary>
    public static string GetTokenString(ReadOnlySpan<char> token) => token switch
    {
        "text" => "text",
        "plain" => "plain",
        "html" => "html",
        "multipart" => "multipart",
        "mixed" => "mixed",
        "alternative" => "alternative",
        "related" => "related",
        "application" => "application",
        "octet-stream" => "octet-stream",
        "charset" => "charset",
        "boundary" => "boundary",
        "name" => "name",
        "filename" => "filename",
        "attachment" => "attachment",
        "inline" => "inline",
        "utf-8" => "utf-8",
        "UTF-8" => "UTF-8",
        "us-ascii" => "us-ascii",
        "iso-8859-1" => "iso-8859-1",
        "7bit" => "7bit",
        "8bit" => "8bit",
        "base64" => "base64",
        "quoted-printable" => "quoted-printable",
        _ => token.ToString(),
    };

    /// <summary>Reads a quoted string or a token.</summary>
    public string ReadValue(ReadOnlySpan<char> delimiters)
    {
        SkipCfws();
        if (Position < _text.Length && _text[Position] == '"')
        {
            return ReadQuotedString();
        }

        return ReadToken(delimiters);
    }

    /// <summary>Reads a phrase (words and quoted strings) until one of the delimiters, keeping the spaces between the words.</summary>
    public string ReadPhrase(ReadOnlySpan<char> delimiters)
    {
        var builder = new SliceBuilder();
        while (true)
        {
            SkipCfws();
            if (Position >= _text.Length || IsDelimiter(_text[Position], delimiters))
            {
                break;
            }

            var start = Position;
            var end = start;
            string? unquoted = null;
            if (_text[start] == '"')
            {
                if (!TryReadPlainQuotedString(out start, out end))
                {
                    unquoted = ReadQuotedString();
                }
            }
            else
            {
                while (end < _text.Length && !char.IsWhiteSpace(_text[end]) && _text[end] is not '"' and not '(' && !IsDelimiter(_text[end], delimiters))
                {
                    end++;
                }

                Position = end;
            }

            if (!builder.IsEmpty)
            {
                builder.AppendSpace(_text);
            }

            if (unquoted is null)
            {
                builder.Append(_text, start, end);
            }
            else
            {
                builder.Append(_text, unquoted);
            }
        }

        return builder.ToString(_text);
    }

    /// <summary>Joins slices of a text. The slices that follow each other, as in most values, are not copied.</summary>
    private struct SliceBuilder
    {
        private int _start;
        private int _end;
        private StringBuilder? _builder;

        public readonly bool IsEmpty => _builder is null ? _start == _end : _builder.Length == 0;

        public void Append(ReadOnlySpan<char> text, int start, int end)
        {
            if (_builder is null && _start == _end)
            {
                _start = start;
                _end = end;
            }
            else if (_builder is null && start == _end)
            {
                _end = end;
            }
            else
            {
                GetBuilder(text).Append(text[start..end]);
            }
        }

        /// <summary>Appends a value that is not a slice of the text.</summary>
        public void Append(ReadOnlySpan<char> text, string value) => GetBuilder(text).Append(value);

        /// <summary>Appends a space: the one that follows the last slice, when there is one.</summary>
        public void AppendSpace(ReadOnlySpan<char> text)
        {
            if (_builder is null && _end < text.Length && text[_end] == ' ')
            {
                _end++;
            }
            else
            {
                GetBuilder(text).Append(' ');
            }
        }

        private StringBuilder GetBuilder(ReadOnlySpan<char> text) => _builder ??= new StringBuilder().Append(text[_start.._end]);

        public readonly string ToString(ReadOnlySpan<char> text) => _builder?.ToString() ?? text[_start.._end].ToString();
    }

    /// <summary>Quotes a value when it contains characters that a token cannot contain ([RFC 2045] 5.1).</summary>
    public static string Quote(string value, string specials = "()<>@,;:\\\"/[]?=")
    {
        var needsQuotes = value.Length == 0;
        foreach (var c in value)
        {
            if (c <= ' ' || c >= 0x7F || specials.Contains(c, StringComparison.Ordinal))
            {
                needsQuotes = true;
                break;
            }
        }

        if (!needsQuotes)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            if (c is '"' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.Append('"').ToString();
    }
}
