namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a <c>for</c> loop, including the <c>/d</c>, <c>/r</c>, <c>/l</c>, and <c>/f</c> forms.</summary>
public sealed partial class CmdForStatementSyntax
{
    /// <summary>The loop variable name without its leading percent signs.</summary>
    public string VariableName => VariableToken.Text.TrimStart('%');

    /// <summary>
    /// The command whose output a <c>for /f</c> reads, or <see langword="null"/> when the loop has none.
    /// </summary>
    /// <remarks>
    /// A <c>for /f %%i in ('command')</c> runs the text between the quotes in another cmd.exe, and
    /// <see cref="Items"/> only has the words of that text. The value is the text that this cmd.exe receives: the
    /// carets are resolved, so <c>^|</c> is a pipe, the delimiters and line breaks outside double quotes are spaces, and
    /// the variable references are as written. Parse it with <see cref="ShellDialect.Cmd"/> to find the commands it
    /// runs. The command is between backquotes when the options have <c>usebackq</c>.
    /// </remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Shell.Tests/CmdParserTests.cs" ref:region="CmdForStatementSyntax_CommandText" ref:dedent="true">
    /// var tree = ShellSyntaxTree.ParseText("for /f %%i in ('dir /b ^| findstr log') do echo %%i", ShellDialect.Cmd);
    /// var loop = tree.GetRoot().DescendantNodes().OfType&lt;CmdForStatementSyntax&gt;().Single();
    ///
    /// // The caret protects the pipe from the first cmd.exe, not from the one that runs the command
    /// Assert.Equal("dir /b | findstr log", loop.CommandText);
    ///
    /// var commandTree = ShellSyntaxTree.ParseText(loop.CommandText!, ShellDialect.Cmd);
    /// var commands = commandTree.GetRoot().DescendantNodes().OfType&lt;ShellCommandSyntax&gt;();
    /// Assert.Equal(["dir", "findstr"], commands.Select(command =&gt; command.NameValue));
    /// </code>
    /// </example>
    public string? CommandText
    {
        get
        {
            if (!SwitchToken.ValueText.Equals("/f", StringComparison.OrdinalIgnoreCase))
                return null;

            var builder = new StringBuilder();
            foreach (var item in Items)
            {
                AppendTrivia(builder, item.GetLeadingTrivia());
                foreach (var part in item.Parts)
                {
                    AppendPart(builder, part);
                }

                AppendTrivia(builder, item.GetTrailingTrivia());
            }

            var usesBackquotes = SwitchArguments.Any(argument => argument.ToString().Contains("usebackq", StringComparison.OrdinalIgnoreCase));
            var quote = usesBackquotes ? '`' : '\'';
            var text = builder.ToString().Trim();

            return text.Length >= 2 && text[0] == quote && text[^1] == quote ? text[1..^1] : null;
        }
    }

    private static void AppendTrivia(StringBuilder builder, SyntaxTriviaList triviaList)
    {
        foreach (var trivia in triviaList)
        {
            if (trivia.Kind() == SyntaxKind.WhitespaceTrivia)
            {
                builder.Append(trivia.ToString());
            }
            else if (trivia.Kind() == SyntaxKind.EndOfLineTrivia)
            {
                builder.Append(' ');
            }
        }
    }

    private static void AppendPart(StringBuilder builder, ShellWordPartSyntax part)
    {
        switch (part)
        {
            case ShellEscapeSequenceSyntax escape:
                builder.Append(escape.EscapeToken.ValueText);
                break;

            case ShellLiteralWordPartSyntax literal:
                foreach (var value in literal.TextToken.Text)
                {
                    builder.Append(value is ',' or ';' or '=' ? ' ' : value);
                }

                break;

            default:
                builder.Append(part.ToString());
                break;
        }
    }
}
