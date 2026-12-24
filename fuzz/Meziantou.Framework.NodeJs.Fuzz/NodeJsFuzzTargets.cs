using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.NodeJs.Internal;

namespace Meziantou.Framework.NodeJs.Fuzz;

/// <summary>
/// <list type="bullet">
/// <item><description><c>nodejs-channel</c>: whatever a process sends, every call completes, with the same outcome whatever the size of the chunks, and a result is a part of the data sent.</description></item>
/// </list>
/// </summary>
public static class NodeJsFuzzTargets
{
    // The identifiers of the requests. The first message registers a callback, whose identifier is 1.
    private const long JsonRequest = 1;
    private const long VoidRequest = 2;
    private const long ReferenceRequest = 3;
    private const long CanceledRequest = 4;

    private const string Hello = """{"version":"v24.0.0","pid":1}""" + "\n";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // Its process is never started. A connection that is not attached to the process or to a worker thread does not change the host.
    private static readonly NodeJsHost Host = new(new NodeJsHostOptions());

    private static readonly string[] Tokens =
    [
        "\n", "{", "}", "[", "]", ",", ":", "\"", "null", "true", "\\u000a", "\\ud83d",
        "{\"id\":", "\"id\"", "{\"id\":1}\n", "{\"id\":2}\n", "{\"id\":3}\n", "{\"id\":4}\n",
        ",\"result\":", ",\"reference\":", ",\"error\":{", "\"name\":\"", "\"message\":\"", "\"stack\":\"", "\"code\":\"", "\"cause\":{",
        "{\"type\":\"callback\",", "\"call\":1", "\"callback\":1", "\"args\":[", "{\"type\":\"releaseCallback\",", "{\"type\":\"workerExit\",", "\"worker\":0", "\"generation\":0", "\"exitCode\":1",
    ];

    [FuzzTarget("nodejs-channel", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetChannelSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Channel(byte chunkSize, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var expected = ReadMessages(bytes, int.MaxValue);
        var actual = ReadMessages(bytes, chunkSize + 1);
        FuzzAssert.Equal(expected, actual, "The outcome of the calls depends on the size of the chunks");
    }

    /// <summary>Sends requests, then processes the data sent by the process.</summary>
    /// <returns>A description of the outcome of the requests.</returns>
    private static string ReadMessages(byte[] data, int chunkSize)
    {
        using var stream = new ProcessStream(data, chunkSize);
        var channel = new NodeJsChannel(Host, stream);

        using var cancellationTokenSource = new CancellationTokenSource();
        var json = channel.SendRequestAsync(JsonRequest, writer => ArgumentWriter.Write(writer, channel, [JSCallback.Create(static _ => { })]), ResultKind.Json, static utf8Json => JsonElement.Parse(utf8Json), CancellationToken.None);
        var voidCall = channel.SendRequestAsync(VoidRequest, static _ => { }, ResultKind.Void, static _ => 0, CancellationToken.None);
        var reference = channel.SendRequestAsync(ReferenceRequest, static _ => { }, ResultKind.Reference, NodeJsHost.ReadReferenceId, CancellationToken.None);
        var canceled = channel.SendRequestAsync(CanceledRequest, static _ => { }, ResultKind.Json, static utf8Json => JsonElement.Parse(utf8Json), cancellationTokenSource.Token);

        // The response of the canceled call can still be received
        cancellationTokenSource.Cancel();
        FuzzAssert.True(GetException(canceled) is OperationCanceledException, "The canceled call is not canceled");
        FuzzAssert.Equal(1, channel.AbandonedCalls, "The canceled call may still be running");

        channel.StartReading();
        FuzzAssert.True(channel.ReadTask.IsCompletedSuccessfully, $"The data is not processed: {channel.ReadTask.Status} {channel.ReadTask.Exception}");
        FuzzAssert.True(channel.IsTerminated, "The channel must be terminated once the connection is closed");
        CheckHello(channel, data);

        var outcome = new StringBuilder();
        // The result can contain invalid UTF-8, which cannot be converted to a string
        Append(outcome, json, static value => Convert.ToHexString(JsonMarshal.GetRawUtf8Value(value)));
        Append(outcome, voidCall, static value => value.ToString(CultureInfo.InvariantCulture));
        Append(outcome, reference, static value => value.ToString(CultureInfo.InvariantCulture));
        outcome.Append(CultureInfo.InvariantCulture, $"abandoned: {channel.AbandonedCalls}, callbacks: {channel.CallbackCount}");
        FuzzAssert.True(channel.AbandonedCalls is 0 or 1, $"{channel.AbandonedCalls} canceled calls, but only one was canceled");

        if (json.IsCompletedSuccessfully)
        {
            FuzzAssert.True(data.AsSpan().IndexOf(JsonMarshal.GetRawUtf8Value(json.Result)) >= 0, "The result is not a part of the data");
        }

        // A call made once the connection is closed fails instead of waiting for a response
        var late = channel.SendRequestAsync(5, static _ => { }, ResultKind.Void, static _ => 0, CancellationToken.None);
        FuzzAssert.True(GetException(late) is NodeJsException, "A call made on a closed connection must fail");
        return outcome.ToString();
    }

    // The first message is the handshake, whatever it contains
    private static void CheckHello(NodeJsChannel channel, byte[] data)
    {
        FuzzAssert.True(channel.Hello.IsCompleted, "The handshake is still pending");
        var length = data.AsSpan().IndexOf((byte)'\n');
        FuzzAssert.Equal(length >= 0, channel.Hello.IsCompletedSuccessfully, "The handshake is not the first message");
        if (length >= 0)
        {
            FuzzAssert.True(channel.Hello.Result.AsSpan().SequenceEqual(data.AsSpan(0, length)), "The handshake is different");
        }
        else
        {
            FuzzAssert.True(channel.Hello.Exception?.InnerException is IOException, "The handshake must fail with an IOException");
        }
    }

    private static void Append<T>(StringBuilder outcome, Task<T> task, Func<T, string> format)
    {
        var exception = GetException(task);
        if (exception is null)
        {
            outcome.Append(CultureInfo.InvariantCulture, $"{format(task.Result)}\n");
            return;
        }

        // The other exceptions are the ones of the readers of the results
        FuzzAssert.True(exception is NodeJsException or JsonException or InvalidOperationException or FormatException, $"Unexpected exception: {exception}");
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var nodeJsException = current as NodeJsException;
            outcome.Append(CultureInfo.InvariantCulture, $"{current.GetType().Name}: {current.Message} {nodeJsException?.JavaScriptErrorName} {nodeJsException?.JavaScriptErrorCode} {nodeJsException?.JavaScriptStack}\n");
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "The caller checks the exception")]
    private static Exception? GetException(Task task)
    {
        try
        {
            // The continuations of the calls run on the thread pool
            if (!task.Wait(Timeout))
                FuzzAssert.Fail("The call never completes");

            return null;
        }
        catch (AggregateException ex)
        {
            return ex.InnerException;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetChannelSeeds()
    {
        yield return FuzzSeed.FromText("empty", [0], "");
        yield return FuzzSeed.FromText("hello", [0], Hello);
        yield return FuzzSeed.FromText("incomplete hello", [3], "{\"version\"");
        yield return FuzzSeed.FromText("results", [2], Hello + "{\"id\":1,\"result\":{\"a\":[1,null,\"\u00e9\"]}}\n{\"id\":2}\n{\"id\":3,\"reference\":1}\n{\"id\":4,\"result\":1}\n");
        yield return FuzzSeed.FromText("other order", [255], Hello + "{\"id\":4}\n{\"id\":3,\"reference\":12}\n{\"id\":2}\n{\"id\":1,\"result\":\"a}\"}\n");
        yield return FuzzSeed.FromText("errors", [16], Hello + "{\"id\":1,\"error\":{\"name\":\"TypeError\",\"message\":\"a\\nb\",\"stack\":\"at a\",\"code\":\"ENOENT\",\"cause\":{\"message\":\"c\",\"cause\":{}}}}\n{\"id\":2,\"error\":{}}\n{\"id\":3,\"error\":{\"message\":1}}\n{\"id\":4,\"error\":{\"message\":\"d\"}}\n");
        yield return FuzzSeed.FromText("canceled reference", [1], Hello + "{\"id\":4,\"reference\":5}\n{\"id\":4,\"reference\":5}\n");
        yield return FuzzSeed.FromText("invalid result", [9], Hello + "{\"id\":1,\"result\":{\"a\":}\n{\"id\":3,\"reference\":\"a\"}\n{\"id\":2}\n");
        yield return FuzzSeed.FromText("no result", [9], Hello + "{\"id\":1}\n{\"id\":3}\n");
        yield return FuzzSeed.FromText("two properties", [9], Hello + "{\"id\":1,\"result\":1,\"other\":2}\n");
        yield return FuzzSeed.FromText("callback", [7], Hello + "{\"type\":\"callback\",\"call\":1,\"callback\":1,\"args\":[1,{\"a\":2}]}\n{\"type\":\"releaseCallback\",\"callback\":1}\n{\"id\":1,\"result\":null}\n");
        yield return FuzzSeed.FromText("unknown callback", [7], Hello + "{\"type\":\"callback\",\"call\":1,\"callback\":2,\"args\":[]}\n{\"id\":2}\n");
        yield return FuzzSeed.FromText("notice", [7], Hello + "{\"type\":\"workerExit\",\"worker\":0,\"generation\":0,\"exitCode\":1}\n");
        yield return FuzzSeed.FromText("unknown message", [7], Hello + "{\"type\":\"other\"}\n{\"id\":2}\n");
        yield return FuzzSeed.FromText("not a message", [0], Hello + "\n");
        yield return FuzzSeed.FromText("not JSON", [0], Hello + "Segmentation fault\n{\"id\":2}\n");
        yield return FuzzSeed.FromText("incomplete message", [5], Hello + "{\"id\":2}\n{\"id\":1,\"result\":1}");
        yield return FuzzSeed.FromText("invalid identifiers", [5], Hello + "{\"id\":2}\n{\"id\":99,\"result\":1}\n{\"id\":1.5}\n");
    }
}
