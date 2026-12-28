using System.Collections.Concurrent;
using System.Net;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.NuGetPackageValidation.Rules;
using Meziantou.Framework.NuGetPackageValidation.Tests;

namespace Meziantou.Framework.NuGetPackageValidation.Fuzz;

/// <summary>
/// <list type="bullet">
/// <item>Validating a package never throws: a package, a nuspec, an assembly or a symbol file that is corrupted is reported as an error, or skipped when it is not an assembly.</item>
/// <item>Validating the same package twice gives the same errors, in the same order, and requests each URL once.</item>
/// <item>Source Link maps a document to the same URL as the reference implementation, whatever the order of the entries.</item>
/// <item>The hashes of a source file match its content, whatever its line endings.</item>
/// </list>
/// The HTTP requests never reach the network.
/// </summary>
public static class NuGetPackageValidationFuzzTargets
{
    private const string AssemblyPath = "lib/net8.0/a.dll";
    private const string SourceLink = """{ "documents": { "/_/*": "https://h/repo/*", "/_/libs/sub/*": "https://h/sub/*" } }""";

    private static readonly byte[] AssemblyWithoutEmbeddedPdb = CreateAssembly(embedPdb: false).Build().Assembly;

    private static readonly byte[][] BinaryTokens = FuzzDictionary.Binary(
        "PK\u0001\u0002", "PK\u0003\u0004", "PK\u0005\u0006", "MZ", "PE\0\0", "BSJB", "MPDB", "RSDS", "#~", "#Pdb", "#Strings", "#US", "#GUID", "#Blob",
        "v4.0.30319", "PDB v1.0", "Microsoft C/C++ MSF 7.00\r\n\u001ADS", "version\0", "/_/", "https://", ".nuspec", "lib/", "analyzers/", ".dll", ".pdb", ".resources.dll");

    private static readonly string[] NuspecTokens =
    [
        "<package>", "</package>", "<metadata>", "</metadata>", "<id>", "<version>", "<authors>", "<description>", "<icon>", "<iconUrl>", "<readme>", "<license type=\"file\">", "<license type=\"expression\">",
        "<licenseUrl>", "<projectUrl>", "<repository type=\"git\" url=\"", "\" commit=\"", "\" branch=\"", "<tags>", "<summary>", "minClientVersion=\"", "version=\"", "https://h/", "icon.png", "readme.md", "1.0.0", "MIT", " OR ", "<![CDATA[", "<!DOCTYPE ", "&amp;",
    ];

    private static readonly string[] SourceLinkTokens = ["{\"documents\":{", "\":\"", "\",\"", "\"}}", "/_/", "*", "https://h/", "\\\\", "\\u0000", "null", "#", "%", "?", " "];

    private static readonly string[] LineEndingTokens = ["\r", "\n", "\r\n", "\r\r\n"];

    [FuzzTarget("nuget-package", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetPackageSeeds))]
    [FuzzDictionary(nameof(BinaryTokens))]
    internal static void Package(ReadOnlySpan<byte> package)
    {
        var content = package.ToArray();
        Validate(content, symbolPackage: null);

        // The symbol package is as untrusted as the package
        Validate(TestAssembly.CreatePackage("", (AssemblyPath, AssemblyWithoutEmbeddedPdb)), content);
    }

    [FuzzTarget("nuget-package-assembly", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetAssemblySeeds))]
    [FuzzDictionary(nameof(BinaryTokens))]
    internal static void Assembly(ReadOnlySpan<byte> assembly)
    {
        var content = assembly.ToArray();
        var errors = Validate(TestAssembly.CreatePackage("", (AssemblyPath, content), ("lib/net8.0/fr/a.resources.dll", content)), symbolPackage: null);
        if (assembly.StartsWith("MZ"u8) && !CanReadMetadata(content))
        {
            FuzzAssert.True(errors.Any(error => error.ErrorCode == ErrorCodes.InvalidPackage && error.FileName == AssemblyPath), "The corrupted assembly is not reported");
        }
    }

    private static bool CanReadMetadata(byte[] assembly)
    {
        try
        {
            using var reader = new PEReader(new MemoryStream(assembly, writable: false));
            if (reader.HasMetadata)
            {
                _ = reader.GetMetadataReader();
            }

            return true;
        }
        catch (Exception ex) when (ex is BadImageFormatException or OverflowException or ArgumentException)
        {
            return false;
        }
    }

    [FuzzTarget("nuget-package-symbols", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetSymbolSeeds))]
    [FuzzDictionary(nameof(BinaryTokens))]
    internal static void Symbols(ReadOnlySpan<byte> pdb)
    {
        var content = pdb.ToArray();
        var errors = Validate(TestAssembly.CreatePackage("", (AssemblyPath, AssemblyWithoutEmbeddedPdb), ("lib/net8.0/a.pdb", content)), symbolPackage: null);

        // The package has the symbol file
        FuzzAssert.False(errors.Any(error => error.ErrorCode == ErrorCodes.SymbolsNotFound), "The symbol file of the package is not found");

        // The answer of a symbol server never means that the package is not valid
        errors = Validate(TestAssembly.CreatePackage("", (AssemblyPath, AssemblyWithoutEmbeddedPdb)), symbolPackage: null, symbolServerContent: content);
        FuzzAssert.False(errors.Any(error => error.ErrorCode == ErrorCodes.InvalidPackage), "The answer of the symbol server is reported as an invalid package");
    }

    [FuzzTarget("nuget-package-nuspec")]
    [FuzzSeedSource(nameof(GetNuspecSeeds))]
    [FuzzDictionary(nameof(NuspecTokens))]
    internal static void Nuspec(string nuspec)
    {
        Validate(TestAssembly.CreateArchive([("Sample.nuspec", Encoding.UTF8.GetBytes(nuspec)), ("icon.png", [0x89, 0x50, 0x4E, 0x47]), ("readme.md", [])]), symbolPackage: null);
    }

    // The path of the document, a line feed, and the Source Link data
    [FuzzTarget("nuget-package-source-link")]
    [FuzzSeedSource(nameof(GetSourceLinkSeeds))]
    [FuzzDictionary(nameof(SourceLinkTokens))]
    internal static void SourceLinkMap(string input)
    {
        var separator = input.IndexOf('\n', StringComparison.Ordinal);
        if (separator < 0)
            return;

        var document = input[..separator];
        SymbolsValidationRule.SourceLinkJson? json;
        try
        {
            json = SymbolsValidationRule.SourceLinkJson.Parse(Encoding.UTF8.GetBytes(input[(separator + 1)..]));
        }
        catch (JsonException)
        {
            return;
        }

        if (json?.Documents is null)
            return;

        var url = json.GetUrl(document);
        var reversed = new SymbolsValidationRule.SourceLinkJson { Documents = new(StringComparer.Ordinal) };
        foreach (var (key, value) in json.Documents.Reverse())
        {
            reversed.Documents.Add(key, value);
        }

        FuzzAssert.Equal(url, reversed.GetUrl(document), "The URL depends on the order of the entries");
        if (TryGetExpectedUrl(json.Documents, document, out var expectedUrl))
        {
            FuzzAssert.Equal(expectedUrl, url, "The URL is not the one of the reference implementation");
        }
    }

    [FuzzTarget("nuget-package-source-file-hashes")]
    [FuzzSeedSource(nameof(GetSourceFileSeeds))]
    [FuzzDictionary(nameof(LineEndingTokens))]
    internal static void SourceFile(ReadOnlySpan<byte> content)
    {
        CheckHashes(new SourceFileHashes(content), content);

        // A download gives the content in blocks, which can split a line ending
        using var stream = new MemoryStream(content.ToArray());
        CheckHashes(SourceFileHashes.ComputeAsync(stream, maxSize: content.Length + 1, CancellationToken.None, bufferSize: 1 + (content.Length % 7)).GetAwaiter().GetResult(), content);
    }

    private static void CheckHashes(SourceFileHashes hashes, ReadOnlySpan<byte> content)
    {
        var text = Encoding.Latin1.GetString(content);
        var lf = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var crlf = lf.Replace("\n", "\r\n", StringComparison.Ordinal);
        foreach (var variant in new[] { text, lf, crlf })
        {
            var bytes = Encoding.Latin1.GetBytes(variant);
#pragma warning disable CA5350 // The compiler can use SHA-1 to identify the source files
            FuzzAssert.True(hashes.MatchSha1(SHA1.HashData(bytes)), "The SHA-1 hash does not match");
#pragma warning restore CA5350
            FuzzAssert.True(hashes.MatchSha256(SHA256.HashData(bytes)), "The SHA-256 hash does not match");
        }

        FuzzAssert.False(hashes.MatchSha256(SHA256.HashData([.. content, 0])), "The hash of another content matches");
    }

    private static IReadOnlyCollection<NuGetPackageValidationError> Validate(byte[] package, byte[]? symbolPackage, byte[]? symbolServerContent = null)
    {
        var errors = ValidateOnce(package, symbolPackage, symbolServerContent);
        FuzzAssert.Equal(Format(errors), Format(ValidateOnce(package, symbolPackage, symbolServerContent)), "Validating the same package twice gives different errors");

        // Downloading fewer source files reports fewer errors, but no other error
        var remainingErrors = errors.Select(error => error.ToString()).ToList();
        foreach (var error in ValidateOnce(package, symbolPackage, symbolServerContent, maxSourceFilesPerAssembly: 1))
        {
            FuzzAssert.True(remainingErrors.Remove(error.ToString()), "Validating one source file gives an error that validating all of them does not give");
        }

        return errors;

        static string Format(IReadOnlyCollection<NuGetPackageValidationError> errors) => string.Join('\n', errors.Select(error => error.ToString()));
    }

    private static IReadOnlyCollection<NuGetPackageValidationError> ValidateOnce(byte[] package, byte[]? symbolPackage, byte[]? symbolServerContent, int? maxSourceFilesPerAssembly = null)
    {
        using var handler = new OfflineHandler(symbolServerContent);
        using var httpClient = new HttpClient(handler, disposeHandler: false);
        var options = new NuGetPackageValidationOptions { HttpClient = httpClient, MaxSourceFilesPerAssembly = maxSourceFilesPerAssembly };
        foreach (var rule in NuGetPackageValidationRules.Default)
        {
            options.Rules.Add(rule);
        }

        options.Rules.Add(NuGetPackageValidationRules.RepositoryBranchMustBeSet);
        options.Rules.Add(NuGetPackageValidationRules.PackageIdAvailableOnNuGetOrg);
        using var packageStream = new MemoryStream(package, writable: false);
        using var symbolPackageStream = symbolPackage is null ? null : new MemoryStream(symbolPackage, writable: false);
        var errors = NuGetPackageValidator.ValidateAsync(packageStream, symbolPackageStream, options).GetAwaiter().GetResult().Errors;

        foreach (var error in errors)
        {
            FuzzAssert.False(string.IsNullOrEmpty(error.Message), "An error has no message");
            FuzzAssert.False(error.ErrorCode is <= ErrorCodes.FileNotFound or > ErrorCodes.TagsTooLong, "The error code is not known");
        }

        // The project URL and the repository URL can also be the URL of a source file
        foreach (var requests in handler.SourceFileRequests.GroupBy(url => url, StringComparer.Ordinal))
        {
            FuzzAssert.True(requests.Count() <= 3, $"The URL {FuzzText.Escape(requests.Key)} is requested {requests.Count()} times");
        }

        return errors;
    }

    /// <summary>Maps a document as SourceLinkMap does (https://github.com/dotnet/sourcelink), which rejects the maps that do not follow the specification.</summary>
    private static bool TryGetExpectedUrl(Dictionary<string, string?> documents, string document, out string? url)
    {
        url = null;
        if (document.Contains('*', StringComparison.Ordinal))
            return false;

        var bestLength = -1;
        foreach (var (key, value) in documents)
        {
            var isPrefix = key.EndsWith('*', StringComparison.Ordinal);
            var path = isPrefix ? key[..^1] : key;
            var urlWildcards = value?.Count(c => c == '*');
            if (value is null || key.Length == 0 || path.Contains('*', StringComparison.Ordinal) || urlWildcards > 1 || (urlWildcards == 1 && !isPrefix))
                return false;

            // The result depends on the order of the entries when their paths only differ by their case
            if (documents.Keys.Any(other => !ReferenceEquals(other, key) && string.Equals(other.TrimEnd('*'), path, StringComparison.OrdinalIgnoreCase)))
                return false;

            var isMatch = isPrefix ? document.StartsWith(path, StringComparison.OrdinalIgnoreCase) : string.Equals(document, path, StringComparison.OrdinalIgnoreCase);
            if (isMatch && path.Length > bestLength)
            {
                bestLength = path.Length;
                url = isPrefix ? value.Replace("*", string.Join('/', document[path.Length..].Split('/', '\\').Select(Uri.EscapeDataString)), StringComparison.Ordinal) : value;
            }
        }

        return true;
    }

    private static TestAssembly CreateAssembly(bool embedPdb) => new()
    {
        EmbedPdb = embedPdb,
        DebuggableAttribute = [1, 0, 2, 0, 0, 0, 0, 0],
        SourceLink = SourceLink,
        Documents =
        [
            TestAssembly.Document.Create("/_/a.cs", OfflineHandler.SourceFileContent),
            TestAssembly.Document.Create("/_/libs/sub/b#1.cs", "another content"),
            TestAssembly.Document.Create("/_/missing.cs", ""),
            TestAssembly.Document.Create("C:\\src\\c.cs", ""),
        ],
    };

    private static IEnumerable<(string Name, byte[] Data)> GetPackageSeeds()
    {
        foreach (var name in new[] { "Debug", "Release_Deterministic_Embedded", "Release_Deterministic_Pdb_Full", "Release_Icon" })
        {
            using var resource = FuzzResources.Open(typeof(NuGetPackageValidationFuzzTargets).Assembly, name + ".nupkg");
            using var content = new MemoryStream();
            resource.CopyTo(content);
            yield return (name, content.ToArray());
        }

        var (assembly, pdb) = CreateAssembly(embedPdb: false).Build();
        yield return ("generated", TestAssembly.CreatePackage("    <icon>icon.png</icon>\n    <readme>readme.md</readme>", (AssemblyPath, assembly), ("lib/net8.0/a.pdb", pdb), ("analyzers/dotnet/cs/a.dll", assembly), ("icon.png", [0x89, 0x50, 0x4E, 0x47])));
        yield return ("symbols", TestAssembly.CreatePackage("", ("lib/net8.0/a.pdb", pdb)));
        yield return ("no-nuspec", TestAssembly.CreateArchive([("readme.md", [])]));
        yield return ("not-a-zip", [1, 2, 3]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAssemblySeeds()
    {
        yield return ("embedded-pdb", CreateAssembly(embedPdb: true).Build().Assembly);
        yield return ("portable-pdb", AssemblyWithoutEmbeddedPdb);
        yield return ("satellite", new TestAssembly { Culture = "fr" }.Build().Assembly);
        yield return ("two-booleans", new TestAssembly { DebuggableAttribute = [1, 0, 0, 1, 0, 0] }.Build().Assembly);
        yield return ("debug", new TestAssembly { DebuggableAttribute = [1, 0, 7, 1, 0, 0, 0, 0] }.Build().Assembly);
        yield return ("truncated", AssemblyWithoutEmbeddedPdb[..600]);
        yield return ("not-a-pe-file", "This is not a PE file"u8.ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSymbolSeeds()
    {
        yield return ("portable-pdb", CreateAssembly(embedPdb: false).Build().Pdb);
        yield return ("another-assembly", new TestAssembly { SourceLink = "[]", CompilerVersion = null, Documents = [TestAssembly.Document.Create("/_/a.fs", "") with { Language = TestAssembly.FSharp }] }.Build().Pdb);
        yield return ("windows-pdb", "Microsoft C/C++ MSF 7.00\r\n\u001ADS\0\0\0"u8.ToArray());
        yield return ("empty", []);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNuspecSeeds()
    {
        yield return FuzzSeed.FromText("complete", """
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
              <metadata minClientVersion="3.0">
                <id>Sample</id>
                <version>1.0.0-preview.1+build</version>
                <authors>Sample author</authors>
                <license type="expression">MIT OR Apache-2.0</license>
                <licenseUrl>https://licenses.nuget.org/MIT</licenseUrl>
                <icon>icon.png</icon>
                <readme>readme.md</readme>
                <projectUrl>https://h/project</projectUrl>
                <description>Package Description</description>
                <summary>Summary</summary>
                <tags>a b</tags>
                <repository type="git" url="https://h/repo.git" branch="main" commit="0123456789" />
              </metadata>
            </package>
            """);
        yield return FuzzSeed.FromText("files", """<package><metadata><id>a</id><version>1</version><license type="file">license.txt</license><icon>missing.jpg</icon><readme>missing.md</readme></metadata></package>""");
        yield return FuzzSeed.FromText("deprecated", """<package><metadata><id>a</id><version>1.0</version><licenseUrl>https://h/</licenseUrl><iconUrl>https://h/</iconUrl></metadata></package>""");
        yield return FuzzSeed.FromText("no-metadata", "<package />");
        yield return FuzzSeed.FromText("invalid-version", "<package><metadata><id>a</id><version>abc</version></metadata></package>");
        yield return FuzzSeed.FromText("not-xml", "This is not XML");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSourceLinkSeeds()
    {
        yield return FuzzSeed.FromText("submodule", "/_/libs/sub/b.cs\n" + SourceLink);
        yield return FuzzSeed.FromText("special-characters", "/_/a b#c%.cs\n" + SourceLink);
        yield return FuzzSeed.FromText("windows", "c:\\src\\a.cs\n" + """{"documents":{"C:\\SRC\\*":"https://h/?path=*&v=1","C:\\src\\a.cs":"https://h/a"}}""");
        yield return FuzzSeed.FromText("suffix", "/_/a.g.cs\n" + """{"documents":{"/_/*.g.cs":"https://h/generated/*","/_/*":"https://h/*","**":"https://h/*","/_/a*":null}}""");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSourceFileSeeds()
    {
        yield return ("lf", "a\nb\n"u8.ToArray());
        yield return ("crlf", "a\r\nb"u8.ToArray());
        yield return ("mixed", "\n\r\r\n\r\ra\r"u8.ToArray());
        yield return ("no-line-ending", "a"u8.ToArray());
    }

    /// <summary>Answers the requests without using the network.</summary>
    private sealed class OfflineHandler(byte[]? symbolServerContent) : HttpMessageHandler
    {
        public const string SourceFileContent = "class A\n{\n}\n";

        public ConcurrentQueue<string> SourceFileRequests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // The symbol servers are queried once for each assembly
            var uri = request.RequestUri!;
            if (uri.Host is not ("msdl.microsoft.com" or "symbols.nuget.org"))
            {
                SourceFileRequests.Enqueue(uri.AbsoluteUri);
            }
            else if (symbolServerContent is not null)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(symbolServerContent) });
            }

            return Task.FromResult(uri.AbsolutePath.Contains("missing", StringComparison.Ordinal) || uri.Host is not "h"
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SourceFileContent) });
        }
    }
}
