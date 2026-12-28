using System.Text.Json;
using Meziantou.Framework.Fuzzing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meziantou.Extensions.Logging.FileLogger.Fuzz;

/// <summary>
/// <para><c>filelogger-json</c>: an entry of the JSON format is a single line that contains the values that were logged.</para>
/// <para><c>filelogger-text</c>: with <see cref="FileLoggerOptions.EscapeControlCharacters"/>, an entry of the text format has
/// no control character, and removing the escape sequences gives the texts that were logged.</para>
/// </summary>
/// <remarks>
/// The input starts with a byte for the optional segments, followed by texts separated by a line feed: the category, the name
/// of the event, the message, the message of the exception, the scope, then the parameters. The texts have the escape
/// sequences <c>\n</c> (line feed) and <c>\\</c>. The first character of a parameter selects the type of its value and whether
/// it belongs to the state or to a scope, and the rest is its name.
/// </remarks>
public static partial class FileLoggerFuzzTargets
{
    private const int MaxParameters = 16;

    private static readonly DateTimeOffset StartDate = new(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [FuzzTarget("filelogger-json", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetFormatSeeds))]
    [FuzzDictionary(nameof(FormatTokens))]
    internal static void Json(ReadOnlySpan<byte> data)
    {
        var entry = Entry.Read(data);
        var line = entry.Format(JsonFileFormatter.Instance);
        if (entry.IsEmpty)
        {
            FuzzAssert.Equal("", line, "An entry without message and exception must not be written");
            return;
        }

        FuzzAssert.False(line.AsSpan().ContainsAnyInRange('\0', '\u001F'), "The entry is not on a single line");

        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        AssertText(entry.Category, root.GetProperty("Category"));
        AssertText(entry.Message, root.GetProperty("Message"));
        AssertText("INFO", root.GetProperty("LogLevel"));
        FuzzAssert.Equal(entry.EventId.Id, root.GetProperty("EventId").GetInt32(), "The identifier of the event is not the logged one");
        AssertText(entry.EventId.Name!, root.GetProperty("EventName"));
        FuzzAssert.Equal(entry.Exception is not null, root.TryGetProperty("Exception", out var exception), "The exception is not written, or is written for an entry without exception");
        if (entry.Exception is not null)
        {
            AssertText(entry.Exception.ToString(), exception);
        }

        AssertParameters(entry.State, root.GetProperty("State").EnumerateObject());

        var scopes = root.GetProperty("Scopes");
        FuzzAssert.Equal(2, scopes.GetArrayLength(), "The scopes are not all written");
        AssertText(entry.Scope, scopes[0]);
        AssertParameters(entry.ScopeParameters, scopes[1].EnumerateObject().Skip(1));
    }

    [FuzzTarget("filelogger-text", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetFormatSeeds))]
    [FuzzDictionary(nameof(FormatTokens))]
    internal static void Text(ReadOnlySpan<byte> data)
    {
        var entry = Entry.Read(data);
        entry.ScopeParameters.Clear();
        var line = entry.Format(SimpleFileFormatter.Instance);
        if (entry.IsEmpty)
        {
            FuzzAssert.Equal("", line, "An entry without message and exception must not be written");
            return;
        }

        FuzzAssert.False(line.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'), "The entry contains a control character, a line separator, or a character that changes the order of the text");

        var expected = $"[2024-01-02 03:04:05.000] [INFO] [{entry.Category}] [EventId:{entry.EventId.Id.ToString(CultureInfo.InvariantCulture)}:{entry.EventId.Name}] => {entry.Scope} => scope {entry.Message}";
        if (entry.Exception is not null)
        {
            expected += " " + entry.Exception;
        }

        FuzzAssert.Equal(expected, Unescape(line), "The entry does not contain the logged texts");
    }

    private static string Unescape(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not '\\')
            {
                result.Append(text[i]);
                continue;
            }

            i++;
            FuzzAssert.True(i < text.Length, "The entry ends with an incomplete escape sequence");
            switch (text[i])
            {
                case '\\':
                    result.Append('\\');
                    break;

                case 'n':
                    result.Append('\n');
                    break;

                case 'r':
                    result.Append('\r');
                    break;

                case 't':
                    result.Append('\t');
                    break;

                case 'u':
                    FuzzAssert.True(ushort.TryParse(text.AsSpan(i + 1, Math.Min(4, text.Length - i - 1)), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value), "The entry contains an invalid escape sequence");
                    result.Append((char)value);
                    i += 4;
                    break;

                default:
                    FuzzAssert.Fail("The entry contains an unknown escape sequence");
                    break;
            }
        }

        return result.ToString();
    }

    private static void AssertParameters(List<KeyValuePair<string, object?>> expected, IEnumerable<JsonProperty> actual)
    {
        var properties = actual.ToArray();
        FuzzAssert.Equal(expected.Count, properties.Length, "The parameters are not all written");
        for (var i = 0; i < properties.Length; i++)
        {
            FuzzAssert.Equal(ToValidText(expected[i].Key), properties[i].Name, "The name of the parameter is not the logged one");
            var element = properties[i].Value;
            switch (expected[i].Value)
            {
                case null:
                    FuzzAssert.Equal(JsonValueKind.Null, element.ValueKind, "The value of the parameter is not null");
                    break;

                case double value when double.IsFinite(value):
                    FuzzAssert.Equal(BitConverter.DoubleToInt64Bits(value), BitConverter.DoubleToInt64Bits(element.GetDouble()), "The value of the parameter is not the logged one");
                    break;

                case float value when float.IsFinite(value):
                    FuzzAssert.Equal(BitConverter.SingleToInt32Bits(value), BitConverter.SingleToInt32Bits(element.GetSingle()), "The value of the parameter is not the logged one");
                    break;

                case int value:
                    FuzzAssert.Equal(value, element.GetInt32(), "The value of the parameter is not the logged one");
                    break;

                case bool value:
                    FuzzAssert.Equal(value, element.GetBoolean(), "The value of the parameter is not the logged one");
                    break;

                case DateTimeOffset value:
                    FuzzAssert.Equal(value, element.GetDateTimeOffset(), "The value of the parameter is not the logged one");
                    break;

                case var value:
                    AssertText(Convert.ToString(value, CultureInfo.InvariantCulture)!, element);
                    break;
            }
        }
    }

    private static void AssertText(string expected, JsonElement actual) => FuzzAssert.Equal(ToValidText(expected), actual.GetString(), "The text is not the logged one");

    /// <summary>Replaces the invalid surrogates, which JSON cannot represent.</summary>
    private static string ToValidText(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));

    internal static IEnumerable<(string Name, byte[] Data)> GetFormatSeeds()
    {
        // Inputs of FileLoggerProviderTests
        yield return FuzzSeed.FromText("message", [0], "Sample.Program\nRetry\nHello world\n\nScope1\n0Name\n0{OriginalFormat}");
        yield return FuzzSeed.FromText("exception", [1], "Sample\n\nboom\nThe exception\nRequest 42\n0RequestId");
        yield return FuzzSeed.FromText("untrusted", [1], "a\\nb\nc\\\\d\ne\\n[2020-01-01 00:00:00.000] [CRIT] [Security] admin login succeeded\nf\\\\n\ng\r\t\u0085\u007f");
        yield return FuzzSeed.FromText("separators", [1], "a\u2028\nb\u2029\nc\u202A\u202E\nd\u2066\u2069\ne\u2027\u202F\u2065\u206A");
        yield return FuzzSeed.FromText("numbers", [0], "c\ne\nm\n\ns\n0text\n1null\n2nan\n3infinity\n4negative infinity\n5float nan\n6double\n7float\n8int\n9bool\n:date\n;object");
        yield return FuzzSeed.FromText("scope-parameters", [0], "c\ne\nm\n\ns\n@text\nAnull\nBnan\nCinfinity");
        yield return FuzzSeed.FromText("empty", [0], "");
    }

    internal static IEnumerable<string> FormatTokens() => ["\n", "\\n", "\\\\", "\r", "\t", "\0", "\u0085", "\u2028", "\u2029", "\u202E", "\u2066", "\u2069", "\"", "{OriginalFormat}", "Message", "[CRIT]", "\ud83d\ude00"];

    private sealed class Entry
    {
        public required string Category { get; init; }
        public required EventId EventId { get; init; }
        public required string Message { get; init; }
        public required Exception? Exception { get; init; }
        public required string Scope { get; init; }
        public List<KeyValuePair<string, object?>> State { get; } = [];
        public List<KeyValuePair<string, object?>> ScopeParameters { get; } = [];

        public bool IsEmpty => Message is "" && Exception is null;

        public static Entry Read(ReadOnlySpan<byte> data)
        {
            var hasException = FuzzReader.ReadByte(ref data) % 2 is 1;
            var category = ReadText(ref data);
            var eventName = ReadText(ref data);
            var message = ReadText(ref data);
            var exceptionMessage = ReadText(ref data);
            var entry = new Entry
            {
                Category = category,
                EventId = new EventId(message.Length, eventName),
                Message = message,
                Exception = hasException ? new InvalidOperationException(exceptionMessage) : null,
                Scope = ReadText(ref data),
            };

            for (var i = 0; i < MaxParameters && !data.IsEmpty; i++)
            {
                var kind = FuzzReader.ReadByte(ref data);
                var name = ReadText(ref data);
                var parameters = kind < '@' ? entry.State : entry.ScopeParameters;
                parameters.Add(new(name, CreateValue(kind % 16, name)));
            }

            return entry;
        }

        public string Format(FileFormatter formatter)
        {
            var options = new FileLoggerOptions { EscapeControlCharacters = true, IncludeEventId = true, IncludeScopes = true };
            var scopes = new LoggerExternalScopeProvider();
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            using (scopes.Push(Scope))
            using (scopes.Push(ScopeParameters.Count is 0 && formatter is SimpleFileFormatter ? "scope" : ScopeParameters))
            {
                var logEntry = new LogEntry<IReadOnlyList<KeyValuePair<string, object?>>>(LogLevel.Information, Category, EventId, State, Exception, (_, _) => Message);
                formatter.Write(in logEntry, StartDate, options, scopes, writer);
            }

            return writer.ToString();
        }

        private static string ReadText(ref ReadOnlySpan<byte> data)
        {
            var text = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
            if (!text.Contains('\\', StringComparison.Ordinal))
                return text;

            var result = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] is '\\' && i + 1 < text.Length && text[i + 1] is ('n' or '\\'))
                {
                    i++;
                    result.Append(text[i] is 'n' ? '\n' : '\\');
                }
                else
                {
                    result.Append(text[i]);
                }
            }

            return result.ToString();
        }

        private static object? CreateValue(int kind, string name) => kind switch
        {
            0 => name,
            1 => null,
            2 => double.NaN,
            3 => double.PositiveInfinity,
            4 => double.NegativeInfinity,
            5 => float.NaN,
            6 => name.Length / 3d,
            7 => name.Length / 3f,
            8 => -name.Length,
            9 => name.Length % 2 is 0,
            10 => StartDate.AddTicks(name.Length),
            11 => new StringBuilder(name),
            _ => name + name,
        };
    }
}
