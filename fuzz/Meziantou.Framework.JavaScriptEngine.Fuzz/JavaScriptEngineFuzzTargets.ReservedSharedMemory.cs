using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The <c>SharedArrayBuffer</c> objects of a block whose memory is reserved and committed as it grows
/// (<see cref="JsSharedDataBlock.TryCreateReserved"/>) behave as the ones of a pinned block (<see cref="JsSharedDataBlock.TryCreate"/>):
/// the same script, run on each block, leaves the same bytes and the same length in both, with the same outcome. The
/// script reads and writes the views of the buffers, grows them, and uses <c>Atomics</c>; a block never shrinks nor
/// exceeds its maximum byte length.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    // Larger than the size that TryCreateReserved allocates as a pinned array
    private const int ReservedSharedMemoryMaxByteLength = 4 * 1024 * 1024;

    private static readonly string[] ReservedSharedMemoryTokens =
    [
        "sab", "fixed", "growable", "new Int32Array(sab)", "new BigInt64Array(growable)", "new Uint8Array(growable)", "new Float64Array(sab, 8)", "new DataView(growable)", "new Uint16Array(fixed, 2, 3)",
        "growable.grow(", "sab.grow(", ".byteLength", ".maxByteLength", ".growable", ".slice(", ".fill(", ".set(", ".copyWithin(", ".subarray(", ".setFloat64(", ".getInt32(",
        "Atomics.store(", "Atomics.load(", "Atomics.add(", "Atomics.sub(", "Atomics.and(", "Atomics.exchange(", "Atomics.compareExchange(", "Atomics.wait(", "Atomics.notify(",
        "0", "1", "-1", "8", "16", "4095", "4096", "4097", "65536", "65537", "1048576", "4194304", "4194305", "2 ** 31", "NaN", "0n", "-1n", "Infinity",
    ];

    private const string ReservedSharedMemorySeed = """
        const bytes = new Uint8Array(growable);
        bytes.fill(7);
        growable.grow(4097);
        const all = new Uint8Array(growable);
        all.set([1, 2, 3], 4094);
        const i32 = new Int32Array(sab);
        Atomics.add(i32, 1, 5);
        growable.grow(65536 + 3);
        const view = new DataView(growable);
        view.setFloat64(65528, Math.PI);
        [Atomics.load(i32, 1), all[4095], new Uint8Array(growable)[65537], fixed.byteLength, growable.byteLength, sab.byteLength]
        """;

    private static IEnumerable<(string Name, byte[] Data)> GetReservedSharedMemorySeeds()
    {
        yield return FuzzSeed.FromText("reserved-shared-memory", ReservedSharedMemorySeed);
        yield return FuzzSeed.FromText("reserved-shared-memory-limits", "const r = []; for (const n of [16, 15, 4194304, 4194305, 2 ** 31, -1, NaN]) { try { growable.grow(n); r.push(growable.byteLength); } catch (e) { r.push(e.name); } } new Uint8Array(growable).fill(255); r");
        yield return FuzzSeed.FromText("reserved-shared-memory-atomics", "growable.grow(8192); const b = new BigInt64Array(growable); Atomics.store(b, 1023, -1n); [Atomics.compareExchange(b, 1023, -1n, 5n), Atomics.wait(new Int32Array(sab), 0, 0, 0), Atomics.notify(new Int32Array(growable), 2047), Atomics.exchange(new Int32Array(fixed), 3, 9)]");
        yield return FuzzSeed.FromText("reserved-shared-memory-copies", "growable.grow(65536); const u = new Uint8Array(growable); for (let i = 0; i < 300; i++) u[i * 211 % 65536] = i; u.copyWithin(4000, 0, 200); [growable.slice(3990, 4010).byteLength, new Uint8Array(sab.slice(0, 8)).join(), u.subarray(4090, 4110).join()]");
        yield return FuzzSeed.FromText("reserved-shared-memory-out-of-bounds", "const u = new Uint32Array(growable, 4, 2); u[2] = 1; u[-1] = 1; const r = [u.length, u[2]]; try { new Int32Array(growable, 16, 1); } catch (e) { r.push(e.name); } try { Atomics.store(new Int32Array(growable), 4, 1); } catch (e) { r.push(e.name); } r");
    }

    // The input is a script that uses 'sab' (a SharedArrayBuffer of the block), 'fixed' (a fixed-length SharedArrayBuffer
    // of its first 16 bytes) and 'growable' (a growable SharedArrayBuffer whose grow() grows the block)
    [FuzzTarget("javascript-reserved-shared-memory")]
    [FuzzSeedSource(nameof(GetReservedSharedMemorySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(ReservedSharedMemoryTokens))]
    internal static void ReservedSharedMemory(string code)
    {
        var reserved = JsSharedDataBlock.TryCreateReserved(16, ReservedSharedMemoryMaxByteLength)!;
        var pinned = JsSharedDataBlock.TryCreate(16, ReservedSharedMemoryMaxByteLength)!;
        var reservedOutcome = RunOnSharedDataBlock(code, reserved);
        var pinnedOutcome = RunOnSharedDataBlock(code, pinned);

        foreach (var block in (ReadOnlySpan<JsSharedDataBlock>)[reserved, pinned])
        {
            FuzzAssert.True(block.ByteLength is >= 16 and <= ReservedSharedMemoryMaxByteLength, $"The block has {block.ByteLength} bytes, outside [16, {ReservedSharedMemoryMaxByteLength}]");
        }

        // The time and the memory limits depend on each run (its speed, the caches initialized by the first run): the
        // outcomes are compared only when neither stopped a run
        if (reservedOutcome is null || pinnedOutcome is null)
            return;

        FuzzAssert.Equal(pinnedOutcome, reservedOutcome, "The script has another outcome on the reserved block");
        FuzzAssert.Equal(pinned.ByteLength, reserved.ByteLength, "The reserved block has another byte length");
        var mismatch = reserved.GetSpan().CommonPrefixLength(pinned.GetSpan());
        FuzzAssert.True(mismatch == reserved.ByteLength, $"The reserved block has another byte at {mismatch}");
    }

    /// <summary>Runs the script on the buffers of a block, and returns its outcome; null when the time or the memory limit stopped it.</summary>
    private static string? RunOnSharedDataBlock(string code, JsSharedDataBlock block)
    {
        // The waiters complete every wait at once: the script does not block, and both runs wait alike
        block.Waiters = new CheckingWaiters(block);
        // The clock and Math.random are fixed: the two runs of a script compute the same values
        using var engine = CreateEngine(loader: null, FixedTimeProvider.Instance);
        var realm = CreateDeterministicRealm(engine);
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("sab", realm.CreateSharedArrayBuffer(block));
            realm.GlobalObject.SetProperty("fixed", realm.CreateSharedArrayBuffer(block, 16));
            realm.GlobalObject.SetProperty("growable", realm.CreateGrowableSharedArrayBuffer(block, (_, newByteLength) =>
            {
                if (!block.TryGrow(newByteLength))
                    ThrowHelper.ThrowRangeError("The block cannot grow");
            }));
        }

        try
        {
            var result = realm.Execute(code, "shared-memory.js");
            using (engine.Enter())
            {
                return "ok:" + (result.IsObject ? "object" : result.ToString());
            }
        }
        catch (JsException)
        {
            return "error";
        }
        catch (JsSyntaxErrorException)
        {
            return "syntax-error";
        }
        catch (JsTerminationException ex) when (ex.Reason is not (JsTerminationReason.Timeout or JsTerminationReason.MemoryLimit))
        {
            return "terminated:" + ex.Reason;
        }
        catch (JsTerminationException)
        {
            return null;
        }
    }
}
