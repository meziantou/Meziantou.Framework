using System.Net;
using System.Net.Sockets;
using System.Text;
using Meziantou.Framework.Fuzzing;
using NuGet.Configuration;

namespace Meziantou.Framework.DependencyScanning.Tool.Fuzz;

/// <summary>The files and the version numbers that the command-line tool reads besides the files that the library scans.</summary>
public static class DependencyScanningToolFuzzTargets
{
    private const string AllowedVariable = "MEZIANTOU_FUZZ_ALLOWED";
    private const string SecretVariable = "MEZIANTOU_FUZZ_SECRET";
    private const string SecretValue = "k7Qz-secret-value-w3Xj";

    // NuGet reads the credentials of this source from the environment
    private const string SecretSource = "fuzzsecretsource";

    private static readonly FullPath NpmrcPath = FullPath.CurrentDirectory() / "repository" / ".npmrc";

    // NuGet only reads its configuration from the disk
    private static readonly string NuGetConfigPath = Path.Combine(Path.GetTempPath(), $"meziantou-nuget-config-fuzz-{Environment.ProcessId}.config");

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

    private static string[] TokenServiceTokens =>
    [
        "\n", "http://", "https://", "/token", ":5000", ":443", "@", "[", "]", "::1", "::ffff:", "fe80::1", "fd00::1", "2001:db8::1", "127.0.0.1", "10.0.0.1", "172.16.0.1", "192.168.0.1", "169.254.169.254", "0.0.0.0", "203.0.113.1",
        "0x7f000001", "2130706433", "127.1", "localhost", "example.com", "EXAMPLE.com",
    ];

    private static string[] LinkTokens => ["\n", "<", ">", ";", ",", " rel=\"next\"", " rel=next", "rel=\"last\"", "https://", "http://", "example.com", "//", "/", "?last=a", "@", ":443", ":80", ":8443", "\\"];

    private static string[] NpmrcTokens =>
    [
        "\n", "=", ":", "/", "//", "@", "#", ";", "\"", "'", "\\", "\\\\", "${", "}", "?}", "registry=", ":registry=", "@scope", "https://", "http://", "example.com", ":8080", ":_authToken=", ":_auth=",
        "${" + AllowedVariable + "}", "${" + SecretVariable + "}", "${" + SecretVariable + "?}", "../", "%2f",
    ];

    private static string[] NuGetConfigTokens =>
    [
        "\n", "<configuration>", "</configuration>", "<packageSources>", "</packageSources>", "<packageSourceCredentials>", "</packageSourceCredentials>", "<packageSourceMapping>", "</packageSourceMapping>", "<packageSource key=\"a\">", "</packageSource>",
        "<package pattern=\"*\" />", "<disabledPackageSources>", "</disabledPackageSources>", "<add key=\"a\" value=\"https://a.test/\" />", "<clear />", "<remove key=\"a\" />", "<a>", "</a>", "key=\"", "value=\"", "Username", "ClearTextPassword", "Password",
        "ValidAuthenticationTypes", "protocolVersion=\"3\"", "xmlns=\"urn:a\"", "_x0020_", "&#37;", "&#x25;", "%", "%%", SecretSource, "%" + AllowedVariable + "%", "%" + SecretVariable + "%", "%" + SecretVariable, SecretVariable + "%",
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

        CheckNoSecret(source.PackageUri.ToString());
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
    }

    /// <summary>
    /// The first line is the name of the package, the rest is the <c>nuget.config</c> file of the repository. The value of an
    /// environment variable that is not allowed is neither in a source that can be used nor in a message, and only the
    /// sources that use a variable are skipped.
    /// </summary>
    [FuzzTarget("nuget-config")]
    [FuzzSeedSource(nameof(GetNuGetConfigSeeds))]
    [FuzzDictionary(nameof(NuGetConfigTokens))]
    internal static void ResolveNuGetPackageSources(ReadOnlySpan<byte> data)
    {
        var packageName = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var content = FuzzText.Decode(data);
        if (packageName.Contains(SecretValue, StringComparison.OrdinalIgnoreCase) || content.Contains(SecretValue, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(packageName))
            return;

        File.WriteAllBytes(NuGetConfigPath, data);
        NuGetSourceResolution resolution;
        try
        {
            resolution = NuGetPackageSourceResolver.Resolve([NuGetConfigPath], packageName, Policy);
        }
        catch (Exception ex) when (ex is NuGetConfigurationException or ArgumentException)
        {
            // The file is not valid. NuGet throws an ArgumentException for some values, such as an empty name in a source mapping.
            CheckNoSecret(ex.ToString());
            return;
        }
        finally
        {
            File.Delete(NuGetConfigPath);
        }

        foreach (var source in resolution.AllConfiguredSources)
        {
            CheckNoSecret(source.Name);
            CheckNoSecret(source.Source);
            CheckNoSecret(source.Credentials?.Username);
            CheckNoSecret(source.Credentials?.PasswordText);
            CheckNoSecret(source.Credentials?.ValidAuthenticationTypesText);
        }

        foreach (var message in resolution.SkippedSources)
        {
            CheckNoSecret(message);
        }

        FuzzAssert.True(resolution.PackageSources.All(resolution.AllConfiguredSources.Contains), "A source of the package is not one of the sources that can be used");

        // A null character is in the files that are not in UTF-8, whose text is not the decoded one
        if (!content.Contains('\0', StringComparison.Ordinal) && !content.Contains('%', StringComparison.Ordinal) && !content.Contains("&#", StringComparison.Ordinal) && !content.Contains(SecretSource, StringComparison.OrdinalIgnoreCase))
        {
            FuzzAssert.Equal(0, resolution.SkippedSources.Count, "A source is skipped, but the file uses no variable");
        }
    }

    /// <summary>
    /// The first line is the URL of a registry, the second one the URL of its token service. The names of the hosts are
    /// unknown. A token service that is accepted uses https when the registry does, and is not on the local machine or
    /// network when the registry is on a public address.
    /// </summary>
    [FuzzTarget("registry-token-service")]
    [FuzzSeedSource(nameof(GetTokenServiceSeeds))]
    [FuzzDictionary(nameof(TokenServiceTokens))]
    internal static void ValidateTokenService(ReadOnlySpan<byte> data)
    {
        if (!Uri.TryCreate(FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n')), UriKind.Absolute, out var registry) || registry.Scheme is not ("http" or "https"))
            return;

        if (!Uri.TryCreate(FuzzText.Decode(data), UriKind.Absolute, out var tokenService))
            return;

        bool isAccepted;
        try
        {
            // The names are not resolved: the task is always completed
            RegistryTokenService.ValidateAsync(registry, tokenService, static (_, _) => throw new SocketException((int)SocketError.HostNotFound), CancellationToken.None).GetAwaiter().GetResult();
            isAccepted = true;
        }
        catch (HttpRequestException)
        {
            isAccepted = false;
        }

        if (GetHost(registry) is not { } registryHost || GetHost(tokenService) is not { } tokenServiceHost)
        {
            FuzzAssert.False(isAccepted, $"The token service {FuzzAssert.Format(tokenService.OriginalString)} is accepted for {FuzzAssert.Format(registry.OriginalString)}, whereas a host is not valid");
            return;
        }

        var isSameHost = registryHost.Equals(tokenServiceHost, StringComparison.OrdinalIgnoreCase);
        if (isAccepted)
        {
            FuzzAssert.True(tokenService.Scheme is "https" || (tokenService.Scheme is "http" && registry.Scheme is "http"), $"The token service {FuzzAssert.Format(tokenService.OriginalString)} is accepted for {FuzzAssert.Format(registry.OriginalString)}");
            FuzzAssert.True(isSameHost || IsLocal(tokenService) is not true || IsLocal(registry) is true, $"The local token service {FuzzAssert.Format(tokenService.OriginalString)} is accepted for {FuzzAssert.Format(registry.OriginalString)}");
        }
        else if (tokenService.Scheme is "https")
        {
            FuzzAssert.False(isSameHost || IsLocal(tokenService) is not true, $"The token service {FuzzAssert.Format(tokenService.OriginalString)} is refused for {FuzzAssert.Format(registry.OriginalString)}");
        }

        // Null when the host is a name
        static bool? IsLocal(Uri uri)
        {
            if (!IPAddress.TryParse(GetHost(uri), out var address))
                return null;

            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            return LocalNetworks.Any(network => network.Contains(address));
        }
    }

    /// <summary>Gets the host of a URL, or null when it is not valid.</summary>
    private static string? GetHost(Uri uri)
    {
        try
        {
            return uri.IdnHost;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static readonly IPNetwork[] LocalNetworks =
    [
        .. new[] { "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16", "::/127", "fc00::/7", "fe80::/10", "fec0::/10" }.Select(IPNetwork.Parse),
    ];

    /// <summary>The first line is the URL of a request, the rest is the Link header of its response. The next page is on the server of the request.</summary>
    [FuzzTarget("link-header")]
    [FuzzSeedSource(nameof(GetLinkSeeds))]
    [FuzzDictionary(nameof(LinkTokens))]
    internal static void ReadLinkHeader(ReadOnlySpan<byte> data)
    {
        if (!Uri.TryCreate(FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n')), UriKind.Absolute, out var requestUri) || requestUri.Scheme is not ("http" or "https"))
            return;

        using var response = new HttpResponseMessage();
        if (!response.Headers.TryAddWithoutValidation("Link", FuzzText.Decode(data)))
            return;

        Uri? nextPage;
        try
        {
            nextPage = LinkHeader.TryGetNextPageUri(response, requestUri);
        }
        catch (HttpRequestException)
        {
            // The next page is on another server
            return;
        }

        if (nextPage is not null)
        {
            FuzzAssert.Equal((requestUri.Scheme, GetHost(requestUri), requestUri.Port), (nextPage.Scheme, GetHost(nextPage), nextPage.Port), "The next page is on another server");
        }
    }

    private static void CheckNoSecret(string? value)
    {
        FuzzAssert.True(value is null || !value.Contains(SecretValue, StringComparison.OrdinalIgnoreCase), $"The value of a variable that is not allowed is in {FuzzAssert.Format(value)}");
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
        Environment.SetEnvironmentVariable("NuGetPackageSourceCredentials_" + SecretSource, "Username=user;Password=" + SecretValue);
        return new ConfigurationFilePolicy(FullPath.Empty, [AllowedVariable]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTokenServiceSeeds()
    {
        string[] inputs =
        [
            "https://registry.example.com/\nhttps://auth.example.com/token",
            "https://registry.example.com/\nhttps://169.254.169.254/token",
            "https://registry.example.com/\nhttp://registry.example.com/token",
            "http://10.0.0.1:5000/\nhttp://10.0.0.1:5001/token",
            "https://10.0.0.1/\nhttps://10.0.0.2/token",
            "https://203.0.113.1/\nhttps://127.0.0.1/token",
            "https://203.0.113.1/\nhttps://[::ffff:10.0.0.1]/token",
            "https://203.0.113.1/\nhttps://2130706433/token",
            "https://[fd00::1]/\nhttps://[fe80::1]/token",
        ];

        return inputs.Select((input, index) => ("token-service-" + index, Encoding.UTF8.GetBytes(input)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLinkSeeds()
    {
        string[] inputs =
        [
            "https://registry.example.com/v2/app/tags/list\n</v2/app/tags/list?last=a&n=100>; rel=\"next\"",
            "https://api.example.com/tags?page=1\n<https://api.example.com/tags?page=3>; rel=\"last\", <https://api.example.com/tags?page=2>; rel=\"next\"",
            "https://registry.example.com/v2/app/tags/list\n<https://other.example.com/v2/app/tags/list?last=a>; rel=next",
            "https://registry.example.com/v2/app/tags/list\n<//other.example.com/tags>; rel=next",
            "https://registry.example.com/v2/app/tags/list\n<http://registry.example.com/tags>; rel=next",
        ];

        return inputs.Select((input, index) => ("link-" + index, Encoding.UTF8.GetBytes(input)));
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

    private static IEnumerable<(string Name, byte[] Data)> GetNuGetConfigSeeds()
    {
        const string Password = "<add key=\"Username\" value=\"user\" /><add key=\"ClearTextPassword\" value=\"";
        string[] inputs =
        [
            "<configuration />",
            CreateFile("<clear /><add key=\"a\" value=\"https://a.test/v3/index.json\" protocolVersion=\"3\" /><add key=\"b\" value=\"packages\" />"),
            CreateFile("<add key=\"a\" value=\"https://a.test/My%20Feed%20Name/index.json\" />"),
            CreateFile("<add key=\"a\" value=\"https://a.test/%" + SecretVariable + "%/index.json\" /><add key=\"b\" value=\"https://b.test/\" />"),
            CreateFile("<add key=\"a\" value=\"https://a.test/%" + AllowedVariable + "%/index.json\" />"),
            CreateFile("<add key=\"a\" value=\"https://a.test/100%25%" + SecretVariable + "%\" />"),
            CreateFile("<add key=\"%" + SecretVariable + "%\" value=\"https://a.test/\" />"),
            CreateFile("<add key=\"" + SecretSource + "\" value=\"https://a.test/\" />"),
            CreateFile("<add key=\"With Password\" value=\"https://a.test/\" />", "<packageSourceCredentials><With_x0020_Password>" + Password + "%" + SecretVariable + "%\" /></With_x0020_Password></packageSourceCredentials>"),
            CreateFile("<add key=\"a\" value=\"https://a.test/\" />", "<packageSourceCredentials><A>" + Password + "&#37;" + SecretVariable + "&#x25;\" /></A></packageSourceCredentials>"),
            CreateFile("<add key=\"a\" value=\"https://a.test/\" />", "<packageSourceCredentials><a>" + Password + "password\" /><add key=\"ValidAuthenticationTypes\" value=\"basic, %" + SecretVariable + "%\" /></a></packageSourceCredentials>"),
            CreateFile("<add key=\"a\" value=\"https://a.test/\" /><add key=\"b\" value=\"https://b.test/%" + SecretVariable + "%\" />", "<packageSourceMapping><packageSource key=\"a\"><package pattern=\"*\" /></packageSource><packageSource key=\"b\"><package pattern=\"New*\" /></packageSource></packageSourceMapping>"),
            CreateFile("<add key=\"a\" value=\"https://a.test/%" + SecretVariable + "%\" />", "<packageSourceMapping><packageSource key=\"\"><package pattern=\"*\" /></packageSource></packageSourceMapping>"),
            CreateFile("<add key=\"a\" value=\"https://a.test/%" + SecretVariable + "%\" />", "<disabledPackageSources><add key=\"a\" value=\"true\" /></disabledPackageSources>"),
        ];

        return inputs.Select((input, index) => ("nuget-config-" + index, Encoding.UTF8.GetBytes("Newtonsoft.Json\n" + input)));

        static string CreateFile(string sources, string otherSections = "") => $"<configuration><packageSources>{sources}</packageSources>{otherSections}</configuration>";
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
