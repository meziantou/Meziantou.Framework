---
title: Configuring the process
description: Set the arguments, the working directory, the environment variables and the other start options of a process.
---

## Arguments

[WithArguments](cref:Meziantou.Framework.ProcessWrapper.WithArguments) replaces the arguments with the ones you pass, as a list, a span or any `IEnumerable<string>`. Each
string is one argument: spaces, quotes and backslashes reach the process as you wrote them, on every operating system.
You never build a command line yourself.

`ToString` returns the command line, with the arguments quoted when they need it, for logs and error messages:

<!-- ref:../../tests/Meziantou.Framework.ProcessWrapper.Tests/ProcessWrapperTests.cs;region=ProcessWrapper_ToString;format=md-fenced-code-block;dedent=true -->
```csharp
var command = ProcessWrapper.Create("dotnet")
    .WithArguments("build", "My Project.csproj");

// The command line, with the arguments quoted when needed
Assert.Equal(@"dotnet build ""My Project.csproj""", command.ToString());
```
<!-- endref -->

## Batch files on Windows

On Windows, a batch file (`.bat` or `.cmd`) runs through cmd.exe, which reads the command line again: `&`, `|`, `<`,
`>` and `^` start other commands or redirections, and `%NAME%` is replaced by the value of an environment variable. A
bare name can resolve to a batch file: `ProcessWrapper.Create("npm")` runs `npm.cmd`, found through `PATH` and
`PATHEXT`.

[ProcessWrapper](cref:Meziantou.Framework.ProcessWrapper) starts a batch file as `cmd.exe /d /e:on /v:off /s /c ""batch file" arguments"`, with the arguments escaped
for cmd.exe. An argument such as `x&calc.exe`, `"&calc.exe` or `%PATH%` reaches the batch file as one argument, and
runs or expands nothing:

- An argument is quoted unless it only contains ASCII letters, digits and `#$*+-./:?@\_`. A quote inside it is doubled,
  and so are the backslashes before a quote or at the end.
- `%` is written `%%cd:~,%`, which cmd.exe turns back into `%` without expanding a variable.
- `/v:off` disables the delayed expansion of `!NAME!`, and `/d` skips the AutoRun commands of the registry.

What the batch file receives:

- `%*` holds all the arguments. A program that the batch file passes them to, as `npm.cmd` passes them to `node.exe`,
  reads the arguments you wrote, quotes and backslashes included.
- `%1`, `%2`, ... hold one argument each, quoted when needed, and `%~1` removes the quotes. In `%~1`, a quote stays
  doubled (`a"b` gives `a""b`), and so do the backslashes before a quote or at the end (`C:\dir\` gives `C:\dir\\`).
- The batch file still has to read its arguments with care: a line such as `echo %~1` makes cmd.exe interpret the
  value again, and so does `%1` once the batch file enables the delayed expansion.

A line break or a null character cannot reach a batch file: cmd.exe ends the command at a line break. Starting a batch
file with such an argument throws an `ArgumentException`, and no process starts. A quote in the path of the batch file
throws too.

A file is a batch file when the name passed to Windows ends with `.bat` or `.cmd`, in any case, as Windows decides.
The trailing dots and spaces that Windows ignores are ignored too (`run.cmd. `). A short 8.3 name of an existing file,
such as `RUN~1.CMD`, is replaced by the long name before the process starts, so the long name decides: the short name
of `run.cmdx` ends with `.CMD`, but the process starts `run.cmdx`, which Windows does not run through cmd.exe.

The escaping applies to [ExecuteAsync](cref:Meziantou.Framework.ProcessWrapper.ExecuteAsync), [ExecuteBufferedAsync](cref:Meziantou.Framework.ProcessWrapper.ExecuteBufferedAsync) and [StartAndForget](cref:Meziantou.Framework.ProcessWrapper.StartAndForget). The command line that
[ToString](cref:Meziantou.Framework.ProcessWrapper.ToString), the results and the exceptions show is the batch file and its arguments, not the command line of
cmd.exe. A process factory and a start-info interceptor receive the batch file and its arguments too: the escaping
happens when [SystemProcessFactory](cref:Meziantou.Framework.SystemProcessFactory) starts the process. A command line that an interceptor writes to
`ProcessStartInfo.Arguments` is passed as it is. When an interceptor sets `ProcessStartInfo.UseShellExecute` to `true`
for a batch file that has arguments, starting it throws an `InvalidOperationException`: the shell runs the batch file
through cmd.exe too, but it receives a command line, so the arguments cannot be escaped.

## Working directory

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_WorkingDirectory;format=md-fenced-code-block;dedent=true -->
```csharp
await ProcessWrapper.Create("git")
    .WithArguments("status")
    .WithWorkingDirectory("/path/to/repo")
    .ExecuteAsync();
```
<!-- endref -->

The executable is looked up in the directories of `PATH`, not in the working directory, so a file in the working
directory cannot replace the command `PATH` finds for the same name. Windows usually searches the current directory
first; [ProcessWrapper](cref:Meziantou.Framework.ProcessWrapper) does not, on any operating system. When the working directory is trusted and the executable
lives there, opt in with [WithSearchWorkingDirectory](cref:Meziantou.Framework.ProcessWrapper.WithSearchWorkingDirectory):

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_SearchWorkingDirectory;format=md-fenced-code-block;dedent=true -->
```csharp
await ProcessWrapper.Create("run.sh")
    .WithWorkingDirectory("/path/to/scripts")
    .WithSearchWorkingDirectory()
    .ExecuteAsync();
```
<!-- endref -->

## Environment variables

The process inherits the environment variables of the current process. Change them with a callback or a dictionary:

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_EnvironmentVariables;format=md-fenced-code-block;dedent=true -->
```csharp
// Using callback
await ProcessWrapper.Create("my-app")
    .WithEnvironmentVariables(env => env
        .Set("MY_VAR", "value")
        .Remove("UNWANTED_VAR"))
    .ExecuteAsync();

// Using dictionary (null removes the variable)
await ProcessWrapper.Create("my-app")
    .WithEnvironmentVariables(new Dictionary<string, string?>
    {
        ["MY_VAR"] = "value",
        ["UNWANTED_VAR"] = null,
    })
    .ExecuteAsync();
```
<!-- endref -->

- [Set](cref:Meziantou.Framework.ProcessWrapperEnvironmentVariables.Set) adds or replaces a variable, and [Remove](cref:Meziantou.Framework.ProcessWrapperEnvironmentVariables.Remove) removes it. In the dictionary, a `null` value removes the variable.
- Successive calls accumulate: each one changes the variables left by the previous ones.

## Windows credentials

On Windows, `WithCredentials(userName, password, domain)` starts the process as another user. The password is a
`string` or a `SecureString`, and the user name can be in the `user@domain` format when you do not pass a domain.
[WithUseCredentialsForNetworkingOnly](cref:Meziantou.Framework.ProcessWrapper.WithUseCredentialsForNetworkingOnly) uses the credentials for network access only, like `runas /netonly`.

## Options of .NET 11

When the application targets .NET 11, more options are available:

| Method | Effect | Platforms |
| --- | --- | --- |
| [WithKillOnParentExit](cref:Meziantou.Framework.ProcessWrapper.WithKillOnParentExit) | Kills the process when the current process exits | Windows, Linux, Android |
| [WithStartDetached](cref:Meziantou.Framework.ProcessWrapper.WithStartDetached) | Detaches the process from the current process | All |
| [WithStartSuspended](cref:Meziantou.Framework.ProcessWrapper.WithStartSuspended) | Starts the process suspended | Windows, macOS |
| [StartAndForget](cref:Meziantou.Framework.ProcessWrapper.StartAndForget) | Starts the process without tracking it and returns its id | All but iOS and tvOS |

[StartAndForget](cref:Meziantou.Framework.ProcessWrapper.StartAndForget) throws an `InvalidOperationException` when the command has output targets, an input source or
[resource limits](08-ResourceLimits.md): nothing would read or apply them once the process is started.
