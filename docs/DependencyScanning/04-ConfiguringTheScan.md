---
title: Configuring the scan
description: Choose the dependency types, the files, the folders, the scanners and the parallelism of a scan, or read files from another file system.
---

Pass a [ScannerOptions](cref:Meziantou.Framework.DependencyScanning.ScannerOptions) to the scan methods. `null` uses the default options.

<!-- ref:../../samples/DependencyScannerSample/ReadmeExamples.cs;region=DependencyScanner_CustomOptions;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ScannerOptions
{
    // Number of parallel scanning tasks (default: 16)
    DegreeOfParallelism = 8,

    // Recurse into subdirectories (default: true)
    RecurseSubdirectories = true,

    // Filter files to scan (FileSystemEntry is in System.IO.Enumeration)
    ShouldScanFilePredicate = (ref FileSystemEntry entry) => !entry.FileName.StartsWith('.'),

    // Filter directories to recurse into
    ShouldRecursePredicate = (ref FileSystemEntry entry) => entry.FileName is not ("node_modules" or "bin"),

    // Called when a file cannot be read or parsed. The file is skipped and the scan continues.
    OnFileScanFailed = (filePath, exception) => Console.Error.WriteLine($"Cannot scan {filePath}: {exception.Message}"),
};

var dependencies = await DependencyScanner.ScanDirectoryAsync(
    @"C:\MyProject",
    options,
    cancellationToken);
```
<!-- endref -->

The options are frozen when a scan uses them: create new options to change the scanners or the dependency types.

## Choose the dependency types

[IncludedDependencyTypes](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.IncludedDependencyTypes) keeps only some types, and [ExcludedDependencyTypes](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.ExcludedDependencyTypes) removes some:

<!-- ref:../../samples/DependencyScannerSample/ReadmeExamples.cs;region=DependencyScanner_FilterByDependencyType;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ScannerOptions
{
    // Only scan for specific dependency types
    IncludedDependencyTypes = [DependencyType.NuGet, DependencyType.Npm],
};

// Or exclude specific types
var options2 = new ScannerOptions
{
    ExcludedDependencyTypes = [DependencyType.DockerImage],
};
```
<!-- endref -->

The filter makes the scan faster too: a scanner that cannot report any of the requested types does not run.

## Choose the files and the folders

- [ShouldScanFilePredicate](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.ShouldScanFilePredicate) decides whether a file is scanned, and [ShouldRecursePredicate](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.ShouldRecursePredicate) whether a folder is entered. Both receive a `FileSystemEntry` (from `System.IO.Enumeration`) by reference, as in the example above.
- [RecurseSubdirectories](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.RecurseSubdirectories) set to `false` only scans the files of the folder itself.
- Symbolic links and other reparse points to folders are never followed, so a link cannot make the scan loop or leave the root folder. A symbolic link to a file is scanned only when its target is inside the root folder, because updating its dependencies would write to the target.
- The special files of Linux and macOS, such as named pipes, are read as empty files: a scan never waits for another process to write to them.

The same rules apply to the projects associated with a `packages.config` file: a directory scan only reads the projects that it scans. See [packages.config](05-SupportedFiles/02-DotNet.md#packagesconfig).

The predicates run for every file and folder, before any scanner: skipping large folders such as `node_modules`, `bin` or `.git` saves the time of listing them.

## Exclude the files ignored by git

[ExcludeGitIgnoredFiles](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.ExcludeGitIgnoredFiles) skips the files and the folders that git ignores. It makes the scan of a repository with large build outputs, `node_modules` folders or worktrees much faster, because the ignored folders are not listed:

<!-- ref:../../samples/DependencyScannerSample/ReadmeExamples.cs;region=DependencyScanner_ExcludeGitIgnoredFiles;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ScannerOptions
{
    ExcludeGitIgnoredFiles = true,
};
```
<!-- endref -->

- It is `false` by default, as it removes dependencies from the result: `obj/project.assets.json`, which holds the resolved NuGet packages, is usually ignored.
- The rules come from the `.gitignore` files and from the `.git/info/exclude` file. When the scan starts in a subfolder of a repository, the files of the parent folders apply. The global excludes file (`core.excludesFile`) is not read. The case of the names is ignored when the `core.ignorecase` setting of the repository is `true`, as git does.
- The scan fails when a `.gitignore` file exists but cannot be read, instead of scanning the files it ignores.
- A folder that contains a `.git` folder or file, such as a submodule, is another repository with its own rules, unless the repository that contains it ignores it.
- The files that are not in a repository are scanned, and the `.git` folders are not.
- Only the rules are evaluated: a file that git tracks although a rule ignores it is not scanned.
- The rules are case-sensitive on every platform: `packages/` does not exclude a `Packages` folder, although git does when `core.ignoreCase` is set, as it is by default on Windows and macOS.
- The folder you scan is never excluded, even when its parent ignores it.
- The option does not apply to [ScanFileAsync](cref:Meziantou.Framework.DependencyScanning.DependencyScanner.ScanFileAsync) and [ScanFilesAsync](cref:Meziantou.Framework.DependencyScanning.DependencyScanner.ScanFilesAsync), and a directory scan with a custom file system throws a `NotSupportedException` when it is set.

## Parallelism

[DegreeOfParallelism](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.DegreeOfParallelism) is the number of files scanned at the same time. It is 16 by default; `-1` uses the number of processors, and `0` or less than `-1` throws an `ArgumentOutOfRangeException`. Set it to `1` to scan one file at a time, for instance when the `onDependencyFound` callback is not thread-safe.

A directory scan also lists the folders in parallel, with up to 8 tasks in addition to the tasks that scan the files. It lists them with one task when the options have a [ShouldScanFilePredicate](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.ShouldScanFilePredicate), a [ShouldRecursePredicate](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.ShouldRecursePredicate), a [custom scanner](08-CustomScanners.md) or a custom file system, so the code that filters the files is called by one task at a time.

## Choose the scanners

[Scanners](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.Scanners) holds the scanners to run. It contains all the built-in scanners by default. Replace it to run fewer scanners, or add your own:

<!-- ref:../../samples/DependencyScannerSample/ReadmeExamples.cs;region=DependencyScanning_CustomScannerUsage;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ScannerOptions();

// Keep the built-in scanners, and add the custom one
options.Scanners = options.Scanners.Add(new VersionsFileScanner());

var dependencies = await DependencyScanner.ScanDirectoryAsync("C:\\MyProject", options, cancellationToken);
```
<!-- endref -->

Each lock file format has its own scanner, separate from the scanner of the manifest it is generated from. Leave the lock file scanners out to get the declared dependencies only: [BunLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.BunLockFileDependencyScanner), [CargoLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.CargoLockFileDependencyScanner), [ComposerLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.ComposerLockFileDependencyScanner), [GitHubActionsLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.GitHubActionsLockFileDependencyScanner), [GoSumDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.GoSumDependencyScanner), [HelmChartLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.HelmChartLockFileDependencyScanner), [NpmLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.NpmLockFileDependencyScanner), [NuGetLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.NuGetLockFileDependencyScanner), [PnpmLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.PnpmLockFileDependencyScanner), [ProjectAssetsDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.ProjectAssetsDependencyScanner), [PythonLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.PythonLockFileDependencyScanner), [RubyGemLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.RubyGemLockFileDependencyScanner), [SwiftPackageLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.SwiftPackageLockFileDependencyScanner) and [YarnLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.YarnLockFileDependencyScanner). See [Supported files](05-SupportedFiles/01-Overview.md) for the files of each scanner.

## Use another file system

[FileSystem](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.FileSystem) reads and writes the files through an [IFileSystem](cref:Meziantou.Framework.DependencyScanning.IFileSystem), for instance to scan an in-memory copy of a repository:

- `GetFiles(path, "*", searchOption)` lists the files of a folder. It should throw a `DirectoryNotFoundException` when the folder does not exist.
- [OpenRead](cref:Meziantou.Framework.DependencyScanning.IFileSystem.OpenRead) can return a stream that cannot seek: it is read into memory.
- [OpenReadWrite](cref:Meziantou.Framework.DependencyScanning.IFileSystem.OpenReadWrite) must return a seekable stream that supports `SetLength`, as an update rewrites the file in place.

[ShouldScanFilePredicate](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.ShouldScanFilePredicate) and [ShouldRecursePredicate](cref:Meziantou.Framework.DependencyScanning.ScannerOptions.ShouldRecursePredicate) take a `FileSystemEntry`, which only an enumeration of the physical disk provides: a directory scan with a custom file system throws a `NotSupportedException` when they are set. Filter the files in [GetFiles](cref:Meziantou.Framework.DependencyScanning.IFileSystem.GetFiles) instead.
