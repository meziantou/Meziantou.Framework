using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meziantou.AspNetCore.Components.LogViewer.Fuzz;

/// <summary><see cref="LogEntryDetails"/> renders any object: the graph can have cycles, endless sequences, and members that throw.</summary>
public static partial class LogEntryDetailsFuzzTargets
{
    private const int MaxRows = 5_000;
    private const int MaxJsonLength = 1024 * 1024;

    /// <summary>The component never throws, and its output is bounded whatever the graph.</summary>
    [FuzzTarget("aspnetcore-components-logviewer-details", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void Render(byte options, byte maxDepth, ReadOnlySpan<byte> graph)
    {
        var format = (options & 1) is 0 ? LogDetailsDisplayFormat.Table : LogDetailsDisplayFormat.Json;
        var data = CreateGraph(graph);

        var html = RenderComponent(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [nameof(LogEntryDetails.Data)] = data,
            [nameof(LogEntryDetails.Format)] = format,
            [nameof(LogEntryDetails.CanChangeDisplayFormat)] = false,
            [nameof(LogEntryDetails.MaxDepth)] = (int)maxDepth,
        });

        // Each table can end with a row that tells that some items are missing
        var tables = TableRegex().Count(html);
        var rows = RowRegex().Count(html);
        FuzzAssert.True(rows - tables <= MaxRows, $"The table has {rows} rows for {tables} tables");
        FuzzAssert.True(format is LogDetailsDisplayFormat.Table || tables is 0, "The JSON view contains a table");

        if (format is LogDetailsDisplayFormat.Json)
        {
            // The length of an encoded character is at most 10
            FuzzAssert.True(html.Length <= (MaxJsonLength + 100) * 10, $"The JSON has {html.Length} characters");
        }
    }

    private static string RenderComponent(Dictionary<string, object?> parameters)
    {
        using var renderer = new HtmlRenderer(EmptyServiceProvider.Instance, NullLoggerFactory.Instance);
        return renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<LogEntryDetails>(ParameterView.FromDictionary(parameters));
            return output.ToHtmlString();
        }).GetAwaiter().GetResult();
    }

    // The bytes are instructions: each one creates a value, and adds it to a container that already exists. The objects can
    // be added to several containers, and to the ones they contain.
    private static Item CreateGraph(ReadOnlySpan<byte> data)
    {
        var root = new Item();
        var containers = new List<object> { root };
        while (!data.IsEmpty)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var argument = FuzzReader.ReadByte(ref data);
            var parent = containers[FuzzReader.ReadByte(ref data) % containers.Count];
            var value = CreateValue(kind, argument, containers);
            if (value is Item or List<object?> or Dictionary<string, object?> or Hashtable && !containers.Contains(value, ReferenceEqualityComparer.Instance))
            {
                containers.Add(value);
            }

            Add(parent, value, argument);
        }

        return root;
    }

    private static object? CreateValue(byte kind, byte argument, List<object> containers) => (kind % 18) switch
    {
        0 => new Item(),
        1 => new List<object?>(),
        2 => new Dictionary<string, object?>(StringComparer.Ordinal),
        3 => new Hashtable(),
        4 => containers[argument % containers.Count],
        5 => (int)argument,
        6 => "text " + (char)argument,
        7 => (DayOfWeek)argument,
        8 => null,
        9 => new byte[argument * 10],
        10 => EndlessSequence(argument),
        11 => ThrowingSequence(argument),
        12 => new ThrowingItem(argument),
        13 => new InvalidOperationException("error " + (char)argument, new ThrowingMessageException()),
        14 => new JsonObject { ["a"] = new JsonArray(argument, new JsonObject()) },
        15 => JsonSerializer.SerializeToElement(new[] { argument }),
        16 => new GrowingItem(),
        _ => (double)argument / 0,
    };

    private static void Add(object container, object? value, byte argument)
    {
        switch (container)
        {
            case Item item when (argument & 1) is 0:
                item.First = value;
                break;

            case Item item:
                item.Second = value;
                break;

            case List<object?> list:
                list.Add(value);
                break;

            case Dictionary<string, object?> dictionary:
                dictionary["key" + (char)argument] = value;
                break;

            case Hashtable table:
                table[(int)argument] = value;
                break;
        }
    }

    private static IEnumerable<object> EndlessSequence(int value)
    {
        while (true)
        {
            yield return (value % 3) switch
            {
                0 => value,
                1 => new GrowingItem(),
                _ => EndlessSequence(value / 3),
            };
        }
    }

    private static IEnumerable<int> ThrowingSequence(int count)
    {
        for (var i = 0; i < count; i++)
        {
            yield return i;
        }

        throw CreateException(count);
    }

    // The message of an exception can throw too
    private static Exception CreateException(int value) => (value & 1) is 0 ? new InvalidOperationException("error") : new ThrowingMessageException();

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (byte options = 0; options < 2; options++)
        {
            for (byte kind = 0; kind < 18; kind++)
            {
                yield return ($"kind-{kind}-{options}", [options, 32, kind, 3, 0]);
                yield return ($"kind-{kind}-{options}-even", [options, 32, kind, 2, 0]);
            }

            yield return ($"cycle-{options}", [options, 32, 1, 0, 0, 0, 0, 1, 4, 0, 2, 4, 1, 2]);
            yield return ($"shared-{options}", [options, 32, 0, 0, 0, 4, 1, 0, 0, 0, 1, 4, 2, 1, 5, 1, 2]);
            yield return ($"endless-growing-{options}", [options, 32, 10, 1, 0]);
            yield return ($"depth-{options}", [options, 1, 0, 0, 0, 5, 1, 1]);
            yield return ($"dictionary-{options}", [options, 32, 2, 0, 0, 5, 65, 1, 3, 66, 1, 9, 100, 2]);
        }
    }

    [GeneratedRegex("<table", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex TableRegex();

    [GeneratedRegex("<tr", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex RowRegex();

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public static EmptyServiceProvider Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }

    private sealed class Item
    {
        public object? First { get; set; }

        public object? Second { get; set; }
    }

#pragma warning disable CA1822 // The component only reads the instance properties
    private sealed class GrowingItem
    {
        public GrowingItem Left => new();

        public GrowingItem Right => new();
    }

    private sealed class ThrowingItem(int value)
    {
        public int Value => 1;

        public int Error => throw CreateException(value);
    }
#pragma warning restore CA1822

    private sealed class ThrowingMessageException : Exception
    {
        public ThrowingMessageException()
        {
        }

        public ThrowingMessageException(string message)
            : base(message)
        {
        }

        public ThrowingMessageException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public override string Message => throw new InvalidOperationException("message");
    }
}
