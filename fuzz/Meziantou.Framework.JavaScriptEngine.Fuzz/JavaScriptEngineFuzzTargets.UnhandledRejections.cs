using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The events of the unhandled rejections (<see cref="JsEngine.UnhandledRejection"/> and
/// <see cref="JsEngine.RejectionHandled"/>): whatever the order in which the promises are rejected and handled, the events
/// are the ones of a list of the pending rejections, in the order of the rejections.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const int MaxRejectionOperations = 512;

    private static IEnumerable<(string Name, byte[] Data)> GetUnhandledRejectionsSeeds()
    {
        // Bytes of 3 and less are operations without a promise: 0 rejects a promise, 1 runs the jobs. The others handle a promise
        yield return ("unhandled-rejections", [0, 0, 0, 1]);
        yield return ("unhandled-rejections-reverse", [0, 0, 0, 0, 0, 0, 9, 8, 7, 6, 5, 4, 1]);
        yield return ("unhandled-rejections-in-order", [0, 0, 0, 0, 0, 0, 4, 5, 6, 0, 7, 8, 9, 1]);
        yield return ("unhandled-rejections-late", [0, 0, 0, 5, 1, 4, 4, 6, 0, 7, 0, 1, 8, 1]);
    }

    // Each byte of the input is an operation: reject a promise, handle a promise, or run the jobs
    [FuzzTarget("javascript-unhandled-rejections")]
    [FuzzSeedSource(nameof(GetUnhandledRejectionsSeeds))]
    internal static void UnhandledRejections(byte[] operations)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var reject = realm.Execute("globalThis.promises = []; (function (i) { promises.push(Promise.reject(i)); })");
        var handle = realm.Execute("(function (i) { promises[i].catch(() => {}); })");
        var events = new List<int>();
        engine.UnhandledRejection += (_, e) => events.Add((int)e.Reason.AsNumber());
        engine.RejectionHandled += (_, e) => events.Add(~(int)e.Reason.AsNumber());

        var expected = new List<int>();
        var pending = new List<int>();
        var reported = new HashSet<int>();
        var count = 0;
        foreach (var operation in operations.AsSpan(0, Math.Min(operations.Length, MaxRejectionOperations)))
        {
            if (operation == 0)
            {
                engine.Call(reject, JsValue.Undefined, count);
                pending.Add(count);
                count++;
            }
            else if (operation <= 3)
            {
                engine.RunJobs();
                expected.AddRange(pending);
                reported.UnionWith(pending);
                pending.Clear();
            }
            else if (count > 0)
            {
                var index = (operation - 4) % count;
                engine.Call(handle, JsValue.Undefined, index);
                if (!pending.Remove(index) && reported.Remove(index))
                {
                    expected.Add(~index);
                }
            }

            FuzzAssert.True(events.SequenceEqual(expected), $"The events are [{string.Join(',', events)}] instead of [{string.Join(',', expected)}]");
        }
    }
}
