#pragma warning disable MA0004 // Use Task.ConfigureAwait
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Meziantou.Framework.Globalization.Data.Generator.Icu;

/// <summary>The latest release of ICU, and the releases of the CLDR that have its data.</summary>
internal sealed class IcuRelease
{
    private const string DigestPrefix = "sha256:";

    private readonly JsonArray _assets;

    private IcuRelease(string version, Version cldrVersion, string cldrJsonVersion, JsonArray assets)
    {
        Version = version;
        CldrTag = "release-" + (cldrVersion.Minor == 0 ? $"{cldrVersion.Major}" : $"{cldrVersion.Major}-{cldrVersion.Minor}");
        CldrJsonVersion = cldrJsonVersion;
        _assets = assets;
    }

    public string Version { get; }

    /// <summary>Gets the tag of unicode-org/cldr, such as "release-48-2".</summary>
    public string CldrTag { get; }

    /// <summary>Gets the version of unicode-org/cldr-json, such as "48.2.3".</summary>
    public string CldrJsonVersion { get; }

    public static string GetDownloadUrl(string version, string fileName) => $"https://github.com/unicode-org/icu/releases/download/release-{version}/{fileName}";

    public static async Task<IcuRelease> GetLatestAsync()
    {
        const string TagPrefix = "release-";
        var release = JsonNode.Parse(await SharedHttpClient.InstanceWithAutoRedirect.GetStringAsync("https://api.github.com/repos/unicode-org/icu/releases/latest"))!;
        var tag = (string)release["tag_name"]!;
        if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected ICU release tag: " + tag);

        // The data of ICU has only the major version of the CLDR ("48" for 48.2): the exact one is the version of the tools that convert the CLDR
        var pom = XDocument.Parse(await SharedHttpClient.InstanceWithAutoRedirect.GetStringAsync($"https://raw.githubusercontent.com/unicode-org/icu/{tag}/tools/cldr/cldr-to-icu/pom.xml"));
        var cldrVersion = System.Version.Parse(pom.Descendants().Single(element => element.Name.LocalName == "cldr-code.version").Value);

        // cldr-json has its own patch versions for the same release of the CLDR
        var cldrJsonReleases = JsonNode.Parse(await SharedHttpClient.InstanceWithAutoRedirect.GetStringAsync("https://api.github.com/repos/unicode-org/cldr-json/releases?per_page=100"))!.AsArray();
        var cldrJsonVersion = cldrJsonReleases
            .Where(item => !(bool)item!["prerelease"]!)
            .Select(item => System.Version.TryParse((string)item!["tag_name"]!, out var version) ? version : null)
            .Where(version => version is not null && version.Major == cldrVersion.Major && version.Minor == cldrVersion.Minor)
            .Max() ?? throw new InvalidDataException($"cldr-json has no release for CLDR {cldrVersion}, the version of ICU {tag}");

        return new IcuRelease(tag[TagPrefix.Length..], cldrVersion, cldrJsonVersion.ToString(), release["assets"]!.AsArray());
    }

    /// <summary>Moves the pin of ICU to this release.</summary>
    /// <returns><see langword="true"/> when the pin changed.</returns>
    public bool UpdatePin(JsonObject pins)
    {
        var pin = pins["icu"]!.AsObject();
        if ((string)pin["version"]! == Version && (string)pin["cldr"]! == CldrJsonVersion)
            return false;

        Console.WriteLine($"Moving icu from {pin["version"]} (CLDR {pin["cldr"]}) to {Version} (CLDR {CldrJsonVersion})");

        // The names have the version of the compiler or of the distribution, which changes between the releases
        pin["windows"] = GetBinaries("-Win64-", ".zip");
        pin["linux"] = GetBinaries("-Ubuntu", "-x64.tgz");
        pin["version"] = Version;
        pin["cldr"] = CldrJsonVersion;
        return true;
    }

    private JsonObject GetBinaries(string platform, string suffix)
    {
        var asset = _assets.Single(asset => (string)asset!["name"]! is var name && name.StartsWith("icu4c-" + Version + platform, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal))!;
        var digest = (string?)asset["digest"];
        if (digest is null || !digest.StartsWith(DigestPrefix, StringComparison.Ordinal))
            throw new InvalidDataException($"The SHA-256 of {asset["name"]} is missing");

        return new JsonObject { ["file"] = (string)asset["name"]!, ["sha256"] = digest[DigestPrefix.Length..] };
    }
}
