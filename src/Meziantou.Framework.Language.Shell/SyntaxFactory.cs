using System.ComponentModel;
using Green = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Shell;

/// <summary>Builds shell nodes, tokens, and trivia.</summary>
/// <remarks>
/// A node built here is not part of any script, so its span starts at zero. Putting it into a tree with
/// <see cref="SyntaxNodeExtensions.ReplaceNode{TRoot}(TRoot, SyntaxNode, SyntaxNode)"/> gives it a real position,
/// without re-reading any text.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxFactoryTests.cs" ref:region="SyntaxFactory_Command" ref:dedent="true">
/// // Arguments are quoted when the dialect requires it
/// var command = SyntaxFactory.Command(ShellDialect.Bash, "echo", "hello world");
/// Assert.Equal("echo 'hello world'", command.ToFullString());
/// </code>
/// </example>
public static partial class SyntaxFactory
{
    /// <summary>A single space.</summary>
    public static SyntaxTrivia Space => Whitespace(" ");

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxTrivia Whitespace(string text = " ") => Trivia(SyntaxKind.WhitespaceTrivia, text);

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxTrivia EndOfLine(string text = "\n") => Trivia(SyntaxKind.EndOfLineTrivia, text);

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxTrivia Trivia(SyntaxKind kind, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SyntaxTrivia(token: default, Green.SyntaxFactory.Trivia(kind, text), position: 0, index: 0);
    }

    /// <summary>Creates comment trivia, adding the dialect's comment marker when <paramref name="text"/> omits it.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> holds a line break, which would end the comment, or, for cmd, a Ctrl-Z (U+001A), which ends the script.
    /// </exception>
    public static SyntaxTrivia Comment(string text, ShellDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(dialect);

        if (HasLineBreak(text))
            throw new ArgumentException("A comment cannot hold a line break: the text after it would be a command.", nameof(text));

        if (dialect.Family == ShellDialectFamily.Cmd && text.Contains(CmdEndOfFile, StringComparison.Ordinal))
            throw new ArgumentException("A cmd comment cannot hold a Ctrl-Z: cmd stops reading the script there.", nameof(text));

        var marker = dialect.Family == ShellDialectFamily.Cmd ? "::" : "#";
        var content = text.StartsWith(marker, StringComparison.Ordinal) ? text : marker + " " + text;

        return Trivia(SyntaxKind.SingleLineCommentTrivia, content);
    }

    /// <summary>Creates a token of <paramref name="kind"/> spelled <paramref name="text"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxToken Token(SyntaxKind kind, string text, string? valueText = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SyntaxToken(parent: null, Green.SyntaxFactory.TokenWithValue(leading: null, kind, text, valueText ?? text, trailing: null), position: 0, index: 0);
    }

    /// <summary>Creates a token of <paramref name="kind"/>, spelled the only way that kind can be.</summary>
    public static SyntaxToken Token(SyntaxKind kind) => new(parent: null, Green.SyntaxFactory.Token(kind), position: 0, index: 0);

    /// <summary>Creates a zero-width token standing in for one the source does not have.</summary>
    public static SyntaxToken MissingToken(SyntaxKind kind) => new(parent: null, Green.SyntaxFactory.MissingToken(kind), position: 0, index: 0);

    /// <summary>Creates an unquoted literal word part. The text is used verbatim.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static ShellLiteralWordPartSyntax Literal(string text) => ShellLiteralWordPart(Token(SyntaxKind.BareTextToken, text));

    /// <summary>Creates a word from parts.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="parts"/> is <see langword="null"/>.</exception>
    public static ShellWordSyntax Word(params ShellWordPartSyntax[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        return ShellWord(new SyntaxList<ShellWordPartSyntax>(parts));
    }

    /// <summary>
    /// Creates a word holding <paramref name="text"/>, quoting it for <paramref name="dialect"/> only when the text
    /// would otherwise be split, expanded, or globbed.
    /// </summary>
    /// <remarks>
    /// The word is an argument. Some words mean something else as the name of a command, such as <c>if</c> or <c>a=b</c>;
    /// <see cref="Command(ShellDialect, string, string[])"/> also quotes these.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="dialect"/> is cmd, and <paramref name="text"/> holds a line break or a Ctrl-Z (U+001A).</exception>
    public static ShellWordSyntax Word(string text, ShellDialect dialect)
        => RequiresQuoting(text, dialect) ? Word(QuotedString(text, dialect)) : Word(Literal(text));

    /// <summary>Creates a quoted string that reproduces <paramref name="value"/> literally in <paramref name="dialect"/>.</summary>
    /// <remarks>
    /// The returned node's <c>Value</c> is always <paramref name="value"/>. For the POSIX and PowerShell families the
    /// text also reads back as <paramref name="value"/> when parsed again. Cmd has no escape for a quote inside a
    /// quoted string, so a value holding one cannot be written as cmd text that parses back to it. It also replaces the
    /// variables inside the quotes, and nothing prevents it both in a batch file and on the command line: a value holding
    /// <c>%</c>, or <c>!</c> when the delayed expansion is enabled, can reach the command as another one.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="dialect"/> is cmd, and <paramref name="value"/> holds a line break or a Ctrl-Z (U+001A). Cmd has no way
    /// to write one in a word: it would run the text after a line break as a command, and stops reading the script at a Ctrl-Z.
    /// </exception>
    public static ShellQuotedStringSyntax QuotedString(string value, ShellDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(dialect);

        if (dialect.Family == ShellDialectFamily.Cmd && HasLineBreak(value))
            throw new ArgumentException("Cmd has no way to write a line break in a word: it would run the text after it as a command.", nameof(value));

        if (dialect.Family == ShellDialectFamily.Cmd && value.Contains(CmdEndOfFile, StringComparison.Ordinal))
            throw new ArgumentException("Cmd has no way to write a Ctrl-Z in a word: it stops reading the script there.", nameof(value));

        return dialect.Family switch
        {
            // A single-quoted POSIX string has no escapes at all, so a value holding a quote is double-quoted
            // instead, with the characters the shell would still act on written as escape sequences.
            ShellDialectFamily.Posix => value.Contains('\'', StringComparison.Ordinal)
                ? Quote(SyntaxKind.DoubleQuoteToken, EscapeParts(value, PosixDoubleQuoteSpecials))
                : Quote(SyntaxKind.SingleQuoteToken, VerbatimParts(value)),

            // PowerShell and cmd double the quote character inside the string rather than escaping it. PowerShell
            // also ends a single-quoted string at a typographic single quote, so each of those is doubled too.
            ShellDialectFamily.PowerShell => Quote(SyntaxKind.SingleQuoteToken, DoubledParts(value, Green.PowerShellLexer.IsSingleQuote)),
            _ => Quote(SyntaxKind.DoubleQuoteToken, DoubledParts(value, character => character == '"')),
        };

        static ShellQuotedStringSyntax Quote(SyntaxKind kind, ShellWordPartSyntax[] parts)
            => ShellQuotedString(Token(kind), new SyntaxList<ShellWordPartSyntax>(parts), Token(kind));
    }

    /// <summary>Creates a reference to <paramref name="name"/> using the syntax of <paramref name="dialect"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    public static ShellVariableReferenceSyntax VariableReference(string name, ShellDialect dialect, bool braced = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(dialect);

        var nameToken = Token(SyntaxKind.VariableNameToken, name);
        if (dialect.Family == ShellDialectFamily.Cmd)
        {
            return ShellVariableReference(Token(SyntaxKind.BareTextToken, "%"), default, nameToken, Token(SyntaxKind.BareTextToken, "%"));
        }

        var dollarToken = Token(SyntaxKind.DollarToken);

        return braced
            ? ShellVariableReference(dollarToken, Token(SyntaxKind.OpenBraceToken), nameToken, Token(SyntaxKind.CloseBraceToken))
            : ShellVariableReference(dollarToken, default, nameToken, default);
    }

    /// <summary>Creates a command whose name and arguments are quoted for <paramref name="dialect"/> as needed.</summary>
    /// <remarks>
    /// The name is also quoted when the shell would not read it as the name of a command, such as <c>if</c> or <c>a=b</c>. In
    /// cmd, the names of the built-in commands stay unquoted, because <c>"set"</c> runs a program instead: cmd gives the
    /// arguments of <c>set</c>, <c>call</c>, <c>rem</c> or <c>goto</c> a meaning of their own. In PowerShell, a quoted name is
    /// a string and not a command: a name that needs quotes also needs the <c>&amp;</c> operator in front of it, which
    /// <see cref="Command(ShellWordSyntax, ShellWordSyntax[])"/> can write.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Any argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="dialect"/> is cmd, and the name or an argument holds a line break or a Ctrl-Z (U+001A).</exception>
    public static ShellCommandSyntax Command(ShellDialect dialect, string name, params string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);

        var nameWord = IsSpecialAsCommandName(name, dialect) ? Word(QuotedString(name, dialect)) : Word(name, dialect);

        return Command(nameWord, [.. arguments.Select(argument => Word(argument, dialect))]);
    }

    /// <summary>Creates a command from existing words, separated by single spaces.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="arguments"/> is <see langword="null"/>.</exception>
    public static ShellCommandSyntax Command(ShellWordSyntax name, params ShellWordSyntax[] arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);

        var elements = new List<ShellSyntaxNode>(arguments.Length + 1) { name };
        elements.AddRange(arguments.Select(WithLeadingSpace));

        return ShellCommand(new SyntaxList<ShellSyntaxNode>(elements));
    }

    /// <exception cref="ArgumentNullException"><paramref name="operatorText"/> or <paramref name="target"/> is <see langword="null"/>.</exception>
    public static ShellRedirectionSyntax Redirection(SyntaxKind operatorKind, string operatorText, ShellWordSyntax target)
    {
        ArgumentNullException.ThrowIfNull(operatorText);
        ArgumentNullException.ThrowIfNull(target);

        return ShellRedirection(default, Token(operatorKind, operatorText), target);
    }

    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static ShellAssignmentSyntax Assignment(string name, ShellWordSyntax? value)
    {
        ArgumentNullException.ThrowIfNull(name);

        return ShellAssignment(Token(SyntaxKind.VariableNameToken, name), Token(SyntaxKind.EqualsToken), value);
    }

    /// <summary>Creates a pipeline joining <paramref name="commands"/> with <c>|</c>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="commands"/> is <see langword="null"/>.</exception>
    public static ShellPipelineSyntax Pipeline(params ShellStatementSyntax[] commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        var pipe = Token(SyntaxKind.PipeToken).WithLeadingTrivia(Space).WithTrailingTrivia(Space);

        return ShellPipeline(default, Separated(commands, pipe));
    }

    /// <exception cref="ArgumentNullException"><paramref name="statements"/> is <see langword="null"/>.</exception>
    public static ShellStatementListSyntax StatementList(params ShellStatementSyntax[] statements)
    {
        ArgumentNullException.ThrowIfNull(statements);

        var semicolon = Token(SyntaxKind.SemicolonToken).WithTrailingTrivia(Space);

        return ShellStatementList(Separated(statements, semicolon));
    }

    /// <exception cref="ArgumentNullException"><paramref name="statements"/> is <see langword="null"/>.</exception>
    public static ShellScriptSyntax Script(ShellStatementListSyntax statements)
    {
        ArgumentNullException.ThrowIfNull(statements);

        return ShellScript(statements, Token(SyntaxKind.EndOfFileToken));
    }

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static ShellSkippedTextSyntax SkippedText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return (ShellSkippedTextSyntax)new Green.ShellSkippedTextSyntax(
            Green.ParserHelpers.SkippedTokens([Green.SyntaxFactory.Token(leading: null, SyntaxKind.BadToken, text, trailing: null)])).CreateRed();
    }

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static ShellRawExpressionSyntax RawExpression(string text) => ShellRawExpression(Token(SyntaxKind.BareTextToken, text));

    /// <summary>Returns whether <paramref name="text"/> would change meaning if written unquoted.</summary>
    /// <remarks>
    /// The name of a PowerShell parameter does not need quotes, which would make it a string. One that ends with a colon, such
    /// as <c>-Path:</c>, takes the next argument as its value.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    public static bool RequiresQuoting(string text, ShellDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(dialect);

        if (text.Length == 0)
            return true;

        // PowerShell gives some bare words a meaning of their own: `--` ends the parameters, `--%` passes the rest of the
        // line as is, and a leading `@` splats a variable.
        if (dialect.Family == ShellDialectFamily.PowerShell && (IsEndOfParameters(text) || text is "--%" || text[0] == '@'))
            return true;

        // PowerShell splits what looks like a parameter at a dot, and at the second colon of two parameters: `-a.b` is the
        // two arguments `-a` and `.b`, `-a:-b:c` is `-a:-b:` and `c`, and `-a:--` is `-a:` and `--`.
        if (dialect.Family == ShellDialectFamily.PowerShell
            && text.Length > 1
            && Green.PowerShellLexer.IsDash(text[0])
            && (char.IsLetter(text[1]) || text[1] is '_')
            && (text.Contains('.', StringComparison.Ordinal) || text.Contains(":@", StringComparison.Ordinal) || HoldsTwoParameters(text)))
        {
            return true;
        }

        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
                return true;

            var isSpecial = dialect.Family switch
            {
                ShellDialectFamily.Cmd => character is '%' or '!' or '^' or '&' or '|' or '<' or '>' or '(' or ')' or '"' or '\0' or CmdEndOfFile,

                // PowerShell reads the typographic quotes U+2018 to U+201E as quotes too, even in the middle of a bare
                // word, and a comma builds an array.
                ShellDialectFamily.PowerShell => IsPosixOrPowerShellSpecial(character) || Green.PowerShellLexer.IsQuote(character) || character == ',',
                _ => IsPosixOrPowerShellSpecial(character),
            };

            if (isSpecial)
                return true;
        }

        return false;
    }

    /// <summary>Returns whether the shell reads <paramref name="name"/> as something else than a command in front of its arguments.</summary>
    private static bool IsSpecialAsCommandName(string name, ShellDialect dialect) => dialect.Family switch
    {
        // An assignment, or a reserved word. The quotes remove that meaning.
        ShellDialectFamily.Posix => name.Contains('=', StringComparison.Ordinal) || name switch
        {
            "if" or "then" or "elif" or "else" or "fi" or "for" or "while" or "until" or "do" or "done" or "case" or "esac" or "in" => true,
            "function" or "select" or "time" or "coproc" => dialect != ShellDialect.Sh,
            "foreach" or "repeat" or "end" or "nocorrect" => dialect == ShellDialect.Zsh,
            _ => false,
        },

        // A statement, a label, the `@` that hides the command, or the characters that end the name.
        ShellDialectFamily.Cmd => name is [':' or '@', ..]
            || name.AsSpan().IndexOfAny("=,;/") >= 0
            || name.Equals("if", StringComparison.OrdinalIgnoreCase)
            || name.Equals("for", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>The Ctrl-Z that ends a cmd script, whatever comes after it.</summary>
    private const char CmdEndOfFile = '\x1A';

    /// <summary>Returns whether the value after the first colon of a PowerShell parameter is <c>--</c>, or looks like a parameter with a value.</summary>
    private static bool HoldsTwoParameters(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);

        return colon >= 0
            && colon + 1 < text.Length
            && Green.PowerShellLexer.IsDash(text[colon + 1])
            && (text.AsSpan(colon + 1).Contains(':') || IsEndOfParameters(text.AsSpan(colon + 1)));
    }

    /// <summary>Returns whether PowerShell reads <paramref name="text"/> as <c>--</c>, which it also does with typographic dashes.</summary>
    private static bool IsEndOfParameters(ReadOnlySpan<char> text) => text is [var first, var second] && Green.PowerShellLexer.IsDash(first) && Green.PowerShellLexer.IsDash(second);

    private static bool HasLineBreak(string text) => text.AsSpan().IndexOfAny('\r', '\n') >= 0;

    /// <summary>
    /// The characters that the POSIX and PowerShell families act on in a bare word. A NUL character splits a bare word in
    /// two for PowerShell and for the parser, also in cmd; POSIX shells refuse to run a script that holds one at all.
    /// </summary>
    private static bool IsPosixOrPowerShellSpecial(char character)
        => character is '$' or '`' or '"' or '\'' or '\\' or '*' or '?' or '[' or ']' or '{' or '}' or '(' or ')'
            or '|' or '&' or ';' or '<' or '>' or '#' or '~' or '!' or '\0';

    /// <summary>The characters a POSIX shell still acts on inside a double-quoted string.</summary>
    private static ReadOnlySpan<char> PosixDoubleQuoteSpecials => ['$', '`', '"', '\\'];

    /// <summary>Weaves nodes and one separator between each pair into the sequence a separated list holds.</summary>
    private static SeparatedSyntaxList<TNode> Separated<TNode>(TNode[] nodes, SyntaxToken separator)
        where TNode : ShellSyntaxNode
    {
        var items = new List<SyntaxNodeOrToken>(Math.Max(0, (nodes.Length * 2) - 1));
        for (var index = 0; index < nodes.Length; index++)
        {
            if (index > 0)
            {
                items.Add(separator);
            }

            items.Add(nodes[index]);
        }

        return new SeparatedSyntaxList<TNode>(new SyntaxNodeOrTokenList(items));
    }

    private static ShellWordPartSyntax[] VerbatimParts(string value) => value.Length == 0 ? [] : [Literal(value)];

    /// <summary>
    /// Splits <paramref name="value"/> into literal runs and backslash escapes, the way the parser reads a
    /// double-quoted string back, so the parts resolve to the original value.
    /// </summary>
    private static ShellWordPartSyntax[] EscapeParts(string value, ReadOnlySpan<char> specials)
    {
        var parts = new List<ShellWordPartSyntax>();
        var run = new StringBuilder();
        foreach (var character in value)
        {
            if (specials.IndexOf(character) < 0)
            {
                run.Append(character);
                continue;
            }

            if (run.Length > 0)
            {
                parts.Add(Literal(run.ToString()));
                run.Clear();
            }

            parts.Add(ShellEscapeSequence(Token(SyntaxKind.EscapeToken, "\\" + character, character.ToString())));
        }

        if (run.Length > 0)
        {
            parts.Add(Literal(run.ToString()));
        }

        return [.. parts];
    }

    /// <summary>
    /// Writes <paramref name="value"/> with every character that <paramref name="isQuote"/> accepts doubled, keeping
    /// the original text as the token's value so the part resolves to what was asked for.
    /// </summary>
    private static ShellWordPartSyntax[] DoubledParts(string value, Func<char, bool> isQuote)
    {
        if (value.Length == 0)
            return [];

        var text = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            text.Append(character);
            if (isQuote(character))
            {
                text.Append(character);
            }
        }

        return [ShellLiteralWordPart(Token(SyntaxKind.BareTextToken, text.ToString(), value))];
    }

    /// <summary>
    /// Puts a space in front of <paramref name="word"/> so it stays a word of its own instead of being glued to what
    /// precedes it. A word that already starts with trivia is returned unchanged.
    /// </summary>
    internal static ShellWordSyntax WithLeadingSpace(ShellWordSyntax word)
        => word.GetLeadingTrivia().Count > 0 ? word : word.WithLeadingTrivia(Space);

    // ---- The signatures of version 3.0.0, from before a slot was added to these nodes ----

    /// <inheritdoc cref="CmdParenthesizedBlock(SyntaxToken, ShellStatementListSyntax, SyntaxToken, SyntaxList{ShellRedirectionSyntax})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static CmdParenthesizedBlockSyntax CmdParenthesizedBlock(SyntaxToken openParenToken, ShellStatementListSyntax statements, SyntaxToken closeParenToken)
        => CmdParenthesizedBlock(openParenToken, statements, closeParenToken, redirections: default);

    /// <inheritdoc cref="CmdSetStatement(SyntaxToken, SyntaxToken, SyntaxToken, SyntaxToken, ShellWordSyntax?, SyntaxList{ShellRedirectionSyntax})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static CmdSetStatementSyntax CmdSetStatement(SyntaxToken setKeyword, SyntaxToken switchToken, SyntaxToken nameToken, SyntaxToken equalsToken, ShellWordSyntax? value)
        => CmdSetStatement(setKeyword, switchToken, nameToken, equalsToken, value, redirections: default);

    /// <inheritdoc cref="PosixCaseStatement(SyntaxToken, ShellWordSyntax, SyntaxToken, SyntaxToken, SyntaxList{PosixHereDocumentSyntax}, SyntaxList{PosixCaseClauseSyntax}, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixCaseStatementSyntax PosixCaseStatement(SyntaxToken caseKeyword, ShellWordSyntax subject, SyntaxToken inKeyword, SyntaxList<PosixCaseClauseSyntax> clauses, SyntaxToken esacKeyword)
        => PosixCaseStatement(caseKeyword, subject, subjectTerminatorToken: default, inKeyword, clauses, esacKeyword);

    /// <inheritdoc cref="PosixForStatement(SyntaxKind, SyntaxToken, SyntaxToken, SyntaxTokenList, SyntaxToken, SyntaxList{ShellWordSyntax}, SyntaxToken, SyntaxList{PosixHereDocumentSyntax}, SyntaxToken, ShellStatementListSyntax, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixForStatementSyntax PosixForStatement(SyntaxKind kind, SyntaxToken keyword, SyntaxToken variableToken, SyntaxToken inKeyword, SyntaxList<ShellWordSyntax> items, SyntaxToken listTerminatorToken, SyntaxToken doKeyword, ShellStatementListSyntax body, SyntaxToken doneKeyword)
        => PosixForStatement(kind, keyword, variableToken, additionalVariableTokens: default, inKeyword, items, listTerminatorToken, doKeyword, body, doneKeyword);

    /// <inheritdoc cref="PowerShellSwitchClause(ShellSyntaxNode, PowerShellScriptBlockSyntax, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PowerShellSwitchClauseSyntax PowerShellSwitchClause(ShellSyntaxNode pattern, PowerShellScriptBlockSyntax body)
        => PowerShellSwitchClause(pattern, body, separatorToken: default);

    // ---- The signatures from before a slot for nested commands, here-documents or options was added to these nodes ----

    /// <inheritdoc cref="PosixArrayAssignment(SyntaxToken, SyntaxList{ShellWordPartSyntax}, SyntaxToken, SyntaxToken, SyntaxList{ShellWordSyntax}, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixArrayAssignmentSyntax PosixArrayAssignment(SyntaxToken nameToken, SyntaxToken equalsToken, SyntaxToken openParenToken, SyntaxList<ShellWordSyntax> elements, SyntaxToken closeParenToken)
        => PosixArrayAssignment(nameToken, nameParts: default, equalsToken, openParenToken, elements, closeParenToken);

    /// <inheritdoc cref="PosixCaseClause(SyntaxToken, SeparatedSyntaxList{ShellWordSyntax}, SyntaxToken, ShellStatementListSyntax, SyntaxToken, SyntaxList{PosixHereDocumentSyntax})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixCaseClauseSyntax PosixCaseClause(SyntaxToken openParenToken, SeparatedSyntaxList<ShellWordSyntax> patterns, SyntaxToken closeParenToken, ShellStatementListSyntax body, SyntaxToken terminatorToken)
        => PosixCaseClause(openParenToken, patterns, closeParenToken, body, terminatorToken, hereDocuments: default);

    /// <inheritdoc cref="PosixCaseStatement(SyntaxToken, ShellWordSyntax, SyntaxToken, SyntaxToken, SyntaxList{PosixHereDocumentSyntax}, SyntaxList{PosixCaseClauseSyntax}, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixCaseStatementSyntax PosixCaseStatement(SyntaxToken caseKeyword, ShellWordSyntax subject, SyntaxToken subjectTerminatorToken, SyntaxToken inKeyword, SyntaxList<PosixCaseClauseSyntax> clauses, SyntaxToken esacKeyword)
        => PosixCaseStatement(caseKeyword, subject, subjectTerminatorToken, inKeyword, hereDocuments: default, clauses, esacKeyword);

    /// <inheritdoc cref="PosixForStatement(SyntaxKind, SyntaxToken, SyntaxToken, SyntaxTokenList, SyntaxToken, SyntaxList{ShellWordSyntax}, SyntaxToken, SyntaxList{PosixHereDocumentSyntax}, SyntaxToken, ShellStatementListSyntax, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixForStatementSyntax PosixForStatement(SyntaxKind kind, SyntaxToken keyword, SyntaxToken variableToken, SyntaxTokenList additionalVariableTokens, SyntaxToken inKeyword, SyntaxList<ShellWordSyntax> items, SyntaxToken listTerminatorToken, SyntaxToken doKeyword, ShellStatementListSyntax body, SyntaxToken doneKeyword)
        => PosixForStatement(kind, keyword, variableToken, additionalVariableTokens, inKeyword, items, listTerminatorToken, hereDocuments: default, doKeyword, body, doneKeyword);

    /// <inheritdoc cref="PosixFunctionDefinition(SyntaxToken, SyntaxToken, SyntaxList{ShellWordPartSyntax}, SyntaxToken, SyntaxToken, SyntaxList{PosixHereDocumentSyntax}, ShellStatementSyntax)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixFunctionDefinitionSyntax PosixFunctionDefinition(SyntaxToken functionKeyword, SyntaxToken nameToken, SyntaxToken openParenToken, SyntaxToken closeParenToken, ShellStatementSyntax body)
        => PosixFunctionDefinition(functionKeyword, nameToken, nameParts: default, openParenToken, closeParenToken, hereDocuments: default, body);

    /// <inheritdoc cref="PosixHereDocument(SyntaxToken, SyntaxList{ShellWordPartSyntax}, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixHereDocumentSyntax PosixHereDocument(SyntaxToken bodyToken, SyntaxToken delimiterToken)
        => PosixHereDocument(bodyToken, bodyParts: default, delimiterToken);

    /// <inheritdoc cref="PosixPrefixedStatement(SyntaxKind, SyntaxToken, SyntaxTokenList, SyntaxToken, ShellStatementSyntax)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static PosixPrefixedStatementSyntax PosixPrefixedStatement(SyntaxKind kind, SyntaxToken keyword, SyntaxToken nameToken, ShellStatementSyntax statement)
        => PosixPrefixedStatement(kind, keyword, optionTokens: default, nameToken, statement);

    /// <inheritdoc cref="ShellAssignment(SyntaxToken, SyntaxList{ShellWordPartSyntax}, SyntaxToken, ShellWordSyntax?)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ShellAssignmentSyntax ShellAssignment(SyntaxToken nameToken, SyntaxToken equalsToken, ShellWordSyntax? value)
        => ShellAssignment(nameToken, nameParts: default, equalsToken, value);

    /// <inheritdoc cref="ShellRawExpression(SyntaxToken, SyntaxList{ShellWordPartSyntax})"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ShellRawExpressionSyntax ShellRawExpression(SyntaxToken textToken)
        => ShellRawExpression(textToken, textParts: default);

    /// <inheritdoc cref="ShellVariableReference(SyntaxToken, SyntaxToken, SyntaxToken, SyntaxList{ShellWordPartSyntax}, SyntaxToken)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ShellVariableReferenceSyntax ShellVariableReference(SyntaxToken introducerToken, SyntaxToken openBraceToken, SyntaxToken nameToken, SyntaxToken closeBraceToken)
        => ShellVariableReference(introducerToken, openBraceToken, nameToken, nameParts: default, closeBraceToken);

    /// <summary>Unwraps a token that a node requires, rejecting the default one no factory should produce.</summary>
    private static Meziantou.Framework.Language.InternalSyntax.GreenNode Required(SyntaxToken token)
        => token.Node ?? throw new ArgumentException("A required token was not given.", nameof(token));
}
