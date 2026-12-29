using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Json;
using JsonPathQuery = Meziantou.Framework.Json.JsonPath;

namespace Meziantou.Framework.JsonPath.Fuzz;

/// <summary>Documents that an application receives and does not control: invalid, truncated, with repeated names, or very deep.</summary>
public static class JsonPathRobustnessFuzzTargets
{
    // Separates the expression from the document
    private const byte Separator = 0;

    // A few of the evaluations take a time that is exponential in the length of the query
    private static readonly JsonPathEvaluationOptions Options = new() { MaximumWork = 100_000 };

    // Each filter holds the previous query, "{0}"
    private static readonly string[] Filters =
    [
        "$..[?@.k && {0}]", "$..[?{0} && @.k]", "$..[?{0} || @.k]", "$..[?!{0}]", "$..[?count({0}) > 0]", "$..[?value({0}) == @]", "$[?{0}]", "$.a[?@.k && {0}]", "$[?length(value({0})) == 1]",
    ];

    private static readonly string[] Tokens =
    [
        "$", "@", "..", ".*", ".a", "['b']", "[0]", "[-1]", "[::2]", "[?@.a]", "[?@ == $.b]", "\0", "{", "}", "[", "]", ",", ":", "\"a\"", "\"\\u0061\"", "\"b\"", "\"", "\\", "\\\"", "\\\\", "\\u00", "\\uD83D\\uDE00",
        "1", "-", "1.5e", "0", "true", "nul", " ", "\n", "/**/", "//", "é",
    ];

    private static readonly JsonPathEvaluationOptions LimitedOptions = new() { MaximumWork = 100_000, MaximumResults = 2 };

    /// <summary>
    /// The matches, and the error that ends them, do not depend on the size of the reads. A limit of the number of matches
    /// ends the same ones earlier. The ones of a valid document are the
    /// ones of its <see cref="JsonNode"/>.
    /// </summary>
    [FuzzTarget("jsonpath-stream", MaxLength = 2048)]
    [FuzzSeedSource(nameof(GetStreamSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void EvaluateStream(ReadOnlySpan<byte> data)
    {
        if (!JsonPathQuery.TryParse(FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator)), out var path))
            return;

        var json = data.ToArray();
        var expected = Read(path, json, json.Length + 1, out var error);
        foreach (var chunkSize in new[] { 1, 2, 7 })
        {
            FuzzAssert.Equal(expected, Read(path, json, chunkSize, out _), $"The matches differ when the stream is read {chunkSize} bytes at a time");
        }

        // Each match is on a line, and the error follows the last one
        var lines = expected.Split('\n');
        var limited = lines.Length - 1 > LimitedOptions.MaximumResults ? $"{lines[0]}\n{lines[1]}\n{nameof(JsonPathEvaluationException)}" : expected;
        FuzzAssert.Equal(limited, Read(path, json, json.Length + 1, out _, LimitedOptions), "The limit does not return the first matches");
        FuzzAssert.Equal(limited, Read(path, json, 1, out _, LimitedOptions), "The limit does not return the first matches when the stream is read one byte at a time");

        // The error of a document that is not valid UTF-8 depends on which strings are read
        if (error is JsonPathEvaluationException || !Utf8.IsValid(json) || json.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            return;

        JsonPathResult matches;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
            matches = path.Evaluate(node, Options);
        }
        catch (JsonException)
        {
            FuzzAssert.True(error is not null, "EvaluateStream accepts an invalid document");
            return;
        }
        catch (JsonPathEvaluationException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            // An unpaired surrogate
            return;
        }

        if (error is InvalidOperationException)
            return;

        FuzzAssert.True(error is null, $"EvaluateStream reports an error for a valid document: {error}");
        var values = matches.Select(match => match.Path + "=" + (match.Value?.ToJsonString() ?? "null")).Order(StringComparer.Ordinal);
        var streamedValues = path.EvaluateStream(new MemoryStream(json)).Select(match => match.Path + "=" + (match.Value?.ToJsonString() ?? "null")).Order(StringComparer.Ordinal);
        FuzzAssert.Equal(string.Join('\n', values), string.Join('\n', streamedValues), "EvaluateStream does not give the matches of the JsonNode navigator");
    }

    // The matches, then the type of the error, if any
    private static string Read(JsonPathQuery path, byte[] json, int chunkSize, out Exception? error, JsonPathEvaluationOptions? options = null)
    {
        var builder = new StringBuilder();
        error = null;
        using var stream = new ChunkedStream(json, chunkSize);
        try
        {
            foreach (var match in path.EvaluateStream(stream, readerOptions: default, options ?? Options))
            {
                builder.Append(match.Path).Append('=');
                try
                {
                    builder.Append(match.Value?.ToJsonString() ?? "null");
                }
                finally
                {
                    // A text that is not valid UTF-16 cannot be written, and its match counts
                    builder.Append('\n');
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or JsonPathEvaluationException or InvalidOperationException)
        {
            error = ex;
            builder.Append(ex.GetType().Name);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Filters that hold queries from the root descend into the document once per level of nesting, all at the same time. The
    /// evaluation must report that it needs too much stack instead of overflowing it, which ends the process.
    /// </summary>
    [FuzzTarget("jsonpath-deep", MaxLength = 80)]
    [FuzzSeedSource(nameof(GetDeepSeeds))]
    internal static void EvaluateDeepDocument(ReadOnlySpan<byte> data)
    {
        var depth = 1 + FuzzReader.ReadByte(ref data);
        var isArray = FuzzReader.ReadByte(ref data);
        var leaf = FuzzReader.Pick(["{\"x\":{\"k\":1}}", "{\"k\":1}", "[1]", "1"], FuzzReader.ReadByte(ref data));
        var query = "$..[?@.k]";
        for (var i = 0; i < 62 && !data.IsEmpty; i++)
        {
            query = FuzzReader.Pick(Filters, FuzzReader.ReadByte(ref data)).Replace("{0}", query, StringComparison.Ordinal);
        }

        if (!JsonPathQuery.TryParse(query, out var path))
            return; // The parser limits the nesting

        var builder = new StringBuilder();
        for (var i = 0; i < depth; i++)
        {
            builder.Append(((isArray >> (i % 8)) & 1) is 0 ? "{\"a\":" : "[");
        }

        builder.Append(leaf);
        for (var i = depth - 1; i >= 0; i--)
        {
            builder.Append(((isArray >> (i % 8)) & 1) is 0 ? '}' : ']');
        }

        var json = Encoding.UTF8.GetBytes(builder.ToString());
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    var documentOptions = new JsonDocumentOptions { MaxDepth = 1000 };
                    using var document = JsonDocument.Parse(json, documentOptions);
                    TryEvaluate(() => path.Evaluate(document, Options));
                    TryEvaluate(() => path.Evaluate(JsonNode.Parse(json, documentOptions: documentOptions), Options));
                    TryEvaluate(() => path.TryEvaluateFirst(document, Options, JsonPathEvaluationMode.Lax, out _));
                    TryEvaluate(() => path.EvaluateStream(new MemoryStream(json), new JsonReaderOptions { MaxDepth = 1000 }, Options).Count());
                }
                catch (Exception ex)
                {
                    error = ExceptionDispatchInfo.Capture(ex);
                }
            },
            maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();
        error?.Throw();

        static void TryEvaluate<T>(Func<T> evaluate)
        {
            try
            {
                _ = evaluate();
            }
            catch (JsonPathEvaluationException)
            {
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStreamSeeds()
    {
        (string Query, string Json)[] seeds =
        [
            ("$.a", """{"blob":"xxxx\\\"yyyy","a":1}"""), ("$[*]", "[1.5e3,-0,true,null,\"\\u00e9\",{}]"), ("$.a", """{"a":1,"\u0061":2}"""), ("$..a", """{"a":{"a":1},"b":[{"a":2,"b":1,"b":2}]}"""),
            ("$[?@.a == $.b]", """{"b":1,"c":{"a":1}}"""), ("$[-1]", "[1,[2,{\"a\":\"b\"}]]"), ("$[*]", "[1,tru]"), ("$", "[1"), ("$[*]", "[1] 2"), ("$[*]", "[\"a\nb\"]"), ("$['b','a']", """{"a":1,"b":2}"""),
            ("$[::2]", " [ 1 , 2 , \"\" ] "), ("$[-3:]", "[1,2,3]"), ("$[-2:].*", """[{"a":1},{"b":2,"b":3}]"""), ("$", "12"), ("$", ""),
        ];

        foreach (var (query, json) in seeds)
        {
            yield return (query + " on " + json, [.. FuzzText.Encode(query), Separator, .. FuzzText.Encode(json)]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDeepSeeds()
    {
        for (var filter = 0; filter < Filters.Length; filter++)
        {
            yield return (Filters[filter], [62, 0, 0, .. Enumerable.Repeat((byte)filter, 60)]);
        }

        yield return ("deep document", [250, 0b1010_1010, 1, .. Enumerable.Repeat((byte)0, 40)]);
    }

    private sealed class ChunkedStream(byte[] data, int chunkSize) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, chunkSize));

        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, chunkSize)]);
    }
}
