#pragma warning disable MA0004 // Use Task.ConfigureAwait
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Meziantou.Framework.JavaScriptEngine.Intl.Data;

namespace Meziantou.Framework.Globalization.Data.Generator.Icu;

/// <summary>
/// Generates the texts that the tests of the Meziantou.Framework.Globalization.* packages expect (IcuTexts.br), with ICU4C: an
/// implementation that shares neither the code nor the data files of the packages, but uses the same version of the CLDR.
/// </summary>
/// <remarks>
/// A file is a text compressed with Brotli. The first line is the version of the CLDR of ICU and the version of ICU. The second line is
/// the cases, which the tests parse ("long|day|-1"). Each other line is a locale and its text for each case. The separator is a tab.
/// </remarks>
internal sealed class IcuExpectedTexts(IcuLibrary icu)
{
    // 2026-01-03T14:05:09Z, a Saturday
    private const double Instant = 1767449109000;
    private const double MillisecondsPerDay = 86_400_000;
    private const string RoundHalfExpand = " rounding-mode-half-up";

    private static readonly string[] Widths = ["long", "short", "narrow"];

    // Tags that are not the name of a locale: the regions of Bokmål
    private static readonly string[] AdditionalLocales = ["nb-NO", "nb-SJ"];

    public static async Task<int> RunAsync(FullPath root, JsonObject pins, FullPath downloadCache)
    {
        var version = (string)pins["icu"]!["version"]!;
        var cldrVersion = (string)pins["icu"]!["cldr"]!;
        var embeddedVersion = CldrData.EmbeddedCldrJsonVersion;
        if (cldrVersion != embeddedVersion)
            throw new InvalidOperationException($"ICU {version} has the data of CLDR {cldrVersion}, but the packages have the one of CLDR {embeddedVersion}: update the data with --update");

        var binaries = pins["icu"]![IcuLibrary.GetPlatformName()]!;
        var archive = await Downloads.DownloadCachedAsync(IcuRelease.GetDownloadUrl(version, (string)binaries["file"]!), (string)binaries["sha256"]!, downloadCache);
        var icu = IcuLibrary.Load(archive, version, downloadCache / ("icu-" + version));

        // ICU uses the data of its default locale, the one of the operating system, for the locales that it does not have (cop)
        var status = 0;
        icu.Get<uloc_setDefault>()("en_US", ref status);
        IcuLibrary.Check(status, "uloc_setDefault");

        var texts = new IcuExpectedTexts(icu);
        var locales = CldrData.Default.Locales.AvailableLocales.Concat(AdditionalLocales).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        var updated = false;
        updated |= await WriteAsync("Lists", texts.GetLists);
        updated |= await WriteAsync("DisplayNames", texts.GetDisplayNames);
        updated |= await WriteAsync("Units", texts.GetUnits);
        updated |= await WriteAsync("RelativeTime", texts.GetRelativeTimes);
        updated |= await WriteAsync("Locales", texts.GetLocaleData);
        updated |= await WriteAsync("Dates", texts.GetDates);
        return updated ? 1 : 0;

        async Task<bool> WriteAsync(string package, Func<string, string, List<(string Case, string Text)>> getTexts)
        {
            var content = new StringBuilder();
            content.Append(CultureInfo.InvariantCulture, $"{cldrVersion}\t{version}\n");
            string[]? cases = null;
            foreach (var locale in locales)
            {
                var items = getTexts(locale, texts.GetLocaleId(locale));
                if (cases is null)
                {
                    cases = [.. items.Select(item => item.Case)];
                    content.AppendJoin('\t', cases).Append('\n');
                }

                if (!cases.SequenceEqual(items.Select(item => item.Case), StringComparer.Ordinal) || items.Exists(item => item.Text.AsSpan().ContainsAny('\t', '\n')))
                    throw new InvalidDataException("The texts cannot be written: " + locale);

                content.Append(locale).Append('\t').AppendJoin('\t', items.Select(item => item.Text)).Append('\n');
            }

            var path = root / "tests" / $"Meziantou.Framework.Globalization.{package}.Tests" / "IcuTexts.br";
            var bytes = Encoding.UTF8.GetBytes(content.ToString());
            Console.WriteLine($"{package}: {locales.Count} locales, {cases!.Length} cases");
            if (File.Exists(path) && Decompress(await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(bytes))
                return false;

            var compressed = Compress(bytes);
            await File.WriteAllBytesAsync(path, compressed);
            Console.WriteLine($"Updated {path} ({compressed.Length} bytes)");
            return true;
        }
    }

    private static byte[] Compress(byte[] content)
    {
        // The largest window, so that a locale is compressed with the ones that have the same texts
        var result = new byte[BrotliEncoder.GetMaxCompressedLength(content.Length)];
        if (!BrotliEncoder.TryCompress(content, result, out var length, quality: 11, window: 24))
            throw new InvalidOperationException("The texts cannot be compressed");

        return result[..length];
    }

    private static byte[] Decompress(byte[] content)
    {
        using var brotli = new BrotliStream(new MemoryStream(content), CompressionMode.Decompress);
        using var result = new MemoryStream();
        brotli.CopyTo(result);
        return result.ToArray();
    }

    private string GetLocaleId(string languageTag)
    {
        var buffer = new byte[256];
        var status = 0;
        var length = icu.Get<uloc_forLanguageTag>()(languageTag, buffer, buffer.Length, out var parsedLength, ref status);
        IcuLibrary.Check(status, languageTag);
        return parsedLength == languageTag.Length ? Encoding.ASCII.GetString(buffer, 0, length) : throw new InvalidOperationException("ICU does not parse the language tag " + languageTag);
    }

    // type|width|count: the items are "a", "b" and "c"
    private List<(string Case, string Text)> GetLists(string locale, string localeId)
    {
        var result = new List<(string, string)>();
        string[] types = ["conjunction", "disjunction", "unit"];
        var handles = new[] { "a", "b", "c" }.Select(item => GCHandle.Alloc(item, GCHandleType.Pinned)).ToArray();
        var items = handles.Select(handle => handle.AddrOfPinnedObject()).ToArray();
        for (var type = 0; type < types.Length; type++)
        {
            for (var width = 0; width < Widths.Length; width++)
            {
                var status = 0;
                var formatter = icu.Get<ulistfmt_openForType>()(localeId, type, width, ref status);
                IcuLibrary.Check(status, locale);
                for (var count = 2; count <= items.Length; count++)
                {
                    result.Add(($"{types[type]}|{Widths[width]}|{count}", IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<ulistfmt_format>()(formatter, items, [1, 1, 1], count, buffer, capacity, ref status))));
                }

                icu.Get<ulistfmt_close>()(formatter);
            }
        }

        foreach (var handle in handles)
        {
            // SAFETY: the formatters do not keep the items, and nothing uses the handles after this
            unsafe
            {
                handle.Free();
            }
        }

        return result;
    }

    // language|dialect or standard|tag, region|code, script|code, currency|code
    private List<(string Case, string Text)> GetDisplayNames(string locale, string localeId)
    {
        string[] languages = ["en", "en-GB", "fr", "fr-CA", "zh", "zh-Hant", "zh-Hant-HK", "pt-BR", "ar", "de-AT", "ja", "he", "sr-Latn", "es-419", "nb"];
        string[] regions = ["US", "DE", "FR", "GB", "CN", "JP", "BR", "001", "419"];
        string[] scripts = ["Latn", "Cyrl", "Arab", "Hebr"];
        string[] currencies = ["USD", "EUR", "GBP", "JPY", "CHF", "CNY", "BRL", "RUB", "XAF", "DEM"];
        var result = new List<(string, string)>();
        foreach (var dialect in (bool[])[true, false])
        {
            var status = 0;
            var names = icu.Get<uldn_open>()(localeId, dialect ? 1 : 0, ref status);
            IcuLibrary.Check(status, locale);
            foreach (var language in languages)
            {
                var languageId = GetLocaleId(language);
                result.Add(($"language|{(dialect ? "dialect" : "standard")}|{language}", IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<uldn_localeDisplayName>()(names, languageId, buffer, capacity, ref status))));
            }

            if (dialect)
            {
                result.AddRange(regions.Select(region => ("region|" + region, IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<uldn_regionDisplayName>()(names, region, buffer, capacity, ref status)))));
                result.AddRange(scripts.Select(script => ("script|" + script, IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<uldn_scriptDisplayName>()(names, script, buffer, capacity, ref status)))));
                result.AddRange(currencies.Select(currency => ("currency|" + currency, IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<uldn_keyValueDisplayName>()(names, "currency", currency, buffer, capacity, ref status)))));
            }

            icu.Get<uldn_close>()(names);
        }

        return result;
    }

    // unit|width|unit|number, unit-range|width|unit|start|end, compact|width|number
    private List<(string Case, string Text)> GetUnits(string locale, string localeId)
    {
        string[] unitWidths = ["unit-width-full-name", "unit-width-short", "unit-width-narrow"];
        var result = new List<(string, string)>();
        foreach (var unit in UnitIdentifiers.SanctionedUnits.Concat(["kilometer-per-hour", "liter-per-kilometer"]))
        {
            for (var width = 0; width < Widths.Length; width++)
            {
                var skeleton = $"unit/{unit} {unitWidths[width]} .###{RoundHalfExpand}";
                double[] values = unit is "kilogram" or "percent" or "day" ? [0, 1, 2, 3, 5, 11, 21, 1.5, -2, 1234567.891] : [1, 3];
                FormatNumbers($"unit|{Widths[width]}|{unit}", skeleton, values);
                if (unit is "kilometer" or "percent" or "day")
                {
                    FormatRange($"unit-range|{Widths[width]}|{unit}|1|5", skeleton, 1, 5);
                }
            }
        }

        FormatNumbers("compact|short", "compact-short" + RoundHalfExpand, [7, 1234, 98765, 1_500_000, 15_300_000, 2_000_000_000]);
        FormatNumbers("compact|long", "compact-long" + RoundHalfExpand, [7, 1234, 98765, 1_500_000, 15_300_000, 2_000_000_000]);
        return result;

        void FormatNumbers(string name, string skeleton, double[] values)
        {
            var status = 0;
            var formatter = icu.Get<unumf_openForSkeletonAndLocale>()(skeleton.ToCharArray(), skeleton.Length, localeId, ref status);
            var formatted = icu.Get<unumf_openResult>()(ref status);
            IcuLibrary.Check(status, $"{locale}: {skeleton}");
            foreach (var value in values)
            {
                icu.Get<unumf_formatDouble>()(formatter, value, formatted, ref status);
                IcuLibrary.Check(status, $"{locale}: {skeleton}");
                result.Add((string.Create(CultureInfo.InvariantCulture, $"{name}|{value}"), IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<unumf_resultToString>()(formatted, buffer, capacity, ref status))));
            }

            icu.Get<unumf_closeResult>()(formatted);
            icu.Get<unumf_close>()(formatter);
        }

        void FormatRange(string name, string skeleton, double start, double end)
        {
            // UNUM_RANGE_COLLAPSE_AUTO and UNUM_IDENTITY_FALLBACK_APPROXIMATELY, the default values of Intl.NumberFormat
            var status = 0;
            var formatter = icu.Get<unumrf_openForSkeletonWithCollapseAndIdentityFallback>()(skeleton.ToCharArray(), skeleton.Length, 0, 2, localeId, 0, ref status);
            var formatted = icu.Get<unumrf_openResult>()(ref status);
            icu.Get<unumrf_formatDoubleRange>()(formatter, start, end, formatted, ref status);
            var text = icu.Get<ufmtval_getString>()(icu.Get<unumrf_resultAsValue>()(formatted, ref status), out var length, ref status);
            IcuLibrary.Check(status, $"{locale}: {skeleton}");
            result.Add((name, IcuLibrary.ReadText(text, length)));
            icu.Get<unumrf_closeResult>()(formatted);
            icu.Get<unumrf_close>()(formatter);
        }
    }

    // always or auto|width|unit|number
    private List<(string Case, string Text)> GetRelativeTimes(string locale, string localeId)
    {
        // In the order of URelativeDateTimeUnit
        string[] units = ["year", "quarter", "month", "week", "day", "hour", "minute", "second"];
        const int NoCapitalization = 256;
        var result = new List<(string, string)>();
        for (var width = 0; width < Widths.Length; width++)
        {
            var status = 0;
            var formatter = icu.Get<ureldatefmt_open>()(localeId, 0, width, NoCapitalization, ref status);
            IcuLibrary.Check(status, locale);
            for (var unit = 0; unit < units.Length; unit++)
            {
                foreach (var value in (double[])[-5, -2, -1, 1, 2, 3, 1.5])
                {
                    result.Add((string.Create(CultureInfo.InvariantCulture, $"always|{Widths[width]}|{units[unit]}|{value}"), IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<ureldatefmt_formatNumeric>()(formatter, value, unit, buffer, capacity, ref status))));
                }

                foreach (var value in (double[])[-2, -1, 0, 1, 2])
                {
                    result.Add((string.Create(CultureInfo.InvariantCulture, $"auto|{Widths[width]}|{units[unit]}|{value}"), IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<ureldatefmt_format>()(formatter, value, unit, buffer, capacity, ref status))));
                }
            }

            icu.Get<ureldatefmt_close>()(formatter);
        }

        return result;
    }

    // The members of Locale
    private List<(string Case, string Text)> GetLocaleData(string locale, string localeId)
    {
        const int Gregorian = 1;
        const int FirstDayOfWeek = 1;
        const int MinimalDaysInFirstWeek = 2;
        const int Weekday = 0;
        var status = 0;
        var calendar = icu.Get<ucal_open>()(0, 0, localeId, Gregorian, ref status);
        var generator = icu.Get<udatpg_open>()(localeId, ref status);
        var numberingSystem = icu.Get<unumsys_open>()(localeId, ref status);
        IcuLibrary.Check(status, locale);

        // The days are 1 (Sunday) to 7
        var weekend = Enumerable.Range(1, 7).Where(day => icu.Get<ucal_getDayOfWeekType>()(calendar, day, ref status) != Weekday).Select(day => ((DayOfWeek)(day - 1)).ToString()).ToList();
        var hourCycle = ((string[])["H11", "H12", "H23", "H24"])[icu.Get<udatpg_getDefaultHourCycle>()(generator, ref status)];
        var maximized = new byte[256];
        var length = icu.Get<uloc_addLikelySubtags>()(localeId, maximized, maximized.Length, ref status);
        IcuLibrary.Check(status, locale);
        var result = new List<(string, string)>
        {
            ("FirstDayOfWeek", ((DayOfWeek)(icu.Get<ucal_getAttribute>()(calendar, FirstDayOfWeek) - 1)).ToString()),
            ("MinimalDaysInFirstWeek", icu.Get<ucal_getAttribute>()(calendar, MinimalDaysInFirstWeek).ToString(CultureInfo.InvariantCulture)),
            ("Weekend", string.Join(' ', weekend)),
            ("HourCycle", hourCycle),
            ("NumberingSystem", IcuLibrary.ReadText(icu.Get<unumsys_getName>()(numberingSystem), length: null)),
            ("IsRightToLeft", icu.Get<uloc_isRightToLeft>()(localeId) != 0 ? "true" : "false"),
            ("Maximize", Encoding.ASCII.GetString(maximized, 0, length).Replace('_', '-')),
        };
        icu.Get<unumsys_close>()(numberingSystem);
        icu.Get<udatpg_close>()(generator);
        icu.Get<ucal_close>()(calendar);
        return result;
    }

    // date|style, time|style, fields|skeleton, range|skeleton|end: the time zone is UTC, except the one of the case
    private List<(string Case, string Text)> GetDates(string locale, string localeId)
    {
        const int None = -1;
        const int Pattern = -2;
        const int MatchHourFieldLength = 1 << 11;
        string[] styles = ["full", "long", "medium", "short"];
        string[] skeletons = ["yMd", "yMMMd", "yMMMMEEEEd", "MMMd", "yMMM", "jm", "jmB", "ms"];
        var gregorian = localeId + "@calendar=gregorian";
        var result = new List<(string, string)>();
        for (var style = 0; style < styles.Length; style++)
        {
            result.Add(("date|" + styles[style], Format("UTC", timeStyle: None, dateStyle: style, pattern: null)));
        }

        for (var style = 0; style < styles.Length; style++)
        {
            result.Add(("time|" + styles[style], Format("UTC", timeStyle: style, dateStyle: None, pattern: null)));
        }

        var status = 0;
        var generator = icu.Get<udatpg_open>()(gregorian, ref status);
        IcuLibrary.Check(status, locale);
        foreach (var skeleton in skeletons)
        {
            result.Add(("fields|" + skeleton, Format("UTC", Pattern, Pattern, GetPattern(skeleton))));
        }

        foreach (var timeZone in (string[])["Asia/Kathmandu", "America/New_York", "UTC"])
        {
            result.Add(($"longOffset|{timeZone}", Format(timeZone, Pattern, Pattern, GetPattern("jOOOO"))));
            result.Add(($"shortOffset|{timeZone}", Format(timeZone, Pattern, Pattern, GetPattern("jO"))));
        }

        icu.Get<udatpg_close>()(generator);
        foreach (var (skeleton, end) in ((string, double)[])[("yMMMd", 2 * MillisecondsPerDay), ("yMMMd", 70 * MillisecondsPerDay), ("yMd", 2 * MillisecondsPerDay), ("jm", MillisecondsPerDay / 8)])
        {
            status = 0;
            var formatter = icu.Get<udtitvfmt_open>()(gregorian, skeleton.ToCharArray(), skeleton.Length, "UTC".ToCharArray(), 3, ref status);
            IcuLibrary.Check(status, $"{locale}: {skeleton}");
            result.Add((string.Create(CultureInfo.InvariantCulture, $"range|{skeleton}|{end}"), IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<udtitvfmt_format>()(formatter, Instant, Instant + end, buffer, capacity, 0, ref status))));
            icu.Get<udtitvfmt_close>()(formatter);
        }

        return result;

        string GetPattern(string skeleton) => IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<udatpg_getBestPatternWithOptions>()(generator, skeleton.ToCharArray(), skeleton.Length, MatchHourFieldLength, buffer, capacity, ref status));

        string Format(string timeZone, int timeStyle, int dateStyle, string? pattern)
        {
            var openStatus = 0;
            var format = icu.Get<udat_open>()(timeStyle, dateStyle, gregorian, timeZone.ToCharArray(), timeZone.Length, pattern?.ToCharArray(), pattern?.Length ?? 0, ref openStatus);
            IcuLibrary.Check(openStatus, locale);
            var text = IcuLibrary.GetText(locale, (buffer, capacity, ref status) => icu.Get<udat_format>()(format, Instant, buffer, capacity, 0, ref status));
            icu.Get<udat_close>()(format);
            return text;
        }
    }
}
