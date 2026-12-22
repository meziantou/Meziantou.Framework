---
title: Reading scripts
description: Find the commands of a script, read their names and arguments, reach the expressions, and read the comments.
---

## The shape of a script

A [ShellScriptSyntax](cref:Meziantou.Framework.Language.Shell.ShellScriptSyntax) holds a [ShellStatementListSyntax](cref:Meziantou.Framework.Language.Shell.ShellStatementListSyntax), whose `Statements` are the statements of the script. A statement is a command, a pipeline, a command list (`a && b`), or a compound statement such as `if`, `for` or a function definition, which holds statement lists of its own.

The separators belong to the lists: a statement list, a pipeline and a command list are separated lists, where [Count](cref:Meziantou.Framework.Language.SeparatedSyntaxList{TNode}.Count) counts the statements and [SeparatorCount](cref:Meziantou.Framework.Language.SeparatedSyntaxList{TNode}.SeparatorCount) the `;`, `|` or `&&` between them. See [Lists](../03-Concepts/02-NodesAndTokens.md#lists).

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxVisitorTests.cs;region=ShellSyntaxNode_DescendantNodes;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = ShellSyntaxTree.ParseText("ls -l", ShellDialect.Bash);

var kinds = new List<SyntaxKind>();
foreach (var node in tree.GetRoot().DescendantNodes())
{
    kinds.Add(node.Kind());
}

Assert.Equal([SyntaxKind.StatementList, SyntaxKind.Command, SyntaxKind.Word, SyntaxKind.LiteralWordPart, SyntaxKind.Word, SyntaxKind.LiteralWordPart], kinds);
```
<!-- endref -->

## Commands and words

A [ShellCommandSyntax](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax) is a simple command. Its [Elements](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.Elements) are its parts in the order of the text, and named properties sort them:

| Property | Holds |
| --- | --- |
| [Name](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.Name), [NameValue](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.NameValue) | The word of the command name, and its value |
| [Arguments](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.Arguments) | The words after the name |
| [Assignments](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.Assignments) | The `NAME=value` in front of the command |
| [Redirections](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.Redirections) | The `>file`, `2>&1`, `<<EOF` of the command |

A [ShellWordSyntax](cref:Meziantou.Framework.Language.Shell.ShellWordSyntax) is made of parts: literal text, quoted strings, variable references, command substitutions, globs. Its [Value](cref:Meziantou.Framework.Language.Shell.ShellWordSyntax.Value) is the word with its quotes and escapes resolved, or `null` when it depends on an expansion, such as a variable:

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxTreeTests.cs;region=ShellSyntaxTree_ParseCommand;format=md-fenced-code-block;dedent=true -->
```csharp
var command = (ShellCommandSyntax)ShellSyntaxTree.ParseCommand("git commit -m 'wip'", ShellDialect.Bash);

Assert.Equal("git", command.NameValue);
Assert.Equal("wip", command.Arguments[2].Value);
```
<!-- endref -->

In PowerShell, `cmd a,b` passes an array and `cmd 'a,b'` a string, and both words have the value `a,b`. [IsArray](cref:Meziantou.Framework.Language.Shell.ShellWordSyntax.IsArray) tells them apart.

### Commands that PowerShell invokes with an operator

In `& 'Remove-Item' a.txt` and `. ./script.ps1`, the first word is the operator, so [NameValue](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.NameValue) is `&` or `.`. To compare the commands of a script to a list, use [InvokedNameValue](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.InvokedNameValue), which gives the command that runs whether there is an operator or not. It is `null` when the name depends on an expansion, as in `& $command`:

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/PowerShellQuotingTests.cs;region=ShellCommand_InvokedNameValue;format=md-fenced-code-block;dedent=true -->
```csharp
var direct = (ShellCommandSyntax)ShellSyntaxTree.ParseCommand("Remove-Item a.txt", ShellDialect.PowerShellCore);
var invoked = (ShellCommandSyntax)ShellSyntaxTree.ParseCommand("& 'Remove-Item' a.txt", ShellDialect.PowerShellCore);

// The call operator is the first word of the command
Assert.Equal("Remove-Item", direct.NameValue);
Assert.Equal("&", invoked.NameValue);

// InvokedNameValue skips it
Assert.Equal("Remove-Item", direct.InvokedNameValue);
Assert.Equal("Remove-Item", invoked.InvokedNameValue);
Assert.Equal("&", invoked.InvocationOperator.Text);
```
<!-- endref -->

[InvocationOperator](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.InvocationOperator) and [InvokedName](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax.InvokedName) give the tokens and the word. In the POSIX shells and cmd, there is no such operator: `.` is a command like any other.

### Every command of a script

To find every command, filter the descendants by type or by kind:

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxVisitorTests.cs;region=SyntaxKind_CompareKind;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = ShellSyntaxTree.ParseText("ls -l | wc -l && echo done", ShellDialect.Bash);

var commandCount = 0;
foreach (var node in tree.GetRoot().DescendantNodes())
{
    if (node.Kind() == SyntaxKind.Command)
    {
        // handle a simple command
        commandCount++;
    }
}

Assert.Equal(3, commandCount);
```
<!-- endref -->

In a cmd script, `for /f` can run a command that is written between quotes. The items of the loop are the words of this text, so the search above does not find the command. Parse [CmdForStatementSyntax.CommandText](cref:Meziantou.Framework.Language.Shell.CmdForStatementSyntax.CommandText) to read it:

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/CmdParserTests.cs;region=CmdForStatementSyntax_CommandText;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = ShellSyntaxTree.ParseText("for /f %%i in ('dir /b ^| findstr log') do echo %%i", ShellDialect.Cmd);
var loop = tree.GetRoot().DescendantNodes().OfType<CmdForStatementSyntax>().Single();

// The caret protects the pipe from the first cmd.exe, not from the one that runs the command
Assert.Equal("dir /b | findstr log", loop.CommandText);

var commandTree = ShellSyntaxTree.ParseText(loop.CommandText!, ShellDialect.Cmd);
var commands = commandTree.GetRoot().DescendantNodes().OfType<ShellCommandSyntax>();
Assert.Equal(["dir", "findstr"], commands.Select(command => command.NameValue));
```
<!-- endref -->

## Expressions

What an expression is differs between shells, so there is no entry point to parse one. Reach them through the nodes that contain them:

- [PosixArithmeticExpansionSyntax.Expression](cref:Meziantou.Framework.Language.Shell.PosixArithmeticExpansionSyntax.Expression) for `$(( ))`;
- [PosixDelimitedExpressionStatementSyntax.Expression](cref:Meziantou.Framework.Language.Shell.PosixDelimitedExpressionStatementSyntax.Expression) for `(( ))` and `[[ ]]`;
- [PowerShellExpressionStatementSyntax.Expression](cref:Meziantou.Framework.Language.Shell.PowerShellExpressionStatementSyntax.Expression) for a PowerShell expression statement.

Precedence is in the tree: a binary expression holds its operands, which can be binary expressions themselves.

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxTreeTests.cs;region=ShellSyntaxTree_Expressions;format=md-fenced-code-block;dedent=true -->
```csharp
var arithmetic = ShellSyntaxTree.ParseText("echo $((1 + 2 * 3))", ShellDialect.Bash)
    .GetRoot().DescendantNodes().OfType<PosixArithmeticExpansionSyntax>().Single();

// 1 + (2 * 3): precedence is in the tree, not left to the caller.
var binary = (ShellBinaryExpressionSyntax)arithmetic.Expression;
Assert.Equal("+", binary.OperatorText);
Assert.IsType<ShellBinaryExpressionSyntax>(binary.Right);
```
<!-- endref -->

The precedence is the one of the shell. In PowerShell, `-and`, `-or` and `-xor` have the same one, so `$a -or $b -and $c` is `($a -or $b) -and $c`. So have `-band`, `-bor` and `-bxor`, below the comparison operators. The value of an assignment is the whole pipeline: `$x = Get-ChildItem | Sort-Object` is one [PowerShellAssignmentExpressionSyntax](cref:Meziantou.Framework.Language.Shell.PowerShellAssignmentExpressionSyntax).

A PowerShell member name can be computed, as in `$a.$(Get-Name)`. [MemberNameToken](cref:Meziantou.Framework.Language.Shell.PowerShellMemberAccessExpressionSyntax.MemberNameToken) holds a plain name, and [MemberExpression](cref:Meziantou.Framework.Language.Shell.PowerShellMemberAccessExpressionSyntax.MemberExpression) any other one.

## PowerShell classes and enums

The members of a class are [PowerShellPropertyDefinitionSyntax](cref:Meziantou.Framework.Language.Shell.PowerShellPropertyDefinitionSyntax) and [PowerShellMethodDefinitionSyntax](cref:Meziantou.Framework.Language.Shell.PowerShellMethodDefinitionSyntax) nodes, and the ones of an enum are [PowerShellEnumMemberSyntax](cref:Meziantou.Framework.Language.Shell.PowerShellEnumMemberSyntax) nodes. A constructor is a method with the name of the class:

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/PowerShellParserTests.cs;region=PowerShellClass_Members;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

## Comments

Comments are trivia: they do not change the structure, and [DescendantComments()](cref:Meziantou.Framework.Language.Shell.ShellSyntaxNode.DescendantComments) returns them:

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxTreeTests.cs;region=ShellSyntaxTree_Comments;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = ShellSyntaxTree.ParseText("# build\nmake # all targets\n", ShellDialect.Bash);

var comments = new List<string>();
foreach (var comment in tree.GetRoot().DescendantComments())
{
    comments.Add($"{comment.Span.Start}: {comment}");
}

Assert.Equal(["0: # build", "13: # all targets"], comments);
```
<!-- endref -->

## Walk a script

[ShellSyntaxWalker](cref:Meziantou.Framework.Language.Shell.ShellSyntaxWalker) has a method per node type, such as [VisitCommand](cref:Meziantou.Framework.Language.Shell.ShellSyntaxVisitor.VisitCommand):

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxVisitorTests.cs;region=ShellSyntaxWalker_SimpleCommandCounter;format=md-fenced-code-block;dedent=true -->
```csharp
private sealed class SimpleCommandCounter : ShellSyntaxWalker
{
    public int Count { get; private set; }

    public override void VisitCommand(ShellCommandSyntax node)
    {
        Count++;
        base.VisitCommand(node);
    }
}
```
<!-- endref -->
