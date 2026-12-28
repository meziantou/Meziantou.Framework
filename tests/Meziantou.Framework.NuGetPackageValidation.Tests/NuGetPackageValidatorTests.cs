using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.NuGetPackageValidation.Rules;

namespace Meziantou.Framework.NuGetPackageValidation.Tests;

public sealed class NuGetPackageValidatorTests
{
    private static FullPath PackagesDirectory { get; } = FullPath.FromPath(typeof(NuGetPackageValidatorTests).Assembly.Location).Parent / "Packages";

    private static Task<NuGetPackageValidationResult> ValidateAsync(string packageName, int[]? excludedRuleIds, params NuGetPackageValidationRule[] rules)
    {
        var path = FullPath.FromPath(typeof(NuGetPackageValidatorTests).Assembly.Location).Parent / "Packages" / packageName;
        return ValidateAsync(path, excludedRuleIds, rules);
    }

    private static Task<NuGetPackageValidationResult> ValidateAsync(FullPath packagePath, int[]? excludedRuleIds, params NuGetPackageValidationRule[] rules)
    {
        return ValidateAsync(packagePath, excludedRuleIds, httpClient: null, rules);
    }

    private static Task<NuGetPackageValidationResult> ValidateAsync(string packageName, HttpClient httpClient, params NuGetPackageValidationRule[] rules)
    {
        var path = FullPath.FromPath(typeof(NuGetPackageValidatorTests).Assembly.Location).Parent / "Packages" / packageName;
        return ValidateAsync(path, excludedRuleIds: null, httpClient, rules);
    }

    private static async Task<NuGetPackageValidationResult> ValidateAsync(FullPath packagePath, int[]? excludedRuleIds, HttpClient? httpClient, params NuGetPackageValidationRule[] rules)
    {
        var options = new NuGetPackageValidationOptions { HttpClient = httpClient };
        if (httpClient is not null)
        {
            // The servers are simulated, so there is nothing to wait for
            options.SourceFileRetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];
        }

        options.Rules.AddRange(rules);

        if (excludedRuleIds is not null)
        {
            options.ExcludedRuleIds.AddRange(excludedRuleIds);
        }

        return await NuGetPackageValidator.ValidateAsync(packagePath, options);
    }

    private static async Task<FullPath> DownloadPackageAsync(string packageName, string version)
    {
        var filePath = FullPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meziantou.FrameworkTests", "nuget", $"{packageName}.{version}.nupkg");
        if (!File.Exists(filePath))
        {
            using var httpClient = new HttpClient();
            await using var stream = await httpClient.GetStreamAsync(new Uri($"https://www.nuget.org/api/v2/package/{packageName}/{version}")).ConfigureAwait(false);

            filePath.CreateParentDirectory();
            await using var fileStream = File.OpenWrite(filePath);
            await stream.CopyToAsync(fileStream);
        }

        return filePath;
    }

    private static Task<NuGetPackageValidationResult> ValidateAsync(string packageName, params NuGetPackageValidationRule[] rules)
    {
        return ValidateAsync(packageName, excludedRuleIds: null, rules);
    }

    /// <summary>Validates a package built on the fly from the provided nuspec metadata. Rules that only read the
    /// nuspec can be exercised this way without adding a binary fixture to the Packages folder.</summary>
    private static async Task<NuGetPackageValidationResult> ValidateMetadataAsync(string metadata, params NuGetPackageValidationRule[] rules)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var packagePath = temporaryDirectory / "package.nupkg";

        await using (var stream = File.Create(packagePath))
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            await using var entry = archive.CreateEntry("Sample.nuspec").Open();
            await using var writer = new StreamWriter(entry);
            await writer.WriteAsync($"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
                  <metadata>
                    <id>Sample</id>
                    <version>1.0.0</version>
                    <authors>Sample author</authors>
                    <description>Sample description</description>
                {metadata}
                  </metadata>
                </package>
                """);
        }

        return await ValidateAsync(packagePath, excludedRuleIds: null, rules);
    }

    /// <summary>Creates a client whose requests never get a response, so they fail with the timeout of <see cref="HttpClient"/>.</summary>
    private static HttpClient CreateTimingOutHttpClient()
    {
        var httpClient = CreateHttpClient(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("The request must time out");
        });

        httpClient.Timeout = TimeSpan.FromMilliseconds(50);
        return httpClient;
    }

    private static HttpClient CreateHttpClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    {
#pragma warning disable CA2000 // The client disposes the handler
        return new HttpClient(new StubHttpMessageHandler(send), disposeHandler: true);
#pragma warning restore CA2000
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return send(request, cancellationToken);
        }
    }

    private static void AssertNoErrors(NuGetPackageValidationResult result)
    {
        Assert.Empty(result.Errors);
    }

    private static void AssertHasError(NuGetPackageValidationResult result, int expectedErrorCode)
    {
        Assert.Contains(result.Errors, item => item.ErrorCode == expectedErrorCode);
    }

    [Fact]
    public async Task ReadmeExample_CustomRules()
    {
        #region NuGetPackageValidator_CustomRules
        var packagePath = FullPath.FromPath(AppContext.BaseDirectory) / "Packages" / "Release_Author.1.0.0.nupkg";

        // Validate with specific rules only
        var result = await NuGetPackageValidator.ValidateAsync(
            packagePath,
            [
                NuGetPackageValidationRules.AuthorMustBeSet,
                NuGetPackageValidationRules.LicenseMustBeSet,
                NuGetPackageValidationRules.IconMustBeSet,
            ]);

        Assert.False(result.IsValid);
        Assert.Equal([21, 32], result.Errors.Select(error => error.ErrorCode).Order()); // LicenseNotSet, IconNotSet
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_ReadErrors()
    {
        #region NuGetPackageValidation_ReadErrors
        var packagePath = FullPath.FromPath(AppContext.BaseDirectory) / "Packages" / "Debug.1.0.0.nupkg";
        var result = await NuGetPackageValidator.ValidateAsync(packagePath, [NuGetPackageValidationRules.AssembliesMustBeOptimized]);

        Assert.False(result.IsValid);
        NuGetPackageValidationError error = Assert.Single(result.Errors);
        Assert.Equal(81, error.ErrorCode); // AssemblyIsNotOptimized
        Assert.Equal("Assembly is not optimized", error.Message);

        // The file of the package the error is about, and how to fix the error
        Assert.Equal("lib/net6.0/samplelib.dll", error.FileName);
        Assert.StartsWith("Build the package using the Release configuration", error.HelpText, StringComparison.Ordinal);

        Assert.Equal("81 - lib/net6.0/samplelib.dll: Assembly is not optimized", error.ToString());
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_ExcludeErrorCodes()
    {
        #region NuGetPackageValidation_ExcludeErrorCodes
        var packagePath = FullPath.FromPath(AppContext.BaseDirectory) / "Packages" / "Release_Author.1.0.0.nupkg";

        var options = new NuGetPackageValidationOptions();
        options.Rules.Add(NuGetPackageValidationRules.LicenseMustBeSet);
        options.Rules.Add(NuGetPackageValidationRules.IconMustBeSet);

        // The rule still runs, but it does not report this error
        options.ExcludedRuleIds.Add(32); // IconNotSet

        var result = await NuGetPackageValidator.ValidateAsync(packagePath, options);
        Assert.Equal(21, Assert.Single(result.Errors).ErrorCode); // LicenseNotSet
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_CustomRule()
    {
        #region NuGetPackageValidation_CustomRuleUsage
        var packagePath = FullPath.FromPath(AppContext.BaseDirectory) / "Packages" / "Release_Author.1.0.0.nupkg";

        var options = new NuGetPackageValidationOptions();
        options.Rules.Add(NuGetPackageValidationRules.AuthorMustBeSet);
        options.Rules.Add(new PackageIdPrefixRule("Contoso."));

        var result = await NuGetPackageValidator.ValidateAsync(packagePath, options);
        NuGetPackageValidationError error = Assert.Single(result.Errors);
        Assert.Equal(PackageIdPrefixRule.ErrorCode, error.ErrorCode);
        Assert.Equal("The package id 'Release_Author' does not start with 'Contoso.'", error.Message);
        #endregion
    }

    #region NuGetPackageValidation_CustomRuleDefinition
    // Reports an error when the id of the package does not start with the prefix of the company
    private sealed class PackageIdPrefixRule(string prefix) : NuGetPackageValidationRule
    {
        public const int ErrorCode = 1001; // Outside the ranges of the built-in error codes

        public override Task ExecuteAsync(NuGetPackageValidationContext context)
        {
            var id = context.Package.NuspecReader.GetId();
            if (!id.StartsWith(prefix, StringComparison.Ordinal))
            {
                context.ReportError(ErrorCode, $"The package id '{id}' does not start with '{prefix}'", helpText: $"Rename the package to '{prefix}{id}'");
            }

            return Task.CompletedTask;
        }
    }
    #endregion

    [Fact]
    public async Task Validate_PackageFileNotFound()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var result = await ValidateAsync(temporaryDirectory / "missing.nupkg", excludedRuleIds: null, NuGetPackageValidationRules.Default.ToArray());
        AssertHasError(result, ErrorCodes.FileNotFound);
    }

    [Fact]
    public async Task Validate_PackageFileNotFound_ExcludedRuleId()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var result = await ValidateAsync(temporaryDirectory / "missing.nupkg", [ErrorCodes.FileNotFound], NuGetPackageValidationRules.Default.ToArray());
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_PackageIsNotAValidArchive()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var packagePath = await temporaryDirectory.CreateTextFileAsync("corrupted.nupkg", "This is not a zip archive");
        var result = await ValidateAsync(packagePath, excludedRuleIds: null, NuGetPackageValidationRules.Default.ToArray());
        AssertHasError(result, ErrorCodes.InvalidPackage);
    }

    [Fact]
    public async Task Validate_PackageIsNotAValidArchive_ExcludedRuleId()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var packagePath = await temporaryDirectory.CreateTextFileAsync("corrupted.nupkg", "This is not a zip archive");
        var result = await ValidateAsync(packagePath, [ErrorCodes.InvalidPackage], NuGetPackageValidationRules.Default.ToArray());
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_AssembliesMustBeOptimizedMustBeSet_Debug()
    {
        var result = await ValidateAsync("Debug.1.0.0.nupkg", NuGetPackageValidationRules.AssembliesMustBeOptimized);
        AssertHasError(result, ErrorCodes.AssemblyIsNotOptimized);
    }

    [Fact]
    public async Task Validate_AssembliesMustBeOptimizedMustBeSet_Release()
    {
        var result = await ValidateAsync("Release.1.0.0.nupkg", NuGetPackageValidationRules.AssembliesMustBeOptimized);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_AssembliesMustBeOptimizedMustBeSet_Debug_ModuleAttribute()
    {
        // The assembly applies an attribute it declares itself to its own module, so the CustomAttribute
        // table holds a MethodDefinition constructor that sorts before the assembly-level DebuggableAttribute
        var result = await ValidateAsync("Debug_ModuleAttribute.1.0.0.nupkg", NuGetPackageValidationRules.AssembliesMustBeOptimized);
        AssertHasError(result, ErrorCodes.AssemblyIsNotOptimized);
    }

    [Fact]
    public async Task Validate_Description_DefaultDescription()
    {
        var result = await ValidateAsync("Release.1.0.0.nupkg", NuGetPackageValidationRules.DescriptionMustBeSet);
        AssertHasError(result, ErrorCodes.PackageHasDefaultDescription);
    }

    [Fact]
    public async Task Validate_Description_HasCustomDescription()
    {
        var result = await ValidateAsync("Release_Description.1.0.0.nupkg", NuGetPackageValidationRules.DescriptionMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Icon_NoIcon()
    {
        var result = await ValidateAsync("Release.1.0.0.nupkg", NuGetPackageValidationRules.IconMustBeSet);
        AssertHasError(result, ErrorCodes.IconNotSet);
    }

    [Fact]
    public async Task Validate_Icon_IconUrl()
    {
        var result = await ValidateAsync("Release_IconUrl.1.0.0.nupkg", NuGetPackageValidationRules.IconMustBeSet);
        AssertHasError(result, ErrorCodes.UseDeprecatedIconUrl);
    }

    [Fact]
    public async Task Validate_Icon_InvalidFileExtension()
    {
        var result = await ValidateAsync("Release_Icon_WrongExtension.1.0.0.nupkg", NuGetPackageValidationRules.IconMustBeSet);
        AssertHasError(result, ErrorCodes.IconFileInvalidExtension);
    }

    [Fact]
    public async Task Validate_Icon_HasIcon()
    {
        var result = await ValidateAsync("Release_Icon.1.0.0.nupkg", NuGetPackageValidationRules.IconMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Icon_HasIcon_Backslash()
    {
        var result = await ValidateAsync("Release_Icon_Backslash.1.0.0.nupkg", NuGetPackageValidationRules.IconMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Icon_HasIconAndIconUrl()
    {
        var result = await ValidateAsync("Release_Icon_IconUrl.1.0.0.nupkg", NuGetPackageValidationRules.IconMustBeSet);
        AssertNoErrors(result);
    }

    /// <summary>Builds a package declaring <paramref name="iconPath"/> as its icon, with <paramref name="iconContent"/> as
    /// the content of that file, and validates it with the icon rule.</summary>
    private static async Task<NuGetPackageValidationResult> ValidateIconAsync(string iconPath, byte[] iconContent)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var packagePath = temporaryDirectory / "package.nupkg";

        await using (var stream = File.Create(packagePath))
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            await using (var nuspec = archive.CreateEntry("Sample.nuspec").Open())
            {
                await using var writer = new StreamWriter(nuspec);
                await writer.WriteAsync($"""
                    <?xml version="1.0" encoding="utf-8"?>
                    <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
                      <metadata>
                        <id>Sample</id>
                        <version>1.0.0</version>
                        <authors>Sample author</authors>
                        <description>Sample description</description>
                        <icon>{iconPath}</icon>
                      </metadata>
                    </package>
                    """);
            }

            await using var iconEntry = archive.CreateEntry(iconPath).Open();
            await iconEntry.WriteAsync(iconContent);
        }

        return await ValidateAsync(packagePath, excludedRuleIds: null, NuGetPackageValidationRules.IconMustBeSet);
    }

    [Theory]
    // The extension is compared without case sensitivity
    [InlineData("images/icon.png")]
    [InlineData("images/icon.PNG")]
    public async Task Validate_Icon_Png(string iconPath)
    {
        var result = await ValidateIconAsync(iconPath, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        AssertNoErrors(result);
    }

    [Theory]
    // JFIF
    [InlineData("images/icon.jpg", (byte)0xE0)]
    // Exif
    [InlineData("images/icon.jpg", (byte)0xE1)]
    // Raw JPEG stream starting with a quantization table
    [InlineData("images/icon.jpg", (byte)0xDB)]
    [InlineData("images/icon.JPEG", (byte)0xE1)]
    public async Task Validate_Icon_Jpeg(string iconPath, byte marker)
    {
        var result = await ValidateIconAsync(iconPath, [0xFF, 0xD8, 0xFF, marker, 0x00, 0x10]);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Icon_ContentDoesNotMatchTheExtension()
    {
        var result = await ValidateIconAsync("images/icon.jpg", [0x89, 0x50, 0x4E, 0x47]);
        AssertHasError(result, ErrorCodes.IconFileInvalidExtension);
    }

    [Fact]
    public async Task Validate_Icon_UnsupportedFormat()
    {
        var result = await ValidateIconAsync("images/icon.gif", [0x47, 0x49, 0x46, 0x38]);
        AssertHasError(result, ErrorCodes.IconFileFormatNotSupported);
    }

    [Fact]
    public async Task Validate_ProjectUrl_ProjectUrlSetWithoutRepository()
    {
        var result = await ValidateMetadataAsync("""    <projectUrl>https://www.example.com/</projectUrl>""", NuGetPackageValidationRules.ProjectUrlMustBeSet);
        Assert.DoesNotContain(result.Errors, item => item.ErrorCode == ErrorCodes.ProjectUrlNotSet);
    }

    [Fact]
    public async Task Validate_ProjectUrl_RepositorySetWithoutProjectUrl()
    {
        var result = await ValidateMetadataAsync("""    <repository type="git" url="https://www.example.com/" />""", NuGetPackageValidationRules.ProjectUrlMustBeSet);
        AssertHasError(result, ErrorCodes.ProjectUrlNotSet);
    }

    [Fact]
    public async Task Validate_ProjectUrl_NotSet()
    {
        var result = await ValidateMetadataAsync("", NuGetPackageValidationRules.ProjectUrlMustBeSet);
        AssertHasError(result, ErrorCodes.ProjectUrlNotSet);
    }

    [Fact]
    public async Task Validate_ProjectUrl_NotAnHttpUrl()
    {
        var result = await ValidateMetadataAsync("""    <projectUrl>ftp://www.example.com/</projectUrl>""", NuGetPackageValidationRules.ProjectUrlMustBeSet);
        AssertHasError(result, ErrorCodes.ProjectUrlNotAccessible);
        Assert.DoesNotContain(result.Errors, item => item.ErrorCode == ErrorCodes.ProjectUrlNotSet);
    }

    [Fact]
    public async Task Validate_ProjectUrl_UriThrows()
    {
        // Uri.TryCreate throws an IndexOutOfRangeException for this value
        var result = await ValidateMetadataAsync("    <projectUrl>//\u202E</projectUrl>", NuGetPackageValidationRules.ProjectUrlMustBeSet);
        Assert.Equal(ErrorCodes.ProjectUrlNotAccessible, Assert.Single(result.Errors).ErrorCode);
    }

    [Fact]
    public async Task Validate_Readme_NoReadme()
    {
        var result = await ValidateAsync("Release.1.0.0.nupkg", NuGetPackageValidationRules.ReadmeMustBeSet);
        AssertHasError(result, ErrorCodes.ReadmeNotSet);
    }

    [Fact]
    public async Task Validate_Readme_HasReadme()
    {
        var result = await ValidateAsync("Release_Readme.1.0.0.nupkg", NuGetPackageValidationRules.ReadmeMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_License_LicenseNotSet()
    {
        var result = await ValidateAsync("Release.1.0.0.nupkg", NuGetPackageValidationRules.LicenseMustBeSet);
        AssertHasError(result, ErrorCodes.LicenseNotSet);
    }

    [Fact]
    public async Task Validate_License_LicenseUrl()
    {
        var result = await ValidateAsync("Release_LicenseUrl.1.0.0.nupkg", NuGetPackageValidationRules.LicenseMustBeSet);
        AssertHasError(result, ErrorCodes.UseDeprecatedLicenseUrl);
    }

    [Fact]
    public async Task Validate_License_LicenseExpression()
    {
        var result = await ValidateAsync("Release_LicenseExpression.1.0.0.nupkg", NuGetPackageValidationRules.LicenseMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_License_LicenseFile()
    {
        var result = await ValidateAsync("Release_License.1.0.0.nupkg", NuGetPackageValidationRules.LicenseMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Author_DefaultAuthor()
    {
        var result = await ValidateAsync("Release_DefaultAuthor.1.0.0.nupkg", NuGetPackageValidationRules.AuthorMustBeSet);
        AssertHasError(result, ErrorCodes.DefaultAuthorSet);
    }

    [Fact]
    public async Task Validate_Author_AuthorSet()
    {
        var result = await ValidateAsync("Release_Author.1.0.0.nupkg", NuGetPackageValidationRules.AuthorMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Repository_NotSet()
    {
        // NuspecReader.GetRepositoryMetadata returns an empty instance rather than null when the element is missing,
        // so the individual fields are reported instead of ErrorCodes.RepositoryNotSet
        var result = await ValidateAsync("Release.1.0.0.nupkg", NuGetPackageValidationRules.RepositoryMustBeSet);
        AssertHasError(result, ErrorCodes.RepositoryTypeNotSet);
        AssertHasError(result, ErrorCodes.RepositoryUrlNotSet);
        AssertHasError(result, ErrorCodes.RepositoryCommitNotSet);
    }

    [Fact]
    public async Task Validate_Repository_TypeOnly()
    {
        var result = await ValidateAsync("Release_RepositoryType.1.0.0.nupkg", NuGetPackageValidationRules.RepositoryMustBeSet);
        AssertHasError(result, ErrorCodes.RepositoryUrlNotSet);
        AssertHasError(result, ErrorCodes.RepositoryCommitNotSet);
    }

    [Fact]
    public async Task Validate_Repository_TypeUrlAndCommit()
    {
        var result = await ValidateAsync("Release_RepositoryType_RepositoryUrl_RepositoryCommit.1.0.0.nupkg", NuGetPackageValidationRules.RepositoryMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_RepositoryBranch_NotSet()
    {
        var result = await ValidateAsync("Release_RepositoryType_RepositoryUrl_RepositoryCommit.1.0.0.nupkg", NuGetPackageValidationRules.RepositoryBranchMustBeSet);
        AssertHasError(result, ErrorCodes.RepositoryBranchNotSet);
    }

    [Fact]
    public async Task Validate_RepositoryBranch_Set()
    {
        var result = await ValidateAsync("Release_RepositoryType_RepositoryUrl_RepositoryCommit_RepositoryBranch.1.0.0.nupkg", NuGetPackageValidationRules.RepositoryBranchMustBeSet);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Tags_NotSet()
    {
        var result = await ValidateAsync("Release.1.0.0.nupkg", NuGetPackageValidationRules.TagsMustBeSet);
        AssertHasError(result, ErrorCodes.TagsNotSet);
    }

    [Fact]
    public async Task Validate_Deterministic_NonDeterministic()
    {
        var result = await ValidateAsync("Release_NonDeterministic_Pdb.1.0.0.nupkg", NuGetPackageValidationRules.Symbols);
        AssertHasError(result, ErrorCodes.NonDeterministic);
    }

    [Fact]
    public async Task Validate_Deterministic_Embedded()
    {
        var result = await ValidateAsync("Release_Deterministic_Embedded.1.0.0.nupkg", NuGetPackageValidationRules.Symbols);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Deterministic_Embedded_NoSources()
    {
        var result = await ValidateAsync("Release_Deterministic_Embedded_SourceNotEmbedded.1.0.0.nupkg", NuGetPackageValidationRules.Symbols);
        AssertHasError(result, ErrorCodes.SourceFileNotAccessible);
    }

    [Fact]
    public async Task Validate_Deterministic_Pdb()
    {
        var result = await ValidateAsync("Release_Deterministic_Pdb.1.0.0.nupkg", [119], NuGetPackageValidationRules.Symbols);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Deterministic_Snupkg()
    {
        var result = await ValidateAsync("Release_Deterministic_Snupkg.1.0.0.nupkg", NuGetPackageValidationRules.Symbols);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_Deterministic_Embedded_SourceLink()
    {
        var result = await ValidateAsync("meziantou.framework.win32.credentialmanager.1.4.2.nupkg", [119], NuGetPackageValidationRules.Symbols);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_CompilerFlags_NotPresent()
    {
        var result = await ValidateAsync("meziantou.framework.2.6.0.nupkg", NuGetPackageValidationRules.Symbols);
        AssertHasError(result, ErrorCodes.CompilerFlagsNotPresent);
    }

    [Fact]
    public async Task Validate_Symbols_FullPdb()
    {
        var result = await ValidateAsync("Release_Deterministic_Pdb_Full.1.0.0.nupkg", NuGetPackageValidationRules.Symbols);
        AssertHasError(result, ErrorCodes.FullPdb);
    }

    [Fact]
    public async Task Validate_XmlDocumentation_NotPresent()
    {
        var result = await ValidateAsync("Debug.1.0.0.nupkg", NuGetPackageValidationRules.XmlDocumentationMustBePresent);
        AssertHasError(result, ErrorCodes.XmlDocumentationNotFound);
    }

    [Fact]
    public async Task Validate_XmlDocumentation_NotPresent_Failure()
    {
        var result = await ValidateAsync("Release_NonDeterministic_Pdb.1.0.0.nupkg", NuGetPackageValidationRules.XmlDocumentationMustBePresent);
        AssertHasError(result, ErrorCodes.XmlDocumentationNotFound);
    }

    [Fact]
    public async Task Validate_XmlDocumentation_Present()
    {
        var result = await ValidateAsync("Release_XmlDocumentation.1.0.0.nupkg", NuGetPackageValidationRules.XmlDocumentationMustBePresent);
        AssertNoErrors(result);
    }

    [Theory]
    // Exact match
    [InlineData("/_/src/Foo.cs", "https://example.com/raw/src/Foo.cs")]
    // No match
    [InlineData("/_/src/Bar.cs", null)]
    public void SourceLink_ExactMatch(string file, string? expected)
    {
        var json = new SymbolsValidationRule.SourceLinkJson
        {
            Documents = new(StringComparer.Ordinal) { ["/_/src/Foo.cs"] = "https://example.com/raw/src/Foo.cs" },
        };

        Assert.Equal(expected, json.GetUrl(file));
    }

    [Theory]
    [InlineData("/_/src/Foo.cs", "https://example.com/raw/src/Foo.cs")]
    [InlineData("/_/src/sub/Foo.cs", "https://example.com/raw/src/sub/Foo.cs")]
    // Backslashes of the matched value are normalized
    [InlineData("/_/src/sub\\Foo.cs", "https://example.com/raw/src/sub/Foo.cs")]
    // The key is anchored: it must match the whole path, not a suffix of it
    [InlineData("/other/_/src/Foo.cs", null)]
    // The matched value cannot be empty of the prefix
    [InlineData("/_/", null)]
    public void SourceLink_Wildcard(string file, string? expected)
    {
        var json = new SymbolsValidationRule.SourceLinkJson
        {
            Documents = new(StringComparer.Ordinal) { ["/_/src/*"] = "https://example.com/raw/src/*" },
        };

        Assert.Equal(expected, json.GetUrl(file));
    }

    [Fact]
    public void SourceLink_OnlyTheFirstWildcardOfTheUrlIsReplaced()
    {
        var json = new SymbolsValidationRule.SourceLinkJson
        {
            Documents = new(StringComparer.Ordinal) { ["/_/*"] = "https://example.com/*?ref=*" },
        };

        Assert.Equal("https://example.com/Foo.cs?ref=*", json.GetUrl("/_/Foo.cs"));
    }

    [Fact]
    public void SourceLink_KeyWithSeveralWildcardsIsIgnored()
    {
        // The Source Link specification allows a single wildcard. Matching such a key with a regex built from
        // the key made the lookup vulnerable to catastrophic backtracking, and it ran without a timeout.
        var json = new SymbolsValidationRule.SourceLinkJson
        {
            Documents = new(StringComparer.Ordinal) { [new string('*', 8) + "Z"] = "https://example.com/*" },
        };

        Assert.Null(json.GetUrl(new string('a', 40)));
    }

    [Fact]
    public async Task Validate_PackageIdAvailableOnNuGetOrg_PackageExists()
    {
        var result = await ValidateAsync("meziantou.framework.2.6.0.nupkg", NuGetPackageValidationRules.PackageIdAvailableOnNuGetOrg);
        AssertHasError(result, ErrorCodes.PackageIdExistsOnNuGetOrg);
    }

    [Fact]
    public async Task Validate_PackageIdAvailableOnNuGetOrg_PackageDoesNotExist()
    {
        var result = await ValidateAsync("Release_Author.1.0.0.nupkg", NuGetPackageValidationRules.PackageIdAvailableOnNuGetOrg);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_CancellationIsNotReportedAsAValidationError()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // The package has a project url, so the rule performs an HTTP request that observes the token
        var path = FullPath.FromPath(typeof(NuGetPackageValidatorTests).Assembly.Location).Parent / "Packages" / "meziantou.framework.2.6.0.nupkg";
        var options = new NuGetPackageValidationOptions();
        options.Rules.Add(NuGetPackageValidationRules.ProjectUrlMustBeSet);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NuGetPackageValidator.ValidateAsync(path, options, cts.Token));
    }

    [Fact]
    public async Task Validate_PackageIdAvailableOnNuGetOrg_RequestTimeout()
    {
        using var httpClient = CreateTimingOutHttpClient();
        var result = await ValidateAsync("Release_Author.1.0.0.nupkg", httpClient, NuGetPackageValidationRules.PackageIdAvailableOnNuGetOrg);
        Assert.Equal([ErrorCodes.CannotCheckPackageIdExistsOnNuGetOrg], result.Errors.Select(item => item.ErrorCode));
    }

    [Fact]
    public async Task Validate_Symbols_SymbolServerTimeout()
    {
        // The assembly has no symbols in the package, so the rule queries the symbol servers
        using var httpClient = CreateTimingOutHttpClient();
        var result = await ValidateAsync("Release.1.0.0.nupkg", httpClient, NuGetPackageValidationRules.Symbols);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCodes.SymbolsNotFound, error.ErrorCode);
        Assert.Contains("https://msdl.microsoft.com/download/symbols/samplelib.pdb/", error.Message, StringComparison.Ordinal);
        Assert.Contains("https://symbols.nuget.org/download/symbols/samplelib.pdb/", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_Symbols_SymbolServerNotReachable()
    {
        var requests = new List<Uri>();
        using var httpClient = CreateHttpClient((request, _) =>
        {
            lock (requests)
            {
                requests.Add(request.RequestUri!);
            }

            throw new HttpRequestException("Connection refused");
        });

        var result = await ValidateAsync("Release.1.0.0.nupkg", httpClient, NuGetPackageValidationRules.Symbols);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCodes.SymbolsNotFound, error.ErrorCode);
        Assert.Contains("Connection refused", error.Message, StringComparison.Ordinal);

        // Each server is queried once: a server that cannot be reached is not asked again with another checksum
        Assert.Equal(["msdl.microsoft.com", "symbols.nuget.org"], requests.Select(uri => uri.Host));
    }

    [Fact]
    public async Task Validate_Symbols_NextSymbolServerIsQueriedWhenOneFails()
    {
        // Copy the package without its symbol package, and serve the pdb from the second symbol server only
        var packagesDirectory = FullPath.FromPath(typeof(NuGetPackageValidatorTests).Assembly.Location).Parent / "Packages";
        using var temporaryDirectory = TemporaryDirectory.Create();
        var packagePath = temporaryDirectory / "package.nupkg";
        File.Copy(packagesDirectory / "Release_Deterministic_Snupkg.1.0.0.nupkg", packagePath);

        byte[] pdb;
        await using (var symbolPackage = await ZipFile.OpenReadAsync(packagesDirectory / "Release_Deterministic_Snupkg.1.0.0.snupkg", XunitCancellationToken))
        {
            await using var entry = await symbolPackage.GetEntry("lib/net6.0/samplelib.pdb")!.OpenAsync(XunitCancellationToken);
            using var buffer = new MemoryStream();
            await entry.CopyToAsync(buffer, XunitCancellationToken);
            pdb = buffer.ToArray();
        }

        using var httpClient = CreateHttpClient((request, _) =>
        {
            if (request.RequestUri!.Host is "msdl.microsoft.com")
                throw new HttpRequestException("Connection refused");

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(pdb) });
        });

        var result = await ValidateAsync(packagePath, excludedRuleIds: null, httpClient, NuGetPackageValidationRules.Symbols);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_CancellationIsNotReportedAsAValidationError_PackageIdRequestInProgress()
    {
        await AssertCancellationDuringHttpRequestIsNotReported(PackagesDirectory / "Release_Author.1.0.0.nupkg", NuGetPackageValidationRules.PackageIdAvailableOnNuGetOrg);
    }

    [Fact]
    public async Task Validate_CancellationIsNotReportedAsAValidationError_SymbolServerRequestInProgress()
    {
        await AssertCancellationDuringHttpRequestIsNotReported(PackagesDirectory / "Release.1.0.0.nupkg", NuGetPackageValidationRules.Symbols);
    }

    private static async Task AssertCancellationDuringHttpRequestIsNotReported(FullPath packagePath, NuGetPackageValidationRule rule)
    {
        // Cancel the validation once the rule is waiting for the response
        using var cts = new CancellationTokenSource();
        using var httpClient = CreateHttpClient(async (_, cancellationToken) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("The request must be canceled");
        });

        var options = new NuGetPackageValidationOptions { HttpClient = httpClient };
        options.Rules.Add(rule);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NuGetPackageValidator.ValidateAsync(packagePath, options, cts.Token));
    }

    [Fact]
    public async Task Validate_ErrorsKeepTheOrderTheyAreReportedIn()
    {
        // The package sets the repository type but neither the url nor the commit
        var result = await ValidateAsync("Release_RepositoryType.1.0.0.nupkg", NuGetPackageValidationRules.RepositoryMustBeSet);
        Assert.Equal([ErrorCodes.RepositoryUrlNotSet, ErrorCodes.RepositoryCommitNotSet], result.Errors.Select(item => item.ErrorCode));
    }

    [Fact]
    public void SymbolChecksumHeaders_NoChecksum()
    {
        // The symbol server must still be queried, the URL does not depend on the checksum
        var headers = SymbolsValidationRule.GetSymbolChecksumHeaders([]);
        Assert.Equal([null], headers);
    }

    [Fact]
    public void SymbolChecksumHeaders_SingleChecksum()
    {
        var headers = SymbolsValidationRule.GetSymbolChecksumHeaders([("SHA256", ImmutableArray.Create<byte>(0x01, 0xAB))]);
        Assert.Equal(["SHA256:01AB"], headers);
    }

    [Fact]
    public void SymbolChecksumHeaders_SeveralChecksums()
    {
        var headers = SymbolsValidationRule.GetSymbolChecksumHeaders(
        [
            ("SHA256", ImmutableArray.Create<byte>(0x01, 0xAB)),
            ("SHA1", ImmutableArray.Create<byte>(0xFF)),
        ]);

        Assert.Equal(["SHA256:01AB", "SHA1:FF"], headers);
    }

    [Fact]
    public void SymbolChecksumHeaders_InvalidAlgorithmName()
    {
        // The name comes from the assembly: it must not be able to add a line to the request
        Assert.Equal(["SHA256:01"], SymbolsValidationRule.GetSymbolChecksumHeaders([("a\r\nb", [0x02]), ("SHA256", [0x01])]));
        Assert.Equal([null], SymbolsValidationRule.GetSymbolChecksumHeaders([("a\0", [0x02])]));
    }

    [Fact]
    public async Task Validate_WithSymbolsServer()
    {
        // Downloading symbols can be flaky on CI, but the last attempt must report its failure
        const int MaxAttempts = 10;
        for (var i = 1; ; i++)
        {
            try
            {
                var path = await DownloadPackageAsync("Newtonsoft.Json", "13.0.2");
                var result = await ValidateAsync(path, excludedRuleIds: [ErrorCodes.FileHashIsNotValid], rules: [NuGetPackageValidationRules.Symbols]);
                AssertNoErrors(result);
                return;
            }
            catch when (i < MaxAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), XunitCancellationToken);
            }
        }
    }

    /// <summary>Validates a package written to the disk, with an optional symbol package next to it.</summary>
    private static async Task<NuGetPackageValidationResult> ValidateContentAsync(byte[] package, HttpClient? httpClient, byte[]? symbolPackage, params NuGetPackageValidationRule[] rules)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var packagePath = temporaryDirectory / "package.nupkg";
        await File.WriteAllBytesAsync(packagePath, package, XunitCancellationToken);
        if (symbolPackage is not null)
        {
            await File.WriteAllBytesAsync(temporaryDirectory / "package.snupkg", symbolPackage, XunitCancellationToken);
        }

        return await ValidateAsync(packagePath, excludedRuleIds: null, httpClient, rules);
    }

    private static Task<NuGetPackageValidationResult> ValidateContentAsync(byte[] package, params NuGetPackageValidationRule[] rules)
    {
        return ValidateContentAsync(package, httpClient: null, symbolPackage: null, rules);
    }

    private static HttpClient CreateHttpClient(ConcurrentQueue<Uri> requests, Func<Uri, string?> getContent)
    {
        return CreateHttpClient((request, _) =>
        {
            requests.Enqueue(request.RequestUri!);
            return Task.FromResult(getContent(request.RequestUri!) is { } content
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        });
    }

    [Fact]
    public async Task Validate_PackageWithoutNuspec()
    {
        var result = await ValidateContentAsync(TestAssembly.CreateArchive([("readme.md", "content"u8.ToArray())]), [.. NuGetPackageValidationRules.Default]);
        Assert.Equal(ErrorCodes.InvalidPackage, Assert.Single(result.Errors).ErrorCode);
    }

    [Theory]
    [InlineData("This is not XML")]
    [InlineData("<package>")]
    [InlineData("<package />")]
    // The id is missing
    [InlineData("<package><metadata><version>1.0.0</version></metadata></package>")]
    // The version is not valid
    [InlineData("<package><metadata><id>Sample</id><version>abc</version></metadata></package>")]
    public async Task Validate_InvalidNuspec(string nuspec)
    {
        var result = await ValidateContentAsync(TestAssembly.CreateArchive([("Sample.nuspec", Encoding.UTF8.GetBytes(nuspec))]), [.. NuGetPackageValidationRules.Default]);
        Assert.Equal(ErrorCodes.InvalidPackage, Assert.Single(result.Errors).ErrorCode);
    }

    [Fact]
    public async Task Validate_FileThatIsNotAnAssembly()
    {
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", "This is not a PE file"u8.ToArray()));
        var result = await ValidateContentAsync(package, NuGetPackageValidationRules.Symbols, NuGetPackageValidationRules.AssembliesMustBeOptimized, NuGetPackageValidationRules.XmlDocumentationMustBePresent);
        AssertNoErrors(result);
    }

    [Fact]
    public async Task Validate_CorruptedEntryIsReportedOnceAndTheOtherRulesRun()
    {
        var content = "0123456789 0123456789"u8.ToArray();
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", content));

        // Replace the compression method of the entry in the central directory with a method that does not exist
        var centralDirectoryName = package.AsSpan().LastIndexOf("lib/net8.0/a.dll"u8);
        package[centralDirectoryName - 46 + 10] = 99;

        var result = await ValidateContentAsync(package, NuGetPackageValidationRules.Symbols, NuGetPackageValidationRules.AssembliesMustBeOptimized, NuGetPackageValidationRules.TagsMustBeSet);
        Assert.Equal([ErrorCodes.InvalidPackage, ErrorCodes.TagsNotSet], result.Errors.Select(item => item.ErrorCode).Order());
        Assert.Contains("lib/net8.0/a.dll", result.Errors.Single(item => item.ErrorCode == ErrorCodes.InvalidPackage).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(100)]
    [InlineData(600)]
    public async Task Validate_Symbols_TruncatedAssemblyIsReported(int length)
    {
        // The other assemblies are still checked
        var (assembly, _) = new TestAssembly().Build();
        var (assemblyWithoutCompilerFlags, _) = new TestAssembly { CompilerVersion = null }.Build();
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly[..length]), ("lib/net8.0/b.dll", assemblyWithoutCompilerFlags));
        var result = await ValidateContentAsync(package, NuGetPackageValidationRules.Symbols);
        Assert.Equal([(ErrorCodes.InvalidPackage, "lib/net8.0/a.dll"), (ErrorCodes.CompilerFlagsNotPresent, "lib/net8.0/b.dll")], result.Errors.Select(item => (item.ErrorCode, item.FileName)));
    }

    [Fact]
    public async Task Validate_Icon_TheEndOfALargeFileIsNotRead()
    {
        const int IconSize = 8 * 1024 * 1024;
        var icon = new byte[IconSize];
        ((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]).CopyTo(icon);
        using var compressedIcon = new MemoryStream();
        using (var deflateStream = new DeflateStream(compressedIcon, CompressionLevel.Fastest, leaveOpen: true))
        {
            deflateStream.Write(icon);
            deflateStream.Flush();

            // A block whose type does not exist: reading the icon until its end fails
            compressedIcon.WriteByte(0b111);
        }

        // Write the compressed bytes, then set the compression method (Deflate) and the size of the file in the two headers of the entry
        var package = TestAssembly.CreatePackage("    <icon>icon.png</icon>", ("icon.png", compressedIcon.ToArray()));
        var centralHeader = package.AsSpan(package.AsSpan().LastIndexOf("icon.png"u8) - 46);
        var localHeader = package.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(centralHeader[42..]));
        BinaryPrimitives.WriteInt16LittleEndian(centralHeader[10..], 8);
        BinaryPrimitives.WriteInt32LittleEndian(centralHeader[24..], IconSize);
        BinaryPrimitives.WriteInt16LittleEndian(localHeader[8..], 8);
        BinaryPrimitives.WriteInt32LittleEndian(localHeader[22..], IconSize);
        using (var archive = new ZipArchive(new MemoryStream(package)))
        {
            using var entry = archive.GetEntry("icon.png")!.Open();
            Assert.Throws<InvalidDataException>(() => entry.CopyTo(Stream.Null));
        }

        var result = await ValidateContentAsync(package, NuGetPackageValidationRules.IconMustBeSet);
        Assert.Equal([ErrorCodes.IconFileTooLarge], result.Errors.Select(item => item.ErrorCode));
    }

    [Theory]
    [InlineData("html")]
    [InlineData("empty")]
    [InlineData("windows-pdb")]
    [InlineData("assembly")]
    [InlineData("corrupted-gzip")]
    public async Task Validate_Symbols_SymbolServerResponseIsNotAPortablePdb(string response)
    {
        var (assembly, pdb) = new TestAssembly { EmbedPdb = false }.Build();
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly));

        // The next server is queried
        using (var httpClient = CreateHttpClient((request, _) => Task.FromResult(CreateResponse(request.RequestUri!.Host is "msdl.microsoft.com" ? response : "pdb"))))
        {
            AssertNoErrors(await ValidateContentAsync(package, httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols));
        }

        using (var httpClient = CreateHttpClient((_, _) => Task.FromResult(CreateResponse(response))))
        {
            var error = Assert.Single((await ValidateContentAsync(package, httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols)).Errors);
            Assert.Equal(ErrorCodes.SymbolsNotFound, error.ErrorCode);
            Assert.Contains("https://msdl.microsoft.com/download/symbols/a.pdb/", error.Message, StringComparison.Ordinal);
            Assert.Contains("https://symbols.nuget.org/download/symbols/a.pdb/", error.Message, StringComparison.Ordinal);
        }

        HttpResponseMessage CreateResponse(string kind)
        {
            HttpContent content = kind switch
            {
                "html" => new StringContent("<html>Sign in</html>"),
                "empty" => new ByteArrayContent([]),
                "windows-pdb" => new ByteArrayContent("Microsoft C/C++ MSF 7.00\r\n\u001ADS\0\0\0"u8.ToArray()),
                "assembly" => new ByteArrayContent(assembly),
                // HttpClient decompresses the responses, and throws an InvalidDataException
                "corrupted-gzip" => new StreamContent(new GZipStream(new MemoryStream([0x1F, 0x8B, 0x08, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]), CompressionMode.Decompress)),
                "pdb" => new ByteArrayContent(pdb),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Validate_Symbols_WindowsPdbNextToAPortableCodeViewEntry(bool isInSymbolPackage)
    {
        var (assembly, _) = new TestAssembly { EmbedPdb = false }.Build();
        var windowsPdb = "Microsoft C/C++ MSF 7.00\r\n\u001ADS\0\0\0"u8.ToArray();
        var result = isInSymbolPackage
            ? await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), httpClient: null, TestAssembly.CreatePackage("", ("lib/net8.0/a.pdb", windowsPdb)), NuGetPackageValidationRules.Symbols)
            : await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly), ("lib/net8.0/a.pdb", windowsPdb)), NuGetPackageValidationRules.Symbols);

        Assert.Equal(ErrorCodes.FullPdb, Assert.Single(result.Errors).ErrorCode);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{ "documents": { "/_/*": 1 } }""")]
    public async Task Validate_Symbols_InvalidSourceLink(string sourceLink)
    {
        var (assembly, _) = new TestAssembly { SourceLink = sourceLink, Documents = [TestAssembly.Document.Create("/_/a.cs", "a")] }.Build();
        var result = await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), NuGetPackageValidationRules.Symbols);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCodes.SourceFileNotAccessible, error.ErrorCode);
        Assert.Contains("the Source Link data is not valid", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    // C# Release: IgnoreSymbolStoreSequencePoints
    [InlineData("0100020000000000", false)]
    // F# Release: Default | IgnoreSymbolStoreSequencePoints
    [InlineData("0100030000000000", false)]
    // C# Debug: Default | IgnoreSymbolStoreSequencePoints | EnableEditAndContinue | DisableOptimizations
    [InlineData("0100070100000000", true)]
    // F# Debug: Default | IgnoreSymbolStoreSequencePoints | DisableOptimizations
    [InlineData("0100030100000000", true)]
    // DebuggableAttribute(bool isJITTrackingEnabled, bool isJITOptimizerDisabled)
    [InlineData("010000000000", false)]
    [InlineData("010001000000", false)]
    [InlineData("010000010000", true)]
    [InlineData("010001010000", true)]
    public async Task Validate_AssembliesMustBeOptimized_DebuggableAttribute(string attributeValue, bool expectedError)
    {
        var (assembly, _) = new TestAssembly { DebuggableAttribute = Convert.FromHexString(attributeValue) }.Build();
        var result = await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), NuGetPackageValidationRules.AssembliesMustBeOptimized);
        Assert.Equal(expectedError ? [ErrorCodes.AssemblyIsNotOptimized] : [], result.Errors.Select(item => item.ErrorCode));
    }

    [Fact]
    public void SourceLink_TheMostSpecificKeyWins()
    {
        (string Key, string Url)[] documents =
        [
            ("/_/*", "https://h/repo/*"),
            ("/_/libs/sub/*", "https://h/sub/*"),
            ("/_/libs/sub/generated.cs", "https://h/generated"),
            ("/_/exact", "https://h/exact"),
            ("/_/exact*", "https://h/prefix/*"),
        ];

        foreach (var orderedDocuments in new[] { documents, [.. documents.Reverse()] })
        {
            var json = new SymbolsValidationRule.SourceLinkJson { Documents = new(StringComparer.Ordinal) };
            foreach (var (key, url) in orderedDocuments)
            {
                json.Documents.Add(key, url);
            }

            Assert.Equal("https://h/repo/a.cs", json.GetUrl("/_/a.cs"));
            Assert.Equal("https://h/sub/b.cs", json.GetUrl("/_/libs/sub/b.cs"));
            Assert.Equal("https://h/generated", json.GetUrl("/_/libs/sub/generated.cs"));
            Assert.Equal("https://h/exact", json.GetUrl("/_/exact"));
        }
    }

    [Theory]
    [InlineData("/_/a b#c%.cs", "https://h/repo/a%20b%23c%25.cs")]
    [InlineData("/_/a?b\\c&d.cs", "https://h/repo/a%3Fb/c%26d.cs")]
    [InlineData("/_/Folder/A.cs", "https://h/repo/Folder/A.cs")]
    public void SourceLink_ThePathIsEscaped(string file, string expected)
    {
        var json = new SymbolsValidationRule.SourceLinkJson { Documents = new(StringComparer.Ordinal) { ["/_/*"] = "https://h/repo/*" } };
        Assert.Equal(expected, json.GetUrl(file));
    }

    [Theory]
    [InlineData("c:\\SRC\\Sub\\A.cs", "https://h/repo/Sub/A.cs")]
    [InlineData("C:\\src\\GENERATED.cs", "https://h/generated")]
    public void SourceLink_ThePathIsComparedWithoutCaseSensitivity(string file, string expected)
    {
        var json = new SymbolsValidationRule.SourceLinkJson
        {
            Documents = new(StringComparer.Ordinal) { ["C:\\src\\*"] = "https://h/repo/*", ["C:\\src\\Generated.cs"] = "https://h/generated" },
        };

        Assert.Equal(expected, json.GetUrl(file));
    }

    [Fact]
    public void SourceLink_Parse()
    {
        // The file can have a byte order mark, a trailing comma, unknown properties and null values
        var json = SymbolsValidationRule.SourceLinkJson.Parse([.. Encoding.UTF8.Preamble, .. """{ "other": 1, "documents": { "/_/a/*": null, "/_/*": "https://h/*", } }"""u8]);
        Assert.NotNull(json);
        Assert.Equal("https://h/a/b.cs", json.GetUrl("/_/a/b.cs"));
    }

    [Fact]
    public async Task Validate_PackageIdAvailableOnNuGetOrg_PackageWithOnlySemVer2Versions()
    {
        // All the versions of this package are SemVer 2.0.0 versions, so it is not in all the indexes of nuget.org
        var package = TestAssembly.CreateArchive([("Sample.nuspec", "<package><metadata><id>Microsoft.NET.Workloads.11.0.100-preview.6</id><version>1.0.0</version></metadata></package>"u8.ToArray())]);
        var result = await ValidateContentAsync(package, NuGetPackageValidationRules.PackageIdAvailableOnNuGetOrg);
        AssertHasError(result, ErrorCodes.PackageIdExistsOnNuGetOrg);
    }

    [Fact]
    public async Task Validate_Symbols_EachSourceFileIsDownloadedOnce()
    {
        const string SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""";
        var shared = Enumerable.Range(0, 20).Select(i => TestAssembly.Document.Create($"/_/shared{i}.cs", $"shared{i}")).ToArray();
        var (first, _) = new TestAssembly { SourceLink = SourceLink, Documents = [.. shared, TestAssembly.Document.Create("/_/first.cs", "first")] }.Build();
        var (second, _) = new TestAssembly { SourceLink = SourceLink, Documents = [TestAssembly.Document.Create("/_/second.cs", "second"), .. shared] }.Build();
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", first), ("lib/net9.0/a.dll", second), ("analyzers/dotnet/cs/a.dll", second));

        var requests = new ConcurrentQueue<Uri>();
        using var httpClient = CreateHttpClient(requests, uri => Path.GetFileNameWithoutExtension(uri.AbsolutePath));
        var result = await ValidateContentAsync(package, httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols);

        AssertNoErrors(result);
        Assert.HasCount(22, requests);
        Assert.HasCount(22, requests.Distinct());
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    // The connection fails
    [InlineData(null)]
    public async Task Validate_Symbols_SourceFileIsDownloadedAgainAfterATransientError(HttpStatusCode? statusCode)
    {
        var (assembly, _) = new TestAssembly { SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""", Documents = [TestAssembly.Document.Create("/_/a.cs", "a")] }.Build();
        var requestCount = 0;
        using var httpClient = CreateHttpClient((_, _) =>
        {
            if (Interlocked.Increment(ref requestCount) == 4)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("a") });

            return statusCode is { } value
                ? Task.FromResult(new HttpResponseMessage(value))
                : throw new HttpRequestException("Connection refused");
        });

        var result = await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols);
        AssertNoErrors(result);
        Assert.Equal(4, requestCount);
    }

    [Theory]
    [InlineData(null, new[] { "/a.cs", "/b.cs", "/d.cs", "/e.cs", "/f.cs" })]
    [InlineData(0, new string[0])]
    [InlineData(1, new[] { "/a.cs", "/d.cs" })]
    [InlineData(2, new[] { "/a.cs", "/b.cs", "/d.cs", "/e.cs" })]
    [InlineData(10, new[] { "/a.cs", "/b.cs", "/d.cs", "/e.cs", "/f.cs" })]
    public async Task Validate_Symbols_MaxSourceFilesPerAssembly(int? maxSourceFilesPerAssembly, string[] missingFiles)
    {
        const string SourceLink = """{ "documents": { "/_/invalid/*": "not-a-uri/*", "/_/*": "https://h/*" } }""";
        var (first, _) = new TestAssembly
        {
            SourceLink = SourceLink,
            Documents =
            [
                TestAssembly.Document.Create("C:/src/not-mapped.cs", "a"),
                TestAssembly.Document.Create("/_/a.cs", "a"),
                TestAssembly.Document.Create("/_/b.cs", "b"),
                TestAssembly.Document.Create("/_/invalid/c.cs", "c"),
            ],
        }.Build();
        var (second, _) = new TestAssembly { SourceLink = SourceLink, Documents = [TestAssembly.Document.Create("/_/d.cs", "d"), TestAssembly.Document.Create("/_/e.cs", "e"), TestAssembly.Document.Create("/_/f.cs", "f")] }.Build();

        using var temporaryDirectory = TemporaryDirectory.Create();
        var packagePath = temporaryDirectory / "package.nupkg";
        await File.WriteAllBytesAsync(packagePath, TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", first), ("lib/net9.0/a.dll", second)), XunitCancellationToken);

        var requests = new ConcurrentQueue<Uri>();
        using var httpClient = CreateHttpClient(requests, _ => null);
        var options = new NuGetPackageValidationOptions { HttpClient = httpClient, MaxSourceFilesPerAssembly = maxSourceFilesPerAssembly };
        options.Rules.Add(NuGetPackageValidationRules.Symbols);
        var result = await NuGetPackageValidator.ValidateAsync(packagePath, options, XunitCancellationToken);

        // The checks that do not need the network still apply to all the files
        Assert.Equal(missingFiles, requests.Select(uri => uri.AbsolutePath).Order(StringComparer.Ordinal));
        Assert.HasCount(missingFiles.Length, result.Errors.Where(error => error.Message.Contains("(HTTP status code = 404)", StringComparison.Ordinal)));
        Assert.Single(result.Errors, error => error.Message.Contains("is not a valid uri", StringComparison.Ordinal));
        Assert.Single(result.Errors, error => error.ErrorCode == ErrorCodes.NonDeterministic);
        Assert.Single(result.Errors, error => error.ErrorCode == ErrorCodes.SourceFileNotAccessible);
    }

    [Fact]
    public void MaxSourceFilesPerAssembly_NegativeValue()
    {
        var options = new NuGetPackageValidationOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxSourceFilesPerAssembly = -1);
        Assert.Null(options.MaxSourceFilesPerAssembly);
    }

    [Fact]
    public async Task Validate_Symbols_MissingSourceFileIsNotDownloadedAgain()
    {
        var (assembly, _) = new TestAssembly { SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""", Documents = [TestAssembly.Document.Create("/_/a.cs", "a")] }.Build();
        var requests = new ConcurrentQueue<Uri>();
        using var httpClient = CreateHttpClient(requests, _ => null);
        var result = await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols);
        Assert.Equal(ErrorCodes.UrlIsNotAccessible, Assert.Single(result.Errors).ErrorCode);
        Assert.Single(requests);
    }

    [Fact]
    public async Task Validate_Symbols_UnavailableServerIsNotRetriedForEachSourceFile()
    {
        // The assemblies are validated one after the other, so the server is known to be unavailable when the second one is validated
        const string SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""";
        var (first, _) = new TestAssembly { SourceLink = SourceLink, Documents = [TestAssembly.Document.Create("/_/first.cs", "a")] }.Build();
        var (second, _) = new TestAssembly { SourceLink = SourceLink, Documents = [.. Enumerable.Range(0, 20).Select(i => TestAssembly.Document.Create($"/_/{i}.cs", "a"))] }.Build();
        var requests = new ConcurrentQueue<Uri>();
        using var httpClient = CreateHttpClient((request, _) =>
        {
            requests.Enqueue(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });

        var result = await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", first), ("lib/net9.0/a.dll", second)), httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols);
        Assert.HasCount(21, result.Errors);
        Assert.All(result.Errors, error => Assert.Contains("(HTTP status code = 503)", error.Message, StringComparison.Ordinal));
        Assert.HasCount(4 + 20, requests);
    }

    [Fact]
    public async Task Validate_Symbols_SourceFilesAreDownloadedConcurrently()
    {
        const int DocumentCount = 30;
        var documents = Enumerable.Range(0, DocumentCount).Select(i => TestAssembly.Document.Create($"/_/{i}.cs", "content")).ToArray();
        var (assembly, _) = new TestAssembly { SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""", Documents = documents }.Build();

        var concurrentRequests = 0;
        var maxConcurrentRequests = 0;
        var twoRequests = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new Lock();
        using var httpClient = CreateHttpClient(async (request, cancellationToken) =>
        {
            lock (gate)
            {
                concurrentRequests++;
                maxConcurrentRequests = Math.Max(maxConcurrentRequests, concurrentRequests);
                if (concurrentRequests == 2)
                {
                    twoRequests.TrySetResult();
                }
            }

            // The first request only completes once another one is in progress
            await twoRequests.Task.WaitAsync(cancellationToken);
            await Task.Yield();
            lock (gate)
            {
                concurrentRequests--;
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("content") };
        });

        var result = await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols);
        AssertNoErrors(result);
        Assert.True(maxConcurrentRequests is > 1 and <= 8);
    }

    [Fact]
    public async Task Validate_Symbols_ErrorsAreInTheOrderOfTheDocuments()
    {
        TestAssembly.Document[] documents =
        [
            TestAssembly.Document.Create("/_/slow-missing.cs", "a"),
            TestAssembly.Document.Create("/_/changed.cs", "b"),
            TestAssembly.Document.Create("C:/src/not-mapped.cs", "c"),
            TestAssembly.Document.Create("/_/valid.cs", "valid"),
            TestAssembly.Document.Create("/_/failure.cs", "d"),
            new TestAssembly.Document("/_/algorithm.cs", [1], TestAssembly.CSharp, TestAssembly.CSharp),
            TestAssembly.Document.Create("/_/slow-missing.cs", "a"),
        ];

        var (assembly, _) = new TestAssembly { SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""", Documents = documents }.Build();
        using var httpClient = CreateHttpClient(async (request, cancellationToken) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/slow-missing.cs":
                    await Task.Delay(100, cancellationToken);
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                case "/failure.cs":
                    throw new HttpRequestException("Connection refused");

                default:
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("valid") };
            }
        });

        var result = await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols);
        Assert.Equal(
            [
                "119 - lib/net8.0/a.dll: Source file 'https://h/slow-missing.cs' is not accessible (HTTP status code = 404)",
                "120 - lib/net8.0/a.dll: Source file 'https://h/changed.cs' hash differ from the expected hash",
                "112 - lib/net8.0/a.dll: Symbol file contains non-deterministic file path 'C:/src/not-mapped.cs'",
                "113 - lib/net8.0/a.dll: Source file 'C:/src/not-mapped.cs' is not accessible from the symbols",
                "119 - lib/net8.0/a.dll: Source file 'https://h/failure.cs' is not accessible: Connection refused",
                "122 - lib/net8.0/a.dll: Source file 'https://h/algorithm.cs' hash algorithm '3f5162f8-07c6-11d3-9053-00c04fa302a1' is not supported",
                "119 - lib/net8.0/a.dll: Source file 'https://h/slow-missing.cs' is not accessible (HTTP status code = 404)",
            ],
            result.Errors.Select(item => item.ToString()));
    }

    [Theory]
    [InlineData("a\nb\r\nc", "a\nb\r\nc")]
    [InlineData("a\nb\n", "a\r\nb\r\n")]
    [InlineData("a\r\nb\r\n", "a\nb\n")]
    [InlineData("a", "a")]
    [InlineData("", "")]
    public void SourceFileHashes_LineEndingsAreNormalized(string downloadedContent, string compiledContent)
    {
        var hashes = new SourceFileHashes(Encoding.UTF8.GetBytes(downloadedContent));
        var compiledBytes = Encoding.UTF8.GetBytes(compiledContent);
#pragma warning disable CA5350 // The compiler can use SHA-1 to identify the source files
        Assert.True(hashes.MatchSha1(SHA1.HashData(compiledBytes)));
#pragma warning restore CA5350
        Assert.True(hashes.MatchSha256(SHA256.HashData(compiledBytes)));
        Assert.False(hashes.MatchSha256(SHA256.HashData([.. compiledBytes, 0])));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(32 * 1024)]
    public async Task SourceFileHashes_LineEndingsAreNormalizedInTheBlocksOfAStream(int bufferSize)
    {
        foreach (var content in new[] { "", "a", "\r", "\n", "\r\n", "\r\r\n", "a\r", "a\rb\r\nc\nd\r", "\r\r\r\n\n\n\r\na" })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
            var hashes = await SourceFileHashes.ComputeAsync(stream, maxSize: 100, XunitCancellationToken, bufferSize);

            var lf = content.Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.True(hashes.MatchSha256(SHA256.HashData(Encoding.UTF8.GetBytes(content))));
            Assert.True(hashes.MatchSha256(SHA256.HashData(Encoding.UTF8.GetBytes(lf))));
            Assert.True(hashes.MatchSha256(SHA256.HashData(Encoding.UTF8.GetBytes(lf.Replace("\n", "\r\n", StringComparison.Ordinal)))));
        }
    }

    [Theory]
    [InlineData(100_000, false)]
    [InlineData(100_001, true)]
    public async Task MaxFileSize_Assembly(int size, bool expectedError)
    {
        var (assembly, _) = new TestAssembly().Build();
        Array.Resize(ref assembly, size);
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly), ("lib/net8.0/a.xml", []));

        // Each rule reports the same error
        var options = CreateMaxFileSizeOptions(100_000, httpClient: null, NuGetPackageValidationRules.Symbols, NuGetPackageValidationRules.AssembliesMustBeOptimized);
        var result = await ValidateContentAsync(package, options);
        Assert.Equal(expectedError ? ["2: NuGet package 'stream' cannot be read: The file 'lib/net8.0/a.dll' is larger than the maximum size of 100000 bytes"] : [], result.Errors.Select(item => $"{item.ErrorCode}: {item.Message}"));

        package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly));
        result = await ValidateContentAsync(package, CreateMaxFileSizeOptions(100_000, httpClient: null, NuGetPackageValidationRules.XmlDocumentationMustBePresent));
        Assert.Equal(expectedError ? ErrorCodes.InvalidPackage : ErrorCodes.XmlDocumentationNotFound, Assert.Single(result.Errors).ErrorCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MaxFileSize_FileThatIsNotADotNetAssembly(bool isExecutableFile)
    {
        var (content, _) = new TestAssembly().Build();
        if (isExecutableFile)
        {
            // Without the size of the .NET header, the file is a native library
            var headers = new PEHeaders(new MemoryStream(content));
            content.AsSpan(headers.PEHeaderStartOffset + (headers.PEHeader!.Magic is PEMagic.PE32Plus ? 224 : 208), 8).Clear();
        }
        else
        {
            content.AsSpan().Clear();
        }

        Array.Resize(ref content, 1_000_000);
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", content), ("runtimes/win-x64/native/a.dll", content));
        var options = CreateMaxFileSizeOptions(100_000, httpClient: null, NuGetPackageValidationRules.Symbols, NuGetPackageValidationRules.AssembliesMustBeOptimized, NuGetPackageValidationRules.XmlDocumentationMustBePresent);
        AssertNoErrors(await ValidateContentAsync(package, options));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MaxFileSize_SymbolFile(bool isInSymbolPackage)
    {
        var (assembly, pdb) = new TestAssembly { EmbedPdb = false }.Build();
        Array.Resize(ref pdb, 100_001);
        var package = isInSymbolPackage ? TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)) : TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly), ("lib/net8.0/a.pdb", pdb));
        var symbolPackage = isInSymbolPackage ? TestAssembly.CreatePackage("", ("lib/net8.0/a.pdb", pdb)) : null;

        var result = await ValidateContentAsync(package, CreateMaxFileSizeOptions(100_000, httpClient: null, NuGetPackageValidationRules.Symbols), symbolPackage);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCodes.InvalidPackage, error.ErrorCode);
        Assert.Contains("The file 'lib/net8.0/a.pdb' is larger than the maximum size of 100000 bytes", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxFileSize_EmbeddedSymbolFile()
    {
        var (assembly, _) = new TestAssembly().Build();
        BinaryPrimitives.WriteInt32LittleEndian(assembly.AsSpan(assembly.AsSpan().LastIndexOf("MPDB"u8) + 4), 100_001);
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly));

        var result = await ValidateContentAsync(package, CreateMaxFileSizeOptions(100_000, httpClient: null, NuGetPackageValidationRules.Symbols));
        Assert.Contains("The symbol file embedded in 'lib/net8.0/a.dll' is larger than the maximum size of 100000 bytes", Assert.Single(result.Errors).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxFileSize_SymbolServer()
    {
        var (assembly, _) = new TestAssembly { EmbedPdb = false }.Build();
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly));
        var body = new ConcurrentQueue<ZeroStream>();
        using var httpClient = CreateHttpClient((_, _) => Task.FromResult(CreateZeroResponse(body)));

        var result = await ValidateContentAsync(package, CreateMaxFileSizeOptions(100_000, httpClient, NuGetPackageValidationRules.Symbols));
        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCodes.SymbolsNotFound, error.ErrorCode);
        Assert.Contains("The response is larger than the maximum size of 100000 bytes", error.Message, StringComparison.Ordinal);
        Assert.HasCount(2, body);
        Assert.All(body, stream => Assert.True(stream.Position < 1_000_000));
    }

    [Fact]
    public async Task MaxFileSize_SourceFile()
    {
        var (assembly, _) = new TestAssembly { SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""", Documents = [TestAssembly.Document.Create("/_/a.cs", "a")] }.Build();
        var package = TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly));
        var body = new ConcurrentQueue<ZeroStream>();
        using var httpClient = CreateHttpClient((_, _) => Task.FromResult(CreateZeroResponse(body)));

        var result = await ValidateContentAsync(package, CreateMaxFileSizeOptions(100_000, httpClient, NuGetPackageValidationRules.Symbols));
        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCodes.UrlIsNotAccessible, error.ErrorCode);
        Assert.Contains("The response is larger than the maximum size of 100000 bytes", error.Message, StringComparison.Ordinal);
        Assert.True(Assert.Single(body).Position < 1_000_000);
    }

    [Fact]
    public void MaxFileSize_InvalidValue()
    {
        var options = new NuGetPackageValidationOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxFileSize = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxFileSize = -1);
        Assert.Equal(256 * 1024 * 1024, options.MaxFileSize);
    }

    private static NuGetPackageValidationOptions CreateMaxFileSizeOptions(int maxFileSize, HttpClient? httpClient, params ReadOnlySpan<NuGetPackageValidationRule> rules)
    {
        var options = new NuGetPackageValidationOptions { HttpClient = httpClient, MaxFileSize = maxFileSize };
        foreach (var rule in rules)
        {
            options.Rules.Add(rule);
        }

        return options;
    }

    private static async Task<NuGetPackageValidationResult> ValidateContentAsync(byte[] package, NuGetPackageValidationOptions options, byte[]? symbolPackage = null)
    {
        using var stream = new MemoryStream(package);
        using var symbolStream = symbolPackage is null ? null : new MemoryStream(symbolPackage);
        return await NuGetPackageValidator.ValidateAsync(stream, symbolStream, options, XunitCancellationToken);
    }

    private static HttpResponseMessage CreateZeroResponse(ConcurrentQueue<ZeroStream> streams)
    {
        // 100 GB: the test ends because the response is not read after the limit
        var stream = new ZeroStream(100_000_000_000);
        streams.Enqueue(stream);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
    }

    private sealed class ZeroStream(long length) : Stream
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
            buffer[..read].Clear();
            Position += read;
            return read;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Validate_CancellationIsNotReportedAsAValidationError_SourceFileRequestsInProgress()
    {
        var documents = Enumerable.Range(0, 20).Select(i => TestAssembly.Document.Create($"/_/{i}.cs", "content")).ToArray();
        var (assembly, _) = new TestAssembly { SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""", Documents = documents }.Build();

        using var temporaryDirectory = TemporaryDirectory.Create();
        var packagePath = temporaryDirectory / "package.nupkg";
        await File.WriteAllBytesAsync(packagePath, TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), XunitCancellationToken);

        await AssertCancellationDuringHttpRequestIsNotReported(packagePath, NuGetPackageValidationRules.Symbols);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Validate_Symbols_CompilerFlagsAreNotRequiredForFSharp(bool isFSharp)
    {
        var document = TestAssembly.Document.Create("/_/a.fs", "a") with { Language = isFSharp ? TestAssembly.FSharp : TestAssembly.CSharp };
        var (assembly, _) = new TestAssembly { CompilerVersion = null, SourceLink = """{ "documents": { "/_/*": "https://h/*" } }""", Documents = [document] }.Build();
        using var httpClient = CreateHttpClient(new ConcurrentQueue<Uri>(), _ => "a");
        var result = await ValidateContentAsync(TestAssembly.CreatePackage("", ("lib/net8.0/a.dll", assembly)), httpClient, symbolPackage: null, NuGetPackageValidationRules.Symbols);
        Assert.Equal(isFSharp ? [] : [ErrorCodes.CompilerFlagsNotPresent], result.Errors.Select(item => item.ErrorCode));
    }

    [Theory]
    [InlineData(1024 * 1024, false)]
    [InlineData((1024 * 1024) + 1, true)]
    public async Task Validate_Icon_MaxSize(int size, bool expectedError)
    {
        var content = new byte[size];
        ((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]).CopyTo(content);
        var result = await ValidateIconAsync("icon.png", content);
        Assert.Equal(expectedError ? [ErrorCodes.IconFileTooLarge] : [], result.Errors.Select(item => item.ErrorCode));
    }

    [Theory]
    [InlineData("lib/net8.0/Contoso.resources.dll", null, true)]
    [InlineData("lib/net8.0/Contoso_resources.dll", null, true)]
    [InlineData("lib/net8.0/fr/Contoso.resources.dll", "fr", false)]
    [InlineData("analyzers/dotnet/cs/Contoso.resources.dll", null, true)]
    [InlineData("analyzers/dotnet/cs/cs/Contoso.resources.dll", "cs", false)]
    public async Task Validate_OnlySatelliteAssembliesAreSkipped(string path, string? culture, bool expectedError)
    {
        var (assembly, _) = new TestAssembly { Culture = culture, CompilerVersion = null }.Build();
        var package = TestAssembly.CreatePackage("", (path, assembly));
        var symbols = await ValidateContentAsync(package, NuGetPackageValidationRules.Symbols);
        Assert.Equal(expectedError ? [ErrorCodes.CompilerFlagsNotPresent] : [], symbols.Errors.Select(item => item.ErrorCode));

        // Only the libraries of the lib folder need a documentation
        var documentation = await ValidateContentAsync(package, NuGetPackageValidationRules.XmlDocumentationMustBePresent);
        if (expectedError && path.StartsWith("lib/", StringComparison.Ordinal))
        {
            var error = Assert.Single(documentation.Errors);
            Assert.Equal(ErrorCodes.XmlDocumentationNotFound, error.ErrorCode);
            Assert.Equal(path, error.FileName);
        }
        else
        {
            AssertNoErrors(documentation);
        }
    }
}
