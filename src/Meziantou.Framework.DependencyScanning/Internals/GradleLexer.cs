namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>
/// Minimal lexer for Gradle build scripts written in Groovy or Kotlin. It only distinguishes what the Java scanner needs
/// (identifiers, strings, punctuation and operators) and drops comments and whitespace.
/// The slashy strings of Groovy (<c>/.../</c> and <c>$/.../$</c>), mostly regular expressions, are reported as <see cref="GradleTokenKind.Other"/>.
/// </summary>
internal static class GradleLexer
{
    public static List<GradleToken> Tokenize(string text, bool isKotlin)
    {
        var tokens = new List<GradleToken>();
        var i = 0;

        // Whether a line break ends a statement at each level of nesting: it does between braces, but not between parentheses or brackets
        var isLineBreakSignificant = new Stack<bool>();
        var tokenCountAtLineBreak = 0;
        var hasUnterminatedSlashyString = false;

        // Groovy scripts may start with a shebang line
        if (text.StartsWith("#!", StringComparison.Ordinal))
        {
            i = SkipLineComment(text, i);
        }

        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (char.IsWhiteSpace(c))
            {
                if (c is '\r' or '\n')
                {
                    tokenCountAtLineBreak = tokens.Count;
                }

                i++;
                continue;
            }

            if (c == '/' && next == '/')
            {
                i = SkipLineComment(text, i);
                continue;
            }

            if (c == '/' && next == '*')
            {
                i = SkipBlockComment(text, i, allowNesting: isKotlin);
                continue;
            }

            if (c is '"' or '\'')
            {
                i = ScanString(text, i, isKotlin, tokens);
                continue;
            }

            // Once a slashy string runs to the end of the file, the script is not valid, and the next ones are not searched
            if (!isKotlin && !hasUnterminatedSlashyString && (c == '/' ? IsSlashyStringAllowed() : c == '$' && next == '/' && (i == 0 || !IsIdentifierCharacter(text[i - 1]))))
            {
                var end = c == '/' ? SkipSlashyString(text, i) : SkipDollarSlashyString(text, i);
                if (end >= 0)
                {
                    tokens.Add(new GradleToken(GradleTokenKind.Other, i, end, i, end, IsVerbatim: false));
                    i = end;
                    continue;
                }

                hasUnterminatedSlashyString = true;
            }

            if (char.IsLetter(c) || c is '_')
            {
                var end = i + 1;
                while (end < text.Length && IsIdentifierCharacter(text[end]))
                {
                    end++;
                }

                tokens.Add(new GradleToken(GradleTokenKind.Identifier, i, end, i, end, IsVerbatim: true));
                i = end;
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                var end = i + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' || (text[end] is '.' && end + 1 < text.Length && char.IsAsciiDigit(text[end + 1]))))
                {
                    end++;
                }

                tokens.Add(new GradleToken(GradleTokenKind.Other, i, end, i, end, IsVerbatim: true));
                i = end;
                continue;
            }

            if (IsOperatorCharacter(text, i))
            {
                // In Groovy, a / that follows another operator starts a slashy string
                var end = i + 1;
                while (end < text.Length && IsOperatorCharacter(text, end) && (isKotlin || text[end] is not '/'))
                {
                    end++;
                }

                tokens.Add(new GradleToken(GradleTokenKind.Operator, i, end, i, end, IsVerbatim: true));
                i = end;
                continue;
            }

            if (c is '(' or '[' or '{')
            {
                isLineBreakSignificant.Push(c is '{');
            }
            else if (c is ')' or ']' or '}')
            {
                isLineBreakSignificant.TryPop(out _);
            }

            var kind = c is '(' or ')' or '[' or ']' or '{' or '}' or ',' or ':' or ';' or '.' ? GradleTokenKind.Punctuation : GradleTokenKind.Other;
            tokens.Add(new GradleToken(kind, i, i + 1, i, i + 1, IsVerbatim: true));
            i++;
        }

        return tokens;

        // Whether / starts a string rather than being a division. As Groovy does, it depends on the last token, or on the line
        // break when it ends a statement.
        bool IsSlashyStringAllowed()
        {
            if (tokens.Count == 0 || (tokenCountAtLineBreak == tokens.Count && (!isLineBreakSignificant.TryPeek(out var isSignificant) || isSignificant)))
                return true;

            var previous = tokens[^1];
            var previousText = text.AsSpan(previous.Start, previous.End - previous.Start);
            return previous.Kind switch
            {
                GradleTokenKind.Operator => !previousText.EndsWith("++", StringComparison.Ordinal) && !previousText.EndsWith("--", StringComparison.Ordinal),
                GradleTokenKind.Punctuation => previousText is not (")" or "]" or "}"),
                GradleTokenKind.Identifier => previousText is "assert" or "case" or "do" or "else" or "in" or "return" or "throw" && !(tokens.Count > 1 && tokens[^2].Is(text, GradleTokenKind.Punctuation, ".")),
                _ => false,
            };
        }
    }

    private static bool IsIdentifierCharacter(char c) => char.IsLetterOrDigit(c) || c is '_';

    /// <summary>Skips a Groovy string such as <c>/.../</c>, which can span several lines, and in which <c>\/</c> is the only escape sequence.</summary>
    /// <returns>The offset after the string, or -1 when it is not terminated.</returns>
    private static int SkipSlashyString(string text, int i)
    {
        i++;
        while (i < text.Length)
        {
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            switch (text[i])
            {
                case '/':
                    return i + 1;

                case '\\' when next is '/':
                    i += 2;
                    break;

                case '$' when next is '{':
                    i = SkipInterpolation(text, i + 2);
                    break;

                default:
                    i++;
                    break;
            }
        }

        return -1;
    }

    /// <summary>Skips a Groovy string such as <c>$/.../$</c>, which can span several lines, and in which <c>$</c> escapes <c>$</c>, <c>/</c> and <c>/$</c>.</summary>
    /// <returns>The offset after the string, or -1 when it is not terminated.</returns>
    private static int SkipDollarSlashyString(string text, int i)
    {
        i += 2;
        while (i < text.Length)
        {
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            switch (text[i])
            {
                case '/' when next is '$':
                    return i + 2;

                case '$' when next is '/':
                    i += i + 2 < text.Length && text[i + 2] is '$' ? 3 : 2;
                    break;

                case '$' when next is '$':
                    i += 2;
                    break;

                case '$' when next is '{':
                    i = SkipInterpolation(text, i + 2);
                    break;

                default:
                    i++;
                    break;
            }
        }

        return -1;
    }

    private static int ScanString(string text, int start, bool isKotlin, List<GradleToken> tokens)
    {
        var quote = text[start];
        var isTripleQuoted = text.AsSpan(start).StartsWith(quote == '"' ? "\"\"\"" : "'''", StringComparison.Ordinal);
        var delimiterLength = isTripleQuoted ? 3 : 1;

        // A Kotlin raw string ("""...""") has no escape sequences. Groovy single-quoted strings and Kotlin characters are not interpolated.
        var hasEscapes = !(isKotlin && isTripleQuoted);
        var hasInterpolation = quote == '"';

        var contentStart = start + delimiterLength;
        var isVerbatim = true;
        var i = contentStart;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == quote && (!isTripleQuoted || text.AsSpan(i).StartsWith(quote == '"' ? "\"\"\"" : "'''", StringComparison.Ordinal)))
            {
                // A Kotlin raw string can end with extra quotes, which are part of its content
                var contentEnd = i;
                if (isTripleQuoted)
                {
                    while (i + 3 < text.Length && text[i + 3] == quote)
                    {
                        i++;
                        contentEnd++;
                    }
                }

                var end = i + delimiterLength;
                tokens.Add(new GradleToken(GradleTokenKind.String, start, end, contentStart, contentEnd, isVerbatim));
                return end;
            }

            if (c is '\r' or '\n')
            {
                if (!isTripleQuoted)
                {
                    // Unterminated string: the token is not reported
                    return i;
                }

                isVerbatim = false;
                i++;
                continue;
            }

            if (c == '\\' && hasEscapes)
            {
                isVerbatim = false;
                i += 2;
                continue;
            }

            if (c == '$' && hasInterpolation && i + 1 < text.Length && (text[i + 1] is '{' || char.IsLetter(text[i + 1]) || text[i + 1] is '_'))
            {
                isVerbatim = false;
                if (text[i + 1] is '{')
                {
                    i = SkipInterpolation(text, i + 2);
                    continue;
                }
            }

            i++;
        }

        return text.Length;
    }

    /// <summary>Skips the expression of a <c>${...}</c> interpolation, whose braces and strings may nest.</summary>
    private static int SkipInterpolation(string text, int i)
    {
        var depth = 1;
        while (i < text.Length)
        {
            var c = text[i];
            switch (c)
            {
                case '{':
                    depth++;
                    break;

                case '}':
                    depth--;
                    if (depth == 0)
                        return i + 1;

                    break;

                case '"' or '\'':
                    // A string nested in the expression: skip it, so its braces are not counted
                    var end = text.IndexOf(c, i + 1, StringComparison.Ordinal);
                    if (end < 0)
                        return text.Length;

                    i = end;
                    break;
            }

            i++;
        }

        return text.Length;
    }

    private static int SkipLineComment(string text, int i)
    {
        var end = text.AsSpan(i).IndexOfAny('\r', '\n');
        return end < 0 ? text.Length : i + end;
    }

    private static int SkipBlockComment(string text, int i, bool allowNesting)
    {
        // Kotlin block comments nest, Groovy block comments do not
        var depth = 0;
        while (i < text.Length)
        {
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                depth = allowNesting || depth == 0 ? depth + 1 : depth;
                i += 2;
            }
            else if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '/')
            {
                depth--;
                i += 2;
                if (depth == 0)
                    return i;
            }
            else
            {
                i++;
            }
        }

        return text.Length;
    }

    private static bool IsOperatorCharacter(string text, int i)
    {
        var c = text[i];
        if (c == '/' && i + 1 < text.Length && text[i + 1] is '/' or '*')
            return false;

        return c is '/' or '=' or '-' or '+' or '!' or '*' or '%' or '<' or '>' or '&' or '|' or '^' or '~' or '?';
    }
}
