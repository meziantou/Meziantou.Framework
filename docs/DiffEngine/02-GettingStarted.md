---
title: Getting started
description: Install the package, find a diff tool, and start it with the two files to compare.
---

## Install the package

<InstallNuGetPackage Id="Meziantou.Framework.DiffEngine" />

The examples of this documentation omit the `using` directives: they need `using Meziantou.Framework.DiffEngine;`, and `using System.Diagnostics;` to start a process.

## Find a tool by name

[DiffTools.TryFindByName](cref:Meziantou.Framework.DiffEngine.DiffTools.TryFindByName) looks for one tool, and returns it as a [ResolvedTool](cref:Meziantou.Framework.DiffEngine.ResolvedTool) when it is installed:

<!-- ref:../../tests/Meziantou.Framework.DiffEngine.Tests/DiffToolsTests.cs;region=DiffTools_TryFindByName;format=md-fenced-code-block;dedent=true -->
```csharp
if (DiffTools.TryFindByName(DiffTool.VisualStudioCode, out var tool))
{
    // The arguments are "--diff received.json verified.json", escaped for the kind of file ExePath is
    var startInfo = tool.CreateStartInfo("received.json", "verified.json");
    Assert.Contains("--diff", startInfo.Arguments);

    // Start the tool with Process.Start(startInfo)
}
```
<!-- endref -->

[CreateStartInfo](cref:Meziantou.Framework.DiffEngine.ResolvedTool.CreateStartInfo) takes the file with the new content first (here `received.json`), and the file to compare it with, usually the one to update (`verified.json`). The arguments are in the syntax of the tool, here `--diff` for Visual Studio Code. To add your own arguments before them, such as `--wait`, pass them as a third parameter.

[GetArguments](cref:Meziantou.Framework.DiffEngine.ResolvedTool.GetArguments) returns only the arguments, with the quotes that an executable needs. Do not use them to start the tool: on Windows, the file to start can be a batch file, such as `code.cmd` for Visual Studio Code. Windows runs it with `cmd.exe`, which gives a meaning to characters such as `&` and `%`, so a part of a path could run as a command. [CreateStartInfo](cref:Meziantou.Framework.DiffEngine.ResolvedTool.CreateStartInfo) escapes the paths for the kind of file that is started. It throws an `ArgumentException` when a path contains a character that a batch file cannot receive, such as a quote, which no Windows file name contains.

[ResolvedTool](cref:Meziantou.Framework.DiffEngine.ResolvedTool) describes the tool that was found:

| Property | Description |
| --- | --- |
| [Tool](cref:Meziantou.Framework.DiffEngine.ResolvedTool.Tool) | The [DiffTool](cref:Meziantou.Framework.DiffEngine.DiffTool) value |
| [Name](cref:Meziantou.Framework.DiffEngine.ResolvedTool.Name) | The name of the [DiffTool](cref:Meziantou.Framework.DiffEngine.DiffTool) value, such as [VisualStudioCode](cref:Meziantou.Framework.DiffEngine.DiffTool.VisualStudioCode) |
| [ExePath](cref:Meziantou.Framework.DiffEngine.ResolvedTool.ExePath) | The full path of the file to start, which can be a batch file on Windows |
| [SupportsText](cref:Meziantou.Framework.DiffEngine.ResolvedTool.SupportsText) | Whether the tool compares text files |
| [BinaryExtensions](cref:Meziantou.Framework.DiffEngine.ResolvedTool.BinaryExtensions) | The extensions of the binary files the tool compares, such as `.png` or `.docx` |

## Find a tool for a file

[DiffTools.TryFindByExtension](cref:Meziantou.Framework.DiffEngine.DiffTools.TryFindByExtension) looks at every tool installed on the machine and returns the first one that lists the extension in its [BinaryExtensions](cref:Meziantou.Framework.DiffEngine.ResolvedTool.BinaryExtensions), or else the first one that supports text. Then start it with the two files:

<!-- ref:../../samples/Meziantou.Framework.DiffEngine.Samples/Program.cs;region=DiffTools_StartTool;format=md-fenced-code-block;dedent=true -->
```csharp
// A tool that supports this binary extension, or else the first tool that supports text
if (!DiffTools.TryFindByExtension(Path.GetExtension(verifiedFile), out var tool))
{
    Console.WriteLine("No diff tool found");
    return;
}

// The received file holds the new content; the verified file is the one to update
using var process = Process.Start(tool.CreateStartInfo(receivedFile, verifiedFile));
```
<!-- endref -->

- The extension can be written with or without its leading dot (`".png"` or `"png"`), in any case. An empty extension, as `Path.GetExtension` returns for a file without one, selects a text tool.
- The tools are tried in the order of the [DiffTool](cref:Meziantou.Framework.DiffEngine.DiffTool) enumeration. To prefer a tool, look for it with [TryFindByName](cref:Meziantou.Framework.DiffEngine.DiffTools.TryFindByName) first.
- [TryFindByExtension](cref:Meziantou.Framework.DiffEngine.DiffTools.TryFindByExtension) can return a terminal tool, [Vim](cref:Meziantou.Framework.DiffEngine.DiffTool.Vim) or [Neovim](cref:Meziantou.Framework.DiffEngine.DiffTool.Neovim), which needs a console to run in. Check [Tool](cref:Meziantou.Framework.DiffEngine.ResolvedTool.Tool) before starting it from a process that has none, such as a test run.
- Many tools hand the files over to a running instance and exit immediately: the process ending does not mean the user closed the diff.

## Next steps

- [Finding tools](03-FindingTools.md): how the executables are found, and how to override them.
