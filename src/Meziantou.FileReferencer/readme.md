# Meziantou.FileReferencer

`Meziantou.FileReferencer` is a .NET tool that inserts the content of local or remote files into your files, and keeps it up to date. Use it to share files between repositories, or to copy code examples from tests into your documentation.

## Install

```bash
dotnet tool install --global Meziantou.FileReferencer
```

## Example

Add markers in comments. The reference is a relative path or an HTTP(S) URL:

```csharp
// ref:https://example.com/LICENSE.txt
// endref
```

Run the tool on a file or a folder to insert the content between the markers:

```bash
Meziantou.FileReferencer .
```

Copy a region of a C# file into a Markdown code block:

```markdown
<!-- ref:../tests/ExampleTests.cs;region=BasicUsage;format=md-fenced-code-block;dedent=true -->
<!-- endref -->
```

Check in CI that the references are up to date, without modifying the files:

```bash
Meziantou.FileReferencer . --check --git-tracked-only
```

See the [documentation](https://framework.meziantou.net/file-referencer/) for the reference options, the C# XML documentation comments, `FileReferences.json` and the integration with Renovate.

<!-- help -->
## Help

```
Description:
  Update references

Usage:
  Meziantou.FileReferencer <path>... [options]

Arguments:
  <path>  The file or folder to update

Options:
  --recurse                              Recurse into subfolders [default: true]
  --end-of-line <as-is|auto|cr|lf|crlf>  Update end of line characters in the remote file. Allowed value: as-is, auto, cr, lf, crlf [default: Auto]
  --check                                Check that all references are up to date without modifying files. Exit with a non-zero exit code if a file is not up to date
  --exclude <exclude>                    Skip the files and folders matching the pattern (.gitignore syntax, relative to the current directory). Can be specified multiple times
  --git-tracked-only                     Only process files tracked by Git. Untracked and ignored files are skipped
  --root <folder>                        The folder that contains the files the tool can read and write. By default, the Git repository that contains the file
  -?, -h, --help                         Show help and usage information
  --version                              Show version information
```
<!-- help -->