using System.IO.Compression;
using Xunit.Sdk;

namespace Meziantou.Framework.EmbeddedConstantsGenerator.Tests;

public sealed class EmbeddedConstantsGeneratorTests(EmbeddedConstantsGeneratorPackageFixture fixture) : IClassFixture<EmbeddedConstantsGeneratorPackageFixture>
{
    [Fact]
    public async Task GenerateOnBuild_TextKind_UsesDefaultNamespaceAndGeneratesStringOnly()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("text");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("text/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <RootNamespace>MyApp.DefaultNamespace</RootNamespace>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <TreatsWarningsAsErrors>true</TreatsWarningsAsErrors>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/hello.txt" Kind="Text" />
              </ItemGroup>

              <Target Name="CaptureEmbeddedConstantsBinlogItems" AfterTargets="GenerateEmbeddedConstants">
                <WriteLinesToFile File="$(IntermediateOutputPath)embed-items.txt" Lines="@(EmbedInBinlog)" Overwrite="true" />
                <WriteLinesToFile File="$(IntermediateOutputPath)uptodate-items.txt" Lines="@(UpToDateCheckInput)" Overwrite="true" />
              </Target>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("text/Consumer.cs", """
            namespace Demo;

            public static class Consumer
            {
                public static string Value => MyApp.DefaultNamespace.EmbeddedConstants.HelloText;
            }
            """);
        temporaryDirectory.CreateTextFile("text/Assets/hello.txt", "Hello");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo", "/bl:build.binlog"], expectedExitCode: 0);

        var generatedFilePath = GetGeneratedFilePath(projectDirectory);
        var generatedSource = await File.ReadAllTextAsync(generatedFilePath, XunitCancellationToken);
        Assert.Contains("namespace MyApp.DefaultNamespace\n{", generatedSource.ReplaceLineEndings("\n"));
        Assert.Contains("public const string HelloText = \"Hello\";", generatedSource);
        Assert.DoesNotContain("HelloBytes", generatedSource);

        var embedItemsPath = Assert.Single(Directory.GetFiles(projectDirectory / "obj", "embed-items.txt", SearchOption.AllDirectories));
        var embedItems = await File.ReadAllTextAsync(embedItemsPath, XunitCancellationToken);
        Assert.Contains(generatedFilePath, embedItems, ignoreCase: true);

        // The Visual Studio fast up-to-date check skips the build unless the embedded files are declared as inputs
        var upToDateItemsPath = Assert.Single(Directory.GetFiles(projectDirectory / "obj", "uptodate-items.txt", SearchOption.AllDirectories));
        var upToDateItems = await File.ReadAllTextAsync(upToDateItemsPath, XunitCancellationToken);
        Assert.Contains("hello.txt", upToDateItems);

        await RunDotNetCommand(projectDirectory, ["clean", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        Assert.False(File.Exists(generatedFilePath));
    }

    [Fact]
    public async Task GenerateOnBuild_BinaryKind_GeneratesBytesOnly()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("binary");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("binary/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EmbeddedConstantsNamespace>Generated</EmbeddedConstantsNamespace>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/logo.bin" Kind="Binary" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("binary/Consumer.cs", """
            namespace Demo;

            public static class Consumer
            {
                public static int Length => Generated.EmbeddedConstants.LogoBytes.Length;
            }
            """);
        // More than 16 bytes so the byte array spans several lines
        CreateBinaryFile(projectDirectory / "Assets" / "logo.bin", [0x89, 0x50, 0x4E, 0x47, .. Enumerable.Range(0, 16).Select(i => (byte)i)]);

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var generatedSource = await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken);
        Assert.DoesNotContain("LogoText", generatedSource);
        Assert.Contains("public static global::System.ReadOnlySpan<byte> LogoBytes => new byte[]", generatedSource);
        Assert.Contains("0x89, 0x50, 0x4E, 0x47", generatedSource);
        AssertNoTrailingWhitespace(generatedSource);
    }

    [Fact]
    public async Task GenerateOnBuild_BothKind_GeneratesStringAndBytes()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("both");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("both/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EmbeddedConstantsNamespace>Generated</EmbeddedConstantsNamespace>
                <EmbeddedConstantsClassName>EmbeddedFiles</EmbeddedConstantsClassName>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/config.json" Kind="Both" Name="ConfigJson" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("both/Consumer.cs", """
            namespace Demo;

            public static class Consumer
            {
                public static string Text => Generated.EmbeddedFiles.ConfigJsonText;
                public static int Length => Generated.EmbeddedFiles.ConfigJsonBytes.Length;
            }
            """);
        temporaryDirectory.CreateTextFile("both/Assets/config.json", "{}");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var generatedSource = await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken);
        Assert.Contains("public const string ConfigJsonText = \"{}\";", generatedSource);
        Assert.Contains("public static global::System.ReadOnlySpan<byte> ConfigJsonBytes => \"{}\"u8;", generatedSource);

        // The two members of the first entry are separated like every other pair of members
        Assert.Contains(
            "public const string ConfigJsonText = \"{}\";\n\n        public static global::System.ReadOnlySpan<byte> ConfigJsonBytes",
            generatedSource.ReplaceLineEndings("\n"));
        AssertNoTrailingWhitespace(generatedSource);
    }

    [Fact]
    public async Task GenerateOnBuild_DocumentationExample()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("documentation");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        // The documentation shows these items and properties as an MSBuild snippet
        temporaryDirectory.CreateTextFile("documentation/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <EmbeddedConstantsNamespace>MyApp.Generated</EmbeddedConstantsNamespace>
                <EmbeddedConstantsClassName>EmbeddedFiles</EmbeddedConstantsClassName>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/hello.txt" Kind="Text" />
                <EmbeddedConstant Include="Assets/logo.bin" Kind="Binary" />
                <EmbeddedConstant Include="Assets/config.json" Kind="Both" Name="ConfigJson" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("documentation/Consumer.cs", """
            #region EmbeddedConstants_Usage
            using MyApp.Generated;

            namespace MyApp;

            public static class Assets
            {
                public static string Greeting => EmbeddedFiles.HelloText;

                public static byte[] GetLogo() => EmbeddedFiles.LogoBytes.ToArray();

                public static string ConfigurationJson => EmbeddedFiles.ConfigJsonText;

                public static int ConfigurationLength => EmbeddedFiles.ConfigJsonBytes.Length;
            }
            #endregion
            """);
        temporaryDirectory.CreateTextFile("documentation/Assets/hello.txt", "Hello, \"World\"!");
        temporaryDirectory.CreateTextFile("documentation/Assets/config.json", "{ \"name\": \"demo\" }");
        CreateBinaryFile(projectDirectory / "Assets" / "logo.bin", [0x89, 0x50, 0x4E, 0x47]);

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var generatedSource = await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken);
        Assert.Equal(RemoveRegionDirectives("""
            #region EmbeddedConstants_GeneratedCode
            // <auto-generated/>
            #pragma warning disable
            #nullable enable

            namespace MyApp.Generated
            {
                internal static partial class EmbeddedFiles
                {
                    public const string ConfigJsonText = "{ \"name\": \"demo\" }";

                    public static global::System.ReadOnlySpan<byte> ConfigJsonBytes => "{ \"name\": \"demo\" }"u8;

                    public const string HelloText = "Hello, \"World\"!";

                    public static global::System.ReadOnlySpan<byte> LogoBytes => new byte[]
                    {
                        0x89, 0x50, 0x4E, 0x47
                    };
                }
            }
            #endregion

            """), generatedSource.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("Binary")]
    [InlineData("Both")]
    public async Task GenerateOnBuild_FileStartsWithByteOrderMark_ByteMemberKeepsIt(string kind)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("bom-" + kind);
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile($"bom-{kind}/Sample.csproj", CreateProjectFile(fixture, $"""
                <EmbeddedConstant Include="Assets/config.json" Kind="{kind}" />
            """));

        // A UTF-8 byte order mark followed by {}
        CreateBinaryFile(projectDirectory / "Assets" / "config.json", [0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}']);

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var generatedSource = await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken);

        // The byte member is the file, byte for byte, whichever Kind asked for it
        Assert.Contains("ConfigBytes => \"\\uFEFF{}\"u8;", generatedSource);

        if (kind is "Both")
        {
            // Only the text member drops the byte order mark
            Assert.Contains("public const string ConfigText = \"{}\";", generatedSource);
        }
    }

    [Fact]
    public async Task GenerateOnBuild_UnsupportedKind_FailsBuild()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("unsupported-kind");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("unsupported-kind/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="Assets/sample.txt" Kind="Other" />
            """));
        temporaryDirectory.CreateTextFile("unsupported-kind/Assets/sample.txt", "Hello");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        Assert.Contains("MFECG0004", string.Join('\n', result.Output));
    }

    [Fact]
    public async Task GenerateOnBuild_MissingKind_FailsBuild()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("missing-kind");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("missing-kind/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="Assets/sample.txt" />
            """));
        temporaryDirectory.CreateTextFile("missing-kind/Assets/sample.txt", "Hello");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        Assert.Contains("MFECG0003", string.Join('\n', result.Output));
    }

    [Fact]
    public async Task GenerateOnBuild_DuplicateNames_FailsBuild()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("duplicate");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("duplicate/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="Assets/first.txt" Kind="Both" Name="Sample" />
                <EmbeddedConstant Include="Assets/second.txt" Kind="Both" Name="Sample" />
            """));
        temporaryDirectory.CreateTextFile("duplicate/Assets/first.txt", "First");
        temporaryDirectory.CreateTextFile("duplicate/Assets/second.txt", "Second");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        Assert.Contains("MFECG0005", string.Join('\n', result.Output));
    }

    [Fact]
    public async Task GenerateOnBuild_OutputPathCannotBeWritten_ReportsDiagnosticInsteadOfUnhandledException()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("unwritable-output-path");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("unwritable-output-path/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EmbeddedConstantsNamespace>Generated</EmbeddedConstantsNamespace>
                <EmbeddedConstantsOutputPath>Generated/EmbeddedConstants.g.cs</EmbeddedConstantsOutputPath>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/sample.txt" Kind="Text" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("unwritable-output-path/Assets/sample.txt", "Hello");

        // The generated file path is an existing directory, so writing it throws inside the task
        Directory.CreateDirectory(projectDirectory / "Generated" / "EmbeddedConstants.g.cs");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        var output = string.Join('\n', result.Output);
        Assert.Contains("MFECG0011", output);
        Assert.DoesNotContain("MSB4018", output);
    }

    [Fact]
    public async Task GenerateOnBuild_MultiTargetingWithSharedOutputPath_InsertsTheTargetFrameworkIntoThePath()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("shared-output-path");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("shared-output-path/Sample.csproj", CreateMultiTargetingProjectFile(fixture, "Generated/EmbeddedConstants.g.cs"));
        temporaryDirectory.CreateTextFile("shared-output-path/Assets/sample.txt", "Hello");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        // Building again matters: the generated files now exist, so the SDK default glob picks them all up
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        // The path was 'Generated/EmbeddedConstants.g.cs' for both frameworks, so each build gets its own subdirectory
        Assert.True(File.Exists(projectDirectory / "Generated" / "net10.0" / "EmbeddedConstants.g.cs"));
        Assert.True(File.Exists(projectDirectory / "Generated" / "net11.0" / "EmbeddedConstants.g.cs"));
        Assert.False(File.Exists(projectDirectory / "Generated" / "EmbeddedConstants.g.cs"));
    }

    [Fact]
    public async Task GenerateOnBuild_MultiTargetingWithPerTargetFrameworkOutputPath_GeneratesOneFilePerTargetFramework()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("per-tfm-output-path");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("per-tfm-output-path/Sample.csproj", CreateMultiTargetingProjectFile(fixture, "Generated/$(TargetFramework)/EmbeddedConstants.g.cs"));
        temporaryDirectory.CreateTextFile("per-tfm-output-path/Assets/sample.txt", "Hello");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        // Building again matters: the generated files now exist, so the SDK default glob picks them all up
        await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var generatedFiles = Directory.GetFiles(projectDirectory / "Generated", "EmbeddedConstants.g.cs", SearchOption.AllDirectories);
        Assert.HasCount(2, generatedFiles);
    }

    private static string CreateMultiTargetingProjectFile(EmbeddedConstantsGeneratorPackageFixture fixture, string outputPath)
    {
        return $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
                <EmbeddedConstantsNamespace>Generated</EmbeddedConstantsNamespace>
                <EmbeddedConstantsOutputPath>{{outputPath}}</EmbeddedConstantsOutputPath>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/sample.txt" Kind="Text" />
              </ItemGroup>
            </Project>
            """;
    }

    [Fact]
    public async Task GenerateOnBuild_MemberNameMatchesClassName_FailsBuild()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("member-matches-class");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        // Foo.txt generates 'FooText', which is also the class name, and C# does not allow that
        temporaryDirectory.CreateTextFile("member-matches-class/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EmbeddedConstantsNamespace>Generated</EmbeddedConstantsNamespace>
                <EmbeddedConstantsClassName>FooText</EmbeddedConstantsClassName>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/Foo.txt" Kind="Text" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("member-matches-class/Assets/Foo.txt", "x");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        var output = string.Join('\n', result.Output);
        Assert.Contains("MFECG0010", output);

        // The generator reports it instead of letting the compiler produce CS0542 on generated code
        Assert.DoesNotContain("CS0542", output);
    }

    [Fact]
    public async Task GenerateOnBuild_DuplicateMemberName_NamesTheFilesInvolved()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("duplicate-names-files");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("duplicate-names-files/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="Assets/first.txt" Kind="Text" Name="Same" />
                <EmbeddedConstant Include="Assets/second.txt" Kind="Text" Name="Same" />
            """));
        temporaryDirectory.CreateTextFile("duplicate-names-files/Assets/first.txt", "First");
        temporaryDirectory.CreateTextFile("duplicate-names-files/Assets/second.txt", "Second");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        var output = string.Join('\n', result.Output);
        Assert.Contains("MFECG0005", output);
        Assert.Contains("first.txt", output);
        Assert.Contains("second.txt", output);
    }

    [Fact]
    public async Task GenerateOnBuild_ImplicitNamesCollideOutsideTheProjectDirectory_FailsInsteadOfUsingTheAbsolutePath()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("outside-collision");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        // One shared.txt inside the project, one in a sibling directory outside it
        temporaryDirectory.CreateTextFile("outside-collision/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="shared.txt" Kind="Text" />
                <EmbeddedConstant Include="../outside/shared.txt" Kind="Text" />
            """));
        temporaryDirectory.CreateTextFile("outside-collision/shared.txt", "inside");
        temporaryDirectory.CreateTextFile("outside/shared.txt", "outside");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);

        var output = string.Join('\n', result.Output);
        Assert.Contains("MFECG0005", output);
        Assert.Contains("'SharedText'", output);
    }

    [Fact]
    public async Task MultiThreadedBuild_RelativePaths_ResolveAgainstTheProjectDirectory()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("multithreaded");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("multithreaded/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/hello.txt" Kind="Text" />
              </ItemGroup>

              <Target Name="GenerateWithRelativePaths" AfterTargets="GenerateEmbeddedConstants">
                <GenerateEmbeddedConstantsTask EmbeddedConstants="@(EmbeddedConstant)"
                                               OutputPath="Relative/Custom.g.cs"
                                               ClassName="Custom"
                                               ProjectDirectory="$(MSBuildProjectDirectory)" />
              </Target>

              <!-- Without ProjectDirectory, the relative path resolves against the current directory, which MSBuild moves away
                   from the project directory only for tasks that run in-process -->
              <Target Name="ProbeInProcessExecution" AfterTargets="GenerateWithRelativePaths">
                <GenerateEmbeddedConstantsTask EmbeddedConstants="@(EmbeddedConstant->'%(FullPath)')"
                                               OutputPath="InProcessProbe/Probe.g.cs"
                                               ClassName="Probe" />
              </Target>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("multithreaded/Assets/hello.txt", "Hello");

        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);

        // In multithreaded builds, MSBuild moves the current directory of the process to a sentinel directory and reports
        // the files written there with MSB4287. Only the probe, which does not set ProjectDirectory, writes there.
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo", "-mt"], expectedExitCode: 0);

        var warnings = result.Output.Select(line => line.Text).Where(line => line.Contains("MSB4287", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(warnings);
        Assert.All(warnings, warning => Assert.Contains("\"InProcessProbe\"", warning));
        Assert.Contains("public const string HelloText = \"Hello\";", await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken));
        Assert.Contains("public const string HelloText = \"Hello\";", await File.ReadAllTextAsync(projectDirectory / "Relative" / "Custom.g.cs", XunitCancellationToken));
    }

    [Theory]
    [InlineData("10.0")]
    [InlineData("latest")]
    public async Task GenerateOnBuild_MembersHaveTheContentOfTheFiles(string langVersion)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("content");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("content/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>{{langVersion}}</LangVersion>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <CheckForOverflowUnderflow>true</CheckForOverflowUnderflow>
                <EmbeddedConstantsNamespace>Generated</EmbeddedConstantsNamespace>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/*.bin" Kind="Binary" />
                <EmbeddedConstant Include="Assets/*.txt" Kind="Both" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("content/Program.cs", """
            using System;
            using System.IO;
            using System.Linq;
            using Generated;

            Check("empty.bin", EmbeddedConstants.EmptyBytes);
            Check("small.bin", EmbeddedConstants.SmallBytes);
            Check("limit.bin", EmbeddedConstants.LimitBytes);
            Check("odd.bin", EmbeddedConstants.OddBytes);
            Check("even.bin", EmbeddedConstants.EvenBytes);
            Check("large.bin", EmbeddedConstants.LargeBytes);
            Check("special.txt", EmbeddedConstants.SpecialBytes, EmbeddedConstants.SpecialText);
            Check("long.txt", EmbeddedConstants.LongBytes, EmbeddedConstants.LongText);
            Console.WriteLine("Checked");

            static void Check(string name, ReadOnlySpan<byte> bytes, string text = null)
            {
                var path = Path.Combine("Assets", name);
                if (!bytes.SequenceEqual(File.ReadAllBytes(path)) || (text != null && text != File.ReadAllText(path)))
                    throw new Exception("The content of " + name + " is not the one of the file");
            }
            """);

        // 0xFF is never valid in UTF-8
        foreach (var (name, length) in new[] { ("empty", 0), ("small", 100), ("limit", 4096), ("odd", 4097), ("even", 10_000), ("large", 1024 * 1024) })
        {
            var content = Enumerable.Range(0, length).Select(i => (byte)(0xFF - (i * 31) - (i >> 8))).ToArray();
            CreateBinaryFile(projectDirectory / "Assets" / (name + ".bin"), content);
        }

        File.WriteAllText(projectDirectory / "Assets" / "special.txt", "\uFEFF\"\\\0\a\b\f\n\r\t\v\u001B\u007F\u0085\u2028\u2029\uFEFF\u200D\u202E{}{{caf\u00E9 \U0001F600");
        File.WriteAllText(projectDirectory / "Assets" / "long.txt", string.Concat(Enumerable.Repeat("0123456789 \u00E9\r\n", 5_000)));

        var result = await RunDotNetCommand(projectDirectory, ["run", "--disable-build-servers"], expectedExitCode: 0);
        Assert.Contains(result.Output, line => line.Text is "Checked");

        // The compiler needs several seconds to read an array of 1 MB
        var generatedSource = await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken);
        Assert.Contains("LargeBytes => __Unpack(\"", generatedSource);
        Assert.Contains("LimitBytes => new byte[]", generatedSource);
        Assert.Equal(langVersion is "latest", generatedSource.Contains("LongBytes => \"0123456789 ", StringComparison.Ordinal));
        AssertNoTrailingWhitespace(generatedSource);
    }

    [Fact]
    public async Task GenerateOnBuild_NetStandard20WithTheDefaultLanguageVersion_PublicTextConstantsCompileWithoutWarnings()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("netstandard");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        // The case of the visibility does not matter
        temporaryDirectory.CreateTextFile("netstandard/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>netstandard2.0</TargetFramework>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <EmbeddedConstantsClassVisibility>Public</EmbeddedConstantsClassVisibility>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/hello.txt" Kind="Text" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("netstandard/Assets/hello.txt", "Hello");

        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var generatedSource = await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken);
        Assert.Contains("public static partial class EmbeddedConstants", generatedSource);
        Assert.DoesNotContain("#nullable", generatedSource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateOnBuild_NetStandard20_BytesNeedSystemMemory(bool referenceSystemMemory)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("system-memory");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("system-memory/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>netstandard2.0</TargetFramework>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                {{(referenceSystemMemory ? "<PackageReference Include=\"System.Memory\" Version=\"4.6.3\" />" : "")}}
                <EmbeddedConstant Include="Assets/*" Kind="Binary" />
              </ItemGroup>
            </Project>
            """);
        CreateBinaryFile(projectDirectory / "Assets" / "small.bin", [0x89, 0x50]);
        CreateBinaryFile(projectDirectory / "Assets" / "large.bin", [.. Enumerable.Repeat((byte)0xFF, 5000)]);

        var result = await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: referenceSystemMemory ? 0 : 1);

        var output = string.Join('\n', result.Output);
        Assert.Equal(!referenceSystemMemory, output.Contains("MFECG0012", StringComparison.Ordinal));
        Assert.DoesNotContain("CS0234", output);
    }

    [Theory]
    [InlineData("class", "latest")]
    [InlineData("file", "latest")]
    [InlineData("required", "11")]
    [InlineData("scoped", "latest")]
    [InlineData("extension", "14.0")]
    public async Task GenerateOnBuild_ClassNameIsReserved_FailsBuild(string className, string langVersion)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("class-name");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("class-name/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="Assets/sample.txt" Kind="Text" />
            """));
        temporaryDirectory.CreateTextFile("class-name/Assets/sample.txt", "Hello");

        var result = await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo", "-p:EmbeddedConstantsClassName=" + className, "-p:LangVersion=" + langVersion], expectedExitCode: 1);

        var output = string.Join('\n', result.Output);
        Assert.Contains("MFECG0002", output);
        Assert.DoesNotContain("error CS", output);
    }

    [Fact]
    public async Task GenerateOnBuild_ClassNameIsAllowedByTheLanguageVersion_Builds()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("allowed-class-name");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("allowed-class-name/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="Assets/sample.txt" Kind="Text" />
            """));
        temporaryDirectory.CreateTextFile("allowed-class-name/Assets/sample.txt", "Hello");

        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo", "-p:EmbeddedConstantsClassName=extension", "-p:LangVersion=13"], expectedExitCode: 0);
    }

    [Fact]
    public async Task IncrementalBuild_ReadsTheFilesOnlyWhenSomethingChanged()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("incremental");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        var projectPath = projectDirectory / "Sample.csproj";
        var firstPath = projectDirectory / "Assets" / "first.txt";
        await WriteProject("""
                <EmbeddedConstant Include="Assets/first.txt" Kind="Text" />
                <EmbeddedConstant Include="Assets/second.txt" Kind="Text" />
            """);
        temporaryDirectory.CreateTextFile("incremental/Assets/first.txt", "Before");
        temporaryDirectory.CreateTextFile("incremental/Assets/second.txt", "Second");
        await RunDotNetCommand(projectDirectory, ["restore", "--disable-build-servers"], expectedExitCode: 0);

        var generatedSource = await Build();
        Assert.Contains("FirstText = \"Before\"", generatedSource);
        Assert.Contains("SecondText", generatedSource);

        // The length and the time of the file are the same, so only reading it shows the change
        var lastWriteTime = File.GetLastWriteTimeUtc(firstPath);
        await File.WriteAllTextAsync(firstPath, "Hidden", XunitCancellationToken);
        File.SetLastWriteTimeUtc(firstPath, lastWriteTime);
        Assert.Equal(generatedSource, await Build());

        // A file replaced by an older one is a change
        await File.WriteAllTextAsync(firstPath, "Edited", XunitCancellationToken);
        File.SetLastWriteTimeUtc(firstPath, lastWriteTime.AddDays(-1));
        Assert.Contains("FirstText = \"Edited\"", await Build());

        await WriteProject("""
                <EmbeddedConstant Include="Assets/first.txt" Kind="Text" />
            """);
        Assert.DoesNotContain("SecondText", await Build());

        await WriteProject("""
                <EmbeddedConstant Include="Assets/first.txt" Kind="Text" Name="Renamed" />
            """);
        Assert.Contains("RenamedText = \"Edited\"", await Build());
        Assert.Contains("class Other", await Build("-p:EmbeddedConstantsClassName=Other"));

        File.Delete(GetGeneratedFilePath(projectDirectory));
        Assert.Contains("RenamedText = \"Edited\"", await Build());

        // The content of the generated file is private when the embedded files are
        Assert.True(File.Exists(projectDirectory / "embed-items.txt"));
        await Build("-p:EmbeddedConstantsEmbedInBinlog=false");
        Assert.DoesNotContain("EmbeddedConstants.g.cs", await File.ReadAllTextAsync(projectDirectory / "embed-items.txt", XunitCancellationToken));

        File.Delete(firstPath);
        var result = await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 1);
        Assert.Contains("MFECG0006", string.Join('\n', result.Output));

        Task WriteProject(string embeddedConstants)
        {
            var project = CreateProjectFile(fixture, embeddedConstants).Replace("</Project>", """
                  <Target Name="CaptureEmbeddedConstantsBinlogItems" AfterTargets="GenerateEmbeddedConstants">
                    <WriteLinesToFile File="embed-items.txt" Lines="@(EmbedInBinlog)" Overwrite="true" />
                  </Target>
                </Project>
                """, StringComparison.Ordinal);
            return File.WriteAllTextAsync(projectPath, project, XunitCancellationToken);
        }

        async Task<string> Build(params string[] arguments)
        {
            await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo", .. arguments], expectedExitCode: 0);
            return await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken);
        }
    }

    [Fact]
    public async Task IncrementalBuild_StateFileIsLocked_ReadsTheFiles()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("locked-state");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("locked-state/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="Assets/sample.txt" Kind="Text" />
            """));
        temporaryDirectory.CreateTextFile("locked-state/Assets/sample.txt", "Before");
        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        // Another build can use the file at the same time
        var stateFilePath = Assert.Single(Directory.GetFiles(projectDirectory / "obj", "EmbeddedConstants.*.g.cache", SearchOption.AllDirectories));
        await using (File.Open(stateFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await File.WriteAllTextAsync(projectDirectory / "Assets" / "sample.txt", "After", XunitCancellationToken);
            await RunDotNetCommand(projectDirectory, ["build", "--no-restore", "--disable-build-servers", "-nologo"], expectedExitCode: 0);
        }

        Assert.Contains("SampleText = \"After\"", await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken));
    }

    [Fact]
    public async Task GenerateOnBuild_ProjectsBuiltTogether_EachOneHasItsOwnFile()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var solutionDirectory = temporaryDirectory.CreateDirectory("solution");
        CreateGlobalJson(solutionDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(solutionDirectory, fixture.PackagesDirectory);

        // The current directory is the one of the solution
        temporaryDirectory.CreateTextFile("solution/Sample.slnx", """
            <Solution>
              <Project Path="First/First.csproj" />
              <Project Path="Second/Second.csproj" />
            </Solution>
            """);
        foreach (var name in new[] { "First", "Second" })
        {
            temporaryDirectory.CreateTextFile($"solution/{name}/{name}.csproj", CreateProjectFile(fixture, """
                    <EmbeddedConstant Include="sample.txt" Kind="Text" />
                """));
            temporaryDirectory.CreateTextFile($"solution/{name}/sample.txt", "Content of " + name);
            temporaryDirectory.CreateTextFile($"solution/{name}/Consumer.cs", $$"""
                public static class Consumer
                {
                    public static string Value => {{name}}.EmbeddedConstants.SampleText;
                }
                """);
        }

        await RunDotNetCommand(solutionDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        Assert.False(Directory.Exists(solutionDirectory / "obj"));
        Assert.Contains("SampleText = \"Content of First\"", await File.ReadAllTextAsync(GetGeneratedFilePath(solutionDirectory / "First"), XunitCancellationToken));
        Assert.Contains("SampleText = \"Content of Second\"", await File.ReadAllTextAsync(GetGeneratedFilePath(solutionDirectory / "Second"), XunitCancellationToken));
    }

    [Fact]
    public async Task GenerateOnBuild_MultiTargetingWithSharedIntermediatePath_EachTargetFrameworkHasItsOwnState()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("shared-intermediate");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        var project = CreateMultiTargetingProjectFile(fixture, "Generated/EmbeddedConstants.g.cs").Replace("</Project>", """
              <Target Name="CaptureStateFiles" AfterTargets="GenerateEmbeddedConstants">
                <ItemGroup>
                  <StateFile Include="@(FileWrites->'%(Filename)%(Extension)')" Condition="$([System.String]::Copy('%(Identity)').EndsWith('.g.cache'))" />
                </ItemGroup>
                <WriteLinesToFile File="state-files.txt" Lines="@(StateFile)" />
              </Target>
            </Project>
            """, StringComparison.Ordinal);
        temporaryDirectory.CreateTextFile("shared-intermediate/Sample.csproj", project);
        temporaryDirectory.CreateTextFile("shared-intermediate/Assets/sample.txt", "Hello");

        // One target framework at a time, because the targets of the SDK write to the same files too
        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo", "-m:1", "-p:AppendTargetFrameworkToOutputPath=false"], expectedExitCode: 0);

        var stateFiles = await File.ReadAllLinesAsync(projectDirectory / "state-files.txt", XunitCancellationToken);
        Assert.Equal(["EmbeddedConstants.net10.0.g.cache", "EmbeddedConstants.net11.0.g.cache"], stateFiles.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task GenerateOnBuild_NamesHaveFormatCharacters_Builds()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("format-characters");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        // Persian words need the zero-width non-joiner, which C# ignores in an identifier
        const string Namespace = "\u0646\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645";
        const string ClassName = "Embedded\u200DFiles";
        temporaryDirectory.CreateTextFile("format-characters/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <RootNamespace>{{Namespace}}</RootNamespace>
                <EmbeddedConstantsClassName>{{ClassName}}</EmbeddedConstantsClassName>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/sample.txt" Kind="Text" />
              </ItemGroup>
            </Project>
            """);
        temporaryDirectory.CreateTextFile("format-characters/Assets/sample.txt", "Hello");
        temporaryDirectory.CreateTextFile("format-characters/Consumer.cs", $$"""
            public static class Consumer
            {
                public static string Value => {{Namespace}}.{{ClassName}}.SampleText + {{Namespace}}.EmbeddedFiles.SampleText;
            }
            """);

        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);
    }

    [Fact]
    public async Task GenerateOnBuild_LargeTextConstants_CountInTheLimitOfTheStringLiterals()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("large-text");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        // Six strings of 1 MiB characters, so 12 MiB in the assembly: C# limits all the string literals to 16 MB (CS8103)
        temporaryDirectory.CreateTextFile("large-text/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="Assets/*.txt" Kind="Text" />
                <EmbeddedConstant Include="Assets/logo.bin" Kind="Binary" />
            """));
        for (var i = 0; i < 6; i++)
        {
            temporaryDirectory.CreateTextFile($"large-text/Assets/File{i.ToString(CultureInfo.InvariantCulture)}.txt", new string((char)('a' + i), 1024 * 1024));
        }

        CreateBinaryFile(projectDirectory / "Assets" / "logo.bin", [.. Enumerable.Repeat((byte)0xFF, 5000)]);
        temporaryDirectory.CreateTextFile("large-text/Consumer.cs", """
            using Sample;

            public static class Consumer
            {
                public static string[] Values => new[] { EmbeddedConstants.File0Text, EmbeddedConstants.File1Text, EmbeddedConstants.File2Text, EmbeddedConstants.File3Text, EmbeddedConstants.File4Text, EmbeddedConstants.File5Text };
            }
            """);

        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        Assert.Contains("LogoBytes => new byte[]", await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken));
    }

    [Fact]
    public async Task GenerateOnBuild_ItemPathsHaveAnotherCase_UsesThePathRelativeToTheProject()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsLinux(), "The paths are case-sensitive on Linux");

        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("path-case");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("path-case/Sample.csproj", CreateProjectFile(fixture, """
                <EmbeddedConstant Include="$(MSBuildProjectDirectory.ToUpperInvariant())/Folder1/data.json" Kind="Text" />
                <EmbeddedConstant Include="$(MSBuildProjectDirectory.ToUpperInvariant())/Folder2/data.json" Kind="Text" />
            """));
        temporaryDirectory.CreateTextFile("path-case/Folder1/data.json", "1");
        temporaryDirectory.CreateTextFile("path-case/Folder2/data.json", "2");

        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);

        var generatedSource = await File.ReadAllTextAsync(GetGeneratedFilePath(projectDirectory), XunitCancellationToken);
        Assert.Contains("Folder1DataText = \"1\"", generatedSource);
        Assert.Contains("Folder2DataText = \"2\"", generatedSource);
    }

    [Fact]
    public async Task GenerateOnBuild_NetStandard20WithItsOwnReadOnlySpan_BuildsWhenThePropertyIsSet()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var projectDirectory = temporaryDirectory.CreateDirectory("own-span");
        CreateGlobalJson(projectDirectory, fixture.DotnetSdkVersion);
        CreateNuGetConfig(projectDirectory, fixture.PackagesDirectory);

        temporaryDirectory.CreateTextFile("own-span/Sample.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>netstandard2.0</TargetFramework>
                <EmbeddedConstantsSupportReadOnlySpan>true</EmbeddedConstantsSupportReadOnlySpan>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
                <EmbeddedConstant Include="Assets/logo.bin" Kind="Binary" />
              </ItemGroup>
            </Project>
            """);
        CreateBinaryFile(projectDirectory / "Assets" / "logo.bin", [0x89, 0x50]);
        temporaryDirectory.CreateTextFile("own-span/ReadOnlySpan.cs", """
            namespace System
            {
                internal readonly ref struct ReadOnlySpan<T>
                {
                    private readonly T[] _array;

                    public ReadOnlySpan(T[] array)
                    {
                        _array = array;
                    }

                    public int Length => _array.Length;

                    public static implicit operator ReadOnlySpan<T>(T[] array) => new ReadOnlySpan<T>(array);
                }
            }
            """);

        await RunDotNetCommand(projectDirectory, ["build", "--disable-build-servers", "-nologo"], expectedExitCode: 0);
    }

    [Fact]
    public async Task MSBuildExe_LoadsTheTask()
    {
        var msbuildPath = await FindMSBuildExe();
        global::Xunit.Assert.SkipWhen(msbuildPath is null, "MSBuild.exe is not installed");

        await using var temporaryDirectory = TemporaryDirectory.Create();
        var packageDirectory = temporaryDirectory.CreateDirectory("package");
        await ZipFile.ExtractToDirectoryAsync(fixture.PackagePath, packageDirectory, XunitCancellationToken);

        // MSBuild.exe may not support the .NET SDK of the repository, so the project only has the targets of the package
        temporaryDirectory.CreateTextFile("Sample.proj", $"""
            <Project DefaultTargets="GenerateEmbeddedConstants">
              <PropertyGroup>
                <IntermediateOutputPath>obj/</IntermediateOutputPath>
                <LangVersion>7.3</LangVersion>
              </PropertyGroup>
              <ItemGroup>
                <EmbeddedConstant Include="hello.txt" Kind="Both" />
                <EmbeddedConstant Include="large.bin" Kind="Binary" />
              </ItemGroup>
              <Import Project="{packageDirectory / "build" / (EmbeddedConstantsGeneratorPackageFixture.PackageName + ".targets")}" />
            </Project>
            """);
        temporaryDirectory.CreateTextFile("hello.txt", "Hello");
        CreateBinaryFile(temporaryDirectory.FullPath / "large.bin", [.. Enumerable.Repeat((byte)0xFF, 5000)]);

        // The second build reads the state that the first one wrote
        for (var i = 0; i < 2; i++)
        {
            var result = await ProcessWrapper.Create(msbuildPath)
                .WithArguments(["Sample.proj", "-nologo", "-nodeReuse:false"])
                .WithWorkingDirectory(temporaryDirectory.FullPath)
                .WithValidation(ProcessValidationMode.None)
                .ExecuteBufferedAsync(XunitCancellationToken);
            Assert.True(result.ExitCode == 0, string.Join('\n', result.Output));

            var generatedSource = await File.ReadAllTextAsync(GetGeneratedFilePath(temporaryDirectory.FullPath), XunitCancellationToken);
            Assert.Contains("public const string HelloText = \"Hello\";", generatedSource);
            Assert.Contains("HelloBytes => new byte[]", generatedSource);
            Assert.Contains("LargeBytes => __Unpack(\"\\uFFFF", generatedSource);
        }
    }

    private static async Task<string?> FindMSBuildExe()
    {
        var vswherePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(vswherePath))
            return null;

        var result = await ProcessWrapper.Create(vswherePath)
            .WithArguments(["-latest", "-products", "*", "-requires", "Microsoft.Component.MSBuild", "-find", @"MSBuild\**\Bin\MSBuild.exe"])
            .WithValidation(ProcessValidationMode.None)
            .ExecuteBufferedAsync(XunitCancellationToken);
        return result.Output.Select(line => line.Text).FirstOrDefault(File.Exists);
    }

    private static string CreateProjectFile(EmbeddedConstantsGeneratorPackageFixture fixture, string embeddedConstants)
    {
        return $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}" Version="{{fixture.PackageVersion}}" PrivateAssets="all" />
            {{embeddedConstants}}
              </ItemGroup>
            </Project>
            """;
    }

    private static string RemoveRegionDirectives(string value)
    {
        var lines = value.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !line.StartsWith("#region", StringComparison.Ordinal) && !line.StartsWith("#endregion", StringComparison.Ordinal));
        return string.Join('\n', lines);
    }

    private static void AssertNoTrailingWhitespace(string generatedSource)
    {
        var lines = generatedSource.ReplaceLineEndings("\n").Split('\n');
        Assert.DoesNotContain(lines, line => line != line.TrimEnd());
    }

    private static FullPath GetGeneratedFilePath(FullPath projectDirectory)
    {
        return FullPath.FromPath(Assert.Single(Directory.GetFiles(projectDirectory / "obj", "EmbeddedConstants.g.cs", SearchOption.AllDirectories)));
    }

    private static void CreateBinaryFile(FullPath path, byte[] content)
    {
        Directory.CreateDirectory(path.Parent);
        File.WriteAllBytes(path, content);
    }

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
                  <package pattern="{{EmbeddedConstantsGeneratorPackageFixture.PackageName}}*" />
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
            .WithEnvironmentVariables(env => env
                .Set("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1")

                // The variable takes precedence over the folder of NuGet.config, so the tests would use the package of a previous run
                .Set("NUGET_PACKAGES", ""))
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
