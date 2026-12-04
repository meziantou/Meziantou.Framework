using System.ComponentModel;
using System.Diagnostics;

namespace Meziantou.Framework.Language.Shell.Tests;

public sealed class ShellSyntaxFactoryTests
{
    [Fact]
    public void Command_BuildsRunnableText()
    {
        var command = SyntaxFactory.Command(ShellDialect.Bash, "echo", "hello", "world");

        Assert.Equal("echo hello world", command.ToFullString());
    }

    [Fact]
    public void Command_DocumentationExample()
    {
        #region SyntaxFactory_Command
        // Arguments are quoted when the dialect requires it
        var command = SyntaxFactory.Command(ShellDialect.Bash, "echo", "hello world");
        Assert.Equal("echo 'hello world'", command.ToFullString());
        #endregion
    }

    [Fact]
    public void Command_QuotesArgumentsThatNeedIt()
    {
        var command = SyntaxFactory.Command(ShellDialect.Bash, "echo", "two words", "plain");

        Assert.Equal("echo 'two words' plain", command.ToFullString());
    }

    [Fact]
    public void QuotedString_UsesDoubleQuotesForPosixWhenTheValueHoldsASingleQuote()
    {
        // A single-quoted POSIX string has no escapes, so the quote cannot be written inside one.
        var word = SyntaxFactory.Word("it's", ShellDialect.Bash);

        Assert.Equal("\"it's\"", word.ToFullString());
        Assert.Equal("it's", word.Value);
    }

    [Fact]
    public void QuotedString_EscapesWhatPosixWouldStillActOnInsideDoubleQuotes()
    {
        var word = SyntaxFactory.Word("it's $x `cmd` \\ \"q\"", ShellDialect.Bash);

        Assert.Equal("\"it's \\$x \\`cmd\\` \\\\ \\\"q\\\"\"", word.ToFullString());
        Assert.Equal("it's $x `cmd` \\ \"q\"", word.Value);
    }

    [Theory]
    [InlineData("it's")]
    [InlineData("it's $x")]
    [InlineData("a\"b")]
    [InlineData("a$b")]
    [InlineData("a`b")]
    [InlineData("a\\b")]
    [InlineData("a b")]
    [InlineData("*.txt")]
    [InlineData("")]
    [InlineData("x\u2018; calc; \u2018")]
    [InlineData("x\u2019; calc; \u2019")]
    [InlineData("x\u201A; calc; \u201A")]
    [InlineData("x\u201B; calc; \u201B")]
    [InlineData("a\u2019")]
    [InlineData("\u2019a")]
    [InlineData("a\u201Cb\u201Dc\u201E")]
    [InlineData("it\u2019s 'quoted' \u201Ctext\u201D")]
    [InlineData("a,b")]
    [InlineData(",a")]
    [InlineData("@a")]
    [InlineData("@")]
    [InlineData("a@b")]
    [InlineData("--")]
    [InlineData("--%")]
    [InlineData("-x")]
    [InlineData("a\0b")]
    [InlineData("\0")]
    public void Word_ValueMatchesTheInputAndSurvivesAReparse(string value)
    {
        foreach (var dialect in new[] { ShellDialect.Sh, ShellDialect.Bash, ShellDialect.Zsh, ShellDialect.PowerShell, ShellDialect.PowerShellCore })
        {
            var word = SyntaxFactory.Word(value, dialect);

            Assert.Equal(value, word.Value);
            var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("echo " + word.ToFullString(), dialect));
            Assert.Equal(value, Assert.Single(command.Arguments).Value);
        }
    }

    [Fact]
    public void QuotedString_DoublesSingleQuotesForPowerShell()
    {
        var word = SyntaxFactory.Word("it's", ShellDialect.PowerShellCore);

        Assert.Equal("'it''s'", word.ToFullString());
    }

    [Theory]
    [InlineData('\u2018')]
    [InlineData('\u2019')]
    [InlineData('\u201A')]
    [InlineData('\u201B')]
    public void QuotedString_DoublesTypographicSingleQuotesForPowerShell(char quote)
    {
        // PowerShell ends a single-quoted string at any of these characters, so each one is doubled like the apostrophe.
        var value = $"x{quote}; Start-Process calc; {quote}";
        foreach (var dialect in new[] { ShellDialect.PowerShell, ShellDialect.PowerShellCore })
        {
            var command = SyntaxFactory.Command(dialect, "Write-Output", value);

            Assert.Equal($"Write-Output 'x{quote}{quote}; Start-Process calc; {quote}{quote}'", command.ToFullString());
            var reparsed = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand(command.ToFullString(), dialect));
            Assert.Equal(value, Assert.Single(reparsed.Arguments).Value);
        }
    }

    [Theory]
    [InlineData('\u2018')]
    [InlineData('\u2019')]
    [InlineData('\u201A')]
    [InlineData('\u201B')]
    [InlineData('\u201C')]
    [InlineData('\u201D')]
    [InlineData('\u201E')]
    public void RequiresQuoting_TypographicQuotesForPowerShellOnly(char quote)
    {
        var text = $"a{quote}b";

        Assert.True(SyntaxFactory.RequiresQuoting(text, ShellDialect.PowerShell));
        Assert.True(SyntaxFactory.RequiresQuoting(text, ShellDialect.PowerShellCore));
        Assert.False(SyntaxFactory.RequiresQuoting(text, ShellDialect.Bash));
        Assert.IsType<ShellQuotedStringSyntax>(Assert.Single(SyntaxFactory.Word(text, ShellDialect.PowerShellCore).Parts));
        Assert.Equal(text, SyntaxFactory.Word(text, ShellDialect.Bash).ToFullString());
    }

    [Theory]
    // A comma builds an array, a leading `@` splats a variable, `--` ends the parameters, `--%` passes the rest of
    // the line as is, and a NUL character splits the word.
    [InlineData(",", true)]
    [InlineData("a,b", true)]
    [InlineData("@", true)]
    [InlineData("@a", true)]
    [InlineData("--", true)]
    [InlineData("--%", true)]
    [InlineData("a\0b", true)]
    [InlineData("a@b", false)]
    [InlineData("a@", false)]
    [InlineData("-x", false)]
    [InlineData("---", false)]
    [InlineData("--%a", false)]
    public void RequiresQuoting_WordsPowerShellGivesAMeaningTo(string text, bool expected)
    {
        Assert.Equal(expected, SyntaxFactory.RequiresQuoting(text, ShellDialect.PowerShell));
        Assert.Equal(expected, SyntaxFactory.RequiresQuoting(text, ShellDialect.PowerShellCore));
    }

    [Theory]
    [InlineData("a,b")]
    [InlineData("@a")]
    [InlineData("--")]
    [InlineData("--%")]
    public void RequiresQuoting_PowerShellWordsArePlainInPosix(string text)
    {
        Assert.False(SyntaxFactory.RequiresQuoting(text, ShellDialect.Bash));
    }

    [Fact]
    public void Command_CanStillPassTheStopParsingToken()
    {
        // Word quotes `--%`; a literal part writes it as the token PowerShell acts on.
        var command = SyntaxFactory.Command(SyntaxFactory.Word("cmd", ShellDialect.PowerShellCore), SyntaxFactory.Word(SyntaxFactory.Literal("--%")), SyntaxFactory.Word("/c", ShellDialect.PowerShellCore));

        Assert.Equal("cmd --% /c", command.ToFullString());
        Assert.Equal("'--%'", SyntaxFactory.Word("--%", ShellDialect.PowerShellCore).ToFullString());
    }

    [Theory]
    [InlineData('\u2018')]
    [InlineData('\u2019')]
    [InlineData('\u201A')]
    [InlineData('\u201B')]
    public void Command_KeepsArgumentsWithTypographicQuotesApartForPowerShell(char quote)
    {
        // Left bare, the first argument would open a string that the quote of the second argument closes.
        string[] arguments = [$"a{quote}", $"b; Start-Process calc; {quote}"];
        foreach (var dialect in new[] { ShellDialect.PowerShell, ShellDialect.PowerShellCore })
        {
            var command = SyntaxFactory.Command(dialect, "Write-Output", arguments);

            Assert.Equal($"Write-Output 'a{quote}{quote}' 'b; Start-Process calc; {quote}{quote}'", command.ToFullString());
            var reparsed = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand(command.ToFullString(), dialect));
            Assert.Equal(arguments, reparsed.Arguments.Select(argument => argument.Value));
        }
    }

    [Fact]
    public async Task Command_PowerShellRunsItWithTheGivenArguments()
    {
        string[] arguments =
        [
            "plain",
            "--%",
            "it's",
            "a b",
            ",",
            "a,b",
            ",a",
            "@",
            "@a",
            "a@b",
            "--",
            "a\0b",
            "$env:PATH",
            "a`b",
            "x\u2018; Write-Output INJECTED; \u2018",
            "x\u2019; Write-Output INJECTED; \u2019",
            "x\u201A; Write-Output INJECTED; \u201A",
            "x\u201B; Write-Output INJECTED; \u201B",
            "a\u2019",
            "b; Write-Output INJECTED; \u2019",
            "\u201Cdouble\u201D \u201E",
            "'\u2018\u2019\u201A\u201B\u201C\u201D\u201E\"",
        ];

        // Every argument the command receives is written back in base64, so the output does not depend on the console encoding.
        var script = "function Write-Arguments { foreach ($argument in $args) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]$argument)) } }\n"
            + SyntaxFactory.Command(ShellDialect.PowerShellCore, "Write-Arguments", arguments).ToFullString();

        var startInfo = new ProcessStartInfo("pwsh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Win32Exception ex)
        {
            global::Xunit.Assert.Skip("pwsh is not available: " + ex.Message);
            return;
        }

        Assert.NotNull(process);
        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);

            Assert.Equal(string.Empty, await error);
            Assert.Equal(0, process.ExitCode);
            var received = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line)));
            Assert.Equal(arguments, received);
        }
    }

    [Fact]
    public void VariableReference_UsesTheDialectSyntax()
    {
        Assert.Equal("$PATH", SyntaxFactory.VariableReference("PATH", ShellDialect.Bash).ToFullString());
        Assert.Equal("${PATH}", SyntaxFactory.VariableReference("PATH", ShellDialect.Bash, braced: true).ToFullString());
        Assert.Equal("%PATH%", SyntaxFactory.VariableReference("PATH", ShellDialect.Cmd).ToFullString());
    }

    [Fact]
    public void Pipeline_JoinsCommandsWithPipes()
    {
        var pipeline = SyntaxFactory.Pipeline(
            SyntaxFactory.Command(ShellDialect.Bash, "ls"),
            SyntaxFactory.Command(ShellDialect.Bash, "wc", "-l"));

        Assert.Equal("ls | wc -l", pipeline.ToFullString());
    }

    [Fact]
    public void Script_RoundTripsThroughTheParser()
    {
        var script = SyntaxFactory.Script(SyntaxFactory.StatementList(
            SyntaxFactory.Command(ShellDialect.Bash, "cd", "/tmp"),
            SyntaxFactory.Command(ShellDialect.Bash, "ls")));

        var text = script.ToFullString();
        Assert.Equal("cd /tmp; ls", text);
        Assert.Equal(text, ShellSyntaxTree.ParseText(text, ShellDialect.Bash).GetRoot().ToFullString());
    }

    [Fact]
    public void Comment_AddsTheDialectMarker()
    {
        Assert.Equal("# note", SyntaxFactory.Comment("note", ShellDialect.Bash).ToString());
        Assert.Equal("# already", SyntaxFactory.Comment("# already", ShellDialect.Bash).ToString());
        Assert.Equal(":: note", SyntaxFactory.Comment("note", ShellDialect.Cmd).ToString());
    }

    [Theory]
    [InlineData("plain", false)]
    [InlineData("with space", true)]
    [InlineData("$var", true)]
    [InlineData("", true)]
    [InlineData("a*b", true)]
    public void RequiresQuoting_DetectsSpecialCharacters(string text, bool expected)
    {
        Assert.Equal(expected, SyntaxFactory.RequiresQuoting(text, ShellDialect.Bash));
    }

    public static TheoryData<string> WordPartKinds()
    {
        var data = new TheoryData<string>();
        foreach (var type in typeof(ShellWordPartSyntax).Assembly.GetTypes())
        {
            if (type.IsSubclassOf(typeof(ShellWordPartSyntax)) && !type.IsAbstract)
            {
                data.Add(type.Name);
            }
        }

        return data;
    }

    /// <summary>
    /// Every word-part type has to be separated from what precedes it. Driving the theory off the types in the
    /// assembly means a part type added later shows up here instead of silently gluing itself to the command name.
    /// </summary>
    [Theory]
    [MemberData(nameof(WordPartKinds))]
    public void Command_And_WithArguments_SeparateEveryWordPartKind(string typeName)
    {
        var word = SyntaxFactory.Word(BuildPart(typeName));

        var built = SyntaxFactory.Command(SyntaxFactory.Word("echo", ShellDialect.Bash), word).ToFullString();
        Assert.Equal("echo ", built[.."echo ".Length]);

        var parsed = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("echo old", ShellDialect.Bash));
        var edited = parsed.WithArguments([word]).ToFullString();
        Assert.Equal("echo ", edited[.."echo ".Length]);
    }

    private static ShellWordPartSyntax BuildPart(string typeName)
    {
        var statements = SyntaxFactory.StatementList(SyntaxFactory.Command(ShellDialect.Bash, "ls"));

        return typeName switch
        {
            nameof(ShellLiteralWordPartSyntax) => SyntaxFactory.Literal("plain"),
            nameof(ShellQuotedStringSyntax) => SyntaxFactory.QuotedString("a b", ShellDialect.Bash),
            nameof(ShellVariableReferenceSyntax) => SyntaxFactory.VariableReference("value", ShellDialect.Bash),
            nameof(CmdVariableReferenceSyntax) => (ShellWordPartSyntax)SyntaxFactory.VariableReference("value", ShellDialect.Cmd),
            nameof(ShellGlobSyntax) => SyntaxFactory.ShellGlob(SyntaxFactory.Token(SyntaxKind.BareTextToken, "*")),
            nameof(ShellEscapeSequenceSyntax) => SyntaxFactory.ShellEscapeSequence(SyntaxFactory.Token(SyntaxKind.EscapeToken, @"\$", "$")),
            nameof(ShellCommandSubstitutionSyntax) => SyntaxFactory.ShellCommandSubstitution(SyntaxFactory.Token(SyntaxKind.DollarOpenParenToken, "$("), statements, SyntaxFactory.Token(SyntaxKind.CloseParenToken, ")")),
            nameof(PosixProcessSubstitutionSyntax) => SyntaxFactory.PosixProcessSubstitution(SyntaxFactory.Token(SyntaxKind.OpenParenToken, "<("), statements, SyntaxFactory.Token(SyntaxKind.CloseParenToken, ")")),
            nameof(PosixArithmeticExpansionSyntax) => SyntaxFactory.PosixArithmeticExpansion(SyntaxFactory.Token(SyntaxKind.DollarOpenParenToken, "$(("), SyntaxFactory.RawExpression("1+2"), SyntaxFactory.Token(SyntaxKind.CloseParenToken, "))")),
            nameof(ShellEmbeddedExpressionSyntax) => SyntaxFactory.ShellEmbeddedExpression(SyntaxFactory.RawExpression("1+2")),
            _ => throw new ArgumentException($"No sample for {typeName}", nameof(typeName)),
        };
    }
}
