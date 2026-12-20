using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.ProcessWrapperFuzz;

/// <summary>
/// <list type="bullet">
/// <item><description><c>processwrapper-output</c>: the text targets split and decode an output written in chunks as <see cref="StringReader"/> and <see cref="Encoding"/> do with the whole output;</description></item>
/// <item><description><c>processwrapper-output-max-line-length</c>: with a maximum line length, the line targets split each line of <see cref="StringReader"/> into lines of at most that length, without separating a surrogate pair;</description></item>
/// <item><description><c>processwrapper-output-two-streams</c>: two streams written in alternating chunks to one target, as standard output and standard error, or two executions that run at the same time, give each line of each stream whole, as if each stream had its own target;</description></item>
/// <item><description><c>processwrapper-text-reader</c>: the source of a <see cref="TextReader"/> that returns its text in chunks gives the bytes of the whole text, whatever the size of the buffers.</description></item>
/// <item><description><c>processwrapper-batch-arguments</c>: the command line of cmd.exe that runs a batch file expands no variable, leaves no metacharacter outside quotes, gives each argument to the batch file as one argument (<c>%1</c>), and gives the original arguments to a program that receives <c>%*</c>.</description></item>
/// </list>
/// </summary>
/// <remarks>
/// The inputs of the output and text-reader targets start with two bytes that give the sizes of the chunks, followed by the output or the text.
/// The input of <c>processwrapper-output-max-line-length</c> starts with one more byte, before them: the maximum line length minus 1.
/// The input of <c>processwrapper-output-two-streams</c> starts with one more byte, before them: the position where the output is split into the two streams, from 0 (all in the second stream) to 255 (all in the first one).
/// The input of <c>processwrapper-batch-arguments</c> is a text: the path of the batch file, then each argument, separated by <c>U+001E</c>.
/// </remarks>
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

    private const char ArgumentSeparator = '\u001e';
    private const string DefaultBatchFilePath = @"C:\scripts\run.cmd";
    private const string CommandPrefix = "/d /e:on /v:off /s /c \"";

    // The characters that cmd.exe does not interpret and that do not separate the arguments of a batch file
    private const string UnquotedSymbols = "#$*+-./:?@\\_";

    private static readonly string[] BatchTokens =
    [
        "\u001e", "\"", "\\", "\\\"", "\"\"", "%", "%%", "%cd:~,%", "%PATH%", "!", "!PATH!", "^", "&", "|", "<", ">", "(", ")", " ", "\t", ",", ";", "=",
        "@", "\r", "\n", "\0", "\u001a", "\u00a0", "\u00e9", ".bat", ".cmd", @"C:\", "&calc.exe", "\"&calc.exe",
    ];

    private static readonly string[][] BatchArguments =
    [
        [],
        [""],
        ["install", "@scope/package", "--save-dev", @"a.b:c?d#e$f*g+h_i\j"],
        ["a b"],
        ["x&calc.exe"],
        ["\"&calc.exe"],
        ["\"&calc.exe&\""],
        ["\" \"&calc.exe&\" \""],
        ["a|b", "a<b", "a>b", "a^b", "(a)", "x^&calc.exe"],
        ["!PATH!", "!"],
        ["%PATH%", "100%", "%%", "%", "%cd:~,%", "%cd%", "%~dp0", "%1", "%*"],
        ["a,b;c=d", " ", "a\tb"],
        [@"C:\dir\", @"C:\dir\\", @"a\""b", "a\"b", "\"\"", @"\""", @"a\\b"],
        ["\u00e9\u20ac\ud83d\ude00", "%\u00e9%", "\u00a0", "\u0001\u001a&calc.exe", "\ud83d", "\ude00"],
        ["a\nb"],
        ["a\r\nb"],
        ["a\0b"],
    ];

    private static readonly string[] BatchFilePaths = ["", "run.bat", "RUN.CMD", @"""C:\my scripts\run.cmd""", @"C:\a""b\run.cmd", @"C:\100%\%USERNAME%\run.cmd", @"C:\a&b^c!d(1)\run.cmd", @"C:\scripts\", @"C:\scripts\..", "run.bat. ", ".", "\"\""];

    [FuzzTarget("processwrapper-output", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetOutputSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Output(ReadOnlySpan<byte> data) => CheckOutput(data, maxLineLength: null);

    [FuzzTarget("processwrapper-output-max-line-length", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetOutputWithMaxLineLengthSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void OutputWithMaxLineLength(byte maxLineLengthByte, ReadOnlySpan<byte> data)
    {
        var maxLineLength = maxLineLengthByte + 1;
        CheckOutput(data, maxLineLength);
    }

    private static void CheckOutput(ReadOnlySpan<byte> data, int? maxLineLength)
    {
        var firstChunkSize = FuzzReader.ReadByte(ref data) + 1;
        var otherChunkSize = FuzzReader.ReadByte(ref data) + 1;

        var text = Encoding.UTF8.GetString(data);
        var expected = GetExpectedLines(text, maxLineLength);

        var lines = new List<string>();
        var builder = new StringBuilder();
        using var writer = new StringWriter { NewLine = "\n" };
        OutputTarget[] targets = [OutputTarget.ToTextDelegate(lines.Add), OutputTarget.ToTextWriter(writer), OutputTarget.ToStringBuilder(builder)];
        foreach (var target in targets)
        {
            target.SetMaxLineLength(maxLineLength);
        }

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
        if (maxLineLength is { } maxLength)
        {
            foreach (var line in lines)
            {
                FuzzAssert.True(line.Length <= maxLength, $"The line {FuzzAssert.Format(line)} is longer than {maxLength} characters");
            }
        }
    }

    [FuzzTarget("processwrapper-output-two-streams", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetOutputTwoStreamsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void OutputTwoStreams(byte splitByte, byte firstChunkSizeByte, byte secondChunkSizeByte, ReadOnlySpan<byte> data)
    {
        var split = data.Length * splitByte / 255;
        var first = data[..split];
        var second = data[split..];
        var firstChunkSize = firstChunkSizeByte + 1;
        var secondChunkSize = secondChunkSizeByte + 1;

        // One target object for both streams, as WithOutputStream(target).WithErrorStream(target) does. Each stream writes
        // through the target it opens, which decodes its text and splits its lines.
        var lines = new List<string>();
        var sharedTarget = OutputTarget.ToTextDelegate(lines.Add);
        var collection = new ProcessOutputCollection();
        var collectionTarget = OutputTarget.ToProcessOutputCollection(collection);
        OutputTarget[] firstTargets = [sharedTarget.OpenForStream(maxLineLength: null), collectionTarget.ForOutputType(ProcessOutputType.StandardOutput).OpenForStream(maxLineLength: null)];
        OutputTarget[] secondTargets = [sharedTarget.OpenForStream(maxLineLength: null), collectionTarget.ForOutputType(ProcessOutputType.StandardError).OpenForStream(maxLineLength: null)];
        foreach (var target in firstTargets.Concat(secondTargets))
        {
            target.SetEncoding(Encoding.UTF8);
        }

        while (!first.IsEmpty || !second.IsEmpty)
        {
            WriteChunk(firstTargets, ref first, firstChunkSize);
            WriteChunk(secondTargets, ref second, secondChunkSize);
        }

        foreach (var target in firstTargets.Concat(secondTargets))
        {
            target.NotifyProcessCompleted();
        }

        var firstExpected = GetExpectedLines(Encoding.UTF8.GetString(data[..split]), maxLineLength: null);
        var secondExpected = GetExpectedLines(Encoding.UTF8.GetString(data[split..]), maxLineLength: null);
        FuzzAssert.True(firstExpected.SequenceEqual(collection.StandardOutput.Select(line => line.Text)), "The lines of the first stream are different");
        FuzzAssert.True(secondExpected.SequenceEqual(collection.StandardError.Select(line => line.Text)), "The lines of the second stream are different");
        FuzzAssert.True(firstExpected.Concat(secondExpected).Order(StringComparer.Ordinal).SequenceEqual(lines.Order(StringComparer.Ordinal)), "The shared target does not receive each line of each stream whole");

        static void WriteChunk(OutputTarget[] targets, ref ReadOnlySpan<byte> data, int chunkSize)
        {
            var chunk = data[..Math.Min(chunkSize, data.Length)];
            if (chunk.IsEmpty)
                return;

            foreach (var target in targets)
            {
                target.Write(chunk);
            }

            data = data[chunk.Length..];
        }
    }

    private static List<string> GetExpectedLines(string text, int? maxLineLength)
    {
        var expected = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            if (maxLineLength is { } max)
            {
                SplitLine(expected, line, max);
            }
            else
            {
                expected.Add(line);
            }
        }

        return expected;
    }

    // Splits a line into lines of at most maxLineLength characters, moving a high surrogate to the next line when the next
    // character is its low surrogate
    private static void SplitLine(List<string> lines, string line, int maxLineLength)
    {
        while (line.Length > maxLineLength)
        {
            var count = maxLineLength;
            if (maxLineLength > 1 && char.IsHighSurrogate(line[count - 1]) && char.IsLowSurrogate(line[count]))
            {
                count--;
            }

            lines.Add(line[..count]);
            line = line[count..];
        }

        lines.Add(line);
    }

    [FuzzTarget("processwrapper-text-reader", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ReadText(byte charCountByte, byte bufferSizeByte, string text)
    {
        var charCount = charCountByte + 1;
        var bufferSize = bufferSizeByte + 1;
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

    [FuzzTarget("processwrapper-batch-arguments")]
    [FuzzSeedSource(nameof(GetBatchArgumentsSeeds))]
    [FuzzDictionary(nameof(BatchTokens))]
    internal static void BatchArgumentsTarget(string text)
    {
        var parts = text.Split(ArgumentSeparator);
        var batchFilePath = parts[0].Length is 0 ? DefaultBatchFilePath : parts[0];
        var arguments = parts[1..];

        _ = WindowsBatchFile.IsBatchFile(batchFilePath);

        // Windows ignores the quotes around the file name and the trailing dots and spaces of a file name
        var path = batchFilePath.Trim();
        if (path.Length >= 2 && path[0] is '"' && path[^1] is '"')
        {
            path = path[1..^1];
        }

        path = path.TrimEnd('.', ' ');
        var isPathValid = path.Length > 0 && path.AsSpan().IndexOfAny("\"\0\r\n") < 0 && !path.EndsWith('\\', StringComparison.Ordinal);
        var areArgumentsValid = arguments.All(argument => argument.AsSpan().IndexOfAny("\0\r\n") < 0);

        string commandLine;
        try
        {
            commandLine = WindowsBatchFile.GetCommandProcessorArguments(batchFilePath, arguments);
        }
        catch (ArgumentException ex)
        {
            FuzzAssert.True(!isPathValid || !areArgumentsValid, $"The path {FuzzAssert.Format(batchFilePath)} and the arguments are valid, but they throw: {ex.Message}");
            FuzzAssert.Equal(isPathValid ? "arguments" : "batchFilePath", ex.ParamName, "The exception does not name the invalid parameter");
            return;
        }

        FuzzAssert.True(isPathValid && areArgumentsValid, $"The path {FuzzAssert.Format(batchFilePath)} or an argument cannot be escaped, but the command line {FuzzAssert.Format(commandLine)} is returned");
        FuzzAssert.True(commandLine.StartsWith(CommandPrefix, StringComparison.Ordinal) && commandLine.EndsWith('"', StringComparison.Ordinal), $"The command line {FuzzAssert.Format(commandLine)} does not start with the options of cmd.exe or does not end with a quote");

        // cmd /s /c removes the first and the last quotes, then expands %variable%, then reads the metacharacters outside quotes
        var command = ExpandPercents(commandLine[CommandPrefix.Length..^1]);
        var tokens = SplitBatchArguments(command);

        FuzzAssert.Equal(arguments.Length + 1, tokens.Count, $"The batch file does not receive one argument per argument: {FuzzAssert.Format(command)}");
        FuzzAssert.Equal('"' + path + '"', tokens[0].Text, "The first token is not the quoted path of the batch file");
        for (var i = 0; i < arguments.Length; i++)
        {
            // %~1 removes the quotes around the argument; a quote stays doubled, as do the backslashes before a quote or at the end
            var token = tokens[i + 1].Text;
            var unquoted = token.Length >= 2 && token[0] is '"' && token[^1] is '"' ? token[1..^1] : token;
            if (arguments[i].AsSpan().IndexOfAny('"', '\\') < 0)
            {
                FuzzAssert.True(unquoted == arguments[i], $"%~{i + 1} is {FuzzAssert.Format(unquoted)} instead of {FuzzAssert.Format(arguments[i])}");
            }
        }

        // A program that receives %* splits it as the C runtime does, and reads the original arguments
        var forwardedArguments = ParseCommandLineArguments(command[tokens[0].End..]);
        FuzzAssert.Equal(arguments.Length, forwardedArguments.Count, $"%* gives {forwardedArguments.Count} arguments instead of {arguments.Length}: {FuzzAssert.Format(command)}");
        for (var i = 0; i < arguments.Length; i++)
        {
            FuzzAssert.True(forwardedArguments[i] == arguments[i], $"%* gives {FuzzAssert.Format(forwardedArguments[i])} instead of {FuzzAssert.Format(arguments[i])} for the argument {i}");
        }
    }

    // Percent expansion of a command line (not a batch file): %name% is replaced by the value of the variable, and %% is not an
    // escape. Any variable is considered defined, except the empty name: the first % then stays, and the second can start a name.
    // Only %cd:~,%, which the escaping inserts, is allowed, and it expands to nothing.
    private static string ExpandPercents(string commandLine)
    {
        var result = new StringBuilder(commandLine.Length);
        var index = 0;
        while (index < commandLine.Length)
        {
            if (commandLine[index] is not '%')
            {
                result.Append(commandLine[index]);
                index++;
                continue;
            }

            var end = commandLine.IndexOf('%', index + 1, StringComparison.Ordinal);
            if (end < 0)
            {
                result.Append(commandLine, index, commandLine.Length - index);
                break;
            }

            var name = commandLine.AsSpan(index + 1, end - index - 1);
            if (name.IsEmpty)
            {
                result.Append('%');
                index = end;
                continue;
            }

            FuzzAssert.True(name.SequenceEqual("cd:~,"), $"cmd.exe expands the variable %{name.ToString()}% of the command line {FuzzAssert.Format(commandLine)}");
            index = end + 1;
        }

        return result.ToString();
    }

    // Splits the command as cmd.exe splits the arguments of a batch file: the delimiters outside quotes separate the tokens.
    // Every character outside quotes must be one that cmd.exe does not interpret, or the space between the arguments.
    private static List<(string Text, int End)> SplitBatchArguments(string command)
    {
        var tokens = new List<(string Text, int End)>();
        var inQuotes = false;
        var start = -1;
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (c is '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes)
            {
                if (c is ' ')
                {
                    if (start >= 0)
                    {
                        tokens.Add((command[start..i], i));
                        start = -1;
                    }

                    continue;
                }

                FuzzAssert.True(char.IsAsciiLetterOrDigit(c) || UnquotedSymbols.Contains(c, StringComparison.Ordinal), $"The character U+{(int)c:X4} is outside quotes in {FuzzAssert.Format(command)}");
            }

            if (start < 0)
            {
                start = i;
            }
        }

        FuzzAssert.False(inQuotes, $"The quotes are not balanced in {FuzzAssert.Format(command)}");
        if (start >= 0)
        {
            tokens.Add((command[start..], command.Length));
        }

        return tokens;
    }

    // Splits a command line as the C runtime of Windows (UCRT) splits the arguments of main
    private static List<string> ParseCommandLineArguments(string commandLine)
    {
        var result = new List<string>();
        var index = 0;
        while (true)
        {
            while (index < commandLine.Length && commandLine[index] is ' ' or '\t')
            {
                index++;
            }

            if (index == commandLine.Length)
                return result;

            var argument = new StringBuilder();
            var inQuotes = false;
            while (true)
            {
                var backslashes = 0;
                while (index < commandLine.Length && commandLine[index] is '\\')
                {
                    index++;
                    backslashes++;
                }

                var copyCharacter = true;
                if (index < commandLine.Length && commandLine[index] is '"')
                {
                    if (backslashes % 2 == 0)
                    {
                        if (inQuotes && index + 1 < commandLine.Length && commandLine[index + 1] is '"')
                        {
                            index++;
                        }
                        else
                        {
                            copyCharacter = false;
                            inQuotes = !inQuotes;
                        }
                    }

                    backslashes /= 2;
                }

                argument.Append('\\', backslashes);
                if (index == commandLine.Length || (!inQuotes && commandLine[index] is ' ' or '\t'))
                    break;

                if (copyCharacter)
                {
                    argument.Append(commandLine[index]);
                }

                index++;
            }

            result.Add(argument.ToString());
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBatchArgumentsSeeds()
    {
        for (var i = 0; i < BatchArguments.Length; i++)
            yield return FuzzSeed.FromText($"arguments-{i}", string.Join(ArgumentSeparator, ["", .. BatchArguments[i]]));

        for (var i = 0; i < BatchFilePaths.Length; i++)
            yield return FuzzSeed.FromText($"path-{i}", string.Join(ArgumentSeparator, [BatchFilePaths[i], "a&b", "%PATH%"]));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOutputSeeds()
    {
        foreach (var seed in GetTextSeeds())
            yield return seed;

        // Truncated and invalid UTF-8 sequences, split at every position
        byte[][] outputs = [[0xC3], [0xE2, 0x82], [0xF0, 0x9F, 0x98], [0xF0, 0x9F, 0x98, (byte)'\r', 0x80], [0xFF, (byte)'\n', 0xC3, (byte)'\r'], [0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80]];
        for (var i = 0; i < outputs.Length; i++)
        {
            for (byte chunk = 0; chunk < 4; chunk++)
                yield return ($"invalid-utf8-{i}-{chunk}", [chunk, chunk, .. outputs[i]]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOutputWithMaxLineLengthSeeds()
    {
        // Maximum line lengths of 1, 2, 3, 4 and 256
        byte[] maxLineLengths = [0, 1, 2, 3, 255];
        foreach (var maxLineLength in maxLineLengths)
        {
            foreach (var seed in GetOutputSeeds())
                yield return ($"max-{maxLineLength + 1}-{seed.Name}", [maxLineLength, .. seed.Data]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOutputTwoStreamsSeeds()
    {
        // The whole output in the second stream, split in the middle, and the whole output in the first stream
        byte[] splits = [0, 128, 255];
        foreach (var split in splits)
        {
            foreach (var seed in GetOutputSeeds())
                yield return ($"split-{split}-{seed.Name}", [split, .. seed.Data]);
        }

        yield return FuzzSeed.FromText("partial-lines", [128, 2, 3], "out-\u00e9\u20acend\nerr\ud83d\ude00\r\nlast");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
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
