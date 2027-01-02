namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a single shell word: a command name, an argument, or a redirection target.</summary>
public sealed partial class ShellWordSyntax
{
    /// <summary>
    /// Returns the word text with quotes and escapes resolved, or <see langword="null"/> when the value depends on
    /// runtime expansion (a variable reference or command substitution).
    /// </summary>
    /// <remarks>
    /// The patterns that a POSIX shell replaces with other text are kept as they are written, so <c>{rm,x}</c>, which runs
    /// <c>rm x</c>, has the value <c>{rm,x}</c>. <see cref="HasUnquotedPattern"/> tells these words apart.
    /// </remarks>
    public string? Value
    {
        get
        {
            var builder = new StringBuilder();
            foreach (var part in Parts)
            {
                switch (part)
                {
                    case ShellLiteralWordPartSyntax literal:
                        builder.Append(literal.Value);
                        break;
                    case ShellEscapeSequenceSyntax escape:
                        builder.Append(escape.Value);
                        break;
                    case ShellGlobSyntax glob:
                        builder.Append(glob.GlobToken.Text);
                        break;
                    case ShellQuotedStringSyntax quoted:
                        var quotedValue = SyntaxFactory.ShellWord(quoted.Parts).Value;
                        if (quotedValue is null)
                            return null;

                        builder.Append(quotedValue);
                        break;

                    // PowerShell keeps strings as expressions, so unwrap the ones that need no expansion.
                    case ShellEmbeddedExpressionSyntax { Expression: PowerShellLiteralExpressionSyntax literalExpression }:
                        builder.Append(literalExpression.Value);
                        break;

                    case ShellEmbeddedExpressionSyntax { Expression: PowerShellExpandableStringSyntax expandable }:
                        var expandableValue = GetExpandableStringValue(expandable);
                        if (expandableValue is null)
                            return null;

                        builder.Append(expandableValue);
                        break;

                    default:
                        return null;
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> for a PowerShell argument that is an array, as in <c>cmd a,b</c>. Its
    /// <see cref="Value"/> is the text <c>a,b</c>, as for the string <c>'a,b'</c>.
    /// </summary>
    public bool IsArray
    {
        get
        {
            foreach (var part in Parts)
            {
                if (part is ShellLiteralWordPartSyntax { TextToken: var token } && token.Kind() == SyntaxKind.CommaToken)
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Returns whether a POSIX shell can replace this word with other text because it holds an unquoted pattern: a glob such
    /// as <c>*.txt</c> or <c>@(a|b)</c>, braces such as <c>{a,b}</c> or <c>{1..3}</c>, or a tilde such as <c>~/bin</c>.
    /// </summary>
    /// <remarks>
    /// <see cref="Value"/> is then the text of the pattern, not what the command receives. The result depends on the options
    /// and the files of the machine that runs the script, so this tells what can be replaced, not what will be. A tilde after
    /// a <c>:</c> only counts in an assignment, as in <c>PATH=/bin:~/bin</c>, and in a word that is in no tree. It is always
    /// <see langword="false"/> in PowerShell and cmd, which pass these characters to the command.
    /// </remarks>
    public bool HasUnquotedPattern
    {
        get
        {
            if (Dialect is { Family: not ShellDialectFamily.Posix })
                return false;

            var text = new StringBuilder();
            foreach (var part in Parts)
            {
                if (part is ShellGlobSyntax)
                    return true;

                // What is quoted or expanded is part of a pattern but cannot start one.
                text.Append(part is ShellLiteralWordPartSyntax literal ? literal.Value : "\0");
            }

            return HasPattern(text.ToString(), Dialect, IsAssignmentValue);
        }
    }

    /// <summary>Gets whether this word is the value of an assignment, or can be one because it is in no tree yet.</summary>
    private bool IsAssignmentValue => Parent switch
    {
        null or ShellAssignmentSyntax => true,

        // zsh reads the elements of an array as the value, and bash as arguments.
        PosixArrayAssignmentSyntax => Dialect != ShellDialect.Bash,
        _ => false,
    };

    private static bool HasPattern(string text, ShellDialect? dialect, bool isAssignmentValue)
    {
        // The parser only leaves these in a literal when they are part of a group, as in `@(a|b)` or `<1-10>`.
        if (text.AsSpan().IndexOfAny('(', '<') >= 0)
            return true;

        // A bracket expression that holds an expansion is in several parts, as in `[$a]`.
        if (HasBracketExpression(text))
            return true;

        // A tilde is also replaced at the start of the value of an assignment, and after a `:` in it. An argument such as
        // `PATH=x:~` counts as an assignment.
        for (var index = 0; index < text.Length; index++)
        {
            isAssignmentValue |= text[index] == '=';
            if (text[index] == '~' && (index == 0 || text[index - 1] == '=' || (text[index - 1] == ':' && isAssignmentValue)))
                return true;
        }

        // POSIX has no brace expansion.
        if (dialect == ShellDialect.Sh)
            return false;

        return HasBraceExpansion(text, allowsOpenRange: dialect != ShellDialect.Bash);
    }

    /// <summary>
    /// Returns whether braces hold a <c>,</c> or a <c>..</c> that is not in nested ones. A <c>}</c> in front of it does not
    /// close them, so bash reads <c>{a},b}</c> as the two words <c>a}</c> and <c>b</c>.
    /// </summary>
    /// <param name="text">The text of the word.</param>
    /// <param name="allowsOpenRange">Whether a range can have no end, as in <c>{1..}</c>, which zsh replaces and bash does not.</param>
    private static bool HasBraceExpansion(string text, bool allowsOpenRange)
    {
        // Whether each open brace has a separator. The outermost one stays open, as there is nothing else to close.
        var braces = new Stack<bool>();
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '{')
            {
                braces.Push(false);
                continue;
            }

            if (!braces.TryPeek(out var hasSeparator))
                continue;

            if (text[index] == '}')
            {
                if (hasSeparator)
                    return true;

                if (braces.Count > 1)
                {
                    braces.Pop();
                }
            }
            else if (!hasSeparator && (text[index] == ',' || (text.AsSpan(index).StartsWith("..", StringComparison.Ordinal) && (allowsOpenRange || index + 2 >= text.Length || text[index + 2] != '}'))))
            {
                braces.Pop();
                braces.Push(true);
            }
        }

        return false;
    }

    private static bool HasBracketExpression(ReadOnlySpan<char> text)
    {
        var open = text.IndexOf('[');
        if (open < 0)
            return false;

        // The set has at least one member, and a `]` right after the `[` or the negation is one.
        var member = open + 1;
        if (member < text.Length && text[member] is '!' or '^')
        {
            member++;
        }

        return member < text.Length && text[(member + 1)..].Contains(']');
    }

    private static string? GetExpandableStringValue(PowerShellExpandableStringSyntax expandable)
    {
        var builder = new StringBuilder();
        foreach (var part in expandable.Parts)
        {
            switch (part)
            {
                case ShellLiteralWordPartSyntax literal:
                    builder.Append(literal.Value);
                    break;
                case ShellEscapeSequenceSyntax escape:
                    builder.Append(escape.Value);
                    break;
                default:
                    return null;
            }
        }

        return builder.ToString();
    }

    /// <summary>Returns this word rewritten as a single literal part holding <paramref name="text"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public ShellWordSyntax WithText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var replacement = SyntaxFactory.Literal(text);
        var leading = GetLeadingTrivia();

        return WithParts(new SyntaxList<ShellWordPartSyntax>(leading.Count == 0 ? replacement : replacement.WithLeadingTrivia(leading)));
    }
}
