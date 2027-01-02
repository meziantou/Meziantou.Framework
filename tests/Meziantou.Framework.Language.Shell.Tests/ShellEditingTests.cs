namespace Meziantou.Framework.Language.Shell.Tests;

public sealed class ShellEditingTests
{
    [Fact]
    public void ReplaceNode_SwapsAnArgument()
    {
        var tree = ShellSyntaxTree.ParseText("echo old --flag", ShellDialect.Bash);
        var command = Assert.IsType<ShellCommandSyntax>(tree.GetRoot().Statements.Statements[0]);

        var argument = command.Arguments[0];
        var updated = tree.GetRoot().ReplaceNode(argument, SyntaxFactory.Word("new", ShellDialect.Bash).WithTriviaFrom(argument));

        Assert.Equal("echo new --flag", updated.ToFullString());
    }

    [Fact]
    public void ReplaceNode_ReplacesTheExactInstance_WhenTheTextIsDuplicated()
    {
        var tree = ShellSyntaxTree.ParseText("echo dup dup", ShellDialect.Bash);
        var command = Assert.IsType<ShellCommandSyntax>(tree.GetRoot().Statements.Statements[0]);

        var argument = command.Arguments[1];
        var updated = tree.GetRoot().ReplaceNode(argument, SyntaxFactory.Word("second", ShellDialect.Bash).WithTriviaFrom(argument));

        Assert.Equal("echo dup second", updated.ToFullString());
    }

    [Fact]
    public void ReplaceNode_PreservesSurroundingTriviaAndComments()
    {
        const string Text = "# header\necho   old    # trailing\n";
        var tree = ShellSyntaxTree.ParseText(Text, ShellDialect.Bash);
        var command = Assert.IsType<ShellCommandSyntax>(tree.GetRoot().Statements.Statements[0]);

        var argument = command.Arguments[0];
        var updated = tree.GetRoot().ReplaceNode(argument, SyntaxFactory.Word("new", ShellDialect.Bash).WithTriviaFrom(argument));

        Assert.Equal("# header\necho   new    # trailing\n", updated.ToFullString());
    }

    /// <summary>
    /// An edit rebuilds the tree rather than re-reading the text, so the result belongs to no tree of its own until
    /// one is built from it -- and that is what carries the dialect.
    /// </summary>
    [Fact]
    public void ReplaceNode_ReturnsADetachedRootThatCanBeGivenATreeAgain()
    {
        var tree = ShellSyntaxTree.ParseText("echo $((1+1))", ShellDialect.Zsh);
        var command = Assert.IsType<ShellCommandSyntax>(tree.GetRoot().Statements.Statements[0]);

        var updated = tree.GetRoot().ReplaceNode(command.Arguments[0], SyntaxFactory.Word("done", ShellDialect.Zsh));

        Assert.Null(updated.SyntaxTree);
        Assert.Equal(ShellDialect.Zsh, ShellSyntaxTree.ParseText(updated.ToFullString(), ShellDialect.Zsh).Dialect);
    }

    [Fact]
    public void ReplaceToken_SwapsARedirectionOperator()
    {
        var tree = ShellSyntaxTree.ParseText("echo hi > out.txt", ShellDialect.Bash);
        var redirection = tree.GetRoot().DescendantNodes().OfType<ShellRedirectionSyntax>().Single();

        var updated = tree.GetRoot().ReplaceToken(
            redirection.OperatorToken,
            SyntaxFactory.Token(SyntaxKind.GreaterThanGreaterThanToken, ">>").WithTriviaFrom(redirection.OperatorToken));

        Assert.Equal("echo hi >> out.txt", updated.ToFullString());
    }

    [Fact]
    public void ReplaceTrivia_RewritesAComment()
    {
        var tree = ShellSyntaxTree.ParseText("echo hi # old note\n", ShellDialect.Bash);
        var comment = tree.GetRoot().DescendantComments().Single();

        var updated = tree.GetRoot().ReplaceTrivia(comment, SyntaxFactory.Comment("new note", ShellDialect.Bash));

        Assert.Equal("echo hi # new note\n", updated.ToFullString());
    }

    /// <summary>
    /// Replacing a node from another tree is rejected rather than quietly doing nothing, which is what the old
    /// text-search fallback did when it could not find the node.
    /// </summary>
    [Fact]
    public void ReplaceNode_WithAnUnrelatedNode_IsRejected()
    {
        var tree = ShellSyntaxTree.ParseText("echo hi", ShellDialect.Bash);
        var other = ShellSyntaxTree.ParseText("unrelated text here", ShellDialect.Bash);
        var foreignNode = other.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>().Single();

        Assert.Throws<ArgumentException>(() => tree.GetRoot().ReplaceNode(foreignNode, SyntaxFactory.Word("x", ShellDialect.Bash)));
    }

    [Fact]
    public void WithChanges_AppliesMultipleEditsRightToLeft()
    {
        var tree = ShellSyntaxTree.ParseText("aaa bbb ccc", ShellDialect.Bash);

        var updated = tree.WithChanges(
            new TextChange(new TextSpan(0, 3), "xxx"),
            new TextChange(new TextSpan(8, 3), "zzz"));

        Assert.Equal("xxx bbb zzz", updated.GetText().Text);
    }

    [Fact]
    public void WithChanges_DocumentationExample()
    {
        #region ShellSyntaxTree_WithChanges
        var tree = ShellSyntaxTree.ParseText("ls -l | wc -l", ShellDialect.Bash);
        var updated = tree.WithChanges(new TextChange(new TextSpan(0, 2), "dir"));
        Assert.Equal("dir -l | wc -l", updated.GetText().Text);
        #endregion
    }

    public static TheoryData<string, ShellDialect> IncompleteScripts() => new()
    {
        // Each of these ends in a missing token, so some of the text belongs to a node without belonging to its Span.
        { "for ", ShellDialect.Bash },
        { "| ", ShellDialect.Sh },
        { "&&\n", ShellDialect.Cmd },
        { "while ", ShellDialect.Zsh },
        { "case ", ShellDialect.Bash },
        // These start with a missing token of no width, so the leading trivia sits on the second token.
        { "l l ()", ShellDialect.Zsh },
        { "\n()", ShellDialect.Zsh },
        { "coproc ()", ShellDialect.Zsh },
    };

    [Theory]
    [MemberData(nameof(IncompleteScripts))]
    public void ReplaceNode_WithTheSameNode_ChangesNothing(string text, ShellDialect dialect)
    {
        var tree = ShellSyntaxTree.ParseText(text, dialect);

        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            Assert.Equal(text, tree.GetRoot().ReplaceNode(node, node).ToFullString());
        }
    }

    [Theory]
    [MemberData(nameof(IncompleteScripts))]
    public void ReplaceToken_WithTheSameToken_ChangesNothing(string text, ShellDialect dialect)
    {
        var tree = ShellSyntaxTree.ParseText(text, dialect);

        foreach (var token in tree.GetRoot().DescendantTokens())
        {
            Assert.Equal(text, tree.GetRoot().ReplaceToken(token, token).ToFullString());
        }
    }

    [Theory]
    [MemberData(nameof(IncompleteScripts))]
    public void Rewriter_ThatReplacesNothing_ChangesNothing(string text, ShellDialect dialect)
    {
        var tree = ShellSyntaxTree.ParseText(text, dialect);

        Assert.Same(tree.GetRoot(), new UnchangedRewriter().Visit(tree.GetRoot()));
    }

    [Fact]
    public void ReplaceNode_KeepsTriviaHeldByATrailingMissingToken()
    {
        // The space is the leading trivia of the missing token that ends the statement, so it falls outside the span.
        var tree = ShellSyntaxTree.ParseText("for ", ShellDialect.Bash);
        var statement = Assert.Single(tree.GetRoot().Statements.Statements);

        Assert.True(statement.Span.End <= statement.FullSpan.End);
        Assert.Equal("for ", tree.GetRoot().ReplaceNode(statement, statement).ToFullString());
    }

    [Fact]
    public void ReplaceNode_SeesLeadingTriviaHeldPastAMissingToken()
    {
        // The function definition starts with a missing name of no width, so the space before `(` is on the next token.
        var tree = ShellSyntaxTree.ParseText("l l ()", ShellDialect.Zsh);
        var definition = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PosixFunctionDefinitionSyntax>());

        Assert.True(definition.Span.Start >= definition.FullSpan.Start);
        Assert.Equal("l l ()", tree.GetRoot().ReplaceNode(definition, definition).ToFullString());
    }

    private sealed class UnchangedRewriter : ShellSyntaxRewriter;

    [Fact]
    public void EditedTree_StillRoundTrips()
    {
        var tree = ShellSyntaxTree.ParseText("# c\nls -la | grep x\n", ShellDialect.Bash);
        var updated = tree.WithChanges(new TextChange(new TextSpan(4, 2), "cd"));

        Assert.Equal(updated.GetText().Text, updated.GetRoot().ToFullString());
    }

    [Fact]
    public void WithArguments_SeparatesFactoryWordsFromTheCommandName()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("echo old", ShellDialect.Bash));

        var updated = command.WithArguments([SyntaxFactory.Word("new", ShellDialect.Bash), SyntaxFactory.Word("two", ShellDialect.Bash)]);

        Assert.Equal("echo new two", updated.ToFullString());
    }

    [Fact]
    public void WithArguments_KeepsTheSpacingOfWordsThatBringTheirOwn()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("echo a   b", ShellDialect.Bash));

        // Each parsed word owns the whitespace in front of it, so reordering carries the spacing along and no
        // separator is added on top of it.
        Assert.Equal("echo   b a", command.WithArguments([.. command.Arguments.Reverse()]).ToFullString());
    }

    [Theory]
    [InlineData("echo old > out tail", "bash")]
    [InlineData("A=1 > out echo a b 2>&1", "bash")]
    [InlineData("cat a <<E b\nbody\nE\n", "bash")]
    [InlineData("echo", "bash")]
    [InlineData("dir/s >out /b", "cmd")]
    [InlineData("Get-Item a > out -Force", "pwsh")]
    [InlineData("cmd --% a  ", "pwsh")]
    public void WithArguments_WithTheSameArguments_ReturnsTheSameCommand(string text, string dialect)
    {
        var tree = ShellSyntaxTree.ParseText(text, dialect switch { "cmd" => ShellDialect.Cmd, "pwsh" => ShellDialect.PowerShellCore, _ => ShellDialect.Bash });
        var command = tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>().First();

        Assert.Same(command, command.WithArguments(command.Arguments));
    }

    [Theory]
    // Each argument takes the place of the old one, and the others follow the last one.
    [InlineData("echo old > out tail", "x y", "echo x > out y")]
    [InlineData("echo old > out tail", "x", "echo x > out")]
    [InlineData("echo old > out tail", "x y z", "echo x > out y z")]
    [InlineData("echo old > out tail", "", "echo > out")]
    [InlineData("echo > out old", "x y", "echo > out x y")]
    [InlineData("echo old > out", "x y", "echo x y > out")]
    [InlineData("echo > out", "x", "echo > out x")]
    [InlineData("> out echo old", "x", "> out echo x")]
    [InlineData("cat a <<E b", "x y z", "cat x <<E y z")]
    public void WithArguments_KeepsTheRedirectionsInPlace(string text, string arguments, string expected)
    {
        foreach (var dialect in new[] { ShellDialect.Bash, ShellDialect.PowerShellCore, ShellDialect.Cmd })
        {
            // Only the POSIX shells have here-documents, and allow a redirection in front of the command
            if (dialect != ShellDialect.Bash && (text.Contains('<', StringComparison.Ordinal) || text is ['>', ..]))
                continue;

            var command = ShellSyntaxTree.ParseText(text, dialect).GetRoot().DescendantNodes().OfType<ShellCommandSyntax>().First();
            var words = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(argument => SyntaxFactory.Word(argument, dialect));

            Assert.Equal(expected, command.WithArguments(words).ToFullString());
        }
    }

    /// <summary>
    /// A command holds its elements in a plain list, with nothing between them, so removing one takes only that one.
    /// </summary>
    [Fact]
    public void RemoveNode_FromACommand_TakesOnlyThatElement()
    {
        var tree = ShellSyntaxTree.ParseText("echo a b c", ShellDialect.Bash);
        var command = tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>().First();
        var target = command.Elements[2];

        var updated = tree.GetRoot().RemoveNode(target, SyntaxRemoveOptions.KeepNoTrivia);

        Assert.Equal("echo a c", updated.ToFullString());
    }

    /// <summary>
    /// The bodies of a pipeline's here-documents follow it in one sequence, so each redirection has to find its own.
    /// </summary>
    [Fact]
    public void HereDocument_OfEachRedirectionInAPipeline_IsItsOwnBody()
    {
        var tree = ShellSyntaxTree.ParseText("cat <<A | cat <<B\nbodyA\nA\nbodyB\nB\n", ShellDialect.Bash);
        var redirections = tree.GetRoot().DescendantNodes().OfType<ShellRedirectionSyntax>().ToArray();

        Assert.HasCount(2, redirections);
        Assert.Contains("bodyA", redirections[0].HereDocument!.ToFullString());
        Assert.Contains("bodyB", redirections[1].HereDocument!.ToFullString());

        // The two directions of the link agree.
        foreach (var redirection in redirections)
        {
            Assert.Same(redirection, redirection.HereDocument!.Redirection);
        }
    }

    /// <summary>
    /// Two removals in different slots of the same node both take effect. Registering them one after the other and
    /// keeping only the last would drop one silently.
    /// </summary>
    [Fact]
    public void RemoveNodes_TakesChildrenFromTwoSlotsOfTheSameNode()
    {
        var tree = ShellSyntaxTree.ParseText("if true; then echo a; elif false; then echo b; else echo c; fi", ShellDialect.Bash);
        var conditional = tree.GetRoot().DescendantNodes().OfType<PosixIfStatementSyntax>().Single();

        var updated = tree.GetRoot().RemoveNodes([conditional.ElifClauses[0], conditional.ElseClause!], SyntaxRemoveOptions.KeepNoTrivia);
        var text = updated.ToFullString();

        Assert.DoesNotContain("elif", text);
        Assert.DoesNotContain("else", text);
    }

    /// <summary>The diagnostics of a tree that keeps them in a flat list still reach a language-independent caller.</summary>
    [Fact]
    public void GetDiagnostics_IsReachableThroughTheSharedTreeType()
    {
        SyntaxTree tree = ShellSyntaxTree.ParseText("if true", ShellDialect.Bash);

        Assert.HasCount(((ShellSyntaxTree)tree).GetDiagnostics().Length, tree.GetDiagnostics());
        Assert.NotEmpty(tree.GetDiagnostics());
    }

    /// <summary>
    /// A command added to a pipeline is joined with a pipe, not with the separator a statement list would use.
    /// The separator carries the spacing of the one already there; the spacing of the command itself is the
    /// caller's, the same as it is for a replacement.
    /// </summary>
    [Fact]
    public void AddingToAPipelineKeepsItAPipeline()
    {
        var tree = ShellSyntaxTree.ParseText("a | b", ShellDialect.Bash);
        var pipeline = tree.GetRoot().DescendantNodes().OfType<ShellPipelineSyntax>().Single();

        var added = SyntaxFactory.Command(ShellDialect.Bash, "c");
        Assert.Equal("a | b |c", pipeline.WithCommands(pipeline.Commands.Add(added)).ToFullString());
        Assert.Equal("a | b | c", pipeline.WithCommands(pipeline.Commands.Add(added.WithLeadingTrivia(SyntaxFactory.Space))).ToFullString());
    }

    /// <summary>
    /// A pipeline of one command has no pipe to copy, so the node that owns the slot is what says a pipe goes there.
    /// </summary>
    [Fact]
    public void AddingToAPipelineThatHasNoSeparatorYetStillUsesAPipe()
    {
        var pipeline = SyntaxFactory.Pipeline(SyntaxFactory.Command(ShellDialect.Bash, "a"));

        var updated = pipeline.WithCommands(pipeline.Commands.Add(SyntaxFactory.Command(ShellDialect.Bash, "b")));

        Assert.Equal("a|b", updated.ToFullString());
        Assert.Equal(2, updated.Commands.Count);
        Assert.Equal(SyntaxKind.PipeToken, updated.Commands.GetSeparator(0).Kind());
    }

    /// <summary>
    /// Inserting into a pipeline of one command has no pipe to copy either, so the slot that holds the list is what
    /// says a pipe goes there -- the language-wide separator of a shell is the semicolon, which would end it.
    /// </summary>
    [Fact]
    public void InsertNodesAfter_InAPipelineOfOneCommand_StillUsesAPipe()
    {
        var pipeline = SyntaxFactory.Pipeline(SyntaxFactory.Command(ShellDialect.Bash, "a"));

        var updated = pipeline.InsertNodesAfter(pipeline.Commands[0], [SyntaxFactory.Command(ShellDialect.Bash, "b")]);

        Assert.Equal("a|b", updated.ToFullString());
        Assert.Equal(2, updated.Commands.Count);
        Assert.Equal(SyntaxKind.PipeToken, updated.Commands.GetSeparator(0).Kind());
    }

    /// <summary>A statement list still gets the separator a statement list takes.</summary>
    [Fact]
    public void AddingToAStatementListUsesASemicolon()
    {
        var tree = ShellSyntaxTree.ParseText("a", ShellDialect.Bash);
        var statements = tree.GetRoot().Statements;

        var updated = statements.WithStatements(statements.Statements.Add(SyntaxFactory.Command(ShellDialect.Bash, "b")));

        Assert.Equal(SyntaxKind.SemicolonToken, updated.Statements.GetSeparator(0).Kind());
    }

    /// <summary>
    /// A here-document inside a substitution belongs to the statement list inside it, so it must not be counted
    /// when pairing the bodies of the list outside.
    /// </summary>
    [Fact]
    public void HereDocumentsInsideASubstitutionDoNotShiftTheOnesOutside()
    {
        const string Text = "cat <(cat <<INNER\ninner\nINNER\n) <<OUTER\nouter\nOUTER\n";
        var tree = ShellSyntaxTree.ParseText(Text, ShellDialect.Bash);

        Assert.Equal(Text, tree.GetRoot().ToFullString());

        var redirections = tree.GetRoot().DescendantNodes().OfType<ShellRedirectionSyntax>()
            .Where(redirection => redirection.OperatorToken.Kind() == SyntaxKind.LessThanLessThanToken)
            .ToArray();
        var inner = redirections.Single(redirection => redirection.Target!.Value == "INNER");
        var outer = redirections.Single(redirection => redirection.Target!.Value == "OUTER");

        Assert.Contains("inner", inner.HereDocument!.ToFullString());
        Assert.Contains("outer", outer.HereDocument!.ToFullString());
        Assert.Same(outer, outer.HereDocument!.Redirection);
        Assert.Same(inner, inner.HereDocument!.Redirection);
    }

    /// <summary>
    /// A slot added after version 3.0.0 keeps the signatures of that version working, and calling one of them keeps
    /// what the added slot holds rather than dropping it.
    /// </summary>
    [Fact]
    public void UpdateWithTheSignatureOfVersion3_KeepsTheSlotsAddedSince()
    {
        var caseStatement = ShellSyntaxTree.ParseText("case $x; in a) ;; esac", ShellDialect.Zsh).GetRoot().DescendantNodes().OfType<PosixCaseStatementSyntax>().Single();
        var updatedCase = caseStatement.Update(caseStatement.CaseKeyword, caseStatement.Subject, caseStatement.InKeyword, caseStatement.Clauses, caseStatement.EsacKeyword);
        Assert.Same(caseStatement, updatedCase);

        var block = ShellSyntaxTree.ParseText("(echo a) > out\r\n", ShellDialect.Cmd).GetRoot().DescendantNodes().OfType<CmdParenthesizedBlockSyntax>().Single();
        var updatedBlock = block.Update(block.OpenParenToken, block.Statements, block.CloseParenToken);
        Assert.Same(block, updatedBlock);

        var forStatement = ShellSyntaxTree.ParseText("for k v in a b; do :; done", ShellDialect.Zsh).GetRoot().DescendantNodes().OfType<PosixForStatementSyntax>().Single();
        var updatedFor = forStatement.Update(forStatement.Keyword, forStatement.VariableToken, forStatement.InKeyword, forStatement.Items, forStatement.ListTerminatorToken, forStatement.DoKeyword, forStatement.Body, forStatement.DoneKeyword);
        Assert.Same(forStatement, updatedFor);

        var built = SyntaxFactory.CmdSetStatement(SyntaxFactory.Token(SyntaxKind.KeywordToken, "set"), default, SyntaxFactory.Token(SyntaxKind.VariableNameToken, "x"), SyntaxFactory.Token(SyntaxKind.EqualsToken, "="), null);
        Assert.Empty(built.Redirections);
    }

    /// <summary>
    /// The separators of a statement list do not all mean the same, so the one written for a new statement only separates.
    /// </summary>
    [Theory]
    [InlineData("a & b", 1, "a & b;c")]
    [InlineData("a & b", 0, "a &c; b")]
    [InlineData("a &", 0, "a &c;")]
    [InlineData("a; b", 1, "a; b;c")]
    [InlineData("a\nb", 0, "a;c\nb")]
    [InlineData("a\nb\n", 1, "a\nb;c\n")]
    [InlineData("a # comment\nb", 0, "a;c # comment\nb")]
    [InlineData("cat <<E\nx\nE\n", 1, "cat <<E\nx\nE\nc")]
    [InlineData("cat <<E\nx\nE", 1, "cat <<E\nx\nE\nc")]
    [InlineData("a\\\n", 0, "a\\\n;c")]
    [InlineData("cat <<E\nx\nE\nb", 1, "cat <<E\nx\nE\nc;b")]
    [InlineData("cat <<E\nx\nE\n", 0, "cat <<E;c\nx\nE\n")]
    public void InsertingAPosixStatementSeparatesItOnly(string text, int index, string expected)
        => AssertInsertAfter(text, index, expected, ShellDialect.Bash);

    [Theory]
    [InlineData("a & b", 1, "a & b &c")]
    [InlineData("a\r\nb", 1, "a\r\nb&c")]
    [InlineData("a\r\nb", 0, "a&c\r\nb")]
    [InlineData(":label", 0, ":label\r\nc")]
    [InlineData("echo \"a", 0, "echo \"a\r\nc")]
    [InlineData("echo \"a\"", 0, "echo \"a\"&c")]
    [InlineData("echo \"%\"%", 0, "echo \"%\"%\r\nc")]
    [InlineData("echo \"%1%\"%", 0, "echo \"%1%\"%\r\nc")]
    [InlineData("echo \"%a%\" \"%b%\"", 0, "echo \"%a%\" \"%b%\"&c")]
    [InlineData("\"%~dp0x\" \"%1\" %*", 0, "\"%~dp0x\" \"%1\" %*&c")]
    [InlineData("\"%~$PATH:1\" \"%1\"", 0, "\"%~$PATH:1\" \"%1\"&c")]
    [InlineData("echo %~$PATH:1 %\"%\"", 0, "echo %~$PATH:1 %\"%\"\r\nc")]
    [InlineData("set a=%~$PATH:1 %\"%\"", 0, "set a=%~$PATH:1 %\"%\"\r\nc")]
    [InlineData("set a=%~ x%\"b%\"", 0, "set a=%~ x%\"b%\"\r\nc")]
    [InlineData("echo ^\"a\"", 0, "echo ^\"a\"\r\nc")]
    [InlineData("echo ^\"a", 0, "echo ^\"a&c")]
    [InlineData("echo \"a^\"", 0, "echo \"a^\"&c")]
    [InlineData("echo a^\r\n\"a\"", 0, "echo a^\r\n\"a\"\r\nc")]
    [InlineData("echo \"a\"^\r\nb", 0, "echo \"a\"^\r\nb&c")]
    [InlineData("a\r", 0, "a\r&c")]
    [InlineData("goto x<", 0, "goto x<\r\nc")]
    [InlineData("a | @:label", 0, "a | @:label\r\nc")]
    [InlineData("a && if exist x (b)", 0, "a && if exist x (b)\r\nc")]
    [InlineData("(if exist x (b))", 0, "(if exist x (b))&c")]
    [InlineData("if exist x (a)", 0, "if exist x (a)\r\nc")]
    [InlineData("for %%i in (1 2) do (a)", 0, "for %%i in (1 2) do (a)\r\nc")]
    [InlineData("if exist x a &\r\nb", 0, "if exist x a &\r\nc &\r\nb")]
    [InlineData("a|@@%\r\nb", 0, "a|@@&c&%\r\nb")]
    [InlineData("@ %\r\nb", 0, "@&c& %\r\nb")]
    [InlineData("a|@@\r%\r\nb", 0, "a|@@&c&\r%\r\nb")]
    [InlineData("a | rem", 0, "a | rem\r\nc")]
    [InlineData("a|rem\nb", 0, "a|rem\r\nc\nb")]
    [InlineData("a | REM x", 0, "a | REM x\r\nc")]
    [InlineData("a | r^em", 0, "a | r^em\r\nc")]
    [InlineData("a | @rem", 0, "a | @rem\r\nc")]
    [InlineData("a || rem x", 0, "a || rem x\r\nc")]
    [InlineData("a && b | rem", 0, "a && b | rem\r\nc")]
    [InlineData(">out rem", 0, ">out rem\r\nc")]
    [InlineData("a & b | rem\r\nd", 1, "a & b | rem\r\nc\r\nd")]
    [InlineData("a | rem\r\nb", 1, "a | rem\r\nb&c")]
    [InlineData("a | (rem\r\nb)", 0, "a | (rem\r\nb)&c")]
    [InlineData("a | \"rem\"", 0, "a | \"rem\"&c")]
    [InlineData("a | remove", 0, "a | remove&c")]
    [InlineData("echo rem", 0, "echo rem&c")]
    public void InsertingACmdStatementUsesAnAmpersandOrALine(string text, int index, string expected)
        => AssertInsertAfter(text, index, expected, ShellDialect.Cmd);

    [Theory]
    [InlineData("a; b", 1, "a; b;c")]
    [InlineData("\"a\"# comment\nb", 0, "\"a\";c;# comment\nb")]
    [InlineData("]`\r\n\r\nb", 0, "];c;`\r\n\r\nb")]
    [InlineData("a --% b", 0, "a --% b\nc")]
    [InlineData("a --% b\nd", 0, "a --% b\nc\nd")]
    [InlineData("a --% b  ", 0, "a --% b  \nc")]
    [InlineData("a --% b  \nd", 0, "a --% b  \nc\nd")]
    public void InsertingAPowerShellStatementSeparatesItOnly(string text, int index, string expected)
        => AssertInsertAfter(text, index, expected, ShellDialect.PowerShell);

    [Theory]
    [InlineData("if exist x a & ", "if exist x a &\r\nc & ")]
    [InlineData("for %%i in (1 2) do a &", "for %%i in (1 2) do a &\r\nc &")]
    [InlineData("a &", "a &c &")]
    public void InsertingAfterACmdStatementThatEndsWithAnAmpersandKeepsTheNewOneOutOfIt(string text, string expected)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.Cmd);
        var statement = Assert.Single(tree.GetRoot().Statements.Statements);

        var updated = tree.GetRoot().InsertNodesAfter(statement, [SyntaxFactory.Command(ShellDialect.Cmd, "c")]).ToFullString();

        Assert.Equal(expected, updated);
        Assert.Equal(2, ShellSyntaxTree.ParseText(updated, ShellDialect.Cmd).GetRoot().Statements.Statements.Count);
    }

    [Theory]
    [InlineData("a & b", 0, "a &rem x\r\n b")]
    [InlineData("a\r\nb", 0, "a&rem x\r\nb")]
    [InlineData("a\r\nb", 1, "a\r\nb&rem x")]
    [InlineData("a | rem\r\nb", 0, "a | rem\r\nrem x\r\nb")]
    public void InsertingACmdRemDoesNotHideTheNextStatement(string text, int index, string expected)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.Cmd);
        var statements = tree.GetRoot().Statements.Statements;

        var updated = tree.GetRoot().InsertNodesAfter(statements[index], [SyntaxFactory.Command(ShellDialect.Cmd, "rem", "x")]).ToFullString();

        Assert.Equal(expected, updated);
        Assert.Equal(
            statements.Select(statement => statement.ToString()),
            ShellSyntaxTree.ParseText(updated, ShellDialect.Cmd).GetRoot().Statements.Statements.Select(statement => statement.ToString()));
    }

    [Fact]
    public void InsertingBeforeAStatementWritesALineAfterACmdRem()
    {
        var tree = ShellSyntaxTree.ParseText("a & b", ShellDialect.Cmd);
        var statements = tree.GetRoot().Statements.Statements;

        Assert.Equal("a &rem x\r\n b", tree.GetRoot().InsertNodesBefore(statements[1], [SyntaxFactory.Command(ShellDialect.Cmd, "rem", "x")]).ToFullString());
    }

    [Fact]
    public void InsertingBeforeAnEmptyZshStatementDoesNotWriteACaseTerminator()
    {
        var tree = ShellSyntaxTree.ParseText("a&;", ShellDialect.Zsh);

        var updated = tree.GetRoot().InsertNodesAfter(tree.GetRoot().Statements.Statements[0], [SyntaxFactory.Command(ShellDialect.Zsh, "c")]).ToFullString();

        Assert.Equal("a&c; ;", updated);
        Assert.Empty(ShellSyntaxTree.ParseText(updated, ShellDialect.Zsh).GetDiagnostics());
    }

    [Fact]
    public void InsertingAfterAPosixCommandNamedRemUsesASemicolon()
        => AssertInsertAfter("a | rem", 0, "a | rem;c", ShellDialect.Bash);

    [Fact]
    public void AddingToADetachedStatementListDoesNotCopyAnAmpersand()
    {
        var statements = ShellSyntaxTree.ParseText("a & b", ShellDialect.Bash).GetRoot().Statements.Statements;
        var detached = new SeparatedSyntaxList<ShellStatementSyntax>(new SyntaxNodeOrTokenList(statements.GetWithSeparators()));

        Assert.Equal("a & b\nc", detached.Add(SyntaxFactory.Command(ShellDialect.Bash, "c")).ToFullString());
    }

    private static void AssertInsertAfter(string text, int index, string expected, ShellDialect dialect)
    {
        var tree = ShellSyntaxTree.ParseText(text, dialect);
        var statements = tree.GetRoot().Statements.Statements;
        var added = SyntaxFactory.Command(dialect, "c");

        var updated = tree.GetRoot().InsertNodesAfter(statements[index], [added]).ToFullString();

        Assert.Equal(expected, updated);
        Assert.Equal(expected.TrimEnd(';'), statements.Insert(index + 1, added).ToFullString() + tree.GetRoot().EndOfFileToken.ToFullString());
        Assert.Equal(statements.Count + 1, ShellSyntaxTree.ParseText(updated, dialect).GetRoot().Statements.Statements.Count);
    }

    [Fact]
    public void Rewriter_NullRemovesAStatementWithItsSeparator()
    {
        var tree = ShellSyntaxTree.ParseText("a; evil b; c -x d | evil", ShellDialect.Bash);

        Assert.Equal("a; c -x d", new CommandRemover("evil").Visit(tree.GetRoot())?.ToFullString());
    }

    [Fact]
    public void Rewriter_ThrowsRatherThanOverflowingTheStack()
    {
        var root = ShellSyntaxTree.ParseText("echo $((1" + string.Concat(Enumerable.Repeat("+1", 20_000)) + "))", ShellDialect.Bash).GetRoot();
        Exception? exception = null;

        var thread = new Thread(() => exception = Record.Exception(() => new CommandRemover("evil").Visit(root)), maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.IsType<InsufficientExecutionStackException>(exception);
    }

    private sealed class CommandRemover(string name) : ShellSyntaxRewriter
    {
        public override SyntaxNode? VisitCommand(ShellCommandSyntax node) => node.NameValue == name ? null : base.VisitCommand(node);
    }
}
