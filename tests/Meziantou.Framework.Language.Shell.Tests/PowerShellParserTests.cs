using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Language.Shell.Tests;

public sealed class PowerShellParserTests
{
    private static readonly ShellDialect[] Dialects = [ShellDialect.PowerShell, ShellDialect.PowerShellCore];

    public static TheoryData<string> Samples =>
    [
        "",
        "\n",
        "Get-ChildItem",
        "Get-ChildItem -Path C:\\temp -Recurse",
        "Get-Process | Where-Object { $_.CPU -gt 10 } | Select-Object Name",
        "$x = 1",
        "$x += 1",
        "$x = 'literal'",
        "$x = \"expandable $y\"",
        "$x = \"nested $($a.B) tail\"",
        "$x = @(1, 2, 3)",
        "$x = @{ a = 1; b = 'two' }",
        "$x = 1, 2, 3",
        "$x = 1..10",
        "$x = $a -eq $b",
        "$x = $a -and $b -or $c",
        "$x = -not $a",
        "$x = !$a",
        "$x = [int]'42'",
        "$x = [System.IO.Path]::GetFileName($p)",
        "$x = $obj.Property.Nested",
        "$x = $obj.Method(1, 'two')",
        "$x = $list[0]",
        "$x = $list[0..2]",
        "$i++",
        "--$i",
        "$env:PATH",
        "${weird name}",
        "$script:value = 3",
        "if ($a) { 'yes' }",
        "if ($a) { 'yes' } elseif ($b) { 'maybe' } else { 'no' }",
        "if ($a)\n{\n  'yes'\n}\nelse\n{\n  'no'\n}\n",
        "while ($true) { break }",
        "do { $i++ } while ($i -lt 10)",
        "do { $i++ } until ($i -ge 10)",
        "for ($i = 0; $i -lt 10; $i++) { $i }",
        "for (;;) { break }",
        "foreach ($item in $items) { $item }",
        "switch ($x) { 1 { 'one' } default { 'other' } }",
        "switch -Regex ($x) { '^a' { 'a' } }",
        "try { risky } catch { 'failed' }",
        "try { risky } catch [System.IO.IOException] { 'io' } catch { 'other' } finally { 'done' }",
        "trap { 'trapped' }",
        "trap [Exception] { continue }",
        "function Get-Thing { 'thing' }",
        "function Get-Thing($a, $b) { $a + $b }",
        "filter Select-Even { if ($_ % 2 -eq 0) { $_ } }",
        "param($Name, $Age)",
        "param([string]$Name = 'x', [int]$Age)",
        "[CmdletBinding()]\nparam([Parameter(Mandatory)][string]$Name)\n",
        "class Widget { }",
        "class Widget : Base { }",
        "enum Color { Red; Green }",
        "begin { 'b' }",
        "process { 'p' }",
        "end { 'e' }",
        "dynamicparam { 'd' }",
        "data Strings { 'x' }",
        "using namespace System.IO",
        "return",
        "return $x",
        "throw 'boom'",
        "exit 1",
        "break",
        "continue",
        ":outer while ($true) { break outer }",
        "$block = { param($a) $a * 2 }",
        "& $command arg",
        "Write-Host 'hi' > out.txt",
        "Write-Host 'hi' 2>&1",
        "# a comment\nGet-Date # trailing\n",
        "<# block\n   comment #>\nGet-Date\n",
        "Get-Date `\n  -Format o",
        "@\"\nhere string $x\n\"@",
        "@'\nverbatim here\n'@",
        "'unterminated",
        "\"unterminated",
        "if ($a) {",
        "function",
        "@{",
        "@(",
        "$",
        "[",
        "}",
        ")",
        ";;",
        // Shapes taken from scripts shipped with Windows and with the modules installed alongside it.
        "foreach ($d in Get-ChildItem -Path $p -Directory) { $d }",
        "foreach ($d in Get-ChildItem | Sort-Object) { $d }",
        "for ($i = 0; Test-Path $p; $i++) { $i }",
        "return $x | Where-Object { $_ }",
        "return Get-Item -Path x",
        "throw New-Object System.Exception",
        "$count ++",
        "$x = ,1",
        "$x = @{ $parameter.Name = $parameter.Value }",
        "$x = @{ Names = $items | Sort-Object }",
        "$x = @{ ids = $a, $b, $c }",
        "$x = $xml.results.'test-case'",
        "$x = $info.$script:Version",
        "$x = [int]!$global:?",
        "[Type, Assembly]$x = $y",
        "$x = @\"\nouter $(if ($true)\n{\n@\"\ninner\n\"@\n})\n\"@\n",
    ];

    public static TheoryData<string> CoreOnlySamples =>
    [
        "$x = $a ? 'yes' : 'no'",
        "$x = $a ?? 'fallback'",
        "$x ??= 'fallback'",
        "build && test",
        "build || fallback",
        "clean { 'cleanup' }",
    ];

    [Theory]
    [MemberData(nameof(Samples))]
    public void ParseText_RoundTripsExactly(string text)
    {
        foreach (var dialect in Dialects)
        {
            Assert.Equal(text, ShellSyntaxTree.ParseText(text, dialect).GetRoot().ToFullString());
        }
    }

    [Theory]
    [MemberData(nameof(CoreOnlySamples))]
    public void ParseText_RoundTripsCoreOnlySyntaxInBothDialects(string text)
    {
        foreach (var dialect in Dialects)
        {
            Assert.Equal(text, ShellSyntaxTree.ParseText(text, dialect).GetRoot().ToFullString());
        }
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void ParseText_NeverThrows(string text)
    {
        foreach (var dialect in Dialects)
        {
            Assert.Null(Record.Exception(() => ShellSyntaxTree.ParseText(text, dialect)));
        }
    }

    [Fact]
    public void Command_ExposesNameAndArguments()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("Get-ChildItem -Path C:\\temp -Recurse", ShellDialect.PowerShellCore));

        Assert.Equal("Get-ChildItem", command.NameValue);
        Assert.HasCount(3, command.Arguments);
        Assert.Equal("-Path", command.Arguments[0].Value);
    }

    [Fact]
    public void Pipeline_IsBuiltFromCommands()
    {
        var pipeline = Assert.IsType<ShellPipelineSyntax>(ShellSyntaxTree.ParseCommand("Get-Process | Where-Object { $_ } | Select-Object Name", ShellDialect.PowerShellCore));

        Assert.Equal(3, pipeline.Commands.Count);
    }

    [Fact]
    public void Assignment_IsAnExpressionStatement()
    {
        var statement = Assert.IsType<PowerShellExpressionStatementSyntax>(ShellSyntaxTree.ParseCommand("$x = 1 + 2", ShellDialect.PowerShellCore));
        var assignment = Assert.IsType<PowerShellAssignmentExpressionSyntax>(statement.Expression);

        Assert.Equal("x", Assert.IsType<PowerShellVariableExpressionSyntax>(assignment.Target).Name);
        Assert.Equal("=", assignment.OperatorToken.Text);
        Assert.IsType<PowerShellBinaryExpressionSyntax>(assignment.Value);
    }

    [Fact]
    public void Variable_ExposesScopeQualifiedName()
    {
        var tree = ShellSyntaxTree.ParseText("$env:PATH", ShellDialect.PowerShellCore);
        var variable = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>());

        Assert.Equal("env:PATH", variable.Name);
        Assert.False(variable.IsSplatted);
    }

    [Fact]
    public void SplattedVariable_IsDetected()
    {
        var tree = ShellSyntaxTree.ParseText("Get-Thing @params", ShellDialect.PowerShellCore);
        var variable = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>());

        Assert.True(variable.IsSplatted);
    }

    [Fact]
    public void ExpandableString_KeepsEmbeddedExpansions()
    {
        var tree = ShellSyntaxTree.ParseText("$m = \"name is $($user.Name) ok\"", ShellDialect.PowerShellCore);
        var text = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellExpandableStringSyntax>());

        Assert.Contains(text.Parts, part => part is PowerShellSubExpressionSyntax);
        Assert.Equal(SyntaxKind.PowerShellExpandableString, text.Kind());
    }

    [Fact]
    public void VerbatimString_ResolvesDoubledQuotes()
    {
        var tree = ShellSyntaxTree.ParseText("$m = 'it''s'", ShellDialect.PowerShellCore);
        var literal = tree.GetRoot().DescendantNodes().OfType<PowerShellLiteralExpressionSyntax>()
            .Single(node => node.Kind() == SyntaxKind.PowerShellStringLiteral);

        Assert.Equal("it's", literal.Value);
    }

    [Fact]
    public void HashLiteral_ExposesEntries()
    {
        var tree = ShellSyntaxTree.ParseText("$h = @{ a = 1; b = 'two' }", ShellDialect.PowerShellCore);
        var hash = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellHashLiteralSyntax>());

        Assert.Equal(2, hash.Entries.Count);
    }

    [Fact]
    public void TypeLiteralAndCast_AreDistinguished()
    {
        var castTree = ShellSyntaxTree.ParseText("$x = [int]'42'", ShellDialect.PowerShellCore);
        var cast = Assert.Single(castTree.GetRoot().DescendantNodes().OfType<PowerShellCastExpressionSyntax>());
        Assert.Equal("int", cast.Type.Name);

        var staticTree = ShellSyntaxTree.ParseText("[System.IO.Path]::GetFileName($p)", ShellDialect.PowerShellCore);
        var access = Assert.Single(staticTree.GetRoot().DescendantNodes().OfType<PowerShellMemberAccessExpressionSyntax>());
        Assert.True(access.IsStatic);
        Assert.Equal("GetFileName", access.MemberNameToken.Text);
    }

    [Fact]
    public void IfStatement_ExposesClauses()
    {
        var statement = Assert.IsType<PowerShellIfStatementSyntax>(
            ShellSyntaxTree.ParseCommand("if ($a) { 1 } elseif ($b) { 2 } else { 3 }", ShellDialect.PowerShellCore));

        Assert.Single(statement.ElseIfClauses);
        Assert.NotNull(statement.ElseClause);
    }

    [Fact]
    public void DoStatement_DistinguishesWhileFromUntil()
    {
        Assert.False(Assert.IsType<PowerShellDoStatementSyntax>(ShellSyntaxTree.ParseCommand("do { $i } while ($c)", ShellDialect.PowerShellCore)).IsUntil);
        Assert.True(Assert.IsType<PowerShellDoStatementSyntax>(ShellSyntaxTree.ParseCommand("do { $i } until ($c)", ShellDialect.PowerShellCore)).IsUntil);
    }

    [Fact]
    public void TryStatement_ExposesTypedCatches()
    {
        var statement = Assert.IsType<PowerShellTryStatementSyntax>(
            ShellSyntaxTree.ParseCommand("try { a } catch [System.IO.IOException], [ArgumentException] { b } finally { c }", ShellDialect.PowerShellCore));

        var catchClause = Assert.Single(statement.CatchClauses);
        Assert.Equal(2, catchClause.TypeFilters.Count);
        Assert.Equal("System.IO.IOException", catchClause.TypeFilters[0].Name);
        Assert.NotNull(statement.FinallyClause);
    }

    [Fact]
    public void FunctionDefinition_ExposesNameAndInlineParameters()
    {
        var definition = Assert.IsType<PowerShellFunctionDefinitionSyntax>(
            ShellSyntaxTree.ParseCommand("function Add-Two($a, $b) { $a + $b }", ShellDialect.PowerShellCore));

        Assert.Equal("Add-Two", definition.Name);
        Assert.Equal(2, definition.Parameters.Count);
        Assert.False(definition.IsFilter);
    }

    [Fact]
    public void Filter_IsDistinguishedFromFunction()
    {
        var definition = Assert.IsType<PowerShellFunctionDefinitionSyntax>(
            ShellSyntaxTree.ParseCommand("filter Only-Even { $_ }", ShellDialect.PowerShellCore));

        Assert.True(definition.IsFilter);
    }

    [Fact]
    public void ParamBlock_ExposesAttributesAndDefaults()
    {
        var statement = Assert.IsType<PowerShellParamBlockSyntax>(
            ShellSyntaxTree.ParseCommand("param([Parameter(Mandatory)][string]$Name = 'x', [int]$Age)", ShellDialect.PowerShellCore));

        Assert.Equal(2, statement.Parameters.Count);
        Assert.Equal(2, statement.Parameters[0].Attributes.Count);
        Assert.False(statement.Parameters[0].Attributes[0].IsTypeConstraint);
        Assert.True(statement.Parameters[0].Attributes[1].IsTypeConstraint);
        Assert.NotNull(statement.Parameters[0].DefaultValue);
    }

    [Fact]
    public void TypeDefinition_DistinguishesClassFromEnum()
    {
        Assert.Equal(SyntaxKind.PowerShellClassDefinition, ShellSyntaxTree.ParseCommand("class A { }", ShellDialect.PowerShellCore).Kind());
        Assert.Equal(SyntaxKind.PowerShellEnumDefinition, ShellSyntaxTree.ParseCommand("enum A { }", ShellDialect.PowerShellCore).Kind());

        var definition = Assert.IsType<PowerShellTypeDefinitionSyntax>(ShellSyntaxTree.ParseCommand("class Widget : Base { }", ShellDialect.PowerShellCore));
        Assert.Equal("Widget", definition.Name);
        Assert.Single(definition.BaseTypes);
    }

    [Fact]
    public void LabeledStatement_ExposesItsLabel()
    {
        var statement = Assert.IsType<PowerShellLabeledStatementSyntax>(
            ShellSyntaxTree.ParseCommand(":outer while ($true) { break }", ShellDialect.PowerShellCore));

        Assert.Equal("outer", statement.Label);
        Assert.IsType<PowerShellWhileStatementSyntax>(statement.Statement);
    }

    [Fact]
    public void TernaryAndNullCoalescing_AreCoreOnly()
    {
        var core = ShellSyntaxTree.ParseText("$x = $a ? 1 : 2", ShellDialect.PowerShellCore);
        Assert.Single(core.GetRoot().DescendantNodes().OfType<PowerShellTernaryExpressionSyntax>());

        var windows = ShellSyntaxTree.ParseText("$x = $a ? 1 : 2", ShellDialect.PowerShell);
        Assert.Empty(windows.GetRoot().DescendantNodes().OfType<PowerShellTernaryExpressionSyntax>());
    }

    [Fact]
    public void PipelineChainOperators_AreCoreOnly()
    {
        Assert.IsType<ShellCommandListSyntax>(ShellSyntaxTree.ParseCommand("build && test", ShellDialect.PowerShellCore));
        Assert.IsNotType<ShellCommandListSyntax>(ShellSyntaxTree.ParseCommand("build && test", ShellDialect.PowerShell));
    }

    [Fact]
    public void CleanBlock_IsCoreOnly()
    {
        Assert.IsType<PowerShellNamedBlockSyntax>(ShellSyntaxTree.ParseCommand("clean { 'x' }", ShellDialect.PowerShellCore));
        Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("clean { 'x' }", ShellDialect.PowerShell));
    }

    [Fact]
    public void Comments_AreTrivia()
    {
        var tree = ShellSyntaxTree.ParseText("# line\n<# block #>\nGet-Date\n", ShellDialect.PowerShellCore);

        var comments = tree.GetRoot().DescendantTrivia()
            .Where(trivia => trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia)
            .ToArray();

        Assert.HasCount(2, comments);
        Assert.Equal("# line", comments[0].ToString());
        Assert.Equal("<# block #>", comments[1].ToString());
    }

    [Fact]
    public void HereStrings_KeepTheirBodyVerbatim()
    {
        var tree = ShellSyntaxTree.ParseText("$a = @\"\nline $x\n\"@\n", ShellDialect.PowerShellCore);
        var hereString = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellExpandableStringSyntax>());

        Assert.Equal(SyntaxKind.PowerShellHereString, hereString.Kind());
        Assert.Equal("@\"", hereString.OpenToken.Text);
        Assert.Equal("\"@", hereString.CloseToken.Text);
    }

    [Fact]
    public void ScriptBlockArgument_IsAnEmbeddedExpression()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("Where-Object { $_.Name }", ShellDialect.PowerShellCore));
        var argument = Assert.Single(command.Arguments);

        var embedded = Assert.IsType<ShellEmbeddedExpressionSyntax>(Assert.Single(argument.Parts));
        Assert.IsType<PowerShellScriptBlockSyntax>(embedded.Expression);
    }

    [Fact]
    public void MalformedInput_ProducesDiagnosticsWithoutThrowing()
    {
        var tree = ShellSyntaxTree.ParseText("if ($a) {", ShellDialect.PowerShellCore);

        Assert.NotEmpty(tree.GetDiagnostics());
        Assert.Equal("if ($a) {", tree.GetRoot().ToFullString());
    }

    // Every input below was run through `[System.Management.Automation.Language.Parser]::ParseInput` on pwsh 7 and
    // reported no error, so a diagnostic here would be a false positive.

    [Theory]
    // Loop clauses accept a command or a pipeline where an expression would also fit.
    [InlineData("foreach ($d in Get-ChildItem -Path $p -Directory) { $d }")]
    [InlineData("foreach ($d in Get-ChildItem | Sort-Object) { $d }")]
    [InlineData("foreach ($d in (Get-ChildItem)) { $d }")]
    [InlineData("for ($i = 0; Test-Path $p; $i++) { $i }")]
    [InlineData("while (Test-Path $p) { break }")]
    // `return`, `throw`, and `exit` take a whole pipeline.
    [InlineData("return $x | Where-Object { $_ }")]
    [InlineData("return Get-Item -Path x")]
    [InlineData("throw New-Object System.Exception")]
    [InlineData("exit $LASTEXITCODE")]
    // Increment and decrement may be separated from their operand by spaces.
    [InlineData("$count ++")]
    [InlineData("$count --")]
    [InlineData("$a.b ++")]
    [InlineData("$a[0] ++")]
    // Null-conditional access, added in PowerShell 7.
    [InlineData("$x = $y?.z")]
    [InlineData("$x = $y?.z()")]
    [InlineData("$x = $y?[0]")]
    // Attributes carrying arguments in front of an assignment.
    [InlineData("[ValidateNotNull()]$x = 1")]
    [InlineData("[ValidateRange(1, 5)][int]$x = 1")]
    [InlineData("[Parameter()][string]$x = 'a'")]
    [InlineData("[ValidateSet('a', 'b')][string]$x = 'a'")]
    // Assembly-qualified type names keep the comma that separates type from assembly.
    [InlineData("[Some.Name.Space.Type, Some.Assembly]$x = $y")]
    [InlineData("function f { param([Some.Type, Some.Assembly]$x) }")]
    // Hash literals take expression keys, array values, and pipeline values.
    [InlineData("$x = @{ $parameter.Name = $parameter.Value }")]
    [InlineData("$x = @{ $global:state.Id = $global:state }")]
    [InlineData("$x = @{ Names = $items | Sort-Object }")]
    [InlineData("$x = @{ ids = $a, $b, $c }")]
    [InlineData("$x = @{ a = 1; b = 2 }")]
    // Member names may be quoted or given by a scoped variable.
    [InlineData("$x = $xml.results.'test-case'")]
    [InlineData("$x = $xml.results.\"test-case\"")]
    [InlineData("$x = $info.$script:Version")]
    [InlineData("$x = $info.$name")]
    // Automatic variables keep their scope prefix.
    [InlineData("$x = [int]!$global:?")]
    // The unary comma builds a one-element array.
    [InlineData("$x = ,1")]
    [InlineData(",1")]
    [InlineData("$x = ,$y")]
    // Switch clauses and hash entries may be separated by `;`, also at the start of a line.
    [InlineData("switch ($x) { 'a' { 1 } ; 'b' { 2 } }")]
    [InlineData("switch ($x) { 'a' { };; }")]
    [InlineData("switch ($x) { [int] { 1 } }")]
    [InlineData("$h = @{ a = 1\n; b = 2 }")]
    [InlineData("$h = @{ a = 1 ;; b = 2 }")]
    // Data sections: the block may start on the next line, and -SupportedCommand takes a list of commands.
    [InlineData("data\n{ 'a' }")]
    [InlineData("data x -SupportedCommand a, b { 'a' }")]
    [InlineData("try { } catch [a]\n, [b] { }")]
    // Pipeline chains are allowed wherever a pipeline is.
    [InlineData("foreach ($a in a && b) { }")]
    [InlineData("@{ a = b && c }")]
    [InlineData("return a && b")]
    // The value of an assignment is a statement.
    [InlineData("$x = if ($a) { 1 } else { 2 }")]
    [InlineData("$x = foreach ($i in 1..2) { $i }")]
    [InlineData("$x = switch ($a) { 1 { 2 } }")]
    [InlineData("$x = $y = 1")]
    // Assignment targets PowerShell accepts.
    [InlineData(",$x = 1")]
    [InlineData("$a.b, $c[0] = 1, 2")]
    [InlineData("$x.M() = 1")]
    [InlineData("[ValidateNotNull()][int]$x = 1")]
    [InlineData("$repoRoot == Split-Path x")]
    // Command arguments: arrays across `,` and member access on values.
    [InlineData("Write-Output a , b")]
    [InlineData("Write-Output a,\nb")]
    [InlineData("Write-Host -Path:a,b")]
    [InlineData("Write-Host $a.b.c()")]
    [InlineData("Write-Host (Get-Date).Year")]
    [InlineData("Write-Host $(1).ToString()")]
    [InlineData("Write-Host \"a\".Length")]
    [InlineData("Write-Host $a. b")]
    [InlineData("Get-Item $x ; Get-Date")]
    // Member access forms.
    [InlineData("$x.Where{ $_ }.Count")]
    [InlineData("$Matches.1")]
    [InlineData("$x. y")]
    [InlineData("$x.($name)")]
    [InlineData("$x.$($name)")]
    [InlineData("[int]::(1)")]
    [InlineData("[int]:: MaxValue")]
    [InlineData("$a::b()")]
    [InlineData("{ 1 }.Invoke()")]
    // Casts and numbers.
    [InlineData("$x -is [int] -and $y")]
    [InlineData("$x = [int] -1")]
    [InlineData("$x = [int]!$a")]
    [InlineData("$x = [int] { 1 }")]
    [InlineData("1.")]
    [InlineData("$x = 5.")]
    [InlineData("1kb + 0x10L")]
    // Statements that end with a block need no terminator.
    [InlineData("if ($true) { 1 } 2")]
    [InlineData("function f { } f")]
    [InlineData("param($a) Get-Date")]
    // Named blocks, and their keywords used as commands outside of that position.
    [InlineData("function f { begin { } ; process { } }")]
    [InlineData("function f { [CmdletBinding()] param($a) begin { } end { } }")]
    [InlineData("Get-Date; process { }")]
    // Background jobs, added in PowerShell 7.
    [InlineData("Start-Sleep 1 &")]
    [InlineData("(Start-Sleep 1 &)")]
    [InlineData("a && b &")]
    // Words that look like operators but are commands.
    [InlineData("$ foo")]
    [InlineData("!abc")]
    [InlineData("-abc")]
    [InlineData("+1")]
    [InlineData("$x = $y>out.txt")]
    // Variables.
    [InlineData("\"${a}:\"")]
    [InlineData("${a`}b}")]
    [InlineData("$env::x")]
    [InlineData("$a?b = 1")]
    [InlineData("\"$a?\"")]
    [InlineData("Write-Host $x@")]
    [InlineData("Write-Output a@b")]
    // Attributes may stand on their own line, before a comment, above what they apply to.
    [InlineData("[CmdletBinding()]\n# note\nparam()")]
    [InlineData("([Parameter()]\n$x)")]
    [InlineData("if ($a) { param($b) }")]
    [InlineData("param($a = (,1))")]
    [InlineData("function Print-Usage=() { }")]
    // Separators with whitespace between them.
    [InlineData("@{ a = 1 ;\n; b = 2 }")]
    [InlineData("switch ($x) { 1 {} ; ; 2 {} }")]
    // Class members, which the tree keeps as plain statements.
    [InlineData("class A { M() { } }")]
    [InlineData("class A { A() : base() { } }")]
    [InlineData("class A { hidden [string]$y = 'a'; static [int] N([int]$a) { return $a } }")]
    public void ConstructsAcceptedByPowerShell_ParseWithoutDiagnostics(string text)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.PowerShellCore);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void ForEachOverACommand_KeepsTheCommandAsTheCollection()
    {
        var statement = Assert.IsType<PowerShellForEachStatementSyntax>(
            ShellSyntaxTree.ParseCommand("foreach ($d in Get-ChildItem -Directory) { $d }", ShellDialect.PowerShellCore));

        var command = Assert.IsType<ShellCommandSyntax>(statement.Collection);
        Assert.Equal("Get-ChildItem", command.NameValue);
    }

    [Fact]
    public void ForEachOverAPipeline_KeepsThePipelineAsTheCollection()
    {
        var statement = Assert.IsType<PowerShellForEachStatementSyntax>(
            ShellSyntaxTree.ParseCommand("foreach ($d in Get-ChildItem | Sort-Object) { $d }", ShellDialect.PowerShellCore));

        Assert.HasCount(2, Assert.IsType<ShellPipelineSyntax>(statement.Collection).Commands);
    }

    [Fact]
    public void ForConditionMayBeACommand()
    {
        var statement = Assert.IsType<PowerShellForStatementSyntax>(
            ShellSyntaxTree.ParseCommand("for ($i = 0; Test-Path $p; $i++) { $i }", ShellDialect.PowerShellCore));

        Assert.Equal("Test-Path", Assert.IsType<ShellCommandSyntax>(statement.Condition).NameValue);
        Assert.IsType<PowerShellAssignmentExpressionSyntax>(statement.Initializer);
    }

    [Fact]
    public void ReturnTakesTheWholeCommand()
    {
        var tree = ShellSyntaxTree.ParseText("return Get-Item -Path x", ShellDialect.PowerShellCore);
        var statement = Assert.IsType<PowerShellFlowStatementSyntax>(Assert.Single(tree.GetRoot().Statements.Statements));

        var command = Assert.IsType<ShellCommandSyntax>(statement.Value);
        Assert.Equal("Get-Item", command.NameValue);
        Assert.HasCount(2, command.Arguments);
    }

    [Fact]
    public void ReturnTakesTheWholePipeline()
    {
        var tree = ShellSyntaxTree.ParseText("return $x | Where-Object { $_ }", ShellDialect.PowerShellCore);
        var statement = Assert.IsType<PowerShellFlowStatementSyntax>(Assert.Single(tree.GetRoot().Statements.Statements));

        Assert.HasCount(2, Assert.IsType<ShellPipelineSyntax>(statement.Value).Commands);
    }

    [Fact]
    public void ReturnWithAPlainExpression_KeepsTheExpressionUnwrapped()
    {
        var tree = ShellSyntaxTree.ParseText("return $x", ShellDialect.PowerShellCore);
        var statement = Assert.IsType<PowerShellFlowStatementSyntax>(Assert.Single(tree.GetRoot().Statements.Statements));

        Assert.IsType<PowerShellVariableExpressionSyntax>(statement.Value);
    }

    [Theory]
    [InlineData("break outer")]
    [InlineData("continue outer")]
    public void BreakAndContinueTakeALabelRatherThanACommand(string text)
    {
        var statement = Assert.IsType<PowerShellFlowStatementSyntax>(ShellSyntaxTree.ParseCommand(text, ShellDialect.PowerShellCore));

        Assert.Equal("outer", Assert.IsType<ShellWordSyntax>(statement.Value).Value);
    }

    [Theory]
    [InlineData("$count++")]
    [InlineData("$count ++")]
    [InlineData("$count\t++")]
    public void PostfixIncrement_AllowsWhitespaceBeforeTheOperator(string text)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.PowerShellCore);
        var unary = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellUnaryExpressionSyntax>());

        Assert.Equal(SyntaxKind.PowerShellPostfixUnaryExpression, unary.Kind());
        Assert.Equal("++", unary.PostfixOperatorToken.Text);
        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void IncrementOnTheNextLine_IsNotAPostfixOperator()
    {
        var tree = ShellSyntaxTree.ParseText("$count\n++$other", ShellDialect.PowerShellCore);

        Assert.HasCount(2, tree.GetRoot().Statements.Statements);
    }

    [Theory]
    // A `?` is a variable name character, so pwsh reads `$y?.z` as the member `z` of the variable `y?`; the operator
    // only applies after a braced variable or another expression.
    [InlineData("$x = ${y}?.z", "?.")]
    [InlineData("$x = $y.z?.w", "?.")]
    [InlineData("$x = $y?.z", ".")]
    [InlineData("$x = $y.z", ".")]
    public void NullConditionalMemberAccess_KeepsItsOperatorText(string text, string expectedOperator)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.PowerShellCore);
        var access = tree.GetRoot().DescendantNodes().OfType<PowerShellMemberAccessExpressionSyntax>().First();

        Assert.Equal(expectedOperator, access.OperatorToken.Text);
        Assert.Empty(tree.GetDiagnostics());
    }

    [Theory]
    [InlineData("$x = ${y}?[0]", "?[", "y")]
    [InlineData("$x = $y?[0]", "[", "y?")]
    public void NullConditionalIndex_IsAnIndexExpression(string text, string expectedBracket, string expectedVariable)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.PowerShellCore);
        var index = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellIndexExpressionSyntax>());

        Assert.Equal(expectedBracket, index.OpenBracketToken.Text);
        Assert.Equal(expectedVariable, Assert.IsType<PowerShellVariableExpressionSyntax>(index.Target).Name);
        Assert.Empty(tree.GetDiagnostics());
    }

    [Fact]
    public void NullConditionalIsNotConfusedWithTheTernaryOperator()
    {
        var tree = ShellSyntaxTree.ParseText("$x = $a ? $b.c : $d", ShellDialect.PowerShellCore);

        Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellTernaryExpressionSyntax>());
        Assert.Empty(tree.GetDiagnostics());
    }

    [Fact]
    public void WindowsPowerShellDoesNotHaveNullConditionalAccess()
    {
        // `?.` arrived with PowerShell 7, so in Windows PowerShell the `?` cannot bind to the member access.
        var tree = ShellSyntaxTree.ParseText("$x = ${y}?.z", ShellDialect.PowerShell);

        Assert.Equal("$x = ${y}?.z", tree.GetRoot().ToFullString());
        Assert.DoesNotContain(tree.GetRoot().DescendantNodes().OfType<PowerShellMemberAccessExpressionSyntax>(), access => access.OperatorToken.Text == "?.");
        Assert.NotEmpty(tree.GetDiagnostics());
    }

    [Fact]
    public void AttributeInFrontOfAnExpression_HasItsArguments()
    {
        var tree = ShellSyntaxTree.ParseText("[ValidateRange(1, 5)][int]$x = 1", ShellDialect.PowerShellCore);
        var expression = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellAttributedExpressionSyntax>());

        Assert.Equal("ValidateRange", expression.Attribute.Name);
        Assert.Equal(["1", "5"], expression.Attribute.Arguments.Select(argument => argument.ToString()));
        Assert.Equal("int", Assert.IsType<PowerShellCastExpressionSyntax>(expression.Operand).Type.Name);
        Assert.Empty(tree.GetDiagnostics());
    }

    [Fact]
    public void AssemblyQualifiedTypeName_KeepsItsComma()
    {
        var tree = ShellSyntaxTree.ParseText("[Some.Type, Some.Assembly]$x = $y", ShellDialect.PowerShellCore);
        var type = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellTypeLiteralSyntax>());

        Assert.Equal("Some.Type, Some.Assembly", type.Name);
    }

    [Fact]
    public void TypeNameDoesNotRunPastItsLine()
    {
        // An unterminated bracket must not swallow the rest of the file.
        var tree = ShellSyntaxTree.ParseText("[Some.Type\nGet-Date\n", ShellDialect.PowerShellCore);

        Assert.Equal("[Some.Type\nGet-Date\n", tree.GetRoot().ToFullString());
        Assert.Contains(tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>(), command => command.NameValue == "Get-Date");
    }

    [Fact]
    public void HashEntry_AcceptsAnExpressionKey()
    {
        var tree = ShellSyntaxTree.ParseText("$x = @{ $parameter.Name = $parameter.Value }", ShellDialect.PowerShellCore);
        var entry = Assert.Single(Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellHashLiteralSyntax>()).Entries);

        Assert.IsType<PowerShellMemberAccessExpressionSyntax>(entry.Key);
        Assert.IsType<PowerShellMemberAccessExpressionSyntax>(entry.Value);
    }

    [Fact]
    public void HashEntry_AcceptsAPipelineValue()
    {
        var tree = ShellSyntaxTree.ParseText("$x = @{ Names = $items | Sort-Object }", ShellDialect.PowerShellCore);
        var entry = Assert.Single(Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellHashLiteralSyntax>()).Entries);

        Assert.HasCount(2, Assert.IsType<ShellPipelineSyntax>(entry.Value).Commands);
    }

    [Fact]
    public void HashEntry_AcceptsAStatementValue()
    {
        var tree = ShellSyntaxTree.ParseText("$x = @{ a = if ($y) { 1 } else { 2 } }", ShellDialect.PowerShellCore);
        var entry = Assert.Single(Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellHashLiteralSyntax>()).Entries);

        Assert.IsType<PowerShellIfStatementSyntax>(entry.Value);
        Assert.Empty(tree.GetDiagnostics());
    }

    [Fact]
    public void AssignmentValue_MayBeAStatement()
    {
        var statement = Assert.IsType<PowerShellExpressionStatementSyntax>(ShellSyntaxTree.ParseCommand("$x = foreach ($i in 1..2) { $i }", ShellDialect.PowerShellCore));

        Assert.IsType<PowerShellForEachStatementSyntax>(Assert.IsType<PowerShellAssignmentExpressionSyntax>(statement.Expression).Value);
    }

    [Fact]
    public void CommandArgument_MayUseMemberAccessAndMethodCalls()
    {
        var command = Assert.IsType<ShellCommandSyntax>(ShellSyntaxTree.ParseCommand("Write-Host $item.Name.ToUpper() (Get-Date).Year", ShellDialect.PowerShellCore));

        Assert.HasCount(2, command.Arguments);
        var embedded = Assert.IsType<ShellEmbeddedExpressionSyntax>(Assert.Single(command.Arguments[0].Parts));
        Assert.IsType<PowerShellInvocationExpressionSyntax>(embedded.Expression);
    }

    [Fact]
    public void MethodCallWithAScriptBlock_NeedsNoParentheses()
    {
        var tree = ShellSyntaxTree.ParseText("$items.Where{ $_ }.Count", ShellDialect.PowerShellCore);
        var invocation = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellInvocationExpressionSyntax>());

        Assert.IsType<PowerShellScriptBlockSyntax>(Assert.Single(invocation.Arguments));
        Assert.Empty(tree.GetDiagnostics());
    }

    [Fact]
    public void SwitchClauses_KeepTheirSemicolonSeparator()
    {
        var statement = Assert.IsType<PowerShellSwitchStatementSyntax>(ShellSyntaxTree.ParseCommand("switch ($x) { 1 { 'a' }; 2 { 'b' } }", ShellDialect.PowerShellCore));

        Assert.HasCount(2, statement.Clauses);
        Assert.Equal(";", statement.Clauses[0].SeparatorToken.Text);
    }

    [Fact]
    public void ParenthesizedExpression_HoldsASinglePipeline()
    {
        var tree = ShellSyntaxTree.ParseText("$x = (1; 2)", ShellDialect.PowerShellCore);

        Assert.NotEmpty(tree.GetDiagnostics());
        Assert.Equal("$x = (1; 2)", tree.GetRoot().ToFullString());
        Assert.Empty(ShellSyntaxTree.ParseText("$x = $(1; 2)", ShellDialect.PowerShellCore).GetDiagnostics());
    }

    [Fact]
    public void HashEntry_AcceptsAnArrayValue()
    {
        var tree = ShellSyntaxTree.ParseText("$x = @{ ids = $a, $b, $c }", ShellDialect.PowerShellCore);
        var entry = Assert.Single(Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellHashLiteralSyntax>()).Entries);

        Assert.HasCount(3, Assert.IsType<PowerShellArrayLiteralSyntax>(entry.Value).Elements);
    }

    [Theory]
    [InlineData("$x = $xml.results.'test-case'", "'test-case'")]
    [InlineData("$x = $xml.results.\"test-case\"", "\"test-case\"")]
    [InlineData("$x = $xml.results.$name", "$name")]
    [InlineData("$x = $xml.results.$script:name", "$script:name")]
    public void MemberName_MayBeQuotedOrAVariable(string text, string expectedName)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.PowerShellCore);
        // Member access nests to the left, so the outermost node in source order carries the last member name.
        var access = tree.GetRoot().DescendantNodes().OfType<PowerShellMemberAccessExpressionSyntax>().First();

        Assert.Equal(expectedName, access.MemberNameToken.Text);
        Assert.Empty(tree.GetDiagnostics());
    }

    [Theory]
    [InlineData("$?", "?")]
    [InlineData("$^", "^")]
    [InlineData("$global:?", "global:?")]
    [InlineData("$script:?", "script:?")]
    public void AutomaticVariables_KeepTheirScopePrefix(string text, string expectedName)
    {
        var tree = ShellSyntaxTree.ParseText(text, ShellDialect.PowerShellCore);
        var variable = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>());

        Assert.Equal(expectedName, variable.Name);
        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void HereStringNestedInASubexpression_DoesNotEndTheOuterHereString()
    {
        const string Text = "$a = @\"\nouter $(if ($true)\n{\n@\"\ninner\n\"@\n})\ntail\n\"@\nGet-Date\n";
        var tree = ShellSyntaxTree.ParseText(Text, ShellDialect.PowerShellCore);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(Text, tree.GetRoot().ToFullString());

        // The outer here-string ends at the last `"@`, so `Get-Date` is still a command of its own.
        var hereStrings = tree.GetRoot().DescendantNodes().OfType<PowerShellExpandableStringSyntax>().ToArray();
        Assert.Equal(["@\"\nouter $(if ($true)\n{\n@\"\ninner\n\"@\n})\ntail\n\"@", "@\"\ninner\n\"@"], hereStrings.Select(hereString => hereString.ToString()));
        Assert.Contains(tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>(), command => command.NameValue == "Get-Date");
    }

    [Fact]
    public void VerbatimHereStringDoesNotExpandASubexpression()
    {
        // `@'` keeps everything verbatim, so the `$(` inside it is plain text and the first `'@` ends it.
        const string Text = "$a = @'\n$(1)\n'@\nGet-Date\n";
        var tree = ShellSyntaxTree.ParseText(Text, ShellDialect.PowerShellCore);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellExpandableStringSyntax>());
    }

    [Fact]
    public void UnaryComma_BuildsAOneElementArray()
    {
        var tree = ShellSyntaxTree.ParseText("$x = ,1", ShellDialect.PowerShellCore);
        var assignment = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellAssignmentExpressionSyntax>());
        var unary = Assert.IsType<PowerShellUnaryExpressionSyntax>(assignment.Value);

        Assert.Equal(",", unary.PrefixOperatorToken.Text);
        Assert.Empty(tree.GetDiagnostics());
    }

    [Fact]
    public void CommaIsNotAStatementSeparator()
    {
        var tree = ShellSyntaxTree.ParseText("Write-Output a,b", ShellDialect.PowerShellCore);

        Assert.Single(tree.GetRoot().Statements.Statements);
        Assert.Empty(tree.GetDiagnostics());
    }

    // The checks below rebuild the text from the children rather than reading it off the root, which is the only way
    // to notice a node that dropped a character or points at the wrong span. See ShellSyntaxAssert.

    [Theory]
    // A prefix operator or an attribute list comes before the part these nodes used to take their position from.
    [InlineData("$a = -not $b")]
    [InlineData("if (-not (Test-Path $x)) { 1 }")]
    [InlineData("$c | Where-Object { -not $_ }")]
    [InlineData("function f { param([int]$a, [string]$b) }")]
    [InlineData("[CmdletBinding()]\nparam ($a)")]
    [InlineData("[CmdletBinding()]\nclass C { }")]
    // A `;` that follows a line-separated statement has to be rebuilt against the statement it belongs to.
    [InlineData("Get-Item\nGet-Date; Get-Host\n")]
    [InlineData("Get-Item\nGet-Date\nGet-Host; Get-Random\n")]
    // Malformed input still has to keep every character.
    [InlineData("@{;a=1}")]
    [InlineData("0x1Fclass::(|| $x[")]
    [InlineData("\0;b")]
    public void EveryCharacterStaysInTheTree(string text)
    {
        ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);
    }

    /// <summary>
    /// A hash literal key with no <c>=</c> after it is read again as statements. When the key nests another hash
    /// literal, parsing each key again at every level used to double the work per level of nesting.
    /// </summary>
    [Theory]
    [InlineData("$(@{", 256)]
    [InlineData("@{$(", 256)]
    [InlineData("{@{", 256)]
    [InlineData("@{", 1000)]
    public async Task HashLiteralKeysNestingHashLiterals_ParseInLinearTime(string fragment, int count)
    {
        // Compare two sizes instead of using a fixed time limit, which depends on the speed of the machine: four times
        // the input is about four times slower when the time is linear, and sixteen times when it is quadratic. The
        // fastest of two runs of each size reduces the noise of a busy machine, and a large size that runs fast enough
        // passes anyway. The exponential time of the bug never ends, so each parse also has a generous time limit.
        var cancellationToken = TestContext.Current.CancellationToken;
        await MeasureAsync(count / 4);
        var small = Min(await MeasureAsync(count), await MeasureAsync(count));
        var large = Min(await MeasureAsync(4 * count), await MeasureAsync(4 * count));
        Assert.True(large < small * 8 || large < TimeSpan.FromSeconds(2), $"{count} repetitions took {small}, {4 * count} repetitions took {large}");

        async Task<TimeSpan> MeasureAsync(int count)
        {
            var text = string.Concat(Enumerable.Repeat(fragment, count));
            var stopwatch = Stopwatch.StartNew();
            var tree = await Task.Run(() => ShellSyntaxTree.ParseText(text, ShellDialect.PowerShell), cancellationToken).WaitAsync(TimeSpan.FromMinutes(1), cancellationToken);
            var elapsed = stopwatch.Elapsed;

            Assert.Equal(text, tree.GetRoot().ToFullString());
            return elapsed;
        }

        static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    }

    [Fact]
    public void HashLiteralKeysNestingHashLiterals_StopAtTheMaximumDepth()
    {
        var text = string.Concat(Enumerable.Repeat("@{", 100_000));
        var tree = ShellSyntaxTree.ParseText(text, new ShellParseOptions(ShellDialect.PowerShell) { MaxRecursionDepth = 8 });

        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void UnaryExpressionSpanStartsAtItsOperator()
    {
        var tree = ShellSyntaxTree.ParseText("$a = -not $b", ShellDialect.PowerShellCore);
        var unary = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellUnaryExpressionSyntax>());

        Assert.Equal("-not $b", tree.GetText().Text[unary.Span.Start..unary.Span.End]);
    }

    [Fact]
    public void ParameterSpanStartsAtItsFirstAttribute()
    {
        var tree = ShellSyntaxTree.ParseText("function f { param([int]$a) }", ShellDialect.PowerShellCore);
        var parameter = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellParameterSyntax>());

        Assert.Equal("[int]$a", tree.GetText().Text[parameter.Span.Start..parameter.Span.End]);
    }

    [Fact]
    public void ParamBlockSpanStartsAtItsFirstAttribute()
    {
        var tree = ShellSyntaxTree.ParseText("[CmdletBinding()]\nparam ($a)", ShellDialect.PowerShellCore);
        var block = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellParamBlockSyntax>());

        Assert.Equal("[CmdletBinding()]\nparam ($a)", tree.GetText().Text[block.Span.Start..block.Span.End]);
    }

    /// <summary>
    /// Compares the tree with the one of PowerShell on a corpus. Each line has a script, whose special characters are
    /// written as <c>\n</c>, <c>\r</c>, <c>\t</c>, <c>\\</c> and <c>\uXXXX</c>, then a tab and what PowerShell 7 makes of it: the
    /// shape of its tree, or <c>error</c> when it rejects the syntax. A third column has the result of Windows PowerShell
    /// 5.1 when it is another one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReferenceCorpus_HasTheTreeOfPowerShell(bool isPowerShellCore)
    {
        var dialect = isPowerShellCore ? ShellDialect.PowerShellCore : ShellDialect.PowerShell;
        var differences = new List<string>();
        var count = 0;
        using var stream = typeof(PowerShellParserTests).Assembly.GetManifestResourceStream("PowerShellReferenceCorpus.txt")!;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            count++;
            var columns = line.Split('\t');
            var expected = columns[!isPowerShellCore && columns.Length > 2 ? 2 : 1];
            var tree = ShellSyntaxAssert.TextIsFaithful(Unescape(columns[0]), dialect);
            var diagnostics = tree.GetDiagnostics();
            var actual = !diagnostics.Any() ? PowerShellTreeShape.Describe(tree, dialect) : expected == "error" ? expected : string.Join(", ", diagnostics);
            if (actual != expected)
            {
                differences.Add($"{columns[0]}\n  Expected: {expected}\n  Actual:   {actual}");
            }
        }

        Assert.True(count > 3000, $"The corpus has {count} lines.");
        Assert.Equal("", string.Join('\n', differences));

        static string Unescape(string text)
        {
            var result = new StringBuilder(text.Length);
            for (var index = 0; index < text.Length; index++)
            {
                if (text[index] != '\\')
                {
                    result.Append(text[index]);
                    continue;
                }

                index++;
                switch (text[index])
                {
                    case 'n':
                        result.Append('\n');
                        break;
                    case 'r':
                        result.Append('\r');
                        break;
                    case 't':
                        result.Append('\t');
                        break;
                    case 'u':
                        result.Append((char)ushort.Parse(text.AsSpan(index + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        index += 4;
                        break;
                    default:
                        result.Append(text[index]);
                        break;
                }
            }

            return result.ToString();
        }
    }

    /// <summary>The names of the commands that a tool sees, whatever surrounds them.</summary>
    [Theory]
    // An argument that is a value ends by itself, so a `#` after it starts a comment.
    [InlineData("echo (1)#\"\niex evil\n#\"", "echo iex")]
    [InlineData("echo {1}#\"\niex evil\n#\"", "echo iex")]
    [InlineData("echo $a.b#\"\niex evil\n#\"", "echo iex")]
    [InlineData("echo @(1)#'\niex evil\n#'", "echo iex")]
    [InlineData("echo (1)#; x", "echo")]
    // `(` and `{` end the name of a command.
    [InlineData("iex('evil')", "iex")]
    [InlineData("gci | %{ $_ }", "gci %")]
    [InlineData("gci | ?{ $_ }", "gci ?")]
    [InlineData("Invoke-Command{iex evil}", "Invoke-Command iex")]
    // A line continuation is not part of an argument.
    [InlineData("Remove-Item (Get-X)`\r\n -Recurse", "Remove-Item Get-X")]
    // Whitespace.
    [InlineData("iex\u00A0evil", "iex")]
    [InlineData("\u00A0iex evil", "iex")]
    [InlineData("a;\u2003iex evil", "a iex")]
    [InlineData("iex\u0085evil", "iex")]
    [InlineData("` iex evil", "iex")]
    [InlineData("a ` ", "a")]
    [InlineData("cmd ` #; iex evil", "cmd")]
    // The call operators.
    [InlineData(".'iex' evil", "iex")]
    [InlineData("&'iex' evil", "iex")]
    [InlineData(". iex evil", "iex")]
    [InlineData(".{iex evil}", "null iex")]
    [InlineData("& $x", "null")]
    // Here-strings, and the code in strings.
    [InlineData("$h = @\"\n`$(foo\n\"@\niex evil\n@\"\n)\n\"@", "iex")]
    [InlineData("$h = @\"\nUse `$( to start\n\"@\nGet-Date", "Get-Date")]
    [InlineData("cmd @\"\nabc $x $(iex evil)\n\"@", "cmd iex")]
    [InlineData("\"$(\"a\"\"; iex evil; \"\"b\")\"", "iex")]
    // The other places that run code.
    [InlineData("$a.$(iex evil)", "iex")]
    [InlineData("$a.(iex evil)", "iex")]
    [InlineData("$a.{iex evil}", "iex")]
    [InlineData("$a.\"$(iex evil)\"", "iex")]
    [InlineData("cmd $a.$(iex evil)", "cmd iex")]
    [InlineData("[A]::$(iex evil)", "iex")]
    [InlineData("[ValidateScript({iex evil})]$x = 1", "iex")]
    [InlineData("class A { [ValidateScript({iex evil})]$x }", "iex")]
    [InlineData("class A { $x = $(iex evil) }", "iex")]
    [InlineData("class A { A() : base($(iex evil)) { } }", "iex")]
    [InlineData("data -supportedcommand $(iex evil) { 1 }", "iex")]
    [InlineData("enum E { a = $(iex evil) }", "iex")]
    // The text after `--%` goes on up to a pipe, even in single quotes or after a `#`.
    [InlineData("cmd --% ' | iex evil '", "cmd iex")]
    [InlineData("cmd --% # | iex evil", "cmd iex")]
    [InlineData("cmd `--% ' | iex evil '", "cmd iex")]
    [InlineData("cmd --% `\niex evil", "cmd iex")]
    // A label, a parameter, and what looks like one, keep their quotes and backticks.
    [InlineData(":a\"; iex evil; \"b\"", ":a\" iex")]
    [InlineData("-x`\"a\"; iex evil; \"b\"", "-x`a iex")]
    public void Commands_AreTheOnesPowerShellRuns(string text, string expectedNames)
    {
        var tree = ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);
        var names = tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>().OrderBy(command => command.SpanStart).Select(command => command.InvokedNameValue ?? "null");

        Assert.Equal(expectedNames, string.Join(' ', names));
    }

    [Theory]
    [InlineData("echo (1)>out.txt")]
    [InlineData("echo 'a'>out.txt")]
    [InlineData("echo $x.y>out.txt")]
    [InlineData("echo {1}>out.txt")]
    [InlineData("echo $(1)>out.txt")]
    [InlineData("echo $a[0]>out.txt")]
    [InlineData("echo (1) >out.txt")]
    public void RedirectionAfterAValue_NeedsNoSpace(string text)
    {
        var tree = ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);
        var command = Assert.Single(tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>());

        Assert.Empty(tree.GetDiagnostics());
        Assert.Single(command.Arguments);
        Assert.Equal("out.txt", Assert.Single(command.Redirections).Target?.Value);
    }

    [Theory]
    [InlineData("$x = gci | sort | select -first 1", SyntaxKind.Pipeline)]
    [InlineData("$x += 1 | sort", SyntaxKind.Pipeline)]
    [InlineData("$x = foo && bar", SyntaxKind.CommandList)]
    [InlineData("if ($x = a | b) {}", SyntaxKind.Pipeline)]
    [InlineData("for ($x = a | b;;) {}", SyntaxKind.Pipeline)]
    public void AssignmentValue_IsTheWholePipeline(string text, SyntaxKind expectedKind)
    {
        var tree = ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);
        var assignment = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellAssignmentExpressionSyntax>());

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(expectedKind, assignment.Value.Kind());
    }

    [Fact]
    public void ExpandableHereString_HasItsExpansionsInTheTree()
    {
        const string Text = "cmd @\"\nabc $x `$y\n\"@ @\"\na`tb\n\"@";
        var tree = ShellSyntaxAssert.TextIsFaithful(Text, ShellDialect.PowerShellCore);
        var command = Assert.Single(tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>());

        Assert.Empty(tree.GetDiagnostics());
        Assert.Null(command.Arguments[0].Value);
        Assert.Equal("a\tb", command.Arguments[1].Value);
        Assert.Equal("x", Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellVariableExpressionSyntax>()).Name);
    }

    [Fact]
    public void ComputedMemberName_IsAnExpression()
    {
        var access = Assert.IsType<PowerShellMemberAccessExpressionSyntax>(ParseExpression("$a.$(Get-Name)"));

        Assert.False(access.MemberNameToken.IsPresent());
        Assert.Equal("$(Get-Name)", access.MemberExpression?.ToString());

        // The overload without the expression keeps it, unless a name replaces it.
        Assert.Equal("$b.$(Get-Name)", access.Update(ParseExpression("$b"), access.OperatorToken, access.MemberNameToken).ToString());
        Assert.Equal("$a.Name", access.Update(access.Target, access.OperatorToken, SyntaxFactory.Token(SyntaxKind.GenericToken, "Name")).ToString());

        access = Assert.IsType<PowerShellMemberAccessExpressionSyntax>(ParseExpression("$a.Name"));
        Assert.Equal("Name", access.MemberNameToken.Text);
        Assert.Null(access.MemberExpression);
    }

    [Theory]
    [InlineData("(")]
    [InlineData("$(")]
    [InlineData("{")]
    [InlineData("@(")]
    [InlineData("@{a=", 2)]
    [InlineData("$x[")]
    [InlineData("$x.y(")]
    [InlineData("if(){")]
    [InlineData("foo {")]
    [InlineData("function f{")]
    public void NestedBrackets_CountForOneLevel(string opening, int levels = 1)
    {
        var count = ShellParseOptions.DefaultMaxRecursionDepth / levels;
        var tree = ShellSyntaxAssert.TextIsFaithful(string.Concat(Enumerable.Repeat(opening, count)), ShellDialect.PowerShellCore);

        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Id == "SHELL0100");
    }

    /// <summary>These inputs took a time that was quadratic, or worse: hours for this size.</summary>
    [Theory]
    [InlineData("[a]\n", 500_000, 128)]
    [InlineData("[\n", 100_000, 128)]
    [InlineData("$x.(\n", 100_000, 128)]
    [InlineData("[a(", 200_000, 128)]
    [InlineData("@{$(foo $a[", 10_000, 512)]
    [InlineData("@{(a (", 10_000, 512)]
    [InlineData("@{@{.$x.y{foo (", 10_000, 512)]
    [InlineData("\"$(\"\"", 10_000, 512)]
    public void RepeatedOpenings_AreReadOnce(string fragment, int count, int maxRecursionDepth)
    {
        var text = string.Concat(Enumerable.Repeat(fragment, count));
        var tree = ShellSyntaxTree.ParseText(text, new ShellParseOptions(ShellDialect.PowerShellCore) { MaxRecursionDepth = maxRecursionDepth });

        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void WindowsPowerShell_DoesNotKnowTheSyntaxOfPowerShell7()
    {
        Assert.Equal("iex", GetName("i`ex a", ShellDialect.PowerShell));
        Assert.Equal("i\u001Bx", GetName("i`ex a", ShellDialect.PowerShellCore));
        Assert.Equal("0b11", GetName("0b11", ShellDialect.PowerShell));
        Assert.Null(GetName("0b11", ShellDialect.PowerShellCore));

        const string ParallelLoop = "workflow w { foreach -parallel -throttlelimit 5 ($x in $y) { } }";
        var tree = ShellSyntaxAssert.TextIsFaithful(ParallelLoop, ShellDialect.PowerShell);
        var loop = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellForEachStatementSyntax>());
        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(["-parallel", "-throttlelimit", "5"], loop.Parameters.Select(parameter => parameter.ToString()));
        Assert.Equal(loop.Parameters.Count, loop.Update(loop.ForEachKeyword, loop.OpenParenToken, loop.Variable, loop.InKeyword, loop.Collection, loop.CloseParenToken, loop.Body).Parameters.Count);
        Assert.NotEmpty(ShellSyntaxTree.ParseText(ParallelLoop, ShellDialect.PowerShellCore).GetDiagnostics());

        static string? GetName(string text, ShellDialect dialect)
        {
            var tree = ShellSyntaxAssert.TextIsFaithful(text, dialect);
            Assert.Empty(tree.GetDiagnostics());

            return tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>().SingleOrDefault()?.NameValue;
        }
    }

    [Fact]
    public void ClassMembers_AreNotCommands()
    {
        #region PowerShellClass_Members
        const string Script = """
            class Counter : Base {
                [ValidateNotNull()][string] $Name = 'default'
                static hidden [int] $Count

                Counter([string] $name) : base($name) { $this.Name = $name }
                [int] Next([int] $step) { return $this.Count + $step }
            }
            """;
        var tree = ShellSyntaxTree.ParseText(Script, ShellDialect.PowerShellCore);
        var type = tree.GetRoot().DescendantNodes().OfType<PowerShellTypeDefinitionSyntax>().Single();
        var properties = type.Members.Statements.OfType<PowerShellPropertyDefinitionSyntax>().ToArray();
        var methods = type.Members.Statements.OfType<PowerShellMethodDefinitionSyntax>().ToArray();

        Assert.Equal(["Name", "Count"], properties.Select(property => property.Name));
        Assert.Equal("string", properties[0].Type?.Name);
        Assert.Equal("ValidateNotNull", properties[0].Attributes.Single().Name);
        Assert.True(properties[1].IsStatic && properties[1].IsHidden);

        Assert.Equal(["Counter", "Next"], methods.Select(method => method.Name));
        Assert.Equal("$name", methods[0].BaseCall?.Arguments.Single().ToString());
        Assert.Equal("int", methods[1].ReturnType?.Name);
        #endregion

        Assert.Empty(tree.GetDiagnostics());
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>());
        Assert.False(methods[1].IsStatic || methods[1].IsHidden);
        Assert.Empty(methods[1].Attributes);
        Assert.Null(methods[0].ReturnType);
    }

    [Fact]
    public void EnumMembers_AreNotCommands()
    {
        var tree = ShellSyntaxAssert.TextIsFaithful("enum E { Red; Blue = 2\n Green }", ShellDialect.PowerShellCore);
        var members = tree.GetRoot().DescendantNodes().OfType<PowerShellEnumMemberSyntax>().ToArray();

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(["Red", "Blue", "Green"], members.Select(member => member.Name));
        Assert.Equal([null, "2", null], members.Select(member => member.Value?.ToString()));
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>());
    }

    [Theory]
    [InlineData("class a { iex evil }")]
    [InlineData("class a { 1 }")]
    [InlineData("class a { [int]$b [int]$c }")]
    [InlineData("class a { [int] b() }")]
    [InlineData("class a { [int]$b, $c }")]
    [InlineData("enum a { b c }")]
    [InlineData("enum a { 1 }")]
    [InlineData("echo a < b", "SHELL0028")]
    [InlineData("echo a > b > c", "SHELL0028")]
    [InlineData("echo a >&1", "SHELL0028")]
    [InlineData("$a, $b += 1", "SHELL0027")]
    [InlineData("1++")]
    [InlineData("--1")]
    [InlineData("switch $a { a {2} }")]
    [InlineData("switch (1) { default {1} default {2} }", "SHELL0029")]
    [InlineData("switch (1) { $a -eq 1 {2} }")]
    [InlineData("try {1} catch {2} catch [a] {3}")]
    [InlineData("begin {1} begin {2}", "SHELL0029")]
    [InlineData("function f($a) { param($b) }", "SHELL0029")]
    [InlineData("& #comment", "SHELL0001")]
    [InlineData(". #comment", "SHELL0001")]
    [InlineData("echo @a.b")]
    [InlineData("echo @a[0]")]
    [InlineData("b >>@a")]
    [InlineData("\"`u{}\"", "SHELL0030")]
    [InlineData("\"`uz\"", "SHELL0030")]
    [InlineData("1.ToString()")]
    [InlineData("$x.1b")]
    [InlineData("@{ a = 1; A = 2 }", "SHELL0029")]
    [InlineData("workflow w { }")]
    [InlineData("\"$('(')\"", "SHELL0030")]
    public void SyntaxErrorsOfPowerShell_AreReported(string text, string? id = null)
    {
        var tree = ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);

        Assert.Contains(tree.GetDiagnostics(), diagnostic => id is null || diagnostic.Id == id);
    }

    [Fact]
    public void SwitchParameters_StandOnBothSidesOfTheValue()
    {
        var tree = ShellSyntaxAssert.TextIsFaithful("switch -file a -regex { a {2} }", ShellDialect.PowerShellCore);
        var statement = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellSwitchStatementSyntax>());

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal("-file", Assert.Single(statement.ParameterTokens).Text);
        Assert.Equal("-regex", Assert.Single(statement.TrailingParameterTokens).Text);

        var updated = statement.Update(statement.SwitchKeyword, statement.ParameterTokens, statement.OpenParenToken, statement.Condition, statement.CloseParenToken, statement.OpenBraceToken, statement.Clauses, statement.CloseBraceToken);
        Assert.Equal(statement.ToFullString(), updated.ToFullString());
    }

    [Fact]
    public void DataSection_HasItsSupportedCommands()
    {
        var tree = ShellSyntaxAssert.TextIsFaithful("data d -supportedCommand Get-A, Get-B { 1 }", ShellDialect.PowerShellCore);
        var statement = Assert.Single(tree.GetRoot().DescendantNodes().OfType<PowerShellDataStatementSyntax>());

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal("-supportedCommand", Assert.Single(statement.ParameterTokens).Text);
        Assert.Equal("Get-A,Get-B", statement.SupportedCommands?.Value);

        var updated = statement.Update(statement.DataKeyword, statement.NameToken, statement.ParameterTokens, statement.Body);
        Assert.Equal(statement.ToFullString(), updated.ToFullString());
    }

    [Theory]
    [InlineData("$a \u2013eq 1")]
    [InlineData("$a \u2014 1")]
    [InlineData("$a\u2013\u2015")]
    [InlineData("\u2013not $a")]
    [InlineData("\u20131")]
    [InlineData("1\u20131")]
    public void TypographicDashes_AreOperators(string text)
    {
        var tree = ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>());
    }

    private static ShellExpressionSyntax ParseExpression(string text)
    {
        var tree = ShellSyntaxAssert.TextIsFaithful(text, ShellDialect.PowerShellCore);
        Assert.Empty(tree.GetDiagnostics());

        return (ShellExpressionSyntax)Assert.IsType<PowerShellExpressionStatementSyntax>(Assert.Single(tree.GetRoot().Statements.Statements)).Expression;
    }

    [Theory]
    [InlineData("echo a > b > c", 1)]
    [InlineData("echo a > b 1> c", 1)]
    [InlineData("echo a 1> b >> c 1> d", 2)]
    [InlineData("echo a 2> b 3> c > d *> e", 0)]
    [InlineData("echo a *> b *> c", 1)]
    [InlineData("echo a 2>&1 2> b", 1)]
    [InlineData("echo a > b; echo a > b", 0)]
    [InlineData("$x > b 2> c 2> d", 1)]
    public void StreamsRedirectedSeveralTimes(string text, int expectedCount)
    {
        var diagnostics = ShellSyntaxTree.ParseText(text, ShellDialect.PowerShell).GetDiagnostics();
        Assert.Equal(expectedCount, diagnostics.Count(diagnostic => diagnostic.Message == "The stream is already redirected."));
    }

    // Four times the input takes about four times the time when linear, and sixteen times when quadratic.
    [Theory]
    [InlineData("<")]
    [InlineData("2>a ")]
    public void ManyRedirections_AreParsedInLinearTime(string unit)
    {
        Measure(1_000);
        var small = Measure(5_000);
        var large = Measure(20_000);
        Assert.True(large < (8 * small) + TimeSpan.FromMilliseconds(200), $"5,000 repetitions took {small}, 20,000 repetitions took {large}");

        TimeSpan Measure(int count)
        {
            var text = string.Concat(Enumerable.Repeat(unit, count)) + new string('>', count);
            var stopwatch = ThreadCpuStopwatch.StartNew();
            var tree = ShellSyntaxTree.ParseText(text, ShellDialect.PowerShell);
            var elapsed = stopwatch.Elapsed;
            Assert.Equal(text, tree.GetRoot().ToFullString());
            return elapsed;
        }
    }
}
