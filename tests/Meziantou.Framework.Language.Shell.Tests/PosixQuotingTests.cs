namespace Meziantou.Framework.Language.Shell.Tests;

/// <summary>
/// Quoting and escaping semantics for the POSIX family, checked against what bash actually resolves a word to.
/// Round-tripping alone would not catch a wrong <see cref="ShellWordSyntax.Value"/>.
/// </summary>
public sealed class PosixQuotingTests
{
    private static ShellWordSyntax FirstArgument(string argumentText, ShellDialect? dialect = null)
    {
        var statement = ShellSyntaxTree.ParseCommand("echo " + argumentText, dialect ?? ShellDialect.Bash);

        return Assert.IsType<ShellCommandSyntax>(statement).Arguments[0];
    }

    [Theory]
    // Unquoted: a backslash escapes any single character.
    [InlineData(@"a\ b", "a b")]
    [InlineData(@"a\nb", "anb")]
    [InlineData(@"a\\b", @"a\b")]
    [InlineData(@"\$HOME", "$HOME")]
    [InlineData(@"\'", "'")]
    // Single quotes: everything is literal, including backslashes and dollars.
    [InlineData("'a\\b'", @"a\b")]
    [InlineData("'$HOME'", "$HOME")]
    [InlineData("'a\"b'", "a\"b")]
    [InlineData("''", "")]
    // Double quotes: a backslash is special only before $ ` " \ and a line break.
    [InlineData("\"a\\\"b\"", "a\"b")]
    [InlineData("\"a\\\\b\"", @"a\b")]
    [InlineData("\"a\\$b\"", "a$b")]
    [InlineData("\"a\\`b\"", "a`b")]
    [InlineData("\"a\\qb\"", @"a\qb")]
    [InlineData("\"a\\1b\"", @"a\1b")]
    [InlineData("\"\"", "")]
    [InlineData("\"it's\"", "it's")]
    // Adjacent quoted and unquoted runs concatenate into one word.
    [InlineData("a''b", "ab")]
    [InlineData("\"a\"'b'c", "abc")]
    [InlineData(@"'it'\''s'", "it's")]
    [InlineData("''''", "")]
    public void Value_MatchesShellSemantics(string argumentText, string expected)
    {
        Assert.Equal(expected, FirstArgument(argumentText).Value);
    }

    [Fact]
    public void DoubleQuotedString_MaySpanLines()
    {
        Assert.Equal("a\nb", FirstArgument("\"a\nb\"").Value);
    }

    [Fact]
    public void SingleQuotedString_MaySpanLines()
    {
        Assert.Equal("a\nb", FirstArgument("'a\nb'").Value);
    }

    [Theory]
    // ANSI-C quoting resolves escapes; it is a bash and zsh extension.
    [InlineData(@"$'a\tb'", "a\tb")]
    [InlineData(@"$'a\nb'", "a\nb")]
    [InlineData(@"$'a\\b'", @"a\b")]
    [InlineData(@"$'it\'s'", "it's")]
    [InlineData(@"$'\x41'", "A")]
    [InlineData(@"$'\101'", "A")]
    [InlineData(@"$'A'", "A")]
    [InlineData(@"$'\q'", @"\q")]
    [InlineData(@"$''", "")]
    [InlineData(@"$'\cA'", "\u0001")]
    [InlineData(@"$'\c?\c[\cz'", "\u007f\u001b\u001a")]
    [InlineData(@"$'\xz\uz\Uz'", @"\xz\uz\Uz")]
    [InlineData(@"$'\x{41}'", "A")]
    [InlineData(@"$'\1012'", "A2")]
    [InlineData(@"$'\u41z'", "Az")]
    // The bytes are UTF-8, and a NUL ends the string.
    [InlineData(@"$'\xc3\xa9'", "\u00e9")]
    [InlineData(@"$'\303\251'", "\u00e9")]
    [InlineData(@"$'a\0b'", "a")]
    [InlineData(@"$'a\x00b'", "a")]
    [InlineData(@"$'\U1F600'", "\U0001F600")]
    [InlineData(@"$'\ud83d\ude00'", "\ud83d\ude00")]
    public void AnsiCQuoting_ResolvesEscapes(string argumentText, string expected)
    {
        var word = FirstArgument(argumentText);

        Assert.Equal(expected, word.Value);
        Assert.True(Assert.IsType<ShellQuotedStringSyntax>(Assert.Single(word.Parts)).IsAnsiC);
    }

    // The values are the ones of zsh 5.9.
    [Theory]
    [InlineData(@"$'a\tb\e\''", "a\tb\u001b'")]
    [InlineData(@"$'\x41\x4z'", "A\u0004z")]
    [InlineData(@"$'\1012'", "A2")]
    [InlineData(@"$'\u41z\U1F600'", "Az\U0001F600")]
    [InlineData(@"$'\xc3\xa9'", "\u00e9")]
    // A NUL does not end the string.
    [InlineData(@"$'a\0b'", "a\0b")]
    [InlineData(@"$'a\x00b'", "a\0b")]
    // `\x` takes two characters, whatever they are, and has no form with braces.
    [InlineData(@"$'\x{41}'", "\0{41}")]
    [InlineData(@"$'\xz\uz\Uz'", "\0z\0z\0z")]
    [InlineData(@"$'\x'", "\0")]
    [InlineData(@"$'\u'", "\0")]
    [InlineData(@"$'\x-1'", "\u00ff")]
    [InlineData(@"$'\x+4\x 4'", "\u0004\u0004")]
    [InlineData(@"$'\x-z\x--'", "\0z\0-")]
    // An unknown escape loses its backslash, and `\c` is one.
    [InlineData(@"$'\q\8\-'", "q8-")]
    [InlineData(@"$'\cA\c?\c'", "cAc?c")]
    // `\C` and `\M` change the byte that follows.
    [InlineData(@"$'\C-a\C-A\Ca'", "\u0001\u0001\u0001")]
    [InlineData(@"$'\C-?\C?\C-\?'", "\u007f\u007f\u007f")]
    [InlineData(@"$'\C-[\C-\\\C-\'\C-@'", "\u001b\u001c\u0007\0")]
    [InlineData(@"$'\C--\C---'", "\r\r-")]
    [InlineData(@"$'\C-\x61\C-\101\C-\n\C-\q'", "\u0001\u0001\n\u0011")]
    [InlineData(@"$'\M-a'", "\u00e1")]
    [InlineData(@"$'\Ma'", "\u00e1")]
    [InlineData(@"$'\M-\x41\M-\n'", "\u00c1\u008a")]
    [InlineData(@"$'\M-C\M-)'", "\u00e9")]
    [InlineData(@"$'\M-\C-a'", "\u0081")]
    [InlineData(@"$'\C-\M-a'", "\u0081")]
    [InlineData(@"$'\M-\C-?'", "\u00ff")]
    [InlineData(@"$'\C-\M-?'", "\u009f")]
    [InlineData(@"$'\M-\C-\M-?'", "\u009f")]
    [InlineData("$'\\M-\u00e9\\M-\U0001F600'", "\u00e9\U0001F600")]
    [InlineData("$'\\C-\u00e9!'", "\u0083\u00a9!")]
    [InlineData(@"$'\M-\u41\x41'", "A\u00c1")]
    [InlineData(@"$'a\C'", "a")]
    [InlineData(@"$'a\M-\C-'", "a")]
    public void AnsiCQuoting_InZsh_ResolvesTheEscapesOfZsh(string argumentText, string expected)
    {
        var word = FirstArgument(argumentText, ShellDialect.Zsh);

        Assert.Equal(expected, word.Value);
        Assert.True(Assert.IsType<ShellQuotedStringSyntax>(Assert.Single(word.Parts)).IsAnsiC);
    }

    [Theory]
    [InlineData(@"$'\C-a'", @"\C-a")]
    [InlineData(@"$'\M-a'", @"\M-a")]
    public void AnsiCQuoting_InBash_HasNoModifier(string argumentText, string expected)
    {
        Assert.Equal(expected, FirstArgument(argumentText).Value);
    }

    [Fact]
    public void LocaleQuoting_BehavesLikeADoubleQuotedString()
    {
        Assert.Equal("msg", FirstArgument("$\"msg\"").Value);
        Assert.Null(FirstArgument("$\"$HOME\"").Value);
    }

    [Fact]
    public void DollarQuoting_IsNotAvailableInSh()
    {
        // In sh the `$` is literal text followed by an ordinary single-quoted string.
        var word = FirstArgument(@"$'a\tb'", ShellDialect.Sh);

        Assert.Equal(@"$a\tb", word.Value);
        Assert.False(word.Parts.OfType<ShellQuotedStringSyntax>().Single().IsAnsiC);
    }

    [Fact]
    public void UnterminatedQuotes_ReportShell0003()
    {
        foreach (var text in new[] { "echo 'x", "echo \"x", "echo $'x" })
        {
            var tree = ShellSyntaxTree.ParseText(text, ShellDialect.Bash);

            Assert.Contains(tree.GetDiagnostics(), diagnostic => diagnostic.Id == "SHELL0003");
            Assert.Equal(text, tree.GetRoot().ToFullString());
        }
    }

    [Fact]
    public void ExpansionsMakeTheValueUnknown()
    {
        Assert.Null(FirstArgument("\"$HOME\"").Value);
        Assert.Null(FirstArgument("$HOME").Value);
        Assert.Null(FirstArgument("\"a`date`b\"").Value);
        Assert.Null(FirstArgument("\"a$(date)b\"").Value);
        Assert.Null(FirstArgument("${HOME}").Value);
    }

    [Theory]
    [InlineData("[$a]")]
    [InlineData("file[$i]")]
    [InlineData("[\"$a\"]")]
    [InlineData("[$((1))]")]
    [InlineData("[a$(x)]")]
    [InlineData("[a`x`]")]
    [InlineData("[!$a]")]
    [InlineData("[]$a]")]
    [InlineData("@(x|$a)")]
    public void ExpansionsInAPatternMakeTheValueUnknown(string argumentText)
    {
        var word = FirstArgument(argumentText);

        Assert.Null(word.Value);
        Assert.True(word.HasUnquotedPattern);
    }

    [Fact]
    public void QuotedStrings_ReportWhetherTheyExpand()
    {
        Assert.True(Assert.IsType<ShellQuotedStringSyntax>(Assert.Single(FirstArgument("'x'").Parts)).IsVerbatim);
        Assert.False(Assert.IsType<ShellQuotedStringSyntax>(Assert.Single(FirstArgument("\"x\"").Parts)).IsVerbatim);
        Assert.False(Assert.IsType<ShellQuotedStringSyntax>(Assert.Single(FirstArgument(@"$'x'").Parts)).IsVerbatim);
    }

    [Fact]
    public void QuotedWhitespace_DoesNotSplitTheWord()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("echo \"a b\" 'c d' e\\ f", ShellDialect.Bash));

        Assert.Equal(["a b", "c d", "e f"], command.Arguments.Select(argument => argument.Value));
    }

    [Fact]
    public void QuotedOperators_AreNotOperators()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("""echo '|' "&&" \; '>'""", ShellDialect.Bash));

        Assert.Equal(["|", "&&", ";", ">"], command.Arguments.Select(argument => argument.Value));
    }

    [Fact]
    public void CommentMarkerInsideQuotes_IsNotAComment()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("echo '# not a comment' \"# also not\"", ShellDialect.Bash));

        Assert.Equal(["# not a comment", "# also not"], command.Arguments.Select(argument => argument.Value));
        Assert.Empty(command.DescendantComments());
    }

    [Fact]
    public void LineContinuation_JoinsAWordAcrossLines()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("echo one \\\n  two", ShellDialect.Bash));

        Assert.Equal(["one", "two"], command.Arguments.Select(argument => argument.Value));
        Assert.Contains(command.DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.LineContinuationTrivia);
    }

    [Fact]
    public void ParameterExpansion_MayContainAQuotedBrace()
    {
        const string Text = "echo ${var:-\"}\"}";
        var tree = ShellSyntaxTree.ParseText(Text, ShellDialect.Bash);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.Equal("var:-\"}\"", Assert.Single(tree.GetRoot().DescendantNodes().OfType<ShellVariableReferenceSyntax>()).Name);
    }

    [Fact]
    public void CommandSubstitution_MayContainAQuotedCloseParen()
    {
        const string Text = "echo $(echo \")\")";
        var tree = ShellSyntaxTree.ParseText(Text, ShellDialect.Bash);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(Text, tree.GetRoot().ToFullString());
    }

    // The expectations below were produced by running the same inputs through bash and comparing byte for byte.

    [Fact]
    public void LineContinuationInsideAWord_JoinsIt()
    {
        var word = FirstArgument("x\\\ny");

        Assert.Equal("xy", word.Value);
    }

    [Fact]
    public void BacktickSubstitution_EndsAtItsClosingBacktick()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("echo `date` tail", ShellDialect.Bash));
        var substitution = Assert.Single(command.DescendantNodes().OfType<ShellCommandSubstitutionSyntax>());

        Assert.True(substitution.IsBackquoted);
        Assert.Equal("date", Assert.IsType<ShellCommandSyntax>(Assert.Single(substitution.Statements.Statements)).NameValue);
        Assert.Equal(["tail"], command.Arguments.Skip(1).Select(argument => argument.Value));
    }

    [Fact]
    public void NestedBacktickSubstitutionsAreNotInvented()
    {
        var tree = ShellSyntaxTree.ParseText("a=`one`; b=`two`", ShellDialect.Bash);

        Assert.Empty(tree.GetDiagnostics());
        Assert.HasCount(2, tree.GetRoot().DescendantNodes().OfType<ShellCommandSubstitutionSyntax>());
    }

    [Theory]
    // A reserved word is only reserved when it forms a whole word.
    [InlineData("for$(cmd)")]
    [InlineData("if${VAR}")]
    [InlineData("while'x'")]
    [InlineData("function${VAR}")]
    public void KeywordGluedToAnExpansion_IsACommandName(string text)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.Bash);

        Assert.Empty(tree.GetDiagnostics());
        Assert.IsType<ShellCommandSyntax>(Assert.Single(tree.GetRoot().Statements.Statements));
    }

    [Theory]
    [InlineData("[[$x")]
    [InlineData("[[*")]
    public void ExtendedTestGluedToAWord_IsACommandName(string text)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.Bash);

        Assert.Empty(tree.GetDiagnostics());
        Assert.IsType<ShellCommandSyntax>(Assert.Single(tree.GetRoot().Statements.Statements));
    }

    [Theory]
    [InlineData("time", "bash")]
    [InlineData("time", "zsh")]
    [InlineData("coproc", "zsh")]
    public void TimeAndCoprocAreCompleteStatementsOnTheirOwn(string text, string dialectName)
    {
        Assert.True(ShellDialect.TryParse(dialectName, out var dialect));
        var tree = ShellSyntaxTree.ParseText(text, dialect);

        Assert.Empty(tree.GetDiagnostics());
        var statement = Assert.IsType<PosixPrefixedStatementSyntax>(Assert.Single(tree.GetRoot().Statements.Statements));
        Assert.IsType<ShellEmptyStatementSyntax>(statement.Statement);
    }

    [Theory]
    [InlineData(@"\ud800")]
    [InlineData(@"\udfff")]
    [InlineData(@"\ud800a")]
    [InlineData(@"\Uffffffff")]
    [InlineData(@"\U110000")]
    [InlineData(@"\xff")]
    [InlineData(@"\777")]
    [InlineData("\\C-\ud83d\ude00")]
    [InlineData("\\M-\\\ud83d\ude00")]
    public void AnsiCQuoting_CodeThatIsNotACharacter_DoesNotThrow(string content)
    {
        foreach (var text in new[] { $"echo $'{content}'", $"cat <<$'{content}'\na\n", $"[[ a == $'{content}' ]]", $"a[$'{content}']=1" })
        {
            foreach (var dialect in new[] { ShellDialect.Sh, ShellDialect.Bash, ShellDialect.Zsh })
            {
                ShellSyntaxAssert.TextIsFaithful(text, dialect);
            }
        }

        Assert.NotNull(FirstArgument($"$'{content}'").Value);
    }

    [Fact]
    public void AnsiCQuoting_IsResolvedInTheDelimiterOfAHereDocument()
    {
        var tree = ShellSyntaxAssert.TextIsFaithful("cat <<$'E\\x4fF'\n$x\nEOF\nevil", ShellDialect.Bash);

        Assert.Empty(tree.GetDiagnostics());
        var hereDocument = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PosixHereDocumentSyntax>());
        Assert.Equal("\n$x\n", hereDocument.BodyText);
        Assert.True(hereDocument.IsQuotedDelimiter);
        Assert.Equal("evil", tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>().Last().NameValue);
    }

    [Theory]
    [InlineData(@"$'A\0B'", "x\nA\ny\nA\0B\nz\n", "\nx\n", "\nx\nA\ny\n")]
    [InlineData(@"$'\qE'", "x\nqE\n\\qE\nz\n", "\nx\nqE\n", "\nx\n")]
    [InlineData(@"$'E\C-a'", "E\u0001\nE\\C-a\nz\n", "\nE\u0001\n", "\n")]
    public void AnsiCQuoting_TheDelimiterOfAHereDocumentDependsOnTheDialect(string delimiter, string body, string bashBody, string zshBody)
    {
        Check(ShellDialect.Bash, bashBody);
        Check(ShellDialect.Zsh, zshBody);

        void Check(ShellDialect dialect, string expectedBody)
        {
            // In bash, the body of a here-document announced in a substitution can start after the line that ends it.
            foreach (var text in new[] { $"cat <<{delimiter}\n{body}", $"echo $(cat <<{delimiter}\n{body})", $"echo $(cat <<{delimiter})\n{body}" })
            {
                if (dialect != ShellDialect.Bash && text.Contains(")\n", StringComparison.Ordinal))
                    continue;

                var tree = ShellSyntaxAssert.TextIsFaithful(text, dialect);
                var hereDocument = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PosixHereDocumentSyntax>());
                var redirection = Assert.Single(tree.GetRoot().DescendantNodes().OfType<ShellRedirectionSyntax>());
                Assert.Equal(expectedBody, hereDocument.BodyText);
                Assert.Same(hereDocument, redirection.HereDocument);
                Assert.Same(redirection, hereDocument.Redirection);
            }
        }
    }

    [Theory]
    [InlineData("{evil,x}", true)]
    [InlineData("{1..3}", true)]
    [InlineData("a{b,$c}", true)]
    [InlineData("*.txt", true)]
    [InlineData("a?", true)]
    [InlineData("[ab]", true)]
    [InlineData("@(a|b)", true)]
    [InlineData("~/bin", true)]
    [InlineData("PATH=~/bin", true)]
    [InlineData("PATH=x:~", true)]
    [InlineData("PATH=x:~/bin:y", true)]
    [InlineData("a:~", false)]
    [InlineData("path:~/x", false)]
    [InlineData("host:~/a=b", false)]
    [InlineData("a'='b:~", false)]
    [InlineData("plain", false)]
    [InlineData("{}", false)]
    [InlineData("{a}", false)]
    // A `}` only closes the braces that hold a `,` or a `..`: in `{a},b}`, it is part of the text.
    [InlineData("{a},b}", true)]
    [InlineData("{a}{b,c}", true)]
    [InlineData("x{a,{b}}", true)]
    [InlineData("{a{b,c}", true)]
    [InlineData("{{a},b}", true)]
    [InlineData("{a..zz}", true)]
    [InlineData("{a...}", true)]
    [InlineData("a{b},c{d}", false)]
    [InlineData("{a}..{b}", false)]
    [InlineData("{a..}", false)]
    [InlineData("{a{b},c", false)]
    [InlineData("}a,b{", false)]
    [InlineData("a~", false)]
    [InlineData("'{evil,x}'", false)]
    [InlineData("\"*.txt\"", false)]
    [InlineData("\\{a,b\\}", false)]
    [InlineData("\\~/bin", false)]
    [InlineData("'~'/bin", false)]
    // A bracket expression has at least one member, and a `]` in the first position is one.
    [InlineData("[]", false)]
    [InlineData("[!]", false)]
    [InlineData("[^]", false)]
    [InlineData("a]b[$c", false)]
    [InlineData("'['$a]", false)]
    [InlineData("\\[$a]", false)]
    [InlineData("[$a\\]", false)]
    [InlineData("[$a']'", false)]
    public void HasUnquotedPattern_TellsTheWordsThatTheShellReplaces(string argumentText, bool expected)
    {
        Assert.Equal(expected, FirstArgument(argumentText).HasUnquotedPattern);
    }

    [Theory]
    [InlineData("P=x:~ cmd", true)]
    [InlineData("P=~:x cmd", true)]
    [InlineData("P=x: cmd", false)]
    public void HasUnquotedPattern_SeesTheTildesOfTheValueOfAnAssignment(string text, bool expected)
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand(text, ShellDialect.Bash));

        Assert.Equal(expected, Assert.Single(command.Assignments).Value!.HasUnquotedPattern);
    }

    [Fact]
    public void HasUnquotedPattern_TheTildesOfAnArrayDependOnTheDialect()
    {
        // `a=(x:~); echo $a` shows the home directory in zsh, and the tilde in bash.
        Assert.False(Element(ShellDialect.Bash).HasUnquotedPattern);
        Assert.True(Element(ShellDialect.Zsh).HasUnquotedPattern);

        static ShellWordSyntax Element(ShellDialect dialect)
            => Assert.Single(Assert.Single(ShellSyntaxTree.ParseText("a=(x:~)", dialect).GetRoot().DescendantNodes().OfType<PosixArrayAssignmentSyntax>()).Elements);
    }

    [Fact]
    public void HasUnquotedPattern_IsConservativeForAWordWithoutARole()
    {
        Assert.True(SyntaxFactory.ShellWord(FirstArgument("a:~").Parts).HasUnquotedPattern);
    }

    [Fact]
    public void HasUnquotedPattern_ManyBraces()
    {
        Assert.False(FirstArgument(new string('{', 100_000) + "a").HasUnquotedPattern);
        Assert.True(FirstArgument(new string('{', 100_000) + "a,}").HasUnquotedPattern);
    }

    [Fact]
    public void HasUnquotedPattern_DependsOnTheDialect()
    {
        Assert.False(FirstArgument("{a,b}", ShellDialect.Sh).HasUnquotedPattern);
        Assert.True(FirstArgument("*", ShellDialect.Sh).HasUnquotedPattern);
        Assert.True(FirstArgument("{a,b}", ShellDialect.Zsh).HasUnquotedPattern);
        Assert.True(FirstArgument("{1..}", ShellDialect.Zsh).HasUnquotedPattern);
        Assert.False(FirstArgument("*", ShellDialect.Cmd).HasUnquotedPattern);
        Assert.False(FirstArgument("~/bin", ShellDialect.PowerShellCore).HasUnquotedPattern);

        // The value stays the text of the pattern.
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("{evil,x}", ShellDialect.Bash));
        Assert.Equal("{evil,x}", command.NameValue);
        Assert.True(command.Name!.HasUnquotedPattern);
    }
}
