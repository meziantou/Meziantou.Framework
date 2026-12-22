using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>PowerShell strings, here-strings, and escapes.</summary>
internal sealed partial class PowerShellParser
{
    private ShellEscapeSequenceSyntax ParseEscapeSequence(GreenNode? leadingTrivia, int fullStart)
    {
        var start = _lexer.Position;
        var value = ReadEscapeValue();

        return new ShellEscapeSequenceSyntax(_lexer.CreateToken(SyntaxKind.EscapeToken, start, leadingTrivia, fullStart, value));
    }

    /// <summary>Consumes the backtick at the current position and what it escapes, and returns what they stand for.</summary>
    private string ReadEscapeValue()
    {
        var start = _lexer.Position;
        _lexer.Position++;
        if (_lexer.IsAtEnd)
            return "`";

        // PowerShell 7 introduced `u{HHHH} and `e. Before, they are the letters themselves.
        if (IsPowerShellCore && _lexer.Current == 'u')
            return ReadUnicodeEscapeValue(start);

        // The escaped quote of a string in another string is doubled, as in "$("a`""b")".
        var length = Math.Max(1, _lexer.GetDoubleQuoteLength(_lexer.Position));
        _lexer.Position += length;
        var escaped = _lexer.Peek(-1);

        return escaped switch
        {
            '0' => "\0",
            'a' => "\a",
            'b' => "\b",
            'e' when IsPowerShellCore => "\u001B",
            'f' => "\f",
            'n' => "\n",
            'r' => "\r",
            't' => "\t",
            'v' => "\v",
            _ => escaped.ToString(),
        };
    }

    /// <summary>
    /// Reads a <c>`u{HHHH}</c> escape, which names a code point with 1 to 6 hexadecimal digits. Only the <c>`u</c> of a
    /// malformed one is consumed.
    /// </summary>
    private string ReadUnicodeEscapeValue(int start)
    {
        var text = _lexer.Text;
        var digits = _lexer.Position + 2;
        var end = digits;
        while (end < text.Length && char.IsAsciiHexDigit(text[end]))
        {
            end++;
        }

        if (_lexer.Peek(1) == '{' && end < text.Length && text[end] == '}' && end - digits is >= 1 and <= 6
            && int.Parse(text.AsSpan(digits, end - digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) is var codePoint and <= 0x10FFFF)
        {
            _lexer.Position = end + 1;

            // PowerShell accepts the surrogates, which are not code points of their own.
            return codePoint is >= 0xD800 and <= 0xDFFF ? ((char)codePoint).ToString() : char.ConvertFromUtf32(codePoint);
        }

        _lexer.Position++;
        AddDiagnostic(TextSpan.FromBounds(start, _lexer.Position), "SHELL0030", "A Unicode escape is written `u{x}, with 1 to 6 hexadecimal digits up to 10FFFF.");

        return "u";
    }

    private ShellQuotedStringSyntax ParseVerbatimString(GreenNode? leadingTrivia, int fullStart)
    {
        var quoteStart = _lexer.Position;
        _lexer.Position++;
        var openToken = _lexer.CreateToken(SyntaxKind.SingleQuoteToken, quoteStart, leadingTrivia, fullStart);

        var contentStart = _lexer.Position;
        var value = new StringBuilder();
        var terminated = false;
        while (!_lexer.IsAtEnd)
        {
            if (PowerShellLexer.IsSingleQuote(_lexer.Current))
            {
                // Two single quotes stand for one literal quote: the second one, which is the one PowerShell keeps.
                if (PowerShellLexer.IsSingleQuote(_lexer.Peek(1)))
                {
                    value.Append(_lexer.Peek(1));
                    _lexer.Position += 2;
                    continue;
                }

                terminated = true;
                break;
            }

            // The double quotes are doubled when the string is in the `$( )` of another one.
            _lexer.Position += Math.Max(1, _lexer.GetDoubleQuoteLength(_lexer.Position));
            value.Append(_lexer.Peek(-1));
        }

        var contentEnd = _lexer.Position;
        ShellWordPartSyntax? content = contentEnd > contentStart
            ? new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, contentStart, leadingTrivia: null, contentStart, value.ToString()))
            : null;

        ScannedToken closeToken;
        if (!terminated)
        {
            AddDiagnostic(openToken.Span, "SHELL0003", "Unterminated single-quoted string.");
            closeToken = MissingToken(SyntaxKind.SingleQuoteToken, _lexer.Position);
        }
        else
        {
            closeToken = ReadOperatorToken(SyntaxKind.SingleQuoteToken, length: 1);
        }

        return new ShellQuotedStringSyntax(openToken, content, closeToken);
    }

    private PowerShellLiteralExpressionSyntax ParseVerbatimStringExpression()
    {
        var (trivia, fullStart) = TakeTrivia();

        return CreateStringLiteral(ParseVerbatimString(trivia, fullStart), trivia, fullStart);
    }

    /// <summary>Creates the literal of a verbatim string, which is a single token.</summary>
    private static PowerShellLiteralExpressionSyntax CreateStringLiteral(ShellQuotedStringSyntax quoted, GreenNode? leadingTrivia, int fullStart)
    {
        var value = (quoted.FirstPart()?.GetSlot(0) as GreenToken)?.ValueText ?? string.Empty;

        // The node's own text, without the trivia the token will carry instead.
        return new PowerShellLiteralExpressionSyntax(SyntaxKind.PowerShellStringLiteral, new ScannedToken(SyntaxKind.GenericToken, quoted.ToString(), value, leadingTrivia: leadingTrivia, fullStart: fullStart));
    }

    /// <summary>Reads a double-quoted string, keeping embedded variables and subexpressions as child nodes.</summary>
    /// <param name="expand">Not set in the name of a command, whose variables are not replaced.</param>
    private PowerShellExpandableStringSyntax ParseExpandableString(bool expand = true)
    {
        var openToken = ReadOperatorToken(SyntaxKind.DoubleQuoteToken, _lexer.GetDoubleQuoteLength(_lexer.Position));
        var parts = new List<ShellSyntaxNode>();
        var closeLength = 0;
        while (!_lexer.IsAtEnd)
        {
            var start = _lexer.Position;
            var quoteLength = _lexer.GetDoubleQuoteLength(start);
            if (quoteLength > 0)
            {
                var secondLength = _lexer.GetDoubleQuoteLength(start + quoteLength);
                if (secondLength == 0)
                {
                    closeLength = quoteLength;
                    break;
                }

                // Two double quotes stand for one literal quote inside an expandable string: the second one, which is
                // the one PowerShell keeps.
                _lexer.Position += quoteLength + secondLength;
                parts.Add(new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia: null, start, _lexer.Peek(-1).ToString())));
            }
            else if (_lexer.Current == '`')
            {
                parts.Add(ParseEscapeSequence(leadingTrivia: null, start));
            }
            else if (!expand && GetUnexpandedSubExpressionLength() is var length and > 0)
            {
                parts.Add(new ShellLiteralWordPartSyntax(ReadOperatorToken(SyntaxKind.BareTextToken, length)));
            }
            else if (IsAtExpansion())
            {
                parts.Add(ParseExpansion(isHereString: false));
            }
            else
            {
                do
                {
                    _lexer.Position++;
                }
                while (!_lexer.IsAtEnd && _lexer.Current is not '`' and not '$' && !PowerShellLexer.IsDoubleQuote(_lexer.Current));

                parts.Add(new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia: null, start)));
            }
        }

        if (closeLength == 0)
        {
            AddDiagnostic(openToken.Span, "SHELL0003", "Unterminated double-quoted string.");
        }

        var closeToken = closeLength == 0 ? MissingToken(SyntaxKind.DoubleQuoteToken, _lexer.Position) : ReadOperatorToken(SyntaxKind.DoubleQuoteToken, closeLength);

        return new PowerShellExpandableStringSyntax(SyntaxKind.PowerShellExpandableString, openToken, ParserHelpers.List(parts), closeToken);
    }

    /// <summary>Returns whether a variable or a <c>$( )</c> starts at the current position of a string.</summary>
    private bool IsAtExpansion() => _lexer.Current == '$' && IsVariableNameStart(_lexer.Peek(1));

    private ShellExpressionSyntax ParseExpansion(bool isHereString) => _lexer.Peek(1) == '(' ? ParseSubExpressionInString(isHereString) : ParseVariableExpression();

    /// <summary>
    /// Reads a <c>$( )</c> in a string or in a word. PowerShell finds its <c>)</c> before it reads the code inside, by
    /// counting the parentheses, and there two double quotes stand for one, except in a here-string.
    /// </summary>
    private PowerShellSubExpressionSyntax ParseSubExpressionInString(bool isHereString)
    {
        var closingParenthesis = _lexer.GetClosingParenthesis(_lexer.Position + 1);
        if (!isHereString)
        {
            _lexer.QuoteDoublingLevel++;
        }

        var expression = ParseSubExpression(SyntaxKind.PowerShellSubExpression);
        if (!isHereString)
        {
            _lexer.QuoteDoublingLevel--;
        }

        if (closingParenthesis != _lexer.Position - 1 && expression.GetSlot(2) is { IsMissing: false })
        {
            AddDiagnostic(new TextSpan(_lexer.Position - 1, 1), "SHELL0030", "In the '$( )' of a string, the parentheses in quotes and in comments count too and have to be balanced.");
        }

        return expression;
    }

    /// <summary>Returns the value of a string that has no variables and no sub-expressions, or <see langword="null"/>.</summary>
    private static string? GetConstantValue(PowerShellExpandableStringSyntax expandable)
    {
        var parts = expandable.GetSlot(1);
        if (parts is null)
            return string.Empty;

        if (!parts.IsList)
            return GetConstantPartValue(parts);

        var value = new StringBuilder();
        for (var index = 0; index < parts.SlotCount; index++)
        {
            if (GetConstantPartValue(parts.GetSlot(index)) is not { } partValue)
                return null;

            value.Append(partValue);
        }

        return value.ToString();
    }

    private static string? GetConstantPartValue(GreenNode? part) => part is ShellLiteralWordPartSyntax or ShellEscapeSequenceSyntax ? ((GreenToken)part.GetSlot(0)!).ValueText : null;

    /// <summary>Returns the value of a string whose variables and sub-expressions are plain text.</summary>
    private static string GetUnexpandedValue(PowerShellExpandableStringSyntax expandable)
    {
        var parts = expandable.GetSlot(1);
        if (parts is not { IsList: true })
            return GetConstantPartValue(parts) ?? parts?.ToString() ?? string.Empty;

        var value = new StringBuilder();
        for (var index = 0; index < parts.SlotCount; index++)
        {
            var part = parts.GetSlot(index);
            value.Append(GetConstantPartValue(part) ?? part?.ToString());
        }

        return value.ToString();
    }

    // ---- here-strings ----

    /// <summary>
    /// Returns <see langword="true"/> at the start of a here-string, for a position that is at an <c>@</c> and a quote. The
    /// opening <c>@"</c> has to be the last thing on its line.
    /// </summary>
    private bool IsAtHereStringStart()
    {
        var scan = GetHereStringHeaderEnd();

        return scan >= _lexer.Text.Length || SourceText.GetLineBreakLength(_lexer.Text, scan) > 0;
    }

    /// <summary>Returns the index of what follows the <c>@"</c> at the current position and the whitespace after it.</summary>
    private int GetHereStringHeaderEnd()
    {
        var text = _lexer.Text;
        var scan = _lexer.Position + 1 + Math.Max(1, _lexer.GetDoubleQuoteLength(_lexer.Position + 1));
        while (scan < text.Length && PowerShellLexer.IsWhitespace(text[scan]))
        {
            scan++;
        }

        return scan;
    }

    /// <summary>
    /// Reads a here-string, <c>@" ... "@</c> or <c>@' ... '@</c>. The line breaks that end its header and that precede its
    /// <c>"@</c> are in the text of its first and last parts, but not in their value.
    /// </summary>
    private PowerShellExpandableStringSyntax ParseHereString()
    {
        var text = _lexer.Text;
        var isExpandable = PowerShellLexer.IsDoubleQuote(_lexer.Peek(1));
        var headerEnd = GetHereStringHeaderEnd();
        var openToken = ReadOperatorToken(SyntaxKind.HereStringStartToken, 1 + Math.Max(1, _lexer.GetDoubleQuoteLength(_lexer.Position + 1)));

        var parts = new List<ShellSyntaxNode>();
        var literalStart = _lexer.Position;
        _lexer.Position = headerEnd;
        var valueStart = headerEnd + (headerEnd < text.Length ? SourceText.GetLineBreakLength(text, headerEnd) : 0);
        var valueEnd = valueStart;
        var closeLength = 0;
        while (!_lexer.IsAtEnd)
        {
            var lineBreak = SourceText.GetLineBreakLength(text, _lexer.Position);
            if (lineBreak > 0)
            {
                valueEnd = Math.Max(valueStart, _lexer.Position);
                _lexer.Position += lineBreak;
                closeLength = GetHereStringFooterLength(isExpandable);
                if (closeLength > 0)
                    break;

                valueEnd = _lexer.Position;
                continue;
            }

            if (isExpandable && (_lexer.Current == '`' || IsAtExpansion()))
            {
                AddLiteralPart();
                parts.Add(_lexer.Current == '`' ? ParseEscapeSequence(leadingTrivia: null, _lexer.Position) : ParseExpansion(isHereString: true));
                literalStart = valueStart = valueEnd = _lexer.Position;
                continue;
            }

            _lexer.Position++;
            valueEnd = _lexer.Position;
        }

        AddLiteralPart();
        if (closeLength == 0)
        {
            AddDiagnostic(openToken.Span, "SHELL0022", "Unterminated here-string.");
        }

        var closeToken = closeLength == 0 ? MissingToken(SyntaxKind.HereStringEndToken, _lexer.Position) : ReadOperatorToken(SyntaxKind.HereStringEndToken, closeLength);

        return new PowerShellExpandableStringSyntax(isExpandable ? SyntaxKind.PowerShellHereString : SyntaxKind.PowerShellStringLiteral, openToken, ParserHelpers.List(parts), closeToken);

        void AddLiteralPart()
        {
            if (_lexer.Position > literalStart)
            {
                var value = _lexer.GetLiteralValue(valueStart, Math.Max(valueStart, valueEnd));
                parts.Add(new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, literalStart, leadingTrivia: null, literalStart, value)));
            }
        }
    }

    /// <summary>Returns the length of the <c>"@</c> at the current position, the start of a line, or 0 when there is none.</summary>
    private int GetHereStringFooterLength(bool isExpandable)
    {
        var quoteLength = isExpandable
            ? _lexer.GetDoubleQuoteLength(_lexer.Position)
            : PowerShellLexer.IsSingleQuote(_lexer.Current) ? 1 : 0;

        return quoteLength > 0 && _lexer.Peek(quoteLength) == '@' ? quoteLength + 1 : 0;
    }

    /// <summary>
    /// Reports an <c>@"</c> or <c>@'</c> followed by more text on its line. PowerShell reads it as a here-string
    /// header, which has to end its line. The rest of the line is kept as one bad token, so that it does not become
    /// the body of a here-string that never ends and the next line still parses.
    /// </summary>
    private ShellRawExpressionSyntax ParseMalformedHereStringHeader()
    {
        AddDiagnostic(new TextSpan(_lexer.Position, 2), "SHELL0022", "A here-string header must be the last thing on its line.");

        return new ShellRawExpressionSyntax(ReadOperatorToken(SyntaxKind.BadToken, _lexer.SkipLine(_lexer.Position) - _lexer.Position));
    }
}
