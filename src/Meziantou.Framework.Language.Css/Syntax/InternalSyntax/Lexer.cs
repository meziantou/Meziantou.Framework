using System.Buffers;
using System.Text;
using Meziantou.Framework.Language.Css.Internals;
using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Css.Syntax.InternalSyntax;

/// <summary>Turns CSS text into the tokens of the CSS tokenizer, keeping whitespace and comments as trivia.</summary>
/// <remarks>
/// <para>
/// The tokenizer of CSS Syntax Level 3 is context-free, so the whole text is read up front. Its whitespace tokens are
/// trivia here, together with the comments it drops: whatever is on the line after a token, up to and including the
/// line break, belongs to that token, and the rest belongs to the token that follows. A parser that needs to know
/// whether two tokens touch -- <c>a.b</c> is one compound selector, <c>a .b</c> two -- looks at the trivia between them.
/// </para>
/// <para>
/// The only exception to context-freedom is the value of a <c>unicode-range</c> descriptor, which the tokenizer reads
/// with unicode ranges enabled. It is recognized from the tokens before it, as a declaration's name and colon.
/// </para>
/// </remarks>
/// <param name="source">The text to read.</param>
/// <param name="position">Where to start reading. It must be where a token of the top level of a style sheet starts.</param>
internal sealed class Lexer(SourceText source, int position = 0)
{
    public const char ByteOrderMark = '\uFEFF';

    private readonly string _text = source.Text;
    private readonly bool _isAscii = Ascii.IsValid(source.Text);
    private readonly TextCache _texts = new(source.Text.Length);

    // Reused by every token: the trivia is copied into a node before the next run is read.
    private readonly List<GreenNode?> _trivia = [];
    private List<SyntaxDiagnosticInfo>? _tokenDiagnostics;

    // The leading trivia of the token being read. A token is created with both of its trivias as soon as its text is
    // known, so that a token with trivia is allocated once, not once without trivia and once again with it.
    private GreenNode? _leading;
    private int _tokenBodyStart;
    private int _position = position;

    // Whether the next token is in the value of a unicode-range descriptor, which depends on the tokens before it
    private bool _unicodeRanges;
    private GreenToken? _previousToken;

    /// <summary>Reads every token of the text. The last one is the end-of-file token, which holds the trivia after the last real token.</summary>
    public GreenToken[] LexAll()
    {
        // The tokens are collected in a pooled buffer, and copied once, at the end, into an array of the exact size
        var tokens = ArrayPool<GreenToken>.Shared.Rent(256);
        var count = 0;
        try
        {
            while (true)
            {
                var token = Read();
                if (count == tokens.Length)
                {
                    var larger = ArrayPool<GreenToken>.Shared.Rent(tokens.Length * 2);
                    tokens.AsSpan(0, count).CopyTo(larger);
                    ArrayPool<GreenToken>.Shared.Return(tokens, clearArray: true);
                    tokens = larger;
                }

                tokens[count++] = token;
                if (token.RawKind == (int)SyntaxKind.EndOfFileToken)
                    return tokens.AsSpan(0, count).ToArray();
            }
        }
        finally
        {
            ArrayPool<GreenToken>.Shared.Return(tokens, clearArray: true);
        }
    }

    /// <summary>Reads the next token of the text. After the last one, it is the end-of-file token, which holds the trivia after it.</summary>
    public GreenToken Read()
    {
        var token = Lex(_unicodeRanges);
        var kind = (SyntaxKind)token.RawKind;
        if (kind == SyntaxKind.ColonToken && _previousToken is { RawKind: (int)SyntaxKind.IdentToken } name && CssIdentifier.EqualsIgnoreAsciiCase(name.ValueText, "unicode-range"))
        {
            _unicodeRanges = true;
        }
        else if (kind is SyntaxKind.SemicolonToken or SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken or SyntaxKind.ExclamationToken)
        {
            _unicodeRanges = false;
        }

        _previousToken = token;

        return token;
    }

    private GreenToken Lex(bool unicodeRanges)
    {
        _tokenDiagnostics = null;

        var fullStart = _position;
        _leading = LexTrivia(isTrailing: false);
        _tokenBodyStart = _position;

        // The token reads its own trailing trivia, see Create
        var token = ScanToken(unicodeRanges);
        _leading = null;

        if (_tokenDiagnostics is not { Count: > 0 })
            return token;

        // Diagnostics are recorded against the text, and stored against the start of the token, trivia included.
        var leadingWidth = _tokenBodyStart - fullStart;
        var moved = new SyntaxDiagnosticInfo[_tokenDiagnostics.Count];
        for (var i = 0; i < moved.Length; i++)
        {
            var info = _tokenDiagnostics[i];
            moved[i] = info.WithOffset(info.Offset + leadingWidth);
        }

        return (GreenToken)token.WithAdditionalDiagnostics(moved);
    }

    private GreenToken ScanToken(bool unicodeRanges)
    {
        if (_position >= _text.Length)
            return SyntaxFactory.Token(_leading, SyntaxKind.EndOfFileToken, trailing: null);

        var c = _text[_position];
        switch (c)
        {
            case '"' or '\'':
                return ScanString(c);
            case '#':
                if (CssIdentifier.IsIdentChar(Peek(1)) || CssIdentifier.IsValidEscape(_text, _position + 1))
                {
                    var start = _position;
                    _position++;
                    var name = CssIdentifier.ConsumeIdentSequence(_text, ref _position, _texts);
                    return Value(SyntaxKind.HashToken, start, name);
                }

                return Delim();
            case '(':
                return Fixed(SyntaxKind.OpenParenToken);
            case ')':
                return Fixed(SyntaxKind.CloseParenToken);
            case '[':
                return Fixed(SyntaxKind.OpenBracketToken);
            case ']':
                return Fixed(SyntaxKind.CloseBracketToken);
            case '{':
                return Fixed(SyntaxKind.OpenBraceToken);
            case '}':
                return Fixed(SyntaxKind.CloseBraceToken);
            case ',':
                return Fixed(SyntaxKind.CommaToken);
            case ':':
                return Fixed(SyntaxKind.ColonToken);
            case ';':
                return Fixed(SyntaxKind.SemicolonToken);
            case '+' or '.':
                return CssIdentifier.WouldStartNumber(_text, _position) ? ScanNumeric() : Delim();
            case '-':
                if (CssIdentifier.WouldStartNumber(_text, _position))
                    return ScanNumeric();

                if (Peek(1) == '-' && Peek(2) == '>')
                {
                    _position += 3;
                    return Create(SyntaxKind.CdcToken);
                }

                return CssIdentifier.WouldStartIdentSequence(_text, _position) ? ScanIdentLike() : Delim();
            case '<':
                if (Peek(1) == '!' && Peek(2) == '-' && Peek(3) == '-')
                {
                    _position += 4;
                    return Create(SyntaxKind.CdoToken);
                }

                return Delim();
            case '@':
                if (CssIdentifier.WouldStartIdentSequence(_text, _position + 1))
                {
                    var start = _position;
                    _position++;
                    var name = CssIdentifier.ConsumeIdentSequence(_text, ref _position, _texts);
                    return Value(SyntaxKind.AtKeywordToken, start, name);
                }

                return Delim();
            case '\\':
                if (CssIdentifier.IsValidEscape(_text, _position))
                    return ScanIdentLike();

                AddDiagnostic(_position, 1, CssDiagnosticDescriptors.InvalidEscape);
                return Delim();
            case 'u' or 'U' when unicodeRanges && Peek(1) == '+' && (Peek(2) == '?' || CssIdentifier.IsHexDigit(Peek(2))):
                return ScanUnicodeRange();
        }

        if (char.IsAsciiDigit(c))
            return ScanNumeric();

        if (CssIdentifier.IsIdentStart(c))
            return ScanIdentLike();

        return Delim();
    }

    private GreenToken Fixed(SyntaxKind kind)
    {
        _position++;
        return Create(kind);
    }

    /// <summary>Reads one character as a delimiter, keeping a surrogate pair together.</summary>
    private GreenToken Delim()
    {
        var start = _position;
        _position += char.IsHighSurrogate(_text[_position]) && char.IsLowSurrogate(Peek(1)) ? 2 : 1;
        var kind = SyntaxFacts.GetDelimKind(_text[start]);

        return kind == SyntaxKind.DelimToken ? Create(kind, _text[start.._position]) : Create(kind);
    }

    private GreenToken Value(SyntaxKind kind, int start, string value)
    {
        CheckIdentifierCharacters(start);

        // Most names are spelled as their value, which is already a string of its own.
        var text = _text.AsSpan(start, _position - start);
        if (text.SequenceEqual(value))
            return Create(kind, value);

        return CreateWithValue(kind, _texts.GetString(text), value, value);
    }

    /// <summary>Reports the first character of the token from <paramref name="start"/> that the specification does not allow in an identifier.</summary>
    private void CheckIdentifierCharacters(int start)
    {
        if (_isAscii)
            return;

        for (var i = start; i < _position; i++)
        {
            var c = _text[i];
            if (c == '\\')
            {
                // An escape stands for any character
                i++;
            }
            else if (c >= '\u0080' && !CssIdentifier.IsAllowedNonAscii(c))
            {
                AddDiagnostic(i, 1, CssDiagnosticDescriptors.UnusualIdentifierCharacter, "U+" + ((int)c).ToString("X4", CultureInfo.InvariantCulture));
                return;
            }
        }
    }

    private GreenToken ScanIdentLike()
    {
        var start = _position;
        var name = CssIdentifier.ConsumeIdentSequence(_text, ref _position, _texts);
        if (Peek(0) != '(')
            return Value(SyntaxKind.IdentToken, start, name);

        _position++;
        if (CssIdentifier.EqualsIgnoreAsciiCase(name, "url"))
        {
            // A quoted URL is a function holding a string; only an unquoted one is a url token.
            var afterParenthesis = _position;
            while (CssIdentifier.IsWhitespace(Peek(0)) && _position < _text.Length)
            {
                _position++;
            }

            var next = Peek(0);
            if (next is not ('"' or '\''))
            {
                _position = afterParenthesis;
                return ScanUrl(start);
            }

            _position = afterParenthesis;
        }

        CheckIdentifierCharacters(start);
        return CreateWithValue(SyntaxKind.FunctionToken, GetText(start), name, name);
    }

    private GreenToken ScanUrl(int start)
    {
        var value = new StringBuilder();
        SkipWhitespace();
        while (true)
        {
            if (_position >= _text.Length)
            {
                AddDiagnostic(start, _position - start, CssDiagnosticDescriptors.UnterminatedUrl);
                return UrlToken();
            }

            var c = _text[_position];
            if (c == ')')
            {
                _position++;
                return UrlToken();
            }

            if (CssIdentifier.IsWhitespace(c))
            {
                SkipWhitespace();
                if (_position >= _text.Length)
                {
                    AddDiagnostic(start, _position - start, CssDiagnosticDescriptors.UnterminatedUrl);
                    return UrlToken();
                }

                if (_text[_position] == ')')
                {
                    _position++;
                    return UrlToken();
                }

                return BadUrl("whitespace");
            }

            switch (c)
            {
                case '"' or '\'' or '(':
                    return BadUrl($"'{c}'");
                case '\\':
                    if (!CssIdentifier.IsValidEscape(_text, _position))
                        return BadUrl("a backslash followed by a line break");

                    _position++;
                    CssIdentifier.AppendCodePoint(value, CssIdentifier.ConsumeEscapedCodePoint(_text, ref _position));
                    continue;
            }

            if (CssIdentifier.IsNonPrintable(c))
                return BadUrl(string.Create(CultureInfo.InvariantCulture, $"the control character U+{(int)c:X4}"));

            if (char.IsHighSurrogate(c) && char.IsLowSurrogate(Peek(1)))
            {
                value.Append(c).Append(_text[_position + 1]);
                _position += 2;
                continue;
            }

            value.Append(c is '\0' || char.IsSurrogate(c) ? CssIdentifier.ReplacementCharacter : c);
            _position++;
        }

        GreenToken UrlToken()
        {
            var url = value.ToString();
            return CreateWithValue(SyntaxKind.UrlToken, _text[start.._position], url, url);
        }

        GreenToken BadUrl(string reason)
        {
            // What remains of a bad URL is read up to its closing parenthesis, which an escape does not end.
            var errorStart = _position;
            while (_position < _text.Length && _text[_position] != ')')
            {
                if (CssIdentifier.IsValidEscape(_text, _position))
                {
                    _position++;
                    CssIdentifier.ConsumeEscapedCodePoint(_text, ref _position);
                }
                else
                {
                    _position++;
                }
            }

            if (_position < _text.Length)
            {
                _position++;
            }

            AddDiagnostic(errorStart, 1, CssDiagnosticDescriptors.BadUrl, reason);
            return Create(SyntaxKind.BadUrlToken, _text[start.._position]);
        }
    }

    private GreenToken ScanString(char quote)
    {
        var start = _position;
        _position++;

        // Most strings hold no escape, line break, NUL or surrogate: their value is then the text between the quotes.
        while (_position < _text.Length && _text[_position] is var plain && plain != quote && plain is not ('\\' or '\n' or '\r' or '\f' or '\0') && !char.IsSurrogate(plain))
        {
            _position++;
        }

        if (_position < _text.Length && _text[_position] == quote)
        {
            _position++;
            var plainValue = _text[(start + 1)..(_position - 1)];
            return CreateWithValue(SyntaxKind.StringToken, _text[start.._position], plainValue, plainValue);
        }

        var value = new StringBuilder().Append(_text, start + 1, _position - start - 1);
        while (true)
        {
            if (_position >= _text.Length)
            {
                AddDiagnostic(start, _position - start, CssDiagnosticDescriptors.UnterminatedString);
                break;
            }

            var c = _text[_position];
            if (c == quote)
            {
                _position++;
                break;
            }

            if (CssIdentifier.IsNewline(c))
            {
                // The line break is not part of the string: it is trivia after it.
                AddDiagnostic(start, _position - start, CssDiagnosticDescriptors.UnterminatedString);
                return Create(SyntaxKind.BadStringToken, _text[start.._position]);
            }

            if (c == '\\')
            {
                _position++;
                if (_position >= _text.Length)
                    continue;

                if (CssIdentifier.IsNewline(_text[_position]))
                {
                    // An escaped line break continues the string on the next line, and is not part of its value.
                    _position += _text[_position] == '\r' && Peek(1) == '\n' ? 2 : 1;
                    continue;
                }

                CssIdentifier.AppendCodePoint(value, CssIdentifier.ConsumeEscapedCodePoint(_text, ref _position));
                continue;
            }

            if (char.IsHighSurrogate(c) && char.IsLowSurrogate(Peek(1)))
            {
                value.Append(c).Append(_text[_position + 1]);
                _position += 2;
                continue;
            }

            value.Append(c is '\0' || char.IsSurrogate(c) ? CssIdentifier.ReplacementCharacter : c);
            _position++;
        }

        var text = _text[start.._position];
        var stringValue = value.ToString();
        return CreateWithValue(SyntaxKind.StringToken, text, stringValue, stringValue);
    }

    private GreenToken ScanNumeric()
    {
        var start = _position;
        if (Peek(0) is '+' or '-')
        {
            _position++;
        }

        while (char.IsAsciiDigit(Peek(0)))
        {
            _position++;
        }

        if (Peek(0) == '.' && char.IsAsciiDigit(Peek(1)))
        {
            _position++;
            while (char.IsAsciiDigit(Peek(0)))
            {
                _position++;
            }
        }

        if (Peek(0) is 'e' or 'E' && (char.IsAsciiDigit(Peek(1)) || (Peek(1) is '+' or '-' && char.IsAsciiDigit(Peek(2)))))
        {
            _position += 2;
            while (char.IsAsciiDigit(Peek(0)))
            {
                _position++;
            }
        }

        var number = ParseNumber(_text.AsSpan(start, _position - start));
        SyntaxKind kind;
        if (CssIdentifier.WouldStartIdentSequence(_text, _position))
        {
            CssIdentifier.ConsumeIdentSequence(_text, ref _position, _texts);
            CheckIdentifierCharacters(start);
            kind = SyntaxKind.DimensionToken;
        }
        else if (Peek(0) == '%')
        {
            _position++;
            kind = SyntaxKind.PercentageToken;
        }
        else
        {
            kind = SyntaxKind.NumberToken;
        }

        var text = GetText(start);
        return CreateWithValue(kind, text, number, text);
    }

    /// <summary>Reads a number the tokenizer has already delimited. One too large for a double is infinite, as in a browser.</summary>
    internal static double ParseNumber(ReadOnlySpan<char> text)
        => double.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);

    private GreenToken ScanUnicodeRange()
    {
        var start = _position;
        _position += 2;
        var digits = 0;
        while (digits < 6 && CssIdentifier.IsHexDigit(Peek(0)))
        {
            _position++;
            digits++;
        }

        var hasQuestionMarks = false;
        while (digits < 6 && Peek(0) == '?')
        {
            _position++;
            digits++;
            hasQuestionMarks = true;
        }

        if (!hasQuestionMarks && Peek(0) == '-' && CssIdentifier.IsHexDigit(Peek(1)))
        {
            _position++;
            var endDigits = 0;
            while (endDigits < 6 && CssIdentifier.IsHexDigit(Peek(0)))
            {
                _position++;
                endDigits++;
            }
        }

        return Create(SyntaxKind.UnicodeRangeToken, _text[start.._position]);
    }

    /// <summary>Gets the text from <paramref name="start"/> to the current position, which is most often one that was read before.</summary>
    private string GetText(int start) => _texts.GetString(_text.AsSpan(start, _position - start));

    // The helpers below read the trailing trivia of the token they create, which moves the position: the text of the
    // token must be read before. The arguments of a call are evaluated before its body runs, so passing it is enough.

    /// <summary>Creates a token whose text is fixed by its kind, with its trivia. A token with no trivia, or only the usual one, is shared.</summary>
    private GreenToken Create(SyntaxKind kind) => SyntaxFactory.Token(_leading, kind, LexTrivia(isTrailing: true));

    /// <summary>Creates a token whose text is not fixed by its kind, with its trivia.</summary>
    private GreenToken Create(SyntaxKind kind, string text) => SyntaxFactory.Token(_leading, kind, text, LexTrivia(isTrailing: true));

    /// <summary>Creates a token whose text and value differ, with its trivia.</summary>
    private GreenToken CreateWithValue<TValue>(SyntaxKind kind, string text, TValue value, string valueText)
        => SyntaxFactory.TokenWithValue(_leading, kind, text, value, valueText, LexTrivia(isTrailing: true));

    private void SkipWhitespace()
    {
        while (_position < _text.Length && CssIdentifier.IsWhitespace(_text[_position]))
        {
            _position++;
        }
    }

    private GreenNode? LexTrivia(bool isTrailing)
    {
        var trivia = _trivia;
        trivia.Clear();
        while (_position < _text.Length)
        {
            var start = _position;
            var c = _text[_position];
            if (c is ' ' or '\t')
            {
                while (_position < _text.Length && _text[_position] is ' ' or '\t')
                {
                    _position++;
                }

                Add(trivia, SyntaxKind.WhitespaceTrivia, start);
                continue;
            }

            // Decoding a style sheet removes its byte order mark, but a caller may have kept it. Anywhere else, U+FEFF is a
            // character of an identifier.
            if (c == ByteOrderMark && _position == 0)
            {
                _position++;
                Add(trivia, SyntaxKind.WhitespaceTrivia, start);
                continue;
            }

            if (CssIdentifier.IsNewline(c))
            {
                _position += c == '\r' && Peek(1) == '\n' ? 2 : 1;
                Add(trivia, SyntaxKind.EndOfLineTrivia, start);

                // The line is over, so whatever comes next belongs to the next token.
                if (isTrailing)
                    break;

                continue;
            }

            if (c == '/' && Peek(1) == '*')
            {
                var end = _text.IndexOf("*/", _position + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    _position = _text.Length;
                    Add(trivia, SyntaxKind.MultiLineCommentTrivia, start, new SyntaxDiagnosticInfo(0, _position - start, CssDiagnosticDescriptors.UnterminatedComment, []));
                }
                else
                {
                    _position = end + 2;
                    Add(trivia, SyntaxKind.MultiLineCommentTrivia, start);
                }

                continue;
            }

            break;
        }

        // The list copies the items, so the buffer can be reused for the next run of trivia.
        return SyntaxFactory.List(trivia);
    }

    private void Add(List<GreenNode?> trivia, SyntaxKind kind, int start, params SyntaxDiagnosticInfo[] diagnostics)
    {
        GreenNode item = SyntaxFactory.Trivia(kind, _text.AsSpan(start, _position - start));
        if (diagnostics.Length > 0)
        {
            item = item.WithAdditionalDiagnostics(diagnostics);
        }

        trivia.Add(item);
    }

    private void AddDiagnostic(int start, int width, DiagnosticDescriptor descriptor, params object?[]? arguments)
        => (_tokenDiagnostics ??= []).Add(new SyntaxDiagnosticInfo(start - _tokenBodyStart, Math.Max(0, width), descriptor, arguments));

    private char Peek(int offset) => CssIdentifier.CharAt(_text, _position + offset);
}
