using System.IO.Compression;
using System.Net;
using System.Text.Json;

namespace Meziantou.Framework.NuGetPackageValidation.Tool.Tests;

public sealed class NugetPackageValidateToolTests(ITestOutputHelper testOutputHelper)
{
    private sealed record RunResult(int ExitCode, string StdOutput, string StdError, ValidationResult? ValidationResults, NuGetPackageValidationResult? ValidationResult);

    private sealed record ValidationResult(bool IsValid, Dictionary<string, NuGetPackageValidationResult> Packages);

    private async Task<RunResult> RunValidation(params string[] arguments)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(arguments, console.ConfigureConsole);

        Assert.True(console.Output.Count(c => c == '\n') > 2); // Check if output is written indented

        ValidationResult? deserializedResult = null;
        try
        {
            deserializedResult = JsonSerializer.Deserialize<ValidationResult>(console.Output);
        }
        catch
        {
        }

        return new RunResult(exitCode, console.Output, console.Error, deserializedResult, deserializedResult?.Packages.FirstOrDefault().Value);
    }

    [Fact]
    public async Task NoPackage()
    {
        var result = await RunValidation();
        Assert.Equal(1, result.ExitCode);
        Assert.Null(result.ValidationResult);
    }

    [Fact]
    public async Task TestPackage()
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg");
        Assert.Equal(1, result.ExitCode);
        Assert.False(result.ValidationResult!.IsValid);
        Assert.Contains(result.ValidationResult.Errors, item => item.ErrorCode == 81);
    }

    [Fact]
    public async Task MaxSourceFilesPerAssembly()
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg", "--rules", "AssembliesMustBeOptimized", "--max-source-files-per-assembly", "1");
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(81, Assert.Single(result.ValidationResult!.Errors).ErrorCode);
    }

    [Fact]
    public async Task MaxSourceFilesPerAssembly_NegativeValue()
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg", "--max-source-files-per-assembly", "-1");
        Assert.Equal(1, result.ExitCode);
        Assert.Null(result.ValidationResult);
        Assert.Contains("--max-source-files-per-assembly must be greater than or equal to 0", result.StdError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestPackage_Multiple()
    {
        var path1 = FullPath.FromPath("Packages/Debug.1.0.0.nupkg");
        var path2 = FullPath.FromPath("Packages/Release.1.0.0.nupkg");
        var result = await RunValidation(path1, path2);
        Assert.Equal(1, result.ExitCode);
        Assert.HasCount(2, result.ValidationResults!.Packages);
        Assert.False(result.ValidationResults.Packages[path1].IsValid);
        Assert.Contains(result.ValidationResults.Packages[path1].Errors, item => item.ErrorCode == 81);
        Assert.False(result.ValidationResults.Packages[path2].IsValid);
        Assert.Contains(result.ValidationResults.Packages[path2].Errors, item => item.ErrorCode == 101);
    }

    [Fact]
    public async Task TestPackage_Multiple_ReportedInInputOrder()
    {
        string[] paths =
        [
            FullPath.FromPath("Packages/Release_XmlDocumentation.1.0.0.nupkg"),
            FullPath.FromPath("Packages/Release.1.0.0.nupkg"),
            FullPath.FromPath("Packages/Missing.1.0.0.nupkg"),
            FullPath.FromPath("Packages/Debug.1.0.0.nupkg"),
            FullPath.FromPath("Packages/Release_Description.1.0.0.nupkg"),
        ];

        var result = await RunValidation([.. paths, "--rules", "AssembliesMustBeOptimized"]);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(paths, result.ValidationResults!.Packages.Keys);
        Assert.True(result.ValidationResults.Packages[paths[1]].IsValid);
        Assert.Contains(result.ValidationResults.Packages[paths[2]].Errors, item => item.ErrorCode == 1);
        Assert.Contains(result.ValidationResults.Packages[paths[3]].Errors, item => item.ErrorCode == 81);
    }

    [Fact]
    public async Task TestPackage_Multiple_OnlyReportErrors()
    {
        var path1 = FullPath.FromPath("Packages/Release.1.0.0.nupkg");
        var path2 = FullPath.FromPath("Packages/Debug.1.0.0.nupkg");
        var result = await RunValidation(path1, path2, "--rules", "AssembliesMustBeOptimized", "--only-report-errors");
        Assert.Equal(1, result.ExitCode);
        Assert.Equal([(string)path2], result.ValidationResults!.Packages.Keys);
    }

    [Fact]
    public async Task MaxParallelism()
    {
        var path1 = FullPath.FromPath("Packages/Debug.1.0.0.nupkg");
        var path2 = FullPath.FromPath("Packages/Release.1.0.0.nupkg");
        var result = await RunValidation(path1, path2, "--rules", "AssembliesMustBeOptimized", "--max-parallelism", "1");
        Assert.Equal(1, result.ExitCode);
        Assert.Equal([(string)path1, path2], result.ValidationResults!.Packages.Keys);
        Assert.Contains(result.ValidationResults.Packages[path1].Errors, item => item.ErrorCode == 81);
        Assert.True(result.ValidationResults.Packages[path2].IsValid);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task MaxParallelism_Invalid(string value)
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg", "--max-parallelism", value);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--max-parallelism must be greater than 0", result.StdError, ignoreCase: false);
        Assert.Null(result.ValidationResult);
    }

    [Theory]
    [InlineData("raw.githubusercontent.com", true)]
    [InlineData("RAW.GITHUBUSERCONTENT.COM", true)]
    [InlineData("cdn.raw.githubusercontent.com", true)]
    [InlineData("notraw.githubusercontent.com", false)]
    [InlineData("raw.githubusercontent.com.example.com", false)]
    [InlineData("github.com", false)]
    public void IsGitHubRawHost(string host, bool expected)
    {
        Assert.Equal(expected, Program.IsGitHubRawHost(host));
    }

    [Theory]
    [InlineData("https://raw.githubusercontent.com/o/r/c/a.cs", true)]
    [InlineData("HTTPS://RAW.githubusercontent.com/o/r/c/a.cs", true)]
    // The token must not be sent without encryption
    [InlineData("http://raw.githubusercontent.com/o/r/c/a.cs", false)]
    [InlineData("http://raw.githubusercontent.com:443/o/r/c/a.cs", false)]
    [InlineData("https://example.com/a.cs", false)]
    [InlineData("https://raw.githubusercontent.com@example.com/a.cs", false)]
    public void CanSendGitHubToken(string url, bool expected)
    {
        Assert.Equal(expected, Program.CanSendGitHubToken(new Uri(url)));
    }

    [Theory]
    [InlineData("option", "environment", "option")]
    [InlineData(" option\n", null, "option")]
    [InlineData(null, "environment", "environment")]
    [InlineData("", " environment\r\n", "environment")]
    [InlineData(null, " ", null)]
    [InlineData(null, null, null)]
    public void GetGitHubToken(string? optionValue, string? environmentValue, string? expected)
    {
        Assert.Equal(expected, Program.GetGitHubToken(optionValue, environmentValue));
    }

    [Theory]
    // GitHub accepts the token
    [InlineData("https://raw.githubusercontent.com/o/r/c/a.cs", "valid", 200, new[] { "Bearer valid" })]
    // GitHub answers 404 to a request whose token is not valid, even when the file is public
    [InlineData("https://raw.githubusercontent.com/o/r/c/a.cs", "expired", 200, new[] { "Bearer expired", "" })]
    [InlineData("https://raw.githubusercontent.com/o/r/c/a.cs", "a\nb", 200, new[] { "" })]
    [InlineData("https://raw.githubusercontent.com/o/r/c/missing.cs", "valid", 404, new[] { "Bearer valid", "" })]
    // The token is only sent to GitHub, over https
    [InlineData("http://raw.githubusercontent.com/o/r/c/a.cs", "valid", 200, new[] { "" })]
    [InlineData("https://example.com/a.cs", "valid", 200, new[] { "" })]
    public async Task GitHubTokenHandler_SendsTheRequestAgainWithoutARefusedToken(string url, string token, int expectedStatusCode, string[] expectedAuthorizations)
    {
        var authorizations = new List<string>();
        using var server = new StubHttpMessageHandler(request =>
        {
            Assert.Equal("value", Assert.Single(request.Headers.GetValues("X-Custom")));
            var authorization = request.Headers.Authorization?.ToString() ?? "";
            authorizations.Add(authorization);
            return new HttpResponseMessage(authorization is "Bearer expired" || request.RequestUri!.AbsolutePath.EndsWith("missing.cs", StringComparison.Ordinal) ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        });

        using var serverClient = new HttpClient(server);
        using var tokenHandler = new GitHubTokenHandler(token, serverClient);
        using var httpClient = new HttpClient(tokenHandler);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Custom", "value");
        using var response = await httpClient.SendAsync(request, XunitCancellationToken);

        Assert.Equal(expectedStatusCode, (int)response.StatusCode);
        Assert.Equal(expectedAuthorizations, authorizations);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(send(request));
    }

    [Fact]
    public async Task TestPackage_Multiple_InvalidPackagesDoNotLoseTheOtherResults()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var invalidPath = temporaryDirectory / "invalid.nupkg";
        await using (var stream = File.Create(invalidPath))
        {
            // A ZIP file without a nuspec
            await using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            archive.CreateEntry("readme.md");
        }

        var validPath = FullPath.FromPath("Packages/Release.1.0.0.nupkg");

        var result = await RunValidation(invalidPath, validPath, "--rules", "AssembliesMustBeOptimized");
        Assert.Equal(1, result.ExitCode);
        Assert.Equal([(string)invalidPath, validPath], result.ValidationResults!.Packages.Keys);
        Assert.Equal(2, Assert.Single(result.ValidationResults.Packages[invalidPath].Errors).ErrorCode);
        Assert.True(result.ValidationResults.Packages[validPath].IsValid);
    }

    [Fact]
    public async Task ValidatePackage_UnexpectedExceptionIsReported()
    {
        var path = FullPath.FromPath("Packages/Release.1.0.0.nupkg");
        var options = new NuGetPackageValidationOptions();
        options.Rules.Add(new ThrowingRule());

        var result = await Program.ValidatePackageAsync(path, options, XunitCancellationToken);
        var error = Assert.Single(result.Errors);
        Assert.Equal(3, error.ErrorCode);
        Assert.Contains("Custom failure", error.Message, StringComparison.Ordinal);

        options.ExcludedRuleIds.Add(3);
        result = await Program.ValidatePackageAsync(path, options, XunitCancellationToken);
        Assert.Empty(result.Errors);
    }

    private sealed class ThrowingRule : NuGetPackageValidationRule
    {
        public override Task ExecuteAsync(NuGetPackageValidationContext context) => throw new InvalidOperationException("Custom failure");
    }

    [Fact]
    public async Task TestPackage_DuplicatePathsAreValidatedOnce()
    {
        var path = FullPath.FromPath("Packages/Debug.1.0.0.nupkg");
        var result = await RunValidation(path, path);
        Assert.HasCount(1, result.ValidationResults!.Packages);
    }

    [Fact]
    public async Task TestPackage_DuplicatePathsDifferingByCaseAreValidatedOnce()
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg", "Packages/debug.1.0.0.NUPKG");

        // On a case-sensitive file system the two paths are different files, so both are validated
        var expectedCount = FullPathComparer.Default.IsCaseSensitive ? 2 : 1;
        Assert.HasCount(expectedCount, result.ValidationResults!.Packages);
    }

    [Fact]
    public async Task ExcludedRuleIds()
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg", "--excluded-rule-ids", "81,73;101", "--excluded-rule-ids", "75");
        Assert.Equal(1, result.ExitCode);
        Assert.False(result.ValidationResult!.IsValid);
        Assert.DoesNotContain(result.ValidationResult.Errors, item => item.ErrorCode == 73);
        Assert.DoesNotContain(result.ValidationResult.Errors, item => item.ErrorCode == 75);
        Assert.DoesNotContain(result.ValidationResult.Errors, item => item.ErrorCode == 81);
        Assert.DoesNotContain(result.ValidationResult.Errors, item => item.ErrorCode == 101);
    }

    [Fact]
    public async Task CustomRules()
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg", "--rules", "AssembliesMustBeOptimized");
        Assert.Equal(1, result.ExitCode);
        Assert.False(result.ValidationResult!.IsValid);
        Assert.Contains(result.ValidationResult.Errors, item => item.ErrorCode == 81);

        // Only the requested rule must run
        Assert.DoesNotContain(result.ValidationResult.Errors, item => item.ErrorCode != 81);
    }

    [Fact]
    public async Task CustomRules_PackageSatisfiesTheRequestedRule()
    {
        var result = await RunValidation("Packages/Release_Author.1.0.0.nupkg", "--rules", "AuthorMustBeSet");
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.ValidationResult!.IsValid);
        Assert.Empty(result.ValidationResult.Errors);
    }

    [Fact]
    public async Task CustomRules_UnknownRules()
    {
        var result = await RunValidation("Packages/Release_Author.1.0.0.nupkg", "--rules", "Unknown");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Invalid rule 'Unknown'", result.StdError, ignoreCase: true);
        Assert.Null(result.ValidationResult);
    }

    [Fact]
    public async Task CustomRules_Multiple()
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg", "--rules", "AssembliesMustBeOptimized", "--rules", "XmlDocumentationMustBePresent");
        Assert.Equal(1, result.ExitCode);
        Assert.False(result.ValidationResult!.IsValid);
        Assert.Contains(result.ValidationResult.Errors, item => item.ErrorCode == 81);
        Assert.Contains(result.ValidationResult.Errors, item => item.ErrorCode == 101);

        // Only the requested rules must run
        Assert.DoesNotContain(result.ValidationResult.Errors, item => item.ErrorCode is not (81 or 101));
    }

    [Fact]
    public async Task CustomRules_Default()
    {
        var result = await RunValidation("Packages/Debug.1.0.0.nupkg", "--rules", "default");
        Assert.Equal(1, result.ExitCode);
        Assert.False(result.ValidationResult!.IsValid);
        Assert.Contains(result.ValidationResult.Errors, item => item.ErrorCode == 81);
        Assert.Contains(result.ValidationResult.Errors, item => item.ErrorCode == 131);
    }
}
