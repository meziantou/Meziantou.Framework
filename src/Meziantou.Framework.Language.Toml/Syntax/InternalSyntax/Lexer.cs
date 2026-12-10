using System.Buffers;
using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Language.Toml.Internals;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Toml.Syntax.InternalSyntax;

/// <summary>Turns TOML text into tokens, keeping whitespace, line breaks, and comments as trivia.</summary>
/// <remarks>
/// Trivia is split the way it reads: whitespace and comments up to and including the end of a line belong to the
/// token that ends that line, and everything after belongs to the token that follows. That is what makes a comment on
/// its own line attach to the thing it describes rather than to the thing above it.
/// </remarks>
internal sealed class Lexer(SourceText source, TomlVersion version)
{
    // The characters of a string that end it, change its value, or are reported: its quote, a backslash in a basic
    // string, and the control characters, among which the line breaks, except a line feed in a multi-line string. The
    // surrogates are looked for separately, so that the search stays on ASCII.
    private static readonly SearchValues<char> BasicStringSpecialChars = CreateStringSpecialChars('"', isMultiLine: false);
    private static readonly SearchValues<char> MultiLineBasicStringSpecialChars = CreateStringSpecialChars('"', isMultiLine: true);
    private static readonly SearchValues<char> LiteralStringSpecialChars = CreateStringSpecialChars('\'', isMultiLine: false);
    private static readonly SearchValues<char> MultiLineLiteralStringSpecialChars = CreateStringSpecialChars('\'', isMultiLine: true);

    private readonly string _text = source.Text;

    // Reused by every token: the trivia is copied into a node before the next run is read.
    private readonly List<GreenNode?> _trivia = [];
    private StringBuilder? _stringBuilder;
    private List<SyntaxDiagnosticInfo>? _tokenDiagnostics;
    private int _tokenBodyStart;

    /// <summary>Gets or sets where the next token will be read from.</summary>
    public int Position { get; set; }

    public GreenToken Lex(LexerMode mode)
    {
        _tokenDiagnostics = null;

        var fullStart = Position;
        var leading = LexTrivia(isTrailing: false);
        _tokenBodyStart = Position;

        var kind = ScanTokenBody(mode, out var text, out var value, out var valueText);
        var trailing = LexTrivia(isTrailing: true);

        var token = kind switch
        {
            SyntaxKind.BadToken => SyntaxFactory.BadToken(leading, text, trailing),
            SyntaxKind.EndOfFileToken => SyntaxFactory.Token(leading, kind, text, trailing),
            _ when valueText is not null => SyntaxFactory.TokenWithValue(leading, kind, text, value, valueText, trailing),
            _ when SyntaxFacts.GetText(kind).Length > 0 => SyntaxFactory.Token(leading, kind, trailing),
            _ => SyntaxFactory.Token(leading, kind, text, trailing),
        };

        if (_tokenDiagnostics is not { Count: > 0 })
            return token;

        // Diagnostics are recorded against the text, and stored against the start of the token, trivia included.
        var leadingWidth = _tokenBodyStart - fullStart;
        var moved = _tokenDiagnostics.Select(info => info.WithOffset(info.Offset + leadingWidth)).ToArray();

        return (GreenToken)token.WithAdditionalDiagnostics(moved);
    }

    private SyntaxKind ScanTokenBody(LexerMode mode, out string text, out object? value, out string? valueText)
    {
        value = null;
        valueText = null;
        if (IsAtEnd)
        {
            text = "";
            return SyntaxKind.EndOfFileToken;
        }

        switch (Current)
        {
            case '[' when mode == LexerMode.Key && LookAhead == '[':
                return Punctuation(SyntaxKind.OpenBracketOpenBracketToken, out text);
            case ']' when mode == LexerMode.Key && LookAhead == ']':
                return Punctuation(SyntaxKind.CloseBracketCloseBracketToken, out text);
            case '[':
                return Punctuation(SyntaxKind.OpenBracketToken, out text);
            case ']':
                return Punctuation(SyntaxKind.CloseBracketToken, out text);
            case '{':
                return Punctuation(SyntaxKind.OpenBraceToken, out text);
            case '}':
                return Punctuation(SyntaxKind.CloseBraceToken, out text);
            case '=':
                return Punctuation(SyntaxKind.EqualsToken, out text);
            case ',':
                return Punctuation(SyntaxKind.CommaToken, out text);
            case '.' when mode == LexerMode.Key:
                return Punctuation(SyntaxKind.DotToken, out text);
            case '"':
                return ScanBasicString(out text, out value, out valueText);
            case '\'':
                return ScanLiteralString(out text, out value, out valueText);
            default:
                return mode == LexerMode.Key ? ScanBareKey(out text, out value, out valueText) : ScanBareValue(out text, out value, out valueText);
        }
    }

    private SyntaxKind Punctuation(SyntaxKind kind, out string text)
    {
        text = SyntaxFacts.GetText(kind);
        Position += text.Length;

        return kind;
    }

    /// <summary>Reads a bare key, and anything glued to it, as one token.</summary>
    /// <remarks>
    /// A character a bare key cannot hold does not end it: <c>a!b</c> is one mistake, reported once, rather than a key
    /// followed by stray text that would also be reported as a missing <c>=</c>.
    /// </remarks>
    private SyntaxKind ScanBareKey(out string text, out object? value, out string? valueText)
    {
        var start = ScanWord(IsKeyDelimiter);
        text = _text[start..Position];
        if (SyntaxFacts.IsBareKey(text))
        {
            value = text;
            valueText = text;
            return SyntaxKind.BareKeyToken;
        }

        value = null;
        valueText = null;
        AddDiagnostic(start, Position - start, TomlDiagnosticDescriptors.InvalidKey, text);
        return SyntaxKind.BadToken;
    }

    /// <summary>Reads a value written without quotes: a boolean, a number, a date, or a time.</summary>
    private SyntaxKind ScanBareValue(out string text, out object? value, out string? valueText)
    {
        value = null;
        valueText = null;
        var start = ScanWord(IsValueDelimiter);

        // A date and a time may be separated by a space, which otherwise ends a word.
        if (Position - start == 10 && Current == ' ' && IsDateShaped(start) && IsAsciiDigit(Position + 1) && IsAsciiDigit(Position + 2) && CharAt(Position + 3) == ':')
        {
            Position++;
            ScanWord(IsValueDelimiter);
        }

        text = _text[start..Position];
        switch (text)
        {
            case "true":
                return SyntaxKind.TrueKeyword;
            case "false":
                return SyntaxKind.FalseKeyword;
        }

        switch (ScalarParser.ParseDateTime(text, out var dateTimeKind, out var dateTime, out var omitsSeconds, out var reason))
        {
            case ScalarParser.Result.Success:
                if (omitsSeconds && version < TomlVersion.V1_1)
                {
                    AddDiagnostic(start, Position - start, TomlDiagnosticDescriptors.RequiresNewerVersion, "A time without seconds", "1.1");
                }

                value = dateTime;
                valueText = text;
                return dateTimeKind;
            case ScalarParser.Result.Invalid:
                return Bad(TomlDiagnosticDescriptors.InvalidDateTime, text);
            case ScalarParser.Result.Unsupported:
                return Bad(TomlDiagnosticDescriptors.UnsupportedDateTime, text, reason);
        }

        switch (ScalarParser.ParseInteger(text, out var integer))
        {
            case ScalarParser.Result.Success:
                value = integer;
                valueText = integer.ToString(CultureInfo.InvariantCulture);
                return SyntaxKind.IntegerToken;
            case ScalarParser.Result.Unsupported:
                return Bad(TomlDiagnosticDescriptors.IntegerOutOfRange, text);
        }

        switch (ScalarParser.ParseFloat(text, out var number))
        {
            case ScalarParser.Result.Success:
                value = number;
                valueText = number.ToString(CultureInfo.InvariantCulture);
                return SyntaxKind.FloatToken;
            case ScalarParser.Result.Unsupported:
                return Bad(TomlDiagnosticDescriptors.FloatOutOfRange, text);
        }

        return Bad(LooksNumeric(text) ? TomlDiagnosticDescriptors.InvalidNumber : TomlDiagnosticDescriptors.InvalidValue, text);

        SyntaxKind Bad(DiagnosticDescriptor descriptor, params object?[] arguments)
        {
            AddDiagnostic(start, Position - start, descriptor, arguments);
            return SyntaxKind.BadToken;
        }

        static bool LooksNumeric(string text) => text switch
        {
            [>= '0' and <= '9', ..] => true,
            ['+' or '-', >= '0' and <= '9' or '.' or 'i' or 'n', ..] => true,
            ['.', >= '0' and <= '9', ..] => true,
            _ => false,
        };
    }

    /// <summary>Consumes characters up to the next delimiter, and at least one, so that lexing always moves.</summary>
    private int ScanWord(Func<char, bool> isDelimiter)
    {
        var start = Position;
        while (!IsAtEnd && !isDelimiter(Current))
        {
            Position++;
        }

        if (Position == start)
        {
            Position++;
        }

        return start;
    }

    /// <summary>Reads a basic string, or a multi-line one when it opens with three quotes.</summary>
    /// <remarks>
    /// A single-line string ends at its closing quote or at the end of its line, whichever comes first. Stopping at the
    /// line keeps the lines below out of it: otherwise one missing quote would turn the rest of the document into a
    /// single string, and every quote after it would open or close the wrong one.
    /// </remarks>
    private SyntaxKind ScanBasicString(out string text, out object? value, out string? valueText)
    {
        var start = Position;
        var isMultiLine = LookAhead == '"' && CharAt(Position + 2) == '"';
        if (isMultiLine)
        {
            Position += 3;
            SkipNewLine();
        }
        else
        {
            Position++;
        }

        valueText = ScanStringValue('"', isMultiLine, isMultiLine ? MultiLineBasicStringSpecialChars : BasicStringSpecialChars, out var terminated);
        if (!terminated)
        {
            AddDiagnostic(start, Position - start, TomlDiagnosticDescriptors.UnterminatedString);
        }

        text = _text[start..Position];
        value = valueText;

        return isMultiLine ? SyntaxKind.MultiLineBasicStringToken : SyntaxKind.BasicStringToken;
    }

    /// <summary>Reads a literal string, or a multi-line one when it opens with three single quotes.</summary>
    private SyntaxKind ScanLiteralString(out string text, out object? value, out string? valueText)
    {
        var start = Position;
        var isMultiLine = LookAhead == '\'' && CharAt(Position + 2) == '\'';
        if (isMultiLine)
        {
            Position += 3;
            SkipNewLine();
        }
        else
        {
            Position++;
        }

        valueText = ScanStringValue('\'', isMultiLine, isMultiLine ? MultiLineLiteralStringSpecialChars : LiteralStringSpecialChars, out var terminated);
        if (!terminated)
        {
            AddDiagnostic(start, Position - start, TomlDiagnosticDescriptors.UnterminatedString);
        }

        text = _text[start..Position];
        value = valueText;

        return isMultiLine ? SyntaxKind.MultiLineLiteralStringToken : SyntaxKind.LiteralStringToken;
    }

    /// <summary>Reads the content of a string up to its closing delimiter, which it consumes, and returns its value.</summary>
    /// <remarks>
    /// Most strings are their value as written: the value is then the text between the delimiters. The characters that
    /// may change the value, or that must be reported, are found with <paramref name="specialChars"/> and the
    /// surrogates; the runs between them are copied as they are into a builder only once the value differs from the text.
    /// </remarks>
    private string ScanStringValue(char quote, bool isMultiLine, SearchValues<char> specialChars, out bool terminated)
    {
        // The value is the text from runStart to Position, followed by the content of the builder once there is one
        StringBuilder? builder = null;
        var runStart = Position;
        terminated = false;

        // The position of the next special character, or the end of the text when there is none. It stays valid while
        // the surrogates before it are read, so that a string full of them is not searched again after each one.
        var nextSpecial = -1;
        while (true)
        {
            if (nextSpecial < Position)
            {
                var index = _text.AsSpan(Position).IndexOfAny(specialChars);
                nextSpecial = index < 0 ? _text.Length : Position + index;
            }

            var surrogate = _text.AsSpan(Position, nextSpecial - Position).IndexOfAnyInRange('\uD800', '\uDFFF');
            Position = surrogate < 0 ? nextSpecial : Position + surrogate;
            if (IsAtEnd)
                break;

            var current = Current;
            if (char.IsSurrogate(current))
            {
                // A pair is part of the value as written, and a lone surrogate is reported and kept.
                while (Position < nextSpecial && char.IsSurrogate(Current))
                {
                    ScanVerbatimCharacter();
                }

                continue;
            }

            if (current == quote)
            {
                if (!isMultiLine)
                {
                    var result = GetStringValue(builder, runStart);
                    Position++;
                    terminated = true;
                    return result;
                }

                if (LookAhead == quote && CharAt(Position + 2) == quote)
                {
                    // The content may end with up to two quotes, so the delimiter is the last three of a run of up to five.
                    // A sixth quote is not part of the string.
                    var count = 3;
                    while (count < 5 && CharAt(Position + count) == quote)
                    {
                        count++;
                    }

                    Position += count - 3;
                    var result = GetStringValue(builder, runStart);
                    Position += 3;
                    terminated = true;
                    return result;
                }

                Position++;
                continue;
            }

            if (!isMultiLine && current is '\r' or '\n')
                break;

            if (current == '\\' && quote == '"')
            {
                builder = AppendRun(builder, runStart);
                if (!isMultiLine || !TrySkipLineEndingBackslash())
                {
                    ScanEscapeSequence(builder, isMultiLine);
                }

                runStart = Position;
                continue;
            }

            // Line breaks in a multi-line string are read as a line feed whatever the text uses.
            if (isMultiLine && current == '\r' && LookAhead == '\n')
            {
                builder = AppendRun(builder, runStart).Append('\n');
                Position += 2;
                runStart = Position;
                continue;
            }

            ScanVerbatimCharacter();
        }

        return GetStringValue(builder, runStart);
    }

    /// <summary>Copies the run of text from <paramref name="runStart"/> to the current position into the builder, creating it when needed.</summary>
    private StringBuilder AppendRun(StringBuilder? builder, int runStart)
    {
        if (builder is null)
        {
            builder = _stringBuilder ??= new StringBuilder();
            builder.Clear();
        }

        return builder.Append(_text.AsSpan(runStart, Position - runStart));
    }

    private string GetStringValue(StringBuilder? builder, int runStart)
        => builder is null ? _text.Substring(runStart, Position - runStart) : AppendRun(builder, runStart).ToString();

    /// <summary>Skips the line break that may follow the opening delimiter of a multi-line string, which is not part of its value.</summary>
    private void SkipNewLine()
    {
        if (Current == '\n')
        {
            Position++;
        }
        else if (Current == '\r' && LookAhead == '\n')
        {
            Position += 2;
        }
    }

    /// <summary>Reads one character of a string, reporting the ones a string cannot contain unescaped.</summary>
    /// <remarks>Line breaks in a multi-line string are read as a line feed whatever the text uses.</remarks>
    private void ScanStringCharacter(StringBuilder builder, bool isMultiLine)
    {
        var current = Current;
        if (isMultiLine && current == '\n')
        {
            builder.Append('\n');
            Position++;
            return;
        }

        if (isMultiLine && current == '\r' && LookAhead == '\n')
        {
            builder.Append('\n');
            Position += 2;
            return;
        }

        var start = Position;
        ScanVerbatimCharacter();
        builder.Append(_text.AsSpan(start, Position - start));
    }

    /// <summary>Reads one character of a string that is part of its value as written, reporting it when a string cannot contain it unescaped.</summary>
    /// <remarks>A surrogate pair is read as one character.</remarks>
    private void ScanVerbatimCharacter()
    {
        var current = Current;
        if (char.IsHighSurrogate(current) && char.IsLowSurrogate(LookAhead))
        {
            Position += 2;
            return;
        }

        if (IsControlCharacter(current) || char.IsSurrogate(current))
        {
            AddDiagnostic(Position, 1, current == '\r' ? TomlDiagnosticDescriptors.BareCarriageReturn : TomlDiagnosticDescriptors.InvalidCharacter, ToCodePoint(current));
        }

        Position++;
    }

    /// <summary>Skips a backslash that ends its line in a multi-line basic string, with all the whitespace and line breaks after it.</summary>
    private bool TrySkipLineEndingBackslash()
    {
        var next = Position + 1;
        while (CharAt(next) is ' ' or '\t')
        {
            next++;
        }

        if (!(CharAt(next) == '\n' || (CharAt(next) == '\r' && CharAt(next + 1) == '\n')))
            return false;

        Position = next;
        while (!IsAtEnd)
        {
            if (Current is ' ' or '\t' or '\n')
            {
                Position++;
            }
            else if (Current == '\r' && LookAhead == '\n')
            {
                Position += 2;
            }
            else
            {
                break;
            }
        }

        return true;
    }

    private void ScanEscapeSequence(StringBuilder builder, bool isMultiLine)
    {
        var escapeStart = Position;
        Position++;

        // A backslash that ends the text or a single-line string has nothing to escape.
        if (IsAtEnd || (!isMultiLine && Current is '\r' or '\n'))
        {
            AddDiagnostic(escapeStart, 1, TomlDiagnosticDescriptors.InvalidEscapeSequence, "\\");
            return;
        }

        var current = Current;
        switch (current)
        {
            case '"' or '\\':
                builder.Append(current);
                Position++;
                break;
            case 'b':
                builder.Append('\b');
                Position++;
                break;
            case 't':
                builder.Append('\t');
                Position++;
                break;
            case 'n':
                builder.Append('\n');
                Position++;
                break;
            case 'f':
                builder.Append('\f');
                Position++;
                break;
            case 'r':
                builder.Append('\r');
                Position++;
                break;
            case 'e':
                builder.Append('\u001B');
                Position++;
                ReportIfTooNew(escapeStart, "The escape sequence '\\e'");
                break;
            case 'x':
                ScanHexEscape(builder, escapeStart, digitCount: 2);
                ReportIfTooNew(escapeStart, "The escape sequence '\\xHH'");
                break;
            case 'u':
                ScanHexEscape(builder, escapeStart, digitCount: 4);
                break;
            case 'U':
                ScanHexEscape(builder, escapeStart, digitCount: 8);
                break;
            default:
                // The character after the backslash is kept, so the value is still close to what was meant.
                AddDiagnostic(escapeStart, 2, TomlDiagnosticDescriptors.InvalidEscapeSequence, _text.Substring(escapeStart, 2));
                ScanStringCharacter(builder, isMultiLine);
                break;
        }
    }

    /// <summary>Reads the hex digits of <c>\x</c>, <c>\u</c>, or <c>\U</c>, stopping at the first character that is not one.</summary>
    /// <remarks>Stopping there matters: that character may be the closing quote, which must still end the string.</remarks>
    private void ScanHexEscape(StringBuilder builder, int escapeStart, int digitCount)
    {
        Position++;

        var codePoint = 0L;
        for (var i = 0; i < digitCount; i++)
        {
            if (IsAtEnd || !char.IsAsciiHexDigit(Current))
            {
                AddDiagnostic(escapeStart, Position - escapeStart, TomlDiagnosticDescriptors.InvalidEscapeSequence, _text[escapeStart..Position]);
                return;
            }

            codePoint = (codePoint * 16) + (char.IsAsciiDigit(Current) ? Current - '0' : (Current | 0x20) - 'a' + 10);
            Position++;
        }

        if (codePoint > 0x10FFFF || codePoint is >= 0xD800 and <= 0xDFFF)
        {
            AddDiagnostic(escapeStart, Position - escapeStart, TomlDiagnosticDescriptors.InvalidUnicodeEscapeSequence, _text[escapeStart..Position]);
            return;
        }

        builder.Append(char.ConvertFromUtf32((int)codePoint));
    }

    private void ReportIfTooNew(int escapeStart, string feature)
    {
        if (version < TomlVersion.V1_1)
        {
            AddDiagnostic(escapeStart, Position - escapeStart, TomlDiagnosticDescriptors.RequiresNewerVersion, feature, "1.1");
        }
    }

    private GreenNode? LexTrivia(bool isTrailing)
    {
        var trivia = _trivia;
        trivia.Clear();
        while (!IsAtEnd)
        {
            var start = Position;
            if (Current is ' ' or '\t')
            {
                while (!IsAtEnd && Current is ' ' or '\t')
                {
                    Position++;
                }

                Add(trivia, SyntaxKind.WhitespaceTrivia, start);
                continue;
            }

            // A byte order mark is not part of the document it starts.
            if (Position == 0 && Current == '\uFEFF')
            {
                Position++;
                Add(trivia, SyntaxKind.WhitespaceTrivia, start);
                continue;
            }

            // Anything else that looks like whitespace is kept as whitespace, so the tokens around it still read the
            // way they were meant to, but TOML only has two whitespace characters.
            if (IsNonTomlWhitespace(Current))
            {
                while (!IsAtEnd && IsNonTomlWhitespace(Current))
                {
                    Position++;
                }

                Add(trivia, SyntaxKind.WhitespaceTrivia, start, new SyntaxDiagnosticInfo(0, Position - start, TomlDiagnosticDescriptors.InvalidWhitespace, [ToCodePoint(_text[start])]));
                continue;
            }

            if (Current is '\r' or '\n')
            {
                if (Current == '\r' && LookAhead != '\n')
                {
                    // A carriage return on its own is not a line break in TOML, but it ends a line for everyone reading
                    // the file, so it is kept as one and reported.
                    Position++;
                    Add(trivia, SyntaxKind.EndOfLineTrivia, start, new SyntaxDiagnosticInfo(0, 1, TomlDiagnosticDescriptors.BareCarriageReturn, []));
                }
                else
                {
                    Position += Current == '\r' ? 2 : 1;
                    Add(trivia, SyntaxKind.EndOfLineTrivia, start);
                }

                // The line is over, so whatever comes next belongs to the next token.
                if (isTrailing)
                    break;

                continue;
            }

            if (Current == '#')
            {
                List<SyntaxDiagnosticInfo>? diagnostics = null;
                Position++;
                while (!IsAtEnd && Current is not '\r' and not '\n')
                {
                    if (char.IsHighSurrogate(Current) && char.IsLowSurrogate(LookAhead))
                    {
                        Position += 2;
                        continue;
                    }

                    if (IsControlCharacter(Current) || char.IsSurrogate(Current))
                    {
                        (diagnostics ??= []).Add(new SyntaxDiagnosticInfo(Position - start, 1, TomlDiagnosticDescriptors.InvalidCharacter, [ToCodePoint(Current)]));
                    }

                    Position++;
                }

                Add(trivia, SyntaxKind.CommentTrivia, start, diagnostics?.ToArray() ?? []);
                continue;
            }

            break;
        }

        // The list copies the items, so the buffer can be reused for the next run of trivia.
        return trivia.Count == 0 ? null : SyntaxFactory.List(CollectionsMarshal.AsSpan(trivia));
    }

    private void Add(List<GreenNode?> trivia, SyntaxKind kind, int start, params SyntaxDiagnosticInfo[] diagnostics)
    {
        GreenNode item = SyntaxFactory.Trivia(kind, _text.AsSpan(start, Position - start));
        if (diagnostics.Length > 0)
        {
            item = item.WithAdditionalDiagnostics(diagnostics);
        }

        trivia.Add(item);
    }

    private void AddDiagnostic(int start, int width, DiagnosticDescriptor descriptor, params object?[]? arguments)
        => (_tokenDiagnostics ??= []).Add(new SyntaxDiagnosticInfo(start - _tokenBodyStart, Math.Max(0, width), descriptor, arguments));

    private bool IsAtEnd => Position >= _text.Length;
    private char Current => CharAt(Position);
    private char LookAhead => CharAt(Position + 1);

    private char CharAt(int position) => position < _text.Length ? _text[position] : '\0';

    private bool IsAsciiDigit(int position) => position < _text.Length && char.IsAsciiDigit(_text[position]);

    private bool IsDateShaped(int start)
        => IsAsciiDigit(start) && IsAsciiDigit(start + 1) && IsAsciiDigit(start + 2) && IsAsciiDigit(start + 3) && CharAt(start + 4) == '-'
            && IsAsciiDigit(start + 5) && IsAsciiDigit(start + 6) && CharAt(start + 7) == '-' && IsAsciiDigit(start + 8) && IsAsciiDigit(start + 9);

    /// <summary>Gets whether a character ends a bare key.</summary>
    private static bool IsKeyDelimiter(char value)
        => value is ' ' or '\t' or '\r' or '\n' or '#' or '=' or '.' or '[' or ']' or '{' or '}' or ',' or '"' or '\'' || IsNonTomlWhitespace(value);

    /// <summary>Gets whether a character ends a value written without quotes.</summary>
    /// <remarks>Unlike in a key, a dot does not: it is part of a float.</remarks>
    private static bool IsValueDelimiter(char value)
        => value is ' ' or '\t' or '\r' or '\n' or '#' or '=' or '[' or ']' or '{' or '}' or ',' or '"' or '\'' || IsNonTomlWhitespace(value);

    private static bool IsNonTomlWhitespace(char value)
        => value is not (' ' or '\t' or '\r' or '\n') && (char.IsWhiteSpace(value) || value == '\uFEFF');

    /// <summary>Gets whether a character is a control character, other than tab, that TOML does not allow in text.</summary>
    private static bool IsControlCharacter(char value) => value is (< ' ' and not '\t') or '\u007F';

    private static SearchValues<char> CreateStringSpecialChars(char quote, bool isMultiLine)
    {
        var chars = new List<char> { quote };
        if (quote == '"')
        {
            chars.Add('\\');
        }

        for (var value = '\0'; value <= '\u007F'; value++)
        {
            if (IsControlCharacter(value) && !(isMultiLine && value == '\n'))
            {
                chars.Add(value);
            }
        }

        return SearchValues.Create(CollectionsMarshal.AsSpan(chars));
    }

    private static string ToCodePoint(char value) => ((int)value).ToString("X4", CultureInfo.InvariantCulture);
}
