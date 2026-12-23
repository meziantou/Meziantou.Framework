---
title: Quoting arguments
description: Build a command line that a Windows program or cmd.exe splits back into the original arguments.
---

A Windows program receives its command line as a single string, which it splits into arguments. An argument that contains a space, a quote or a backslash before a quote must be quoted and escaped, or the program receives different arguments. `cmd.exe` adds its own special characters, such as `&` and `|`: an unescaped `&` runs a second command.

## Quote arguments

<!-- ref:../../tests/Meziantou.Framework.CommandLineTests/CommandLineBuilderTests.cs;region=CommandLineBuilder_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
// Quote a single argument for standard Windows applications
var arg = CommandLineBuilder.WindowsQuotedArgument(@"path with spaces\file.txt");
Assert.Equal(@"""path with spaces\file.txt""", arg);

// Quote multiple arguments
var args = CommandLineBuilder.WindowsQuotedArguments("arg1", "path with spaces", "normal");
Assert.Equal(@"arg1 ""path with spaces"" normal", args);

// Quote for the command line of cmd.exe /c (handles special characters like &, |, ^, etc.)
var cmdArg = CommandLineBuilder.WindowsCmdArgument(@"malicious argument"" & whoami");
Assert.Equal(@"^""malicious argument\^"" ^& whoami^""", cmdArg);

var cmdArgs = CommandLineBuilder.WindowsCmdArguments("echo", "Hello & Goodbye");
Assert.Equal(@"echo ^""Hello ^& Goodbye^""", cmdArgs);

// Quote for a command written in a batch file, where % is escaped differently
var batchArgs = CommandLineBuilder.WindowsBatchFileArguments("echo", "100%");
Assert.Equal(@"echo ^""100%%^""", batchArgs);
```
<!-- endref -->

- [WindowsQuotedArgument](cref:Meziantou.Framework.CommandLineBuilder.WindowsQuotedArgument) quotes one argument for a program that splits its command line with the standard Windows rules, and [WindowsQuotedArguments](cref:Meziantou.Framework.CommandLineBuilder.WindowsQuotedArguments) quotes several and joins them with spaces.
- [WindowsCmdArgument](cref:Meziantou.Framework.CommandLineBuilder.WindowsCmdArgument) and [WindowsCmdArguments](cref:Meziantou.Framework.CommandLineBuilder.WindowsCmdArguments) also escape the characters that `cmd.exe` interprets: `(`, `)`, `%`, `!`, `^`, `"`, `<`, `>`, `&` and `|`. Use them for the command line of `cmd.exe /c`.
- [WindowsBatchFileArgument](cref:Meziantou.Framework.CommandLineBuilder.WindowsBatchFileArgument) and [WindowsBatchFileArguments](cref:Meziantou.Framework.CommandLineBuilder.WindowsBatchFileArguments) escape the same characters. Use them for a command written in a batch file (`.bat` or `.cmd`).

The methods that take one argument return `null` when it is `null`.

## Choose the method

| The command line is | Method |
| --- | --- |
| Given to a program, without `cmd.exe` | [WindowsQuotedArguments](cref:Meziantou.Framework.CommandLineBuilder.WindowsQuotedArguments) |
| Given to `cmd.exe /c` | [WindowsCmdArguments](cref:Meziantou.Framework.CommandLineBuilder.WindowsCmdArguments) |
| Written in a batch file | [WindowsBatchFileArguments](cref:Meziantou.Framework.CommandLineBuilder.WindowsBatchFileArguments) |

The last two are not interchangeable: `cmd.exe` does not read `%` the same way on its command line and in a batch file. With the wrong method, an argument that contains `%` is changed, and can be replaced with the value of an environment variable.

## Run a program with cmd.exe

Escape only the arguments. Write the path of the program between plain quotes: `cmd.exe` ends the name of the program at the first space that is not between plain quotes, and these methods write `^"`.

<!-- ref:../../tests/Meziantou.Framework.CommandLineTests/CommandLineBuilderTests.cs;region=CommandLineBuilder_CmdCommand;format=md-fenced-code-block;dedent=true -->
```csharp
var program = @"C:\Program Files\App\app.exe";
var arguments = CommandLineBuilder.WindowsCmdArguments("--title", "R&D report");

// The arguments of cmd.exe, for instance for ProcessStartInfo.Arguments
var command = $"/d /e:on /v:off /s /c \"\"{program}\" {arguments}\"";
Assert.Equal(@"/d /e:on /v:off /s /c """"C:\Program Files\App\app.exe"" --title ^""R^&D report^""""", command);
```
<!-- endref -->

- `/s` makes `cmd.exe` remove exactly the first and the last quote of the command, so the quotes around the whole command are required.
- `/d`, `/e:on` and `/v:off` ignore the `AutoRun` commands, enable the command extensions and disable delayed expansion, whatever the settings of the machine are.
- A `%` in the path of the program is escaped as in an argument: `%%cd:~,%` for `cmd.exe /c`, `%%` in a batch file.

## The escaping rules

<!-- ref:../../tests/Meziantou.Framework.CommandLineTests/CommandLineBuilderTests.cs;region=CommandLineBuilder_EscapingRules;format=md-fenced-code-block;dedent=true -->
```csharp
// An argument without spaces, tabs, line feeds or quotes is returned as is
Assert.Equal("simple", CommandLineBuilder.WindowsQuotedArgument("simple"));

// An empty argument is quoted, so the program still receives it
Assert.Equal(@"""""", CommandLineBuilder.WindowsQuotedArgument(""));

// Quotes are escaped with a backslash
Assert.Equal(@"""say \""hi\""""", CommandLineBuilder.WindowsQuotedArgument(@"say ""hi"""));

// Backslashes are doubled only when they precede a quote, including the closing quote
Assert.Equal(@"""C:\Program Files\\""", CommandLineBuilder.WindowsQuotedArgument(@"C:\Program Files\"));
```
<!-- endref -->

- An argument is quoted only when it is empty or contains a space, a tab, a line feed, a vertical tab or a quote.
- Inside quotes, a quote is preceded by a backslash. Backslashes are doubled only when they precede a quote, including the closing quote, so a folder path that ends with a backslash keeps its last backslash.

For `cmd.exe`, every special character except `%` is prefixed with `^`, including the quotes added around the argument:

<!-- ref:../../tests/Meziantou.Framework.CommandLineTests/CommandLineBuilderTests.cs;region=CommandLineBuilder_CmdEscaping;format=md-fenced-code-block;dedent=true -->
```csharp
// cmd.exe special characters are prefixed with ^, including the quotes that delimit the argument
Assert.Equal(@"^""R^&D ^(draft^)^""", CommandLineBuilder.WindowsCmdArgument("R&D (draft)"));
Assert.Equal(@"^""R^&D ^(draft^)^""", CommandLineBuilder.WindowsBatchFileArgument("R&D (draft)"));

// ^ does not escape %, and the escape is not the same on the command line and in a batch file
Assert.Equal(@"^""100%%cd:~,%^""", CommandLineBuilder.WindowsCmdArgument("100%"));
Assert.Equal(@"^""100%%^""", CommandLineBuilder.WindowsBatchFileArgument("100%"));

// An argument without any special character is returned as is
Assert.Equal("report.txt", CommandLineBuilder.WindowsCmdArgument("report.txt"));

// cmd.exe cannot escape a line break
Assert.Throws<ArgumentException>(() => CommandLineBuilder.WindowsCmdArgument("first line\nsecond line"));
```
<!-- endref -->

`%` becomes `%%` in a batch file. This escape does not exist on the command line of `cmd.exe /c`, so `%` is followed by `%cd:~,%`, an expression that `cmd.exe` always replaces with an empty text.

## What cmd.exe cannot receive

The `cmd.exe` methods throw an `ArgumentException` when an argument contains a line feed, a carriage return or a null character: `cmd.exe` has no way to escape them. [WindowsBatchFileArgument](cref:Meziantou.Framework.CommandLineBuilder.WindowsBatchFileArgument) also rejects Ctrl+Z (`U+001A`), which `cmd.exe` reads as a line break in a batch file.

`cmd.exe /c` does not run a command longer than 8191 characters: it fails with "The command line is too long". The methods do not check the length.

The methods do not protect an argument in these cases:

- **Delayed expansion** (`cmd.exe /v:on` or `setlocal EnableDelayedExpansion`): `!NAME!` is replaced with the value of the variable, and a batch file loses a single `!`. It is disabled by default.
- **The command is itself a `.bat` or `.cmd` file**: `cmd.exe` reads the argument a second time where the file uses it (`%1`, `%*`), and nothing escapes it for this second read. An argument that contains a quote can then run another command: do not pass an argument that you do not control to a batch file.
- **`call`** in a batch file: `cmd.exe` also reads the rest of the line twice.
- **The body of a `for` loop**: the text of the argument that looks like the variable of the loop, such as `%a`, is replaced.

`cmd.exe` reads a batch file with the active code page of the console. When an argument contains characters that are not ASCII, write the file in UTF-8 without a byte order mark, and start it with `@chcp 65001 >nul`. Do not write it with an encoding such as `Encoding.GetEncoding(1252)`: it replaces the characters it does not support with similar ones, so the full-width quote `U+FF02` becomes a quote that is not escaped, and the argument can run another command.

## When to use it

Use these methods when an API takes the whole command line as one string: a `ProcessStartInfo.Arguments` value, a command line written to a script or a configuration file, or a command line shown to the user.

The rules are the ones of Windows. On Linux and macOS, a process receives an array of arguments and no quoting is needed: pass the arguments one by one, for instance with `ProcessStartInfo.ArgumentList`. To run processes, the `Meziantou.Framework.ProcessWrapper` package takes the arguments as a list: see [Getting started with ProcessWrapper](../ProcessWrapper/02-GettingStarted.md).
