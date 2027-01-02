---
title: Dialects
description: Choose the shell a script is written for, and learn what each one supports.
---

A script is always parsed in a dialect. Pass one of the [ShellDialect](cref:Meziantou.Framework.Language.Shell.ShellDialect) values to [ParseText](cref:Meziantou.Framework.Language.Shell.ShellSyntaxTree.ParseText) or [ParseCommand](cref:Meziantou.Framework.Language.Shell.ShellSyntaxTree.ParseCommand), or in [ShellParseOptions](cref:Meziantou.Framework.Language.Shell.ShellParseOptions):

| [ShellDialect](cref:Meziantou.Framework.Language.Shell.ShellDialect) | [Family](cref:Meziantou.Framework.Language.Shell.ShellDialect.Family) | Reads |
| --- | --- | --- |
| [Sh](cref:Meziantou.Framework.Language.Shell.ShellDialect.Sh) | [Posix](cref:Meziantou.Framework.Language.Shell.ShellDialectFamily.Posix) | POSIX shell scripts, strictly |
| [Bash](cref:Meziantou.Framework.Language.Shell.ShellDialect.Bash) | [Posix](cref:Meziantou.Framework.Language.Shell.ShellDialectFamily.Posix) | bash: `[[ ]]`, `(( ))`, `<<<`, arrays, `function`, `<(…)`, `coproc`, `select`, arithmetic `**` |
| [Zsh](cref:Meziantou.Framework.Language.Shell.ShellDialect.Zsh) | [Posix](cref:Meziantou.Framework.Language.Shell.ShellDialectFamily.Posix) | zsh: the bash set, plus `foreach`/`end`, `repeat`, `always`, anonymous functions, `=(…)`, glob qualifiers, and brace groups that close without a separator |
| [PowerShell](cref:Meziantou.Framework.Language.Shell.ShellDialect.PowerShell) | [PowerShell](cref:Meziantou.Framework.Language.Shell.ShellDialect.PowerShell) | Windows PowerShell 5.1 |
| [PowerShellCore](cref:Meziantou.Framework.Language.Shell.ShellDialect.PowerShellCore) | [PowerShell](cref:Meziantou.Framework.Language.Shell.ShellDialect.PowerShell) | PowerShell 7 and later: `&&` and `\|\|`, the `? :` ternary, `??` and `??=`, `clean` blocks, the `` `e `` and `` `u{…} `` escapes, binary numbers. No `workflow` |
| [Cmd](cref:Meziantou.Framework.Language.Shell.ShellDialect.Cmd) | [Cmd](cref:Meziantou.Framework.Language.Shell.ShellDialect.Cmd) | cmd.exe batch files |

The dialects of a family share a parser. [Features](cref:Meziantou.Framework.Language.Shell.ShellDialect.Features) lists what a dialect supports, as [ShellDialectFeatures](cref:Meziantou.Framework.Language.Shell.ShellDialectFeatures) flags, and [HasFeature](cref:Meziantou.Framework.Language.Shell.ShellDialect.HasFeature) tests one. [ShellDialect.TryParse](cref:Meziantou.Framework.Language.Shell.ShellDialect.TryParse) reads a dialect from its name, and [Name](cref:Meziantou.Framework.Language.Shell.ShellDialect.Name) gives it:

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxTreeTests.cs;region=ShellSyntaxTree_Dialects;format=md-fenced-code-block;dedent=true -->
```csharp
var powerShell = ShellSyntaxTree.ParseText("Get-ChildItem -Recurse | Where-Object { $_.Length -gt 1kb }", ShellDialect.PowerShellCore);
Assert.Empty(powerShell.GetDiagnostics());

var cmd = ShellSyntaxTree.ParseText("@echo off\r\nif exist out (rmdir /s /q out)\r\n", ShellDialect.Cmd);
Assert.Empty(cmd.GetDiagnostics());

// [[ ]] is bash and zsh only: in sh, it is an ordinary command name
Assert.True(ShellDialect.Bash.HasFeature(ShellDialectFeatures.ExtendedTest));
Assert.False(ShellDialect.Sh.HasFeature(ShellDialectFeatures.ExtendedTest));

// Read a dialect from its name
Assert.True(ShellDialect.TryParse("pwsh", out var dialect));
Assert.Equal(ShellDialect.PowerShellCore, dialect);
```
<!-- endref -->

A construct is parsed as one only in the dialects that have it. POSIX defines `$((1+2))`, so every POSIX dialect parses it as an arithmetic expansion, while the `((1+2))` arithmetic command is bash and zsh only, and stays plain text in sh.

The `$'...'` strings of bash and zsh do not have the same escapes, so their value depends on the dialect. In zsh, `\C-x` is a control character, `\M-x` sets the high bit of a byte, `\x` takes at most two digits and no braces, `\cx` is not an escape, an unknown escape loses its backslash, and a NUL character does not end the string.

The PowerShell dialects read the typographic quotes as PowerShell does: `‘`, `’`, `‚` and `‛` delimit a single-quoted string like `'`, and `“`, `”` and `„` delimit a double-quoted string like `"`. Any quote of a kind closes a string that another one opened, so in `Write-Output 'x’; calc; ’'` the `’` ends the string and `calc` is a command of its own.

They also accept the en dash, the em dash and the horizontal bar wherever PowerShell accepts `-` (`$a –eq 1`, `Get-Item –Path .`), and the Unicode spaces, such as the no-break space, as whitespace.

The PowerShell dialects also read the stop-parsing token `--%` as PowerShell does: what follows it is a single literal argument, with no variable, redirection or `;` in it, up to the end of the line or to the first `|` or `&&` outside double quotes. So `cmd --% /c echo $x & more | sort` is a pipeline of two commands, and `cmd` receives the argument `/c echo $x & more `, with the space in front of the `|`.

## What cmd.exe runs

The cmd dialect shows the commands that cmd.exe runs, also where a line does not look like it runs them:

| Text | How it is read |
| --- | --- |
| `;echo a`, `if,1==1,echo a` | `,`, `;` and `=` separate words like spaces, except in the arguments of a command |
| `echo;a`, `cmd/c dir`, `cd..` | The name of the command ends at the first delimiter or `/`. For the commands cmd.exe implements, such as `cd` or `echo`, it also ends at `.`, `:`, `\`, `+`, `[` and `]` |
| `i^f 1==1 echo a` | Carets are removed before cmd.exe looks for a keyword |
| `@@echo a` | The `@` are elements of the command with an empty value, not a part of its name |
| `:a & echo b` | A label hides the rest of its line at the start of a line and after `&` |
| `build && :a & echo b` | Elsewhere, a label is a command that does nothing, and the line goes on at the next operator |
| `build \|\| rem x & echo b` | `rem` hides the rest of its line. It is a comment at the start of a line and after `&`, and elsewhere a command named `rem`, whose argument is the rest of the line |
| `>out.txt (echo a & echo b)` | The redirections in front of a block are its [LeadingRedirections](cref:Meziantou.Framework.Language.Shell.CmdParenthesizedBlockSyntax.LeadingRedirections) |
| `echo 12>out.txt` | The handle of a redirection is a single digit that starts a word, so this writes `12` |
| `^>x out.txt echo a` | Where a redirection can come before the name of a command, an escaped `<` or `>` is one too. Its operator is the whole word, and the next word is the target, so this writes `a` to `out.txt` |
| `>&2echo a` | The handle after `>&` is a single digit, and the text after it goes on with the command |

A label or a `::` comment in a block takes the next line as its command, so an operator on that line is not hidden, even after another label. When that line has no command, cmd.exe rejects the script, which is reported as `SHELL0001`.

The tree is less precise than cmd.exe in these cases:

- A command after a redirection, as in `>out.txt set A=b` or `>out.txt call other.bat`, is always a [ShellCommandSyntax](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax). Look at its name to find `set`, `goto` and `call`.
- A redirection that is not at the end of a `set` stays in the value, and the redirections of a `goto` stay in the text of its label token. The commands after them are not affected.
- What cmd.exe reads between two `%` depends on whether the variable is defined when the line runs. `%A:x=1& echo b%` is read as a reference to `A`, but cmd.exe runs `echo b` when `A` is not defined.
- cmd.exe runs each side of a pipe in another cmd.exe, which reads the text of its commands again after the first one removed the carets. `echo a | echo b ^& echo c` is read as two commands, but cmd.exe also runs `echo c`: look for escaped operators in the arguments of the commands of a pipeline.
- `call` also reads its command again without the carets. `call ^>out.txt echo a` runs `echo a`, but the tree shows a command named `>out.txt`: look for `<` and `>` in the name of a command after `call`.
- The text of the variables is not known, so the operators and commands they hold are not in the tree.

## One tree for every dialect

Every dialect builds the same kind of tree, with node types shared where the shells agree, such as [ShellCommandSyntax](cref:Meziantou.Framework.Language.Shell.ShellCommandSyntax), [ShellPipelineSyntax](cref:Meziantou.Framework.Language.Shell.ShellPipelineSyntax) or [ShellWordSyntax](cref:Meziantou.Framework.Language.Shell.ShellWordSyntax), and node types of their own where they do not:

| Prefix | Nodes |
| --- | --- |
| `Shell…` | Shared by every dialect: commands, pipelines, command lists, words, quoted strings, redirections, assignments, expressions |
| `Posix…` | sh, bash and zsh: `for`, `while`, `case`, functions, here-documents, arithmetic expansions, process substitutions, arrays |
| `Zsh…` | zsh only: `foreach` |
| `PowerShell…` | PowerShell: functions, types and their members, attributes, member access, sub-expressions, `switch` clauses, `do` loops |
| `Cmd…` | cmd: `if`, `for`, `goto`, labels, `set`, parenthesized blocks, `%variable%` references |

[ShellSyntaxVisitor](cref:Meziantou.Framework.Language.Shell.ShellSyntaxVisitor), [ShellSyntaxWalker](cref:Meziantou.Framework.Language.Shell.ShellSyntaxWalker) and [ShellSyntaxRewriter](cref:Meziantou.Framework.Language.Shell.ShellSyntaxRewriter) cover the node types of every dialect, so one walker handles any script.
