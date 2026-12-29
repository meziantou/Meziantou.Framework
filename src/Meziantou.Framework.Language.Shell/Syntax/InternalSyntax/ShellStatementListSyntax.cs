using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

internal sealed partial class ShellStatementListSyntax
{
    /// <inheritdoc cref="GetStatementSeparatorFactory"/>
    internal override Func<GreenNode?, GreenNode>? GetSeparatorFactory(int index, IReadOnlyList<GreenNode?> items, SyntaxTree? tree)
        => index is 0 ? GetStatementSeparatorFactory(items, tree) : base.GetSeparatorFactory(index, items, tree);

    /// <summary>Returns a function that gives the separator to write after a statement, which only separates it from the next one.</summary>
    /// <remarks>
    /// The separators of the list do not all mean the same: <c>&amp;</c> runs the statement in the background in a POSIX shell,
    /// and separates two statements in <c>cmd</c>, where <c>;</c> is a delimiter of the arguments. So a separator is reused
    /// only when it is the neutral one of the dialect. A line break separates statements in every dialect.
    /// </remarks>
    internal static Func<GreenNode?, GreenNode> GetStatementSeparatorFactory(IReadOnlyList<GreenNode?> items, SyntaxTree? tree)
    {
        // Without a tree, an ampersand does not tell which dialect the list was written for
        var family = (tree as ShellSyntaxTree)?.Dialect.Family;
        var hasAmpersand = items.Any(item => item is GreenToken { RawKind: (int)SyntaxKind.AmpersandToken });
        var isCmd = family is ShellDialectFamily.Cmd;
        var kind = isCmd ? SyntaxKind.AmpersandToken : SyntaxKind.SemicolonToken;
        var separator = family is null && hasAmpersand
            ? null
            : SeparatorHelper.FindReusable(items, item => item.RawKind == (int)kind) ?? SyntaxFactory.Token(kind);

        // The semicolon of an empty statement of zsh and one right in front of it would be the `;;` of a case statement
        if (separator is GreenToken { RawKind: (int)SyntaxKind.SemicolonToken, TrailingTrivia: null } semicolon && items.Any(item => item is ShellEmptyStatementSyntax))
        {
            separator = semicolon.WithTrivia(semicolon.LeadingTrivia, SyntaxFactory.Trivia(SyntaxKind.WhitespaceTrivia, " "));
        }

        return statement =>
        {
            var lastToken = statement?.GetLastTerminal() as GreenToken;
            if (EndsLine(statement, lastToken, isCmd))
                return SyntaxFactory.MissingToken(kind);

            return separator is null || TakesTheRestOfTheLine(statement, lastToken, isCmd) || EndsInRawText(statement, isCmd) ? LineBreak(kind, isCmd) : separator;
        };
    }

    /// <summary>Writes a line break the way the parsers do: the text has no separator, and the break is around the place of one.</summary>
    private static GreenToken LineBreak(SyntaxKind kind, bool isCmd)
        => SyntaxFactory.MissingToken(SyntaxFactory.Trivia(SyntaxKind.EndOfLineTrivia, isCmd ? "\r\n" : "\n"), kind);

    private static bool EndsLine(GreenNode? statement, GreenToken? token, bool isCmd)
    {
        if (token is null)
            return false;

        // The closing delimiter of a here-document holds its line break
        var text = token.TrailingTrivia is { FullWidth: > 0 } trivia ? trivia.ToFullString() : token.Text;

        // cmd ignores a carriage return, so it does not end a line on its own
        if (isCmd && text is not [.., '\n'])
            return false;

        // An escaped line break continues the line. The body of a here-document has no such thing after its delimiter
        return text is [.., '\r' or '\n'] && (statement is PosixHereDocumentSyntax || text.AsSpan().TrimEnd("\r\n") is not [.., '\\' or '`' or '^']);
    }

    /// <summary>Whether <paramref name="statement"/> may end in text that only the end of the line ends.</summary>
    /// <remarks>
    /// That is a quote left open in <c>cmd</c>, and what follows <c>--%</c> in PowerShell. An escaped quote opens one or not
    /// depending on what is before it, so a line break is written for it too, and for a quote that may be in the name of a
    /// variable (<c>%"%</c>), where it does not open anything. So is it after a <c>&lt;</c> or a <c>&gt;</c>,
    /// which <c>&amp;</c> would make another operator.
    /// </remarks>
    private static bool EndsInRawText(GreenNode? statement, bool isCmd)
    {
        var text = statement is null ? "" : statement.ToFullString();
        var lastLine = text.AsSpan()[(text.AsSpan().LastIndexOfAny(isCmd ? "\n" : "\r\n") + 1)..];

        return isCmd
            ? lastLine.Count('"') % 2 == 1 || lastLine.Contains("^\"", StringComparison.Ordinal) || MayHaveQuoteInVariableReference(lastLine) || lastLine is [.., '<' or '>']
            : lastLine.Contains("--%", StringComparison.Ordinal);
    }

    /// <summary>Whether a quote of a cmd line can be between the percent signs of a variable reference.</summary>
    private static bool MayHaveQuoteInVariableReference(ReadOnlySpan<char> line)
    {
        while (line.IndexOf('%') is var start and >= 0)
        {
            line = line[(start + 1)..];
            if (line is ['%' or '*' or (>= '0' and <= '9'), ..])
            {
                line = line[1..];
                continue;
            }

            // The modifiers and the digit of an argument, as in `%~dp0`
            if (line is ['~', (>= '0' and <= '9') or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'), ..])
            {
                line = line[1..].TrimStart("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");
                continue;
            }

            var end = line.IndexOf('%');
            if (end < 0)
                return false;

            if (line[..end].Contains('"'))
                return true;

            line = line[(end + 1)..];
        }

        return false;
    }

    /// <summary>Whether what is written after <paramref name="statement"/> on its line would be a part of it.</summary>
    private static bool TakesTheRestOfTheLine(GreenNode? statement, GreenToken? lastToken, bool isCmd)
    {
        if (GreenNodeList.ToArray(lastToken?.TrailingTrivia) is [.., { RawKind: (int)SyntaxKind.SingleLineCommentTrivia or (int)SyntaxKind.CmdRemCommentTrivia or (int)SyntaxKind.CmdDoubleColonCommentTrivia }])
            return true;

        // The statement that takes it can be the last one of a pipeline or of a list
        for (var node = statement; node is not null and not GreenToken; node = GetLastChild(node))
        {
            if (node is PosixHereDocumentSyntax
                or CmdLabelStatementSyntax
                or CmdIfStatementSyntax // cmd reads `if … (a) & b` as two commands that both depend on the condition
                or CmdForStatementSyntax)
            {
                return true;
            }

            // Where cmd needs a command, as in `a | rem`, a `rem` is one, and it still hides the rest of its line
            if (isCmd && node is ShellCommandSyntax command && "rem".Equals(command.Name()?.UnquotedValue(), StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;

        static GreenNode? GetLastChild(GreenNode node)
        {
            for (var i = node.SlotCount - 1; i >= 0; i--)
            {
                if (node.GetSlot(i) is { FullWidth: > 0 } child)
                    return child;
            }

            return null;
        }
    }
}
