using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NuGet.Configuration;
using NuGet.Versioning;

namespace Meziantou.Framework.DependencyScanning.Tool.Tests;

public sealed class FunctionalTests
{
    private readonly ITestOutputHelper _testOutputHelper;

    public FunctionalTests(ITestOutputHelper testOutputHelper)
    {
        _testOutputHelper = testOutputHelper;
    }

    private static string[] Urls(IReadOnlyList<PackageSource> sources) => [.. sources.Select(source => source.Source)];

    [Fact]
    public async Task UpdateNuGetPackage()
    {
        await using var tempDir = TemporaryDirectory.Create();

        var path = tempDir.CreateEmptyFile("test.csproj");
        await File.WriteAllTextAsync(path, """
            <Project>
                <ItemGroup>
                    <PackageReference Include="Meziantou.Framework" Version="1.0.0" />
                </ItemGroup>
            </Project>
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath], console.ConfigureConsole);
        Assert.Equal(0, result);

        var deps = await ScanDependencies(tempDir);
        Assert.True(SemanticVersion.Parse(deps[0].Version!) > SemanticVersion.Parse("1.0.700"));
    }

    [Fact]
    public async Task UpdateNuGetPackage_SharedProperty()
    {
        await using var tempDir = TemporaryDirectory.Create();

        var path = tempDir.CreateEmptyFile("test.csproj");
        await File.WriteAllTextAsync(path, """
            <Project>
                <PropertyGroup>
                    <MeziantouVersion>1.0.0</MeziantouVersion>
                </PropertyGroup>
                <ItemGroup>
                    <PackageReference Include="Meziantou.Framework" Version="$(MeziantouVersion)" />
                    <PackageReference Include="Meziantou.Framework.FullPath" Version="$(MeziantouVersion)" />
                </ItemGroup>
            </Project>
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath], console.ConfigureConsole);
        Assert.Equal(0, result);

        // The first dependency updates the property, so the second one, which shares it, is not updated again
        Assert.Contains("1 dependencies updated", console.Output);
        var deps = await ScanDependencies(tempDir);
        Assert.All(deps, dep => Assert.Equal("$(MeziantouVersion)", dep.RawVersion));
        Assert.Single(deps.Select(dep => dep.Version).Distinct(StringComparer.Ordinal));
        Assert.True(SemanticVersion.Parse(deps[0].Version!) > SemanticVersion.Parse("1.0.700"));
    }

    [Fact]
    public async Task UpdateDotNetSdk()
    {
        await using var tempDir = TemporaryDirectory.Create();

        var path = tempDir.CreateEmptyFile("global.json");
        await File.WriteAllTextAsync(path, """
            {
              "sdk": {
                "version": "8.0.404"
              }
            }
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);

        // Every supported .NET channel publishes a new SDK on the same day, so the default 7-day minimum age
        // rejects all of them during the week following a release. The age filter is covered by MinimumAgeTests.
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath, "--dependency-type", "DotNetSdk", "--minimum-age", "0"], console.ConfigureConsole);
        Assert.Equal(0, result);

        var dependencies = await DependencyScanner.ScanDirectoryAsync(tempDir.FullPath, options: null, XunitCancellationToken);
        var sdk = Assert.Single(dependencies, static dep => dep.Type is DependencyType.DotNetSdk);
        Assert.True(SemanticVersion.Parse(sdk.Version!) > SemanticVersion.Parse("8.0.404"));
    }

    [Theory]
    [InlineData(DependencyType.NuGet)]
    [InlineData(DependencyType.Npm)]
    [InlineData(DependencyType.DockerImage)]
    [InlineData(DependencyType.GitHubActions)]
    public async Task UpdatersRequiringAPackageNameIgnoreNamelessDependencies(DependencyType dependencyType)
    {
        var dependency = new Dependency(name: null, "1.0.0", dependencyType, nameLocation: null, versionLocation: null);

        var context = new UpdaterContext(new CommandDiagnostics(TextWriter.Null));
        foreach (var updater in new PackageUpdater[] { new NuGetPackageUpdater(context), new NpmPackageUpdater(context), new DockerPackageUpdater(context), new GitHubActionsUpdater(context) })
        {
            Assert.Null(await updater.GetUpdatedVersionAsync(dependency, XunitCancellationToken));
        }
    }

    [Fact]
    public async Task FilterDependencyType()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("a.csproj"), """
            <Project>
                <ItemGroup>
                    <PackageReference Include="Meziantou.Framework" Version="1.0.0" />
                </ItemGroup>
            </Project>
            """, XunitCancellationToken);

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("package.json"), """
            {
            "dependencies": {
                "npm": "8.0.0"
              }
            }
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath, "--dependency-type", "Npm"], console.ConfigureConsole);
        Assert.Equal(0, result);

        var deps = await ScanDependencies(tempDir);
        Assert.Equal("1.0.0", deps[0].Version);
        Assert.True(SemanticVersion.Parse(deps[1].Version!) > SemanticVersion.Parse("8.6.0"));
    }

    [Fact]
    public async Task UpdateListsOnlyTheSelectedDependencyTypes()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("Dockerfile"), """
            FROM nginx:1.27.1
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("package.json"), """
            {
            "dependencies": {
                "npm": "8.0.0"
              }
            }
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath, "--dependency-type", "Npm"], console.ConfigureConsole);
        Assert.Equal(0, result);

        // The listing must match what is about to be updated, not everything that was scanned
        Assert.Contains("1 dependencies found", console.Output);
        Assert.DoesNotContain("DockerImage", console.Output);
    }

    [Fact]
    public async Task FilterDependencyType_DockerImage()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("Dockerfile"), """
            FROM nginx:1.27.1
            """, XunitCancellationToken);

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("a.csproj"), """
            <Project>
                <ItemGroup>
                    <PackageReference Include="Meziantou.Framework" Version="1.0.0" />
                </ItemGroup>
            </Project>
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath, "--dependency-type", "DockerImage"], console.ConfigureConsole);
        Assert.Equal(0, result);

        var dependencies = await DependencyScanner.ScanDirectoryAsync(tempDir.FullPath, options: null, XunitCancellationToken);
        var dockerDependency = Assert.Single(dependencies, static dep => dep.Type is DependencyType.DockerImage);
        Assert.True(SemanticVersion.Parse(dockerDependency.Version!) > SemanticVersion.Parse("1.27.1"));

        var nugetDependency = Assert.Single(dependencies, static dep => dep.Type is DependencyType.NuGet);
        Assert.Equal("1.0.0", nugetDependency.Version);
    }

    [Fact]
    public async Task Update_DockerImage_RegistryRedirectsToAnotherHost()
    {
        await using var tempDir = TemporaryDirectory.Create();

        // registry.k8s.io answers the tags request with a redirection to a regional registry
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("Dockerfile"), """
            FROM registry.k8s.io/pause:3.1
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath, "--dependency-type", "DockerImage"], console.ConfigureConsole);
        Assert.Equal(0, result);

        var dependencies = await DependencyScanner.ScanDirectoryAsync(tempDir.FullPath, options: null, XunitCancellationToken);
        var dockerDependency = Assert.Single(dependencies, dep => dep.Type is DependencyType.DockerImage);
        Assert.NotEqual("3.1", dockerDependency.Version);
    }

    [Fact]
    public async Task FilterDependencyType_GitHubActions()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/sample.yml"), """
            jobs:
              test:
                steps:
                  - uses: actions/checkout@v2
            """, XunitCancellationToken);

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("Dockerfile"), """
            FROM nginx:1.27.1
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        using var github = CreateGitHubHandler(("v3", "3333"), ("v4", "4444"));
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath, "--dependency-type", "GitHubActions"], console.ConfigureConsole, CreateServices(github));
        Assert.Equal(0, result);

        // The tool's own listing is what proves the glob fix: before it, the scan reported only the
        // Dockerfile and the workflow under .github was never visited.
        Assert.Contains("GitHubActions:actions/checkout", console.Output);

        var dependencies = await DependencyScanner.ScanDirectoryAsync(tempDir.FullPath, options: null, XunitCancellationToken);
        var actionDependency = Assert.Single(dependencies, static dep => dep.Type is DependencyType.GitHubActions);
        Assert.Equal("v4", actionDependency.Version);

        var dockerDependency = Assert.Single(dependencies, static dep => dep.Type is DependencyType.DockerImage);
        Assert.Equal("1.27.1", dockerDependency.Version);
    }

    [Fact]
    public async Task UnreachableSourceDoesNotAbortTheRun()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="broken" value="https://nonexistent-feed.invalid/v3/index.json" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("a.csproj"), """
            <Project>
                <ItemGroup>
                    <PackageReference Include="Meziantou.Framework" Version="1.0.0" />
                    <PackageReference Include="Newtonsoft.Json" Version="10.0.0" />
                </ItemGroup>
            </Project>
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["update", "--directory", tempDir.FullPath], console.ConfigureConsole);

        Assert.Equal(1, result);
        // The run continued past the first failure instead of throwing out of the command
        Assert.Contains("Meziantou.Framework", console.Error);
        Assert.Contains("Newtonsoft.Json", console.Error);
        Assert.Contains("2 failed", console.Output);
    }

    [Fact]
    public async Task ListDependenciesAsJson()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("a.csproj"), """
            <Project>
                <ItemGroup>
                    <PackageReference Include="Meziantou.Framework" Version="1.0.0" />
                </ItemGroup>
            </Project>
            """, XunitCancellationToken);

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("package.json"), """
            {
            "dependencies": {
                "npm": "8.0.0"
              }
            }
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["list", "--directory", tempDir.FullPath, "--dependency-type", "Npm", "--format", "json"], console.ConfigureConsole);
        Assert.Equal(0, result);

        using var json = JsonDocument.Parse(console.Output);
        var dependencies = json.RootElement;
        Assert.Equal(JsonValueKind.Array, dependencies.ValueKind);
        Assert.Single(dependencies.EnumerateArray());

        var dependency = dependencies[0];
        Assert.Equal("Npm", dependency.GetProperty("type").GetString());
        Assert.Equal("npm", dependency.GetProperty("name").GetString());
        Assert.Equal("8.0.0", dependency.GetProperty("version").GetString());
        Assert.True(dependency.GetProperty("isUpdatable").GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListExcludeGitIgnoredFiles(bool exclude)
    {
        await using var tempDir = TemporaryDirectory.Create();
        Directory.CreateDirectory(tempDir.GetFullPath(".git"));
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".gitignore"), "generated/\n", XunitCancellationToken);
        foreach (var name in (string[])["src", "generated"])
        {
            await File.WriteAllTextAsync(tempDir.CreateEmptyFile(name + "/package.json"), $$"""{ "dependencies": { "{{name}}": "1.0.0" } }""", XunitCancellationToken);
        }

        var console = new ConsoleHelper(_testOutputHelper);
        string[] args = ["list", "--directory", tempDir.FullPath, "--format", "json"];
        var result = await Program.MainImpl(exclude ? [.. args, "--exclude-git-ignored-files"] : args, console.ConfigureConsole);
        Assert.Equal(0, result);

        using var json = JsonDocument.Parse(console.Output);
        var names = json.RootElement.EnumerateArray().Select(dependency => dependency.GetProperty("name").GetString()).ToArray();
        Assert.Equal(exclude ? ["src"] : ["generated", "src"], names);
    }

    [Fact]
    public async Task DefaultGlobScansDotDirectories()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/sample.yml"), """
            jobs:
              test:
                steps:
                  - uses: actions/checkout@v2
            """, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["list", "--directory", tempDir.FullPath, "--format", "json"], console.ConfigureConsole);
        Assert.Equal(0, result);

        using var json = JsonDocument.Parse(console.Output);
        var dependency = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal("GitHubActions", dependency.GetProperty("type").GetString());
        Assert.Equal("actions/checkout", dependency.GetProperty("name").GetString());
    }

    [Fact]
    public async Task ListUpgradableDependenciesAsJson()
    {
        await using var tempDir = TemporaryDirectory.Create();

        var projectPath = tempDir.CreateEmptyFile("a.csproj");
        var projectContent = """
            <Project>
                <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                </PropertyGroup>
                <ItemGroup>
                    <PackageReference Include="Meziantou.Framework" Version="1.0.0" />
                </ItemGroup>
            </Project>
            """;
        await File.WriteAllTextAsync(projectPath, projectContent, XunitCancellationToken);

        var console = new ConsoleHelper(_testOutputHelper);
        var result = await Program.MainImpl(["list", "--directory", tempDir.FullPath, "--upgradable", "--format", "json"], console.ConfigureConsole);
        Assert.Equal(0, result);

        using var json = JsonDocument.Parse(console.Output);
        var dependency = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal("NuGet", dependency.GetProperty("type").GetString());
        Assert.Equal("Meziantou.Framework", dependency.GetProperty("name").GetString());
        Assert.Equal("1.0.0", dependency.GetProperty("version").GetString());
        Assert.Equal(projectContent, await File.ReadAllTextAsync(projectPath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("nuget.config")]
    [InlineData("NuGet.config")]
    [InlineData("NuGet.Config")]
    public async Task NuGetPackageSourceResolver_SupportAllNuGetConfigCasings(string fileName)
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(fileName), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="feed1" value="https://feed1/v3/index.json" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Package.Id", ConfigurationFilePolicy.Strict);

        Assert.Equal(["https://feed1/v3/index.json"], Urls(resolution.PackageSources));
        Assert.Equal(["https://feed1/v3/index.json"], Urls(resolution.AllConfiguredSources));
        Assert.False(resolution.HasSourceMappings);
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_NoConfig_ReturnsNoSources()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Package.Id", ConfigurationFilePolicy.Strict);

        Assert.Empty(resolution.PackageSources);
        Assert.Empty(resolution.AllConfiguredSources);
        Assert.False(resolution.HasSourceMappings);
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_NearestConfigOverridesParentConfig()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var srcDirectory = tempDir.GetFullPath("src");
        Directory.CreateDirectory(srcDirectory);

        var projectFile = srcDirectory / "a.csproj";
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="feed" value="https://root/v3/index.json" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(srcDirectory / "nuget.config", """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="feed" value="https://child/v3/index.json" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Package.Id", ConfigurationFilePolicy.Strict);

        Assert.Equal(["https://child/v3/index.json"], Urls(resolution.PackageSources));
        Assert.Equal(["https://child/v3/index.json"], Urls(resolution.AllConfiguredSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_ClearPackageSources()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var srcDirectory = tempDir.GetFullPath("src");
        Directory.CreateDirectory(srcDirectory);

        var projectFile = srcDirectory / "a.csproj";
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="feed1" value="https://feed1/v3/index.json" />
                <add key="feed2" value="https://feed2/v3/index.json" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(srcDirectory / "NuGet.Config", """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="feed3" value="https://feed3/v3/index.json" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Package.Id", ConfigurationFilePolicy.Strict);

        Assert.Equal(["https://feed3/v3/index.json"], Urls(resolution.PackageSources));
        Assert.Equal(["https://feed3/v3/index.json"], Urls(resolution.AllConfiguredSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_SelectsMatchingSource()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="nuget" value="https://api.nuget.org/v3/index.json" />
                <add key="private" value="https://private/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="nuget">
                  <package pattern="Newtonsoft.*" />
                </packageSource>
                <packageSource key="private">
                  <package pattern="Contoso.*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Contoso.Library", ConfigurationFilePolicy.Strict);

        Assert.Equal(["https://private/v3/index.json"], Urls(resolution.PackageSources));
        Assert.True(resolution.HasSourceMappings);
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_LongestPatternWinsOverWildcard()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="nuget" value="https://api.nuget.org/v3/index.json" />
                <add key="private" value="https://private/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="nuget">
                  <package pattern="*" />
                </packageSource>
                <packageSource key="private">
                  <package pattern="Contoso.*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var contoso = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Contoso.Library", ConfigurationFilePolicy.Strict);
        var newtonsoft = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Newtonsoft.Json", ConfigurationFilePolicy.Strict);

        // 'Contoso.*' is more specific than '*', so the public feed must not be queried for it
        Assert.Equal(["https://private/v3/index.json"], Urls(contoso.PackageSources));
        Assert.Equal(["https://api.nuget.org/v3/index.json"], Urls(newtonsoft.PackageSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_ExactPatternWinsOverPrefix()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="prefix" value="https://prefix/v3/index.json" />
                <add key="exact" value="https://exact/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="prefix">
                  <package pattern="Contoso.*" />
                </packageSource>
                <packageSource key="exact">
                  <package pattern="Contoso.Library" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Contoso.Library", ConfigurationFilePolicy.Strict);
        var other = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Contoso.Other", ConfigurationFilePolicy.Strict);

        Assert.Equal(["https://exact/v3/index.json"], Urls(resolution.PackageSources));
        Assert.Equal(["https://prefix/v3/index.json"], Urls(other.PackageSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_EquallySpecificPatternsKeepEverySource()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="first" value="https://first/v3/index.json" />
                <add key="second" value="https://second/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="first">
                  <package pattern="Contoso.*" />
                </packageSource>
                <packageSource key="second">
                  <package pattern="Contoso.*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Contoso.Library", ConfigurationFilePolicy.Strict);

        Assert.Equal(2, resolution.PackageSources.Count);
        Assert.Contains("https://first/v3/index.json", Urls(resolution.PackageSources));
        Assert.Contains("https://second/v3/index.json", Urls(resolution.PackageSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_UnmatchedPackageReturnsNoSource()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("NuGet.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="private" value="https://private/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="private">
                  <package pattern="Contoso.*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Newtonsoft.Json", ConfigurationFilePolicy.Strict);

        Assert.Empty(resolution.PackageSources);
        Assert.Equal(["https://private/v3/index.json"], Urls(resolution.AllConfiguredSources));
        Assert.True(resolution.HasSourceMappings);
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_OnlyUsesDeclaredSources()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="nuget" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="missing-source">
                  <package pattern="Contoso.*" />
                </packageSource>
                <packageSource key="nuget">
                  <package pattern="Newtonsoft.*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Contoso.Library", ConfigurationFilePolicy.Strict);

        Assert.Empty(resolution.PackageSources);
        Assert.True(resolution.HasSourceMappings);
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_ClearInChildConfig()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var srcDirectory = tempDir.GetFullPath("src");
        Directory.CreateDirectory(srcDirectory);

        var projectFile = srcDirectory / "a.csproj";
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="private" value="https://private/v3/index.json" />
                <add key="nuget" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="private">
                  <package pattern="Contoso.*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(srcDirectory / "NuGet.config", """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSourceMapping>
                <clear />
                <packageSource key="nuget">
                  <package pattern="Newtonsoft.*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var contosoResolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Contoso.Library", ConfigurationFilePolicy.Strict);
        var newtonsoftResolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Newtonsoft.Json", ConfigurationFilePolicy.Strict);

        Assert.Empty(contosoResolution.PackageSources);
        Assert.Equal(["https://api.nuget.org/v3/index.json"], Urls(newtonsoftResolution.PackageSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_PackageIdIsCaseInsensitive()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="nuget" value="https://api.nuget.org/v3/index.json" />
                <add key="private" value="https://private/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="nuget">
                  <package pattern="*" />
                </packageSource>
                <packageSource key="private">
                  <package pattern="Contoso.*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "CONTOSO.library", ConfigurationFilePolicy.Strict);

        // Package ids are case-insensitive on every platform, so the public feed must not be queried
        Assert.Equal(["https://private/v3/index.json"], Urls(resolution.PackageSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_PackageSourceMapping_OnlyThePrefixBeforeTheWildcardMatters()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="nuget" value="https://api.nuget.org/v3/index.json" />
                <add key="private" value="https://private/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="nuget">
                  <package pattern="*" />
                </packageSource>
                <packageSource key="private">
                  <package pattern="Contoso.*.Extensions" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Contoso.Library", ConfigurationFilePolicy.Strict);

        // NuGet ignores everything after the first '*', so 'Contoso.*.Extensions' behaves like 'Contoso.*'
        Assert.Equal(["https://private/v3/index.json"], Urls(resolution.PackageSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_DisabledPackageSourceIsIgnored()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("a.csproj");
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="enabled" value="https://enabled/v3/index.json" />
                <add key="disabled" value="https://disabled/v3/index.json" />
              </packageSources>
              <disabledPackageSources>
                <add key="disabled" value="true" />
              </disabledPackageSources>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Package.Id", ConfigurationFilePolicy.Strict);

        Assert.Equal(["https://enabled/v3/index.json"], Urls(resolution.PackageSources));
        Assert.Equal(["https://enabled/v3/index.json"], Urls(resolution.AllConfiguredSources));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_RelativeSourceIsResolvedAgainstTheConfigFile()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var srcDirectory = tempDir.GetFullPath("src");
        Directory.CreateDirectory(srcDirectory);

        var projectFile = srcDirectory / "a.csproj";
        await File.WriteAllTextAsync(projectFile, "<Project />", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile("nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="local" value="./packages" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Package.Id", ConfigurationFilePolicy.Strict);

        var source = Assert.Single(resolution.PackageSources);
        Assert.Equal(tempDir.GetFullPath("packages"), FullPath.FromPath(source.Source));
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_DuplicatedUnknownElements_ThrowsNuGetConfigurationException()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = tempDir.CreateEmptyFile("project.csproj");
        var configFile = tempDir.GetFullPath("nuget.config");
        await File.WriteAllTextAsync(configFile, """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSourceMapping>
                <unknown />
                <unknown />
              </packageSourceMapping>
            </configuration>
            """, XunitCancellationToken);

        var exception = Assert.Throws<NuGet.Configuration.NuGetConfigurationException>(() => NuGetPackageSourceResolver.Resolve(FullPath.FromPath(projectFile), "Package.Id", ConfigurationFilePolicy.Strict));

        Assert.Contains(configFile.Value, exception.Message);
    }

    [Fact]
    public async Task NpmPackageSourceResolver_NoNpmrc_UsesNpmjsRegistry()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var packageFile = tempDir.CreateEmptyFile("package.json");
        await File.WriteAllTextAsync(packageFile, "{}", XunitCancellationToken);

        var registry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(packageFile), "lodash", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;

        Assert.Equal("https://registry.npmjs.org/lodash", registry.ToString());
    }

    [Fact]
    public async Task NpmPackageSourceResolver_DeclaredRegistryTakesPrecedence()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var marketplaceFile = tempDir.CreateEmptyFile(".claude-plugin/marketplace.json");
        await File.WriteAllTextAsync(marketplaceFile, "{}", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".npmrc"), "registry=https://npmrc.registry/", XunitCancellationToken);

        var declaredRegistry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(marketplaceFile), "@acme/plugin", "https://declared.registry", ConfigurationFilePolicy.Strict).PackageUri;
        var invalidDeclaredRegistry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(marketplaceFile), "@acme/plugin", "not a url", ConfigurationFilePolicy.Strict).PackageUri;
        var noDeclaredRegistry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(marketplaceFile), "@acme/plugin", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;

        Assert.Equal("https://declared.registry/@acme/plugin", declaredRegistry.ToString());
        Assert.Equal("https://npmrc.registry/@acme/plugin", invalidDeclaredRegistry.ToString());
        Assert.Equal("https://npmrc.registry/@acme/plugin", noDeclaredRegistry.ToString());
    }

    [Fact]
    public async Task NpmPackageSourceResolver_UsesNearestDefaultRegistry()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var srcDirectory = tempDir.GetFullPath("src");
        Directory.CreateDirectory(srcDirectory);

        var packageFile = srcDirectory / "package.json";
        await File.WriteAllTextAsync(packageFile, "{}", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".npmrc"), "registry=https://root.registry/", XunitCancellationToken);
        await File.WriteAllTextAsync(srcDirectory / ".npmrc", "registry=https://child.registry/", XunitCancellationToken);

        var registry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(packageFile), "lodash", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;

        Assert.Equal("https://child.registry/lodash", registry.ToString());
    }

    [Fact]
    public async Task NpmPackageSourceResolver_UsesScopedRegistryWhenMatchingPackage()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var packageFile = tempDir.CreateEmptyFile("package.json");
        await File.WriteAllTextAsync(packageFile, "{}", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".npmrc"), """
            registry=https://default.registry/
            @contoso:registry=https://scope.registry/
            """, XunitCancellationToken);

        var scopedRegistry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(packageFile), "@contoso/pkg", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;
        var defaultRegistry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(packageFile), "left-pad", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;

        Assert.Equal("https://scope.registry/@contoso/pkg", scopedRegistry.ToString());
        Assert.Equal("https://default.registry/left-pad", defaultRegistry.ToString());
    }

    [Fact]
    public async Task NpmPackageSourceResolver_ScopeWithoutAtPrefixIsSupported()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var packageFile = tempDir.CreateEmptyFile("package.json");
        await File.WriteAllTextAsync(packageFile, "{}", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".npmrc"), "contoso:registry=https://scope.registry/", XunitCancellationToken);

        var scopedRegistry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(packageFile), "@contoso/pkg", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;

        Assert.Equal("https://scope.registry/@contoso/pkg", scopedRegistry.ToString());
    }

    [Fact]
    public async Task NpmPackageSourceResolver_ParsesQuotedAndCommentedEntries()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var packageFile = tempDir.CreateEmptyFile("package.json");
        await File.WriteAllTextAsync(packageFile, "{}", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".npmrc"), """
            # this is a comment
            ; another comment
            registry="https://quoted.registry"
            @contoso:registry='https://scoped.registry'
            """, XunitCancellationToken);

        var defaultRegistry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(packageFile), "left-pad", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;
        var scopedRegistry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(packageFile), "@contoso/pkg", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;

        Assert.Equal("https://quoted.registry/left-pad", defaultRegistry.ToString());
        Assert.Equal("https://scoped.registry/@contoso/pkg", scopedRegistry.ToString());
    }

    [Fact]
    public async Task NpmPackageSourceResolver_InheritsDefaultRegistryFromParent()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var srcDirectory = tempDir.GetFullPath("src");
        var nestedDirectory = srcDirectory / "nested";
        Directory.CreateDirectory(nestedDirectory);

        var packageFile = nestedDirectory / "package.json";
        await File.WriteAllTextAsync(packageFile, "{}", XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".npmrc"), "registry=https://root.registry/", XunitCancellationToken);

        var registry = NpmPackageSourceResolver.Resolve(FullPath.FromPath(packageFile), "left-pad", declaredRegistry: null, ConfigurationFilePolicy.Strict).PackageUri;

        Assert.Equal("https://root.registry/left-pad", registry.ToString());
    }

    [Fact]
    public void NpmVersioningStrategy_GetUpdateReferenceText_PreservesPrefix()
    {
        var strategy = NpmVersioningStrategy.Instance;

        Assert.Equal("^2.0.0", strategy.GetUpdateReferenceText("^1.0.0", "2.0.0"));
        Assert.Equal("~2.0.0", strategy.GetUpdateReferenceText("~1.0.0", "2.0.0"));
        Assert.Equal(">=2.0.0", strategy.GetUpdateReferenceText(">=1.0.0", "2.0.0"));
        Assert.Equal("=2.0.0", strategy.GetUpdateReferenceText("=1.0.0", "2.0.0"));
        Assert.Equal("2.0.0", strategy.GetUpdateReferenceText("1.0.0", "2.0.0"));

        // Without an operator, a partial version is a range that a complete version would pin
        Assert.Equal("2", strategy.GetUpdateReferenceText("1", "2.3.4"));
        Assert.Equal("2.3", strategy.GetUpdateReferenceText("1.0", "2.3.4"));
        Assert.Equal("=2", strategy.GetUpdateReferenceText("=1", "2.3.4"));
        Assert.Equal("1", strategy.GetUpdateReferenceText("1", "1.9.0"));

        // A partial range keeps its prefix and gains the full version, like 'npm update --save'
        Assert.Equal("^1.9.4", strategy.GetUpdateReferenceText("^1.1", "1.9.4"));
        Assert.Equal("~7.7.4", strategy.GetUpdateReferenceText("~7", "7.7.4"));
    }

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("^1.0.0", true)]
    [InlineData("^1.1", true)]
    [InlineData("~1.0.0", true)]
    [InlineData("~7", true)]
    [InlineData(">=1.0.0", true)]
    [InlineData(">=2.4", true)]
    [InlineData("=1.0.0", true)]
    [InlineData("v1.2", true)]
    // Replacing the version of these ranges with a newer one would exclude it ('>') or lift an intentional cap ('<', '<=')
    [InlineData(">1.0.0", false)]
    [InlineData("<2.0.0", false)]
    [InlineData("<=2.0.0", false)]
    [InlineData("1.x", false)]
    [InlineData("*", false)]
    [InlineData("latest", false)]
    [InlineData("", false)]
    public void NpmVersioningStrategy_IsSupportedVersion(string version, bool expectedResult)
    {
        Assert.Equal(expectedResult, NpmVersioningStrategy.Instance.IsSupportedVersion(version));
    }

    [Theory]
    [InlineData("^1.1", "1.9.4", true)]
    [InlineData("~7", "7.7.4", true)]
    [InlineData("^1.1", "1.1.0", false)]
    [InlineData("^2", "1.9.4", false)]
    [InlineData("1.0.0", "3.1.0", true)]
    [InlineData("^1.0.0", "3.1.0", true)]
    [InlineData("~1.0.0", "3.1.0", true)]
    [InlineData(">=1.0.0", "3.1.0", true)]
    [InlineData("=1.0.0", "3.1.0", true)]
    [InlineData(">1.0.0", "3.1.0", false)]
    [InlineData("<2.0.0", "3.1.0", false)]
    [InlineData("<2.0.0", "1.5.0", false)]
    [InlineData("<=2.0.0", "3.1.0", false)]
    public void NpmVersioningStrategy_IsCompatibleVersion(string currentVersion, string candidateVersion, bool expectedResult)
    {
        Assert.Equal(expectedResult, NpmVersioningStrategy.Instance.IsCompatibleVersion(currentVersion, candidateVersion));
    }

    [Theory]
    [InlineData("1.0.0-alpine", "1.0.1-alpine", true)]
    [InlineData("1.0.0-alpine", "1.0.1-slim", false)]
    // A leading zero is not a semantic version
    [InlineData("22.04", "24.04", true)]
    [InlineData("22.04", "22.10", true)]
    [InlineData("22.10", "22.04", false)]
    [InlineData("22.04", "24.04.1", false)]
    [InlineData("3.09-slim", "3.10-slim", true)]
    // The prefix must be the same
    [InlineData("v2.10", "v2.11", true)]
    [InlineData("v2.10", "v3.0", true)]
    [InlineData("v2.10", "v3", false)]
    [InlineData("v2.10", "v3.0.1", false)]
    [InlineData("v2.10", "2.11", false)]
    [InlineData("2.10", "v2.11", false)]
    [InlineData("v1.2.3-debian", "v1.2.4-debian", true)]
    // A date is not a version
    [InlineData("3", "20261128", false)]
    [InlineData("3", "202611", false)]
    [InlineData("3", "4", true)]
    [InlineData("18-alpine", "19-alpine", true)]
    [InlineData("1.0", "20261128.1", false)]
    [InlineData("20250108", "20261128", true)]
    [InlineData("202501", "202611", true)]
    [InlineData("202501", "20261128", false)]
    // The number of a build
    [InlineData("3", "20261399", true)]
    [InlineData("1000", "1001", true)]
    [InlineData("v", "v1", false)]
    [InlineData("1.", "2.", false)]
    [InlineData("1.2.3.4", "1.2.3.5", false)]
    [InlineData("1.0.0", "1.0.1-alpine", false)]
    [InlineData("1.0.0", "1.1.0", true)]
    // Two- and one-component tags are the common shape for official images
    [InlineData("1.27", "1.31", true)]
    [InlineData("9.0", "10.0", true)]
    [InlineData("20-alpine", "24-alpine", true)]
    [InlineData("20-alpine", "24-slim", false)]
    // The candidate is written back as the tag, so the number of components must not change
    [InlineData("1.27", "1.31.4", false)]
    [InlineData("1.27.1", "1.31", false)]
    [InlineData("20-alpine", "24.1-alpine", false)]
    // Still not a version
    [InlineData("latest", "1.0.0", false)]
    [InlineData("1.0.0", "latest", false)]
    public void DockerVersioningStrategy_IsCompatibleVersion(string currentVersion, string candidateVersion, bool expectedResult)
    {
        var strategy = DockerVersioningStrategy.Instance;

        Assert.Equal(expectedResult, strategy.IsCompatibleVersion(currentVersion, candidateVersion));
    }

    [Theory]
    [InlineData("1.0.0", "1.1.0", -1)]
    [InlineData("1.1.0", "1.0.0", 1)]
    [InlineData("1.0.0", "1.0.0", 0)]
    public void NuGetVersioningStrategy_CompareVersions(string x, string y, int expectedSign)
    {
        var strategy = NuGetVersioningStrategy.Instance;

        var result = strategy.CompareVersions(x, y);
        Assert.Equal(expectedSign, Math.Sign(result));
    }

    [Theory]
    [InlineData("v1.0.0", true)]
    [InlineData("V1.0.0", true)]
    [InlineData("1.0.0", true)]
    [InlineData("latest", false)]
    public void SemanticVersioningStrategy_PrefixAllowed_IsSupportedVersion(string version, bool expectedResult)
    {
        var strategy = SemanticVersioningStrategy.PrefixAllowed;

        Assert.Equal(expectedResult, strategy.IsSupportedVersion(version));
    }

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("v1.0.0", false)]
    [InlineData("V1.0.0", false)]
    [InlineData("latest", false)]
    public void SemanticVersioningStrategy_Strict_IsSupportedVersion(string version, bool expectedResult)
    {
        var strategy = SemanticVersioningStrategy.Strict;

        Assert.Equal(expectedResult, strategy.IsSupportedVersion(version));
    }

    [Theory]
    [InlineData("1", "2", true)]
    [InlineData("1.0", "2.0", true)]
    [InlineData("1.0.0", "2.0.0", true)]
    [InlineData("v1", "v2", true)]
    [InlineData("v1.0", "v2.0", true)]
    [InlineData("v1.0.0", "v2.0.0", true)]
    [InlineData("v1.0", "v2", false)]
    [InlineData("v1", "v2.0.0", false)]
    [InlineData("1.0", "2", false)]
    [InlineData("1", "2.0", false)]
    [InlineData("1", "v2", false)]
    [InlineData("v3", "v20261128", false)]
    [InlineData("v20250108", "v20261128", true)]
    public void GitHubActionsVersioningStrategy_IsCompatibleVersion(string currentVersion, string candidateVersion, bool expectedResult)
    {
        var strategy = GitHubActionsVersioningStrategy.Instance;

        Assert.Equal(expectedResult, strategy.IsCompatibleVersion(currentVersion, candidateVersion));
    }

    [Theory]
    // GitHub sends absolute URLs and several relations in one header
    [InlineData("<https://api.github.com/repositories/1/tags?page=2>; rel=\"next\", <https://api.github.com/repositories/1/tags?page=9>; rel=\"last\"", "https://api.github.com/repositories/1/tags?page=2")]
    // Docker registries send a relative URL that has to be resolved against the request
    [InlineData("</v2/library/nginx/tags/list?n=100&last=1.27>; rel=\"next\"", "https://registry-1.docker.io/v2/library/nginx/tags/list?n=100&last=1.27")]
    // The last page only advertises relations other than 'next'
    [InlineData("<https://api.github.com/repositories/1/tags?page=1>; rel=\"prev\", <https://api.github.com/repositories/1/tags?page=1>; rel=\"first\"", null)]
    public void LinkHeader_TryGetNextPageUri(string headerValue, string? expected)
    {
        var requestUri = headerValue.Contains("api.github.com", StringComparison.Ordinal) ? "https://api.github.com/repos/a/b/tags" : "https://registry-1.docker.io/v2/library/nginx/tags/list";
        using var response = new HttpResponseMessage();
        response.Headers.TryAddWithoutValidation("Link", headerValue);

        var result = LinkHeader.TryGetNextPageUri(response, new Uri(requestUri));

        Assert.Equal(expected, result?.ToString());
    }

    [Theory]
    [InlineData("https://other.example.com/v2/app/tags/list?last=1")]
    [InlineData("http://registry.example.com/v2/app/tags/list?last=1")]
    [InlineData("https://registry.example.com:8443/v2/app/tags/list?last=1")]
    public void LinkHeader_TryGetNextPageUri_AnotherServer(string nextPage)
    {
        using var response = new HttpResponseMessage();
        response.Headers.TryAddWithoutValidation("Link", $"<{nextPage}>; rel=\"next\"");

        Assert.Throws<HttpRequestException>(() => LinkHeader.TryGetNextPageUri(response, new Uri("https://registry.example.com/v2/app/tags/list")));
    }

    [Fact]
    public void LinkHeader_TryGetNextPageUri_ServerOfARedirection()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://mirror.example.com/v2/app/tags/list");
        using var response = new HttpResponseMessage { RequestMessage = request };
        response.Headers.TryAddWithoutValidation("Link", "<https://mirror.example.com/v2/app/tags/list?last=1>; rel=\"next\"");

        var result = LinkHeader.TryGetNextPageUri(response, new Uri("https://registry.example.com/v2/app/tags/list"));
        Assert.Equal("https://mirror.example.com/v2/app/tags/list?last=1", result?.ToString());
    }

    [Fact]
    public void LinkHeader_TryGetNextPageUri_NoHeader()
    {
        using var response = new HttpResponseMessage();

        Assert.Null(LinkHeader.TryGetNextPageUri(response, new Uri("https://registry-1.docker.io/v2/library/nginx/tags/list")));
    }

    [Fact]
    public async Task GitHubActionsLockFile_LockedWorkflowsOfUpdatedRepository()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/ci.yml"), """
            jobs:
              test:
                steps:
                  - uses: actions/checkout@v5
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/release.yml"), """
            jobs:
              test:
                steps:
                  - uses: actions/setup-dotnet@v5
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/actions/build/action.yml"), """
            runs:
              using: composite
              steps:
                - uses: actions/cache@v4
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/actions.lock"), """
            version: v0.0.3
            workflows:
              .github/workflows/release.yml:
                - actions/setup-dotnet@v5
              .github/workflows/ci.yml:
                - actions/checkout@v5
              --relock: []
              ../outside.yml: []
              .github/workflows/readme.md: []
            dependencies:
              actions/checkout@v5:
                ref: v5.0.0
                commit: sha1-0000000000000000000000000000000000000000
            """, XunitCancellationToken);

        var dependencies = await ScanDependencies(tempDir);
        var workflowDependency = Assert.Single(dependencies, static dep => dep.Name is "actions/checkout" && dep.VersionLocation!.IsUpdatable);
        var actionDependency = Assert.Single(dependencies, static dep => dep.Name is "actions/cache");

        var update = Assert.Single(GitHubActionsUpdater.GetLockFileUpdates(tempDir.FullPath, [workflowDependency, actionDependency]));
        Assert.Equal(tempDir.FullPath / ".github" / "workflows" / "actions.lock", update.LockFile);
        Assert.Equal(tempDir.FullPath, update.RepositoryRoot);
        Assert.Equal(new[] { ".github/workflows/ci.yml", ".github/workflows/release.yml" }, update.Workflows);
    }

    [Fact]
    public async Task GitHubActionsLockFile_NotOnboarded()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/ci.yml"), """
            jobs:
              test:
                steps:
                  - uses: actions/checkout@v5
            """, XunitCancellationToken);

        var dependencies = await ScanDependencies(tempDir);
        Assert.Empty(GitHubActionsUpdater.GetLockFileUpdates(tempDir.FullPath, dependencies));

        // A lock file without workflows, or that is not valid YAML, has nothing to update
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/actions.lock"), "version: v0.0.3\nworkflows: {}\n", XunitCancellationToken);
        Assert.Empty(GitHubActionsUpdater.GetLockFileUpdates(tempDir.FullPath, dependencies));

        await File.WriteAllTextAsync(tempDir.FullPath / ".github" / "workflows" / "actions.lock", "workflows: [", XunitCancellationToken);
        Assert.Empty(GitHubActionsUpdater.GetLockFileUpdates(tempDir.FullPath, dependencies));
    }

    [Fact]
    public async Task GitHubActionsLockFile_IgnoresOtherDependencyTypes()
    {
        await using var tempDir = TemporaryDirectory.Create();

        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/ci.yml"), """
            jobs:
              test:
                container: node:22
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(tempDir.CreateEmptyFile(".github/workflows/actions.lock"), """
            version: v0.0.3
            workflows:
              .github/workflows/ci.yml: []
            """, XunitCancellationToken);

        var dependencies = await ScanDependencies(tempDir);
        Assert.Contains(dependencies, static dep => dep.Type is DependencyType.DockerImage);
        Assert.Empty(GitHubActionsUpdater.GetLockFileUpdates(tempDir.FullPath, dependencies));
    }

    private static async Task<IReadOnlyList<Dependency>> ScanDependencies(TemporaryDirectory temporaryDirectory)
    {
        var deps = (await DependencyScanner.ScanDirectoryAsync(temporaryDirectory.FullPath, options: null, XunitCancellationToken)).ToList();
        return deps.OrderBy(dep => dep.VersionLocation!.FilePath, StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public async Task GitHubActions_TheDateOfTheCommitIsUsed()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var workflow = await tempDir.CreateTextFileAsync(".github/workflows/ci.yml", """
            jobs:
              test:
                steps:
                  - uses: actions/checkout@v3
            """, XunitCancellationToken);

        using var github = new FakeHttpMessageHandler(request => request.RequestUri!.AbsolutePath switch
        {
            // The real response has no date
            "/repos/actions/checkout/tags" => Json("""
                [
                  { "name": "v6.0.0", "commit": { "sha": "6666", "url": "https://api.github.com/repos/actions/checkout/commits/6666" }, "node_id": "a" },
                  { "name": "v6", "commit": { "sha": "6666", "url": "https://api.github.com/repos/actions/checkout/commits/6666" }, "node_id": "b" },
                  { "name": "v5", "commit": { "sha": "5555", "url": "https://api.github.com/repos/actions/checkout/commits/5555" }, "node_id": "c" },
                  { "name": "v4", "commit": { "sha": "4444", "url": "https://api.github.com/repos/actions/checkout/commits/4444" }, "node_id": "d" },
                  { "name": "v3", "commit": { "sha": "3333", "url": "https://api.github.com/repos/actions/checkout/commits/3333" }, "node_id": "e" }
                ]
                """),
            "/repos/actions/checkout/git/commits/6666" => Json("""{ "sha": "6666", "committer": { "name": "GitHub", "date": "2026-05-30T10:00:00Z" } }"""),
            "/repos/actions/checkout/git/commits/5555" => Json("""{ "sha": "5555", "committer": { "name": "GitHub", "date": "2026-05-01T10:00:00Z" } }"""),
            _ => throw new InvalidOperationException($"Unexpected request: {request.RequestUri}"),
        });

        var (exitCode, console) = await RunAsync(CreateServices(github), "update", "--directory", tempDir.FullPath);

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        Assert.Contains("uses: actions/checkout@v5", await File.ReadAllTextAsync(workflow, XunitCancellationToken));

        // The dates are only requested until a tag is old enough
        Assert.Equal(["/repos/actions/checkout/tags", "/repos/actions/checkout/git/commits/6666", "/repos/actions/checkout/git/commits/5555"], github.Requests.Select(uri => uri.AbsolutePath));
    }

    [Fact]
    public async Task GitHubActions_UnknownDateIsReported()
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync(".github/workflows/ci.yml", """
            jobs:
              test:
                steps:
                  - uses: actions/checkout@v3
            """, XunitCancellationToken);

        using var github = CreateGitHubHandler(("v4", "4444"), ("v5", "5555"));
        github.Responses["/repos/actions/checkout/git/commits/5555"] = static () => new HttpResponseMessage(HttpStatusCode.NotFound);

        var (exitCode, console) = await RunAsync(CreateServices(github), "update", "--directory", tempDir.FullPath);

        Assert.Equal(0, exitCode);
        Assert.Contains("-> v4", console.Output);
        Assert.Contains("The version v5 of ", console.Error);
        Assert.Contains("its publication date is unknown", console.Error);
    }

    [Fact]
    public async Task GitHubActions_TagsAreDownloadedOncePerRepository()
    {
        await using var tempDir = TemporaryDirectory.Create();
        foreach (var name in (string[])["a", "b"])
        {
            await tempDir.CreateTextFileAsync($".github/workflows/{name}.yml", """
                jobs:
                  test:
                    steps:
                      - uses: actions/checkout/path-a@v3
                      - uses: Actions/Checkout/path-b@v3
                """, XunitCancellationToken);
        }

        using var github = CreateGitHubHandler(("v4", "4444"));
        var (exitCode, console) = await RunAsync(CreateServices(github), "update", "--directory", tempDir.FullPath);

        Assert.Equal(0, exitCode);
        Assert.Contains("4 dependencies updated", console.Output);
        Assert.HasCount(2, github.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "GitHub API returned 401")]
    [InlineData(HttpStatusCode.Forbidden, "GitHub API returned 403")]
    [InlineData(HttpStatusCode.TooManyRequests, "GitHub API returned 429")]
    [InlineData(HttpStatusCode.OK, "invalid start of a value")]
    [InlineData(null, "The server cannot be reached")]
    public async Task GitHubActions_FailureIsReported(HttpStatusCode? statusCode, string expectedMessage)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync(".github/workflows/ci.yml", """
            jobs:
              test:
                steps:
                  - uses: actions/checkout@v3
                  - uses: other/action@v3
            """, XunitCancellationToken);

        using var github = CreateGitHubHandler(("v4", "4444"));
        github.Responses["/repos/other/action/tags"] = () => statusCode is null
            ? throw new HttpRequestException("The server cannot be reached")
            : new HttpResponseMessage(statusCode.Value) { Content = new StringContent("<html>") };

        // The list is not complete, but the other dependencies are in it
        var (listExitCode, listConsole) = await RunAsync(CreateServices(github), "list", "--directory", tempDir.FullPath, "--upgradable", "--format", "Json");
        Assert.Equal(1, listExitCode);
        Assert.Contains("Unable to check GitHubActions:other/action@v3", listConsole.Error);
        Assert.Contains(expectedMessage, listConsole.Error);
        using var json = JsonDocument.Parse(listConsole.Output);
        Assert.Equal("actions/checkout", Assert.Single(json.RootElement.EnumerateArray()).GetProperty("name").GetString());

        var (updateExitCode, updateConsole) = await RunAsync(CreateServices(github), "update", "--directory", tempDir.FullPath);
        Assert.Equal(1, updateExitCode);
        Assert.Contains("Unable to update GitHubActions:other/action@v3", updateConsole.Error);
        Assert.Contains(expectedMessage, updateConsole.Error);
        Assert.Contains("1 dependencies updated, 1 failed", updateConsole.Output);
    }

    [Fact]
    public async Task DockerImage_TagsAreDownloadedOncePerImage()
    {
        await using var tempDir = TemporaryDirectory.Create();
        var dockerfile = await tempDir.CreateTextFileAsync("a/Dockerfile", """
            FROM alpine:3
            FROM ubuntu:22.04
            FROM traefik:v2.10
            """, XunitCancellationToken);
        await tempDir.CreateTextFileAsync("b/Dockerfile", "FROM ubuntu:20.04", XunitCancellationToken);

        using var registry = new FakeHttpMessageHandler(request =>
        {
            if (request.RequestUri!.Host is "auth.docker.io")
                return Json("""{ "token": "fake-token" }""");

            if (request.Headers.Authorization is null)
            {
                var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                challenge.Headers.WwwAuthenticate.ParseAdd("Bearer realm=\"https://auth.docker.io/token\",service=\"registry.docker.io\"");
                return challenge;
            }

            return request.RequestUri.AbsolutePath switch
            {
                "/v2/library/alpine/tags/list" => Json("""{ "tags": ["3", "20250108", "20261128", "latest"] }"""),
                "/v2/library/ubuntu/tags/list" => Json("""{ "tags": ["20.04", "22.04", "24.04", "24.04.1", "latest"] }"""),
                "/v2/library/traefik/tags/list" => Json("""{ "tags": ["2.12", "v2.10", "v2.11", "v3", "v3.0.1"] }"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        var (exitCode, _) = await RunAsync(CreateServices(registry), "update", "--directory", tempDir.FullPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(["FROM alpine:3", "FROM ubuntu:24.04", "FROM traefik:v2.11"], await File.ReadAllLinesAsync(dockerfile, XunitCancellationToken));
        Assert.Equal("FROM ubuntu:24.04", await File.ReadAllTextAsync(tempDir / "b/Dockerfile", XunitCancellationToken));

        // For each image: the request that is rejected, the token, and the tags
        Assert.HasCount(9, registry.Requests);
    }

    [Fact]
    public async Task DockerImage_AnonymousAccessIsRejected()
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync("Dockerfile", "FROM registry.example.com/app:1.0", XunitCancellationToken);

        using var registry = new FakeHttpMessageHandler(static _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var (exitCode, console) = await RunAsync(CreateServices(registry), "update", "--directory", tempDir.FullPath);

        Assert.Equal(1, exitCode);
        Assert.Contains("The registry 'registry.example.com' does not give an anonymous access to 'app'", console.Error);
    }

    [Theory]
    [InlineData("registry.example.com", "https://auth.example.com/token")]
    [InlineData("registry.example.com", "https://unknown.example.com/token")]
    // The token service is on the same host as the private registry
    [InlineData("10.0.0.5", "https://10.0.0.5:5001/token")]
    [InlineData("localhost", "https://localhost:5001/token")]
    [InlineData("private.example.com", "https://private.example.com/service/token")]
    // ... or on another host of the same network
    [InlineData("private.example.com", "https://auth.private.example.com/token")]
    [InlineData("localhost", "https://127.0.0.1:5001/token")]
    [InlineData("localhost", "https://10.0.0.6/token")]
    [InlineData("private.example.com", "https://auth.example.com/token")]
    public async Task DockerImage_TokenService(string registryName, string realm)
    {
        var (exitCode, content, requests, error) = await UpdateImageWithTokenServiceAsync(registryName, realm);

        Assert.Equal(0, exitCode);
        Assert.Equal($"FROM {registryName}/app:1.1", content);
        Assert.HasCount(3, requests);
        Assert.Equal("", error.Trim());
    }

    [Theory]
    [InlineData("registry.example.com", "http://auth.example.com/token", "must use 'https'")]
    [InlineData("registry.example.com", "http://registry.example.com/token", "must use 'https'")]
    [InlineData("10.0.0.5", "http://10.0.0.5:5001/token", "must use 'https'")]
    [InlineData("registry.example.com", "ftp://auth.example.com/token", "must use 'https'")]
    [InlineData("registry.example.com", "https://127.0.0.1/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://2130706433/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://0.0.0.0/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://[::1]/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://[::ffff:10.0.0.6]/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://[fd00::1]/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://localhost/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://192.168.1.1/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://172.16.0.1/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://auth.private.example.com/token", "on the local machine or network")]
    [InlineData("registry.example.com", "https://mixed.example.com/token", "on the local machine or network")]
    [InlineData("mixed.example.com", "https://auth.private.example.com/token", "on the local machine or network")]
    [InlineData("unknown.example.com", "https://auth.private.example.com/token", "on the local machine or network")]
    [InlineData("private.example.com", "https://127.0.0.1/token", "on the local machine or network")]
    [InlineData("private.example.com", "https://169.254.169.254/token", "on the local machine or network")]
    public async Task DockerImage_TokenServiceIsNotRequested(string registryName, string realm, string expectedMessage)
    {
        var (exitCode, content, requests, error) = await UpdateImageWithTokenServiceAsync(registryName, realm);

        Assert.Equal(1, exitCode);
        Assert.Equal($"FROM {registryName}/app:1.0", content);
        Assert.Single(requests);
        Assert.Contains(expectedMessage, error);
    }

    private async Task<(int ExitCode, string Content, List<Uri> Requests, string Error)> UpdateImageWithTokenServiceAsync(string registryName, string realm)
    {
        await using var tempDir = TemporaryDirectory.Create();
        var dockerfile = await tempDir.CreateTextFileAsync("Dockerfile", $"FROM {registryName}/app:1.0", XunitCancellationToken);
        using var registry = new FakeHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal))
                return Json("""{ "token": "fake-token" }""");

            if (request.Headers.Authorization is not null)
                return Json("""{ "tags": ["1.0", "1.1"] }""");

            var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            challenge.Headers.WwwAuthenticate.ParseAdd($"Bearer realm=\"{realm}\"");
            return challenge;
        });

        var (exitCode, console) = await RunAsync(CreateServices(registry), "update", "--directory", tempDir.FullPath);
        return (exitCode, await File.ReadAllTextAsync(dockerfile, XunitCancellationToken), registry.Requests, console.Error);
    }

    [Fact]
    public async Task RegistryTokenService_InvalidHost()
    {
        // A Unicode label cannot start with the prefix of the encoded ones
        var tokenUri = new Uri("https://xn--é.example.com/token");
        Assert.Throws<UriFormatException>(() => tokenUri.IdnHost);
        await Assert.ThrowsAsync<HttpRequestException>(() => RegistryTokenService.ValidateAsync(new Uri("https://registry.example.com/"), tokenUri, static (host, _) => ResolveFakeHost(host), XunitCancellationToken));
    }

    [Theory]
    [InlineData("http://10.0.0.5:5001/token", true)]
    [InlineData("https://10.0.0.5:5001/token", true)]
    [InlineData("http://10.0.0.6/token", true)]
    [InlineData("http://auth.example.com/token", true)]
    [InlineData("http://127.0.0.1/token", false)]
    [InlineData("http://[::1]/token", false)]
    [InlineData("http://[::1%1]/token", false)]
    [InlineData("http://[::%1]/token", false)]
    [InlineData("http://[::ffff:127.0.0.1%1]/token", false)]
    [InlineData("http://[fe80::1%1]/token", false)]
    [InlineData("http://[fd00::1%1]/token", true)]
    [InlineData("http://[2001:db8::1%1]/token", true)]
    public async Task RegistryTokenService_HttpRegistry(string tokenUri, bool isValid)
    {
        var validation = RegistryTokenService.ValidateAsync(new Uri("http://10.0.0.5:5000/v2/app/tags/list"), new Uri(tokenUri), static (host, _) => ResolveFakeHost(host), XunitCancellationToken);
        if (isValid)
        {
            await validation;
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => validation);
        }
    }

    [Fact]
    public async Task RegistryTokenService_TheAddressIsCheckedWhenTheConnectionIsMade()
    {
        await using var server = await RegistryServer.StartAsync(static context => context.Response.WriteAsync("token"));
        var tokenUri = new Uri($"http://auth.example.com:{server.Url.Port}/token");

        // The first answer is a public address, and the next ones are the local machine
        var resolutionCount = 0;
        Task<IPAddress[]> ResolveHost(string host, CancellationToken cancellationToken)
        {
            Assert.Equal("auth.example.com", host);
            resolutionCount++;
            return Task.FromResult<IPAddress[]>([resolutionCount is 1 ? IPAddress.Parse("203.0.113.1") : IPAddress.Loopback]);
        }

        var allowedAddresses = await RegistryTokenService.ValidateAsync(new Uri("http://10.0.0.5/"), tokenUri, ResolveHost, XunitCancellationToken);
        Assert.Equal(AddressKinds.Public, allowedAddresses);

        using var httpClient = RegistryTokenService.CreateHttpClient(allowedAddresses, ResolveHost);
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => httpClient.GetStringAsync(tokenUri, XunitCancellationToken));
        Assert.Contains("on the local machine or network", exception.ToString());
        Assert.Empty(server.Requests);

        using var localHttpClient = RegistryTokenService.CreateHttpClient(AddressKinds.Public | AddressKinds.Loopback, ResolveHost);
        Assert.Equal("token", await localHttpClient.GetStringAsync(tokenUri, XunitCancellationToken));
        Assert.Equal("token", await localHttpClient.GetStringAsync(server.Url, XunitCancellationToken));
    }

    [Theory]
    [InlineData("http", "/token")]
    [InlineData("https", "")]
    public async Task RegistryTokenService_LocalProxy(string scheme, string expectedPath)
    {
        await using var server = await RegistryServer.StartAsync(static context =>
        {
            // The tunnel of an https URL is not supported by this server
            context.Response.StatusCode = HttpMethods.IsConnect(context.Request.Method) ? 400 : 200;
            return Task.CompletedTask;
        });

        using var httpClient = RegistryTokenService.CreateHttpClient(AddressKinds.Public, static (host, _) => ResolveFakeHost(host), new System.Net.WebProxy(server.Url));
        var request = httpClient.GetAsync($"{scheme}://auth.example.com/token", XunitCancellationToken);
        if (scheme is "http")
        {
            using var response = await request;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => request);
        }

        Assert.Equal(expectedPath, server.Requests.First().Path);
    }

    [Theory]
    [InlineData("Dockerfile", "FROM registry.example.com/app:1.0")]
    [InlineData("package.json", """{ "dependencies": { "a": "1.0.0" } }""")]
    [InlineData("global.json", """{ "sdk": { "version": "8.0.100" } }""")]
    [InlineData(".github/workflows/a.yml", "jobs:\n  a:\n    steps:\n      - uses: a/b@v1")]
    public async Task ResponseIsTooLarge(string fileName, string content)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync(fileName, content, XunitCancellationToken);

        // 100 GB: the test ends because the response is not read after the limit
        using var body = new RepeatStream((byte)' ', 100_000_000_000);
        using var registry = new FakeHttpMessageHandler(_ => new HttpResponseMessage { Content = new StreamContent(body) });
        var (exitCode, console) = await RunAsync(CreateServices(registry, maxResponseLength: 1_000_000), "update", "--directory", tempDir.FullPath);

        Assert.Equal(1, exitCode);
        Assert.Contains("The response is larger than 1000000 bytes", console.Error);
        Assert.True(body.Position < 20_000_000);
    }

    [Fact]
    public async Task ResponseHasTheMaximumLength()
    {
        const string Response = """{ "tags": ["1.0", "1.1"] }""";
        await using var tempDir = TemporaryDirectory.Create();
        var dockerfile = await tempDir.CreateTextFileAsync("Dockerfile", "FROM registry.example.com/app:1.0", XunitCancellationToken);

        using var registry = new FakeHttpMessageHandler(static _ => Json(Response));
        var (exitCode, _) = await RunAsync(CreateServices(registry, Response.Length), "update", "--directory", tempDir.FullPath);

        Assert.Equal(0, exitCode);
        Assert.Equal("FROM registry.example.com/app:1.1", await File.ReadAllTextAsync(dockerfile, XunitCancellationToken));
    }

    [Theory]
    [InlineData("""{ "1.0.0": {}, "1.1.0": {}, "9.0.0": { "deprecated": "Published by mistake" } }""", "1.1.0", "^1.0.0", "^1.1.0")]
    [InlineData("""{ "1.0.0": {}, "1.1.0": {}, "9.0.0": { "deprecated": true } }""", null, "^1.0.0", "^1.1.0")]
    [InlineData("""{ "1.0.0": {}, "1.1.0": {}, "9.0.0": { "deprecated": "" } }""", null, "^1.0.0", "^9.0.0")]
    [InlineData("""{ "1.0.0": {}, "1.1.0": {}, "2.0.0": {} }""", "1.1.0", "^1.0.0", "^1.1.0")]
    [InlineData("""{ "1.0.0": {}, "1.1.0": {}, "2.0.0": {} }""", "1.1.0", "^1.1.0", null)]
    // The current version is already greater than 'latest'
    [InlineData("""{ "1.0.0": {}, "2.0.0": {}, "2.1.0": {} }""", "1.0.0", "^2.0.0", "^2.1.0")]
    [InlineData("""{ "1.0.0": {}, "1.1.0": { "deprecated": "a" }, "2.0.0": { "deprecated": "b" } }""", "1.0.0", "^1.0.0", null)]
    [InlineData("""{ "1.0.0": {}, "1.1.0": {}, "2.0.0": {} }""", "2.0.0", "1", "2")]
    [InlineData("""{ "1.0.0": {}, "1.1.0": {}, "2.0.0": {} }""", "2.0.0", "1.0", "2.0")]
    [InlineData("""{ "1.0.0": {}, "1.9.0": {} }""", "1.9.0", "1", null)]
    [InlineData("""{ "1.1.0": {}, "3.1.0": {} }""", "3.1.0", "^1.1", "^3.1.0")]
    public async Task Npm_VersionSelection(string versions, string? latest, string currentVersion, string? expectedVersion)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(context => context.Response.WriteAsync($$"""{ "name": "a", "dist-tags": { {{(latest is null ? "" : $"\"latest\": \"{latest}\"")}} }, "versions": {{versions}} }"""));
        await tempDir.CreateTextFileAsync(".npmrc", $"registry={server.Url}", XunitCancellationToken);
        var packageFile = await tempDir.CreateTextFileAsync("package.json", $$"""{ "dependencies": { "a": "{{currentVersion}}" } }""", XunitCancellationToken);

        var (exitCode, _) = await RunAsync(services: null, "update", "--directory", tempDir.FullPath, "--minimum-age", "0");

        Assert.Equal(0, exitCode);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(packageFile, XunitCancellationToken));
        Assert.Equal(expectedVersion ?? currentVersion, json.RootElement.GetProperty("dependencies").GetProperty("a").GetString());
    }

    [Fact]
    public async Task Npm_LatestVersionIsTooRecent()
    {
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(context => context.Response.WriteAsync($$"""
            {
              "name": "a",
              "dist-tags": { "latest": "1.2.0" },
              "versions": { "1.0.0": {}, "1.1.0": {}, "1.2.0": {}, "2.0.0": {} },
              "time": { "created": "2020-01-01T00:00:00Z", "1.1.0": "2020-01-01T00:00:00Z", "1.2.0": "{{DateTime.UtcNow.AddDays(-1):O}}", "2.0.0": "2020-01-01T00:00:00Z" }
            }
            """));
        await tempDir.CreateTextFileAsync(".npmrc", $"registry={server.Url}", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("package.json", """{ "dependencies": { "a": "1.0.0" } }""", XunitCancellationToken);

        var (exitCode, console) = await RunAsync(services: null, "update", "--directory", tempDir.FullPath);

        Assert.Equal(0, exitCode);
        Assert.Contains("-> 1.1.0", console.Output);
    }

    [Fact]
    public async Task Npm_UnpublishedPackage()
    {
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(context => context.Response.WriteAsync("""{ "_id": "x", "name": "x", "time": { "created": "2020-01-01T00:00:00Z", "unpublished": { "time": "2020-01-01T00:00:00Z", "versions": ["1.0.0"] } } }"""));
        await tempDir.CreateTextFileAsync(".npmrc", $"registry={server.Url}", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("package.json", """{ "dependencies": { "x": "1.0.0" } }""", XunitCancellationToken);

        var (exitCode, console) = await RunAsync(services: null, "update", "--directory", tempDir.FullPath);

        Assert.Equal(1, exitCode);
        Assert.Contains($"The package 'x' was unpublished from '{server.Url}x'", console.Error);
    }

    [Fact]
    public async Task Npm_PackageIsDownloadedOncePerRegistry()
    {
        await using var tempDir = TemporaryDirectory.Create();
        await using var server1 = await RegistryServer.StartAsync(WritePackageAsync);
        await using var server2 = await RegistryServer.StartAsync(WritePackageAsync);
        await tempDir.CreateTextFileAsync(".npmrc", $"registry={server1.Url}", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("other/.npmrc", $"registry={server2.Url}", XunitCancellationToken);
        for (var i = 0; i < 5; i++)
        {
            await tempDir.CreateTextFileAsync($"{i}/package.json", """{ "dependencies": { "a": "1.0.0", "missing": "1.0.0" } }""", XunitCancellationToken);
            await tempDir.CreateTextFileAsync($"other/{i}/package.json", """{ "dependencies": { "a": "1.0.0" } }""", XunitCancellationToken);
        }

        var (exitCode, console) = await RunAsync(services: null, "update", "--directory", tempDir.FullPath, "--minimum-age", "0");

        Assert.Equal(1, exitCode);
        Assert.Contains("10 dependencies updated, 5 failed", console.Output);
        Assert.Equal(["/a", "/missing"], server1.Requests.Select(request => request.Path).Order(StringComparer.Ordinal));
        Assert.Equal(["/a"], server2.Requests.Select(request => request.Path));

        // The failure is kept too, and each dependency reports it
        Assert.Equal(5, console.Error.Split('\n').Count(line => line.StartsWith("Unable to update Npm:missing", StringComparison.Ordinal)));

        static Task WritePackageAsync(HttpContext context)
        {
            if (context.Request.Path == "/a")
                return context.Response.WriteAsync("""{ "name": "a", "versions": { "1.0.0": {}, "2.0.0": {} } }""");

            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Npm_ResponseThatNeverEnds()
    {
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(async context =>
        {
            if (context.Request.Path == "/b")
            {
                await context.Response.WriteAsync("""{ "name": "b", "versions": { "1.0.0": {}, "2.0.0": {} } }""");
                return;
            }

            context.Response.ContentLength = 1000;
            await context.Response.WriteAsync("{");
            await context.Response.Body.FlushAsync();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        });
        await tempDir.CreateTextFileAsync(".npmrc", $"registry={server.Url}", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("package.json", """{ "dependencies": { "a": "1.0.0", "b": "1.0.0" } }""", XunitCancellationToken);

        var services = new UpdaterServices { RequestTimeout = TimeSpan.FromSeconds(2) };
        var (exitCode, console) = await RunAsync(services, "update", "--directory", tempDir.FullPath, "--minimum-age", "0");

        Assert.Equal(1, exitCode);
        Assert.Contains($"The response of '{server.Url}a' was not complete after 2 seconds", console.Error);
        Assert.Contains("1 dependencies updated, 1 failed", console.Output);
    }

    [Fact]
    public async Task RegistryHttpClient_CancellationIsNotATimeout()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        await using var server = await RegistryServer.StartAsync(async context =>
        {
            context.Response.ContentLength = 1000;
            await context.Response.WriteAsync("{");
            await context.Response.Body.FlushAsync();
            await cancellationTokenSource.CancelAsync();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        });

        using var httpClient = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Url);
        var client = new RegistryHttpClient(httpClient, Timeout.InfiniteTimeSpan, maxResponseLength: 1000);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(request, static (response, cancellationToken) => response.Content.ReadAsStringAsync(cancellationToken), cancellationTokenSource.Token));
    }

    [Theory]
    [InlineData("_authToken", "Bearer fake-token")]
    [InlineData("_auth", "Basic fake-token")]
    public async Task Npm_CredentialsAreSentToTheirRegistryOnly(string credentialName, string expectedAuthorization)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await using var otherServer = await RegistryServer.StartAsync(WritePackageAsync);
        await using var server = await RegistryServer.StartAsync(context =>
        {
            if (context.Request.Path == "/npm/redirected")
            {
                context.Response.Redirect(otherServer.Url + "redirected");
                return Task.CompletedTask;
            }

            return WritePackageAsync(context);
        });
        await tempDir.CreateTextFileAsync(".npmrc", $"""
            registry={server.Url}npm/
            @other:registry={otherServer.Url}
            @path:registry={server.Url}public/
            //127.0.0.1:{server.Url.Port}/npm/:{credentialName}=fake-token
            """, XunitCancellationToken);
        await tempDir.CreateTextFileAsync("package.json", """{ "dependencies": { "private": "1.0.0", "redirected": "1.0.0", "@other/a": "1.0.0", "@path/a": "1.0.0" } }""", XunitCancellationToken);

        var (exitCode, console) = await RunAsync(services: null, "update", "--directory", tempDir.FullPath, "--minimum-age", "0");

        Assert.Equal(0, exitCode);
        Assert.Contains("4 dependencies updated", console.Output);
        Assert.Equal(
            [("/npm/private", expectedAuthorization), ("/npm/redirected", expectedAuthorization), ("/public/@path/a", "")],
            server.Requests.OrderBy(request => request.Path, StringComparer.Ordinal));
        Assert.Equal([("/@other/a", ""), ("/redirected", "")], otherServer.Requests.OrderBy(request => request.Path, StringComparer.Ordinal));

        static Task WritePackageAsync(HttpContext context) => context.Response.WriteAsync("""{ "versions": { "1.0.0": {}, "2.0.0": {} } }""");
    }

    [Fact]
    public async Task Npm_EnvironmentVariables()
    {
        using var token = new TemporaryEnvironmentVariable("fake-secret");
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(context =>
        {
            if (context.Request.Headers.Authorization == "Bearer fake-secret")
                return context.Response.WriteAsync("""{ "versions": { "1.0.0": {}, "2.0.0": {} } }""");

            context.Response.StatusCode = context.Request.Path == "/hidden" ? StatusCodes.Status404NotFound : StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        });
        await tempDir.CreateTextFileAsync(".npmrc", $$"""
            registry={{server.Url}}
            //127.0.0.1:{{server.Url.Port}}/:_authToken=${{{token.Name}}}
            """, XunitCancellationToken);
        await tempDir.CreateTextFileAsync("package.json", """{ "dependencies": { "private": "1.0.0", "hidden": "1.0.0" } }""", XunitCancellationToken);

        var (exitCode, console) = await RunAsync(services: null, "update", "--directory", tempDir.FullPath, "--minimum-age", "0");
        Assert.Equal(1, exitCode);
        Assert.Contains($"The registry returned 401 for '{server.Url}private'", console.Error);
        Assert.Contains($"The registry returned 404 for '{server.Url}hidden'", console.Error);
        Assert.Contains("0 dependencies updated, 2 failed", console.Output);
        Assert.Contains($"'--allow-environment-variable {token.Name}'", console.Error);
        Assert.DoesNotContain("fake-secret", console.Error);
        Assert.All(server.Requests, request => Assert.Empty(request.Authorization));

        (exitCode, console) = await RunAsync(services: null, "update", "--directory", tempDir.FullPath, "--minimum-age", "0", "--allow-environment-variable", "OTHER", token.Name);
        Assert.Equal(0, exitCode);
        Assert.Contains("2 dependencies updated", console.Output);
    }

    [Fact]
    public async Task Npm_EnvironmentVariableInTheRegistryUrl()
    {
        using var variable = new TemporaryEnvironmentVariable("fake-secret");
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(context => context.Response.WriteAsync("""{ "versions": { "1.0.0": {}, "2.0.0": {} } }"""));
        await tempDir.CreateTextFileAsync(".npmrc", $$"""registry={{server.Url}}${{{variable.Name}}}/""", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("package.json", """{ "dependencies": { "a": "1.0.0" } }""", XunitCancellationToken);

        var (exitCode, console) = await RunAsync(services: null, "list", "--directory", tempDir.FullPath, "--upgradable", "--minimum-age", "0");
        Assert.Equal(1, exitCode);
        Assert.Contains($"it uses the environment variable '{variable.Name}'", console.Error);
        Assert.Empty(server.Requests);

        (exitCode, _) = await RunAsync(services: null, "list", "--directory", tempDir.FullPath, "--upgradable", "--minimum-age", "0", "--allow-environment-variable", variable.Name);
        Assert.Equal(0, exitCode);
        Assert.Equal(["/fake-secret/a"], server.Requests.Select(request => request.Path));
    }

    [Theory]
    [InlineData("${NAME}", "fake-secret")]
    [InlineData("a${NAME}b", "afake-secretb")]
    [InlineData("${UNDEFINED?}a", "a")]
    [InlineData(@"\${NAME}", "${NAME}")]
    [InlineData(@"\\${NAME}", @"\fake-secret")]
    [InlineData("$NAME", "$NAME")]
    [InlineData("${NAME", "${NAME")]
    [InlineData("${UNDEFINED}", null)]
    public async Task NpmPackageSourceResolver_ExpandsAllowedVariables(string value, string? expectedToken)
    {
        using var variable = new TemporaryEnvironmentVariable("fake-secret");
        await using var tempDir = TemporaryDirectory.Create();
        var packageFile = await tempDir.CreateTextFileAsync("package.json", "{}", XunitCancellationToken);
        await tempDir.CreateTextFileAsync(".npmrc", "//registry.npmjs.org/:_authToken=" + value.Replace("NAME", variable.Name, StringComparison.Ordinal).Replace("UNDEFINED", variable.Name + "_UNDEFINED", StringComparison.Ordinal), XunitCancellationToken);

        var policy = new ConfigurationFilePolicy(tempDir.FullPath, [variable.Name, variable.Name + "_UNDEFINED"]);
        var source = NpmPackageSourceResolver.Resolve(packageFile, "a", declaredRegistry: null, policy);

        Assert.Equal(expectedToken?.Replace("NAME", variable.Name, StringComparison.Ordinal), source.Authorization?.Parameter);
        Assert.Equal(expectedToken is null, source.CredentialsError?.Contains("is not set", StringComparison.Ordinal) is true);
    }

    [Theory]
    [InlineData("//example.com/:_authToken", "https://example.com/npm/", "a", true)]
    [InlineData("//example.com:_authToken", "https://example.com/npm/", "a", true)]
    [InlineData("//example.com/npm:_authToken", "https://example.com/npm/", "a", true)]
    [InlineData("//example.com/npm/:_authToken", "https://EXAMPLE.com:443/npm", "@s/a", true)]
    [InlineData("//example.com/np/:_authToken", "https://example.com/npm/", "a", false)]
    [InlineData("//example.com/npm/:_authToken", "https://example.com/", "a", false)]
    [InlineData("//example.com/npm/:_authToken", "https://example.com:8443/npm/", "a", false)]
    [InlineData("//example.com/npm/:_authToken", "https://example.com.evil.test/npm/", "a", false)]
    [InlineData("//example.com/npm/:_authToken", "https://example.com/npm/", "../a", false)]
    [InlineData("//example.com/npm/:_authToken", "https://example.com/npm/", "//evil.test/npm/a", false)]
    [InlineData("_authToken", "https://example.com/npm/", "a", false)]
    public async Task NpmPackageSourceResolver_CredentialsBelongToAHostAndAPath(string key, string registry, string packageName, bool expectedResult)
    {
        await using var tempDir = TemporaryDirectory.Create();
        var packageFile = await tempDir.CreateTextFileAsync("package.json", "{}", XunitCancellationToken);
        await tempDir.CreateTextFileAsync(".npmrc", $"registry={registry}\n{key}=fake-token\n", XunitCancellationToken);

        var source = NpmPackageSourceResolver.Resolve(packageFile, packageName, declaredRegistry: null, ConfigurationFilePolicy.Strict);

        Assert.Equal(expectedResult ? "Bearer fake-token" : null, source.Authorization?.ToString());
    }

    [Theory]
    [InlineData("//example.com/:_authToken=", "https://example.com/@acme/a", null)]
    [InlineData("//example.com/:_authToken = \"\"", "https://example.com/@acme/a", null)]
    [InlineData("//example.com/:_authToken=''", "https://example.com/@acme/a", null)]
    [InlineData("//example.com/:_authToken=other", "https://example.com/@acme/a", "other")]
    [InlineData("//example.com/:_authToken", "https://example.com/@acme/a", "fake-token")]
    [InlineData("@acme:registry=", "https://default.test/@acme/a", null)]
    [InlineData("@acme:REGISTRY=", "https://default.test/@acme/a", null)]
    [InlineData("@acme:registry=\nregistry=", "https://registry.npmjs.org/@acme/a", null)]
    public async Task NpmPackageSourceResolver_EmptyValueRemovesTheInheritedOne(string entry, string expectedUri, string? expectedToken)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync(".npmrc", "registry=https://default.test/\n@acme:registry=https://example.com/\n//example.com/:_authToken=fake-token\n", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("child/.npmrc", entry, XunitCancellationToken);
        var packageFile = await tempDir.CreateTextFileAsync("child/package.json", "{}", XunitCancellationToken);

        var source = NpmPackageSourceResolver.Resolve(packageFile, "@acme/a", declaredRegistry: null, ConfigurationFilePolicy.Strict);

        Assert.Equal(expectedUri, source.PackageUri.AbsoluteUri);
        Assert.Equal(expectedToken, source.Authorization?.Parameter);
    }

    [Theory]
    [InlineData("@acme:REGISTRY")]
    [InlineData("@acme:Registry")]
    [InlineData("acme:REGISTRY")]
    public async Task NpmPackageSourceResolver_CaseOfTheRegistryKeyIsIgnored(string key)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync(".npmrc", key + "=https://example.com/", XunitCancellationToken);
        var packageFile = await tempDir.CreateTextFileAsync("package.json", "{}", XunitCancellationToken);

        var source = NpmPackageSourceResolver.Resolve(packageFile, "@acme/a", declaredRegistry: null, ConfigurationFilePolicy.Strict);

        Assert.Equal("https://example.com/@acme/a", source.PackageUri.AbsoluteUri);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("list", "--upgradable")]
    public async Task Npm_HiddenPackageWithoutItsCredentialsIsAFailure(params string[] command)
    {
        using var token = new TemporaryEnvironmentVariable("fake-secret");
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(static context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });
        await tempDir.CreateTextFileAsync("package.json", """{ "dependencies": { "hidden": "1.0.0" } }""", XunitCancellationToken);

        // The registry has no credentials, so the package does not exist
        await tempDir.CreateTextFileAsync(".npmrc", $"registry={server.Url}", XunitCancellationToken);
        var (exitCode, _) = await RunAsync(services: null, [.. command, "--directory", tempDir.FullPath]);
        Assert.Equal(0, exitCode);

        await tempDir.CreateTextFileAsync(".npmrc", $$"""
            registry={{server.Url}}
            //127.0.0.1:{{server.Url.Port}}/:_authToken=${{{token.Name}}}
            """, XunitCancellationToken);
        (exitCode, var console) = await RunAsync(services: null, [.. command, "--directory", tempDir.FullPath]);
        Assert.Equal(1, exitCode);
        Assert.Contains($"The registry returned 404 for '{server.Url}hidden'", console.Error);
        Assert.Contains($"'--allow-environment-variable {token.Name}'", console.Error);
    }

    [Fact]
    public async Task ConfigurationFilesAboveTheRepositoryCanUseVariables()
    {
        using var variable = new TemporaryEnvironmentVariable("fake-secret");
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync(".npmrc", $$"""//registry.npmjs.org/:_authToken=${{{variable.Name}}}""", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("nuget.config", $"""
            <configuration>
              <packageSources>
                <add key="user" value="https://user.test/v3/index.json" />
                <add key="overridden" value="https://overridden.test/v3/index.json" />
              </packageSources>
              <packageSourceCredentials>
                <user>
                  <add key="Username" value="user" />
                  <add key="ClearTextPassword" value="%{variable.Name}%" />
                </user>
                <overridden>
                  <add key="Username" value="user" />
                  <add key="ClearTextPassword" value="%{variable.Name}%" />
                </overridden>
              </packageSourceCredentials>
            </configuration>
            """, XunitCancellationToken);

        // The URL of this source belongs to the repository, so it must not receive the password of the user
        await tempDir.CreateTextFileAsync("repo/nuget.config", """
            <configuration>
              <packageSources>
                <add key="overridden" value="https://repository.test/v3/index.json" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);
        var projectFile = await tempDir.CreateTextFileAsync("repo/a.csproj", "<Project />", XunitCancellationToken);
        var policy = new ConfigurationFilePolicy(tempDir / "repo", []);

        var npmSource = NpmPackageSourceResolver.Resolve(projectFile, "a", declaredRegistry: null, policy);
        Assert.Equal("fake-secret", npmSource.Authorization?.Parameter);

        var resolution = NuGetPackageSourceResolver.Resolve(projectFile, "a", policy);
        var source = Assert.Single(resolution.PackageSources);
        Assert.Equal("https://user.test/v3/index.json", source.Source);
        Assert.Equal("fake-secret", source.Credentials?.Password);
        Assert.Contains("The NuGet source 'overridden' is not used", Assert.Single(resolution.SkippedSources));
    }

    [Fact]
    public async Task NuGet_EnvironmentVariableInTheUrl()
    {
        using var variable = new TemporaryEnvironmentVariable("fake-secret");
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(static context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });
        await tempDir.CreateTextFileAsync("nuget.config", $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="x" value="{server.Url}%{variable.Name}%/index.json" allowInsecureConnections="true" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);
        await tempDir.CreateTextFileAsync("a.csproj", """<Project><ItemGroup><PackageReference Include="A" Version="1.0.0" /></ItemGroup></Project>""", XunitCancellationToken);

        foreach (var command in (string[][])[["update"], ["list", "--upgradable"]])
        {
            var (exitCode, console) = await RunAsync(services: null, [.. command, "--directory", tempDir.FullPath]);
            Assert.Equal(1, exitCode);
            Assert.Contains($"The NuGet source 'x' is not used because it uses the environment variable '{variable.Name}'", console.Error);
            Assert.Contains($"'--allow-environment-variable {variable.Name}'", console.Error);
        }

        Assert.Empty(server.Requests);

        await RunAsync(services: null, "update", "--directory", tempDir.FullPath, "--allow-environment-variable", variable.Name);
        Assert.Contains(server.Requests, static request => request.Path is "/fake-secret/index.json");
    }

    [Fact]
    public async Task NuGetPackageSourceResolver_EnvironmentVariables()
    {
        using var password = new TemporaryEnvironmentVariable("fake-secret");
        using var sourceCredentials = new TemporaryEnvironmentVariable("Username=user;Password=fake-secret", prefix: "NuGetPackageSourceCredentials_");
        var sourceCredentialsName = sourceCredentials.Name["NuGetPackageSourceCredentials_".Length..];
        await using var tempDir = TemporaryDirectory.Create();
        var projectFile = await tempDir.CreateTextFileAsync("a.csproj", "<Project />", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("nuget.config", $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="Encoded" value="https://encoded.test/My%20Feed%20Name/index.json" />
                <add key="With Password" value="https://password.test/index.json" />
                <add key="{sourceCredentialsName}" value="https://credentials.test/index.json" />
              </packageSources>
              <packageSourceCredentials>
                <With_x0020_Password>
                  <add key="Username" value="user" />
                  <add key="ClearTextPassword" value="%{password.Name}%" />
                </With_x0020_Password>
              </packageSourceCredentials>
            </configuration>
            """, XunitCancellationToken);

        var resolution = NuGetPackageSourceResolver.Resolve(projectFile, "a", new ConfigurationFilePolicy(tempDir.FullPath, []));
        Assert.Equal(["https://encoded.test/My%20Feed%20Name/index.json"], Urls(resolution.PackageSources));
        Assert.HasCount(2, resolution.SkippedSources);
        Assert.Contains($"--allow-environment-variable {password.Name}'", resolution.SkippedSources[0]);
        Assert.Contains($"--allow-environment-variable {sourceCredentials.Name}'", resolution.SkippedSources[1]);

        resolution = NuGetPackageSourceResolver.Resolve(projectFile, "a", new ConfigurationFilePolicy(tempDir.FullPath, [password.Name, sourceCredentials.Name]));
        Assert.Equal([null, "fake-secret", "fake-secret"], resolution.PackageSources.Select(source => source.Credentials?.Password));
        Assert.Empty(resolution.SkippedSources);
    }

    [Fact]
    public async Task NuGet_DeprecatedVersionsAreNotUsed_AndPackageIsDownloadedOnce()
    {
        using var variable = new TemporaryEnvironmentVariable("fake-secret");
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(static context =>
        {
            var url = $"http://{context.Request.Host}";
            var content = context.Request.Path.Value switch
            {
                "/index.json" => $$"""{ "version": "3.0.0", "resources": [ { "@id": "{{url}}/registration/", "@type": "RegistrationsBaseUrl/3.6.0" } ] }""",
                "/registration/a/index.json" => $$"""
                    {
                      "count": 1,
                      "items": [
                        {
                          "@id": "{{url}}/registration/a/index.json#page",
                          "count": 3,
                          "lower": "1.0.0",
                          "upper": "9.0.0",
                          "items": [
                            { "catalogEntry": { "id": "A", "version": "1.0.0", "published": "2020-01-01T00:00:00Z" } },
                            { "catalogEntry": { "id": "A", "version": "1.1.0", "published": "2020-01-01T00:00:00Z" } },
                            { "catalogEntry": { "id": "A", "version": "9.0.0", "published": "2020-01-01T00:00:00Z", "deprecation": { "reasons": ["CriticalBugs"] } } }
                          ]
                        }
                      ]
                    }
                    """,
                _ => null,
            };

            if (content is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }

            context.Response.ContentType = "application/json";
            return context.Response.WriteAsync(content);
        });

        // The source that cannot be used is reported once, and does not prevent the use of the other one
        await tempDir.CreateTextFileAsync("nuget.config", $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="feed" value="{server.Url}index.json" allowInsecureConnections="true" />
                <add key="skipped" value="{server.Url}%{variable.Name}%/index.json" allowInsecureConnections="true" />
              </packageSources>
            </configuration>
            """, XunitCancellationToken);
        foreach (var name in (string[])["a", "b", "c"])
        {
            await tempDir.CreateTextFileAsync($"{name}/{name}.csproj", """<Project><ItemGroup><PackageReference Include="A" Version="1.0.0" /></ItemGroup></Project>""", XunitCancellationToken);
        }

        var (exitCode, console) = await RunAsync(services: null, "update", "--directory", tempDir.FullPath);

        Assert.Equal(1, exitCode);
        Assert.Contains("-> 1.1.0", console.Output);
        Assert.Contains("3 dependencies updated, 1 failed", console.Output);
        Assert.Single(server.Requests, static request => request.Path is "/registration/a/index.json");
        Assert.DoesNotContain(server.Requests, static request => request.Path.Contains("fake-secret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("package-lock.json", "outer/repo", null, false)]
    [InlineData("package-lock.json", "outer/repo", "outer/repo", false)]
    // The lock file of an npm workspace is at the root of the repository
    [InlineData("package-lock.json", "outer/repo", "outer", true)]
    [InlineData("package-lock.json", "outer", null, true)]
    [InlineData(".github/workflows/actions.lock", "outer/repo", null, false)]
    [InlineData(".github/workflows/actions.lock", "outer/repo", "outer", true)]
    [InlineData(".github/workflows/actions.lock", "outer", null, true)]
    public async Task UpdateLockFiles_DoesNotLeaveTheRepository(string lockFile, string directory, string? gitRepository, bool expectedResult)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync("outer/" + lockFile, "workflows:\n  .github/workflows/ci.yml: []\n", XunitCancellationToken);
        if (gitRepository is not null)
        {
            Directory.CreateDirectory(tempDir / gitRepository / ".git");
        }

        Dependency[] dependencies =
        [
            new("a", "1.0.0", DependencyType.Npm, nameLocation: null, new FakeLocation(tempDir / "outer/repo/packages/a/package.json")),
            new("b", "1.0.0", DependencyType.Npm, nameLocation: null, new FakeLocation(tempDir / "outer/repo/packages/b/package.json")),
            new("a/b", "v1", DependencyType.GitHubActions, nameLocation: null, new FakeLocation(tempDir / "outer/repo/actions/c/action.yml")),
        ];

        var processes = new ProcessRecorder(exitCode: 0);
        var context = new UpdaterContext(new CommandDiagnostics(TextWriter.Null), new UpdaterServices { ProcessFactory = processes.Factory });
        var root = tempDir / directory;
        var repositoryRoot = Program.GetRepositoryRoot(root);
        foreach (var updater in new PackageUpdater[] { new NpmPackageUpdater(context), new GitHubActionsUpdater(context) })
        {
            await updater.UpdateLockFileAsync(root, repositoryRoot, dependencies, XunitCancellationToken);
        }

        Assert.Equal(expectedResult ? [tempDir / "outer"] : [], processes.Processes.Select(process => FullPath.FromPath(process.WorkingDirectory)));
    }

    [Fact]
    public async Task UpdateLockFiles_NuGet_DoesNotFollowTheLinks()
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync("elsewhere/o.csproj", "<Project />", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("elsewhere/packages.lock.json", "{}", XunitCancellationToken);
        var project = await tempDir.CreateTextFileAsync("lock/app/a.csproj", "<Project />", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("lock/app/packages.lock.json", "{}", XunitCancellationToken);
        CreateDirectoryLink(tempDir / "lock/app/loop", tempDir / "lock");
        CreateDirectoryLink(tempDir / "lock/ext", tempDir / "elsewhere");

        var processes = new ProcessRecorder(exitCode: 0);
        var context = new UpdaterContext(new CommandDiagnostics(TextWriter.Null), new UpdaterServices { ProcessFactory = processes.Factory });
        var root = tempDir / "lock";
        await new NuGetPackageUpdater(context).UpdateLockFileAsync(root, root, [new Dependency("a", "1.0.0", DependencyType.NuGet, nameLocation: null, new FakeLocation(project))], XunitCancellationToken);

        Assert.Equal(["restore", project.Value, "--no-cache"], Assert.Single(processes.Processes).ArgumentList);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]
    public async Task UpdateLockFiles_FailureIsReported(int? commandExitCode)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await using var server = await RegistryServer.StartAsync(static context => context.Response.WriteAsync("""{ "versions": { "1.0.0": {}, "2.0.0": {} } }"""));
        await tempDir.CreateTextFileAsync(".npmrc", $"registry={server.Url}", XunitCancellationToken);
        foreach (var name in (string[])["a", "b"])
        {
            await tempDir.CreateTextFileAsync($"{name}/package.json", """{ "dependencies": { "a": "1.0.0" } }""", XunitCancellationToken);
            await tempDir.CreateTextFileAsync($"{name}/package-lock.json", "{}", XunitCancellationToken);
        }

        var processes = new ProcessRecorder(commandExitCode);
        var services = new UpdaterServices { ProcessFactory = processes.Factory };
        var (exitCode, console) = await RunAsync(services, "update", "--directory", tempDir.FullPath, "--minimum-age", "0", "--update-lock-files");

        Assert.Equal(1, exitCode);
        Assert.Contains("2 dependencies updated, 2 failed", console.Output);
        Assert.Contains((tempDir / "a/package-lock.json").Value, console.Error);
        Assert.Contains((tempDir / "b/package-lock.json").Value, console.Error);
        Assert.Contains(commandExitCode is null ? "The command is not installed" : "The message of the command", console.Error);
        Assert.HasCount(2, processes.Processes);
    }

    [Fact]
    public void PathProcessFactory_StartsTheProgramsOfThePathOnly()
    {
        var processes = new ProcessRecorder(exitCode: 0);
        var factory = new PathProcessFactory(processes.Factory);
        using var process = factory.Create(new ProcessStartInfo("dotnet"));
        Assert.True(Path.IsPathFullyQualified(Assert.Single(processes.Processes).FileName));

        var exception = Assert.Throws<Win32Exception>(() => factory.Create(new ProcessStartInfo("meziantou-missing-program")));
        Assert.Contains("meziantou-missing-program", exception.Message);
        Assert.HasCount(1, processes.Processes);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("update")]
    public async Task FileThatCannotBeRead(string command)
    {
        await using var tempDir = TemporaryDirectory.Create();
        var lockedFile = await tempDir.CreateTextFileAsync("a/package.json", """{ "dependencies": { "a": "1.0.0" } }""", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("b/package.json", """{ "dependencies": { "b": "latest" } }""", XunitCancellationToken);
        await using var stream = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var (exitCode, console) = await RunAsync(services: null, command, "--directory", tempDir.FullPath);

        Assert.Equal(1, exitCode);
        Assert.Contains($"Unable to scan '{lockedFile}'", console.Error);
        Assert.Contains("Npm:b@latest", console.Output);
    }

    [Theory]
    [InlineData("does not exist", "--directory", "nonexistent-folder")]
    [InlineData("Invalid dependency type '999'", "--dependency-type", "999")]
    [InlineData("Invalid dependency type '1'", "--dependency-type", "NuGet,1")]
    [InlineData("The minimum age must be at most 10675199 days", "--minimum-age", "20000000")]
    [InlineData("'abc'", "--minimum-age", "abc")]
    public async Task InvalidOptionValue(string expectedMessage, params string[] arguments)
    {
        foreach (var command in (string[])["list", "update"])
        {
            var (exitCode, console) = await RunAsync(services: null, [command, .. arguments]);

            Assert.Equal(1, exitCode);
            Assert.Contains(expectedMessage, console.Error);
            Assert.DoesNotContain("Unhandled exception", console.Error);
        }
    }

    [Theory]
    [InlineData("NuGet", "Npm")]
    [InlineData("nuget,npm")]
    [InlineData("NuGet;Npm")]
    [InlineData("NuGet Npm")]
    public async Task SeveralDependencyTypes(params string[] values)
    {
        await using var tempDir = TemporaryDirectory.Create();
        await tempDir.CreateTextFileAsync("a.csproj", """<Project><ItemGroup><PackageReference Include="A" Version="1.0.0" /></ItemGroup></Project>""", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("package.json", """{ "dependencies": { "b": "1.0.0" } }""", XunitCancellationToken);
        await tempDir.CreateTextFileAsync("Dockerfile", "FROM c:1.0.0", XunitCancellationToken);

        var (exitCode, console) = await RunAsync(services: null, ["list", "--dependency-type", .. values, "--directory", tempDir.FullPath]);

        Assert.Equal(0, exitCode);
        Assert.Contains("2 dependencies found", console.Output);
        Assert.DoesNotContain("DockerImage", console.Output);
    }

    [Fact]
    public async Task FilesWithOnlyExclusions()
    {
        await using var tempDir = TemporaryDirectory.Create();
        foreach (var name in (string[])["included", "excluded", "node_modules"])
        {
            await tempDir.CreateTextFileAsync($"{name}/package.json", $$"""{ "dependencies": { "{{name}}": "1.0.0" } }""", XunitCancellationToken);
        }

        var (exitCode, console) = await RunAsync(services: null, "list", "--directory", tempDir.FullPath, "--files", "!excluded/**/*");

        Assert.Equal(0, exitCode);
        Assert.Contains("1 dependencies found", console.Output);
        Assert.Contains("Npm:included", console.Output);
    }

    private async Task<(int ExitCode, ConsoleHelper Console)> RunAsync(UpdaterServices? services, params string[] arguments)
    {
        var console = new ConsoleHelper(_testOutputHelper);
        var exitCode = await Program.MainImpl(arguments, console.ConfigureConsole, services);
        return (exitCode, console);
    }

    private static UpdaterServices CreateServices(HttpMessageHandler handler, long? maxResponseLength = null) => new()
    {
        HttpClient = new HttpClient(handler, disposeHandler: false),
        CreateRestrictedHttpClient = (_, _) => new HttpClient(handler, disposeHandler: false),
        MaxResponseLength = maxResponseLength ?? new UpdaterServices().MaxResponseLength,
        ResolveHost = static (host, _) => ResolveFakeHost(host),
        TimeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 6, 3, 0, 0, 0, TimeSpan.Zero)),
    };

    /// <summary>Gives the addresses of the host names of the tests, without the network. The unknown names are public.</summary>
    private static Task<IPAddress[]> ResolveFakeHost(string host) => host switch
    {
        "localhost" => Task.FromResult<IPAddress[]>([IPAddress.Loopback, IPAddress.IPv6Loopback]),
        "private.example.com" => Task.FromResult<IPAddress[]>([IPAddress.Parse("10.0.0.5")]),
        "auth.private.example.com" => Task.FromResult<IPAddress[]>([IPAddress.Parse("10.0.0.6")]),
        "mixed.example.com" => Task.FromResult<IPAddress[]>([IPAddress.Parse("10.0.0.5"), IPAddress.Parse("203.0.113.1")]),
        "unknown.example.com" => Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound)),
        _ => Task.FromResult<IPAddress[]>([IPAddress.Parse("203.0.113.1")]),
    };

    private static HttpResponseMessage Json(string content) => new() { Content = new StringContent(content) };

    /// <summary>Creates a fake GitHub API with the tags of actions/checkout, whose commits are old.</summary>
    private static FakeHttpMessageHandler CreateGitHubHandler(params (string Tag, string CommitSha)[] tags)
    {
        return new FakeHttpMessageHandler(request =>
        {
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            if (request.RequestUri.AbsolutePath.Equals("/repos/actions/checkout/tags", StringComparison.OrdinalIgnoreCase))
                return Json(JsonSerializer.Serialize(tags.Select(static tag => new { name = tag.Tag, commit = new { sha = tag.CommitSha } })));

            return Json("""{ "committer": { "date": "2020-01-01T00:00:00Z" } }""");
        });
    }

    private static void CreateDirectoryLink(FullPath path, FullPath target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            global::Xunit.Assert.Skip("Symbolic links cannot be created on this machine: " + ex.Message);
        }
    }

    private sealed class FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        /// <summary>The responses that replace the default one, by path.</summary>
        public Dictionary<string, Func<HttpResponseMessage>> Responses { get; } = new(StringComparer.Ordinal);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(Responses.TryGetValue(request.RequestUri!.AbsolutePath, out var response) ? response() : send(request));
        }
    }

    private sealed class RepeatStream(byte value, long length) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = (int)Math.Min(buffer.Length, length - Position);
            buffer[..read].Fill(value);
            Position += read;
            return read;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class RegistryServer : IAsyncDisposable
    {
        private readonly WebApplication _application;

        private RegistryServer(WebApplication application) => _application = application;

        public ConcurrentQueue<(string Path, string Authorization)> Requests { get; } = new();

        public Uri Url { get; private set; } = null!;

        public static async Task<RegistryServer> StartAsync(RequestDelegate handler)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            var application = builder.Build();
            application.Urls.Add("http://127.0.0.1:0");

            var server = new RegistryServer(application);
            application.Run(context =>
            {
                server.Requests.Enqueue((context.Request.Path.Value!, context.Request.Headers.Authorization.ToString()));
                return handler(context);
            });
            await application.StartAsync(XunitCancellationToken);
            server.Url = new Uri(application.Urls.Single());
            return server;
        }

        public ValueTask DisposeAsync() => _application.DisposeAsync();
    }

    private sealed class ProcessRecorder
    {
        /// <param name="exitCode">The exit code of the processes, or <see langword="null"/> when they cannot start.</param>
        public ProcessRecorder(int? exitCode)
        {
            Factory = new FakeProcessFactory(startInfo =>
            {
                Processes.Add(startInfo);
                return exitCode is null
                    ? throw new Win32Exception(2, "The command is not installed")
                    : FakeProcess.Create(exitCode.Value, "", "The message of the command");
            });
        }

        public IProcessFactory Factory { get; }

        public List<ProcessStartInfo> Processes { get; } = [];
    }

    private sealed class TemporaryEnvironmentVariable : IDisposable
    {
        public TemporaryEnvironmentVariable(string value, string prefix = "")
        {
            Name = prefix + "MEZIANTOU_TEST_" + Guid.NewGuid().ToString("N");
            Environment.SetEnvironmentVariable(Name, value);
        }

        public string Name { get; }

        public void Dispose() => Environment.SetEnvironmentVariable(Name, value: null);
    }

    private sealed class FakeLocation(FullPath filePath) : Location(fileSystem: null!, filePath)
    {
        public override bool IsUpdatable => true;

        protected override Task UpdateCoreAsync(string? oldValue, string newValue, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
