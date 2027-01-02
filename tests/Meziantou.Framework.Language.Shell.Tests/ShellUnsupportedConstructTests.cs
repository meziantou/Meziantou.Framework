namespace Meziantou.Framework.Language.Shell.Tests;

/// <summary>
/// Pins the behaviour of constructs the tree does not model with a dedicated node. None of them is an error: the
/// text is preserved faithfully and no diagnostic is reported, they simply parse as ordinary words or commands.
/// These tests exist so the boundary is explicit and a future change to any of them is a deliberate one.
/// </summary>
public sealed class ShellUnsupportedConstructTests
{
    private static ShellSyntaxTree ParsesCleanly(string text, ShellDialect dialect)
    {
        var tree = ShellSyntaxAssert.TextIsFaithful(text, dialect);

        Assert.Empty(tree.GetDiagnostics());

        return tree;
    }

    [Theory]
    // Brace expansion, extended globs, and the deprecated `$[ ]` arithmetic are kept as plain word text.
    [InlineData("echo {a,b}.txt")]
    [InlineData("echo {1..5}")]
    [InlineData("echo !(a).txt")]
    [InlineData("echo @(a|b)")]
    [InlineData("echo $[1+2]")]
    [InlineData("echo ${var@Q}")]
    [InlineData("echo ${var//a/b}")]
    public void Bash_ConstructsWithoutADedicatedNode_StillParseCleanly(string text)
    {
        ParsesCleanly(text, ShellDialect.Bash);
    }

    [Theory]
    // DSC and `#requires` are not modeled; the former is a command, the latter is comment trivia.
    [InlineData("configuration C { Node 'x' { } }")]
    [InlineData("#requires -Version 7\nGet-Date")]
    public void PowerShell_ConstructsWithoutADedicatedNode_StillParseCleanly(string text)
    {
        ParsesCleanly(text, ShellDialect.PowerShellCore);
    }

    [Theory]
    // These are ordinary commands as far as the tree is concerned; only their arguments carry meaning.
    [InlineData("setlocal enabledelayedexpansion\r\n")]
    [InlineData("exit /b 1\r\n")]
    [InlineData("shift /1\r\n")]
    [InlineData("pushd d\r\npopd\r\n")]
    public void Cmd_BuiltinsWithoutADedicatedNode_StillParseCleanly(string text)
    {
        ParsesCleanly(text, ShellDialect.Cmd);
    }

    [Theory]
    [InlineData("a+=b", true)]
    [InlineData("a=b", false)]
    public void Bash_AppendAssignmentIsRecognized(string text, bool expectedAppend)
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand(text, ShellDialect.Bash));
        var assignment = Assert.Single(command.Assignments);

        Assert.Equal("a", assignment.Name);
        Assert.Equal("b", assignment.Value?.Value);
        Assert.Equal(expectedAppend, assignment.IsAppend);
    }

    [Fact]
    public void Sh_HasNoAppendAssignment()
    {
        // `+=` is a bash and zsh extension; in sh the whole thing is a command name.
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("a+=b", ShellDialect.Sh));

        Assert.Empty(command.Assignments);
        Assert.Equal("a+=b", command.NameValue);
    }

    [Fact]
    public void PowerShell_StopParsingTokenMakesTheRestOfTheLineLiteral()
    {
        const string Text = "cmd --% /c echo $x & more";
        var tree = ParsesCleanly(Text, ShellDialect.PowerShellCore);

        // Nothing after `--%` is interpreted: no variable, no `&` separator, one statement.
        Assert.Single(tree.GetRoot().Statements.Statements);
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>());
    }

    [Fact]
    public void PowerShell_StopParsingOnlyAffectsItsOwnLine()
    {
        const string Text = "cmd --% /c $x\nGet-Item $y\n";
        var tree = ParsesCleanly(Text, ShellDialect.PowerShellCore);

        Assert.HasCount(2, tree.GetRoot().Statements.Statements);
        Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>());
    }

    [Theory]
    // The expected shapes are those of `[System.Management.Automation.Language.Parser]::ParseInput` in pwsh 7.
    // The stop-parsing token is recognized after a comment and after the Unicode spaces PowerShell skips.
    [InlineData("cmd <# c #> --% $x", "[cmd][--%][$x]", 0)]
    [InlineData("cmd <#c#>--% $x", "[cmd][--%][$x]", 0)]
    [InlineData("cmd \u00A0--% $x", "[cmd][--%][$x]", 0)]
    // PowerShell looks at the value of the word, unless it starts with a quote.
    [InlineData("cmd --`% $x", "[cmd][--`%][$x]", 0)]
    [InlineData("cmd --\"%\" it's | y", "[cmd][--\"%\"][it's ] | [y]", 0)]
    // Only the exact bare token stops parsing.
    [InlineData("cmd \"--%\" $x", "[cmd][\"--%\"][$x]", 1)]
    [InlineData("cmd --%x $x", "[cmd][--%x][$x]", 1)]
    // A `|` or a `&&` outside double quotes ends the verbatim text, as the end of the line does.
    [InlineData("cmd --% $x | y", "[cmd][--%][$x ] | [y]", 0)]
    [InlineData("cmd --% a|b", "[cmd][--%][a] | [b]", 0)]
    [InlineData("cmd --%|y", "[cmd][--%] | [y]", 0)]
    [InlineData("cmd --%\t$x\t| y $z", "[cmd][--%][$x\t] | [y][$z]", 1)]
    [InlineData("cmd -a --% $x | y --% $z | w", "[cmd][-a][--%][$x ] | [y][--%][$z ] | [w]", 0)]
    [InlineData("cmd --% $x || y", "[cmd][--%][$x ] || [y]", 0)]
    // The text keeps the whitespace at its end, but not the one in front of it.
    [InlineData("cmd --% a  ", "[cmd][--%][a  ]", 0)]
    [InlineData("cmd --%   a \t\nb", "[cmd][--%][a \t] ;; [b]", 0)]
    [InlineData("cmd --% a && b", "[cmd][--%][a ] && [b]", 0)]
    [InlineData("cmd --% a \u00A0", "[cmd][--%][a \u00A0]", 0)]
    [InlineData("cmd --%  ", "[cmd][--%]", 0)]
    [InlineData("cmd --%  | y", "[cmd][--%] | [y]", 0)]
    [InlineData("cmd --% a&&b", "[cmd][--%][a] && [b]", 0)]
    [InlineData("cmd --% \"a | b\" $x", "[cmd][--%][\"a | b\" $x]", 0)]
    [InlineData("cmd --% \"a && b\" | y", "[cmd][--%][\"a && b\" ] | [y]", 0)]
    [InlineData("cmd --% a\"b|c\"d | y", "[cmd][--%][a\"b|c\"d ] | [y]", 0)]
    [InlineData("cmd --% \u201Ca | b\u201D | y", "[cmd][--%][\u201Ca | b\u201D ] | [y]", 0)]
    [InlineData("cmd --% \"a\nb | c", "[cmd][--%][\"a] ;; [b] | [c]", 0)]
    // Anything else is part of the verbatim text: single quotes, comments, `&`, `;`, and `)`.
    [InlineData("cmd --% it's | y", "[cmd][--%][it's ] | [y]", 0)]
    [InlineData("cmd --% $x # c | y", "[cmd][--%][$x # c ] | [y]", 0)]
    [InlineData("cmd --% $x & y", "[cmd][--%][$x & y]", 0)]
    [InlineData("cmd --% a&b", "[cmd][--%][a&b]", 0)]
    [InlineData("cmd --% $x ; y", "[cmd][--%][$x ; y]", 0)]
    [InlineData("cmd --% $x)", "[cmd][--%][$x)]", 0)]
    public void PowerShell_StopParsingMatchesPowerShell(string text, string expectedShape, int expectedVariableCount)
    {
        var tree = ParsesCleanly(text, ShellDialect.PowerShellCore);

        Assert.Equal(expectedShape, string.Join(" ;; ", tree.GetRoot().Statements.Statements.Select(DescribeStatement)));
        Assert.HasCount(expectedVariableCount, tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>());

        static string DescribeStatement(ShellStatementSyntax statement) => statement switch
        {
            ShellCommandSyntax command => string.Concat(command.Elements.Select(element => "[" + element.ToString() + "]")),
            ShellPipelineSyntax pipeline => string.Join(" | ", pipeline.Commands.Select(DescribeStatement)),
            ShellCommandListSyntax list => DescribeList(list),
            _ => statement.Kind().ToString(),
        };

        static string DescribeList(ShellCommandListSyntax list)
        {
            var result = DescribeStatement(list.Pipelines[0]);
            for (var index = 1; index < list.Pipelines.Count; index++)
            {
                result += " " + list.OperatorTokens[index - 1].Text + " " + DescribeStatement(list.Pipelines[index]);
            }

            return result;
        }
    }

    [Theory]
    // pwsh reports these too: a pipe or a chain operator after the verbatim text still needs a command.
    [InlineData("cmd --% $x |")]
    [InlineData("cmd --% $x &&")]
    public void PowerShell_StopParsingFollowedByAnOperatorWithoutCommand_ReportsADiagnostic(string text)
    {
        var tree = ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);

        Assert.NotEmpty(tree.GetDiagnostics());
    }

    [Theory]
    // A stop-parsing token in an odd position must not shift the spans of what follows it.
    [InlineData("continue||*:lbl try --%|")]
    [InlineData("do return >clean --%)")]
    [InlineData("cmd --%")]
    [InlineData("cmd --% ")]
    [InlineData("cmd --%\nnext")]
    [InlineData("cmd <# c #> --% $x")]
    [InlineData("cmd <# c #>--% $x\nnext")]
    [InlineData("cmd `\n --% $x")]
    [InlineData("cmd --% $x  |  y ")]
    [InlineData("cmd --% $x\t&&\ty\n")]
    [InlineData("cmd --% \"a | b")]
    public void PowerShell_StopParsingKeepsSpansFaithful(string text)
    {
        ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);
    }

    [Theory]
    // PowerShell reads U+00A0 as whitespace, so `--%` after it still stops parsing.
    [InlineData("cmd --% /c $x")]
    [InlineData("cmd \t--% /c $x")]
    [InlineData("cmd \u00A0--% /c $x")]
    [InlineData("cmd \u00A0\u2003--% /c $x")]
    [InlineData("& --% /c $x")]
    public void PowerShell_StopParsingTokenAfterWhitespace(string text)
    {
        var tree = ParsesCleanly(text, ShellDialect.PowerShellCore);

        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>());
    }

    [Theory]
    // Only a word that is exactly `--%` stops parsing; a word that merely contains it is an ordinary argument.
    [InlineData("cmd a--% $x")]
    [InlineData("cmd -a--% $x")]
    [InlineData("cmd --%a $x")]
    [InlineData("cmd '--%' $x")]
    [InlineData("cmd \"--%\" $x")]
    [InlineData("cmd $y--% $x")]
    public void PowerShell_WordContainingStopParsingTokenIsAnArgument(string text)
    {
        var tree = ParsesCleanly(text, ShellDialect.PowerShellCore);

        Assert.Contains(tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>(), variable => variable.ToString() == "$x");
    }
}
