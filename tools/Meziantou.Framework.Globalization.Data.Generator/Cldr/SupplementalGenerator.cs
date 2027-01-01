using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using Meziantou.Framework.JavaScriptEngine.Intl.Data;

namespace Meziantou.Framework.Globalization.Data.Generator.Cldr;

/// <summary>
/// Builds supplemental.bin (read by CldrSupplemental): one data tree per section, each in its own chunk, and the likely
/// subtags in a chunk of their own (read by LikelySubtags).
/// </summary>
internal static class SupplementalGenerator
{
    /// <param name="source">The cldr-json archive.</param>
    /// <param name="regions">The regular regions (see <see cref="ReadRegularRegions"/>).</param>
    /// <param name="sectionNames">The sections to write (the data of a package), or null for all of them.</param>
    public static List<byte[]> Build(CldrJsonSource source, IReadOnlyCollection<string> regions, IReadOnlyCollection<string>? sectionNames = null)
    {
        var sections = new SortedDictionary<string, TreeTable>(StringComparer.Ordinal)
        {
            ["aliases"] = SimplifyAliases(Read(source, "aliases.json", "metadata", "alias")),
            ["currencyData"] = CurrencyData(source),
            ["timeData"] = Read(source, "timeData.json", "timeData"),
            ["weekData"] = Read(source, "weekData.json", "weekData"),
            ["calendarPreferenceData"] = Read(source, "calendarPreferenceData.json", "calendarPreferenceData"),
            ["calendarData"] = Read(source, "calendarData.json", "calendarData"),
            ["numberingSystems"] = Read(source, "numberingSystems.json", "numberingSystems"),
            ["metaZones"] = MetaZones(source),
            ["dayPeriods"] = Read(source, "dayPeriods.json", "dayPeriodRuleSet"),
            ["primaryZones"] = Read(source, "primaryZones.json", "primaryZones"),
            ["bcp47"] = Bcp47(source),
            ["scriptMetadata"] = ScriptMetadata(source),
            ["validity"] = Validity(regions),
        };

        if (sectionNames is not null)
        {
            foreach (var name in sections.Keys.ToList())
            {
                if (!sectionNames.Contains(name))
                {
                    sections.Remove(name);
                }
            }
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in sections.Values)
        {
            section.CollectKeys(keys);
        }

        var treeKeys = new TreeKeys(keys);
        var chunks = new List<byte[]> { Array.Empty<byte>() };
        var header = new BinaryBuffer();
        treeKeys.Write(header);
        header.WriteVarUInt(sections.Count);
        foreach (var (name, section) in sections)
        {
            var writer = new TreeChunkWriter(treeKeys);
            var table = writer.AddTable(section);
            header.WriteString(name);
            header.WriteVarUInt(chunks.Count);
            header.WriteVarUInt(table);
            chunks.Add(writer.ToArray());
        }

        // The likely subtags are most of the keys: they have their own format, so that the keys of the other sections are
        // smaller and they are stored as language-script-region (most values extend their key)
        header.WriteVarUInt(chunks.Count);
        chunks.Add(BuildLikelySubtags(Read(source, "likelySubtags.json", "likelySubtags")));

        chunks[0] = header.ToArray();
        return chunks;
    }

    private static byte[] BuildLikelySubtags(TreeTable table)
    {
        var entries = new List<(string Key, string Language, string Script, string Region)>();
        foreach (var (key, value) in table.Entries)
        {
            var parts = ((string)value).Split('-');
            if (parts.Length != 3 || !Ascii.IsValid(key) || key.Length > byte.MaxValue)
                throw new InvalidDataException($"Unexpected likely subtags: {key} = {value}");

            entries.Add((key, parts[0], parts[1], parts[2]));
        }

        entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        var languages = entries.Where(entry => entry.Language != GetLanguage(entry.Key)).Select(entry => entry.Language).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var scripts = entries.Select(entry => entry.Script).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var regions = entries.Select(entry => entry.Region).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        var output = new BinaryBuffer();
        output.WriteVarUInt(entries.Count);
        foreach (var list in (List<string>[])[languages, scripts, regions])
        {
            output.WriteVarUInt(list.Count);
            foreach (var item in list)
            {
                output.WriteString(item);
            }
        }

        // The keys, then the values: Deflate compresses the two streams better than the interleaved fields
        var keys = new BinaryBuffer();
        var values = new BinaryBuffer();
        var previous = "";
        foreach (var (key, language, script, region) in entries)
        {
            var prefix = 0;
            while (prefix < Math.Min(key.Length, previous.Length) && key[prefix] == previous[prefix])
            {
                prefix++;
            }

            keys.WriteByte((byte)prefix);
            keys.WriteString(key[prefix..]);
            values.WriteVarUInt(language == GetLanguage(key) ? 0 : languages.BinarySearch(language, StringComparer.Ordinal) + 1);
            values.WriteVarUInt(scripts.BinarySearch(script, StringComparer.Ordinal));
            values.WriteVarUInt(regions.BinarySearch(region, StringComparer.Ordinal));
            previous = key;
        }

        output.WriteVarUInt(keys.Length);
        output.WriteBytes(keys.ToArray());
        output.WriteBytes(values.ToArray());

        // The runtime must read the same entries
        var bytes = output.ToArray();
        var likely = new LikelySubtags(bytes);
        if (likely.Count != entries.Count)
            throw new InvalidDataException("The likely subtags differ");

        for (var i = 0; i < entries.Count; i++)
        {
            var (key, value) = likely.GetEntry(i);
            if (key != entries[i].Key || value != new LanguageId(entries[i].Language, entries[i].Script, entries[i].Region))
                throw new InvalidDataException("The likely subtags differ: " + entries[i].Key);
        }

        return bytes;

        static string GetLanguage(string key) => key.Split('-')[0];
    }

    private static TreeTable Read(CldrJsonSource source, string fileName, params string[] path)
    {
        using var document = source.Read("cldr-core/supplemental/" + fileName);
        var element = document.RootElement.GetProperty("supplemental");
        foreach (var segment in path)
        {
            element = element.GetProperty(segment);
        }

        return (TreeTable)CldrJsonSource.ToTree(element);
    }

    // { "_reason": "deprecated", "_replacement": "he" } -> "he"
    private static TreeTable SimplifyAliases(TreeTable table)
    {
        var result = new TreeTable();
        foreach (var (key, value) in table.Entries)
        {
            var child = (TreeTable)value;
            result[key] = child.TryGetValue("_replacement", out var replacement) ? replacement : SimplifyAliases(child);
        }

        return result;
    }

    private static TreeTable CurrencyData(CldrJsonSource source)
    {
        var data = Read(source, "currencyData.json", "currencyData");
        var result = new TreeTable();
        result["fractions"] = data["fractions"];
        return result;
    }

    // metazoneInfo/timezone/Europe/Paris: [{ usesMetazone: { _mzone, _from, _to } }] -> zones/Europe/Paris/0 = { mzone, from, to } (seconds since the epoch)
    // metazones: [{ mapZone: { _other, _territory, _type } }] -> mapZones/<metazone>/<territory> = zone
    private static TreeTable MetaZones(CldrJsonSource source)
    {
        using var document = source.Read("cldr-core/supplemental/metaZones.json");
        var root = document.RootElement.GetProperty("supplemental").GetProperty("metaZones");
        var result = new TreeTable();
        var zones = result.GetOrAddTable("zones");
        AddZones(zones, root.GetProperty("metazoneInfo").GetProperty("timezone"));

        var mapZones = result.GetOrAddTable("mapZones");
        foreach (var item in root.GetProperty("metazones").EnumerateArray())
        {
            var mapZone = item.GetProperty("mapZone");
            mapZones.GetOrAddTable(mapZone.GetProperty("_other").GetString()!)[mapZone.GetProperty("_territory").GetString()!] = mapZone.GetProperty("_type").GetString()!;
        }

        return result;

        static void AddZones(TreeTable target, JsonElement element)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object)
                {
                    AddZones(target.GetOrAddTable(property.Name), property.Value);
                    continue;
                }

                var periods = target.GetOrAddTable(property.Name);
                var index = 0;
                foreach (var item in property.Value.EnumerateArray())
                {
                    var uses = item.GetProperty("usesMetazone");
                    var period = new TreeTable();
                    period["mzone"] = uses.GetProperty("_mzone").GetString()!;
                    if (uses.TryGetProperty("_from", out var from))
                    {
                        period["from"] = ToEpochSeconds(from.GetString()!);
                    }

                    if (uses.TryGetProperty("_to", out var to))
                    {
                        period["to"] = ToEpochSeconds(to.GetString()!);
                    }

                    periods[index.ToString(CultureInfo.InvariantCulture)] = period;
                    index++;
                }
            }
        }

        // CLDR 49 added seconds to some periods (e.g. "1972-01-07 00:44:30"), earlier releases only have minutes
        static string ToEpochSeconds(string value)
        {
            var date = DateTimeOffset.ParseExact(value, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            return date.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Reads the regular regions of common/validity/region.xml, sorted: the codes of the countries and territories, without the
    /// macroregions ("419", "EU"), the deprecated codes, the private use codes and "ZZ". cldr-json does not have this file.
    /// </summary>
    public static List<string> ReadRegularRegions(ZipArchive commonArchive)
    {
        var document = XDocument.Parse(CollationGenerator.ReadEntry(commonArchive, "common/validity/region.xml"));
        var element = document.Root!.Element("idValidity")!.Elements("id").Single(id => (string?)id.Attribute("type") is "region" && (string?)id.Attribute("idStatus") is "regular");
        var result = new List<string>();
        foreach (var item in element.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            // "AC" or a range of the last letter: "CC~D" is CC and CD
            if (item.Length is not 2 && (item.Length is not 4 || item[2] is not '~' || item[3] <= item[1]))
                throw new InvalidDataException("Unexpected region: " + item);

            for (var last = item[1]; last <= item[^1]; last++)
            {
                result.Add(string.Concat(item.AsSpan(0, 1), [last]));
            }
        }

        if (result.Any(region => !char.IsAsciiLetterUpper(region[0]) || !char.IsAsciiLetterUpper(region[1])))
            throw new InvalidDataException("A regular region is not two letters");

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static TreeTable Validity(IReadOnlyCollection<string> regions)
    {
        var result = new TreeTable();
        result["region"] = string.Join(' ', regions);
        return result;
    }

    // scriptMetadata/Arab/{ rtl: "YES", ... } -> Arab = "YES" (the "rtl" field: YES, NO or UNKNOWN)
    private static TreeTable ScriptMetadata(CldrJsonSource source)
    {
        using var document = source.Read("cldr-core/scriptMetadata.json");
        var result = new TreeTable();
        foreach (var property in document.RootElement.GetProperty("scriptMetadata").EnumerateObject())
        {
            if (property.Value.TryGetProperty("rtl", out var rtl))
            {
                result[property.Name] = rtl.GetString()!;
            }
        }

        return result;
    }

    // keyword/u/ca/{ _alias, buddhist: { _description }, ethioaa: { _alias } } -> u/ca/{ _alias, buddhist: {}, ethioaa: { _alias } }
    private static TreeTable Bcp47(CldrJsonSource source)
    {
        var result = new TreeTable();
        foreach (var fileName in source.FileNames.Where(name => name.StartsWith("cldr-bcp47/bcp47/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var document = source.Read(fileName);
            if (!document.RootElement.TryGetProperty("keyword", out var keyword))
                continue;

            var tree = (TreeTable)CldrJsonSource.ToTree(keyword);
            RemoveDescriptions(tree);
            CldrJsonSource.Merge(result, tree);
        }

        return result;

        static void RemoveDescriptions(TreeTable table)
        {
            table.Remove("_description");
            table.Remove("_since");
            table.Remove("_valueType");
            foreach (var value in table.Entries.Values)
            {
                if (value is TreeTable child)
                {
                    RemoveDescriptions(child);
                }
            }
        }
    }
}
