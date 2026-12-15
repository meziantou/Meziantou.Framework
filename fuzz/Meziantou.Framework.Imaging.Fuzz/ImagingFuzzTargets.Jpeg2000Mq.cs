using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The arithmetic decoder of the coding passes of JPEG 2000 (<see cref="Jpeg2000Tier1MqDecoder"/>) against the one that
/// follows the flow charts of the Recommendation (<see cref="Jpeg2000MqDecoder"/>): on an arbitrary codeword segment, they take
/// the same decisions and leave the contexts in the same states. The input is the initial states of four contexts, then
/// the segment.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static byte[][] Jpeg2000MqTokens => FuzzDictionary.Binary(["\u00FF\0", "\u00FF\u007F", "\u00FF\u0080", "\u00FF\u008F", "\u00FF\u0090", "\0\0\0\0\0\0"]);

    [FuzzTarget("imaging-jpeg2000-mq-agreement")]
    [FuzzSeedSource(nameof(GetJpeg2000MqSeeds))]
    [FuzzDictionary(nameof(Jpeg2000MqTokens))]
    internal static void Jpeg2000MqTarget(ReadOnlySpan<byte> data)
    {
        var expectedContexts = new byte[4];
        var contexts = new ulong[4];
        for (var i = 0; i < contexts.Length; i++)
        {
            var value = FuzzReader.ReadByte(ref data) % (2 * Jpeg2000MqTables.StateCount);
            expectedContexts[i] = (byte)value;
            contexts[i] = Jpeg2000Tier1MqDecoder.GetState(value >> 1, value & 1);
        }

        var segment = data.ToArray();
        var reference = default(Jpeg2000MqDecoder);
        reference.Initialize(segment, 0, segment.Length);
        using var words = Av1PooledArray<ulong>.Rent(new AllocationScope(new ImageResourceLimits()), Jpeg2000Tier1MqDecoder.WordCount);
        var decoder = default(Jpeg2000Tier1MqDecoder);
        decoder.Initialize(segment, 0, segment.Length, words);

        // The decisions choose the next context and the variant of the decoder. A column of a stripe has at most ten of them
        var history = 0u;
        for (var column = 0; column < 64 + segment.Length; column++)
        {
            decoder.Prepare(columns: 1);
            var registers = decoder.Load();
            for (var i = 0; i < 10; i++)
            {
                var context = history & 3;
                var expected = (uint)reference.Decode(ref expectedContexts[context]);
                var actual = (history & 4) == 0
                    ? Jpeg2000Tier1MqDecoder.Decode(ref registers, ref contexts[context], in Jpeg2000Tier1MqDecoder.StateTable, in decoder.Words)
                    : Jpeg2000Tier1MqDecoder.DecodeEquiprobable(ref registers, ref contexts[context], in Jpeg2000Tier1MqDecoder.StateTable, in decoder.Words);
                FuzzAssert.True(actual == expected, "The decision is not the one of the flow charts");
                FuzzAssert.True(contexts[context] == Jpeg2000Tier1MqDecoder.GetState(expectedContexts[context] >> 1, expectedContexts[context] & 1), "The state of the context is not the one of the flow charts");
                history = (history << 1) ^ actual ^ (history >> 5) ^ (uint)i;
            }

            decoder.Store(in registers);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpeg2000MqSeeds()
    {
        // The test sequence of T.88, then stuffed bytes whose high bit is clear or set (a carry), and a marker
        yield return ("specification", [0, 0, 0, 0, .. Convert.FromHexString("84C73BFCE1A1430402200000410DBB86F4317FFF88FF37471ADB6ADF")]);
        yield return ("empty", [8, 6, 92, 0]);
        yield return ("carries", [90, 91, 20, 30, .. Convert.FromHexString("FF80FF80FF8F00FF8000000000000000FF7FFF80")]);
        yield return ("marker", [8, 6, 92, 90, .. Convert.FromHexString("12345678FF7F9ABCFF90112233445566")]);
        yield return ("long-shifts", [90, 90, 90, 90, .. new byte[200]]);
    }
}
