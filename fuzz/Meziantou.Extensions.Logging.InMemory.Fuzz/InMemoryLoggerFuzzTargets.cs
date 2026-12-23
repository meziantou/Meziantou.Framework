using Meziantou.Framework.Fuzzing;
using Microsoft.Extensions.Logging;

namespace Meziantou.Extensions.Logging.InMemory.Fuzz;

/// <summary>
/// <c>inmemorylogger-entry</c>: logs a message with a state and scopes of various types. The entry must return the
/// parameters that were logged, and only these ones, even when the caller modifies the state after the call, and
/// <c>ToString</c> must not throw.
/// </summary>
/// <remarks>
/// The input starts with a byte for the type of the state, and one for the event identifier. The rest is texts separated by a
/// line feed: the name to search, the name of the event, then the parameters. The first character of a parameter selects its
/// list (the state or a scope) and the type of its value, and the rest is its name.
/// </remarks>
public static class InMemoryLoggerFuzzTargets
{
    private const int MaxParameters = 16;

    [FuzzTarget("inmemorylogger-entry", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Entry(ReadOnlySpan<byte> data)
    {
        var stateKind = FuzzReader.ReadByte(ref data) % 5;
        var eventId = FuzzReader.ReadByte(ref data) % 2;
        var name = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var eventName = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));

        // The state, a scope with the same type of pairs, and a scope that is a Dictionary<string, string>
        var state = new List<KeyValuePair<string, object?>>();
        var scope = new List<KeyValuePair<string, object?>>();
        var textScope = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < MaxParameters && !data.IsEmpty; i++)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var parameterName = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
            switch (kind % 3)
            {
                case 0:
                    state.Add(new(parameterName, CreateValue(kind / 3, parameterName)));
                    break;

                case 1:
                    scope.Add(new(parameterName, CreateValue(kind / 3, parameterName)));
                    break;

                default:
                    textScope[parameterName] = parameterName + "-value";
                    break;
            }
        }

        // A dictionary has one value per name
        if (stateKind is 1)
        {
            state = [.. state.DistinctBy(item => item.Key, StringComparer.Ordinal)];
        }

        var expected = new List<object?>();
        AddFirst(state);
        AddFirst(scope);
        if (textScope.TryGetValue(name, out var text))
        {
            expected.Add(text);
        }

        var logger = InMemoryLogger.CreateLogger("category");
        using (logger.BeginScope(scope))
        using (logger.BeginScope(textScope))
        {
            var id = new EventId(eventId, eventName);
            switch (stateKind)
            {
                case 0:
                    var list = state.ToList();
                    logger.Log(LogLevel.Information, id, list, exception: null, (_, _) => "message");
                    list.Clear();
                    break;

                case 1:
                    var dictionary = new Dictionary<string, object?>(state, StringComparer.Ordinal);
                    logger.Log(LogLevel.Information, id, dictionary, exception: null, (_, _) => "message");
                    dictionary.Clear();
                    break;

                case 2:
                    var array = state.ToArray();
                    logger.Log(LogLevel.Information, id, array, exception: null, (_, _) => "message");
                    Array.Clear(array);
                    break;

                case 3:
                    var queue = new Queue<KeyValuePair<string, object?>>(state);
                    logger.Log(LogLevel.Information, id, queue, exception: null, (_, _) => "message");
                    queue.Clear();
                    break;

                default:
                    logger.Log(LogLevel.Information, id, state.Select(item => item), exception: null, (_, _) => "message");
                    break;
            }
        }

        var entry = logger.Logs.Single();
        var found = entry.TryGetParameterValue(name, out var value);
        FuzzAssert.Equal(expected.Count > 0, found, "The parameter is not found, or is found in an entry that does not contain it");
        FuzzAssert.True(Equals(expected.FirstOrDefault(), value), "The value of the parameter is not the logged one");
        FuzzAssert.True(entry.GetAllParameterValues(name).SequenceEqual(expected), "The values of the parameters are not the logged ones");

        var display = entry.ToString();
        FuzzAssert.True(display.StartsWith("[category] Information", StringComparison.Ordinal), "ToString does not start with the category and the level");
        FuzzAssert.True(display.Contains(": message", StringComparison.Ordinal), "ToString does not contain the message");
        FuzzAssert.Equal(eventId is not 0 || eventName is not "", display.StartsWith("[category] Information (", StringComparison.Ordinal), "ToString does not show the event");

        void AddFirst(List<KeyValuePair<string, object?>> parameters)
        {
            var index = parameters.FindIndex(item => string.Equals(item.Key, name, StringComparison.Ordinal));
            if (index >= 0)
            {
                expected.Add(parameters[index].Value);
            }
        }
    }

    private static object? CreateValue(int kind, string name) => (kind % 8) switch
    {
        0 => name + "-value",
        1 => name.Length,
        2 => double.NaN,
        3 => null,
        4 => typeof(string), // Not supported by the JSON serializer
        5 => new Task<int>(() => 0), // Never completes
        6 => new { Name = name, Task = new Task<int>(() => 0) },
        _ => new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc),
    };

    internal static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        // Inputs of InMemoryLoggerTests
        yield return FuzzSeed.FromText("found-in-state", [0, 0], "UserId\n\n0UserId\n0{OriginalFormat}");
        yield return FuzzSeed.FromText("not-found-count", [0, 0], "Count\n\n0Total\n0{OriginalFormat}");
        yield return FuzzSeed.FromText("not-found-item", [0, 1], "Item\nRetry\n0Total\n0{OriginalFormat}");
        yield return FuzzSeed.FromText("found-in-scope", [1, 0], "Count\nRetry\n0Name\n1Count");
        yield return FuzzSeed.FromText("found-in-text-scope", [2, 1], "Tenant\n\n0Name\n2Tenant");
        yield return FuzzSeed.FromText("found-everywhere", [3, 1], "Name\n\n0Name\n1Name\n2Name");
        yield return FuzzSeed.FromText("values", [4, 1], "Value\n\n0a\n3b\n6c\n9d\n<e\n?f\nBg\nEh\n1i\n4j\n7k");
    }

    internal static IEnumerable<string> Tokens() => ["Count", "Item", "Keys", "Values", "Length", "Capacity", "Key", "Value", "Comparer", "{OriginalFormat}", "\n"];
}
