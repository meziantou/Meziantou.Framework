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
    private bool TrySkipComment()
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

        var builder = new StringBuilder();
        if (!tokenizer.TryReadDotted(builder, allowQuotedStrings: true) || !tokenizer.TryConsume('@'))
        {
            return false;
        }

        builder.Append('@');
        if (!tokenizer.TryReadDomain(builder))
        {
            return false;
        }

        tokenizer.SkipCfws();
        if (inAngleBrackets ? !tokenizer.TryConsume('>') : !tokenizer.IsAtEnd && tokenizer.Current is not (',' or ';'))
        {
            return false;
        }

        Position += tokenizer.Position;
        address = builder.ToString();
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

            if (!TryConsume('@') || !TryReadDomain(new StringBuilder()))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryReadDomain(StringBuilder builder)
    {
        SkipCfws();
        if (IsAtEnd || Current != '[')
        {
            return TryReadDotted(builder, allowQuotedStrings: false);
        }

        var start = Position++;
        while (Position < _text.Length)
        {
            var c = _text[Position++];
            if (c == ']')
            {
                builder.Append(_text[start..Position]);
                return true;
            }

            if (c is '[' or '\\' or '(' or ')' or '<' or '>' || char.IsWhiteSpace(c) || char.IsControl(c))
            {
                break;
            }
        }

        return false;
    }

    private bool TryReadDotted(StringBuilder builder, bool allowQuotedStrings)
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

            builder.Append(_text[start..Position]);
            if (!TryConsume('.'))
            {
                return true;
            }

            builder.Append('.');
        }
    }

    private bool TrySkipQuotedString()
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
    public static bool IsAtomCharacter(char c) => !char.IsWhiteSpace(c) && !char.IsControl(c) && !"()<>[]:;@\\,.\"".Contains(c, StringComparison.Ordinal);

    /// <summary>Returns the last comment of a text, without its parentheses and with its quoted pairs resolved, or <see langword="null"/> when it has none. The parentheses of the quoted strings and of the nested comments are part of them.</summary>
    public static string? GetLastComment(ReadOnlySpan<char> text)
    {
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

    /// <summary>Reads characters until one of the delimiters or whitespace, after skipping whitespace and comments.</summary>
    public string ReadToken(ReadOnlySpan<char> delimiters)
    {
        SkipCfws();
        var start = Position;
        while (Position < _text.Length && !char.IsWhiteSpace(_text[Position]) && _text[Position] != '(' && delimiters.IndexOf(_text[Position]) < 0)
        {
            Position++;
        }

        return _text[start..Position].ToString();
    }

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
        var builder = new StringBuilder();
        while (true)
        {
            SkipCfws();
            if (Position >= _text.Length || delimiters.IndexOf(_text[Position]) >= 0)
            {
                break;
            }

            string word;
            if (_text[Position] == '"')
            {
                word = ReadQuotedString();
            }
            else
            {
                var start = Position;
                while (Position < _text.Length && !char.IsWhiteSpace(_text[Position]) && _text[Position] is not '"' and not '(' && delimiters.IndexOf(_text[Position]) < 0)
                {
                    Position++;
                }

                word = _text[start..Position].ToString();
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(word);
        }

        return builder.ToString();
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
