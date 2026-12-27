using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework.DependencyScanning.Internals;
using Meziantou.Framework.DependencyScanning.Scanners;
using Meziantou.Framework.Globbing;
using Meziantou.Framework;
using Meziantou.Xunit;

namespace Meziantou.Framework.DependencyScanning.Tests;

public sealed class DependencyScannerTests
{
    private readonly ITestOutputHelper _testOutputHelper;

    public DependencyScannerTests(ITestOutputHelper testOutputHelper)
    {
        _testOutputHelper = testOutputHelper;
    }

    [Fact]
    public async Task LargeDirectory()
    {
        var stopwatch = ValueStopwatch.StartNew();
        await using var directory = TemporaryDirectory.Create();
        const int FileCount = 10_000;
        for (var i = 0; i < FileCount; i++)
        {
            await File.WriteAllTextAsync(directory.GetFullPath($"text{i.ToStringInvariant()}.txt"), "", XunitCancellationToken);
        }

        _testOutputHelper.WriteLine("File generated in " + stopwatch.GetElapsedTime());
        stopwatch = ValueStopwatch.StartNew();

        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { Scanners = [new DummyScanner()] }, XunitCancellationToken);
        _testOutputHelper.WriteLine("File scanned in " + stopwatch.GetElapsedTime());
        Assert.Equal(FileCount, items.Count);
    }

    [Fact]
    public async Task LargeDirectory_NoScannerMatch()
    {
        var stopwatch = ValueStopwatch.StartNew();
        await using var directory = TemporaryDirectory.Create();
        const int FileCount = 10_000;
        for (var i = 0; i < FileCount; i++)
        {
            await File.WriteAllTextAsync(directory.GetFullPath($"text{i.ToStringInvariant()}.txt"), "", XunitCancellationToken);
        }

        _testOutputHelper.WriteLine("File generated in " + stopwatch.GetElapsedTime());
        stopwatch = ValueStopwatch.StartNew();

        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { Scanners = [new DummyScannerNeverMatch()] }, XunitCancellationToken);
        _testOutputHelper.WriteLine("File scanned in " + stopwatch.GetElapsedTime());
        Assert.Empty(items);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReportScanException(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        string filePath = directory.GetFullPath("text.txt");
        await File.WriteAllTextAsync(filePath, "", XunitCancellationToken);

        foreach (var scanner in new DependencyScanner[] { new ShouldScanThrowScanner(), new ScanThrowScanner() })
        {
            // By default, the file is skipped and the scan succeeds
            var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { DegreeOfParallelism = degreeOfParallelism, Scanners = [scanner] }, XunitCancellationToken);
            Assert.Empty(items);

            var failures = new ConcurrentQueue<(string FilePath, Exception Exception)>();
            var options = new ScannerOptions
            {
                DegreeOfParallelism = degreeOfParallelism,
                Scanners = [scanner],
                OnFileScanFailed = (path, exception) => failures.Enqueue((path, exception)),
            };
            await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, onDependencyFound: _ => { }, XunitCancellationToken);

            var failure = Assert.Single(failures);
            Assert.Equal(filePath, failure.FilePath);
            Assert.IsType<InvalidOperationException>(failure.Exception);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReportScanException_CallbackThrows_StopsTheScan(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath($"text.txt"), "", XunitCancellationToken);

        foreach (var scanner in new DependencyScanner[] { new ShouldScanThrowScanner(), new ScanThrowScanner() })
        {
            var options = new ScannerOptions
            {
                DegreeOfParallelism = degreeOfParallelism,
                Scanners = [scanner],
                OnFileScanFailed = (path, exception) => throw new DependencyScannerException("Cannot scan " + path, exception),
            };

            var exception = await Assert.ThrowsAsync<DependencyScannerException>(async () =>
            {
                foreach (var item in await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken))
                {
                }
            });
            Assert.IsType<InvalidOperationException>(exception.InnerException);
        }
    }

    [Fact]
    public async Task ReportScanException_LargeDirectory_FailsFast()
    {
        await using var directory = TemporaryDirectory.Create();
        const int FileCount = 10_050;
        for (var i = 0; i < FileCount; i++)
        {
            await File.WriteAllTextAsync(directory.GetFullPath($"text{i.ToStringInvariant()}.txt"), "", XunitCancellationToken);
        }

        var scanner = new CountingScanThrowScanner();
        var options = new ScannerOptions
        {
            DegreeOfParallelism = 2,
            Scanners = [scanner],
            OnFileScanFailed = (path, exception) => throw new DependencyScannerException("Cannot scan " + path, exception),
        };
        var scanTask = DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, onDependencyFound: _ => { }, XunitCancellationToken);

        await Assert.ThrowsAsync<DependencyScannerException>(() => scanTask.WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken));
        Assert.True(scanner.ScanCount < FileCount, $"The scan should stop after the first failure, but {scanner.ScanCount.ToStringInvariant()} files were scanned");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ScanDirectory_FileThatCannotBeScanned_IsSkipped(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        string validFile1 = directory.CreateEmptyFile("valid1.txt");
        string invalidFile = directory.CreateEmptyFile("invalid.txt");
        string validFile2 = directory.CreateEmptyFile("valid2.txt");

        var failures = new ConcurrentQueue<(string FilePath, Exception Exception)>();
        var options = new ScannerOptions
        {
            DegreeOfParallelism = degreeOfParallelism,
            Scanners = [new ThrowOnFileNameScanner("invalid.txt")],
            OnFileScanFailed = (path, exception) => failures.Enqueue((path, exception)),
        };
        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);

        Assert.Equal([invalidFile, validFile1, validFile2], items.Select(item => item.VersionLocation!.FilePath).Order(StringComparer.Ordinal));
        var failure = Assert.Single(failures);
        Assert.Equal(invalidFile, failure.FilePath);
        Assert.IsType<FormatException>(failure.Exception);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ScanDirectory_FileThatCannotBeOpened_IsSkipped(int degreeOfParallelism)
    {
        var fileSystem = new InMemoryFileSystem();
        fileSystem.AddFile("/repo/valid.txt", "");
        fileSystem.AddFile("/repo/locked.txt", "");
        fileSystem.AddUnreadableFile("/repo/locked.txt");

        var failures = new ConcurrentQueue<(string FilePath, Exception Exception)>();
        var options = new ScannerOptions
        {
            DegreeOfParallelism = degreeOfParallelism,
            FileSystem = fileSystem,
            Scanners = [new ReadContentScanner()],
            OnFileScanFailed = (path, exception) => failures.Enqueue((path, exception)),
        };
        var items = await DependencyScanner.ScanDirectoryAsync("/repo", options, XunitCancellationToken);
        var fileItems = await DependencyScanner.ScanFilesAsync("/repo", ["/repo/valid.txt", "/repo/locked.txt", "/repo/missing.txt"], options, XunitCancellationToken);

        Assert.Equal("/repo/valid.txt", Assert.Single(items).VersionLocation!.FilePath);
        Assert.Equal("/repo/valid.txt", Assert.Single(fileItems).VersionLocation!.FilePath);
        Assert.Equal(["/repo/locked.txt", "/repo/locked.txt", "/repo/missing.txt"], failures.Select(failure => failure.FilePath).Order(StringComparer.Ordinal));
        Assert.Equal(2, failures.Count(failure => failure.Exception is UnauthorizedAccessException));
        Assert.Single(failures, failure => failure.Exception is FileNotFoundException);
    }

    [Fact]
    public async Task ScanFile_ScannerFails_ReturnsTheDependenciesFoundBeforeTheFailure()
    {
        await using var directory = TemporaryDirectory.Create();
        string filePath = directory.CreateEmptyFile("invalid.txt");

        var failures = new ConcurrentQueue<(string FilePath, Exception Exception)>();
        var options = new ScannerOptions
        {
            Scanners = [new DummyScanner(), new ThrowOnFileNameScanner("invalid.txt"), new DummyScanner()],
            OnFileScanFailed = (path, exception) => failures.Enqueue((path, exception)),
        };
        var items = await DependencyScanner.ScanFileAsync(directory.FullPath, filePath, options, XunitCancellationToken);
        var inMemoryItems = await DependencyScanner.ScanFileAsync(directory.FullPath, filePath, [], options.Scanners, XunitCancellationToken);

        // The first scanner and the failing one reported a dependency before the failure. The last scanner is skipped.
        Assert.Equal(2, items.Count);
        Assert.Equal(2, inMemoryItems.Count);
        var failure = Assert.Single(failures);
        Assert.Equal(filePath, failure.FilePath);
        Assert.IsType<FormatException>(failure.Exception);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ScanDirectory_DependencyFoundCallbackThrows_StopsTheScan(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("file.txt");

        var failures = new ConcurrentQueue<(string FilePath, Exception Exception)>();
        var options = new ScannerOptions
        {
            DegreeOfParallelism = degreeOfParallelism,
            Scanners = [new DummyScanner()],
            OnFileScanFailed = (path, exception) => failures.Enqueue((path, exception)),
        };

        await Assert.ThrowsAsync<FormatException>(() => DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, onDependencyFound: _ => throw new FormatException(), XunitCancellationToken));
        await Assert.ThrowsAsync<FormatException>(() => DependencyScanner.ScanFilesAsync(directory.FullPath, [directory.GetFullPath("file.txt")], options, onDependencyFound: _ => throw new FormatException(), XunitCancellationToken));
        Assert.Empty(failures);
    }

    [Fact]
    public async Task ScanDirectory_MissingDirectory_ReturnsFaultedTask()
    {
        await using var directory = TemporaryDirectory.Create();
        var missingDirectory = directory.GetFullPath("missing");

        var task = DependencyScanner.ScanDirectoryAsync(missingDirectory, new ScannerOptions { Scanners = [new DummyScanner()] }, onDependencyFound: _ => { }, XunitCancellationToken);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => task);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ScanDirectory_DoesNotFollowDirectorySymbolicLinks(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        await using var outsideDirectory = TemporaryDirectory.Create();
        string file = directory.CreateEmptyFile("sub/file.txt");
        outsideDirectory.CreateEmptyFile("outside.txt");

        // Two links to the root made the scan grow exponentially, and a link to another directory left the root
        CreateSymbolicLinkOrSkip(() => Directory.CreateSymbolicLink(directory.GetFullPath("self1"), directory.FullPath));
        CreateSymbolicLinkOrSkip(() => Directory.CreateSymbolicLink(directory.GetFullPath("sub/self2"), ".."));
        CreateSymbolicLinkOrSkip(() => Directory.CreateSymbolicLink(directory.GetFullPath("outside"), outsideDirectory.FullPath));

        var options = new ScannerOptions { DegreeOfParallelism = degreeOfParallelism, Scanners = [new DummyScanner()] };
        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken).WaitAsync(TimeSpan.FromMinutes(1), XunitCancellationToken);

        Assert.Equal(file, Assert.Single(items).VersionLocation!.FilePath);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ScanDirectory_SymbolicLinkToFile_IsOnlyScannedWhenItsTargetIsInTheRootDirectory(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        await using var outsideDirectory = TemporaryDirectory.Create();
        string target = directory.CreateEmptyFile("target.txt");
        string outsideTarget = outsideDirectory.CreateEmptyFile("outside.txt");
        string insideLink = directory.GetFullPath("sub/inside-link.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(insideLink)!);

        // Windows cannot follow a relative link written with '/', so the target uses the platform separator
        CreateSymbolicLinkOrSkip(() => File.CreateSymbolicLink(insideLink, Path.Combine("..", "target.txt")));
        CreateSymbolicLinkOrSkip(() => File.CreateSymbolicLink(directory.GetFullPath("outside-link.txt"), outsideTarget));
        CreateSymbolicLinkOrSkip(() => File.CreateSymbolicLink(directory.GetFullPath("link-to-link.txt"), directory.GetFullPath("outside-link.txt")));
        CreateSymbolicLinkOrSkip(() => File.CreateSymbolicLink(directory.GetFullPath("dangling-link.txt"), "missing.txt"));

        var failures = new ConcurrentQueue<(string FilePath, Exception Exception)>();
        var options = new ScannerOptions
        {
            DegreeOfParallelism = degreeOfParallelism,
            Scanners = [new ReadContentScanner()],
            OnFileScanFailed = (path, exception) => failures.Enqueue((path, exception)),
        };
        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);

        Assert.Equal(new[] { insideLink, target }.Order(StringComparer.Ordinal), items.Select(item => item.VersionLocation!.FilePath).Order(StringComparer.Ordinal));

        // A dangling link inside the root is enumerated, but cannot be read
        var failure = Assert.Single(failures);
        Assert.Equal(directory.GetFullPath("dangling-link.txt"), failure.FilePath);
        Assert.IsType<FileNotFoundException>(failure.Exception);
    }

    [Theory, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ScanDirectory_NamedPipe_IsNotRead(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath("a.dockerfile"), "FROM node:18", XunitCancellationToken);
        using (var process = System.Diagnostics.Process.Start("mkfifo", [directory.GetFullPath("Dockerfile"), directory.GetFullPath("x.yml"), directory.GetFullPath("a.csproj")]))
        {
            await process.WaitForExitAsync(XunitCancellationToken);
            Assert.Equal(0, process.ExitCode);
        }

        File.CreateSymbolicLink(directory.GetFullPath("link.dockerfile"), "Dockerfile");

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        cancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(30));
        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { DegreeOfParallelism = degreeOfParallelism }, cancellationTokenSource.Token)
            .WaitAsync(TimeSpan.FromSeconds(60), XunitCancellationToken);

        Assert.Equal("node", Assert.Single(items).Name);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task InvalidFiles_AreReportedOnce_AndTheOtherFilesAreScanned(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        string[] invalidFiles = ["package.json", "global.json", "a.csproj", "packages.config", "compose.yml", "azure-pipelines.yml", ".github/workflows/ci.yml", "Chart.yaml", "pnpm-lock.yaml", "pnpm-workspace.yaml", "Pipfile.lock", "Package.resolved", "pom.xml", "yarn.lock"];
        foreach (var file in invalidFiles)
        {
            var path = directory.GetFullPath(file);
            Directory.CreateDirectory(path.Parent);
            var content = Path.GetExtension(file) switch
            {
                ".json" or ".resolved" => """{ "dependencies": { "a": "1.0.0", """,
                ".csproj" or ".config" or ".xml" => "<Project><ItemGroup>",
                ".lock" => file is "yarn.lock" ? "__metadata:\n  version: 8\na: [1, 2" : """{ "default": { """,
                _ => "a: [1, 2",
            };
            await File.WriteAllTextAsync(path, content, XunitCancellationToken);
        }

        // A file that any YAML file could be, such as the template of a Helm chart, is not reported
        await File.WriteAllTextAsync(directory.GetFullPath("template.yaml"), "apiVersion: v1\nkind: Pod\ncontainers: {{- if .Values.a }}\n{{ end }}", XunitCancellationToken);
        await File.WriteAllTextAsync(directory.GetFullPath("manifest.yaml"), "apiVersion: v1\nkind: Pod\ncontainers: [1, 2", XunitCancellationToken);
        await File.WriteAllTextAsync(directory.GetFullPath("Dockerfile"), "FROM node:18", XunitCancellationToken);

        var failures = new ConcurrentQueue<string>();
        var options = new ScannerOptions
        {
            DegreeOfParallelism = degreeOfParallelism,
            OnFileScanFailed = (path, _) => failures.Enqueue(Path.GetRelativePath(directory.FullPath, path).Replace('\\', '/')),
        };
        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);

        Assert.Equal("node", Assert.Single(items).Name);
        Assert.Equal(invalidFiles.Order(StringComparer.Ordinal), failures.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task InvalidFile_CallbackThrows_StopsTheScan()
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath("package.json"), "{", XunitCancellationToken);
        var callCount = 0;
        var options = new ScannerOptions
        {
            OnFileScanFailed = (path, exception) =>
            {
                callCount++;
                throw new DependencyScannerException("Cannot scan " + path, exception);
            },
        };

        await Assert.ThrowsAsync<DependencyScannerException>(() => DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken));
        Assert.Equal(1, callCount);
    }

    [Fact]
    public async Task XmlFileThatDeclaresUtf7_IsScanned()
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath("a.csproj"), """<?xml version="1.0" encoding="utf-7"?><Project><ItemGroup><PackageReference Include="A" Version="1.0.0" /></ItemGroup></Project>""", XunitCancellationToken);

        var failures = new ConcurrentQueue<Exception>();
        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { OnFileScanFailed = (_, exception) => failures.Enqueue(exception) }, XunitCancellationToken);

        Assert.Empty(failures);
        Assert.Equal("A", Assert.Single(items).Name);
    }

    [Theory]
    [InlineData("app.cs", "#:package Foo Version=1.0.0 VersionOverride=2.0.0\n", "#:package Bar.Baz Version=1.0.1 VersionOverride=2.0.10\n")]
    [InlineData("a.csproj", "<Project><ItemGroup><PackageReference Include=\"Foo\" Version=\"1.0.0\" VersionOverride=\"2.0.0\" /></ItemGroup></Project>", "<Project><ItemGroup><PackageReference Include=\"Bar.Baz\" Version=\"1.0.1\" VersionOverride=\"2.0.10\" /></ItemGroup></Project>")]
    public async Task UpdateDependenciesReadFromTheSameName(string fileName, string content, string expected)
    {
        await using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath(fileName);
        await File.WriteAllTextAsync(path, content, XunitCancellationToken);

        var dependencies = (await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options: null, XunitCancellationToken)).OrderBy(dependency => dependency.Version, StringComparer.Ordinal).ToArray();
        Assert.Equal(["1.0.0", "2.0.0"], dependencies.Select(dependency => dependency.Version));

        // The name is written once, so renaming it through one dependency renames the other one
        await dependencies[0].UpdateNameAsync("Bar", XunitCancellationToken);
        await dependencies[1].UpdateNameAsync("Bar.Baz", XunitCancellationToken);
        await dependencies[0].UpdateVersionAsync("1.0.1", XunitCancellationToken);
        await dependencies[1].UpdateVersionAsync("2.0.10", XunitCancellationToken);

        Assert.Equal(expected, await File.ReadAllTextAsync(path, XunitCancellationToken));
    }

    [Fact]
    public async Task UnreadableYamlFile_IsReported()
    {
        await using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("compose.yml");
        await File.WriteAllTextAsync(path, "services: { a: { image: node:18 } }", XunitCancellationToken);

        var failures = new ConcurrentQueue<(string FilePath, Exception Exception)>();
        await using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Empty(await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { OnFileScanFailed = (path, exception) => failures.Enqueue((path, exception)) }, XunitCancellationToken));
        }

        var failure = Assert.Single(failures);
        Assert.Equal(path, failure.FilePath);
        Assert.IsType<IOException>(failure.Exception);
    }

    [Theory]
    [InlineData("compose.yml")]
    [InlineData("a.csproj")]
    [InlineData("package.json")]
    public async Task CancellationWhileReadingAFile_StopsTheScan(string fileName)
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        await using var stream = new CancelOnReadMemoryStream(cancellationTokenSource);
        var failures = new ConcurrentQueue<Exception>();
        var options = new ScannerOptions { FileSystem = new SingleStreamFileSystem(stream), OnFileScanFailed = (_, exception) => failures.Enqueue(exception) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DependencyScanner.ScanFileAsync("/root", "/root/" + fileName, options, cancellationTokenSource.Token));
        Assert.Empty(failures);
    }

    [Fact]
    public async Task CancellationWhileReportingDependencies_StopsTheScan()
    {
        await using var directory = TemporaryDirectory.Create();
        var content = "<Project><ItemGroup>" + string.Concat(Enumerable.Repeat("""<PackageReference Include="A" Version="1.0.0" />""", 1000)) + "</ItemGroup></Project>";
        await File.WriteAllTextAsync(directory.GetFullPath("a.csproj"), content, XunitCancellationToken);

        using var cancellationTokenSource = new CancellationTokenSource();
        var count = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DependencyScanner.ScanDirectoryAsync(directory.FullPath, options: null, _ =>
        {
            count++;
            cancellationTokenSource.Cancel();
        }, cancellationTokenSource.Token));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ManySiblingElements_AreLocated()
    {
        await using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("a.csproj");
        var items = Enumerable.Range(0, 200).Select(i => $"""<PackageReference Include="P{i.ToStringInvariant()}" Version="1.0.0" /><!-- comment -->""").ToArray();
        await File.WriteAllTextAsync(path, "<Project><ItemGroup>" + string.Concat(items) + "</ItemGroup></Project>", XunitCancellationToken);

        var dependencies = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options: null, XunitCancellationToken);
        Assert.HasCount(items.Length, dependencies);
        foreach (var index in new[] { 0, 1, 62, 63, 64, 65, 66, 199 })
        {
            await Assert.Single(dependencies, dependency => dependency.Name == "P" + index.ToStringInvariant()).UpdateVersionAsync("2.0.0", XunitCancellationToken);
            items[index] = items[index].Replace("1.0.0", "2.0.0", StringComparison.Ordinal);
        }

        Assert.Equal("<Project><ItemGroup>" + string.Concat(items) + "</ItemGroup></Project>", await File.ReadAllTextAsync(path, XunitCancellationToken));
    }

    [Theory]
    [InlineData(
        "a.csproj",
        "<Project><PropertyGroup><TargetFrameworks>netcoreapp3.1;net6.0;net6.0-windows</TargetFrameworks></PropertyGroup></Project>",
        "<Project><PropertyGroup><TargetFrameworks>net8.0;net8.0;net8.0-windows</TargetFrameworks></PropertyGroup></Project>",
        "netcoreapp3.1=net8.0", "net6.0=net8.0", "net6.0-windows=net8.0-windows")]
    [InlineData(
        ".github/workflows/w.yml",
        "jobs: {a: {steps: [{uses: a/a@v10.0}, {uses: b/b@v4}, {uses: c/c@v4}]}}",
        "jobs: {a: {steps: [{uses: a/a@v9}, {uses: b/b@v7}, {uses: c/c@v12.0}]}}",
        "v10.0=v9", "v4=v7", "v4=v12.0")]
    [InlineData(
        "Dockerfile",
        "RUN --mount=from=longname:1.10,target=/a --mount=from=b:1.2,target=/b --mount=from=c:1.2,target=/c echo",
        "RUN --mount=from=longname:2,target=/a --mount=from=b:9.9,target=/b --mount=from=c:1.20.0,target=/c echo",
        "1.10=2", "1.2=9.9", "1.2=1.20.0")]
    public async Task UpdateSeveralDependenciesOfTheSameValue_InAnyOrder(string fileName, string content, string expected, params string[] updates)
    {
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        foreach (var order in orders)
        {
            await using var directory = TemporaryDirectory.Create();
            var path = directory.GetFullPath(fileName);
            Directory.CreateDirectory(path.Parent);
            await File.WriteAllTextAsync(path, content, XunitCancellationToken);

            var dependencies = (await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options: null, XunitCancellationToken))
                .OrderBy(dependency => ((ILocationLineInfo)dependency.VersionLocation!).LinePosition)
                .ToArray();
            Assert.Equal(updates.Select(update => update.Split('=')[0]), dependencies.Select(dependency => dependency.Version));

            foreach (var index in order)
            {
                await dependencies[index].UpdateVersionAsync(updates[index].Split('=')[1], XunitCancellationToken);
            }

            Assert.Equal(expected, await File.ReadAllTextAsync(path, XunitCancellationToken));

            // The locations still are the ones of their dependency
            for (var i = 0; i < dependencies.Length; i++)
            {
                await dependencies[i].UpdateVersionAsync(updates[i].Split('=')[0], XunitCancellationToken);
            }

            Assert.Equal(content, await File.ReadAllTextAsync(path, XunitCancellationToken));
        }
    }

    [Theory]
    [InlineData("a.csproj", """<Project><ItemGroup><PackageReference Include="A" Version="8.0.0" /><PackageReference Include="B" Version="8.0.0" /></ItemGroup></Project>""", "<ItemGroup>", """<ItemGroup><PackageReference Include="New" Version="8.0.0" />""")]
    [InlineData("a.csproj", """<Project><ItemGroup><PackageReference Include="A" Version="8.0.0" /><PackageReference Include="B" Version="8.0.0" /></ItemGroup></Project>""", """<PackageReference Include="A" Version="8.0.0" />""", "")]
    [InlineData("a.csproj", """<Project><ItemGroup><PackageReference Include="A"><Version>8.0.0</Version></PackageReference></ItemGroup></Project>""", "<ItemGroup>", """<ItemGroup><PackageReference Include="New"><Version>8.0.0</Version></PackageReference>""")]
    [InlineData(".github/workflows/w.yml", "jobs:\n  a:\n    steps:\n    - uses: a/cache@v4\n    - uses: b/cache@v4\n", "    - uses: a/cache@v4\n", "    - uses: b/action@v4\n    - uses: a/cache@v4\n")]
    [InlineData(".github/workflows/w.yml", "jobs:\n  a:\n    steps:\n    - uses: a/cache@v4\n    - uses: b/cache@v4\n", "    - uses: a/cache@v4\n", "")]
    public async Task UpdateDependency_FileChangedSinceScan_NeverUpdatesAnotherDependency(string fileName, string content, string oldText, string newText)
    {
        await using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath(fileName);
        Directory.CreateDirectory(path.Parent);
        await File.WriteAllTextAsync(path, content, XunitCancellationToken);
        var dependency = Assert.Single(await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options: null, XunitCancellationToken), dependency => dependency.Name is "A" or "a/cache");

        var changedContent = content.Replace(oldText, newText, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, changedContent, XunitCancellationToken);

        await Assert.ThrowsAsync<DependencyScannerException>(() => dependency.UpdateVersionAsync("9.0.0", XunitCancellationToken));
        Assert.Equal(changedContent, await File.ReadAllTextAsync(path, XunitCancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateNameAndVersion_InAnyOrder(bool nameFirst)
    {
        await using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("Dockerfile");
        await File.WriteAllTextAsync(path, "FROM node:18", XunitCancellationToken);
        var dependency = Assert.Single(await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options: null, XunitCancellationToken));

        if (nameFirst)
        {
            await dependency.UpdateNameAsync("library/node", XunitCancellationToken);
            await dependency.UpdateVersionAsync("20.1", XunitCancellationToken);
        }
        else
        {
            await dependency.UpdateVersionAsync("20.1", XunitCancellationToken);
            await dependency.UpdateNameAsync("library/node", XunitCancellationToken);
        }

        await dependency.UpdateVersionAsync("22", XunitCancellationToken);
        Assert.Equal("FROM library/node:22", await File.ReadAllTextAsync(path, XunitCancellationToken));
    }

    private static void CreateSymbolicLinkOrSkip(Action createLink)
    {
        try
        {
            createLink();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            global::Xunit.Assert.Skip("Symbolic links cannot be created on this machine: " + ex.Message);
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public async Task ScanDirectory_CustomFileSystem_EnumeratesTheFileSystem(int degreeOfParallelism, bool recurseSubdirectories)
    {
        // The root does not exist on the disk
        var fileSystem = new InMemoryFileSystem();
        fileSystem.AddFile("/virtual/repo/file.txt", "");
        fileSystem.AddFile("/virtual/repo/sub/file.txt", "");
        fileSystem.AddFile("/virtual/repo/.github/workflows/ci.yml", """
            jobs:
              build:
                steps:
                  - uses: actions/checkout@v4
            """);
        fileSystem.AddFile("/virtual/other/file.txt", "");

        var options = new ScannerOptions
        {
            DegreeOfParallelism = degreeOfParallelism,
            RecurseSubdirectories = recurseSubdirectories,
            FileSystem = fileSystem,
            Scanners = [new ReadContentScanner(), new GitHubActionsScanner()],
        };
        var items = await DependencyScanner.ScanDirectoryAsync("/virtual/repo", options, XunitCancellationToken);

        string[] expectedFiles = recurseSubdirectories
            ? ["/virtual/repo/.github/workflows/ci.yml", "/virtual/repo/file.txt", "/virtual/repo/sub/file.txt"]
            : ["/virtual/repo/file.txt"];
        Assert.Equal(expectedFiles, items.Where(item => item.Type is DependencyType.Unknown).Select(item => item.VersionLocation!.FilePath).Order(StringComparer.Ordinal));
        string[] expectedActions = recurseSubdirectories ? ["actions/checkout"] : [];
        Assert.Equal(expectedActions, items.Where(item => item.Type is DependencyType.GitHubActions).Select(item => item.Name));
        Assert.Equal(new[] { recurseSubdirectories ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly }, fileSystem.GetFilesSearchOptions);
    }

    [Fact]
    public async Task ScanDirectory_CustomFileSystem_MissingDirectory_ReturnsFaultedTask()
    {
        var fileSystem = new InMemoryFileSystem();
        fileSystem.AddFile("/virtual/repo/file.txt", "");

        var task = DependencyScanner.ScanDirectoryAsync("/virtual/missing", new ScannerOptions { FileSystem = fileSystem, Scanners = [new DummyScanner()] }, onDependencyFound: _ => { }, XunitCancellationToken);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => task);
    }

    [Fact]
    public async Task ScanDirectory_CustomFileSystem_Predicates_AreNotSupported()
    {
        var fileSystem = new InMemoryFileSystem();
        fileSystem.AddFile("/virtual/repo/file.txt", "");

        var scanFileOptions = new ScannerOptions { FileSystem = fileSystem, Scanners = [new DummyScanner()], ShouldScanFilePredicate = (ref FileSystemEntry entry) => true };
        var recurseOptions = new ScannerOptions { FileSystem = fileSystem, Scanners = [new DummyScanner()], ShouldRecursePredicate = (ref FileSystemEntry entry) => true };

        await Assert.ThrowsAsync<NotSupportedException>(() => DependencyScanner.ScanDirectoryAsync("/virtual/repo", scanFileOptions, onDependencyFound: _ => { }, XunitCancellationToken));
        await Assert.ThrowsAsync<NotSupportedException>(() => DependencyScanner.ScanDirectoryAsync("/virtual/repo", recurseOptions, onDependencyFound: _ => { }, XunitCancellationToken));
        Assert.Empty(fileSystem.GetFilesSearchOptions);
    }

    [Fact]
    public async Task ScannerOptions_ReadmePredicateSample_Compiles()
    {
        await using var directory = TemporaryDirectory.Create();
        string file = directory.CreateEmptyFile("src/file.txt");
        directory.CreateEmptyFile("src/.hidden.txt");
        directory.CreateEmptyFile("node_modules/file.txt");
        directory.CreateEmptyFile("bin/file.txt");

        // Keep in sync with the sample in readme.md
        var options = new ScannerOptions
        {
            // Filter files to scan
            ShouldScanFilePredicate = (ref FileSystemEntry entry) => !entry.FileName.StartsWith('.'),

            // Filter directories to recurse into
            ShouldRecursePredicate = (ref FileSystemEntry entry) => entry.FileName is not ("node_modules" or "bin"),
        };
        options.Scanners = [new DummyScanner()];

        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);

        Assert.Equal(file, Assert.Single(items).VersionLocation!.FilePath);
    }

    [Theory]
    [InlineData("/root", "/root", "")]
    [InlineData("/root/", "/root", "")]
    [InlineData("/root", "/root/", "")]
    [InlineData("/root", "/root/sub", "sub")]
    [InlineData("/root/", "/root/sub", "sub")]
    [InlineData("/root", "/root/sub/nested", "sub/nested")]
    [InlineData("/root", "/rootother", "")]
    [InlineData("/root", "/other", "")]
    public void CandidateFileContext_RelativeDirectory(string rootDirectory, string directory, string expected)
    {
        var context = new CandidateFileContext(rootDirectory, directory, "file.txt");

        Assert.Equal(expected, context.RelativeDirectory.ToString());
    }

    [Theory]
    [InlineData("", ".github/workflows", ".github/workflows", true)]
    [InlineData("", ".github/workflows", ".github\\workflows", true)]
    [InlineData("", ".github/workflows", "/.github/workflows/", true)]
    [InlineData("", "", "", true)]
    [InlineData("", ".github", "", false)]
    [InlineData("", "sub/.github/workflows", ".github/workflows", false)]
    [InlineData("repo", "repo/.github/workflows", ".github/workflows", true)]
    [InlineData("repo", "repo/sub/.github/workflows", ".github/workflows", false)]
    [InlineData("repo", "repo", "", true)]
    [InlineData("repo", "repo/.github", ".github", true)]
    [InlineData("repo", "repo/.github", "", false)]
    [InlineData("repo", "repo/x.github/workflows", ".github/workflows", false)]
    [InlineData("repo", "repo/.GitHub/workflows", ".github/workflows", false)]
    public async Task CandidateFileContext_IsInRepositoryDirectory(string repository, string directory, string relativeDirectory, bool expected)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        Directory.CreateDirectory(temporaryDirectory.GetFullPath(Path.Join(repository, ".git")));
        var root = temporaryDirectory.FullPath;
        var context = new CandidateFileContext(root, Path.Join(root, directory), "file.yml");

        Assert.Equal(expected, context.IsInRepositoryDirectory(relativeDirectory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScanDirectory_FindsRepositoryFilesOfEveryRepository(bool excludeGitIgnoredFiles)
    {
        await using var directory = TemporaryDirectory.Create();
        async Task WriteFile(string path, string content)
        {
            var fullPath = directory.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllTextAsync(fullPath, content, XunitCancellationToken);
        }

        const string Workflow = """
            jobs:
              build:
                steps:
                  - uses: actions/checkout@v4
            """;
        const string Renovate = """{ "extends": ["github>meziantou/renovate-config"] }""";

        Directory.CreateDirectory(directory.GetFullPath("repo/.git"));
        await WriteFile("repo/.github/workflows/ci.yml", Workflow);
        await WriteFile("repo/renovate.json", Renovate);

        // A worktree or a submodule has a .git file
        await WriteFile("worktree/.git", "gitdir: ../repo/.git/worktrees/worktree\n");
        await WriteFile("worktree/.github/workflows/ci.yml", Workflow);
        await WriteFile("worktree/.github/renovate.json", Renovate);

        // Not in a repository, or not at the root of one
        await WriteFile("not-a-repo/.github/workflows/ci.yml", Workflow);
        await WriteFile("not-a-repo/renovate.json", Renovate);
        await WriteFile("repo/package/.github/workflows/ci.yml", Workflow);
        await WriteFile("repo/package/renovate.json", Renovate);

        var options = new ScannerOptions
        {
            ExcludeGitIgnoredFiles = excludeGitIgnoredFiles,
            Scanners = [new GitHubActionsScanner(), new RenovateExtendsDependencyScanner(), new KubernetesDependencyScanner()],
        };
        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);

        var actual = items
            .Select(item => $"{item.Type}:{Path.GetRelativePath(directory.FullPath, item.VersionLocation?.FilePath ?? item.NameLocation!.FilePath).Replace('\\', '/')}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "GitHubActions:repo/.github/workflows/ci.yml",
                "GitHubActions:worktree/.github/workflows/ci.yml",
                "RenovateConfiguration:repo/renovate.json",
                "RenovateConfiguration:worktree/.github/renovate.json",
            ],
            actual);
    }

    [Theory]
    [InlineData("relative-root", false)]
    [InlineData("dot-segments", false)]
    [InlineData("trailing-separator", false)]
    [InlineData("relative-file", false)]
    [InlineData("different-case", true)]
    public async Task ScanFiles_NormalizesThePaths(string kind, bool requiresCaseInsensitiveFileSystem)
    {
        if (requiresCaseInsensitiveFileSystem && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            global::Xunit.Assert.Skip("The file system is case-sensitive.");

        await using var directory = TemporaryDirectory.Create();
        string filePath = directory.GetFullPath(".github/workflows/ci.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllTextAsync(filePath, """
            jobs:
              build:
                steps:
                  - uses: actions/checkout@v4
            """, XunitCancellationToken);

        string rootDirectory = directory.FullPath;
        var (root, file) = kind switch
        {
            "relative-root" => (Path.GetRelativePath(Environment.CurrentDirectory, rootDirectory), filePath),
            "dot-segments" => (Path.Combine(rootDirectory, ".github", "..", "."), filePath),
            "trailing-separator" => (rootDirectory + Path.DirectorySeparatorChar + Path.DirectorySeparatorChar, filePath),
            "relative-file" => (rootDirectory, Path.GetRelativePath(Environment.CurrentDirectory, filePath)),
            _ => (rootDirectory.ToUpperInvariant(), filePath),
        };

        var options = new ScannerOptions { Scanners = [new GitHubActionsScanner()] };
        var items = await DependencyScanner.ScanFilesAsync(root, [file], options, XunitCancellationToken);
        var singleFileItems = await DependencyScanner.ScanFileAsync(root, file, options, XunitCancellationToken);
        var inMemoryItems = await DependencyScanner.ScanFileAsync(root, file, await File.ReadAllBytesAsync(filePath, XunitCancellationToken), options.Scanners, XunitCancellationToken);

        Assert.Equal("actions/checkout", Assert.Single(items).Name);
        Assert.Equal("actions/checkout", Assert.Single(singleFileItems).Name);
        Assert.Equal("actions/checkout", Assert.Single(inMemoryItems).Name);

        // The locations point to the file, even when it was given as a relative path
        Assert.Equal(filePath, Assert.Single(items).VersionLocation!.FilePath);
        await Assert.Single(singleFileItems).UpdateVersionAsync("v5", XunitCancellationToken);
        Assert.Contains("actions/checkout@v5", await File.ReadAllTextAsync(filePath, XunitCancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScanDirectory_ScansFilesConcurrently()
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("file1.txt");
        directory.CreateEmptyFile("file2.txt");

        var scanner = new ConcurrencyProbeScanner(expectedConcurrency: 2);
        var options = new ScannerOptions { DegreeOfParallelism = 2, Scanners = [scanner] };
        await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, onDependencyFound: _ => { }, XunitCancellationToken);

        Assert.True(scanner.ReachedExpectedConcurrency);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(int.MinValue)]
    public void DegreeOfParallelism_InvalidValue_Throws(int degreeOfParallelism)
    {
        var options = new ScannerOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.DegreeOfParallelism = degreeOfParallelism);
    }

    [Fact]
    public async Task DegreeOfParallelism_MinusOne_UsesProcessorCount()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath1 = directory.CreateEmptyFile("file1.txt");
        var filePath2 = directory.CreateEmptyFile("file2.txt");
        var options = new ScannerOptions { DegreeOfParallelism = -1, Scanners = [new DummyScanner()] };

        var directoryItems = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);
        var fileItems = await DependencyScanner.ScanFilesAsync(directory.FullPath, [filePath1, filePath2], options, XunitCancellationToken);

        Assert.Equal(2, directoryItems.Count);
        Assert.Equal(2, fileItems.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ScanDirectory_PropagatesCancellationFromXmlParsing(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath("test.csproj"), """
            <Project><ItemGroup><PackageReference Include="A" Version="1.0.0" /></ItemGroup></Project>
            """, XunitCancellationToken);

        using var cancellationTokenSource = new CancellationTokenSource();
        await cancellationTokenSource.CancelAsync();

        var options = new ScannerOptions { DegreeOfParallelism = degreeOfParallelism, Scanners = [new MsBuildReferencesDependencyScanner()] };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, onDependencyFound: _ => { }, cancellationTokenSource.Token));
    }

    [Fact]
    public void DefaultScannersIncludeAllScanners()
    {
        var scanners = new ScannerOptions().Scanners.Select(t => t.GetType()).OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray();

        var allScanners = typeof(ScannerOptions).Assembly.GetExportedTypes()
            .Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(DependencyScanner)) && type != typeof(RegexScanner))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(scanners);
        Assert.Equal(allScanners, scanners);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task UsingGlobs(int degreeOfParallelism)
    {
        await using var directory = TemporaryDirectory.Create();
        var file1 = directory.CreateEmptyFile($"packages.json");
        var file2 = directory.CreateEmptyFile($"node_modules/packages.json");

        var globs = new GlobCollection(Glob.Parse("**/*", GlobDialect.Standard), Glob.Parse("!**/node_modules/**/*", GlobDialect.Standard));
        var options = new ScannerOptions()
        {
            RecurseSubdirectories = true,
            DegreeOfParallelism = degreeOfParallelism,
            ShouldScanFilePredicate = globs.IsMatch,
            ShouldRecursePredicate = globs.IsPartialMatch,
            Scanners =
            [
                new DummyScanner(),
            ],
        };
        var result = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);
        Assert.Collection(result, dep =>
        {
            Assert.NotNull(dep.VersionLocation);
            Assert.Equal(file1, dep.VersionLocation.FilePath);
        });
    }

    [Fact]
    public async Task DocumentationExample_ScanDirectory()
    {
        var cancellationToken = XunitCancellationToken;
        #region DependencyScanning_ScanDirectory
        var root = Directory.CreateTempSubdirectory().FullName; // The folder to scan
        // A repository with a .NET project and an npm package
        File.WriteAllText(Path.Combine(root, "App.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Newtonsoft.Json" Version="13.0.1" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(root, "package.json"), """
            { "devDependencies": { "typescript": "5.4.5" } }
            """);

        var dependencies = await DependencyScanner.ScanDirectoryAsync(root, options: null, cancellationToken);

        Assert.Equal(
            ["Npm typescript 5.4.5", "NuGet Newtonsoft.Json 13.0.1"],
            dependencies.Select(dependency => $"{dependency.Type} {dependency.Name} {dependency.Version}").Order(StringComparer.Ordinal));
        #endregion

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task DocumentationExample_UpdateVersion()
    {
        var cancellationToken = XunitCancellationToken;
        #region DependencyScanning_UpdateVersion
        var root = Directory.CreateTempSubdirectory().FullName; // The folder to scan
        var projectPath = Path.Combine(root, "App.csproj");
        File.WriteAllText(projectPath, """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Newtonsoft.Json" Version="13.0.1" />
              </ItemGroup>
            </Project>
            """);

        var dependencies = await DependencyScanner.ScanDirectoryAsync(root, options: null, cancellationToken);
        var dependency = dependencies.Single(dependency => dependency.Name == "Newtonsoft.Json");

        Assert.True(dependency.VersionLocation?.IsUpdatable);
        await dependency.UpdateVersionAsync("13.0.3", cancellationToken);

        // Only the version is changed: the rest of the file keeps its formatting
        Assert.Equal("""
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
              </ItemGroup>
            </Project>
            """, File.ReadAllText(projectPath));

        // The dependency keeps the values found by the scan
        Assert.Equal("13.0.1", dependency.Version);
        #endregion

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task DocumentationExample_ResolveProperty()
    {
        var cancellationToken = XunitCancellationToken;
        #region DependencyScanning_ResolveProperty
        var root = Directory.CreateTempSubdirectory().FullName; // The folder to scan
        var projectPath = Path.Combine(root, "Tests.csproj");
        File.WriteAllText(projectPath, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <XunitVersion>2.9.2</XunitVersion>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="xunit.core" Version="$(XunitVersion)" />
                <PackageReference Include="xunit.assert" Version="$(XunitVersion)" />
              </ItemGroup>
            </Project>
            """);

        var dependencies = await DependencyScanner.ScanDirectoryAsync(root, options: null, cancellationToken);
        var xunitCore = dependencies.Single(dependency => dependency.Name == "xunit.core");

        Assert.Equal("$(XunitVersion)", xunitCore.RawVersion); // As written
        Assert.Equal("2.9.2", xunitCore.ResolvedVersion);       // null when the property is not found
        Assert.Equal("2.9.2", xunitCore.Version);               // The resolved version when there is one
        Assert.Equal("XunitVersion", xunitCore.Metadata["property"]);

        // The resolved version location is the definition of the property, shared by every package that uses it.
        // The raw version location is the Version attribute of the package.
        var xunitAssert = dependencies.Single(dependency => dependency.Name == "xunit.assert");
        Assert.Same(xunitCore.ResolvedVersionLocation, xunitAssert.ResolvedVersionLocation);
        Assert.NotSame(xunitCore.RawVersionLocation, xunitAssert.RawVersionLocation);

        // VersionLocation is the resolved version location: updating it updates the property
        Assert.Same(xunitCore.ResolvedVersionLocation, xunitCore.VersionLocation);

        await xunitCore.UpdateVersionAsync("2.9.3", cancellationToken);
        Assert.Equal("""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <XunitVersion>2.9.3</XunitVersion>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="xunit.core" Version="$(XunitVersion)" />
                <PackageReference Include="xunit.assert" Version="$(XunitVersion)" />
              </ItemGroup>
            </Project>
            """, File.ReadAllText(projectPath));
        #endregion

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task DocumentationExample_UpdateModifiedFile()
    {
        var cancellationToken = XunitCancellationToken;
        #region DependencyScanning_UpdateModifiedFile
        var root = Directory.CreateTempSubdirectory().FullName; // The folder to scan
        var dockerfilePath = Path.Combine(root, "Dockerfile");
        File.WriteAllText(dockerfilePath, "FROM node:20\n");

        var dependencies = await DependencyScanner.ScanDirectoryAsync(root, options: null, cancellationToken);
        var node = Assert.Single(dependencies);

        // The file changes after the scan
        File.WriteAllText(dockerfilePath, "FROM node:22\n");

        // The update checks that the file still holds the scanned value, and does not write anything
        await Assert.ThrowsAsync<DependencyScannerException>(() => node.UpdateVersionAsync("24", cancellationToken));
        Assert.Equal("FROM node:22\n", File.ReadAllText(dockerfilePath));
        #endregion

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task DocumentationExample_ScanContent()
    {
        var cancellationToken = XunitCancellationToken;

        #region DependencyScanning_ScanContent
        var content = Encoding.UTF8.GetBytes("""
            FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
            FROM build AS publish
            FROM nginx:1.27@sha256:0000000000000000000000000000000000000000000000000000000000000000
            """);

        // The file path chooses the scanners: this content is scanned as a Dockerfile
        var dependencies = await DependencyScanner.ScanFileAsync("/repo", "/repo/Dockerfile", content, cancellationToken);

        // "FROM build" is a build stage, not an image
        Assert.Equal(["mcr.microsoft.com/dotnet/sdk", "nginx"], dependencies.Select(dependency => dependency.Name).Order(StringComparer.Ordinal));

        var sdk = dependencies.Single(dependency => dependency.Name == "mcr.microsoft.com/dotnet/sdk");
        Assert.Equal(DependencyType.DockerImage, sdk.Type);
        Assert.Equal("10.0", sdk.Version);

        // An image pinned by digest has the digest as its version, and the tag in its metadata
        var nginx = dependencies.Single(dependency => dependency.Name == "nginx");
        Assert.Equal("sha256:0000000000000000000000000000000000000000000000000000000000000000", nginx.Version);
        Assert.Equal("1.27", nginx.Metadata["tag"]);

        // There is no file to write
        Assert.False(sdk.VersionLocation?.IsUpdatable);
        #endregion
    }

    [Fact]
    public async Task ScanFile()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath($"text.txt");
        await File.WriteAllTextAsync(filePath, "", XunitCancellationToken);

        var items = await DependencyScanner.ScanFileAsync(directory.FullPath, filePath, new ScannerOptions { Scanners = [new DummyScanner()] }, XunitCancellationToken);
        Assert.Single(items);
    }

    [Fact]
    public async Task ScanFiles()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath1 = directory.GetFullPath($"text0.txt");
        var filePath2 = directory.GetFullPath($"text1.txt");
        await File.WriteAllTextAsync(filePath1, "", XunitCancellationToken);
        await File.WriteAllTextAsync(filePath2, "", XunitCancellationToken);

        var items = await DependencyScanner.ScanFilesAsync(directory.FullPath, [filePath1, filePath2], new ScannerOptions { Scanners = [new DummyScanner()] }, XunitCancellationToken);
        Assert.Equal(2, items.Count);
    }

    [Fact]
    public async Task ScanFiles_InMemory()
    {
        var fs = new InMemoryFileSystem();
        fs.AddFile("test.txt", "");

        var items = await DependencyScanner.ScanFilesAsync("/", ["/dir/test.txt"], new ScannerOptions { FileSystem = fs, Scanners = [new DummyScanner()] }, XunitCancellationToken);
        Assert.Single(items);
    }

    [Fact]
    public async Task ScanFiles_NonSeekableStream_IsReadIntoMemory()
    {
        var fileSystem = new InMemoryFileSystem { ReturnNonSeekableStreams = true };
        fileSystem.AddFile("/repo/test.csproj", "<Project><ItemGroup><PackageReference Include=\"A\" Version=\"1.0.0\" /></ItemGroup></Project>");

        // Both scanners read the content from its start
        var options = new ScannerOptions { FileSystem = fileSystem, Scanners = [new ReadContentScanner(), new MsBuildReferencesDependencyScanner()] };
        var items = await DependencyScanner.ScanFilesAsync("/repo", ["/repo/test.csproj"], options, XunitCancellationToken);

        Assert.Equal(2, items.Count);
        Assert.Contains(items, item => item.Name is "A" && item.Version is "1.0.0");
    }

    [Fact]
    public async Task ScanFile_InMemory()
    {
        var items = await DependencyScanner.ScanFileAsync("/", "/test.txt", [], [new DummyScanner()], XunitCancellationToken);
        Assert.Single(items);
    }

    [Fact]
    public async Task ScanFile_InMemory_PackagesConfig()
    {
        var content = Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="utf-8"?>
            <packages>
              <package id="Newtonsoft.Json" version="13.0.3" targetFramework="net48" />
              <package id="Serilog" version="3.1.1" targetFramework="net48" />
            </packages>
            """);

        var items = await DependencyScanner.ScanFileAsync("/repo", "/repo/src/packages.config", content, XunitCancellationToken);

        Assert.Equal(["Newtonsoft.Json", "Serilog"], items.Select(item => item.Name).Order(StringComparer.Ordinal));

        // There is no file to write
        Assert.All(items, item => Assert.False(item.NameLocation!.IsUpdatable || item.VersionLocation!.IsUpdatable));
        var versionLocation = items.First().VersionLocation;
        Assert.NotNull(versionLocation);
        await Assert.ThrowsAsync<InvalidOperationException>(() => versionLocation.UpdateAsync("1.0.0", XunitCancellationToken));
    }

    [Fact]
    public async Task DetectChangedLocation()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath($"text0.txt");
        await File.WriteAllTextAsync(filePath, "test", XunitCancellationToken);

        var location = new TextLocation(FileSystem.Instance, filePath, 1, 2, 1);
        await location.UpdateAsync("e", "a", XunitCancellationToken);

        await Assert.ThrowsAsync<DependencyScannerException>(() => location.UpdateAsync("e", "b", XunitCancellationToken));
    }

    [Fact]
    public async Task XmlLocation_UpdateAttribute_PreservesFormatting()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.xml");
        const string Original = """
            <root>
              <package   id = 'A'    version =  '1.2.3'  />
            </root>
            """;
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var document = XDocument.Parse(Original, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        var package = Assert.Single(document.Root!.Elements("package"));
        var versionAttribute = package.Attribute("version");
        Assert.NotNull(versionAttribute);

        var location = new XmlLocation(FileSystem.Instance, filePath, package, versionAttribute);
        await location.UpdateAsync("1.2.3", "2.0.0", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal(Original.Replace("1.2.3", "2.0.0", StringComparison.Ordinal), updatedContent);
    }

    [Fact]
    public async Task JsonLocation_UpdateString_PreservesFormattingAndStringEscaping()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("package.json");
        const string Original = """
            {
              // keep comments and spacing
              "dependencies"  : {
                "dummy":   "1.2.3",
                "condition": "a && b",
                "escaped": "a \u0026\u0026 b",
              },
            }
            """;
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var location = new JsonLocation(FileSystem.Instance, filePath, "$['dependencies']['dummy']", -1, -1);
        await location.UpdateAsync("1.2.3", "2.0.0", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal(Original.Replace("\"1.2.3\"", "\"2.0.0\"", StringComparison.Ordinal), updatedContent);
    }

    [Fact]
    public async Task JsonLocation_UpdateString_DoesNotEscapeAmpersands()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("package.json");
        const string Original = """
            {
              "dependencies": {
                "dummy": "1.2.3"
              }
            }
            """;
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var location = new JsonLocation(FileSystem.Instance, filePath, "$['dependencies']['dummy']", -1, -1);
        await location.UpdateAsync("1.2.3", "a && b", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal(Original.Replace("\"1.2.3\"", "\"a && b\"", StringComparison.Ordinal), updatedContent);
    }

    [Fact]
    public async Task AssemblyVersionXmlLocation_UpdateAttribute_PreservesFormatting()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        const string Original = """
            <Project>
              <ItemGroup>
                <Reference Include = 'nunit.framework, Version = 3.11.0.0, Culture = neutral, PublicKeyToken = 2638cd05610744eb' />
              </ItemGroup>
            </Project>
            """;
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var document = XDocument.Parse(Original, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        var reference = Assert.Single(document.Root!.Descendants("Reference"));
        var includeAttribute = reference.Attribute("Include");
        Assert.NotNull(includeAttribute);

        const string Version = "3.11.0.0";
        var index = includeAttribute.Value.IndexOf(Version, StringComparison.Ordinal);
        Assert.NotEqual(-1, index);

        var location = new AssemblyVersionXmlLocation(FileSystem.Instance, filePath, reference, includeAttribute, index, Version.Length);
        await location.UpdateAsync(Version, "3.12.0-beta00", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal(Original.Replace(Version, "3.12.0.0", StringComparison.Ordinal), updatedContent);
    }

    [Fact]
    public async Task XmlLocation_UpdateElementPart_MapsNormalizedLineEndingsOntoTheFile()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        const string Original = "<Project>\r\n  <PropertyGroup>\r\n    <TargetFrameworks>\r\n      net8.0;\r\n      net9.0\r\n    </TargetFrameworks>\r\n  </PropertyGroup>\r\n</Project>\r\n";
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var element = Assert.Single((await LoadXmlDocument(filePath)).Descendants("TargetFrameworks"));
        var index = element.Value.IndexOf("net9.0", StringComparison.Ordinal);
        Assert.NotEqual(-1, index);

        var location = new XmlLocation(FileSystem.Instance, filePath, element, index, "net9.0".Length);
        await location.UpdateAsync("net9.0", "net10.0", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal(Original.Replace("net9.0", "net10.0", StringComparison.Ordinal), updatedContent);
    }

    [Fact]
    public async Task XmlLocation_UpdateElementPart_MapsReferencesOntoTheFile()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        const string Original = "<Project><Value>a&amp;&#x62;;1.0.0;c</Value></Project>";
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var element = Assert.Single((await LoadXmlDocument(filePath)).Descendants("Value"));
        Assert.Equal("a&b;1.0.0;c", element.Value);

        var location = new XmlLocation(FileSystem.Instance, filePath, element, column: 4, length: 5);
        await location.UpdateAsync("1.0.0", "2.0.0", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal("<Project><Value>a&amp;&#x62;;2.0.0;c</Value></Project>", updatedContent);
    }

    [Fact]
    public async Task XmlLocation_UpdateAttributePart_MapsNormalizedWhitespaceAndReferencesOntoTheFile()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        const string Original = "<Project><Reference Include=\"a&amp;b,\r\n\tVersion=1.0.0\" /></Project>";
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var element = Assert.Single((await LoadXmlDocument(filePath)).Descendants("Reference"));
        var attribute = element.Attribute("Include");
        Assert.NotNull(attribute);
        Assert.Equal("a&b,  Version=1.0.0", attribute.Value);

        var location = new XmlLocation(FileSystem.Instance, filePath, element, attribute, column: 14, length: 5);
        await location.UpdateAsync("1.0.0", "2.0.0", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal("<Project><Reference Include=\"a&amp;b,\r\n\tVersion=2.0.0\" /></Project>", updatedContent);
    }

    [Fact]
    public async Task XmlLocation_UpdateElement_ComparesTheDecodedValue()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        await File.WriteAllTextAsync(filePath, "<Project><Version>1.0.0&#x2D;beta</Version></Project>", XunitCancellationToken);

        var element = Assert.Single((await LoadXmlDocument(filePath)).Descendants("Version"));
        var location = new XmlLocation(FileSystem.Instance, filePath, element);
        await location.UpdateAsync("1.0.0-beta", "2.0.0", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal("<Project><Version>2.0.0</Version></Project>", updatedContent);
    }

    [Fact]
    public async Task XmlLocation_Update_EscapesTheNewValue()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        await File.WriteAllTextAsync(filePath, "<Project><Version A=\"1.0.0\">1.0.0</Version></Project>", XunitCancellationToken);

        var element = Assert.Single((await LoadXmlDocument(filePath)).Descendants("Version"));
        var attribute = element.Attribute("A");
        Assert.NotNull(attribute);
        await new XmlLocation(FileSystem.Instance, filePath, element).UpdateAsync("1.0.0", "a&<b>\"", XunitCancellationToken);
        await new XmlLocation(FileSystem.Instance, filePath, element, attribute).UpdateAsync("1.0.0", "a&<b>\"", XunitCancellationToken);

        var updatedContent = await File.ReadAllTextAsync(filePath, XunitCancellationToken);
        Assert.Equal("<Project><Version A=\"a&amp;&lt;b&gt;&quot;\">a&amp;&lt;b&gt;\"</Version></Project>", updatedContent);

        var updatedElement = Assert.Single((await LoadXmlDocument(filePath)).Descendants("Version"));
        Assert.Equal("a&<b>\"", updatedElement.Value);
        Assert.Equal("a&<b>\"", updatedElement.Attribute("A")?.Value);
    }

    [Theory]
    [InlineData(new int[] { 0xD800 })]
    [InlineData(new int[] { 'a', 0xDC00, 'b' })]
    [InlineData(new int[] { 0xD83D, 0xDE00, 0xD83D })]
    [InlineData(new int[] { 0xDE00, 0xD83D })]
    public async Task JsonLocation_Update_RejectsUnpairedSurrogates(int[] characters)
    {
        var newValue = string.Concat(characters.Select(character => (char)character));
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("package.json");
        const string Original = "{\"version\":\"1.0.0\"}";
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var location = new JsonLocation(FileSystem.Instance, filePath, "$['version']", -1, -1);
        await Assert.ThrowsAsync<ArgumentException>(nameof(newValue), () => location.UpdateAsync("1.0.0", newValue, XunitCancellationToken));
        Assert.Equal(Original, await File.ReadAllTextAsync(filePath, XunitCancellationToken));

        await location.UpdateAsync("1.0.0", "\U0001F600", XunitCancellationToken);
        Assert.Equal("{\"version\":\"\U0001F600\"}", await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Theory]
    [InlineData(0x0)]
    [InlineData(0x1)]
    [InlineData(0x1F)]
    [InlineData(0xFFFE)]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    public async Task XmlLocation_Update_RejectsCharactersXmlCannotRepresent(int character)
    {
        var newValue = "a" + (char)character + "b";
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        const string Original = "<Project><Version A=\"1.0.0\">1.0.0</Version></Project>";
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var element = Assert.Single((await LoadXmlDocument(filePath)).Descendants("Version"));
        var attribute = element.Attribute("A");
        Assert.NotNull(attribute);
        await Assert.ThrowsAsync<ArgumentException>(nameof(newValue), () => new XmlLocation(FileSystem.Instance, filePath, element).UpdateAsync("1.0.0", newValue, XunitCancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(nameof(newValue), () => new XmlLocation(FileSystem.Instance, filePath, element, attribute).UpdateAsync("1.0.0", newValue, XunitCancellationToken));
        Assert.Equal(Original, await File.ReadAllTextAsync(filePath, XunitCancellationToken));

        await new XmlLocation(FileSystem.Instance, filePath, element).UpdateAsync("1.0.0", "\t\U0001F600", XunitCancellationToken);
        Assert.Equal("\t\U0001F600", Assert.Single((await LoadXmlDocument(filePath)).Descendants("Version")).Value);
    }

    [Theory]
    [InlineData("<!-- comment -->1.0.0")]
    [InlineData("<![CDATA[1.0.0]]>")]
    [InlineData("<?pi data?>1.0.0")]
    public async Task XmlLocation_UpdateElementWithNonTextContent_Throws(string content)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        var original = "<Project><Version>" + content + "</Version></Project>";
        await File.WriteAllTextAsync(filePath, original, XunitCancellationToken);

        var element = Assert.Single((await LoadXmlDocument(filePath)).Descendants("Version"));
        Assert.Equal("1.0.0", element.Value);

        var location = new XmlLocation(FileSystem.Instance, filePath, element, column: 0, length: 5);
        Assert.False(location.IsUpdatable);
        await Assert.ThrowsAsync<InvalidOperationException>(() => location.UpdateAsync("1.0.0", "2.0.0", XunitCancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => location.UpdateAsync("2.0.0", XunitCancellationToken));
        Assert.Equal(original, await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Fact]
    public async Task XmlLocation_LinePosition_AddsTheColumnOnce()
    {
        const string Content = "<Project Sdk=\"My.Sdk/1.2.3\" />";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Content));
        var document = await XmlUtilities.LoadDocumentWithoutClosingStreamAsync(stream, XunitCancellationToken);
        var element = document.Root!;
        var attribute = element.Attribute("Sdk");
        Assert.NotNull(attribute);

        ILocationLineInfo location = new XmlLocation(FileSystem.Instance, "test.csproj", element, attribute, column: 7, length: 5);

        Assert.Equal(1, location.LineNumber);
        Assert.Equal(((IXmlLineInfo)attribute).LinePosition + 7, location.LinePosition);
        Assert.EndsWith(":1," + location.LinePosition.ToString(CultureInfo.InvariantCulture), location.ToString());
    }

    [Fact]
    public async Task XmlLocation_Update_HonorsTheEncodingOfTheXmlDeclaration()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.nuspec");
        const string Original = "<?xml version=\"1.0\" encoding=\"iso-8859-1\"?>\n<package><description>café</description><dependency version=\"1.0.0\" /></package>";
        await File.WriteAllBytesAsync(filePath, Encoding.Latin1.GetBytes(Original), XunitCancellationToken);

        var element = Assert.Single((await LoadXmlDocument(filePath)).Descendants("dependency"));
        Assert.Equal("café", element.Parent!.Element("description")!.Value);
        var attribute = element.Attribute("version");
        Assert.NotNull(attribute);

        var location = new XmlLocation(FileSystem.Instance, filePath, element, attribute);
        await location.UpdateAsync("1.0.0", "2.0.0", XunitCancellationToken);

        var updatedContent = await File.ReadAllBytesAsync(filePath, XunitCancellationToken);
        Assert.Equal(Encoding.Latin1.GetBytes(Original.Replace("1.0.0", "2.0.0", StringComparison.Ordinal)), updatedContent);
    }

    [Theory]
    [InlineData("utf-16", "utf-8")]
    [InlineData("windows-1252", "windows-1252")]
    [InlineData("unknown-encoding", "utf-8")]
    [InlineData("doctype", "utf-8")]
    public async Task XmlFile_EncodingDeclarationOrDoctype_IsScannedAndUpdated(string kind, string fileEncodingName)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        var prolog = kind is "doctype"
            ? "<?xml version=\"1.0\"?>\n<!DOCTYPE Project [ <!ENTITY name \"value\"> ]>\n"
            : $"<?xml version=\"1.0\" encoding=\"{kind}\"?>\n";
        var original = prolog + "<Project><PropertyGroup><Description>café</Description></PropertyGroup><ItemGroup><PackageReference Include=\"A\" Version=\"1.0.0\" /></ItemGroup></Project>";
        var fileEncoding = fileEncodingName is "utf-8" ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) : CodePagesEncodingProvider.Instance.GetEncoding(fileEncodingName)!;
        await File.WriteAllBytesAsync(filePath, fileEncoding.GetBytes(original), XunitCancellationToken);

        var dependency = Assert.Single(await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { Scanners = [new MsBuildReferencesDependencyScanner()] }, XunitCancellationToken));
        Assert.Equal("A", dependency.Name);
        Assert.Equal("1.0.0", dependency.Version);

        await dependency.UpdateVersionAsync("2.0.0", XunitCancellationToken);

        Assert.Equal(fileEncoding.GetBytes(original.Replace("1.0.0", "2.0.0", StringComparison.Ordinal)), await File.ReadAllBytesAsync(filePath, XunitCancellationToken));
    }

    [Fact]
    public async Task XmlUtilities_Load_DecodesTheDeclaredWindowsCodePage()
    {
        byte[] content = [.. "<?xml version=\"1.0\" encoding=\"windows-1252\"?><a>caf"u8, 0xE9, 0x80, .. "</a>"u8];
        await using var stream = new MemoryStream(content);

        var document = await XmlUtilities.LoadDocumentWithoutClosingStreamAsync(stream, XunitCancellationToken);

        Assert.Equal("café€", document.Root!.Value);
    }

    [Theory]
    [InlineData(XmlUtilities.MaxDepth + 1, true)]
    [InlineData(XmlUtilities.MaxDepth + 2, false)]
    [InlineData(20_000, false)]
    public async Task XmlUtilities_TryLoad_RejectsDeeplyNestedDocuments(int elementCount, bool expectedValid)
    {
        var content = string.Concat(Enumerable.Repeat("<a>", elementCount)) + string.Concat(Enumerable.Repeat("</a>", elementCount));
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));

        var document = await XmlUtilities.TryLoadDocumentWithoutClosingStream(stream, XunitCancellationToken).WaitAsync(TimeSpan.FromMinutes(1), XunitCancellationToken);

        Assert.Equal(expectedValid, document is not null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task XmlUtilities_Load_CanceledToken_Throws(bool readsSynchronously)
    {
        using Stream stream = readsSynchronously ? new MemoryStream("<a />"u8.ToArray()) : new AsynchronousMemoryStream("<a />"u8.ToArray());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => XmlUtilities.TryLoadDocumentWithoutClosingStream(stream, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void XmlUtilities_CreateXPath_OnlyCountsElements()
    {
        var document = XDocument.Parse("<!-- a --><root>text<a /><!-- b --><b>text<c /></b><?pi?><d /></root><!-- c -->");
        var paths = document.Descendants().Select(XmlUtilities.CreateXPath);
        Assert.Equal(["/*[1]", "/*[1]/*[1]", "/*[1]/*[2]", "/*[1]/*[2]/*[1]", "/*[1]/*[3]"], paths);
    }

    [Fact]
    public async Task ScanDirectory_ManyDirectories_FindsTheFilesOfEveryDirectory()
    {
        await using var directory = TemporaryDirectory.Create();
        var expected = new List<string>();
        var current = directory.FullPath;
        for (var depth = 0; depth < 20; depth++)
        {
            current /= "d" + depth.ToStringInvariant();
            for (var i = 0; i < 10; i++)
            {
                var path = current / i.ToStringInvariant() / "file.txt";
                Directory.CreateDirectory(path.Parent);
                await File.WriteAllTextAsync(path, "value", XunitCancellationToken);
                expected.Add(path);
            }
        }

        expected.Sort(StringComparer.Ordinal);
        foreach (var degreeOfParallelism in (int[])[1, 2, 16])
        {
            // The scanner is part of the library, so the directories are enumerated by several tasks
            var options = new ScannerOptions
            {
                DegreeOfParallelism = degreeOfParallelism,
                Scanners = [new RegexScanner { Regex = new Regex("(?<name>value)", RegexOptions.ExplicitCapture, TimeSpan.FromMinutes(1)), DependencyType = DependencyType.Unknown, FilePatterns = new GlobCollection(Glob.Parse("d0/**/*.txt", GlobDialect.Standard)) }],
            };
            var dependencies = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);
            Assert.Equal(expected, dependencies.Select(dependency => dependency.NameLocation!.FilePath).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task ScanDirectory_CustomScanner_FilesAreFilteredByOneTaskAtATime()
    {
        await using var directory = TemporaryDirectory.Create();
        for (var i = 0; i < 50; i++)
        {
            await File.WriteAllTextAsync(directory.CreateEmptyFile($"{i.ToStringInvariant()}/file.txt"), "", XunitCancellationToken);
        }

        var scanner = new NonConcurrentFilterScanner();
        await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { Scanners = [scanner] }, XunitCancellationToken);
        Assert.Equal(50, scanner.CallCount);
        Assert.False(scanner.WasCalledConcurrently);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(16, false)]
    [InlineData(16, true)]
    public async Task ScanDirectory_ExcludeGitIgnoredFiles(int degreeOfParallelism, bool usePredicates)
    {
        await using var directory = TemporaryDirectory.Create();
        string[] included =
        [
            "outside.txt",
            "repo/.dot/a.txt",
            "repo/a.txt",
            "repo/docs/deep/a/b/a.txt",
            "repo/src/App/a.txt",
            "repo/src/keep.ignored.txt",
            "repo/submodule/bin/a.txt",
            "repo/submodule/excluded.txt",
        ];
        string[] excluded =
        [
            "repo/.git/hooks/a.txt",
            "repo/a.ignored.txt",
            "repo/bin/a.txt",
            "repo/bin/reincluded.txt",
            "repo/excluded.txt",
            "repo/local-only.txt",
            "repo/src/App/a.ignored.txt",
            "repo/src/App/bin/a.txt",
            "repo/src/excluded.txt",
            "repo/submodule/.git/a.txt",
            "repo/submodule/sub.txt",
            "repo/worktrees/wt/a.txt",
        ];
        foreach (var file in included.Concat(excluded))
        {
            await WriteFile(file, "value");
        }

        await WriteFile("repo/.gitignore", "*.ignored.txt\nbin/\n/local-only.txt\n");
        await WriteFile("repo/bin/.gitignore", "!*\n");
        await WriteFile("repo/src/.gitignore", "!keep.ignored.txt\n");
        await WriteFile("repo/.git/info/exclude", "excluded.txt\nworktrees/\n");
        await WriteFile("repo/worktrees/wt/.git", "gitdir: ../../.git/worktrees/wt\n");
        await WriteFile("repo/submodule/.gitignore", "sub.txt\n");

        Assert.Equal(included.Order(StringComparer.Ordinal), await Scan("", excludeGitIgnoredFiles: true));
        Assert.Equal(included.Concat(excluded).Order(StringComparer.Ordinal), (await Scan("", excludeGitIgnoredFiles: false)).Order(StringComparer.Ordinal));

        // The rules of the parent directories apply, whatever the way the directory is written
        Assert.Equal(["repo/src/App/a.txt", "repo/src/keep.ignored.txt"], await Scan("repo/src", excludeGitIgnoredFiles: true));
        Assert.Equal(["repo/src/App/a.txt", "repo/src/keep.ignored.txt"], await Scan("repo/src/", excludeGitIgnoredFiles: true));

        // The directory that is scanned is never excluded itself
        Assert.Equal(["repo/bin/a.txt", "repo/bin/reincluded.txt"], await Scan("repo/bin", excludeGitIgnoredFiles: true));
        Assert.Equal(["repo/worktrees/wt/a.txt"], await Scan("repo/worktrees/wt", excludeGitIgnoredFiles: true));

        // A list of files is not filtered
        var listOptions = CreateOptions(excludeGitIgnoredFiles: true, usePredicates: false);
        Assert.Single(await DependencyScanner.ScanFilesAsync(directory.FullPath, [directory.GetFullPath("repo/bin/a.txt")], listOptions, XunitCancellationToken));

        async Task WriteFile(string path, string content)
        {
            var fullPath = directory.GetFullPath(path);
            Directory.CreateDirectory(fullPath.Parent);
            await File.WriteAllTextAsync(fullPath, content, XunitCancellationToken);
        }

        ScannerOptions CreateOptions(bool excludeGitIgnoredFiles, bool usePredicates)
        {
            return new ScannerOptions
            {
                DegreeOfParallelism = degreeOfParallelism,
                ExcludeGitIgnoredFiles = excludeGitIgnoredFiles,
                ShouldScanFilePredicate = usePredicates ? (ref FileSystemEntry entry) => entry.FileName.EndsWith(".txt", StringComparison.Ordinal) : null,
                ShouldRecursePredicate = usePredicates ? (ref FileSystemEntry entry) => true : null,
                Scanners = [new RegexScanner { Regex = new Regex("(?<name>value)", RegexOptions.ExplicitCapture, TimeSpan.FromMinutes(1)), DependencyType = DependencyType.Unknown }],
            };
        }

        async Task<string[]> Scan(string path, bool excludeGitIgnoredFiles)
        {
            var dependencies = await DependencyScanner.ScanDirectoryAsync(Path.Join(directory.FullPath, path), CreateOptions(excludeGitIgnoredFiles, usePredicates), XunitCancellationToken);
            return [.. dependencies.Select(dependency => Path.GetRelativePath(directory.FullPath, dependency.NameLocation!.FilePath).Replace('\\', '/')).Order(StringComparer.Ordinal)];
        }
    }

    [Fact]
    public async Task ScanDirectory_ExcludeGitIgnoredFiles_FilterFailureOfAnIgnoredFileIsNotReported()
    {
        await using var directory = TemporaryDirectory.Create();
        Directory.CreateDirectory(directory.GetFullPath(".git"));
        await File.WriteAllTextAsync(directory.GetFullPath(".gitignore"), ".gitignore\nignored.txt\n", XunitCancellationToken);
        await File.WriteAllTextAsync(directory.GetFullPath("ignored.txt"), "", XunitCancellationToken);
        await File.WriteAllTextAsync(directory.GetFullPath("a.txt"), "", XunitCancellationToken);

        var failures = new ConcurrentQueue<string>();
        var options = new ScannerOptions { ExcludeGitIgnoredFiles = true, Scanners = [new ShouldScanThrowScanner()], OnFileScanFailed = (path, _) => failures.Enqueue(Path.GetFileName(path)) };
        await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);
        Assert.Equal(["a.txt"], failures.ToArray());
    }

    [Fact]
    public async Task ScanDirectory_ExcludeGitIgnoredFiles_CustomFileSystem_Throws()
    {
        var options = new ScannerOptions { ExcludeGitIgnoredFiles = true, FileSystem = new InMemoryFileSystem() };
        await Assert.ThrowsAsync<NotSupportedException>(() => DependencyScanner.ScanDirectoryAsync("/repo", options, XunitCancellationToken));
    }

    [Fact]
    public async Task ScanDirectory_ParallelEnumeration_CanceledByCallback()
    {
        await using var directory = TemporaryDirectory.Create();
        for (var i = 0; i < 50; i++)
        {
            await File.WriteAllTextAsync(directory.CreateEmptyFile($"{i.ToStringInvariant()}/global.json"), """{ "sdk": { "version": "1.0.0" } }""", XunitCancellationToken);
        }

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions(), _ =>
        {
            cancellationTokenSource.Cancel();
            cancellationTokenSource.Token.ThrowIfCancellationRequested();
        }, cancellationTokenSource.Token).WaitAsync(TimeSpan.FromMinutes(1), XunitCancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(20_000)]
    public async Task ScannedFileStream_ReadsLikeAMemoryStream(int length)
    {
        await using var directory = TemporaryDirectory.Create();
        var content = new byte[length];
        for (var i = 0; i < content.Length; i++)
        {
            content[i] = (byte)(i * 31 >> 3);
        }

        var path = directory.GetFullPath("file.bin");
        await File.WriteAllBytesAsync(path, content, XunitCancellationToken);

        using var stream = ScannedFileStream.Open(path);
        if (length > 0 || OperatingSystem.IsWindows())
        {
            Assert.IsType<ScannedFileStream>(stream);
        }
        else
        {
            // The special files, such as the named pipes, look like empty files, which are not opened
            Assert.IsType<MemoryStream>(stream);
        }

        Assert.Equal(length, stream.Length);
        foreach (var bufferSize in (int[])[1, 7, 1024, 4096, 5000, 30_000])
        {
            foreach (var start in (int[])[0, length / 2, length, length + 10])
            {
                stream.Seek(start, SeekOrigin.Begin);
                using var actual = new MemoryStream();
                var buffer = new byte[bufferSize];
                while (true)
                {
                    var task = stream.ReadAsync(buffer, XunitCancellationToken);
                    Assert.True(task.IsCompleted);
                    var read = await task;
                    if (read is 0)
                        break;

                    actual.Write(buffer, 0, read);
                }

                Assert.Equal(Math.Max(start, length), stream.Position);
                Assert.Equal(content.AsSpan(Math.Min(start, length)).ToArray(), actual.ToArray());
            }
        }

        // A seek inside and outside of the buffered part
        for (var i = 0; i < 200 && length > 0; i++)
        {
            var position = i * 7919 % length;
            stream.Position = position;
            Assert.Equal((int)content[position], stream.ReadByte());
        }
    }

    [Fact]
    public async Task ScannedFileStream_InvalidOperations()
    {
        await using var directory = TemporaryDirectory.Create();
        var path = directory.CreateEmptyFile("file.txt");

        Assert.Throws<FileNotFoundException>(() => ScannedFileStream.Open(directory.GetFullPath("missing.txt")));

        var stream = ScannedFileStream.Open(path);
        Assert.True(stream.CanRead);
        Assert.True(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.Position = -1);
        Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.ReadAsync(new byte[1], new CancellationToken(canceled: true)));

        await stream.DisposeAsync();
        await stream.DisposeAsync();
        Assert.False(stream.CanRead);
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("//")]
    [InlineData("/*")]
    [InlineData("/**")]
    [InlineData("/*/")]
    [InlineData("/**/")]
    [InlineData("/**/ ")]
    [InlineData("/* a\n*/\n")]
    [InlineData("// a\n")]
    [InlineData("// a\r")]
    [InlineData("\n\r \t\v\f")]
    [InlineData("using System;\n")]
    [InlineData("/ a\n")]
    [InlineData("[assembly: A]\n")]
    [InlineData("#nullable enable\n")]
    [InlineData("#if A\n")]
    [InlineData("#!/usr/bin/dotnet\n")]
    [InlineData("\u00A0")]
    [InlineData("\u2003")]
    [InlineData("\u0085")]
    [InlineData("\u001F")]
    [InlineData("\0")]
    [InlineData("\u00E9\n")]
    public async Task DotNetFileBasedApp_FirstBytesCheck_AgreesWithTheScan(string prefix)
    {
        Encoding[] encodings = [new UTF8Encoding(false), new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true), new UTF32Encoding(false, true), new UTF32Encoding(true, true)];
        string[] separators = ["", "\n", new string(' ', 1500), "//" + new string('a', 1500) + "\n", "/*" + new string('a', 1500) + "*/", "/*" + new string('a', 1500) + "*/\n"];
        foreach (var encoding in encodings)
        {
            foreach (var separator in separators)
            {
                byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes(prefix + separator + "#:package A@1.0.0\n")];
                using var synchronousStream = new MemoryStream(content);
                using var asynchronousStream = new AsynchronousMemoryStream(content);
                var actual = await Scan(synchronousStream);
                var expected = await Scan(asynchronousStream);
                Assert.Equal(expected, actual);
            }
        }

        static async Task<string[]> Scan(Stream stream)
        {
            var options = new ScannerOptions { FileSystem = new SingleStreamFileSystem(stream), Scanners = [new DotNetFileBasedAppDependencyScanner()] };
            var dependencies = await DependencyScanner.ScanFileAsync("/repo", "/repo/app.cs", options, XunitCancellationToken);
            return [.. dependencies.Select(dependency => $"{dependency.Name} {dependency.NameLocation} {dependency.Version} {dependency.VersionLocation}")];
        }
    }

    [Fact]
    public async Task XmlUtilities_Load_RejectsDocumentsLargerThanTheLimit()
    {
        var content = "<a>" + new string('x', 100) + "</a>";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));

        await Assert.ThrowsAsync<XmlException>(() => XmlUtilities.LoadDocumentAsync(stream, LoadOptions.None, XmlUtilities.MaxDepth, maxCharactersInDocument: 50, XunitCancellationToken));

        stream.Position = 0;
        var document = await XmlUtilities.LoadDocumentAsync(stream, LoadOptions.None, XmlUtilities.MaxDepth, maxCharactersInDocument: 200, XunitCancellationToken);
        Assert.Equal(new string('x', 100), document.Root!.Value);
    }

    [Fact]
    public async Task TextLocation_Update_FileThatIsNotValidUtf8_ThrowsWithoutModifyingTheFile()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("requirements.txt");
        byte[] original = [.. "# caf"u8, 0xE9, .. "\nrequests==1.0.0\n"u8];
        await File.WriteAllBytesAsync(filePath, original, XunitCancellationToken);

        var location = new TextLocation(FileSystem.Instance, filePath, line: 2, column: 11, length: 5);
        await Assert.ThrowsAsync<DependencyScannerException>(() => location.UpdateAsync("1.0.0", "2.0.0", XunitCancellationToken));

        Assert.Equal(original, await File.ReadAllBytesAsync(filePath, XunitCancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextLocation_Update_PreservesTheByteOrderMark(bool withBom)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("requirements.txt");
        byte[] bom = withBom ? [0xEF, 0xBB, 0xBF] : [];
        await File.WriteAllBytesAsync(filePath, [.. bom, .. "# café\nrequests==1.0.0\n"u8], XunitCancellationToken);

        var location = new TextLocation(FileSystem.Instance, filePath, line: 2, column: 11, length: 5);
        await location.UpdateAsync("1.0.0", "2.0.0", XunitCancellationToken);

        Assert.Equal([.. bom, .. "# café\nrequests==2.0.0\n"u8], await File.ReadAllBytesAsync(filePath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("a\rFROM b:1", 2)]
    [InlineData("a\r\nFROM b:1", 2)]
    [InlineData("a\r\r\nFROM b:1", 3)]
    [InlineData("a\n\rFROM b:1", 3)]
    public void TextLocation_FromIndex_EndsLinesOnCarriageReturnsAndLineFeeds(string text, int expectedLine)
    {
        var index = text.IndexOf("b:1", StringComparison.Ordinal);

        var location = TextLocation.FromIndex(FileSystem.Instance, "file.txt", text, index, length: 3);

        Assert.Equal(expectedLine, location.LineNumber);
        Assert.Equal(6, location.LinePosition);
    }

    [Theory]
    [InlineData("\r", 3)]
    [InlineData("\r\r\n", 5)]
    public async Task TextLocation_Update_EndsLinesOnCarriageReturns(string newLine, int line)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("file.txt");
        var original = "a" + newLine + "b" + newLine + "value: 1.0.0" + newLine;
        await File.WriteAllTextAsync(filePath, original, XunitCancellationToken);

        // The line number as TextReader.ReadLine counts it
        var location = new TextLocation(FileSystem.Instance, filePath, line, column: 8, length: 5);
        await location.UpdateAsync("1.0.0", "2.0.0", XunitCancellationToken);

        Assert.Equal(original.Replace("1.0.0", "2.0.0", StringComparison.Ordinal), await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("xml")]
    [InlineData("json")]
    public async Task Location_Update_CancellationAfterReadingTheFile_DoesNotModifyTheFile(string kind)
    {
        const string XmlContent = "<Project><Version>1.0.0</Version></Project>";
        var (content, location) = kind switch
        {
            "text" => ("version: 1.0.0", (Func<IFileSystem, Location>)(fileSystem => new TextLocation(fileSystem, "file", line: 1, column: 10, length: 5))),
            "xml" => (XmlContent, fileSystem => new XmlLocation(fileSystem, "file", XDocument.Parse(XmlContent).Root!.Element("Version")!)),
            _ => ("{\"version\":\"1.0.0\"}", fileSystem => new JsonLocation(fileSystem, "file", "$['version']", -1, -1)),
        };

        using var cancellationTokenSource = new CancellationTokenSource();
        await using var stream = CancelAtEndOfStreamMemoryStream.Create(Encoding.UTF8.GetBytes(content), cancellationTokenSource);
        var fileSystem = new SingleStreamFileSystem(stream);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => location(fileSystem).UpdateAsync("1.0.0", "2.0.0", cancellationTokenSource.Token));

        Assert.Equal(content, Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task JsonLocation_UpdatePart_ValueOnlyFoundInAnotherPart_Throws()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("renovate.json");

        // The location was recorded for "github>org/cfg#1.0.0", then the file changed
        const string Original = """{"extends":["github>org/1.0.0#2.0.0"]}""";
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var location = new JsonLocation(FileSystem.Instance, filePath, "$['extends'][0]", 15, 5);
        await Assert.ThrowsAsync<DependencyScannerException>(() => location.UpdateAsync("1.0.0", "3.0.0", XunitCancellationToken));

        Assert.Equal(Original, await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("github>org/configuration", """{"extends":["github>org/configuration#2.0.0"]}""")]
    [InlineData("github>o/c", """{"extends":["github>o/c#2.0.0"]}""")]
    [InlineData("github>org/configuration-1.0.0", """{"extends":["github>org/configuration-1.0.0#2.0.0"]}""")]
    public async Task JsonLocation_UpdatePart_AfterRenamingThePrecedingPart(string newName, string expected)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("renovate.json");
        const string Original = """{"extends":["github>org/cfg#1.0.0"]}""";
        await File.WriteAllTextAsync(filePath, Original, XunitCancellationToken);

        var nameLocation = new JsonLocation(FileSystem.Instance, filePath, "$['extends'][0]", 0, "github>org/cfg".Length);
        var versionLocation = new JsonLocation(FileSystem.Instance, filePath, "$['extends'][0]", "github>org/cfg#".Length, "1.0.0".Length);
        var dependency = new Dependency("github>org/cfg", "1.0.0", DependencyType.RenovateConfiguration, nameLocation, versionLocation);
        await dependency.UpdateNameAsync(newName, XunitCancellationToken);
        await dependency.UpdateVersionAsync("2.0.0", XunitCancellationToken);

        Assert.Equal(expected, await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("""{"extends":["github>org/configuration#1.0.0"]}""")]
    [InlineData("""{"extends":["x","github>org/cfg#1.0.0"]}""")]
    [InlineData("""{"extends":["github>org/abc#1.0.0"]}""")]
    [InlineData("""{"extends":["github>org/cfg#1.0.0"],"extends":["github>org/cfg#1.0.0"]}""")]
    public async Task JsonLocation_FileChangedSinceScan_ThrowsAndKeepsTheFile(string changedContent)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("renovate.json");
        await File.WriteAllTextAsync(filePath, """{"extends":["github>org/cfg#1.0.0"]}""", XunitCancellationToken);
        var dependency = Assert.Single(await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options: null, XunitCancellationToken));

        await File.WriteAllTextAsync(filePath, changedContent, XunitCancellationToken);

        await Assert.ThrowsAsync<DependencyScannerException>(() => dependency.UpdateVersionAsync("2.0.0", XunitCancellationToken));
        Assert.Equal(changedContent, await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("FROM node:18\n", "library/node", "FROM library/node:20\n", "FROM library/node:22\n")]
    [InlineData("FROM library/node:18\n", "node", "FROM node:20\n", "FROM node:22\n")]
    [InlineData("FROM node:18 AS build\n", "n", "FROM n:20 AS build\n", "FROM n:22 AS build\n")]
    public async Task TextLocation_UpdateNameThenVersionOnTheSameLine(string original, string newName, string expected, string expectedAfterSecondUpdate)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("Dockerfile");
        await File.WriteAllTextAsync(filePath, original, XunitCancellationToken);
        var dependency = Assert.Single(await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { Scanners = [new DockerfileDependencyScanner()] }, XunitCancellationToken));

        await dependency.UpdateNameAsync(newName, XunitCancellationToken);
        await dependency.UpdateVersionAsync("20", XunitCancellationToken);
        Assert.Equal(expected, await File.ReadAllTextAsync(filePath, XunitCancellationToken));

        // A location expects the value it wrote last, so it can be updated again
        await dependency.VersionLocation!.UpdateAsync("22", XunitCancellationToken);
        Assert.Equal(expectedAfterSecondUpdate, await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Fact]
    public async Task TextLocation_UpdateWithoutOldValue_ChecksTheScannedValue()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("Dockerfile");
        await File.WriteAllTextAsync(filePath, "FROM node:18\n", XunitCancellationToken);
        var dependency = Assert.Single(await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { Scanners = [new DockerfileDependencyScanner()] }, XunitCancellationToken));

        const string Modified = "FROM nginx:18\n";
        await File.WriteAllTextAsync(filePath, Modified, XunitCancellationToken);

        await Assert.ThrowsAsync<DependencyScannerException>(() => dependency.NameLocation!.UpdateAsync("python", XunitCancellationToken));
        Assert.Equal(Modified, await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("xml")]
    [InlineData("json")]
    public async Task Location_UpdateWithoutOldValue_UnknownValue_Throws(string kind)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("file");
        const string XmlContent = "<Project Sdk=\"My.Sdk/1.0.0\" />";
        var (content, location) = kind switch
        {
            "text" => ("version: 1.0.0", (Location)new TextLocation(FileSystem.Instance, filePath, line: 1, column: 10, length: 5)),
            "xml" => (XmlContent, new XmlLocation(FileSystem.Instance, filePath, XDocument.Parse(XmlContent).Root!, XDocument.Parse(XmlContent).Root!.Attribute("Sdk"), column: 7, length: 5)),
            _ => ("{\"version\":\"1.0.0\"}", new JsonLocation(FileSystem.Instance, filePath, "$['version']", 0, 5)),
        };
        await File.WriteAllTextAsync(filePath, content, XunitCancellationToken);

        await Assert.ThrowsAsync<DependencyScannerException>(() => location.UpdateAsync("2.0.0", XunitCancellationToken));
        Assert.Equal(content, await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Fact]
    public async Task XmlLocation_UpdateNameThenVersionInTheSameAttribute()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("test.csproj");
        await File.WriteAllTextAsync(filePath, "<Project Sdk=\"My.Sdk/1.2.3\" />", XunitCancellationToken);
        var dependency = Assert.Single(await DependencyScanner.ScanDirectoryAsync(directory.FullPath, new ScannerOptions { Scanners = [new MsBuildReferencesDependencyScanner()] }, XunitCancellationToken));
        Assert.Equal("My.Sdk", dependency.Name);

        await dependency.UpdateNameAsync("Other.Longer.Sdk", XunitCancellationToken);
        await dependency.UpdateVersionAsync("2.0.0", XunitCancellationToken);
        await dependency.UpdateVersionAsync("3.0.0", XunitCancellationToken);

        Assert.Equal("<Project Sdk=\"Other.Longer.Sdk/3.0.0\" />", await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    [Fact]
    public async Task JsonLocation_UpdatePartWithoutOldValue_AfterRenamingThePrecedingPart()
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory.GetFullPath("renovate.json");
        await File.WriteAllTextAsync(filePath, """{"extends":["github>org/cfg#1.0.0"]}""", XunitCancellationToken);

        var nameLocation = new JsonLocation(FileSystem.Instance, filePath, "$['extends'][0]", 0, "github>org/cfg".Length);
        var versionLocation = new JsonLocation(FileSystem.Instance, filePath, "$['extends'][0]", "github>org/cfg#".Length, "1.0.0".Length);
        var dependency = new Dependency("github>org/cfg", "1.0.0", DependencyType.RenovateConfiguration, nameLocation, versionLocation);

        await dependency.UpdateNameAsync("github>org/configuration", XunitCancellationToken);
        await versionLocation.UpdateAsync("2.0.0", XunitCancellationToken);
        await dependency.UpdateVersionAsync("3.0.0", XunitCancellationToken);

        Assert.Equal("""{"extends":["github>org/configuration#3.0.0"]}""", await File.ReadAllTextAsync(filePath, XunitCancellationToken));
    }

    private static async Task<XDocument> LoadXmlDocument(string filePath)
    {
        await using var stream = File.OpenRead(filePath);
        return await XmlUtilities.LoadDocumentWithoutClosingStreamAsync(stream, XunitCancellationToken);
    }

    [Fact]
    public async Task GetEncodingAsync_ReadUntilCountOrEndAsync_ReadsBufferUsingSlices()
    {
        await using var stream = new RestrictedStream(new MemoryStream([0xEF, 0xBB, 0xBF, (byte)'a']), new RestrictedStreamOptions
        {
            AllowAsynchronousCalls = true,
            AllowReading = true,
            MaxReadLength = 1,
        });

        var encoding = await StreamUtilities.GetEncodingAsync(stream, XunitCancellationToken);

        Assert.Equal(Encoding.UTF8.WebName, encoding.WebName);
    }

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'a' }, 65001)] // UTF-8
    [InlineData(new byte[] { 0xFF, 0xFE, (byte)'a', 0x00 }, 1200)] // UTF-16LE
    [InlineData(new byte[] { 0xFE, 0xFF, 0x00, (byte)'a' }, 1201)] // UTF-16BE
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }, 12000)] // UTF-32LE
    [InlineData(new byte[] { 0x00, 0x00, 0xFE, 0xFF }, 12001)] // UTF-32BE
    public async Task GetEncodingAsync_DetectsBom(byte[] content, int expectedCodePage)
    {
        await using var stream = new MemoryStream(content);

        var encoding = await StreamUtilities.GetEncodingAsync(stream, XunitCancellationToken);

        Assert.Equal(expectedCodePage, encoding.CodePage);
    }

    [Fact]
    public async Task GetEncodingAsync_DoesNotDetectUtf7()
    {
        await using var stream = new MemoryStream("+/v8"u8.ToArray());

        var encoding = await StreamUtilities.GetEncodingAsync(stream, XunitCancellationToken);

        Assert.Equal(Encoding.UTF8.CodePage, encoding.CodePage);
    }

    [Fact]
    public async Task CreateReaderAsync_DetectsUtf8Bom_WhenStreamReadsOneByteAtATime()
    {
        await using var stream = new RestrictedStream(new MemoryStream([0xEF, 0xBB, 0xBF, (byte)'a']), new RestrictedStreamOptions
        {
            AllowAsynchronousCalls = true,
            AllowReading = true,
            AllowSeeking = true,
            MaxReadLength = 1,
        });

        using var reader = await StreamUtilities.CreateReaderAsync(stream, XunitCancellationToken);
        var text = await reader.ReadToEndAsync(XunitCancellationToken);

        Assert.Equal("a", text);
    }

    [Fact]
    public async Task DetectUnsupportedType()
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath($"text.txt"), "", XunitCancellationToken);

        var failures = new ConcurrentQueue<Exception>();
        var options = new ScannerOptions { Scanners = [new ReportUnsupportedDependencyType()], OnFileScanFailed = (_, exception) => failures.Enqueue(exception) };
        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);

        Assert.Empty(items);
        Assert.IsType<InvalidOperationException>(Assert.Single(failures));
    }

    [Fact]
    public async Task FilterIncludedTypes()
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath($"text.txt"), "", XunitCancellationToken);
        var options = new ScannerOptions
        {
            Scanners = [new ScannerWithTypes([DependencyType.NuGet, DependencyType.Npm])],
            IncludedDependencyTypes = [DependencyType.NuGet],
        };

        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);
        var item = Assert.Single(items);
        Assert.Equal(DependencyType.NuGet, item.Type);
    }

    [Fact]
    public async Task FilterExcludedTypes()
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath($"text.txt"), "", XunitCancellationToken);
        var options = new ScannerOptions
        {
            Scanners = [new ScannerWithTypes([DependencyType.NuGet, DependencyType.Npm])],
            ExcludedDependencyTypes = [DependencyType.NuGet],
        };

        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);
        var item = Assert.Single(items);
        Assert.Equal(DependencyType.Npm, item.Type);
    }

    [Fact]
    public async Task FilterIncludedExcludedTypes()
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath($"text.txt"), "", XunitCancellationToken);
        var options = new ScannerOptions
        {
            Scanners = [new ScannerWithTypes([DependencyType.NuGet, DependencyType.Npm, DependencyType.PyPi])],
            IncludedDependencyTypes = [DependencyType.Npm],
            ExcludedDependencyTypes = [DependencyType.NuGet],
        };

        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);
        var item = Assert.Single(items);
        Assert.Equal(DependencyType.Npm, item.Type);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(31)]
    [InlineData(64)]
    public async Task ReportDependency_SupportedTypeWithLargeValue(int typeValue)
    {
        await using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.GetFullPath($"text.txt"), "", XunitCancellationToken);
        var type = (DependencyType)typeValue;
        var options = new ScannerOptions { Scanners = [new ScannerWithTypes([DependencyType.NuGet, type])] };

        var items = await DependencyScanner.ScanDirectoryAsync(directory.FullPath, options, XunitCancellationToken);

        Assert.Equal([DependencyType.NuGet, type], items.Select(item => item.Type).Order());
    }

    private sealed class ScannerWithTypes(DependencyType[] types) : DependencyScanner
    {
        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = types;

        public override ValueTask ScanAsync(ScanFileContext context)
        {
            foreach (var type in types)
            {
                context.ReportDependency(this, "", "", type, nameLocation: null, new TextLocation(FileSystem.Instance, context.FullPath, 1, 1, 1));
            }

            return ValueTask.CompletedTask;
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => true;
    }

    private sealed class DummyScanner : DependencyScanner
    {
        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.Unknown];

        public override ValueTask ScanAsync(ScanFileContext context)
        {
            context.ReportDependency(this, "", "", DependencyType.Unknown, nameLocation: null, new TextLocation(FileSystem.Instance, context.FullPath, 1, 1, 1));
            return ValueTask.CompletedTask;
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => true;
    }

    private sealed class DummyScannerNeverMatch : DependencyScanner
    {
        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.Unknown];

        public override ValueTask ScanAsync(ScanFileContext context)
        {
            context.ReportDependency(this, "", "", DependencyType.Unknown, nameLocation: null, new TextLocation(FileSystem.Instance, context.FullPath, 1, 1, 1));
            return ValueTask.CompletedTask;
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => false;
    }

    private sealed class ConcurrencyProbeScanner(int expectedConcurrency) : DependencyScanner
    {
        private readonly TaskCompletionSource _reachedExpectedConcurrency = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _currentConcurrency;

        public bool ReachedExpectedConcurrency => _reachedExpectedConcurrency.Task.IsCompletedSuccessfully;

        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [];

        public override async ValueTask ScanAsync(ScanFileContext context)
        {
            if (Interlocked.Increment(ref _currentConcurrency) >= expectedConcurrency)
            {
                _reachedExpectedConcurrency.TrySetResult();
            }

            // Wait for the other workers to pick up a file, without blocking the scan forever when they never do
            await Task.WhenAny(_reachedExpectedConcurrency.Task, Task.Delay(TimeSpan.FromSeconds(5), context.CancellationToken)).ConfigureAwait(false);
            Interlocked.Decrement(ref _currentConcurrency);
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => true;
    }

    private sealed class ScanThrowScanner : DependencyScanner
    {
        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [];

        public override ValueTask ScanAsync(ScanFileContext context)
        {
            throw new InvalidOperationException();
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => true;
    }

    private sealed class CountingScanThrowScanner : DependencyScanner
    {
        private int _scanCount;

        public int ScanCount => Volatile.Read(ref _scanCount);

        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [];

        public override ValueTask ScanAsync(ScanFileContext context)
        {
            Interlocked.Increment(ref _scanCount);
            throw new InvalidOperationException();
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => true;
    }

    private sealed class ThrowOnFileNameScanner(string failingFileName) : DependencyScanner
    {
        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.Unknown];

        public override ValueTask ScanAsync(ScanFileContext context)
        {
            context.ReportDependency(this, "", "", DependencyType.Unknown, nameLocation: null, new TextLocation(context.FileSystem, context.FullPath, 1, 1, 1));
            if (Path.GetFileName(context.FullPath) == failingFileName)
                throw new FormatException();

            return ValueTask.CompletedTask;
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => true;
    }

    /// <summary>Reads the whole content, then reports a dependency.</summary>
    private sealed class ReadContentScanner : DependencyScanner
    {
        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.Unknown];

        public override async ValueTask ScanAsync(ScanFileContext context)
        {
            await context.Content.CopyToAsync(Stream.Null, context.CancellationToken);
            context.ReportDependency(this, "", "", DependencyType.Unknown, nameLocation: null, new TextLocation(context.FileSystem, context.FullPath, 1, 1, 1));
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => true;
    }

    private sealed class ShouldScanThrowScanner : DependencyScanner
    {
        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [];

        public override ValueTask ScanAsync(ScanFileContext context)
        {
            return ValueTask.CompletedTask;
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => throw new InvalidOperationException();
    }

    private sealed class ReportUnsupportedDependencyType : DependencyScanner
    {
        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.NuGet];

        public override ValueTask ScanAsync(ScanFileContext context)
        {
            context.ReportDependency(this, "", "", DependencyType.Unknown, nameLocation: null, new TextLocation(FileSystem.Instance, context.FullPath, 1, 1, 1));
            return ValueTask.CompletedTask;
        }

        protected override bool ShouldScanFileCore(CandidateFileContext file) => true;
    }

    private sealed class CancelAtEndOfStreamMemoryStream(CancellationTokenSource cancellationTokenSource) : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => CancelAtEnd(base.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => CancelAtEnd(base.Read(buffer));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => CancelAtEnd(await base.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => CancelAtEnd(await base.ReadAsync(buffer, cancellationToken));

        public static CancelAtEndOfStreamMemoryStream Create(byte[] content, CancellationTokenSource cancellationTokenSource)
        {
            var stream = new CancelAtEndOfStreamMemoryStream(cancellationTokenSource);
            stream.Write(content);
            stream.Position = 0;
            return stream;
        }

        private int CancelAtEnd(int read)
        {
            if (read == 0)
            {
                cancellationTokenSource.Cancel();
            }

            return read;
        }
    }

    /// <summary>A stream that is not known to read synchronously, so the scanners do not take the paths that require it.</summary>
    private sealed class CancelOnReadMemoryStream(CancellationTokenSource cancellationTokenSource) : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw Cancel();
        public override int Read(Span<byte> buffer) => throw Cancel();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw Cancel();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw Cancel();

        private OperationCanceledException Cancel()
        {
            cancellationTokenSource.Cancel();
            return new OperationCanceledException(cancellationTokenSource.Token);
        }
    }

    private sealed class AsynchronousMemoryStream(byte[] content) : MemoryStream(content);

    private sealed class NonConcurrentFilterScanner : DependencyScanner
    {
        private int _activeCalls;

        public int CallCount { get; private set; }
        public bool WasCalledConcurrently { get; private set; }

        protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.Unknown];

        public override ValueTask ScanAsync(ScanFileContext context) => ValueTask.CompletedTask;

        protected override bool ShouldScanFileCore(CandidateFileContext file)
        {
            if (Interlocked.Increment(ref _activeCalls) > 1)
            {
                WasCalledConcurrently = true;
            }

            CallCount++;
            Thread.Sleep(1);
            Interlocked.Decrement(ref _activeCalls);
            return false;
        }
    }

    [Fact]
    public void LinkSibling_ManyDependenciesShareALocation()
    {
        // Copying the siblings for each new one would allocate more than 1 GB
        const int Count = 20_000;
        var fileSystem = new InMemoryFileSystem();
        var shared = new TestLocation(fileSystem);
        var names = Enumerable.Range(0, Count).Select(_ => new TestLocation(fileSystem)).ToArray();

        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 2; i++)
        {
            foreach (var name in names)
            {
                _ = new Dependency("a", "1", DependencyType.DockerImage, name, shared);
            }
        }

        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;
        Assert.True(allocatedBytes < 50_000_000, $"{allocatedBytes} bytes");
        Assert.Equal(names, shared.GetSiblings());
        Assert.All(names, name => Assert.Same(shared, Assert.Single(name.GetSiblings())));
    }

    [Fact]
    public void LinkSibling_ConcurrentCalls()
    {
        var fileSystem = new InMemoryFileSystem();
        var shared = new TestLocation(fileSystem);
        var names = Enumerable.Range(0, 1000).Select(_ => new TestLocation(fileSystem)).ToArray();
        Parallel.For(0, names.Length * 4, i => shared.LinkSibling(names[i % names.Length]));
        shared.LinkSibling(shared);
        Assert.True(shared.GetSiblings().ToHashSet().SetEquals(names));
        Assert.HasCount(names.Length, shared.GetSiblings());
    }

    private sealed class TestLocation(IFileSystem fileSystem) : Location(fileSystem, "Dockerfile")
    {
        public override bool IsUpdatable => false;

        protected internal override Task UpdateCoreAsync(string? oldValue, string newValue, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class SingleStreamFileSystem(Stream stream) : IFileSystem
    {
        public Stream OpenRead(string path) => stream;
        public Stream OpenReadWrite(string path) => stream;
        public IEnumerable<string> GetFiles(string path, string pattern, SearchOption searchOptions) => throw new NotSupportedException();
    }

    private sealed class InMemoryFileSystem : IFileSystem
    {
        private readonly List<(string Path, byte[] Content)> _files = [];
        private readonly HashSet<string> _unreadableFiles = new(StringComparer.Ordinal);

        public bool ReturnNonSeekableStreams { get; init; }

        public ConcurrentQueue<SearchOption> GetFilesSearchOptions { get; } = [];

        public void AddUnreadableFile(string path)
        {
            _unreadableFiles.Add(path);
        }

        public void AddFile(string path, byte[] content)
        {
            _files.Add((path, content));
        }

        public void AddFile(string path, string content)
        {
            _files.Add((path, Encoding.UTF8.GetBytes(content)));
        }

        public Stream OpenRead(string path)
        {
            if (_unreadableFiles.Contains(path))
                throw new UnauthorizedAccessException("Access denied: " + path);

            foreach (var file in _files)
            {
                if (file.Path == path)
                {
                    Stream stream = new MemoryStream(file.Content);
                    if (ReturnNonSeekableStreams)
                    {
                        stream = new RestrictedStream(stream, new RestrictedStreamOptions { AllowReading = true, AllowSynchronousCalls = true, AllowAsynchronousCalls = true, AllowSeeking = false });
                    }

                    return stream;
                }
            }

            throw new FileNotFoundException("File not found", path);
        }

        /// <summary>Lists the files under a directory. Paths use <c>/</c>, and directories exist when they contain a file.</summary>
        public IEnumerable<string> GetFiles(string path, string pattern, SearchOption searchOptions)
        {
            Assert.Equal("*", pattern);
            GetFilesSearchOptions.Enqueue(searchOptions);

            var prefix = path.TrimEnd('/') + "/";
            var files = _files.Select(file => file.Path).Where(filePath => filePath.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            if (files.Length is 0)
                throw new DirectoryNotFoundException(path);

            return files.Where(filePath => searchOptions is SearchOption.AllDirectories || !filePath.AsSpan(prefix.Length).Contains('/'));
        }

        public Stream OpenReadWrite(string path) => throw new NotSupportedException();
    }
}
