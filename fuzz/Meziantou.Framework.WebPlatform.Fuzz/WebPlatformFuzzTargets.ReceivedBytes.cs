using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    /// <summary>The seeds: the announced length, the length of the chunks, then the bytes of the body.</summary>
    private static IEnumerable<byte[]> GetReceivedBytesSeeds() =>
    [
        [],
        [0, 1, 0xEF, 0xBB, 0xBF, .. "a\u00E9\u20AC\U0001F600z"u8],
        [14, 2, 0xEF, 0xBB, 0xBF, .. "a\u00E9\u20AC\U0001F600z"u8],
        [200, 3, 0xF0, 0x9F, 0x98, (byte)'b', 0x80, 0x80, 0x80, 0x80, 0xC3, 0xEF, 0xBB, 0xBF, 0xE2, 0x82],
        [2, 5, .. "the body is longer than its Content-Length"u8],
    ];

    /// <summary>
    /// Receives a body in chunks: the buffer has the bytes received so far whatever the announced length, and the text of the
    /// chunks is the text of the complete body.
    /// </summary>
    [FuzzTarget("webplatform-received-bytes")]
    [FuzzSeedSource(nameof(GetReceivedBytesSeeds))]
    public static void ReceivedBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return;

        var buffer = new ReceivedBytesBuffer(data[0]);
        var seed = data[1];
        var content = data[2..].ToArray();
        var parts = new List<ReadOnlyMemory<byte>>();
        for (var offset = 0; offset < content.Length;)
        {
            // Chunks of 0 to 7 bytes, whose lengths vary
            var length = Math.Min((seed + (parts.Count * (seed >> 3))) & 7, content.Length - offset);
            if (length == 0 && parts.Count > 0 && parts[^1].IsEmpty)
            {
                length = 1;
            }

            parts.Add(content.AsMemory(offset, length));
            buffer.Write(content.AsSpan(offset, length));
            offset += length;
            FuzzAssert.Equal(offset, buffer.Length, "The number of bytes received");
            if ((parts.Count & 3) == 0)
            {
                FuzzAssert.True(buffer.GetBytes().AsSpan().SequenceEqual(content.AsSpan(0, offset)), "The bytes received so far are not the ones of the chunks");
            }
        }

        FuzzAssert.True(buffer.GetBytes().AsSpan().SequenceEqual(content), "The bytes received are not the ones of the chunks");
        FuzzAssert.Equal(FetchBodyParsing.DecodeUtf8(content), FetchBodyParsing.DecodeUtf8Parts(parts), "The text of the chunks");
    }
}
