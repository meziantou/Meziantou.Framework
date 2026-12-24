using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Internals;

namespace Meziantou.Framework.IconifyFuzz;

/// <summary>The icon sets come from users: an invalid one throws <see cref="FormatException"/>, and nothing else.</summary>
public static partial class IconifyFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "{", "}", "[", "]", ":", ",", "null", "true", "false", "0", "-1", "0.5", "1e3", "1.7e308", "1e400", "4294967297", "\"\"",
        "\"prefix\":\"a\"", "\"icons\":{", "\"aliases\":{", "\"info\":{", "\"body\":\"", "\"parent\":\"", "\"left\":", "\"top\":", "\"width\":", "\"height\":",
        "\"rotate\":", "\"hFlip\":true", "\"vFlip\":true", "\"hidden\":true", "\"name\":", "\"author\":", "\"license\":", "\"total\":", "\"palette\":",
        "\\ud800", "\\udc00", "\\ud83d\\ude00", "\\u0000", "\\n", "\\\"", "\\\\", "\uFEFF", "xlink:", "<path d='M0 0'/>",
    ];

    /// <summary>The input is the text of an icon set.</summary>
    [FuzzTarget("iconify-parse", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(string json)
    {
        var parsed = TryRead(() => Iconify.Parse(json));
        if (parsed is not null)
        {
            CheckIconSet(parsed);
        }

        // A stream can start with a byte order mark, but not a string
        if (json is not ['\uFEFF', ..])
        {
            AssertEqual(parsed, TryRead(() => Iconify.Load(new MemoryStream(FuzzText.Encode(json)))));
        }
    }

    /// <summary>The input is the content of a file, which can be invalid UTF-8.</summary>
    [FuzzTarget("iconify-load", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Load(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var loaded = TryRead(() => Iconify.Load(new MemoryStream(bytes)));
        if (loaded is not null)
        {
            CheckIconSet(loaded);
        }

        AssertEqual(loaded, TryRead(() => Iconify.LoadAsync(new MemoryStream(bytes)).GetAwaiter().GetResult()));
    }

    /// <summary>The parser of the source generator accepts the same documents as System.Text.Json, and gives the same values.</summary>
    [FuzzTarget("iconify-json-parser", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void JsonParser(string json)
    {
        object? actual = null;
        FormatException? exception = null;
        try
        {
            actual = IconifyJsonParser.Parse(json);
        }
        catch (FormatException ex)
        {
            exception = ex;
        }

        // The parser accepts a byte order mark, and the text of a file never has a lone surrogate that is not escaped
        var text = json is ['\uFEFF', ..] ? json[1..] : json;
        if (HasLoneSurrogate(text))
            return;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            FuzzAssert.True(exception is not null, $"{FuzzAssert.Format(json)} is not valid");
            return;
        }

        using (document)
        {
            if (exception is not null)
            {
                FuzzAssert.True(HasNumberOutOfRange(document.RootElement), $"{FuzzAssert.Format(json)} is valid: {exception.Message}");
                return;
            }

            AssertEqual(document.RootElement, actual);
        }
    }

    /// <summary>
    /// The first byte is the number of icons, then each icon and alias takes 4 bytes: its parent, its transformations, and its box. The aliases can be chains, cycles, and
    /// aliases of a missing icon. The transformation of each body must map the box of the file to the view box of the icon.
    /// </summary>
    [FuzzTarget("iconify-aliases", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetAliasSeeds))]
    internal static void Aliases(ReadOnlySpan<byte> data)
    {
        var iconCount = 1 + (FuzzReader.ReadByte(ref data) % 4);
        var entries = new List<Entry>();
        while (!data.IsEmpty || entries.Count < iconCount)
        {
            var parent = FuzzReader.ReadByte(ref data);
            var transformations = FuzzReader.ReadByte(ref data);
            var position = FuzzReader.ReadByte(ref data);
            var size = FuzzReader.ReadByte(ref data);
            entries.Add(new Entry(
                Parent: entries.Count < iconCount ? null : parent,
                Rotate: (transformations & 7) - 3,
                HFlip: (transformations & 8) != 0,
                VFlip: (transformations & 16) != 0,
                Hidden: (transformations & 32) != 0 ? (transformations & 64) != 0 : null,
                Left: (position & 1) != 0 ? ((position >> 1) & 7) - 3 : null,
                Top: (position & 16) != 0 ? (position >> 5) - 3 : null,
                Width: (size & 1) != 0 ? 1 + ((size >> 1) & 7) : null,
                Height: (size & 16) != 0 ? 1 + (size >> 5) : null));
        }

        var iconSet = Iconify.Parse(ToJson(entries, iconCount));
        CheckIconSet(iconSet);
        var count = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var name = "n" + i.ToString(CultureInfo.InvariantCulture);
            var expected = Resolve(entries, i);
            FuzzAssert.Equal(expected is not null, iconSet.ContainsIcon(name), $"The chain of {name} is valid");
            if (expected is null)
                continue;

            count++;
            var icon = iconSet[name];
            FuzzAssert.Equal(expected.Value.Icon.Hidden ?? false, icon.IsHidden, "The visibility");
            CheckTransformation(expected.Value.Icon, $"<path id='{expected.Value.Index.ToString(CultureInfo.InvariantCulture)}'/>", icon);
        }

        FuzzAssert.Equal(count, iconSet.Count, "The number of icons");
    }

    private static void CheckTransformation(Entry expected, string expectedBody, IconifyIcon icon)
    {
        // The box of the file
        var (left, top) = (expected.Left ?? 0, expected.Top ?? 0);
        var (right, bottom) = (left + (expected.Width ?? 16), top + (expected.Height ?? 16));

        var body = icon.Body;
        var matrix = (A: 1d, B: 0d, C: 0d, D: 1d, E: 0d, F: 0d);
        if (body != expectedBody)
        {
            var match = GroupRegex().Match(body);
            FuzzAssert.True(match.Success && match.Groups["body"].Value == expectedBody, $"The body is not expected: {body}");
            foreach (Match function in FunctionRegex().Matches(match.Groups["transform"].Value))
            {
                var arguments = function.Groups["arguments"].Value.Split(' ').Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
                matrix = Multiply(matrix, function.Groups["name"].Value switch
                {
                    "translate" => (1, 0, 0, 1, arguments[0], arguments[1]),
                    "scale" => (arguments[0], 0, 0, arguments[1], 0, 0),
                    "rotate" => Rotate(arguments[0], arguments[1], arguments[2]),
                    _ => throw new FuzzAssertionException("Unknown function in " + body),
                });
            }
        }

        // The icon is flipped, then rotated
        var orientation = Multiply(Rotate(((expected.Rotate % 4) + 4) % 4 * 90, 0, 0), (expected.HFlip ? -1 : 1, 0, 0, expected.VFlip ? -1 : 1, 0, 0));
        FuzzAssert.Equal((orientation.A, orientation.B, orientation.C, orientation.D), (matrix.A, matrix.B, matrix.C, matrix.D), $"The orientation of {body}");

        var (x1, y1) = ((matrix.A * left) + (matrix.C * top) + matrix.E, (matrix.B * left) + (matrix.D * top) + matrix.F);
        var (x2, y2) = ((matrix.A * right) + (matrix.C * bottom) + matrix.E, (matrix.B * right) + (matrix.D * bottom) + matrix.F);
        FuzzAssert.Equal(
            (Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1)),
            (icon.Left, icon.Top, icon.Width, icon.Height),
            $"The view box of {body}");

        static (double A, double B, double C, double D, double E, double F) Rotate(double angle, double x, double y)
        {
            var (cos, sin) = angle switch { 0 => (1d, 0d), 90 => (0d, 1d), 180 => (-1d, 0d), 270 or -90 => (0d, -1d), _ => throw new FuzzAssertionException("Unknown angle") };
            return (cos, sin, -sin, cos, x - (cos * x) + (sin * y), y - (sin * x) - (cos * y));
        }

        static (double A, double B, double C, double D, double E, double F) Multiply((double A, double B, double C, double D, double E, double F) x, (double A, double B, double C, double D, double E, double F) y)
        {
            return (
                (x.A * y.A) + (x.C * y.B),
                (x.B * y.A) + (x.D * y.B),
                (x.A * y.C) + (x.C * y.D),
                (x.B * y.C) + (x.D * y.D),
                (x.A * y.E) + (x.C * y.F) + x.E,
                (x.B * y.E) + (x.D * y.F) + x.F);
        }
    }

    /// <summary>Walks the whole chain of an entry.</summary>
    private static (Entry Icon, int Index)? Resolve(List<Entry> entries, int index)
    {
        var result = entries[index];
        for (var i = 0; i <= entries.Count; i++)
        {
            if (entries[index].Parent is not { } parent)
                return (result, index);

            if (parent >= entries.Count)
                return null;

            index = parent;
            var entry = entries[index];
            result = new Entry(
                entry.Parent,
                result.Rotate + entry.Rotate,
                result.HFlip != entry.HFlip,
                result.VFlip != entry.VFlip,
                result.Hidden ?? entry.Hidden,
                result.Left ?? entry.Left,
                result.Top ?? entry.Top,
                result.Width ?? entry.Width,
                result.Height ?? entry.Height);
        }

        return null;
    }

    private static string ToJson(List<Entry> entries, int iconCount)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("prefix", "p");
            writer.WriteStartObject("icons");
            for (var i = 0; i < entries.Count; i++)
            {
                if (i == iconCount)
                {
                    writer.WriteEndObject();
                    writer.WriteStartObject("aliases");
                }

                var entry = entries[i];
                writer.WriteStartObject("n" + i.ToString(CultureInfo.InvariantCulture));
                if (entry.Parent is { } parent)
                {
                    writer.WriteString("parent", "n" + parent.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    writer.WriteString("body", $"<path id='{i.ToString(CultureInfo.InvariantCulture)}'/>");
                }

                writer.WriteNumber("rotate", entry.Rotate);
                writer.WriteBoolean("hFlip", entry.HFlip);
                writer.WriteBoolean("vFlip", entry.VFlip);
                if (entry.Hidden is { } hidden)
                {
                    writer.WriteBoolean("hidden", hidden);
                }

                WriteNumber(writer, "left", entry.Left);
                WriteNumber(writer, "top", entry.Top);
                WriteNumber(writer, "width", entry.Width);
                WriteNumber(writer, "height", entry.Height);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());

        static void WriteNumber(Utf8JsonWriter writer, string name, int? value)
        {
            if (value is { } number)
            {
                writer.WriteNumber(name, number);
            }
        }
    }

    private static IconifyIconSet? TryRead(Func<IconifyIconSet> read)
    {
        try
        {
            return read();
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static void CheckIconSet(IconifyIconSet iconSet)
    {
        FuzzAssert.True(iconSet.Prefix.Length > 0, "The prefix is empty");
        FuzzAssert.Equal(iconSet.Icons.Count, iconSet.Count, "The number of icons");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var icon in iconSet.Icons)
        {
            FuzzAssert.True(names.Add(icon.Name), $"The name {FuzzAssert.Format(icon.Name)} is not unique");
            FuzzAssert.True(ReferenceEquals(icon, iconSet[icon.Name]), $"The icon {FuzzAssert.Format(icon.Name)} is not found");
            FuzzAssert.Equal(iconSet.Prefix, icon.Prefix, "The prefix of the icon");
            FuzzAssert.True(double.IsFinite(icon.Left) && double.IsFinite(icon.Top) && double.IsFinite(icon.Width) && double.IsFinite(icon.Height), $"The view box of {FuzzAssert.Format(icon.Name)} is not finite");

            // The numbers of the transformation too
            var match = GroupRegex().Match(icon.Body);
            if (match.Success)
            {
                foreach (Match function in FunctionRegex().Matches(match.Groups["transform"].Value))
                {
                    foreach (var argument in function.Groups["arguments"].Value.Split(' '))
                    {
                        FuzzAssert.True(double.TryParse(argument, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number), $"A number of {FuzzAssert.Format(icon.Body)} is not finite");
                    }
                }
            }

            // An alias creates its image in another way
            FuzzAssert.Equal(new IconifyIcon(icon.Prefix, icon.Name, icon.Body, icon.Left, icon.Top, icon.Width, icon.Height).Svg, icon.Svg, "The image");
        }
    }

    private static void AssertEqual(IconifyIconSet? expected, IconifyIconSet? actual)
    {
        FuzzAssert.Equal(expected is null, actual is null, "The icon set is not valid");
        if (expected is null || actual is null)
            return;

        FuzzAssert.Equal(expected.Prefix, actual.Prefix, "The prefix");
        FuzzAssert.Equal(expected.Count, actual.Count, "The number of icons");
        FuzzAssert.Equal(FormatInfo(expected.Info), FormatInfo(actual.Info), "The information");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.Equal(expected.Icons[i].Name, actual.Icons[i].Name, "The name of the icon");
            FuzzAssert.Equal(expected.Icons[i].Svg, actual.Icons[i].Svg, "The image of the icon");
            FuzzAssert.Equal(expected.Icons[i].IsHidden, actual.Icons[i].IsHidden, "The visibility of the icon");
        }

        static string? FormatInfo(IconifyIconSetInfo? info)
        {
            return info is null ? null : string.Create(CultureInfo.InvariantCulture, $"{info.Name}|{info.AuthorName}|{info.AuthorUrl}|{info.LicenseTitle}|{info.LicenseSpdx}|{info.LicenseUrl}|{info.Total}|{info.Version}|{info.Category}|{info.Palette}");
        }
    }

    private static void AssertEqual(JsonElement expected, object? actual)
    {
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var property in expected.EnumerateObject())
                {
                    // System.Text.Json cannot give a name with a lone surrogate
                    if (!TryGetString(() => property.Name, out var name))
                        return;

                    properties[name] = property.Value;
                }

                var actualObject = actual as Dictionary<string, object?>;
                FuzzAssert.True(actualObject is not null, "The value is not an object");
                FuzzAssert.Equal(properties.Count, actualObject.Count, "The number of properties");
                foreach (var (name, value) in properties)
                {
                    FuzzAssert.True(actualObject.TryGetValue(name, out var actualValue), $"The property {FuzzAssert.Format(name)} is missing");
                    AssertEqual(value, actualValue);
                }

                break;

            case JsonValueKind.Array:
                var actualArray = actual as List<object?>;
                FuzzAssert.True(actualArray is not null, "The value is not an array");
                FuzzAssert.Equal(expected.GetArrayLength(), actualArray.Count, "The length of the array");
                var index = 0;
                foreach (var item in expected.EnumerateArray())
                {
                    AssertEqual(item, actualArray[index++]);
                }

                break;

            case JsonValueKind.String:
                if (TryGetString(() => expected.GetString()!, out var text))
                {
                    FuzzAssert.Equal(text, actual as string, "The string");
                }
                else
                {
                    FuzzAssert.True(actual is string actualText && HasLoneSurrogate(actualText), "The string has no lone surrogate");
                }

                break;

            case JsonValueKind.Number:
                FuzzAssert.Equal(expected.GetDouble(), actual as double?, "The number");
                break;

            case JsonValueKind.True:
            case JsonValueKind.False:
                FuzzAssert.Equal(expected.GetBoolean(), actual as bool?, "The boolean");
                break;

            default:
                FuzzAssert.True(actual is null, "The value is not null");
                break;
        }
    }

    private static bool TryGetString(Func<string> read, [NotNullWhen(true)] out string? value)
    {
        try
        {
            value = read();
            return true;
        }
        catch (InvalidOperationException)
        {
            value = null;
            return false;
        }
    }

    private static bool HasNumberOutOfRange(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(property => HasNumberOutOfRange(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasNumberOutOfRange),
        JsonValueKind.Number => !element.TryGetDouble(out var value) || double.IsInfinity(value),
        _ => false,
    };

    private static bool HasLoneSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsSurrogatePair(value, i))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gets the icon sets of the unit tests, valid or not.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetJsonSeeds() => GetTestTexts().Select(seed => FuzzSeed.FromText(seed.Name, seed.Text));

    internal static IEnumerable<(string Name, string Text)> GetTestTexts()
    {
        var assembly = typeof(IconifyFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Fixtures/", StringComparison.Ordinal)))
        {
            yield return (name.Replace('/', '-'), FuzzResources.ReadText(assembly, name));
        }

        var source = FuzzResources.ReadText(assembly, "IconifyIconSetTests.cs");
        var texts = RawStringRegex().Matches(source).Select(match => match.Groups["value"].Value)
            .Concat(InlineDataRegex().Matches(source).Select(match => Regex.Unescape(match.Groups["value"].Value)))
            .Append("""{"prefix":"p","icons":{"a":{"body":"","left":1.7e308,"width":1.7e308,"hFlip":true}}}""")
            .Distinct(StringComparer.Ordinal);
        var index = 0;
        foreach (var text in texts)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"text-{index++:D3}"), text);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAliasSeeds()
    {
        yield return ("empty", []);
        yield return ("icons", [3, 0, 3, 0, 0, 0, 4, 17, 17, 0, 11, 51, 35, 0, 27, 85, 119]);
        yield return ("chain", [0, 0, 4, 51, 53, 0, 4, 0, 0, 1, 4, 0, 0, 2, 12, 0, 0, 3, 20, 0, 0]);
        yield return ("reversed-chain", [0, 0, 3, 51, 53, 2, 4, 0, 0, 3, 4, 0, 0, 4, 12, 0, 0, 0, 20, 0, 0]);
        yield return ("cycle", [0, 0, 3, 0, 0, 2, 3, 0, 0, 1, 3, 0, 0, 1, 3, 0, 0, 4, 3, 0, 0]);
        yield return ("missing", [0, 0, 3, 0, 0, 200, 3, 0, 0, 1, 3, 0, 0]);
    }

    [GeneratedRegex("^<g transform=\"(?<transform>[^\"]*)\">(?<body>.*)</g>$", RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex GroupRegex();

    [GeneratedRegex(@"(?<name>[a-z]+)\((?<arguments>[^()]*)\)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex FunctionRegex();

    [GeneratedRegex("\"\"\"\\s*(?<value>[{\\[].*?)\\s*\"\"\"", RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex RawStringRegex();

    [GeneratedRegex(@"InlineData\(""(?<value>(?:[^""\\]|\\.)*)""\)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex InlineDataRegex();

    private sealed record Entry(int? Parent, int Rotate, bool HFlip, bool VFlip, bool? Hidden, int? Left, int? Top, int? Width, int? Height);
}
