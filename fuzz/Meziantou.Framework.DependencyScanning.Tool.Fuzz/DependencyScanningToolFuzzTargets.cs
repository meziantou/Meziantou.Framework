using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.DependencyScanning.Tool.Fuzz;

/// <summary>The files and the version numbers that the command-line tool reads besides the files that the library scans.</summary>
public static class DependencyScanningToolFuzzTargets
{
    private const string AllowedVariable = "MEZIANTOU_FUZZ_ALLOWED";
    private const string SecretVariable = "MEZIANTOU_FUZZ_SECRET";
    private const string SecretValue = "k7Qz-secret-value-w3Xj";

    private static readonly FullPath NpmrcPath = FullPath.CurrentDirectory() / "repository" / ".npmrc";

    // FullPath.Empty: every file is a file of the repository, which is not trusted
    private static readonly ConfigurationFilePolicy Policy = CreatePolicy();

    private static readonly VersioningStrategy[] Strategies =
    [
        DockerVersioningStrategy.Instance,
        GitHubActionsVersioningStrategy.Instance,
        NpmVersioningStrategy.Instance,
        NuGetVersioningStrategy.Instance,
        SemanticVersioningStrategy.Strict,
        SemanticVersioningStrategy.PrefixAllowed,
    ];

    private static string[] NpmrcTokens =>
    [
        "\n", "=", ":", "/", "//", "@", "#", ";", "\"", "'", "\\", "\\\\", "${", "}", "?}", "registry=", ":registry=", "@scope", "https://", "http://", "example.com", ":8080", ":_authToken=", ":_auth=",
        "${" + AllowedVariable + "}", "${" + SecretVariable + "}", "${" + SecretVariable + "?}", "../", "%2f",
    ];

    private static string[] VersionTokens => ["\n", ".", "-", "+", "v", "V", "^", "~", ">=", "=", "0", "1", "10", "04", "22.04", "20240101", "202401", "2147483647", "2147483648", "-alpine", "-beta.1", "-rc", "*", "x"];

    /// <summary>
    /// The first line is the name of the package, the rest is the <c>.npmrc</c> file of the repository. The value of an
    /// environment variable that is not allowed never leaves the tool, neither in the request nor in a message, and the
    /// credentials are the ones that the file declares for the host of the request.
    /// </summary>
    [FuzzTarget("npmrc")]
    [FuzzSeedSource(nameof(GetNpmrcSeeds))]
    [FuzzDictionary(nameof(NpmrcTokens))]
    internal static void ResolveNpmPackageSource(ReadOnlySpan<byte> data)
    {
        var packageName = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var content = FuzzText.Decode(data);
        if (packageName.Contains(SecretValue, StringComparison.OrdinalIgnoreCase) || content.Contains(SecretValue, StringComparison.OrdinalIgnoreCase))
            return;

        NpmPackageSource source;
        try
        {
            source = NpmPackageSourceResolver.Resolve([(NpmrcPath, content.Split('\n'))], packageName, declaredRegistry: null, Policy);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            // The registry is not valid or uses a variable that is not allowed, or the name of the package is not valid in a URL
            CheckNoSecret(ex.Message);
            return;
        }

        CheckNoSecret(source.PackageUri.OriginalString);
        CheckNoSecret(source.PackageUri.AbsoluteUri);
        CheckNoSecret(source.Authorization?.Parameter);
        CheckNoSecret(source.CredentialsError);
        FuzzAssert.True(source.Authorization is null || source.CredentialsError is null, "The credentials are both sent and refused");
        if (source.Authorization is not null)
        {
            FuzzAssert.True(source.Authorization.Scheme is "Bearer" or "Basic", $"Unexpected scheme {FuzzAssert.Format(source.Authorization.Scheme)}");

            // A file without variables declares the credentials with the host as it is in the URL
            if (!content.Contains("${", StringComparison.Ordinal))
            {
                FuzzAssert.True(content.Contains("//" + source.PackageUri.Authority, StringComparison.Ordinal), $"The credentials are sent to {FuzzAssert.Format(source.PackageUri.Authority)}, which the file does not declare");
            }
        }

        static void CheckNoSecret(string? value)
        {
            FuzzAssert.True(value is null || !value.Contains(SecretValue, StringComparison.OrdinalIgnoreCase), $"The value of a variable that is not allowed is in {FuzzAssert.Format(value)}");
        }
    }

    /// <summary>
    /// The first byte selects the strategy, the lines are three versions. The supported versions have a consistent order,
    /// an update only goes to a greater version, and the text it writes is a version that the strategy supports.
    /// </summary>
    [FuzzTarget("versioning-strategy")]
    [FuzzSeedSource(nameof(GetVersionSeeds))]
    [FuzzDictionary(nameof(VersionTokens))]
    internal static void CompareVersions(byte strategyIndex, ReadOnlySpan<byte> data)
    {
        var strategy = FuzzReader.Pick(Strategies, strategyIndex);
        var x = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var y = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var z = FuzzText.Decode(data);

        CheckUpdate(strategy, x, y);
        CheckUpdate(strategy, y, x);
        if (!strategy.IsSupportedVersion(x) || !strategy.IsSupportedVersion(y))
            return;

        var comparison = Math.Sign(strategy.CompareVersions(x, y));
        FuzzAssert.Equal(0, strategy.CompareVersions(x, x), $"{FuzzAssert.Format(x)} is not equal to itself");
        FuzzAssert.Equal(-comparison, Math.Sign(strategy.CompareVersions(y, x)), $"The order of {FuzzAssert.Format(x)} and {FuzzAssert.Format(y)} depends on which one is first");
        if (strategy.IsSupportedVersion(z) && comparison <= 0 && strategy.CompareVersions(y, z) <= 0)
        {
            FuzzAssert.True(strategy.CompareVersions(x, z) <= 0, $"{FuzzAssert.Format(x)} <= {FuzzAssert.Format(y)} <= {FuzzAssert.Format(z)}, but the first one is greater than the last one");
        }
    }

    private static void CheckUpdate(VersioningStrategy strategy, string current, string candidate)
    {
        if (!strategy.IsCompatibleVersion(current, candidate))
            return;

        FuzzAssert.True(strategy.IsSupportedVersion(current) && strategy.IsSupportedVersion(candidate), $"{FuzzAssert.Format(current)} can be updated to {FuzzAssert.Format(candidate)}, but one of them is not supported");
        FuzzAssert.True(strategy.CompareVersions(candidate, current) > 0, $"{FuzzAssert.Format(current)} can be updated to {FuzzAssert.Format(candidate)}, which is not greater");
        FuzzAssert.False(strategy.IsCompatibleVersion(candidate, current), $"{FuzzAssert.Format(current)} and {FuzzAssert.Format(candidate)} can be updated to each other");

        // The candidates are the versions of a registry, which have no operator
        if (candidate is not [>= '0' and <= '9', ..])
            return;

        var updated = strategy.GetUpdateReferenceText(current, candidate);
        FuzzAssert.True(strategy.IsSupportedVersion(updated), $"Updating {FuzzAssert.Format(current)} to {FuzzAssert.Format(candidate)} writes {FuzzAssert.Format(updated)}, which is not supported");

        // '1' is updated to '2' for the version 2.3.4
        FuzzAssert.True(strategy.CompareVersions(updated, candidate) <= 0, $"Updating {FuzzAssert.Format(current)} to {FuzzAssert.Format(candidate)} writes {FuzzAssert.Format(updated)}, which is greater");
    }

    private static ConfigurationFilePolicy CreatePolicy()
    {
        Environment.SetEnvironmentVariable(AllowedVariable, "allowed");
        Environment.SetEnvironmentVariable(SecretVariable, SecretValue);
        return new ConfigurationFilePolicy(FullPath.Empty, [AllowedVariable]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNpmrcSeeds()
    {
        string[] inputs =
        [
            "lodash\n",
            "lodash\nregistry=https://example.com/npm\n//example.com/npm/:_authToken=abc\n",
            "@scope/name\n@scope:registry = \"https://example.com:8080/\"\n//example.com:8080/:_auth='YTpi'\n",
            "@scope/name\nscope:registry=https://example.com/${" + AllowedVariable + "}/\n//example.com/:_authToken=${" + AllowedVariable + "}\n",
            "lodash\nregistry=https://example.com/\n//example.com/:_authToken=${" + SecretVariable + "}\n",
            "lodash\nregistry=https://example.com/${" + SecretVariable + "?}\n",
            "lodash\nregistry=https://example.com/\n//example.com/:_authToken=\\${" + SecretVariable + "}\n",
            "lodash\n# comment\n; comment\nregistry=not a url\n",
            "../name\nregistry=https://example.com/a/b/\n//example.com/a/b/:_authToken=abc\n//example.com/a/:_authToken=def\n",
        ];

        return inputs.Select((input, index) => ("npmrc-" + index, Encoding.UTF8.GetBytes(input)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetVersionSeeds()
    {
        string[] inputs = ["22.04\n24.04\n24.10", "v2.10\nv2.11\n2.12", "8.0-alpine\n8.1-alpine\n9.0-alpine", "20240101\n20250101\n3", "v4\nv5\nv4.1.0", "^1.1\n2.3.4\n1", "1\n2.3.4\n=1.2", "1.0.0-beta.1\n1.0.0-beta.2\n1.0.0", "1.0.0\n1.0.0+build\n1.0.1"];
        for (var strategy = 0; strategy < Strategies.Length; strategy++)
        {
            for (var i = 0; i < inputs.Length; i++)
            {
                yield return ($"versions-{strategy}-{i}", [(byte)strategy, .. Encoding.UTF8.GetBytes(inputs[i])]);
            }
        }
    }
}
