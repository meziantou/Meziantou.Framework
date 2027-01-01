using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Meziantou.Framework.JavaScriptEngine.Intl.Data;

namespace Meziantou.Framework.Globalization.Data.Generator.Cldr;

/// <summary>Generates src/Meziantou.Framework.JavaScriptEngine/Intl/Data/{locales,supplemental,collation}.bin and CldrData.g.cs, and the CLDR test files of the tests.</summary>
internal static class CldrGenerator
{
    public static string GetCldrJsonUrl(string version) => $"https://github.com/unicode-org/cldr-json/releases/download/{version}/cldr-{version}-json-full.zip";

    public static string GetCldrCommonUrl(string version) => $"https://unicode.org/Public/cldr/{version}/cldr-common-{version}.zip";

    public static string GetPropListUrl(string version) => $"https://www.unicode.org/Public/{version}/ucd/PropList.txt";

    /// <summary>Gets the version of the cldr-common archive of a release tag of unicode-org/cldr ("release-48-2" -> "48.2", "release-49" -> "49").</summary>
    public static string GetCldrCommonVersion(string tag)
    {
        if (!tag.StartsWith("release-", StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected CLDR release tag: " + tag);

        return tag["release-".Length..].Replace('-', '.');
    }

    /// <summary>Gets the version of UCA (and of the UCD it is built on) of a cldr-common archive.</summary>
    public static string GetUcaVersion(byte[] commonArchive)
    {
        using var zip = new ZipArchive(new MemoryStream(commonArchive), ZipArchiveMode.Read);
        return CollationGenerator.GetUcaVersion(CollationGenerator.ReadEntry(zip, "common/uca/allkeys_CLDR.txt"));
    }

    public static async Task<int> RunAsync(FullPath root, JsonObject pins, FullPath downloadCache)
    {
        var jsonVersion = (string)pins["cldr-json"]!["version"]!;
        var commonVersion = (string)pins["cldr-common"]!["version"]!;
        var ucdVersion = (string)pins["ucd"]!["version"]!;
        Console.WriteLine($"cldr-json {jsonVersion}, cldr-common {commonVersion}, UCD {ucdVersion}");

        var stopwatch = Stopwatch.StartNew();
        var jsonArchive = await Downloads.DownloadCachedAsync(GetCldrJsonUrl(jsonVersion), (string)pins["cldr-json"]!["sha256"]!, downloadCache);
        var commonArchive = await Downloads.DownloadCachedAsync(GetCldrCommonUrl(commonVersion), (string)pins["cldr-common"]!["sha256"]!, downloadCache);
        var propList = Encoding.UTF8.GetString(await Downloads.DownloadCachedAsync(GetPropListUrl(ucdVersion), (string)pins["ucd"]!["sha256"]!, downloadCache));

        var source = new CldrJsonSource(jsonArchive);
        TreeTable rootNumbers;
        List<string> regions;
        using (var common = new ZipArchive(new MemoryStream(commonArchive), ZipArchiveMode.Read))
        {
            rootNumbers = LocaleDataGenerator.ReadRootNumbers(common);
            regions = SupplementalGenerator.ReadRegularRegions(common);
        }

        var supplementalChunks = SupplementalGenerator.Build(source, regions);
        var supplementalFile = ChunkedFileWriter.Write(supplementalChunks);
        var supplemental = new CldrSupplemental(CldrChunkedFile.FromBytes(supplementalFile));
        Console.WriteLine($"Supplemental data: {stopwatch.Elapsed}");

        var locales = new LocaleSet(source, supplemental.LikelySubtags);
        Console.WriteLine($"{locales.Locales.Count} locales, {locales.Aliases.Count} aliases");
        var localeGenerator = new LocaleDataGenerator(source, locales, rootNumbers);
        // The locale data is stored, not compressed: the runtime reads it in place, from the memory of the assembly
        var localeChunks = localeGenerator.Build();
        var localesFile = ChunkedFileWriter.Write(localeChunks, stored: true);
        Console.WriteLine($"Locale data: {stopwatch.Elapsed}, {localeGenerator.MissingInChildCount} values of a parent missing in the resolved data of a child");

        // The parents of the collations: the collations use truncation inheritance (zh-Hant inherits zh, as in ICU), except
        // the parentLocales of the "collations" component and the main parentLocales to a locale other than the root of
        // the locales without a script subtag (nb -> no, es-MX -> es-419)
        var collationParents = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var parents = source.Read("cldr-core/supplemental/parentLocales.json"))
        {
            var parentLocales = parents.RootElement.GetProperty("supplemental").GetProperty("parentLocales");
            foreach (var property in parentLocales.GetProperty("parentLocale").EnumerateObject())
            {
                var parent = property.Value.GetString()!;
                if (parent is not "und" && !LanguageId.Parse(property.Name).HasScript)
                {
                    collationParents[property.Name] = parent;
                }
            }

            foreach (var property in parentLocales.GetProperty("collations").EnumerateObject())
            {
                collationParents[property.Name] = property.Value.GetString()!;
            }
        }

        List<byte[]> collationChunks;
        string ucaVersion;
        using (var common = new ZipArchive(new MemoryStream(commonArchive), ZipArchiveMode.Read))
        {
            collationChunks = CollationGenerator.Build(common, propList, locales, collationParents, out ucaVersion);
        }

        if (!string.Equals(ucaVersion, ucdVersion, StringComparison.Ordinal))
            throw new InvalidDataException($"The UCA version of allkeys_CLDR.txt ({ucaVersion}) differs from the pinned UCD ({ucdVersion}): run with --update");

        var collationFile = ChunkedFileWriter.Write(collationChunks);
        Console.WriteLine($"Collation data: {stopwatch.Elapsed}");

        // The runtime must resolve the same values as cldr-json
        var data = new CldrData(CldrChunkedFile.FromBytes(localesFile), CldrChunkedFile.FromBytes(supplementalFile), CldrChunkedFile.FromBytes(collationFile));
        var errors = localeGenerator.Verify(data.Locales);
        Console.WriteLine($"Verification: {errors} errors, {stopwatch.Elapsed}");
        if (errors > 0)
            return 3;

        _ = data.Collation.Root;

        var outputDirectory = root / "src" / "Meziantou.Framework.JavaScriptEngine" / "Intl" / "Data";
        var updated = false;
        updated |= await WriteIfChangedAsync(outputDirectory / "locales.bin", localeChunks, localesFile);
        updated |= await WriteIfChangedAsync(outputDirectory / "supplemental.bin", supplementalChunks, supplementalFile);
        updated |= await WriteIfChangedAsync(outputDirectory / "collation.bin", collationChunks, collationFile);
        Console.WriteLine($"locales.bin: {localesFile.Length} bytes ({localeChunks.Count} chunks, {localeChunks.Sum(chunk => (long)chunk.Length)} bytes uncompressed)");
        var compressedLocales = CldrChunkedFile.FromBytes(localesFile);
        foreach (var group in Enumerable.Range(0, localeChunks.Count).GroupBy(index => localeGenerator.ChunkCategories[index]))
        {
            Console.WriteLine($"  {group.Key?.ToString() ?? "Index"}: {group.Sum(compressedLocales.GetCompressedChunkLength)} bytes ({group.Sum(index => (long)localeChunks[index].Length)} bytes uncompressed)");
        }

        Console.WriteLine($"supplemental.bin: {supplementalFile.Length} bytes ({supplementalChunks.Sum(chunk => (long)chunk.Length)} bytes uncompressed)");
        Console.WriteLine($"collation.bin: {collationFile.Length} bytes ({collationChunks.Sum(chunk => (long)chunk.Length)} bytes uncompressed)");

        var versionFile = $$"""
            // <auto-generated/>
            // Generated by tools/Meziantou.Framework.Globalization.Data.Generator from data-versions.json
            namespace Meziantou.Framework.JavaScriptEngine.Intl.Data;

            internal sealed partial class CldrData
            {
                /// <summary>The release of cldr-json of the locale and supplemental data.</summary>
                public const string EmbeddedCldrJsonVersion = "{{jsonVersion}}";

                /// <summary>The release of CLDR (cldr-common) of the collation data.</summary>
                public const string EmbeddedCldrVersion = "{{commonVersion}}";

                /// <summary>The version of UCA of the root collation, and of the UCD of its implicit weights.</summary>
                public const string EmbeddedUcaVersion = "{{ucaVersion}}";
            }

            """;
        var versionFilePath = outputDirectory / "CldrData.g.cs";
        if (!File.Exists(versionFilePath) || (await File.ReadAllTextAsync(versionFilePath)).ReplaceLineEndings("\n") != versionFile)
        {
            await File.WriteAllTextAsync(versionFilePath, versionFile);
            updated = true;
        }

        using (var common = new ZipArchive(new MemoryStream(commonArchive), ZipArchiveMode.Read))
        {
            updated |= await UpdateTestDataAsync(root, common);
        }

        updated |= await PluralRulesGenerator.RunAsync(root, source, jsonVersion);
        updated |= await WritePackagesAsync(root, source, regions, localeGenerator, jsonVersion);

        return updated ? 1 : 0;
    }

    /// <summary>
    /// The data of the Meziantou.Framework.Globalization.* packages: each one embeds the categories of the locale data and
    /// the sections of the supplemental data that it uses, so that an application pays only for the features it uses
    /// (the trimmer does not remove embedded resources). The likely subtags are always written: the locale fallback uses them.
    /// </summary>
    private static readonly (string Package, CldrCategory[] Categories, string[] Sections, Dictionary<CldrCategory, Func<string, bool>>? Filters)[] Packages =
    [
        ("Meziantou.Framework.Globalization.Lists", [CldrCategory.Misc], ["aliases"], null),
        ("Meziantou.Framework.Globalization.DisplayNames", [CldrCategory.DisplayNames, CldrCategory.Currencies], ["aliases"], new()
        {
            // The names of the currencies, without their symbols and their plural forms ("US dollars")
            [CldrCategory.Currencies] = static path => path.EndsWith("/displayName", StringComparison.Ordinal),
        }),
        ("Meziantou.Framework.Globalization.Units", [CldrCategory.Numbers, CldrCategory.Units, CldrCategory.Misc], ["aliases", "numberingSystems"], null),
        ("Meziantou.Framework.Globalization.RelativeTime", [CldrCategory.Numbers, CldrCategory.Fields], ["aliases", "numberingSystems"], null),
        ("Meziantou.Framework.Globalization.Locales", [CldrCategory.Numbers], ["aliases", "bcp47", "calendarPreferenceData", "numberingSystems", "scriptMetadata", "timeData", "validity", "weekData"], null),
        ("Meziantou.Framework.Globalization.Dates", [CldrCategory.Numbers, CldrCategory.Gregorian, CldrCategory.TimeZoneNames, CldrCategory.Fields, CldrCategory.DisplayNames], ["aliases", "bcp47", "calendarData", "calendarPreferenceData", "dayPeriods", "metaZones", "numberingSystems", "primaryZones", "timeData", "validity", "weekData"], new()
        {
            // The names of the regions (the location formats of the time zone names: "France Time"), and the names of the fields (appendItems)
            [CldrCategory.DisplayNames] = static path => path.StartsWith("territories/", StringComparison.Ordinal),
            [CldrCategory.Fields] = static path => path.EndsWith("/displayName", StringComparison.Ordinal),
        }),
    ];

    /// <summary>The packages that embed the time zone database (tzdb.bin, the same file as the engine).</summary>
    public static readonly string[] TimeZonePackages = ["Meziantou.Framework.Globalization.Dates", "Meziantou.Framework.Globalization.Locales", "Meziantou.Framework.Temporal"];

    private static async Task<bool> WritePackagesAsync(FullPath root, CldrJsonSource source, List<string> regions, LocaleDataGenerator localeGenerator, string jsonVersion)
    {
        var updated = false;
        foreach (var (package, categories, sections, filters) in Packages)
        {
            var projectDirectory = root / "src" / package;
            if (!Directory.Exists(projectDirectory))
                throw new DirectoryNotFoundException("The project of the package does not exist: " + projectDirectory);

            var localeChunks = localeGenerator.Build(categories, out _, filters);
            var localesFile = ChunkedFileWriter.Write(localeChunks, stored: true);
            var supplementalChunks = SupplementalGenerator.Build(source, regions, sections);
            var supplementalFile = ChunkedFileWriter.Write(supplementalChunks);

            // The package must resolve the same values as cldr-json
            var supplemental = new CldrSupplemental(CldrChunkedFile.FromBytes(supplementalFile));
            var localeData = new CldrLocaleData(CldrChunkedFile.FromBytes(localesFile), () => supplemental);
            var errors = localeGenerator.Verify(localeData, categories, filters);
            if (errors > 0)
                throw new InvalidDataException($"{package}: {errors} values differ from cldr-json");

            updated |= await WriteIfChangedAsync(projectDirectory / "Data" / "locales.bin", localeChunks, localesFile);
            updated |= await WriteIfChangedAsync(projectDirectory / "Data" / "supplemental.bin", supplementalChunks, supplementalFile);
            Console.WriteLine($"{package}: locales.bin {localesFile.Length} bytes, supplemental.bin {supplementalFile.Length} bytes");

            var versionFile = $$"""
                // <auto-generated/>
                // Generated by tools/Meziantou.Framework.Globalization.Data.Generator from data-versions.json
                namespace Meziantou.Framework.Globalization.Cldr;

                internal static partial class CldrPackageData
                {
                    /// <summary>The release of cldr-json of the data embedded in the package.</summary>
                    public const string CldrVersion = "{{jsonVersion}}";
                }

                """;
            var versionFilePath = projectDirectory / "Data" / "CldrPackageData.g.cs";
            if (!File.Exists(versionFilePath) || (await File.ReadAllTextAsync(versionFilePath)).ReplaceLineEndings("\n") != versionFile)
            {
                await File.WriteAllTextAsync(versionFilePath, versionFile);
                Console.WriteLine($"Updated {versionFilePath}");
                updated = true;
            }
        }

        return updated;
    }

    // The conformance tests of Meziantou.Framework.JavaScriptEngine.Tests compare the data with the test files of the same CLDR release
    private static async Task<bool> UpdateTestDataAsync(FullPath root, ZipArchive common)
    {
        var outputDirectory = root / "tests" / "Meziantou.Framework.JavaScriptEngine.Tests" / "Intl" / "TestData";
        var updated = false;
        foreach (var name in (string[])["common/uca/CollationTest_CLDR_NON_IGNORABLE_SHORT.txt", "common/uca/CollationTest_CLDR_SHIFTED_SHORT.txt", "common/testData/localeIdentifiers/likelySubtags.txt"])
        {
            var entry = common.GetEntry(name) ?? throw new FileNotFoundException("Missing file in the CLDR archive: " + name);
            byte[] content;
            await using (var entryStream = await entry.OpenAsync())
            {
                using var buffer = new MemoryStream();
                await entryStream.CopyToAsync(buffer);
                content = buffer.ToArray();
            }

            var path = outputDirectory / (Path.GetFileName(name) + ".gz");
            if (File.Exists(path))
            {
                await using var file = File.OpenRead(path);
                await using var gzip = new GZipStream(file, CompressionMode.Decompress);
                using var existing = new MemoryStream();
                await gzip.CopyToAsync(existing);
                if (existing.ToArray().AsSpan().SequenceEqual(content))
                    continue;
            }

            using (var output = new MemoryStream())
            {
                await using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
                {
                    await gzip.WriteAsync(content);
                }

                await File.WriteAllBytesAsync(path, output.ToArray());
            }

            Console.WriteLine($"Updated {path}");
            updated = true;
        }

        return updated;
    }

    private static async Task<bool> WriteIfChangedAsync(FullPath path, IReadOnlyList<byte[]> chunks, byte[] content)
    {
        if (ChunkedFileWriter.IsSameContent(path, chunks, content))
            return false;

        Directory.CreateDirectory(path.Parent);
        await File.WriteAllBytesAsync(path, content);
        Console.WriteLine($"Updated {path} ({content.Length} bytes)");
        return true;
    }
}
