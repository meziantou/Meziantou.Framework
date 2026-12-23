using System.IO.Compression;
using Xunit.Sdk;

namespace Meziantou.Framework.Roslyn.PackageTests;

public sealed class RoslynPackageTests(RoslynPackageFixture fixture) : IClassFixture<RoslynPackageFixture>
{
    [Fact]
    public void Package_ContainsSourceAndBuildTransitiveTargets()
    {
        using var package = ZipFile.OpenRead(fixture.PackagePath);

        Assert.Contains("GetBestTypeByMetadataName", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/CompilationExtensions.cs")));
        Assert.Contains("ReportDiagnostic", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/ContextExtensions.cs")));
        Assert.Contains("SyntaxNodeAnalysisContext", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/ContextExtensions.g.cs")));
        Assert.Contains("DiagnosticReporter", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/DiagnosticReporter.cs")));
        Assert.Contains("class EmbeddedAttribute", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/EmbeddedAttribute.cs")));
        Assert.Contains("IsGeneratedCodeFile", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/GeneratedCodeExtensions.cs")));
        Assert.Contains("IsInterfaceImplementation", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/MethodSymbolExtensions.cs")));
        Assert.Contains("MatchesNamespace", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/NamespaceSymbolExtensions.cs")));
        Assert.Contains("UnwrapImplicitConversions", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/OperationExtensions.cs")));
        Assert.Contains("FindNode(this Diagnostic", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/SuppressorHelpers.cs")));
        Assert.Contains("IsVisibleOutsideOfAssembly", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/SymbolExtensions.cs")));
        Assert.Contains("GetFirstAttribute", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/SymbolAttributeExtensions.cs")));
        Assert.Contains("GetUnderlyingNullableTypeOrSelf", ReadEntryText(AssertEntry(package, "contentFiles/cs/any/Meziantou.Framework.Roslyn/TypeSymbolExtensions.cs")));
        AssertEntry(package, "buildTransitive/Meziantou.Framework.Roslyn.targets");
        Assert.DoesNotContain(package.Entries, entry => entry.FullName.EndsWith(".tt", StringComparison.Ordinal));
        Assert.DoesNotContain(package.Entries, entry => entry.FullName.StartsWith("lib/", StringComparison.Ordinal));
        Assert.DoesNotContain(package.Entries, entry => entry.FullName.StartsWith("_manifest/", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_SourceFilesDisableWarningsUnlessOptedIn()
    {
        using var package = ZipFile.OpenRead(fixture.PackagePath);

        var sourceEntries = package.Entries
            .Where(entry => entry.FullName.StartsWith(SourceEntryPrefix, StringComparison.Ordinal) && entry.FullName.EndsWith(".cs", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(SourceFileNames, sourceEntries.Select(entry => entry.FullName[SourceEntryPrefix.Length..]).Order(StringComparer.Ordinal));

        var entriesWithoutGuard = sourceEntries
            .Where(entry => !ReadEntryText(entry).ReplaceLineEndings("\n").StartsWith(WarningsGuard, StringComparison.Ordinal))
            .Select(entry => entry.FullName)
            .ToArray();

        Assert.Empty(entriesWithoutGuard);
    }

    [Fact]
    public void Package_SourceFilesMarkTypesAsEmbeddedUnlessOptedOut()
    {
        using var package = ZipFile.OpenRead(fixture.PackagePath);

        var entriesWithoutEmbeddedAttribute = package.Entries
            .Where(entry => entry.FullName.StartsWith(SourceEntryPrefix, StringComparison.Ordinal) && entry.FullName.EndsWith(".cs", StringComparison.Ordinal))
            .Where(entry => !SourceFileNamesWithoutEmbeddedAttribute.Contains(entry.FullName[SourceEntryPrefix.Length..], StringComparer.Ordinal))
            .Where(entry => !ReadEntryText(entry).ReplaceLineEndings("\n").Contains(EmbeddedAttributeGuard, StringComparison.Ordinal))
            .Select(entry => entry.FullName)
            .ToArray();

        Assert.Empty(entriesWithoutEmbeddedAttribute);
    }

    [Fact]
    public async Task Package_AddsSourceAndConstants()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("consumer");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("consumer/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <TreatsWarningsAsErrors>true</TreatsWarningsAsErrors>
                <NoWarn>nullable</NoWarn>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{RoslynPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.6.0" PrivateAssets="all" />
                <PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="5.6.0" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("consumer/Consumer.cs", CreateConsumerSourceWithConstantChecks(CreateConstantChecks("5.6.0", expectWorkspaces: true)));

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var projectAssets = await File.ReadAllTextAsync(projectDirectory / "obj" / "project.assets.json", XunitCancellationToken);
        foreach (var sourceFileName in SourceFileNames)
        {
            Assert.Contains($"contentFiles/cs/any/Meziantou.Framework.Roslyn/{sourceFileName}", projectAssets);
        }
    }

    [Fact]
    public async Task Package_AddsConstantsWithCentralPackageManagement()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("consumer-cpm");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("consumer-cpm/Directory.Packages.props", $$"""
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>

              <ItemGroup>
                <PackageVersion Include="{{RoslynPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" />
                <PackageVersion Include="Microsoft.CodeAnalysis.CSharp" Version="5.6.0" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("consumer-cpm/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{RoslynPackageFixture.PackageName}}" PrivateAssets="all" />
                <PackageReference Include="Microsoft.CodeAnalysis.CSharp" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("consumer-cpm/Consumer.cs", CreateConstantChecksSource("5.6.0", expectWorkspaces: false));

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);
    }

    [Theory]
    [InlineData("""<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="[4.8.0]" />""", null, "4.8.0", false)]
    [InlineData("""<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.12.*" />""", null, "4.12.0", false)]
    [InlineData("""<PackageReference Include="Microsoft.CodeAnalysis" Version="5.12.0" />""", null, "5.12.0", true)]
    [InlineData("""<PackageReference Include="Microsoft.CodeAnalysis.CSharp.Features" Version="5.9.0" />""", null, "5.9.0", true)]
    [InlineData(
        """<PackageReference Include="Microsoft.CodeAnalysis.CSharp" VersionOverride="4.8.0" />""",
        """<PackageVersion Include="Microsoft.CodeAnalysis.CSharp" Version="5.6.0" />""",
        "4.8.0",
        false)]
    [InlineData(
        """<PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" />""",
        """<PackageVersion Include="Microsoft.CodeAnalysis.CSharp" Version="5.6.0" /><PackageVersion Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="4.8.0" />""",
        "4.8.0",
        true)]
    public async Task Package_AddsTheConstantsOfTheResolvedVersion(string packageReference, string? packageVersions, string expectedVersion, bool expectWorkspaces)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = CreateConsumerProject(temporaryDirectory, packageReference, packageVersions, additionalProperties: "<TargetFramework>net10.0</TargetFramework>");
        temporaryDirectory.CreateTextFile("consumer/Consumer.cs", CreateConstantChecksSource(expectedVersion, expectWorkspaces));

        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);
    }

    [Theory]
    [InlineData("4.8.0")]
    [InlineData("5.12.0")]
    public async Task Package_CompilesInANetStandardProject(string roslynVersion)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = CreateConsumerProject(
            temporaryDirectory,
            $"""<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="{roslynVersion}" PrivateAssets="all" />""",
            packageVersions: null,
            additionalProperties: "<TargetFramework>netstandard2.0</TargetFramework><LangVersion>latest</LangVersion><Nullable>enable</Nullable><EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules><TreatWarningsAsErrors>true</TreatWarningsAsErrors>");
        temporaryDirectory.CreateTextFile("consumer/Consumer.cs", CreateConsumerSourceWithConstantChecks(CreateConstantChecks(roslynVersion, expectWorkspaces: false)));

        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);
    }

    [Theory]
    [InlineData("<TargetFramework>netstandard2.0</TargetFramework>", "7.3")]
    [InlineData("<TargetFramework>net10.0</TargetFramework><LangVersion>12</LangVersion>", "12")]
    public async Task Package_ReportsAnErrorWhenTheLanguageVersionIsTooOld(string properties, string expectedVersion)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = CreateConsumerProject(temporaryDirectory, """<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.0" />""", packageVersions: null, properties);

        var result = await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        var output = string.Join('\n', result.Output);
        Assert.Contains($"error MFROSLYN001: Meziantou.Framework.Roslyn requires C# 13 or later, but the language version of the project is {expectedVersion}.", output);
        Assert.DoesNotContain("error CS", output);
    }

    [Fact]
    public async Task Package_EmbedsTypesSoTheyDoNotConflictWithInternalsVisibleTo()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var rootDirectory = CreateInternalsVisibleToProjects(temporaryDirectory, "consumer-ivt", additionalProperties: "");

        await RunDotNetCommand(rootDirectory / "Consumer", ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(rootDirectory / "Consumer", ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var output = string.Join('\n', result.Output);
        Assert.DoesNotContain("CS0436", output);
    }

    [Fact]
    public async Task Package_DoesNotEmbedTypesWhenOptedOut()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var rootDirectory = CreateInternalsVisibleToProjects(temporaryDirectory, "consumer-ivt-optout", additionalProperties: "<DefineConstants>$(DefineConstants);MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE</DefineConstants>");

        await RunDotNetCommand(rootDirectory / "Consumer", ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(rootDirectory / "Consumer", ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        var output = string.Join('\n', result.Output);
        Assert.Contains("CS0436", output);
    }

    private FullPath CreateConsumerProject(TemporaryDirectory temporaryDirectory, string packageReference, string? packageVersions, string additionalProperties)
    {
        var projectDirectory = temporaryDirectory.CreateDirectory("consumer");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        var versionAttribute = $"Version=\"{fixture.PackageVersion}\"";
        if (packageVersions is not null)
        {
            temporaryDirectory.CreateTextFile("consumer/Directory.Packages.props", $"""
                <Project>
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                  </PropertyGroup>

                  <ItemGroup>
                    <PackageVersion Include="{RoslynPackageFixture.PackageName}" {versionAttribute} />
                    {packageVersions}
                  </ItemGroup>
                </Project>
                """);
            versionAttribute = "";
        }

        temporaryDirectory.CreateTextFile("consumer/Sample.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                {additionalProperties}
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{RoslynPackageFixture.PackageName}" {versionAttribute} PrivateAssets="all" />
                {packageReference}
              </ItemGroup>
            </Project>
            """);

        return projectDirectory;
    }

    private FullPath CreateInternalsVisibleToProjects(TemporaryDirectory temporaryDirectory, string directoryName, string additionalProperties)
    {
        var rootDirectory = temporaryDirectory.CreateDirectory(directoryName);
        CreateGlobalJson(rootDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(rootDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile($"{directoryName}/Directory.Build.props", $$"""
            <Project>
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <TreatsWarningsAsErrors>true</TreatsWarningsAsErrors>
                <NoWarn>nullable</NoWarn>
                {{additionalProperties}}
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{RoslynPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.6.0" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);

        temporaryDirectory.CreateTextFile($"{directoryName}/Library/Library.csproj", """
            <Project Sdk="Microsoft.NET.Sdk" />
            """);
        temporaryDirectory.CreateTextFile($"{directoryName}/Library/AssemblyInfo.cs", """
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Consumer")]
            """);
        temporaryDirectory.CreateTextFile($"{directoryName}/Library/Library.cs", CreateConsumerSourceWithConstantChecks(constantChecks: ""));

        temporaryDirectory.CreateTextFile($"{directoryName}/Consumer/Consumer.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="../Library/Library.csproj" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile($"{directoryName}/Consumer/Consumer.cs", CreateConsumerSourceWithConstantChecks(constantChecks: ""));

        return rootDirectory;
    }

    private static ZipArchiveEntry AssertEntry(ZipArchive archive, string entryName)
    {
        var entry = archive.GetEntry(entryName);
        Assert.NotNull(entry, $"Package does not contain '{entryName}'. Entries:{Environment.NewLine}{string.Join(Environment.NewLine, archive.Entries.Select(packageEntry => packageEntry.FullName).Order(StringComparer.Ordinal))}");

        return entry;
    }

    private static string ReadEntryText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }

    private static string CreateConsumerSourceWithConstantChecks(string constantChecks)
    {
        return $$"""
            using System.Threading;
            using Microsoft.CodeAnalysis;
            using Microsoft.CodeAnalysis.CSharp;
            using Microsoft.CodeAnalysis.Operations;
            using Meziantou.Framework.Roslyn;

            {{constantChecks}}

            namespace Demo;

            internal static class Consumer
            {
                public static INamedTypeSymbol? GetBestType(Compilation compilation, string fullyQualifiedMetadataName) => compilation.GetBestTypeByMetadataName(fullyQualifiedMetadataName);
                public static bool IsNet9OrGreater(Compilation compilation) => compilation.IsNet9OrGreater();
                public static Location? GetLocation(ISymbol symbol) => symbol.GetFirstSourceLocation();
                public static bool HasAttribute(ISymbol symbol, ITypeSymbol attributeType) => symbol.HasAttribute(attributeType);
                public static bool IsVisible(ISymbol? symbol) => symbol.IsVisibleOutsideOfAssembly();
                public static bool IsInterfaceImplementation(IMethodSymbol symbol) => symbol.IsInterfaceImplementation();
                public static bool MatchesNamespace(INamespaceSymbol namespaceSymbol) => namespaceSymbol.MatchesNamespace(["System"]);
                public static IOperation Unwrap(IOperation operation) => operation.UnwrapImplicitConversions();
                public static IOperation UnwrapOperations(IOperation operation) => operation.UnwrapConversions();
                public static LanguageVersion GetOperationLanguageVersion(IOperation operation) => operation.GetCSharpLanguageVersion();
                public static SyntaxNode? FindNode(Diagnostic diagnostic, CancellationToken cancellationToken) => diagnostic.FindNode(cancellationToken);
                public static int? GetNodeLine(SyntaxNode node, CancellationToken cancellationToken) => node.GetLine(cancellationToken);
                public static bool IsCSharp12(LanguageVersion languageVersion) => languageVersion.IsCSharp12OrGreater();
                public static ITypeSymbol? GetFlowType(IOperation operation, CancellationToken cancellationToken) => LocalDataFlowAnalysis.GetActualType(operation, cancellationToken);
                public static ITypeSymbol? GetUnwrappedType(IOperation operation, CancellationToken cancellationToken) => LocalDataFlowAnalysis.GetActualType(operation, useDataFlowAnalysis: false, cancellationToken);
                public static string ReporterName => typeof(DiagnosticReporter).Name;
                public static void SetDiagnosticFilter() => DiagnosticReporter.CanReportDiagnostic = (diagnostic, options, cancellationToken) => diagnostic.Location.SourceTree?.IsGeneratedCode(options, cancellationToken) is not true;
                public static DiagnosticInvocationReportOptions InvocationReportOptions => DiagnosticInvocationReportOptions.ReportOnMember | DiagnosticInvocationReportOptions.ReportOnArguments;
            }
            """;
    }

    private static string CreateConstantChecksSource(string roslynVersion, bool expectWorkspaces)
    {
        return $$"""
            {{CreateConstantChecks(roslynVersion, expectWorkspaces)}}

            namespace Demo;

            internal static class Consumer
            {
            {{string.Join('\n', CSharpVersions.Select(version => $"#if {version.Constant}\npublic const Microsoft.CodeAnalysis.CSharp.LanguageVersion {version.LanguageVersion} = Microsoft.CodeAnalysis.CSharp.LanguageVersion.{version.LanguageVersion};\n#endif"))}}
            }
            """;
    }

    /// <summary>Checks that all the constants of a Roslyn version are defined, and that the constants of the later versions are not.</summary>
    private static string CreateConstantChecks(string roslynVersion, bool expectWorkspaces)
    {
        var version = Version.Parse(roslynVersion);
        var constants = StableRoslynVersions.Select(stableVersion => (Constant: GetRoslynConstantName(stableVersion), Expected: Version.Parse(stableVersion) <= version))
            .Concat(CSharpVersions.Select(item => (item.Constant, Expected: Version.Parse(item.FirstRoslynVersion) <= version)))
            .Append((Constant: "ROSLYN_WORKSPACES", Expected: expectWorkspaces));

        return string.Join('\n', constants.Select(item => item.Expected
            ? $"#if !{item.Constant}\n#error Expected {item.Constant}.\n#endif"
            : $"#if {item.Constant}\n#error Unexpected {item.Constant}.\n#endif"));
    }

    private static string GetRoslynConstantName(string version)
    {
        if (version.EndsWith(".0", StringComparison.Ordinal))
        {
            version = version[..^2];
        }

        return "ROSLYN_" + version.Replace('.', '_') + "_OR_GREATER";
    }

    /// <summary>The first Roslyn versions that declare each value of <c>LanguageVersion</c>.</summary>
    private static readonly (string Constant, string LanguageVersion, string FirstRoslynVersion)[] CSharpVersions =
    [
        ("CSHARP9_OR_GREATER", "CSharp9", "3.7.0"),
        ("CSHARP10_OR_GREATER", "CSharp10", "4.0.0"),
        ("CSHARP11_OR_GREATER", "CSharp11", "4.4.0"),
        ("CSHARP12_OR_GREATER", "CSharp12", "4.8.0"),
        ("CSHARP13_OR_GREATER", "CSharp13", "4.12.0"),
        ("CSHARP14_OR_GREATER", "CSharp14", "5.0.0"),
        ("CSHARP15_OR_GREATER", "CSharp15", "5.12.0"),
    ];

    private static readonly string[] StableRoslynVersions =
    [
        "1.0.0",
        "1.0.1",
        "1.1.0",
        "1.1.1",
        "1.2.0",
        "1.2.1",
        "1.2.2",
        "1.3.0",
        "1.3.1",
        "1.3.2",
        "2.0.0",
        "2.1.0",
        "2.2.0",
        "2.3.0",
        "2.3.1",
        "2.3.2",
        "2.4.0",
        "2.6.0",
        "2.6.1",
        "2.7.0",
        "2.8.0",
        "2.8.2",
        "2.9.0",
        "2.10.0",
        "3.0.0",
        "3.1.0",
        "3.2.0",
        "3.2.1",
        "3.3.0",
        "3.3.1",
        "3.4.0",
        "3.5.0",
        "3.6.0",
        "3.7.0",
        "3.8.0",
        "3.9.0",
        "3.10.0",
        "3.11.0",
        "4.0.0",
        "4.0.1",
        "4.1.0",
        "4.2.0",
        "4.3.0",
        "4.3.1",
        "4.4.0",
        "4.5.0",
        "4.6.0",
        "4.7.0",
        "4.8.0",
        "4.9.2",
        "4.10.0",
        "4.11.0",
        "4.12.0",
        "4.13.0",
        "4.14.0",
        "5.0.0",
        "5.3.0",
        "5.6.0",
        "5.9.0",
        "5.12.0",
        "5.13.0",
    ];

    private const string SourceEntryPrefix = "contentFiles/cs/any/Meziantou.Framework.Roslyn/";

    private const string WarningsGuard = """
        #if !MEZIANTOU_FRAMEWORK_ROSLYN_ENABLE_WARNINGS
        #pragma warning disable
        #endif

        """;

    private const string EmbeddedAttributeGuard = """
        #if !MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE
        [Microsoft.CodeAnalysis.Embedded]
        #endif
        """;

    /// <summary>
    /// <c>EmbeddedAttribute.cs</c> declares the attribute itself, and <c>ContextExtensions.g.cs</c> is another part of a type already marked in <c>ContextExtensions.cs</c>.
    /// </summary>
    private static readonly string[] SourceFileNamesWithoutEmbeddedAttribute =
    [
        "ContextExtensions.g.cs",
        "EmbeddedAttribute.cs",
    ];

    private static readonly string[] SourceFileNames =
    [
        "CSharpVirtualCharService.cs",
        "CompilationExtensions.cs",
        "ContextExtensions.cs",
        "ContextExtensions.g.cs",
        "DiagnosticFieldReportOptions.cs",
        "DiagnosticFilter.cs",
        "DiagnosticInvocationReportOptions.cs",
        "DiagnosticMethodReportOptions.cs",
        "DiagnosticParameterReportOptions.cs",
        "DiagnosticPropertyReportOptions.cs",
        "DiagnosticReporter.cs",
        "EmbeddedAttribute.cs",
        "ExpressionSyntaxExtensions.cs",
        "GeneratedCodeExtensions.cs",
        "LanguageVersionExtensions.cs",
        "LocalDataFlowAnalysis.cs",
        "LocationExtensions.cs",
        "MethodSymbolExtensions.cs",
        "NamespaceSymbolExtensions.cs",
        "NullableAttributes.cs",
        "OperationExtensions.cs",
        "SuppressorHelpers.cs",
        "SymbolAttributeExtensions.cs",
        "SymbolExtensions.cs",
        "TypeSymbolExtensions.cs",
        "VirtualChar.cs",
        "VirtualCharSequence.cs",
    ];

    private static void CreateGlobalJson(FullPath projectDirectory, string dotnetSdkVersion)
    {
        File.WriteAllText(projectDirectory / "global.json", $$"""
            {
              "sdk": {
                "version": "{{dotnetSdkVersion}}",
                "rollForward": "latestFeature"
              }
            }
            """);
    }

    private static void CreateNuGetConfig(FullPath projectDirectory, FullPath packagesDirectory)
    {
        var packagesCachePath = packagesDirectory / "global-packages";
        File.WriteAllText(projectDirectory / "NuGet.config", $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="globalPackagesFolder" value="{{packagesCachePath}}" />
              </config>
              <packageSources>
                <clear />
                <add key="local" value="{{packagesDirectory}}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="local">
                  <package pattern="{{RoslynPackageFixture.PackageName}}*" />
                </packageSource>
                <packageSource key="nuget.org">
                  <package pattern="*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """);
    }

    private static async Task<BufferedProcessResult> RunDotNetCommand(FullPath workingDirectory, IReadOnlyList<string> arguments, int expectedExitCode)
    {
        var result = await ProcessWrapper.Create("dotnet")
            .WithArguments(arguments)
            .WithWorkingDirectory(workingDirectory)
            .WithEnvironmentVariables(env => env.Set("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1"))
            .WithValidation(ProcessValidationMode.None)
            .ExecuteBufferedAsync(XunitCancellationToken);

        if (result.ExitCode != expectedExitCode)
        {
            var output = string.Join('\n', result.Output);
            throw new XunitException($"Command failed: dotnet {string.Join(' ', arguments)}\nExpected exit code: {expectedExitCode}\nActual exit code: {result.ExitCode}\nOutput:\n{output}");
        }

        return result;
    }
}
