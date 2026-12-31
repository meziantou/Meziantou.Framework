using System.Formats.Tar;
using System.Buffers.Binary;
using System.Text;
using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.TemporaryContainers.Internals;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.TemporaryContainers.Tests;

public sealed class DockerApiRuntimeTests
{
    [Fact]
    public async Task ReadMultiplexedLogsAsync_SplitsFramesIntoLines()
    {
        var entries = await ReadAllAsync(
            (LogStream.Stdout, "first\nsecond\n"),
            (LogStream.Stderr, "boom\n"));

        Assert.Equal(["first", "second", "boom"], entries.Select(entry => entry.Message));
        Assert.Equal([LogStream.Stdout, LogStream.Stdout, LogStream.Stderr], entries.Select(entry => entry.Stream));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_JoinsALineSplitAcrossFrames()
    {
        var entries = await ReadAllAsync(
            (LogStream.Stdout, "SERVER "),
            (LogStream.Stdout, "READY\n"));

        Assert.Equal("SERVER READY", Assert.Single(entries).Message);
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_YieldsTheTrailingLineWithoutANewline()
    {
        // A container that writes its readiness marker with 'printf' and no '\n' still has to be reported, otherwise
        // Wait.ForLogMessage waits out the whole StartupTimeout for a message that was actually printed.
        var entries = await ReadAllAsync(
            (LogStream.Stdout, "starting\n"),
            (LogStream.Stdout, "SERVER READY"));

        Assert.Equal(["starting", "SERVER READY"], entries.Select(entry => entry.Message));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_DoesNotEndTheTrailingLineWithACarriageReturn()
    {
        // A container writing CRLF endings that is killed between the CR and the LF. TryReadLine already drops the CR
        // from every complete line, so the trailing one must not be the only line that keeps it.
        var entries = await ReadAllAsync((LogStream.Stdout, "starting\r\nSERVER READY\r"));

        Assert.Equal(["starting", "SERVER READY"], entries.Select(entry => entry.Message));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_KeepsTheTimestampOfTheTrailingLine()
    {
        var entries = await ReadAllAsync((LogStream.Stdout, "2026-08-27T10:11:12.0000000Z SERVER READY"));

        var entry = Assert.Single(entries);
        Assert.Equal("SERVER READY", entry.Message);
        Assert.Equal(DateTimeOffset.Parse("2026-08-27T10:11:12.0000000Z", CultureInfo.InvariantCulture), entry.Timestamp);
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_JoinsALongLineDeliveredInManyFrames()
    {
        // A long JSON or base64 line arrives in many frames, each of them cut anywhere, even inside a character or
        // between the CR and the LF.
        var line = string.Concat(Enumerable.Repeat("é0123456789🎉", 2000));
        var bytes = Encoding.UTF8.GetBytes("2026-08-27T10:11:12.123456789Z " + line + "\r\nnext\n");
        var frames = new List<(LogStream Stream, byte[] Payload)>();
        for (var offset = 0; offset < bytes.Length; offset += 7)
            frames.Add((LogStream.Stdout, bytes[offset..Math.Min(bytes.Length, offset + 7)]));

        using var stream = new MemoryStream(BuildRawFrames(frames));
        var entries = new List<LogEntry>();
        await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
            entries.Add(entry);

        Assert.Equal([line, "next"], entries.Select(entry => entry.Message));
        Assert.Equal(DateTimeOffset.Parse("2026-08-27T10:11:12.1234568Z", CultureInfo.InvariantCulture), entries[0].Timestamp); // rounded to 100 ns
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadLogsAsync_CutsALineThatIsTooLong(bool hasTerminal)
    {
        // 100 MB without a newline, then two lines
        const string Timestamp = "2026-08-27T10:11:12.123456789Z ";
        var first = CreatePart(Encoding.ASCII.GetBytes(Timestamp));
        var middle = CreatePart(Enumerable.Repeat((byte)'a', 32 * 1024).ToArray());
        var end = CreatePart("\r\nnext\nlast"u8.ToArray());
        var parts = Enumerable.Repeat(middle, 100 * 32).Prepend(first).Append(end);

        using var stream = new ChunkStream(parts);
        var entries = new List<LogEntry>();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        await foreach (var entry in hasTerminal ? DockerApiRuntime.ReadRawLogsAsync(stream, XunitCancellationToken) : DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
            entries.Add(entry);

        // The buffer, twice as large each time it grows, and the text of the entry
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.True(allocated < 256 * 1024 * 1024);
        Assert.HasCount(3, entries);
        Assert.HasCount(DockerStreamTextBuffer.DefaultMaximumLineLength - Timestamp.Length, entries[0].Message);
        Assert.NotNull(entries[0].Timestamp);
        Assert.Equal(["next", "last"], entries.Skip(1).Select(entry => entry.Message));

        byte[] CreatePart(byte[] payload) => hasTerminal ? payload : BuildRawFrames([(LogStream.Stdout, payload)]);
    }

    [Theory]
    [InlineData("0123456789\nab", "0123", "ab")]
    [InlineData("0123\r\n0123\r", "0123", "0123")]
    [InlineData("012🎉\r\n0123🎉", "012", "0123")]
    [InlineData("0123", "0123")]
    public void TextBuffer_CutsTheLinesAtTheMaximumLength(string text, params string[] expected)
    {
        foreach (var length in new[] { 1, 3, 100 })
        {
            using var buffer = new DockerStreamTextBuffer(maximumLineLength: 4);
            var lines = new List<string>();
            foreach (var chunk in Encoding.UTF8.GetBytes(text).Chunk(length))
            {
                buffer.Append(chunk, flush: false);
                while (buffer.TryReadLine(out var line))
                    lines.Add(line.ToString());

                Assert.HasCountLessThanOrEqual(5, buffer.Pending);
            }

            lines.Add(buffer.PendingLine.ToString());
            Assert.Equal(expected, lines);
        }
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_ReadsALongPayloadInParts()
    {
        // What follows a part is not the timestamp that the daemon writes at the start of a frame, even when it looks like one
        const string Timestamp = "2026-08-27T10:11:12.123456789Z ";
        var line = new string('a', (1024 * 1024) - Timestamp.Length) + Timestamp + new string('b', 3 * 1024 * 1024);
        var bytes = Encoding.ASCII.GetBytes(Timestamp + line + "\nnext\n");
        using var stream = new MemoryStream(BuildRawFrames([(LogStream.Stdout, bytes)]));
        using var reader = new DockerMultiplexedStreamReader(stream);
        var lengths = new List<int>();
        while (await reader.ReadFrameAsync(XunitCancellationToken))
        {
            Assert.Equal(lengths.Count > 0, reader.IsContinuation);
            lengths.Add(reader.CurrentPayload.Length);
        }

        Assert.Equal([1024 * 1024, 1024 * 1024, 1024 * 1024, 1024 * 1024, bytes.Length - (4 * 1024 * 1024)], lengths);

        stream.Position = 0;
        var entries = new List<LogEntry>();
        await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
            entries.Add(entry);

        Assert.Equal([line, "next"], entries.Select(entry => entry.Message));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_KeepsTheLinesOfEachStreamApart()
    {
        var entries = await ReadAllAsync(
            (LogStream.Stdout, "out-"),
            (LogStream.Stderr, "err-"),
            (LogStream.Stdout, "line\nlast-out"),
            (LogStream.Stderr, "line\n\nlast-err"));

        Assert.Equal(["out-line", "err-line", "last-out", "last-err"], entries.Select(entry => entry.Message));
        Assert.Equal([LogStream.Stdout, LogStream.Stderr, LogStream.Stdout, LogStream.Stderr], entries.Select(entry => entry.Stream));
    }

    [Fact]
    public async Task ReadMultiplexedTextAsync_ReadsPayloadsLargerThanTheBuffers()
    {
        var text = new string('a', 100_000) + "é";
        using var stream = new MemoryStream(BuildFrames([(LogStream.Stdout, "start "), (LogStream.Stdout, text), (LogStream.Stderr, text)]));

        var (standardOutput, standardError) = await DockerApiRuntime.ReadMultiplexedTextAsync(stream, XunitCancellationToken);

        Assert.Equal("start " + text, standardOutput);
        Assert.Equal(text, standardError);
    }

    [Fact]
    public void BuildLogsEndpoint_MapsTheOptions()
    {
        var options = new ContainerLogsOptions
        {
            Since = DateTimeOffset.UnixEpoch.AddSeconds(1_700_000_000).AddTicks(1234567),
            Until = DateTimeOffset.UnixEpoch.AddSeconds(1_700_000_060),
            Tail = 0,
            Follow = false,
            IncludeStandardOutput = false,
        };

        Assert.Equal("/containers/a%2Fb/logs?timestamps=1&stdout=0&stderr=1&follow=0&since=1700000000.123456700&until=1700000060.000000000&tail=0", DockerApiRuntime.BuildLogsEndpoint("a/b", options));
        Assert.Equal("/containers/abc/logs?timestamps=1&stdout=1&stderr=1&follow=1", DockerApiRuntime.BuildLogsEndpoint("abc", new ContainerLogsOptions()));
    }

    [Fact]
    public async Task ReadMultiplexedTextAsync_DecodesACharacterSplitAcrossFrames()
    {
        // The daemon cuts frames wherever its reads end, which can be in the middle of a character.
        var bytes = Encoding.UTF8.GetBytes("héllo 🎉 wörld");
        var frames = new List<(LogStream Stream, byte[] Payload)>();
        for (var i = 0; i < bytes.Length; i++)
            frames.Add((LogStream.Stdout, [bytes[i]]));

        frames.Add((LogStream.Stderr, Encoding.UTF8.GetBytes("é")[..1]));
        frames.Add((LogStream.Stderr, Encoding.UTF8.GetBytes("é")[1..]));

        using var stream = CreateOneByteAtATimeStream(BuildRawFrames(frames));
        var (standardOutput, standardError) = await DockerApiRuntime.ReadMultiplexedTextAsync(stream, XunitCancellationToken);

        Assert.Equal("héllo 🎉 wörld", standardOutput);
        Assert.Equal("é", standardError);
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_ReadsAStreamThatReturnsOneByteAtATime()
    {
        using var stream = CreateOneByteAtATimeStream(BuildFrames([(LogStream.Stdout, "first\nsecond\n")]));

        var entries = new List<LogEntry>();
        await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
            entries.Add(entry);

        Assert.Equal(["first", "second"], entries.Select(entry => entry.Message));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_ReportsAStreamThatEndsInTheMiddleOfAFrame()
    {
        var bytes = BuildFrames([(LogStream.Stdout, "truncated\n")]);
        using var stream = new MemoryStream(bytes[..^3]);

        await Assert.ThrowsAsync<EndOfStreamException>(async () =>
        {
            await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
                _ = entry;
        });
    }

    [Fact]
    public async Task ReadSingleFileAsync_ReadsAnEmptyFile()
    {
        // The tar reader has no data stream at all for an entry of size 0.
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "empty.txt")));

        var (content, _, _) = await DockerApiTarArchive.OpenSingleFileAsync(archive, "/app/empty.txt", owner: null, XunitCancellationToken);
        await using var contentOwner = content;

        Assert.Equal(0, content.Length);
        Assert.Equal(0, await content.ReadAsync(new byte[16], XunitCancellationToken));
    }

    [Fact]
    public async Task ReadSingleFileAsync_RejectsADirectory()
    {
        // A directory comes with the files below it: the content of the first one is not the content of the path.
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "etc/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "etc/hostname") { DataStream = new MemoryStream("host"u8.ToArray()) });
        });

        await Assert.ThrowsAsync<FileNotFoundException>(() => DockerApiTarArchive.OpenSingleFileAsync(archive, "/etc", owner: null, XunitCancellationToken));
    }

    [Fact]
    public async Task ReadSingleFileAsync_RejectsALinkThatWasNotResolved()
    {
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "os-release") { LinkName = "../usr/lib/os-release" }));

        await Assert.ThrowsAsync<FileNotFoundException>(() => DockerApiTarArchive.OpenSingleFileAsync(archive, "/etc/os-release", owner: null, XunitCancellationToken));
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_RecreatesEmptyFilesAndLinks()
    {
        using var destination = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "data/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "data/empty.txt"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "data/content.txt") { DataStream = new MemoryStream("content"u8.ToArray()) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "data/hardlink.txt") { LinkName = "data/content.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "data/symlink.txt") { LinkName = "content.txt" });
        });

        await DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath, stripFirstSegment: true, XunitCancellationToken);

        Assert.Equal("", await File.ReadAllTextAsync(destination.FullPath / "empty.txt", XunitCancellationToken));
        Assert.Equal("content", await File.ReadAllTextAsync(destination.FullPath / "hardlink.txt", XunitCancellationToken));
        Assert.Equal("content.txt", new FileInfo(destination.FullPath / "symlink.txt").LinkTarget);
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_AcceptsADestinationWithATrailingSeparator()
    {
        using var destination = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "a.txt") { DataStream = new MemoryStream("a"u8.ToArray()) }));

        await DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath.Value + Path.DirectorySeparatorChar, stripFirstSegment: false, XunitCancellationToken);

        Assert.Equal("a", await File.ReadAllTextAsync(destination.FullPath / "a.txt", XunitCancellationToken));
    }

    [Theory]
    [InlineData("../escaped.txt")]
    [InlineData("data/../../escaped.txt")]
    public async Task ExtractToDirectoryAsync_RejectsAnEntryOutsideOfTheDestination(string entryName)
    {
        using var destination = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, entryName) { DataStream = new MemoryStream("x"u8.ToArray()) }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath / "out", stripFirstSegment: false, XunitCancellationToken));
        Assert.False(File.Exists(destination.FullPath / "escaped.txt"));
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_DoesNotWriteThroughALinkOfTheArchive()
    {
        // A link to a directory outside of the destination, then a file below the link: writing it would land outside.
        using var destination = TemporaryDirectory.Create();
        using var outside = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = outside.FullPath });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "link/escaped.txt") { DataStream = new MemoryStream("x"u8.ToArray()) });
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath, stripFirstSegment: false, XunitCancellationToken));
        Assert.False(File.Exists(outside.FullPath / "escaped.txt"));
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_DoesNotReadThroughALinkOfTheArchiveForAHardLink()
    {
        // A link to a file outside of the destination, then a hard link to the link, as 'ln -s ... link; ln -P link
        // hardlink' produces: copying the target of the hard link would copy the host file into the destination.
        using var destination = TemporaryDirectory.Create();
        using var outside = TemporaryDirectory.Create();
        var secret = outside.FullPath / "secret.txt";
        await File.WriteAllTextAsync(secret, "secret", XunitCancellationToken);
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = secret });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "data/hardlink") { LinkName = "link" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "relative") { LinkName = "data/hardlink" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "data/relative") { LinkName = "relative" });
        });

        await DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath, stripFirstSegment: false, XunitCancellationToken);

        // The hard links are the links themselves, with the same target, like 'docker cp' extracts them.
        Assert.Equal(secret.Value, new FileInfo(destination.FullPath / "data" / "hardlink").LinkTarget);
        Assert.Equal("data/hardlink", new FileInfo(destination.FullPath / "data" / "relative").LinkTarget);
        foreach (var file in Directory.EnumerateFiles(destination.FullPath, "*", SearchOption.AllDirectories))
        {
            if (new FileInfo(file).LinkTarget is null)
                Assert.NotEqual("secret", await File.ReadAllTextAsync(file, XunitCancellationToken));
        }
    }

    [Fact]
    public async Task CreateForDirectoryAsync_KeepsTheExecutableBitAndTheLinks()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows files have no executable bit.");

        using var context = TemporaryDirectory.Create();
        var script = context.FullPath / "entrypoint.sh";
        await File.WriteAllTextAsync(script, "#!/bin/sh\n", XunitCancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        await File.WriteAllTextAsync(context.FullPath / "empty.txt", "", XunitCancellationToken);
        Directory.CreateDirectory(context.FullPath / "sub");
        File.CreateSymbolicLink(context.FullPath / "link", "entrypoint.sh");

        using var archive = new MemoryStream();
        using var destination = CreateNonSeekableStream(archive);
        await DockerApiTarArchive.WriteDirectoryAsync(destination, context.FullPath, entryPrefix: "", additionalFile: null, ignore: null, onSocketSkipped: null, XunitCancellationToken);
        archive.Position = 0;

        var entries = new Dictionary<string, TarEntry>(StringComparer.Ordinal);
        using var reader = new TarReader(archive);
        while (await reader.GetNextEntryAsync(copyData: false, XunitCancellationToken) is { } entry)
            entries[entry.Name] = entry;

        Assert.True(entries["entrypoint.sh"].Mode.HasFlag(UnixFileMode.UserExecute));
        Assert.Equal(TarEntryType.RegularFile, entries["empty.txt"].EntryType);
        Assert.Equal(TarEntryType.Directory, entries["sub/"].EntryType);
        Assert.Equal(TarEntryType.SymbolicLink, entries["link"].EntryType);
        Assert.Equal("entrypoint.sh", entries["link"].LinkName);
    }

    [Fact]
    public async Task EnsureSeekableAsync_CopiesAStreamOfUnknownLengthToAFileOnlyTheCurrentUserCanRead()
    {
        using var seekable = new MemoryStream("content"u8.ToArray());
        Assert.Same(seekable, await DockerApiTarArchive.EnsureSeekableAsync(seekable, XunitCancellationToken));

        string path;
        using var source = CreateNonSeekableStream(new MemoryStream("content"u8.ToArray()));
        await using (var copy = await DockerApiTarArchive.EnsureSeekableAsync(source, XunitCancellationToken))
        {
            path = Assert.IsType<TemporaryFileStream>(copy).FilePath;
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

            Assert.Equal(7, copy.Length);
            using var reader = new StreamReader(copy);
            Assert.Equal("content", await reader.ReadToEndAsync(XunitCancellationToken));
        }

        Assert.False(File.Exists(path), "The temporary copy was not deleted.");
    }

    [Fact]
    public async Task WriteFileAsync_StreamsTheArchiveThatOpenSingleFileAsyncReadsBack()
    {
        var content = new byte[1024 * 1024 + 17];
        System.Security.Cryptography.RandomNumberGenerator.Fill(content);

        // Neither side can seek: the archive goes to the body of a request, and comes back from the body of a response.
        using var archive = new MemoryStream();
        using var destination = CreateNonSeekableStream(archive);
        using (var source = new MemoryStream(content))
            await DockerApiTarArchive.WriteFileAsync(destination, "data.bin", source, DockerApiTarArchive.RegularFileMode, XunitCancellationToken);

        using var owner = new DisposeTracker();
        var (file, _, _) = await DockerApiTarArchive.OpenSingleFileAsync(CreateOneByteAtATimeStream(archive.ToArray()), "/data.bin", owner, XunitCancellationToken);
        await using (file)
        {
            Assert.False(file.CanSeek);
            Assert.Equal(content.Length, file.Length);

            using var result = new MemoryStream();
            await file.CopyToAsync(result, XunitCancellationToken);
            Assert.Equal(content, result.ToArray());
            Assert.False(owner.IsDisposed);
        }

        Assert.True(owner.IsDisposed, "Disposing the stream did not dispose the response it reads from.");
    }

    [Fact]
    public async Task OpenSingleFileAsync_DisposesTheOwnerWhenThePathIsNotAFile()
    {
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "etc/")));
        using var owner = new DisposeTracker();

        await Assert.ThrowsAsync<FileNotFoundException>(() => DockerApiTarArchive.OpenSingleFileAsync(archive, "/etc", owner, XunitCancellationToken));

        Assert.True(owner.IsDisposed);
    }

    [Fact]
    public async Task Reaper_ReportsAWatchdogThatDoesNotAnswer()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        await Assert.ThrowsAsync<TimeoutException>(() => ContainerReaper.ConnectAsync(((IPEndPoint)listener.LocalEndpoint).Port, "session", TimeSpan.FromMilliseconds(200), XunitCancellationToken));
    }

    [Fact]
    public async Task Reaper_RefusesARemoteDaemon()
    {
        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => new RemoteDaemonRuntime().StartReaperAsync(XunitCancellationToken));

        Assert.Contains("docker.example.com", exception.Message);
    }

    private sealed class RemoteDaemonRuntime() : ContainerRuntime("Remote")
    {
        internal override bool SupportsReaper => true;

        public override Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        internal override Task<string?> GetRemoteDaemonHostAsync(CancellationToken cancellationToken) => Task.FromResult<string?>("docker.example.com");
    }

    [Fact]
    public void Reaper_FormatsDurationsTheWayGoParsesThem()
    {
        Assert.Equal("10s", ContainerReaper.FormatDuration(TimeSpan.FromSeconds(10)));
        Assert.Equal("60s", ContainerReaper.FormatDuration(TimeSpan.FromMinutes(1)));
        Assert.Equal("1500ms", ContainerReaper.FormatDuration(TimeSpan.FromMilliseconds(1500)));
    }

    [Fact]
    public void Reaper_FiltersOnTheSessionLabel()
    {
        Assert.Equal("label=meziantou.tc.session%3Dabc\n", ContainerReaper.BuildFilter("abc"));
    }

    [Fact]
    public async Task Reaper_ReadsTheAcknowledgementOneByteAtATime()
    {
        // Every read returns a single byte, so an answer is only accepted when it is read to the end of its line. The
        // byte after the line belongs to the monitor of the connection, and must still be there.
        using var stream = CreateOneByteAtATimeStream(Encoding.UTF8.GetBytes("ACK\nX"));

        await ContainerReaper.ReadAcknowledgementAsync(stream, XunitCancellationToken);

        Assert.Equal(4L, stream.Position);
    }

    [Fact]
    public async Task Reaper_ReportsAConnectionClosedWithoutAnAnswer()
    {
        using var stream = CreateOneByteAtATimeStream([]);

        await Assert.ThrowsAsync<IOException>(() => ContainerReaper.ReadAcknowledgementAsync(stream, XunitCancellationToken));
    }

    [Theory]
    [InlineData("NOPE\n")]
    [InlineData("AC")]
    [InlineData("ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK\n")]
    public async Task Reaper_RejectsAnAnswerThatIsNotAnAcknowledgement(string answer)
    {
        using var stream = CreateOneByteAtATimeStream(Encoding.UTF8.GetBytes(answer));

        await Assert.ThrowsAsync<InvalidOperationException>(() => ContainerReaper.ReadAcknowledgementAsync(stream, XunitCancellationToken));
    }

    [Fact]
    public async Task Reaper_AcceptsAnAcknowledgementSplitAcrossReads()
    {
        // A port forwarder (the proxy of Docker Desktop, an SSH tunnel) can deliver the answer of the watchdog in pieces.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var watchdog = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(XunitCancellationToken);
            var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var filter = await reader.ReadLineAsync(XunitCancellationToken);

            await stream.WriteAsync("AC"u8.ToArray(), XunitCancellationToken);
            await stream.FlushAsync(XunitCancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(100), XunitCancellationToken);
            await stream.WriteAsync("K\n"u8.ToArray(), XunitCancellationToken);
            return filter;
        }, XunitCancellationToken);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, XunitCancellationToken);
        await ContainerReaper.SendFilterAsync(client, "abc", XunitCancellationToken);

        Assert.Equal("label=meziantou.tc.session%3Dabc", await watchdog);

        // The newline is consumed with the acknowledgement, so the connection has nothing left once the watchdog closes it.
        Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1], XunitCancellationToken));
    }

    [Fact]
    public async Task ReadExecOutputAsync_CopiesTheBytesOfAStreamAndDecodesTheOther()
    {
        using var stream = CreateOneByteAtATimeStream(BuildRawFrames(
        [
            (LogStream.Stdout, [0xFF, 0x00]),
            (LogStream.Stderr, Encoding.UTF8.GetBytes("bo")),
            (LogStream.Stdout, [0x81]),
            (LogStream.Stderr, Encoding.UTF8.GetBytes("om")),
        ]));
        using var standardOutput = new MemoryStream();

        var (text, error) = await DockerApiRuntime.ReadExecOutputAsync(stream, new ExecOptions { StandardOutput = standardOutput }, CancellationToken.None);

        Assert.Equal([0xFF, 0x00, 0x81], standardOutput.ToArray());
        Assert.Equal("", text);
        Assert.Equal("boom", error);
    }

    [Fact]
    public async Task ReadExecOutputAsync_ReadsTheRawOutputOfATerminal()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("héllo\r\n"));

        var (text, error) = await DockerApiRuntime.ReadExecOutputAsync(stream, new ExecOptions { Tty = true }, CancellationToken.None);

        Assert.Equal("héllo\r\n", text);
        Assert.Equal("", error);
    }

    [Theory]
    [InlineData("secret.txt", "secret.txt", true)]
    [InlineData("secret.txt", "sub/secret.txt", false)]
    [InlineData("*.log", "app.log", true)]
    [InlineData("*.log", "logs/app.log", false)]
    [InlineData("*/*.log", "logs/app.log", true)]
    [InlineData("**/*.log", "app.log", true)]
    [InlineData("**/*.log", "a/b/c/app.log", true)]
    [InlineData("bin", "bin/Debug/app.dll", true)]
    [InlineData("/bin/", "bin/Debug/app.dll", true)]
    [InlineData("./obj", "obj/project.assets.json", true)]
    [InlineData("src/**", "src/a/b.cs", true)]
    [InlineData("src/**", "srcfile", false)]
    [InlineData("**", "anything/at/all", true)]
    [InlineData("file?.txt", "file1.txt", true)]
    [InlineData("file?.txt", "file10.txt", false)]
    [InlineData("file[0-9].txt", "file5.txt", true)]
    [InlineData("file[^0-9].txt", "file5.txt", false)]
    [InlineData("file[^0-9].txt", "filea.txt", true)]
    [InlineData("a[/]b", "a/b", true)]
    [InlineData("data.json", "data_json", false)]
    [InlineData("  spaced.txt  ", "spaced.txt", true)]
    [InlineData("../outside", "outside", false)]
    [InlineData("/../x.pem", "x.pem", true)]
    [InlineData("**.pem", "x.pem", true)]
    [InlineData("**.pem", "certs/sub/x.pem", true)]
    [InlineData("**.pem", "x.pem.txt", false)]
    [InlineData("**foo", "afoo", true)]
    [InlineData("**foo", "foo/z", true)]
    [InlineData("**foo*", "afoo", false)]
    [InlineData("**/foo", "a/foo", true)]
    [InlineData("**/foo", "afoo", false)]
    [InlineData("fo**", "foo/z", true)]
    [InlineData("src[^x]a.txt", "src/a.txt", true)]
    [InlineData("src[/]a.txt", "src/a.txt", true)]
    [InlineData("[!a]foo", "afoo", true)]
    public void DockerIgnore_MatchesLikeTheDockerCli(string pattern, string path, bool excluded)
    {
        var ignore = DockerIgnore.Parse(pattern, alwaysIncludedPaths: []);

        Assert.Equal(excluded, ignore.IsExcluded(path));
    }

    [Theory]
    [InlineData("!")]
    [InlineData("! ")]
    [InlineData("[z")]
    [InlineData("[[")]
    [InlineData("[]a]")]
    [InlineData("[a-]a")]
    [InlineData("[z-a]")]
    public void DockerIgnore_RejectsThePatternsDockerRejects(string pattern)
    {
        var exception = Assert.Throws<ContainerRuntimeException>(() => DockerIgnore.Parse("bin\n" + pattern, alwaysIncludedPaths: []));

        Assert.Contains("'" + pattern.Trim() + "'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DockerIgnore_AnExceptionWithADoubleWildcardMatchesTheEndOfThePath()
    {
        var ignore = DockerIgnore.Parse("*\n!**.pem", alwaysIncludedPaths: []);

        Assert.False(ignore.IsExcluded("a.pem"));
        Assert.False(ignore.IsExcluded("certs/sub/b.pem"));
        Assert.True(ignore.IsExcluded("certs/sub/b.txt"));
        Assert.True(ignore.CanIncludeBelow("certs/sub"));
    }

    [Fact]
    public void DockerIgnore_APatternAppliesAgainAfterAnException()
    {
        var ignore = DockerIgnore.Parse("a\n!a/b\na", alwaysIncludedPaths: []);

        Assert.False(ignore.IsExcluded("a/b"));
        Assert.True(ignore.IsExcluded("a/c"));
    }

    [Fact]
    public void DockerIgnore_ABackslashEscapesAWildcard()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A backslash is a path separator on Windows.");

        var ignore = DockerIgnore.Parse("file\\*.txt", alwaysIncludedPaths: []);

        Assert.True(ignore.IsExcluded("file*.txt"));
        Assert.False(ignore.IsExcluded("file1.txt"));
    }

    [Fact]
    public void DockerIgnore_ABackslashAloneIsRejectedUnlessItIsASeparator()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.False(DockerIgnore.Parse("\\", alwaysIncludedPaths: []).IsExcluded("a"));
        }
        else
        {
            Assert.Throws<ContainerRuntimeException>(() => DockerIgnore.Parse("\\", alwaysIncludedPaths: []));
        }
    }

    [Theory]
    [InlineData("\uFEFFbin", true)]
    [InlineData("\uFEFF\uFEFFbin", false)]
    public async Task DockerIgnore_OneByteOrderMarkIsRemoved(string content, bool excluded)
    {
        await using var context = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(context.FullPath / ".dockerignore", content, XunitCancellationToken);

        var ignore = await DockerIgnore.LoadAsync(context.FullPath, context.FullPath / "Dockerfile", "Dockerfile", XunitCancellationToken);

        Assert.NotNull(ignore);
        Assert.Equal(excluded, ignore.IsExcluded("bin"));
    }

    [Fact]
    public void DockerIgnore_TheLastMatchingPatternWins()
    {
        var ignore = DockerIgnore.Parse("""
            # Build outputs
            *.md
            !README.md
            docs
            !docs/keep.txt
            README-secret.md
            """, alwaysIncludedPaths: []);

        Assert.True(ignore.IsExcluded("CHANGELOG.md"));
        Assert.False(ignore.IsExcluded("README.md"));
        Assert.True(ignore.IsExcluded("README-secret.md"));
        Assert.True(ignore.IsExcluded("docs/guide.txt"));
        Assert.False(ignore.IsExcluded("docs/keep.txt"));
        Assert.True(ignore.HasExceptions);
    }

    [Fact]
    public void DockerIgnore_NeverExcludesTheDockerfileAndTheIgnoreFile()
    {
        var ignore = DockerIgnore.Parse("*\n", alwaysIncludedPaths: ["build/Dockerfile", ".dockerignore"]);

        Assert.True(ignore.IsExcluded("src/app.cs"));
        Assert.False(ignore.IsExcluded("build/Dockerfile"));
        Assert.False(ignore.IsExcluded(".dockerignore"));
        Assert.True(ignore.CanIncludeBelow("build"));
        Assert.False(ignore.CanIncludeBelow("node_modules"));
    }

    [Theory]
    [InlineData("!src/keep.txt", "src", true)]
    [InlineData("!src/keep.txt", "src/sub", false)]
    [InlineData("!src/keep.txt", "other", false)]
    [InlineData("!*.txt", "anything", true)]
    [InlineData("!src/*/keep.txt", "src/sub", true)]
    [InlineData("!**/keep.txt", "a/b", true)]
    public void DockerIgnore_WalksAnExcludedDirectoryOnlyWhenAnExceptionCanMatchBelowIt(string exception, string directory, bool expected)
    {
        var ignore = DockerIgnore.Parse("*\n" + exception, alwaysIncludedPaths: []);

        Assert.Equal(expected, ignore.CanIncludeBelow(directory));
    }

    [Fact]
    public async Task WriteDirectoryAsync_AppliesTheIgnoreFile()
    {
        using var context = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(context.FullPath / "Dockerfile", "FROM scratch", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / ".dockerignore", "*\n!src\nsrc/**/*.secret\n", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / ".env", "SECRET=1", XunitCancellationToken);
        Directory.CreateDirectory(context.FullPath / "src" / "nested");
        await File.WriteAllTextAsync(context.FullPath / "src" / "app.cs", "", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "src" / "nested" / "key.secret", "", XunitCancellationToken);
        Directory.CreateDirectory(context.FullPath / "node_modules" / "package");
        await File.WriteAllTextAsync(context.FullPath / "node_modules" / "package" / "index.js", "", XunitCancellationToken);

        var ignore = await DockerIgnore.LoadAsync(context.FullPath, context.FullPath / "Dockerfile", "Dockerfile", XunitCancellationToken);
        using var archive = new MemoryStream();
        await DockerApiTarArchive.WriteDirectoryAsync(archive, context.FullPath, entryPrefix: "", additionalFile: null, ignore, onSocketSkipped: null, XunitCancellationToken);
        archive.Position = 0;

        Assert.Equal(["./", ".dockerignore", "Dockerfile", "src/", "src/app.cs", "src/nested/"], await ReadEntryNamesAsync(archive));
    }

    [Fact]
    public async Task WriteDirectoryAsync_KeepsAFileAnExceptionBringsBackFromAnExcludedDirectory()
    {
        using var context = TemporaryDirectory.Create();
        Directory.CreateDirectory(context.FullPath / "config");
        await File.WriteAllTextAsync(context.FullPath / "config" / "appsettings.json", "", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "config" / "secrets.json", "", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "Dockerfile", "FROM scratch", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "Dockerfile.dockerignore", "config\n!config/appsettings.json\n", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / ".dockerignore", "Dockerfile.dockerignore\n", XunitCancellationToken);

        // The ignore file named after the Dockerfile takes precedence over the one of the context.
        var ignore = await DockerIgnore.LoadAsync(context.FullPath, context.FullPath / "Dockerfile", "Dockerfile", XunitCancellationToken);
        using var archive = new MemoryStream();
        await DockerApiTarArchive.WriteDirectoryAsync(archive, context.FullPath, entryPrefix: "", additionalFile: null, ignore, onSocketSkipped: null, XunitCancellationToken);
        archive.Position = 0;

        Assert.Equal(["./", ".dockerignore", "Dockerfile", "Dockerfile.dockerignore", "config/appsettings.json"], await ReadEntryNamesAsync(archive));
    }

    [Fact]
    public async Task CopyBuildContextAsync_CopiesWhatTheDaemonReceives()
    {
        using var context = TemporaryDirectory.Create();
        Directory.CreateDirectory(context.FullPath / "logs" / "old");
        await File.WriteAllTextAsync(context.FullPath / "logs" / "keep.log", "kept", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "logs" / "old" / "drop.log", "", XunitCancellationToken);

        // Larger than what the pipe between the two sides of the copy holds
        var content = new byte[1024 * 1024 + 1];
        content[^1] = 42;
        await File.WriteAllBytesAsync(context.FullPath / "app.bin", content, XunitCancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(context.FullPath / "app.bin", UnixFileMode.UserRead | UnixFileMode.UserExecute);
            File.CreateSymbolicLink(context.FullPath / "link", "app.bin");
        }

        var ignore = DockerIgnore.Parse("logs\n!logs/keep.log\n", alwaysIncludedPaths: []);
        using var destination = TemporaryDirectory.Create();
        await DockerApiTarArchive.CopyBuildContextAsync(context.FullPath, destination.FullPath, ignore, onSocketSkipped: null, XunitCancellationToken);

        Assert.Equal("kept", await File.ReadAllTextAsync(destination.FullPath / "logs" / "keep.log", XunitCancellationToken));
        Assert.False(Directory.Exists(destination.FullPath / "logs" / "old"));
        Assert.Equal(content, await File.ReadAllBytesAsync(destination.FullPath / "app.bin", XunitCancellationToken));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, File.GetUnixFileMode(destination.FullPath / "app.bin"));
            Assert.Equal("app.bin", new FileInfo(destination.FullPath / "link").LinkTarget);
        }
    }

    [Fact]
    public async Task CopyBuildContextAsync_ReportsWhyAFileCannotBeRead()
    {
        using var destination = TemporaryDirectory.Create();
        var ignore = DockerIgnore.Parse("", alwaysIncludedPaths: []);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => DockerApiTarArchive.CopyBuildContextAsync(destination.FullPath / "missing", destination.FullPath, ignore, onSocketSkipped: null, XunitCancellationToken));
    }

    [Theory]
    [InlineData("bin\n", "Dockerfile", false)]
    [InlineData("bin\n!bin/app\n", "Dockerfile", true)]
    [InlineData("docker\n", "docker/Dockerfile", true)]
    public void DockerIgnore_HasExceptions(string content, string dockerfile, bool expected)
        => Assert.Equal(expected, DockerIgnore.Parse(content, alwaysIncludedPaths: [dockerfile, ".dockerignore"]).HasExceptions);

    [Fact]
    public async Task DockerIgnore_LoadAsync_ReturnsNullWithoutAnIgnoreFile()
    {
        using var context = TemporaryDirectory.Create();

        Assert.Null(await DockerIgnore.LoadAsync(context.FullPath, context.FullPath / "Dockerfile", "Dockerfile", XunitCancellationToken));
    }

    [Fact]
    public void DockerfileBaseImages_ListsTheImagesTheBuildPulls()
    {
        var images = DockerfileBaseImages.Parse("""
            # syntax=docker/dockerfile:1
            ARG REGISTRY=registry.example.com
            ARG VERSION
            FROM --platform=linux/amd64 ${REGISTRY}/sdk:10.0 AS build
            RUN dotnet publish
            FROM build AS test
            FROM $REGISTRY/runtime:$VERSION
            FROM scratch
            FROM ghcr.io/owner/tool:1 \
                AS tool
            COPY --from=build /app /app
            COPY --from=docker.io/library/busybox:1.38 /bin/sh /bin/sh
            COPY --from=0 /app /app
            FROM mcr.microsoft.com/dotnet/runtime:10.0
            """, [new("VERSION", "10.0")]);

        Assert.Equal(["registry.example.com/sdk:10.0", "registry.example.com/runtime:10.0", "ghcr.io/owner/tool:1", "docker.io/library/busybox:1.38", "mcr.microsoft.com/dotnet/runtime:10.0"], images);
    }

    [Theory]
    [InlineData("ARG REG=r.example.com\nARG IMG=$REG/app:1\nFROM $IMG", "r.example.com/app:1")]
    [InlineData("ARG V\nFROM r.example.com/app:${V:-1}", "r.example.com/app:1")]
    [InlineData("ARG V=2\nFROM r.example.com/app:${V:+3}", "r.example.com/app:3")]
    [InlineData("FROM ${BASE:-r.example.com/app:1}", "r.example.com/app:1")]
    [InlineData("# escape=`\nFROM `\nr.example.com/app:1", "r.example.com/app:1")]
    [InlineData("FROM \"r.example.com/app:1\"", "r.example.com/app:1")]
    [InlineData("ARG A=aaaaaaaaaaaaaaaa\nARG A=$A$A$A$A$A$A$A$A\nARG A=$A$A$A$A$A$A$A$A\nARG A=$A$A$A$A$A$A$A$A\nARG A=$A$A$A$A$A$A$A$A\nFROM $A\nFROM r.example.com/app:1", "r.example.com/app:1")]
    [InlineData("FROM r.example.com/app:1\nRUN <<EOF\nFROM evil.example.com/x\nEOF", "r.example.com/app:1")]
    [InlineData("FROM r.example.com/app:1\nCOPY <<-'A' <<B /dir/\nFROM evil.example.com/x\n\tA\nFROM evil.example.com/y\nB", "r.example.com/app:1")]
    public void DockerfileBaseImages_ReadsAReferenceLikeTheBuilder(string content, string expected)
    {
        Assert.Equal([expected], DockerfileBaseImages.Parse(content, []));
    }

    [Fact]
    public void DockerfileBaseImages_KeepsTheRegistryOfAReferenceThatIsNotComplete()
    {
        var reference = Assert.Single(DockerfileBaseImages.ParseReferences("ARG V\nFROM r.example.com/app:$V", []));

        Assert.StartsWith("r.example.com/app", reference.Name, StringComparison.Ordinal);
        Assert.False(reference.IsComplete);
        Assert.Equal("r.example.com", DockerRegistryAuthProvider.GetRegistryFromImageName(reference.Name));
    }

    [Fact]
    public void DockerfileBaseImages_SkipsAnImageWhoseArgumentHasNoValue()
    {
        var images = DockerfileBaseImages.Parse("ARG BASE\nFROM ${BASE}\nFROM alpine:3\n", []);

        Assert.Equal(["alpine:3"], images);
    }

    [Theory]
    [InlineData("linux", """{"os":"linux"}""")]
    [InlineData("linux/amd64", """{"os":"linux","architecture":"amd64"}""")]
    [InlineData("linux/arm64/v8", """{"os":"linux","architecture":"arm64","variant":"v8"}""")]
    public void FormatPlatformAsJson_WritesTheObjectTheImageEndpointsExpect(string platform, string expected)
    {
        Assert.Equal(expected, DockerApiRuntime.FormatPlatformAsJson(platform));
    }

    [Fact]
    public async Task WriteDirectoryAsync_SkipsASocket()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A Windows socket is not a file of its own type.");

        // The path of a unix socket is limited to about 100 characters
        var directory = Directory.CreateDirectory("/tmp/mtc-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Bind(new UnixDomainSocketEndPoint(Path.Combine(directory.FullName, "s.ipc")));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "empty.txt"), "", XunitCancellationToken);

            using var archive = new MemoryStream();
            var skipped = new List<string>();
            await DockerApiTarArchive.WriteDirectoryAsync(archive, directory.FullName, entryPrefix: "", additionalFile: null, ignore: null, onSocketSkipped: skipped.Add, XunitCancellationToken);
            archive.Position = 0;

            Assert.Equal(["./", "empty.txt"], await ReadEntryNamesAsync(archive));
            Assert.Equal("s.ipc", Path.GetFileName(Assert.Single(skipped)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_KeepsThePermissionsWithoutTheSpecialBits()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix permissions.");

        const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        const UnixFileMode ReadOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        var time = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var destination = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "data/") { Mode = ReadOnlyDirectory, ModificationTime = time });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "data/tool") { Mode = PrivateFile | UnixFileMode.UserExecute | UnixFileMode.SetUser | UnixFileMode.SetGroup, ModificationTime = time, DataStream = new MemoryStream("x"u8.ToArray()) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "data/secret") { Mode = PrivateFile, ModificationTime = time });
        });

        await DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath, stripFirstSegment: false, XunitCancellationToken);

        var directory = destination.FullPath / "data";
        Assert.Equal(ReadOnlyDirectory, File.GetUnixFileMode(directory));
        Assert.Equal(PrivateFile | UnixFileMode.UserExecute, File.GetUnixFileMode(directory / "tool"));
        Assert.Equal(PrivateFile, File.GetUnixFileMode(directory / "secret"));
        Assert.Equal(time.UtcDateTime, File.GetLastWriteTimeUtc(directory / "tool"));
        Assert.Equal(time.UtcDateTime, Directory.GetLastWriteTimeUtc(directory));

        File.SetUnixFileMode(directory, ReadOnlyDirectory | UnixFileMode.UserWrite);
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_ReportsAnErrorOfTheDaemon()
    {
        var frames = BuildRawFrames([(LogStream.Stdout, "ok\n"u8.ToArray()), (LogStream.Stdout, "Error grabbing logs: invalid character\n"u8.ToArray())]);
        frames[8 + "ok\n".Length] = 3;
        using var stream = new MemoryStream(frames);

        var messages = new List<string>();
        var exception = await Assert.ThrowsAsync<ContainerRuntimeException>(async () =>
        {
            await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
                messages.Add(entry.Message);
        });

        Assert.Equal(["ok"], messages);
        Assert.Contains("Error grabbing logs: invalid character", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new byte[] { 9, 0, 0, 0, 0, 0, 0, 1, 65 })]
    [InlineData(new byte[] { 1, 0, 0, 0, 255, 255, 255, 255, 65 })]
    [InlineData(new byte[] { 104, 101, 108, 108, 111, 32, 119, 111, 114 })]
    public async Task ReadMultiplexedLogsAsync_RejectsAStreamThatIsNotMultiplexed(byte[] content)
    {
        using var stream = new MemoryStream(content);

        await Assert.ThrowsAsync<ContainerRuntimeException>(async () =>
        {
            await foreach (var _ in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
            {
            }
        });
    }

    [Fact]
    public void RemoveTimestamps_OnlyRemovesTheOnesThatStartAPart()
    {
        const string Timestamp = "2026-12-22T12:18:40.175710838Z ";
        var part = new string('a', LogParts.PartLength);

        Assert.Equal(part + "end", LogParts.RemoveTimestamps(part + Timestamp + "end"));
        Assert.Equal(part + part + "end", LogParts.RemoveTimestamps(part + Timestamp + part + Timestamp + "end"));

        var shifted = "a" + part + Timestamp + "end";
        Assert.Equal(shifted, LogParts.RemoveTimestamps(shifted));
        Assert.Equal("short " + Timestamp, LogParts.RemoveTimestamps("short " + Timestamp));
    }

    [Fact]
    public void RemoveTimestamps_OfPodmanRemovesTheOnesOfThePartsOfAnyLength()
    {
        const string First = "2026-12-24T22:57:58.510587000Z ";
        const string Second = "2026-12-24T22:57:58.510664123Z ";
        const string SecondWithOffset = "2026-12-24T23:57:58.510664123+01:00 ";
        const string Earlier = "2026-12-22T12:18:40.175710838Z ";
        var timestamp = DateTimeOffset.Parse(First, CultureInfo.InvariantCulture);
        var part = new string('T', 8192);
        var longPart = new string('a', 12288);

        Assert.Equal(part + longPart + part + "end", Remove(part + First + longPart + Second + part + SecondWithOffset + "end"));

        // The bytes of the part are counted, not its characters
        var wide = new string('\u20AC', 2731);
        Assert.Equal(wide + "end", Remove(wide + Second + "end"));

        // The text of the application: an earlier time, a time in a short line, and another format
        Assert.Equal(part + Earlier + "end", Remove(part + Earlier + "end"));
        Assert.Equal("expires at " + Second + "end", Remove("expires at " + Second + "end"));
        Assert.Equal(part + "2027-01-01T00:00:00Z end", Remove(part + "2027-01-01T00:00:00Z end"));
        Assert.Equal(part + Second.TrimEnd(), Remove(part + Second.TrimEnd()));

        // The parts are cut anywhere, including inside a time of the application
        var text = string.Concat(Enumerable.Repeat(Earlier, 300));
        Assert.Equal(text, Remove(text[..8192] + Second + text[8192..]));

        string Remove(string line) => LogParts.RemoveTimestamps(line, timestamp);
    }

    [Fact]
    public void BuildKitTraceReader_ReadsTheStepsAndTheOutputOfTheCommands()
    {
        byte[] message =
        [
            .. Field(1, [.. Field(1, "sha256:1"u8), .. Field(3, "[2/2] RUN echo a"u8), .. Field(5, [8, 1])]),
            .. Field(3, [.. Field(1, "sha256:1"u8), 24, 1, .. Field(4, "a\n\u00E9"u8[..3])]),
        ];

        var reader = new BuildKitTraceReader();

        Assert.Equal("[2/2] RUN echo a\na\n", reader.Read(message));
        Assert.Equal("\u00E9b\n", reader.Read([.. Field(3, [.. Field(1, "sha256:1"u8), .. Field(4, [0xA9, (byte)'b', (byte)'\n'])])]));
        Assert.Equal("", reader.Read([10, 200, 1]));

        static byte[] Field(int number, ReadOnlySpan<byte> value) => [(byte)((number << 3) | 2), (byte)value.Length, .. value];
    }

    [Fact]
    public async Task ExecAsync_ReadsAnUnsignedExitCode()
    {
        await using var daemon = new FakeDaemon(request => request.Path switch
        {
            "/containers/x/exec" => (201, """{"Id":"e"}"""),
            "/exec/e/json" => (200, """{"Running":false,"ExitCode":3221225786}"""),
            _ => (200, ""),
        });

        var result = await daemon.CreateRuntime().ExecAsync("x", new ExecOptions { Command = { "cmd" } }, XunitCancellationToken);

        Assert.Equal(-1073741510, result.ExitCode);
    }

    [Fact]
    public async Task ADaemonThatStoppedIsReportedWithItsAddress()
    {
        ContainerRuntime runtime;
        Uri address;
        await using (var daemon = new FakeDaemon(_ => (200, "")))
        {
            address = daemon.Address;
            runtime = daemon.CreateRuntime();
            Assert.True(await runtime.IsSupportedAsync(XunitCancellationToken));
        }

        var exception = await Assert.ThrowsAsync<ContainerRuntimeException>(() => runtime.InspectAsync("x", XunitCancellationToken));

        Assert.Contains(address.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), exception.Message, StringComparison.Ordinal);
        Assert.True(TransientError.IsTransient(exception));
    }

    [Fact]
    public async Task BuildImage_TheClassicBuilderRefusesAHeredoc()
    {
        await using var daemon = new FakeDaemon(_ => (200, ""));
        using var context = TemporaryDirectory.Create();
        context.CreateTextFile("Dockerfile", "FROM busybox\nRUN <<EOF\necho a\nEOF\n");
        var definition = new ContainerDefinition(ImageSource.FromDockerfile(context.FullPath / "Dockerfile", context.FullPath)) { Runtime = daemon.CreateRuntime() };
        await using var container = definition.CreateContainer();

        var exception = await Assert.ThrowsAsync<ContainerRuntimeException>(() => container.EnsureCreatedAsync(XunitCancellationToken));

        Assert.Contains("BuildKit", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(daemon.Requests, request => request.Path is "/build");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuildImage_GivesTheCredentialsAndTheProxyToTheBuilder(bool isBuildKit)
    {
        await using var daemon = new FakeDaemon(request => request.Path switch
        {
            "/containers/create" => (201, """{"Id":"c"}"""),
            _ when request.Path.StartsWith("/images/", StringComparison.Ordinal) && request.Path.EndsWith("/json", StringComparison.Ordinal) => (404, "{}"),
            _ => (200, "{}"),
        })
        {
            BuilderVersion = isBuildKit ? "2" : "1",
        };
        var auth = new DockerRegistryAuthProvider(new DockerApiModels.AuthConfigFile
        {
            Auths = new(StringComparer.Ordinal) { ["r.example.com"] = new() { Username = "user", Password = "password" } },
            Proxies = new(StringComparer.Ordinal) { ["default"] = new() { HttpProxy = "http://proxy.example.com:3128" } },
        });
        using var context = TemporaryDirectory.Create();
        context.CreateTextFile("Dockerfile", "ARG IMAGE=r.example.com/app\nFROM ${IMAGE}:1\n");
        var definition = new ContainerDefinition(ImageSource.FromDockerfile(context.FullPath / "Dockerfile", context.FullPath)) { Runtime = daemon.CreateRuntime(auth) };
        await using var container = definition.CreateContainer();

        await container.EnsureCreatedAsync(XunitCancellationToken);

        var build = Assert.Single(daemon.Requests, request => request.Path is "/build");
        Assert.Contains("forcerm=1", build.Query, StringComparison.Ordinal);
        Assert.Contains("HTTP_PROXY", build.Query, StringComparison.Ordinal);
        Assert.Equal(isBuildKit, build.Query.Contains("version=2", StringComparison.Ordinal));
        Assert.Equal(!isBuildKit, build.Headers.ContainsKey("X-Registry-Config"));

        // BuildKit does not read the credentials of the request, so the private image is pulled before the build
        var pulls = daemon.Requests.Where(request => request.Path is "/images/create").ToList();
        Assert.HasCount(isBuildKit ? 1 : 0, pulls);
        Assert.All(pulls, pull => Assert.Contains("X-Registry-Auth", pull.Headers.Keys));
    }

    [Fact]
    public void DockerfileBaseImages_TellsTheImagesOnlyTheBuilderKnows()
    {
        var references = DockerfileBaseImages.ParseReferences("FROM alpine:3 AS build-arm64\nFROM busybox:${TARGETARCH}\nFROM build-${TARGETARCH}\n", []);

        Assert.Equal([("alpine:3", true), ("", false)], references.Select(reference => (reference.Name, reference.IsComplete)));
        Assert.Equal(["alpine:3"], DockerfileBaseImages.Parse("FROM alpine:3\nFROM busybox:${TARGETARCH}\n", []));
    }

    [Fact]
    public async Task StartAsync_ReturnsSoonAfterItIsCanceledWhenTheDaemonDoesNotAnswer()
    {
        await using var daemon = new FakeDaemon(request => request.Path.StartsWith("/containers/", StringComparison.Ordinal) ? null : (200, "{}"));
        var definition = new ContainerDefinition(new RegistryImage("busybox")) { Runtime = daemon.CreateRuntime() };
        await using var container = definition.CreateContainer();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        var start = container.StartAsync(cts.Token);
        await daemon.WaitForRequestAsync("/containers/create").WaitAsync(TimeSpan.FromSeconds(30), XunitCancellationToken);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await cts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start);

        // The documentation gives about 10 seconds
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"The cancellation took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task BuildImage_IgnoresAPrivateImageThatCannotBePulledWhenTheBuildDoesNotNeedIt()
    {
        await using var daemon = new FakeDaemon(request => request.Path switch
        {
            "/images/create" => (404, """{"message":"the image does not exist"}"""),
            "/build" => (200, """{"stream":"done"}"""),
            "/containers/create" => (201, """{"Id":"abc"}"""),
            _ => (404, """{"message":"not found"}"""),
        })
        {
            BuilderVersion = "2",
        };
        var auth = new DockerRegistryAuthProvider(new DockerApiModels.AuthConfigFile { Auths = new() { ["r.example.com"] = new() { Auth = Convert.ToBase64String("user:password"u8.ToArray()) } } });

        using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.FullPath / "Dockerfile", "FROM r.example.com/unused:1 AS unused\nFROM busybox", XunitCancellationToken);
        var definition = new ContainerDefinition(ImageSource.FromDockerfile(directory.FullPath / "Dockerfile")) { Name = "name" };
        Assert.Equal("abc", await daemon.CreateRuntime(auth).EnsureCreatedAsync(definition, XunitCancellationToken));
    }

    [Fact]
    public async Task BuildImage_ReportsThePrivateImageThatCannotBePulledWhenTheBuildFails()
    {
        await using var daemon = new FakeDaemon(request => request.Path switch
        {
            "/images/create" => (404, """{"message":"the password expired"}"""),
            "/build" => (200, """{"error":"pull access denied"}"""),
            _ => (404, """{"message":"not found"}"""),
        })
        {
            BuilderVersion = "2",
        };
        var auth = new DockerRegistryAuthProvider(new DockerApiModels.AuthConfigFile { Auths = new() { ["r.example.com"] = new() { Auth = Convert.ToBase64String("user:password"u8.ToArray()) } } });

        using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.FullPath / "Dockerfile", "FROM r.example.com/app:1", XunitCancellationToken);
        var definition = new ContainerDefinition(ImageSource.FromDockerfile(directory.FullPath / "Dockerfile"));
        var exception = await Assert.ThrowsAsync<ContainerRuntimeException>(() => daemon.CreateRuntime(auth).EnsureCreatedAsync(definition, XunitCancellationToken));
        Assert.Contains("pull access denied", exception.Message, StringComparison.Ordinal);
        Assert.Contains("the password expired", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureCreatedAsync_DoesNotNeedTheDockerConfigurationForALocalImage()
    {
        await using var daemon = new FakeDaemon(request => request.Path switch
        {
            "/containers/create" => (201, """{"Id":"abc"}"""),
            _ => (200, "{}"),
        });
        var auth = new DockerRegistryAuthProvider(() => throw new ContainerRuntimeException("The docker configuration file cannot be read"));

        var definition = new ContainerDefinition(ImageSource.FromRegistry("local:1")) { Name = "name", PullPolicy = PullPolicy.Never };
        var logger = new CollectingLogger();
        definition.Logging.Logger = logger;
        Assert.Equal("abc", await daemon.CreateRuntime(auth).EnsureCreatedAsync(definition, XunitCancellationToken));
        Assert.Contains(logger.Messages, message => message.Contains("The docker configuration file cannot be read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnsureCreatedAsync_UsesTheProxiesOfTheDaemon()
    {
        await using var daemon = new FakeDaemon(request => request.Path is "/containers/create" ? (201, """{"Id":"abc"}""") : (200, "{}"));
        var auth = new DockerRegistryAuthProvider(new DockerApiModels.AuthConfigFile
        {
            Proxies = new(StringComparer.Ordinal)
            {
                ["default"] = new() { HttpProxy = "http://default.example.com:3128" },
                [$"tcp://127.0.0.1:{daemon.Address.Port}"] = new() { HttpProxy = "http://daemon.example.com:3128" },
            },
        });

        var definition = new ContainerDefinition(ImageSource.FromRegistry("local:1")) { Name = "name", PullPolicy = PullPolicy.Never };
        await daemon.CreateRuntime(auth, $"tcp://127.0.0.1:{daemon.Address.Port}").EnsureCreatedAsync(definition, XunitCancellationToken);

        var body = Assert.Single(daemon.Requests, request => request.Path is "/containers/create").Body;
        Assert.Contains("daemon.example.com", body, StringComparison.Ordinal);
        Assert.DoesNotContain("default.example.com", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildImage_LogsTheBaseImagesThatAreNotPulledAgain()
    {
        await using var daemon = new FakeDaemon(request => request.Path switch
        {
            "/containers/create" => (201, """{"Id":"abc"}"""),
            _ => (200, "{}"),
        })
        {
            BuilderVersion = "2",
        };
        var auth = new DockerRegistryAuthProvider(new DockerApiModels.AuthConfigFile { Auths = new() { ["r.example.com"] = new() { Auth = Convert.ToBase64String("user:password"u8.ToArray()) } } });

        using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.FullPath / "Dockerfile", "FROM r.example.com/base:1 AS base\nFROM alpine:3\nFROM busybox:${TARGETARCH}", XunitCancellationToken);
        var logger = new CollectingLogger();
        var image = ImageSource.FromDockerfile(directory.FullPath / "Dockerfile", directory.FullPath, new DockerfileBuildOptions { Pull = true });
        var definition = new ContainerDefinition(image) { Name = "name" };
        definition.Logging.Logger = logger;
        await daemon.CreateRuntime(auth).EnsureCreatedAsync(definition, XunitCancellationToken);

        Assert.HasCount(2, daemon.Requests.Where(request => request.Path is "/images/create"));
        Assert.DoesNotContain("pull=1", Assert.Single(daemon.Requests, request => request.Path is "/build").Query, StringComparison.Ordinal);
        Assert.Contains(logger.Messages, message => message.Contains("are not pulled again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartReaperAsync_DoesNotStartAgainAReaperThatCannotBeCreated()
    {
        var runtime = new UncreatableRuntime();

        await Assert.ThrowsAsync<ContainerRuntimeException>(() => runtime.StartReaperAsync(XunitCancellationToken));

        Assert.Equal(1, runtime.CreateCount);
    }

    private sealed class UncreatableRuntime() : ContainerRuntime("Uncreatable")
    {
        public int CreateCount { get; private set; }

        internal override bool SupportsReaper => true;

        public override Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        internal override Task<bool> ExistsAsync(string id, CancellationToken cancellationToken) => Task.FromResult(false);

        internal override Task<string> EnsureCreatedAsync(ContainerDefinition definition, CancellationToken cancellationToken)
        {
            CreateCount++;
            throw new ContainerRuntimeException("The image cannot be pulled.");
        }
    }

    /// <summary>A daemon that answers the requests of a runtime from a callback, or never when the callback returns <see langword="null"/>. The requests are recorded without the version of the API.</summary>
    private sealed class FakeDaemon : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<FakeRequest, (int StatusCode, string Body)?> _respond;
        private readonly System.Collections.Concurrent.ConcurrentQueue<FakeRequest> _requests = new();
        private readonly Task _acceptLoop;

        public FakeDaemon(Func<FakeRequest, (int StatusCode, string Body)?> respond)
        {
            _respond = respond;
            _listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
            _acceptLoop = AcceptLoopAsync();
        }

        public Uri Address { get; }

        public string BuilderVersion { get; init; } = "1";

        public IReadOnlyCollection<FakeRequest> Requests => _requests;

        public DockerApiRuntime CreateRuntime(DockerRegistryAuthProvider? auth = null, string? dockerHost = null)
        {
            var discovery = new DockerEndpointDiscovery
            {
                GetEnvironmentVariable = name => name is "DOCKER_HOST" ? dockerHost ?? Address.AbsoluteUri : null,
                HomeDirectory = FullPath.GetTempPath(),
                Platform = DockerHostPlatform.Linux,
            };
            return new DockerApiRuntime(() => discovery, auth ?? new DockerRegistryAuthProvider(new DockerApiModels.AuthConfigFile()));
        }

        public async Task WaitForRequestAsync(string path)
        {
            while (!_requests.Any(request => request.Path == path))
                await Task.Delay(20, _cts.Token);
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (true)
                    _ = HandleAsync(await _listener.AcceptTcpClientAsync(_cts.Token));
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    if (await reader.ReadLineAsync(_cts.Token) is not { } requestLine)
                        return;

                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    while (await reader.ReadLineAsync(_cts.Token) is { Length: > 0 } header)
                        headers[header[..header.IndexOf(':', StringComparison.Ordinal)]] = header[(header.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();

                    var requestBody = new StringBuilder();
                    if (headers.TryGetValue("Content-Length", out var contentLength))
                        await ReadAsync(int.Parse(contentLength, System.Globalization.CultureInfo.InvariantCulture));

                    if (headers.ContainsKey("Transfer-Encoding"))
                    {
                        while (int.Parse(await reader.ReadLineAsync(_cts.Token) ?? "0", System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) is > 0 and var chunkLength)
                            await ReadAsync(chunkLength + "\r\n".Length);

                        await reader.ReadLineAsync(_cts.Token);
                    }

                    var target = new Uri(Address, requestLine.Split(' ')[1]);
                    var path = target.AbsolutePath;
                    if (path.StartsWith("/v1.", StringComparison.Ordinal))
                        path = path[path.IndexOf('/', 1, StringComparison.Ordinal)..];

                    var request = new FakeRequest(path, target.Query, headers, requestBody.ToString());
                    _requests.Enqueue(request);
                    (int StatusCode, string Body)? response = path switch
                    {
                        "/version" => (200, """{"ApiVersion":"1.52","Os":"linux"}"""),
                        "/_ping" => (200, "OK"),
                        _ => _respond(request),
                    };
                    if (response is not var (statusCode, body))
                    {
                        await Task.Delay(Timeout.Infinite, _cts.Token);
                        return;
                    }

                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {statusCode} Status\r\nBuilder-Version: {BuilderVersion}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n"), _cts.Token);
                    await stream.WriteAsync(bodyBytes, _cts.Token);

                    async Task ReadAsync(int length)
                    {
                        // Reading nothing would still wait for the next bytes of the connection
                        if (length is 0)
                            return;

                        var buffer = new char[length];
                        requestBody.Append(buffer, 0, await reader.ReadBlockAsync(buffer, _cts.Token));
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
                {
                    // The client went away
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            await _acceptLoop;
            _listener.Dispose();
            _cts.Dispose();
        }
    }

    private sealed class CollectingLogger : ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => _messages.Enqueue(formatter(state, exception));
    }

    private sealed record FakeRequest(string Path, string Query, IReadOnlyDictionary<string, string> Headers, string Body);

    private static async Task<List<string>> ReadEntryNamesAsync(Stream archive)
    {
        var names = new List<string>();
        using var reader = new TarReader(archive);
        while (await reader.GetNextEntryAsync(copyData: false, XunitCancellationToken) is { } entry)
            names.Add(entry.Name);

        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private static async Task<MemoryStream> CreateArchiveAsync(Action<TarWriter> write)
    {
        var archive = new MemoryStream();
        await using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            write(writer);
        }

        archive.Position = 0;
        return archive;
    }

    private static async Task<List<LogEntry>> ReadAllAsync(params (LogStream Stream, string Text)[] frames)
    {
        using var stream = new MemoryStream(BuildFrames(frames));

        var entries = new List<LogEntry>();
        await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, CancellationToken.None))
            entries.Add(entry);

        return entries;
    }

    /// <summary>Builds the stream the Docker API returns for a container without a TTY: each payload is prefixed by an 8-byte header whose first byte is the stream and whose last four bytes are the big-endian payload length.</summary>
    private static byte[] BuildFrames((LogStream Stream, string Text)[] frames)
        => BuildRawFrames([.. frames.Select(frame => (frame.Stream, Encoding.UTF8.GetBytes(frame.Text)))]);

    private static byte[] BuildRawFrames(List<(LogStream Stream, byte[] Payload)> frames)
    {
        var result = new List<byte>();
        foreach (var (logStream, payload) in frames)
        {
            var header = new byte[8];
            header[0] = logStream is LogStream.Stderr ? (byte)2 : (byte)1;
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), payload.Length);

            result.AddRange(header);
            result.AddRange(payload);
        }

        return [.. result];
    }

    /// <summary>A stream whose content is not in memory at once.</summary>
    private sealed class ChunkStream(IEnumerable<byte[]> chunks) : Stream
    {
        private readonly IEnumerator<byte[]> _chunks = chunks.GetEnumerator();
        private ReadOnlyMemory<byte> _current;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => ReadCore(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(ReadCore(buffer.Span));

        private int ReadCore(Span<byte> buffer)
        {
            while (_current.IsEmpty)
            {
                if (!_chunks.MoveNext())
                    return 0;

                _current = _chunks.Current;
            }

            var length = Math.Min(buffer.Length, _current.Length);
            _current.Span[..length].CopyTo(buffer);
            _current = _current[length..];
            return length;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _chunks.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class DisposeTracker : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }

    /// <summary>A stream that cannot seek, like the body of a request or a response.</summary>
    private static RestrictedStream CreateNonSeekableStream(Stream inner)
    {
        return new RestrictedStream(inner, new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowWriting = true,
            AllowSynchronousCalls = true,
            AllowAsynchronousCalls = true,
        });
    }

    /// <summary>A stream that returns one byte per read, as a socket under load can.</summary>
    private static RestrictedStream CreateOneByteAtATimeStream(byte[] content)
    {
        return new RestrictedStream(new MemoryStream(content), new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowSeeking = true,
            AllowSynchronousCalls = true,
            AllowAsynchronousCalls = true,
            MaxReadLength = 1,
        });
    }
}
