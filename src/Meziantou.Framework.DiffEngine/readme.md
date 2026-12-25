# Meziantou.Framework.DiffEngine

`Meziantou.Framework.DiffEngine` resolves installed diff tools and provides launch arguments for comparing two files.

This package is designed for snapshot testing scenarios and is API-compatible with the subset needed by:

- `Meziantou.Framework.SnapshotTesting`
- `Meziantou.Framework.InlineSnapshotTesting`

## Supported public API

- `DiffTool` enum
- `DiffTools.TryFindByName(DiffTool, out ResolvedTool?)`
- `DiffTools.TryFindByExtension(string, out ResolvedTool?)`
- `ResolvedTool` (`Name`, `Tool`, `ExePath`, `SupportsText`, `BinaryExtensions`, `CreateStartInfo`, `GetArguments`)

## Example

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

Start the tool with `CreateStartInfo`, not with `ExePath` and `GetArguments`: on Windows, `ExePath` can be a batch file, such
as `code.cmd`, and the arguments of `GetArguments` are not escaped for `cmd.exe`.

## Environment variables

- `DiffEngine_<ToolName>`: override executable detection for one tool (file path or directory).
  When the variable is set but the executable cannot be found, `TryFindByName` throws so the typo is not
  silently ignored, while `TryFindByExtension` skips that tool and keeps looking at the others.
- `DiffEngine_TargetOnLeft=true`: invert generated argument order
