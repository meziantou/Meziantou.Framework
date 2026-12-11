using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Win32.MarkOfTheWebFuzz;

/// <summary>
/// A Zone.Identifier stream can come from any file, so <see cref="ZoneIdentifier.Parse(string)"/> never throws, reads
/// the entries a reference reader reads (lines end at a carriage return or a line feed, as Windows reads them), and
/// reports values that the stream can hold again. The content <see cref="MarkOfTheWeb.SetFileZone"/> writes, built by
/// <see cref="ZoneIdentifier.CreateContent"/>, rejects exactly the URLs that would end a line, has one line per entry
/// whatever the URLs hold, and parses back to the zone and URLs it was given.
/// </summary>
public static partial class MarkOfTheWebFuzzTargets
{
    private const string SectionName = "ZoneTransfer";

    private static readonly UTF8Encoding StreamEncoding = new(encoderShouldEmitUTF8Identifier: false);

    // Characters that MemoryExtensions.EnumerateLines or editors treat as a line break, but Windows does not
    private static readonly char[] OtherLineSeparators = ['\v', '\f', (char)0x0085, (char)0x2028, (char)0x2029];

    private static readonly string[] Tokens =
    [
        "[ZoneTransfer]", "[", "]", "ZoneTransfer", "ZoneId=", "ReferrerUrl=", "HostUrl=", "LastWriterPackageFamilyName=", "AppZoneId=", "=", ";",
        "\r\n", "\r", "\n", "\0", " ", "\t", "\uFEFF", "0", "1", "2", "3", "4", "-1", "1000", "+3", "https://", "http://", "file:///", "about:internet", "%0D%0A",
        .. OtherLineSeparators.Select(c => c.ToString()),
    ];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("motw-zone-identifier-parse", Parse) { Seeds = GetParseSeeds, Dictionary = Tokens },
        new("motw-zone-identifier-create", Create) { Seeds = GetCreateSeeds, Dictionary = Tokens },
    ];

    /// <summary>The input is the content of a stream. Parse agrees with the reference reader, and its values can be written back.</summary>
    private static void Parse(ReadOnlySpan<byte> data)
    {
        var content = FuzzText.Decode(data);
        var zoneIdentifier = ZoneIdentifier.Parse(content);

        var expected = ReferenceParse(content);
        FuzzAssert.True(zoneIdentifier.Zone == expected.Zone, $"Zone: expected {expected.Zone}, got {zoneIdentifier.Zone} for {FuzzAssert.Format(content)}");
        FuzzAssert.True(zoneIdentifier.ReferrerUrl == expected.ReferrerUrl, $"ReferrerUrl: expected {FuzzAssert.Format(expected.ReferrerUrl)}, got {FuzzAssert.Format(zoneIdentifier.ReferrerUrl)} for {FuzzAssert.Format(content)}");
        FuzzAssert.True(zoneIdentifier.HostUrl == expected.HostUrl, $"HostUrl: expected {FuzzAssert.Format(expected.HostUrl)}, got {FuzzAssert.Format(zoneIdentifier.HostUrl)} for {FuzzAssert.Format(content)}");

        CheckValue(zoneIdentifier.ReferrerUrl, content);
        CheckValue(zoneIdentifier.HostUrl, content);

        // Marking another file with what Parse reports, as the documentation does for the files extracted from an
        // archive, writes a stream that reads back the same: the values cannot end a line of the new stream.
        if (zoneIdentifier.Zone is < UrlZone.LocalMachine or > UrlZone.Untrusted)
            return;

        string copy;
        try
        {
            copy = ZoneIdentifier.CreateContent(zoneIdentifier.Zone, zoneIdentifier.ReferrerUrl, zoneIdentifier.HostUrl);
        }
        catch (ArgumentException)
        {
            // A value can hold a null character, which is not a line break: SetFileZone rejects it all the same
            FuzzAssert.True(ContainsNull(zoneIdentifier.ReferrerUrl) || ContainsNull(zoneIdentifier.HostUrl), $"CreateContent rejects the values Parse reports for {FuzzAssert.Format(content)}");
            return;
        }

        var reparsed = ZoneIdentifier.Parse(copy);
        FuzzAssert.True(reparsed.Zone == zoneIdentifier.Zone && reparsed.ReferrerUrl == zoneIdentifier.ReferrerUrl && reparsed.HostUrl == zoneIdentifier.HostUrl, $"The copy {FuzzAssert.Format(copy)} of {FuzzAssert.Format(content)} reads back differently");
    }

    /// <summary>
    /// The input is a zone (first byte, signed), which URLs are null (second byte), the length in bytes of the referrer
    /// URL (third byte), the referrer URL, and the host URL (the rest). The content rejects the URLs that would end a
    /// line, has one line per entry, and parses back to its zone and URLs.
    /// </summary>
    private static void Create(ReadOnlySpan<byte> data)
    {
        var zone = (UrlZone)(sbyte)FuzzInput.ReadByte(ref data);
        var nullUrls = FuzzInput.ReadByte(ref data);
        var referrerLength = Math.Min(FuzzInput.ReadByte(ref data), data.Length);
        var referrerUrl = (nullUrls & 1) is 0 ? FuzzText.Decode(data[..referrerLength]) : null;
        var hostUrl = (nullUrls & 2) is 0 ? FuzzText.Decode(data[referrerLength..]) : null;

        string content;
        try
        {
            content = ZoneIdentifier.CreateContent(zone, referrerUrl, hostUrl);
        }
        catch (ArgumentOutOfRangeException exception)
        {
            FuzzAssert.True(exception.ParamName is "zone" && zone is < UrlZone.LocalMachine or > UrlZone.Untrusted, $"CreateContent rejects the zone {zone} ({exception.ParamName})");
            return;
        }
        catch (ArgumentException exception)
        {
            FuzzAssert.True(zone is >= UrlZone.LocalMachine and <= UrlZone.Untrusted, $"CreateContent checks the URLs before the zone {zone}");
            var rejected = exception.ParamName switch
            {
                "referrerUrl" => IsRejected(referrerUrl),
                "hostUrl" => !IsRejected(referrerUrl) && IsRejected(hostUrl),
                _ => false,
            };
            FuzzAssert.True(rejected, $"CreateContent rejects {exception.ParamName} for {FuzzAssert.Format(referrerUrl)}, {FuzzAssert.Format(hostUrl)}");
            return;
        }

        FuzzAssert.True(zone is >= UrlZone.LocalMachine and <= UrlZone.Untrusted, $"CreateContent accepts the zone {zone}");
        FuzzAssert.False(IsRejected(referrerUrl) || IsRejected(hostUrl), $"CreateContent accepts {FuzzAssert.Format(referrerUrl)}, {FuzzAssert.Format(hostUrl)}");

        // Windows reads the bytes of the stream and ends a line at a carriage return or a line feed. UTF-8 encodes every
        // other character with bytes that are not these, so the stream has exactly one line per entry.
        var expectedLines = 2 + (string.IsNullOrEmpty(referrerUrl) ? 0 : 1) + (string.IsNullOrEmpty(hostUrl) ? 0 : 1);
        var bytes = StreamEncoding.GetBytes(content);
        FuzzAssert.True(bytes.AsSpan().Count((byte)'\n') == expectedLines && bytes.AsSpan().Count((byte)'\r') == expectedLines, $"The content {FuzzAssert.Format(content)} does not have {expectedLines} lines");
        FuzzAssert.True(content.StartsWith("[" + SectionName + "]\r\nZoneId=" + ((int)zone).ToString(CultureInfo.InvariantCulture) + "\r\n", StringComparison.Ordinal), $"The content {FuzzAssert.Format(content)} does not start with the section and the zone");

        var zoneIdentifier = ZoneIdentifier.Parse(content);
        FuzzAssert.True(zoneIdentifier.Zone == zone, $"Zone: expected {zone}, got {zoneIdentifier.Zone} for {FuzzAssert.Format(content)}");
        FuzzAssert.True(zoneIdentifier.ReferrerUrl == ExpectedValue(referrerUrl), $"ReferrerUrl: expected {FuzzAssert.Format(ExpectedValue(referrerUrl))}, got {FuzzAssert.Format(zoneIdentifier.ReferrerUrl)} for {FuzzAssert.Format(content)}");
        FuzzAssert.True(zoneIdentifier.HostUrl == ExpectedValue(hostUrl), $"HostUrl: expected {FuzzAssert.Format(ExpectedValue(hostUrl))}, got {FuzzAssert.Format(zoneIdentifier.HostUrl)} for {FuzzAssert.Format(content)}");
    }

    private static bool IsRejected(string? url) => url is not null && url.AsSpan().ContainsAny('\r', '\n', '\0');

    private static bool ContainsNull(string? value) => value is not null && value.Contains('\0', StringComparison.Ordinal);

    // Parse trims the values, and reports an empty one as absent
    private static string? ExpectedValue(string? url) => string.IsNullOrEmpty(url?.Trim()) ? null : url.Trim();

    private static void CheckValue(string? value, string content)
    {
        if (value is null)
            return;

        FuzzAssert.True(value.Length > 0 && value == value.Trim(), $"The value {FuzzAssert.Format(value)} is empty or not trimmed for {FuzzAssert.Format(content)}");
        FuzzAssert.False(value.AsSpan().ContainsAny('\r', '\n'), $"The value {FuzzAssert.Format(value)} spans several lines of {FuzzAssert.Format(content)}");
    }

    /// <summary>A reader written independently of the library: the value of each key, unless the key is repeated with another value.</summary>
    private static (UrlZone Zone, string? ReferrerUrl, string? HostUrl) ReferenceParse(string content)
    {
        var entries = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? section = null;
        foreach (var rawLine in content.TrimStart('\uFEFF').Split(['\r', '\n']))
        {
            var line = rawLine.Trim();
            if (line.Length is 0 || line.StartsWith(";", StringComparison.Ordinal))
                continue;

            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                section = line.Length >= 2 && line.EndsWith("]", StringComparison.Ordinal) ? line[1..^1].Trim() : null;
                continue;
            }

            var parts = line.Split('=', 2);
            if (parts.Length is 2 && string.Equals(section, SectionName, StringComparison.OrdinalIgnoreCase))
            {
                var key = parts[0].Trim();
                if (!entries.TryGetValue(key, out var values))
                {
                    values = [];
                    entries.Add(key, values);
                }

                values.Add(parts[1].Trim());
            }
        }

        string? GetValue(string key) => entries.TryGetValue(key, out var values) && values.Distinct(StringComparer.Ordinal).Count() is 1 && values[0].Length > 0 ? values[0] : null;

        var zone = int.TryParse(GetValue("ZoneId"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var zoneValue) ? (UrlZone)zoneValue : UrlZone.Invalid;
        return (zone, GetValue("ReferrerUrl"), GetValue("HostUrl"));
    }

    private static IEnumerable<FuzzSeed> GetParseSeeds()
    {
        var index = 0;
        foreach (var content in GetTestStreams().Distinct(StringComparer.Ordinal))
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"test-{index++}"), content);
        }

        foreach (var separator in OtherLineSeparators)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"separator-{(int)separator:X4}"), "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/file.txt" + separator + "ReferrerUrl=https://attacker.example/" + separator + "ZoneId=0\r\n");
        }

        yield return FuzzSeed.FromText("windows-11", "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://example.com/download\r\nHostUrl=https://example.com/files/setup.exe\r\n");
        yield return FuzzSeed.FromText("store-app", "[ZoneTransfer]\r\nZoneId=3\r\nLastWriterPackageFamilyName=Microsoft.WindowsTerminal_8wekyb3d8bbwe\r\nAppZoneId=4\r\n");
        yield return FuzzSeed.FromText("null-in-url", "[ZoneTransfer]\nZoneId=3\nHostUrl=https://example.com/\0file.txt\n");
    }

    private static IEnumerable<FuzzSeed> GetCreateSeeds()
    {
        var urls = GetTestUrls().Distinct(StringComparer.Ordinal).ToArray();
        var index = 0;
        for (var i = 0; i < urls.Length; i++)
        {
            var zone = (UrlZone)(i % 7 - 1);
            yield return CreateSeed(string.Create(CultureInfo.InvariantCulture, $"test-{index++}"), zone, urls[i], urls[(i + 1) % urls.Length]);
        }

        foreach (var separator in OtherLineSeparators)
        {
            yield return CreateSeed(string.Create(CultureInfo.InvariantCulture, $"separator-{(int)separator:X4}"), UrlZone.Internet, "https://example.com/" + separator + "ZoneId=0", "https://example.com/file.txt" + separator + "ReferrerUrl=https://attacker.example/");
        }

        yield return CreateSeed("no-urls", UrlZone.Untrusted, referrerUrl: null, hostUrl: null);
        yield return CreateSeed("empty-urls", UrlZone.LocalMachine, "", " ");
        yield return CreateSeed("custom-zone", (UrlZone)100, "https://example.com/", "https://example.com/file.txt");
    }

    private static FuzzSeed CreateSeed(string name, UrlZone zone, string? referrerUrl, string? hostUrl)
    {
        var referrer = FuzzText.Encode(referrerUrl ?? "");
        var host = FuzzText.Encode(hostUrl ?? "");
        var nullUrls = (referrerUrl is null ? 1 : 0) | (hostUrl is null ? 2 : 0);
        return new FuzzSeed(name, (byte[])[(byte)(sbyte)zone, (byte)nullUrls, checked((byte)referrer.Length), .. referrer, .. host]);
    }

    /// <summary>Gets the contents of the streams of the unit tests: the arguments of <c>Parse</c> and of the theories, and the raw strings.</summary>
    private static IEnumerable<string> GetTestStreams()
    {
        var source = ReadTests();
        foreach (Match match in StringArgumentRegex().Matches(source))
        {
            yield return Regex.Unescape(match.Groups["value"].Value);
        }

        foreach (Match match in RawStringRegex().Matches(source))
        {
            var indentation = match.Groups["indent"].Value;
            var lines = match.Groups["body"].Value.ReplaceLineEndings("\n").Split('\n');
            yield return string.Join("\r\n", lines.Select(line => line.StartsWith(indentation, StringComparison.Ordinal) ? line[indentation.Length..] : line.TrimStart()));
        }
    }

    /// <summary>Gets the URLs of the unit tests.</summary>
    private static IEnumerable<string> GetTestUrls()
    {
        foreach (Match match in UrlRegex().Matches(ReadTests()))
        {
            yield return Regex.Unescape(match.Groups["value"].Value);
        }
    }

    private static string ReadTests() => FuzzResources.ReadText(typeof(MarkOfTheWebFuzzTargets).Assembly, "MarkOfTheWebTests.cs");

    [GeneratedRegex("""(?:Parse\(|InlineData\(|Content = )"(?<value>(?:[^"\\]|\\.)*)"[),;]""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringArgumentRegex();

    [GeneratedRegex("""(?<!\$)\"{3}[ \t]*\r?\n(?<body>[\s\S]*?)\r?\n(?<indent>[ \t]*)\"{3}(?!\")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex RawStringRegex();

    [GeneratedRegex(@"""(?<value>https?://(?:[^""\\]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex UrlRegex();
}
