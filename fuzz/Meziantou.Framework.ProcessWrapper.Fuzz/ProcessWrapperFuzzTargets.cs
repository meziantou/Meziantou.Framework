using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.ProcessWrapperFuzz;

/// <summary>
/// <list type="bullet">
/// <item><description><c>processwrapper-output</c>: the text targets split and decode an output written in chunks as <see cref="StringReader"/> and <see cref="Encoding"/> do with the whole output;</description></item>
/// <item><description><c>processwrapper-text-reader</c>: the source of a <see cref="TextReader"/> that returns its text in chunks gives the bytes of the whole text, whatever the size of the buffers.</description></item>
/// </list>
/// </summary>
/// <remarks>The inputs start with two bytes that give the sizes of the chunks, followed by the output or the text.</remarks>
public static class ProcessWrapperFuzzTargets
{
    private static readonly string[] Tokens = ["\r", "\n", "\r\n", "\u00e9", "\u20ac", "\ud83d\ude00", "\ud83d", "\ude00", "\ufeff"];

    private static readonly string[] Texts =
    [
        "",
        "line",
        "line\r",
        "line\n",
        "line\r\n",
        "line\r\r",
        "line\n\r",
        "\r",
        "\n",
        "\r\n\r\n",
        "a\r\rb\nc\r\nd",
        "\u00e9\u20ac\ud83d\ude00\r\n\u00e9",
        "\ud83d",
        "\ude00",
        "a\ud83d\r\ude00",
        "\ud83d\ud83d\ude00\ude00",
        "\ufeffline",
    ];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("processwrapper-output", Output) { Seeds = GetOutputSeeds, Dictionary = Tokens },
        new("processwrapper-text-reader", ReadText) { Seeds = GetTextSeeds, Dictionary = Tokens },
    ];

    private static void Output(ReadOnlySpan<byte> data)
    {
        var firstChunkSize = FuzzInput.ReadByte(ref data) + 1;
        var otherChunkSize = FuzzInput.ReadByte(ref data) + 1;

        var text = Encoding.UTF8.GetString(data);
        var expected = new List<string>();
        using (var reader = new StringReader(text))
        {
            while (reader.ReadLine() is { } line)
                expected.Add(line);
        }

        var lines = new List<string>();
        var builder = new StringBuilder();
        using var writer = new StringWriter { NewLine = "\n" };
        OutputTarget[] targets = [OutputTarget.ToTextDelegate(lines.Add), OutputTarget.ToTextWriter(writer), OutputTarget.ToStringBuilder(builder)];

        var chunkSize = firstChunkSize;
        while (!data.IsEmpty)
        {
            var chunk = data[..Math.Min(chunkSize, data.Length)];
            foreach (var target in targets)
            {
                target.Write(chunk);
            }

            data = data[chunk.Length..];
            chunkSize = otherChunkSize;
        }

        foreach (var target in targets)
        {
            target.NotifyProcessCompleted();
        }

        FuzzAssert.Equal(expected.Count, lines.Count, "The number of lines depends on the line breaks or on the chunks");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.Equal(expected[i], lines[i], $"The line {i} is different");
        }

        FuzzAssert.Equal(string.Concat(expected.Select(line => line + "\n")), writer.ToString(), "The writer does not receive the same lines");
        FuzzAssert.Equal(text, builder.ToString(), "The text is different");
    }

    private static void ReadText(ReadOnlySpan<byte> data)
    {
        var charCount = FuzzInput.ReadByte(ref data) + 1;
        var bufferSize = FuzzInput.ReadByte(ref data) + 1;
        var text = FuzzInput.ReadText(data);
        var expected = Encoding.UTF8.GetBytes(text);

        using var syncReader = new ChunkedTextReader(text, charCount);
        using var asyncReader = new ChunkedTextReader(text, charCount);
        var syncSource = InputSource.FromTextReader(syncReader);
        var asyncSource = InputSource.FromTextReader(asyncReader);

        Check(expected, bufferSize, syncSource.Read);
        Check(expected, bufferSize, buffer =>
        {
            var task = asyncSource.ReadAsync(buffer);
            FuzzAssert.True(task.IsCompleted, "Reading a text in memory must complete synchronously");
            return task.GetAwaiter().GetResult();
        });
    }

    private static void Check(byte[] expected, int bufferSize, Func<byte[], int> read)
    {
        using var actual = new MemoryStream();
        var buffer = new byte[bufferSize];
        while (true)
        {
            var count = read(buffer);
            FuzzAssert.True(count >= 0 && count <= buffer.Length, "The number of bytes is out of range");
            if (count == 0)
                break;

            actual.Write(buffer, 0, count);
            FuzzAssert.True(actual.Length <= expected.Length, "The source gives more bytes than the text has");
        }

        FuzzAssert.True(expected.AsSpan().SequenceEqual(actual.ToArray()), "The source does not give the bytes of the text");
        FuzzAssert.Equal(0, read(buffer), "The source gives bytes after its end");
    }

    private static IEnumerable<FuzzSeed> GetOutputSeeds()
    {
        foreach (var seed in GetTextSeeds())
            yield return seed;

        // Truncated and invalid UTF-8 sequences, split at every position
        byte[][] outputs = [[0xC3], [0xE2, 0x82], [0xF0, 0x9F, 0x98], [0xF0, 0x9F, 0x98, (byte)'\r', 0x80], [0xFF, (byte)'\n', 0xC3, (byte)'\r'], [0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80]];
        for (var i = 0; i < outputs.Length; i++)
        {
            for (byte chunk = 0; chunk < 4; chunk++)
                yield return new FuzzSeed($"invalid-utf8-{i}-{chunk}", (byte[])[chunk, chunk, .. outputs[i]]);
        }
    }

    private static IEnumerable<FuzzSeed> GetTextSeeds()
    {
        for (var i = 0; i < Texts.Length; i++)
        {
            for (byte chunk = 0; chunk < 4; chunk++)
                yield return FuzzSeed.FromText($"text-{i}-{chunk}", [chunk, chunk], Texts[i]);
        }

        // Longer than the buffers of the source
        yield return FuzzSeed.FromText("long", [255, 255], string.Concat(Enumerable.Repeat("\u20ac\ud83d\ude00\r\n", 2000)));
        yield return FuzzSeed.FromText("long-unaligned", [2, 4], "a" + string.Concat(Enumerable.Repeat("\ud83d\ude00", 3000)));
    }

    /// <summary>Returns at most <c>charCount</c> characters per read.</summary>
    private sealed class ChunkedTextReader(string text, int charCount) : TextReader
    {
        private int _position;

        public override int Read(char[] buffer, int index, int count)
        {
            count = Math.Min(Math.Min(count, charCount), text.Length - _position);
            text.CopyTo(_position, buffer, index, count);
            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            var count = Math.Min(Math.Min(buffer.Length, charCount), text.Length - _position);
            text.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return ValueTask.FromResult(count);
        }
    }
}
