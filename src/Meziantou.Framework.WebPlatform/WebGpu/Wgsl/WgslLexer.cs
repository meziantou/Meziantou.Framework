namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The kind of a token of WGSL (https://gpuweb.github.io/gpuweb/wgsl/#tokens).</summary>
internal enum WgslTokenKind : byte
{
    EndOfFile,
    Identifier,
    IntLiteral,
    FloatLiteral,
    Punctuator,

    /// <summary>The <c>&lt;</c> that starts a template list (https://gpuweb.github.io/gpuweb/wgsl/#syntax_sym-_template_args_start).</summary>
    TemplateArgsStart,

    /// <summary>The <c>&gt;</c> that ends a template list (https://gpuweb.github.io/gpuweb/wgsl/#syntax_sym-_template_args_end).</summary>
    TemplateArgsEnd,
}

/// <summary>A token: its text and its position in the source (in UTF-16 code units).</summary>
internal readonly record struct WgslToken(WgslTokenKind Kind, string Text, int Offset, int Length)
{
    public bool Is(string punctuator) => Kind == WgslTokenKind.Punctuator && Text == punctuator;

    public bool IsIdentifier(string name) => Kind == WgslTokenKind.Identifier && Text == name;

    public override string ToString() => Text;
}

/// <summary>
/// Splits a WGSL source into tokens (https://gpuweb.github.io/gpuweb/wgsl/#parsing): the blankspaces and the comments are
/// skipped, and the template lists are found first (https://gpuweb.github.io/gpuweb/wgsl/#template-lists-sec), so that the
/// <c>&lt;</c> and <c>&gt;</c> that delimit them are not read as operators.
/// </summary>
internal static class WgslLexer
{
    /// <summary>The longest source the compiler accepts, in UTF-16 code units.</summary>
    public const int MaxSourceLength = 16 * 1024 * 1024;

    private static readonly string[] Punctuators =
    [
        ">>=", "<<=", "->", "&&", "||", "==", "!=", "<=", ">=", "<<", ">>", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=",
        "&", "@", "/", "!", "[", "]", "{", "}", ":", ",", "=", ">", "<", "%", "-", ".", "+", "|", ";", "*", "~", "(", ")", "^", "_",
    ];

    /// <summary>Tokenizes a source; reports the first invalid character as an error.</summary>
    public static List<WgslToken> Tokenize(string source, WgslDiagnostics diagnostics)
    {
        // The program must not contain a null code point, even in a comment (https://gpuweb.github.io/gpuweb/wgsl/#parsing)
        if (source.IndexOf('\0', StringComparison.Ordinal) is var nullIndex and >= 0)
        {
            diagnostics.Fail(nullIndex, 1, "the program contains a null character");
        }

        var (starts, ends) = DiscoverTemplateLists(source);
        var tokens = new List<WgslToken>();
        var position = 0;
        while (true)
        {
            position = SkipBlankspaceAndComments(source, position, diagnostics);
            if (position >= source.Length)
                break;

            if (starts.Contains(position))
            {
                tokens.Add(new WgslToken(WgslTokenKind.TemplateArgsStart, "<", position, 1));
                position++;
                continue;
            }

            if (ends.Contains(position))
            {
                tokens.Add(new WgslToken(WgslTokenKind.TemplateArgsEnd, ">", position, 1));
                position++;
                continue;
            }

            if (TryReadNumber(source, position, out var numberLength, out var isFloat))
            {
                tokens.Add(new WgslToken(isFloat ? WgslTokenKind.FloatLiteral : WgslTokenKind.IntLiteral, source.Substring(position, numberLength), position, numberLength));
                position += numberLength;
                continue;
            }

            var identifierLength = ReadIdentifier(source, position);
            if (identifierLength > 0)
            {
                tokens.Add(new WgslToken(WgslTokenKind.Identifier, source.Substring(position, identifierLength), position, identifierLength));
                position += identifierLength;
                continue;
            }

            var punctuator = ReadPunctuator(source, position, ends);
            if (punctuator is null)
            {
                diagnostics.Fail(position, char.IsSurrogate(source[position]) && position + 1 < source.Length ? 2 : 1, "invalid character found");
            }

            tokens.Add(new WgslToken(WgslTokenKind.Punctuator, punctuator, position, punctuator.Length));
            position += punctuator.Length;
        }

        tokens.Add(new WgslToken(WgslTokenKind.EndOfFile, "", source.Length, 0));
        return tokens;
    }

    private static string? ReadPunctuator(string source, int position, HashSet<int> templateEnds)
    {
        foreach (var punctuator in Punctuators)
        {
            if (string.CompareOrdinal(source, position, punctuator, 0, punctuator.Length) != 0 || position + punctuator.Length > source.Length)
                continue;

            // A '>' that ends a template list is a token of its own (e.g. the first '>' of "vec2<vec2<f32>>" or of ">=")
            if (punctuator.Length > 1 && ContainsTemplateEnd(position, punctuator.Length, templateEnds))
                continue;

            return punctuator;
        }

        return null;
    }

    private static bool ContainsTemplateEnd(int position, int length, HashSet<int> templateEnds)
    {
        for (var i = 1; i < length; i++)
        {
            if (templateEnds.Contains(position + i))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Finds the template lists (https://gpuweb.github.io/gpuweb/wgsl/#template-list-discovery): the positions of the
    /// <c>&lt;</c> and <c>&gt;</c> that start and end them.
    /// </summary>
    public static (HashSet<int> Starts, HashSet<int> Ends) DiscoverTemplateLists(string source)
    {
        var starts = new HashSet<int>();
        var ends = new HashSet<int>();
        var pending = new Stack<(int Position, int Depth)>();
        var position = 0;
        var depth = 0;
        var diagnostics = new WgslDiagnostics(source);
        while (true)
        {
            try
            {
                position = SkipBlankspaceAndComments(source, position, diagnostics);
            }
            catch (WgslCompileException)
            {
                // An unterminated comment: the tokenizer reports it
                break;
            }

            if (position >= source.Length)
                break;

            // An identifier, which may start a template list
            var identifierLength = ReadIdentifier(source, position);
            if (identifierLength > 0)
            {
                position += identifierLength;
                try
                {
                    position = SkipBlankspaceAndComments(source, position, diagnostics);
                }
                catch (WgslCompileException)
                {
                    break;
                }

                if (position < source.Length && source[position] == '<')
                {
                    pending.Push((position, depth));
                    position++;

                    // "<<" or "<=": not a template list
                    if (position < source.Length && source[position] is '<' or '=')
                    {
                        pending.Pop();
                        position++;
                    }
                }

                continue;
            }

            // A literal: skipped (its digits and letters do not start an identifier, e.g. 1e5)
            if (TryReadNumber(source, position, out var numberLength, out _))
            {
                position += numberLength;
                continue;
            }

            var c = source[position];
            switch (c)
            {
                case '>':
                    if (pending.Count > 0 && pending.Peek().Depth == depth)
                    {
                        starts.Add(pending.Pop().Position);
                        ends.Add(position);
                        position++;
                        continue;
                    }

                    position++;
                    if (position < source.Length && source[position] == '=')
                    {
                        position++;
                    }

                    continue;

                case '(' or '[':
                    depth++;
                    position++;
                    continue;

                case ')' or ']':
                    while (pending.Count > 0 && pending.Peek().Depth >= depth)
                    {
                        pending.Pop();
                    }

                    depth = Math.Max(0, depth - 1);
                    position++;
                    continue;

                case '!':
                    position++;
                    if (position < source.Length && source[position] == '=')
                    {
                        position++;
                    }

                    continue;

                case '=':
                    position++;
                    if (position < source.Length && source[position] == '=')
                    {
                        position++;
                        continue;
                    }

                    // An assignment ends the expression
                    depth = 0;
                    pending.Clear();
                    continue;

                case ';' or '{' or ':':
                    depth = 0;
                    pending.Clear();
                    position++;
                    continue;

                case '&' or '|':
                    if (position + 1 < source.Length && source[position + 1] == c)
                    {
                        // "&&" and "||" end the expression of a template argument
                        while (pending.Count > 0 && pending.Peek().Depth == depth)
                        {
                            pending.Pop();
                        }

                        position += 2;
                        continue;
                    }

                    position++;
                    continue;

                default:
                    position++;
                    continue;
            }
        }

        return (starts, ends);
    }

    /// <summary>Skips the blankspaces and the comments (https://gpuweb.github.io/gpuweb/wgsl/#blankspace-and-line-breaks).</summary>
    public static int SkipBlankspaceAndComments(string source, int position, WgslDiagnostics diagnostics)
    {
        while (position < source.Length)
        {
            var c = source[position];
            if (IsBlankspace(c))
            {
                position++;
                continue;
            }

            if (c == '/' && position + 1 < source.Length)
            {
                if (source[position + 1] == '/')
                {
                    position += 2;
                    while (position < source.Length && !IsLineBreak(source[position]))
                    {
                        position++;
                    }

                    continue;
                }

                if (source[position + 1] == '*')
                {
                    // Block comments nest
                    var start = position;
                    var nesting = 1;
                    position += 2;
                    while (nesting > 0)
                    {
                        if (position >= source.Length)
                        {
                            diagnostics.Fail(start, 2, "unterminated block comment");
                        }

                        if (source[position] == '/' && position + 1 < source.Length && source[position + 1] == '*')
                        {
                            nesting++;
                            position += 2;
                        }
                        else if (source[position] == '*' && position + 1 < source.Length && source[position + 1] == '/')
                        {
                            nesting--;
                            position += 2;
                        }
                        else
                        {
                            position++;
                        }
                    }

                    continue;
                }
            }

            break;
        }

        return position;
    }

    /// <summary>The blankspace characters: Pattern_White_Space.</summary>
    public static bool IsBlankspace(char c) => c is ' ' or '\t' or '\n' or '\v' or '\f' or '\r' or '\u0085' or '\u200E' or '\u200F' or '\u2028' or '\u2029';

    /// <summary>The line breaks (https://gpuweb.github.io/gpuweb/wgsl/#line-break).</summary>
    public static bool IsLineBreak(char c) => c is '\n' or '\v' or '\f' or '\r' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>
    /// Reads an identifier (https://gpuweb.github.io/gpuweb/wgsl/#identifiers): <c>([_\p{XID_Start}][\p{XID_Continue}]+)|([\p{XID_Start}])</c>.
    /// Returns its length, or 0.
    /// </summary>
    public static int ReadIdentifier(string source, int position)
    {
        if (position >= source.Length)
            return 0;

        var first = ReadCodePoint(source, position, out var firstLength);
        var underscore = first == '_';
        if (!underscore && !IsXidStart(first))
            return 0;

        var end = position + firstLength;
        while (end < source.Length)
        {
            var codePoint = ReadCodePoint(source, end, out var length);
            if (!IsXidContinue(codePoint))
                break;

            end += length;
        }

        // A lone "_" is not an identifier
        if (underscore && end == position + 1)
            return 0;

        return end - position;
    }

    private static int ReadCodePoint(string source, int position, out int length)
    {
        var c = source[position];
        if (char.IsHighSurrogate(c) && position + 1 < source.Length && char.IsLowSurrogate(source[position + 1]))
        {
            length = 2;
            return char.ConvertToUtf32(c, source[position + 1]);
        }

        length = 1;
        return c;
    }

    private static bool IsXidStart(int codePoint) => codePoint < 128
        ? codePoint is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')
        : !IsSurrogateCodePoint(codePoint) && UnicodeProperties.HasBinaryProperty(codePoint, UnicodeBinaryProperty.XIDStart);

    private static bool IsXidContinue(int codePoint) => codePoint < 128
        ? codePoint is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_'
        : !IsSurrogateCodePoint(codePoint) && UnicodeProperties.HasBinaryProperty(codePoint, UnicodeBinaryProperty.XIDContinue);

    private static bool IsSurrogateCodePoint(int codePoint) => codePoint is >= 0xD800 and <= 0xDFFF;

    /// <summary>
    /// Reads a numeric literal (https://gpuweb.github.io/gpuweb/wgsl/#numeric-literals): the longest match of the decimal and
    /// hexadecimal integer and floating point literals, with their suffix.
    /// </summary>
    public static bool TryReadNumber(string source, int position, out int length, out bool isFloat)
    {
        length = 0;
        isFloat = false;
        if (position >= source.Length)
            return false;

        var c = source[position];
        if (!IsDigit(c) && !(c == '.' && position + 1 < source.Length && IsDigit(source[position + 1])))
            return false;

        // Hexadecimal
        if (c == '0' && position + 1 < source.Length && source[position + 1] is 'x' or 'X')
        {
            var p = position + 2;
            var integerDigits = CountWhile(source, p, IsHexDigit);
            p += integerDigits;
            var fractionDigits = 0;
            var hasDot = false;
            if (p < source.Length && source[p] == '.')
            {
                fractionDigits = CountWhile(source, p + 1, IsHexDigit);
                if (integerDigits > 0 || fractionDigits > 0)
                {
                    hasDot = true;
                    p += 1 + fractionDigits;
                }
            }

            if (integerDigits == 0 && fractionDigits == 0)
            {
                // "0" followed by an identifier "x..."
                length = 1;
                return true;
            }

            var hasExponent = false;
            if (p < source.Length && source[p] is 'p' or 'P')
            {
                var q = p + 1;
                if (q < source.Length && source[q] is '+' or '-')
                {
                    q++;
                }

                var exponentDigits = CountWhile(source, q, IsDigit);
                if (exponentDigits > 0)
                {
                    hasExponent = true;
                    p = q + exponentDigits;
                }
            }

            if (hasDot || hasExponent)
            {
                isFloat = true;

                // The suffix of a hexadecimal float is only allowed after an exponent
                if (hasExponent && p < source.Length && source[p] is 'f' or 'h')
                {
                    p++;
                }
            }
            else if (p < source.Length && source[p] is 'i' or 'u')
            {
                p++;
            }

            length = p - position;
            return true;
        }

        // Decimal
        {
            var p = position;
            var integerDigits = CountWhile(source, p, IsDigit);
            p += integerDigits;
            var hasDot = false;
            if (p < source.Length && source[p] == '.')
            {
                var fractionDigits = CountWhile(source, p + 1, IsDigit);
                if (integerDigits > 0 || fractionDigits > 0)
                {
                    hasDot = true;
                    p += 1 + fractionDigits;
                }
            }

            var hasExponent = false;
            if (p < source.Length && source[p] is 'e' or 'E')
            {
                var q = p + 1;
                if (q < source.Length && source[q] is '+' or '-')
                {
                    q++;
                }

                var exponentDigits = CountWhile(source, q, IsDigit);
                if (exponentDigits > 0)
                {
                    hasExponent = true;
                    p = q + exponentDigits;
                }
            }

            if (hasDot || hasExponent)
            {
                isFloat = true;
                if (p < source.Length && source[p] is 'f' or 'h')
                {
                    p++;
                }

                length = p - position;
                return true;
            }

            // An integer: a leading zero is a literal of its own ("01" is "0" and "1", which is a syntax error)
            if (source[position] == '0')
            {
                p = position + 1;
            }

            if (p < source.Length && source[p] is 'i' or 'u')
            {
                p++;
            }
            else if (p < source.Length && source[p] is 'f' or 'h')
            {
                // "1f" and "0h" are floats
                isFloat = true;
                p++;
            }

            length = p - position;
            return true;
        }
    }

    private static int CountWhile(string source, int position, Func<char, bool> predicate)
    {
        var count = 0;
        while (position + count < source.Length && predicate(source[position + count]))
        {
            count++;
        }

        return count;
    }

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static bool IsHexDigit(char c) => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
}
