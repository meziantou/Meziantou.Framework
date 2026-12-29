using System.Buffers.Binary;
using System.Formats.Tar;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers.Fuzz;

/// <summary>What the daemon and the containers send: the multiplexed streams, the logs, the archives and the description of a container.</summary>
public static class DaemonDataFuzzTargets
{
    private const string Timestamp = "2026-12-22T12:18:40.175710838Z ";

    private static readonly byte[][] StreamTokens = FuzzDictionary.Binary(["\u0001\0\0\0\0\0\0\u0001", "\u0002\0\0\0\0\0\0\u0002", "\u0003\0\0\0", "\n", "\r\n", Timestamp, "\u00C3\u00A9"]);

    private static readonly string[] ArchiveTokens = ["f|", "d|", "s|", "h|", "|", "\n", "../", "/", "..", ".", "a", "a/b", "link", "$OUTSIDE", "\\", "C:"];

    private static readonly string[] AppleDnsDomainTokens = ["\"dns\"", "\"domain\"", "\"registry\"", "null", "{}", "[]", ":", ",", "{", "}", "\"test\"", "\\u0020"];

    private static readonly string[] InspectTokens =
    [
        "\"Id\"", "\"State\"", "\"Status\"", "\"ExitCode\"", "\"NetworkSettings\"", "\"Networks\"", "\"Ports\"", "\"HostPort\"", "\"HostIp\"", "\"Health\"", "\"Log\"", "\"Config\"",
        "\"Env\"", "\"Labels\"", "\"HostConfig\"", "\"NetworkMode\"", "null", "[null]", "{}", "[]", "-1", "3221225786", "\"80/tcp\"", "0001-01-01T00:00:00Z",
    ];

    /// <summary>The input is the length of the reads, then the stream. The entries do not depend on how the stream is read, and the memory depends on what is received, not on the length a header announces.</summary>
    [FuzzTarget("temporary-containers-multiplexed-stream")]
    [FuzzSeedSource(nameof(GetMultiplexedStreamSeeds))]
    [FuzzDictionary(nameof(StreamTokens))]
    internal static void MultiplexedStream(byte readLength, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var whole = ReadLogs(new MemoryStream(bytes));
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        FuzzAssert.True(allocated < 4 * 1024 * 1024, $"Reading {bytes.Length} bytes allocates {allocated} bytes");

        var split = ReadLogs(new ShortReadStream(bytes, (readLength % 16) + 1));
        FuzzAssert.True(whole.Error == split.Error, $"The stream ends with {whole.Error}, and with {split.Error} when it is read in parts");
        FuzzAssert.True(whole.Entries.SequenceEqual(split.Entries), $"The entries depend on the length of the reads: {whole.Entries.Count} and {split.Entries.Count}");
    }

    private static (List<LogEntry> Entries, Type? Error) ReadLogs(Stream stream)
    {
        var entries = new List<LogEntry>();
        try
        {
            using (stream)
                ReadAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is EndOfStreamException or ContainerRuntimeException)
        {
            return (entries, ex.GetType());
        }

        return (entries, null);

        // The streams are in memory, so this method completes synchronously
        async Task ReadAsync()
        {
            await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, CancellationToken.None))
                entries.Add(entry);
        }
    }

    /// <summary>The properties printed by Apple's CLI. A domain is only reported when the output is valid, and a document with that domain reads back the same.</summary>
    [FuzzTarget("temporary-containers-apple-dns-domain")]
    [FuzzSeedSource(nameof(GetAppleDnsDomainSeeds))]
    [FuzzDictionary(nameof(AppleDnsDomainTokens))]
    internal static void AppleDnsDomain(string output)
    {
        var isValid = AppleContainerRuntime.TryParseDefaultDnsDomain(output, out var domain);
        FuzzAssert.True(isValid || domain is null, $"{FuzzText.Escape(output)} is not valid, and gives the domain {domain}");
        if (domain is null)
            return;

        FuzzAssert.False(string.IsNullOrWhiteSpace(domain), $"{FuzzText.Escape(output)} gives an empty domain");
        var roundTrip = "{\"dns\":{\"domain\":" + JsonSerializer.Serialize(domain) + "}}";
        FuzzAssert.True(AppleContainerRuntime.TryParseDefaultDnsDomain(roundTrip, out var other) && other == domain, $"{FuzzText.Escape(roundTrip)} gives the domain {other}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAppleDnsDomainSeeds()
    {
        yield return FuzzSeed.FromText("no-domain", """{"build":{"cpus":2},"dns":{},"registry":{"domain":"docker.io"}}""");
        yield return FuzzSeed.FromText("domain", """{"dns":{"domain":"test"}}""");
        yield return FuzzSeed.FromText("empty-domain", """{"dns":{"domain":" "}}""");
        yield return FuzzSeed.FromText("null", """{"dns":null}""");
        yield return FuzzSeed.FromText("toml", "[dns]\ndomain = \"test\"\n");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMultiplexedStreamSeeds()
    {
        yield return ("lines", [0, .. Frame(1, "first\nsecond\n"u8), .. Frame(2, "boom\r\n"u8), .. Frame(1, "end"u8)]);
        yield return ("timestamps", [6, .. Frame(1, Encoding.ASCII.GetBytes(Timestamp + "SERVER ")), .. Frame(1, Encoding.ASCII.GetBytes(Timestamp + "READY\n"))]);
        yield return ("character-split-across-frames", [1, .. Frame(1, [0xC3]), .. Frame(1, [0xA9, (byte)'\n'])]);
        yield return ("daemon-error", [0, .. Frame(1, "ok\n"u8), .. Frame(3, "Error grabbing logs"u8)]);
        yield return ("truncated", [0, 1, 0, 0, 0, 0, 0, 0, 200, 65]);
        yield return ("huge-length", [0, 1, 0, 0, 0, 0x7F, 0xFF, 0xFF, 0xFF, 65]);
        yield return ("not-multiplexed", [0, .. "hello world"u8]);
    }

    private static byte[] Frame(byte stream, ReadOnlySpan<byte> payload)
    {
        var result = new byte[8 + payload.Length];
        result[0] = stream;
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4), payload.Length);
        payload.CopyTo(result.AsSpan(8));
        return result;
    }

    /// <summary>The input is the maximum length of a line (none for 0), the length of the payloads, then a text. The lines are the same as when the whole text is decoded at once, then cut.</summary>
    [FuzzTarget("temporary-containers-text-buffer")]
    [FuzzSeedSource(nameof(GetTextBufferSeeds))]
    internal static void TextBuffer(byte maximumLineLength, byte payloadLength, ReadOnlySpan<byte> data)
    {
        using var buffer = maximumLineLength is 0 ? new DockerStreamTextBuffer() : new DockerStreamTextBuffer(maximumLineLength);
        var lines = new List<string>();
        for (var remaining = data; !remaining.IsEmpty;)
        {
            var length = Math.Min(payloadLength + 1, remaining.Length);
            buffer.Append(remaining[..length], flush: false);
            remaining = remaining[length..];
            while (buffer.TryReadLine(out var line))
                lines.Add(line.ToString());

            FuzzAssert.True(maximumLineLength is 0 || buffer.Pending.Length <= maximumLineLength + 1, $"The buffer keeps {buffer.Pending.Length} characters of a line of {maximumLineLength} at most");
        }

        buffer.Append([], flush: true);
        while (buffer.TryReadLine(out var line))
            lines.Add(line.ToString());

        lines.Add(buffer.PendingLine.ToString());
        var expected = Encoding.UTF8.GetString(data).Split('\n');
        for (var i = 0; i < expected.Length; i++)
        {
            if (maximumLineLength is 0 || expected[i].Length <= maximumLineLength)
            {
                expected[i] = expected[i].TrimEnd('\r');
            }
            else
            {
                expected[i] = expected[i][..maximumLineLength];
                if (char.IsHighSurrogate(expected[i][^1]))
                    expected[i] = expected[i][..^1];
            }
        }

        FuzzAssert.True(expected.SequenceEqual(lines), $"{FuzzText.Escape(string.Join('\n', lines))} is read instead of {FuzzText.Escape(string.Join('\n', expected))}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextBufferSeeds()
    {
        yield return ("lines", [0, 2, .. "first\r\nsecond\n\nend\r"u8]);
        yield return ("long-lines", [4, 2, .. "first\r\nfour\r\n\nthe end"u8]);
        yield return ("split-character", [0, 0, 0xE2, 0x82, 0xAC, (byte)'\n', 0xF0, 0x9F, 0x98, 0x80]);
        yield return ("truncated-character", [0, 255, (byte)'a', 0xE2, 0x82]);
        yield return ("cut-character", [2, 1, (byte)'a', 0xF0, 0x9F, 0x98, 0x80, (byte)'\n', (byte)'\r', (byte)'\r', (byte)'\r', (byte)'\r', (byte)'\n']);
    }

    /// <summary>
    /// The input is the value of the label of the creation time. A resource with an invalid time is never removed when an age is required, and a
    /// valid time gives the age.
    /// </summary>
    [FuzzTarget("temporary-containers-creation-label", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetCreationLabelSeeds))]
    internal static void CreationLabel(string value)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal) { [ResourceLabels.Managed] = "1", [ResourceLabels.CreatedAt] = value };
        var now = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        var options = new ContainerCleanupOptions { Scope = ContainerCleanupScope.All, MinimumAge = TimeSpan.FromHours(1) };
        var isRemoved = ContainerRuntime.ShouldRemove(new ManagedResource("id", labels), options, now, isRemoteDaemon: false);
        var isOld = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var time) && time >= -62135596800000 && time <= now.AddHours(-1).ToUnixTimeMilliseconds();
        FuzzAssert.Equal(isOld, isRemoved, $"The resource created at {FuzzText.Escape(value)}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCreationLabelSeeds()
    {
        string[] values = ["", "0", "1000", "abc", " 5", "1798416000000", "1798412400000", "1798412400001", "253402300799999", "253402300800000", "-62135596800000", "-62135596800001", "9223372036854775807", "-9223372036854775808", "9223372036854775808"];
        for (var i = 0; i < values.Length; i++)
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"time-{i}"), values[i]);
    }

    /// <summary>
    /// The input is the number of times the text is repeated, then the text of a line. The daemon records a long line in parts, with a timestamp
    /// before each of them: the line is read back without them, from the multiplexed stream and from the stream of a terminal.
    /// </summary>
    [FuzzTarget("temporary-containers-log-parts", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetLogPartSeeds))]
    internal static void LongLine(byte repetition, string text)
    {
        if (text.Length is 0 || text.AsSpan().ContainsAny("\n\r"))
            return;

        text = string.Concat(Enumerable.Repeat(text, (repetition * 400 / text.Length) + 1));

        // The daemon cuts the bytes of the line anywhere, and records the incomplete characters as replacement characters
        var recorded = new List<string>();
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var start = 0; start < bytes.Length; start += LogParts.PartLength)
            recorded.Add(DecodeLikeGo(bytes.AsSpan(start, Math.Min(LogParts.PartLength, bytes.Length - start))));

        var expected = string.Concat(recorded);
        var frames = recorded.SelectMany((part, index) => Frame(1, Encoding.UTF8.GetBytes(Timestamp + part + (index == recorded.Count - 1 ? "\n" : "")))).ToArray();
        var (entries, _) = ReadLogs(new MemoryStream(frames));
        FuzzAssert.True(entries is [{ Timestamp: not null } entry] && entry.Message == expected, $"The line of {text.Length} characters is not read back from the multiplexed stream");

        // A line that contains a timestamp can have one where a part starts, which cannot be told from the one of the daemon
        if (!text.Contains('T', StringComparison.Ordinal))
        {
            FuzzAssert.True(LogParts.RemoveTimestamps(string.Join(Timestamp, recorded)) == expected, $"The line of {text.Length} characters is not read back from the stream of a terminal");

            // podman records parts of any length
            recorded.Clear();
            for (int start = 0, length; start < bytes.Length; start += length)
            {
                length = Math.Min(LogParts.MinVariablePartLength + (recorded.Count * repetition * 37 % 9000), bytes.Length - start);
                recorded.Add(DecodeLikeGo(bytes.AsSpan(start, length)));
            }

            var lineTimestamp = DateTimeOffset.Parse(Timestamp, CultureInfo.InvariantCulture);
            FuzzAssert.True(LogParts.RemoveTimestamps(string.Join(Timestamp, recorded), lineTimestamp) == string.Concat(recorded), $"The line of {text.Length} characters is not read back from podman");
        }
    }

    /// <summary>Decodes a text like Go does: each byte of an incomplete character is a replacement character, where .NET writes one for all of them.</summary>
    private static string DecodeLikeGo(ReadOnlySpan<byte> bytes)
    {
        var result = new StringBuilder(bytes.Length);
        Span<char> characters = stackalloc char[2];
        while (!bytes.IsEmpty)
        {
            var status = Rune.DecodeFromUtf8(bytes, out var rune, out var consumed);
            result.Append(characters[..rune.EncodeToUtf16(characters)]);
            bytes = bytes[(status is System.Buffers.OperationStatus.Done ? consumed : 1)..];
        }

        return result.ToString();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLogPartSeeds()
    {
        yield return FuzzSeed.FromText("short", [0], "SERVER READY");
        yield return FuzzSeed.FromText("ascii", [255], "abcdefgh ");
        yield return FuzzSeed.FromText("cut-characters", [200], "a\u20AC");
        yield return FuzzSeed.FromText("cut-supplementary-characters", [200], "abc\U0001F600");
        yield return FuzzSeed.FromText("replacement-characters", [200], "\uFFFD");
        yield return FuzzSeed.FromText("timestamps", [200], Timestamp);
    }

    /// <summary>The input is whether the runtime records the time of the entries, then for each entry the time since the previous one and whether the reader detaches after it. Attaching again reads the entries that follow.</summary>
    [FuzzTarget("temporary-containers-log-cursor", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetLogCursorSeeds))]
    internal static void Cursor(byte usesTimestampsByte, ReadOnlySpan<byte> data)
    {
        var usesTimestamps = (usesTimestampsByte & 1) is 1;
        var time = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var log = new List<LogEntry>();
        var detaches = new List<bool>();
        foreach (var value in data)
        {
            time = time.AddTicks((value >> 1) % 4);
            log.Add(new LogEntry(LogStream.Stdout, log.Count.ToString(CultureInfo.InvariantCulture), usesTimestamps ? time : null));
            detaches.Add((value & 1) is 1);
        }

        var cursor = new LogCursor(usesTimestamps);
        var read = new List<LogEntry>();
        for (var attachment = 0; attachment <= log.Count; attachment++)
        {
            var isDetached = false;
            var reader = cursor.BeginRead();
            var since = cursor.Since;
            for (var i = 0; i < log.Count && !isDetached; i++)
            {
                // The runtime does not send the entries written before the time the reader attaches from
                if (since is not null && log[i].Timestamp < since)
                    continue;

                if (reader.TryAdvance(log[i]))
                {
                    read.Add(log[i]);
                    isDetached = detaches[i];
                }
            }

            if (!isDetached)
                break;
        }

        FuzzAssert.True(log.SequenceEqual(read), $"The log has {log.Count} entries, and the readers got {string.Join(' ', read.Select(static entry => entry.Message))}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLogCursorSeeds()
    {
        yield return ("same-time", [1, 1, 1, 0, 1]);
        yield return ("different-times", [1, 3, 2, 5, 7, 1]);
        yield return ("without-timestamps", [0, 1, 0, 1, 1]);
    }

    /// <summary>
    /// The input is an option byte (bit 0: drop the first directory), then one entry by line: its type (<c>f</c>, <c>d</c>, <c>s</c> or <c>h</c>), its name, and the target of a
    /// link. <c>$OUTSIDE</c> is a directory next to the destination. Nothing is written outside of the destination.
    /// </summary>
    [FuzzTarget("temporary-containers-extract-archive", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetArchiveSeeds))]
    [FuzzDictionary(nameof(ArchiveTokens))]
    internal static void ExtractArchive(byte options, string entries)
    {
        var root = Path.Combine(Path.GetTempPath(), "mtc-fuzz-" + Guid.NewGuid().ToString("N"));
        var outside = Path.Combine(root, "outside");
        var destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(destination);
        try
        {
            var secret = Path.Combine(outside, "secret");
            File.WriteAllText(secret, "secret");
            var modificationTime = File.GetLastWriteTimeUtc(outside);

            using var archive = CreateArchive(entries.Replace("$OUTSIDE", outside.Replace('\\', '/'), StringComparison.Ordinal));
            try
            {
                DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination, stripFirstSegment: (options & 1) is 1, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                // An entry outside of the destination, or a name that the file system refuses
            }

            FuzzAssert.True(Directory.GetFileSystemEntries(root).Length is 2, $"{FuzzText.Escape(entries)} writes next to the destination");
            FuzzAssert.True(Directory.GetFileSystemEntries(outside) is [var file] && file == secret && File.ReadAllText(secret) is "secret", $"{FuzzText.Escape(entries)} writes outside of the destination");
            FuzzAssert.True(Directory.GetLastWriteTimeUtc(outside) == modificationTime, $"{FuzzText.Escape(entries)} changes the metadata of a directory outside of the destination");

            foreach (var path in Directory.EnumerateFiles(destination, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                FuzzAssert.False(File.ReadAllText(path) is "secret", $"{FuzzText.Escape(entries)} reads a file outside of the destination");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static MemoryStream CreateArchive(string entries)
    {
        var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var line in entries.Split('\n'))
            {
                var fields = line.Split('|');
                if (fields.Length < 2 || fields[1].Length is 0)
                    continue;

                try
                {
                    TarEntryType? type = fields[0] switch
                    {
                        "f" => TarEntryType.RegularFile,
                        "d" => TarEntryType.Directory,
                        "s" => TarEntryType.SymbolicLink,
                        "h" => TarEntryType.HardLink,
                        _ => null,
                    };
                    if (type is null)
                        continue;

                    var entry = new PaxTarEntry(type.Value, fields[1]) { ModificationTime = DateTimeOffset.UnixEpoch };
                    if (type is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                        entry.LinkName = fields.Length > 2 && fields[2].Length > 0 ? fields[2] : "a";
                    else if (type is TarEntryType.RegularFile)
                        entry.DataStream = new MemoryStream("content"u8.ToArray());

                    writer.WriteEntry(entry);
                }
                catch (ArgumentException)
                {
                    // An archive cannot hold this name
                }
            }
        }

        archive.Position = 0;
        return archive;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArchiveSeeds()
    {
        yield return FuzzSeed.FromText("directory", [1], "d|data/\nf|data/a.txt\nf|data/sub/b.txt\nh|data/c.txt|data/a.txt\ns|data/d.txt|a.txt");
        yield return FuzzSeed.FromText("climbs-out", [0], "f|../outside/a.txt\nf|data/../../a.txt");
        yield return FuzzSeed.FromText("through-a-link", [0], "s|link|$OUTSIDE\nf|link/a.txt\nd|link/\nd|link/sub/");
        yield return FuzzSeed.FromText("hard-link-to-a-link", [0], "s|link|$OUTSIDE/secret\nh|copy|link\nf|link");
        yield return FuzzSeed.FromText("root", [1], "s|data|$OUTSIDE\nd|data\nf|data/a");
        yield return FuzzSeed.FromText("backslashes", [0], "f|..\\outside\\a.txt\nf|a\\b");
    }

    [FuzzTarget("temporary-containers-inspect")]
    [FuzzSeedSource(nameof(GetInspectSeeds))]
    [FuzzDictionary(nameof(InspectTokens))]
    internal static void Inspect(string json)
    {
        // The output of a process is decoded, so it has no unpaired surrogate
        json = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(json));

        // An output that is not valid is an empty list
        var containers = DockerContainerInfoParser.ParseInspectOutputs(json);
        try
        {
            var container = DockerContainerInfoParser.ParseInspectOutput(json);
            FuzzAssert.True(containers.Count > 0 && containers[0].Id == container.Id && containers[0].ExitCode == container.ExitCode, $"The first container of {FuzzText.Escape(json)} is not {FuzzText.Escape(container.Id)}");
            FuzzAssert.True(container.PortHostIps.Keys.All(container.Ports.ContainsKey), $"{FuzzText.Escape(json)} has the address of a port that is not published");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInspectSeeds()
    {
        yield return FuzzSeed.FromText("docker", """[{"Id":"id","Name":"/n","Config":{"Image":"i","Labels":{"k":"v"},"Env":["A=1",null],"Tty":true},"HostConfig":{"NetworkMode":"net"},"State":{"Status":"exited","ExitCode":3221225786,"StartedAt":"2026-01-01T00:00:00Z","FinishedAt":"0001-01-01T00:00:00Z","Health":{"Status":"healthy","Log":[{"Output":"o"}]}},"NetworkSettings":{"Networks":{"net":{"IPAddress":"172.17.0.2"}},"Ports":{"80/tcp":[{"HostIp":"127.0.0.1","HostPort":"8080"}],"81/tcp":null}}}]""");
        yield return FuzzSeed.FromText("wslc", """[{"Id":"id","Ports":{"8080/tcp":[{"HostIp":"127.0.0.1","HostPort":"50809"}]},"Labels":{"k":"v"}}]""");
        yield return FuzzSeed.FromText("nulls", """[{"State":{"Health":{"Log":[null]}},"Ports":{"80":[null]},"NetworkSettings":{"Networks":{"a":null}}},null]""");
        yield return FuzzSeed.FromText("null-container", "[null]");
        yield return FuzzSeed.FromText("empty", "[]");
    }

    /// <summary>The input is the name of a process, then what follows it in <c>/proc/&lt;pid&gt;/stat</c>, separated by a line feed.</summary>
    [FuzzTarget("temporary-containers-process-stat")]
    [FuzzSeedSource(nameof(GetProcessStatSeeds))]
    internal static void ProcessStat(string input)
    {
        _ = SessionIdentity.ParseStartTicks(input);

        // The process chooses its name, which must not change the field that is read
        var fields = string.Join(' ', Enumerable.Range(4, 40));
        FuzzAssert.Equal("22", SessionIdentity.ParseStartTicks($"1 ({input}) S {fields}"), "The name of the process changes its start time");
        FuzzAssert.Equal(null, SessionIdentity.ParseStartTicks($"1 ({input}) Z {fields}"), "The name of the process hides that it exited");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetProcessStatSeeds()
    {
        yield return FuzzSeed.FromText("stat", "4242 (dotnet) S 1 4242 4242 0 -1 4194560 100 0 0 0 1 2 0 0 20 0 10 0 987654 1 1");
        yield return FuzzSeed.FromText("name", "a) Z 1 (b");
        yield return FuzzSeed.FromText("truncated", "1 (a) S");
    }

    /// <summary>The input is a name and a value, separated by a line feed. A variable that is written in a file is read back the way docker reads it.</summary>
    [FuzzTarget("temporary-containers-environment-file")]
    [FuzzSeedSource(nameof(GetEnvironmentFileSeeds))]
    internal static void EnvironmentVariable(string input)
    {
        var separator = input.IndexOf('\n', StringComparison.Ordinal);
        var name = separator < 0 ? input : input[..separator];
        var value = separator < 0 ? "" : input[(separator + 1)..];
        if (!EnvironmentFile.CanBeWritten(name, value))
            return;

        // docker reads the file line by line, removes the byte order mark, and trims the start of the line
        var lines = (name + "=" + value + "\n").Split('\n');
        FuzzAssert.True(lines is [_, ""], $"{FuzzText.Escape(input)} is written on {lines.Length} lines");
        var line = (lines[0].StartsWith('\uFEFF', StringComparison.Ordinal) ? lines[0][1..] : lines[0]).TrimStart(' ', '\t');
        var equal = line.IndexOf('=', StringComparison.Ordinal);
        FuzzAssert.True(!line.StartsWith('#', StringComparison.Ordinal) && line[..equal] == name && line[(equal + 1)..] == value, $"{FuzzText.Escape(input)} is read as {FuzzText.Escape(line)}");
        FuzzAssert.True(Encoding.UTF8.GetByteCount(line) < 64 * 1024, $"The line has {line.Length} characters");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEnvironmentFileSeeds()
    {
        yield return FuzzSeed.FromText("simple", "NAME\nvalue with spaces ");
        yield return FuzzSeed.FromText("quotes", "NAME\n\"value\"");
        yield return FuzzSeed.FromText("lines", "NAME\na\nb");
        yield return FuzzSeed.FromText("comment", "#NAME\na#b");
        yield return FuzzSeed.FromText("pattern", "NAME*\na");
        yield return FuzzSeed.FromText("byte-order-mark", "\uFEFFNAME\na");
    }

    /// <summary>A stream that returns a few bytes by read, as a socket does.</summary>
    private sealed class ShortReadStream(byte[] content, int maxLength) : MemoryStream(content)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, maxLength)]);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
    }
}
