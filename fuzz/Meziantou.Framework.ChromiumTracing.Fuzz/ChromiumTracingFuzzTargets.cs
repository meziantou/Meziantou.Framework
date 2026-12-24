using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.ChromiumTracing.Fuzz;

/// <summary>
/// Writes events with arbitrary properties, some of which fail to be written, and checks that the trace is a JSON array
/// that holds the others, with their properties.
/// </summary>
public static class ChromiumTracingFuzzTargets
{
    private const int MaxArguments = 4;
    private const int SnapshotFlag = 0x80;
    private const int SnapshotEventType = 12; // The index of ChromiumTracingObjectSnapshotEvent in EventFactories

    // The first timestamp that is written as a date, relative to the Unix epoch
    private static readonly DateTimeOffset FirstDate = new(((1L << 53) + 1) * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);

    private enum Fault
    {
        None,

        /// <summary>The token is canceled before the call.</summary>
        CanceledBefore,

        /// <summary>The token is canceled while the stream writes the event.</summary>
        CanceledByTheWrite,

        /// <summary>The stream rejects the write.</summary>
        StreamFailure,
    }

    private static readonly Func<int, string, ChromiumTracingEvent>[] EventFactories =
    [
        (_, _) => new ChromiumTracingInstantEvent(),
        (id, _) => new ChromiumTracingCompleteEvent { Duration = TimeSpan.FromMicroseconds(id) },
        (id, _) => new ChromiumTracingCounterEvent { Id = id },
        (_, _) => new ChromiumTracingDurationBeginEvent(),
        (_, _) => new ChromiumTracingDurationEndEvent(),
        (id, _) => new ChromiumTracingAsyncBeginEvent { Id = id },
        (id, _) => new ChromiumTracingAsyncInstantEvent { Id = id },
        (id, _) => new ChromiumTracingAsyncEndEvent { Id = id },
        (id, _) => new ChromiumTracingFlowBeginEvent { Id = id },
        (id, _) => new ChromiumTracingFlowStepEvent { Id = id },
        (id, _) => new ChromiumTracingFlowEndEvent { Id = id, BindingPoint = BindingPoint.EnclosingSlice },
        (_, id) => new ChromiumTracingObjectCreatedEvent { Id = id },
        (_, id) => new ChromiumTracingObjectSnapshotEvent { Id = id },
        (_, id) => new ChromiumTracingObjectDestroyedEvent { Id = id },
        (_, id) => new ChromiumTracingContextBeginEvent { Id = id },
        (_, id) => new ChromiumTracingContextEndEvent { Id = id },
        (_, id) => new ChromiumTracingMemoryDumpProcessEvent { Id = id },
        (_, id) => new ChromiumTracingMemoryDumpGlobalEvent { Id = id },
        (_, id) => new ChromiumTracingLinkIdEvent { Id = id },
        (_, _) => new ChromiumTracingMarkEvent(),
        (_, _) => new ChromiumTracingClockSyncEvent(),
        (_, _) => new ChromiumTracingMetadataEvent(),
    ];

    /// <summary>
    /// The input is a byte of options (use a serializer context), then the events. An event is its type, a byte with the
    /// fault that occurs while it is written, the number of arguments and the snapshot flag, its timestamp (8 bytes), a
    /// number (4 bytes), its name and its string id, each one followed by a NUL byte, and its arguments: the type of the
    /// value, the value (8 bytes), and the name followed by a NUL byte.
    /// </summary>
    [FuzzTarget("chromium-tracing-writer")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(GetTokens))]
    internal static void Writer(byte options, ReadOnlySpan<byte> data)
    {
        var events = new List<(ChromiumTracingEvent Event, Fault Fault)>();
        while (!data.IsEmpty)
        {
            var tracingEvent = ReadEvent(ref data, out var fault);
            events.Add((tracingEvent, fault));
        }

        WriteAndCheckAsync(events, (options & 1) != 0 ? FuzzJsonContext.Default : null).GetAwaiter().GetResult();
    }

    private static async Task WriteAndCheckAsync(List<(ChromiumTracingEvent Event, Fault Fault)> events, FuzzJsonContext? context)
    {
        using var stream = new FaultyStream();
        var expectedEvents = new List<ChromiumTracingEvent>();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false, context))
        {
            foreach (var (tracingEvent, fault) in events)
            {
                if (await WriteAsync(writer, stream, tracingEvent, fault, canSerializePayload: context is not null))
                {
                    expectedEvents.Add(tracingEvent);
                }
            }
        }

        CheckTrace(stream.ToArray(), expectedEvents);
    }

    private static ChromiumTracingEvent ReadEvent(ref ReadOnlySpan<byte> data, out Fault fault)
    {
        var createEvent = FuzzReader.Pick(EventFactories, FuzzReader.ReadByte(ref data));
        var flags = FuzzReader.ReadByte(ref data);
        fault = (Fault)(flags & 3);
        var argumentCount = ((flags & ~SnapshotFlag) >> 2) % (MaxArguments + 1);
        var ticks = ReadInt64(ref data, length: 8);
        var number = (int)ReadInt64(ref data, length: 4);
        var name = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var id = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));

        var tracingEvent = createEvent(number, id);
        if (tracingEvent is not ChromiumTracingClockSyncEvent)
        {
            tracingEvent.Name = name;
        }

        tracingEvent.Timestamp = new DateTimeOffset((long)((ulong)ticks % (ulong)DateTimeOffset.MaxValue.Ticks), TimeSpan.Zero);
        tracingEvent.ProcessId = number;
        if (argumentCount > 0)
        {
            var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < argumentCount; i++)
            {
                var value = ReadArgumentValue(ref data);
                arguments[FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0))] = value;
            }

            tracingEvent.Arguments = arguments;
        }

        if ((flags & SnapshotFlag) != 0 && tracingEvent is ChromiumTracingObjectSnapshotEvent snapshotEvent)
        {
            snapshotEvent.Snapshot = new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = number };
        }

        return tracingEvent;
    }

    private static object? ReadArgumentValue(ref ReadOnlySpan<byte> data)
    {
        var kind = FuzzReader.ReadByte(ref data);
        var bits = ReadInt64(ref data, length: 8);
        return (kind % 9) switch
        {
            0 => BitConverter.Int64BitsToDouble(bits),
            1 => BitConverter.Int32BitsToSingle((int)bits),
            2 => bits,
            3 => (ulong)bits,
            4 => (bits & 1) != 0,
            5 => bits.ToString(CultureInfo.InvariantCulture),
            6 => new FuzzPayload(BitConverter.Int64BitsToDouble(bits)),
            7 => new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = BitConverter.Int64BitsToDouble(bits) },
            _ => null,
        };
    }

    private static long ReadInt64(ref ReadOnlySpan<byte> data, int length)
    {
        length = Math.Min(length, data.Length);
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        buffer.Clear();
        data[..length].CopyTo(buffer);
        data = data[length..];
        return BinaryPrimitives.ReadInt64LittleEndian(buffer);
    }

    /// <summary>Writes an event, checks that the call fails as expected, and returns whether the event is in the trace.</summary>
    private static async Task<bool> WriteAsync(ChromiumTracingWriter writer, FaultyStream stream, ChromiumTracingEvent tracingEvent, Fault fault, bool canSerializePayload)
    {
        using var cts = new CancellationTokenSource();
        switch (fault)
        {
            case Fault.CanceledBefore:
                await cts.CancelAsync();
                break;

            case Fault.CanceledByTheWrite:
                stream.OnWrite = cts.Cancel;
                break;

            case Fault.StreamFailure:
                stream.OnWrite = () => throw new IOException("The stream rejects the write");
                break;
        }

        Exception? exception = null;
        try
        {
            await writer.WriteEventAsync(tracingEvent, cts.Token);
        }
        catch (Exception ex) when (ex is NotSupportedException or OperationCanceledException or IOException)
        {
            exception = ex;
        }
        finally
        {
            stream.OnWrite = null;
        }

        var expectedException = tracingEvent.Arguments?.Values.Any(value => value is FuzzPayload) is true && !canSerializePayload
            ? typeof(NotSupportedException)
            : fault switch
            {
                Fault.CanceledBefore => typeof(OperationCanceledException),
                Fault.StreamFailure => typeof(IOException),
                _ => null,
            };
        FuzzAssert.True(expectedException is null ? exception is null : expectedException.IsInstanceOfType(exception), $"Expected {expectedException?.Name ?? "no exception"} for the fault {fault}, but got {exception}");
        return exception is null;
    }

    private static void CheckTrace(byte[] trace, List<ChromiumTracingEvent> expectedEvents)
    {
        using var document = JsonDocument.Parse(trace);
        FuzzAssert.Equal(expectedEvents.Count, document.RootElement.GetArrayLength(), "The number of events differs");

        var index = 0;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var expected = expectedEvents[index];
            FuzzAssert.Equal(expected.Type, element.GetProperty("ph").GetString(), "The phase differs");
            FuzzAssert.Equal(ToValidText(expected.Name!), element.GetProperty("name").GetString(), "The name differs");
            FuzzAssert.Equal(expected.ProcessId, element.GetProperty("pid").GetInt32(), "The process differs");

            // The first 2^53 microseconds of year 1 are elapsed times, added to the default value. The later ones are dates.
            var origin = expected.Timestamp < FirstDate ? default : DateTimeOffset.UnixEpoch;
            var timestamp = element.GetProperty("ts");
            FuzzAssert.Equal((long)Math.Floor((expected.Timestamp - origin).Ticks / 10m), timestamp.GetInt64(), "The timestamp differs");
            if (expected.Timestamp.Year is < 285 or (> 1700 and < 2250))
            {
                FuzzAssert.Equal(timestamp.GetInt64(), (long)timestamp.GetDouble(), "The viewers cannot read the timestamp exactly");
            }
            if (expected is ChromiumTracingCompleteEvent completeEvent)
            {
                FuzzAssert.Equal(completeEvent.Duration, TimeSpan.FromMicroseconds(element.GetProperty("dur").GetInt64()), "The duration differs");
            }

            CheckId(expected, element);
            CheckArguments(expected, element);
            index++;
        }
    }

    private static void CheckId(ChromiumTracingEvent expected, JsonElement element)
    {
        object? id = expected switch
        {
            ChromiumTracingCounterEvent e => e.Id,
            ChromiumTracingAsyncEvent e => e.Id,
            ChromiumTracingFlowEvent e => e.Id,
            ChromiumTracingObjectEvent e => e.Id,
            ChromiumTracingContextEvent e => e.Id,
            ChromiumTracingMemoryDumpEvent e => e.Id,
            ChromiumTracingLinkIdEvent e => e.Id,
            _ => null,
        };

        FuzzAssert.Equal(id is not null, element.TryGetProperty("id", out var actual), "The presence of the id differs");
        if (id is int number)
        {
            FuzzAssert.Equal(number, actual.GetInt32(), "The id differs");
        }
        else if (id is string text)
        {
            FuzzAssert.Equal(ToValidText(text), actual.GetString(), "The id differs");
        }
    }

    private static void CheckArguments(ChromiumTracingEvent expected, JsonElement element)
    {
        var arguments = expected.Arguments;
        FuzzAssert.Equal(arguments is not null, element.TryGetProperty("args", out var actualArguments), "The presence of the arguments differs");
        if (expected is ChromiumTracingObjectSnapshotEvent { Snapshot: not null })
        {
            FuzzAssert.True(actualArguments.GetProperty("snapshot").ValueKind is JsonValueKind.Object, "The snapshot is not in the arguments");
        }

        if (arguments is null)
            return;

        // The names can be the same once their unpaired surrogates are replaced, so the arguments are compared in order
        var actual = actualArguments.EnumerateObject().ToList();
        FuzzAssert.Equal(arguments.Count, actual.Count, "The number of arguments differs");
        var index = 0;
        foreach (var (name, value) in arguments)
        {
            FuzzAssert.Equal(ToValidText(name), actual[index].Name, "The name of an argument differs");
            CheckValue(value, actual[index].Value);
            index++;
        }
    }

    private static void CheckValue(object? expected, JsonElement actual)
    {
        switch (expected)
        {
            case null:
                FuzzAssert.Equal(JsonValueKind.Null, actual.ValueKind, "The value of an argument is not null");
                break;
            case double value when !double.IsFinite(value):
                FuzzAssert.Equal(value.ToString(CultureInfo.InvariantCulture), actual.GetString(), "The value of an argument differs");
                break;
            case float value when !float.IsFinite(value):
                FuzzAssert.Equal(value.ToString(CultureInfo.InvariantCulture), actual.GetString(), "The value of an argument differs");
                break;
            case double value:
                FuzzAssert.Equal(value, actual.GetDouble(), "The value of an argument differs");
                break;
            case float value:
                FuzzAssert.Equal(value, actual.GetSingle(), "The value of an argument differs");
                break;
            case long value:
                FuzzAssert.Equal(value, actual.GetInt64(), "The value of an argument differs");
                break;
            case ulong value:
                FuzzAssert.Equal(value, actual.GetUInt64(), "The value of an argument differs");
                break;
            case bool value:
                FuzzAssert.Equal(value, actual.GetBoolean(), "The value of an argument differs");
                break;
            case string value:
                FuzzAssert.Equal(value, actual.GetString(), "The value of an argument differs");
                break;
            case FuzzPayload value:
                CheckValue(value.Value, actual.GetProperty(nameof(FuzzPayload.Value)));
                break;
            case Dictionary<string, object?> values:
                foreach (var (name, value) in values)
                {
                    // The name of the dictionary of a snapshot is the one of its event
                    FuzzAssert.Equal(ToValidText(name), actual.EnumerateObject().Single().Name, "The name of a nested value differs");
                    if (value is int number)
                    {
                        FuzzAssert.Equal(number, actual.EnumerateObject().Single().Value.GetInt32(), "A nested value differs");
                    }
                    else
                    {
                        CheckValue(value, actual.EnumerateObject().Single().Value);
                    }
                }

                break;
            default:
                FuzzAssert.Fail($"Unexpected argument of type {expected.GetType()}");
                break;
        }
    }

    // JSON cannot hold an unpaired surrogate: the writer replaces it
    private static string ToValidText(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var timestamp = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;

        yield return ("empty", []);
        for (var i = 0; i < EventFactories.Length; i++)
        {
            yield return ($"event-{i.ToString(CultureInfo.InvariantCulture)}", [0, .. Event(i, Fault.None, timestamp, 1, "name", "id-1")]);
        }

        yield return ("elapsed", [0, .. Event(0, Fault.None, TimeSpan.TicksPerHour, 1, "name", "")]);
        yield return ("last-elapsed", [0, .. Event(0, Fault.None, FirstDate.Ticks - 1, 1, "name", "")]);
        yield return ("first-date", [0, .. Event(0, Fault.None, FirstDate.Ticks, 1, "name", "")]);
        yield return ("old-date", [0, .. Event(0, Fault.None, new DateTime(500, 1, 1).Ticks, 1, "name", "")]);

        for (var kind = 0; kind < 9; kind++)
        {
            yield return ($"argument-{kind.ToString(CultureInfo.InvariantCulture)}", [1, .. Event(0, Fault.None, 0, 1, "name", "", (kind, 1, "value"))]);
        }

        yield return ("nan", [0, .. Event(2, Fault.None, timestamp, 1, "c", "", (0, BitConverter.DoubleToInt64Bits(double.NaN), "ratio"))]);
        yield return ("infinity", [0, .. Event(2, Fault.None, timestamp, 1, "c", "", (0, BitConverter.DoubleToInt64Bits(double.PositiveInfinity), "ratio"), (1, BitConverter.SingleToInt32Bits(float.NegativeInfinity), "float"))]);
        yield return ("unknown-type", [0, .. Event(0, Fault.None, 0, 1, "before", ""), .. Event(0, Fault.None, 0, 1, "unserializable", "", (6, 1, "value")), .. Event(0, Fault.None, 0, 1, "after", "")]);
        yield return ("snapshot", [0, .. Event(SnapshotEventType, Fault.None, timestamp, 1, "Connection", "connection-1"), .. Event(SnapshotEventType, Fault.None, timestamp, 1, "Connection", "connection-1", (2, 1, "other"))]);
        foreach (var fault in new[] { Fault.CanceledBefore, Fault.CanceledByTheWrite, Fault.StreamFailure })
        {
            yield return ($"first-{fault}", [0, .. Event(0, fault, 0, 1, "a", ""), .. Event(0, Fault.None, 0, 1, "b", "")]);
            yield return ($"second-{fault}", [0, .. Event(0, Fault.None, 0, 1, "a", ""), .. Event(0, fault, 0, 1, "b", ""), .. Event(0, Fault.None, 0, 1, "c", "")]);
        }

        static byte[] Event(int type, Fault fault, long ticks, int number, string name, string id, params ReadOnlySpan<(int Kind, long Value, string Name)> arguments)
        {
            var result = new List<byte> { (byte)type, (byte)((int)fault | (arguments.Length << 2) | (type == SnapshotEventType ? SnapshotFlag : 0)) };
            result.AddRange(BitConverter.GetBytes(ticks));
            result.AddRange(BitConverter.GetBytes(number));
            result.AddRange([.. FuzzText.Encode(name), 0, .. FuzzText.Encode(id), 0]);
            foreach (var argument in arguments)
            {
                result.Add((byte)argument.Kind);
                result.AddRange(BitConverter.GetBytes(argument.Value));
                result.AddRange([.. FuzzText.Encode(argument.Name), 0]);
            }

            return [.. result];
        }
    }

    private static byte[][] GetTokens() =>
    [
        BitConverter.GetBytes(double.NaN),
        BitConverter.GetBytes(double.PositiveInfinity),
        BitConverter.GetBytes(double.NegativeInfinity),
        BitConverter.GetBytes(-0d),
        BitConverter.GetBytes(double.Epsilon),
        BitConverter.GetBytes(float.NaN),
        BitConverter.GetBytes(float.PositiveInfinity),
        BitConverter.GetBytes(DateTimeOffset.UnixEpoch.Ticks),
        BitConverter.GetBytes(DateTimeOffset.UnixEpoch.Ticks - 1),
        BitConverter.GetBytes(DateTimeOffset.MaxValue.Ticks),
        [.. "snapshot"u8, 0],
        [.. "clock_sync"u8, 0],
        [.. "\""u8],
        [.. "\\"u8],
        [.. "\n"u8],
        [.. "\u2028"u8],
        [.. "\u00e9"u8],
        [0xED, 0xA0, 0x80], // An unpaired surrogate
        [0xFF],
    ];
}
